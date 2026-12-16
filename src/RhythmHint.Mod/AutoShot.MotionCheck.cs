using System;
using System.Collections;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

internal static partial class AutoShot
{
    private static IEnumerator TestMotionCheck(JObject step)
    {
        var slow = (bool?)step["slow"] == true;
        var intro = (bool?)step["intro"] == true;
        var settings = Main.Settings;
        var target = Application.targetFrameRate;
        var sync = QualitySettings.vSyncCount;
        try
        {
            if (slow)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 30;
            }

            yield return WaitFor(() => settings.MotionConfigured || Intro.Active, 90);
            if (_waitProblem != null || Intro.Active || Main.Overlay == null)
                throw new InvalidOperationException("No startup motion choice before intro.");
            var overlay = Main.Overlay;
            StartupMotion? Assessment() => GetField(overlay, typeof(Overlay), "_startupMotion") as StartupMotion;
            yield return Wait(0.45f);
            if (Assessment()?.Showing != true || GameInputBlock.EditorOpen || Intro.Blocking)
                throw new InvalidOperationException("Missing or blocked startup notice.");
            Checks["motionReduced"] = settings.ReduceMotion;
            Checks["motionFrameMs"] = Time.unscaledDeltaTime * 1000;
            yield return Shot(slow ? "motion-low" : "motion-normal");
            if (settings.ReduceMotion != slow)
                throw new InvalidOperationException("Unexpected motion choice.");
            yield return WaitFor(() => Assessment() == null, 8);
            if (_waitProblem != null || settings.NeedsMotionCheck) throw new InvalidOperationException("Motion check did not finish.");
            Checks["motionReleased"] = true;
        }
        finally
        {
            if (slow)
            {
                Application.targetFrameRate = target;
                QualitySettings.vSyncCount = sync;
            }
        }

        if (!intro) yield break;
        yield return WaitFor(() => Intro.Active, 15);
        if (_waitProblem != null) throw new InvalidOperationException("Intro did not follow motion selection.");
        yield return WaitFor(() => !Intro.Active && Window(Main.Overlay!).Visible, 40);
        if (_waitProblem != null) throw new InvalidOperationException("Setup wizard did not open.");
        yield return Wait(0.8f);
        yield return Shot("after-assessment");
        Checks["motionOnboarding"] = true;
    }
}
