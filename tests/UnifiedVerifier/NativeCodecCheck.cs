using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using Potato;
using UnityEngine;
using CompressionLevel = System.IO.Compression.CompressionLevel;
using Image = Potato.TexturePrefetch.Image;

// PotatoNative.dll beside the tests has to give what the managed decoders give, bit for bit.
internal sealed partial class VirtualFixture
{
    private static void NativeCodecCheck(string dir)
    {
        NativeCodec.Folder = AppDomain.CurrentDomain.BaseDirectory;
        if (!NativeCodec.Available)
        {
            Console.WriteLine("Native image decoder NOT RUN: no PotatoNative.dll");
            return;
        }
        var random = new System.Random(71);
        int same = 0, refused = 0;
        foreach (int color in new[] { 2, 3, 6 })
        foreach (var (w, h) in new[] { (1, 1), (3, 5), (4, 4), (5, 8), (17, 33), (64, 64), (127, 66), (400, 401), (701, 599), (2050, 70) })
        foreach (int split in new[] { 65536, 7 })
        {
            if (split == 7 && w * h > 5000) continue;
            int step = color == 6 ? 4 : color == 2 ? 3 : 1;
            var rows = new byte[(w * step + 1) * h];
            for (int y = 0; y < h; y++)
            {
                int row = y * (w * step + 1);
                // Every filter over noise, flat color and soft ramps.
                rows[row] = (byte)random.Next(5);
                int kind = random.Next(3);
                for (int i = 1; i <= w * step; i++) rows[row + i] = (byte)(color == 3 ? random.Next(2) : kind == 0 ? random.Next(256) : kind == 1 ? 0 : random.Next(3));
                if (color == 3) rows[row] = 0;
            }
            var file = Png(w, h, 8, color, Pack(rows, CompressionLevel.Fastest), split);
            if (color == 3) file = Insert(file, 33, "PLTE", new byte[] { 1, 2, 3, 250, 128, 7 }, "tRNS", new byte[] { 90 });
            Compare(file, true);
            for (int i = 0; i < 6; i++)
            {
                var broken = (byte[])file.Clone();
                if (i < 3) broken[random.Next(broken.Length)] ^= (byte)(1 << random.Next(8));
                else Array.Resize(ref broken, random.Next(45, broken.Length));
                Compare(broken, false);
            }
            // Bytes behind the end belong to nothing.
            Compare(file.Concat(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 }).ToArray(), true);
        }
        // Every kind of block: flat, two colors, ramps, noise, and each with transparent pixels.
        const int side = 64;
        for (int round = 0; round < 600; round++)
        {
            foreach (int step in new[] { 3, 4 })
            {
                var pixels = new byte[side * side * step];
                int range = new[] { 1, 2, 4, 40, 256 }[random.Next(5)], clear = random.Next(4), soft = random.Next(2), start = random.Next(257 - range);
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = step == 4 && i % 4 == 3 ? (byte)(random.Next(4) < clear ? 0 : soft == 0 ? 255 : random.Next(256)) : (byte)(start + random.Next(range));
                GCHandle from = GCHandle.Alloc(pixels, GCHandleType.Pinned), a = GCHandle.Alloc(new byte[side * side], GCHandleType.Pinned), b = GCHandle.Alloc(new byte[side * side], GCHandleType.Pinned);
                BlockCodec.Encode(from.AddrOfPinnedObject(), side, step, a.AddrOfPinnedObject(), 0, side / 4);
                NativeCodec.Encode(from.AddrOfPinnedObject(), side, step, b.AddrOfPinnedObject(), 0, side / 4);
                Check(((byte[])a.Target).SequenceEqual((byte[])b.Target), $"native BC3, {step} bytes per pixel, range {range}, clear {clear}");
                from.Free();
                a.Free();
                b.Free();
            }
        }
        Check(same > 100 && refused > 100, $"native decoder: {same} same, {refused} refused");
        Console.WriteLine($"Native image decoder PASS, {same} files, {refused} damaged");

        void Compare(byte[] bytes, bool good)
        {
            string path = Path.Combine(dir, "native.png");
            File.WriteAllBytes(path, bytes);
            var formats = new[] { TextureFormat.RGBA32, TextureFormat.RGB24, TextureFormat.DXT5 };
            foreach (var format in formats)
            {
                byte[] slow = Read(false), fast = Read(true);
                Check(slow == null == (fast == null) && (slow == null || slow.SequenceEqual(fast)), $"native PNG as {format}: {slow?.Length} and {fast?.Length} bytes");
                Check(!good || slow != null || format == TextureFormat.RGB24, "a good PNG is refused");
                if (slow == null) refused++;
                else same++;

                byte[] Read(bool native)
                {
                    NativeCodec.Enabled = native;
                    byte[] buffer = null;
                    var image = new Image { Path = path, Use = TexturePrefetch.Use.Own };
                    if (!image.Probe() || format == TextureFormat.RGB24 && image.Alpha) return null;
                    bool packed = format == TextureFormat.DXT5;
                    image.Format = format;
                    if (packed) (image.Packed, image.Padded, image.Source) = (true, !image.Whole, TextureFormat.RGBA32);
                    var result = new byte[image.Size];
                    var pin = GCHandle.Alloc(result, GCHandleType.Pinned);
                    image.Pixels = pin.AddrOfPinnedObject();
                    try { return image.Fill(ref buffer) ? result : null; }
                    finally
                    {
                        pin.Free();
                        NativeCodec.Enabled = true;
                    }
                }
            }
        }
    }

    // More chunks at a place in a PNG.
    private static byte[] Insert(byte[] file, int at, string first, byte[] one, string second, byte[] two)
    {
        var result = new List<byte>(file.Take(at));
        Chunk(result, first, one);
        Chunk(result, second, two);
        result.AddRange(file.Skip(at));
        return result.ToArray();
    }
}
