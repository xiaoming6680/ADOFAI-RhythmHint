using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 编辑页（示意页 v2 第 2 页）：顶栏（返回、曲名、键数、未保存、撤销重做、待检查、从此处试玩、导出、保存、手序信息），
/// 左边音符区为主角（EditorLayer.Field.cs），右边只放选中的音符和对照，底部浮动的播放胶囊（EditorLayer.Transport.cs）。
/// </summary>
internal sealed partial class EditorLayer
{
    private const float Margin = 36;
    private const float InspectorWidth = 396;
    private const float HeaderTop = 22;
    private const float HeaderHeight = 52;

    private float _viewSpeed;
    private bool _drawer;      // 手序信息抽屉开着
    private EditClipboard? _clipboard;
    private double _viewTarget = double.NaN; // 判定线要平滑滚到的时间（键盘换选中、点概览条）

    // 卡片和音符区的底：几乎不透明的深色，落在背景哪一处都一样深（2026-12-14 用户：各个卡片的透明度不对。原来白色 3.5%，透出底下的颜色）
    private static readonly Color CardFill = new(0.068f, 0.072f, 0.09f, 0.9f);
    private static readonly Color CardEdge = new(1, 1, 1, 0.07f);

    private readonly List<string> _shownRefs = new();

    private void EditPage(EditSession s, Rect whole)
    {
        // 背景和曲库同一套：这一关封面颜色的柔光铺满整个窗口，再整体压暗一层，卡片和音符区在哪都一样深
        // （2026-12-14 用户：整个背景的渐变不对。原来右上角铺一块模糊的试听图，左上和下面露出硬边，卡片落在不同地方深浅不一）
        var lib = s.Artwork;
        Fill(whole, Base);
        Ambient(whole, PaletteOf(lib, lib.Hue), _directSwap ? 1 : Build(_pageAt, 0, 0.9f));
        Fill(whole, With(Base, 0.3f));
        SmoothView(s);

        var header = new Rect(Margin, HeaderTop, whole.width - (Margin * 2), HeaderHeight);
        var body = new Rect(Margin, header.yMax + 24, whole.width - (Margin * 2), whole.height - header.yMax - 24 - 156);
        // 音符区按内容宽度排，和右栏合成一块放在正中（2026-12-14 用户：整个界面应更靠中，中间不应留出一大片空白）；
        // 切键数、显示或隐藏对照时宽度变了，位置和宽度缓过去
        const float columnGap = 48;
        _shownRefs.Clear();
        foreach (var key in s.Doc.References.Keys)
        {
            if (!s.HiddenRefs.Contains(key)) _shownRefs.Add(key);
        }
        var shownRefs = _shownRefs.Count;
        var room = body.width - InspectorWidth - columnGap;
        var fieldW = Mathf.Min(FieldLayout.Width(s.Doc.Keys, shownRefs), room);
        var blockX = body.x + ((body.width - (fieldW + columnGap + InspectorWidth)) / 2);
        if (!Motion.Reduced)
        {
            fieldW = Motion.Animate("ed:fieldw", fieldW, Motion.Panel);
            blockX = Motion.Animate("ed:blockx", blockX, Motion.Panel);
        }

        var field = new Rect(blockX, body.y, fieldW, body.height);
        var inspector = new Rect(field.xMax + columnGap, body.y, InspectorWidth, body.height);
        // 分批搭起来：音符区从判定线往上展开，右栏卡片一张张从右边滑进来，播放胶囊从中间往两边展开，顶栏淡入
        Field(s, field, Build(_pageAt, 0.08f, 0.7f));
        Inspector(s, inspector);
        Transport(s, new Rect(Margin, whole.height - 146, whole.width - (Margin * 2), 118), Build(_pageAt, 0.12f, Motion.Panel.Duration));
        var ph = Build(_pageAt, 0, 0.5f);
        Shifted(0, 0, ph, () => Header(s, header));
    }

    /// <summary>键盘换选中、点概览条时判定线平滑滚过去（播放中跟着音乐，不滚）。</summary>
    private void SmoothView(EditSession s)
    {
        if (double.IsNaN(_viewTarget) || _player.Playing)
        {
            _viewSpeed = 0;
            return;
        }

        if (!Repaint)
        {
            return;
        }

        // 只在暂停浏览时跟随目标，播放中的画面仍按歌曲时钟。用相对误差避免长曲尾部丢失精度。
        var error = (float)(s.ViewTime - _viewTarget);
        Motion.Navigation.Step(ref error, ref _viewSpeed, 0, Motion.FrameSeconds);
        s.ViewTime = _viewTarget + error;
        if (Motion.Reduced || (Math.Abs(error) < 0.0005f && Math.Abs(_viewSpeed) < 0.01f))
        {
            _viewSpeed = 0;
            s.ViewTime = _viewTarget;
            _viewTarget = double.NaN;
        }
    }

    private static Color EaseColor(string id, Color target) =>
        new(Motion.Animate(id + "r", target.r, Motion.Page), Motion.Animate(id + "g", target.g, Motion.Page), Motion.Animate(id + "b", target.b, Motion.Page), 1);

    // ---------- 顶栏 ----------

    private void Header(EditSession s, Rect r)
    {
        var tab = s.Tab;
        var doc = tab.Doc;
        // 返回曲库：只画箭头（快捷键 Esc 悬停时提示，2026-12-14 用户：界面上尽量不要显示快捷键）
        var back = new Rect(r.x, r.y + 6, 40, 40);
        var hover = _ui.Hover("back", back);
        Fill(back, With(Color.white, 0.05f + (0.06f * hover)), 20);
        Icon(back.center, 18, "prev", Mix(Text2, Text, hover));
        _ui.KeyTip("back", back, "Esc");
        if (_ui.Click(back))
        {
            ShowLibrary(fromEdit: true);
            return;
        }

        // 小封面：曲库的大封面飞到这里（飞的时候先不画）
        if (!(_coverMoving && _flightToEdit))
        {
            var lib = s.Artwork;
            CoverArt(EditThumb, lib.Cover, lib.Hue, lib.FallbackPoints, 10);
        }

        var titleX = EditThumb.xMax + 14;
        // 曲名、曲师、作者去掉 Unity 富文本标签再显示（2026-12-14 用户截图：标题显示成「deleted</size>」）；文档里照原样保存
        var song = CustomFingering.PlainText(doc.Song);
        var title = song.Length > 0 ? song : Lang.T("未命名");
        var titleLimit = Mathf.Clamp(r.width - 1330, 140, 420);
        var titleW = Mathf.Min(Measure(title, 25, Face.Display).x, titleLimit);
        Wipe(new Rect(titleX, r.y + 2, titleW + 4, 32), Ellipsize(title, 25, titleW, Face.Display), 25, Text, Face.Display, Build(_pageAt, 0.12f, 0.6f));
        var artist = CustomFingering.PlainText(doc.Artist);
        var sub = doc.Author.Length > 0 ? Lang.T("{0}　{1} 的手序", artist, CustomFingering.PlainText(doc.Author)) : artist;
        Label(new Rect(titleX, r.y + 32, titleLimit, 20), Ellipsize(sub, 13, titleLimit), 13, Text3);

        // 键数
        var keyLabels = new[] { "4K", "6K", "8K" };
        var segX = titleX + Mathf.Max(titleW, Mathf.Min(Measure(sub, 13).x, titleLimit)) + 28;
        var seg = new Rect(segX, r.y + 8, Ui.SegmentedWidth(keyLabels), 36);
        var current = Array.IndexOf(KeyLayout.Modes, doc.Keys);
        var picked = _ui.Segmented("keys", seg, keyLabels, current);
        if (picked != current && picked >= 0)
        {
            SwitchKeys(s, KeyLayout.Modes[picked]);
            return;
        }

        // 右边从右往左排：手序信息、保存、导出、从此处试玩、待检查、重做、撤销、未保存
        var x = r.xMax;
        var info = new Rect(x - 40, r.y + 6, 40, 40);
        if (_ui.Button("info", info, string.Empty, "sliders", ButtonKind.Ghost))
        {
            _drawerTab = 0;
            _drawer = !_drawer;
        }

        _ui.KeyTip("info", info, Lang.T("手序信息与快捷键"));

        x = info.x - 12;
        var saveLabel = Lang.T("保存");
        var saveW = Ui.ButtonWidth(saveLabel, "save", true) + 24;
        var saveRect = new Rect(x - saveW, r.y + 4, saveW, 44);
        _saveAnchor = saveRect.center;
        if (_ui.Button("save", saveRect, saveLabel, "save", ButtonKind.Primary, true))
        {
            Save(s);
        }

        _ui.KeyTip("save", saveRect, "Ctrl S");

        x = saveRect.x - 12;
        var export = Lang.T("导出");
        var exportW = Ui.ButtonWidth(export, "share") + 12;
        var exportRect = new Rect(x - exportW, r.y + 6, exportW, 40);
        if (_ui.Button("openExport", exportRect, export, "share"))
        {
            OpenExport(s);
            return;
        }

        _ui.KeyTip("openExport", exportRect, Lang.T("导出手序或谱包"));
        x = exportRect.x - 12;

        var trialLabel = Lang.T("从此处试玩");
        var trialW = Ui.ButtonWidth(trialLabel, "flag") + 16;
        var trialRect = new Rect(x - trialW, r.y + 6, trialW, 40);
        if (_ui.Button("trial", trialRect, trialLabel, "flag"))
        {
            StartTrial(s);
        }

        _ui.KeyTip("trial", trialRect, "T");

        x = trialRect.x - 12;

        var reviews = Reviews(s);
        if (reviews.Count > 0)
        {
            var label = Lang.T("待检查 {0}", reviews.Count);
            var w = Measure(label, 14, Face.Body, true).x + 28;
            var rr = new Rect(x - w, r.y + 6, w, 40);
            var h = _ui.Hover("review", rr);
            Fill(rr, With(Warn, 0.13f + (0.06f * h)), 12);
            Stroke(rr, With(Warn, 0.35f), 1, 12);
            Label(new Rect(rr.x + 14, rr.y, w, rr.height), label, 14, Warn, bold: true);
            _ui.KeyTip("review", rr, "N");
            if (_ui.Click(rr))
            {
                NextReview(s);
            }

            x = rr.x - 14;
        }

        var redo = new Rect(x - 38, r.y + 7, 38, 38);
        if (IconButton("redo", redo, "roll", tab.History.CanRedo))
        {
            Redo(s);
        }

        _ui.KeyTip("redo", redo, "Ctrl Y");

        var undo = new Rect(redo.x - 42, r.y + 7, 38, 38);
        if (IconButton("undo", undo, "reset", tab.History.CanUndo))
        {
            Undo(s);
        }

        _ui.KeyTip("undo", undo, "Ctrl Z");

        x = undo.x - 18;
        var changed = StatsOf(s).Changed;
        var dirty = tab.History.Dirty || doc.MetaDirty;
        var status = dirty ? Lang.T("{0} 处修改未保存", changed)
            : doc.NeedsRepairCopy ? (doc.AutoFilledHits == doc.Hits.Count ? Lang.T("自动排键") : Lang.T("自动补齐"))
            : changed > 0 || doc.SavedBase.Length > 0 ? Lang.T("已保存") : Lang.T("与原手序一致");
        var sw = Measure(status, 13).x;
        if (x - sw > seg.xMax + 116)
        {
            Circle(new Vector2(x - sw - 12, r.center.y), 4, dirty ? Warn : Ok);
            Label(new Rect(x - sw, r.y, sw + 4, r.height), status, 13, Text3);
            x -= sw + 36;
        }

        var tools = Lang.T("编辑工具");
        var toolsW = Mathf.Min(Ui.ButtonWidth(tools, null) + 4, x - seg.xMax - 12);
        if (toolsW > 64 && _ui.Button("edittools", new Rect(seg.xMax + 12, seg.y, toolsW, 36), tools, null))
        {
            _drawerTab = 2;
            _drawer = true;
        }
    }

    private bool IconButton(string id, Rect r, string icon, bool enabled)
    {
        // 按下时往下沉一像素、底色再亮一档（按钮的样子不变，2026-12-14 用户：不是所有按钮都必须看着能点）
        var clicked = _ui.Click(r, out var pressed);
        var hover = enabled ? _ui.Hover(id, r) : 0;
        var down = pressed && enabled;
        var body = down ? new Rect(r.x, r.y + 1, r.width, r.height) : r;
        Fill(body, With(Color.white, 0.04f + (0.07f * hover) + (down ? 0.06f : 0)), 10);
        Icon(body.center, 18, icon, enabled ? Mix(Text2, Text, hover) : With(Text3, 0.45f));
        return clicked && enabled;
    }

    // ---------- 操作 ----------

    /// <summary>落下一次编辑；不合法时说明原因，没变化时不进撤销记录。</summary>
    private bool Apply(EditSession s, EditChange? change, string failure)
    {
        if (change == null)
        {
            Toast(failure, false);
            return false;
        }

        RememberLanes(s.Doc, change); // 换了键的音符从原来的轨道滑过去
        if (!s.History.Apply(change))
        {
            return false;
        }

        s.Tab.Pick.Clear();
        s.Touched(s.Tab);
        return true;
    }

    private void CopyNotes(EditSession s)
    {
        if (s.Tab.Selected.Count == 0) { Toast(Lang.T("请先选中音符。"), false); return; }
        _clipboard = new EditClipboard(s.Doc, s.Tab.SelectedNotes());
        Toast(Lang.T("已复制 {0} 个音符的手序。", _clipboard.Count), true);
    }

    private void PasteNotes(EditSession s)
    {
        if (_clipboard == null || !_clipboard.Matches(s.Doc))
        {
            Toast(Lang.T("请先复制本谱的手序。"), false);
            return;
        }

        var error = _clipboard.Plan(s.Doc, s.Tab.Selected, out var ids, out var change);
        if (error != PasteError.None)
        {
            Toast(error switch
            {
                PasteError.Lane => Lang.T("目标键数没有对应的外侧轨道。"),
                PasteError.Group => Lang.T("多押分组或按键数量不同，无法粘贴。"),
                _ => Lang.T("请选择起点或相同数量的音符。"),
            }, false);
            return;
        }

        if (change!.Count > 0) Apply(s, change, string.Empty);
        s.Tab.ClearSelection();
        foreach (var id in ids) s.Tab.Selected.Add(id);
        s.Tab.Anchor = ids[0];
        if (!_player.Playing) Reveal(s, s.Doc.Notes[ids[0]].Start);
        Toast(Lang.T("已粘贴 {0} 个音符的手序。", ids.Length), true);
    }

    // 键帽和键盘共用预选。按齐才改，避免同一帧按下两个键时把第二个键分给下一音。
    private void LaneKey(EditSession s, int lane)
    {
        var tab = s.Tab;
        if (tab.Selected.Count == 0)
        {
            Toast(Lang.T("请先选中音符。"), false);
            return;
        }

        if (lane < _laneFlash.Length) _laneFlash[lane] = Now;
        var notes = tab.SelectedNotes();
        if (notes.All(n => n.IsChord))
        {
            var count = notes[0].Lanes.Count;
            if (notes.Any(n => n.Lanes.Count != count))
            {
                Toast(Lang.T("请选择按键数量相同的多押。"), false);
                return;
            }

            if (!tab.Pick.Remove(lane)) tab.Pick.Add(lane);
            if (tab.Pick.Count < count) return;
            var set = EditOps.Set(s.Doc, notes, tab.Pick);
            tab.Pick.Clear();
            if (set == null) { Toast(Lang.T("无法更改为所选的键。"), false); return; }
            if (s.Doc.Confirm(notes.Where(n => !set.ContainsKey(n.Id))) > 0) s.Touched(tab);
            Apply(s, set, string.Empty);
        }
        else
        {
            var change = EditOps.PressLane(s.Doc, notes, lane, out var kept);
            if (kept.Count > 0 && s.Doc.Confirm(kept) > 0) s.Touched(tab);
            Apply(s, change, Lang.T("无法更改到此轨道。"));
        }

        if (Main.Settings.EditorAutoAdvance && tab.Selected.Count == 1) Step(s, 1, extend: false);
    }

    private void SwitchAccent(EditSession s, AccentStrength? mode)
    {
        if (mode == s.Mode) return;
        var selected = new HashSet<int>(s.Tab.SelectedNotes().Select(n => n.Tile));
        ResetFieldState();
        _fieldAt = Now;
        AfterSwitch(s.SwitchTo(4, mode));
        s.Tab.ClearSelection();
        foreach (var n in s.Doc.Notes)
            if (selected.Contains(n.Tile)) s.Tab.Selected.Add(n.Id);
        if (s.Tab.Selected.Count > 0) s.Tab.Anchor = s.Tab.Selected.Min;
    }

    private void FindDifference(EditSession s, int direction)
    {
        var tab = s.Tab;
        var shown = s.Doc.References.Keys.Where(k => !s.HiddenRefs.Contains(k)).ToList();
        var count = s.Doc.Notes.Count;
        var from = tab.Selected.Count == 0 ? s.FirstAtOrAfter(s.ViewTime) - direction
            : direction > 0 ? tab.Selected.Max : tab.Selected.Min;
        for (var i = 1; i <= count; i++)
        {
            var id = (from + direction * i + count * 2) % count;
            var n = s.Doc.Notes[id];
            if (!shown.Any(k => s.Doc.ReferenceLanes(n, k) is { } r && !EditTab.SameLanes(r, n.Lanes))) continue;
            tab.Select(id);
            Reveal(s, n.Start);
            return;
        }

        Toast(Lang.T("与当前一致"), true);
    }

    private void Mirror(EditSession s)
    {
        if (s.Tab.Selected.Count == 0)
        {
            Toast(Lang.T("请先选中音符。"), false);
            return;
        }

        Apply(s, EditOps.Mirror(s.Doc, s.Tab.SelectedNotes()), Lang.T("无法镜像选中的音符。"));
    }

    private void ShiftLanes(EditSession s, int delta)
    {
        if (s.Tab.Selected.Count == 0)
        {
            return;
        }

        Apply(s, EditOps.Shift(s.Doc, s.Tab.SelectedNotes(), delta), delta < 0 ? Lang.T("已位于最左侧的轨道。") : Lang.T("已位于最右侧的轨道。"));
    }

    private void Revert(EditSession s)
    {
        if (s.Tab.Selected.Count == 0)
        {
            return;
        }

        Apply(s, EditOps.Revert(s.Tab.SelectedNotes()), Lang.T("无法还原。"));
    }

    /// <summary>选中的待检查音符记成看过（Enter），然后跳到下一处待检查。</summary>
    private void ConfirmSelection(EditSession s, bool advance)
    {
        if (s.Doc.Confirm(s.Tab.SelectedNotes()) > 0)
        {
            s.Touched(s.Tab);
        }

        if (advance)
        {
            NextReview(s);
        }
    }

    private void NextReview(EditSession s)
    {
        var list = s.Doc.ReviewList();
        var from = s.Tab.Selected.Count > 0 ? s.Tab.Selected.Max : -1;
        var next = EditDocument.NextReview(list, from);
        if (next < 0)
        {
            Toast(Lang.T("已没有待检查的音符。"), true);
            return;
        }

        // 连着的一段一起选上
        var tab = s.Tab;
        tab.Select(next);
        for (var i = next + 1; i < s.Doc.Notes.Count && s.Doc.Notes[i].NeedsReview; i++)
        {
            tab.Selected.Add(i);
        }

        Reveal(s, s.Doc.Notes[next].HintTime);
    }

    private void Undo(EditSession s)
    {
        RememberStep(s, s.History.NextUndo);
        var ids = s.History.Undo();
        AfterHistory(s, ids);
    }

    private void Redo(EditSession s)
    {
        RememberStep(s, s.History.NextRedo);
        var ids = s.History.Redo();
        AfterHistory(s, ids);
    }

    /// <summary>撤销、重做前记下要变的音符现在的键（之后从这里滑过去）。</summary>
    private void RememberStep(EditSession s, EditStep? step)
    {
        if (step == null)
        {
            return;
        }

        foreach (var c in step.Changes)
        {
            SlideFrom(s.Doc.Notes[c.Note]);
        }
    }

    private void AfterHistory(EditSession s, IReadOnlyList<int>? ids)
    {
        if (ids == null || ids.Count == 0)
        {
            return;
        }

        var tab = s.Tab;
        tab.ClearSelection();
        foreach (var id in ids)
        {
            tab.Selected.Add(id);
        }

        tab.Anchor = ids.Min();
        s.Touched(tab);
        Reveal(s, s.Doc.Notes[ids.Min()].HintTime);
    }

    private void ApplyReference(EditSession s, string key, bool whole)
    {
        var name = EditSession.RefName(key);
        if (!whole)
        {
            var change = EditOps.Reference(s.Doc, s.Tab.SelectedNotes(), key);
            if (change != null && change.Count == 0)
            {
                Toast(Lang.T("所选音符与「{0}」相同，或分组不同，无法套用。", name), false);
                return;
            }

            Apply(s, change, Lang.T("无法套用「{0}」。", name));
            return;
        }

        _modal = new Modal(Lang.T("套用到整首"), Lang.T("整首中分组相同的音符都将改用这份手序的键位。此操作可撤销。"),
            (Lang.T("套用"), ButtonKind.Primary, () =>
            {
                _modal = null;
                var change = EditOps.Reference(s.Doc, s.Doc.Notes, key);
                if (Apply(s, change, Lang.T("无法套用「{0}」。", name)))
                {
                    Toast(Lang.T("已套用「{0}」，共更改 {1} 个音符。", name, change!.Count), true);
                }
                else if (change != null)
                {
                    Toast(Lang.T("当前手序已与「{0}」一致。", name), true);
                }
            }
        ),
            (Lang.T("取消"), ButtonKind.Normal, () => _modal = null))
        { Kind = PromptKind.Apply, Subject = name };
    }

    private void SwitchKeys(EditSession s, int keys)
    {
        var at = s.Tab.Selected.Count > 0 ? s.Doc.Notes[s.Tab.Selected.Min].HintTime : s.ViewTime;
        _fieldAt = Now; // 音符区换成新的键数后重新淡入
        ResetFieldState();
        try
        {
            AfterSwitch(s.Switch(keys));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Main.Mod.Logger.LogException(ex);
            Toast(Lang.T("无法切换到 {0} 键：{1}", keys, ex.Message), false);
            return;
        }

        if (_clipboard != null && _clipboard.Matches(s.Doc))
        {
            s.Tab.ClearSelection();
        }
        else if (s.Tab.Selected.Count == 0)
        {
            var near = s.FirstAtOrAfter(at - 0.001);
            if (near < s.Doc.Notes.Count)
            {
                s.Tab.Select(near);
            }
        }
    }

    /// <summary>真正写进手序文件夹（保存对话框确认以后）。</summary>
    private bool SaveNow(EditSession s, EditSaver.Input input, EditSaver.Target target)
    {
        var tab = s.Tab;
        try
        {
            var at = DateTimeOffset.Now;
            var name = EditSaver.SaveAs(tab.Doc, tab.History, SaveFolder, at, input, target);
            if (name == null)
            {
                s.FileChanged(target.Name, savedAt: null);
                _saveNameFor = null;
                _saveTarget = null;
                Toast(Lang.T("保存位置的文件已发生变化，请重新确认。"), false);
                return false;
            }

            s.FileChanged(name, at);
            tab.Restored = null;
            s.Touched(tab);
            s.WriteDrafts(force: true);
            Toast(Lang.T("已保存为 {0}", name), true);
            Main.Mod.Logger.Log($"手序编辑器：已保存 {name}（{tab.Doc.Keys} 键，{tab.Doc.Stats().Changed} 处修改）");
            UseSaved(s, name);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _saveError = SaveFailure(ex);
            Main.Mod.Logger.Warning($"手序编辑器：保存失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 玩家在 F8 里给这一关选过别的文件时，改成刚存的这份（否则存了也用不上）。没选过时游戏照常自动认出新文件。
    /// 存的键数和当前用的不同时也照样改（2026-12-14 用户确认保持）。
    /// </summary>
    private static void UseSaved(EditSession s, string name)
    {
        var settings = Main.Settings;
        var chosen = FingeringSource.ChosenFor(settings, s.Chart);
        if (chosen == null || string.Equals(chosen, name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        FingeringSource.Remember(settings, s.Chart, name);
        settings.Save(Main.Mod);
    }

    /// <summary>选中前一个、后一个音符（↑ 是往后，时间往上走）；extend 时连选。</summary>
    private void Step(EditSession s, int delta, bool extend)
    {
        var tab = s.Tab;
        var count = s.Doc.Notes.Count;
        if (count == 0)
        {
            return;
        }

        int target;
        if (tab.Selected.Count == 0)
        {
            target = Mathf.Clamp(s.FirstAtOrAfter(s.ViewTime - 0.001), 0, count - 1);
        }
        else if (extend && tab.Anchor >= 0)
        {
            // 连选：动的是离起点远的那一头
            var end = tab.Selected.Max == tab.Anchor ? tab.Selected.Min : tab.Selected.Max;
            target = Mathf.Clamp(end + delta, 0, count - 1);
        }
        else
        {
            target = Mathf.Clamp((delta > 0 ? tab.Selected.Max : tab.Selected.Min) + delta, 0, count - 1);
        }

        tab.Select(target, extend);
        if (_player.Playing) return;
        var time = s.Doc.Notes[target].Start;
        if (delta > 0 && Main.Settings.EditorAutoAdvance)
        {
            var view = double.IsNaN(_viewTarget) ? s.ViewTime : _viewTarget;
            var threshold = Mathf.Clamp(Main.Settings.EditorPagePercent, 20, 95) / 100.0;
            if (time >= view + _fieldSpan.Above * threshold)
                SeekView(s, time - _fieldSpan.Above * Math.Min(0.2, threshold / 2));
            else if (time < view) Reveal(s, time);
        }
        else Reveal(s, time);
    }

    /// <summary>让这个时间出现在音符区里（已经看得见就不动），平滑滚过去。</summary>
    private void Reveal(EditSession s, double time)
    {
        var (below, above) = _fieldSpan;
        var view = double.IsNaN(_viewTarget) ? s.ViewTime : _viewTarget;
        if (time >= view - (below * 0.4) && time <= view + (above * 0.75))
        {
            return;
        }

        SeekView(s, Math.Max(0, time - (above * 0.25)));
    }

    // ---------- 快捷键 ----------

    private void EditKeys(EditSession s)
    {
        var doc = s.Doc;
        if (Ctrl)
        {
            if (Pressed(KeyCode.C)) CopyNotes(s);
            else if (Pressed(KeyCode.V)) PasteNotes(s);
            else if (Pressed(KeyCode.Z))
            {
                if (Shift)
                {
                    Redo(s);
                }
                else
                {
                    Undo(s);
                }
            }
            else if (Pressed(KeyCode.Y))
            {
                Redo(s);
            }
            else if (Pressed(KeyCode.S))
            {
                Save(s);
            }
            else if (Pressed(KeyCode.A))
            {
                s.Tab.ClearSelection();
                for (var i = 0; i < doc.Notes.Count; i++)
                {
                    s.Tab.Selected.Add(i);
                }

                s.Tab.Anchor = 0;
            }

            return;
        }

        // 轨道键最先认（玩家可能把 M、N、T、空格设成了轨道键）
        var handled = false;
        for (var lane = 0; lane < doc.Keys && lane < doc.KeyLabels.Count; lane++)
        {
            var key = KeyCodes.Parse(doc.KeyLabels[lane]);
            if ((key != KeyCode.None && Pressed(key)) || (lane < 9 && Pressed(KeyCode.Alpha1 + lane) && !LaneLabelUses(doc, KeyCode.Alpha1 + lane)))
            {
                LaneKey(s, lane);
                handled = true;
                if (s.Tab.Pick.Count == 0) break;
            }
        }

        if (handled) return;
        if (Pressed(KeyCode.Space))
        {
            TogglePlay(s);
        }
        else if (Pressed(KeyCode.UpArrow))
        {
            Step(s, 1, Shift);
        }
        else if (Pressed(KeyCode.DownArrow))
        {
            Step(s, -1, Shift);
        }
        else if (Pressed(KeyCode.LeftArrow) && Shift)
        {
            ShiftLanes(s, -1);
        }
        else if (Pressed(KeyCode.RightArrow) && Shift)
        {
            ShiftLanes(s, 1);
        }
        else if (Pressed(KeyCode.LeftArrow) || Pressed(KeyCode.RightArrow))
        {
            FindDifference(s, Pressed(KeyCode.LeftArrow) ? -1 : 1);
        }
        else if (Pressed(KeyCode.M))
        {
            Mirror(s);
        }
        else if (Pressed(KeyCode.N))
        {
            NextReview(s);
        }
        else if (Pressed(KeyCode.Return) || Pressed(KeyCode.KeypadEnter))
        {
            ConfirmSelection(s, advance: true);
        }
        else if (Pressed(KeyCode.Backspace) || Pressed(KeyCode.Delete))
        {
            Revert(s);
        }
        else if (Pressed(KeyCode.T))
        {
            StartTrial(s);
        }
        else if (Pressed(KeyCode.PageUp) || Pressed(KeyCode.PageDown))
        {
            var span = _fieldSpan.Above * 0.8;
            SeekView(s, EditPosition(s) + (Pressed(KeyCode.PageUp) ? span : -span));
        }
        else if (Pressed(KeyCode.LeftBracket) || Pressed(KeyCode.RightBracket))
        {
            MarkLoop(s, Pressed(KeyCode.LeftBracket));
        }
        else if (Pressed(KeyCode.Home))
        {
            ToStart(s);
        }
        else if (Pressed(KeyCode.End))
        {
            SeekView(s, s.End);
        }
    }

    private static bool LaneLabelUses(EditDocument doc, KeyCode key) => doc.KeyLabels.Any(l => KeyCodes.Parse(l) == key);

    /// <summary>判定线跳到 time（播放中音乐跟着跳）。</summary>
    private void SeekView(EditSession s, double time)
    {
        time = Math.Max(Math.Min(s.Start, FirstTime(s) - 2), Math.Min(time, s.End + 1));
        if (_player.Playing)
        {
            _player.Seek(time);
            s.ViewTime = time;
            _viewTarget = double.NaN;
        }
        else
        {
            _viewTarget = time;
        }
    }

    private void TogglePlay(EditSession s)
    {
        if (_player.Playing)
        {
            _player.Pause();
            _viewTarget = double.NaN;
            s.ViewTime = _player.Position;
            return;
        }

        // 进度条点选后若立刻播放，从点击的目标出发，不取弹簧动画的中间帧。
        if (!double.IsNaN(_viewTarget)) s.ViewTime = _viewTarget;
        _viewTarget = double.NaN;
        _player.Play(s.ViewTime);
        if (!_player.HasMusic) Toast(MusicUnavailable, false);
    }

    private static string MusicUnavailable => Lang.T("暂时无法播放音乐。暂停后再播放可重试。");
}
