using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Potato;

// Takes the rows of an image as RGBA, the top one (y = height - 1) first, and writes them as BC3 whose sides are multiples
// of 4. Holds a few rows only. The blocks are those that TexturePrefetch.Pack makes of the whole image.
internal sealed unsafe class Packer : IDisposable
{
    // How the sides become multiples of 4: the last column and row repeat, or those on the other side of a repeating
    // texture do for the first half of the added ones, or the image is resized.
    internal const int Edge = 0, Wrap = 1, Resize = 2;
    private readonly int width, height, wide, high, mode, stride, top;
    private readonly byte* blocks, memory, band, tail;
    // Only for resizing. The next row of the result, and for every column the pixels to mix and the weight of the second.
    private readonly Packer result;
    private readonly int* columns;
    private int next;

    internal static bool Fits(int width, int height, int wide, int high, int mode) => (wide | high) % 4 == 0 && wide > 0 && high > 0 && (mode == Resize ?
        Math.Abs(wide - width) <= 2 && Math.Abs(high - height) <= 2 : wide >= width && high >= height && wide - width <= 8 && high - height <= 8);

    internal Packer(int width, int height, int wide, int high, int mode, byte* blocks)
    {
        (this.width, this.height, this.wide, this.high, this.mode) = (width, height, wide, high, mode);
        this.blocks = blocks;
        if (mode != Resize)
        {
            stride = wide * 4;
            // The blocks with added rows come last, because these may be copies of the last row to arrive.
            top = high == height ? height : height & ~3;
            memory = (byte*)NativeMemory.Alloc((nuint)(4 + high - top) * (nuint)stride + 64);
            band = memory;
            tail = memory + 4 * stride;
            return;
        }
        stride = width * 4 + 64;
        memory = (byte*)NativeMemory.Alloc((nuint)(2 * stride + wide * 12));
        columns = (int*)(memory + 2 * stride);
        result = new Packer(wide, high, wide, high, Edge, blocks);
        next = high - 1;
        for (int x = 0; x < wide; x++) (columns[x * 3], columns[x * 3 + 1], columns[x * 3 + 2]) = Mix(x, width, wide);
    }

    public void Dispose()
    {
        result?.Dispose();
        NativeMemory.Free(memory);
    }

    // Where row y belongs. The rows that Done has not taken yet stay.
    internal byte* Place(int y) => mode == Resize ? memory + (y & 1) * stride : y >= top ? tail + (long)(y - top) * stride : band + (y & 3) * stride;

    internal void Done(int y)
    {
        if (mode == Resize)
        {
            for (; next >= 0; next--)
            {
                var (first, second, weight) = Mix(next, height, high);
                if (first != y) return;
                Row(Place(first), Place(second), weight, result.Place(next));
                result.Done(next);
            }
            return;
        }
        uint* row = (uint*)Place(y);
        for (int x = width; x < wide; x++) row[x] = row[Source(x, width, wide)];
        if (y < top && (y & 3) == 0) Blocks.Row(band, stride, wide, blocks + (long)(y >> 2) * stride);
        if (y != 0) return;
        for (int more = height; more < high; more++) Unsafe.CopyBlockUnaligned(Place(more), Place(Source(more, height, high)), (uint)stride);
        for (int more = top; more < high; more += 4) Blocks.Row(Place(more), stride, wide, blocks + (long)(more >> 2) * stride);
    }

    // As in PaddedImages.Spread.
    private int Source(int i, int side, int full) => mode == Edge || i >= (side + full + 1) / 2 ? side - 1 : 0;

    // As in BlockCodec.Resize: the two pixels of the image nearest to one of the result, and the weight of the second of 256.
    private static (int First, int Second, int Weight) Mix(int i, int from, int to)
    {
        double place = (i + 0.5) * ((double)from / to) - 0.5;
        int first = (int)Math.Floor(place);
        return first < 0 ? (0, 0, 0) : first >= from - 1 ? (from - 1, from - 1, 0) : (first, first + 1, (int)Math.Round((place - first) * 256.0));
    }

    private void Row(byte* row0, byte* row1, int down, byte* to)
    {
        int up = 256 - down;
        uint* a = (uint*)row0, b = (uint*)row1, o = (uint*)to;
        // 16-bit products are signed, so the sums of the first step are moved below zero.
        var vertical = Vector128.Create(up | down << 16).AsInt16();
        Vector128<int> half = Vector128.Create(32768), round = Vector128.Create(32768 * 256 + 32768);
        for (int x = 0; x < wide; x++)
        {
            int left = columns[x * 3], right = columns[x * 3 + 1], across = columns[x * 3 + 2];
            uint c00 = a[left], c10 = a[right], c01 = b[left], c11 = b[right];
            if (c00 == c10 && c00 == c01 && c00 == c11)
            {
                o[x] = c00;
                continue;
            }
            if ((c00 & c10 & c01 & c11) >> 24 != 255)
            {
                o[x] = Clear(c00, c10, c01, c11, (256 - across) * up, across * up, (256 - across) * down, across * down);
                continue;
            }
            var horizontal = Vector128.Create(256 - across | across << 16).AsInt16();
            var upper = Sse2.MultiplyAddAdjacent(Sse41.ConvertToVector128Int16(Sse2.UnpackLow(Vector128.CreateScalar(c00).AsByte(), Vector128.CreateScalar(c10).AsByte())), horizontal);
            var lower = Sse2.MultiplyAddAdjacent(Sse41.ConvertToVector128Int16(Sse2.UnpackLow(Vector128.CreateScalar(c01).AsByte(), Vector128.CreateScalar(c11).AsByte())), horizontal);
            var both = Sse2.PackSignedSaturate(upper - half, lower - half);
            var sum = Sse2.MultiplyAddAdjacent(Sse2.UnpackLow(both, Sse2.UnpackHigh(both.AsInt64(), both.AsInt64()).AsInt16()), vertical) + round >>> 16;
            var words = Sse2.PackSignedSaturate(sum, sum);
            o[x] = Sse2.PackUnsignedSaturate(words, words).AsUInt32().ToScalar();
        }
    }

    // Colors weigh as much as they are opaque, unless nothing is.
    private static uint Clear(uint c00, uint c10, uint c01, uint c11, int w00, int w10, int w01, int w11)
    {
        long a00 = (c00 >> 24) * (long)w00, a10 = (c10 >> 24) * (long)w10, a01 = (c01 >> 24) * (long)w01, a11 = (c11 >> 24) * (long)w11, sum = a00 + a10 + a01 + a11, half = sum >> 1;
        uint alpha = (uint)(sum + 32768 >> 16), color = alpha << 24;
        for (int shift = 0; shift < 24; shift += 8)
        {
            long p00 = c00 >> shift & 255, p10 = c10 >> shift & 255, p01 = c01 >> shift & 255, p11 = c11 >> shift & 255;
            color |= (uint)(byte)(alpha == 0 ? p00 * w00 + p10 * w10 + p01 * w01 + p11 * w11 + 32768 >> 16 : (p00 * a00 + p10 * a10 + p01 * a01 + p11 * a11 + half) / sum) << shift;
        }
        return color;
    }
}
