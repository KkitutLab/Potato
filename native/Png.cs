using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Potato;

// Reads a PNG with 8-bit channels in a few hundred kilobytes: some rows are inflated, unfiltered and stored at once, bottom
// row first, or go to BC3 four at a time. Anything damaged returns false.
internal static unsafe class Png
{
    // How many bytes of rows are inflated at a time. They fit the second level cache of any processor.
    private const int Batch = 128 << 10;

    private static int Big(byte* p) => p[0] << 24 | p[1] << 16 | p[2] << 8 | p[3];

    internal static bool Decode(byte* file, int length, int width, int height, int kind, int step, byte* pixels, int wide, int high)
    {
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384 || kind is not (2 or 3 or 6) || step is not (0 or 3 or 4) || kind == 6 && step == 3 ||
            step == 0 && ((wide | high) % 4 != 0 || wide < width || high < height || wide - width > 8 || high - height > 8)) return false;
        uint* palette = stackalloc uint[256];
        int colors = 0;
        length = Check(file, length, kind == 3 ? palette : null, ref colors);
        if (length == 0 || kind == 3 && colors == 0) return false;
        int bpp = kind == 6 ? 4 : kind == 2 ? 3 : 1, stride = width * bpp, size = stride + 1, many = Math.Clamp(Batch / size, 1, height);
        // The vector loops may touch 16 bytes behind a row.
        byte* memory = (byte*)NativeMemory.Alloc((nuint)(size * (many + 1) + 64 + (step == 0 ? wide * 16 + 64 : 0)));
        var stream = new Inflater(file, length);
        try
        {
            byte* rows = memory + size, above = memory, band = rows + many * size + 64;
            new Span<byte>(above, size).Clear();
            for (int y = height - 1; y >= 0;)
            {
                int count = Math.Min(many, y + 1);
                if (!stream.Read(rows, count * size)) return false;
                for (byte* row = rows; count > 0; count--, y--, above = row, row += size)
                {
                    if (!Unfilter(row[0], row + 1, above + 1, stride, bpp)) return false;
                    byte* to = step != 0 ? pixels + (long)y * width * step : band + (y & 3) * wide * 4;
                    if (!Store(row + 1, to, width, bpp, step == 3 ? 3 : 4, palette, colors)) return false;
                    if (step != 0) continue;
                    new Span<uint>((uint*)to + width, wide - width).Fill(((uint*)to)[width - 1]);
                    if (y == height - 1) Above(to, band, y, wide, high, pixels);
                    if ((y & 3) == 0) Blocks.Row(band, wide * 4, wide, pixels + (long)(y >> 2) * wide * 4);
                }
                Unsafe.CopyBlockUnaligned(memory, above, (uint)size);
                above = memory;
            }
            return stream.Finished();
        }
        finally
        {
            stream.End();
            NativeMemory.Free(memory);
        }
    }

    // Texel rows above the image repeat its first row. Whole rows of blocks may consist of them.
    private static void Above(byte* row, byte* band, int y, int wide, int high, byte* pixels)
    {
        for (int more = high - 1; more > y; more--)
        {
            byte* to = band + (more & 3) * wide * 4;
            if (to != row) Unsafe.CopyBlockUnaligned(to, row, (uint)wide * 4);
            if ((more & 3) != 0) continue;
            for (int i = 0; i < 4; i++)
                if (band + i * wide * 4 != row) Unsafe.CopyBlockUnaligned(band + i * wide * 4, row, (uint)wide * 4);
            Blocks.Row(band, wide * 4, wide, pixels + (long)(more >> 2) * wide * 4);
        }
    }

    // The length up to the end chunk, or 0 if a chunk is damaged. The caller has checked which chunks there are.
    private static int Check(byte* file, int length, uint* palette, ref int colors)
    {
        bool data = false, ended = false;
        for (int p = 8; p <= length - 12;)
        {
            int n = Big(file + p), type = Big(file + p + 4);
            if (n < 0 || n > length - p - 12 || Inflater.CompressionNative_Crc32(0, file + p + 4, (uint)n + 4) != (uint)Big(file + p + 8 + n)) return 0;
            byte* from = file + p + 8;
            p += 12 + n;
            if (type == 0x49454e44) return data ? p : 0;
            if (type == 0x49444154)
            {
                if (ended) return 0;
                data |= n != 0;
                continue;
            }
            ended = data;
            if (palette == null) continue;
            if (type == 0x504c5445)
            {
                if (colors != 0 || n is 0 or > 768 || n % 3 != 0) return 0;
                colors = n / 3;
                for (int i = 0; i < colors; i++) palette[i] = from[i * 3] | (uint)from[i * 3 + 1] << 8 | (uint)from[i * 3 + 2] << 16 | 0xff000000;
            }
            if (type != 0x74524e53) continue;
            if (n > colors) return 0;
            for (int i = 0; i < n; i++) palette[i] = palette[i] & 0xffffff | (uint)from[i] << 24;
        }
        return 0;
    }

    private static bool Store(byte* from, byte* to, int width, int bpp, int step, uint* palette, int colors)
    {
        if (bpp == step) Unsafe.CopyBlockUnaligned(to, from, (uint)(width * step));
        else if (bpp == 3) Widen(from, to, width);
        else
        {
            byte most = 0;
            for (int x = 0; x < width; x++) most = Math.Max(most, from[x]);
            // The player may treat a missing color in its own way.
            if (most >= colors) return false;
            if (step == 4)
                for (int x = 0; x < width; x++) ((uint*)to)[x] = palette[from[x]];
            else
                for (int x = 0; x < width; x++, to += 3)
                {
                    uint color = palette[from[x]];
                    *(ushort*)to = (ushort)color;
                    to[2] = (byte)(color >> 16);
                }
        }
        return true;
    }

    // RGB to opaque RGBA.
    internal static void Widen(byte* from, byte* to, int width)
    {
        int x = 0;
        if (Ssse3.IsSupported)
        {
            var order = Vector128.Create((byte)0, 1, 2, 128, 3, 4, 5, 128, 6, 7, 8, 128, 9, 10, 11, 128);
            var alpha = Vector128.Create(0xff000000u).AsByte();
            // Each step reads 16 bytes and uses 12.
            for (; x <= width - 6; x += 4) Sse2.Store(to + x * 4, Ssse3.Shuffle(Sse2.LoadVector128(from + x * 3), order) | alpha);
        }
        for (; x < width; x++) ((uint*)to)[x] = from[x * 3] | (uint)from[x * 3 + 1] << 8 | (uint)from[x * 3 + 2] << 16 | 0xff000000;
    }

    private static bool Unfilter(int filter, byte* x, byte* up, int stride, int bpp)
    {
        int i = 0;
        switch (filter)
        {
            case 0: return true;
            case 1:
                if (bpp >= 3)
                {
                    var left = Vector128<byte>.Zero;
                    for (; i < stride; i += bpp) Put(x + i, left += Get(x + i), bpp);
                    return true;
                }
                for (i = 1; i < stride; i++) x[i] += x[i - 1];
                return true;
            case 2:
                for (; i <= stride - 16; i += 16) Vector128.Store(Vector128.Load(x + i) + Vector128.Load(up + i), x + i);
                for (; i < stride; i++) x[i] += up[i];
                return true;
            case 3:
                if (bpp >= 3 && Sse2.IsSupported)
                {
                    var left = Vector128<byte>.Zero;
                    for (; i < stride; i += bpp)
                    {
                        var top = Get(up + i);
                        // The instruction rounds up where the sum is odd.
                        left = Sse2.Average(left, top) - ((left ^ top) & Vector128<byte>.One) + Get(x + i);
                        Put(x + i, left, bpp);
                    }
                    return true;
                }
                for (; i < bpp; i++) x[i] += (byte)(up[i] >> 1);
                for (; i < stride; i++) x[i] += (byte)(x[i - bpp] + up[i] >> 1);
                return true;
            case 4:
                if (bpp >= 3 && Sse41.IsSupported)
                {
                    Vector128<short> left = default, corner = default;
                    for (; i < stride; i += bpp)
                    {
                        var top = Sse41.ConvertToVector128Int16(Get(up + i));
                        Vector128<short> p = top - corner, q = left - corner, r = Vector128.Abs(p + q);
                        p = Vector128.Abs(p);
                        q = Vector128.Abs(q);
                        var least = Sse2.Min(r, Sse2.Min(p, q));
                        var near = Sse41.BlendVariable(Sse41.BlendVariable(corner, top, Sse2.CompareEqual(least, q)), left, Sse2.CompareEqual(least, p));
                        var sum = Sse2.PackUnsignedSaturate(near, near) + Get(x + i);
                        Put(x + i, sum, bpp);
                        left = Sse41.ConvertToVector128Int16(sum);
                        corner = top;
                    }
                    return true;
                }
                for (; i < bpp; i++) x[i] += up[i];
                for (; i < stride; i++)
                {
                    int left = x[i - bpp], top = up[i], corner = up[i - bpp];
                    int p = Math.Abs(top - corner), q = Math.Abs(left - corner), r = Math.Abs(top + left - 2 * corner);
                    x[i] += (byte)(p <= q && p <= r ? left : q <= r ? top : corner);
                }
                return true;
            default: return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Get(byte* from) => Vector128.CreateScalar(*(uint*)from).AsByte();

    // With three bytes per pixel the fourth belongs to the next one, which is still to be read.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Put(byte* to, Vector128<byte> pixel, int bpp)
    {
        uint value = pixel.AsUInt32().ToScalar();
        if (bpp == 4)
        {
            *(uint*)to = value;
            return;
        }
        *(ushort*)to = (ushort)value;
        to[2] = (byte)(value >> 16);
    }
}

// Inflates the IDAT chunks of a checked file with the zlib that .NET contains.
internal unsafe struct Inflater
{
    private const string Library = "System.IO.Compression.Native";

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        internal byte* Input, Output, Message;
        internal void* Internal;
        internal uint InputLeft, OutputLeft;
    }

    [DllImport(Library)] private static extern int CompressionNative_InflateInit2_(State* state, int windowBits);
    [DllImport(Library)] private static extern int CompressionNative_Inflate(State* state, int flush);
    [DllImport(Library)] private static extern int CompressionNative_InflateEnd(State* state);
    [DllImport(Library)] internal static extern uint CompressionNative_Crc32(uint crc, byte* data, uint length);

    // zlib keeps the address of its state.
    private readonly State* state;
    private readonly byte* file;
    private readonly int length;
    private int chunk = 8;
    private bool started, ended;

    internal Inflater(byte* file, int length)
    {
        this.file = file;
        this.length = length;
        state = (State*)NativeMemory.AllocZeroed((nuint)sizeof(State));
        started = CompressionNative_InflateInit2_(state, 15) == 0;
    }

    internal bool Read(byte* to, int count)
    {
        state->Output = to;
        state->OutputLeft = (uint)count;
        while (state->OutputLeft != 0)
            if (!Step()) return false;
        return true;
    }

    // Whether the stream ends here with a correct checksum, which zlib compares, and nothing follows it.
    internal bool Finished()
    {
        byte more;
        state->Output = &more;
        state->OutputLeft = 1;
        while (!ended)
            if (!Step() || state->OutputLeft == 0) return false;
        return state->InputLeft == 0 && !Next();
    }

    private bool Step()
    {
        if (!started || ended || state->InputLeft == 0 && !Next()) return false;
        int result = CompressionNative_Inflate(state, 0);
        ended = result == 1;
        return result is 0 or 1;
    }

    private bool Next()
    {
        while (chunk < length)
        {
            byte* p = file + chunk;
            int n = p[0] << 24 | p[1] << 16 | p[2] << 8 | p[3];
            chunk += 12 + n;
            if (n == 0 || p[4] != 'I' || p[5] != 'D' || p[6] != 'A' || p[7] != 'T') continue;
            state->Input = p + 8;
            state->InputLeft = (uint)n;
            return true;
        }
        return false;
    }

    internal void End()
    {
        if (started) CompressionNative_InflateEnd(state);
        NativeMemory.Free(state);
    }
}
