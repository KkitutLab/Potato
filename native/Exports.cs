using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Potato;

// What NativeCodec in the mod calls. No exception may leave these methods. Zero leaves the file to the mod's own decoder.
internal static unsafe class Exports
{
    // Changes with every change of a signature or a result, so that an old library beside a new mod stays unused.
    [UnmanagedCallersOnly(EntryPoint = "potato_version")]
    private static int Version() => 4;

    // kind: the color type of the file, its bits per channel << 8, interlaced << 16. step: bytes per pixel of the result, 3
    // or 4, or how Packer makes it BC3 with the sides wide and high.
    [UnmanagedCallersOnly(EntryPoint = "potato_png")]
    private static int Png(byte* file, int length, int width, int height, int kind, int step, byte* pixels, int wide, int high)
    {
        try { return Potato.Png.Decode(file, length, width, height, kind, step, pixels, wide, high) ? 1 : 0; }
        catch (Exception) { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "potato_jpeg")]
    private static int Jpeg(byte* file, int length, int width, int height, int step, byte* pixels, int wide, int high)
    {
        try
        {
            if (step == 3) return JpegDecoder.Decode(file, length, (IntPtr)pixels, width, height) ? 1 : 0;
            if (step is < 0 or > 2 || width is <= 0 or > 16384 || height is <= 0 or > 16384 || !Packer.Fits(width, height, wide, high, step)) return 0;
            using var packer = new Packer(width, height, wide, high, step, pixels);
            return JpegDecoder.Decode(file, length, IntPtr.Zero, width, height, (row, y) =>
            {
                Potato.Png.Widen(row, packer.Place(y), width);
                packer.Done(y);
            }) ? 1 : 0;
        }
        catch (Exception) { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "potato_bc3")]
    private static int Bc3(byte* pixels, int width, int step, byte* blocks, int first, int last)
    {
        try
        {
            Blocks.Encode(pixels, width, step, blocks, first, last);
            return 1;
        }
        catch (Exception) { return 0; }
    }

    private static int taken;

    // The player's render thread calls this behind an upload, with its number.
    [UnmanagedCallersOnly(EntryPoint = "potato_uploaded")]
    private static void Uploaded(int number) => Volatile.Write(ref taken, number);

    [UnmanagedCallersOnly(EntryPoint = "potato_taken")]
    private static int Taken() => Volatile.Read(ref taken);
}
