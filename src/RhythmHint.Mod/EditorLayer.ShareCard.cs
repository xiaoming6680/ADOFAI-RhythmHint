using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    // 这份预览只属于一个确认窗口。沿用曲库的封面裁切、颜色和贴图缓存，不在窗口退场时切换内容。
    private sealed class ShareCard
    {
        public ShareCard(FingeringShare.Preview preview, bool automatic)
        {
            var file = preview.File;
            Automatic = automatic;
            Bundle = preview.Bundle;
            FileName = Line(Path.GetFileName(preview.Source));
            Song = Line(file.Song);
            if (Song.Length == 0) Song = Line(preview.Header?.Song ?? "");
            if (Song.Length == 0) Song = Lang.T("未命名");
            Artist = Line(file.Artist);
            Author = Line(file.Author);
            if (Author.Length == 0) Author = Lang.T("未署名");
            Size = preview.Size >= 1048576 ? (preview.Size / 1048576.0).ToString("0.0") + " MiB"
                : Math.Max(1, preview.Size / 1024) + " KiB";
            Contents = Bundle ? Lang.T("包含关卡、手序和 {0} 个素材文件。", preview.AssetCount)
                : Lang.T("仅包含手序，需要已有对应的关卡。");
            if (preview.Header != null)
            {
                Level = new LibraryLevel(preview.Source, preview.Header, DateTime.MinValue, preview.Size)
                {
                    CoverBytes = preview.Cover,
                    CoverTried = true,
                };
                if (preview.Cover != null)
                {
                    try { LevelLibrary.LoadCover(Level); }
                    catch (Exception ex) when (ex is UnityException or ArgumentException or System.Reflection.TargetInvocationException)
                    {
                        // 损坏的封面回退到关卡轨道，绝不按文件里的路径去读取包外图片。
                        Main.Mod.Logger.Warning($"导入预览：无法读取封面：{ex.Message}");
                    }
                }
            }

            Hue = Level?.Hue ?? LevelLibrary.NameHue(Song + Artist);
            Keys = file.Keys;
            var notes = file.Notes;
            var end = Math.Max(0, file.Hits[file.Hits.Count - 1].Time);
            var duration = Math.Max(0, end - notes[0].Time);
            Metrics = new[] { Keys + "K", notes.Count.ToString("N0", CultureInfo.InvariantCulture), EditTimeline.Short(end), Size };
            // 每一列代表等长的一小段时间，画实际手序的打击密度，和编辑页概览同义。
            foreach (var n in notes)
            {
                var fraction = (n.Time - notes[0].Time) / Math.Max(0.001, duration);
                var bucket = Mathf.Clamp((int)(fraction * Density.Length), 0, Density.Length - 1);
                Density[bucket] += n.Lanes.Count;
            }

            var peak = Math.Max(1, Density.Max());
            for (var i = 0; i < Density.Length; i++) Density[i] /= peak;
            if (Level == null)
            {
                // 单独的 JSON 没有封面，截取手序中的一小段，显示真实轨道和多押。
                var start = Math.Max(0, notes.Count / 3 - 6);
                var count = Math.Min(notes.Count - start, 14);
                for (var i = 0; i < count; i++)
                {
                    var n = notes[start + i];
                    foreach (var lane in n.Lanes.Keys) Sample.Add((lane, i, n.Lanes.Count));
                }
                SampleRows = count;
            }
        }

        private static string Line(string value) => CustomFingering.PlainText(value).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        public readonly bool Automatic, Bundle;
        public readonly string FileName, Song, Artist, Author, Size, Contents;
        public readonly string[] Metrics;
        public readonly LibraryLevel? Level;
        public readonly Color Hue;
        public readonly int Keys, SampleRows;
        public readonly List<(int Lane, int Row, int Count)> Sample = new();
        public readonly float[] Density = new float[116];
        public readonly float Since = Now;
    }

    private void DrawShareCard(Rect whole, Modal modal, ShareCard card)
    {
        var original = Alpha;
        var matrix = GUI.matrix;
        var interactive = _ui.Interactive;
        var oldHue = _ui.Hue;
        var w = Mathf.Min(874, whole.width - 76);
        const float height = 536;
        var r = new Rect(whole.center.x - w / 2, whole.center.y - height / 2, w, height);
        var accent = card.Bundle ? Ok : Accent;
        try
        {
            PresentDialog(whole, r, _modalMotion, null, 0.72f, new Color(0.064f, 0.07f, 0.086f), 26);
            var x = r.x + 36;
            var width = w - 72;
            _ui.Hue = accent;
            _ui.Interactive &= _modalMotion.Opacity > 0.72f;
            FadeUp(r, With(card.Hue, 0.065f), 26);
            Stroke(r, With(Color.white, 0.11f), 1, 26);
            var heading = new Rect(x, r.y + 28, width, 38);
            Fill(new Rect(x, heading.y, 38, 38), With(accent, 0.14f), 12);
            Icon(new Vector2(x + 19, heading.center.y), 20, card.Automatic ? "download" : "folder", accent);
            Label(new Rect(x + 54, heading.y, width - 102, 38), modal.Title, 21, Text, Face.Display);
            if (_ui.Button("shareClose", new Rect(r.xMax - 68, heading.y, 38, 38), "", "close", ButtonKind.Ghost))
                _modal = null;

            var cover = new Rect(x, r.y + 96, 206, 206);
            var coverProgress = Build(card.Since, 0.015f, Motion.Panel.Duration);
            Shifted(-18 * (1 - coverProgress), 0, coverProgress, () => ShareArt(cover, card));
            var info = new Rect(cover.xMax + 32, cover.y, width - cover.width - 32, cover.height);
            var infoProgress = Build(card.Since, 0.055f, Motion.Page.Duration);
            Shifted(18 * (1 - infoProgress), 0, infoProgress, () => ShareInfo(info, card, accent));

            var file = new Rect(x, r.y + 328, width, 80);
            Fill(file, With(Color.white, 0.045f), 15);
            Icon(new Vector2(file.x + 29, file.center.y), 22, "file", accent);
            var fileWidth = file.width - 76;
            Label(new Rect(file.x + 56, file.y + 12, fileWidth, 26), Ellipsize(card.FileName, 15, fileWidth), 15, Text, bold: true);
            FitLabel(new Rect(file.x + 56, file.y + 40, fileWidth, 24), card.Contents, 14, Text2);
            _ui.KeyTip("sharefile", file, card.FileName);

            var bottom = r.yMax - 78;
            FitLabel(new Rect(x, file.yMax + 9, width, 26), Lang.T("只导入信任的文件。已有文件会保留。"), 13, Text3);
            var right = r.xMax - 36;
            for (var i = modal.Buttons.Length - 1; i >= 0; i--)
            {
                var button = modal.Buttons[i];
                var primary = button.Kind == ButtonKind.Primary;
                var icon = primary ? (card.Bundle ? "play" : "download") : null;
                var size = Ui.ButtonWidth(button.Label, icon, primary) + (primary ? 22 : 14);
                var bx = button.Kind == ButtonKind.Ghost ? x : right - size;
                if (_ui.Button("shareChoice" + i, new Rect(bx, bottom, size, 46), button.Label, icon, button.Kind, primary))
                    button.Do();
                right = bx - 12;
            }
        }
        finally
        {
            _ui.Hue = oldHue;
            _ui.Interactive = interactive;
            GUI.matrix = matrix;
            Alpha = original;
        }
    }

    private void ShareInfo(Rect r, ShareCard card, Color accent)
    {
        Label(new Rect(r.x, r.y, r.width, 40), Ellipsize(card.Song, 27, r.width, Face.Display), 27, Text, Face.Display);
        _ui.KeyTip("shareSong", new Rect(r.x, r.y, r.width, 40), card.Song);
        var by = Lang.T("手序作者") + "  " + card.Author;
        var credit = card.Artist.Length == 0 ? by : card.Artist + "    ·    " + by;
        Label(new Rect(r.x, r.y + 43, r.width, 24), Ellipsize(credit, 15, r.width), 15, Text2);
        var density = new Rect(r.x, r.y + 83, r.width, 41);
        var dx = density.width / card.Density.Length;
        var progress = Motion.Reduced ? 1 : Build(card.Since, 0.08f, Motion.Panel.Duration);
        for (var i = 0; i < card.Density.Length; i++)
        {
            var amount = card.Density[i];
            var bar = 2 + (density.height - 2) * amount * Mathf.Clamp01(progress * 1.35f - 0.35f * i / card.Density.Length);
            Fill(new Rect(density.x + i * dx, density.yMax - bar, Mathf.Max(1, dx - 1.4f), bar),
                With(Mix(accent, card.Hue, 0.18f), 0.24f + amount * 0.7f), 1.4f);
        }

        var labels = new[] { Lang.T("键数"), Lang.T("音符数"), Lang.T("时长"), Lang.T("文件大小") };
        var col = r.width / labels.Length;
        for (var i = 0; i < labels.Length; i++)
        {
            var x = r.x + col * i;
            Label(new Rect(x, r.y + 145, col - 6, 20), labels[i], 13, Text3);
            var size = Mathf.Clamp(Mathf.FloorToInt(20 * (col - 8) / Mathf.Max(1, Measure(card.Metrics[i], 20, Face.Mono, true).x)), 13, 20);
            Label(new Rect(x, r.y + 167, col - 6, 34), card.Metrics[i], size, i == 0 ? accent : Text, Face.Mono, true);
        }
    }

    private static void ShareArt(Rect r, ShareCard card)
    {
        Glow(new Rect(r.x - 46, r.y - 36, r.width + 92, r.height + 88), With(card.Hue, 0.31f));
        if (card.Level != null)
        {
            CoverArt(r, card.Level.Cover, card.Hue, card.Level.Points, 19);
        }
        else
        {
            Fill(r, new Color(0.04f, 0.048f, 0.064f), 19);
            var laneWidth = (r.width - 24) / card.Keys;
            var rowHeight = (r.height - 30) / Math.Max(1, card.SampleRows);
            for (var i = 1; i < card.Keys; i++)
                Fill(new Rect(r.x + 12 + i * laneWidth, r.y + 12, 1, r.height - 24), With(Color.white, 0.08f));
            foreach (var p in card.Sample)
            {
                var color = p.Count == 1 ? Painter.Orange : p.Count == 2 ? Painter.Blue : Painter.Purple;
                var note = new Rect(r.x + 15 + p.Lane * laneWidth, r.yMax - 18 - (p.Row + 0.5f) * rowHeight, laneWidth - 6, 7);
                Fill(note, color, 3);
                Fill(new Rect(note.x + 1, note.y, note.width - 2, 1.5f), With(Color.white, 0.45f), 1);
            }
        }
        Stroke(r, With(Color.white, 0.12f), 1, 19);
    }
}
