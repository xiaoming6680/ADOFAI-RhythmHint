using System;
using System.Collections;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

internal static partial class AutoShot
{
    internal static float ListenMix;

    private static IEnumerator TestAppearance(JObject step)
    {
        var editor = Editor();
        var settings = Main.Settings;
        if (!_savesBlocked) throw new InvalidOperationException("Needs isolated game settings.");
        var phase = Text(step, "phase", "editor");
        var end = new WaitForEndOfFrame();
        if (phase == "listen")
        {
            var path = ExpandPath(Text(step, "path", ""));
            yield return WaitFor(() => editor.SampleLibrarySelection(path), 15);
            if (_waitProblem != null) throw new InvalidOperationException("Missing library entry.");
            yield return Wait(1.6f);
            yield return Shot("listen-on");
            foreach (var play in new[] { false, true })
            {
                Call(editor, typeof(EditorLayer), "TogglePreview");
                var frames = 0;
                var until = Time.realtimeSinceStartup + 1.8f;
                while (Time.realtimeSinceStartup < until)
                {
                    yield return end;
                    if (ListenMix > 0.05f && ListenMix < 0.95f) frames++;
                    if (ListenMix == (play ? 1 : 0)) break;
                }
                Checks[play ? "resumeFrames" : "pauseFrames"] = frames;
                if (frames == 0 || ListenMix != (play ? 1 : 0)) throw new InvalidOperationException("Missing play icon animation.");
                if (!play) yield return Shot("listen-off");
            }
            yield break;
        }

        if (phase == "editor")
        {
            SetField(editor, typeof(EditorLayer), "_pageIntroUntil", Motion.Now + 4f);
            yield return Wait(0.35f);
            yield return Shot("page-line");
        }
        else yield return Shot("panel-bars");

        settings.NoteShape = 0;
        settings.RoundNotes = true;
        var mixed = 0;
        for (var i = 0; i < 240; i++)
        {
            yield return end;
            var w = SkinMix.Sample(settings).Bars;
            if (w > 0.01f && w < 0.99f)
            {
                mixed++;
                if (w < 0.55f && mixed > 1) break;
            }
        }
        if (mixed == 0) throw new InvalidOperationException("Missing skin transition.");
        Checks[phase + "MixedFrames"] = mixed;
        Capture(phase + "-mix", null);
        settings.NoteShape = 1;
        yield return Wait(0.75f);
        yield return Shot(phase + "-arrow");
        foreach (var skin in SkinMix.Sample(settings))
            if (!skin.ArrowNotes || skin.Weight != 1) throw new InvalidOperationException("Arrow did not settle.");
        settings.NoteShape = 0;
        yield return Wait(0.75f);
        yield return Shot(phase + "-ball");
        settings.ReduceMotion = true;
        settings.RoundNotes = false;
        yield return null;
        yield return end;
        if (SkinMix.Sample(settings).Bars != 1) throw new InvalidOperationException("Reduced motion did not snap.");
        Checks[phase + "Reduced"] = true;
        settings.ReduceMotion = false;
        if (phase == "editor")
        {
            SetField(editor, typeof(EditorLayer), "_drawerTab", 2);
            SetField(editor, typeof(EditorLayer), "_drawer", true);
            yield return Wait(0.8f);
            yield return Shot("editor-tools");
            SetField(editor, typeof(EditorLayer), "_drawer", false);
            settings.EditorDirection = 2;
            settings.EditorPagePercent = 95;
            yield return Wait(1.2f);
            yield return Shot("page-up");
        }
    }
}
