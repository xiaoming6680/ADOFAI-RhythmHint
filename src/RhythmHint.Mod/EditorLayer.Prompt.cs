using System;
using System.Globalization;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    private enum PromptKind { Import, Play, Warning, Repair, Draft, Delete, Apply }

    // 打开时按音符时间汇总一次。每一列对应同样长的时间，黄色只画在还有待检查音符的位置。
    private sealed class MatchPreview
    {
        public MatchPreview(int matched, int total, EditDocument? doc = null, int pending = 0)
        {
            Ratio = total == 0 ? 0 : (double)matched / total;
            Percent = Ratio is > 0.999 and < 1 ? ">99.9%" : Ratio is > 0 and < 0.001 ? "<0.1%" :
                (Ratio * 100).ToString(Ratio > 0 && Ratio < 1 ? "0.0" : "0", CultureInfo.InvariantCulture) + "%";
            Kept = Lang.T("沿用原手序 · {0}/{1} 块砖", matched, total);
            if (doc == null) return;
            Review = Lang.T("{0} 处待检查", pending);
            var first = doc.Notes[0].HintTime;
            var span = Math.Max(0.001, doc.Notes[doc.Notes.Count - 1].HintTime - first);
            foreach (var n in doc.Notes)
            {
                var i = Mathf.Clamp((int)((n.HintTime - first) / span * Density.Length), 0, Density.Length - 1);
                Density[i]++;
                Peak = Math.Max(Peak, Density[i]);
                Gaps[i] |= n.NeedsReview;
            }
        }

        public double Ratio { get; }
        public string Percent { get; }
        public string Kept { get; }
        public string? Review { get; }
        public int[] Density { get; } = new int[112];
        public bool[] Gaps { get; } = new bool[112];
        public int Peak { get; } = 1;
    }

    private void DrawPrompt(Rect whole, Modal modal)
    {
        var (icon, action, hue) = modal.Kind switch
        {
            PromptKind.Play => ("play", "play", Ok),
            PromptKind.Warning => ("alert", "edit", Warn),
            PromptKind.Repair when modal.Match!.Ratio < FingeringMatcher.MinRatio => ("alert", "flag", Warn),
            PromptKind.Repair => ("lanes", "flag", Ok),
            PromptKind.Delete => ("trash", "trash", Danger),
            PromptKind.Apply => ("swap", "check", Accent),
            PromptKind.Draft => ("clock", "refresh", Blue),
            _ => ("check", "right", Ok),
        };
        var oldAlpha = Alpha;
        var matrix = GUI.matrix;
        var oldHue = _ui.Hue;
        var interactive = _ui.Interactive;
        try
        {
            _ui.Hue = hue;
            _ui.Interactive &= _modalMotion.Opacity > 0.72f;
            var buttons = modal.Buttons;
            string? Glyph(ButtonKind kind) => kind switch
            {
                ButtonKind.Primary or ButtonKind.Danger => action,
                ButtonKind.Normal when modal.Kind == PromptKind.Repair && buttons.Length == 3 => "copy",
                _ => null,
            };
            float Width(int i) => Ui.ButtonWidth(buttons[i].Label, Glyph(buttons[i].Kind), buttons[i].Kind == ButtonKind.Primary) + 14;
            var buttonWidth = (buttons.Length - 1) * 12f;
            for (var i = 0; i < buttons.Length; i++) buttonWidth += Width(i);
            var preferred = modal.Match == null ? 564 : 648;
            var w = Mathf.Min(whole.width - 48, Mathf.Max(preferred, buttonWidth + 72, Measure(modal.Title, 25, Face.Display).x + 206));
            var width = w - 72;
            var bodyH = Mathf.Max(22, WrappedHeight(modal.Body, 15, width - 30));
            var matchH = modal.Match == null ? 0 : modal.Match.Review == null ? 120 : 166;
            var h = 102 + matchH + bodyH + 106;
            var r = new Rect(whole.center.x - w / 2, whole.center.y - h / 2, w, h);
            PresentDialog(whole, r, _modalMotion, null, 0.72f, new Color(0.064f, 0.07f, 0.086f), 26);
            Glow(new Rect(r.x + w * 0.4f, r.y - h * 0.21f, w * 0.65f, h * 0.76f), With(hue, 0.115f));
            Stroke(r, With(Color.white, 0.11f), 1, 26);
            var x = r.x + 36;
            var header = new Rect(x, r.y + 30, 50, 50);
            Fill(header, With(hue, 0.13f), 15);
            Icon(header.center, 25, icon, hue);
            var textW = width - 116;
            var title = new Rect(x + 66, header.y, textW, 30);
            Label(title, modal.Title, 25, Text, Face.Display);
            var subject = new Rect(title.x, title.yMax, textW, header.height - title.height);
            Label(subject, Ellipsize(modal.Subject, 14, textW), 14, Text2);
            _ui.KeyTip("promptSubject", subject, modal.Subject);
            if (_ui.Button("promptClose", new Rect(x + width - 38, header.y + 6, 38, 38), "", "close", ButtonKind.Ghost))
                DismissModal();

            if (modal.Match != null) DrawMatch(new Rect(x, r.y + 102, width, matchH - 20), modal.Match);
            var info = new Rect(x, r.y + 102 + matchH, width, bodyH);
            Icon(new Vector2(info.x + 9, info.y + 11), 17, modal.Kind == PromptKind.Repair ? "save" : "info", Text3);
            var words = new Rect(info.x + 30, info.y, width - 30, bodyH);
            if (bodyH <= 22) Label(words, modal.Body, 15, Text2);
            else Label(words, modal.Body, 15, Text2, wrap: true, anchor: TextAnchor.UpperLeft);

            // 回调下标不变，主操作始终靠右，离开和取消靠左。
            var right = x + width;
            for (var step = 0; step < buttons.Length; step++)
            {
                var i = buttons[0].Kind == ButtonKind.Primary ? step : buttons.Length - 1 - step;
                var b = buttons[i];
                var bw = Width(i);
                var left = b.Kind == ButtonKind.Ghost || (buttons.Length == 2 && b.Kind == ButtonKind.Normal);
                var bx = left ? x : right - bw;
                if (_ui.Button("prompt" + i, new Rect(bx, r.yMax - 76, bw, 46), b.Label, Glyph(b.Kind), b.Kind, b.Kind == ButtonKind.Primary))
                    b.Do();
                if (!left) right = bx - 12;
            }
        }
        finally
        {
            _ui.Interactive = interactive;
            _ui.Hue = oldHue;
            GUI.matrix = matrix;
            Alpha = oldAlpha;
        }
    }

    private void DrawMatch(Rect panel, MatchPreview match)
    {
        Glass(panel, 17);
        var x = panel.x + 22;
        var w = panel.width - 44;
        var color = match.Ratio >= FingeringMatcher.MinRatio ? Ok : Warn;
        var number = new Rect(x, panel.y + 12, w, 48);
        Label(number, match.Percent, 40, Text, Face.Display);
        var fraction = new Rect(x, number.yMax + 2, w, 21);
        Label(fraction, match.Kept, 14, Text2);
        if (match.Review == null)
        {
            var track = new Rect(x + w * 0.48f, panel.center.y - 3, w * 0.52f, 6);
            Fill(track, With(Color.white, 0.1f), 3);
            Fill(new Rect(track.x, track.y, track.width * (float)match.Ratio, track.height), color, 3);
            return;
        }

        var size = Measure(match.Review, 14, Face.Body, true).x;
        var badge = new Rect(x + w - size - 43, number.center.y - 16, size + 43, 32);
        Fill(badge, With(Warn, 0.10f), 10);
        Circle(new Vector2(badge.x + 15, badge.center.y), 3.5f, Warn);
        var caption = new Rect(badge.x + 26, badge.y, size, badge.height);
        Label(caption, match.Review, 14, Warn, bold: true, anchor: TextAnchor.MiddleCenter);
        var strip = new Rect(x, panel.yMax - 48, w, 30);
        var step = strip.width / match.Density.Length;
        for (var i = 0; i < match.Density.Length; i++)
        {
            var gap = match.Gaps[i];
            var height = gap ? strip.height : 3 + 22 * Mathf.Sqrt((float)match.Density[i] / match.Peak);
            var bar = new Rect(strip.x + i * step, strip.yMax - height, step - 1.8f, height);
            Fill(bar, gap ? Warn : With(Ok, match.Density[i] > 0 ? 0.65f : 0.16f), 1.5f);
        }
        _ui.KeyTip("promptGaps", strip, Lang.T("黄线标出了自动补齐的位置。"));
    }
}
