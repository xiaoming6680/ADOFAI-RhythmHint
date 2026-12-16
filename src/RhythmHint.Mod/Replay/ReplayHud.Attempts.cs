using System.Globalization;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 整段观看的界面（2026-12-16）：控制栏进度条上面的尝试条（一次尝试一段，点一段就换到那一次），标题行的「第 N / M 次尝试」，
/// 一次播完、进入下一次时按键面板上方的一行提示。切换时不弹出控制栏，也不弹本局总结，画面上和当时死后重来一样。
/// </summary>
internal sealed partial class ReplayHud
{
    /// <summary>进入下一次、可以操作以后，提示再留多久（秒）。</summary>
    private const float AttemptToastTail = 1.6f;

    private readonly WindowMotion _attemptToast = Motion.Notification();
    private ReplayQueue? _displayQueue;
    private ReplayStrip? _strip;
    private float _attemptEntered = -100;
    private bool _wasEntering;
    private string _attemptTitle = string.Empty;
    private string _attemptNote = string.Empty;
    private (ReplayQueue? Queue, int Index, bool Handing, string? Language) _attemptTextFor; // 上面两段是哪一次、哪一步的，变了才重新拼

    // 标题行的「第 N / M 次尝试」：换一次、换语言时才重新拼
    private string _attemptPill = string.Empty;
    private (ReplayQueue? Queue, int Index, string? Language) _attemptPillFor;

    /// <summary>尝试条那一行在控制栏里占多高（看单独一局时没有）。</summary>
    private float AttemptRowHeight => _displayQueue != null ? S(28) : 0;

    /// <summary>每帧更新提示的文字和出现程度（Update 里调）。</summary>
    private void UpdateAttempts(bool active, bool ready)
    {
        var queue = active ? ReplayPlayer.Queue : null;
        var entering = queue != null && ReplayPlayer.EnteringAttempt;
        if (_wasEntering && !entering)
        {
            _attemptEntered = Time.unscaledTime;
        }

        _wasEntering = entering;
        var following = queue?.Next(queue.Index) ?? -1; // 先取好：后台可能刚好把最后一次标成读不了
        var handing = queue != null && following >= 0 && ReplayPlayer.HandingOff;
        var key = (queue, queue?.Index ?? -1, handing, Lang.Current);
        if (queue != null && ready && (handing || entering) && _attemptTextFor != key)
        {
            _attemptTextFor = key;
            var attempt = queue.Session.Attempts[queue.Index];
            var number = queue.Session.NumberOf(queue.Index);
            if (handing)
            {
                _attemptTitle = Lang.T("第 {0} 次尝试", number) + Gap + (ReplayPlayer.Interrupted
                    ? Lang.T("重演中断于第 {0} 块", ReplayPlayer.EndFloor)
                    : SettingsWindow.EndText(attempt));
                _attemptNote = Lang.T("即将播放第 {0} 次", queue.Session.NumberOf(following));
            }
            else
            {
                _attemptTitle = Lang.T("第 {0} 次尝试，共 {1} 次", number, queue.Session.Total);
                _attemptNote = attempt.StartFloor > 0 ? Lang.T("从第 {0} 块开始", attempt.StartFloor) : Lang.T("从头开始");
            }
        }

        _attemptToast.Advance(queue != null && ready && (handing || entering || Time.unscaledTime - _attemptEntered < AttemptToastTail));
    }

    /// <summary>这一行提示：结束时写死在哪里、接下来是第几次，底边一道线走完就切换；进入下一次时写第几次、从哪里开始。放在控制栏或按键面板上面。</summary>
    private void DrawAttemptToast(Rect bar, float bottom)
    {
        if (!_attemptToast.Drawing || _attemptTitle.Length == 0)
        {
            return;
        }

        var size = Font(13);
        var titleW = MeasureText(_attemptTitle, size, WindowSkin.Face.Body, true).x;
        var noteW = MeasureText(_attemptNote, size).x;
        var w = S(16) + titleW + S(16) + noteW + S(16);
        var h = S(34);
        var rise = Motion.Move(S(8) * (1 - _attemptToast.Position));
        var r = new Rect(bar.center.x - (w / 2), bottom - S(12) - h + rise, w, h);
        WindowSkin.Alpha = _attemptToast.Opacity;
        WindowSkin.Fill(r, Surface, S(12));
        WindowSkin.Stroke(r, new Color(1, 1, 1, 0.07f), 1, S(12));
        MidText(new Rect(r.x + S(16), r.y, titleW + S(4), h), _attemptTitle, size, Text1, WindowSkin.Face.Body, true);
        MidText(new Rect(r.x + S(16) + titleW + S(16), r.y, noteW + S(4), h), _attemptNote, size, Brand2);
        if (ReplayPlayer.HandingOff && ReplayPlayer.Queue is { HoldProgress: > 0 } queue)
        {
            WindowSkin.Fill(new Rect(r.x + S(12), r.yMax - S(3), (r.width - S(24)) * (float)queue.HoldProgress, S(2)), Brand, S(1));
        }
    }

    /// <summary>标题行上「第 N / M 次尝试」的文字。</summary>
    private string AttemptPill()
    {
        if (_displayQueue is not { Index: >= 0 } queue)
        {
            return _attemptPill; // 胶囊淡出期间还写着原来的
        }

        var key = (queue, queue.Index, Lang.Current);
        if (_attemptPillFor != key)
        {
            _attemptPillFor = key;
            _attemptPill = Lang.T("第 {0} / {1} 次尝试", queue.Session.NumberOf(queue.Index), queue.Session.Total);
        }

        return _attemptPill;
    }

    /// <summary>
    /// 尝试条：两头是上一次、下一次，中间每次尝试一段，宽度按打了多久，颜色是结果（死亡红、通关绿、退出灰）；
    /// 播过的亮一些，正在播的那一段按进度填满，读不了的只剩一道淡线。悬停写第几次、死在哪里、打了多久，点一下换到那一次。
    /// </summary>
    private void DrawAttempts(Rect row, ReplayQueue queue, double now)
    {
        var previous = new Rect(row.x, row.center.y - S(11), S(26), S(22));
        var next = new Rect(row.xMax - S(26), previous.y, S(26), S(22));
        AttemptButton(previous, "prev", queue.Previous(queue.Index) >= 0, Lang.T("上一次尝试"), "PageUp", -1);
        AttemptButton(next, "next", queue.HasNext, Lang.T("下一次尝试"), "PageDown", 1);

        var line = Rect.MinMaxRect(previous.xMax + S(10), row.center.y - S(4), next.x - S(10), row.center.y + S(4));
        if (_strip == null || !ReferenceEquals(_strip.Session, queue.Session) || Mathf.Abs(_strip.Width - line.width) > 0.5f)
        {
            _strip = new ReplayStrip(queue.Session, line.width, S(2), S(3));
        }

        var mouse = Event.current.mousePosition;
        var area = new Rect(line.x, row.y, line.width, row.height); // 点的范围比条高一些
        var hovered = Hover(area) ? _strip.At(mouse.x - line.x) : -1;
        for (var i = 0; i < queue.Count; i++)
        {
            var (x, width) = _strip[i];
            var attempt = queue.Session.Attempts[i];
            var current = i == queue.Index;
            var grow = current || i == hovered ? S(2) : 0;
            var segment = new Rect(line.x + x, line.y - grow, width, line.height + (2 * grow));
            var color = attempt.Won ? WindowSkin.Ok : attempt.Died ? DeathColor : Text3;
            var radius = Mathf.Min(segment.height, segment.width) / 2;
            if (queue.Failed(i))
            {
                WindowSkin.Fill(new Rect(segment.x, segment.center.y - 1, segment.width, 2), new Color(1, 1, 1, 0.16f));
                continue;
            }

            WindowSkin.Fill(segment, WindowSkin.With(color, i == hovered ? 0.8f : current ? 0.3f : i < queue.Index ? 0.62f : 0.26f), radius);
            if (current)
            {
                var first = attempt.FirstKeyT ?? 0;
                var done = attempt.EndT > first ? Mathf.Clamp01((float)((now - first) / (attempt.EndT - first))) : 1;
                WindowSkin.Fill(new Rect(segment.x, segment.y, segment.width * done, segment.height), color, radius);
                WindowSkin.Stroke(new Rect(segment.x - S(1.5f), segment.y - S(1.5f), segment.width + S(3), segment.height + S(3)), new Color(1, 1, 1, 0.75f), 1, radius + S(1.5f));
            }
            else if (i == queue.Wanted)
            {
                WindowSkin.Stroke(segment, WindowSkin.With(Brand, 0.5f + (0.4f * Mathf.Sin(Time.unscaledTime * 8))), 1, radius);
            }
        }

        if (hovered < 0)
        {
            return;
        }

        var pointed = queue.Session.Attempts[hovered];
        var (hx, hw) = _strip[hovered];
        var text = Lang.T("第 {0} 次尝试", queue.Session.NumberOf(hovered)) + Gap
            + (queue.Failed(hovered) ? Lang.T("无法读取") : SettingsWindow.EndText(pointed) + Gap + ShortClock(pointed.PlaySeconds));
        Tip(new Rect(line.x + hx, row.y, hw, row.height), text, false);
        if (Clicked(area) && !queue.Failed(hovered))
        {
            queue.Choose(hovered);
        }
    }

    private void AttemptButton(Rect r, string icon, bool usable, string name, string key, int direction)
    {
        var hover = usable && Hover(r);
        if (hover)
        {
            WindowSkin.Fill(r, Tint2, S(8));
            var dwell = KeyDwell("attempt:" + icon); // 快捷键悬停半秒后才接在名字后面（同失误按钮）
            Tip(r, dwell > 0 ? name + "  " + key : name, false);
        }

        WindowSkin.Icon(r.center, S(13), icon, usable ? (hover ? Text1 : Text2) : WindowSkin.With(Text3, 0.4f));
        if (usable && Clicked(r))
        {
            ReplayPlayer.GoAttempt(direction);
        }
    }

    /// <summary>本局总结里整段观看那一行：第几次、一共几次、整段打了多久。</summary>
    private static string SessionLine(ReplayQueue queue) =>
        Lang.T("第 {0} 次尝试，共 {1} 次", queue.Session.NumberOf(queue.Index), queue.Session.Total) + Gap
        + Lang.T("整段用时 {0}", ShortClock(queue.Session.PlaySeconds));

    /// <summary>分:秒，不写小数。</summary>
    internal static string ShortClock(double seconds)
    {
        var s = System.Math.Max(0, (int)System.Math.Round(seconds));
        return (s / 60).ToString(CultureInfo.InvariantCulture) + ":" + (s % 60).ToString("00", CultureInfo.InvariantCulture);
    }
}
