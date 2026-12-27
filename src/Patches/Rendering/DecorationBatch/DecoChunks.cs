using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Potato;

internal static partial class DecoBatch
{
    private static int[][] pages;
    private static int[] runCapacity;
    // The layers of the members of a page that shares its depth with native images.
    private static int[][] pageLayers;
    private static Dictionary<long, (int Page, int Offset)> offsets;
    private static int[] lastSlot;
    private static (int Page, int Offset)[] lastOffset;

    private static void CompileSlots(DecoStore store)
    {
        var slots = store.Slots;
        if (slots == null) // Native static leases have exactly one depth each.
        {
            slots = new();
            for (int i = 0; i < store.Count; i++)
            {
                int slot = DecoStore.Slot(store.At(i).Depth);
                if (!slots.TryGetValue(slot, out var ids)) slots.Add(slot, ids = new());
                ids.Add(i);
            }
        }
        var result = new List<int[]>(slots.Count);
        var kept = new List<int>(slots.Count);
        offsets = new();
        lastSlot = new int[rows.Length];
        Array.Fill(lastSlot, -1);
        lastOffset = new (int, int)[rows.Length];
        foreach (var pair in slots)
        {
            var ids = new List<int>(pair.Value.Count);
            foreach (int id in pair.Value) if (rows[id].Owned) ids.Add(id);
            if (ids.Count == 0) continue;
            ids.Sort((a, b) => store.TopKey(b).CompareTo(store.TopKey(a)));
            int pageIndex = result.Count;
            for (int i = 0; i < ids.Count; i++)
            {
                int id = ids[i];
                offsets.Add(DecoStore.MemberKey(id, pair.Key), (pageIndex, i));
                if (lastSlot[id] == -1) { lastSlot[id] = pair.Key; lastOffset[id] = (pageIndex, i); }
            }
            result.Add(ids.ToArray());
            kept.Add(pair.Key);
        }
        pages = result.ToArray();
        pageSlots = kept.ToArray();
        runCapacity = new int[pages.Length];
        pageLayers = new int[pages.Length][];
        for (int page = 0; page < pages.Length; page++) pageLayers[page] = store.Layers(pageSlots[page], pages[page]);
        for (int page = 0; page < pages.Length; page++)
        {
            // Hiding arbitrary members cannot add runs to a fixed sequence. Count
            // swaps, destination readers and animated material uniforms separately.
            int previous = -1;
            for (int i = 0; i < pages[page].Length; i++)
            {
                int id = pages[page][i];
                ref var s = ref store.At(id);
                if (s.CanSwap || !s.Legacy || s.Blend != DecorationBlendMode.None || s.Mask != MaskingType.None)
                {
                    runCapacity[page]++;
                    previous = -1;
                    continue;
                }
                if (previous < 0 || pageLayers[page] is { } layers && layers[i] != layers[i - 1] ||
                    store.At(previous).Smooth != s.Smooth || !store.At(previous).Tile.Equals(s.Tile) ||
                    !ReferenceEquals(rows[previous].Image?.Texture, rows[id].Image?.Texture) ||
                    store.At(previous).Source?.GetString("decorationImage") != s.Source?.GetString("decorationImage"))
                    runCapacity[page]++;
                previous = id;
            }
        }
    }

    // Clear the least significant set bit and return its ascending offset.
    internal static int Pop(ref uint bits)
    {
        uint x = bits;
        bits &= bits - 1;
        int i = 0;
        if ((x & 65535) == 0) { i += 16; x >>= 16; }
        if ((x & 255) == 0) { i += 8; x >>= 8; }
        if ((x & 15) == 0) { i += 4; x >>= 4; }
        if ((x & 3) == 0) { i += 2; x >>= 2; }
        return i + ((x & 1) == 0 ? 1 : 0);
    }

    // Both accepted shaders are transparent, queue 3000. The store excludes
    // sorting groups, masks and unsupported native ties before handing off IDs.
    private static bool After(int a, int b)
    {
        if (rows[a].LayerValue != rows[b].LayerValue) return rows[a].LayerValue > rows[b].LayerValue;
        int x = owner.At(a).Order, y = owner.At(b).Order;
        return x == y ? owner.TopKey(a) < owner.TopKey(b) : x > y;
    }

    private static void Sort(int[] ids, int length)
    {
        // Array.Sort with a comparison allocates on the player's Mono.
        for (int i = length / 2 - 1; i >= 0; i--) Down(ids, i, length);
        while (length > 1)
        {
            length--;
            (ids[0], ids[length]) = (ids[length], ids[0]);
            Down(ids, 0, length);
        }
    }

    private static void Down(int[] ids, int i, int length)
    {
        int root = ids[i];
        while (i * 2 + 1 < length)
        {
            int child = i * 2 + 1;
            if (child + 1 < length && After(ids[child + 1], ids[child])) child++;
            if (!After(ids[child], root)) break;
            ids[i] = ids[child];
            i = child;
        }
        ids[i] = root;
    }

    internal struct Run
    {
        internal Texture2D Texture;
        internal bool Legacy, Smooth, Isolated;
        internal DecorationBlendMode Blend;
        internal MaskingType Mask;
        internal Color Tint;
        internal float Opacity;
        internal Vector2 Tile;
        internal int Start, End, Layer;
        // A record draw binds several keys. An entry with End 0 is empty.
        internal const int Textures = 8;
        internal Run[] Keys;
        // The visible members use only the first keys.
        internal int Used;

        // A draw has one shader, one stencil test and one render queue.
        internal bool SameProgram(in Run r) => Legacy == r.Legacy && Mask == r.Mask && Blend == r.Blend && Layer == r.Layer;

        internal bool Matches(in Run r)
        {
            if (Mask != r.Mask || Layer != r.Layer) return false;
            if (Keys != null)
            {
                for (int i = 0; i < Keys.Length; i++) if (Keys[i].End != 0 && Keys[i].Matches(r)) return true;
                return false;
            }
            return ReferenceEquals(Texture, r.Texture) && Blend == r.Blend && Legacy == r.Legacy &&
                Smooth == r.Smooth && Tile.x == r.Tile.x && Tile.y == r.Tile.y &&
                (Legacy || (Tint.Equals(r.Tint) && Opacity == r.Opacity));
        }

        // DecoQuad.glsl reads tiling in xy and, for point sampling only, the texture size in zw.
        private static class Table
        {
            internal static readonly int[] Textures = Array.ConvertAll(
                new[] { "_MainTex", "_Tex1", "_Tex2", "_Tex3", "_Tex4", "_Tex5", "_Tex6", "_Tex7" }, Shader.PropertyToID);
            internal static readonly int Params = Shader.PropertyToID("_Params");
            internal static readonly Vector4[] Values = new Vector4[Run.Textures];
            internal static readonly int Slots = Shader.PropertyToID("_Slots");
            internal static readonly Vector4[] Columns = new Vector4[Run.Textures];
        }

        // Records carry tint and opacity, so their runs leave both keys at default.
        internal void Apply(MaterialPropertyBlock block)
        {
            block.Clear();
            if (Keys != null)
            {
                for (int i = 0; i < Keys.Length; i++)
                {
                    ref var key = ref Keys[i];
                    if (key.End == 0) continue;
                    block.SetTexture(Table.Textures[i], key.Texture);
                    bool point = key.Legacy && !key.Smooth;
                    Table.Values[i] = new Vector4(key.Tile.x, key.Tile.y, point ? key.Texture.width : 0, point ? key.Texture.height : 0);
                    Table.Columns[i] = new Vector4(Blend == DecorationBlendMode.None ? EmptyCells(key.Texture, key.Tile) : 0, 0);
                }
                block.SetVectorArray(Table.Params, Table.Values);
                if (Blend == DecorationBlendMode.None) block.SetVectorArray(Table.Slots, Table.Columns);
                return;
            }
            block.SetTexture(scrDecorationManager.ShaderProperty_MainTex, Texture);
            if (Legacy)
            {
                block.SetFloat(scrDecorationManager.ShaderProperty_RepeatX, Tile.x);
                block.SetFloat(scrDecorationManager.ShaderProperty_RepeatY, Tile.y);
            }
            else
            {
                block.SetColor(scrDecorationManager.ShaderProperty_Color, Tint);
                block.SetFloat(scrDecorationManager.ShaderProperty_Opacity, Opacity);
                block.SetVector(scrDecorationManager.ShaderProperty_Tile, new Vector4(Tile.x, Tile.y, 0, 0));
            }
        }
    }

    private sealed partial class View
    {
        private readonly Page[] chunks = new Page[pages.Length];
        private readonly (int Page, int Offset)[] location = new (int, int)[rows.Length];
        private readonly int[] dirtyChunks = new int[pages.Length];
        private const int Programs = 5 + 7 * 3;
        // By program, then by the size that Small returns.
        private readonly Material[] variants = new Material[Programs * 9];
        // The same programs for the runs between native images.
        private readonly Dictionary<int, Material> layered = new();
        private readonly MaterialPropertyBlock block = new();
        // Direct3D 11 queues the edits of a buffer behind the frames that draw from it, so one buffer gets each edit once.
        // The OpenGL driver copies all of such a buffer, which takes over 6 ms. There more buffers than queued frames take turns.
        private readonly GraphicsBuffer[] ring = Array.Empty<GraphicsBuffer>();
        private GraphicsBuffer buffer;
        private int turn;
        private readonly Edits recordEdits, opacityEdits, indexEdits;

        // One bit per edited slot and turn. Each buffer misses all edits since its own last turn.
        private sealed class Edits
        {
            private readonly uint[][] turns;
            private readonly int[] low, high;
            private readonly int gap;
            internal DecoPage.Ranges Stale = new() { Items = new DecoPage.Range[64] };

            // Edits closer than the gap share one upload call.
            internal Edits(int slots, int gap, int buffers)
            {
                this.gap = gap;
                (turns, low, high) = (new uint[buffers][], new int[buffers], new int[buffers]);
                for (int i = 0; i < buffers; i++)
                {
                    turns[i] = new uint[(slots + 31) >> 5];
                    (low[i], high[i]) = (int.MaxValue, -1);
                }
            }

            internal bool Any(int turn) => high[turn] >= 0;

            internal void Clear(int turn)
            {
                if (high[turn] < 0) return;
                Array.Clear(turns[turn], low[turn], high[turn] - low[turn] + 1);
                (low[turn], high[turn]) = (int.MaxValue, -1);
            }

            internal void Add(int turn, int slot)
            {
                int word = slot >> 5;
                turns[turn][word] |= 1u << (slot & 31);
                if (word < low[turn]) low[turn] = word;
                if (word > high[turn]) high[turn] = word;
            }

            private static int TrailingZeros(uint x)
            {
                int i = 0;
                if ((x & 0xFFFFu) == 0) { i += 16; x >>= 16; }
                if ((x & 0xFFu) == 0) { i += 8; x >>= 8; }
                if ((x & 0xFu) == 0) { i += 4; x >>= 4; }
                if ((x & 0x3u) == 0) { i += 2; x >>= 2; }
                return i + ((x & 1u) == 0 ? 1 : 0);
            }

            private static int HighestBit(uint x)
            {
                int i = 1;
                if ((x & 0xFFFF0000u) != 0) { i += 16; x >>= 16; }
                if ((x & 0xFF00u) != 0) { i += 8; x >>= 8; }
                if ((x & 0xF0u) != 0) { i += 4; x >>= 4; }
                if ((x & 0xCu) != 0) { i += 2; x >>= 2; }
                return i + ((x & 2u) != 0 ? 1 : 0);
            }

            // Every gap is at least one word, so the ends of a word's edits describe it.
            internal void Collect()
            {
                Stale.Count = 0;
                if (turns.Length == 1)
                {
                    int first = low[0], last = high[0];
                    if (last < first) return;
                    var words = turns[0];
                    for (int word = first; word <= last; word++)
                    {
                        uint bits = words[word];
                        if (bits == 0) continue;
                        int baseSlot = word << 5;
                        Stale.Add(baseSlot + TrailingZeros(bits), baseSlot + HighestBit(bits), gap);
                    }
                    return;
                }
                int lo = int.MaxValue, hi = -1;
                for (int i = 0; i < turns.Length; i++)
                {
                    lo = Math.Min(lo, low[i]);
                    hi = Math.Max(hi, high[i]);
                }
                for (int word = lo; word <= hi; word++)
                {
                    uint bits = turns[0][word];
                    for (int i = 1; i < turns.Length; i++) bits |= turns[i][word];
                    if (bits == 0) continue;
                    int baseSlot = word << 5;
                    Stale.Add(baseSlot + TrailingZeros(bits), baseSlot + HighestBit(bits), gap);
                }
            }
        }

        // Unmanaged copies of all pages, so one upload can span pages and the gaps between edits.
        // The tail holds one opacity per slot, then one texture index per slot.
        private NativeArray<DecoInstance> records;
        private NativeArray<float> tail;
        private unsafe DecoInstance* recordPtr;
        private unsafe float* tailPtr;
        private readonly int slots, indices;
        // The slot of every page member. Rows that start to move together are neighbours.
        private readonly int[] places;
        private readonly Slots[] direct = new Slots[pages.Length];
        private readonly bool depthSort;
        private bool planar, fades;
        private int touched;

        internal unsafe View(Camera camera)
        {
            Camera = camera;
            depthSort = camera.transparencySortMode is TransparencySortMode.Default or TransparencySortMode.Orthographic &&
                GraphicsSettings.transparencySortMode is TransparencySortMode.Default or TransparencySortMode.Orthographic;
            if (ProgramReady())
            {
                if (ranks == null) CompileRanks();
                foreach (var ids in pages) if (Fixed(ids)) slots += ids.Length;
                places = Places(slots);
                // Direct3D 11 buffers updates in the driver. Other backends copy straight to one slot of the ring.
                bool queued = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11;
                ring = new GraphicsBuffer[queued ? 1 : 4];
                recordEdits = new(slots, queued ? 32 : 256, ring.Length);
                opacityEdits = new(slots, queued ? 512 : 2048, ring.Length);
                indexEdits = new(slots, queued ? 512 : 2048, ring.Length);
                try
                {
                    // Unity requires uploads in whole strides. One float also fits the tail,
                    // which the shader reads as vectors after all records.
                    indices = (slots + 3) / 4 * 4;
                    if (slots != 0)
                    {
                        records = new NativeArray<DecoInstance>(slots, Allocator.Persistent, NativeArrayOptions.ClearMemory);
                        tail = new NativeArray<float>(indices * 2, Allocator.Persistent, NativeArrayOptions.ClearMemory);
                        recordPtr = (DecoInstance*)NativeArrayUnsafeUtility.GetUnsafePtr(records);
                        tailPtr = (float*)NativeArrayUnsafeUtility.GetUnsafePtr(tail);
                        for (int i = 0; i < ring.Length; i++)
                        {
                            ring[i] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, slots * 16 + tail.Length, 4);
                            // New GPU memory is undefined. Zero records cover no pixels.
                            ring[i].SetData(records);
                            ring[i].SetData(tail, 0, slots * 16, tail.Length);
                        }
                        buffer = ring[ring.Length - 1];
                    }
                }
                catch (Exception ex)
                {
                    if (records.IsCreated) records.Dispose();
                    if (tail.IsCreated) tail.Dispose();
                    recordPtr = null;
                    tailPtr = null;
                    Main.Warn($"Using decoration vertex streams: {ex.Message}");
                }
            }
            for (int i = 0; i < rows.Length; i++)
            {
                if (!rows[i].Owned) continue;
                ref var s = ref owner.At(i);
                Variant(new Run { Legacy = s.Legacy, Smooth = s.Smooth, Blend = s.Blend, Mask = s.Mask }, buffer != null);
            }
            for (int page = 0; page < pages.Length; page++)
                if (pageLayers[page] is { } layers)
                    for (int i = 0; i < layers.Length; i++)
                    {
                        ref var s = ref owner.At(pages[page][i]);
                        Variant(new Run { Legacy = s.Legacy, Smooth = s.Smooth, Blend = s.Blend, Mask = s.Mask, Layer = layers[i] }, buffer != null);
                    }
            // Every size, so that Warm compiles it before Play.
            if (buffer != null && smallPrograms != null)
                foreach (var mask in new[] { MaskingType.None, MaskingType.VisibleInsideMask, MaskingType.VisibleOutsideMask })
                {
                    var run = new Run { Legacy = true, Mask = mask };
                    for (int size = 1; size <= smallPrograms.Length && variants[Slot(run, true)] is not null; size++) Variant(run, true, size);
                }
            int first = 0;
            for (int i = 0; i < pages.Length; i++)
            {
                if (buffer != null && Fixed(pages[i]))
                {
                    var page = new Slots(pages[i], pageLayers[i], runCapacity[i], first, ranks == null ? 0 : RankDepth(ranks[i]));
                    try
                    {
                        page.Create(this);
                        chunks[i] = direct[i] = page;
                        fades |= page.Fades;
                    }
                    catch (Exception ex)
                    {
                        page.Dispose();
                        Main.Warn($"Using vertex streams for one decoration depth: {ex.Message}");
                    }
                    first += pages[i].Length;
                }
                chunks[i] ??= new Chunk(pages[i], pageLayers[i], runCapacity[i]);
            }
            CreateOccluders();
        }

        // The stock blend shaders cannot read records.
        private static bool Fixed(int[] ids)
        {
            if (blendPrograms != null) return true;
            foreach (int id in ids) if (owner.At(id).Blend != DecorationBlendMode.None) return false;
            return true;
        }

        private static int[] Places(int slots)
        {
            var places = new int[slots];
            var keys = new long[slots];
            var order = new int[slots];
            int n = 0;
            for (int page = 0; page < pages.Length; page++)
                if (Fixed(pages[page]))
                    foreach (int id in pages[page])
                    {
                        keys[n] = owner.Ranks == null ? n : (long)owner.Rank(id, pageSlots[page]) << 32 | (uint)id;
                        order[n] = n++;
                    }
            Array.Sort(keys, order);
            for (int i = 0; i < slots; i++) places[order[i]] = i;
            return places;
        }

        // The smallest program for the visible images of a draw: 1 to 4 for up to 1, 2, 4 and 8 of them, 5 to 8 with the lookup of
        // empty parts, 0 when only the full program will do. The bound one stays while it fits, because a new one binds the whole page.
        private static int Small(in Run run, int bound)
        {
            if (smallPrograms == null || !run.Legacy || run.Blend != DecorationBlendMode.None) return 0;
            bool lookup = false;
            for (int i = 0; i < run.Used; i++)
            {
                ref var key = ref run.Keys[i];
                if (key.End == 0) continue;
                if (!key.Smooth) return 0;
                lookup |= EmptyCells(key.Texture, key.Tile) != 0;
            }
            if (run.Used <= Capacity(bound) && bound != 0 && (bound > 4 || !lookup)) return bound;
            return (run.Used <= 1 ? 1 : run.Used == 2 ? 2 : run.Used <= 4 ? 3 : 4) + (lookup ? 4 : 0);
        }

        // How many images a program of this size draws.
        private static int Capacity(int small) => small == 0 ? Run.Textures : 1 << (small - 1 & 3);

        // Records carry the sampling mode, so one program covers both.
        private static int Slot(in Run run, bool records) => !records ? !run.Legacy ? 2 : run.Smooth ? 1 : 0 : !run.Legacy ? 4 :
            run.Blend == DecorationBlendMode.None && run.Mask == MaskingType.None ? 3 : 5 + (int)run.Blend * 3 +
            (run.Mask == MaskingType.VisibleInsideMask ? 1 : run.Mask == MaskingType.VisibleOutsideMask ? 2 : 0);

        private Material Variant(in Run run, bool records = false, int small = 0)
        {
            bool blend = run.Blend != DecorationBlendMode.None;
            if (blend && !records) return blends[(run.Blend, run.Smooth)];
            int slot = small * Programs + Slot(run, records);
            if (run.Layer != 0)
            {
                if (!layered.TryGetValue(run.Layer * variants.Length + slot, out var known))
                {
                    known = new Material(Variant(run with { Layer = 0 }, records, small)) { hideFlags = HideFlags.HideAndDontSave, renderQueue = DecoStore.FirstLayer + run.Layer };
                    if (records) Connect(known);
                    layered.Add(run.Layer * variants.Length + slot, known);
                }
                return known;
            }
            if (variants[slot] is null)
            {
                var m = new Material(small != 0 ? smallPrograms[small - 1] : records ? blend ? blendPrograms[(int)run.Blend] :
                    run.Legacy ? legacyProgram : modernProgram : run.Legacy ? legacy : modern)
                    { hideFlags = HideFlags.HideAndDontSave };
                // Stock draws the blended rows of a depth after all its normal rows.
                if (blend) m.renderQueue = 3001;
                if (run.Mask != MaskingType.None) m.SetFloat("_StencilComp", (float)(run.Mask == MaskingType.VisibleInsideMask
                    ? CompareFunction.LessEqual : CompareFunction.Greater));
                if (records)
                {
                    Connect(m);
                    if (cells) m.SetTexture("_Cells", cells);
                }
                else if (run.Legacy) m.SetPointSamplingVariant(!run.Smooth);
                variants[slot] = m;
            }
            return variants[slot];
        }

        // A smaller program between native images gets its material only when a draw first needs it, so occluders can be on already.
        private void Connect(Material m)
        {
            m.SetBuffer("_PotatoData", buffer);
            m.SetFloat("_Depth", occluding ? 1 : 0);
        }

        internal void Warm(Action<Material> add)
        {
            foreach (var material in variants) add(material);
        }

        private Page Queue(int page)
        {
            var chunk = chunks[page];
            if (!chunk.Dirty) dirtyChunks[touched++] = page;
            chunk.Dirty = true;
            return chunk;
        }

        private void Detach(int id)
        {
            ref var old = ref location[id];
            if (old.Page == 0) return;
            Queue(old.Page - 1).Set(old.Offset, false);
            old = default;
        }

        private void Touch(int id, DecoDirty dirty)
        {
            ref var old = ref location[id];
            ref var s = ref owner.At(id);
            if (old.Page == 0 || (dirty & DecoDirty.Order) != 0)
            {
                int slot = DecoStore.Slot(s.Depth);
                if (lastSlot[id] != slot)
                {
                    lastOffset[id] = offsets[DecoStore.MemberKey(id, slot)];
                    lastSlot[id] = slot;
                }
                var next = lastOffset[id];
                if (next.Page + 1 != old.Page)
                {
                    Detach(id);
                    old = (next.Page + 1, next.Offset);
                    Queue(next.Page).Set(next.Offset, true);
                }
            }
            Queue(old.Page - 1).Change(old.Offset, (dirty & DecoDirty.Image) != 0 ||
                !s.Legacy && (dirty & DecoDirty.Color) != 0);
        }

        // Also runs on worker threads. Writes the record of a row that stays in its page and keeps its image.
        private Hit Rewrite(int id, Hit hit, out int place)
        {
            place = 0;
            var dirty = changes[id];
            if (hit == Hit.Same && dirty == 0 || !planar || index[id] == 0 || (dirty & ~(DecoDirty.Pose | DecoDirty.Color)) != 0) return hit;
            var at = location[id];
            if (direct[at.Page - 1] is not { } page) return hit;
            hit = page.Rewrite(this, at.Offset, id, out place);
            if (hit != Hit.Moved) changes[id] = 0;
            return hit;
        }

        private void Edit(int place)
        {
            DecoGpuStats.Records++;
            recordEdits.Add(turn, place);
            if (fades) opacityEdits.Add(turn, place);
        }

        // Only the depth of a page can change its order, and pages hold visible rows only. One wide
        // box then stays valid while the rows move. Other cameras get exact bounds.
        private void Flatten(bool value)
        {
            if (planar == value) return;
            planar = value;
            for (int i = 0; i < direct.Length; i++)
            {
                if (direct[i] == null) continue;
                direct[i].Loosen();
                Queue(i);
            }
        }

        private void Submit()
        {
            for (int i = 0; i < touched; i++) chunks[dirtyChunks[i]].Update(this);
            touched = 0;
            if (buffer == null || !recordEdits.Any(turn) && !opacityEdits.Any(turn) && !indexEdits.Any(turn)) return;
            DecoGpuStats.Begin(DecoGpuStats.Stage.Upload);
            buffer = ring[turn];
            Upload(recordEdits, records, 0, 0, DecoInstance.Size);
            Upload(opacityEdits, tail, 0, slots * 16, 4);
            Upload(indexEdits, tail, indices, slots * 16 + indices, 4);
            turn = (turn + 1) % ring.Length;
            recordEdits.Clear(turn);
            opacityEdits.Clear(turn);
            indexEdits.Clear(turn);
            if (ring.Length > 1)
            {
                for (int i = 3; i < variants.Length; i++) if (variants[i] is { } m) m.SetBuffer("_PotatoData", buffer);
                foreach (var pair in layered) pair.Value.SetBuffer("_PotatoData", buffer);
            }
            DecoGpuStats.End(DecoGpuStats.Stage.Upload);
        }

        private void Upload<T>(Edits edits, NativeArray<T> data, int source, int target, int size) where T : struct
        {
            edits.Collect();
            for (int i = 0; i < edits.Stale.Count; i++)
            {
                var r = edits.Stale.Items[i];
                buffer.SetData(data, source + r.Start, target + r.Start, r.End - r.Start);
                DecoGpuStats.Bytes += (r.End - r.Start) * size;
            }
            DecoGpuStats.Uploads += edits.Stale.Count;
        }

        internal void Enable(bool value)
        {
            foreach (var chunk in chunks) if (chunk.Visible) chunk.Renderer.enabled = value;
            if (occluding) occluders.enabled = value;
        }

        internal unsafe void Dispose()
        {
            foreach (var chunk in chunks) chunk.Dispose();
            DisposeOccluders();
            foreach (var material in variants) if (material) Object.Destroy(material);
            foreach (var material in layered.Values) if (material) Object.Destroy(material);
            foreach (var item in ring) item?.Dispose();
            if (records.IsCreated) records.Dispose();
            if (tail.IsCreated) tail.Dispose();
            recordPtr = null;
            tailPtr = null;
        }

        private abstract class Page
        {
            protected const MeshUpdateFlags Flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
            internal readonly Mesh mesh = new() { hideFlags = HideFlags.HideAndDontSave };
            internal readonly MeshRenderer Renderer;
            internal bool Dirty, Visible;
            protected readonly int[] members;
            protected readonly List<Material> materials = new();

            protected Page(int[] members)
            {
                this.members = members;
                var go = new GameObject("Decoration batch") { hideFlags = HideFlags.HideAndDontSave };
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                Renderer = go.AddComponent<MeshRenderer>();
                Renderer.enabled = false;
                Renderer.allowOcclusionWhenDynamic = false;
                Renderer.shadowCastingMode = ShadowCastingMode.Off;
                Renderer.receiveShadows = false;
            }

            internal void Dispose()
            {
                if (Renderer)
                {
                    Renderer.enabled = false;
                    Object.Destroy(Renderer.gameObject);
                }
                Object.Destroy(mesh);
            }

            internal abstract void Set(int offset, bool value);
            internal abstract void Change(int offset, bool layout);
            internal abstract void Update(View v);

            // Quads never move in the vertex buffer order, so indices are written once.
            // The three zeros at the end make a triangle without pixels.
            protected void Indices(int size)
            {
                bool large = size > 16383;
                mesh.SetIndexBufferParams(size * 6 + 3, large ? IndexFormat.UInt32 : IndexFormat.UInt16);
                var indices = new int[size * 6 + 3];
                for (int i = 0, j = 0; i < size * 4; i += 4)
                {
                    indices[j++] = i;
                    indices[j++] = i + 1;
                    indices[j++] = i + 2;
                    indices[j++] = i;
                    indices[j++] = i + 2;
                    indices[j++] = i + 3;
                }
                if (large) mesh.SetIndexBufferData(indices, 0, 0, indices.Length, Flags);
                else mesh.SetIndexBufferData(Array.ConvertAll(indices, i => checked((ushort)i)), 0, 0, indices.Length, Flags);
            }

            // Stores without a preflight manifest have no multi-run contract.
            protected void Submeshes(int maxRuns)
            {
                materials.Capacity = maxRuns;
                mesh.subMeshCount = owner.Slots == null ? 1 : maxRuns;
                for (int i = 0; i < mesh.subMeshCount; i++) Clear(i);
            }

            protected void Clear(int i) => mesh.SetSubMesh(i, new SubMeshDescriptor(0, 0), Flags);

            protected void Submesh(int i, in Run run, Bounds bounds)
            {
                DecoGpuStats.Submeshes++;
                mesh.SetSubMesh(i, new SubMeshDescriptor(run.Start * 6, (run.End - run.Start) * 6)
                {
                    firstVertex = run.Start * 4, vertexCount = (run.End - run.Start) * 4, bounds = bounds
                }, Flags);
            }
        }

        // Fixed slots. Hiding, showing, tinting or moving a member rewrites its record only.
        private sealed class Slots : Page
        {
            private static readonly VertexAttributeDescriptor[] Layout = {
                new(VertexAttribute.Position, VertexAttributeFormat.Float32, 4, 0),
                new(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4, 1)
            };
            private const float Wide = 1e10f;
            private readonly DecoPage page;
            private readonly Shape[] images;
            private readonly Vector4[] uv;
            private readonly int first;
            private readonly float depth;
            private readonly MaskingType[] masks;
            private readonly int[] layers;
            private int layer = -1, submitted;
            // The size of the program that each draw has.
            private int[] small = Array.Empty<int>();
            private bool grabs;
            private Bounds extent;

            internal Slots(int[] members, int[] layers, int maxRuns, int first, float depth) : base(members)
            {
                this.layers = layers;
                this.first = first;
                this.depth = depth;
                int size = members.Length;
                bool modern = false;
                images = new Shape[size];
                uv = new Vector4[size * 4];
                masks = new MaskingType[size];
                for (int i = 0; i < size; i++)
                {
                    masks[i] = owner.At(members[i]).Mask;
                    images[i] = rows[members[i]].Image;
                    Texture(i);
                    modern |= !owner.At(members[i]).Legacy;
                }
                page = new DecoPage(size, maxRuns, modern);
                Compile();
            }

            internal void Create(View v)
            {
                int size = members.Length;
                var corners = new Vector4[size * 4];
                for (int i = 0; i < corners.Length; i++) corners[i] = new(v.places[first + (i >> 2)] * 4 + (i & 3), v.slots * 4, v.slots * 4 + v.indices / 4, depth);
                mesh.SetVertexBufferParams(size * 4, Layout);
                mesh.SetVertexBufferData(corners, 0, 0, corners.Length, 0, Flags);
                mesh.SetVertexBufferData(uv, 0, 0, uv.Length, 1, Flags);
                Indices(size);
                Submeshes(page.Runs.Length + 1);
            }

            private Run Key(int offset)
            {
                ref var s = ref owner.At(members[offset]);
                return new Run { Texture = images[offset]?.Texture, Legacy = s.Legacy, Smooth = s.Smooth, Tile = s.Tile,
                    Blend = s.Blend, Mask = s.Mask, Layer = layers == null ? 0 : layers[offset] };
            }

            private void Compile()
            {
                for (int i = 0; i < members.Length; i++) page.Compile(i, Key(i), owner.At(members[i]).CanSwap);
            }

            // xy is the corner's own UV. zw is the UV used when the quad is mirrored.
            private void Texture(int offset)
            {
                var shape = images[offset];
                if (shape == null) return;
                Corners(owner.At(members[offset]).Legacy, shape, out var a, out var b, out var c, out var d);
                int i = offset * 4;
                uv[i] = new(a.x, a.y, a.x, a.y);
                uv[i + 1] = new(b.x, b.y, d.x, d.y);
                uv[i + 2] = new(c.x, c.y, c.x, c.y);
                uv[i + 3] = new(d.x, d.y, b.x, b.y);
            }

            internal override void Set(int offset, bool value) => page.Set(offset, value);
            internal override void Change(int offset, bool layout) => page.Change(offset);

            internal override void Update(View v)
            {
                Dirty = false;
                bool compile = false;
                DecoGpuStats.Begin(DecoGpuStats.Stage.Record);
                for (int word = 0; word < page.Words; word++)
                {
                    uint bits = page.Take(word);
                    while (bits != 0)
                    {
                        int offset = word * 32 + Pop(ref bits);
                        DecoGpuStats.Records++;
                        if (!page.IsActive(offset)) { page.Hide(offset); continue; }
                        int id = members[offset];
                        ref var s = ref owner.At(id);
                        var image = rows[id].Image;
                        if (!ReferenceEquals(images[offset], image))
                        {
                            images[offset] = image;
                            Texture(offset);
                            mesh.SetVertexBufferData(uv, offset * 4, offset * 4, 4, 1, Flags);
                            compile |= !page.Rekey(offset, Key(offset));
                        }
                        if (masks[offset] != s.Mask)
                        {
                            masks[offset] = s.Mask;
                            compile |= !page.Rekey(offset, Key(offset));
                        }
                        // A depth page has one layer and one order.
                        if (layer < 0)
                        {
                            Renderer.gameObject.layer = layer = s.Layer;
                            Renderer.sortingLayerID = s.SortingLayer;
                            Renderer.sortingOrder = s.Order;
                        }
                        ref var q = ref v.quads[id];
                        var tint = Tint(s);
                        if (s.Legacy && image.Alternate) page.Write(offset, q.B, q.C, q.D, q.A, tint, s.Opacity);
                        else page.Write(offset, q, tint, s.Opacity);
                    }
                }
                if (compile) Compile();
                DecoGpuStats.End(DecoGpuStats.Stage.Record);
                Queue(v);
                if (Visible != (page.Active != 0)) Renderer.enabled = Visible = page.Active != 0;
                if (!Visible) return;
                DecoGpuStats.Begin(DecoGpuStats.Stage.Submit);
                Submit(v);
                DecoGpuStats.End(DecoGpuStats.Stage.Submit);
            }

            internal unsafe Hit Rewrite(View v, int offset, int id, out int place)
            {
                ref var s = ref owner.At(id);
                ref var q = ref v.quads[id];
                var tint = Tint(s);
                var hit = s.Legacy && images[offset].Alternate ? page.Rewrite(offset, q.B, q.C, q.D, q.A, tint, s.Opacity)
                    : page.Rewrite(offset, q.A, q.B, q.C, q.D, tint, s.Opacity);
                place = v.places[first + offset];
                if (hit != Hit.Written) return hit;
                v.recordPtr[place] = page.Records[offset];
                if (page.Opacity != null) v.tailPtr[place] = s.Opacity;
                return hit;
            }

            internal bool Fades => page.Opacity != null;
            internal void Loosen() => page.MoveAll();

            private unsafe void Queue(View v)
            {
                var recDst = v.recordPtr;
                var recSrc = page.Records;
                var places = v.places;
                int turn = v.turn;
                for (int i = 0; i < page.RecordRanges.Count; i++)
                {
                    var r = page.RecordRanges.Items[i];
                    for (int j = r.Start; j < r.End; j++)
                    {
                        int place = places[first + j];
                        recDst[place] = recSrc[j];
                        v.recordEdits.Add(turn, place);
                    }
                }
                if (page.OpacityRanges.Count != 0)
                {
                    var opDst = v.tailPtr;
                    var opSrc = page.Opacity;
                    for (int i = 0; i < page.OpacityRanges.Count; i++)
                    {
                        var r = page.OpacityRanges.Items[i];
                        for (int j = r.Start; j < r.End; j++)
                        {
                            int place = places[first + j];
                            opDst[place] = opSrc[j];
                            v.opacityEdits.Add(turn, place);
                        }
                    }
                }
                page.Uploaded();
            }

            private unsafe void Submit(View v)
            {
                bool layout = page.Layout();
                int count = page.RunCount;
                // CompileSlots puts the blended members last. One more submesh copies the screen for all of them.
                bool grabbing = count != 0 && page.Runs[count - 1].Blend != DecorationBlendMode.None;
                int total = grabbing ? count + 1 : count;
                // Growing the submesh list makes Unity recompute bounds from slot numbers.
                bool resized = total > mesh.subMeshCount;
                if (resized) mesh.subMeshCount = total;
                var bounds = page.Bounds();
                if (v.planar) bounds = new Bounds(new Vector3(0, 0, bounds.center.z), new Vector3(Wide, Wide, bounds.size.z));
                // A renderer culls and sorts by the mesh bounds. Submesh bounds follow layout changes only,
                // because every SetSubMesh call costs more than the rest of a one-quad update.
                if (resized || !extent.Equals(bounds)) mesh.bounds = extent = bounds;
                if (!layout) return;
                if (page.IndexRange.End != 0)
                {
                    var r = page.IndexRange;
                    page.IndexRange = default;
                    float* idxDst = v.tailPtr + v.indices;
                    for (int i = r.Start; i < r.End; i++)
                    {
                        int place = v.places[first + i];
                        if (idxDst[place] == page.Index[i]) continue;
                        idxDst[place] = page.Index[i];
                        v.indexEdits.Add(v.turn, place);
                    }
                }
                bool rebind = total != submitted || grabbing != grabs;
                // Unity logs a warning when a range overlaps one that is still stale.
                for (int i = 0; i < submitted; i++)
                    if (i >= count || (page.Changes[i] & DecoPage.RangeChanged) != 0) Clear(i);
                if (small.Length < count) Array.Resize(ref small, page.Runs.Length);
                for (int i = 0; i < count; i++)
                {
                    int change = page.Changes[i];
                    ref var run = ref page.Runs[i];
                    if (i < submitted)
                    {
                        if ((change & DecoPage.KeyChanged) != 0 || run.Used > Capacity(small[i])) small[i] = Small(run, small[i]);
                        rebind |= !ReferenceEquals(materials[i], v.Variant(run, true, small[i]));
                    }
                    if (resized || (change & DecoPage.RangeChanged) != 0) Submesh(i, run, bounds);
                }
                if (grabbing) mesh.SetSubMesh(count, new SubMeshDescriptor(members.Length * 6, 3) { vertexCount = 4, bounds = bounds }, Flags);
                submitted = total;
                grabs = grabbing;
                if (rebind)
                {
                    materials.Clear();
                    for (int i = 0; i < count; i++) materials.Add(v.Variant(page.Runs[i], true, small[i] = Small(page.Runs[i], 0)));
                    if (grabbing) materials.Add(grab);
                    Renderer.SetSharedMaterials(materials);
                }
                for (int i = 0; i < count; i++)
                {
                    if (!rebind && (page.Changes[i] & DecoPage.KeyChanged) == 0) continue;
                    DecoGpuStats.Blocks++;
                    page.Runs[i].Apply(v.block);
                    Renderer.SetPropertyBlock(v.block, i);
                }
            }
        }

        // Also runs on worker threads. SpriteRenderer draws its colour from bytes.
        private static Color Tint(in DecoState s) => s.Legacy
            ? new Color(Whole(s.Color.r), Whole(s.Color.g), Whole(s.Color.b), Whole(s.Color.a * s.Opacity))
            : s.Color;

        // The engine clamps and rounds halves up, unlike Color32. Without the clamp an opacity of 4000% turns a soft edge solid.
        private static float Whole(float v) => !(v > 0f) ? 0f : v >= 1f ? 1f : (int)((float)(v * 255f) + .5f) / 255f;

        private static void Corners(bool legacy, Shape shape, out Vector2 a, out Vector2 b, out Vector2 c, out Vector2 d)
        {
            a = legacy ? shape.A : Vector2.zero;
            b = legacy ? shape.B : Vector2.up;
            c = legacy ? shape.C : Vector2.one;
            d = legacy ? shape.D : Vector2.right;
            if (legacy && shape.Alternate) (a, b, c, d) = (b, c, d, a);
        }

        // Dense vertex streams for unsupported graphics APIs. A row with a blend or mask only gets here when
        // the graphics buffers cannot be created, and then loses the shared screen copy and the mask test.
        private sealed class Chunk : Page
        {
            private static readonly VertexAttributeDescriptor[] Layout = {
                new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                new(VertexAttribute.Color, VertexAttributeFormat.Float32, 4, 1),
                new(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 2)
            };
            private readonly int[] dense, layers;
            private readonly uint[] active, changed;
            private readonly Vector3[] minima, maxima;
            private readonly bool[] moved;
            private bool topology;
            private Vector3[] positions = Array.Empty<Vector3>();
            private Color[] colors;
            private Vector2[] uv;
            private Run[] runs;
            private int length, runCount, layer = -1, sortingLayer, order;

            internal Chunk(int[] members, int[] layers, int maxRuns) : base(members)
            {
                this.layers = layers;
                dense = new int[members.Length];
                active = new uint[(members.Length + 31) >> 5];
                changed = new uint[active.Length];
                minima = new Vector3[active.Length];
                maxima = new Vector3[active.Length];
                moved = new bool[active.Length];
                mesh.MarkDynamic();
                Allocate(members.Length, maxRuns);
            }

            internal override void Set(int offset, bool value)
            {
                uint bit = 1u << (offset & 31);
                ref var word = ref active[offset >> 5];
                if (value) word |= bit;
                else word &= ~bit;
                topology = true;
            }

            internal override void Change(int offset, bool layout)
            {
                changed[offset >> 5] |= 1u << (offset & 31);
                topology |= layout;
            }

            private void Allocate(int size, int maxRuns)
            {
                positions = new Vector3[size * 4];
                colors = new Color[size * 4];
                uv = new Vector2[size * 4];
                runs = new Run[maxRuns];
                mesh.SetVertexBufferParams(size * 4, Layout);
                // Resizing the submesh list scans every position. Unity empties the mesh
                // when undefined vertex memory holds a NaN.
                mesh.SetVertexBufferData(positions, 0, 0, positions.Length, 0, Flags);
                Indices(size);
                Submeshes(maxRuns);
            }

            private struct Span
            {
                private int first, end;
                internal bool Changed => end != 0;
                internal void Add<T>(Mesh mesh, T[] data, int start, int stream) where T : struct
                {
                    // Coalesce close edits; bound driver calls for scattered updates.
                    if (end != 0 && start - end > 64)
                    {
                        Upload(mesh, data, stream);
                        end = 0;
                    }
                    if (end == 0) first = start;
                    end = start + 4;
                }

                internal void Upload<T>(Mesh mesh, T[] data, int stream) where T : struct
                {
                    if (end == 0) return;
                    mesh.SetVertexBufferData(data, first, first, end - first, stream, Flags);
                    DecoGpuStats.Uploads++;
                    DecoGpuStats.Bytes += (end - first) * (stream == 0 ? 12 : stream == 1 ? 16 : 8);
                }
            }

            internal override void Update(View v)
            {
                Dirty = false;
                int n = topology ? 0 : length, total = topology ? 0 : runCount;
                Span pos = default, color = default, tex = default;
                bool rebuild = false;
                for (int word = 0; word < active.Length; word++)
                {
                    uint bits = topology ? active[word] : changed[word] & active[word];
                    changed[word] = 0;
                    while (bits != 0)
                    {
                        int offset = word * 32 + Pop(ref bits);
                        int id = members[offset];
                        int i = topology ? dense[offset] = n++ : dense[offset];
                        ref var s = ref owner.At(id);
                        if (topology)
                        {
                            if (i == 0)
                            {
                                if (layer != s.Layer) Renderer.gameObject.layer = layer = s.Layer;
                                if (sortingLayer != s.SortingLayer) Renderer.sortingLayerID = sortingLayer = s.SortingLayer;
                                if (order != s.Order) Renderer.sortingOrder = order = s.Order;
                            }
                            var r = new Run { Texture = rows[id].Image.Texture, Legacy = s.Legacy, Smooth = s.Smooth,
                                Blend = s.Blend, Tint = s.Color, Opacity = s.Opacity, Tile = s.Tile, Start = i,
                                Layer = layers == null ? 0 : layers[offset] };
                            // Every destination reader needs its own grab, even beside the same variant.
                            if (i == 0 || s.Blend != DecorationBlendMode.None || !runs[total - 1].Matches(r))
                            {
                                if (total >= runCount || !runs[total].Matches(r) || runs[total].Start != i) rebuild = true;
                                runs[total++] = r;
                            }
                            runs[total - 1].End = i + 1;
                        }
                        Write(v, id, i, ref pos, ref color, ref tex);
                    }
                }
                topology = false;
                if (Visible != (n != 0)) Renderer.enabled = Visible = n != 0;
                if (n == 0) return;
                pos.Upload(mesh, positions, 0);
                color.Upload(mesh, colors, 1);
                tex.Upload(mesh, uv, 2);
                if (pos.Changed || length != n)
                {
                    // Cache bounds per 32 dense quads. Only dirty blocks and the
                    // shortened tail need another vertex scan.
                    int blocks = (n + 31) >> 5;
                    if (length != n) moved[blocks - 1] = true;
                    var min = positions[0];
                    var max = min;
                    for (int block = 0; block < blocks; block++)
                    {
                        if (moved[block])
                        {
                            moved[block] = false;
                            int start = block * 128;
                            int end = Math.Min(n * 4, start + 128);
                            Vector3 low = positions[start], high = low;
                            for (int i = start + 1; i < end; i++)
                            {
                                low = Vector3.Min(low, positions[i]);
                                high = Vector3.Max(high, positions[i]);
                            }
                            minima[block] = low;
                            maxima[block] = high;
                        }
                        min = Vector3.Min(min, minima[block]);
                        max = Vector3.Max(max, maxima[block]);
                    }
                    var next = new Bounds((min + max) * .5f, max - min + Vector3.one * .002f);
                    if (!mesh.bounds.Equals(next)) mesh.bounds = next;
                }
                bool layoutChanged = rebuild || total != runCount || length != n;
                if (layoutChanged)
                {
                    materials.Clear();
                    if (total > mesh.subMeshCount) mesh.subMeshCount = total;
                    // Unity logs a warning when a range overlaps one that is still stale.
                    for (int i = 0; i < runCount; i++) Clear(i);
                }
                if (layoutChanged)
                {
                    var bounds = mesh.bounds;
                    for (int i = 0; i < total; i++)
                    {
                        ref var run = ref runs[i];
                        Submesh(i, run, bounds);
                        materials.Add(v.Variant(run));
                    }
                    Renderer.SetSharedMaterials(materials);
                    for (int i = 0; i < total; i++)
                    {
                        runs[i].Apply(v.block);
                        Renderer.SetPropertyBlock(v.block, i);
                    }
                }
                runCount = total;
                length = n;
            }

            private void Write(View v, int id, int i, ref Span pos, ref Span color, ref Span tex)
            {
                ref var s = ref owner.At(id);
                var q = v.quads[id];
                var shape = rows[id].Image;
                if (s.Legacy && shape.Alternate) (q.A, q.B, q.C, q.D) = (q.B, q.C, q.D, q.A);
                bool flip = Vector3.Cross(q.B - q.A, q.C - q.A).z > 0;
                if (flip) (q.B, q.D) = (q.D, q.B);
                int j = i * 4;
                if (i >= length || !positions[j].Equals(q.A) || !positions[j + 1].Equals(q.B) ||
                    !positions[j + 2].Equals(q.C) || !positions[j + 3].Equals(q.D))
                {
                    positions[j] = q.A; positions[j + 1] = q.B;
                    positions[j + 2] = q.C; positions[j + 3] = q.D;
                    moved[i >> 5] = true;
                    pos.Add(mesh, positions, j, 0);
                }
                var tint = s.Legacy ? Tint(s) : Color.white;
                if (i >= length || !colors[j].Equals(tint))
                {
                    colors[j] = colors[j + 1] = colors[j + 2] = colors[j + 3] = tint;
                    color.Add(mesh, colors, j, 1);
                }
                Corners(s.Legacy, shape, out var a, out var b, out var c, out var d);
                if (flip) (b, d) = (d, b);
                if (i >= length || !uv[j].Equals(a) || !uv[j + 1].Equals(b) ||
                    !uv[j + 2].Equals(c) || !uv[j + 3].Equals(d))
                {
                    uv[j] = a; uv[j + 1] = b; uv[j + 2] = c; uv[j + 3] = d;
                    tex.Add(mesh, uv, j, 2);
                }
            }
        }
    }
}
