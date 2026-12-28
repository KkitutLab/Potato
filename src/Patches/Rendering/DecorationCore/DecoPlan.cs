using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ADOFAI;

namespace Potato;

internal sealed partial class DecoStore
{
    // What Classify found for one compiled program. Every return to edit replaces the store, so the next play of the same chart
    // starts from this instead of reading all events again. Images are not part of it: Prepare loads and checks them each time.
    private sealed class Plan
    {
        [Flags]
        private enum Row : byte { External = 1, CanSwap = 2, Position = 4, Rotation = 8, Scale = 16 }

        // Everything besides the events and the program that Classify reads.
        internal readonly struct Inputs : IEquatable<Inputs>
        {
            private readonly (scrDecorationManager, bool, bool, bool, bool, bool) scene;
            private readonly (bool, int, float) level;

            internal Inputs(scrDecorationManager manager)
            {
                var data = scnGame.instance?.levelData;
                scene = (manager, Main.Settings.InterleaveNativeImages, StockText(manager), HideAll, FreeOrder, NormalSpeed(true));
                level = data == null ? default : (data.legacyTween, data.version, data.camZoom);
            }

            public bool Equals(Inputs other) => scene.Equals(other.scene) && level.Equals(other.level);
        }

        // By VirtualFloorStore.Program, so a plan goes with its program.
        private static readonly ConditionalWeakTable<object, Plan> plans = new();

        private Inputs inputs;
        private bool kit;
        private VirtualFloorStore.SourceStamp[] stamps;
        private LevelEvent[] order;
        private Row[] rows;
        private Reject[] reasons;
        private int[] cause, members, barriers;
        private bool[] eligible, idle, layered, blending;
        private int[] ranks;
        // Nothing writes to these after Classify, except that Resolve adds the expressions it meets.
        private Dictionary<long, int> memberRanks;
        private Dictionary<int, HashSet<int>> slots;
        private Dictionary<string, int[]> resolved;
        private Dictionary<string, List<int>> tags;
        private Dictionary<LevelEvent, int> sources;

        private int Count => order.Length;

        internal static void Save(DecoStore store, VirtualFloorStore floors, bool[] eligible)
        {
            // Only the editor plays a chart again without loading it.
            if (floors.Program is not { } program || !preparing.HasValue || !EventData.Works) return;
            plans.Remove(program);
            int count = store.Count;
            var plan = new Plan
            {
                inputs = new(store.manager), kit = store.kit != null,
                order = new LevelEvent[count], stamps = new VirtualFloorStore.SourceStamp[count], rows = new Row[count], members = new int[count],
                reasons = (Reject[])store.Reasons.Clone(), cause = (int[])store.Cause.Clone(),
                eligible = (bool[])eligible.Clone(), idle = store.idle, layered = store.layered, blending = store.blending,
                ranks = store.Ranks, memberRanks = store.memberRanks, slots = store.Slots,
                resolved = store.resolved, tags = store.tags, sources = store.sources
            };
            var index = new Dictionary<Group, int>();
            var barriers = new List<int>();
            for (int id = 0; id < count; id++)
            {
                ref var s = ref store.states[id];
                plan.order[id] = s.Source;
                plan.stamps[id] = new(s.Source);
                plan.rows[id] = (s.External ? Row.External : 0) | (s.CanSwap ? Row.CanSwap : 0) |
                    (s.ChildPosition ? Row.Position : 0) | (s.ChildRotation ? Row.Rotation : 0) |
                    (s.ChildScale ? Row.Scale : 0);
                plan.members[id] = -1;
                if (store.groups[id] is not { } group) continue;
                if (!index.TryGetValue(group, out int n))
                {
                    index.Add(group, n = barriers.Count);
                    barriers.Add(group.Barrier);
                }
                plan.members[id] = n;
            }
            plan.barriers = barriers.ToArray();
            plans.Add(program, plan);
        }

        internal static void Clear() => plans.Clear();

        internal static Plan Find(scnGame game, VirtualFloorStore floors)
        {
            if (floors.Program is not { } program || !plans.TryGetValue(program, out var plan)) return null;
            if (plan.inputs.Equals(new(game.decManager)) && plan.Matches(game)) return plan;
            plans.Remove(program);
            return null;
        }

        private bool Matches(scnGame game)
        {
            int next = 0;
            foreach (var e in game.decorations)
            {
                if (!Include(e)) continue;
                if (next == Count || !stamps[next++].Matches(e)) return false;
            }
            return next == Count;
        }

        // A classified store and its eligible rows, or null when the plan does not fit the scene.
        internal DecoStore Open(scnGame game, out bool[] known)
        {
            known = null;
            var store = new DecoStore(Count, allocateMaps: false) { manager = game.decManager, kit = FloorObjectKit.Create(game.decManager) };
            if (store.kit != null != kit)
            {
                store.kit?.Dispose();
                return null;
            }
            store.Reasons = (Reject[])reasons.Clone();
            store.Cause = (int[])cause.Clone();
            (store.idle, store.layered, store.blending) = (idle, layered, blending);
            (store.Ranks, store.memberRanks, store.Slots) = (ranks, memberRanks, slots);
            (store.resolved, store.tags, store.sources) = (resolved, tags, sources);
            var made = new Group[barriers.Length];
            for (int i = 0; i < made.Length; i++) made[i] = new Group { Barrier = barriers[i] };
            store.groups = new Group[Count];
            for (int id = 0; id < Count; id++)
            {
                var row = rows[id];
                store.states[id] = new DecoState
                {
                    Source = order[id], External = (row & Row.External) != 0, CanSwap = (row & Row.CanSwap) != 0,
                    ChildPosition = (row & Row.Position) != 0, ChildRotation = (row & Row.Rotation) != 0, ChildScale = (row & Row.Scale) != 0
                };
                if (members[id] >= 0) store.groups[id] = made[members[id]];
            }
            known = (bool[])eligible.Clone();
            return store;
        }
    }
}
