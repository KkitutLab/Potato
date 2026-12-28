using System;
using System.Collections.Generic;
using UnityEngine;

namespace Potato;

// The song clock follows the audio card in steps, so it jumps by a few milliseconds some twenty times a second, and the
// planets jump with it. This draws them at an even clock. EngineLoop puts everything back right after the frame is
// rendered, so judgement, hitboxes and other scripts only ever see the stock values. Decorations tied to a planet and its
// tail are placed earlier in the frame and keep the stock position.
internal static class SmoothPlanets
{
    // Seconds in which the even clock closes most of its distance to the song clock.
    private const double Settle = .5;
    // Anything further apart is a seek or a stall, not the steps of the audio card.
    private const double Limit = .02;

    private struct Saved
    {
        internal scrPlanet Planet;
        internal Vector3 Position;
        internal double Angle;
        internal float Radius;
    }

    private static readonly List<Saved> saved = new();
    private static double offset, lastSong, lastTime;
    private static int lastFrame;
    private static bool allowed;

    internal static void Prepare()
    {
        lastFrame = -1;
        allowed = RenderGuard.Exclusive(GameplayIL.Method<scrPlanet>(nameof(scrPlanet.Update_RefreshAngles)));
    }

    // How far the even clock is from the song clock after a frame, given what each of them advanced.
    internal static double Next(double offset, double song, double time)
    {
        offset += time - song;
        offset -= offset * Math.Clamp(time / Settle, 0, 1);
        return Math.Abs(offset) <= Limit ? offset : 0;
    }

    internal static void Begin()
    {
        if (!allowed || !Main.Settings.SmoothPlanets || GCS.d_oldConductor || GCS.d_webglConductor || GCS.d_stationary) return;
        var c = ADOBase.conductor;
        // An error here would switch EngineLoop off for the rest of the session.
        if (!c || !c.song || !ADOBase.playerManager || ADOBase.playerManager.players is not { } players) return;
        double song = c.dspTime, time = Time.unscaledTimeAsDouble;
        int frame = Time.frameCount;
        offset = frame == lastFrame + 1 && Application.isFocused && !AudioListener.pause ? Next(offset, song - lastSong, time - lastTime) : 0;
        (lastSong, lastTime, lastFrame) = (song, time, frame);
        if (offset == 0 || !c.hasSongStarted) return;
        double stock = c.songposition_minusi;
        try
        {
            c.songposition_minusi = stock + offset * c.song.pitch;
            foreach (var player in players)
            {
                if (!player || player.planetarySystem is not { } system || !system || system.chosenPlanet is not { } chosen || !chosen) continue;
                var floor = chosen.currfloor;
                // A hold moves the centre as well, and Update alone does that.
                if (!floor || system.planetList == null || floor.holdLength > -1 || floor.freeroam || chosen.dead || !chosen.isChosen) continue;
                foreach (var planet in system.planetList)
                    if (planet)
                        saved.Add(new Saved { Planet = planet, Position = planet.transform.position, Angle = planet.angle, Radius = planet.cosmeticRadius });
                chosen.Update_RefreshAngles();
            }
        }
        finally { c.songposition_minusi = stock; }
    }

    internal static void End()
    {
        if (saved.Count == 0) return;
        foreach (var item in saved)
        {
            if (!item.Planet) continue;
            item.Planet.transform.position = item.Position;
            item.Planet.angle = item.Angle;
            item.Planet.cosmeticRadius = item.Radius;
        }
        saved.Clear();
    }
}
