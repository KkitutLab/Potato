using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Potato;

// Stock makes a new mesh for each step of a floor object's angle tween and keeps all of them until the game ends.
internal static class TurningFloors
{
    private static readonly Dictionary<FloorMesh, Mesh> meshes = new(RefComparer<FloorMesh>.Instance);
    private static readonly Predicate<FloorMesh> fill = Fill;
    private static FloorTemplateCache shapes;

    internal static void Install(Harmony h)
    {
        h.Patch(AccessTools.DeclaredMethod(typeof(FloorMesh), "UpdateAllRequired"), prefix: new HarmonyMethod(typeof(TurningFloors), nameof(Take)));
        foreach (string name in new[] { "ClearDecorations", "ResetDecorations" })
            h.Patch(AccessTools.DeclaredMethod(typeof(scrDecorationManager), name), prefix: new HarmonyMethod(typeof(TurningFloors), nameof(Clear)));
        h.Patch(AccessTools.DeclaredMethod(typeof(scnGame), "OnDestroy"), prefix: new HarmonyMethod(typeof(TurningFloors), nameof(Clear)));
        Main.RenderRestoreHook -= Clear;
        Main.RenderRestoreHook += Clear;
    }

    private static void Take()
    {
        var waiting = FloorMesh.floorMeshesThatNeedUpdate;
        if (waiting.Count != 0 && RenderGuard.Playing) waiting.RemoveWhere(fill);
    }

    // The tween has ended when its last step gets here, so stock shares the mesh of the final angle.
    private static bool Fill(FloorMesh floor)
    {
        if (!floor || floor._isSprite || floor._isHexagon ||
            floor.GetComponentInParent<scrObjectDecoration>(true) is not { } d || !d ||
            !d.objectTweens.TryGetValue(ObjectDecorationTweenType.TrackAngle, out var turn) || turn is not { active: true } ||
            !floor.TryGetComponent<MeshFilter>(out var filter)) return false;
        shapes ??= new FloorTemplateCache();
        if (!meshes.TryGetValue(floor, out var mesh) || !mesh)
            (meshes[floor] = mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave }).MarkDynamic();
        shapes.Fill(mesh, floor._angle0, floor._angle1, floor._width, floor._length, floor._curvaturePoints, floor._useFInset2);
        filter.sharedMesh = mesh;
        return true;
    }

    private static void Clear()
    {
        foreach (var pair in meshes)
        {
            if (pair.Key) pair.Key.UpdateMesh();
            Object.Destroy(pair.Value);
        }
        meshes.Clear();
    }
}
