using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    private ExportFormat _beforePhira;
    private PhiraDraft? _phira;
    private PhiraLayout? _packedLayout;

    // 输入中的负号、小数点等要原样保留，预览只使用范围内的数值。
    private sealed class PhiraDraft
    {
        public readonly string[] Keys;
        public string Level, CoverName = "";
        public byte[]? Cover;
        public PhiraLayout? Previous;
        public PhiraLayout Layout = null!;
        public string[] X = null!, Y = null!, Speed = null!, Lines = null!;
        public bool Fine;
        public int Scope = -1, Positions, Grouping;
        public int[] Used = null!;
        public string[] Scopes = null!;

        public PhiraDraft(EditDocument doc)
        {
            Keys = Enumerable.Range(0, doc.Keys).Select(i => i < doc.KeyLabels.Count ? KeyBindings.Display(doc.KeyLabels[i]) : (i + 1).ToString()).ToArray();
            Level = doc.Keys + "K";
            try
            {
                var path = LayoutFile(doc.Keys);
                if (File.Exists(path))
                {
                    var saved = JsonConvert.DeserializeObject<PhiraLayout>(File.ReadAllText(path));
                    if (saved != null && saved.Check(doc.Keys).Error == PhiraLayout.Error.None) Previous = saved;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Main.Mod.Logger.Warning(ex.Message);
            }
            Load(null);
        }

        public void Load(PhiraLayout? saved)
        {
            Layout = PhiraLayout.Default(Keys.Length);
            if (saved != null)
            {
                Array.Copy(saved.X, Layout.X, Keys.Length);
                Array.Copy(saved.Lines, Layout.Lines, Keys.Length);
                foreach (var line in Layout.Lines)
                {
                    Layout.Y[line] = saved.Y[line];
                    Layout.Speed[line] = saved.Speed[line];
                }
            }
            Positions = Array.FindIndex(new[] { 0, 1, 2 }, p => PhiraLayout.Positions(Keys.Length, p).SequenceEqual(Layout.X));
            Grouping = Array.FindIndex(new[] { 0, 1, 2 }, p => PhiraLayout.Assignments(Keys.Length, p).SequenceEqual(Layout.Lines));
            Scope = -1;
            X = Layout.X.Select(Number).ToArray();
            Lines = Layout.Lines.Select(i => i.ToString()).ToArray();
            Y = Layout.Y.Select(Number).ToArray();
            Speed = Layout.Speed.Select(Number).ToArray();
            RefreshLines();
        }

        public int Line(int i) => Layout.Lines[i] is >= 0 and < PhiraLayout.LineCount ? Layout.Lines[i] : 0;

        public void RefreshLines()
        {
            Used = Enumerable.Range(0, Keys.Length).Select(Line).Distinct().OrderBy(i => i).ToArray();
            if (!Used.Contains(Scope) || Used.Length == 1) Scope = -1;
            Scopes = new[] { Lang.T("全部判定线") }.Concat(Used.Select(i => "#" + i + (Used.Length <= 3 ? "  " +
                string.Join(" ", Keys.Where((_, k) => Line(k) == i)) : ""))).ToArray();
        }

        public string ValidateForExport()
        {
            var (error, index) = Layout.Check(Keys.Length);
            if (error is PhiraLayout.Error.Line or PhiraLayout.Error.Position) Fine = true;
            if (error is PhiraLayout.Error.Height or PhiraLayout.Error.Speed)
            {
                Fine = false;
                Scope = Used.Length == 1 ? -1 : index;
            }
            return error switch
            {
                PhiraLayout.Error.None => "",
                PhiraLayout.Error.Position => Lang.T("第 {0} 轨的 X 坐标应在 -675 到 675 之间。", index),
                PhiraLayout.Error.Line => Lang.T("请为第 {0} 轨选择 0 至 23 号判定线。", index),
                PhiraLayout.Error.Height => Lang.T("{0} 号线的高度应在 -450 到 450 之间。", index),
                PhiraLayout.Error.Speed => Lang.T("{0} 号线的下落速度需大于 0，且不超过 9999。", index),
                _ => Lang.T("请按当前键数设置每轨的 X 坐标和判定线。"),
            };
        }
    }

    private static string Number(double value) => value.ToString("G15", CultureInfo.InvariantCulture);
    private static double ParseNumber(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
    private static string LayoutFile(int keys) => Path.Combine(EditSession.ProgressFolder, "phira-" + keys + "K.json");

    private void RememberPhira(PhiraLayout layout)
    {
        try
        {
            Directory.CreateDirectory(EditSession.ProgressFolder);
            var json = JsonConvert.SerializeObject(layout);
            AtomicFile.WriteAllText(LayoutFile(layout.X.Length), json);
            if (_phira != null) _phira.Previous = JsonConvert.DeserializeObject<PhiraLayout>(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Main.Mod.Logger.Warning(ex.Message);
        }
    }

    private static bool IsPhiraCover(string path) => path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

    private void SetPhiraCover(string path)
    {
        if (_phira == null || !_coverBrowser) return;
        try
        {
            var bytes = File.ReadAllBytes(path);
            var texture = PhiraLayout.CoverExtension(bytes) == null ? null : EmbeddedImage.FromBytes(bytes, false);
            if (texture != null)
            {
                UnityEngine.Object.Destroy(texture);
                _phira.Cover = bytes;
                _phira.CoverName = Path.GetFileName(path);
                _exportMessage = _exportPath = "";
                CloseBrowser();
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Reflection.TargetInvocationException or UnityException or ArgumentException)
        {
            Main.Mod.Logger.Warning(ex.Message);
        }
        _browseError = Lang.T("封面无法读取，请选择有效的 JPG 或 PNG 图片。");
    }
}
