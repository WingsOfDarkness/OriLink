using System;
using System.Reflection;
using Hkmp.Api.Client;
using OriHall;
using UnityEngine;
using Scenes = UnityEngine.SceneManagement.SceneManager;

namespace OriLink;

internal sealed partial class MotionSync
{
    private delegate bool TryCopy(GameObject obj, out ushort id);
    private TryCopy tryGetCopy;
    private Func<ushort, GameObject> getSimulated;
    private Action<HealthManager, Vector2, float> push;
    private Action<GameObject, Collider2D, Vector2, bool> redirect;
    private ushort impulseSequence;

    private static readonly FieldInfo AimTarget = Access.Field(typeof(Bridge), "aimTarget");
    private static readonly FieldInfo TargetBall = Access.Field(AimTarget.FieldType, "ball");
    private static readonly FieldInfo TargetShot = Access.Field(AimTarget.FieldType, "projectile");
    private static readonly FieldInfo TargetSpring = Access.Field(AimTarget.FieldType, "spring");
    private static readonly FieldInfo TargetEnemy = Access.Field(AimTarget.FieldType, "hp");
    private static readonly FieldInfo TargetCollider = Access.Field(AimTarget.FieldType, "col");
    private static readonly FieldInfo Focus = Access.Field(typeof(Bridge), "focus");
    private static readonly FieldInfo PullTime = Access.Field(typeof(Bridge), "pullTime");
    private Func<bool> aiming;
    private Func<Vector2> center;
    private Func<Vector2, Vector2, Collider2D, bool> clearLine;
    private Action<float, bool> worldTick;
    private Action closeAim, stopSkill;
    internal object HeldBomb { get; private set; }
    private static readonly Func<string, string> ObjectName = (Func<string, string>)Access.Method(typeof(Bridge), "Object70")
        .CreateDelegate(typeof(Func<string, string>));
    private static readonly Func<string, bool> IsMissile = (Func<string, bool>)Access.Method(typeof(Bridge), "Missile70")
        .CreateDelegate(typeof(Func<string, bool>));
    private static readonly OriLinkMod.FindShot FindShot = (OriLinkMod.FindShot)Access.Method(typeof(Bridge), "ShotRoot70")
        .CreateDelegate(typeof(OriLinkMod.FindShot));
    private GameObject grabbed;
    private MissileGrip localGrip;

    private void BindCombat(IClientManager manager)
    {
        var entities = Access.Field(manager.GetType(), "_entityManager").GetValue(manager);
        tryGetCopy = Access.Bind<TryCopy>(entities, "TryGetIdOfCopy");
        getSimulated = Access.Bind<Func<ushort, GameObject>>(entities, "GetSimulated");
        push = (Action<HealthManager, Vector2, float>)Access.Method(typeof(Bridge), "Push70")
            .CreateDelegate(typeof(Action<HealthManager, Vector2, float>));
        redirect = Access.Bind<Action<GameObject, Collider2D, Vector2, bool>>(bridge, "Redirect");
        aiming = Access.Bind<Func<bool>>(bridge, "get_LiveAim");
        center = Access.Bind<Func<Vector2>>(bridge, "get_Center");
        clearLine = Access.Bind<Func<Vector2, Vector2, Collider2D, bool>>(bridge, "ClearLine");
        worldTick = Access.Bind<Action<float, bool>>(bridge, "WorldTick");
        closeAim = Access.Bind<Action>(bridge, "CloseAim");
        stopSkill = Access.Bind<Action>(bridge, "StopSkill");
    }

    internal bool HoldAim(HeroController hero, float dt)
    {
        if (!aiming()) return false;
        var target = AimTarget.GetValue(bridge);
        // Only the grabbed grenade stops. All other projectiles, burns and cooldowns keep ticking.
        HeldBomb = target == null ? null : TargetBall.GetValue(target);
        try { worldTick(dt, hero.cState.onGround); }
        finally { HeldBomb = null; }

        // The original uses a global time stop. Here the aim stick must not also drive
        // the run/jump motor. Ori still handles the initial pull and release in UpdateAim.
        var body = hero.GetComponent<Rigidbody2D>();
        body.linearVelocity = -Physics2D.gravity * body.gravityScale * dt;
        if (target == null || (!(HealthManager)TargetEnemy.GetValue(target) && !grabbed)) return true;
        var collider = (Collider2D)TargetCollider.GetValue(target);
        if (!collider || !collider.isActiveAndEnabled) return true;
        Focus.SetValue(bridge, (Vector2)collider.bounds.center);
        if ((float)PullTime.GetValue(bridge) > 0) return true;

        var from = center();
        var edge = collider.ClosestPoint(from);
        var offset = edge - from;
        float distance = offset.magnitude;
        if (distance <= 0.44f) return true;
        if (distance > 4 || !clearLine(from, edge, collider))
        {
            closeAim();
            stopSkill();
            return true;
        }
        // Follow a walking target at Ori's normal pull speed. Let Physics2D stop us at walls.
        body.linearVelocity += offset.normalized * Mathf.Min(22, (distance - 0.43f) / dt);
        return true;
    }

    internal GameObject RemoteMissile(Collider2D collider)
    {
        // The copy has no rigidbody. Use Ori's name whitelist here and re-check the
        // authoritative collider, rigidbody and FSM with ShotRoot70 before grabbing it.
        if (collider.attachedRigidbody) return null;
        for (var part = collider.transform; part; part = part.parent)
        {
            if (IsMissile(ObjectName(part.name)) && tryGetCopy(part.gameObject, out _)) return part.gameObject;
        }
        return null;
    }

    internal void GrabMissile()
    {
        var target = AimTarget.GetValue(bridge);
        if (target == null || (bool)TargetSpring.GetValue(target)) return;
        var missile = (GameObject)TargetShot.GetValue(target);
        if (!missile) return;
        grabbed = missile;
        if (!SendImpulse(missile, Vector2.zero, ImpulseKind.Grab)) localGrip = MissileGrip.Take(missile);
    }

    internal bool ThrowMissile(GameObject missile, Vector2 direction)
    {
        if (grabbed == missile) EndGrab();
        return SendImpulse(missile, direction, ImpulseKind.Redirect);
    }

    // CloseAim runs immediately before Redirect on a successful release. Only an
    // outstanding grab at the end of that frame represents a cancellation.
    private void CheckGrab()
    {
        if (ReferenceEquals(grabbed, null)) return;
        var target = AimTarget.GetValue(bridge);
        if (grabbed && target != null && ReferenceEquals(TargetShot.GetValue(target), grabbed)) return;
        if (grabbed) SendImpulse(grabbed, Vector2.zero, ImpulseKind.Cancel);
        EndGrab();
    }

    private void EndGrab()
    {
        if (localGrip) localGrip.Release();
        localGrip = null;
        grabbed = null;
    }

    internal bool SendImpulse(GameObject obj, Vector2 velocity, ImpulseKind kind)
    {
        // EasyHKMP removes the Rigidbody2D of the remote copy. Its scene owner has the real
        // body and is also the only client whose physics updates propagate to everyone.
        if (!api.NetClient.IsConnected || !tryGetCopy(obj, out var id)) return false;
        var impulse = new Impulse
        {
            Sequence = impulseSequence++, Scene = Scenes.GetActiveScene().buildIndex,
            Entity = id, Position = obj.transform.position, Velocity = velocity, Kind = kind
        };
        if (!impulse.Valid) return false;
        try
        {
            sender.SendCollectionData(Channel.Impulse, impulse);
            return true;
        }
        catch (InvalidOperationException) when (!api.NetClient.IsConnected) { return false; }
    }

    internal void ReceiveImpulse(Impulse impulse)
    {
        if (!TryPeer(impulse, out var peer)) return;
        if (peer.LastImpulse.HasValue && !impulse.NewerThan(peer.LastImpulse.Value)) return;
        peer.LastImpulse = impulse.Sequence;
        var target = getSimulated(impulse.Entity);
        if (!target || !target.activeInHierarchy || !api.ClientManager.TryGetPlayer(impulse.Player, out var player) ||
            !player.PlayerObject || !player.PlayerObject.activeInHierarchy) return;
        // The entity id is local to a room and pooled missiles may already have respawned.
        var distance = (Vector2)target.transform.position - impulse.Position;
        if (distance.sqrMagnitude > 6 * 6 ||
            ((Vector2)player.PlayerObject.transform.position - impulse.Position).sqrMagnitude > 20 * 20) return;

        var direction = impulse.Velocity.normalized;
        if (impulse.Kind != ImpulseKind.Push)
        {
            HandleMissile(peer, target, impulse.Kind, direction);
            return;
        }

        var enemy = target.GetComponent<HealthManager>();
        if (!enemy || enemy.isDead || enemy.hp <= 0) return;
        // Push70 keeps Ori's boss exemptions, terrain sweep and IsRecoiling check. In
        // particular it never adds a second recoil to the one applied by the shared hit.
        push(enemy, direction, impulse.Velocity.magnitude);
    }

    private void HandleMissile(Peer peer, GameObject target, ImpulseKind kind, Vector2 direction)
    {
        if (kind != ImpulseKind.Grab)
        {
            if (!peer.Grip || !peer.Grip.enabled || peer.Grip.gameObject != target) return;
            peer.Grip.Release();
            peer.Grip = null;
            if (kind == ImpulseKind.Cancel) return;
        }
        if (target.GetComponent<HealthManager>() || !IsMissile(ObjectName(target.name))) return;
        foreach (var collider in target.GetComponentsInChildren<Collider2D>())
        {
            if (!collider.enabled || FindShot(collider, null, out var spring) != target || spring) continue;
            if (kind == ImpulseKind.Redirect) redirect(target, collider, direction, false);
            else
            {
                if (peer.Grip) peer.Grip.Release();
                peer.Grip = MissileGrip.Take(target);
            }
            return;
        }
    }
}

// Only the actual projectile is held. Pool recycling, cancellation, a room change
// or the two-second aim limit all give its original physics back.
internal sealed class MissileGrip : MonoBehaviour
{
    private Rigidbody2D body;
    private RigidbodyConstraints2D constraints;
    private Vector2 velocity;
    private float expires;

    internal static MissileGrip Take(GameObject missile)
    {
        var body = missile.GetComponent<Rigidbody2D>();
        if (!body || !body.simulated || missile.GetComponent<MissileGrip>()) return null;
        var grip = missile.AddComponent<MissileGrip>();
        grip.body = body;
        grip.constraints = body.constraints;
        grip.velocity = body.linearVelocity;
        grip.expires = Time.unscaledTime + 2.4f;
        body.constraints |= RigidbodyConstraints2D.FreezePosition;
        return grip;
    }

    private void Update()
    {
        if (Time.unscaledTime >= expires) Release();
    }

    internal void Release() => enabled = false;

    private void OnDisable()
    {
        if (body)
        {
            body.constraints = constraints;
            body.linearVelocity = velocity;
            body = null;
        }
        Destroy(this);
    }
}
