using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using HarmonyLib;
using Potato;
using UnityEngine;

static partial class Program
{
    static void Watch() { }

    // Input work may only be left out while the game reads nothing of it and no other mod watches it.
    internal static void InputPaths()
    {
        mono_add_internal_call("UnityEngine.Input::get_anyKey", False);
        var module = typeof(InputAndPlayerZeroAllocModule);
        var other = new Harmony("tests.input");
        var watch = new HarmonyMethod(typeof(Program), nameof(Watch));
        var keys = new[] { KeyCode.A, KeyCode.B };
        KeyCode[] Held()
        {
            Invoke(module, "RefreshInputGuards");
            return (KeyCode[])Invoke(module, "Filter", keys, new HashSet<KeyCode>(), ButtonState.IsDown);
        }
        try
        {
            Require(Held().Length == 0, "no key is held");
            var read = AccessTools.DeclaredMethod(typeof(RDInputType_Keyboard), "MainIgnoreActive");
            var code = ((IEnumerable<CodeInstruction>)Invoke(module, "Keys", PatchProcessor.GetOriginalInstructions(read), read)).ToList();
            int filter = code.FindIndex(c => c.operand is System.Reflection.MethodInfo { Name: "Filter" });
            Require(filter > 0 && code[filter - 1].IsLdarg(1), "the filter sees the state");
            other.Patch(AccessTools.DeclaredMethod(typeof(RDInputType_Keyboard), "CheckKeyState"), prefix: watch);
            Require(Held().Length == 2, "a mod that patches the keys after Potato is asked for held keys");
            other.UnpatchAll(other.Id);

            var release = AccessTools.DeclaredMethod(typeof(scrPlayer), "ValidInputWasReleased");
            var held = AccessTools.DeclaredMethod(typeof(RDInput), "GetMainHeldKeys");
            code = ((IEnumerable<CodeInstruction>)Invoke(module, "Held", PatchProcessor.GetOriginalInstructions(release))).ToList();
            Require(!code.Any(c => c.Calls(held)) && code.Count(c => c.operand is System.Reflection.MethodInfo { Name: "ReadHeld" }) == 1, "held keys call");
            Held();
            var player = (scrPlayer)FormatterServices.GetUninitializedObject(typeof(scrPlayer));
            player.holdKeys = new();
            var list = new List<AnyKeyCode> { new(null) };
            Invoke(module, "ReadHeld", list, player);
            Require(list.Count == 1, "held keys are read without a hold");
            other.Patch(AccessTools.DeclaredMethod(typeof(RDInput), "GetMain"), prefix: watch);
            Held();
            Require(!Field<bool>(module, "fastRelease"), "a mod that watches the held keys");
            other.UnpatchAll(other.Id);
            Held();
            Require(Field<bool>(module, "fastRelease"), "nobody watches the held keys");

            var events = AccessTools.Field(module, "inputEvents");
            object before = events.GetValue(null);
            events.SetValue(null, false);
            var args = new object[] { false, false };
            var skip = AccessTools.DeclaredMethod(module, "NoInputEvent");
            Require(!(bool)skip.Invoke(null, args) && (bool)args[1], "a hit without input events counts");
            Invoke(module, "FoundInputEvent");
            args = new object[] { false, false };
            Require((bool)skip.Invoke(null, args), "a hit with input events takes the stock way");
            args = new object[] { true, false };
            Require(!(bool)skip.Invoke(null, args) && (bool)args[1], "an automatic hit counts");
            events.SetValue(null, before);

            var special = new List<AsyncKeyCode> { default };
            AsyncInputManager.keyDownMask.Add(default);
            Require((bool)Invoke(module, "NoSpecialAsync", special) && special.Count == 1, "a key went down");
            AsyncInputManager.keyDownMask.Clear();
            Require(!(bool)Invoke(module, "NoSpecialAsync", special) && special.Count == 0, "no key went down");
            other.Patch(AccessTools.DeclaredMethod(typeof(RDInputType_AsyncKeyboard), "CheckKeyState"), prefix: watch);
            Held();
            Require((bool)Invoke(module, "NoSpecialAsync", special), "a mod that watches async keys bypasses NoSpecialAsync");
            other.UnpatchAll(other.Id);
            Invoke(module, "FoundInputEvent");
            new InputAndPlayerZeroAllocModule().OnResetCaches();
            Require(events.GetValue(null) == null, "cache reset clears inputEvents");
        }
        finally
        {
            other.UnpatchAll(other.Id);
            Invoke(module, "RefreshInputGuards");
        }
        Console.WriteLine("Input paths PASS");
    }
}
