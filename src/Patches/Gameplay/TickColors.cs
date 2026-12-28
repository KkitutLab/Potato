using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace Potato;

// The marks of the error meter fade on every frame, and only their color changes. The game rebuilds each mark's mesh for it.
internal static class TickColors
{
    private const MeshUpdateFlags ColorOnly = MeshUpdateFlags.DontNotifyMeshUsers |
        MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;

    private sealed class Mark
    {
        internal Mesh Mesh;
        internal Color32[] Colors;
        internal Sprite Sprite;
        internal Rect Rect;
        internal Color32 Packed;
        internal bool Plain, Applied;
    }

    private static readonly Dictionary<Image, Mark> marks = new(RefComparer<Image>.Instance);
    private static readonly VertexHelper helper = new();
    private static readonly Action<Image, VertexHelper> populate = (Action<Image, VertexHelper>)AccessTools.DeclaredMethod(typeof(Image),
        "OnPopulateMesh", new[] { typeof(VertexHelper) }).CreateDelegate(typeof(Action<Image, VertexHelper>));
    private static readonly AccessTools.FieldRef<Graphic, Color> shown = AccessTools.FieldRefAccess<Graphic, Color>("m_Color");
    private static readonly AccessTools.FieldRef<Graphic, bool> stale = AccessTools.FieldRefAccess<Graphic, bool>("m_VertsDirty");

    internal static void Set(Image image, Color color) => Set(image, color, Scalar.PackColor32(in color));

    internal static void Set(Image image, Color color, Color32 packed)
    {
        if (!image) return;
        ref var current = ref shown(image);
        if (current.r == color.r && current.g == color.g && current.b == color.b && current.a == color.a) return;
        var rect = image.rectTransform.rect;
        if (!marks.TryGetValue(image, out var mark))
            marks.Add(image, mark = new Mark { Plain = image.GetType() == typeof(Image) && image.GetComponent<IMeshModifier>() == null });
        if (!mark.Plain || stale(image) || !image.isActiveAndEnabled || rect.width <= 0 || rect.height <= 0)
        {
            mark.Applied = false;
            image.color = color;
            return;
        }
        current = color;
        var sprite = image.overrideSprite;
        if (mark.Mesh is null || !ReferenceEquals(mark.Sprite, sprite) || mark.Rect != rect)
        {
            populate(image, helper);
            if (mark.Mesh is null)
            {
                mark.Mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                mark.Mesh.MarkDynamic();
            }
            helper.FillMesh(mark.Mesh);
            (mark.Sprite, mark.Rect, mark.Colors) = (sprite, rect, new Color32[mark.Mesh.vertexCount]);
            mark.Applied = false;
        }
        else if (mark.Applied && mark.Packed.r == packed.r && mark.Packed.g == packed.g &&
            mark.Packed.b == packed.b && mark.Packed.a == packed.a) return;
        var colors = mark.Colors;
        for (int i = 0; i < colors.Length; i++) colors[i] = packed;
        mark.Mesh.SetColors(colors, 0, colors.Length, ColorOnly);
        image.canvasRenderer.SetMesh(mark.Mesh);
        mark.Packed = packed;
        mark.Applied = true;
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
