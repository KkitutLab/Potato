#if ML
using System;
using MelonLoader;
using MelonLoader.Preferences;

namespace Potato;

internal static class MelonPrefs
{
    internal static void Bind(PotatoSettings s)
    {
        var category = MelonPreferences.CreateCategory(Info.Name, Info.Name);

        var tiles = category.CreateEntry("VirtualTileMode", s.VirtualTileMode == VirtualTileMode.On, "Virtual Tiles",
            "Virtualizes floors and events to speed up large charts. Off uses the stock game path.");
        s.VirtualTileMode = tiles.Value ? VirtualTileMode.On : VirtualTileMode.Off;
        tiles.OnEntryValueChanged.Subscribe((_, next) =>
        {
            s.VirtualTileMode = next ? VirtualTileMode.On : VirtualTileMode.Off;
            Main.SettingsChanged();
        });

        Bool(category, "VfxScrubCompaction", "VFX Scrub Compaction",
            "Faster effect scrubbing in the level editor.", s.VfxScrubCompaction, v => s.VfxScrubCompaction = v);
        Bool(category, "MultiPlanetSeekIndex", "Multi-Planet Seek Index",
            "Faster seeking with multiple planets.", s.MultiPlanetSeekIndex, v => s.MultiPlanetSeekIndex = v);
        Bool(category, "DecorationBuildQuadFix", "Decoration Build Quad Fix",
            "Fixes decoration quads built while loading a level.", s.DecorationBuildQuadFix, v => s.DecorationBuildQuadFix = v);
        Bool(category, "PrepVfxAndEventsFast", "Fast VFX and Event Prep",
            "Prepares chart effects and events faster on load.", s.PrepVfxAndEventsFast, v => s.PrepVfxAndEventsFast = v);
        Bool(category, "FastJsonAndDecode", "Fast JSON and Decode",
            "Faster chart JSON parsing and decoding.", s.FastJsonAndDecode, v => s.FastJsonAndDecode = v);
        Bool(category, "CachePropertyEnums", "Cache Property Enums",
            "Caches decoded property enum values.", s.CachePropertyEnums, v => s.CachePropertyEnums = v);
        Bool(category, "PoolChartKeys", "Pool Chart Keys",
            "Reuses chart key objects to cut allocations.", s.PoolChartKeys, v => s.PoolChartKeys = v);
        Bool(category, "GuardBrokenSprites", "Guard Broken Sprites",
            "Prevents errors from broken or missing sprites.", s.GuardBrokenSprites, v => s.GuardBrokenSprites = v);
        Bool(category, "EditorSnapshotAndBatch", "Editor Snapshot and Batch",
            "Draws editor previews in batches.", s.EditorSnapshotAndBatch, v => s.EditorSnapshotAndBatch = v);
        Bool(category, "ReleaseClosedEditor", "Release Closed Editor",
            "Frees editor data after the editor closes.", s.ReleaseClosedEditor, v => s.ReleaseClosedEditor = v);
        Bool(category, "BulkEditorPicking", "Parallel Editor Picking (Experimental)",
            "May affect selection on large maps.", s.BulkEditorPicking, v => s.BulkEditorPicking = v);
        Bool(category, "PrewarmRecolorMeshes", "Prewarm Recolor Meshes (Experimental)",
            "Adds load time; skipped with custom geometry hooks.", s.PrewarmRecolorMeshes, v => s.PrewarmRecolorMeshes = v);
        Bool(category, "CompressTextures", "Compress Chart Images (BC3)",
            "Uses less video memory, slightly lossy. Applies when a level is opened.", s.CompressTextures, v => s.CompressTextures = v);

        Bool(category, "VolumeTrackZeroAlloc", "Volume Track Zero Alloc",
            "Removes allocations in audio volume tracks.", s.VolumeTrackZeroAlloc, v => s.VolumeTrackZeroAlloc = v);
        Bool(category, "HoldRendererDirtyCache", "Hold Renderer Dirty Cache",
            "Caches hold renderer state.", s.HoldRendererDirtyCache, v => s.HoldRendererDirtyCache = v);
        Bool(category, "DOTweenBatchAndHudHandles", "DOTween Batch and HUD Handles",
            "Batches DOTween updates and reuses HUD handles.", s.DOTweenBatchAndHudHandles, v => s.DOTweenBatchAndHudHandles = v);
        Bool(category, "BeatAndFloorFastPath", "Beat and Floor Fast Path",
            "Faster beat and floor updates.", s.BeatAndFloorFastPath, v => s.BeatAndFloorFastPath = v);
        Bool(category, "SkipIdleBeatListeners", "Skip Idle Beat Listeners",
            "Skips inactive beat listeners.", s.SkipIdleBeatListeners, v => s.SkipIdleBeatListeners = v);
        Bool(category, "InputAndPlayerZeroAlloc", "Input and Player Zero Alloc",
            "Removes allocations in input and player updates.", s.InputAndPlayerZeroAlloc, v => s.InputAndPlayerZeroAlloc = v);
        Bool(category, "SmoothPlanets", "Smooth Planets",
            "Evens out small clock jumps on screen. Judgement stays stock. Needs DOTween Batch.", s.SmoothPlanets, v => s.SmoothPlanets = v);
        Bool(category, "DisableRewired", "Always Disable Rewired",
            "Disables gamepads. Needs Input and Player Zero Alloc.", s.DisableRewired, v => s.DisableRewired = v);

        Bool(category, "DecorationRuntimeFastPath", "Decoration Runtime Fast Path",
            "Faster decoration runtime updates.", s.DecorationRuntimeFastPath, v => s.DecorationRuntimeFastPath = v);
        Bool(category, "ReuseTextMeasurements", "Reuse Text Measurements",
            "Reuses text measurement results.", s.ReuseTextMeasurements, v => s.ReuseTextMeasurements = v);
        Bool(category, "FastMoveTagLookup", "Fast Move Tag Lookup",
            "Faster move tag lookups.", s.FastMoveTagLookup, v => s.FastMoveTagLookup = v);
        Bool(category, "FilterReflectionAndBlitFix", "Filter Reflection and Blit Fix",
            "Fixes filter reflection and blit paths.", s.FilterReflectionAndBlitFix, v => s.FilterReflectionAndBlitFix = v);
        Bool(category, "CacheFilterResets", "Cache Filter Resets",
            "Caches filter reset calls.", s.CacheFilterResets, v => s.CacheFilterResets = v);
        Bool(category, "RenderTelemetry", "Render Telemetry",
            "Shows render counters when Performance Stats is on.", s.RenderTelemetry, v => s.RenderTelemetry = v);
        Bool(category, "TraceCameraPasses", "Trace Camera Passes (No-op)",
            "Does nothing. Used by the test runner.", s.TraceCameraPasses, v => s.TraceCameraPasses = v);
        Bool(category, "FilterPropertyIds", "Filter Property IDs",
            "Uses cached filter property IDs.", s.FilterPropertyIds, v => s.FilterPropertyIds = v);
        Bool(category, "RestIdleFilters", "Skip Idle Filters",
            "Skips filters that change nothing.", s.RestIdleFilters, v => s.RestIdleFilters = v);
        Bool(category, "PrewarmFilters", "Prewarm Filters",
            "Builds filter programs before the level starts.", s.PrewarmFilters, v => s.PrewarmFilters = v);
        Bool(category, "PrewarmCode", "Prewarm Code",
            "Compiles effect code outside of play.", s.PrewarmCode, v => s.PrewarmCode = v);
        Bool(category, "FastMotionBlur", "Faster Motion Blur",
            "Enabled after a pixel-exact GPU check.", s.FastMotionBlur, v => s.FastMotionBlur = v);
        Bool(category, "FastMovieBlur", "Faster Movie Blur",
            "Approximate Movie blur. Colours may differ slightly.", s.FastMovieBlur, v => s.FastMovieBlur = v);
        Bool(category, "ExtraFilterLifetimeFix", "Extra Filter Lifetime Fix",
            "Extra lifetime safety for filters.", s.ExtraFilterLifetimeFix, v => s.ExtraFilterLifetimeFix = v);
        Bool(category, "RenderCulling", "Render Culling",
            "Skips off-screen render work.", s.RenderCulling, v => s.RenderCulling = v);
        Bool(category, "InterleaveNativeImages", "Interleave Native Images",
            "Batches images beside native images, masks and text. Applies when a level is opened.", s.InterleaveNativeImages, v => s.InterleaveNativeImages = v);
        Bool(category, "MergeSoftImages", "Merge Soft Images",
            "Draws overlapping soft images at lower resolution. Slightly lossy.", s.MergeSoftImages, v => s.MergeSoftImages = v);

        var resolution = category.CreateEntry("FilterResolutionScale", s.FilterResolutionScale, "Filter Resolution Scale",
            "1 = native. 0.75 and 0.5 reduce quality on camera Glow/Tilt intermediates.", false, false,
            new ValueRange<float>(0.5f, 1f));
        s.FilterResolutionScale = FilterGpuPassModule.NormalizeScale(resolution.Value);
        resolution.OnEntryValueChanged.Subscribe((_, next) =>
        {
            s.FilterResolutionScale = FilterGpuPassModule.NormalizeScale(next);
            Main.SettingsChanged();
        });

        Bool(category, "AudioAndHitsoundOpt", "Audio and Hitsound Optimization",
            "Optimizes audio and hitsound playback.", s.AudioAndHitsoundOpt, v => s.AudioAndHitsoundOpt = v);
        Bool(category, "UseHitsoundPremixer", "Hitsound Premixer",
            "Pre-mixes scheduled hitsounds.", s.UseHitsoundPremixer, v => s.UseHitsoundPremixer = v);
        Bool(category, "PlayEveryHitsound", "Play Every Hitsound",
            "Plays every scheduled hit without polyphony drops.", s.PlayEveryHitsound, v => s.PlayEveryHitsound = v);
        Bool(category, "PreloadBuiltInSounds", "Preload Built-in Sounds",
            "Loads built-in sounds ahead of time.", s.PreloadBuiltInSounds, v => s.PreloadBuiltInSounds = v);
        Bool(category, "GcAndResourceSweepOpt", "GC and Resource Sweep Optimization",
            "Reduces GC and resource sweep overhead.", s.GcAndResourceSweepOpt, v => s.GcAndResourceSweepOpt = v);
        Bool(category, "EnableGcLoadingSlice", "GC Loading Slice",
            "Spreads loading GC work across frames.", s.EnableGcLoadingSlice, v => s.EnableGcLoadingSlice = v);
        Bool(category, "ExperimentalDeferGcInPlay", "Defer GC in Gameplay (Experimental)",
            "May increase memory use.", s.ExperimentalDeferGcInPlay, v => s.ExperimentalDeferGcInPlay = v);

        Bool(category, "EnableTelemetry", "Performance Stats",
            "Collects frame timing and GC stats.", s.EnableTelemetry, v => s.EnableTelemetry = v);
        Bool(category, "RecordHitchTiles", "Record Hitch Tiles",
            "Records tiles where frame hitches happen.", s.RecordHitchTiles, v => s.RecordHitchTiles = v);
        Bool(category, "EnableTelemetryOverlay", "On-Screen Overlay",
            "Shows Potato's performance telemetry overlay.", s.EnableTelemetryOverlay, v => s.EnableTelemetryOverlay = v);
    }

    private static void Bool(MelonPreferences_Category category, string id, string name, string description, bool current, Action<bool> apply)
    {
        var entry = category.CreateEntry(id, current, name, description);
        apply(entry.Value);
        entry.OnEntryValueChanged.Subscribe((_, next) =>
        {
            apply(next);
            Main.SettingsChanged();
        });
    }
}
#endif
