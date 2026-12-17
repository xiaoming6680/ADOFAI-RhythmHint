using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>从此处试玩时提示面板暂时改用的音符：哪一关（谱面指纹）、编辑器里还没保存的音符、几键。</summary>
internal sealed record TrialNotes(string Chart, List<PlannedNote> Notes, int Keys, EditSession Session);

/// <summary>
/// 从此处试玩（示意页 v2 第 4 页）：编辑器收起，提示面板改用编辑器里还没保存的手序，游戏从选中音符前两秒左右的砖重开
/// （同回放跳转：ReplayApi.Restart，从检查点开始）。游戏画面不加东西，只在顶上放一条细胶囊说明在试玩。
/// 按 Esc（游戏暂停）就回到编辑；失误或打完时在避开提示面板的区域出一张卡：在第几块失误、返回编辑（选中那个音符）或再试一次。
/// </summary>
internal sealed partial class EditorLayer
{
    /// <summary>试玩从选中的音符往前多少秒开始（留出准备的时间）。</summary>
    private const double TrialLeadIn = 2.0;

    private TrialState? _trial;

    // 试玩前游戏的检查点和下一局速度：试玩会改它们（从检查点重开），结束时还原（同回放的做法；2026-12-14 主会话审查）
    private (int Checkpoint, float NextSpeed)? _trialSaved;

    private sealed class TrialState
    {
        public TrialState(int floor, string chart, int keys)
        {
            Floor = floor;
            Chart = chart;
            Keys = keys;
        }

        /// <summary>从哪块砖开始（检查点）。</summary>
        public int Floor { get; }

        public string Chart { get; }

        public int Keys { get; }

        public float StartedAt { get; set; } = Time.unscaledTime;

        /// <summary>失误或打完了，结果卡片在等玩家选。</summary>
        public bool Ended { get; set; }

        public bool Won { get; set; }

        /// <summary>在哪块砖失误。</summary>
        public int FailFloor { get; set; } = -1;
    }

    /// <summary>结果卡片在等玩家选：游戏的输入要挡住（不然按任意键游戏自己就重开了）。</summary>
    private bool TrialBlocking => _trial is { Ended: true };

    private readonly WindowMotion _trialBanner = Motion.Notification();
    private readonly WindowMotion _trialResult = Motion.Dialog();
    private TrialState? _shownTrial;
    private bool TrialHudShown => _shownTrial != null && (_trialBanner.Drawing || _trialResult.Drawing);

    private void AdvanceTrialHud()
    {
        var show = _trial != null && !_visible && (!LoadingScreen.Active || LoadingScreen.Revealing);
        _trialBanner.Advance(show && !TrialBlocking);
        _trialResult.Advance(show && TrialBlocking);
        if (show)
        {
            _shownTrial = _trial;
        }
        else if (!_trialBanner.Drawing && !_trialResult.Drawing)
        {
            _shownTrial = null;
        }
    }

    private void StartTrial(EditSession s)
    {
        if (!GameReader.TryGetLevel(out var level, out _) || !GameReader.HasEditorLevel())
        {
            Toast(Lang.T("请先进入本关再试玩。"), false);
            return;
        }

        var live = GameReader.ReadHits(level);
        RestoreTrialStart(s, live);
        if (CustomFingering.ChartPrint(live) != s.Chart)
        {
            Toast(Lang.T("游戏当前不在本关，无法试玩。"), false);
            return;
        }

        if (ReplayPlayer.Active)
        {
            Toast(Lang.T("请先退出回放。"), false);
            return;
        }

        var notes = s.Doc.Notes;
        var tab = s.Tab;
        var focus = tab.Selected.Count > 0 ? notes[tab.Selected.Min] : notes.Count > 0 ? notes[Mathf.Clamp(s.FirstAtOrAfter(s.ViewTime), 0, notes.Count - 1)] : null;
        if (focus == null)
        {
            return;
        }

        // 盖上统一的加载界面，盖满后才重开关卡；关卡就绪后揭开（失败时 _trial 为空，也揭开）
        var floor = StartFloor(s.Doc.Hits, focus.First);
        Cover(CustomFingering.PlainText(s.Doc.Song), Lang.T("从第 {0} 块开始试玩", floor), () => BeginTrial(s, floor),
            () => _trial == null || (ReplayApi.LevelReady() && Time.unscaledTime - _trial.StartedAt > 0.2f), () => _trial != null && ReplayApi.LevelReady() ? 1 : 0.5f);
    }

    internal static void RestoreTrialStart(EditSession s, List<TileHit> hits)
    {
        if (s.LevelPath.Length > 0 && SamePath(s.LevelPath, LevelPathNow()))
            EditDocument.RestoreTrialStart(hits, s.Doc.Hits);
    }

    private void BeginTrial(EditSession s, int floor)
    {
        Main.Overlay!.Trial = new TrialNotes(s.Chart, s.Doc.ToFingering(DateTimeOffset.Now).Notes, s.Doc.Keys, s);
        _session?.WriteDrafts(force: true);
        Close();
        _blockUntil = 0; // 试玩马上开始，按键要交给游戏
        _trial = new TrialState(floor, s.Chart, s.Doc.Keys);
        _trialSaved ??= (GCS.checkpointNum, GCS.nextSpeedRun);
        ReplayApi.EnsureUnpaused();
        ReplayApi.Restart(floor, 1f);
        Main.Mod.Logger.Log($"手序编辑器：从第 {floor} 块试玩（{s.Doc.Keys} 键，未保存的修改 {s.Doc.Stats().Changed} 处）");
    }

    /// <summary>从第 first 个按键往前约两秒的那块砖开始；那块是特殊砖（自由区、中旋、长按）时再往前找。</summary>
    private static int StartFloor(IReadOnlyList<TileHit> hits, int first)
    {
        if (hits.Count == 0)
        {
            return 0;
        }

        first = Mathf.Clamp(first, 0, hits.Count - 1);
        var from = hits[first].Time - TrialLeadIn;
        var j = first;
        while (j > 0 && hits[j - 1].Time >= from)
        {
            j--;
        }

        var floor = Math.Max(0, hits[j].TileIndex - 1);
        while (floor > 0 && !ReplayApi.CanRestartAt(floor))
        {
            floor--;
        }

        return floor;
    }

    /// <summary>每帧看试玩的情况：离开了关卡就结束；按了暂停就回编辑；失误、打完了出结果卡片，Esc 回编辑、R 再试一次。</summary>
    private void TickTrial()
    {
        if (_trial == null)
        {
            return;
        }

        // 原生编辑器里按 Esc 已经退回编谱，不能再把残留的暂停或失败状态当作试玩中。
        if (!GameReader.TryGetLevel(out var level, out _) || level.Editing || !GameReader.HasEditorLevel())
        {
            EndTrial(returnToEditor: false);
            return;
        }

        if (!_trial.Ended)
        {
            var settled = Time.unscaledTime - _trial.StartedAt > 1;
            if (settled && level.Failed)
            {
                _trial.Ended = true;
                _trial.FailFloor = ReplayApi.CurrentFloor();
            }
            else if (settled && level.Won)
            {
                _trial.Ended = true;
                _trial.Won = true;
            }
            else if (settled && level.Controller.paused)
            {
                EndTrial(returnToEditor: true); // 玩家按了 Esc（游戏暂停了）：回编辑
            }

            return;
        }

        if (Pressed(KeyCode.Escape))
        {
            EndTrial(returnToEditor: true);
        }
        else if (Pressed(KeyCode.R))
        {
            RetryTrial();
        }
    }

    private void RetryTrial()
    {
        if (_trial == null)
        {
            return;
        }

        // 和从此处试玩一样盖上统一的加载界面，盖满后才重开（2026-12-14 主会话审查：再次试玩原来没盖）
        var floor = _trial.Floor;
        var chart = _trial.Chart;
        var keys = _trial.Keys;
        Cover(CustomFingering.PlainText(_session?.Doc.Song ?? string.Empty), Lang.T("从第 {0} 块开始试玩", floor), () =>
            {
                _trial = new TrialState(floor, chart, keys);
                ReplayApi.EnsureUnpaused();
                ReplayApi.Restart(floor, 1f);
            },
            () => _trial == null || (ReplayApi.LevelReady() && Time.unscaledTime - _trial.StartedAt > 0.2f), () => _trial != null && ReplayApi.LevelReady() ? 1 : 0.5f);
    }

    /// <summary>结束试玩：提示面板换回平常的手序；要回编辑时打开编辑器、选中失误的那个音符。</summary>
    private void EndTrial(bool returnToEditor)
    {
        var trial = _trial;
        _trial = null;
        if (Main.Overlay != null)
        {
            Main.Overlay.Trial = null;
        }

        if (_trialSaved is { } saved)
        {
            GCS.checkpointNum = saved.Checkpoint;
            GCS.nextSpeedRun = saved.NextSpeed;
            _trialSaved = null;
        }

        if (!returnToEditor || trial == null || _session == null || _session.Chart != trial.Chart)
        {
            return;
        }

        if (GameReader.TryGetLevel(out var level, out _) && level.State == States.PlayerControl && !level.Controller.paused)
        {
            ReplayApi.TogglePause();
        }

        _visible = true;
        _page = Page.Edit;
        _directSwap = false;
        _pageAt = Now + (Motion.Reduced ? 0 : CurtainIn * 0.24f);
        if (trial.FailFloor >= 0)
        {
            var notes = _session.Doc.Notes;
            var at = notes.Count - 1;
            for (var i = 0; i < notes.Count; i++)
            {
                if (notes[i].LastTile >= trial.FailFloor)
                {
                    at = i;
                    break;
                }
            }

            if (at >= 0)
            {
                _session.Tab.Select(at);
                _viewTarget = double.NaN;
                _session.ViewTime = Math.Max(0, notes[at].HintTime - (_fieldSpan.Above * 0.25));
                Toast(Lang.T("在第 {0} 块失误，已选中对应的音符。", trial.FailFloor), false);
            }
        }
    }

    // 试玩提示要避开太鼓条和按键区。按面板的实际位置留空，关闭游戏画幅自适应时也有效。
    private Rect TrialArea()
    {
        var overlay = Main.Overlay;
        if (overlay == null)
        {
            return new Rect(0, 0, _width, _height);
        }

        var frame = overlay.Frame;
        var layout = new OverlayLayout(Main.Settings, frame.Keys, PanelMotion.Pose);
        var scale = ScreenScale;
        var row = layout.TopHeight * frame.Presence / scale;
        var x = 0f;
        var right = _width;
        if (PanelMotion.LanesShown > 0.01f)
        {
            var lane = layout.PanelWidth / scale;
            if (layout.Pose.Center > 0.5f)
            {
                x = (_width + lane) / 2;
            }
            else if (layout.LanesRight)
            {
                right -= lane * PanelMotion.LanesShown;
            }
            else
            {
                x = lane * PanelMotion.LanesShown;
            }
        }

        return Rect.MinMaxRect(x, layout.TaikoBottom ? 0 : row, right, _height - (layout.TaikoBottom ? row : 0));
    }

    /// <summary>试玩时在游戏画面靠边显示状态。结束后收起状态，再显示结果。</summary>
    private void TrialHud()
    {
        var trial = _shownTrial;
        if (trial == null)
        {
            return;
        }

        _ui.BeginFrame();
        _ui.Interactive = ReferenceEquals(_trial, trial) && trial.Ended && !LoadingScreen.Active;
        _ui.Clip = new Rect(0, 0, _width, _height);
        _ui.Scope = "ed:trial:";
        Alpha = _trialBanner.Opacity;

        // 顶上的胶囊：试玩中、从哪开始、用的是没保存的手序、Esc 返回编辑
        var source = _session?.History.Dirty == true ? Lang.T("使用未保存的手序") : Lang.T("当前手序");
        var parts = new[] { Lang.T("试玩中"), Lang.T("自第 {0} 块开始", trial.Floor), source };
        // 不写键名（2026-12-14 用户：界面上尽量不要显示快捷键）：试玩中暂停（Esc）即返回编辑
        var back = Lang.T("暂停即返回编辑");
        var w = 40 + Measure(parts[0], 13, Face.Body, true).x + Measure(parts[1], 13).x + Measure(parts[2], 13).x + Measure(back, 13).x + 90;
        var area = TrialArea();
        var cap = new Rect(area.xMax - w - 22, area.y + 16, w, 38);
        var matrix = GUI.matrix;
        var bannerScale = Mathf.Min(1, (area.width - 44) / w) *
            (Motion.Reduced ? 1 : Mathf.LerpUnclamped(0.94f, 1, _trialBanner.Position));
        GUIUtility.ScaleAroundPivot(Vector2.one * bannerScale, new Vector2(cap.xMax, cap.center.y));

        Fill(cap, new Color(0.06f, 0.065f, 0.075f, 0.88f), 19);
        Stroke(cap, With(Color.white, 0.08f), 1, 19);
        var x = cap.x + 18;
        Circle(new Vector2(x + 4, cap.center.y), 4, Ok);
        x += 16;
        Label(new Rect(x, cap.y, 200, cap.height), parts[0], 13, Ok, bold: true);
        x += Measure(parts[0], 13, Face.Body, true).x + 16;
        Label(new Rect(x, cap.y, 300, cap.height), parts[1], 13, Text2);
        x += Measure(parts[1], 13).x + 16;
        Label(new Rect(x, cap.y, 300, cap.height), parts[2], 13, Gold);
        x += Measure(parts[2], 13).x + 18;
        Label(new Rect(x, cap.y, 220, cap.height), back, 13, Text3);

        GUI.matrix = matrix;
        if (!trial.Ended || !_trialResult.Drawing)
        {
            return;
        }

        // 结果卡片
        const float cw = 640;
        const float ch = 280;
        var card = new Rect(area.center.x - (cw / 2), area.y + (area.height * 0.35f) - (ch / 2), cw, ch);
        var fit = Mathf.Min(1, Mathf.Max(0.1f, (area.width - 40) / cw));
        var zoom = Motion.Reduced ? 1 : Mathf.LerpUnclamped(0.91f, 1, _trialResult.Position);
        GUIUtility.ScaleAroundPivot(Vector2.one * (fit * zoom), card.center);
        Alpha = Motion.SurfaceAlpha(_trialResult.Opacity);
        Fill(card, new Color(0.065f, 0.07f, 0.082f, 1), 24);
        Alpha = _trialResult.Opacity;
        Stroke(card, With(Color.white, 0.08f), 1, 24);
        string title;
        string body;
        if (trial.Won)
        {
            title = Lang.T("试玩完成");
            body = Lang.T("已从第 {0} 块完成至结尾。", trial.Floor);
        }
        else
        {
            title = Lang.T("于第 {0} 块失误", trial.FailFloor);
            body = Lang.T("返回编辑后，画面定位到第 {0} 块，并选中对应的音符。", trial.FailFloor);
        }

        Label(new Rect(card.x, card.y + 34, cw, 52), title, 40, trial.Won ? Ok : Text, Face.Display, anchor: TextAnchor.MiddleCenter);
        Label(new Rect(card.x + 28, card.y + 88, cw - 56, 42), body, 14, Text2, anchor: TextAnchor.MiddleCenter, wrap: true);

        // 进度：从哪开始、在哪失误
        var bar = new Rect(card.x + 48, card.y + 140, cw - 96, 4);
        Fill(bar, With(Color.white, 0.08f), 2);
        var total = Math.Max(1, (_session?.Doc.Hits.Count > 0 ? _session.Doc.Hits[_session.Doc.Hits.Count - 1].TileIndex : trial.Floor + 1));
        var x0 = bar.x + (bar.width * Mathf.Clamp01(trial.Floor / (float)total));
        var x1 = trial.Won ? bar.xMax : bar.x + (bar.width * Mathf.Clamp01(trial.FailFloor / (float)total));
        Gradient(new Rect(x0, bar.y, Mathf.Max(2, x1 - x0), bar.height), Ok, trial.Won ? Ok : Danger, 2);
        Fill(new Rect(x0 - 1, bar.y - 6, 2, 16), Ok);
        if (!trial.Won)
        {
            Fill(new Rect(x1 - 1, bar.y - 6, 2, 16), Danger);
        }

        Label(new Rect(bar.x, bar.y + 12, 200, 18), Lang.T("开始于第 {0} 块", trial.Floor), 12, Text3);
        if (!trial.Won)
        {
            Label(new Rect(bar.xMax - 200, bar.y + 12, 200, 18), Lang.T("失误于第 {0} 块", trial.FailFloor), 12, Text3, anchor: TextAnchor.MiddleRight);
        }

        var edit = Lang.T("返回编辑");
        var again = Lang.T("再次试玩");
        var ew = Ui.ButtonWidth(edit, "edit", true) + 24;
        var aw = Ui.ButtonWidth(again, "refresh", true) + 24;
        var bx = card.center.x - ((ew + aw + 14) / 2);
        _ui.Hue = Ok;
        var editRect = new Rect(bx, card.yMax - 78, ew, 50);
        _ui.KeyTip("tedit", editRect, "Esc");
        if (_ui.Button("tedit", editRect, edit, "edit", ButtonKind.Primary, true))
        {
            EndTrial(returnToEditor: true);
        }

        _ui.Hue = Accent;
        var againRect = new Rect(bx + ew + 14, card.yMax - 78, aw, 50);
        _ui.KeyTip("tagain", againRect, "R");
        if (_ui.Button("tagain", againRect, again, "refresh", ButtonKind.Normal, true))
        {
            RetryTrial();
        }

        GUI.matrix = matrix;
    }
}
