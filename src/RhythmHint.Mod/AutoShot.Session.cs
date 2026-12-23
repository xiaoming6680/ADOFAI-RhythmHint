#if RHYTHMHINT_DEV
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 自动截图的整段观看验收（replaySession）：从回放库挑一次游玩，从头连着播，核对是不是按先后自动进下一次、倍速有没有一直用下去，
/// 中途停住看总结、接着播、跳到最后一次，播完退出，核对死亡次数和已用检查点还原了。
/// </summary>
internal static partial class AutoShot
{
    private static IEnumerator WatchSession(JObject step)
    {
        if (!_savesBlocked) throw new InvalidOperationException("Save protection required.");
        var watch = Math.Max(3, (int)Num(step, "watch", 3));
        var timeout = Num(step, "timeout", 240);
        var session = ReplaySessions.Group(ReplayLibrary.List(ReplayRecorder.ReplayFolder, int.MaxValue))
            .Where(s => s.Attempts.Count > watch + 1 && File.Exists(s.Attempts[0].LevelPath))
            .OrderBy(s => s.Attempts.Take(watch).Sum(a => a.PlaySeconds) + s.Attempts[s.Attempts.Count - 1].PlaySeconds)
            .FirstOrDefault();
        if (session == null)
        {
            Logger.Log("回放库里没有尝试次数够多的一次游玩，跳过 replaySession");
            yield break;
        }

        KeepFocus();
        _gameRunning = true; // 平时每帧把键盘标成被占着（EndOfFrames），整段观看会以为设置窗口开着、不往下走
        yield return LeaveEditorAndIntro();
        Main.Overlay?.CloseSettingsWindow();
        Unfreeze();
        yield return Wait(0.3f);
        var before = Counts();
        var toggle = (bool?)step["toggle"] == true;
        Main.Settings.ReplayAutoNext = true;
        if (toggle) ReplayController.StartAttempt(session.Attempts[1], session);
        else ReplayController.StartSession(session, fromWindow: false);
        yield return WaitFor(ReplayPlaying, 60);
        if (_waitProblem != null) throw new InvalidOperationException("Session did not start: " + _waitProblem);
        yield return Shot("session-first");
        if ((bool?)step["perf"] == true) yield return MeasureFrames(new JObject { ["name"] = "session-play", ["seconds"] = 8 });
        ReplayPlayer.SetSpeed(2);

        // 前几次一下都不点，看它自己往下走
        var seen = new JArray(ReplayPlayer.Queue!.Index);
        var handed = false;
        if (toggle && ReplayPlayer.Queue!.Index != 1) throw new InvalidOperationException("Wrong selected attempt.");
        for (var i = toggle ? 2 : 1; i < watch; i++)
        {
            var target = i;
            yield return WaitFor(() => ReplayPlayer.HandingOff || ReplayPlayer.Queue?.Index == target, timeout);
            if (!handed)
            {
                handed = true;
                yield return Wait(0.45f);
                yield return Shot("session-handoff");
            }

            yield return WaitFor(() => ReplayPlayer.Queue?.Index == target, 30);
            if (_waitProblem != null) throw new InvalidOperationException($"Attempt {target + 1} did not start by itself: {_waitProblem}");
            seen.Add(ReplayPlayer.Queue!.Index);
            yield return WaitFor(() => ReplayPlayer.Arrived, 15);
            yield return Wait(0.3f);
            if (i == 1) yield return Shot("session-entering");
            yield return WaitFor(() => !ReplayPlayer.Busy, 30);
            Checks["session" + i + "Floor"] = new JArray(session.Attempts[i].StartFloor, ReplayApi.CurrentFloor());
            Checks["session" + i + "Speed"] = ReplayPlayer.Speed;
        }

        Checks["sessionOrder"] = seen;
        Checks["sessionMusic"] = ReplayApi.Music().Playing;

        // 停在这一次的结尾看总结，再接着往下
        if (toggle)
        {
            ReplayHud.ToggleAutoNext(ReplayPlayer.Queue!);
            yield return WaitFor(() => ReplayPlayer.SummaryReady, timeout);
        }
        else
        {
            yield return WaitFor(() => ReplayPlayer.HandingOff, timeout);
            ReplayPlayer.PlayOrPause();
        }
        yield return WaitFor(() => ReplayPlayer.SummaryReady, 10);
        yield return Wait(1.2f);
        if (toggle && (ReplayPlayer.Queue?.Index != watch - 1 || !ReplayPlayer.SummaryReady || Main.Settings.ReplayAutoNext))
            throw new InvalidOperationException("Auto-advance disabled but the summary was not held.");
        Checks["sessionHeld"] = (toggle || ReplayPlayer.Queue?.Held == true) && ReplayPlayer.Queue!.Index == watch - 1;
        yield return Shot("session-held");
        if (toggle) ReplayHud.ToggleAutoNext(ReplayPlayer.Queue!);
        else ReplayPlayer.PlayOrPause();
        yield return WaitFor(() => ReplayPlayer.Queue?.Index == watch && !ReplayPlayer.Busy, 30);
        Checks["sessionResumed"] = _waitProblem == null;
        if (toggle && (_waitProblem != null || !Main.Settings.ReplayAutoNext)) throw new InvalidOperationException("Auto-advance did not resume.");

        // 按太快死的那一次（有的话）：按录制时的速度播，真的要死在那里（倍速不同时游戏的过载条不准，不在这里看）
        var early = session.Attempts.ToList().FindIndex(a => a.Result == "died-overload");
        if (early >= 0)
        {
            ReplayPlayer.SetSpeed((float)session.Attempts[early].Speed);
            yield return WaitFor(() => !ReplayPlayer.Busy, 30);
            ReplayPlayer.Queue!.Choose(early);
            yield return WaitFor(() => ReplayPlayer.Queue?.Index == early && !ReplayPlayer.Busy, 40);
            yield return WaitFor(() => ReplayPlayer.Ended, timeout);
            Checks["sessionTooEarly"] = new JObject
            {
                ["state"] = ReplayPlayer.EndState, ["floor"] = ReplayPlayer.EndFloor, ["recorded"] = session.Attempts[early].EndFloor, ["interrupted"] = ReplayPlayer.Interrupted,
            };
            yield return Wait(0.5f);
            yield return Shot("session-too-early");
        }

        // 跳到最后一次，播完弹总结
        ReplayPlayer.Queue!.Choose(session.Attempts.Count - 1);
        yield return WaitFor(() => ReplayPlayer.Queue?.Index == session.Attempts.Count - 1 && !ReplayPlayer.Busy, 40);
        Checks["sessionJumped"] = _waitProblem == null;
        ReplayPlayer.TogglePause();
        yield return Wait(0.6f);
        yield return Shot("session-bar");
        if ((bool?)step["perf"] == true) yield return MeasureFrames(new JObject { ["name"] = "session-paused", ["seconds"] = 4 });
        ReplayPlayer.TogglePause();
        yield return WaitFor(() => ReplayPlayer.SummaryReady, timeout);
        yield return Wait(1.2f);
        Checks["sessionEnd"] = new JObject { ["state"] = ReplayPlayer.EndState, ["interrupted"] = ReplayPlayer.Interrupted, ["result"] = session.Attempts[session.Attempts.Count - 1].Result };
        yield return Shot("session-summary");
        ReplayPlayer.Exit();
        yield return WaitFor(() => !ReplayPlayer.Active, 10);
        Checks["sessionCountsRestored"] = Counts() == before;
        _gameRunning = false;
        yield return Wait(Num(step, "settle", 2));
    }

    /// <summary>
    /// 录制验收：真的打一关，按一下就不管、死掉；按任意键重来，按一下后暂停、重新开始（重新载入场景）；再按一下后暂停、退到选关。
    /// 核对三局都存下来了、标成同一次游玩的第 1、2、3 次，中途退出的两局砖块数、歌曲长度和结束时间是这一关的。只在独立目录里录制。
    /// </summary>
    private static IEnumerator RecordSession(JObject step)
    {
        if (!_savesBlocked || !_startPatched || ReplaySandbox == null) throw new InvalidOperationException("Save/input protection required.");
        var path = ExpandPath(Text(step, "path", ""));
        var level = path.Length > 0
            ? new ReplaySummary { LevelPath = Path.GetFullPath(path) }
            : ReplayLibrary.List(ReplayLibrary.DefaultFolder, int.MaxValue).Where(r => r.FloorCount > 0 && File.Exists(r.LevelPath)).OrderBy(r => r.FloorCount).FirstOrDefault();
        if (level == null)
        {
            Logger.Log("回放库里没有关卡文件还在的回放，跳过 recordSession");
            yield break;
        }

        Main.Settings.AutoSaveReplays = true; // 只改内存
        Main.Settings.ReplaysPerLevel = 0;
        var manual = (bool?)step["manualLast"] == true;
        KeepFocus();
        var from = DateTime.Now.AddSeconds(-1);
        yield return PlayLevel(new JObject { ["path"] = level.LevelPath, ["autoplay"] = false, ["stop"] = false, ["beforeStart"] = Num(step, "beforeStart", 0) });
        yield return PressOnce();
        yield return WaitFor(() => StateName() == "Fail2", 30);
        if (_waitProblem != null) throw new InvalidOperationException("Expected a death: " + StateName());
        yield return Wait(1.2f);
        yield return Shot("record-death"); // 左下角的「观看这一局」

        _pressStart = true; // 死亡画面按任意键重来，再按一下开始
        yield return WaitFor(() => StateName() is not ("Fail" or "Fail2"), 15);
        yield return PressOnce();
        ReplayApi.TogglePause();
        yield return Wait(0.5f);
        RestartFromMenu();
        yield return WaitFor(() => ReplayRecorder.Last?.Attempt == 2, 30);
        if (manual) Main.Settings.AutoSaveReplays = false;
        _pressStart = true;
        yield return PressOnce();
        ReplayApi.TogglePause();
        yield return Wait(0.5f);
        QuitFromMenu();
        yield return WaitFor(() => ReplayRecorder.Sessions.Ended, 30);
        Checks["recordLeft"] = _waitProblem == null;
        _gameRunning = false;
        yield return Wait(2); // 后台写完

        var folder = ReplayRecorder.ReplayFolder;
        ReplayLibrary.Invalidate(folder);
        if (manual)
        {
            var saved = ReplayLibrary.List(folder, int.MaxValue);
            if (saved.Count != 2 || ReplayRecorder.Last?.Attempt != 3)
                throw new InvalidOperationException("Expected two auto saves and one in-memory attempt.");
            Main.Settings.AutoSaveReplays = true;
            Checks["recordManualVisible"] = Call(null, typeof(SettingsWindow), "UnsavedLast", saved) != null;
            if ((bool?)Checks["recordManualVisible"] != true || !ReplayRecorder.SaveLast())
                throw new InvalidOperationException("Toggling auto-save lost the in-memory attempt.");
        }
        var runs = ReplayLibrary.List(folder, int.MaxValue);
        if (runs.Count != 3 || runs[0].Attempt != 3 || runs[2].Attempt != 1 ||
            !ReplayRecorder.SetKeep(runs[2].Path, true) || !ReplayLibrary.Load(runs[2].Path).Keep)
            throw new InvalidOperationException("Newly saved replay order or keep flag failed.");
        if (path.Length > 0) level = runs[0];
        var session = ReplaySessions.Group(runs).LastOrDefault();
        Checks["recordSessionSize"] = session?.Attempts.Count(a => a.RecordedAt >= from);
        Checks["recordRuns"] = new JArray((session?.Attempts ?? Array.Empty<ReplaySummary>()).Select(a => new JObject
        {
            ["attempt"] = a.Attempt, ["result"] = a.Result, ["floors"] = a.StartFloor + "-" + a.EndFloor, ["endT"] = Math.Round(a.EndT, 3), ["firstKey"] = a.FirstKeyT is double t ? Math.Round(t, 3) : null,
            ["sameChart"] = ReplaySessions.SameChart(a.FloorCount, a.SongLength, level.FloorCount, level.SongLength),
            ["difficulty"] = a.Difficulty, ["estimate"] = a.EstimatedTier, ["tufId"] = a.TufLevelId,
        }));
    }

    /// <summary>
    /// 关卡里按 F9 编辑、再返回曲库，选中的应是刚编辑的这一关。先在曲库里选别的一关、停在搜索不到它的条件上，
    /// 再进关卡打开编辑器（同 F9），返回曲库（同编辑页左上角的返回）。
    /// </summary>
    private static IEnumerator EditorReturn(JObject step)
    {
        var path = ReplayLibrary.List(ReplayLibrary.DefaultFolder, int.MaxValue).Select(r => r.LevelPath).FirstOrDefault(File.Exists);
        if (path == null)
        {
            Logger.Log("回放库里没有关卡文件还在的回放，跳过 editorReturn");
            yield break;
        }

        yield return EditorLibrary(30, 1.5f);
        var editor = Editor();
        SetField(editor, typeof(EditorLayer), "_libQuery", "zzzz");
        yield return Wait(0.5f);
        yield return CloseEditor(0.7f);
        yield return PlayLevel(new JObject { ["path"] = path, ["autoplay"] = true, ["shots"] = new JArray(new JObject { ["at"] = 1.5, ["name"] = "return-level" }) });
        Editor().Open();
        yield return WaitFor(() => Page(Editor()) == "Edit", 30);
        yield return Wait(1.5f);
        Call(Editor(), typeof(EditorLayer), "ShowLibrary", true);
        yield return Wait(2);
        var entries = (IList)GetField(Editor(), typeof(EditorLayer), "_entries")!;
        var selected = (int)GetField(Editor(), typeof(EditorLayer), "_libSelected")!;
        var chosen = selected >= 0 && selected < entries.Count ? entries[selected] : null;
        var got = chosen?.GetType().GetProperty("Path")?.GetValue(chosen) as string;
        Checks["returnSelectsEditedLevel"] = string.Equals(got, path, StringComparison.OrdinalIgnoreCase);
        yield return Shot("return-library");
        yield return CloseEditor(0.7f);
    }

    /// <summary>回放库详情：同一次游玩里换一次尝试时卡片留在原位，换到别的游玩才滑入。</summary>
    private static IEnumerator ReplayDetail()
    {
        var sessions = ReplaySessions.Group(ReplayLibrary.List(ReplayLibrary.DefaultFolder, int.MaxValue));
        var session = sessions.Where(s => s.Attempts.Count > 3).OrderByDescending(s => s.Attempts.Count).FirstOrDefault();
        var other = sessions.LastOrDefault(s => session != null && s != session && s.Attempts[0].LevelPath == session.Attempts[0].LevelPath);
        if (session == null || other == null || Main.Overlay is not { } overlay)
        {
            Logger.Log("回放库里没有合适的两次游玩，跳过 replayDetail");
            yield break;
        }

        yield return OpenSettings("replay", 1, 1.5f);
        var window = Window(overlay);
        SetField(window, typeof(SettingsWindow), "_replayLevel", session.Attempts[0].LevelPath);
        SetField(window, typeof(SettingsWindow), "_replayRun", session.Attempts[0].Path);
        yield return Wait(1.2f);
        yield return Shot("detail-before");

        var lowest = 1f;
        foreach (var attempt in new[] { session.Attempts[session.Attempts.Count / 2], session.Attempts[session.Attempts.Count - 1] })
        {
            Call(window, typeof(SettingsWindow), "SelectAttempt", attempt);
            for (var i = 0; i < 12; i++)
            {
                yield return new WaitForEndOfFrame();
                lowest = Mathf.Min(lowest, Entered());
                if (i == 5) Capture("detail-between", null);
            }

            yield return Wait(0.8f);
        }

        Checks["detailStays"] = lowest > 0.999f;
        yield return Shot("detail-after");
        SetField(window, typeof(SettingsWindow), "_replayRun", other.Attempts[0].Path);
        lowest = 1;
        for (var i = 0; i < 6; i++)
        {
            yield return new WaitForEndOfFrame();
            lowest = Mathf.Min(lowest, Entered());
        }

        Checks["detailEnters"] = lowest < 0.9f;
        yield return CloseSettings(0.6f);

        // 同一帧里只前进一次，这里只是读详情现在滑入了多少
        static float Entered() => Motion.Animate("replay:detail:in", 1, Motion.Page);
    }

    /// <summary>等到可以操作，替玩家按一下（松开也给），等到录制器记下这一下的判定。</summary>
    private static IEnumerator PressOnce()
    {
        yield return WaitFor(() => StateName() == "PlayerControl" && ReplayRecorder.Current != null, 40);
        _pressStart = false;
        if (_waitProblem != null) throw new InvalidOperationException("Level did not start: " + StateName());
        _pressKey = 1;
        yield return WaitFor(() => ReplayRecorder.Current == null || ReplayRecorder.Current.Hits.Count > 0, 5);
        if (_waitProblem != null) throw new InvalidOperationException("Key press was not recorded.");
    }

    /// <summary>1 按下，2 松开，0 不按。在游戏取按键之前放进队列（排在扔掉真实按键之后）。</summary>
    private static int _pressKey;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RestartFromMenu() => scrController.instance.Restart();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void QuitFromMenu() => scrController.instance.QuitToMainMenu();

    /// <summary>回放当作游戏窗口有焦点：窗口在屏幕外也能连续播（平时失焦就暂停）。只在这个测试进程里，进程结束就没了。</summary>
    internal static bool ActFocused => _focusPatched && !Application.isFocused;

    private static bool _inUpdateInput;

    /// <summary>
    /// 装上替玩家按键用的补丁。前台全屏验收时窗口本来就有焦点，别的不用管；后台验收时让回放当作有焦点，并且不让游戏在 UpdateInput 里因为失焦清空按键
    /// （scrController.UpdateInput 每帧 AsyncInputManager.ClearKeys，注入的按键会被清掉）。别处调用 ClearKeys（回放重开后清按着的键）照常。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void KeepFocus()
    {
        if (_focusPatched) return;
        _focusPatched = true;
        var input = AccessTools.Method(typeof(scrController), "UpdateInput", Type.EmptyTypes) ?? throw new MissingMethodException("scrController.UpdateInput");
        var clear = AccessTools.Method(typeof(AsyncInputManager), "ClearKeys", Type.EmptyTypes) ?? throw new MissingMethodException("AsyncInputManager.ClearKeys");
        var enter = Hook(nameof(EnterUpdateInput));
        enter.priority = Priority.VeryHigh; // 模拟的按键要赶在 GameInputBlock 过滤队列之前放进去，和真按键一样经过它；在 DropRealKeys 之后
        Patcher().Patch(input, prefix: enter, postfix: Hook(nameof(LeaveUpdateInput)));
        Patcher().Patch(clear, prefix: Hook(nameof(KeepKeys)));
        Checks["sessionActFocused"] = ActFocused;
    }

    private static bool _focusPatched;

    private static void EnterUpdateInput()
    {
        _inUpdateInput = true;
        if (_escapeEvent != 0)
        {
            ReplayApi.EnqueueKey(ReplayApi.FrameTick(), _escapeEvent > 0, 1, "Escape");
            _escapeEvent = 0;
        }

        if (_pressKey > 0)
        {
            ReplayApi.EnqueueKey(ReplayApi.FrameTick(), _pressKey == 1, 33, "F");
            _pressKey = _pressKey == 1 ? 2 : 0;
        }
    }

    private static void LeaveUpdateInput() => _inUpdateInput = false;

    private static bool KeepKeys() => !(ActFocused && _inUpdateInput);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Deaths, int Checkpoints) Counts() => (scrController.deaths, scrController.checkpointsUsed);
}
#endif
