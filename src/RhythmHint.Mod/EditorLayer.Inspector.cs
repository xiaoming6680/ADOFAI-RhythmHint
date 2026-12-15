using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 编辑页右栏（示意页 v2）：选中的音符（时间、位置、前后间隔、来源、键帽、操作）、轨道预览、对照、快捷键。
/// </summary>
internal sealed partial class EditorLayer
{
    // ---------- 右栏：选中的音符、对照 ----------

    private void Inspector(EditSession s, Rect r)
    {
        var tab = s.Tab;
        var card = new Rect(r.x, r.y, r.width, 318);
        var p1 = Build(_pageAt, 0.06f, Motion.Panel.Duration);
        Shifted(28 * (1 - p1), 0, p1, () =>
        {
            Card(card);
            SelectionCard(s, tab, new Rect(card.x + 24, card.y + 20, card.width - 48, card.height - 36));
        });
        var y = card.yMax + 16;

        // 轨道预览占剩下的大部分，对照按行数；各块依次从右边滑进来（快捷键列表挪进右上的抽屉，2026-12-14 用户：界面上尽量不要显示快捷键）
        var refs = RefKeys(s);
        var (trackH, refH) = InspectorHeights(r.yMax - y, refs.Count);
        if (trackH > 0)
        {
            var track = new Rect(r.x, y, r.width, trackH);
            var p2 = Build(_pageAt, 0.10f, Motion.Panel.Duration);
            Shifted(28 * (1 - p2), 0, p2, () => TrackPreview(s, track));
            y = track.yMax + 16;
        }

        var refCard = new Rect(r.x, y, r.width, Mathf.Min(refH, r.yMax - y));
        if (refCard.height > 80)
        {
            var p3 = Build(_pageAt, 0.14f, Motion.Panel.Duration);
            Shifted(28 * (1 - p3), 0, p3, () =>
            {
                Card(refCard);
                RefCard(s, tab, refs, new Rect(refCard.x + 24, refCard.y + 18, refCard.width - 48, refCard.height - 30));
            });
            y = refCard.yMax + 16;
        }
    }

    private static void Card(Rect r)
    {
        Fill(r, CardFill, Ui.CardRadius);
        Stroke(r, CardEdge, 1, Ui.CardRadius);
    }

    private void SelectionCard(EditSession s, EditTab tab, Rect r)
    {
        var doc = tab.Doc;
        var right = r.xMax;
        if (_clipboard != null && _clipboard.Matches(doc))
        {
            var paste = tab.Selected.Count == 0 ? Lang.T("粘贴到原砖位") : Lang.T("粘贴");
            right -= Measure(paste, 13).x + 44;
            ActionButton("paste", right, r.y - 6, paste, "next", "Ctrl V", () => PasteNotes(s));
            right -= 6;
        }

        if (tab.Selected.Count > 0)
        {
            var copy = Lang.T("复制");
            right -= Measure(copy, 13).x + 44;
            ActionButton("copy", right, r.y - 6, copy, "copy", "Ctrl C", () => CopyNotes(s));
        }

        var heading = tab.Selected.Count > 1 ? Lang.T("选中的音符（{0} 个）", tab.Selected.Count) : Lang.T("选中的音符");
        FitLabel(new Rect(r.x, r.y, right - r.x - 8, 20), heading, 13, Text3);
        if (tab.Selected.Count == 0)
        {
            Label(new Rect(r.x, r.y + 40, r.width, 60), Lang.T("点击音符即可选中；在空白处拖动可框选一段。"), 14, Text2, wrap: true, anchor: TextAnchor.UpperLeft);
            return;
        }

        var notes = tab.SelectedNotes();
        var single = tab.Single;
        var beats = s.Snapshot.Beats;

        // 换了选中的音符：时间、位置、间隔从左侧音符区接过来
        var seen = single != null ? single.Id : -2 - notes.Count;
        if (seen != _selSeen)
        {
            _selSeen = seen;
            _selAt = Now;
        }

        var pc = Build(_selAt, 0, Motion.Feedback.Duration);
        Shifted(-10 * (1 - pc), 0, Mathf.Lerp(0.55f, 1, pc), () => SelectionInfo(s, tab, r, notes, single, beats));

        // 键帽：单选时亮出这个音符按的键（多押点选新的键），多选时按下去改所有单押
        KeyCaps(s, tab, r, notes, single);

        // 操作：镜像、还原、确认（待检查的）、下一处待检查
        var by = r.yMax - 32;
        var bx = r.x;
        bx += ActionButton("mirror", bx, by, Lang.T("镜像"), "swap", "M", () => Mirror(s)) + 6;
        bx += ActionButton("revert", bx, by, Lang.T("还原"), "reset", "Backspace", () => Revert(s)) + 6;
        if (notes.Any(n => n.NeedsReview))
        {
            ActionButton("confirm", bx, by, Lang.T("确认"), "check", "Enter", () => ConfirmSelection(s, advance: true));
        }
    }

    private int _selSeen = -1;
    private float _selAt = -10;

    private static void SelectionInfo(EditSession s, EditTab tab, Rect r, IReadOnlyList<EditNote> notes, EditNote? single, IReadOnlyList<BeatLine> beats)
    {
        var doc = tab.Doc;
        var first = notes[0];
        if (single != null)
        {
            Label(new Rect(r.x - 2, r.y + 22, r.width, 50), EditTimeline.Clock(single.HintTime), 40, Text, Face.Display);
            var (measure, beat) = EditTimeline.Position(beats, single.HintTime);
            var where = measure > 0 ? Lang.T("第 {0} 块　第 {1} 小节第 {2} 拍", single.Tile, measure, beat) : Lang.T("第 {0} 块", single.Tile);
            Label(new Rect(r.x, r.y + 74, r.width, 20), where, 13, Text2);
            var prev = single.Id > 0 ? doc.Notes[single.Id - 1] : null;
            var next = single.Id + 1 < doc.Notes.Count ? doc.Notes[single.Id + 1] : null;
            var cw = r.width / 3;
            Stat(new Rect(r.x, r.y + 106, cw, 44), Lang.T("与前一个"), prev != null ? Gap(s, prev.Start, single.Start) : "—");
            Stat(new Rect(r.x + cw, r.y + 106, cw, 44), Lang.T("与后一个"), next != null ? Gap(s, single.Start, next.Start) : "—");
            Stat(new Rect(r.x + (cw * 2), r.y + 106, cw, 44), Lang.T("来源"), Source(single));
        }
        else
        {
            var last = notes[notes.Count - 1];
            Label(new Rect(r.x - 2, r.y + 22, r.width, 50), EditTimeline.Clock(first.HintTime), 25, Text, Face.Display);
            Label(new Rect(r.x, r.y + 56, r.width, 24), Lang.T("至 {0}", EditTimeline.Clock(last.HintTime)), 14, Text2);
            var ms = (last.Start - first.Start) * 1000;
            var span = s.BeatsBetween(first.Start, last.Start);
            var beatText = Math.Round(span, 3) == 1 ? Lang.T("1 拍") : Lang.T("{0:0.###} 拍", span);
            var distance = span > 0 ? beatText + "  " + EditTimeline.Fraction(span, 1) : "—";
            var summary = Lang.T("第 {0} 块至第 {1} 块", first.Tile, last.Tile) + $"   {ms:0.###} ms   " + distance;
            FitLabel(new Rect(r.x, r.y + 86, r.width, 22), summary, 13, Text2);
            if (notes.Count > 2 && Main.Settings.EditorEvenSpacing)
            {
                var gaps = EditMeter.Spacing(notes);
                FitLabel(new Rect(r.x, r.y + 114, r.width, 22),
                    gaps.Even ? Lang.T("匀速 · {0:0.###} ms", gaps.Mean) : Lang.T("不匀速 · {0:0.###}–{1:0.###} ms", gaps.Min, gaps.Max),
                    13, gaps.Even ? Ok : Warn);
            }
            else if (notes.Any(n => n.IsChord) && notes.Any(n => !n.IsChord))
            {
                var chords = notes.Count(n => n.IsChord);
                FitLabel(new Rect(r.x, r.y + 114, r.width, 22), Lang.T("单押 {0} 个，多押 {1} 个。按轨道键时仅修改单押。", notes.Count - chords, chords), 12, Text3);
            }
        }
    }

    private readonly bool[] _capUsed = new bool[8];

    private void KeyCaps(EditSession s, EditTab tab, Rect r, IReadOnlyList<EditNote> notes, EditNote? single)
    {
        var doc = tab.Doc;
        // 键帽：单选时亮出这个音符按的键（多押点选新的键），多选时按下去改所有单押
        var keys = doc.Keys;
        var gap = 8f;
        var capW = Mathf.Min(72, (r.width - (gap * (keys - 1))) / keys);
        var capH = keys > 6 ? 54 : 64;
        var capX = r.x + ((r.width - ((capW * keys) + (gap * (keys - 1)))) / 2);
        var capY = r.y + 164;
        var savedHue = _ui.Hue;
        _ui.Hue = single != null ? NoteColor(single) : Accent;
        // 选中的音符各用了哪些轨道：先扫一遍记下（原来每条轨道都把选中的音符再扫一遍，2026-12-14 主会话审查）
        System.Array.Clear(_capUsed, 0, _capUsed.Length);
        foreach (var n in notes)
        {
            foreach (var l in n.Lanes)
            {
                if (l.Lane >= 0 && l.Lane < _capUsed.Length)
                {
                    _capUsed[l.Lane] = true;
                }
            }
        }

        for (var lane = 0; lane < keys; lane++)
        {
            var on = tab.Pick.Count > 0 ? tab.Pick.Contains(lane) : single != null && single.Lanes.Any(l => l.Lane == lane);
            var state = on ? KeyState.Selected : tab.Pick.Count == 0 && single == null && _capUsed[lane] ? KeyState.InUse : KeyState.Normal;
            var label = lane < doc.KeyLabels.Count ? KeyBindings.Display(doc.KeyLabels[lane]) : (lane + 1).ToString();
            if (_ui.Keycap("cap" + lane, new Rect(capX + (lane * (capW + gap)), capY, capW, capH), label, state, keys > 6 ? 16 : 21, piano: true))
            {
                LaneKey(s, lane);
            }
        }

        _ui.Hue = savedHue;
        if (notes[0].IsChord && notes.All(n => n.Lanes.Count == notes[0].Lanes.Count))
        {
            var hint = tab.Pick.Count > 0 ? Lang.T("已选择 {0} / {1} 个键", tab.Pick.Count, notes[0].Lanes.Count) : Lang.T("多押：依次选择 {0} 个键，即可更改为所选的键。", notes[0].Lanes.Count);
            Label(new Rect(r.x, capY + capH + 6, r.width, 18), hint, 12, Text3, anchor: TextAnchor.MiddleCenter);
        }
    }

    /// <summary>检查器底部的小按钮（图标、字；快捷键悬停时提示），返回宽度。</summary>
    private float ActionButton(string id, float x, float y, string label, string icon, string key, Action run)
    {
        var w = Measure(label, 13).x + 30 + 14;
        var box = new Rect(x, y, w, 32);
        var clicked = _ui.Click(box, out var pressed);
        var hover = _ui.Hover("act" + id, box);
        var r = pressed ? new Rect(box.x, box.y + 1, box.width, box.height) : box;
        Fill(r, With(Color.white, 0.04f + (0.06f * hover) + (pressed ? 0.06f : 0)), 9);
        Icon(new Vector2(r.x + 16, r.center.y), 15, icon, Mix(Text2, Text, hover));
        Label(new Rect(r.x + 30, r.y, w, r.height), label, 13, Mix(Text2, Text, hover));
        _ui.KeyTip("act" + id, box, key);
        if (clicked)
        {
            run();
        }

        return w;
    }

    private static void Stat(Rect r, string label, string value)
    {
        Label(new Rect(r.x, r.y, r.width, 18), label, 12, Text3);
        Label(new Rect(r.x, r.y + 20, r.width, 24), value, 15, Text, Face.Mono, true);
    }

    private static string Gap(EditSession s, double start, double end)
    {
        var ms = Mathf.RoundToInt((float)((end - start) * 1000));
        var fraction = EditTimeline.Fraction(s.BeatsBetween(start, end), 1);
        return fraction.Length > 0 ? ms + " ms " + fraction : ms + " ms";
    }

    private static string Source(EditNote n) =>
        n.Changed ? Lang.T("已修改") : n.NeedsReview ? Lang.T("待检查") : n.Filled ? Lang.T("自动补齐") : Lang.T("原有");

    /// <summary>音符颜色同提示面板：单押橙、双押蓝、三押及以上紫。</summary>
    private static Color NoteColor(EditNote n) => n.Lanes.Count > 2 ? Painter.Purple : n.Lanes.Count > 1 ? Painter.Blue : Painter.Orange;

    private void RefCard(EditSession s, EditTab tab, IReadOnlyList<string> refs, Rect r)
    {
        Label(new Rect(r.x, r.y, r.width, 20), Lang.T("对照"), 13, Text3);
        if (refs.Count > 0)
        {
            if (IconButton("previousDiff", new Rect(r.xMax - 72, r.y - 6, 32, 30), "prev", true)) FindDifference(s, -1);
            if (IconButton("nextDiff", new Rect(r.xMax - 34, r.y - 6, 32, 30), "next", true)) FindDifference(s, 1);
        }

        if (refs.Count == 0)
        {
            Label(new Rect(r.x, r.y + 30, r.width, 40), Lang.T("本关没有可对照的排法或手序。"), 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);
            return;
        }

        var y = r.y + 32;
        foreach (var key in refs)
        {
            if (y + 40 > r.yMax + 4)
            {
                break;
            }

            var row = new Rect(r.x, y, r.width, 40);
            var shown = !s.HiddenRefs.Contains(key);
            var eye = new Rect(row.x, row.y + 9, 22, 22);
            if (_ui.Click(eye))
            {
                if (!s.HiddenRefs.Remove(key))
                {
                    s.HiddenRefs.Add(key);
                }
            }

            // 勾选框：勾上、取消时颜色和勾缓过去
            var on = Motion.Animate("ed:eye:" + key, shown ? 1 : 0, Motion.Feedback);
            Fill(eye, Color.Lerp(With(Color.white, 0.08f), With(Accent, 0.85f), on), 6);
            if (on > 0.02f)
            {
                var a0 = Alpha;
                Alpha = a0 * on;
                Icon(eye.center, 14, "check", Ink);
                Alpha = a0;
            }

            var name = ReferenceTitle(s, key);
            var diff = tab.RefDiff(key);
            var apply = Lang.T("套用到选中");
            var aw = Mathf.Min(Ui.ButtonWidth(apply, null), row.width - 196);
            var nameWidth = row.width - 100 - (tab.Selected.Count > 0 ? aw : 0);
            Label(new Rect(row.x + 34, row.y, nameWidth, 22), Ellipsize(name, 14, nameWidth), 14, shown ? Text : Text3);
            FitLabel(new Rect(row.x + 34, row.y + 20, nameWidth, 18), diff > 0 ? Lang.T("{0} 处不同", diff) : Lang.T("与当前一致"), 12, Text3);
            // 「套用到选中」「整首」平时就有底色和细边（2026-12-14 用户：这两个看起来不像能点；只改这两个）
            if (tab.Selected.Count > 0 && _ui.Button("ref" + key, new Rect(row.xMax - aw - 58, row.y + 4, aw, 32), apply, null, ButtonKind.Normal))
            {
                ApplyReference(s, key, whole: false);
            }

            if (_ui.Button("refall" + key, new Rect(row.xMax - 52, row.y + 4, 52, 32), Lang.T("整首"), null, ButtonKind.Normal))
            {
                ApplyReference(s, key, whole: true);
            }

            y += 48;
        }
    }
}
