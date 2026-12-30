using System;
using System.Collections;
using System.Reflection;
using Hkmp.Api.Client;
using OriHall;
using UnityEngine;
using Scenes = UnityEngine.SceneManagement.SceneManager;

namespace OriLink;

internal sealed partial class MotionSync
{
    private const float RescueWindow = 15f;
    private const float HoldTime = 1.5f;
    private const float Reach = 3.2f;
    private const int Terrain = 1 << 8;
    private static readonly FieldInfo Ready = Access.Field(typeof(Bridge), "ready");
    private static readonly FieldInfo OriEnabled = Access.Field(typeof(Bridge), "enabledOri");
    private static readonly FieldInfo HudFont = Access.Field(typeof(Bridge), "language");
    private static readonly FieldInfo ExtraSpent = Access.Field(typeof(Bridge), "bonusSpent");
    private Func<int> extraCells, maxLife;
    private Func<bool> blueOnly;
    private Func<KeyCode, bool, bool> rescueKey;
    private Action clearSkills, resetMotor, resetLife;
    private HeroController downedHero;
    private RescueOffer localOffer;
    private ushort rescueToken;
    private bool rescued;
    private RescueOffer selected;
    private ushort selectedPlayer;
    private float heldTime, nextRescue;
    private GUIStyle rescueStyle;
    private bool handlingHazard;

    private sealed class RescueOffer
    {
        internal ushort Token;
        internal Vector2 Position;
        internal float Until;
    }

    private void BindRescue()
    {
        rescueKey = Access.Bind<Func<KeyCode, bool, bool>>(bridge, "Action93");
        clearSkills = Access.Bind<Action>(bridge, "ClearWorld");
        resetMotor = Access.Bind<Action>(bridge, "ResetMotor");
        resetLife = Access.Bind<Action>(bridge, "ResetLife99");
        extraCells = Access.Bind<Func<int>>(bridge, "get_Extra83");
        maxLife = Access.Bind<Func<int>>(bridge, "get_MaxLife");
        blueOnly = Access.Bind<Func<bool>>(bridge, "get_Joni83");
    }

    internal bool IsDowned(HeroController hero) => localOffer != null && downedHero == hero;

    internal void TakeDamage(On.HeroController.orig_TakeDamage original, HeroController hero, GameObject source,
        GlobalEnums.CollisionSide side, int amount, int hazard)
    {
        if (IsDowned(hero)) return;
        bool previous = handlingHazard;
        handlingHazard = hazard != 1 || amount >= 100;
        try { original(hero, source, side, amount, hazard); }
        finally { handlingHazard = previous; }
    }

    private static bool TryFindGround(HeroController hero, out Vector2 position)
    {
        position = hero.transform.position;
        var hull = hero.GetComponent<Collider2D>();
        if (!hull || !hull.enabled) return false;
        var ground = Physics2D.Raycast(hull.bounds.center, Vector2.down, 10, Terrain);
        if (!ground || ground.collider.isTrigger || ground.normal.y < .65f ||
            ground.collider.GetComponentInParent<DamageHero>() || ground.collider.GetComponentInParent<RuinsLift>()) return false;
        if (hero.cState.onGround) return true;
        position.y += ground.point.y - hull.bounds.min.y + .025f;
        return true;
    }

    private void Revive(HeroController hero, PlayerData pd)
    {
        resetLife();
        int restored = Mathf.Min(2, maxLife());
        pd.health = blueOnly() ? 1 : Mathf.Min(pd.maxHealth, restored);
        int bonus = extraCells();
        pd.healthBlue = Mathf.Max(0, restored - pd.health - bonus);
        ExtraSpent.SetValue(bridge, Mathf.Max(0, pd.health + bonus - restored));
        resetMotor();
        Access.Bind<Action<float>>(hero, "StartInvulnerable")(2f);
        Debug.Log("[OriLink] Revived by teammate");
    }

    private bool RescueAvailable(HeroController hero)
    {
        var gm = GameManager.instance;
        var pd = PlayerData.instance;
        if (!api.NetClient.IsConnected || !gm || !hero || hero != HeroController.SilentInstance ||
            pd == null || pd.permadeathMode != 0 || gm.IsInSceneTransition ||
            gm.gameState != GlobalEnums.GameState.PLAYING || BossSceneController.IsBossScene ||
            !(bool)Ready.GetValue(bridge) || !(bool)OriEnabled.GetValue(bridge)) return false;
        var map = gm.GetCurrentMapZone();
        string room = Scenes.GetActiveScene().name;
        return map is not ("DREAM_WORLD" or "GODS_GLORY") &&
            !room.StartsWith("Room_Colosseum", StringComparison.Ordinal) &&
            !room.StartsWith("White_Palace", StringComparison.Ordinal);
    }

    private bool HasRescuer()
    {
        foreach (var p in api.ClientManager.Players)
        {
            if (!p.IsInLocalScene || !p.PlayerObject || !p.PlayerObject.activeInHierarchy) continue;
            if (!peers.TryGetValue(p.Id, out var peer) || peer.Rescue == null || Time.unscaledTime >= peer.Rescue.Until)
                return true;
        }
        return false;
    }

    internal IEnumerator DeathOrRescue(On.HeroController.orig_Die original, HeroController hero)
    {
        if (IsDowned(hero)) yield break;
        if (!handlingHazard && RescueAvailable(hero) && HasRescuer() && !hero.cState.dead && !hero.cState.hazardDeath &&
            !hero.controlReqlinquished && !hero.inAcid && PlayerData.instance.health <= 0)
        {
            if (TryFindGround(hero, out var position) && hero.TryGetComponent<Rigidbody2D>(out var body))
            {
                var scene = Scenes.GetActiveScene();
                var pd = PlayerData.instance;
                bool pause = pd.disablePause;
                var constraints = body.constraints;
                localOffer = new RescueOffer
                {
                    Token = ++rescueToken, Position = position,
                    Until = Time.unscaledTime + RescueWindow
                };
                downedHero = hero;
                rescued = false;
                float noPartnerSince = -1;
                bool sameRoom = true;
                try
                {
                    hero.RelinquishControl();
                    pd.disablePause = true;
                    body.linearVelocity = Vector2.zero;
                    body.position = position;
                    body.constraints |= RigidbodyConstraints2D.FreezePosition;
                    clearSkills();
                    SendAction(new RoomAction { Kind = RoomActionKind.Downed, Token = localOffer.Token, Position = position });
                    Debug.Log("[OriLink] Player downed");
                    while (hero && sameRoom && api.NetClient.IsConnected && !rescued && Time.unscaledTime < localOffer.Until)
                    {
                        if (HasRescuer()) noPartnerSince = -1;
                        else if (noPartnerSince < 0) noPartnerSince = Time.unscaledTime;
                        else if (Time.unscaledTime - noPartnerSince >= 0.65f) break;
                        yield return null;
                        sameRoom = Scenes.GetActiveScene() == scene;
                    }
                }
                finally
                {
                    if (sameRoom && Scenes.GetActiveScene() == scene)
                        SendAction(new RoomAction { Kind = RoomActionKind.RescueEnded, Token = localOffer.Token });
                    localOffer = null;
                    downedHero = null;
                    if (body) body.constraints = constraints;
                    pd.disablePause = pause;
                    if (hero && Scenes.GetActiveScene() == scene && !hero.cState.transitioning) hero.RegainControl();
                }
                if (!hero || Scenes.GetActiveScene() != scene || hero.cState.transitioning) yield break;
                if (rescued)
                {
                    Revive(hero, pd);
                    yield break;
                }
                Debug.Log("[OriLink] Rescue expired; normal respawn");
            }
        }
        var death = original(hero);
        while (death.MoveNext()) yield return death.Current;
    }

    private void ReceiveRescue(RoomAction action, Peer peer, IClientPlayer player)
    {
        switch (action.Kind)
        {
            case RoomActionKind.Downed:
                if (peer.Rescue == null || unchecked((short)(action.Token - peer.Rescue.Token)) > 0)
                    peer.Rescue = new RescueOffer { Token = action.Token, Position = action.Position,
                        Until = Time.unscaledTime + RescueWindow };
                break;
            case RoomActionKind.RescueEnded:
                if (peer.Rescue == null || unchecked((short)(action.Token - peer.Rescue.Token)) >= 0)
                    peer.Rescue = new RescueOffer { Token = action.Token };
                break;
            case RoomActionKind.Rescue:
                if (localOffer == null || localOffer.Token != action.Token || Time.unscaledTime >= localOffer.Until ||
                    localOffer.Until - Time.unscaledTime > RescueWindow - HoldTime + .15f ||
                    !player.PlayerObject || !player.PlayerObject.activeInHierarchy ||
                    (peer.Rescue != null && Time.unscaledTime < peer.Rescue.Until)) break;
                var pos = (Vector2)player.PlayerObject.transform.position;
                if ((pos - action.Position).sqrMagnitude <= 2.5f * 2.5f && WithinReach(pos, localOffer.Position, 0.7f)) rescued = true;
                break;
        }
    }

    private static bool WithinReach(Vector2 from, Vector2 to, float tolerance = 0) =>
        (from - to).sqrMagnitude <= (Reach + tolerance) * (Reach + tolerance) &&
        !Physics2D.Linecast(from, to, Terrain).collider;

    private void ClearRescueSelection()
    {
        selected = null;
        heldTime = 0;
        nextRescue = 0;
    }

    private void TickRescue()
    {
        var hero = HeroController.SilentInstance;
        if (localOffer != null || peers.Count == 0 || !RescueAvailable(hero) || PlayerData.instance.health <= 0 ||
            !bridge.Usable(hero) || aiming())
        {
            ClearRescueSelection();
            return;
        }
        var pos = (Vector2)hero.transform.position;
        RescueOffer nearest = null;
        ushort id = 0;
        float best = Reach * Reach;
        float now = Time.unscaledTime;
        foreach (var pair in peers)
        {
            var offer = pair.Value.Rescue;
            if (offer == null || offer.Until <= now) continue;
            float distance = (pos - offer.Position).sqrMagnitude;
            if (distance > best || !WithinReach(pos, offer.Position)) continue;
            (nearest, id, best) = (offer, pair.Key, distance);
        }
        bool holding = nearest != null && (rescueKey(KeyCode.F1, false) || rescueKey(KeyCode.S, false));
        if (nearest != selected || !holding) heldTime = 0;
        (selected, selectedPlayer) = (nearest, id);
        if (!holding || now < nextRescue) return;
        heldTime += Mathf.Min(0.1f, Time.unscaledDeltaTime);
        if (heldTime < HoldTime) return;
        SendAction(new RoomAction { Kind = RoomActionKind.Rescue, Target = selectedPlayer,
            Token = selected.Token, Position = pos });
        nextRescue = now + 0.75f;
        heldTime = HoldTime;
    }

    private void OnGUI()
    {
        if (api == null || !api.NetClient.IsConnected || Event.current.type != EventType.Repaint) return;
        var f = (Font)HudFont.GetValue(bridge);
        if (!f) return;
        rescueStyle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, font = f };
        rescueStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(Screen.height * 0.029f), 14, 36);
        float now = Time.unscaledTime;
        if (localOffer != null)
        {
            int remaining = Mathf.CeilToInt(Mathf.Max(0, localOffer.Until - now));
            DrawNotice(new Vector2(Screen.width / 2f, Screen.height * .76f), $"倒地 · 等待队友救援  {remaining:00}s");
            return;
        }
        var cam = GameCameras.instance ? GameCameras.instance.cameraController?.cam : null;
        if (!cam) return;
        foreach (var peer in peers.Values)
        {
            var offer = peer.Rescue;
            if (offer == null || offer.Until <= now) continue;
            var pt = cam.WorldToScreenPoint(new Vector3(offer.Position.x, offer.Position.y + 2.4f, 0));
            if (pt.z <= 0 || pt.x < 0 || pt.x > Screen.width || pt.y < 0 || pt.y > Screen.height) continue;
            string label = offer == selected ? (heldTime > 0 ? $"救援中  {Mathf.RoundToInt(100 * heldTime / HoldTime):0}%" : "按住下方向或 F1 救援") : "队友倒地";
            DrawNotice(new Vector2(pt.x, Screen.height - pt.y), label);
        }
    }

    private void DrawNotice(Vector2 center, string label)
    {
        var size = rescueStyle.CalcSize(new GUIContent(label));
        var box = new Rect(center.x - (size.x + 26) / 2, center.y - (size.y + 11) / 2, size.x + 26, size.y + 11);
        var previous = GUI.color;
        GUI.color = new Color(.025f, .07f, .09f, .85f);
        GUI.DrawTexture(box, Texture2D.whiteTexture);
        GUI.color = new Color(.77f, .97f, 1);
        GUI.Label(box, label, rescueStyle);
        GUI.color = previous;
    }
}
