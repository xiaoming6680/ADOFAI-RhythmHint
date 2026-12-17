using System;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class SettingsWindow
{
    // 按物理位置给出整套预设，不受上一套左右手互换或惯用手的影响。
    private static readonly int[] FourKeyPresets =
    {
        0,
        FourKeyFingering.Bit(FourKeyUse.Roll, 1),
        FourKeyFingering.Bit(FourKeyUse.Roll, 0) | FourKeyFingering.Bit(FourKeyUse.Roll, 1),
        FourKeyFingering.Bit(FourKeyUse.Alternate, 0) | FourKeyFingering.Bit(FourKeyUse.Alternate, 1),
        FourKeyFingering.Bit(FourKeyUse.Single, 0) | FourKeyFingering.Bit(FourKeyUse.Single, 1),
    };

    private bool _fourKeyOpen;
    private bool _fourKeyCustom;
    private readonly FourKeyPreview _fourKeyPreview = new();

    private static string[] PresetNames() => new[] { Lang.T("原排"), Lang.T("右轮反向"), Lang.T("双轮反向"), Lang.T("交替换指"), Lang.T("单点换指") };

    private bool SearchForCustomFingers()
    {
        if (Array.Exists(PresetNames(), name => _query.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)) return false;
        var words = _query.Split(new[] { ' ', '　', ',', '，' }, StringSplitOptions.RemoveEmptyEntries);
        var details = Lang.T("自定义") + " " + Lang.T("交替最短长度") + " " + Lang.T("轮指后的回拍");
        return Array.Exists(words, word => details.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private void FourKeyCard(Settings s)
    {
        var mask = s.FourKeyMask;
        var names = PresetNames();
        var index = Array.IndexOf(FourKeyPresets, mask);
        BeginFoldCard("fourKeys");
        var top = _ui.Y;
        _fourKeyOpen = FoldHeader("fourKeys", Lang.T("4K 用指"), index >= 0 ? names[index] : Lang.T("自定义"),
            Lang.T("只换手指，不改变左右手分工。"), _fourKeyOpen);
        _ui.Mark("fingers4", new Rect(_ui.X, top, _ui.Width, _ui.Y - top));
        if (_ui.BeginFold("fourKeys", _fourKeyOpen))
        {
            var keys = _fourKeyPreview.Keys(s);
            string Key(int hand, int finger) => keys[KeyLayout.Four.Lane(hand, finger)];
            var preview = _ui.BeginSplit("fingerDemo", 476, 476f / 314f, 16);
            preview.y = _ui.Y + 12; // 自定义行高会变，示例始终和上方标签对齐。
            _ui.Gap(12);
            var tabs = new[] { Lang.T("用指预设"), Lang.T("自定义") };
            var head = _ui.Take(36);
            var tab = new Rect(head.x + Ui.Pad, head.y, Ui.SegmentedWidth(tabs), head.height);
            // 两个标签只切换编辑视图。即使原有组合没有对应预设，也不自动套用第一项。
            _fourKeyCustom = _ui.Segmented("fingerTab", tab, tabs, _fourKeyCustom ? 1 : 0) == 1;
            _ui.Gap(8);
            if (_fourKeyCustom) FourKeyOptions(s, mask, Key);
            else FourKeyPresetList(s, names, index, Key);
            if (!s.UseRoll) _ui.Hint(Lang.T("启用「极快时同手轮指」后，轮指顺序和回拍用指生效。"));
            _ui.Gap(12);
            _ui.EndSplit();
            _fourKeyPreview.Draw(_ui, preview, s);
        }
        _ui.EndFold();
        _ui.EndCard();
    }

    private void FourKeyPresetList(Settings s, string[] names, int index, Func<int, int, string> key)
    {
        var inner = key(0, 0) + " / " + key(1, 0);
        var outer = key(0, 1) + " / " + key(1, 1);
        var reverse = key(1, 0) + " → " + key(1, 1);
        var examples = new[]
        {
            Lang.T("单点") + " · " + Lang.T("交替") + "   " + inner,
            Lang.T("右手") + "   " + reverse,
            Lang.T("左手") + "   " + key(0, 0) + " → " + key(0, 1) + "      " + Lang.T("右手") + "   " + reverse,
            Lang.T("交替") + "   " + outer,
            Lang.T("单点") + "   " + outer,
        };
        for (var i = 0; i < names.Length; i++)
        {
            if (!s.UseRoll && i is 1 or 2) continue;
            var row = _ui.Take(54);
            var r = new Rect(row.x + Ui.Pad, row.y + 3, row.width - 2 * Ui.Pad, row.height - 6);
            var hover = _ui.Hover("fingerPreset" + i, r);
            if (_ui.Click(r) && i != index) s.FourKeyMask = FourKeyPresets[i];
            var on = i == index;
            Fill(r, on ? With(Purple, .13f) : With(Color.white, .035f + .05f * hover), 9);
            if (on) Stroke(r, With(Purple, .55f), 1, 9);
            var dot = new Vector2(r.x + 20, r.center.y);
            Circle(dot, 7, on ? Purple : Text3);
            Circle(dot, 5.5f, Surface);
            if (on) Circle(dot, 3.5f, Purple);
            var width = Measure(names[i], 15, Face.Body, true).x + 8;
            Label(new Rect(r.x + 38, r.y, width, r.height), names[i], 15, Text, bold: true);
            var detail = new Rect(r.x + 46 + width, r.y, r.width - 62 - width, r.height);
            Label(detail, Ellipsize(examples[i], 14, detail.width), 14, on ? Text : Text2, anchor: TextAnchor.MiddleRight);
        }
    }

    private void FourKeyOptions(Settings s, int mask, Func<int, int, string> keyFor)
    {
        var head = _ui.Take(30);
        var inner = head.width - 2 * Ui.Pad;
        var titleWidth = Mathf.Min(132, inner * .24f);
        var column = (inner - titleWidth) / 2;
        float Center(int hand) => head.x + Ui.Pad + titleWidth + (hand + .5f) * column;
        for (var hand = 0; hand < 2; hand++)
        {
            var cell = new Rect(Center(hand) - column / 2, head.y, column, head.height);
            Label(cell, hand == 0 ? Lang.T("左手区") : Lang.T("右手区"), 14, Text2, bold: true, anchor: TextAnchor.MiddleCenter);
        }

        Row(FourKeyUse.Single, Lang.T("单点"));
        Row(FourKeyUse.Alternate, Lang.T("交替"));
        if (s.UseRoll) Row(FourKeyUse.Roll, Lang.T("轮指"));
        if (mask != s.FourKeyMask) s.FourKeyMask = mask;

        // 两手的单点、交替都相同时，这两项不会改变任何按键。保留设置，选不同手指再展开。
        var distinct = ((mask ^ (mask >> 2)) & 3) != 0;
        if (_ui.BeginFold("fingerDetails", distinct))
        {
            s.AlternateMin4 = 2 + _ui.Choice("altMin4", "swap", Lang.T("交替最短长度"),
                Lang.T("更短的串用单点指。"),
                s.AlternateMin4 - 2, Lang.T("{0} 音", 2), Lang.T("{0} 音", 3), Lang.T("{0} 音", 4));
            if (s.UseRoll)
            {
                s.AlternateReturns4 = _ui.Choice("return4", "roll", Lang.T("轮指后的回拍"),
                    Lang.T("选择回拍组合中单音的用指。"),
                    s.AlternateReturns4, Lang.T("单点"), Lang.T("交替"));
            }
        }
        _ui.EndFold();
        if (!distinct)
        {
            _ui.Gap(10);
            _ui.Hint(Lang.T("单点和交替选不同手指后，可调整交替长度和回拍。"));
        }

        void Row(FourKeyUse use, string title)
        {
            string[] Choices(int hand)
            {
                var a = keyFor(hand, 0);
                var b = keyFor(hand, 1);
                return use == FourKeyUse.Roll ? new[] { b + " → " + a, a + " → " + b } : new[] { a, b };
            }

            var left = Choices(0);
            var right = Choices(1);
            var available = column - 12;
            var stacked = Mathf.Max(Ui.SegmentedWidth(left), Ui.SegmentedWidth(right)) > available;
            var row = _ui.Take(stacked ? 82 : 44);
            FitLabel(new Rect(row.x + Ui.Pad, row.y, titleWidth - 6, row.height), title, 15, Text);
            for (var hand = 0; hand < 2; hand++)
            {
                var bit = FourKeyFingering.Bit(use, hand);
                var id = "finger4:" + bit;
                var selected = (mask & bit) == 0 ? 0 : 1;
                var labels = hand == 0 ? left : right;
                if (!stacked)
                {
                    var w = Ui.SegmentedWidth(labels);
                    var rect = new Rect(Center(hand) - w / 2, row.y + 4, w, 36);
                    if (_ui.Segmented(id, rect, labels, selected) != selected) mask ^= bit;
                    continue;
                }

                // 长键名或窄窗口下改为上下两项，避免轮指顺序被挤到相邻手区。
                for (var i = 0; i < 2; i++)
                {
                    var rect = new Rect(Center(hand) - available / 2, row.y + 4 + 38 * i, available, 34);
                    var kind = selected == i ? ButtonKind.Primary : ButtonKind.Normal;
                    var label = Ellipsize(labels[i], 14, available - 12, bold: true);
                    if (_ui.Button(id + ":" + i, rect, label, kind: kind) && i != selected) mask ^= bit;
                }
            }
        }
    }
}
