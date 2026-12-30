using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine.TextCore;

namespace Potato;

// TextMeshPro searches a font's whole ligature table for every new character. Only texts with the "liga" feature read the
// result, so the search waits until one of them is laid out.
internal static class LigatureRecords
{
    private static readonly List<(TMP_FontAsset Font, uint Glyph)> waiting = new();
    private static Action<TMP_FontAsset, uint> search;
    private static bool needed;

    internal static void Patch(HarmonyLib.Harmony harmony)
    {
        var update = AccessTools.DeclaredMethod(typeof(TMP_FontAsset), "UpdateGSUBFontFeaturesForNewGlyphIndex");
        if (update == null) return;
        search ??= (Action<TMP_FontAsset, uint>)update.CreateDelegate(typeof(Action<TMP_FontAsset, uint>));
        static HarmonyMethod Hook(string name) => new(AccessTools.DeclaredMethod(typeof(LigatureRecords), name));
        harmony.Patch(update, prefix: Hook(nameof(Search)));
        foreach (var type in new[] { typeof(TextMeshPro), typeof(TextMeshProUGUI) })
            harmony.Patch(AccessTools.DeclaredMethod(type, "SetArraySizes"), prefix: Hook(nameof(Begin)), finalizer: Hook(nameof(End)));
    }

    internal static void Prune()
    {
        for (int i = waiting.Count - 1; i >= 0; i--)
            if (!waiting[i].Font) waiting.RemoveAt(i);
    }

    private static bool Search(TMP_FontAsset __instance, uint __0)
    {
        if (needed) return true;
        waiting.Add((__instance, __0));
        return false;
    }

    private static void Begin(TMP_Text __instance, out bool __state)
    {
        __state = needed;
        var features = __instance.fontFeatures;
        for (int i = 0; features != null && i < features.Count; i++)
            if (features[i] == OTL_FeatureTag.liga) { needed = true; break; }
        if (!needed || waiting.Count == 0) return;
        for (int i = 0; i < waiting.Count; i++)
            if (waiting[i].Font) search(waiting[i].Font, waiting[i].Glyph);
        waiting.Clear();
    }

    private static void End(bool __state) => needed = __state;
}
