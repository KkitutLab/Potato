using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace Potato;

// The marks of the error meter fade on every frame, and only their color changes. The game rebuilds each mark's mesh for it.
internal static class TickColors
{
    private sealed class Mark { internal Mesh Mesh; internal Color32[] Colors; internal Sprite Sprite; internal Rect Rect; internal bool Plain; }
    private static readonly Dictionary<Image, Mark> marks = new();
    private static readonly VertexHelper helper = new();
    private static readonly Action<Image, VertexHelper> populate = (Action<Image, VertexHelper>)AccessTools.DeclaredMethod(typeof(Image),
        "OnPopulateMesh", new[] { typeof(VertexHelper) }).CreateDelegate(typeof(Action<Image, VertexHelper>));
    private static readonly AccessTools.FieldRef<Graphic, Color> shown = AccessTools.FieldRefAccess<Graphic, Color>("m_Color");
    private static readonly AccessTools.FieldRef<Graphic, bool> stale = AccessTools.FieldRefAccess<Graphic, bool>("m_VertsDirty");

    internal static void Set(Image image, Color color)
    {
        if (!image || image.color == color) return;
        var rect = image.rectTransform.rect;
        if (!marks.TryGetValue(image, out var mark))
            marks.Add(image, mark = new Mark { Plain = image.GetType() == typeof(Image) && image.GetComponent<IMeshModifier>() == null });
        if (!mark.Plain || stale(image) || !image.isActiveAndEnabled || rect.width <= 0 || rect.height <= 0) { image.color = color; return; }
        shown(image) = color;
        if (!mark.Mesh || mark.Sprite != image.overrideSprite || mark.Rect != rect)
        {
            populate(image, helper);
            if (!mark.Mesh)
            {
                mark.Mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                mark.Mesh.MarkDynamic();
            }
            helper.FillMesh(mark.Mesh);
            (mark.Sprite, mark.Rect, mark.Colors) = (image.overrideSprite, rect, new Color32[mark.Mesh.vertexCount]);
        }
        Color32 packed = color;
        var colors = mark.Colors;
        for (int i = 0; i < colors.Length; i++) colors[i] = packed;
        mark.Mesh.SetColors(colors);
        image.canvasRenderer.SetMesh(mark.Mesh);
    }

    internal static void Clear()
    {
        if (marks.Count == 0) return;
        foreach (var pair in marks)
        {
            if (pair.Key) pair.Key.SetVerticesDirty();
            if (pair.Value.Mesh) UnityEngine.Object.Destroy(pair.Value.Mesh);
        }
        marks.Clear();
    }
}
