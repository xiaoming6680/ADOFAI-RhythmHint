using System;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    private static readonly Color[] PhiraColors = { Accent2, new Color32(100, 200, 255, 255), Purple, Ok, Warn, Rose, Blue, Teal };
    private static Color LineColor(int line) => PhiraColors[line % PhiraColors.Length];

    private static void PhiraIcon(Rect r) => Icon(r, "export-phira", Color.white, r.width * .24f);

    private static float PhiraWidth(Rect whole) => Mathf.Min(1344, whole.width - 80);

    private void PhiraPage(EditSession s, Rect whole, PhiraDraft d)
    {
        var interactive = _ui.Interactive;
        _ui.Interactive &= _packing == null;
        var w = PhiraWidth(whole);
        var x = whole.center.x - w / 2;
        var y = whole.center.y - 454;
        var back = Lang.T("返回");
        var backRect = new Rect(x, y + 6, Ui.ButtonWidth(back, "prev"), 42);
        if (_ui.Button("phiraBack", backRect, back, "prev"))
        {
            ChooseExportFormat(_beforePhira);
            _ui.Interactive = interactive;
            return;
        }
        PhiraIcon(new Rect(backRect.xMax + 24, y, 54, 54));
        Label(new Rect(backRect.xMax + 90, y, 170, 54), "Phira", 32, Text, Face.Display);
        var reset = Lang.T("重置布局");
        var rw = Ui.ButtonWidth(reset, "reset");
        var rx = x + w - rw;
        if (_ui.Button("phiraReset", new Rect(rx, y + 6, rw, 42), reset, "reset")) ApplyLayout(d, null);
        if (d.Previous != null)
        {
            var last = Lang.T("套用上次布局");
            var lw = Ui.ButtonWidth(last, null);
            rx -= lw + 10;
            if (_ui.Button("phiraPrevious", new Rect(rx, y + 6, lw, 42), last)) ApplyLayout(d, d.Previous);
        }

        var song = d.Keys.Length + "K   ·   " + _exportTitle;
        FitLabel(new Rect(backRect.xMax + 204, y, rx - backRect.xMax - 222, 54), song, 16, Text2);
        var left = new Rect(x, y + 78, (w - 20) * .525f, 678);
        var right = new Rect(left.xMax + 20, left.y, w - left.width - 20, left.height);
        Card(left);
        Card(right);
        PhiraPreview(left, d);
        PhiraControls(right, d);
        PhiraFooter(s, new Rect(x, left.yMax + 20, w, 132));
        _ui.Interactive = interactive;
    }

    private void ApplyLayout(PhiraDraft d, PhiraLayout? saved)
    {
        d.Load(saved);
        d.Fine = false;
        PhiraChanged();
    }

    private void PhiraChanged()
    {
        GUIUtility.keyboardControl = 0;
        _exportMessage = _exportPath = "";
    }

    private string PhiraInput(string id, Rect rect, string value)
    {
        var next = TextBox(id, rect, value);
        if (next != value) _exportMessage = _exportPath = "";
        return next;
    }

    private void PhiraPreview(Rect panel, PhiraDraft d)
    {
        var x = panel.x + 26;
        var w = panel.width - 52;
        var y = panel.y + 20;
        Label(new Rect(x, y, 164, 32), Lang.T("布局预览"), 19, Text, Face.Display);
        Label(new Rect(x + 164, y, w - 164, 32), Lang.T("左右拖动按键，点击选中判定线"), 14, Text2, anchor: TextAnchor.MiddleRight);
        var stage = new Rect(x, y + 48, w, w / 1.5f);
        stage.y += (430 - stage.height) / 2;
        Fill(stage, Base, 14);
        Stroke(stage, CardEdge, 1, 14);
        Fill(new Rect(stage.center.x, stage.y, 1, stage.height), Border);
        float Height(int line)
        {
            var v = d.Layout.Y[line];
            return stage.y + stage.height * (.5f - (Math.Abs(v) <= 450 ? (float)v : -300) / 900f);
        }
        foreach (var line in d.Used)
            Fill(new Rect(stage.x, Height(line) - 1, stage.width, 2), With(LineColor(line), d.Scope < 0 ? .64f : .2f));
        if (d.Scope >= 0)
            Fill(new Rect(stage.x, Height(d.Scope) - 1, stage.width, 2), LineColor(d.Scope));
        for (var i = 0; i < d.Keys.Length; i++)
        {
            var line = d.Line(i);
            var h = Height(line);
            var value = d.Layout.X[i];
            var cx = stage.center.x + (Math.Abs(value) <= 675 ? (float)value : 0) * stage.width / 1350;
            var color = With(LineColor(line), d.Scope == -1 || d.Scope == line ? 1 : .72f);
            var speed = d.Layout.Speed[line];
            var travel = Mathf.Max(.12f, (h - stage.y) / stage.height * 12f / (speed > 0 && speed <= 9999 ? (float)speed : 10));
            var phase = Motion.Reduced ? .4f : Mathf.Repeat(Now / travel + .1f + i * .23f, 1);
            Fill(new Rect(cx, stage.y, 1, h - stage.y), With(color, .18f));
            if (h - stage.y > 10)
                Fill(new Rect(cx - 15, stage.y + (h - stage.y - 7) * phase, 30, 7), color, 3);
            var key = new Rect(cx - 20, h > stage.yMax - 48 ? h - 42 : h + 7, 40, 34);
            var drag = DragPhiraKey(stage, key, d, i);
            Fill(key, Surface2, 8);
            Stroke(key, drag ? Text : color, drag ? 2 : 1, 8);
            FitLabelCentered(key, d.Keys[i], 15, drag ? Text : color);
        }

        var legend = new Rect(x, panel.yMax - 172, w, 44);
        if (d.Used.Length == 1)
            FitLabel(legend, Lang.T("所有按键共用一条判定线") + "  #" + d.Used[0], 15, Text2);
        else
        {
            var cell = w / d.Used.Length;
            for (var i = 0; i < d.Used.Length; i++)
            {
                var line = d.Used[i];
                var chip = new Rect(x + cell * i, legend.y, cell - 6, legend.height);
                var selected = d.Scope == line;
                var color = LineColor(line);
                Fill(chip, With(color, selected ? .16f : .05f), 9);
                if (selected || _ui.Over(chip)) Stroke(chip, With(color, .65f), 1, 9);
                var caption = "#" + line + "  " + string.Join(" ", d.Keys.Where((_, k) => d.Line(k) == line));
                FitLabelCentered(chip, caption, 15, color);
                if (_ui.Click(chip))
                {
                    d.Scope = selected ? -1 : line;
                    GUIUtility.keyboardControl = 0;
                }
            }
        }

        y = panel.yMax - 108;
        Fill(new Rect(x, y - 6, w, 1), CardEdge);
        var levelWidth = w * .34f;
        Label(new Rect(x, y + 6, levelWidth, 30), Lang.T("难度标记"), 14, Text2);
        var level = PhiraInput("phiraLevel", new Rect(x, y + 40, levelWidth - 18, 42), d.Level);
        d.Level = level.Length > 40 ? level.Substring(0, 40) : level;
        Label(new Rect(x + levelWidth, y + 6, w - levelWidth, 30), Lang.T("谱面封面"), 14, Text2);
        var cover = new Rect(x + levelWidth, y + 40, w - levelWidth - (d.Cover == null ? 0 : 50), 42);
        if (_ui.Button("phiraCover", cover, d.Cover == null ? Lang.T("默认封面 · 更换") : Ellipsize(d.CoverName, 15, cover.width - 64), "folder"))
        {
            _browserAnchor = cover.center;
            BrowseExportPath(true);
        }
        if (d.Cover != null && _ui.Button("phiraClear", new Rect(cover.xMax + 8, cover.y, 42, 42), "", "reset"))
        {
            d.Cover = null;
            PhiraChanged();
        }
    }

    private static void FitLabelCentered(Rect rect, string value, int size, Color color)
    {
        while (size > 10 && Measure(value, size, Face.Mono, true).x > rect.width - 4) size--;
        Label(rect, Ellipsize(value, size, rect.width - 4, Face.Mono), size, color, Face.Mono, true, TextAnchor.MiddleCenter);
    }

    private bool DragPhiraKey(Rect stage, Rect key, PhiraDraft d, int i)
    {
        var id = GUIUtility.GetControlID(FocusType.Passive);
        var e = Event.current;
        var over = _ui.Over(key);
        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown when over && e.button == 0:
                GUIUtility.hotControl = id;
                GUIUtility.keyboardControl = 0;
                d.Scope = d.Used.Length == 1 ? -1 : d.Line(i);
                e.Use();
                break;
            case EventType.MouseDrag when GUIUtility.hotControl == id && _ui.Interactive:
                var value = d.Layout.X[i];
                var delta = e.delta.x * 1350d / stage.width;
                d.Layout.X[i] = Math.Round(Math.Max(-675, Math.Min(675, (Math.Abs(value) <= 675 ? value : 0) + delta)), 2);
                d.X[i] = Number(d.Layout.X[i]);
                d.Positions = -1;
                PhiraChanged();
                e.Use();
                break;
            case EventType.MouseUp when GUIUtility.hotControl == id:
                GUIUtility.hotControl = 0;
                e.Use();
                break;
        }
        return over || GUIUtility.hotControl == id;
    }

    private void LineSetting(PhiraDraft d, Rect r, string id, string title, string[] fields, double[] data, bool speed)
    {
        var labelWidth = r.width * .28f;
        FitLabel(new Rect(r.x, r.y, labelWidth, r.height), title, 16, Text);
        var line = d.Scope < 0 ? d.Used[0] : d.Scope;
        var mixed = d.Scope < 0 && d.Used.Any(i => !data[i].Equals(data[line]));
        var field = new Rect(r.xMax - 118, r.y, 118, r.height);
        var previous = mixed ? "" : fields[line];
        var value = PhiraInput(id + d.Scope, field, previous);
        if (mixed && GUI.GetNameOfFocusedControl() != id + d.Scope)
            FitLabel(new Rect(field.x + 16, field.y, field.width - 32, field.height), Lang.T("各线不同"), 14, Text3);
        var track = new Rect(r.x + labelWidth, r.y, field.x - r.x - labelWidth - 12, r.height);
        var current = Math.Abs(data[line]) <= 9999 ? (float)data[line] : 0;
        var next = _ui.Slider(id, track, current, speed ? .25f : -450, speed ? 30 : 450,
            speed ? .25f : 5, n => Number(n), valueBox: false);
        if (next != current)
        {
            value = Number(next);
            PhiraChanged();
        }
        if (value == previous) return;
        var v = ParseNumber(value);
        for (var i = 0; i < data.Length; i++)
            if (d.Scope < 0 || d.Scope == i)
            {
                fields[i] = value;
                data[i] = v;
            }
    }

    private int StepButtons(string id, Rect field, float size)
    {
        if (_ui.Button(id + "less", new Rect(field.x - size - 8, field.y, size, field.height), "−")) return -1;
        return _ui.Button(id + "more", new Rect(field.xMax + 8, field.y, size, field.height), "+") ? 1 : 0;
    }

    private void PhiraControls(Rect panel, PhiraDraft d)
    {
        var x = panel.x + 26;
        var y = panel.y + 20;
        var w = panel.width - 52;
        var layout = d.Layout;
        int Preset(string id, string title, string[] names, int current, float top)
        {
            var width = Mathf.Min(w * .71f, Ui.SegmentedWidth(names));
            FitLabel(new Rect(x, top, w - width - 10, 40), title, 16, Text);
            return _ui.Segmented(id, new Rect(x + w - width, top, width, 40), names, current);
        }

        var positions = Preset("phiraX", Lang.T("按键间距"), new[] { Lang.T("标准"), Lang.T("紧凑"), Lang.T("等距铺开") }, d.Positions, y);
        if (positions != d.Positions)
        {
            d.Positions = positions;
            layout.X = PhiraLayout.Positions(d.Keys.Length, positions);
            d.X = layout.X.Select(Number).ToArray();
            PhiraChanged();
        }
        var grouping = Preset("phiraGroup", Lang.T("分线方式"), new[] { Lang.T("共用一条线"), Lang.T("按左右手"), Lang.T("每轨独立") }, d.Grouping, y + 52);
        if (grouping != d.Grouping)
        {
            d.Grouping = grouping;
            layout.Lines = PhiraLayout.Assignments(d.Keys.Length, grouping);
            d.Lines = layout.Lines.Select(i => i.ToString()).ToArray();
            d.Scope = -1;
            d.RefreshLines();
            PhiraChanged();
        }

        var toggle = new Rect(x, panel.yMax - 84, w, 58);
        Fill(toggle, With(Color.white, .04f + .04f * _ui.Hover("phiraFine", toggle)), 12);
        Icon(new Vector2(x + 25, toggle.center.y), 18, "sliders", Accent);
        Label(new Rect(x + 46, toggle.y, w - 92, toggle.height), Lang.T("逐轨微调"), 16, Text, bold: true);
        Icon(new Vector2(toggle.xMax - 25, toggle.center.y), 16, "chev", Text2, d.Fine ? 0 : 180);
        if (_ui.Click(toggle))
        {
            d.Fine = !d.Fine;
            GUIUtility.keyboardControl = 0;
        }

        y += 114;
        Fill(new Rect(x, y, w, 1), CardEdge);
        if (!d.Fine)
        {
            if (d.Used.Length > 1)
            {
                Label(new Rect(x, y + 36, w, 32), Lang.T("调节范围"), 15, Text2);
                var tabs = new Rect(x, y + 82, Mathf.Min(w, Ui.SegmentedWidth(d.Scopes)), 42);
                var v = _ui.Segmented("phiraScope", tabs, d.Scopes, 1 + Array.IndexOf(d.Used, d.Scope), out var clicked);
                if (clicked)
                {
                    d.Scope = v == 0 ? -1 : d.Used[v - 1];
                    GUIUtility.keyboardControl = 0;
                }
            }
            else
            {
                Label(new Rect(x, y + 60, w, 46), Lang.T("判定线") + "  #" + d.Used[0], 20, Text, Face.Display);
            }
            LineSetting(d, new Rect(x, y + 170, w, 46), "phiraY", Lang.T("判定线高度 Y"), d.Y, layout.Y, false);
            LineSetting(d, new Rect(x, y + 252, w, 46), "phiraSpeed", Lang.T("下落速度"), d.Speed, layout.Speed, true);
            FitLabel(new Rect(x, y + 338, w, 52), d.Used.Length > 1 ? Lang.T("同色按键共用高度和速度。分线后，点按键单独调。") : Lang.T("分线后，可以分别调整左右手的高度和速度。"), 14, Text2);
            return;
        }
        var pos = w * .23f;
        var line = w * .63f;
        Label(new Rect(x, y + 6, pos, 36), Lang.T("按键"), 14, Text2);
        Label(new Rect(x + pos, y + 6, line - pos, 36), Lang.T("水平位置 X"), 14, Text2);
        Label(new Rect(x + line, y + 6, w - line, 36), Lang.T("判定线") + "  0–23", 14, Text2);
        y += 46;
        var dy = 394f / d.Keys.Length;
        var height = Mathf.Min(46, dy - 8);
        for (var i = 0; i < d.Keys.Length; i++)
        {
            var top = y + i * dy + (dy - height) / 2;
            var color = LineColor(d.Line(i));
            var row = new Rect(x - 8, top - 3, w + 16, height + 6);
            if (d.Scope == d.Line(i) || _ui.Over(row)) Fill(row, With(color, .09f), 10);
            var key = new Rect(x, top, pos - 14, height);
            Fill(new Rect(x, key.center.y - 10, 4, 20), color, 2);
            FitLabel(new Rect(x + 16, top, pos - 30, height), d.Keys[i], 16, color);
            if (_ui.Click(key))
            {
                d.Scope = d.Used.Length == 1 ? -1 : d.Line(i);
                GUIUtility.keyboardControl = 0;
            }
            var value = PhiraInput("phiraX" + i, new Rect(x + pos, top, line - pos - 20, height), d.X[i]);
            if (value != d.X[i])
            {
                d.X[i] = value;
                layout.X[i] = ParseNumber(value);
                d.Positions = -1;
            }

            var box = new Rect(x + line + 42, top, w - line - 84, height);
            var next = PhiraInput("phiraLine" + i, box, d.Lines[i]);
            var step = StepButtons("phiraLine" + i, box, 34);
            if (step != 0)
            {
                next = Mathf.Clamp(d.Line(i) + step, 0, PhiraLayout.LineCount - 1).ToString();
                PhiraChanged();
            }
            if (next != d.Lines[i])
            {
                d.Lines[i] = next;
                layout.Lines[i] = int.TryParse(next, out var number) ? number : -1;
                d.Grouping = -1;
                d.Scope = d.Line(i);
                d.RefreshLines();
            }
        }
    }

    private void PhiraFooter(EditSession s, Rect panel)
    {
        Card(panel);
        var x = panel.x + 26;
        const float labelHeight = 30, gap = 10, fieldHeight = 46;
        var y = panel.center.y - (labelHeight + gap + fieldHeight) / 2;
        Rect Caption(float width) => new(x, y, width, labelHeight);
        Rect Field(float width) => new(x, y + labelHeight + gap, width, fieldHeight);

        var w = (panel.width - 320) * .38f;
        Label(Caption(w), Lang.T("文件名"), 14, Text2);
        var stem = NameField("exportName", Field(w), DisplayStem(ExportFormat.Phira), ".pez");
        if (_ui.Interactive && stem != _exportStem)
        {
            _exportStem = stem;
            _exportMessage = _exportPath = "";
        }

        x += w + 20;
        Label(Caption(w), Lang.T("保存位置"), 14, Text2);
        var folder = Field(w);
        if (_ui.Button("phiraFolder", folder, Ellipsize(_exportFolder, 15, w - 62), "folder"))
        {
            _browserAnchor = folder.center;
            BrowseForExport();
        }

        x += w + 20;
        const float actionWidth = 226;
        var offset = panel.xMax - 26 - actionWidth - 20 - x;
        FitLabel(Caption(offset), Lang.T("音乐偏移（毫秒）"), 14, Text2);
        _exportOffset = PhiraInput("exportOffset", Field(offset), _exportOffset);

        x += offset + 20;
        ExportAction(s, ExportFormat.Phira, Caption(actionWidth), Field(actionWidth));
    }
}
