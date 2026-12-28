using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Potato;

// BlockCodec.Encode with vector instructions. Every float operation is the one there, in the same order, so the blocks are
// the same bit for bit. See BlockCodec for what the steps mean.
internal static unsafe class Blocks
{
    internal static void Encode(byte* pixels, int width, int step, byte* blocks, int first, int last)
    {
        if (!Sse41.IsSupported)
        {
            BlockCodec.Encode((IntPtr)pixels, width, step, (IntPtr)blocks, first, last);
            return;
        }
        byte* band = step == 4 ? null : (byte*)NativeMemory.Alloc((nuint)width * 16);
        for (int y = first; y < last; y++)
        {
            byte* rows = pixels + (long)y * 4 * width * step;
            for (int i = 0; band != null && i < 4; i++) Png.Widen(rows + (long)i * width * 3, band + i * width * 4, width);
            Row(band != null ? band : rows, width * 4, width, blocks + (long)y * width * 4);
        }
        NativeMemory.Free(band);
    }

    // One row of blocks from four rows of RGBA.
    internal static void Row(byte* rows, int stride, int width, byte* blocks)
    {
        if (!Sse41.IsSupported)
        {
            BlockCodec.Encode((IntPtr)rows, width, 4, (IntPtr)blocks, 0, 1);
            return;
        }
        ulong* to = (ulong*)blocks;
        uint* block = stackalloc uint[16];
        for (int x = 0; x < width; x += 4, to += 2)
        {
            byte* from = rows + x * 4;
            Vector128<uint> a = Vector128.Load((uint*)from), b = Vector128.Load((uint*)(from + stride)),
                c = Vector128.Load((uint*)(from + 2 * stride)), d = Vector128.Load((uint*)(from + 3 * stride)), one = Vector128.Shuffle(a, Vector128<uint>.Zero);
            if (((a ^ one) | (b ^ one) | (c ^ one) | (d ^ one)) == Vector128<uint>.Zero)
            {
                uint color = one.ToScalar();
                to[0] = (color >> 24) * 0x101UL;
                to[1] = BlockCodec.Solid(color);
                continue;
            }
            // Least and most of every channel.
            Vector128<byte> low = Sse2.Min(Sse2.Min(a.AsByte(), b.AsByte()), Sse2.Min(c.AsByte(), d.AsByte())),
                high = Sse2.Max(Sse2.Max(a.AsByte(), b.AsByte()), Sse2.Max(c.AsByte(), d.AsByte()));
            low = Sse2.Min(low, Sse2.Shuffle(low.AsUInt32(), 0x4e).AsByte());
            high = Sse2.Max(high, Sse2.Shuffle(high.AsUInt32(), 0x4e).AsByte());
            uint min = Sse2.Min(low, Sse2.Shuffle(low.AsUInt32(), 0xb1).AsByte()).AsUInt32().ToScalar(),
                max = Sse2.Max(high, Sse2.Shuffle(high.AsUInt32(), 0xb1).AsByte()).AsUInt32().ToScalar();
            to[0] = Alpha(a, b, c, d, (int)(min >> 24), (int)(max >> 24));
            if (((min ^ max) & 0xffffff) == 0) to[1] = BlockCodec.Solid(min & 0xffffff);
            else if (min >> 24 != 0) to[1] = Color(a, b, c, d, min, max);
            else
            {
                // Transparent pixels are left out there.
                a.Store(block);
                b.Store(block + 4);
                c.Store(block + 8);
                d.Store(block + 12);
                to[1] = BlockCodec.Color((byte*)block);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Alpha(Vector128<uint> a, Vector128<uint> b, Vector128<uint> c, Vector128<uint> d, int min, int max)
    {
        ulong ends = (ulong)(uint)(max | min << 8);
        if (min == max) return ends;
        var top = Vector128.Create(max);
        var scale = Vector128.Create(7f / (max - min));
        var half = Vector128.Create(.5f);
        Vector128<int> Steps(Vector128<uint> p) => Sse2.ConvertToVector128Int32WithTruncation(Sse2.ConvertToVector128Single(top - (p >>> 24).AsInt32()) * scale + half);
        var steps = Sse2.PackSignedSaturate(Sse2.PackSignedSaturate(Steps(a), Steps(b)), Sse2.PackSignedSaturate(Steps(c), Steps(d))).AsByte();
        steps = Ssse3.Shuffle(Vector128.Create((byte)0, 2, 3, 4, 5, 6, 7, 1, 0, 0, 0, 0, 0, 0, 0, 0), steps);
        // Three bits each: two make 6, four make 12.
        var fours = Sse2.MultiplyAddAdjacent(Ssse3.MultiplyAddAdjacent(steps, Vector128.Create((short)0x0801).AsSByte()), Vector128.Create(0x00400001).AsInt16()).AsUInt32();
        ulong bits = fours.ToScalar() | (ulong)fours.GetElement(1) << 12 | (ulong)fours.GetElement(2) << 24 | (ulong)fours.GetElement(3) << 36;
        return ends | bits << 16;
    }

    // No pixel is transparent and at least one channel has two values.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Color(Vector128<uint> a, Vector128<uint> b, Vector128<uint> c, Vector128<uint> d, uint min, uint max)
    {
        // Sixteen reds, greens and blues.
        var order = Vector128.Create((byte)0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15);
        Vector128<uint> p = Ssse3.Shuffle(a.AsByte(), order).AsUInt32(), q = Ssse3.Shuffle(b.AsByte(), order).AsUInt32(),
            s = Ssse3.Shuffle(c.AsByte(), order).AsUInt32(), t = Ssse3.Shuffle(d.AsByte(), order).AsUInt32();
        Vector128<uint> pq = Sse2.UnpackLow(p, q), st = Sse2.UnpackLow(s, t);
        Vector128<byte> reds = Sse2.UnpackLow(pq.AsUInt64(), st.AsUInt64()).AsByte(), greens = Sse2.UnpackHigh(pq.AsUInt64(), st.AsUInt64()).AsByte(),
            blues = Sse2.UnpackLow(Sse2.UnpackHigh(p, q).AsUInt64(), Sse2.UnpackHigh(s, t).AsUInt64()).AsByte();
        int r = Sum(reds), g = Sum(greens), z = Sum(blues);
        int dr = (int)(max & 255) - (int)(min & 255), dg = (int)(max >> 8 & 255) - (int)(min >> 8 & 255), db = (int)(max >> 16 & 255) - (int)(min >> 16 & 255);
        int widest = dr >= dg ? dr >= db ? 0 : 2 : dg >= db ? 1 : 2;
        var wide = widest == 0 ? reds : widest == 1 ? greens : blues;
        var middle = Vector128.Create((short)(widest == 0 ? r : widest == 1 ? g : z));
        Vector128<short> rl = Low(reds), rh = High(reds), gl = Low(greens), gh = High(greens), bl = Low(blues), bh = High(blues),
            dl = (Low(wide) << 4) - middle, dh = (High(wide) << 4) - middle;
        int cr = Vector128.Sum(Sse2.MultiplyAddAdjacent(rl, dl) + Sse2.MultiplyAddAdjacent(rh, dh)),
            cg = Vector128.Sum(Sse2.MultiplyAddAdjacent(gl, dl) + Sse2.MultiplyAddAdjacent(gh, dh)),
            cb = Vector128.Sum(Sse2.MultiplyAddAdjacent(bl, dl) + Sse2.MultiplyAddAdjacent(bh, dh));
        float scale = 1f / (widest == 0 ? cr : widest == 1 ? cg : cb), x = cr * scale, y = cg * scale, w = cb * scale;
        float share = 1f / 16, mr = r * share, mg = g * share, mb = z * share, zero = mr * x + mg * y + mb * w;
        Vector128<float> xs = Vector128.Create(x), ys = Vector128.Create(y), ws = Vector128.Create(w);
        Vector128<float> Along(Vector128<short> red, Vector128<short> green, Vector128<short> blue) => Float(red) * xs + Float(green) * ys + Float(blue) * ws;
        Vector128<float> e = Along(rl, gl, bl), f = Along(Shift(rl), Shift(gl), Shift(bl)), h = Along(rh, gh, bh), k = Along(Shift(rh), Shift(gh), Shift(bh));
        Vector128<float> least = Sse.Min(Sse.Min(e, f), Sse.Min(h, k)), most = Sse.Max(Sse.Max(e, f), Sse.Max(h, k));
        least = Sse.Min(least, Sse.Shuffle(least, least, 0x4e));
        most = Sse.Max(most, Sse.Shuffle(most, most, 0x4e));
        float from = Sse.Min(least, Sse.Shuffle(least, least, 0xb1)).ToScalar(), to = Sse.Max(most, Sse.Shuffle(most, most, 0xb1)).ToScalar();
        float length = 1 / (x * x + y * y + w * w);
        from = (from - zero) * length;
        to = (to - zero) * length;
        uint first = BlockCodec.Short(mr + x * to, mg + y * to, mb + w * to), second = BlockCodec.Short(mr + x * from, mg + y * from, mb + w * from);
        if (first == second) return first | second << 16;
        int fr = BlockCodec.Wide((int)(first >> 11), 5), fg = BlockCodec.Wide((int)(first >> 5 & 63), 6), fb = BlockCodec.Wide((int)(first & 31), 5);
        int er = BlockCodec.Wide((int)(second >> 11), 5) - fr, eg = BlockCodec.Wide((int)(second >> 5 & 63), 6) - fg, eb = BlockCodec.Wide((int)(second & 31), 5) - fb;
        var by = Vector128.Create(3f / (er * er + eg * eg + eb * eb));
        var start = Vector128.Create(fr * er + fg * eg + fb * eb);
        Vector128<short> redGreen = Vector128.Create(er & 0xffff | eg << 16).AsInt16(), blueOnly = Vector128.Create(eb & 0xffff).AsInt16();
        Vector128<float> one = Vector128.Create(.5f), two = Vector128.Create(1.5f), three = Vector128.Create(2.5f);
        // How many of the three limits a pixel reaches, as a negative number.
        Vector128<int> Steps(Vector128<short> rg, Vector128<short> blue)
        {
            var at = Sse2.ConvertToVector128Single(Sse2.MultiplyAddAdjacent(rg, redGreen) + Sse2.MultiplyAddAdjacent(blue, blueOnly) - start) * by;
            return (Sse.CompareGreaterThanOrEqual(at, one).AsInt32() + Sse.CompareGreaterThanOrEqual(at, two).AsInt32()) + Sse.CompareGreaterThanOrEqual(at, three).AsInt32();
        }
        var none = Vector128<short>.Zero;
        var steps = Sse2.PackSignedSaturate(
            Sse2.PackSignedSaturate(Steps(Sse2.UnpackLow(rl, gl), Sse2.UnpackLow(bl, none)), Steps(Sse2.UnpackHigh(rl, gl), Sse2.UnpackHigh(bl, none))),
            Sse2.PackSignedSaturate(Steps(Sse2.UnpackLow(rh, gh), Sse2.UnpackLow(bh, none)), Steps(Sse2.UnpackHigh(rh, gh), Sse2.UnpackHigh(bh, none))));
        // Along the line the steps are 0, 2, 3, 1.
        var picks = Ssse3.Shuffle(Vector128.Create((byte)0, 2, 3, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), (-steps).AsByte());
        var fours = Sse2.MultiplyAddAdjacent(Ssse3.MultiplyAddAdjacent(picks, Vector128.Create((short)0x0401).AsSByte()), Vector128.Create(0x00100001).AsInt16());
        uint bits = Ssse3.Shuffle(fours.AsByte(), Vector128.Create((byte)0, 4, 8, 12, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128)).AsUInt32().ToScalar();
        return first | second << 16 | (ulong)bits << 32;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Sum(Vector128<byte> v)
    {
        var halves = Sse2.SumAbsoluteDifferences(v, Vector128<byte>.Zero);
        return halves.GetElement(0) + halves.GetElement(4);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Low(Vector128<byte> v) => Sse2.UnpackLow(v, Vector128<byte>.Zero).AsInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> High(Vector128<byte> v) => Sse2.UnpackHigh(v, Vector128<byte>.Zero).AsInt16();

    // The upper four values below.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Shift(Vector128<short> v) => Sse2.UnpackHigh(v.AsInt64(), v.AsInt64()).AsInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Float(Vector128<short> v) => Sse2.ConvertToVector128Single(Sse41.ConvertToVector128Int32(v));
}
