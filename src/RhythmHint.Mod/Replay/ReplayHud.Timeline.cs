using System;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>控制栏上的偏差曲线进度条：一局画一次成贴图（<see cref="ReplayTimelineImage"/>），每帧叠播放头、未播放部分变暗、悬停放大图。</summary>
internal sealed partial class ReplayHud
{
    /// <summary>悬停放大图前后各看几秒。</summary>
    private const double MagnifySpan = 3;

    private void DrawTimeline(Rect line, ReplayRecording recording, ReplayAnalysis analysis, double now, double length)
    {
        var start = ReplayTimelineImage.StartOf(recording);
        EnsureTimeline(recording, analysis, start, length, line);
        WindowSkin.Fill(line, new Color(0, 0, 0, 0.25f), S(12));
        if (_timeline != null)
        {
            GUI.DrawTexture(line, _timeline, ScaleMode.StretchToFill, true, 0, WindowSkin.Fade(Color.white), 0, S(12));
        }

        float X(double t) => line.x + (float)(Math.Max(0, Math.Min(1, (t - start) / (length - start))) * line.width);
        var px = X(now);
        var end = X(recording.EndT);
        if (end > px)
        {
            WindowSkin.Fill(new Rect(px, line.y, end - px, line.height), new Color(0, 0, 0, 0.35f));
        }

        if (recording.Result.StartsWith("died", StringComparison.Ordinal))
        {
            // 红线标死亡时刻（2026-12-14 用户），播放头之后的部分已压暗
            WindowSkin.Fill(new Rect(end - S(1), line.y - S(2), S(2), line.height + S(4)), DeathColor);
        }

        Text(new Rect(line.x + S(8), line.y + S(2), S(60), S(14)), Lang.T("偏快"), Font(9), Text3);
        Text(new Rect(line.x + S(8), line.yMax - S(16), S(60), S(14)), Lang.T("偏慢"), Font(9), Text3);

        // 拖动、点击跳转：按下开始拖，松开时跳过去（游戏不支持中途换位置，每次跳转都要重开，拖动过程中只显示放大图）
        var e = Event.current;
        var hover = _interactive && (line.Contains(e.mousePosition) || _dragging);
        if (_interactive && e.type == EventType.MouseDown && e.button == 0 && line.Contains(e.mousePosition))
        {
            _dragging = true;
            e.Use();
        }
        else if (e.rawType == EventType.MouseUp && _dragging)
        {
            _dragging = false;
            var target = TimeAt(line, e.mousePosition.x, start, length);
            if (_interactive && target < recording.EndT)
            {
                ReplayPlayer.SeekTo(target);
            }

            e.Use();
        }

        _hoverTime = hover ? TimeAt(line, e.mousePosition.x, start, length) : null;
        if (_hoverTime is double hoverTime)
        {
            WindowSkin.Fill(new Rect(X(hoverTime) - S(1), line.y + S(4), S(2), line.height - S(8)), new Color(1, 1, 1, 0.45f));
        }

        // 播放头
        WindowSkin.Fill(new Rect(px - S(1.5f), line.y + S(2), S(3), line.height - S(4)), Color.white, S(1.5f));
        WindowSkin.Glow(new Rect(px - S(12), line.y - S(8), S(24), S(24)), new Color(Brand.r, Brand.g, Brand.b, 0.9f));
        WindowSkin.Circle(new Vector2(px, line.y + S(4)), S(hover ? 7 : 5.5f), Color.white);

        // 放大图留到最后画（ReplayHud.Draw），盖在按键面板、右侧卡片上面（2026-12-14 用户：放大图被按键面板挡住）
        _magnifierAt = _hoverTime is double t ? (line, t, X(t)) : null;
    }

    /// <summary>这一帧要画的悬停放大图：进度条的位置、悬停的时间和它在进度条上的横坐标。</summary>
    private (Rect Line, double T, float X)? _magnifierAt;

    private static double TimeAt(Rect line, float x, double start, double length) => start + (Math.Max(0, Math.Min(1, (x - line.x) / line.width)) * (length - start));

    /// <summary>进度条贴图的高度（像素），画进控制栏时拉伸。</summary>
    private const int TimelineHeight = 128;

    /// <summary>
    /// 贴图按屏幕宽度画、高度固定，画进控制栏时拉伸；只在换了一局、屏幕尺寸变了时重画。原来按控制栏的实际宽度画，
    /// 开局、跳转时提示面板滑进来，控制栏每帧变宽变窄，贴图每帧重画一遍（每帧约 3 MB、20 多毫秒，2026-12-09 帧记录）。
    /// </summary>
    private void EnsureTimeline(ReplayRecording recording, ReplayAnalysis analysis, double start, double length, Rect line)
    {
        var width = Mathf.Clamp(Screen.width, 512, 4096);
        const int height = TimelineHeight;
        if (_timeline != null && ReferenceEquals(_timelineFor, recording) && _timelineWidth == width && _timeline.height == height)
        {
            return;
        }

        if (_timeline != null)
        {
            Destroy(_timeline);
        }

        var pixels = ReplayTimelineImage.Render(analysis, length, width, height, start);
        _timeline = new Texture2D(width, height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        _timeline.LoadRawTextureData(pixels);
        _timeline.Apply(false, true);
        _timelineFor = recording;
        _timelineWidth = width;
    }

    /// <summary>悬停时浮出前后 <see cref="MagnifySpan"/> 秒的每一下：时间、砖号、不完美几下、平均偏差。</summary>
    /// <param name="at">悬停处在进度条上的横坐标：放大图正好浮在鼠标上方（2026-12-14 用户：原来按整首歌长算位置，从检查点开始的局卡在右半边；挡住上面的按键面板没关系）。</param>
    private void DrawMagnifier(Rect line, ReplayAnalysis analysis, ReplayRecording recording, double t, float at)
    {
        var w = S(316);
        var h = S(150);
        var x = Mathf.Clamp(at - (w / 2), S(12), Screen.width - w - S(12));
        var r = new Rect(x, line.y - S(26) - h, w, h);
        WindowSkin.Fill(r, Surface2, S(14));

        var from = t - MagnifySpan;
        var to = t + MagnifySpan;
        var presses = analysis.Presses;
        var last = analysis.LastAt(t);
        while (last >= 0 && (!presses[last].Advanced || presses[last].T > t)) last--;
        var near = last < 0 ? null : presses[last];
        Text(new Rect(r.x + S(14), r.y + S(10), S(120), S(18)), Clock(t), Font(13), Text1, WindowSkin.Face.Display, true);
        var right = t > recording.EndT ? Lang.T("尚未到达此处") : near != null ? Lang.T("第 {0} 块", near.Floor) : Lang.T("开始之前");
        Text(new Rect(r.x + S(14), r.y + S(10), w - S(28), S(18)), right, Font(12), Text2, anchor: TextAnchor.MiddleRight);

        var plot = new Rect(r.x + S(14), r.y + S(36), w - S(28), S(84) - S(4));
        var mid = plot.center.y;
        float Y(double ms) => mid + (float)(Math.Max(-85, Math.Min(85, ms)) / 85 * (plot.height / 2));
        WindowSkin.Fill(new Rect(plot.x, Y(-17), plot.width, Y(17) - Y(-17)), new Color(1, 1, 1, 0.05f), S(4));
        WindowSkin.Fill(new Rect(plot.x, mid - S(0.5f), plot.width, S(1)), new Color(1, 1, 1, 0.2f));
        WindowSkin.Fill(new Rect(plot.center.x - S(0.5f), plot.y, S(1), plot.height), new Color(1, 1, 1, 0.4f));
        Text(new Rect(plot.x + S(2), plot.y, S(60), S(12)), Lang.T("偏快"), Font(8.5f), Text3);
        Text(new Rect(plot.x + S(2), plot.yMax - S(12), S(60), S(12)), Lang.T("偏慢"), Font(8.5f), Text3);
        var bad = 0;
        var ghosts = 0;
        double sum = 0;
        var count = 0;
        // LastAt 带时间容差。左端可能有多下同刻按键，逐个退回到第一个。
        var first = analysis.LastAt(from);
        while (first >= 0 && presses[first].T >= from) first--;
        for (var i = first + 1; i < presses.Count && presses[i].T <= to; i++)
        {
            var press = presses[i];

            var px = plot.x + (float)((press.T - from) / (to - from) * plot.width);
            var color = GameJudgments.Color(press.Judgment);
            if (press.Ghost)
            {
                ghosts++;
                WindowSkin.Stroke(new Rect(px - S(3), Y(press.Ms) - S(3), S(6), S(6)), Color.white, S(1.2f), S(3));
                continue;
            }

            if (press.Severity >= 1)
            {
                bad++;
            }

            if (press.Timed && Math.Abs(press.Ms) <= ReplayAnalysis.StatRange)
            {
                sum += press.Ms;
                count++;
            }

            WindowSkin.Circle(new Vector2(px, Y(press.Ms)), S(press.Severity >= 2 ? 3.6f : 2.6f), color);
        }

        if (recording.Result.StartsWith("died", StringComparison.Ordinal) && recording.EndT >= from && recording.EndT <= to)
        {
            var dx = plot.x + (float)((recording.EndT - from) / (to - from) * plot.width);
            WindowSkin.Fill(new Rect(dx - S(1), plot.y, S(2), plot.height), new Color(1, 0.16f, 0.16f));
        }

        var left = count + ghosts == 0 ? Lang.T("此段没有按键") : ghosts > 0 ? Lang.T("不完美 {0} 下　未命中砖 {1} 下", bad, ghosts) : Lang.T("不完美 {0} 下", bad);
        Text(new Rect(r.x + S(14), r.yMax - S(26), w - S(28), S(18)), left, Font(11.5f), Text2);
        if (count > 0)
        {
            Text(new Rect(r.x + S(14), r.yMax - S(26), w - S(28), S(18)), Lang.T("平均 {0} 毫秒", Signed(sum / count, 1)), Font(11.5f), Text2, anchor: TextAnchor.MiddleRight);
        }
    }

    /// <summary>带正负号的数（0 写成 ±0）。</summary>
    private static string Signed(double value, int decimals)
    {
        var rounded = Math.Round(value, decimals);
        var text = Math.Abs(rounded).ToString(decimals > 0 ? "0." + new string('0', decimals) : "0", System.Globalization.CultureInfo.InvariantCulture);
        return rounded > 0 ? "+" + text : rounded < 0 ? "−" + text : "±" + text;
    }
}
