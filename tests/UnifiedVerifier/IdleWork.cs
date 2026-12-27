using System;
using Potato;

internal sealed partial class VirtualFixture
{
    // Work that repeats every frame although its result stays the same.
    internal static void IdleWork()
    {
        object title = new(), other = new();
        FixedFrameOverhead.Forget();
        Check(FixedFrameOverhead.MayShow(title, true, 10), "A text appears at once");
        Check(!FixedFrameOverhead.MayShow(title, true, 10.01f) && !FixedFrameOverhead.MayShow(title, true, 10.24f), "A text that another mod hides again stays hidden");
        Check(FixedFrameOverhead.MayShow(title, true, 10.26f) && !FixedFrameOverhead.MayShow(title, true, 10.3f), "It gets another chance now and then");
        Check(FixedFrameOverhead.MayShow(title, false, 10.31f) && FixedFrameOverhead.MayShow(title, true, 10.32f), "The game's own switching stays immediate");
        Check(FixedFrameOverhead.MayShow(other, true, 10.33f), "Another text does not wait");

        Check(RewiredOpt.Interval(false, false) == .25f && RewiredOpt.Interval(true, true) == 0 &&
            RewiredOpt.Interval(true, false) is > 0 and <= .01f, "Input polling");

        Check(FixedFrameOverhead.NewBlock(title, 5) && !FixedFrameOverhead.NewBlock(title, 5) && FixedFrameOverhead.NewBlock(title, 5.02) &&
            FixedFrameOverhead.NewBlock(other, 5.02) && FixedFrameOverhead.NewBlock(title, 5.02) && FixedFrameOverhead.NewBlock(title, 0), "Audio blocks");
        FixedFrameOverhead.Forget();
        Console.WriteLine("Hidden title, resting joystick and audio blocks PASS");
    }
}
