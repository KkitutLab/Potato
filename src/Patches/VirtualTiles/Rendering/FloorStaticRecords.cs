using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Potato;

// Floors that no event moves or recolours. They can fade, so only their opacity depends on time.
internal sealed partial class VirtualFloorStore
{
    // One flag per 256-tile leaf.
    internal bool[] FixedLeaves()
    {
        const int size = BoundsHierarchy.LeafSize;
        int count = (Count + size - 1) / size;
        var result = new bool[count];
        if (!applied || runs.Count == 0) return result;
        var cover = new int[count + 1];
        foreach (var d in descriptors)
        {
            int lo = Math.Max(0, d.Lo) / size, hi = Math.Min(Count - 1, d.Hi) / size;
            if (d.Hi < 0 || lo > hi) continue;
            cover[lo]++;
            cover[hi + 1]--;
        }
        int depth = 0, run = 0;
        for (int leaf = 0; leaf < count; leaf++)
        {
            depth += cover[leaf];
            int first = leaf * size, end = Math.Min(Count, first + size);
            while (run + 1 < runs.Count && runs[run + 1].First <= first) run++;
            bool ok = depth == 0;
            for (int r = run; ok && r < runs.Count && (r == run || runs[r].First < end); r++)
            {
                ref var a = ref runs[r];
                var anim = animations[a.Animation];
                ok = anim.In is TrackAnimationType.None or TrackAnimationType.Fade &&
                    anim.Out is TrackAnimationType2.None or TrackAnimationType2.Fade &&
                    float.IsFinite(a.Scale) && float.IsFinite(a.Length) && float.IsFinite(a.Width);
            }
            for (int i = first; ok && i < end; i++) ok = (flags[i] & (HasHold | HasTaps | Free | End)) == 0;
            result[leaf] = ok;
        }
        return result;
    }

    private readonly struct Shape : IEquatable<Shape>
    {
        private readonly int entry, exit, width, length, kind;

        internal unsafe Shape(float entry, float exit, float width, float length, bool mid, TrackStyle style)
        {
            (this.entry, this.exit, this.width, this.length) = (*(int*)&entry, *(int*)&exit, *(int*)&width, *(int*)&length);
            kind = (int)style * 2 + (mid ? 3 : 2); // Never the default value.
        }

        public bool Equals(Shape s) => entry == s.entry && exit == s.exit && width == s.width && length == s.length && kind == s.kind;
        public override bool Equals(object other) => other is Shape s && Equals(s);
        public override int GetHashCode() =>
            unchecked(((((entry * 397 ^ exit) * 397 ^ width) * 397 ^ length) * 397 ^ kind) * -1640531535);
    }

    // One floor for each distinct body shape, in track order.
    internal List<int> Shapes(int most)
    {
        const int size = 1 << 16;
        var chunks = new List<int>[(Count + size - 1) / size];
        var all = new HashSet<Shape>();
        var result = new List<int>();
        Shape At(int id, in Appearance a) =>
            new((float)entryAngle[id], (float)exitAngle[id], a.Width, a.Length, (flags[id] & Mid) != 0, paints[a.Paint].Style);
        Parallel.For(0, chunks.Length, chunk =>
        {
            var seen = new HashSet<Shape>();
            // Most floors repeat a recent shape.
            var last = new Shape[1024];
            var ids = chunks[chunk] = new List<int>();
            int run = RunAt(chunk * size), end = Math.Min(Count, (chunk + 1) * size);
            for (int id = chunk * size; id < end && ids.Count < most; id++)
            {
                while (run + 1 < runs.Count && runs[run + 1].First <= id) run++;
                var shape = At(id, runs[run]);
                ref var slot = ref last[(uint)shape.GetHashCode() >> 22];
                if (shape.Equals(slot)) continue;
                slot = shape;
                if (seen.Add(shape)) ids.Add(id);
            }
        });
        foreach (var ids in chunks)
            foreach (int id in ids)
            {
                if (result.Count == most) return result;
                if (all.Add(At(id, StyleAt(id)))) result.Add(id);
            }
        return result;
    }

    // One floor for each shape that a recolour can add to the ones above.
    internal List<(int Id, TrackStyle Style)> RecolouredShapes(int most)
    {
        var spans = new List<(TrackStyle Style, int Lo, int Hi)>();
        foreach (var r in ranges.Values)
            if (r.Descriptor.Type == ADOFAI.LevelEventType.RecolorTrack && (r.Writes & 64 << PaintShift) != 0)
                spans.Add((r.Paint.Style, Math.Max(0, r.Descriptor.Lo), Math.Min(Count - 1, r.Descriptor.Hi)));
        spans.Sort();
        var seen = new HashSet<Shape>();
        var result = new List<(int, TrackStyle)>();
        int next = 0;
        for (int i = 0; i < spans.Count; i++)
        {
            var (style, lo, hi) = spans[i];
            if (i == 0 || spans[i - 1].Style != style) next = 0;
            int id = Math.Max(lo, next);
            for (int run = id <= hi ? RunAt(id) : 0; id <= hi; id++)
            {
                if (result.Count == most) return result;
                while (run + 1 < runs.Count && runs[run + 1].First <= id) run++;
                ref var a = ref runs[run];
                if (paints[a.Paint].Style != style && seen.Add(new((float)entryAngle[id], (float)exitAngle[id], a.Width, a.Length,
                    (flags[id] & Mid) != 0, style))) result.Add((id, style));
            }
            next = Math.Max(next, hi + 1);
        }
        return result;
    }

    // Floors of a fixed leaf that can touch the camera, in ascending order. The radius covers every shape at
    // scale 1. Without one, the reach matches RenderBounds.
    internal int Near(int first, int end, FrustumCull frustum, Span<int> ids, float radius = 0)
    {
        float scale = 1, size = 1;
        for (int run = RunAt(first); run < runs.Count && runs[run].First < end; run++)
        {
            ref var a = ref runs[run];
            scale = Math.Max(scale, Math.Abs(a.Scale));
            size = Math.Max(size, Math.Max(Math.Abs(a.Length), Math.Abs(a.Width)));
        }
        return frustum.Near(x, y, first, end, radius > 0 ? radius * scale : 8 * tileSize * scale * size, ids);
    }

    // Fades that started by this song time have finished at the given clock. It saves a frame search for each floor.
    internal double SettledBy(double clock)
    {
        // Times caps a fade at half a second.
        int lo = 0, hi = frames.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (frames[mid].Clock + .5 <= clock) lo = mid + 1; else hi = mid;
        }
        return lo == 0 ? double.NegativeInfinity : frames[lo - 1].Song;
    }

    // The run of a floor at or after the first floor of another run. A fixed leaf always has runs.
    internal int RunFrom(int run, int id)
    {
        while (run + 1 < runs.Count && runs[run + 1].First <= id) run++;
        return run;
    }

    // Only this style shows the random texture offset.
    internal bool Shifted(int run) => paints[runs[run].Paint].Style == TrackStyle.Standard;

    // Opacity of a floor in a fixed leaf. NaN while it fades or its colour animates. A known run saves a search.
    internal float StaticAlpha(int id, double song, double clock, double settled, int run = -1)
    {
        ref readonly var a = ref run < 0 ? ref StyleAt(id) : ref runs[run];
        if (capped || frames.Count == 0) return float.NaN;
        var paint = paints[a.Paint];
        if (paint.Mode is not (TrackColorType.Single or TrackColorType.Stripes) && !(paint.Duration <= 0)) return float.NaN;
        var anim = animations[a.Animation];
        float alpha = a.Opacity;
        if (anim.In == TrackAnimationType.None && anim.Out == TrackAnimationType2.None) return alpha;
        var times = Times(id, in anim);
        bool arrived = anim.In != TrackAnimationType.None && times.Appear <= song;
        bool departed = anim.Out != TrackAnimationType2.None && times.Disappear <= song;
        if (arrived && departed && times.Disappear < times.Appear) return float.NaN;
        if (anim.In != TrackAnimationType.None)
        {
            if (arrived && !Faded(times.Appear, times.InDuration)) return float.NaN;
            alpha = arrived ? 1 : 0;
        }
        if (!departed) return alpha;
        return Faded(times.Disappear, times.OutDuration) && !Approximately(alpha, 0) ? 0 : float.NaN;

        bool Faded(float start, float duration) => start > scrubTime && start <= settled ||
            !(clock < AnimationStart(start, ref duration) + duration);
    }

    // Exactly Eval's pose for a floor of a fixed leaf, without its caches, scratch heap or any other write.
    // False while the floor fades or its colour animates.
    internal bool ReadStatic(int id, double song, double clock, double settled, out TilePose pose)
    {
        float alpha = StaticAlpha(id, song, clock, settled);
        pose = default;
        if (float.IsNaN(alpha)) return false;
        FillStatic(id, alpha, ref pose);
        return true;
    }

    // What the body, its icon and its light read from a FloorSample. Fixed leaves have no holds, taps or portals.
    internal void ReadShape(int id, ref FloorSample f, int run = -1)
    {
        ref readonly var a = ref run < 0 ? ref StyleAt(id) : ref runs[run];
        uint bits = flags[id];
        f.Id = id;
        f.TapsNeeded = 1;
        f.HoldLength = -1;
        f.LengthMult = a.Length;
        f.WidthMult = a.Width;
        f.EntryAngle = entryAngle[id];
        f.ExitAngle = exitAngle[id];
        f.Speed = speed[id];
        f.CCW = (bits & Ccw) != 0;
        f.MidSpin = (bits & Mid) != 0;
        int index = 0;
        f.Checkpoint = (bits & Hit) != 0 && checkpointIndex.TryGetValue(id, out index);
        f.CheckpointOffset = f.Checkpoint ? checkpoints[index].Offset : 0;
    }

    // Writes every field that differs between floors of fixed leaves, so a caller can reuse one pose.
    internal void FillStatic(int id, float alpha, ref TilePose pose, int run = -1)
    {
        ref readonly var a = ref run < 0 ? ref StyleAt(id) : ref runs[run];
        var paint = paints[a.Paint];
        uint bits = flags[id];
        var icon = (FloorIcon)((bits >> 16) & 31);
        bool swirl = icon == FloorIcon.Swirl, ccw = (bits & Ccw) != 0;
        float arc = swirl ? (float)M((float)entryAngle[id], (float)exitAngle[id], ccw ? -1 : 1) : 0;
        var color = Stripe(paint, id, -1);
        pose.Position.x = x[id];
        pose.Position.y = y[id];
        pose.Scale = new Vector3(a.Scale, a.Scale, 1);
        pose.Euler.z = a.Rotation;
        pose.Order = (100 + Count - id) * 5;
        pose.Opacity = alpha;
        pose.Extend = -1;
        pose.Glow = paint.Glow;
        pose.Color = pose.TopGlow = pose.BottomGlow = color;
        pose.Shadow = paint.Shadow;
        pose.IconColor = Color.white;
        pose.TextureId = Skin(paint);
        pose.TextureScale = paint.TextureScale;
        pose.Style = paint.Style;
        pose.Outline = paint.Outline;
        pose.Body = pose.Top = pose.Bottom = pose.DontChangeSprite = true;
        pose.Icon = icon;
        pose.IconScale = (bits & HideIcon) != 0 ? 0 : 1;
        pose.CustomIcon = (bits & Custom) != 0;
        pose.FlipIcon = swirl && ccw;
        pose.RedSwirl = swirl && (arc > 1e-6f || (bits & Mid) != 0) && arc < 3.1415918f;
        pose.GraySpeed = id <= currentId;
        pose.IconId = pose.SpriteId = pose.OutlineId = -1;
    }

    internal double ClockAt(double song) => Clock(song);
}
