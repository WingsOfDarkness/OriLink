using System;
using System.Reflection;
using Hkmp.Api.Client;
using Hkmp.Api.Server;
using Hkmp.Networking.Packet;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using Scenes = UnityEngine.SceneManagement.SceneManager;
using Object = UnityEngine.Object;

namespace OriLink;

internal enum RoomActionKind : byte
{
    LiftCall, LiftControl, StartFight, Arena, Victory, CheckKnight, ConfirmKnight, Downed, Rescue, RescueEnded
}
internal enum SharedBoss : byte { FalseKnight, Hornet, Mantis }

internal sealed class RoomAction : RoomPacket
{
    internal RoomActionKind Kind;
    internal ushort Visit, Target, Token;
    internal byte Detail;
    internal Vector2 Position;
    public override bool IsReliable => true;

    internal override bool Valid => Math.Abs(Position.x) <= 4096 && Math.Abs(Position.y) <= 4096 && Kind switch
    {
        RoomActionKind.LiftCall => Detail is > 0 and < 32,
        RoomActionKind.StartFight or RoomActionKind.Victory => Detail <= (byte)SharedBoss.Mantis,
        RoomActionKind.Arena or RoomActionKind.CheckKnight or RoomActionKind.ConfirmKnight => Detail == 0,
        RoomActionKind.LiftControl or RoomActionKind.Downed or RoomActionKind.Rescue or RoomActionKind.RescueEnded => Detail == 0,
        _ => false
    };

    private static readonly Type ServerPlayer = typeof(ServerAddon).Assembly.GetType("Hkmp.Game.Server.ServerPlayerData", true);
    private static readonly PropertyInfo IsRoomHost = ServerPlayer.GetProperty("IsSceneHost");
    private static readonly PropertyInfo CurrentVisit = ServerPlayer.GetProperty("SceneVisit");
    private bool ForHost => Kind is RoomActionKind.LiftCall or RoomActionKind.LiftControl or RoomActionKind.Arena ||
        (Kind == RoomActionKind.StartFight && Detail != (byte)SharedBoss.Hornet);

    internal bool CanRelay(IServerPlayer source) => Visit == (ushort)CurrentVisit.GetValue(source) &&
        (Kind != RoomActionKind.Victory || (bool)IsRoomHost.GetValue(source));

    internal bool CanReceive(IServerPlayer peer) => (!ForHost || (bool)IsRoomHost.GetValue(peer)) &&
        (Kind is not (RoomActionKind.Rescue or RoomActionKind.ConfirmKnight) || Target == peer.Id);

    protected override void WriteBody(IPacket packet)
    {
        packet.Write((byte)Kind);
        packet.Write(Visit);
        packet.Write(Target);
        packet.Write(Token);
        packet.Write(Detail);
        packet.Write(Position.x);
        packet.Write(Position.y);
    }

    protected override void ReadBody(IPacket packet)
    {
        Kind = (RoomActionKind)packet.ReadByte();
        Visit = packet.ReadUShort();
        Target = packet.ReadUShort();
        Token = packet.ReadUShort();
        Detail = packet.ReadByte();
        Position = new Vector2(packet.ReadFloat(), packet.ReadFloat());
    }
}

// A reliable retransmission can arrive after a more recent action.
internal sealed class RecentActions
{
    private ushort newest;
    private ulong received;

    internal bool Accept(ushort sequence)
    {
        int difference = unchecked((short)(sequence - newest));
        if (received == 0 || difference > 0)
        {
            received = received == 0 || difference >= 64 ? 1UL : (received << difference) | 1UL;
            newest = sequence;
            return true;
        }
        int age = -difference;
        if (age >= 64 || (received & (1UL << age)) != 0) return false;
        received |= 1UL << age;
        return true;
    }
}

internal sealed partial class MotionSync
{
    private sealed record BossSite(string Room, string Flag, string TriggerName, string TriggerFsm,
        string StartState, string Emit, string WaitingState, string StartEvent);

    private static readonly BossSite[] BossSites =
    {
        new("Crossroads_10", "falseKnightDefeated", "Battle Scene", "Battle Control", "Start", "BATTLE START", "Detect", "START"),
        new("Fungus1_04", "hornet1Defeated", "Hornet Infected Knight Encounter", "Encounter", "Leap Antic", "BG CLOSE", "Idle", "ATTACKED"),
        new("Fungus2_15", "defeatedMantisLords", "Challenge Prompt", "Challenge Start", "Send Challenge", "MLORD CHALLENGE", "Idle 2", null)
    };
    private static readonly FieldInfo LiftStops = Access.Field(typeof(RuinsLift), "stopPositions");
    private static readonly Func<bool> OwnBosses = (Func<bool>)typeof(ClientAddon).Assembly
        .GetType("Hkmp.Game.Client.Entity.OwnBosses", true).GetProperty("IsOn").GetMethod.CreateDelegate(typeof(Func<bool>));
    private Func<bool> isRoomHost, roomAuthorityReady;
    private TryCopy tryEntityId;
    private Func<ushort, GameObject> activeEntity;
    private FieldInfo roomVisit, fullSync;
    private Action changedSave;
    private GameObject remoteCabin;
    private ushort actionSequence;

    private void BindRoomActions(IClientManager manager)
    {
        var entities = Access.Field(manager.GetType(), "_entityManager").GetValue(manager);
        isRoomHost = Access.Bind<Func<bool>>(entities, "get_IsSceneHost");
        roomAuthorityReady = Access.Bind<Func<bool>>(entities, "get_IsSceneHostDetermined");
        tryEntityId = Access.Bind<TryCopy>(entities, "TryGetId");
        activeEntity = Access.Bind<Func<ushort, GameObject>>(entities, "GetActive");
        roomVisit = Access.Field(manager.GetType(), "_sceneVisit");
        fullSync = Access.Field(manager.GetType(), "_fullSynchronisation");
        changedSave = Access.Bind<Action>(bridge, "Changed103");
        api.CommandManager.RegisterCommand(new KnightRepair(this));
    }

    private bool SharedCombat => api.NetClient.IsConnected && (bool)fullSync.GetValue(api.ClientManager);
    private bool SharedBosses => SharedCombat && !OwnBosses();
    internal bool RemoteRider(GameObject lift) => remoteCabin && lift == remoteCabin;

    private void SendAction(RoomAction action)
    {
        if (!api.NetClient.IsConnected) return;
        action.Scene = Scenes.GetActiveScene().buildIndex;
        action.Sequence = actionSequence++;
        action.Visit = (ushort)roomVisit.GetValue(api.ClientManager);
        if (!action.Valid) return;
        try { sender.SendCollectionData(Channel.RoomAction, action); }
        catch (InvalidOperationException) when (!api.NetClient.IsConnected) { }
    }

    internal void ObserveRoomEvent(SendEventByName action)
    {
        string signal = action.sendEvent?.Value;
        if (signal is not ("CONTROL UP" or "CONTROL DOWN" or "CALL" or "BG CLOSE" or "BATTLE START" or "MLORD CHALLENGE") ||
            !SharedCombat || !roomAuthorityReady()) return;
        var fsm = action.Fsm?.FsmComponent;
        if (!fsm) return;
        if (isRoomHost() && fsm.FsmName != "Encounter") return;
        if (signal is "CONTROL UP" or "CONTROL DOWN" && fsm.FsmName == "Control Lever")
        {
            var platform = fsm.transform.parent;
            if (platform && tryGetCopy(platform.gameObject, out var entity) && platform.GetComponent<RuinsLift>())
                SendAction(new RoomAction { Kind = RoomActionKind.LiftControl, Target = entity, Position = fsm.transform.position });
            return;
        }
        if (signal == "CALL" && fsm.FsmName == "Call Lever" && action.State.Name == "Send Msg")
        {
            var lift = fsm.FsmVariables.FindFsmGameObject("Lift")?.Value;
            var stop = fsm.FsmVariables.FindFsmInt("Stop Number");
            if (lift && stop != null && stop.Value is > 0 and < 32 && tryEntityId(lift, out var entity))
            {
                var car = activeEntity(entity);
                if (car && car.GetComponent<RuinsLift>() && !StandingOnCar(car, HeroPosition()))
                    SendAction(new RoomAction { Kind = RoomActionKind.LiftCall, Target = entity, Detail = (byte)stop.Value,
                        Position = fsm.transform.position });
            }
            return;
        }
        if (!SharedBosses) return;
        string room = Scenes.GetActiveScene().name;
        for (int i = 0; i < BossSites.Length; i++)
        {
            var boss = BossSites[i];
            if (boss.Room == room && signal == boss.Emit && fsm.name == boss.TriggerName &&
                fsm.FsmName == boss.TriggerFsm && action.State.Name == boss.StartState)
            {
                SendAction(new RoomAction { Kind = RoomActionKind.StartFight, Detail = (byte)i, Position = HeroPosition() });
                return;
            }
        }
        if (fsm.FsmName == "Battle Control" && signal == "BATTLE START" && fsm.TryGetComponent<Collider2D>(out var sensor))
            SendAction(new RoomAction { Kind = RoomActionKind.Arena, Position = sensor.transform.position });
    }

    private static Vector2 HeroPosition() => HeroController.SilentInstance ?
        (Vector2)HeroController.SilentInstance.transform.position : new Vector2(8192, 8192);

    private static void StartArena(Vector2 player, Vector2 position)
    {
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None))
        {
            if (!fsm.isActiveAndEnabled || fsm.FsmName != "Battle Control" ||
                ((Vector2)fsm.transform.position - position).sqrMagnitude > .25f ||
                fsm.ActiveStateName is not ("Detect" or "Idle") || !fsm.TryGetComponent<Collider2D>(out var sensor) ||
                !sensor.enabled || (sensor.ClosestPoint(player) - player).sqrMagnitude > 8 * 8) continue;
            foreach (var step in fsm.Fsm.ActiveState.Actions)
            {
                if (step is not Trigger2dEvent trigger || !trigger.Enabled || trigger.sendEvent?.Name != "START") continue;
                fsm.SendEvent("START");
                return;
            }
        }
    }

    internal bool TryBossFlag(SetPlayerDataBool action, out SharedBoss boss)
    {
        boss = default;
        if (action.boolName?.Value is not ("falseKnightDefeated" or "hornet1Defeated" or "defeatedMantisLords") ||
            !SharedBosses || !roomAuthorityReady() || !isRoomHost() || !action.value.Value || !action.Owner) return false;
        var room = Scenes.GetActiveScene().name;
        for (int i = 0; i < BossSites.Length; i++)
        {
            var site = BossSites[i];
            if (site.Room != room || action.boolName.Value != site.Flag || PlayerData.instance.GetBool(site.Flag)) continue;
            var actor = action.Owner.name;
            if (i == (int)SharedBoss.FalseKnight && (actor != "False Knight New" || action.State.Name != "Death Anim Start")) return false;
            if (i == (int)SharedBoss.Hornet && !actor.StartsWith("Hornet", StringComparison.Ordinal)) return false;
            if (i == (int)SharedBoss.Mantis && actor != "Mantis Battle") return false;
            boss = (SharedBoss)i;
            return true;
        }
        return false;
    }

    internal void ShareVictory(SharedBoss boss)
    {
        if (PlayerData.instance.GetBool(BossSites[(int)boss].Flag))
            SendAction(new RoomAction { Kind = RoomActionKind.Victory, Detail = (byte)boss });
    }

    internal void ReceiveRoomAction(RoomAction action)
    {
        if (!TryPeer(action, out var peer) || !peer.Actions.Accept(action.Sequence) ||
            !api.ClientManager.TryGetPlayer(action.Player, out var player)) return;
        if (action.Kind >= RoomActionKind.Downed)
        {
            ReceiveRescue(action, peer, player);
            return;
        }
        if (!SharedCombat) return;
        if (action.Kind is RoomActionKind.CheckKnight or RoomActionKind.ConfirmKnight)
        {
            ReceiveKnightRepair(action);
            return;
        }
        if (action.Kind == RoomActionKind.Victory)
        {
            var boss = BossSites[action.Detail];
            var pd = PlayerData.instance;
            if (!SharedBosses || Scenes.GetActiveScene().name != boss.Room || pd == null || pd.GetBool(boss.Flag)) return;
            pd.SetBool(boss.Flag, true);
            changedSave();
            Debug.Log("[OriLink] Shared victory in " + boss.Room);
            return;
        }
        if (!roomAuthorityReady() || !player.PlayerObject || !player.PlayerObject.activeInHierarchy) return;
        var position = (Vector2)player.PlayerObject.transform.position;
        if (action.Kind == RoomActionKind.StartFight)
        {
            var boss = BossSites[action.Detail];
            if (SharedBosses && Scenes.GetActiveScene().name == boss.Room && !PlayerData.instance.GetBool(boss.Flag))
                StartSharedFight(boss, position, action.Position);
        }
        else if (!isRoomHost()) return;
        else if (action.Kind == RoomActionKind.Arena)
        {
            if (SharedBosses) StartArena(position, action.Position);
        }
        else OperateLift(action, position);
    }

    private void StartSharedFight(BossSite boss, Vector2 player, Vector2 reported)
    {
        if ((player - reported).sqrMagnitude > 12 * 12) return;
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None))
        {
            if (!fsm.isActiveAndEnabled || fsm.name != boss.TriggerName || fsm.FsmName != boss.TriggerFsm) continue;
            // Both copies of the Greenpath conversation can be waiting for local input.
            // Let the first player to finish advance the other copy through its normal unlock states.
            if (boss == BossSites[(int)SharedBoss.Hornet] && fsm.ActiveStateName == "Dialogue")
            {
                fsm.SendEvent("CONVO_FINISH");
                Debug.Log("[OriLink] Shared Hornet encounter advanced");
                return;
            }
            if (!isRoomHost()) return;
            var sensor = fsm.GetComponent<Collider2D>();
            if (!sensor || !sensor.enabled || (sensor.ClosestPoint(reported) - reported).sqrMagnitude > 5 * 5) return;
            if (boss.StartEvent == null && fsm.ActiveStateName is "Idle 2" or "In Range")
                fsm.SetState("Send Challenge");
            else if (fsm.ActiveStateName == boss.WaitingState) fsm.SendEvent(boss.StartEvent);
            else return;
            Debug.Log("[OriLink] Started shared fight in " + boss.Room);
            return;
        }
    }

    private static bool StandingOnCar(GameObject car, Vector2 player)
    {
        var floor = car.GetComponent<BoxCollider2D>();
        if (!floor || !floor.enabled) return false;
        var bounds = floor.bounds;
        return Mathf.Abs(player.x - bounds.center.x) <= bounds.extents.x + 0.45f &&
            player.y >= bounds.max.y - 0.45f && player.y <= bounds.max.y + 6f;
    }

    private void OperateLift(RoomAction action, Vector2 player)
    {
        var car = getSimulated(action.Target);
        if (!car || !car.activeInHierarchy || !car.TryGetComponent<RuinsLift>(out var lift) ||
            (player - action.Position).sqrMagnitude > 10 * 10) return;
        var control = FSMUtility.LocateFSM(car, "Lift Control");
        if (!control || !control.isActiveAndEnabled) return;
        if (action.Kind == RoomActionKind.LiftControl)
        {
            if (!StandingOnCar(car, player)) return;
            var lever = control.FsmVariables.FindFsmGameObject("Control Lever")?.Value;
            if (!lever || (action.Position - (Vector2)lever.transform.position).sqrMagnitude > 8 * 8) return;
            var fsm = FSMUtility.LocateFSM(lever, "Control Lever");
            if (!fsm || fsm.ActiveStateName is not ("Idle" or "Wait For Hit")) return;
            remoteCabin = car;
            try { fsm.SendEvent("NAIL HIT"); }
            finally { remoteCabin = null; }
        }
        else
        {
            var stops = (float[])LiftStops.GetValue(lift);
            if (stops == null || action.Detail < 1 || action.Detail > stops.Length || StandingOnCar(car, player)) return;
            foreach (var post in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None))
            {
                if (!post.isActiveAndEnabled || post.FsmName != "Call Lever" ||
                    post.FsmVariables.FindFsmGameObject("Lift")?.Value != car ||
                    post.FsmVariables.FindFsmInt("Stop Number")?.Value != action.Detail ||
                    ((Vector2)post.transform.position - action.Position).sqrMagnitude > 1f) continue;
                var call = control.FsmVariables.FindFsmInt("Call Stop");
                if (call == null || control.FsmVariables.FindFsmBool("Called")?.Value == true) return;
                var animator = post.GetComponent<tk2dSpriteAnimator>();
                if (animator) animator.Play(player.x <= action.Position.x ? "Call Switch Right" : "Call Switch Left");
                call.Value = action.Detail;
                control.SendEvent("CALL");
                break;
            }
        }
    }
}
