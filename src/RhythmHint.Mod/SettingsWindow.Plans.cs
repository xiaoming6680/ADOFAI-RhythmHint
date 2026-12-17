using System;
using System.Globalization;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 设置窗口：选排法，以及 2.0.0 之前四种排法的设置（2026-12-16 用户：之前的排法都做回来、各自独立，排键页顶上做一个下拉的选择框）。
/// 时间分组的设置在 SettingsWindow.Fingering.cs。每种排法只显示自己用得到的几项，改的也只是自己那一份（<see cref="FingeringProfile"/>）。
/// </summary>
internal sealed partial class SettingsWindow
{
    private bool _planOpen; // 排法的下拉框展开着

    /// <summary>下拉框里的顺序：时间分组（默认）在最上面，旧排法按原来的顺序。null 是时间分组。</summary>
    private static readonly FingeringStyle?[] Plans =
    {
        null, FingeringStyle.TimeReset, FingeringStyle.ReviewPreferenceV1, FingeringStyle.SteadyHands, FingeringStyle.ReviewedTime,
    };

    private static readonly string[] PlanIds = { "plan0", "plan1", "plan2", "plan3", "plan4" };

    /// <summary>排法的名字。</summary>
    private static string PlanName(FingeringStyle? style) => style switch
    {
        FingeringStyle.TimeReset => Lang.T("标准"),
        FingeringStyle.ReviewPreferenceV1 => Lang.T("交替优先"),
        FingeringStyle.SteadyHands => Lang.T("按拍分手"),
        FingeringStyle.ReviewedTime => Lang.T("右手稳拍（强弱拍）"),
        _ => Lang.T("时间分组"),
    };

    private static string PlanDescription(Settings s, FingeringStyle? style)
    {
        var (main, other, _, _) = Hands(s);
        return style switch
        {
            FingeringStyle.TimeReset => Lang.T("较慢时{0}食指连点，稍快时左右手交替，很快时同一只手几根手指轮流按。适合大多数关卡。", main),
            FingeringStyle.ReviewPreferenceV1 => Lang.T("四五下的快速短串改用左右手食指交替，少用同一只手轮指；多押前后少换手。"),
            FingeringStyle.SteadyHands => Lang.T("按音符落在哪一拍决定用哪只手，让两只手各自打稳自己的节奏。"),
            FingeringStyle.ReviewedTime => Lang.T("{0}跟住均匀的主拍，{1}补主拍之间的音；只看相邻两下隔多久。", main, other),
            _ => Lang.T("只看相邻两下的间隔：较慢时惯用手单点，较快时两手交替，极快时同手轮指。可互换一号键和二号键，4K 可开启强弱拍。"),
        };
    }

    /// <summary>
    /// 选排法的下拉框：收起时只有一张卡片，写现在用的排法和一句说明，点整张展开；展开后一行一种，点一种就换成它并收起。
    /// 换排法只换用哪一份设置，每种排法调过的数值都留着。
    /// </summary>
    private void PlanPicker(Settings s)
    {
        var current = s.ClassicStyle;
        BeginFoldCard("plan");
        var row = _ui.Take(60);
        var head = new Rect(row.x, row.y - 4, row.width, 66); // 从卡片上沿算起（BeginCard 在卡片顶上留了 4）
        if (_ui.Click(head, out var pressed))
        {
            _planOpen = !_planOpen;
        }

        var hover = _ui.Hover("plan", head);
        FoldHeadBack(head, hover, pressed, _planOpen);
        var disc = new Vector2(head.x + Ui.Pad + 18, head.center.y);
        Circle(disc, 18, With(_ui.Hue, 0.14f + (0.08f * hover)));
        Icon(disc, 19, "hand", _ui.Hue);
        var x = head.x + Ui.Pad + 50;
        var right = FoldChevron("plan", head, hover, _planOpen) - 14;
        var caption = Lang.T("排法");
        var captionW = Measure(caption, 13).x;
        Label(new Rect(x, head.y + 11, captionW + 4, 24), caption, 13, Text3);
        var nameX = x + captionW + 10;
        Label(new Rect(nameX, head.y + 11, right - nameX, 24), Ellipsize(PlanName(current), 16, right - nameX, Face.Body, true), 16, Text, bold: true);
        Label(new Rect(x, head.y + 36, right - x, 20), Ellipsize(PlanDescription(s, current), 13, right - x), 13, Mix(Text3, Text2, hover));
        _ui.Mark("plan", head);

        if (_ui.BeginFold("plan", _planOpen))
        {
            _ui.Gap(8);
            for (var i = 0; i < Plans.Length; i++)
            {
                if (PlanRow(PlanIds[i], PlanName(Plans[i]), i == 0 ? Lang.T("默认") : null, PlanDescription(s, Plans[i]), Plans[i] == current))
                {
                    if (Plans[i] != current)
                    {
                        s.ClassicStyle = Plans[i];
                        _keyPicker.Close();
                        Motion.Restart("plan:in");
                    }

                    _planOpen = false;
                }
            }

            _ui.Hint(Lang.T("每种排法的设置单独保存，切换后保留各自的数值。惯用手、键位和键数共用。"), 10);
        }

        _ui.EndFold();
        _ui.EndCard();
    }

    /// <summary>下拉框里的一种排法：左边单选圆点，名字、说明，整行可点。</summary>
    private bool PlanRow(string id, string name, string? tag, string description, bool selected)
    {
        var textX = _ui.X + Ui.Pad + 44;
        var textW = _ui.Width - (Ui.Pad * 2) - 44 - 16;
        var descH = WrappedHeight(description, 13, textW);
        var take = _ui.Take(descH + 46);
        var r = new Rect(take.x + Ui.Pad, take.y, take.width - (Ui.Pad * 2), take.height - 6);
        var clicked = _ui.Click(r, out var pressed);
        var hover = _ui.Hover(id, r);
        var t = Motion.Animate("plan:" + id, selected ? 1 : 0, Motion.Feedback);
        Fill(r, Mix(With(Color.white, (0.05f * hover) + (pressed ? 0.04f : 0)), With(_ui.Hue, 0.14f), t), 12);
        Stroke(r, With(_ui.Hue, 0.6f * t), 1, 12);
        var dot = new Vector2(r.x + 22, r.y + 20);
        Stroke(new Rect(dot.x - 8, dot.y - 8, 16, 16), Mix(Border2, _ui.Hue, t), 2, 8);
        Circle(dot, 4 * t, _ui.Hue);
        var nameW = Measure(name, 14, Face.Body, true).x;
        Label(new Rect(textX, r.y + 9, nameW + 4, 22), name, 14, Text, bold: true);
        if (tag != null)
        {
            Ui.Tag(new Vector2(textX + nameW + 10, r.y + 10), tag, _ui.HueLight);
        }

        Label(new Rect(textX, r.y + 31, textW, descH), description, 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);
        return clicked;
    }

    /// <summary>一种旧排法的全部设置。按拍分手不看换手间隔、多押前后让手、同键最短间隔，选它时这几项不显示（2026-11-26 用户）。</summary>
    private void ClassicPage(Settings s, FingeringStyle style)
    {
        var p = s.ProfileOf(style);
        ClassicRhythm(s, p, style);
        ClassicHands(s, p);
        var ids = style switch
        {
            FingeringStyle.TimeReset => new[] { "roll", "outer", "focus", "chordFollow", "jack", "angle" },
            FingeringStyle.SteadyHands => new[] { "roll", "outer", "angle" },
            _ => new[] { "roll", "outer", "focus", "jack", "angle" },
        };
        More(Lang.T("轮指{0}", p.UseRoll ? Lang.T("开启") : Lang.T("关闭")), ids, () => ClassicMore(s, p, style));
    }

    /// <summary>节奏分界（单手连点跟不上时第一个要调的）：换手间隔和刻度尺；交替优先另有短串的几项。</summary>
    private void ClassicRhythm(Settings s, FingeringProfile p, FingeringStyle style)
    {
        if (style == FingeringStyle.SteadyHands)
        {
            return;
        }

        var main = Hands(s).Main;
        _ui.BeginCard("rhythm", "gauge", Lang.T("节奏分界"));
        _ui.Hint(Lang.T("单点连打难以跟上时可调大此值，更多音符将改为左右交替。"), 10);
        var alternate = Lang.T("左右交替");
        var ruler = _ui.Take(110);
        SettingsArt.Ruler(new Rect(ruler.x + Ui.Pad, ruler.y + 6, ruler.width - (Ui.Pad * 2), 100), p.ResetWindowMs,
            p.UseRoll ? Lang.T("同手轮指") : alternate, alternate, Lang.T("{0}食指单点", main), Lang.T("相邻两块砖的间隔"));
        _ui.Mark("ruler", ruler);
        p.ResetWindowMs = _ui.SliderInt("reset", "clock", Lang.T("换手间隔"),
            Lang.T("两下间隔超过此值时{0}食指连点，短于此值时左右手交替；当前相当于 {1} BPM 的直线。", main, StraightBpm(p.ResetWindowMs)),
            p.ResetWindowMs, FingeringProfile.MinReset, FingeringProfile.MaxReset, 5, v => Ms(v));
        _ui.EndCard();

        if (style != FingeringStyle.ReviewPreferenceV1)
        {
            return;
        }

        _ui.BeginCard("shortRuns", "repeat", Lang.T("短串交替"));
        _ui.Hint(Lang.T("间隔和音符数都在范围内、节奏均匀的连打改用左右食指交替；最长间隔不超过换手间隔的一半，更快或更长的仍按轮指。") +
            Lang.T("含长按的关卡与标准排法相同。"), 10);
        var half = Mathf.Max(FingeringProfile.MinShortGap + 1f, p.ResetWindowMs / 2f);
        p.ReviewShortMinGapMs = _ui.SliderInt("minGap", null, Lang.T("短串最短间隔"), null, p.ReviewShortMinGapMs,
            FingeringProfile.MinShortGap, Mathf.FloorToInt(half), 1, v => Ms(v));
        p.ReviewShortMaxGapMs = _ui.Slider("maxGap", null, Lang.T("短串最长间隔"), null, p.ReviewShortMaxGapMs, p.ReviewShortMinGapMs,
            Mathf.Max(p.ReviewShortMinGapMs, half), 0.5f, Tenths);
        p.ReviewShortMinNotes = _ui.SliderInt("minNotes", null, Lang.T("短串最少音符数"), null, p.ReviewShortMinNotes,
            FingeringProfile.MinShortNotes, FingeringProfile.MaxMinShortNotes, 1, Plain);
        p.ReviewShortMaxNotes = _ui.SliderInt("maxNotes", null, Lang.T("短串最多音符数"), null, p.ReviewShortMaxNotes,
            p.ReviewShortMinNotes, FingeringProfile.MaxShortNotes, 1, Plain);
        p.KeepShortRangesOrdered();
        p.ReviewTimingToleranceMs = _ui.Slider("tolerance", null, Lang.T("节奏允许误差"), null, p.ReviewTimingToleranceMs, 0f,
            FingeringProfile.MaxTolerance, 0.5f, Tenths);
        _ui.EndCard();
    }

    /// <summary>惯用手与多押：两个选择，右边键位图（主手橙框、多押用的键蓝光，左撇子是整套左右镜像）。</summary>
    private void ClassicHands(Settings s, FingeringProfile p)
    {
        var (_, _, right, left) = Hands(s);
        _ui.BeginCard("hands", "keyboard", Lang.T("惯用手与多押"));
        _ui.Gap(6);
        var map = _ui.BeginSplit("hands", 300, 300f / 108f);
        SettingsArt.HandMap(map, KeyBindings.Split(s.KeyLabels), s.LeftHanded, s.LeftHanded != p.ChordsOnOtherHand, left, right, Lang.T("主手"));
        s.LeftHanded = _ui.Choice("hand", "hand", Lang.T("惯用手"), Lang.T("主手：慢速单点、停顿后起手"), s.LeftHanded, right, left);
        p.ChordsOnOtherHand = _ui.Choice("chordhand", "chord", Lang.T("多押用手"), Lang.T("多押优先使用"), p.ChordsOnOtherHand, Lang.T("同惯用手"), Lang.T("另一只手"));
        _ui.EndSplit();
        _ui.EndCard();
    }

    private void ClassicMore(Settings s, FingeringProfile p, FingeringStyle style)
    {
        var keys = KeyBindings.Split(s.KeyLabels);
        p.UseRoll = _ui.Switch("roll", "roll", Lang.T("极快时同手轮指"),
            p.UseRoll ? null : Lang.T("轮指关闭时只用 {0}、{1}。", KeyBindings.Display(keys[1]), KeyBindings.Display(keys[2])), p.UseRoll);
        p.OuterRoll = _ui.Switch("outer", "swap", Lang.T("外侧手指先按"), null, p.OuterRoll);
        if (p.UseRoll)
        {
            RollOrder(s, p, keys);
        }

        if (style != FingeringStyle.SteadyHands)
        {
            p.ChordFocusMs = _ui.SliderInt("focus", "chord", Lang.T("多押前后让手"), style == FingeringStyle.ReviewPreferenceV1
                    ? Lang.T("与多押相隔不超过此值的单押交给另一只手，按多押的手专心按多押；交替优先排法下超出换手间隔的部分不起作用；0 为不让手。")
                    : Lang.T("与多押相隔不超过此值的单押交给另一只手，按多押的手专心按多押；0 为不让手。"),
                p.ChordFocusMs, 0, FingeringProfile.MaxFocus, 10, v => Ms(v));
            if (style == FingeringStyle.TimeReset)
            {
                var hands = Hands(s);
                var chordHand = p.ChordsOnOtherHand ? hands.Other : hands.Main;
                p.PreferChordHandInRuns = _ui.Switch("chordFollow", "swap", Lang.T("多押优先用指定的手"),
                    Lang.T("连打时优先用{0}按多押。关闭后，多押也跟着左右交替。", chordHand), p.PreferChordHandInRuns);
            }

            p.JackWindowMs = _ui.SliderInt("jack", "repeat", Lang.T("同键最短间隔"),
                Lang.T("同一个键两次按下至少相隔此值；当前相当于 {0} BPM 的直线。", StraightBpm(p.JackWindowMs)),
                p.JackWindowMs, FingeringProfile.MinJack, FingeringProfile.MaxJack, 5, v => Ms(v));
        }

        p.ChordAngleDeg = _ui.SliderInt("angle", "angle", Lang.T("合成多押的转角"),
            Lang.T("相邻两块砖的转角不超过此值、且相隔不超过 {0} 毫秒（谱面为此加速时为 {1} 毫秒）时，当作同时按下的多押；连续 5 块以上算连打。",
                CloseChordGapMs, MaxChordGapMs), p.ChordAngleDeg, 0, FingeringProfile.MaxAngle, 1, Degrees);
    }

    /// <summary>轮指顺序：四个键帽中间画箭头（外侧先按 K J D F，食指先按 J K F D；左撇子左右镜像；写玩家自己的键位）。</summary>
    private void RollOrder(Settings s, FingeringProfile p, string[] keys)
    {
        var lanes = p.OuterRoll
            ? (s.LeftHanded ? new[] { 0, 1, 3, 2 } : new[] { 3, 2, 0, 1 })
            : (s.LeftHanded ? new[] { 1, 0, 2, 3 } : new[] { 2, 3, 1, 0 });
        const float cap = 38;
        const float arrow = 26;
        var r = _ui.Row("right", Lang.T("轮指顺序"), null, (4 * cap) + (3 * arrow), cap);
        for (var i = 0; i < 4; i++)
        {
            var x = r.x + (i * (cap + arrow));
            var shown = KeyBindings.Display(keys[lanes[i]]);
            SettingsArt.Cap(new Rect(x, r.y, cap, cap), shown, i == 0, shown.Length > 3 ? 11 : 14);
            if (i < 3)
            {
                Icon(new Vector2(x + cap + (arrow / 2), r.center.y - 1), 14, "right", Text3);
            }
        }
    }

    /// <summary>间隔（毫秒）相当于多少 BPM 的直线：180° 直线每块砖一拍，BPM = 60000 / 毫秒。</summary>
    private static int StraightBpm(int ms) => Mathf.RoundToInt(60000f / Mathf.Max(1, ms));

    private static string Plain(int v) => v.ToString(CultureInfo.InvariantCulture);

    private static string Degrees(int v) => v.ToString(CultureInfo.InvariantCulture) + "°";

    private static string Tenths(float v) => v.ToString("0.0", CultureInfo.InvariantCulture) + " ms";

    // ---------- 搜索 ----------

    /// <summary>搜索里的这一项在现在的排法下有没有：跳过去找不到的不列出来。</summary>
    private static bool PlanHas(Settings s, string id) => id switch
    {
        "rstyle" or "zoneset" or "fingers4" or "first" or "leftZone" or "rightZone" => s.ClassicStyle == null,
        "outer" => s.ClassicStyle != null,
        "six" or "eight" => TiersApply(s),
        "focus" => s.ClassicStyle != null && s.UsesResetWindow,
        "chordFollow" => s.ClassicStyle == FingeringStyle.TimeReset,
        "minGap" => s.ClassicStyle == FingeringStyle.ReviewPreferenceV1,
        "reset" or "ruler" or "jack" => s.UsesResetWindow,
        _ => true,
    };
}
