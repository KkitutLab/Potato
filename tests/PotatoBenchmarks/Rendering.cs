using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Potato;
using UnityEngine;

static partial class Program
{
    [DllImport("__Internal")]
    static extern void mono_add_internal_call(string name, ShaderId callback);
    delegate int ShaderId(IntPtr name);
    static int next;
    static readonly ShaderId NextId = _ => ++next;

    static void Properties()
    {
        mono_add_internal_call("UnityEngine.Shader::PropertyToID_Injected", NextId);
        string[] names = { "_TimeX", "_Fade", "_ScreenResolution", "_Intensity", "_Distortion", "_BlurDirection" };
        int[] ids = { ShaderPropertyIds.TimeX, ShaderPropertyIds.Fade, ShaderPropertyIds.ScreenResolution,
            ShaderPropertyIds.Intensity, ShaderPropertyIds.Distortion, ShaderPropertyIds.BlurDirection };
        var strings = new Dictionary<string,int>(StringComparer.Ordinal);
        var integers = new Dictionary<int,int>();
        for (int i = 0; i < names.Length; i++) strings.Add(names[i], i);
        for (int i = 0; i < ids.Length; i++) integers.Add(ids[i], i);
        Bench<int[]>("Filter property lookup ×600k", fast =>
        {
            int[] results = new int[600000];
            return () =>
            {
                for (int i = 0; i < results.Length; i++)
                    results[i] = fast ? integers[ids[i % ids.Length]] : strings[names[i % names.Length]];
                return results;
            };
        }, (a,b) => a.SequenceEqual(b));
    }
}
