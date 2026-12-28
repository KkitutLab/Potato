using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Potato;

// PotatoNative.dll beside the mod decodes images with the processor's vector instructions, which the game's Mono never uses.
// The results are the same. Without the file, on other systems and for any file that it refuses, the decoders in here work.
internal static unsafe class NativeCodec
{
    private const int Version = 4;
    // The folder of the mod.
    internal static string Folder;
    // Off in tests that check the managed decoders.
    internal static volatile bool Enabled = true;
    internal static bool Available => Enabled && Calls.Ready;

    private delegate int NumberCall();
    private delegate int PngCall(byte* file, int length, int width, int height, int kind, int step, byte* pixels, int wide, int high);
    private delegate int JpegCall(byte* file, int length, int width, int height, int step, byte* pixels, int wide, int high);
    private delegate int BlockCall(byte* pixels, int width, int step, byte* blocks, int first, int last);

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr library, string name);
    [DllImport("kernel32", ExactSpelling = true)] private static extern int IsProcessorFeaturePresent(int feature);

    // Loaded by the first image.
    private static class Calls
    {
        internal static readonly bool Ready;
        internal static readonly PngCall Png;
        internal static readonly JpegCall Jpeg;
        internal static readonly BlockCall Blocks;
        internal static readonly NumberCall Taken;
        internal static readonly IntPtr Uploaded;

        static Calls()
        {
            try
            {
                if (Folder == null || !RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
                string path = Path.GetFullPath(Path.Combine(Folder, "PotatoNative.dll"));
                // SSE4.2 is the least that .NET's native code needs. Wine is untested.
                if (!File.Exists(path) || IsProcessorFeaturePresent(38) == 0 || GetProcAddress(GetModuleHandleW("ntdll.dll"), "wine_get_version") != IntPtr.Zero) return;
                // Its imports come from the system folder only.
                var library = LoadLibraryExW(path, IntPtr.Zero, 0x800);
                if (library == IntPtr.Zero || Call<NumberCall>(library, "potato_version") is not { } version || version() != Version) return;
                Png = Call<PngCall>(library, "potato_png");
                Jpeg = Call<JpegCall>(library, "potato_jpeg");
                Blocks = Call<BlockCall>(library, "potato_bc3");
                Taken = Call<NumberCall>(library, "potato_taken");
                Uploaded = GetProcAddress(library, "potato_uploaded");
                Ready = Png != null && Jpeg != null && Blocks != null && Taken != null && Uploaded != IntPtr.Zero;
            }
            catch (Exception) { }
        }

        private static T Call<T>(IntPtr library, string name) where T : Delegate
        {
            var address = GetProcAddress(library, name);
            return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(address);
        }
    }

    // A checked file with up to 8 bits per channel. kind: color type, bits per channel << 8, interlaced << 16. step: 3 or 4 bytes per pixel, or BC3 of wide x high: 0 repeats the
    // last column and row, 1 those that meet at the edges of a repeating texture, 2 resizes.
    internal static bool Png(byte* file, int length, int width, int height, int kind, int step, IntPtr pixels, int wide, int high) =>
        Available && Calls.Png(file, length, width, height, kind, step, (byte*)pixels, wide, high) == 1;

    internal static bool Jpeg(byte* file, int length, int width, int height, int step, IntPtr pixels, int wide, int high) =>
        Available && Calls.Jpeg(file, length, width, height, step, (byte*)pixels, wide, high) == 1;

    // Numbers the uploads so far. Taken is the number of the last one that the render thread has finished.
    private static int uploads;
    internal static int Taken => Available ? Calls.Taken() : 0;
    internal static int Mark()
    {
        uploads++;
        if (Available) UnityEngine.GL.IssuePluginEvent(Calls.Uploaded, uploads);
        return uploads;
    }

    // As BlockCodec.Encode.
    internal static void Encode(IntPtr pixels, int width, int step, IntPtr blocks, int first, int last)
    {
        if (!Available || Calls.Blocks((byte*)pixels, width, step, (byte*)blocks, first, last) != 1)
            BlockCodec.Encode(pixels, width, step, blocks, first, last);
    }
}
