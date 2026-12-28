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
