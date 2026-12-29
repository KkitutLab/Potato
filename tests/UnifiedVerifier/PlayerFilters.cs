#if PLAYER
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Potato;
using UnityEngine;
using UnityStandardAssets.ImageEffects;

public static partial class PlayerCheck
{
    static readonly HashSet<MonoBehaviour> spared = new();
    static void Asked(MonoBehaviour __0, bool __result) { if (!__result) spared.Add(__0); }
    // What another mod may do: change a value for the filter's own call only.
    static bool wakes;
    static void Wake(VideoBloom __instance, out float __state)
    {
        __state = __instance.MasterAmount;
        if (wakes) __instance.MasterAmount = 1;
    }
    static void Sleep(VideoBloom __instance, float __state) => __instance.MasterAmount = __state;

    // Random chains of the game's filters on its own camera, which Unity runs itself. Passes that rest or join must leave the
    // same colours in the camera's image, and the same state in every filter, as the game's own passes.
    static IEnumerator FilterChains(int chains)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var vfx = scrVfxPlus.instance;
        var camera = scrCamera.instance.camobj;
        var host = camera.gameObject;
        var settings = Main.Settings;
        var ready = AccessTools.PropertySetter(typeof(FilterFusion), "Ready");
        var active = AccessTools.PropertySetter(typeof(EngineLoop), "Active");
        var intensity = AccessTools.Method(typeof(ffxSetFilterPlus), "SetFilter");
        var blank = (ffxSetFilterPlus)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(ffxSetFilterPlus));
        for (var t = typeof(ffxSetFilterPlus); t != null; t = t.BaseType)
            foreach (var field in t.GetFields(all)) if (field.FieldType == typeof(scrVfxPlus)) field.SetValue(blank, vfx);
        var standard = vfx.filterToComp.Where(p => p.Value && FilterGpuPassModule.Render(p.Value.GetType()) != null).ToArray();
        var bloom = host.GetComponent<VideoBloom>();
        // The game adds these behind its own. Nothing hooks the fourth of these.
        var random = new System.Random(11);
        var added = new MonoBehaviour[] { host.AddComponent<CameraFilterPack_Distortion_FishEye>(), host.AddComponent<CameraFilterPack_Blur_Radial>(),
            host.AddComponent<CameraFilterPack_Color_GrayScale>(), host.AddComponent<CameraFilterPack_Color_BrightContrastSaturation>(),
            host.AddComponent<CameraFilterPack_Color_Noise>() };
        // Filters of the advanced event, with a value that rests and one that does not.
        var advanced = new Dictionary<MonoBehaviour, Action<bool>>();
        void Rests<T>(Action<T, bool> set) where T : MonoBehaviour { var effect = host.AddComponent<T>(); advanced.Add(effect, rest => set(effect, rest)); }
        Rests<CameraFilterPack_Colors_Brightness>((e, rest) => e._Brightness = rest ? 1 : 1.5f);
        Rests<CameraFilterPack_Color_Contrast>((e, rest) => e.Contrast = rest ? 1 : 1.7f);
        Rests<CameraFilterPack_Color_Sepia>((e, rest) => e._Fade = rest ? 0 : .7f);
        Rests<CameraFilterPack_Color_Chromatic_Aberration>((e, rest) => e.Offset = rest ? 0 : .02f);
        Rests<CameraFilterPack_Sharpen_Sharpen>((e, rest) => e.Value2 = rest ? 0 : 1);
        Rests<CameraFilterPack_TV_WideScreenHorizontal>((e, rest) => e.Size = rest ? .8f : .4f);
        Rests<CameraFilterPack_TV_WideScreenVertical>((e, rest) => e.Size = rest ? .8f : .4f);
        Rests<CameraFilterPack_TV_WideScreenHV>((e, rest) => e.Size = rest ? .8f : .4f);
        Rests<CameraFilterPack_TV_WideScreenCircle>((e, rest) => e.Size = rest ? .8f : .4f);
        Rests<CameraFilterPack_TV_PlanetMars>((e, rest) => e.Fade = rest ? 0 : 1);
        Rests<CameraFilterPack_Atmosphere_Rain_Pro>((e, rest) => e.Fade = rest ? 0 : 1);
        Rests<CameraFilterPack_Blur_Bloom>((e, rest) => e.Glow = rest ? 0 : .5f);
        Rests<CameraFilterPack_Blur_Radial_Fast>((e, rest) => e.Intensity = rest ? 0 : .1f);
        Rests<CameraFilterPack_Blur_Movie>((e, rest) => (e.Radius, e.FastFilter) = rest ? (0, 1) : (random.Next(2) * 90, random.Next(4)));
        advanced.Add(added[1], rest => ((CameraFilterPack_Blur_Radial)added[1]).Intensity = rest ? 0 : .1f);
        advanced.Add(added[2], rest => ((CameraFilterPack_Color_GrayScale)added[2])._Fade = rest ? 0 : .6f);
        added = added.Union(advanced.Keys).ToArray();
        var effects = host.GetComponents<MonoBehaviour>().Where(e => e && AccessTools.Method(e.GetType(), "OnRenderImage") != null).ToArray();
        var before = effects.Select(e => e.enabled).ToArray();
        bool rests = settings.RestIdleFilters, joins = FilterFusion.Ready, running = EngineLoop.Active;
        var (target, clear, mask, rect, depth) = (camera.targetTexture, camera.clearFlags, camera.cullingMask, camera.rect, camera.depthTextureMode);
        var harmony = new Harmony("potato.filterchains");
        harmony.Patch(AccessTools.Method(typeof(FilterFusion), "Render"), postfix: new HarmonyMethod(typeof(PlayerCheck), nameof(Asked)));
        harmony.Patch(FilterGpuPassModule.Render(typeof(VideoBloom)), new HarmonyMethod(typeof(PlayerCheck), nameof(Wake)),
            new HarmonyMethod(typeof(PlayerCheck), nameof(Sleep)));
        RenderTexture noise = null, image = null;
        Dictionary<Type, int> idle = new(), restless = new();
        void Count(Dictionary<Type, int> list, MonoBehaviour effect) => list[effect.GetType()] = list.TryGetValue(effect.GetType(), out int n) ? n + 1 : 1;
        int failures = 0, alpha = 0, draws = 0, saved = 0;
        try
        {
            // Start finds the shaders.
            foreach (var effect in effects) effect.enabled = true;
            yield return null;
            yield return null;
            foreach (var effect in effects) effect.enabled = false;
            AccessTools.Method(typeof(FilterChain), "Prepare").Invoke(null, null);

            Dictionary<FieldInfo, object> State(MonoBehaviour effect)
            {
                var state = new Dictionary<FieldInfo, object>();
                for (var t = effect.GetType(); t != typeof(MonoBehaviour); t = t.BaseType)
                    foreach (var field in t.GetFields(all)) if (field.FieldType.IsValueType) state.Add(field, field.GetValue(effect));
                return state;
            }

            byte[] Draw(bool ours)
            {
                settings.RestIdleFilters = ours;
                ready.Invoke(null, new object[] { ours && joins });
                active.Invoke(null, new object[] { ours });
                UnityEngine.Random.InitState(5);
                Graphics.CopyTexture(noise, image);
                camera.Render();
                active.Invoke(null, new object[] { false });
                return Pixels45(image);
            }

            for (int chain = 0; chain < chains; chain++)
            {
                if (chain % 500 == 0)
                {
                    camera.targetTexture = null;
                    foreach (var old in new[] { noise, image }) if (old) UnityEngine.Object.DestroyImmediate(old);
                    var (width, height) = chain % 1000 == 0 ? (640, 360) : (853, 481);
                    noise = Noise45(width, height, chain);
                    image = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                    image.Create();
                }
                foreach (var effect in effects) effect.enabled = false;
                var text = new List<string>();
                foreach (var pair in standard.OrderBy(_ => random.Next()).Take(random.Next(1, 8)))
                {
                    float none = pair.Key is Filter.Fisheye or Filter.Aberration ? .5f : 0f;
                    float value = random.Next(5) switch { 0 => 1f, 1 => (float)random.NextDouble(), _ => none };
                    intensity.Invoke(blank, new object[] { pair.Key, true, value });
                    // The game's filters copy static values into their fields on each update.
                    if (pair.Value is not CameraMotionBlur) AccessTools.Method(pair.Value.GetType(), "Update")?.Invoke(pair.Value, null);
                    text.Add($"{pair.Key}={value}");
                }
                if (bloom && random.Next(3) == 0)
                {
                    bloom.enabled = true;
                    bloom.MasterAmount = random.Next(2);
                    wakes = random.Next(4) == 0;
                    text.Add("Bloom=" + bloom.MasterAmount + (wakes ? " woken" : ""));
                }
                foreach (var effect in added)
                    if (random.Next(12) == 0)
                    {
                        effect.enabled = true;
                        if (advanced.TryGetValue(effect, out var set)) set(random.Next(2) == 0);
                        text.Add(effect.GetType().Name);
                    }
                camera.targetTexture = image;
                (camera.clearFlags, camera.cullingMask, camera.rect) = (CameraClearFlags.Nothing, 0, new Rect(0, 0, 1, 1));
                var used = effects.Where(e => e.enabled).ToArray();
                foreach (var blur in used.OfType<CameraMotionBlur>())
                {
                    AccessTools.Method(typeof(CameraMotionBlur), "CalculateViewProjection").Invoke(blur, null);
                    var view = Field<Matrix4x4>(blur, "currentViewProjMat");
                    AccessTools.Field(typeof(CameraMotionBlur), "prevViewProjMat").SetValue(blur, view * Matrix4x4.Translate(new Vector3((float)random.NextDouble(), .3f)));
                    AccessTools.Field(typeof(CameraMotionBlur), "wasActive").SetValue(blur, true);
                    AccessTools.Field(typeof(CameraMotionBlur), "prevFrameCount").SetValue(blur, -1);
                }
                var start = used.Select(State).ToArray();
                var want = Draw(false);
                var stock = used.Select(State).ToArray();
                for (int i = 0; i < used.Length; i++) foreach (var pair in start[i]) pair.Key.SetValue(used[i], pair.Value);
                // The motion blur has its material from its first pass on.
                active.Invoke(null, new object[] { true });
                var resting = used.Where(e => FilterIdle.Rules.TryGetValue(e.GetType(), out var rule) && rule.Idle(e)).ToArray();
                foreach (var effect in resting) Count(idle, effect);
                spared.Clear();
                var got = Draw(true);
                draws += used.Length;
                saved += spared.Count;
                // A lone filter draws, and so do some in front of the added ones, which may look at the alpha.
                if (used.Length > 1 && !used.Any(e => added.Contains(e)))
                    foreach (var effect in resting)
                        if (!spared.Contains(effect) && !(wakes && effect == bloom)) Count(restless, effect);

                int colours = 0, worst = 0;
                for (int p = 0; p < got.Length; p++)
                {
                    if (got[p] == want[p]) continue;
                    if (p % 4 == 3) { alpha++; continue; }
                    colours++;
                    worst = Math.Max(worst, Math.Abs(got[p] - want[p]));
                }
                var changed = new List<string>();
                for (int i = 0; i < used.Length; i++)
                    foreach (var pair in stock[i])
                        if (!Equals(pair.Key.GetValue(used[i]), pair.Value)) changed.Add($"{used[i].GetType().Name}.{pair.Key.Name} {pair.Value} -> {pair.Key.GetValue(used[i])}");
                if (colours + changed.Count > 0 && ++failures <= 30)
                    Log($"chain {chain} {image.width}x{image.height} [{string.Join(", ", text)}] in order [{string.Join(", ", used.Select(e => e.GetType().Name.Replace("CameraFilterPackLegacy_", "")))}]: " +
                        $"{colours} colour channels differ by up to {worst}; {string.Join("; ", changed.Take(4))}");
                if (chain % 10 == 9) yield return null;
            }
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            settings.RestIdleFilters = rests;
            ready.Invoke(null, new object[] { joins });
            active.Invoke(null, new object[] { running });
            RenderTexture.active = null;
            (camera.targetTexture, camera.clearFlags, camera.cullingMask, camera.rect, camera.depthTextureMode) = (target, clear, mask, rect, depth);
            for (int i = 0; i < effects.Length; i++) if (effects[i]) effects[i].enabled = before[i];
            foreach (var effect in added) UnityEngine.Object.DestroyImmediate(effect);
            foreach (var old in new[] { noise, image }) if (old) UnityEngine.Object.DestroyImmediate(old);
            FilterFusion.Forget();
        }
        var never = FilterIdle.Rules.Keys.Where(t => !idle.ContainsKey(t)).Select(t => t.Name).ToArray();
        string List(Dictionary<Type, int> list) => string.Join(", ", list.OrderByDescending(p => p.Value).Select(p => $"{p.Key.Name} {p.Value}"));
        Log($"filter chains: {chains} chains, {saved} of {draws} passes not needed, {failures} chains differ, alpha differs in {alpha} pixels; " +
            $"neutral: {List(idle)}; drawn all the same: {List(restless)}; never neutral: {string.Join(", ", never)}");
        Check(failures == 0, "filter chains");
        Check(saved > 0 && restless.Count == 0 && never.Length == 0, "resting filters");
    }
}
#endif
