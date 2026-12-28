using System;
using System.Collections.Generic;
using System.Linq;
using GDMiniJSON;
using HarmonyLib;
using Potato;
using UnityEngine;

static partial class Program
{
    static void DirectIds()
    {
        mono_add_internal_call("UnityEngine.Shader::PropertyToID_Injected", NextId);
        var byName = new Dictionary<string,int>(StringComparer.Ordinal) {
            ["_TimeX"] = ShaderPropertyIds.TimeX, ["_Fade"] = ShaderPropertyIds.Fade,
            ["_ScreenResolution"] = ShaderPropertyIds.ScreenResolution, ["_Intensity"] = ShaderPropertyIds.Intensity,
            ["_Distortion"] = ShaderPropertyIds.Distortion, ["_BlurDirection"] = ShaderPropertyIds.BlurDirection
        };
        Bench<int[]>("Direct static shader IDs ×600k", fast =>
        {
            var ids = new int[600000];
            return () =>
            {
                for (int i = 0; i < ids.Length; i += 6)
                {
                    ids[i] = fast ? ShaderPropertyIds.TimeX : byName["_TimeX"];
                    ids[i+1] = fast ? ShaderPropertyIds.Fade : byName["_Fade"];
                    ids[i+2] = fast ? ShaderPropertyIds.ScreenResolution : byName["_ScreenResolution"];
                    ids[i+3] = fast ? ShaderPropertyIds.Intensity : byName["_Intensity"];
                    ids[i+4] = fast ? ShaderPropertyIds.Distortion : byName["_Distortion"];
                    ids[i+5] = fast ? ShaderPropertyIds.BlurDirection : byName["_BlurDirection"];
                }
                return ids;
            };
        }, (a,b) => a.SequenceEqual(b), true);
    }

    static void Safety22()
    {
        static object Read(Func<object> parse)
        {
            try { return parse(); }
            catch (Exception e) when (e is OverflowException or FormatException or ArgumentException) { return e.GetType(); }
        }
        foreach (string source in new[] { "\ufeff{\"angleData\":[0,-1,0.125,1.0e9],\"settings\":{\"song\":\"\\uD800\\uDC00\\\\\\\"\"},\"actions\":[]}",
            "\"\ud800", "\"\\uD800", "\"\\uXYZ1\"", "true", "false", "null", "NaN", "Infinity", "-Infinity", " " })
        for (int i = 0; i <= source.Length; i++)
        {
            string s = source.Substring(0, i);
            if (s.EndsWith("1.0e", StringComparison.Ordinal) || s is "NaN" or "Infinity" or "-Infinity")
            {
                Check(RejectsNumber(s), "invalid number: " + s);
                continue;
            }
            var stock = Read(() => Json.Deserialize(s));
            var pooled = Read(() => FastJsonParser.Parse(s));
            var plain = Read(() => FastJsonParser.Parse(s, false));
            // Truncated input can now fail explicitly instead of returning MiniJSON's partial value.
            bool incomplete = i < source.Length || s is "\"\ud800" or "\"\\uD800" or "\"\\uXYZ1\"" or " ";
            Check(SameJson(pooled, plain) && (SameJson(stock, pooled) ||
                incomplete && Equals(pooled, typeof(FormatException))), $"JSON prefix {i} of {source}");
            Read(() => FastJsonParser.ParseSettingsOnly(s));
        }
        static bool RejectsNumber(string s) =>
            Equals(Read(() => FastJsonParser.Parse(s)), typeof(FormatException)) &&
            Equals(Read(() => FastJsonParser.Parse(s, false)), typeof(FormatException));
        Check(RejectsNumber("{\"angleData\":[1.0e999]}"), "overflowing exponent");
        string chart = "{\"settings\":{\"x\":0},\"ignored\":[\"" + new string('a', 65536) + "\"],\"settings\":{\"x\":1}}";
        FastJsonParser.ParseSettingsOnly(chart)["x"] = 2;
        Check((int)FastJsonParser.ParseSettingsOnly(chart)["x"] == 1, "stale settings");
        foreach (string s in new[] { null, "", "A", "01234", "012345", "0123456", "01234567", "00\ud800abc", "ab00\0f" })
            Check(RDUtils.TryHexToColor(s, out var a) == HexColorFastParser.FastTryHexToColor(s, out var b) &&
                a.Equals(b), "hex edge");

        var keys = new Dictionary<AnyKeyCode,float> { [new(KeyCode.A)] = .5f, [new(KeyCode.B)] = .501f,
            [new("custom")] = float.NaN, [new(KeyCode.C)] = float.NegativeInfinity };
        var copy = new Dictionary<AnyKeyCode,float>(keys);
        foreach (var p in keys.Reverse()) if (1 - p.Value >= .5f) copy.Remove(p.Key);
        Check(DownKeysExpiryHelper.Expire(keys, 1, new()) == 2, "key count");
        foreach (var k in new[] { KeyCode.D, KeyCode.E, KeyCode.F }) keys[new(k)] = copy[new(k)] = 1;
        Check(keys.SequenceEqual(copy), "key slot reuse");
        Console.WriteLine("2.2 JSON prefixes, settings refresh, hex and key slot reuse PASS");
    }
}
