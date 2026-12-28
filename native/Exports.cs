using System;
using System.Runtime.InteropServices;

namespace Potato;

// What NativeCodec in the mod calls. No exception may leave these methods. Zero leaves the file to the mod's own decoder.
internal static unsafe class Exports
{
    // Changes with every change of a signature or a result, so that an old library beside a new mod stays unused.
    [UnmanagedCallersOnly(EntryPoint = "potato_version")]
    private static int Version() => 2;

    // kind: the color type of the file, its bits per channel << 8, interlaced << 16. step: bytes per pixel of the result, 3
    // or 4, or 0 for BC3 with sides wide and high, multiples of 4, where the last column and row of the image repeat.
    [UnmanagedCallersOnly(EntryPoint = "potato_png")]
    private static int Png(byte* file, int length, int width, int height, int kind, int step, byte* pixels, int wide, int high)
    {
        try { return Potato.Png.Decode(file, length, width, height, kind, step, pixels, wide, high) ? 1 : 0; }
        catch (Exception) { return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "potato_jpeg")]
    private static int Jpeg(byte* file, int length, int width, int height, byte* pixels)
    {
        try { return JpegDecoder.Decode(file, length, (IntPtr)pixels, width, height) ? 1 : 0; }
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
}
