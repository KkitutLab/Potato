using System;

namespace Potato;

// BC3 (DXT5), one byte per pixel instead of four. Alpha has its own eight steps and color four, both between the ends of
// each 4x4 block. Plain integer and float code, so all platforms get the same encoder.
internal static unsafe class BlockCodec
{
    internal const int MinAlignSide = 256;

    internal static int Align4(int side) => (side + 2) & ~3;

    internal static bool CanPack(int width, int height, int maxSide)
    {
        if (width <= 0 || height <= 0 || width > maxSide || height > maxSide) return false;
        if ((width | height) % 4 == 0) return true;
        return Math.Min(width, height) >= MinAlignSide && Align4(width) <= maxSide && Align4(height) <= maxSide;
    }

    // Center-aligned bilinear resize for RGB24 (step=3) or RGBA32 (step=4). Premultiplies alpha on mixed edges to avoid dark halos.
    internal static void Resize(IntPtr src, int srcW, int srcH, int step, IntPtr dst, int dstW, int dstH, bool parallel = false)
    {
        var x0 = new int[dstW];
        var x1 = new int[dstW];
        var tx = new int[dstW];
        double scaleX = (double)srcW / dstW, scaleY = (double)srcH / dstH;
        for (int x = 0; x < dstW; x++)
        {
            double u = (x + 0.5) * scaleX - 0.5;
            int a = (int)Math.Floor(u);
            if (a < 0) { x0[x] = x1[x] = 0; tx[x] = 0; }
            else if (a >= srcW - 1) { x0[x] = x1[x] = srcW - 1; tx[x] = 0; }
            else { x0[x] = a; x1[x] = a + 1; tx[x] = (int)Math.Round((u - a) * 256.0); }
        }
        int srcStride = srcW * step, dstStride = dstW * step;
        void Row(int y)
        {
            double v = (y + 0.5) * scaleY - 0.5;
            int y0 = (int)Math.Floor(v), y1, ty;
            if (y0 < 0) { y0 = y1 = 0; ty = 0; }
            else if (y0 >= srcH - 1) { y0 = y1 = srcH - 1; ty = 0; }
            else { y1 = y0 + 1; ty = (int)Math.Round((v - y0) * 256.0); }
            int iy = 256 - ty;
            byte* row0 = (byte*)src + (long)y0 * srcStride;
            byte* row1 = (byte*)src + (long)y1 * srcStride;
            byte* outRow = (byte*)dst + (long)y * dstStride;
            if (step == 4)
            {
                for (int x = 0; x < dstW; x++)
                {
                    int ox0 = x0[x] << 2, ox1 = x1[x] << 2;
                    uint c00 = *(uint*)(row0 + ox0), c10 = *(uint*)(row0 + ox1);
                    uint c01 = *(uint*)(row1 + ox0), c11 = *(uint*)(row1 + ox1);
                    byte* o = outRow + (x << 2);
                    if (c00 == c10 && c00 == c01 && c00 == c11) { *(uint*)o = c00; continue; }
                    int fx = tx[x], ix = 256 - fx;
                    int w00 = ix * iy, w10 = fx * iy, w01 = ix * ty, w11 = fx * ty;
                    byte* p00 = row0 + ox0, p10 = row0 + ox1, p01 = row1 + ox0, p11 = row1 + ox1;
                    int a00 = p00[3], a10 = p10[3], a01 = p01[3], a11 = p11[3];
                    long aSum = (long)a00 * w00 + (long)a10 * w10 + (long)a01 * w01 + (long)a11 * w11;
                    int outA = (int)((aSum + 32768) >> 16);
                    if (outA == 0 || (a00 & a10 & a01 & a11) == 255)
                    {
                        o[0] = (byte)((p00[0] * w00 + p10[0] * w10 + p01[0] * w01 + p11[0] * w11 + 32768) >> 16);
                        o[1] = (byte)((p00[1] * w00 + p10[1] * w10 + p01[1] * w01 + p11[1] * w11 + 32768) >> 16);
                        o[2] = (byte)((p00[2] * w00 + p10[2] * w10 + p01[2] * w01 + p11[2] * w11 + 32768) >> 16);
                        o[3] = (byte)outA;
                    }
                    else
                    {
                        long aw00 = (long)a00 * w00, aw10 = (long)a10 * w10, aw01 = (long)a01 * w01, aw11 = (long)a11 * w11;
                        long half = aSum >> 1;
                        o[0] = (byte)((p00[0] * aw00 + p10[0] * aw10 + p01[0] * aw01 + p11[0] * aw11 + half) / aSum);
                        o[1] = (byte)((p00[1] * aw00 + p10[1] * aw10 + p01[1] * aw01 + p11[1] * aw11 + half) / aSum);
                        o[2] = (byte)((p00[2] * aw00 + p10[2] * aw10 + p01[2] * aw01 + p11[2] * aw11 + half) / aSum);
                        o[3] = (byte)outA;
                    }
                }
            }
            else
            {
                for (int x = 0; x < dstW; x++)
                {
                    int fx = tx[x], ix = 256 - fx;
                    int w00 = ix * iy, w10 = fx * iy, w01 = ix * ty, w11 = fx * ty;
                    byte* p00 = row0 + x0[x] * 3, p10 = row0 + x1[x] * 3;
                    byte* p01 = row1 + x0[x] * 3, p11 = row1 + x1[x] * 3;
                    byte* o = outRow + x * 3;
                    o[0] = (byte)((p00[0] * w00 + p10[0] * w10 + p01[0] * w01 + p11[0] * w11 + 32768) >> 16);
                    o[1] = (byte)((p00[1] * w00 + p10[1] * w10 + p01[1] * w01 + p11[1] * w11 + 32768) >> 16);
                    o[2] = (byte)((p00[2] * w00 + p10[2] * w10 + p01[2] * w01 + p11[2] * w11 + 32768) >> 16);
                }
            }
        }
        if (parallel && dstH >= 512)
        {
            const int strip = 64;
            int chunks = (dstH + strip - 1) / strip;
            System.Threading.Tasks.Parallel.For(0, chunks, c =>
            {
                int first = c * strip, last = Math.Min(dstH, first + strip);
                for (int y = first; y < last; y++) Row(y);
            });
        }
        else for (int y = 0; y < dstH; y++) Row(y);
    }

    // For every 8-bit value, the two 5 or 6-bit ends whose third step is nearest to it: first << 8 | second.
    private static readonly ushort[] five = Pairs(5), six = Pairs(6);

    private static ushort[] Pairs(int bits)
    {
        var pairs = new ushort[256];
        for (int value = 0; value < 256; value++)
        {
            int least = int.MaxValue;
            for (int a = 0; a < 1 << bits; a++)
                for (int b = 0; b < 1 << bits; b++)
                {
                    int x = Wide(a, bits), y = Wide(b, bits);
                    // Hardware may round a step differently, more so between ends that are far apart.
                    int error = Math.Abs(2 * x + y - 3 * value) * 16 + Math.Abs(x - y);
                    if (error >= least) continue;
                    least = error;
                    pairs[value] = (ushort)(a << 8 | b);
                }
        }
        return pairs;
    }

    internal static int Wide(int value, int bits) => value << 8 - bits | value >> 2 * bits - 8;

    // The sides are multiples of 4. step is the pixel size, 3 or 4. Rows [first, last) of blocks.
    internal static void Encode(IntPtr pixels, int width, int step, IntPtr blocks, int first, int last)
    {
        uint* block = stackalloc uint[16], ends = stackalloc uint[6];
        int stride = width * step;
        for (int y = first; y < last; y++)
        {
            byte* row = (byte*)pixels + (long)y * 4 * stride;
            ulong* to = (ulong*)((byte*)blocks + (long)y * width * 4);
            for (int x = 0; x < width; x += 4, to += 2)
            {
                byte* from = row + x * step;
                if (step == 4)
                {
                    ulong pair = *(uint*)from * 0x100000001UL;
                    if (((*(ulong*)from ^ pair) | (*(ulong*)(from + 8) ^ pair)
                        | (*(ulong*)(from + stride) ^ pair) | (*(ulong*)(from + stride + 8) ^ pair)
                        | (*(ulong*)(from + 2 * stride) ^ pair) | (*(ulong*)(from + 2 * stride + 8) ^ pair)
                        | (*(ulong*)(from + 3 * stride) ^ pair) | (*(ulong*)(from + 3 * stride + 8) ^ pair)) == 0)
                    {
                        to[0] = (byte)(pair >> 24) * 0x101UL;
                        to[1] = Solid((uint)pair);
                        continue;
                    }
                    for (int i = 0; i < 4; i++)
                    {
                        *(ulong*)(block + i * 4) = *(ulong*)(from + i * stride);
                        *(ulong*)(block + i * 4 + 2) = *(ulong*)(from + i * stride + 8);
                    }
                }
                else
                    for (int i = 0; i < 16; i += 4)
                    {
                        uint* p = (uint*)(from + (i >> 2) * stride);
                        uint a = p[0], b = p[1], c = p[2];
                        block[i] = a | 0xff000000;
                        block[i + 1] = a >> 24 | b << 8 | 0xff000000;
                        block[i + 2] = b >> 16 | c << 16 | 0xff000000;
                        block[i + 3] = c >> 8 | 0xff000000;
                    }
                Measure((ulong*)block, 0, ends);
                Measure((ulong*)block, 8, ends + 3);
                to[0] = Alpha((byte*)block, (int)(ends[3] >> 16), (int)(ends[4] >> 16));
                to[1] = Color((byte*)block, ends);
            }
        }
    }

    internal static ulong Solid(uint color)
    {
        int r = five[(byte)color], g = six[(byte)(color >> 8)], b = five[(byte)(color >> 16)];
        uint first = (uint)(r >> 8 << 11 | g >> 8 << 5 | b >> 8), second = (uint)((r & 255) << 11 | (g & 255) << 5 | b & 255);
        return first | second << 16 | 0xaaaaaaaa00000000;
    }

    // The lowest, the highest and the sum of red and blue, or with a shift of 8 of green and alpha, each in 16 bits.
    // Works on four values at once, so it has no branch that the processor can mispredict.
    private static void Measure(ulong* block, int shift, uint* to)
    {
        const ulong bytes = 0x00ff00ff00ff00ff, high = 0x8000800080008000;
        ulong min = bytes, max = 0, sum = 0;
        for (ulong* end = block + 8; block < end; block += 2)
        {
            ulong a = block[0] >> shift & bytes, b = block[1] >> shift & bytes;
            sum += a + b;
            // The high bit of a lane tells whether the first value is at least the second.
            ulong t = (a | high) - b & high, swap = (a ^ b) & (t >> 7) - (t >> 15);
            a ^= swap;
            b ^= swap;
            t = (min | high) - a & high;
            min ^= (min ^ a) & (t >> 7) - (t >> 15);
            t = (b | high) - max & high;
            max ^= (max ^ b) & (t >> 7) - (t >> 15);
        }
        to[0] = Math.Min((uint)min & 0xffff, (uint)(min >> 32) & 0xffff) | Math.Min((uint)min >> 16, (uint)(min >> 48)) << 16;
        to[1] = Math.Max((uint)max & 0xffff, (uint)(max >> 32) & 0xffff) | Math.Max((uint)max >> 16, (uint)(max >> 48)) << 16;
        to[2] = (uint)sum + (uint)(sum >> 32);
    }

    private static ulong Alpha(byte* p, int min, int max)
    {
        ulong bits = (ulong)(uint)(max | min << 8);
        if (min == max) return bits;
        int span = max - min;
        float scale = 7f / span;
        for (int i = 0; i < 16; i++)
        {
            int k = (int)((max - p[i * 4 + 3]) * scale + .5f);
            // The ends are steps 0 and 1, those between them 2 to 7.
            bits |= (ulong)(0x3f58d0u >> k * 3 & 7) << 16 + i * 3;
        }
        return bits;
    }

    internal static ulong Color(byte* p)
    {
        // For callers that have not measured the block.
        uint* ends = stackalloc uint[6];
        Measure((ulong*)p, 0, ends);
        Measure((ulong*)p, 8, ends + 3);
        return Color(p, ends);
    }

    private static ulong Color(byte* p, uint* ends)
    {
        int r = (int)(ends[2] & 0xffff), g = (int)(ends[5] & 0xffff), b = (int)(ends[2] >> 16), count = 16;
        int r0 = (int)(ends[0] & 0xffff), g0 = (int)(ends[3] & 0xffff), b0 = (int)(ends[0] >> 16);
        int r1 = (int)(ends[1] & 0xffff), g1 = (int)(ends[4] & 0xffff), b1 = (int)(ends[1] >> 16);
        byte* end = p + 64;
        bool hidden = ends[3] >> 16 == 0;
        if (hidden)
        {
            r = g = b = r1 = g1 = b1 = count = 0;
            r0 = g0 = b0 = 255;
            for (byte* q = p; q < end; q += 4)
            {
                // The color of a transparent pixel only shows where filtering mixes it with a neighbour.
                if (q[3] == 0) continue;
                int x = q[0], y = q[1], z = q[2];
                count++;
                r += x; g += y; b += z;
                if (x < r0) r0 = x;
                if (x > r1) r1 = x;
                if (y < g0) g0 = y;
                if (y > g1) g1 = y;
                if (z < b0) b0 = z;
                if (z > b1) b1 = z;
            }
        }
        if (hidden && (count == 0 || r1 - r0 + g1 - g0 + b1 - b0 == 0))
        {
            // One visible color: the other end is free for the transparent pixels.
            int seen = 0, hr = 0, hg = 0, hb = 0;
            for (byte* q = p; q < end; q += 4)
            {
                if (q[3] != 0) { seen = q[0] | q[1] << 8 | q[2] << 16; continue; }
                hr += q[0]; hg += q[1]; hb += q[2];
            }
            int left = 16 - count, back = hr / left | hg / left << 8 | hb / left << 16;
            if (count == 0 || back == seen) return Solid((uint)back);
            uint near = Short(seen & 255, seen >> 8 & 255, seen >> 16), far = Short(back & 255, back >> 8 & 255, back >> 16);
            ulong picks = 0;
            for (int i = 0; i < 16; i++) if (p[i * 4 + 3] == 0) picks |= 1UL << 32 + i * 2;
            return near | far << 16 | picks;
        }
        if (r1 - r0 + g1 - g0 + b1 - b0 == 0) return Solid((uint)(r0 | g0 << 8 | b0 << 16));
        int widest = r1 - r0 >= g1 - g0 ? r1 - r0 >= b1 - b0 ? 0 : 2 : g1 - g0 >= b1 - b0 ? 1 : 2;
        int middle = widest == 0 ? r : widest == 1 ? g : b, cr = 0, cg = 0, cb = 0;
        if (!hidden)
        {
            for (byte* q = p; q < end; q += 4)
            {
                int d = (q[widest] << 4) - middle;
                cr += q[0] * d; cg += q[1] * d; cb += q[2] * d;
            }
        }
        else
        {
            for (byte* q = p; q < end; q += 4)
            {
                if (q[3] == 0) continue;
                int d = q[widest] * count - middle;
                cr += q[0] * d; cg += q[1] * d; cb += q[2] * d;
            }
        }
        float scale = 1f / (widest == 0 ? cr : widest == 1 ? cg : cb), dr = cr * scale, dg = cg * scale, db = cb * scale;
        float share = 1f / count, mr = r * share, mg = g * share, mb = b * share, zero = mr * dr + mg * dg + mb * db;
        float min = float.MaxValue, max = float.MinValue;
        if (!hidden)
        {
            for (byte* q = p; q < end; q += 4)
            {
                float t = q[0] * dr + q[1] * dg + q[2] * db;
                if (t < min) min = t;
                if (t > max) max = t;
            }
        }
        else
        {
            for (byte* q = p; q < end; q += 4)
            {
                if (q[3] == 0) continue;
                float t = q[0] * dr + q[1] * dg + q[2] * db;
                if (t < min) min = t;
                if (t > max) max = t;
            }
        }
        float length = 1 / (dr * dr + dg * dg + db * db);
        min = (min - zero) * length;
        max = (max - zero) * length;
        uint first = Short(mr + dr * max, mg + dg * max, mb + db * max), second = Short(mr + dr * min, mg + dg * min, mb + db * min);
        if (first == second) return first | second << 16;
        int fr = Wide((int)(first >> 11), 5), fg = Wide((int)(first >> 5 & 63), 6), fb = Wide((int)(first & 31), 5);
        int er = Wide((int)(second >> 11), 5) - fr, eg = Wide((int)(second >> 5 & 63), 6) - fg, eb = Wide((int)(second & 31), 5) - fb;
        int square = er * er + eg * eg + eb * eb;
        scale = 3f / square;
        int start = fr * er + fg * eg + fb * eb;
        int one = start + Reach(1, square, scale) - 1, two = start + Reach(3, square, scale) - 1, three = start + Reach(5, square, scale) - 1;
        uint steps = 0;
        for (int shift = 0; shift < 32; shift += 2, p += 4)
        {
            // Along the line the steps are 0, 2, 3, 1. The sign bits tell which of them the pixel has reached.
            int at = p[0] * er + p[1] * eg + p[2] * eb;
            steps |= (((uint)(one - at) >> 31 ^ (uint)(three - at) >> 31) << 1 | (uint)(two - at) >> 31) << shift;
        }
        return first | second << 16 | (ulong)steps << 32;
    }

    // The least whole number whose product with 3 / square reaches half of the given count. Only a product that should be
    // equal to it can round to the other side.
    private static int Reach(int halves, int square, float scale)
    {
        int n = (halves * square + 5) / 6;
        float t = n * scale;
        return t < halves * .5f ? n + 1 : n;
    }

    internal static uint Short(float r, float g, float b) =>
        (uint)(Part(r, 31) << 11 | Part(g, 63) << 5 | Part(b, 31));

    private static int Part(float value, int top) => value <= 0 ? 0 : value >= 255 ? top : (int)(value * top / 255 + .5f);
}
