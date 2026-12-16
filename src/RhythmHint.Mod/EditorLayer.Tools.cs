using System;
using System.Globalization;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    private static readonly int[] GridChoices = { 0, 1, 4, 8, 12, 16, 24, 32, 48, 64 };
    private bool _preferencesChanged;

    private void SaveEditorPreferences()
    {
        if (!_preferencesChanged) return;
        _preferencesChanged = false;
        Main.Settings.Save(Main.Mod);
    }

    private static string ReferenceTitle(EditSession s, string key) =>
        EditSession.RefName(key) + (s.Doc.IsDraftReference(key) ? " *" : "");

    private void EditingOptions(EditSession s, Rect r)
    {
        var settings = Main.Settings;
        var y = r.y;
        bool Toggle(string id, string label, bool value)
        {
            var row = new Rect(r.x, y, r.width, 28);
            FitLabel(new Rect(r.x, y, r.width - 58, 28), label, 14, Text2);
            y += 44;
            return _ui.SwitchControl(id, new Rect(row.xMax - 46, row.y, 46, 26), row, value);
        }

        int Choose(string id, string[] labels, int value)
        {
            var picked = _ui.Segmented(id, new Rect(r.x, y, Mathf.Min(Ui.SegmentedWidth(labels), r.width), 36), labels, value);
            y += 51;
            return picked >= 0 ? picked : value;
        }

        if (s.ClassicPlan)
        {
            // 用的是旧排法：没有强弱拍，打开了专属手序时可在自动稿和它之间切换
            if (s.Doc.Keys == 4 && s.HasFileTab)
            {
                Section(r.x, ref y, Lang.T("当前手序") + " · 4K");
                var draft = Choose("edaccent", new[] { Lang.T("自动排键"), Lang.T("专属手序") }, s.Mode.HasValue ? 0 : 1);
                if (draft != (s.Mode.HasValue ? 0 : 1))
                {
                    SwitchAccent(s, draft == 1 ? null : AccentStrength.Off);
                    _drawer = false;
                    GUIUtility.keyboardControl = 0;
                    return;
                }
            }
        }
        else
        {
            Section(r.x, ref y, Lang.T("强弱拍") + " · 4K");
        }

        if (!s.ClassicPlan && s.Doc.Keys == 4)
        {
            var labels = s.HasFileTab
                ? new[] { Lang.T("关闭"), Lang.T("中"), Lang.T("高力度"), Lang.T("专属手序") }
                : new[] { Lang.T("关闭"), Lang.T("中"), Lang.T("高力度") };
            var mode = Choose("edaccent", labels, s.Mode.HasValue ? (int)s.Mode.Value : 3);
            if (mode != (s.Mode.HasValue ? (int)s.Mode.Value : 3))
            {
                SwitchAccent(s, mode == 3 ? null : (AccentStrength)mode);
                _drawer = false;
                GUIUtility.keyboardControl = 0;
                return;
            }

            var compare = Toggle("edcompare", Lang.T("优先对照其他档位的修改稿（*）"), s.CompareDrafts);
            if (compare != s.CompareDrafts)
            {
                s.CompareDrafts = compare;
                s.RefreshReferences();
            }
        }
        else if (!s.ClassicPlan)
        {
            Label(new Rect(r.x, y, r.width, 25), Lang.T("切换至 4K 后可分别编辑各档手序。"), 14, Text2);
            y += 46;
        }

        var before = (settings.EditorAutoAdvance, settings.EditorPagePercent, settings.EditorShowPageLine,
            settings.EditorDirection, settings.EditorEvenSpacing, settings.EditorGrid);
        Section(r.x, ref y, Lang.T("编辑"));
        settings.EditorAutoAdvance = Toggle("autoadvance", Lang.T("更改键位后自动选中下一个音符"), settings.EditorAutoAdvance);
        if (settings.EditorAutoAdvance)
        {
            settings.EditorShowPageLine = Toggle("edline", Lang.T("暂停时显示翻页线"), settings.EditorShowPageLine);
            var label = Lang.T("翻页线高度");
            FitLabel(new Rect(r.x, y, 134, 34), label, 14, Text2);
            settings.EditorPagePercent = Mathf.RoundToInt(_ui.Slider("edheight", new Rect(r.x + 142, y, r.width - 186, 34),
                Mathf.Clamp(settings.EditorPagePercent, 20, 95), 20, 95, 1, v => v.ToString("0") + "%", compact: true));
            if (IconButton("resetPage", new Rect(r.xMax - 34, y, 34, 34), "reset", true)) settings.EditorPagePercent = 70;
            y += 39;
            var help = Lang.T("改键后，选中的音符到达这条线就会翻页。上下拖动可调整位置。");
            var height = WrappedHeight(help, 13, r.width);
            Label(new Rect(r.x, y, r.width, height), help, 13, Text2, wrap: true);
            y += height + 17;
        }

        settings.EditorEvenSpacing = Toggle("edeven", Lang.T("选区匀速提示"), settings.EditorEvenSpacing);
        Section(r.x, ref y, Lang.T("音符样式"));
        var currentSkin = settings.ArrowNotes ? 2 : settings.BallNotes ? 1 : 0;
        var skin = Choose("edskin", new[] { Lang.T("横条"), Lang.T("圆形"), Lang.T("箭头") }, currentSkin);
        if (skin != currentSkin)
        {
            settings.RoundNotes = skin == 1;
            settings.NoteShape = skin == 2 ? 1 : 0;
            _preferencesChanged = true;
        }

        Section(r.x, ref y, Lang.T("音符方向"));
        settings.EditorDirection = Choose("eddirection", new[] { Lang.T("跟随游戏"), Lang.T("从上往下"), Lang.T("从下往上") },
            Mathf.Clamp(settings.EditorDirection, 0, 2));
        Section(r.x, ref y, Lang.T("节拍线间隔"));
        var grid = Math.Max(0, Array.IndexOf(GridChoices, settings.EditorGrid));
        for (var i = 0; i < GridChoices.Length; i++)
        {
            var w = (r.width + 6) / 5;
            var label = i == 0 ? Lang.T("自动") : i == 1 ? Lang.T("小节") : "1/" + GridChoices[i];
            if (_ui.Button("edgrid" + i, new Rect(r.x + i % 5 * w, y + i / 5 * 42, w - 6, 36),
                label, null, i == grid ? ButtonKind.Primary : ButtonKind.Normal)) settings.EditorGrid = GridChoices[i];
        }

        _preferencesChanged |= before != (settings.EditorAutoAdvance, settings.EditorPagePercent, settings.EditorShowPageLine,
            settings.EditorDirection, settings.EditorEvenSpacing, settings.EditorGrid);
        y += 98;
        if (s.Snapshot.Beats.Count < 2)
        {
            FitLabel(new Rect(r.x, y, 200, 40), Lang.T("临时 BPM"), 14, Text2);
            s.BpmInput = TextBox("edbpm", new Rect(r.x + 220, y, r.width - 220, 40), s.BpmInput);
            s.TemporaryBpm = double.TryParse(s.BpmInput, NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm)
                && bpm >= 20 && bpm <= 1000 ? bpm : 0;
        }
    }
}
