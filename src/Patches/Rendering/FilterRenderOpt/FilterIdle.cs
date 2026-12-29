using System;
using System.Collections.Generic;
using UnityEngine;
using UnityStandardAssets.ImageEffects;

namespace Potato;

// Filters at a value where every pixel keeps its colour. Each rule comes from the filter's shader, and the game showed the
// same picture with and without the filter. FilterFusion then leaves out its pass.
internal static class FilterIdle
{
    internal sealed class Rule
    {
        // The filter's shader writes 1 to alpha. No filter of the game looks at it, but an effect of another kind may.
        internal readonly bool Opaque;
        // Null where the rule itself looks at the shader.
        private readonly string name;
        private readonly Func<MonoBehaviour, Shader> current;
        private readonly Func<MonoBehaviour, bool> idle;
        private Shader original;

        internal Rule(string name, bool opaque, Func<MonoBehaviour, Shader> current, Func<MonoBehaviour, bool> idle) =>
            (this.name, Opaque, this.current, this.idle) = (name, opaque, current, idle);

        internal bool Idle(MonoBehaviour effect)
        {
            if (!idle(effect)) return false;
            if (name == null) return true;
            if (!original) original = Shader.Find(name);
            return original && ReferenceEquals(current(effect), original);
        }
    }

    internal static readonly Dictionary<Type, Rule> Rules = new();

    static FilterIdle()
    {
        Add<CameraFilterPackLegacy_Color_Sepia>("Color_Sepia", true, e => e.SCShader, e => e.Intensity == 0f);
        Add<CameraFilterPackLegacy_Color_GrayScale>("Color_GrayScale", true, e => e.SCShader, e => e.Intensity == 0f);
        Add<CameraFilterPackLegacy_Color_Contrast>("Color_Contrast", true, e => e.SCShader, e => e.Contrast == 1f);
        Add<CameraFilterPackLegacy_Color_Chromatic_Aberration>("Color_Chromatic_Aberration", false, e => e.SCShader, e => e.Offset == 0f);
        Add<CameraFilterPackLegacy_Film_Grain>("Film_Grain", false, e => e.SCShader, e => e.Value == 0f);
        Add<CameraFilterPackLegacy_Noise_TV>("Noise_TV", false, e => e.SCShader, e => e.Fade == 0f);
        Add<CameraFilterPackLegacy_Pixelisation_OilPaint>("Pixelisation_OilPaint", true, e => e.SCShader, e => e.Value == 0f);
        Add<CameraFilterPackLegacy_TV_CompressionFX>("TV_CompressionFX", true, e => e.SCShader, e => e.Parasite == 0f);
        Add<CameraFilterPackLegacy_Atmosphere_Rain>("Atmosphere_Rain", false, e => e.SCShader, e => e.Intensity == 0f || e.Fade == 0f);
        // A flake needs noise below 1 times the threshold to pass 0.9.
        Add<CameraFilterPackLegacy_Atmosphere_Snow_8bits>("Atmosphere_Snow_8bits", true, e => e.SCShader, e => e.Threshold <= .9f || e.Fade == 0f);
        Add<CameraFilterPackLegacy_Light_Water2>("Light_Water2", false, e => e.SCShader, e => e.Intensity == 0f);
        Add<CameraFilterPackLegacy_Drawing_Paper>("Drawing_Paper", true, e => e.SCShader, e => e.Fade_With_Original == 0f);
        Add<CameraFilterPackLegacy_Sharpen_Sharpen>("Sharpen_Sharpen", false, e => e.SCShader, e => e.Value2 == 0f);
        // One sample at the pixel itself. Size 0 takes none and divides by it.
        Add<CameraFilterPackLegacy_Blur_Focus>("Blur_Focus", true, e => e.SCShader, e => Mathf.Round(e._Size / .2f) == 1f);
        Add<CameraFilterPackLegacy_Blur_Blurry>("Blur_Blurry", true, e => e.SCShader, e => e.Amount == 0f && e.FastFilter <= 1);
        Add<CameraFilterPackLegacy_Blur_GaussianBlur>("Blur_GaussianBlur", true, e => e.SCShader, e => e.Size == 0f);
        Add<CameraFilterPackLegacy_Distortion_FishEye>("Distortion_FishEye", true, e => e.SCShader, e => e.Distortion == .5f);
        // The same filters and others from the game's advanced filter event.
        Add<CameraFilterPack_Colors_Brightness>("Colors_Brightness", true, e => e.SCShader, e => e._Brightness == 1f);
        Add<CameraFilterPack_Color_Contrast>("Color_Contrast", true, e => e.SCShader, e => e.Contrast == 1f);
        Add<CameraFilterPack_Color_Sepia>("Color_Sepia", true, e => e.SCShader, e => e._Fade == 0f);
        Add<CameraFilterPack_Color_GrayScale>("Color_GrayScale", true, e => e.SCShader, e => e._Fade == 0f);
        Add<CameraFilterPack_Color_Chromatic_Aberration>("Color_Chromatic_Aberration", false, e => e.SCShader, e => e.Offset == 0f);
        Add<CameraFilterPack_Sharpen_Sharpen>("Sharpen_Sharpen", false, e => e.SCShader, e => e.Value2 == 0f);
        Add<CameraFilterPack_TV_WideScreenHorizontal>("TV_WideScreenHorizontal", true, e => e.SCShader, e => Outside(e.Size, e.Smooth));
        Add<CameraFilterPack_TV_WideScreenVertical>("TV_WideScreenVertical", true, e => e.SCShader, e => Outside(e.Size, e.Smooth));
        Add<CameraFilterPack_TV_WideScreenHV>("TV_WideScreenHV", true, e => e.SCShader, e => Outside(e.Size, e.Smooth));
        Add<CameraFilterPack_TV_WideScreenCircle>("TV_WideScreenCircle", true, e => e.SCShader, e => Outside(e.Size, e.Smooth));
        Add<CameraFilterPack_TV_PlanetMars>("TV_PlanetMars", true, e => e.SCShader, e => e.Fade == 0f && e.Distortion != 0f);
        Add<CameraFilterPack_Atmosphere_Rain_Pro>("Atmosphere_Rain_Pro", false, e => e.SCShader,
            e => e.Fade == 0f || e.Intensity == 0f && e.DropOnOff == 0f);
        Add<CameraFilterPack_Blur_Bloom>("Blur_Bloom", true, e => e.SCShader, e => e.Glow == 0f);
        Add<CameraFilterPack_Blur_Radial>("Blur_Radial", false, e => e.SCShader, e => e.Intensity == 0f);
        Add<CameraFilterPack_Blur_Radial_Fast>("Blur_Radial_Fast", false, e => e.SCShader, e => e.Intensity == 0f);
        // Every sample at the pixel itself. A larger divisor also shrinks the picture.
        Add<CameraFilterPack_Blur_Movie>("Blur_Movie", false, e => e.SCShader,
            e => e.Radius == 0f && e.FastFilter == 1 && e.Factor is >= 0f and < 1e6f);
        Add<CameraMotionBlur>(null, false, null, FilterChain.Still);
        // The game itself only copies the picture then.
        Add<VideoBloom>(null, false, null, e => e.MasterAmount == 0f || e.MediumAmount == 0f && e.LargeAmount == 0f);
    }

    // The black border starts behind the corners. The shader divides by Smooth.
    private static bool Outside(float size, float smooth) => 1f / smooth > 0f && size - smooth is > .7072f and < 1e6f;

    private static void Add<T>(string name, bool opaque, Func<T, Shader> current, Func<T, bool> idle) where T : MonoBehaviour =>
        Rules.Add(typeof(T), new Rule(name == null ? null : typeof(T).Name[..^name.Length].TrimEnd('_') + "/" + name, opaque,
            current == null ? null : e => current((T)e), e => idle((T)e)));

    // True for filters whose colours never depend on alpha: all of the game's own filter event, and all hooked ones of the
    // advanced event but these. Look at the shader before hooking another one.
    internal static bool Blind(Type type) => type == typeof(VideoBloom) || type == typeof(CameraMotionBlur) ||
        type == typeof(PolarScreen) || type.Name.StartsWith("CameraFilterPackLegacy_", StringComparison.Ordinal) ||
        type.Name.StartsWith("CameraFilterPack_", StringComparison.Ordinal) && !readers.Contains(type);

    private static readonly HashSet<Type> readers = new()
    {
        typeof(CameraFilterPack_Distortion_FishEye), typeof(CameraFilterPack_Edge_Edge_filter), typeof(CameraFilterPack_Light_Water2),
        typeof(CameraFilterPack_AAA_SuperComputer), typeof(CameraFilterPack_TV_Old_Movie_2), typeof(CameraFilterPack_Atmosphere_Rain_Pro),
        typeof(CameraFilterPack_Blur_Bloom)
    };
}
