using System;
using System.IO;
using Hkmp.Networking.Packet;
using UnityEngine;
using Scenes = UnityEngine.SceneManagement.SceneManager;

namespace OriLink;

// Ori 0.9.25 composes melee, ranged and spell emitters in MoonSurface.Draw. Sample only
// these visual records, before the local weapon mesh, portrait and UI are exported.
internal sealed class EffectFrame : RoomPacket
{
    private const int Limit = 14;
    private const int First = 2, Stride = 13, End = First + 72 * Stride;
    private const int PathBase = End + 2 + 564 * 2, PathSize = 50;
    private const int LastBomb = 5, LastFlight = 24;
    private const float Brightness = 0.55f;
    private Emitter[] emitters;
    private int count;
    private float blendDuration;

    // The renderer treats hammer and chakram ribbon vertices as one continuous strip per
    // weapon. Keep those local so simultaneous attacks never draw a line between players.
    private static bool Known(int root) => root is
        5006 or 6972 or 3585 or 3519 or 3518 or 6030 or 6026 or 2492 or 2565 or 2271 or
        3506 or 3577 or 4477 or 3711 or 3712 or 3412 or 3578 or 3566 or 4478 or 4532 or 6694 or 3447 or 4901 or
        2765 or 2477 or 7136 or 4991 or 7424 or 3692 or 7568 or 2171 or 2729 or 2652 or
        6344 or 3475 or 7515 or 6028 or 6031 or 3490 or 5207 or 3550 or 4107 or 3450 or 3489 or 3491 or
        2660 or 5666 or 2345 or 2413 or 6231 or 5762 or 3028 or 3023 or 7074 or 2649 or
        4579 or 7465 or 3463 or 3464 or 7226 or 6950 or 2460 or 2596 or 3025 or 2612 or
        4489 or 3610 or 5418 or 5636 or 4598 or 6238 or 6637 or 6881 or 5776;

    private struct Emitter
    {
        internal ushort Root;
        internal Vector2 Position, Previous;
        internal float Age, Size, Stretch, Angle, Opacity, Speed, Gravity, Floor;
        internal byte Variant;
        internal short[] Path;

        internal bool Bomb => Root is 2345 or 2413 or 6231;
        internal bool Flight => Root is 2460 or 7515;
        internal bool Valid => Known(Root) && Math.Abs(Position.x) <= 4096 && Math.Abs(Position.y) <= 4096 &&
            Age >= 0 && Age < 64 && Size > 0 && Size <= 12 && Math.Abs(Stretch) <= 24 &&
            Math.Abs(Angle) <= 3.142f && Opacity > 0 && Opacity <= 1 && Variant < 4 &&
            Math.Abs(Speed) <= 240 && Math.Abs(Gravity) <= 240;

        // Paths are offsets from the head. Six knots cover Ori's 24 intervals of 1/75 s.
        internal void SamplePath(float[] data, int slot)
        {
            if (slot < 1 || slot > LastFlight || (slot <= LastBomb ? !Bomb : !Flight)) return;
            int start = PathBase + (slot - 1) * PathSize;
            Path = new short[12];
            for (int j = 0; j < Path.Length; j++)
            {
                float offset = data[start + (j / 2 + 1) * 8 + j % 2];
                Path[j] = (short)Mathf.RoundToInt(Mathf.Clamp(offset, -64, 64) * 256);
            }
        }

        internal int RestorePath(float[] data, ref int occupied)
        {
            if (!Bomb && !Flight) return Variant;
            if (Path == null) return 0;
            // Allocate from the top of the appropriate bank without touching local shots.
            int slot = Bomb ? LastBomb : LastFlight;
            int min = Bomb ? 1 : LastBomb + 1;
            while (slot >= min && (occupied & (1 << slot)) != 0) slot--;
            if (slot < min) return 0;
            occupied |= 1 << slot;
            int start = PathBase + (slot - 1) * PathSize;
            data[start] = data[start + 1] = 0;
            for (int j = 0; j < Path.Length; j += 2)
            {
                for (int step = 1; step <= 4; step++)
                {
                    float t = step * 0.25f;
                    data[start + step * 2] = Mathf.Lerp(data[start], Path[j] / 256f, t);
                    data[start + step * 2 + 1] = Mathf.Lerp(data[start + 1], Path[j + 1] / 256f, t);
                }
                start += 8;
            }
            return slot;
        }

        internal void Write(IPacket packet)
        {
            packet.Write(Root);
            packet.Write(Position.x);
            packet.Write(Position.y);
            packet.Write((ushort)Math.Round(Age * 1000));
            packet.Write((ushort)Math.Round(Size * 2048));
            packet.Write((short)Math.Round(Stretch * 1024));
            packet.Write((short)Math.Round(Angle * 10000));
            packet.Write((byte)Math.Round(Opacity * 255));
            // EasyHKMP easy22's signed-byte writer emits two bytes. Encode floor depth as a byte.
            packet.Write(Floor <= -100 ? byte.MaxValue : (byte)Math.Round(-Floor * 100));
            packet.Write((short)Math.Round(Speed * 128));
            packet.Write((short)Math.Round(Gravity * 128));
            packet.Write(Variant);
            if (Bomb || Flight)
            {
                packet.Write(Path != null);
                if (Path != null) foreach (short value in Path) packet.Write(value);
            }
        }

        internal void Read(IPacket packet)
        {
            Root = packet.ReadUShort();
            Position = Previous = new Vector2(packet.ReadFloat(), packet.ReadFloat());
            Age = packet.ReadUShort() / 1000f;
            Size = packet.ReadUShort() / 2048f;
            Stretch = packet.ReadShort() / 1024f;
            Angle = packet.ReadShort() / 10000f;
            Opacity = packet.ReadByte() / 255f;
            var depth = packet.ReadByte();
            Floor = depth == byte.MaxValue ? -1000f : -depth / 100f;
            Speed = packet.ReadShort() / 128f;
            Gravity = packet.ReadShort() / 128f;
            Variant = packet.ReadByte();
            if ((Bomb || Flight) && packet.ReadBool())
            {
                Path = new short[12];
                for (int j = 0; j < Path.Length; j++) Path[j] = packet.ReadShort();
            }
        }
    }

    internal bool Empty => count == 0;
    internal override bool Valid
    {
        get
        {
            for (int j = 0; j < count; j++) if (!emitters[j].Valid) return false;
            return true;
        }
    }

    protected override void WriteBody(IPacket packet)
    {
        packet.Write((byte)count);
        for (int j = 0; j < count; j++) emitters[j].Write(packet);
    }

    protected override void ReadBody(IPacket packet)
    {
        count = packet.ReadByte();
        if (count > Limit) throw new InvalidDataException("Too many OriLink emitters");
        emitters = new Emitter[count];
        for (int j = 0; j < count; j++) emitters[j].Read(packet);
    }

    internal void Capture(float[] data, int end, Vector2 feet)
    {
        // New impacts and moving projectiles follow the older particles in the source queue.
        for (int i = end - Stride; i >= First && count < Limit; i -= Stride)
        {
            int root = (int)data[i];
            if (!Known(root) || data[i + 9] < 0.01f || data[i + 4] < 0.001f) continue;
            if (root == 2660 && data[i + 4] < 1f) continue; // local grenade aiming dots
            var item = new Emitter
            {
                Root = (ushort)root, Age = data[i + 1], Position = feet + new Vector2(data[i + 2], data[i + 3]),
                Size = data[i + 4], Stretch = data[i + 5], Floor = data[i + 7], Opacity = data[i + 9],
                Angle = Mathf.DeltaAngle(0, data[i + 10] * Mathf.Rad2Deg) * Mathf.Deg2Rad,
                Speed = data[i + 11], Gravity = data[i + 12]
            };
            if (item.Bomb || item.Flight) item.SamplePath(data, (int)data[i + 6]);
            else item.Variant = (byte)data[i + 6];
            if (!item.Valid) continue;
            emitters ??= new Emitter[Math.Min(Limit, (end - First) / Stride)];
            emitters[count++] = item;
        }
    }

    internal void BlendFrom(EffectFrame last, float interval)
    {
        if (last == null || interval <= 0 || interval > 0.10f) return;
        blendDuration = Mathf.Min(interval, 0.05f);
        for (int j = 0; j < count; j++)
        {
            ref var current = ref emitters[j];
            if (current.Root is not (3475 or 7515 or 3450 or 4107 or 2460 or 4579 or 2345 or 2413 or 6231)) continue;
            if (j >= last.count || last.emitters[j].Root != current.Root) continue;
            var before = last.emitters[j].Position;
            if ((before - current.Position).sqrMagnitude < 36f) current.Previous = before;
        }
    }

    internal static int LocalPaths(float[] data, int end)
    {
        int occupied = 0;
        for (int i = First; i < end; i += Stride)
            if ((int)data[i] is 2345 or 2413 or 6231 or 2460 or 7515) occupied |= 1 << (int)data[i + 6];
        return occupied;
    }

    internal int Append(float[] data, int index, Vector2 feet, float elapsed, ref int occupied)
    {
        float blend = blendDuration > 0 ? Mathf.Clamp01(elapsed / blendDuration) : 1;
        float fade = Brightness * Mathf.Clamp01((0.16f - elapsed) / 0.08f);
        // Keep a slot free for the local pickup/ability overlay inserted after AppendHammerTrace.
        for (int j = 0; j < count && index + 2 * Stride <= End; j++)
        {
            ref var item = ref emitters[j];
            var delta = Vector2.Lerp(item.Previous, item.Position, blend) - feet;
            if (Mathf.Abs(delta.x) > 26 || Mathf.Abs(delta.y) > 16) continue;
            int variant = item.RestorePath(data, ref occupied);
            if (item.Flight && variant == 0) continue;
            data[index++] = item.Root;
            data[index++] = item.Age;
            data[index++] = delta.x;
            data[index++] = delta.y;
            data[index++] = item.Size;
            data[index++] = item.Stretch;
            data[index++] = variant;
            data[index++] = item.Floor;
            data[index++] = 1000;
            data[index++] = item.Opacity * fade;
            data[index++] = item.Angle;
            data[index++] = item.Speed;
            data[index++] = item.Gravity;
        }
        return index;
    }
}

internal sealed partial class MotionSync
{
    private float nextEffects;
    private ushort effectSequence;
    private bool sendingEffects, effectsFailed;

    private void ResetEffects()
    {
        nextEffects = 0;
        sendingEffects = effectsFailed = false;
    }

    internal void ReceiveEffects(EffectFrame frame)
    {
        if (!TryPeer(frame, out var peer)) return;
        if (peer.Effects != null && !frame.NewerThan(peer.Effects.Sequence)) return;
        float now = Time.unscaledTime;
        frame.BlendFrom(peer.Effects, now - peer.EffectsReceived);
        peer.Effects = frame;
        peer.EffectsReceived = now;
    }

    internal int ComposeEffects(float[] data, int end, Vector2 feet)
    {
        if (effectsFailed || !api.NetClient.IsConnected || api.ClientManager.Players.Count == 0) return end;
        int index = end;
        try
        {
            var now = Time.unscaledTime;
            // Send before appending peers so their effects can never echo back as local attacks.
            if (now >= nextEffects && (end > 2 || sendingEffects))
            {
                var frame = new EffectFrame();
                frame.Capture(data, end, feet);
                if (!frame.Empty || sendingEffects)
                {
                    frame.Sequence = effectSequence++;
                    frame.Scene = Scenes.GetActiveScene().buildIndex;
                    sender.SendSingleData(Channel.Effects, frame);
                }
                sendingEffects = !frame.Empty;
                nextEffects = now + 0.030f;
            }
            int occupied = EffectFrame.LocalPaths(data, end);
            foreach (var peer in peers.Values)
            {
                float elapsed = now - peer.EffectsReceived;
                if (peer.Effects == null || peer.Effects.Empty || elapsed >= 0.16f) continue;
                index = peer.Effects.Append(data, index, feet, elapsed, ref occupied);
            }
        }
        catch (InvalidOperationException) when (!api.NetClient.IsConnected) { return end; }
        catch (Exception error)
        {
            // MoonSurface disables the entire local renderer on an escaping exception.
            effectsFailed = true;
            Debug.LogError("[OriLink] Peer effects unavailable: " + error);
            return end;
        }
        return index;
    }
}
