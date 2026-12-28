using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Potato;

internal static class Scalar
{
    // Math.Abs is a native call on the player's Mono. An expression needs a cast to float here, because Mono keeps
    // its extra precision when it inlines this.
    internal static float Abs(float x) => x < 0 ? -x : x;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Color32 PackColor32(in Color c) => new(
        PackChannel(c.r), PackChannel(c.g), PackChannel(c.b), PackChannel(c.a));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte PackChannel(float v) =>
        !(v > 0f) ? (byte)0 : v >= 1f ? (byte)255 : (byte)Math.Round((float)(v * 255f));
}

internal sealed class RefComparer<T> : IEqualityComparer<T> where T : class
{
    internal static readonly RefComparer<T> Instance = new();
    public bool Equals(T a, T b) => ReferenceEquals(a, b);
    public int GetHashCode(T x) => RuntimeHelpers.GetHashCode(x);
}

// ASCII-fast OrdinalIgnoreCase: Mono's OrdinalIgnoreCase calls CompareInfo/TextInfo per lookup.
internal sealed class AsciiIgnoreCase : IEqualityComparer<string>
{
    internal static readonly AsciiIgnoreCase Instance = new();

    public bool Equals(string a, string b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            char ca = a[i], cb = b[i];
            if (ca == cb) continue;
            if ((ca | cb) >= 128) return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            if ((ca | 0x20) != (cb | 0x20) || (uint)((ca | 0x20) - 'a') > 25u) return false;
        }
        return true;
    }

    public int GetHashCode(string s)
    {
        if (s is null) return 0;
        uint h = 2166136261u;
        for (int i = 0; i < s.Length; i++)
        {
            uint c = s[i];
            if (c >= 128u) return StringComparer.OrdinalIgnoreCase.GetHashCode(s);
            if (c - 'A' <= 25u) c |= 0x20u;
            h = (h ^ c) * 16777619u;
        }
        return (int)h;
    }
}
