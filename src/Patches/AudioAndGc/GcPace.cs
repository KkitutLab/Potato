using System;
using UnityEngine;
using UnityEngine.Scripting;

namespace Potato;

// Left alone, a collection in the middle of a song holds about 40 frames in a row for 3 ms each, and its last step
// stalls one more for 10 ms. What fills the heap is mostly the garbage of the load. This collects it in the first frames
// of the countdown and then leaves the heap alone until play itself has made a fair amount.
internal static class GcPace
{
    private const ulong Slice = 500_000;
    private const long Worth = 16L << 20, Budget = 64L << 20;
    private static bool playing, hooked;
    private static int cycles, seen = -1, checks;
    private static ulong normal;
    // Starts at 0 so the first attempt after a load always collects the loading garbage.
    private static long floor, limit;

    internal static void Tick(scrController controller)
    {
        bool now = Main.Settings.GcAndResourceSweepOpt && !Main.Settings.ExperimentalDeferGcInPlay &&
            !GcStutterManagerModule.HasConflict && Application.isFocused &&
            controller && !controller.paused && controller.gameworld &&
            controller.stateMachine?.GetState() is States.Countdown or States.Checkpoint or States.PlayerControl;
        if (now != playing)
        {
            if (now) Begin();
            else End();
        }
        if (!playing) return;
        // Something else took over the collector.
        if (GarbageCollector.GCMode != GarbageCollector.Mode.Manual) { cycles = 0; return; }
        if (cycles == 0)
        {
            if ((++checks & 63) != 0 || GC.GetTotalMemory(false) < limit) return;
            cycles = 1;
        }
        // One call begins a cycle. Unity then goes on with it each frame, and further calls would run its last step twice.
        if (seen < 0)
        {
            seen = GC.CollectionCount(0);
            if (!GarbageCollector.CollectIncremental(Slice) && GC.CollectionCount(0) == seen)
            {
                seen = -1;
                if (--cycles == 0) limit = (floor = GC.GetTotalMemory(false)) + Budget;
                return;
            }
        }
        if (GC.CollectionCount(0) == seen) return;
        seen = -1;
        if (--cycles == 0) limit = (floor = GC.GetTotalMemory(false)) + Budget;
    }

    private static void Begin()
    {
        if (!GarbageCollector.isIncremental || GarbageCollector.GCMode != GarbageCollector.Mode.Enabled) return;
        if (!hooked)
        {
            hooked = true;
            Application.quitting += End;
        }
        playing = true;
        GarbageCollector.GCMode = GarbageCollector.Mode.Manual;
        normal = GarbageCollector.incrementalTimeSliceNanoseconds;
        if (normal > Slice) GarbageCollector.incrementalTimeSliceNanoseconds = Slice;
        long used = GC.GetTotalMemory(false);
        floor = Math.Min(floor, used);
        limit = used + Budget;
        // A quick retry leaves nothing to collect. The first cycle may only finish one that began during the load,
        // which keeps what died since.
        cycles = used - floor > Worth ? 2 : 0;
        seen = -1;
        checks = 0;
    }

    internal static void End()
    {
        if (!playing) return;
        playing = false;
        cycles = 0;
        seen = -1;
        if (GarbageCollector.incrementalTimeSliceNanoseconds == Slice) GarbageCollector.incrementalTimeSliceNanoseconds = normal;
        if (GarbageCollector.GCMode == GarbageCollector.Mode.Manual) GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
    }
}
