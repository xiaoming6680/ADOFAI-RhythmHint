using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>仅开发版。按界面时间触发真实窗口的操作，每帧记录位置/速度，采样期间不编码 PNG。</summary>
internal static partial class AutoShot
{
    private static IEnumerator TraceMotion(JObject step)
    {
        var window = Window(Main.Overlay ?? throw new InvalidOperationException("Overlay is not running"));
        var editor = Editor();
        var replay = editor.GetComponent<ReplayHud>();
        var kind = Text(step, "surface", "settings");
        var surface = kind switch
        {
            "settings" => GetField(window, typeof(SettingsWindow), "_windowMotion"),
            "editor" => GetField(editor, typeof(EditorLayer), "_editorMotion"),
            "drawer" => GetField(editor, typeof(EditorLayer), "_drawerMotion"),
            "browser" => GetField(editor, typeof(EditorLayer), "_browserMotion"),
            "save" => GetField(editor, typeof(EditorLayer), "_saveMotion"),
            "modal" => GetField(editor, typeof(EditorLayer), "_modalMotion"),
            "trial" => GetField(editor, typeof(EditorLayer), "_trialResult"),
            "replayCard" => GetField(replay, typeof(ReplayHud), "_drawer"),
            "replayBar" => GetField(replay, typeof(ReplayHud), "_controls"),
            "summary" => GetField(replay, typeof(ReplayHud), "_summary"),
            "flow" or "editorFlow" => null,
            _ => throw new ArgumentException("Unknown surface: " + kind),
        };
        var motion = (WindowMotion?)surface;
        var flowId = kind == "editorFlow" ? "ed:flow" : "panel:flow";
        var name = Text(step, "name", kind);
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("Invalid motion name");
        }

        var path = Path.Combine(_outputDir, name);
        var actions = (JArray?)step["events"] ?? new JArray();
        var duration = Mathf.Clamp(Num(step, "seconds", 1.2f), 0.1f, 10);
        var fps = Mathf.Clamp((int)Num(step, "fps", 0), 0, 60);
        var end = new WaitForEndOfFrame();
        var samples = new List<(float At, float Dt, float Position, float Speed, float Opacity, float Dim, int Event, int Image)>();
        using var stream = fps > 0 ? new FileStream(path + ".rgb", FileMode.CreateNew, FileAccess.Write) : null;
        var tex = stream == null ? null : new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
        var index = 0;
        var count = 0;
        var start = Motion.Now;
        var next = 0f;
        try
        {
            do
            {
                var t = Motion.Now - start;
                while (index < actions.Count && (float?)actions[index]["at"] <= t)
                {
                    var action = (string?)actions[index++]["action"] ?? string.Empty;
                    MotionAction(action, window, editor);
                }

                yield return end;
                var image = -1;
                if (stream != null && tex != null && t >= next)
                {
                    if (stream.Position + ((long)Screen.width * Screen.height * 3) > 512L * 1024 * 1024)
                    {
                        throw new InvalidOperationException("Motion clip exceeds 512 MiB");
                    }

                    var active = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = null;
                        tex.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0, false);
                        var bytes = tex.GetRawTextureData();
                        stream.Write(bytes, 0, bytes.Length);
                    }
                    finally
                    {
                        RenderTexture.active = active;
                    }

                    image = count++;
                    next = count / (float)fps;
                }

                if (motion != null)
                {
                    samples.Add((t, Time.unscaledDeltaTime, motion.Position, motion.Velocity, motion.Opacity, motion.Dim, index, image));
                }
                else
                {
                    var flow = kind == "editorFlow" ? editor.SampleFlow : PanelMotion.Pose.Flow;
                    samples.Add((t, Time.unscaledDeltaTime, flow.Position, Motion.Velocity(flowId), flow.Down, flow.Up, index, image));
                }
                yield return null;
            }
            while (Motion.Now - start < duration);
        }
        finally
        {
            if (tex != null)
            {
                UnityEngine.Object.Destroy(tex);
            }
        }

        using var csv = new StreamWriter(new FileStream(path + ".csv", FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false));
        csv.WriteLine("time,delta,position,velocity,opacity,dim,events,image");
        foreach (var s in samples)
        {
            csv.WriteLine(FormattableString.Invariant($"{s.At:R},{s.Dt:R},{s.Position:R},{s.Speed:R},{s.Opacity:R},{s.Dim:R},{s.Event},{s.Image}"));
        }

        if (index != actions.Count)
        {
            throw new ArgumentException("Motion event outside clip");
        }

        Logger.Log($"motion {name}: {samples.Count} samples, {count} RGB frames, {Screen.width} x {Screen.height}");
    }

    private static IEnumerator AwaitSummary(float timeout)
    {
        yield return WaitFor(() => ReplayPlayer.SummaryReady, timeout);
        if (_waitProblem != null)
        {
            throw new InvalidOperationException("Replay summary not ready: " + _waitProblem);
        }
    }

    // 从编辑器里选中的音符开始试玩。不给游戏按键，等出现结束卡片，再由脚本返回编辑页。
    private static IEnumerator TrialResult(float timeout)
    {
        var editor = Editor();
        if (!_savesBlocked || !_startPatched || !EditorLayer.Covering || Page(editor) != "Edit" ||
            GetField(editor, typeof(EditorLayer), "_session") is not EditSession session)
        {
            throw new InvalidOperationException("Trial needs an active editor and save protection");
        }

        Call(editor, typeof(EditorLayer), "StartTrial", session);
        yield return WaitFor(() => !LoadingScreen.Active && GetField(editor, typeof(EditorLayer), "_trial") != null, timeout);
        if (_waitProblem != null)
        {
            throw new InvalidOperationException("Trial not started: " + _waitProblem);
        }

        _gameRunning = true;
        _pressStart = true;
        yield return WaitFor(() => StateName() is { Length: > 0 } state && state != "Start", 10);
        _pressStart = false;
        yield return Wait(0.55f);
        if (_testHideCursor == true) yield return ExpectCursor("trialPlaying", false);
        yield return Shot("trial-stage");
        if (TestingImport)
        {
            var overlay = Main.Overlay!;
            var trial = overlay.Trial;
            var snapshot = overlay.Current.Snapshot;
            Checks["trialUsingEditor"] = trial != null && ReferenceEquals(overlay.Frame.Notes, trial.Notes);
            Checks["trialCaptionEmpty"] = overlay.Frame.Caption.Source.Length == 0;
            Checks["trialHits"] = snapshot?.Hits.Count ?? 0;
            Checks["editorHits"] = session.Doc.Hits.Count;
            Checks["trialFallback"] = snapshot?.Fingering.FromAuto.Count(x => x) ?? -1;
            if (snapshot != null && snapshot.Hits.Count == session.Doc.Hits.Count)
            {
                var pairs = snapshot.Hits.Zip(session.Doc.Hits, (live, saved) => (live, saved)).ToList();
                var shift = pairs.Select(p => p.live.Time - p.saved.Time).OrderBy(t => t).ElementAt(pairs.Count / 2);
                var moved = pairs.Where(p => Math.Abs(p.live.Time - p.saved.Time - shift) > 0.00001
                    || p.live.TileIndex != p.saved.TileIndex || p.live.Taps != p.saved.Taps || p.live.Multitap != p.saved.Multitap
                    || Math.Abs(p.live.HoldSeconds - p.saved.HoldSeconds) > 0.00001
                    || !Math.Round(p.live.Angle).Equals(Math.Round(p.saved.Angle))).ToList();
                Checks["shift"] = shift;
                Checks["changedTiles"] = moved.Count;
                Checks["maxDelta"] = pairs.Max(p => Math.Abs(p.live.Time - p.saved.Time - shift));
                Checks["changedDetails"] = string.Join(" | ", moved.Take(5).Select(p => p.saved + " => " + p.live));
                Checks["sameSource"] = EditorLayer.SameTrialSource(session);
            }

            if (trial == null || !ReferenceEquals(overlay.Frame.Notes, trial.Notes) || overlay.Frame.Caption.Source.Length != 0)
                throw new InvalidOperationException("Trial is not showing the imported editor hand cleanly.");
        }

        var result = (WindowMotion)GetField(editor, typeof(EditorLayer), "_trialResult")!;
        yield return WaitFor(() => result.Drawing, timeout);
        _gameRunning = false;
        if (_waitProblem != null)
        {
            throw new InvalidOperationException("Trial result not ready: " + _waitProblem);
        }
    }

    // 脚本只能做这里列出的动作。不提供确认保存、删除、应用手序或任意反射入口。
    private static void MotionAction(string action, SettingsWindow window, EditorLayer editor)
    {
        var type = typeof(EditorLayer);
        switch (action)
        {
            case "toggle": window.Toggle(); break;
            case "flowUp" or "flowDown": Main.Settings.NotesUpward = action == "flowUp"; break;
            case "editorUp" or "editorDown": Main.Settings.EditorDirection = action == "editorUp" ? 2 : 1; break;
            case "overview" or "display" or "keys" or "rules" or "custom" or "replay" or "calib" or "general":
                window.VisitPage(action);
                break;
            case "listenToggle": Call(editor, type, "TogglePreview"); break;
            case "skinBars" or "skinBall" or "skinArrow":
                Main.Settings.RoundNotes = action == "skinBall";
                Main.Settings.NoteShape = action == "skinArrow" ? 1 : 0;
                break;
            case "editorClose": editor.Close(); break;
            case "current" when GetField(editor, type, "_session") is EditSession session:
                Call(editor, type, "OpenFile", session.LevelPath);
                break;
            case "editorOpen": editor.Open(); break;
            case "drawer": Call(editor, type, "OpenShortcuts"); break;
            case "import": Call(editor, type, "OpenImport"); break;
            case "browser": Call(editor, type, "OpenBrowser"); break;
            case "browserClose": Call(editor, type, "CloseBrowser"); break;
            case "save": Call(editor, type, "Save", GetField(editor, type, "_session")); break;
            case "cancelSave": Call(editor, type, "CancelSave"); break;
            case "confirm": Call(editor, type, "ApplyReference", GetField(editor, type, "_session"), "accentRegular", true); break;
            case "cancel": SetField(editor, type, "_modal", null!); break;
            case "back": Call(editor, type, "Escape"); break;
            case "replayCard" when ReplayPlayer.Active: ReplayHud.ToggleCard(); break;
            case "replayExit" when ReplayPlayer.Active && _savesBlocked: ReplayPlayer.Exit(); break;
            default: throw new ArgumentException("Unknown motion action: " + action);
        }
    }
}

internal sealed partial class EditorLayer
{
    internal void SamplePosition(double time, bool play, bool keepSelection)
    {
        if (_session == null || _page != Page.Edit)
        {
            throw new InvalidOperationException("Open a level in the editor first");
        }

        _player.Stop();
        _viewTarget = double.NaN;
        if (!keepSelection)
        {
            _session.Tab.ClearSelection();
        }
        _session.ViewTime = Math.Max(0, Math.Min(time, _session.End));
        if (play)
        {
            TogglePlay(_session);
        }
    }

    internal void SampleSaveName(string name)
    {
        if (!_saving)
        {
            throw new InvalidOperationException("Open the save dialog first");
        }

        _saveFile = name;
    }
}

// 跟顶栏使用同一入口。逐帧采样期间不再通过反射查找分类枚举和调用页面方法。
internal sealed partial class SettingsWindow
{
    internal void VisitPage(string page)
    {
        if (page == "overview")
        {
            GoHome();
            return;
        }

        Open(page switch
        {
            "display" => Category.Look,
            "keys" => Category.Keys,
            "rules" => Category.Rules,
            "custom" => Category.Custom,
            "replay" => Category.Replay,
            "calib" => Category.Calib,
            "general" => Category.General,
            _ => throw new ArgumentException("Unknown settings page"),
        }, null);
    }
}
