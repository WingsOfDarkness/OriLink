using System;
using Hkmp.Api.Server;
using Hkmp.Api.Server.Networking;
using Hkmp.Networking.Packet;
using Hkmp.Networking.Packet.Data;
using UnityEngine;

namespace OriLink;

internal enum Channel : byte { Motion, Effects, Impulse, RoomAction }

internal abstract class RoomPacket : IPacketData
{
    internal ushort Player, Sequence;
    internal int Scene;
    internal abstract bool Valid { get; }
    public virtual bool IsReliable => false;
    public bool DropReliableDataIfNewerExists => !IsReliable;
    internal bool NewerThan(ushort previous) => unchecked((short)(Sequence - previous)) > 0;

    public void WriteData(IPacket packet)
    {
        packet.Write(Player);
        packet.Write(Sequence);
        packet.Write(Scene);
        WriteBody(packet);
    }

    public void ReadData(IPacket packet)
    {
        Player = packet.ReadUShort();
        Sequence = packet.ReadUShort();
        Scene = packet.ReadInt();
        ReadBody(packet);
    }

    protected abstract void WriteBody(IPacket packet);
    protected abstract void ReadBody(IPacket packet);
}

internal enum ImpulseKind : byte { Push, Grab, Redirect, Cancel }

// Only the client simulating this HKMP entity can act on an impulse. Damage travels in HelperHits.
internal sealed class Impulse : RoomPacket
{
    internal ushort Entity;
    internal Vector2 Position, Velocity;
    internal ImpulseKind Kind;
    public override bool IsReliable => true;
    internal override bool Valid => Math.Abs(Position.x) <= 4096 && Math.Abs(Position.y) <= 4096 &&
        Kind switch
        {
            ImpulseKind.Push => Velocity.sqrMagnitude is > 0 and <= 1600,
            ImpulseKind.Redirect => Velocity.sqrMagnitude is >= 0.99f and <= 1.01f,
            ImpulseKind.Grab or ImpulseKind.Cancel => Velocity.sqrMagnitude == 0,
            _ => false
        };

    protected override void WriteBody(IPacket packet)
    {
        packet.Write(Entity);
        packet.Write(Position.x);
        packet.Write(Position.y);
        packet.Write(Velocity.x);
        packet.Write(Velocity.y);
        packet.Write((byte)Kind);
    }

    protected override void ReadBody(IPacket packet)
    {
        Entity = packet.ReadUShort();
        Position = new Vector2(packet.ReadFloat(), packet.ReadFloat());
        Velocity = new Vector2(packet.ReadFloat(), packet.ReadFloat());
        Kind = (ImpulseKind)packet.ReadByte();
    }
}

[Flags]
internal enum ViewFlags : byte
{
    Visible = 1,
    Right = 2,
    Loop = 4,
    Blade = 8,
    Gliding = 16,
    Gear = 32
}

// Only animation state and a small offset from the HKMP player. Each machine uses its own installed mod.
internal sealed class Motion : RoomPacket
{
    internal ushort Clip;
    internal ViewFlags Flags;
    internal float Age, Rate, X, Y;
    internal uint Tint;
    internal byte GearIndex, GearOpacity;
    internal ushort GearClip;
    internal float GearTime;
    internal bool Grounded;

    internal bool Visible => (Flags & ViewFlags.Visible) != 0;
    internal bool HasGear => (Flags & ViewFlags.Gear) != 0;
    internal override bool Valid => Clip < 1024 && (byte)Flags < 64 && Age >= 0 && Age <= 86400 &&
        Rate >= 0 && Rate <= 16 && Math.Abs(X) <= 6 && Math.Abs(Y) <= 6 &&
        (!HasGear || (Visible && GearIndex < 2 && GearClip < 1024 && GearTime >= 0 && GearTime <= 86400));

    protected override void WriteBody(IPacket packet)
    {
        packet.Write((byte)Flags);
        if (!Visible) return;
        packet.Write(Clip);
        packet.Write(Age);
        packet.Write(Rate);
        packet.Write(X);
        packet.Write(Y);
        packet.Write(Tint);
        if (!HasGear) return;
        packet.Write(GearIndex);
        packet.Write(GearClip);
        packet.Write(GearTime);
        packet.Write(GearOpacity);
        packet.Write(Grounded);
    }

    protected override void ReadBody(IPacket packet)
    {
        Flags = (ViewFlags)packet.ReadByte();
        if (!Visible) return;
        Clip = packet.ReadUShort();
        Age = packet.ReadFloat();
        Rate = packet.ReadFloat();
        X = packet.ReadFloat();
        Y = packet.ReadFloat();
        Tint = packet.ReadUInt();
        if (!HasGear) return;
        GearIndex = packet.ReadByte();
        GearClip = packet.ReadUShort();
        GearTime = packet.ReadFloat();
        GearOpacity = packet.ReadByte();
        Grounded = packet.ReadBool();
    }
}

internal sealed class LinkServer : ServerAddon
{
    protected override string Name => OriLinkMod.AddonName;
    protected override string Version => OriLinkMod.Release;
    public override bool NeedsNetwork => true;
    private IServerAddonNetworkSender<Channel> sender;

    public override void Initialize(IServerApi api)
    {
        sender = api.NetServer.GetNetworkSender<Channel>(this);
        var receiver = api.NetServer.GetNetworkReceiver<Channel>(this, channel => channel switch
        {
            Channel.Motion => new Motion(),
            Channel.Effects => new EffectFrame(),
            Channel.Impulse => new PacketDataCollection<Impulse>(),
            Channel.RoomAction => new PacketDataCollection<RoomAction>(),
            _ => throw new ArgumentOutOfRangeException(nameof(channel))
        });
        receiver.RegisterPacketHandler<Motion>(Channel.Motion, (id, data) => Relay(id, Channel.Motion, data));
        receiver.RegisterPacketHandler<EffectFrame>(Channel.Effects, (id, data) => Relay(id, Channel.Effects, data));
        receiver.RegisterPacketHandler<Impulse>(Channel.Impulse, (id, data) => Relay(id, Channel.Impulse, data));
        receiver.RegisterPacketHandler<RoomAction>(Channel.RoomAction,
            (id, data) => Relay(id, Channel.RoomAction, data));
    }

    private void Relay<T>(ushort id, Channel channel, T data) where T : RoomPacket, new()
    {
        var manager = ServerApi.ServerManager;
        if (!data.Valid || !manager.TryGetPlayer(id, out var origin)) return;
        var room = origin.CurrentScene;
        if (string.IsNullOrEmpty(room)) return;
        var action = data as RoomAction;
        if (action != null && !action.CanRelay(origin)) return;
        data.Player = id;
        foreach (var peer in manager.Players)
        {
            if (peer.Id == id || peer.CurrentScene != room) continue;
            if (action != null && !action.CanReceive(peer)) continue;
            try
            {
                // Several players can send in one network tick. A single slot would overwrite the others.
                sender.SendCollectionData(channel, data, peer.Id);
            }
            catch (InvalidOperationException) when (!ServerApi.NetServer.IsStarted || !manager.TryGetPlayer(peer.Id, out _))
            {
                // That peer left between taking the player snapshot and queueing the packet.
            }
        }
    }
}
