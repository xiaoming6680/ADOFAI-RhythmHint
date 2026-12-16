using System;
using System.Collections.Generic;
using System.Globalization;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 设置窗口回放库的右栏：选中这一局的详情（结果、录制时间、进度条、准确率、进度、歌曲时间、倍速）和按钮
/// （从死亡前几秒观看、从头观看、保留、删除、在文件夹中显示；没存成文件的那一局可保存）。2026-12-14 回放页重做。
/// 这一局所在的那次游玩打了不止一次时，中间多一块尝试条（点一段选中那一次）和「整段观看」按钮（2026-12-16）。
/// 动效：换到别的游玩时内容从所选记录的方向滑入、进度条从起点长出来、准确率和进度从 0 数上去；同一次游玩里换一次尝试时卡片不动，
/// 尝试条的选中框滑过去，进度条和数字变到新的（2026-12-16 用户）；保留按钮的描边淡入淡出；
/// 删除点一次变红色确认、底下 3 秒倒计时条；删掉的那一行在中间一栏收起（影子），下面的行滑上来。
/// </summary>
internal sealed partial class SettingsWindow
{
    private const float GhostTime = 0.28f;

    private string _replayConfirm = string.Empty; // 「删除」点了一次、等确认的那一局
    private float _replayConfirmUntil;
    private string _replayDetailKey = string.Empty; // 右栏现在显示的是哪一局（变了就淡入）

    // 刚删掉的那一局：在中间一栏原来的位置收起（文件已经删了，这只是画出来的影子）
    private ReplaySummary? _replayGhost;
    private int _replayGhostIndex;
    private float _replayGhostAt;

    /// <summary>影子收起到几成（0–1，缓入缓出）。</summary>
    private float GhostProgress()
    {
        var t = Mathf.Clamp01((Time.unscaledTime - _replayGhostAt) / GhostTime);
        return Motion.Reduced ? 1 : Motion.SpringEase(t);
    }

    /// <summary>这一关正在收起的影子；收完了、换了一关、它又出现在列表里（删除失败）时为 null。</summary>
    private ReplaySummary? GhostFor(ReplayLevel level, List<ReplaySummary> list)
    {
        if (_replayGhost == null || Time.unscaledTime - _replayGhostAt >= GhostTime)
        {
            _replayGhost = null;
            return null;
        }

        return SamePath(_replayGhost.LevelPath, level.LevelPath) && !list.Exists(r => RunId(r) == RunId(_replayGhost)) ? _replayGhost : null;
    }

    /// <summary>收起中的影子：高度一路缩到 0（超出部分裁掉），内容淡出、往左滑走，不能点。</summary>
    private void GhostRow(ReplaySummary run, float height)
    {
        var row = _ui.Take(height);
        if (height < 0.5f)
        {
            return;
        }

        var k = GhostProgress();
        var saved = Alpha;
        Alpha *= (1 - k) * (1 - k);
        GUI.BeginGroup(new Rect(row.x, row.y, row.width, height));
        RunContent(new Rect(-24 * k, 0, row.width, RunRowHeight), run, false, false, 0, 0, false);
        GUI.EndGroup();
        Alpha = saved;
    }

    private void DetailPane(Rect r, ReplaySummary? run, Settings s, Overlay overlay)
    {
        Pane(r);
        if (run == null)
        {
            Label(r, Lang.T("选择一局后在此查看详情。"), 13, Text3, anchor: TextAnchor.MiddleCenter);
            return;
        }

        var session = SessionOf(run);
        if (_replayDetailKey != RunId(run))
        {
            // 同一次游玩里换到另一次尝试（点尝试条、上下键、点列表都一样）：卡片留在原位，选中框滑过去，进度和数字从现在的值变到新的
            // （2026-12-16 用户：点尝试条时整块又从左边滑出来一遍，不顺手）。换到别的游玩才整块滑入
            var stay = session != null && _detailRun != null && session.IndexOf(_detailRun) >= 0;
            _replayDetailKey = RunId(run);
            _detailRun = run;
            if (!stay)
            {
                Motion.Set("replay:detail:in", 0);
                Motion.Set("replay:detail:grow", 0);
                Motion.Set("replay:detail:from", (float)run.StartProgress);
                Motion.Set("replay:detail:to", (float)run.StartProgress);
                Motion.Set("replay:detail:accuracy", 0);
                Motion.Set("replay:detail:progress", 0);
                Motion.Forget("replay:detail:result");
                Motion.Forget("replay:session:x");
                Motion.Forget("replay:session:w");
            }
        }

        var appear = Motion.Animate("replay:detail:in", 1, Motion.Page);
        var grow = Motion.Reduced ? 1 : Motion.Animate("replay:detail:grow", 1, Motion.Count);
        var x = r.x + 16;
        var w = r.width - 32;
        var buttons = DetailActions(new Rect(x, r.y, w, r.height - 14), run, overlay);

        var saved = Alpha;
        Alpha *= appear;
        // 新详情从所选的一局向右展开，底部操作始终留在原位。
        x -= Motion.Move(14 * (1 - appear));
        var y = r.y + 16;
        var result = EndText(run);
        var resultH = Mathf.Min(WrappedHeight(result, 18, w), 50);
        Label(new Rect(x, y, w, resultH), result, 18, ResultColor(run), bold: true, wrap: true, anchor: TextAnchor.UpperLeft);
        y += Glide("replay:detail:result", resultH, Motion.Feedback) + 4; // 死因长、占两行时下面的内容平滑让位

        var recorded = Lang.T("录制于 {0}", run.RecordedAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture));
        var tx = x + Measure(recorded, 13).x + 10;
        Label(new Rect(x, y, w, 22), recorded, 13, Text3);
        foreach (var tag in DetailTags(run))
        {
            if (tx + Measure(tag, 11, Face.Body, true).x + 14 > x + w)
            {
                break;
            }

            tx += Ui.Tag(new Vector2(tx, y + 1), tag, _ui.Hue) + 6;
        }

        y += 34;
        DetailTimeline(new Rect(x, y, w, 8), run, grow);
        y += 46;
        if (session is { Watchable: true } && y + SessionCardHeight <= buttons - 10)
        {
            SessionCard(new Rect(x, y, w, SessionCardHeight), session, run);
            y += SessionCardHeight + 10;
        }

        if (y + 116 <= buttons - 10)
        {
            DetailStats(new Rect(x, y, w, 116), run); // 矮屏幕上放不下时不画四格数字，不压到按钮上
        }

        Alpha = saved;
    }

    private ReplaySummary? _detailRun; // 右栏上次显示的那一局（换一局时看是不是同一次游玩）

    /// <summary>向目标走的弹簧；精简动效时直接到位。</summary>
    private static float Glide(string id, float target, SpringSpec spec) => Motion.Reduced ? target : Motion.Animate(id, target, spec);

    private ReplaySummary? _sessionOfRun; // 下面这个是哪一局的（分组重算后清掉）
    private ReplaySession? _sessionOf;
    private ReplayStrip? _sessionStrip;
    private const float SessionCardHeight = 66;

    /// <summary>这一局所在的那一次游玩；同一局只找一次。</summary>
    private ReplaySession? SessionOf(ReplaySummary run)
    {
        if (!ReferenceEquals(_sessionOfRun, run))
        {
            _sessionOfRun = run;
            _sessionOf = ReplaySessions.Find(_replaySessions, run);
        }

        return _sessionOf;
    }

    /// <summary>
    /// 这一次游玩：第几次尝试、一共几次、整段多久，下面每次尝试一段（宽度按打了多久，颜色是结果，选中的这一局描边），点一段选中那一次。
    /// 有删掉的、按录制时间归组的旧回放，在右边写明。
    /// </summary>
    private void SessionCard(Rect card, ReplaySession session, ReplaySummary run)
    {
        Glass(card, 12);
        var index = session.IndexOf(run);
        var title = index >= 0 ? Lang.T("第 {0} 次尝试，共 {1} 次", session.NumberOf(index), session.Total) : Lang.T("共 {0} 次尝试", session.Total);
        var info = session.Missing > 0 ? Lang.T("缺少 {0} 次", session.Missing) : session.Recorded ? string.Empty : Lang.T("按录制时间归组");
        var inner = new Rect(card.x + 12, card.y + 8, card.width - 24, 20);
        Label(inner, title, 13, Text, bold: true);
        var left = inner.width - Measure(title, 13, Face.Body, true).x - 12;
        var right = info.Length > 0 && Measure(info, 12).x <= left ? info : ReplayHud.ShortClock(session.PlaySeconds);
        Label(inner, right, 12, Text3, anchor: TextAnchor.MiddleRight);

        var line = new Rect(inner.x, card.y + 42, inner.width, 8);
        if (_sessionStrip == null || !ReferenceEquals(_sessionStrip.Session, session) || Mathf.Abs(_sessionStrip.Width - line.width) > 0.5f)
        {
            _sessionStrip = new ReplayStrip(session, line.width, 3, 6); // 只打了一两秒的一次也要看得见、点得到
        }

        var area = new Rect(line.x, card.y + 32, line.width, card.height - 34); // 点的范围比条高一些
        var clicked = _ui.Click(area);
        var over = _ui.Hover("replay:session", area) > 0.01f && area.Contains(Event.current.mousePosition);
        var pointed = over || clicked ? _sessionStrip.At(Event.current.mousePosition.x - line.x) : -1;
        for (var i = 0; i < session.Attempts.Count; i++)
        {
            var attempt = session.Attempts[i];
            var (x, width) = _sessionStrip[i];
            var grow = i == pointed ? 2 : 0;
            var segment = new Rect(line.x + x, line.y - grow, width, line.height + (2 * grow));
            Fill(segment, With(OutcomeColor(attempt), i == pointed ? 0.8f : 0.45f), Mathf.Min(segment.width, segment.height) / 2);
        }

        if (index >= 0)
        {
            // 选中的那一段单独画在上面：换一次尝试时滑过去、变成新的宽度
            var (x, width) = _sessionStrip[index];
            var box = new Rect(line.x + Glide("replay:session:x", x, Motion.Navigation), line.y - 2, Mathf.Max(2, Glide("replay:session:w", width, Motion.Navigation)), line.height + 4);
            var radius = Mathf.Min(box.width, box.height) / 2;
            Fill(box, OutcomeColor(run), radius);
            Stroke(new Rect(box.x - 1.5f, box.y - 1.5f, box.width + 3, box.height + 3), With(_ui.HueLight, 0.9f), 1, radius + 1.5f);
        }

        if (clicked && pointed >= 0)
        {
            SelectAttempt(session.Attempts[pointed]);
        }
    }

    private static Color OutcomeColor(ReplaySummary run) => run.Won ? Ok : run.Died ? Danger : Text3;

    /// <summary>选中尝试条上点的那一次；中间一栏正按「通关」这类筛选、里面没有它时换回全部。</summary>
    private void SelectAttempt(ReplaySummary attempt)
    {
        if (!_replayShown.Exists(r => RunId(r) == RunId(attempt)))
        {
            _replayFilter = ReplayFilter.All;
        }

        _replayRun = RunId(attempt);
        _replayConfirm = string.Empty;
        _replayScrollToRun = true;
    }

    private static IEnumerable<string> DetailTags(ReplaySummary run)
    {
        if (run.Path.Length == 0)
        {
            yield return Lang.T("未保存");
        }

        if (run.Keep)
        {
            yield return Lang.T("已保留");
        }

        if (Math.Abs(run.Speed - 1) > 1e-3)
        {
            yield return Lang.T("{0} 倍速", run.Speed.ToString("0.##", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// 详情里的进度条：从检查点开始的那一块有一道灰色刻度，死亡处一道红线；下面写从哪里开始、到第几块、一共几块。
    /// 换到别的游玩时从起点长出来（grow 走到头时红线淡入），同一次游玩里换一次尝试时两头滑到新的位置。
    /// </summary>
    private static void DetailTimeline(Rect bar, ReplaySummary run, float grow)
    {
        var from = Mathf.Clamp01(Glide("replay:detail:from", (float)run.StartProgress, Motion.Count));
        var to = Mathf.Clamp(Glide("replay:detail:to", (float)run.Progress, Motion.Count), 0, 1);
        ProgressBar(bar, run, 5, from, to, Mathf.Clamp01((grow - 0.85f) / 0.15f));
        if (run.StartFloor > 0)
        {
            Fill(new Rect(bar.x + (bar.width * from) - 1, bar.y - 4, 2, bar.height + 8), Text2, 1);
        }

        var start = run.StartFloor > 0 ? Lang.T("从第 {0} 块开始", run.StartFloor) : Lang.T("从头开始");
        Label(new Rect(bar.x, bar.yMax + 6, bar.width, 18), start, 12, Text3);
        if (run.FloorCount > 1)
        {
            Label(new Rect(bar.x, bar.yMax + 6, bar.width, 18), Lang.T("到第 {0} 块，共 {1} 块", run.EndFloor, run.FloorCount - 1), 12, Text3,
                anchor: TextAnchor.MiddleRight);
        }
    }

    /// <summary>四格数字：准确率、进度、歌曲时间（结束时 / 全长）、倍速。换到别的游玩时准确率和进度从 0 数上去，同一次游玩里从现在的数变到新的；精简动效时直接显示。</summary>
    private static void DetailStats(Rect r, ReplaySummary run)
    {
        var accuracy = Glide("replay:detail:accuracy", (float)run.Accuracy, Motion.Count);
        var progress = Glide("replay:detail:progress", (float)run.Progress, Motion.Count);
        var song = run.SongLength > 0 ? Clock(run.EndT) + " / " + Clock(run.SongLength) : Clock(run.EndT);
        var stats = new[]
        {
            (Lang.T("准确率"), run.Accuracy > 0 ? (accuracy * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%" : "—"),
            (Lang.T("进度"), Mathf.RoundToInt(progress * 100) + "%"),
            (Lang.T("歌曲时间"), song),
            (Lang.T("倍速"), Lang.T("{0} 倍", run.Speed.ToString("0.##", CultureInfo.InvariantCulture))),
        };
        var cw = (r.width - 8) / 2;
        for (var i = 0; i < stats.Length; i++)
        {
            var cell = new Rect(r.x + ((i % 2) * (cw + 8)), r.y + ((i / 2) * 62), cw, 54);
            Glass(cell, 12);
            Label(new Rect(cell.x + 10, cell.y + 6, cell.width - 20, 18), stats[i].Item1, 12, Text3);
            Label(new Rect(cell.x + 10, cell.y + 24, cell.width - 20, 24), Ellipsize(stats[i].Item2, 15, cell.width - 20, Face.Mono, true), 15, Text, Face.Mono, true);
        }
    }

    private static string Clock(double seconds)
    {
        var s = Math.Max(0, (int)Math.Round(seconds));
        return (s / 60).ToString(CultureInfo.InvariantCulture) + ":" + (s % 60).ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 详情底部的按钮，从下往上排：保留 / 删除 / 在文件夹中显示（没存的局是「保存这一局」）、
    /// 观看按钮：从头（从检查点开始的局是从那一块）观看（2026-12-14 用户：打开回放一律从头，原来死亡的局另有从死亡前几秒观看）。
    /// 再往上是「整段观看」（这一次游玩打了不止一次时才有）。按钮位置固定在底部，换一局时不跟着动。反馈在两排操作上方。
    /// 返回这一叠按钮的上边（上面的内容不能画过这里）。
    /// </summary>
    private float DetailActions(Rect r, ReplaySummary run, Overlay overlay)
    {
        // 操作栏贴齐卡片底边，反馈留在两排操作的上方，出现时按钮不挪位。
        var row = new Rect(r.x, r.yMax - 38, r.width, 38);
        if (run.Path.Length == 0)
        {
            // 关卡编辑器里还没保存过的新关卡（关卡路径为空）录的一局存不进回放库（存了也找不回这一关，ReplayRecorder.SaveLast 不存）：
            // 不放这个按钮，免得点了只得到「无法保存」（2026-12-14 验收）。这一行留空，上面的按钮位置照旧
            if (run.LevelPath.Length > 0 && _ui.Button("replaySave", row, Lang.T("保存这一局"), "save"))
            {
                var ok = ReplayRecorder.SaveLast();
                _replayRunsAt = float.NegativeInfinity;
                overlay.Feedback.Show("replay", ok ? Lang.M("已保存这一局。") : Lang.M("无法保存，详见日志。"), !ok, Time.unscaledTime);
            }
        }
        else
        {
            FileButtons(row, run, overlay);
        }

        var start = run.StartFloor > 0 ? Lang.T("从第 {0} 块观看", run.StartFloor) : Lang.T("从头观看");
        var primary = new Rect(r.x, row.y - 8 - 42, r.width, 42);
        _ui.Mark("watchlast", primary); // 「遇到问题」的「查看刚才的失误」跳到这里
        _ui.KeyTip("replayWatch", primary, "Enter");
        if (_ui.Button("replayWatch", primary, start, "play", ButtonKind.Primary))
        {
            Watch(run);
        }

        var top = primary.y;
        if (SessionOf(run) is { Watchable: true } session)
        {
            var whole = new Rect(r.x, primary.y - 8 - 38, r.width, 38);
            top = whole.y;
            if (_ui.Button("replayWhole", whole, Lang.T("整段观看（{0} 次尝试）", session.Attempts.Count), "play"))
            {
                WatchSession(session);
            }

            Stroke(whole, With(_ui.Hue, 0.45f), 1, 10);
        }

        var hint = new Rect(r.x, top - 44, r.width, 34);
        _ui.FeedbackAt(overlay.Feedback, "replay", hint);
        return hint.y;
    }

    /// <summary>有文件的一局：保留（标上后自动清理时不删）、删除（点一次变红色确认，3 秒内再点才删，进回收站）、在文件夹中显示。</summary>
    private void FileButtons(Rect row, ReplaySummary run, Overlay overlay)
    {
        var folder = new Rect(row.xMax - 40, row.y, 40, row.height);
        var w = (row.width - 40 - 16) / 2;
        var keep = new Rect(row.x, row.y, w, row.height);
        var delete = new Rect(keep.xMax + 8, row.y, w, row.height);

        if (_ui.Button("replayKeep", keep, run.Keep ? Lang.T("已保留") : Lang.T("保留"), "flag"))
        {
            if (ReplayLibrary.SetKeep(run.Path, !run.Keep))
            {
                run.Keep = !run.Keep;
                _replayRunsAt = float.NegativeInfinity;
            }
            else
            {
                Main.Mod.Logger.Warning($"回放：改不了 {run.Path} 的保留标记（文件读写失败）");
                overlay.Feedback.Show("replay", Lang.M("无法修改回放文件。"), true, Time.unscaledTime);
            }
        }

        var kept = Motion.Animate(Name("replay:keep:", run.Path), run.Keep ? 1 : 0, Motion.Feedback);
        if (kept > 0.01f)
        {
            Fill(keep, With(_ui.Hue, 0.1f * kept), 8);
            Stroke(keep, With(_ui.Hue, 0.6f * kept), 1, 8);
        }

        _ui.Mark("replaydelete", delete);
        var confirming = _replayConfirm == run.Path && Time.unscaledTime < _replayConfirmUntil;
        if (_ui.Button("replayDelete", delete, confirming ? Lang.T("确认删除") : Lang.T("删除"), "trash", confirming ? ButtonKind.Danger : ButtonKind.Normal))
        {
            if (confirming)
            {
                DeleteRun(run, overlay);
            }
            else
            {
                _replayConfirm = run.Path;
                _replayConfirmUntil = Time.unscaledTime + 3f;
            }
        }

        if (confirming)
        {
            var left = Mathf.Clamp01((_replayConfirmUntil - Time.unscaledTime) / 3f);
            Fill(new Rect(delete.x + 8, delete.yMax - 4, (delete.width - 16) * left, 2), new Color(1f, 0.48f, 0.48f), 1);
        }

        if (_ui.Button("replayReveal", folder, string.Empty, "folder"))
        {
            Browser.Reveal(run.Path);
        }
    }

    /// <summary>删掉选中的这一局（马上删文件），中间一栏留一个收起的影子；选中改成它下面一局（没有就上面一局）。</summary>
    private void DeleteRun(ReplaySummary run, Overlay overlay)
    {
        _replayConfirm = string.Empty;
        var index = _replayShown.FindIndex(r => RunId(r) == RunId(run));
        var next = index + 1 < _replayShown.Count ? _replayShown[index + 1] : index > 0 ? _replayShown[index - 1] : null;
        if (!ReplayRecorder.Delete(run.Path, out var recycled))
        {
            overlay.Feedback.Show("replay", Lang.M("无法删除回放文件。"), true, Time.unscaledTime);
            return;
        }

        Main.Mod.Logger.Log($"回放：已删除 {run.Path}（{(recycled ? "移到回收站" : "直接删除")}）");
        _replayGhost = run;
        _replayGhostIndex = Math.Max(0, index);
        _replayGhostAt = Time.unscaledTime;
        _replayRun = next != null ? RunId(next) : string.Empty;
        _replayRunsAt = float.NegativeInfinity;
        overlay.Feedback.Show("replay", recycled ? Lang.M("已将回放移到回收站。") : Lang.M("已删除回放。"), false, Time.unscaledTime);
    }

    /// <summary>整段观看这一局所在的那一次游玩：从第一次尝试起连着播。其余同 <see cref="Watch"/>。</summary>
    private void WatchSession(ReplaySession session)
    {
        _watchSelection = (_replayLevel, _replayRun);
        Close();
        ReplayController.StartSession(session, fromWindow: true);
    }

    /// <summary>观看这一局：关掉窗口再从头开始（不在那一关时先载入那一关）。选中的关卡和这一局留着，退出回放回到回放库时还是它。</summary>
    private void Watch(ReplaySummary run)
    {
        _watchSelection = (_replayLevel, _replayRun);
        Close();
        if (run.Path.Length == 0)
        {
            ReplayController.StartRecording(ReplayRecorder.Last);
        }
        else
        {
            ReplayController.StartFile(run.Path);
        }
    }
}
