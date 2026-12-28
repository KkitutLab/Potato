using System;
using UnityEngine.Scripting;

namespace Potato;

// Left alone, a collection in the middle of a song holds about 40 frames in a row for 3 ms each, and its last step
// stalls one more for 10 ms. What fills the heap is mostly the garbage of the load. This collects it in the first frames
// of the countdown and then leaves the heap alone until play itself has made a fair amount.
internal static class GcPace
{
    private const ulong CountdownSlice = 1_000_000, SongSlice = 500_000;
    private const long Worth = 16L << 20, Budget = 64L << 20;
    private static bool playing;
    private static int cycles;
    private static ulong slice;
    private static ulong normal;
    private static long floor, limit;

    internal static void Tick(scrController controller)
    {
        bool now = Main.Settings.GcAndResourceSweepOpt && controller && !controller.paused && controller.gameworld &&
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
            if (GC.GetTotalMemory(false) < limit) return;
            cycles = 1;
            slice = SongSlice;
        }
        if (!GarbageCollector.CollectIncremental(slice) && --cycles == 0) limit = (floor = GC.GetTotalMemory(false)) + Budget;
    }

    private static void Begin()
    {
        if (!GarbageCollector.isIncremental || GarbageCollector.GCMode != GarbageCollector.Mode.Enabled) return;
        playing = true;
        GarbageCollector.GCMode = GarbageCollector.Mode.Manual;
        // Unity goes on with a cycle by itself once it has begun.
        normal = GarbageCollector.incrementalTimeSliceNanoseconds;
        if (normal > SongSlice) GarbageCollector.incrementalTimeSliceNanoseconds = SongSlice;
        long used = GC.GetTotalMemory(false);
        floor = Math.Min(floor, used);
        limit = used + Budget;
        // A quick retry leaves nothing to collect. The first cycle may only finish one that began during the load,
        // which keeps what died since.
        cycles = used - floor > Worth ? 2 : 0;
        slice = CountdownSlice;
    }

    internal static void End()
    {
        if (!playing) return;
        playing = false;
        cycles = 0;
        if (GarbageCollector.incrementalTimeSliceNanoseconds == SongSlice) GarbageCollector.incrementalTimeSliceNanoseconds = normal;
        if (GarbageCollector.GCMode == GarbageCollector.Mode.Manual) GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
    }
}
