using System;
using System.Collections;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

internal static partial class AutoShot
{
    // 只在尚未载入关卡的测试进程里同步检查队列，退出前把模拟事件取空。
    private static void CheckPanelKeys()
    {
        if (_gameRunning || ReplayPlayer.Active || InGame()) throw new InvalidOperationException("Use at level select.");
        const int scan = 32;
        var d = new AsyncKeyCode(scan, SkyHook.KeyLabel.D);
        var mask = AsyncInputManager.keyMask;
        var added = mask.Add(d);
        try
        {
            ReplayApi.DrainKeyQueue();
            ReplayApi.EnqueueKey(DateTime.UtcNow.Ticks, false, scan, "D");
            ReplayApi.EnqueueKey(DateTime.UtcNow.Ticks, true, 33, "F");
            ReplayApi.EnqueueKey(DateTime.UtcNow.Ticks, false, 33, "F");
            Call(null, typeof(GameInputBlock), "FilterKeyQueue", true);
            if (!AsyncInputManager.keyQueue.TryDequeue(out var e) || e.Label != d.label ||
                e.Type != SkyHook.EventType.KeyReleased || !AsyncInputManager.keyQueue.IsEmpty)
                throw new InvalidOperationException("Menu key leaked or held key release lost.");
            Checks["releaseHeldKey"] = true;
            ReplayApi.EnqueueKey(DateTime.UtcNow.Ticks, true, 66, GameInputBlock.SettingsKey.ToString());
            ReplayApi.EnqueueKey(DateTime.UtcNow.Ticks, true, scan, "D");
            Call(null, typeof(GameInputBlock), "FilterKeyQueue", false);
            if (!AsyncInputManager.keyQueue.TryDequeue(out e) || e.Label != d.label || !AsyncInputManager.keyQueue.IsEmpty)
                throw new InvalidOperationException("Gameplay key lost alongside shortcut.");
            Checks["simultaneousKey"] = true;
        }
        finally
        {
            if (added) mask.Remove(d);
            ReplayApi.DrainKeyQueue();
        }
    }

    // 先让自动播放进到有按键的段落，在 F8 窗口打开时关闭自动播放。真实按键无论面板开关都不送给游戏。
    private static IEnumerator TestPanelJudgment(JObject step)
    {
        if (!GameInputBlock.Ready || !_savesBlocked || !_startPatched)
            throw new InvalidOperationException("Input or save protection unavailable.");
        var control = (bool?)step["control"] ?? false;
        var id = control ? "closed" : "open";
        if (control) CheckPanelKeys();
        var overlay = Main.Overlay ?? throw new InvalidOperationException("Missing overlay.");
        var window = Window(overlay);
        var official = (string?)step["official"];
        if (official != null)
        {
            Checks["officialPatches"] = ReplayPatches.OfficialReady;
            var known = ReplayApi.IsInternalLevel(official);
            Checks["internalLevel"] = known;
            if ((bool?)step["editor"] != true || !ReplayPatches.OfficialReady || !known)
                throw new InvalidOperationException("Expected a protected in-game editor test.");
        }
        yield return PlayLevel(new JObject { ["path"] = step["path"], ["stop"] = false, ["autoplay"] = true }, official);
        var countdown = (bool?)step["countdown"] == true;
        if (countdown && StateName() != "Countdown") throw new InvalidOperationException("Expected countdown.");
        if (!countdown) yield return WaitFor(() => StateName() == "PlayerControl" && ReplayApi.CurrentFloor() >= 6, 40);
        if (_waitProblem != null) throw new InvalidOperationException("Waiting for PlayerControl: " + StateName());
        if ((bool?)step["editor"] == true)
        {
            if (official != null && overlay.Current.Snapshot?.RatingChart is { } chart)
                Checks["builtinChart"] = new JArray(chart.BuiltIn, chart.Tiles, chart.Midspins, chart.Bpm);
            var editor = Editor();
            if ((bool?)step["prePaused"] == true)
            {
                ReplayApi.TogglePause();
                yield return Wait(0.65f);
                if (!ReplayApi.Paused()) throw new InvalidOperationException("Failed to pause before F9.");
            }
            SetAutoPlay(false);
            overlay.OpenEditor(alternate: Main.Settings.PreferWebEditor);
            var key = countdown ? "countdown" : "editor";
            Checks[key + "PausedAtOpen"] = ReplayApi.Paused();
            if (countdown) yield return WaitFor(() => ReplayApi.Paused(), 18);
            yield return WaitFor(() => !LoadingScreen.Active && Page(editor) == "Edit", 14);
            if (_waitProblem != null) throw new InvalidOperationException("Failed to open editor.");
            yield return Wait(1.4f);
            var before = SongTime();
            if (step["editorCover"] is { } image) yield return CheckEditorCover(editor, (string)image!);
            if ((bool?)step["playback"] == true)
            {
                var original = scrConductor.instance.song;
                var sample = original.timeSamples;
                Checks[key + "OriginalAudio"] = new JArray(original.clip.loadType.ToString(), original.clip.length, sample);
                yield return CheckPausedPlayback();
                if (official == null || original.clip.length > 82) yield return TestEditorLoop();
                Checks[key + "OriginalDelta"] = original.timeSamples - sample;
                if (sample != original.timeSamples) throw new InvalidOperationException("Preview changed the original audio position.");
            }
            if ((bool?)step["listen"] == true)
            {
                Call(editor, typeof(EditorLayer), "ShowLibrary", true);
                yield return Wait(1.2f);
                yield return TestListen(ExpandPath(Text(step, "path", "")));
            }
            yield return Wait(0.7f);
            var delta = Math.Abs(SongTime() - before);
            Checks[key + "SongDelta"] = delta;
            Checks[key + "Paused"] = ReplayApi.Paused();
            yield return Shot(key + "-in-game");
            editor.Close();
            yield return Wait(0.9f);
            Checks[key + "PauseRetained"] = ReplayApi.Paused();
            if (delta > 0.05 || !ReplayApi.Paused() || GameInputBlock.EditorOpen || StateName() is "Fail" or "Fail2")
                throw new InvalidOperationException("Editor did not pause and release input properly.");
            StopLevel();
            yield break;
        }

        Checks[id + "Async"] = ReplayApi.AsyncInputActive();
        if (!control) overlay.OpenSettings();
        yield return Wait(0.2f);
        if (window.Visible == control || GameInputBlock.Capturing == control || StateName() != "PlayerControl")
            throw new InvalidOperationException("Wrong initial panel or level state.");
        var floor = ReplayApi.CurrentFloor();
        var started = Time.realtimeSinceStartup;
        var song = SongTime();
        SetAutoPlay(false);
        while (Time.realtimeSinceStartup - started < 3 && StateName() is not ("Fail" or "Fail2"))
            yield return null;
        var died = StateName() is "Fail" or "Fail2";
        Checks[id + "PanelVisible"] = window.Visible;
        Checks[id + "Capturing"] = GameInputBlock.Capturing;
        Checks[id + "State"] = StateName();
        Checks[id + "Elapsed"] = Time.realtimeSinceStartup - started;
        Checks[id + "SongDelta"] = SongTime() - song;
        Checks[id + "Floor"] = floor;
        Checks[id + "LastFloor"] = ReplayApi.CurrentFloor();
        yield return Wait(0.45f);
        yield return Shot(id + "-miss");
        var stable = window.Visible != control && GameInputBlock.Capturing != control;
        overlay.CloseSettingsWindow();
        yield return Wait(0.55f);
        Checks[id + "AfterClose"] = StateName();
        Checks[id + "Released"] = !GameInputBlock.Capturing;
        StopLevel();
        if (!stable || !died || GameInputBlock.Capturing)
            throw new InvalidOperationException("Missing judgment or leaked panel input capture: " + id);
    }
}
