using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using OriHall;
using UnityEngine;
using Object = UnityEngine.Object;

namespace OriLink;

// The version-pinned mod exposes its Bridge but keeps the presentation objects internal.
// All member names below belong to OriInHallownest 0.9.25.
internal static class OriAdapter
{
    internal static readonly Type Rig = typeof(Bridge).Assembly.GetType("OriHall.OriRig", true);
    internal static readonly Type Stage = typeof(Bridge).Assembly.GetType("OriHall.Stage", true);
    internal static readonly Type Sword = typeof(Bridge).Assembly.GetType("OriHall.SpiritBlade", true);
    internal static readonly Type Gear = typeof(Bridge).Assembly.GetType("OriHall.Gear", true);
    internal static readonly FieldInfo Screen = Access.Field(Stage, "screen");
    internal static readonly float Scale = (float)Access.Field(typeof(Bridge), "Scale").GetRawConstantValue();
    internal const float PanelCenter = 0.95f;

    private static readonly FieldInfo LocalRig = Access.Field(typeof(Bridge), "rig");
    private static readonly FieldInfo LocalStage = Access.Field(typeof(Bridge), "stage3D");
    private static readonly FieldInfo LocalBlade = Access.Field(typeof(Bridge), "blade");
    private static readonly FieldInfo LocalGear = Access.Field(typeof(Bridge), "gear");
    private static readonly FieldInfo GearVisible = Access.Field(typeof(Bridge), "gearVisible");
    private static readonly FieldInfo GearIndex = Access.Field(typeof(Bridge), "toolIndex");
    private static readonly FieldInfo GearKey = Access.Field(typeof(Bridge), "tool");
    private static readonly FieldInfo GearTime = Access.Field(typeof(Bridge), "toolTime");
    private static readonly FieldInfo GearFade = Access.Field(typeof(Bridge), "gearFade");
    private static readonly FieldInfo Leaf = Access.Field(typeof(Bridge), "liveLeaf");
    private static readonly FieldInfo BladeVisible = Access.Field(Sword, "Visible");
    private static readonly FieldInfo Loop = Access.Field(Rig, "lastLoop134");
    private static readonly FieldInfo Rate = Access.Field(Rig, "lastRate134");
    private static readonly FieldInfo Facing = Access.Field(Rig, "facing");
    private static readonly PropertyInfo Key = Rig.GetProperty("Current");
    private static readonly PropertyInfo Age = Rig.GetProperty("Age");
    private static string[] clips;
    private static string[][] gearClips;

    internal static string ClipName(ushort index) => clips != null && index < clips.Length ? clips[index] : null;

    internal static string GearName(Motion motion)
    {
        if (!motion.HasGear || gearClips == null) return null;
        var names = gearClips[motion.GearIndex];
        return motion.GearClip < names.Length ? names[motion.GearClip] : null;
    }

    private static string[] Catalog(object instance)
    {
        var catalog = (IDictionary)Access.Field(instance.GetType(), "clips").GetValue(instance);
        return catalog.Keys.Cast<string>().OrderBy(key => key, StringComparer.Ordinal).ToArray();
    }

    internal static Motion Capture(Bridge bridge, HeroController hero)
    {
        var result = new Motion();
        if (!bridge || !bridge.isActiveAndEnabled || !hero || !hero.gameObject.activeInHierarchy) return result;
        var stage = LocalStage.GetValue(bridge);
        var rig = LocalRig.GetValue(bridge);
        if (stage == null || rig == null || Screen.GetValue(stage) is not MeshRenderer screen ||
            !screen || !screen.enabled || !screen.gameObject.activeInHierarchy) return result;

        // Every peer has the same installation. Use its ordered clip keys as a compact lookup table.
        clips ??= Catalog(rig);
        if (gearClips == null && LocalGear.GetValue(bridge) is object[] gear)
            gearClips = gear.Select(Catalog).ToArray();
        int index = Array.BinarySearch(clips, (string)Key.GetValue(rig), StringComparer.Ordinal);
        if (index < 0) return result;
        var delta = screen.transform.position - hero.transform.position;
        result.X = delta.x;
        result.Y = delta.y - PanelCenter;
        result.Clip = (ushort)index;
        result.Age = (float)Age.GetValue(rig);
        result.Rate = Mathf.Clamp((float)Rate.GetValue(rig) * Time.timeScale, 0, 16);
        result.Flags = ViewFlags.Visible;
        if ((bool)Facing.GetValue(rig)) result.Flags |= ViewFlags.Right;
        if ((bool)Loop.GetValue(rig)) result.Flags |= ViewFlags.Loop;
        if ((int)Leaf.GetValue(bridge) != 0) result.Flags |= ViewFlags.Gliding;
        var blade = LocalBlade.GetValue(bridge);
        if (blade != null && (bool)BladeVisible.GetValue(blade)) result.Flags |= ViewFlags.Blade;
        if (gearClips != null && (bool)GearVisible.GetValue(bridge))
        {
            int slot = (int)GearIndex.GetValue(bridge);
            int clip = Array.BinarySearch(gearClips[slot], (string)GearKey.GetValue(bridge), StringComparer.Ordinal);
            if (clip >= 0)
            {
                result.Flags |= ViewFlags.Gear;
                result.GearIndex = (byte)slot;
                result.GearClip = (ushort)clip;
                result.GearTime = (float)GearTime.GetValue(bridge);
                result.GearOpacity = (byte)Mathf.RoundToInt(Mathf.Clamp01((float)GearFade.GetValue(bridge)) * 255);
                result.Grounded = hero.cState.onGround;
            }
        }
        var tint = screen.sharedMaterial.color;
        result.Tint = Pack(tint.r) | (Pack(tint.g) << 8) | (Pack(tint.b) << 16) | (Pack(tint.a) << 24);
        return result.Valid ? result : new Motion();
    }

    private static uint Pack(float value) => (uint)Mathf.Clamp(Mathf.RoundToInt(value * 127), 0, 255);

    internal static Color Unpack(uint tint) => new((tint & 255) / 127f, ((tint >> 8) & 255) / 127f,
        ((tint >> 16) & 255) / 127f, (tint >> 24) / 127f);
}

// Use the installed mod's own display-only fallback renderer. No HeroController, input, hitbox or save hooks on peers.
internal sealed class PeerView : IDisposable
{
    private const int PortraitLayer = 30;
    private static readonly MethodInfo Draw = Access.Method(OriAdapter.Rig, "Draw");
    private readonly GameObject root;
    private readonly object rig, stage, sword, leaf;
    private readonly object[] gear;
    private delegate bool ShowGear(Transform hand, string clip, float time, Vector3 origin,
        Vector3 feet, float opacity, bool floor, out Vector2 tip, bool native);
    private readonly ShowGear[] showGear = new ShowGear[2];
    private readonly MeshRenderer[] gearViews = new MeshRenderer[2];
    private readonly Func<Transform> hand;
    private readonly Func<Vector3> palm;
    private readonly Action hideRig, hideBlade, hideLeaf;
    private readonly Action<Transform, Vector3, string, float, bool, int, Vector3, Vector3, bool, Vector2, float> renderBlade;
    private readonly Action<Vector3, Renderer, bool, Vector3, RenderTexture, float> show;
    private readonly Func<Vector3, Vector3> modelOrigin;
    private readonly MeshRenderer screen;
    private MeshRenderer hidden;
    private bool previousVisibility;

    internal PeerView(Bridge bridge, int layer)
    {
        root = new GameObject("OriLink peer view");
        Object.DontDestroyOnLoad(root);
        try
        {
            stage = Activator.CreateInstance(OriAdapter.Stage, root.transform, layer);
            screen = (MeshRenderer)OriAdapter.Screen.GetValue(stage);
            var camera = (Camera)Access.Field(OriAdapter.Stage, "lens").GetValue(stage);
            camera.cullingMask = 1 << PortraitLayer;
            rig = Activator.CreateInstance(OriAdapter.Rig, root.transform, PortraitLayer, false);
            leaf = Activator.CreateInstance(OriAdapter.Rig, root.transform, PortraitLayer, true);
            sword = Activator.CreateInstance(OriAdapter.Sword, root.transform, PortraitLayer);
            gear = (object[])Access.Method(OriAdapter.Gear, "Load").Invoke(null, new object[] { root.transform, PortraitLayer });
            var icons = (Texture2D[])Access.Field(typeof(Bridge), "icons").GetValue(bridge);
            for (int i = 0; i < gear.Length; i++)
            {
                // Borrow the same local textures as Bridge.LoadKit. Gear owns its own mutable mesh.
                Access.Bind<Action<Texture2D>>(gear[i], "Texture")(icons[21 + i]);
                showGear[i] = Access.Bind<ShowGear>(gear[i], "Show");
                gearViews[i] = (MeshRenderer)Access.Field(OriAdapter.Gear, "view").GetValue(gear[i]);
            }
            hand = Access.Bind<Func<Transform>>(rig, "get_Hand");
            palm = Access.Bind<Func<Vector3>>(rig, "get_Palm");
            hideRig = Access.Bind<Action>(rig, "Hide");
            hideLeaf = Access.Bind<Action>(leaf, "Hide");
            hideBlade = Access.Bind<Action>(sword, "Hide");
            renderBlade = Access.Bind<Action<Transform, Vector3, string, float, bool, int, Vector3, Vector3, bool, Vector2, float>>(sword, "Render");
            show = Access.Bind<Action<Vector3, Renderer, bool, Vector3, RenderTexture, float>>(stage, "Show");
            modelOrigin = Access.Bind<Func<Vector3, Vector3>>(stage, "ModelOrigin");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Present(MeshRenderer target, Motion motion, string key, float elapsed)
    {
        if (hidden != target) Hide();
        var foot = target.transform.position + new Vector3(motion.X, motion.Y, 0);
        var origin = modelOrigin(foot);
        bool right = (motion.Flags & ViewFlags.Right) != 0;
        bool loop = (motion.Flags & ViewFlags.Loop) != 0;
        float time = motion.Age + Mathf.Min(elapsed, 0.10f) * motion.Rate;
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        void Sample(object instance, object driver) => Draw.Invoke(instance, new object[] {
            key, motion.Rate, loop, dt, origin, OriAdapter.Scale, right, target, false,
            driver, time, null, 0f, 0f, 0f
        });
        try
        {
            Sample(rig, null);
            if ((motion.Flags & ViewFlags.Gliding) != 0) Sample(leaf, rig);
            if ((motion.Flags & ViewFlags.Blade) != 0)
                renderBlade(hand(), palm(), key, time * 60, true, right ? 1 : -1, origin, foot, false, Vector2.zero, 0);
            var tool = OriAdapter.GearName(motion);
            if (tool != null)
                showGear[motion.GearIndex](hand(), tool, motion.GearTime, origin, foot,
                    motion.GearOpacity / 255f, motion.GearIndex == 0 && motion.Grounded, out _, false);
            show(foot, target, false, Vector3.zero, null, 1);
            screen.sharedMaterial.color = OriAdapter.Unpack(motion.Tint);
        }
        finally
        {
            // Only the current peer may be in the offscreen camera's view during its synchronous render.
            hideBlade();
            foreach (var view in gearViews) view.enabled = false;
            hideLeaf();
            hideRig();
        }
        if (!hidden)
        {
            hidden = target;
            previousVisibility = target.forceRenderingOff;
        }
        target.forceRenderingOff = true;
    }

    internal void Hide()
    {
        if (screen) screen.enabled = false;
        if (hidden) hidden.forceRenderingOff = previousVisibility;
        hidden = null;
    }

    public void Dispose()
    {
        Hide();
        if (!root) return;
        foreach (var camera in root.GetComponentsInChildren<Camera>(true))
        {
            var texture = camera.targetTexture;
            camera.targetTexture = null;
            if (texture) texture.Release();
        }
        // These instances, including their native Unity resources, belong exclusively to our view.
        foreach (var part in new[] { rig, leaf, stage, sword }.Concat(gear ?? Array.Empty<object>()))
        {
            if (part == null) continue;
            foreach (var field in part.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
                if (field.GetValue(part) is Mesh or Material or Texture)
                    Object.Destroy((Object)field.GetValue(part));
        }
        Object.Destroy(root);
    }
}
