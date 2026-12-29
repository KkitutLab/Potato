using System;
using System.Collections.Generic;

namespace Potato;

// Decides where one camera's filters read and write in a frame. Unity hands each filter an image for its output and takes the
// source back afterwards. So a picture that passes by filters without a draw waits in the camera's own image, which Unity
// keeps until the end, or in one of two images of ours. Knows no engine objects, so a test can go through every chain.
internal struct FilterPlan
{
    // Joins have to be the last two: a head may only start a run, a local filter may be anywhere in it.
    internal enum Kind : byte { Foreign, Plain, Neutral, Head, Local }
    internal enum Act : byte { Stock, Draw, Rest }
    // Unity is the image that Unity passes: the source of a call, or its output.
    internal enum Place : sbyte { Unity = -1, Own, Other, First, Final }

    internal struct Pass
    {
        internal int Slot, Steps, Code;
        internal Kind Kind;
        // Part of a run that is already in the picture.
        internal bool Drawn;
    }

    internal struct Move
    {
        internal Act Act;
        internal Place From, To;
        // The run of a draw ends before this pass.
        internal int End;
    }

    internal const int Limit = 8;

    // Own: our images can take an output. Final: the camera's target is known and can take one early.
    // Loop: the chain starts on the image that it ends on.
    internal bool Own, Final, Loop;
    // Where the picture is for the next pass.
    internal Place Held;
    // The runs that have a program, by the codes of their filters, four bits each. Null when one program takes every run.
    // Each longer run comes with the shorter one.
    internal Dictionary<int, int> Runs;

    private readonly bool Ended => Held == Place.Final || Held == Place.First && Loop;
    private readonly Place Free => Held == Place.Own ? Place.Other : Place.Own;

    internal Move Next(Span<Pass> passes, int i)
    {
        ref var pass = ref passes[i];
        int count = passes.Length;
        if (pass.Drawn) return new Move { Act = Act.Rest, From = Held, To = Held };
        if (pass.Kind == Kind.Neutral && count > 1)
        {
            if (i == count - 1) return Ended ? new Move { Act = Act.Rest, From = Held, To = Held } : Put(Act.Stock, Place.Unity, i + 1);
            ref var next = ref passes[i + 1];
            bool rests = next.Kind == Kind.Neutral || next.Drawn;
            // An effect without our hook reads what Unity passes. The last filter must not read the image that it draws to.
            if (next.Kind == Kind.Foreign || !rests && i + 2 == count && Ended) return Put(Act.Stock, Place.Unity, i + 1);
            if (Held != Place.Unity) return new Move { Act = Act.Rest, From = Held, To = Held };
            return Put(Act.Stock, rests && Own ? Free : Place.Unity, i + 1);
        }
        if (pass.Kind >= Kind.Head && count > 1)
        {
            int steps = pass.Steps, run = pass.Code, end = i + 1, before = i, members = 1;
            for (int k = end; k < count; k++)
            {
                if (passes[k].Kind == Kind.Neutral) continue;
                run = run << 4 | passes[k].Code;
                if (passes[k].Kind != Kind.Local || steps + passes[k].Steps > Limit || Runs != null && !Runs.ContainsKey(run)) break;
                steps += passes[k].Steps;
                before = end;
                end = k + 1;
                members++;
            }
            int after = Real(passes, end);
            bool last = after == count && Final && !Ended;
            // The next reader, or Unity itself, looks at the output of the last member. Its own draw puts the picture there.
            if (!last && after == end && (after == count || passes[after].Kind == Kind.Foreign))
            {
                end = before;
                members--;
            }
            if (members > 1 && (last || Own)) return Put(Act.Draw, last ? Place.Final : Free, end);
        }
        var to = Place.Unity;
        int real = Real(passes, i + 1), neutral = real - i - 1;
        if (neutral > 0)
        {
            if (real == count && Final && !Ended) to = Place.Final;
            // Where the picture has to come back to Unity's image, one neutral filter does that with its own draw.
            else if (Own && neutral > (real == count || passes[real].Kind == Kind.Foreign ? 1 : 0)) to = Free;
        }
        // Both directions of the blur in one draw.
        return Put(pass.Kind == Kind.Local && pass.Steps == 2 ? Act.Draw : Act.Stock, to, i + 1);
    }

    private Move Put(Act act, Place to, int end)
    {
        var move = new Move { Act = act, From = Held, To = to, End = end };
        Held = to;
        return move;
    }

    private static int Real(ReadOnlySpan<Pass> passes, int i)
    {
        while (i < passes.Length && passes[i].Kind == Kind.Neutral) i++;
        return i;
    }
}
