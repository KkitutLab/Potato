using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Potato;

// The game draws the level into one image of the screen's size and shows it on a quad. A smaller image takes a slow graphics
// card less time in every image, tile and filter. The interface keeps the full resolution. At 100 % nothing is patched.
internal static class RenderScale
{
    internal static void Install(Harmony harmony)
    {
        if (FilterGpuPassModule.NormalizeScale(Main.Settings.RenderScale) == 1f) return;
        var hook = new HarmonyMethod(typeof(RenderScale), nameof(Sizes));
        harmony.Patch(AccessTools.DeclaredPropertyGetter(typeof(scrCamera), "camRTNeedsRecreation"), transpiler: hook);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(scrCamera), "Update"), transpiler: hook);
    }

    internal static int Scaled(int side) => Mathf.Max(1, Mathf.RoundToInt(side * FilterGpuPassModule.NormalizeScale(Main.Settings.RenderScale)));

    // In Update, only the sides of the new image. The quad keeps the shape of the screen.
    private static IEnumerable<CodeInstruction> Sizes(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = new List<CodeInstruction>(instructions);
        MethodInfo width = AccessTools.PropertyGetter(typeof(Screen), "width"), height = AccessTools.PropertyGetter(typeof(Screen), "height");
        int end = original.Name != "Update" ? code.Count :
            code.FindIndex(c => c.opcode == OpCodes.Newobj && c.operand is ConstructorInfo ctor && ctor.DeclaringType == typeof(RenderTexture));
        var found = new List<int>();
        for (int i = 0; i < end; i++) if (code[i].Calls(width) || code[i].Calls(height)) found.Add(i);
        if (found.Count != 2)
        {
            Main.Warn("The level keeps the resolution of the screen: unexpected code in " + original.Name);
            return code;
        }
        for (int i = found.Count - 1; i >= 0; i--) code.Insert(found[i] + 1, CodeInstruction.Call(typeof(RenderScale), nameof(Scaled)));
        return code;
    }
}
