using System;
using System.Collections;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

internal static partial class AutoShot
{
    private static bool? _testHideCursor;

    private static void ReadTestCursorPreference(ref bool __result)
    {
        if (_testHideCursor is { } hide) __result = hide;
    }

    // 只在隔离的自动截图进程里替换读取结果，不写游戏偏好。系统光标不在 ReadPixels 中，逐帧核对实际状态。
    private static IEnumerator CheckCursor(JObject step)
    {
        if (!_savesBlocked || !_startPatched) throw new InvalidOperationException("Save/input protection required.");
        var original = Persistence.GetHideCursorWhilePlaying();
        var target = AccessTools.Method(typeof(Persistence), nameof(Persistence.GetHideCursorWhilePlaying), Type.EmptyTypes);
        Patcher().Patch(target, postfix: Hook(nameof(ReadTestCursorPreference)));
        try
        {
            _testHideCursor = true;
            if (!Persistence.GetHideCursorWhilePlaying()) throw new InvalidOperationException("Cursor preference hook failed.");
            yield return EditorLibrary(30, 0.7f);
            yield return ExpectCursor("library", true);
            var path = ExpandPath(Text(step, "path", ""));
            yield return EditorOpenLevel(path, 60, 1);
            yield return ExpectCursor("level", true);
            yield return ExpectCursor("levelRehide", true, hideFirst: true);
            if ((bool?)step["trial"] == true)
            {
                yield return EditorSelectNote((int)Num(step, "note", 1), 0.5f);
                yield return TrialResult(30);
                yield return ExpectCursor("trialResult", true, hideFirst: true);
                Editor().Open();
                yield return ExpectCursor("trialReturn", true, hideFirst: true);
                yield return CloseEditor(0.7f);
                if ((bool?)step["replay"] == true)
                {
                    yield return OpenReplay(new JObject());
                    if (!ReplayPlaying()) throw new InvalidOperationException("Replay required for cursor check.");
                    yield return ExpectCursor("replay", true, hideFirst: true);
                }
                yield break;
            }

            yield return CloseEditor(0.7f);
            yield return ExpectCursor("levelClosed", false);

            yield return PlayLevel(new JObject { ["path"] = path, ["autoplay"] = true, ["stop"] = false });
            yield return WaitFor(() => StateName() == "PlayerControl" && ReplayApi.CurrentFloor() >= 3, 35);
            if (_waitProblem != null) throw new InvalidOperationException("Level did not start.");
            yield return ExpectCursor("playing", false);
            var overlay = Main.Overlay ?? throw new InvalidOperationException("Overlay unavailable.");
            overlay.OpenSettings();
            yield return ExpectCursor("settings", true);
            yield return ExpectCursor("settingsRehide", true, hideFirst: true);
            overlay.CloseSettingsWindow();
            yield return ExpectCursor("backToGame", false);
            _testHideCursor = false;
            Cursor.visible = true;
            overlay.OpenSettings();
            yield return ExpectCursor("settingsNoHide", true);
            overlay.CloseSettingsWindow();
            yield return ExpectCursor("playingNoHide", true);

            _testHideCursor = true;
            Cursor.visible = false;
            overlay.OpenSettings();
            yield return ExpectCursor("settingsBeforeEditor", true);
            var editor = Editor();
            editor.Open();
            yield return WaitFor(() => EditorLayer.Covering && !LoadingScreen.Active && Page(editor) == "Edit", 15);
            if (_waitProblem != null || !ReplayApi.Paused()) throw new InvalidOperationException("Expected paused editor.");
            yield return ExpectCursor("pauseEdit", true, hideFirst: true);
            editor.Close();
            yield return Wait(0.8f);
            yield return ExpectCursor("pauseMenu", true);
            StopLevel();
        }
        finally
        {
            _testHideCursor = null;
            Checks["cursorPreferencePreserved"] = original == Persistence.GetHideCursorWhilePlaying();
        }
    }

    private static IEnumerator ExpectCursor(string name, bool visible, bool hideFirst = false)
    {
        if (hideFirst) Cursor.visible = false;
        yield return Wait(0.15f);
        var wrong = 0;
        for (var i = 0; i < 12; i++)
        {
            yield return new WaitForEndOfFrame();
            if (Cursor.visible != visible) wrong++;
        }
        Checks["cursor_" + name] = Cursor.visible;
        Checks["cursorMismatch_" + name] = wrong;
        if (wrong != 0)
            throw new InvalidOperationException($"Cursor {name}: {wrong}/12 frames wrong. State {StateName()}, lock {Cursor.lockState}.");
    }
}
