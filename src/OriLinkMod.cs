using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Hkmp.Api.Client;
using Hkmp.Api.Server;
using Hkmp.Game.Settings;
using Modding;
using MonoMod.RuntimeDetour;
using OriHall;
using UnityEngine;
using FsmHooks = On.HutongGames.PlayMaker.Actions;
using FsmActions = HutongGames.PlayMaker.Actions;

[assembly: AssemblyVersion("0.3.0.0")]

namespace OriLink;

public sealed class OriLinkMod : Mod
{
    internal const string AddonName = "OriLink";
    internal const string Release = "0.3.0";
    private readonly List<Hook> hooks = new();
    private readonly LinkClient client = new();

    public OriLinkMod() : base(AddonName) { }
    public override string GetVersion() => Release;
    public override int LoadPriority() => -100;

    public override List<(string, string)> GetPreloadNames()
    {
        // API 78 returns from the EasyHKMP preloads before a hero exists in Quit_To_Menu.
        On.GameManager.IsNonGameplayScene += DuringPreload;
        return base.GetPreloadNames();
    }

    private static bool DuringPreload(On.GameManager.orig_IsNonGameplayScene original, GameManager game) =>
        game.sceneName == "Quit_To_Menu" || original(game);

    public override void Initialize()
    {
        On.GameManager.IsNonGameplayScene -= DuringPreload;
        var multiplayer = ModHooks.GetMod("HKMP");
        var ori = ModHooks.GetMod(typeof(OriInHallownest));
        if (multiplayer == null || ori?.GetVersion() != "0.9.25" || !Application.productName.StartsWith("Ori Hall ", StringComparison.Ordinal))
            throw new InvalidOperationException("OriLink requires an OriInHallownest 0.9.25 standalone profile and EasyHKMP easy22.");

        var settings = Access.Field(multiplayer.GetType(), "_modSettings").GetValue(multiplayer);
        var saveMode = settings.GetType().GetProperty("SaveMode");
        var hkmp = typeof(ClientAddon).Assembly;
        var helper = hkmp.GetType("Hkmp.Game.Client.Room.HelperHits", true);
        var itemSync = hkmp.GetType("Hkmp.Game.Client.Save.ItemSync", true);
        try
        {
            // EasyHKMP's host-world mode skips the guest's profile and cannot load Ori equipment.
            hooks.Add(new Hook(saveMode.GetSetMethod(), (SetModeHook)SetMode));
            saveMode.SetValue(settings, SaveMode.OwnFilesSharedEnemies);
            settings.GetType().GetProperty("OpenSkinPicker").SetValue(settings, false);
            settings.GetType().GetProperty("CheckForUpdates").SetValue(settings, false);
            hooks.Add(new Hook(Access.Method(helper, "IsOwnAttack"), (OwnHitHook)IsOwnHit));
            hooks.Add(new Hook(Access.Method(itemSync, "RegisterHooks"), (ItemHooks)RegisterItems));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "FreezeClock"), (FreezeHook)FreezeClock));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "HitPause"), (HitPauseHook)HitPause));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "AppendHammerTrace"), (EffectsHook)Compose));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "Push70"), (PushHook)Push));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "Redirect"), (RedirectHook)Redirect));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "ShotRoot70"), (ShotRootHook)ShotRoot));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "Advance"), (AdvanceHook)Advance));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "ShotTick"), (ShotTickHook)ShotTick));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "OnLift99"), (OnLiftHook)OnLift));
            hooks.Add(new Hook(Access.Method(typeof(Bridge), "Pose70"), (PoseHook)Pose));
            ClientAddon.RegisterAddon(client);
            ServerAddon.RegisterAddon(new LinkServer());
            On.HealthManager.Hit += OnEnemyHit;
            On.CameraController.ReleaseLock += ReleaseCamera;
            FsmHooks.SendEventByName.OnEnter += OnRoomEvent;
            FsmHooks.SetPlayerDataBool.OnEnter += OnBossFlag;
            On.HeroController.Die += OnHeroDeath;
            On.HeroController.TakeDamage += OnHeroDamage;
            Log($"EasyHKMP {multiplayer.GetVersion()} + Ori {ori.GetVersion()} / {saveMode.GetValue(settings)}");
        }
        catch
        {
            foreach (var hook in hooks) hook.Dispose();
            throw;
        }
    }

    private delegate bool PoseOriginal(Bridge owner, HeroController hero, ref string key, ref float clock, ref bool loop);
    private delegate bool PoseHook(PoseOriginal original, Bridge owner, HeroController hero, ref string key, ref float clock, ref bool loop);
    private bool Pose(PoseOriginal original, Bridge owner, HeroController hero, ref string key, ref float clock, ref bool loop)
    {
        if (!client.Sync || !client.Sync.IsDowned(hero)) return original(owner, hero, ref key, ref clock, ref loop);
        key = "Crouch";
        clock = -1;
        loop = true;
        return true;
    }

    private delegate bool OnLiftHook(Func<Bridge, GameObject, bool> original, Bridge owner, GameObject lift);
    private bool OnLift(Func<Bridge, GameObject, bool> original, Bridge owner, GameObject lift) =>
        client.Sync && client.Sync.RemoteRider(lift) || original(owner, lift);

    private void OnRoomEvent(FsmHooks.SendEventByName.orig_OnEnter original, FsmActions.SendEventByName action)
    {
        if (client.Connected && client.Sync) client.Sync.ObserveRoomEvent(action);
        original(action);
    }

    private void OnBossFlag(FsmHooks.SetPlayerDataBool.orig_OnEnter original, FsmActions.SetPlayerDataBool action)
    {
        var sync = client.Sync;
        if (!client.Connected || !sync || !sync.TryBossFlag(action, out var boss))
        {
            original(action);
            return;
        }
        original(action);
        sync.ShareVictory(boss);
    }

    private IEnumerator OnHeroDeath(On.HeroController.orig_Die original, HeroController hero) =>
        client.Sync ? client.Sync.DeathOrRescue(original, hero) : original(hero);

    private void OnHeroDamage(On.HeroController.orig_TakeDamage original, HeroController hero, GameObject source,
        GlobalEnums.CollisionSide side, int amount, int hazard)
    {
        if (client.Connected && client.Sync) client.Sync.TakeDamage(original, hero, source, side, amount, hazard);
        else original(hero, source, side, amount, hazard);
    }

    private delegate void ItemHooks(Action<object> original, object itemSync);
    private void RegisterItems(Action<object> original, object itemSync)
    {
        // ItemSync otherwise moves the Nailsmith and sends SaveUpdate even on an independent Ori profile.
        if (client.SharesSave) original(itemSync);
    }

    private delegate int EffectsHook(Func<Bridge, float[], int, Vector2, float, int> original,
        Bridge owner, float[] data, int index, Vector2 feet, float time);

    private int Compose(Func<Bridge, float[], int, Vector2, float, int> original,
        Bridge owner, float[] data, int index, Vector2 feet, float time)
    {
        int end = original(owner, data, index, feet, time);
        return client.Sync ? client.Sync.ComposeEffects(data, end, feet) : end;
    }

    private delegate void PushHook(Action<HealthManager, Vector2, float> original, HealthManager target, Vector2 direction, float speed);
    private void Push(Action<HealthManager, Vector2, float> original, HealthManager target, Vector2 direction, float speed)
    {
        if (target && client.Sync && client.Sync.SendImpulse(target.gameObject, direction.normalized * speed, ImpulseKind.Push)) return;
        original(target, direction, speed);
    }

    internal delegate GameObject FindShot(Collider2D collider, HealthManager owner, out bool spring);
    private delegate GameObject ShotRootHook(FindShot original, Collider2D collider, HealthManager owner, out bool spring);
    private GameObject ShotRoot(FindShot original, Collider2D collider, HealthManager owner, out bool spring)
    {
        var result = original(collider, owner, out spring);
        if (result || !collider || owner || !client.Connected || !client.Sync) return result;
        return client.Sync.RemoteMissile(collider);
    }

    private delegate void RedirectHook(Action<Bridge, GameObject, Collider2D, Vector2, bool> original,
        Bridge owner, GameObject missile, Collider2D collider, Vector2 direction, bool mirror);
    private void Redirect(Action<Bridge, GameObject, Collider2D, Vector2, bool> original,
        Bridge owner, GameObject missile, Collider2D collider, Vector2 direction, bool mirror)
    {
        if (!mirror && missile && collider && client.Sync && client.Sync.ThrowMissile(missile, direction.normalized)) return;
        original(owner, missile, collider, direction, mirror);
    }

    private delegate void AdvanceHook(Action<Bridge, HeroController, Vector2, float> original,
        Bridge owner, HeroController hero, Vector2 before, float dt);
    private void Advance(Action<Bridge, HeroController, Vector2, float> original,
        Bridge owner, HeroController hero, Vector2 before, float dt)
    {
        if (client.Connected && client.Sync && client.Sync.HoldAim(hero, dt)) return;
        original(owner, hero, before, dt);
    }

    private delegate void ShotTickHook(Action<Bridge, object, float> original, Bridge owner, object shot, float dt);
    private void ShotTick(Action<Bridge, object, float> original, Bridge owner, object shot, float dt)
    {
        if (client.Sync && client.Sync.HeldBomb == shot) return;
        original(owner, shot, dt);
    }

    private static readonly Type RemoteAttack = typeof(ClientAddon).Assembly.GetType("Hkmp.Animation.RemoteNail", true);

    private static void OnEnemyHit(On.HealthManager.orig_Hit original, HealthManager target, HitInstance hit)
    {
        // EasyHKMP replays a peer's hit directly on HealthManager. The sleeping boss also needs
        // the encounter event that Ori normally sends before invoking HitTaker on the local player.
        if (target && hit.DamageDealt > 0 && target.name == "Giant Fly" &&
            target.gameObject.scene.name == "Crossroads_04" && hit.Source &&
            hit.Source.GetComponentInParent(RemoteAttack))
        {
            var controller = FSMUtility.LocateFSM(target.gameObject, "Big Fly Control");
            if (controller && controller.ActiveStateName == "Sleep") controller.SendEvent("TAKE DAMAGE");
        }
        original(target, hit);
    }

    private static void ReleaseCamera(On.CameraController.orig_ReleaseLock original, CameraController camera, CameraLockArea area)
    {
        // Trigger exits can arrive after the camera has been destroyed during shutdown.
        if (camera) original(camera, area);
    }

    private delegate void SetModeHook(Action<object, SaveMode> original, object settings, SaveMode requested);
    private static void SetMode(Action<object, SaveMode> original, object settings, SaveMode requested)
    {
        // Preserve the host's enemy choice while keeping personal profiles in every case.
        original(settings, requested switch
        {
            SaveMode.SharedWorld => SaveMode.OwnFilesSharedEnemies,
            SaveMode.SharedWorldOwnEnemies => SaveMode.OwnFiles,
            SaveMode.SharedWorldOwnBosses => SaveMode.OwnFilesOwnBosses,
            _ => requested
        });
    }

    private delegate bool OwnHitHook(Func<GameObject, AttackTypes, bool> original, GameObject source, AttackTypes type);
    private static bool IsOwnHit(Func<GameObject, AttackTypes, bool> original, GameObject source, AttackTypes type)
    {
        if (original(source, type)) return true;
        // Ori's melee colliders belong to its local Bridge, outside the tagged Player hierarchy.
        // Only claim these two sources. EasyHKMP still checks evasion, authority and duplicate hits.
        if (!source || type != AttackTypes.Nail || !source.transform.parent) return false;
        var owner = source.transform.parent.GetComponent<Bridge>();
        return owner && (ReferenceEquals(source, Blade.GetValue(owner)) || ReferenceEquals(source, Power.GetValue(owner)));
    }

    private static readonly FieldInfo Blade = Access.Field(typeof(Bridge), "bladeSource");
    private static readonly FieldInfo Power = Access.Field(typeof(Bridge), "powerSource");
    private static readonly FieldInfo Clock = Access.Field(typeof(Bridge), "clock138");

    private delegate void FreezeHook(Action<Bridge> original, Bridge owner);
    private void FreezeClock(Action<Bridge> original, Bridge owner)
    {
        original(owner);
        // Keep Ori's wheel/aim state and input capture. Release only its own time factor.
        if (!client.Connected || Clock.GetValue(owner) is not TimeManager.TimeControlInstance factor) return;
        Clock.SetValue(owner, null);
        factor.Release();
        if (client.Sync) client.Sync.GrabMissile();
    }

    private delegate void HitPauseHook(Action<Bridge, float> original, Bridge owner, float seconds);
    private void HitPause(Action<Bridge, float> original, Bridge owner, float seconds)
    {
        if (!client.Connected) original(owner, seconds);
    }
}

internal static class Access
{
    private const BindingFlags Members = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    internal static FieldInfo Field(Type type, string name) =>
        type.GetField(name, Members) ?? throw new MissingFieldException(type.FullName, name);

    internal static MethodInfo Method(Type type, string name) =>
        type.GetMethod(name, Members) ?? throw new MissingMethodException(type.FullName, name);

    internal static T Bind<T>(object instance, string method) where T : Delegate =>
        (T)Method(instance.GetType(), method).CreateDelegate(typeof(T), instance);
}
