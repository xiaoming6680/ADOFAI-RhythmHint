using System;
using System.Collections.Generic;
using System.Globalization;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 右侧常驻卡片（这一下、整局偏差分布、统计）和播完时的本局总结。
/// 「这一下」播放中停在最近一处不完美上（6 秒内全部完美时写「这一段全部完美」），暂停后才切换成当前这一下：播放时不能飞速变化（2026-12-09 定的第四版）。
/// 只列这一下用到的键，每个键一格、最多 4 格，按几个键都一样（2026-12-09 用户：玩家可能按很多键）。
/// </summary>
internal sealed partial class ReplayHud
{
    private const int HistogramBins = 31;

    /// <summary>右侧卡片离游戏画面顶边多远（回放标题并进了底部控制栏，顶上不再有提示条）。</summary>
    private float CardTop => S(20);

    private const double HistogramRange = 60;
    private ReplayAnalysis? _histogramFor, _groupFor;
    private int[] _histogram = Array.Empty<int>();
    private int _groupIndex;
    private IReadOnlyList<ReplayPress> _group = Array.Empty<ReplayPress>();

    private Rect CardRect(Rect area, ReplayAnalysis analysis)
    {
        var width = S(304);
        var height = CardHeight(HitsHeight(CurrentGroup(analysis).Count));
        // 放在顶部提示条下面，不盖住它（2026-12-09 截图）；游戏画面矮（太鼓条占了上下一条）时往上让，不压底部控制栏
        var y = Mathf.Max(area.y + S(20), Mathf.Min(area.y + CardTop, BarRect(area).y - S(12) - height));
        return new Rect(area.xMax - S(20) - width, y, width, height);
    }

    /// <summary>卡片上「这一下」的那几下：暂停时是当前这一下，播放时是最近一处不完美。</summary>
    private IReadOnlyList<ReplayPress> CurrentGroup(ReplayAnalysis analysis)
    {
        var now = _displayTime;
        var index = _displayPaused || _displayEnded ? analysis.LastAt(now) : analysis.LatestImperfect(now);
        if (!ReferenceEquals(_groupFor, analysis) || _groupIndex != index)
        {
            _group = analysis.GroupAt(index);
            _groupIndex = index;
            _groupFor = analysis;
        }
        return _group;
    }

    /// <summary>
    /// 右侧卡片做成抽屉（2026-12-09 用户：收回按钮的位置不好，收回时没有过渡动画）：卡片左边外侧、和标题行中线对齐处有一个圆形把手，
    /// 点它（或按 Tab）卡片往右滑出游戏画面，把手跟着滑到画面右边缘停住；再点滑回来。把手跟着卡片走，不盖卡片里的字
    /// （原来的收起钮在标题行右上角，压着「第 N 块」那一行），收起后也只剩这一个把手。
    /// 把手和卡片之间留 6 像素空隙、自己一个圆（同一天用户：原来一半压在卡片圆角下、看着叠在卡片上），收起后停在画面右边缘也是同样的样子。
    /// 滑出的部分按游戏画面右边缘裁掉，不压到右边的下落面板上。
    /// </summary>
    private void DrawDrawer(Rect area, ReplayAnalysis analysis, double now)
    {
        var open = CardPosition;
        var full = CardRect(area, analysis);
        var card = new Rect(full.x + ((1 - open) * (area.xMax - full.x)), full.y, full.width, full.height);
        var size = HandleSize;
        var handle = new Rect(card.x - S(6) - size, card.y + S(16) + S(11) - (size / 2), size, size); // 和「这一下」那行标题的中线对齐
        var shield = open > 0.002f ? Rect.MinMaxRect(handle.x, Mathf.Min(handle.y, card.y), Mathf.Min(card.xMax, area.xMax), card.yMax) : handle;
        _cardShield?.Cover(_interactive ? shield : null);

        // 裁剪框从屏幕左上角起，坐标不变，只把游戏画面右边缘以外的部分裁掉
        GUI.BeginClip(new Rect(0, 0, area.xMax, Screen.height));
        try
        {
            var hover = Hover(handle);
            WindowSkin.Circle(handle.center, size / 2, hover ? Surface2 : Surface);
            WindowSkin.Icon(handle.center, S(14), "next", hover ? Text1 : Text2, 180 * (1 - open));
            if (hover)
            {
                var dwell = KeyDwell("card"); // 快捷键悬停半秒后才提示（2026-12-14 用户：界面上尽量不要显示快捷键）
                if (dwell > 0)
                {
                    Tip(handle, "Tab", true, dwell);
                }
            }

            if (Clicked(handle))
            {
                _cardOpen = !_cardOpen;
            }

            if (open > 0.002f)
            {
                if (Motion.Reduced)
                {
                    WindowSkin.Alpha *= _drawer.Opacity;
                }

                DrawCard(card, analysis, now);
            }
        }
        finally
        {
            GUI.EndClip();
        }
    }

    /// <summary>把手（圆）的直径。</summary>
    private float HandleSize => S(28);

    /// <summary>
    /// 卡片（2026-12-09 用户：观感有些不好，没说哪里；对照设置窗口的卡片改了这几处）：
    /// 三段（这一下、整局偏差分布、统计）标题同一种字号和颜色，右边灰字写补充，段与段之间一道细线；
    /// 这一下的每个键一行（原来 1 格一整行、2 格并排、3 格空一角）：键帽、偏差数字加「毫秒」（字底对齐）、右边判定色的小胶囊，
    /// 快慢及更差的行左边一道判定色竖条；行数变化时卡片高度渐变；四边留白统一 16。
    /// </summary>
    private void DrawCard(Rect card, ReplayAnalysis analysis, double now)
    {
        // 不画阴影：阴影贴图是方的，圆角外面会露出一块深色方底（2026-12-09 用户：这个卡片的印很怪）
        WindowSkin.Fill(card, Surface, S(18));
        WindowSkin.Stroke(card, new Color(1, 1, 1, 0.07f), 1, S(18)); // 2026-12-14 外观升级：同设置窗口的玻璃底，一道很淡的白边
        WindowSkin.Fill(new Rect(card.x + S(18), card.y, card.width - S(36), 1), new Color(1, 1, 1, 0.06f));
        var x = card.x + S(16);
        var w = card.width - S(32);
        var y = card.y + S(16);

        // 这一下
        var paused = _displayPaused;
        var group = CurrentGroup(analysis);
        string? where = null;
        if (group.Count > 0)
        {
            var floors = new List<int>();
            foreach (var press in group)
            {
                if (press.Advanced && !floors.Contains(press.Floor))
                {
                    floors.Add(press.Floor);
                }
            }

            where = (floors.Count == 0 ? Lang.T("未打中砖") : floors.Count == 1 ? Lang.T("第 {0} 块", floors[0]) : Lang.T("第 {0}–{1} 块", floors[0], floors[floors.Count - 1]))
                + Gap + Clock(group[0].T);
        }

        SectionHeader(new Rect(x, y, w, S(22)), paused ? Lang.T("这一下") : Lang.T("最近一处不完美"), where);
        y += S(22) + S(10);
        var hits = HitsHeight(group.Count);
        if (group.Count == 0)
        {
            Text(new Rect(x, y, w, S(30)), paused ? Lang.T("尚未开始") : Lang.T("此段全部完美"), Font(12), Text3);
        }
        else
        {
            for (var i = 0; i < group.Count; i++)
            {
                PressRow(new Rect(x, y + (i * (PressRowHeight + PressRowGap)), w, PressRowHeight), group[i]);
            }
        }

        y += hits + S(16);
        Divider(x, y - S(8), w);

        // 整局偏差分布
        var accuracy = _displayRecording!.Accuracy;
        var summary = accuracy > 0
            ? Lang.T("{0} 下　准确率 {1}", analysis.StatCount, (accuracy * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%")
            : Lang.T("{0} 下", analysis.StatCount);
        SectionHeader(new Rect(x, y, w, S(22)), Lang.T("整局偏差分布"), summary);
        y += S(22) + S(8);
        DrawHistogram(new Rect(x, y, w, S(64)), analysis);
        y += S(64) + S(6);
        Text(new Rect(x, y, w, S(14)), Lang.T("偏快 {0}", HistogramRange), Font(10.5f), Text3);
        Text(new Rect(x, y, w, S(14)), "0", Font(10.5f), Text3, anchor: TextAnchor.MiddleCenter);
        Text(new Rect(x, y, w, S(14)), Lang.T("偏慢 {0}", HistogramRange), Font(10.5f), Text3, anchor: TextAnchor.MiddleRight);
        y += S(14) + S(16);
        Divider(x, y - S(8), w);

        // 统计
        StatRow(ref y, x, w, Lang.T("平均偏差"), Lang.T("{0} 毫秒", Signed(analysis.Mean, 1)), Math.Abs(analysis.Mean) >= 3 ? new Color(1, 0.61f, 0.45f) : Text1);
        StatRow(ref y, x, w, Lang.T("稳定度"), Lang.T("±{0} 毫秒", analysis.Spread.ToString("0.0", CultureInfo.InvariantCulture)), Text1);
        var offset = analysis.SuggestedOffset;
        StatRow(ref y, x, w, Lang.T("建议输入偏移"), offset > 0 ? Lang.T("增加 {0} 毫秒", offset) : offset < 0 ? Lang.T("减少 {0} 毫秒", -offset) : Lang.T("无需调整"), offset != 0 ? Accent2 : Text2);
        var worst = analysis.WorstKey;
        StatRow(ref y, x, w, Lang.T("最需要注意的键"), worst == null || Math.Abs(worst.Mean) < 3 ? Lang.T("无") :
            worst.Mean > 0 ? Lang.T("{0} 键，平均偏慢 {1} 毫秒", worst.Key, Math.Abs(worst.Mean).ToString("0.0", CultureInfo.InvariantCulture))
                : Lang.T("{0} 键，平均偏快 {1} 毫秒", worst.Key, Math.Abs(worst.Mean).ToString("0.0", CultureInfo.InvariantCulture)), Text1);
    }

    private float PressRowHeight => S(34);

    private float PressRowGap => S(6);

    /// <summary>「这一下」那几行占多高（没有时一行提示字）；行数变化时渐变，卡片不跳。</summary>
    private float HitsHeight(int count) => Motion.Animate("replay:cardhits", count <= 0 ? S(30) : (count * PressRowHeight) + ((count - 1) * PressRowGap), Motion.Feedback);

    private float CardHeight(float hits) =>
        S(16) + S(22) + S(10) + hits + S(16) + S(22) + S(8) + S(64) + S(6) + S(14) + S(16) + (S(24) * 4) + S(10);

    /// <summary>一段的标题：左边标题（同一种字号、颜色），右边灰字补充（放不下时截短）。</summary>
    private void SectionHeader(Rect r, string title, string? info)
    {
        var size = Font(12.5f);
        var tw = MeasureText(title, size, WindowSkin.Face.Display, true).x;
        Text(new Rect(r.x, r.y, tw + S(4), r.height), title, size, Text1, WindowSkin.Face.Display, true);
        if (!string.IsNullOrEmpty(info))
        {
            var room = r.width - tw - S(12);
            Text(new Rect(r.xMax - room, r.y, room, r.height), Fit(info!, Font(11), room), Font(11), Text3, anchor: TextAnchor.MiddleRight);
        }
    }

    private void Divider(float x, float y, float w) => WindowSkin.Fill(new Rect(x, y, w, 1), new Color(1, 1, 1, 0.06f));

    /// <summary>
    /// 「这一下」的一个键一行：键帽、偏差数字和「毫秒」（字底对齐）、右边判定色的小胶囊；快慢及更差、没打中砖的行左边一道判定色竖条。
    /// </summary>
    private void PressRow(Rect r, ReplayPress press)
    {
        var color = GameJudgments.Color(press.Judgment);
        WindowSkin.Fill(r, Tint, S(9));
        if (press.Severity >= 2 || press.Ghost)
        {
            WindowSkin.Fill(new Rect(r.x, r.y + S(7), S(3), r.height - S(14)), color, S(1.5f));
        }

        var key = press.Key.Length > 0 ? press.Key : "—"; // 不死模式下的漏按没有按键
        var capSize = Font(12);
        var capW = Mathf.Max(S(26), MeasureText(key, capSize, WindowSkin.Face.Mono, true).x + S(12));
        var cap = new Rect(r.x + S(10), r.center.y - S(11), capW, S(22));
        WindowSkin.Fill(cap, Surface2, S(6));
        Text(cap, key, capSize, Text1, WindowSkin.Face.Mono, true, TextAnchor.MiddleCenter);

        var judgment = press.Ghost ? Lang.T("未命中砖") : GameJudgments.Text(press.Judgment);
        var pillSize = Font(11.5f);
        var pillW = MeasureText(judgment, pillSize).x + S(16);
        var pill = new Rect(r.xMax - S(8) - pillW, r.center.y - S(10), pillW, S(20));
        WindowSkin.Fill(pill, new Color(color.r, color.g, color.b, 0.16f), S(10));
        Text(pill, judgment, pillSize, color, anchor: TextAnchor.MiddleCenter);

        if (press.Key.Length == 0)
        {
            return; // 不死模式下的漏按：没有按下，不写偏差（它只是星球越过砖的时刻）
        }

        // 数字和「毫秒」字形的下边对齐，两者合起来按字形实际高度在行里居中
        var value = Signed(press.Ms, 0);
        var valueSize = Font(18);
        var unit = Lang.T("毫秒");
        var unitSize = Font(10.5f);
        var valueH = InkHeight(value, valueSize, WindowSkin.Face.Display, true);
        var unitH = InkHeight(unit, unitSize, WindowSkin.Face.Body, false);
        var bottom = r.center.y + (Mathf.Max(valueH, unitH) / 2);
        var box = S(30);
        var valueW = MeasureText(value, valueSize, WindowSkin.Face.Display, true).x + S(2);
        var valueX = cap.xMax + S(10);
        Text(new Rect(valueX, bottom - (valueH / 2) - (box / 2), valueW, box), value, valueSize, color, WindowSkin.Face.Display, true);
        Text(new Rect(valueX + valueW + S(3), bottom - (unitH / 2) - (box / 2), S(44), box), unit, unitSize, Text3);
    }

    /// <summary>这段字的字形有多高（像素），<see cref="Text"/> 画出来在框里上下居中。</summary>
    private static float InkHeight(string text, int size, WindowSkin.Face face, bool bold)
    {
        var span = TextInk.Span(face, bold, size, text);
        return span.y - span.x;
    }

    private void DrawHistogram(Rect r, ReplayAnalysis analysis)
    {
        if (!ReferenceEquals(_histogramFor, analysis))
        {
            _histogram = analysis.Histogram(HistogramBins, HistogramRange);
            _histogramFor = analysis;
        }
        var bins = _histogram;
        var max = 1;
        foreach (var n in bins)
        {
            max = Math.Max(max, n);
        }

        var bw = r.width / HistogramBins;
        for (var i = 0; i < HistogramBins; i++)
        {
            if (bins[i] == 0)
            {
                continue;
            }

            var center = -HistogramRange + ((i + 0.5) * (2 * HistogramRange / HistogramBins));
            var judgment = Math.Abs(center) <= 17 ? Judgment.Perfect : Math.Abs(center) <= 38 ? Judgment.EarlyPerfect : Math.Abs(center) <= 58 ? Judgment.VeryEarly : Judgment.TooEarly;
            var h = Mathf.Max(S(3), Mathf.Sqrt(bins[i] / (float)max) * r.height);
            WindowSkin.Fill(new Rect(r.x + (i * bw) + S(1.5f), r.yMax - h, bw - S(3), h), WindowSkin.With(GameJudgments.Color(judgment), 0.9f), S(2.5f));
        }

        WindowSkin.Fill(new Rect(r.center.x - S(0.5f), r.y, S(1), r.height), new Color(1, 1, 1, 0.3f));
    }

    private void StatRow(ref float y, float x, float w, string label, string value, Color color)
    {
        Text(new Rect(x, y, w, S(20)), label, Font(12), Text2);
        Text(new Rect(x, y, w, S(20)), value, Font(12), color, WindowSkin.Face.Display, true, TextAnchor.MiddleRight);
        y += S(24);
    }

    // ---------------- 本局总结 ----------------

    // 总结留在游戏画面内，适应两侧下落面板。宽度不足时先换行操作区，再整体缩小。
    private void DrawSummary(Rect area, ReplayRecording recording, ReplayAnalysis analysis)
    {
        var scale = _s;
        try
        {
            var bottom = BarRect(area).y - S(16);
            _s = Mathf.Min(scale, Mathf.Min(area.width / 764f, (bottom - area.y) / 600f));
            if (_s > 0) SummaryPanel(area, bottom, recording, analysis);
        }
        finally
        {
            _s = scale;
        }
    }

    private void SummaryPanel(Rect area, float bottom, ReplayRecording recording, ReplayAnalysis analysis)
    {
        var queue = _displayQueue;
        var up = Mathf.Clamp01(SummaryEase((Time.unscaledTime - _summarySince - 0.08f) / 0.64f));
        var interrupted = ReplayPlayer.Interrupted;
        var died = interrupted || recording.Result.StartsWith("died", StringComparison.Ordinal);
        var endFloor = interrupted ? ReplayPlayer.EndFloor : recording.EndFloor;
        var endTime = interrupted ? ReplayPlayer.EndTime : recording.EndT;
        var title = interrupted ? Lang.T("重演中断于第 {0} 块", endFloor)
            : died ? Lang.T("死亡于第 {0} 块", endFloor) : recording.Result == "won" ? Lang.T("已通关") : Lang.T("回放结束");
        var progress = recording.FloorCount > 0 ? Mathf.Clamp01(endFloor / (float)Math.Max(1, recording.FloorCount - 1)) : 0;
        var reason = interrupted ? Lang.T("重演与录制不一致，游戏在录制中没有死亡的地方死亡。") : recording.Result switch
        {
            "died-overload" => Lang.T("按太快"),
            "died-multipress" => Lang.T("同时按下的键过多"),
            "died" => Lang.T("未在判定范围内按下"),
            _ => string.Empty,
        };

        var exit = Lang.T("退出回放");
        var restart = Lang.T("从头重看");
        var late = interrupted ? Lang.T("从中断前 10 秒重看") : died ? Lang.T("从死亡前 10 秒重看") : string.Empty;
        var next = queue == null ? "" : queue.HasNext ? Lang.T("播放下一次尝试")
            : queue.AutoAdvance ? Lang.T("整段重看") : Lang.T("从最早一次开始");
        var cw = S(652);
        var rowWidth = SummaryButtonWidth(exit) + SummaryButtonWidth(late) + SummaryButtonWidth(restart) + SummaryButtonWidth(next);
        var wrap = rowWidth + S(36) > cw;
        var h = S(484 + (queue == null ? 0 : 32) + (wrap ? 54 : 0));
        var w = cw + S(64);
        var r = new Rect(area.center.x - w / 2, Mathf.Min(area.center.y - h / 2 - S(18), bottom - h), w, h);
        var x = r.x + S(32);
        var right = x + cw;
        var y = r.y + S(30);
        WindowSkin.Alpha = Motion.SurfaceAlpha(_summary.Opacity);
        var inset = Motion.Reduced ? 0 : S(12) * (1 - _summary.Position);
        var surface = Rect.MinMaxRect(r.x + inset, r.y + inset / 2, r.xMax - inset, r.yMax - inset / 2);
        WindowSkin.Fill(surface, new Color(0.064f, 0.07f, 0.086f), S(26));
        WindowSkin.Alpha = _summary.Opacity;
        WindowSkin.Glow(new Rect(r.x + w * 0.46f, r.y - S(62), w * 0.6f, S(248)), WindowSkin.With(Brand, 0.14f));
        WindowSkin.Stroke(surface, new Color(1, 1, 1, 0.11f), S(1), S(26));

        var emblem = new Rect(x, y, S(54), S(54));
        var hue = interrupted ? WindowSkin.Warn : died ? WindowSkin.Rose : Brand;
        WindowSkin.Fill(emblem, WindowSkin.With(hue, 0.12f), S(17));
        WindowSkin.Icon(emblem.center, S(28), interrupted ? "alert" : died ? "flag" : recording.Result == "won" ? "medal" : "play", hue);
        var head = new Rect(emblem.xMax + S(16), emblem.y, cw - S(294), S(32));
        Text(head, title, Font(24), Text1, WindowSkin.Face.Display, true);
        var line = ReplayShelf.TitleOf(recording.DisplayTitle, recording.LevelPath);
        Text(new Rect(head.x, head.yMax, head.width, emblem.height - head.height), Fit(line, Font(14), head.width), Font(14), Text2);

        var hasAccuracy = !interrupted && recording.Accuracy > 0;
        var metric = hasAccuracy ? recording.Accuracy : progress;
        var value = (metric * up * 100).ToString(hasAccuracy ? "0.00" : "0.0", CultureInfo.InvariantCulture);
        var score = new Rect(right - S(209), emblem.y, S(209), S(38));
        Text(score, value + "%", Font(39), Brand2, WindowSkin.Face.Display, true, TextAnchor.MiddleRight);
        var caption = hasAccuracy ? Lang.T("准确率") : Lang.T("进度");
        Text(new Rect(score.x, score.yMax, score.width, emblem.height - score.height), caption, Font(13), Text2, anchor: TextAnchor.MiddleRight);
        y += S(76);
        var meta = hasAccuracy ? Lang.T("进度 {0}%", (progress * 100).ToString("0.0", CultureInfo.InvariantCulture)) + Gap + Clock(endTime) : Clock(endTime);
        var metaWidth = MeasureText(meta, Font(13)).x + S(8);
        Text(new Rect(x, y, metaWidth, S(20)), meta, Font(13), Text2);
        var reasonWidth = cw - metaWidth - S(12);
        Text(new Rect(right - reasonWidth, y, reasonWidth, S(20)), Fit(reason, Font(13), reasonWidth), Font(13), died ? hue : Text2, anchor: TextAnchor.MiddleRight);
        var track = new Rect(x, y + S(29), cw, S(5));
        WindowSkin.Fill(track, Tint2, S(2.5f));
        var pos = x + cw * progress * up;
        WindowSkin.Fill(new Rect(x, track.y, pos - x, track.height), Brand, S(2.5f));
        WindowSkin.Circle(new Vector2(pos, track.center.y), S(5), hue);
        if (queue != null)
        {
            y += S(32);
            WindowSkin.Icon(new Vector2(x + S(8), y + S(24)), S(15), "repeat", Brand2);
            Text(new Rect(x + S(24), y + S(13), cw - S(24), S(22)), SessionLine(queue), Font(13), Brand2);
        }

        y += S(60);
        var left = new Rect(x, y, S(355), S(226));
        var detail = new Rect(left.xMax + S(16), y, cw - left.width - S(16), left.height);
        WindowSkin.Glass(left, S(18));
        WindowSkin.Glass(detail, S(18));
        SummaryTiming(left, analysis);
        SummaryJudgments(detail, analysis, up);

        var by = r.yMax - S(72);
        var bx = right;
        if (queue != null)
        {
            bx = queue.HasNext
                ? SummaryButton(bx, by, next, "next", true, () => ReplayPlayer.GoAttempt(1))
                : SummaryButton(bx, by, next, "repeat", true, () => queue.Choose(queue.Next(-1)));
        }
        bx = SummaryButton(bx, by, restart, "refresh", queue == null, () => ReplayPlayer.SeekTo(0));
        if (wrap)
        {
            by -= S(54);
            bx = right;
        }
        if (late.Length > 0) SummaryButton(bx, by, late, "prev", false, () => ReplayPlayer.SeekTo(endTime - 10));
        SummaryButton(x + SummaryButtonWidth(exit), by, exit, "exit", false, ReplayPlayer.Exit, ghost: true);
        _cardShield?.Cover(_interactive ? r : null);
    }

    private void SummaryTiming(Rect r, ReplayAnalysis analysis)
    {
        var x = r.x + S(20);
        var w = r.width - S(40);
        Text(new Rect(x, r.y + S(14), w, S(24)), Lang.T("偏差分布"), Font(15), Text1, bold: true);
        var chart = new Rect(x, r.y + S(53), w, S(78));
        for (var i = 0; i <= 3; i++)
            WindowSkin.Fill(new Rect(x, chart.y + i * chart.height / 3, w, 1), Tint2);
        DrawHistogram(chart, analysis);
        var axis = new Rect(x, chart.yMax + S(6), w, S(17));
        Text(axis, Lang.T("偏快 {0}", HistogramRange), Font(11), Text2);
        Text(axis, "0", Font(11), Text2, anchor: TextAnchor.MiddleCenter);
        Text(axis, Lang.T("偏慢 {0}", HistogramRange), Font(11), Text2, anchor: TextAnchor.MiddleRight);
        Divider(x, r.y + S(165), w);
        var stat = new Rect(x, r.y + S(174), w / 2 - S(8), S(17));
        var average = analysis.StatCount > 0 ? Lang.T("{0} 毫秒", Signed(analysis.Mean, 1)) : "—";
        var spread = analysis.StatCount > 0 ? Lang.T("±{0} 毫秒", analysis.Spread.ToString("0.0", CultureInfo.InvariantCulture)) : "—";
        Text(stat, Lang.T("平均偏差"), Font(12), Text2);
        Text(new Rect(stat.x, stat.yMax, stat.width, S(24)), average, Font(16), Text1, WindowSkin.Face.Display, true);
        stat.x += w / 2 + S(8);
        Text(stat, Lang.T("稳定度"), Font(12), Text2);
        Text(new Rect(stat.x, stat.yMax, stat.width, S(24)), spread, Font(16), Text1, WindowSkin.Face.Display, true);
    }

    private void SummaryJudgments(Rect r, ReplayAnalysis analysis, float up)
    {
        // 判定名同游戏里飘的字（GameJudgments.Text：太快、太慢各合并两档），没打中砖的单独一行
        var rows = new (Judgment Color, int Count)[]
        {
            (Judgment.VeryEarly, Count(analysis, Judgment.TooEarly) - analysis.GhostCount + Count(analysis, Judgment.VeryEarly)),
            (Judgment.EarlyPerfect, Count(analysis, Judgment.EarlyPerfect)),
            (Judgment.Perfect, Count(analysis, Judgment.Perfect)),
            (Judgment.LatePerfect, Count(analysis, Judgment.LatePerfect)),
            (Judgment.VeryLate, Count(analysis, Judgment.VeryLate) + Count(analysis, Judgment.TooLate)),
            (Judgment.Miss, Count(analysis, Judgment.Miss)),
        };
        var x = r.x + S(19);
        var w = r.width - S(38);
        Text(new Rect(x, r.y + S(14), w, S(24)), Lang.T("判定统计"), Font(15), Text1, bold: true);
        var cy = r.y + S(47);
        var track = new Rect(x + w * 0.51f, cy, w * 0.28f, S(4));
        for (var i = 0; i <= rows.Length; i++)
        {
            var ghost = i == rows.Length;
            var color = ghost ? Text2 : GameJudgments.Color(rows[i].Color);
            var count = ghost ? analysis.GhostCount : Math.Max(0, rows[i].Count);
            var label = ghost ? Lang.T("未命中砖") : GameJudgments.Text(rows[i].Color);
            if (ghost) WindowSkin.Stroke(new Rect(x, cy + S(6), S(8), S(8)), color, S(1.4f), S(4));
            else WindowSkin.Circle(new Vector2(x + S(4), cy + S(10)), S(3.5f), color);
            Text(new Rect(x + S(15), cy, track.x - x - S(18), S(20)), label, Font(13), Text2);
            track.y = cy + S(8);
            WindowSkin.Fill(track, Tint2, S(2));
            var length = track.width * up * count / Math.Max(1, analysis.Presses.Count);
            if (length > 0) WindowSkin.Fill(new Rect(track.x, track.y, Mathf.Max(S(3), length), track.height), color, S(2));
            Text(new Rect(x, cy, w, S(20)), Mathf.RoundToInt(count * up).ToString(CultureInfo.InvariantCulture), Font(14), count == 0 ? Text3 : Text1, WindowSkin.Face.Mono, true, TextAnchor.MiddleRight);
            cy += S(24);
        }
    }

    /// <summary>总结面板的缓动：先快后慢（精简动效时直接到位）。</summary>
    private static float SummaryEase(float t) => Motion.Reduced ? 1 : Motion.SpringEase(t);

    private static int Count(ReplayAnalysis analysis, Judgment judgment) => analysis.Counts.TryGetValue(judgment, out var n) ? n : 0;

    private float SummaryButtonWidth(string text) => text.Length == 0 ? 0 : MeasureText(text, Font(14), WindowSkin.Face.Body, true).x + S(54);

    private float SummaryButton(float right, float y, string text, string icon, bool primary, Action action, bool ghost = false)
    {
        var w = SummaryButtonWidth(text);
        var r = new Rect(right - w, y, w, S(44));
        var hover = Hover(r);
        if (primary)
        {
            WindowSkin.Glow(new Rect(r.x - S(8), r.y - S(4), r.width + S(16), r.height + S(12)), WindowSkin.With(Brand, 0.3f));
            WindowSkin.Fill(r, hover ? Brand2 : Brand, S(12));
        }
        else if (!ghost) WindowSkin.Glass(r, S(12), hover ? 1 : 0);
        else if (hover) WindowSkin.Fill(r, Tint2, S(12));

        var ink = primary ? BrandInk : ghost && !hover ? Text2 : Text1;
        var labelWidth = MeasureText(text, Font(14), WindowSkin.Face.Body, primary).x;
        var start = r.center.x - (labelWidth + S(23)) / 2;
        WindowSkin.Icon(new Vector2(start + S(8), r.center.y), S(16), icon, ink);
        Text(new Rect(start + S(23), y, labelWidth, r.height), text, Font(14), ink, bold: primary, anchor: TextAnchor.MiddleCenter);
        if (Clicked(r)) action();
        return r.x - S(10);
    }
}
