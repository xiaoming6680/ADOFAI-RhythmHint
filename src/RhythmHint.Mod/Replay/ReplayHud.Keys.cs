using System;
using System.Collections.Generic;
using System.Globalization;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 回放的按键面板（2026-12-14 用户看过示意页「回放改进示意」后定）。
/// 按键面板贴在控制栏上方：本局按过的每个键一行（<see cref="ReplayKeyRows"/>），横向时间轴，橙线是现在、靠左，后面的按键从右往左走到橙线；
/// 每一下画成一段，长短是按住多久，颜色是游戏判定，没有让星球前进的（未命中砖）画空心；行尾是按了几下和平均偏差。
/// 仿 DeathReplay 显示实际按的每个键，但样子不同（横着排、颜色表示判定、不写字、不用绑定），也不和提示的键对照。
/// 开关在控制栏右边那组图标里（设置 ShowReplayKeys，下次回放沿用）。
/// </summary>
internal sealed partial class ReplayHud
{
    /// <summary>按键面板最多几行（键太多时留按得最多的）。</summary>
    private const int MaxKeyRows = 16;

    /// <summary>
    /// 现在线左边（已按过的）显示几秒、右边几秒。现在线靠左（2026-12-14 用户：按键的判定线应该靠左），
    /// 像太鼓条那样后面的按键从右边走过来，左边只留一小段刚按过的。
    /// </summary>
    private const double KeysPast = 0.35;
    private const double KeysAhead = 2.65;

    /// <summary>每个键一行的高度（按 _s 缩放前）。</summary>
    private const float KeyRowHeight = 15;

    /// <summary>死亡时刻的红线（按键面板和进度条）。</summary>
    private static readonly Color DeathColor = new(0.94f, 0.36f, 0.36f);

    /// <summary>平均偏快时的蓝色（偏慢用橙色 Accent2）。</summary>
    private static readonly Color EarlyColor = new(0.44f, 0.72f, 0.93f);

    /// <summary>钉住的程度（0–1，切换时缓动）：1 时常驻、控制栏收起后滑到它的位置。</summary>
    private static float KeysPinned => Motion.Animate("replay:keys:pin", Main.Settings.PinReplayKeys ? 1 : 0, Motion.Feedback);

    private ReplayRecording? _keyRowsFor;
    private IReadOnlyList<ReplayKeyRow> _keyRows = Array.Empty<ReplayKeyRow>();

    private IReadOnlyList<ReplayKeyRow> KeyRows(ReplayRecording recording)
    {
        if (!ReferenceEquals(_keyRowsFor, recording))
        {
            _keyRowsFor = recording;
            _keyRows = ReplayKeyRows.Build(recording, MaxKeyRows);
        }

        return _keyRows;
    }

    /// <summary>
    /// 按键面板的位置：贴在控制栏上方，右边让开右侧卡片（卡片收起时伸到控制栏右端）；控制栏收起时滑下去占它的位置（底边对齐控制栏底边）。
    /// 没有按键或关着时为 null。
    /// </summary>
    private Rect? KeyPanelRect(Rect area, Rect bar, ReplayRecording recording, ReplayAnalysis analysis)
    {
        var show = _keyPanel.Opacity;
        if (show <= 0.01f) return null;
        var rows = KeyRows(recording).Count;
        if (rows == 0)
        {
            return null;
        }

        var height = S(34) + (rows * S(KeyRowHeight)) + S(10);
        var open = CardPosition;
        var right = Mathf.Lerp(bar.xMax, CardRect(area, analysis).x - S(14) - HandleSize, open);
        var lift = Motion.Move((1 - _keyPanel.Position) * S(8));
        var move = Motion.Reduced ? (_shown < 0.5f ? 1 : 0) : 1 - _controls.Position;
        var y = Mathf.Lerp(bar.y - S(10) - height, bar.yMax - height, KeysPinned * move);
        return new Rect(bar.x, y + lift, Mathf.Max(S(200), right - bar.x), height);
    }

    private void DrawKeyPanel(Rect r, ReplayRecording recording, double now)
    {
        var rows = KeyRows(recording);
        var alpha = _keyPanel.Opacity;
        var saved = WindowSkin.Alpha;
        WindowSkin.Alpha = saved * alpha;
        try
        {
            WindowSkin.Fill(r, Surface, S(18));

            var labelW = S(70);
            var statW = S(84);
            var rowH = S(KeyRowHeight);
            var plot = new Rect(r.x + S(16) + labelW + S(10), r.y + S(34), r.width - S(32) - labelW - statW - S(20), rows.Count * rowH);

            // 顶上一行：标题、图例（紧跟标题，放不下的项不画，悬停一段时也看得到判定），右边是行尾那一列的标题
            // （2026-12-14 用户截图：原来图例从右往左排，卡片变窄时压在标题上）
            var title = Lang.T("按键");
            var titleSize = Font(13);
            var tw = MeasureText(title, titleSize, WindowSkin.Face.Body, true).x;
            Text(new Rect(r.x + S(16), r.y + S(8), tw + S(4), S(20)), title, titleSize, Text1, bold: true);
            // 右上角的钉子（2026-12-14 用户）：钉住时常驻，没钉住时跟着控制栏淡出；列标题让开它
            var pin = new Rect(r.xMax - S(10) - S(24), r.y + S(6), S(24), S(24));
            PinButton(pin);
            var stats = new Rect(plot.xMax + S(10), r.y + S(8), pin.x - S(6) - plot.xMax - S(10), S(20));
            var statsTitle = Lang.T("平均偏差");
            Text(stats, statsTitle, Font(10.5f), Text3, anchor: TextAnchor.MiddleRight);
            if (_interactive && stats.Contains(Event.current.mousePosition))
            {
                Tip(stats, Lang.T("平均偏差：负数偏快，正数偏慢"), false);
            }

            DrawKeyLegend(r.x + S(28) + tw, stats.x - S(16), r.y + S(8));
            var pps = plot.width / (KeysPast + KeysAhead);
            var from = now - KeysPast;
            float X(double t) => plot.x + (float)((t - from) * pps);

            // 每 0.5 秒一道淡线
            for (var t = Math.Ceiling(from * 2) / 2; t < from + KeysPast + KeysAhead; t += 0.5)
            {
                WindowSkin.Fill(new Rect(X(t), plot.y, 1, plot.height), new Color(1, 1, 1, 0.05f));
            }

            if (recording.Result.StartsWith("died", StringComparison.Ordinal) && recording.EndT < from + KeysPast + KeysAhead)
            {
                // 死亡之后压暗，红线标死亡时刻（同进度条）
                var dx = Mathf.Max(plot.x, X(recording.EndT));
                WindowSkin.Fill(new Rect(dx, plot.y, plot.xMax - dx, plot.height), new Color(0, 0, 0, 0.35f));
                if (recording.EndT >= from)
                {
                    WindowSkin.Fill(new Rect(dx - S(1), plot.y - S(4), S(2), plot.height + S(8)), DeathColor);
                }
            }

            ReplayKeySegment? hovered = null;
            ReplayKeyRow? hoveredRow = null;
            var mouse = Event.current.mousePosition;
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var y = plot.y + (i * rowH);
                var cap = KeyBindings.Display(KeyBindings.FromAsyncLabel(row.Label));
                var capSize = Font(10.5f);
                var cw = Mathf.Min(labelW, MeasureText(cap, capSize, WindowSkin.Face.Mono, true).x + S(10));
                var capRect = new Rect(plot.x - S(10) - cw, y + ((rowH - S(13)) / 2), cw, S(13));
                WindowSkin.Fill(capRect, new Color(1, 1, 1, 0.07f), S(3));
                Text(capRect, cap, capSize, Text2, WindowSkin.Face.Mono, true, TextAnchor.MiddleCenter);
                WindowSkin.Fill(new Rect(plot.x, y + (rowH / 2), plot.width, 1), new Color(1, 1, 1, 0.04f));

                var stat = new Rect(plot.xMax + S(10), y, statW, rowH);
                Text(stat, Lang.T("{0} 下", row.Presses), Font(10.5f), Text3, WindowSkin.Face.Mono);
                var bias = row.Mean is double m ? (m > 0.5 ? "+" : m < -0.5 ? "−" : string.Empty) + Math.Abs(Math.Round(m)).ToString(CultureInfo.InvariantCulture) : "—";
                var biasColor = row.Mean is double mean ? mean < -0.5 ? EarlyColor : mean > 0.5 ? Accent2 : Text2 : Text3;
                Text(stat, bias, Font(10.5f), biasColor, WindowSkin.Face.Mono, true, TextAnchor.MiddleRight);

                var (first, end) = row.Candidates(from, from + KeysPast + KeysAhead);
                for (var j = first; j < end; j++)
                {
                    var segment = row.Segments[j];
                    if (segment.Up < from || segment.Down > from + KeysPast + KeysAhead)
                    {
                        continue;
                    }

                    var x0 = Mathf.Max(plot.x, X(segment.Down));
                    var x1 = Mathf.Min(plot.xMax, Mathf.Max(X(segment.Up), X(segment.Down) + S(6)));
                    if (x1 <= x0)
                    {
                        continue;
                    }

                    var seg = new Rect(x0, y + ((rowH - S(9)) / 2), x1 - x0, S(9));
                    var hover = _interactive && seg.Contains(mouse);
                    if (segment.Advanced && segment.Judgment is Judgment judgment)
                    {
                        WindowSkin.Fill(seg, GameJudgments.Color(judgment) * new Color(1, 1, 1, 0.9f), S(4));
                    }
                    else
                    {
                        WindowSkin.Stroke(seg, new Color(0.78f, 0.8f, 0.83f, 0.9f), S(1.5f), S(4));
                    }

                    if (hover)
                    {
                        WindowSkin.Stroke(new Rect(seg.x - S(2), seg.y - S(2), seg.width + S(4), seg.height + S(4)), Color.white, S(1.5f), S(6));
                        hovered = segment;
                        hoveredRow = row;
                    }
                }
            }

            WindowSkin.Fill(new Rect(X(now) - S(1), plot.y - S(4), S(2), plot.height + S(8)), Brand2);
            if (hovered != null && hoveredRow != null)
            {
                KeyTip(mouse, hoveredRow, hovered);
            }
        }
        finally
        {
            WindowSkin.Alpha = saved;
        }
    }

    /// <summary>钉子开关：钉住时淡橙底、亮橙图标（同控制栏的开关），没钉住时灰色；悬停说明它管什么。点一下改设置并保存。</summary>
    private void PinButton(Rect r)
    {
        var s = Main.Settings;
        var hover = Hover(r);
        var t = Motion.Animate("replay:toggle:pin", s.PinReplayKeys ? 1 : 0, Motion.Feedback);
        WindowSkin.Fill(r, Color.Lerp(hover ? Tint2 : new Color(1, 1, 1, 0), new Color(Brand.r, Brand.g, Brand.b, 0.22f), t), S(7));
        WindowSkin.Icon(r.center, S(14), "pin", Color.Lerp(hover ? Text1 : Text3, Brand2, t));
        if (hover)
        {
            Tip(r, Lang.T("常驻：控制栏收起时仍显示按键面板"), false);
        }

        if (Clicked(r))
        {
            s.PinReplayKeys = !s.PinReplayKeys;
            s.Save(Main.Mod);
        }
    }

    /// <summary>标题右边的图例：三种判定颜色和未命中砖的空心段，从 left 往右排，排不到 right 的项不画。</summary>
    private void DrawKeyLegend(float left, float right, float y)
    {
        var size = Font(11);
        var items = new (string Text, Color? Fill)[]
        {
            (GameJudgments.Text(Judgment.Perfect), GameJudgments.Color(Judgment.Perfect)),
            (Lang.T("稍快、稍慢"), GameJudgments.Color(Judgment.EarlyPerfect)),
            (Lang.T("太快、太慢"), GameJudgments.Color(Judgment.VeryEarly)),
            (Lang.T("未命中砖"), null),
        };
        var x = left;
        foreach (var (text, fill) in items)
        {
            var w = MeasureText(text, size).x;
            if (x + S(20) + w > right)
            {
                break;
            }

            var chip = new Rect(x, y + S(6), S(14), S(8));
            if (fill is Color c)
            {
                WindowSkin.Fill(chip, c, S(4));
            }
            else
            {
                WindowSkin.Stroke(chip, new Color(0.78f, 0.8f, 0.83f), S(1.5f), S(4));
            }

            Text(new Rect(x + S(19), y, w + S(4), S(20)), text, size, Text2);
            x += S(19) + w + S(14);
        }
    }

    /// <summary>鼠标停在一段上：键名、判定、早晚多少毫秒、第几块、按住多久。</summary>
    private void KeyTip(Vector2 at, ReplayKeyRow row, ReplayKeySegment segment)
    {
        var key = KeyBindings.Display(KeyBindings.FromAsyncLabel(row.Label));
        var held = Lang.T("按住 {0} 毫秒", Math.Round((segment.Up - segment.Down) * 1000).ToString(CultureInfo.InvariantCulture));
        var text = segment.Advanced && segment.Judgment is Judgment judgment
            ? Lang.T("{0}　{1} {2} 毫秒　第 {3} 块　{4}", key, GameJudgments.Text(judgment), Math.Abs(Math.Round(segment.Ms)).ToString(CultureInfo.InvariantCulture), segment.Floor, held)
            : Lang.T("{0}　未命中砖　{1}", key, held);
        var size = Font(12);
        var w = MeasureText(text, size).x + S(18);
        var r = new Rect(Mathf.Clamp(at.x - (w / 2), S(8), Screen.width - w - S(8)), at.y - S(34), w, S(24));
        WindowSkin.Fill(r, new Color(0.05f, 0.05f, 0.06f, 0.95f), S(7));
        Text(r, text, size, Text1, anchor: TextAnchor.MiddleCenter);
    }
}
