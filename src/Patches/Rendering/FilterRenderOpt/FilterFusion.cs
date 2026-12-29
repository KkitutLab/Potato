using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityStandardAssets.ImageEffects;

namespace Potato;

// Draws the main camera's filters with fewer passes. A filter that changes nothing rests: the picture stays in its image
// until a filter needs it. Runs of adjacent pixel-local filters join in one pass. Only the first filter of a run may read
// other pixels, because its source is a finished image. On Direct3D 11 every run has a program of its own. Each program is used only after its output matched the game's own
// shaders in every channel on this GPU. FilterPlan decides, this class owns the images.
internal static class FilterFusion
{
    // Steps 1 to 5 match Step in FilterFuse.glsl. Aberration at offset 0 copies its source and needs no step.
    private const int Sepia = 1, Gray = 2, Contrast = 3, Grain = 4, Gaussian = 5, Aberration = 6, Posterize = 7;
    // First filters. The program index is the kind minus Tv plus 1.
    private const int Tv = 11, Sharpen = 12, Bloom = 13, FishEye = 14, Compression = 15;
    // The kinds as FilterJoin.shader names them.
    private const string Letters = " SGCN AP    HBFX";
    // 0 is a filter without a program, Foreign an effect without our hook.
    private const int Foreign = -1;
    private const int Programs = 4;

    private static readonly Dictionary<Type, int> supported = new()
    {
        [typeof(CameraFilterPackLegacy_Color_Sepia)] = Sepia, [typeof(CameraFilterPackLegacy_Color_GrayScale)] = Gray,
        [typeof(CameraFilterPackLegacy_Color_Contrast)] = Contrast, [typeof(CameraFilterPackLegacy_Film_Grain)] = Grain,
        [typeof(CameraFilterPackLegacy_Blur_GaussianBlur)] = Gaussian,
        [typeof(CameraFilterPackLegacy_Color_Chromatic_Aberration)] = Aberration,
        [typeof(CameraFilterPackLegacy_TV_80)] = Tv,
        [typeof(CameraFilterPackLegacy_Sharpen_Sharpen)] = Sharpen, [typeof(VideoBloom)] = Bloom,
        [typeof(CameraFilterPackLegacy_TV_Posterize)] = Posterize,
        [typeof(CameraFilterPackLegacy_Distortion_FishEye)] = FishEye,
        [typeof(CameraFilterPackLegacy_TV_CompressionFX)] = Compression
    };
    private static readonly string[] shaderNames =
    {
        null, "Color_Sepia", "Color_GrayScale", "Color_Contrast", "Film_Grain", "Blur_GaussianBlur",
        "Color_Chromatic_Aberration", "TV_Posterize", null, null, null, "TV_80", "Sharpen_Sharpen", null, "Distortion_FishEye", "TV_CompressionFX"
    };

    private struct Slot
    {
        internal MonoBehaviour Effect;
        internal int Kind;
        internal AccessTools.FieldRef<MonoBehaviour, float> Time;
        internal FilterIdle.Rule Rule;
        // Its colours may depend on the alpha of its source.
        internal bool Careful;
    }

    private struct Meta
    {
        internal MethodInfo Method;
        internal bool Opaque;
        internal AccessTools.FieldRef<MonoBehaviour, float> Time;
    }

    private static readonly HashSet<MethodBase> hooked = new();
    private static readonly Dictionary<Type, Meta> meta = new();
    private static readonly Dictionary<Type, Slot> types = new();
    private static readonly List<MonoBehaviour> scan = new(64);
    private static readonly Shader[] originals = new Shader[Compression + 1];
    private static readonly Material[] programs = new Material[Programs];
    // Direct3D 11 only. The passes of this material by the kinds of their runs.
    private static Material join;
    private static Dictionary<int, int> joins;
    private static readonly RenderTexture[] images = new RenderTexture[2];
    private static readonly Vector4[] head = new Vector4[2], steps = new Vector4[FilterPlan.Limit];
    private static readonly int headId = Shader.PropertyToID("_Head"), stepsId = Shader.PropertyToID("_Steps"),
        countId = Shader.PropertyToID("_Count"), medium = Shader.PropertyToID("_MediumBloom"), large = Shader.PropertyToID("_LargeBloom");
    private static Slot[] slots = new Slot[64];
    private static FilterPlan.Pass[] passes = new FilterPlan.Pass[64];
    private static FilterPlan plan;
    private static int slotCount, passCount, cursor, frame, components;
    private static GameObject owner;
    private static Camera camera;
    // The first source, which Unity keeps until the end, and the image that the last filter draws to.
    private static RenderTexture first, target;
    private static bool tested;
    internal static bool Ready { get; private set; }

    internal static void Apply(Harmony harmony, IEnumerable<Type> effects)
    {
        hooked.Clear();
        types.Clear();
        // Only filters with a rule or a program can be skipped, by the module that rewrites them. GrayScale, both legacy blurs,
        // CameraMotionBlur and VideoBloom ask inside their rewritten body instead, so the pass counter still sees every call.
        var fuse = new HarmonyMethod(typeof(FilterRenderOptModule), nameof(FilterRenderOptModule.Fuse)) { priority = Priority.First };
        // Harmony leaves out later hooks after a skip, but not their finalizer. The divisor hook of this filter has to come first.
        var last = new HarmonyMethod(typeof(FilterRenderOptModule), nameof(FilterRenderOptModule.Fuse)) { priority = Priority.Last };
        var redirect = new HarmonyMethod(typeof(FilterFusion), nameof(Redirect)) { priority = Priority.First };
        foreach (var type in effects)
        {
            var method = FilterGpuPassModule.Render(type);
            if (method == null || FilterGpuPassModule.Fused.Contains(method) || !hooked.Add(method) || type == typeof(VideoBloom) || type == typeof(CameraMotionBlur)) continue;
            if (HasPotatoSkippingPrefix(method)) continue;
            harmony.Patch(method, prefix: type == typeof(CameraFilterPack_Blur_Movie) ? last :
                supported.ContainsKey(type) || FilterIdle.Rules.ContainsKey(type) ? fuse : redirect);
        }
        harmony.Patch(AccessTools.DeclaredMethod(typeof(scrCamera), "Start", Type.EmptyTypes),
            postfix: new HarmonyMethod(typeof(FilterFusion), nameof(Prepare)));
    }

    // Runs while a scene loads, never during play.
    private static void Prepare()
    {
        Forget();
        try { MotionPasses.Load(); }
        catch (Exception ex) { Main.Warn($"The motion blur keeps the game's own passes: {ex.Message}"); }
        if (tested) return;
        tested = true;
        try { Load(); }
        catch (Exception ex) { Main.Warn($"Filters stay separate: {ex.Message}"); }
    }

    private static void Load()
    {
        for (int i = 0; i < shaderNames.Length; i++)
            if (shaderNames[i] != null) originals[i] = Shader.Find("CameraFilterPackLegacy/" + shaderNames[i]);
        // No name finds this one. Without the component, the program fails its test and stays unused.
        originals[Bloom] = scrCamera.instance && scrCamera.instance.TryGetComponent(out VideoBloom bloom) && bloom.videoBloomShader ? bloom.videoBloomShader : null;
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11)
        {
            LoadJoins();
            return;
        }
        // FilterFusionTest checks these far more strictly than a small self-test would.
        var shaders = GpuPrograms.Load(FilterFuseProgram.Bundle, _ => true,
            "filterfuse0", "filterfuse1", "filterfuse2", "filterfuse3");
        if (shaders == null) return;
        for (int i = 0; i < Programs; i++)
            programs[i] = new Material(shaders[i]) { hideFlags = HideFlags.HideAndDontSave };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // The portable programs know two ways to round to 8 bits: 1 is NVIDIA's, 0 the plain one. The GLCore ones ignore this.
        int exact = FilterFusionTest.Run(programs, originals, SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLCore ? 0 : 1);
        for (int i = 0; i < Programs; i++)
            if ((exact & (1 << i)) == 0)
            {
                UnityEngine.Object.DestroyImmediate(programs[i]);
                programs[i] = null;
            }
        // Program 0 proves the steps that all others share.
        Ready = programs[0];
        if (!Ready) Main.Warn($"Filters stay separate: the self-test failed on {SystemInfo.graphicsDeviceType}.");
        Main.Log($"Filter fusion self-test: {FilterFusionTest.Differing} differing channels of {FilterFusionTest.Compared}, " +
            $"exact programs {Convert.ToString(exact, 2).PadLeft(Programs, '0')}, {clock.ElapsedMilliseconds} ms");
    }

    // The program that chooses its steps while it runs takes longer here than the separate passes.
    private static void LoadJoins()
    {
        if (GpuPrograms.LoadDirect3D11(_ => true, "filterjoin") is not { } shaders) return;
        join = new Material(shaders[0]) { hideFlags = HideFlags.HideAndDontSave };
        join.SetVector("_Exact", new Vector4(1, 8388608, 8388608, -1f / 8192));
        var runs = new Dictionary<int, int>();
        for (int i = 0; i < join.passCount; i++)
        {
            int run = 0;
            string name = join.GetPassName(i);
            for (int k = 0; k < name.Length - 1; k++) run = run << 4 | Letters.IndexOf(name[k]);
            // The last character is the way to round.
            runs.Add(run << 4 | name[^1] - '0', i);
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        joins = FilterFusionTest.Joins(join, runs, originals);
        Ready = joins.Count != 0;
        if (!Ready) Main.Warn("Filters stay separate: the self-test failed.");
        Main.Log($"Filter fusion self-test: {joins.Count} of {runs.Count / 3} runs exact, {clock.ElapsedMilliseconds} ms");
    }

    internal static void Forget()
    {
        owner = null;
        camera = null;
        first = target = null;
        slotCount = passCount = cursor = 0;
        Array.Clear(slots, 0, slots.Length);
        for (int i = 0; i < images.Length; i++) Release(ref images[i]);
        MotionPasses.Release();
    }

    internal static void Shutdown()
    {
        Ready = tested = false;
        Forget();
        MotionPasses.Shutdown();
        for (int i = 0; i < Programs; i++)
        {
            if (programs[i]) UnityEngine.Object.DestroyImmediate(programs[i]);
            programs[i] = null;
        }
        if (join) UnityEngine.Object.DestroyImmediate(join);
        join = null;
        joins = null;
    }

    private static void Release(ref RenderTexture image)
    {
        if (image)
        {
            image.Release();
            UnityEngine.Object.Destroy(image);
        }
        image = null;
    }

    private static bool HasPotatoSkippingPrefix(MethodBase method)
    {
        if (Harmony.GetPatchInfo(method) is not { } info) return false;
        foreach (var p in info.Prefixes)
            if (p.owner == PatchRegistry.HarmonyId && p.PatchMethod.ReturnType == typeof(bool)) return true;
        return false;
    }

    internal static void Redirect(MonoBehaviour __instance, ref RenderTexture __0, ref RenderTexture __1) =>
        Render(__instance, ref __0, ref __1);

    // False when the filter's own pass is not needed. Otherwise it may get other images than Unity's.
    internal static bool Render(MonoBehaviour __instance, ref RenderTexture __0, ref RenderTexture __1)
    {
        if (!Ready && !Main.Settings.RestIdleFilters) return true;
        int index = Find(__instance, __0, __1);
        if (index >= 0 && passes[index].Kind == FilterPlan.Kind.Neutral && !slots[passes[index].Slot].Rule.Idle(__instance))
        {
            // Another mod's hook woke the filter for this call. The picture goes back to where Unity says it is.
            var picture = At(plan.Held, __0);
            if (picture != __0 && !FilterChain.Copy(picture, __0)) Graphics.Blit(picture, __0);
            index = Plan(__instance, __0, __1);
        }
        if (index < 0) return true;
        cursor = index + 1;
        ref var pass = ref passes[index];
        FilterPlan.Move move;
        RenderTexture from, to = null;
        while (true)
        {
            var before = plan;
            move = plan.Next(new Span<FilterPlan.Pass>(passes, 0, passCount), index);
            from = At(move.From, __0);
            if (move.Act == FilterPlan.Act.Rest) break;
            to = move.To is FilterPlan.Place.Own or FilterPlan.Place.Other ? Image((int)move.To, __0, __1) : At(move.To, __1);
            if (move.To != FilterPlan.Place.Unity ? to : move.Act == FilterPlan.Act.Stock || Fits(from, to)) break;
            // Ask again without the image that is not there.
            plan = before;
            if (move.To == FilterPlan.Place.Unity) pass.Kind = FilterPlan.Kind.Plain;
            else if (move.To == FilterPlan.Place.Final) plan.Final = false;
            else plan.Own = false;
        }
        switch (move.Act)
        {
            // A resting filter that has to move the picture only copies it.
            case FilterPlan.Act.Stock when pass.Kind != FilterPlan.Kind.Neutral || !FilterChain.Copy(from, to):
                __0 = from;
                __1 = to;
                return true;
            case FilterPlan.Act.Draw:
                Submit(index, move.End, from, to);
                for (int i = index + 1; i < move.End; i++)
                    if (passes[i].Kind != FilterPlan.Kind.Neutral) passes[i].Drawn = true;
                break;
            // The last picture has to end up in the camera's image. The plan sees to that, whatever Unity passes here.
            case FilterPlan.Act.Rest when cursor == passCount && from != (__1 ? __1 : target):
                Graphics.Blit(from, __1);
                break;
        }
        ref var slot = ref slots[pass.Slot];
        if (slot.Time != null) slot.Time(__instance) = Next(slot.Time(__instance));
        if (pass.Kind == FilterPlan.Kind.Neutral && __instance is CameraMotionBlur blur) FilterChain.Remember(blur, __0);
        // Unity expects the output to be bound, even when the picture is elsewhere.
        if (move.Act == FilterPlan.Act.Rest || !ReferenceEquals(to, __1)) RenderTexture.active = __1;
        return false;
    }

    private static RenderTexture At(FilterPlan.Place place, RenderTexture unity) => place switch
    {
        FilterPlan.Place.Own => images[0], FilterPlan.Place.Other => images[1],
        FilterPlan.Place.First => first, FilterPlan.Place.Final => target, _ => unity
    };

    private static float Next(float time)
    {
        time += Time.deltaTime;
        return time > 100f ? 0f : time;
    }

    private static bool Stores(RenderTexture image) => image && image.antiAliasing == 1 &&
        image.graphicsFormat is GraphicsFormat.R8G8B8A8_UNorm or GraphicsFormat.B8G8R8A8_UNorm;

    private static bool SameSize(RenderTexture a, RenderTexture b) => a.width == b.width && a.height == b.height;

    // A chain that ends on another size samples between pixels. A null output is the camera's own target.
    private static bool Fits(RenderTexture source, RenderTexture output)
    {
        if (output) return SameSize(source, output);
        if (camera.pixelWidth != source.width || camera.pixelHeight != source.height) return false;
        var target = camera.targetTexture;
        return target ? SameSize(source, target) : Screen.width == source.width && Screen.height == source.height;
    }

    private static RenderTexture Image(int index, RenderTexture source, RenderTexture output)
    {
        if (!Stores(output) || !SameSize(source, output)) return null;
        ref var image = ref images[index];
        if (image && image.IsCreated() && SameSize(image, output) && image.graphicsFormat == output.graphicsFormat)
        {
            // A later effect may have changed the sampling of its source.
            if (image.filterMode != output.filterMode) image.filterMode = output.filterMode;
            if (image.wrapMode != output.wrapMode) image.wrapMode = output.wrapMode;
            return image;
        }
        Release(ref image);
        var desc = output.descriptor;
        desc.depthBufferBits = 0;
        image = new RenderTexture(desc)
        {
            hideFlags = HideFlags.HideAndDontSave, filterMode = output.filterMode, wrapMode = output.wrapMode
        };
        if (image.Create()) return image;
        Release(ref image);
        return null;
    }

    private static void Submit(int index, int end, RenderTexture source, RenderTexture output)
    {
        int count = 0, run = 0;
        var material = joins != null ? join : programs[0];
        RenderTexture blurred = null, other = null;
        for (int i = index; i < end; i++)
        {
            if (passes[i].Kind == FilterPlan.Kind.Neutral) continue;
            ref var slot = ref slots[passes[i].Slot];
            // Each filter advances its own time when its turn comes.
            float time = slot.Time == null ? 0 : Next(slot.Time(slot.Effect));
            run = run << 4 | slot.Kind;
            if (slot.Kind >= Tv || joins != null && slot.Kind == Aberration)
            {
                if (joins == null) material = programs[slot.Kind - Tv + 1];
                Head(slot.Effect, slot.Kind, time, source);
                if (slot.Effect is VideoBloom bloom)
                {
                    FilterChain.Glow(bloom, source, out blurred, out other);
                    material.SetTexture(medium, blurred);
                    material.SetTexture(large, other);
                }
                continue;
            }
            if (slot.Kind == Aberration) continue;
            var step = new Vector4(slot.Kind, Value(slot.Effect, slot.Kind), time);
            steps[count++] = step;
            if (slot.Kind == Gaussian) steps[count++] = step;
        }
        Draw(material, source, output, count, head, steps, joins != null ? joins[run] : -1);
        if (blurred) RenderTexture.ReleaseTemporary(blurred);
        if (other) RenderTexture.ReleaseTemporary(other);
    }

    internal static void Draw(Material material, Texture source, RenderTexture output, int count,
        Vector4[] first, Vector4[] list, int pass = -1)
    {
        material.SetVectorArray(headId, first);
        if (count != 0) material.SetVectorArray(stepsId, list);
        if (pass < 0) material.SetFloat(countId, count);
        Graphics.Blit(source, output, material, pass);
    }

    private static void Head(MonoBehaviour effect, int kind, float time, RenderTexture source)
    {
        head[0] = new Vector4(time, kind is Tv or Bloom ? 0 : Value(effect, kind));
        head[1] = new Vector4(source.width, source.height);
        if (effect is CameraFilterPackLegacy_Sharpen_Sharpen s) head[0] = new Vector4(time, s.Value, s.Value2);
        if (effect is not VideoBloom bloom) return;
        head[0] = FilterChain.Amounts(bloom);
        head[0].z = bloom.BlendMode == VideoBloom.BlendingMode.Screen ? 1 : 0;
        head[1] = FilterChain.Tint(bloom);
    }

    private static float Value(MonoBehaviour effect, int kind) => kind switch
    {
        Sepia => ((CameraFilterPackLegacy_Color_Sepia)effect).Intensity,
        Gray => ((CameraFilterPackLegacy_Color_GrayScale)effect).Intensity,
        Contrast => ((CameraFilterPackLegacy_Color_Contrast)effect).Contrast,
        Grain => ((CameraFilterPackLegacy_Film_Grain)effect).Value,
        Gaussian => ((CameraFilterPackLegacy_Blur_GaussianBlur)effect).Size,
        Posterize => ((CameraFilterPackLegacy_TV_Posterize)effect).Posterize,
        Sharpen => ((CameraFilterPackLegacy_Sharpen_Sharpen)effect).Value,
        FishEye => ((CameraFilterPackLegacy_Distortion_FishEye)effect).Distortion,
        Compression => ((CameraFilterPackLegacy_TV_CompressionFX)effect).Parasite,
        _ => ((CameraFilterPackLegacy_Color_Chromatic_Aberration)effect).Offset
    };

    private static Shader ShaderOf(MonoBehaviour effect) => effect switch
    {
        CameraFilterPackLegacy_Color_Sepia e => e.SCShader,
        CameraFilterPackLegacy_Color_GrayScale e => e.SCShader,
        CameraFilterPackLegacy_Color_Contrast e => e.SCShader,
        CameraFilterPackLegacy_Film_Grain e => e.SCShader,
        CameraFilterPackLegacy_Blur_GaussianBlur e => e.SCShader,
        CameraFilterPackLegacy_Color_Chromatic_Aberration e => e.SCShader,
        CameraFilterPackLegacy_TV_80 e => e.SCShader,
        CameraFilterPackLegacy_Sharpen_Sharpen e => e.SCShader,
        CameraFilterPackLegacy_TV_Posterize e => e.SCShader,
        CameraFilterPackLegacy_Distortion_FishEye e => e.SCShader,
        CameraFilterPackLegacy_TV_CompressionFX e => e.SCShader,
        VideoBloom e => e.videoBloomShader,
        _ => null
    };

    private static bool Local(in Slot slot)
    {
        if (slot.Kind is < Sepia or > Posterize || !ReferenceEquals(ShaderOf(slot.Effect), originals[slot.Kind])) return false;
        float value = Value(slot.Effect, slot.Kind);
        return slot.Kind switch
        {
            // At rest they only copy. That gets no program of its own.
            Gaussian or Aberration => joins == null && value == 0,
            Posterize => joins != null && float.IsFinite(value) && value != 0,
            _ => float.IsFinite(value)
        };
    }

    private static bool Starts(in Slot slot, RenderTexture source)
    {
        if (slot.Kind < Tv && (joins == null || slot.Kind != Aberration)) return false;
        // Offsets between pixels: a few of them round differently on NVIDIA. Whole ones only read other pixels.
        if (slot.Effect is CameraFilterPackLegacy_Sharpen_Sharpen { Value2: var offset and not (0f or 1f) } &&
            (joins == null || offset != Mathf.Floor(offset) || !(Mathf.Abs(offset) < 65536f))) return false;
        if (joins != null)
        {
            // No run starts with the old television: a few of its pixels round differently on NVIDIA.
            if (slot.Kind == Tv || slot.Kind != Bloom && !float.IsFinite(Value(slot.Effect, slot.Kind))) return false;
        }
        else if (slot.Kind > Bloom || programs[slot.Kind - Tv + 1] is null) return false;
        return ReferenceEquals(ShaderOf(slot.Effect), originals[slot.Kind]) &&
            (slot.Effect is not VideoBloom bloom || FilterChain.Glows(bloom, source));
    }

    private static FilterPlan.Kind Classify(in Slot slot, bool careful, RenderTexture source)
    {
        if (slot.Rule != null && Main.Settings.RestIdleFilters && !(careful && slot.Rule.Opaque) && slot.Rule.Idle(slot.Effect))
            return FilterPlan.Kind.Neutral;
        if (!Ready) return FilterPlan.Kind.Plain;
        return Local(slot) ? FilterPlan.Kind.Local : Starts(slot, source) ? FilterPlan.Kind.Head : FilterPlan.Kind.Plain;
    }

    // Reading the filters of a camera takes milliseconds. The level start does it, so the first filter of the song does not.
    internal static bool Prepare(GameObject host)
    {
        types.Clear();
        return Refresh(host);
    }

    private static bool Refresh(GameObject host)
    {
        owner = host;
        camera = host.GetComponent<Camera>();
        components = host.GetComponentCount();
        host.GetComponents(scan);
        if (slots.Length < scan.Count)
        {
            slots = new Slot[scan.Count];
            passes = new FilterPlan.Pass[scan.Count];
        }
        slotCount = 0;
        foreach (var effect in scan)
        {
            if (!effect) continue;
            var type = effect.GetType();
            if (!types.TryGetValue(type, out var slot)) types.Add(type, slot = Describe(type));
            if (slot.Kind == int.MinValue) continue;
            slot.Effect = effect;
            slots[slotCount++] = slot;
        }
        scan.Clear();
        return camera;
    }

    private static Meta Inspect(Type type)
    {
        if (meta.TryGetValue(type, out var info)) return info;
        MethodInfo method = null;
        for (var t = type; t != null && t != typeof(MonoBehaviour) && method == null; t = t.BaseType)
            method = FilterGpuPassModule.Render(t);
        if (method != null)
        {
            info.Method = method;
            info.Opaque = method.IsDefined(typeof(ImageEffectOpaque), true);
            if ((supported.ContainsKey(type) || FilterIdle.Rules.ContainsKey(type)) &&
                AccessTools.DeclaredField(type, "TimeX") is { } time)
                info.Time = AccessTools.FieldRefAccess<MonoBehaviour, float>(time);
        }
        meta.Add(type, info);
        return info;
    }

    private static Slot Describe(Type type)
    {
        var info = Inspect(type);
        var method = info.Method;
        if (method == null) return new Slot { Kind = int.MinValue };
        if (!hooked.Contains(method) && !FilterGpuPassModule.Fused.Contains(method) || !RenderGuard.Private(method) || info.Opaque)
            return new Slot { Kind = Foreign, Careful = true };
        FilterIdle.Rules.TryGetValue(type, out var rule);
        // A run reads the values of its filters early. Another mod's hook may change them for the filter's own call.
        int kind = RenderGuard.Exclusive(method) ? supported.GetValueOrDefault(type) : 0;
        return new Slot
        {
            Kind = kind, Rule = rule, Careful = !FilterIdle.Blind(type),
            Time = kind != 0 || rule != null ? info.Time : null
        };
    }

    // The place of this effect in the chain. An effect without our hook is not seen: it reads Unity's image and leaves its
    // picture in the next one.
    private static int Find(MonoBehaviour effect, RenderTexture source, RenderTexture output)
    {
        if (frame == Time.frameCount)
            for (int i = cursor; i < passCount; i++)
            {
                if (ReferenceEquals(slots[passes[i].Slot].Effect, effect)) return i;
                if (passes[i].Kind == FilterPlan.Kind.Foreign) plan.Held = FilterPlan.Place.Unity;
            }
        return Plan(effect, source, output);
    }

    // Unity runs the enabled effects in component order. This is the first one that we see of this image. -1 for other cameras.
    private static int Plan(MonoBehaviour effect, RenderTexture source, RenderTexture output)
    {
        passCount = cursor = 0;
        var rig = scrCamera.instance;
        if (!rig || !rig.camobj) return -1;
        var host = effect.gameObject;
        if (host != rig.camobj.gameObject) return -1;
        if (!ReferenceEquals(host, owner) || host.GetComponentCount() != components)
        {
            if (!Prepare(host)) return -1;
        }
        int index = -1;
        for (int i = 0; i < slotCount; i++)
        {
            var other = slots[i].Effect;
            if (!other)
            {
                index = -1;
                break;
            }
            if (ReferenceEquals(other, effect)) index = passCount;
            else if (!other.isActiveAndEnabled) continue;
            passes[passCount++] = new FilterPlan.Pass { Slot = i };
        }
        if (index < 0)
        {
            // Replaced components are found on the next frame.
            owner = null;
            passCount = 0;
            return -1;
        }
        frame = Time.frameCount;
        first = source;
        target = camera.targetTexture;
        bool usable = Stores(source) && Alike(source, output), careful = false;
        for (int i = passCount - 1; i >= index; i--)
        {
            ref var slot = ref slots[passes[i].Slot];
            passes[i].Kind = slot.Kind == Foreign ? FilterPlan.Kind.Foreign :
                usable ? Classify(slot, careful, source) : FilterPlan.Kind.Plain;
            passes[i].Steps = slot.Kind switch { Gaussian => 2, >= Sepia and <= Grain or Posterize => 1, _ => 0 };
            passes[i].Code = slot.Kind;
            careful |= slot.Careful;
        }
        plan = new FilterPlan
        {
            // Unity takes back the source of every effect but the first.
            Held = usable && index == 0 ? FilterPlan.Place.First : FilterPlan.Place.Unity,
            Own = usable, Loop = source == target, Runs = joins,
            Final = usable && Stores(target) && target.graphicsFormat == source.graphicsFormat && Fits(source, null)
        };
        return index;
    }

    // One can stand in for the other, whatever reads it.
    private static bool Alike(RenderTexture a, RenderTexture b) => b && b.antiAliasing == 1 && SameSize(a, b) &&
        a.graphicsFormat == b.graphicsFormat && a.filterMode == b.filterMode && a.wrapModeU == b.wrapModeU &&
        a.wrapModeV == b.wrapModeV && (a.anisoLevel == b.anisoLevel || Anisotropy(a) == Anisotropy(b)) && a.mipMapBias == b.mipMapBias;

    // Level 1 only means more than 0 when the quality settings raise it.
    private static int Anisotropy(Texture image) =>
        QualitySettings.anisotropicFiltering == AnisotropicFiltering.ForceEnable ? image.anisoLevel : Math.Max(image.anisoLevel, 1);
}
