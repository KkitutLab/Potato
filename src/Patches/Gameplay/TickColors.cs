using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace Potato;

// The marks of the error meter fade on every frame, and only their color changes. Cache a white mesh once and tint via CanvasRenderer.
internal static class TickColors
{
    private sealed class Mark
    {
        internal Mesh Mesh;
        internal Sprite Sprite;
        internal Rect Rect;
        internal Color32 Packed;
        internal bool Plain, Applied;
        internal CanvasRenderer Renderer;

        internal void ReleaseTint()
        {
            if (!Applied) return;
            Renderer.SetColor(Color.white);
            Applied = false;
        }
    }

    private static readonly Dictionary<Image, Mark> marks = new(RefComparer<Image>.Instance);
    private static readonly VertexHelper helper = new();
    private static readonly Action<Image, VertexHelper> populate = (Action<Image, VertexHelper>)AccessTools.DeclaredMethod(typeof(Image),
        "OnPopulateMesh", new[] { typeof(VertexHelper) }).CreateDelegate(typeof(Action<Image, VertexHelper>));
    private static readonly AccessTools.FieldRef<Graphic, Color> shown = AccessTools.FieldRefAccess<Graphic, Color>("m_Color");
    private static readonly AccessTools.FieldRef<Graphic, bool> stale = AccessTools.FieldRefAccess<Graphic, bool>("m_VertsDirty");

    internal static void Set(Image image, Color color) => Set(image, color, Scalar.PackColor32(in color));

    internal static void Set(Image image, Color color, Color32 packed, bool rebind = false)
    {
        if (!image) return;
        ref var current = ref shown(image);
        if (!rebind && current.r == color.r && current.g == color.g && current.b == color.b && current.a == color.a) return;
        if (!marks.TryGetValue(image, out var mark))
        {
            mark = new Mark { Plain = image.GetType() == typeof(Image) && image.GetComponent<IMeshModifier>() == null,
                Renderer = image.canvasRenderer };
            marks.Add(image, mark);
            // Unity bakes Image.color into the replacement mesh.
            if (mark.Plain) image.RegisterDirtyVerticesCallback(mark.ReleaseTint);
        }
        var cr = mark.Renderer;
        // A new size, sprite or canvas first makes the vertices dirty, which releases the tint.
        if (mark.Applied && !rebind && !stale(image))
        {
            current = color;
            if (mark.Packed.r == packed.r && mark.Packed.g == packed.g && mark.Packed.b == packed.b && mark.Packed.a == packed.a) return;
            cr.SetColor(packed);
            mark.Packed = packed;
            return;
        }
        var rect = image.rectTransform.rect;
        if (!mark.Plain || stale(image) || !image.isActiveAndEnabled || rect.width <= 0 || rect.height <= 0 ||
            !mark.Applied && cr.GetColor() != Color.white)
        {
            mark.ReleaseTint();
            image.color = color;
            return;
        }
        var sprite = image.overrideSprite;
        if (mark.Mesh is null || !ReferenceEquals(mark.Sprite, sprite) || mark.Rect != rect)
        {
            current = Color.white;
            try { populate(image, helper); }
            finally { current = color; }
            if (mark.Mesh is null) mark.Mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            helper.FillMesh(mark.Mesh);
            (mark.Sprite, mark.Rect) = (sprite, rect);
        }
        current = color;
        cr.SetMesh(mark.Mesh);
        // Stock stores the colour in whole steps of 1/255.
        cr.SetColor(packed);
        mark.Packed = packed;
        mark.Applied = true;
    }

    internal static void Clear()
    {
        if (marks.Count == 0) return;
        foreach (var pair in marks)
        {
            if (pair.Key)
            {
                if (pair.Value.Plain) pair.Key.UnregisterDirtyVerticesCallback(pair.Value.ReleaseTint);
                pair.Value.ReleaseTint();
                pair.Key.SetVerticesDirty();
            }
            if (pair.Value.Mesh) UnityEngine.Object.Destroy(pair.Value.Mesh);
        }
        marks.Clear();
    }
}
