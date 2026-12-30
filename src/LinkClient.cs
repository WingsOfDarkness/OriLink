using System;
using System.Collections.Generic;
using Hkmp.Api.Client;
using Hkmp.Api.Client.Networking;
using Hkmp.Networking.Packet.Data;
using OriHall;
using UnityEngine;
using UnityEngine.SceneManagement;
using Scenes = UnityEngine.SceneManagement.SceneManager;
using Object = UnityEngine.Object;

namespace OriLink;

internal sealed class LinkClient : ClientAddon
{
    protected override string Name => OriLinkMod.AddonName;
    protected override string Version => OriLinkMod.Release;
    public override bool NeedsNetwork => true;
    internal MotionSync Sync { get; private set; }
    internal bool Connected => ClientApi != null && ClientApi.NetClient.IsConnected;
    internal bool SharesSave => ClientApi == null ||
        (bool)Access.Field(ClientApi.ClientManager.GetType(), "_shareSaves").GetValue(ClientApi.ClientManager);

    public override void Initialize(IClientApi api)
    {
        var bridge = Object.FindFirstObjectByType<Bridge>();
        if (!bridge) throw new InvalidOperationException("OriInHallownest did not initialize.");
        Sync = bridge.gameObject.AddComponent<MotionSync>();
        Sync.Bind(api, bridge, api.NetClient.GetNetworkSender<Channel>(this));
        var receiver = api.NetClient.GetNetworkReceiver<Channel>(this, channel => channel switch
        {
            Channel.Motion => new PacketDataCollection<Motion>(),
            Channel.Effects => new PacketDataCollection<EffectFrame>(),
            Channel.Impulse => new PacketDataCollection<Impulse>(),
            Channel.RoomAction => new PacketDataCollection<RoomAction>(),
            _ => throw new ArgumentOutOfRangeException(nameof(channel))
        });
        receiver.RegisterPacketHandler<Motion>(Channel.Motion, Sync.Receive);
        receiver.RegisterPacketHandler<EffectFrame>(Channel.Effects, Sync.ReceiveEffects);
        receiver.RegisterPacketHandler<Impulse>(Channel.Impulse, Sync.ReceiveImpulse);
        receiver.RegisterPacketHandler<RoomAction>(Channel.RoomAction, Sync.ReceiveRoomAction);
        Logger.Info("OriLink ready / private profiles, shared combat");
    }
}

[DefaultExecutionOrder(5000)]
internal sealed partial class MotionSync : MonoBehaviour
{
    private sealed class Peer
    {
        internal Motion Latest;
        internal float Received;
        internal PeerView View;
        internal bool Failed;
        internal EffectFrame Effects;
        internal float EffectsReceived;
        internal ushort? LastImpulse;
        internal MissileGrip Grip;
        internal readonly RecentActions Actions = new();
        internal RescueOffer Rescue;

        internal void LeaveRoom()
        {
            View?.Hide();
            Latest = null;
            Effects = null;
            LastImpulse = null;
            if (Grip) Grip.Release();
            Grip = null;
            Rescue = null;
        }
    }

    private readonly Dictionary<ushort, Peer> peers = new();
    private Bridge bridge;
    private IClientApi api;
    private IClientAddonNetworkSender<Channel> sender;
    private float nextSend;
    private ushort sequence;
    private bool captureFailed;

    internal void Bind(IClientApi api, Bridge bridge, IClientAddonNetworkSender<Channel> sender)
    {
        this.api = api;
        this.bridge = bridge;
        this.sender = sender;
        BindCombat(api.ClientManager);
        BindRoomActions(api.ClientManager);
        BindRescue();
        api.ClientManager.PlayerDisconnectEvent += Remove;
        api.ClientManager.PlayerLeaveSceneEvent += Leave;
        api.ClientManager.DisconnectEvent += ResetSession;
        Scenes.activeSceneChanged += ChangeRoom;
    }

    private void OnDestroy()
    {
        if (api == null) return;
        api.ClientManager.PlayerDisconnectEvent -= Remove;
        api.ClientManager.PlayerLeaveSceneEvent -= Leave;
        api.ClientManager.DisconnectEvent -= ResetSession;
        Scenes.activeSceneChanged -= ChangeRoom;
        ResetSession();
    }

    private void ResetSession()
    {
        foreach (var peer in peers.Values)
        {
            peer.LeaveRoom();
            peer.View?.Dispose();
        }
        peers.Clear();
        repairUntil = 0;
        EndGrab();
        nextSend = 0;
        ResetEffects();
        ClearRescueSelection();
        captureFailed = false;
    }

    private void Remove(IClientPlayer player)
    {
        if (player == null || !peers.TryGetValue(player.Id, out var peer)) return;
        peer.LeaveRoom();
        peer.View?.Dispose();
        peers.Remove(player.Id);
    }

    private void Leave(IClientPlayer player)
    {
        if (!peers.TryGetValue(player.Id, out var peer)) return;
        peer.LeaveRoom();
    }

    private void ChangeRoom(Scene oldScene, Scene newScene)
    {
        repairUntil = 0;
        foreach (var peer in peers.Values) peer.LeaveRoom();
        EndGrab();
        nextSend = 0;
        ResetEffects();
        ClearRescueSelection();
    }

    private bool TryPeer(RoomPacket packet, out Peer peer)
    {
        peer = null;
        if (!packet.Valid || packet.Scene != Scenes.GetActiveScene().buildIndex ||
            !api.ClientManager.TryGetPlayer(packet.Player, out var player) || !player.IsInLocalScene) return false;
        if (!peers.TryGetValue(packet.Player, out peer)) peers.Add(packet.Player, peer = new Peer());
        return true;
    }

    internal void Receive(Motion motion)
    {
        if (!TryPeer(motion, out var peer)) return;
        if (peer.Latest != null && !motion.NewerThan(peer.Latest.Sequence)) return;
        peer.Latest = motion;
        peer.Received = Time.unscaledTime;
    }

    private void LateUpdate()
    {
        if (api == null || !api.NetClient.IsConnected) return;
        CheckGrab();
        TickRescue();
        var now = Time.unscaledTime;
        var hero = HeroController.SilentInstance;
        int scene = Scenes.GetActiveScene().buildIndex;
        if (hero && now >= nextSend && !captureFailed && api.ClientManager.Players.Count > 0)
        {
            nextSend = now + 0.05f;
            try
            {
                var motion = OriAdapter.Capture(bridge, hero);
                motion.Scene = scene;
                motion.Sequence = sequence++;
                sender.SendSingleData(Channel.Motion, motion);
            }
            catch (InvalidOperationException) when (!api.NetClient.IsConnected) { return; }
            catch (Exception error)
            {
                captureFailed = true;
                Debug.LogError("[OriLink] Local motion unavailable: " + error);
            }
        }
        foreach (var pair in peers)
        {
            var peer = pair.Value;
            var motion = peer.Latest;
            float elapsed = now - peer.Received;
            var key = motion == null ? null : OriAdapter.ClipName(motion.Clip);
            if (!hero || peer.Failed || key == null || !motion.Visible || motion.Scene != scene || elapsed > 0.75f ||
                !api.ClientManager.TryGetPlayer(pair.Key, out var player) || !player.IsInLocalScene ||
                !player.PlayerObject || !player.PlayerObject.activeInHierarchy)
            {
                peer.View?.Hide();
                continue;
            }
            var target = player.PlayerObject.GetComponent<MeshRenderer>();
            if (!target)
            {
                peer.View?.Hide();
                continue;
            }
            try
            {
                if (peer.View == null)
                {
                    peer.View = new PeerView(bridge, hero.gameObject.layer);
                    Debug.Log("[OriLink] Peer display attached");
                }
                peer.View.Present(target, motion, key, elapsed);
            }
            catch (Exception error)
            {
                peer.Failed = true;
                peer.View?.Dispose();
                peer.View = null;
                Debug.LogError("[OriLink] Restored default peer display: " + error);
            }
        }
    }
}
