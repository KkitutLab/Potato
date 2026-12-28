using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Potato;

// Small files of noise, of the same kind as an image and behind the same metadata. What the player makes of one shows
// whether the decoders here may read that kind.
internal static class Miniature
{
    internal const int Width = 35, Height = 21;

    // Channel c of a pixel, 16 bits.
    internal static int Value(int x, int y, int c) => (x * 5231 + y * 9973 + c * 17041 + x * y * 257) & 0xffff;

    // head: the chunks between the header and the pixels.
    internal static byte[] Png(int depth, int color, bool interlaced, byte[] head, int width = Width, int height = Height)
    {
        int channels = color switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 }, apart = Math.Max(1, channels * depth / 8), colors = 1 << Math.Min(depth, 8);
        for (int p = 0; color == 3 && p <= head.Length - 12; p += 12 + Big(head, p))
            if (Big(head, p + 4) == 0x504c5445) colors = Math.Min(colors, Big(head, p) / 3);
        var rows = new MemoryStream();
        foreach (var (left, top, across, down) in interlaced ? TexturePrefetch.Image.Interlaced : TexturePrefetch.Image.Once)
        {
            int count = (width - left + across - 1) / across * channels;
            if (count == 0) continue;
            var above = new byte[(count * depth + 7) / 8];
            for (int y = top; y < height; y += down)
            {
                var row = new byte[above.Length];
                for (int i = 0; i < count; i++)
                {
                    int value = Value(left + i / channels * across, y, i % channels);
                    if (depth == 16) (row[i * 2], row[i * 2 + 1]) = ((byte)(value >> 8), (byte)value);
                    else row[i * depth >> 3] |= (byte)((color == 3 ? (value >> 8) % colors : value >> 16 - depth) << 8 - depth - (i * depth & 7));
                }
                int filter = y / down % 5;
                rows.WriteByte((byte)filter);
                for (int i = 0; i < row.Length; i++)
                {
                    int before = i < apart ? 0 : row[i - apart], up = above[i], corner = i < apart ? 0 : above[i - apart];
                    int p = Math.Abs(up - corner), q = Math.Abs(before - corner), r = Math.Abs(before + up - 2 * corner);
                    rows.WriteByte((byte)(row[i] - filter switch
                    {
                        1 => before, 2 => up, 3 => before + up >> 1, 4 => p <= q && p <= r ? before : q <= r ? up : corner, _ => 0
                    }));
                }
                above = row;
            }
        }
        var data = new MemoryStream();
        data.Write(new byte[] { 0x78, 1 }, 0, 2);
        var plain = rows.ToArray();
        using (var deflate = new DeflateStream(data, CompressionLevel.Fastest, true)) deflate.Write(plain, 0, plain.Length);
        uint a = 1, b = 0;
        foreach (byte x in plain) b = (b + (a = (a + x) % 65521)) % 65521;
        var file = new List<byte> { 0x89, 0x50, 0x4e, 0x47, 13, 10, 26, 10 };
        Chunk("IHDR", 0, 0, (byte)(width >> 8), (byte)width, 0, 0, (byte)(height >> 8), (byte)height, (byte)depth, (byte)color, 0, 0, (byte)(interlaced ? 1 : 0));
        file.AddRange(head);
        data.Write(new[] { (byte)(b >> 8), (byte)b, (byte)(a >> 8), (byte)a }, 0, 4);
        Chunk("IDAT", data.ToArray());
        Chunk("IEND");
        return file.ToArray();

        void Chunk(string name, params byte[] body)
        {
            Word((uint)body.Length);
            int from = file.Count;
            foreach (char letter in name) file.Add((byte)letter);
            file.AddRange(body);
            uint sum = uint.MaxValue;
            for (int i = from; i < file.Count; i++)
            {
                sum ^= file[i];
                for (int k = 0; k < 8; k++) sum = (sum & 1) != 0 ? 0xedb88320 ^ sum >> 1 : sum >> 1;
            }
            Word(~sum);
        }
        void Word(uint value)
        {
            for (int shift = 24; shift >= 0; shift -= 8) file.Add((byte)(value >> shift));
        }
    }

    private static int Big(byte[] b, int i) => b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3];

    // head: the application segments and comments. sampling: of the first component, or 0 for gray. The blocks hold a few
    // chosen frequencies, written with codes of equal length.
    internal static byte[] Jpeg(byte[] head, int sampling, int width = Width, int height = Height)
    {
        int parts = sampling == 0 ? 1 : 3, across = Math.Max(1, sampling >> 4), down = Math.Max(1, sampling & 15);
        var file = new List<byte> { 0xff, 0xd8 };
        file.AddRange(head);
        file.AddRange(new byte[] { 0xff, 0xdb, 0, 67, 0 });
        for (int i = 0; i < 64; i++) file.Add((byte)(8 + i / 8));
        file.AddRange(new byte[] { 0xff, 0xc0, 0, (byte)(8 + parts * 3), 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)parts });
        for (int c = 0; c < parts; c++) file.AddRange(new byte[] { (byte)(c + 1), (byte)(c == 0 ? across << 4 | down : 0x11), 0 });
        // Sizes 0 to 7 in 4 bits. Runs of 0 to 3 with sizes 1 to 4, and the end of a block, in 5 bits.
        file.AddRange(new byte[] { 0xff, 0xc4, 0, 19 + 8, 0, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7 });
        file.AddRange(new byte[] { 0xff, 0xc4, 0, 19 + 17, 0x10, 0, 0, 0, 0, 17, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        for (int i = 0; i < 16; i++) file.Add((byte)(i >> 2 << 4 | (i & 3) + 1));
        file.AddRange(new byte[] { 0xff, 0xda, 0, (byte)(6 + parts * 2), (byte)parts });
        for (int c = 0; c < parts; c++) file.AddRange(new byte[] { (byte)(c + 1), 0 });
        file.AddRange(new byte[] { 0, 63, 0 });
        var last = new int[3];
        int waiting = 0, held = 0, noise = 1;
        for (int unit = (width + across * 8 - 1) / (across * 8) * ((height + down * 8 - 1) / (down * 8)); unit > 0; unit--)
            for (int c = 0; c < parts; c++)
                for (int block = c == 0 ? across * down : 1; block > 0; block--)
                {
                    int level = Next(121) - 60, change = level - last[c], size = Size(change);
                    last[c] = level;
                    Bits(size, 4);
                    Number(change, size);
                    for (int k = 0; k < 8; k++)
                    {
                        int run = Next(4), value = Next(2) == 0 ? 1 + Next(7) : -1 - Next(7);
                        size = Size(value);
                        Bits((run << 2 | size - 1) + 1, 5);
                        Number(value, size);
                    }
                    Bits(0, 5);
                }
        if (held != 0) Bits(255, 8 - held);
        file.AddRange(new byte[] { 0xff, 0xd9 });
        return file.ToArray();

        int Next(int limit) => (int)((uint)(noise = noise * 1103515245 + 12345) >> 16) % limit;
        static int Size(int value)
        {
            int size = 0;
            for (value = Math.Abs(value); value != 0; value >>= 1) size++;
            return size;
        }
        void Number(int value, int size) => Bits(value < 0 ? value + (1 << size) - 1 : value, size);
        void Bits(int value, int count)
        {
            while (count-- > 0)
            {
                waiting = waiting << 1 | value >> count & 1;
                if (++held != 8) continue;
                file.Add((byte)waiting);
                if ((waiting & 255) == 255) file.Add(0);
                held = 0;
            }
        }
    }
}
