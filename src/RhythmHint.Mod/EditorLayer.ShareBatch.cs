using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    private sealed class ShareBatch
    {
        public readonly List<FingeringShare.Item> Items = new();
        public readonly HashSet<string> Selected = new(StringComparer.Ordinal);
        public readonly bool Automatic;
        public readonly bool Failed;
        public readonly float Since = Now;
        public float AppendAt = -10;
        public int AppendStart = int.MaxValue;
        public float Height;
        public float HeightSpeed;
        public float Scroll;
        public float Position;
        public float Speed;
        public long Bytes;
        public volatile int Done;
        public int Total;
        public bool All => Selected.Count == Items.Count;

        public ShareBatch(IEnumerable<FingeringShare.Item> items, bool automatic, bool failed = false)
        {
            Automatic = automatic;
            Failed = failed;
            Items.AddRange(items);
            SelectAll(true);
        }

        public void SelectAll(bool select)
        {
            Selected.Clear();
            Bytes = 0;
            if (!select) return;
            foreach (var item in Items)
                if (Selected.Add(item.ContentKey)) Bytes += item.Size;
        }

        public void Toggle(FingeringShare.Item item)
        {
            if (Selected.Remove(item.ContentKey)) Bytes -= item.Size;
            else if (Selected.Add(item.ContentKey)) Bytes += item.Size;
        }

        public void Append(IEnumerable<FingeringShare.Item> items)
        {
            AppendStart = Items.Count;
            AppendAt = Now;
            var known = new HashSet<string>(Items.Select(i => i.ContentKey), StringComparer.Ordinal);
            foreach (var item in items)
            {
                // 窗口停留期间新到的文件不改变已确认的选择，避免点下导入前突然多装一份。
                if (known.Add(item.ContentKey)) Items.Add(item);
            }
        }
    }

    private void ShowBatch(ShareBatch batch)
    {
        if (_modal?.Batch is { } old)
        {
            batch.Height = old.Height;
            batch.HeightSpeed = old.HeightSpeed;
        }
        else if (_modal?.Share != null)
        {
            batch.Height = 536; // 单文件预览正在显示，延续其高度。
        }
        _modal = new Modal("", "") { Batch = batch };
        _scanAfter = Time.unscaledTime + 3;
    }

    private void IgnoreSelected(ShareBatch batch)
    {
        if (ImportBusy || _modal?.Batch != batch || batch.Selected.Count == 0) return;
        IgnoreShares(batch.Selected.ToArray());
        batch.Items.RemoveAll(i => batch.Selected.Contains(i.ContentKey));
        batch.SelectAll(false);
        batch.Scroll = batch.Position = batch.Speed = 0;
        if (batch.Items.Count == 0) _modal = null;
    }

    private void ImportSelected(ShareBatch batch)
    {
        if (ImportBusy || _modal?.Batch != batch || batch.Selected.Count == 0) return;
        var selected = batch.Items.Where(i => batch.Selected.Contains(i.ContentKey)).ToArray();
        var hands = SaveFolder;
        var worlds = ImportWorlds;
        _workingBatch = batch;
        batch.Done = 0;
        batch.Total = selected.Length;
        _batchImport = Task.Run(() => ShareDownloads.InstallSelected(selected, hands, worlds, done => batch.Done = done));
    }

    private void FinishBatch()
    {
        var batch = _workingBatch!;
        var task = _batchImport!;
        _batchImport = null;
        _workingBatch = null;
        _scanAfter = Time.unscaledTime + 10;
        if (task.Exception != null)
        {
            if (_modal?.Batch == batch) _modal = null;
            Toast(Lang.T("导入失败，请检查文件是否完整及目标文件夹是否可写。"), false);
            return;
        }

        var result = task.Result;
        _handledShares.UnionWith(batch.Selected);
        if (result.Completed > 0)
        {
            _library.Refresh();
            _filesAt = float.NegativeInfinity;
            _entriesKey.Tab = -1;
            Main.Overlay?.RequestRebuild();
        }

        if (_modal?.Batch == batch)
        {
            if (result.Failed.Count == 0) _modal = null;
            else ShowBatch(new ShareBatch(result.Failed, false, true));
        }
        if (!_visible) return;
        Toast(result.Failed.Count == 0 ? Lang.T("已导入 {0} 份文件。", result.Completed)
            : Lang.T("已导入 {0} 份，另有 {1} 份失败。", result.Completed, result.Failed.Count), result.Failed.Count == 0);
    }

    private static string ShareSize(long bytes) => bytes >= 1073741824
        ? (bytes / 1073741824.0).ToString("0.00") + " GiB"
        : bytes >= 1048576 ? (bytes / 1048576.0).ToString("0.0") + " MiB" : Math.Max(1, bytes / 1024) + " KiB";

    private const float ImportRowHeight = 84;

    private void DrawShareBatch(Rect whole, ShareBatch batch)
    {
        var previous = (Alpha, GUI.matrix, _ui.Hue, _ui.Interactive);
        var busy = _workingBatch == batch;
        var width = Mathf.Min(1020, whole.width - 80);
        var visible = Mathf.Min(7, batch.Items.Count, Mathf.Floor((whole.height - 320) / ImportRowHeight));
        var target = 260 + Mathf.Max(1, visible) * ImportRowHeight;
        if (batch.Height <= 0 || Motion.Reduced)
        {
            batch.Height = target;
            batch.HeightSpeed = 0;
        }
        else if (Repaint)
        {
            Motion.Panel.Approach(ref batch.Height, ref batch.HeightSpeed, target, Motion.FrameSeconds);
        }
        var height = Mathf.Max(260 + ImportRowHeight, batch.Height);
        var r = new Rect(whole.center.x - width / 2, whole.center.y - height / 2, width, height);
        var accent = batch.Failed ? Warn : Ok;
        try
        {
            PresentDialog(whole, r, _modalMotion, null, 0.72f, new Color(0.064f, 0.07f, 0.086f), 26);
            FadeUp(r, With(accent, 0.04f), 26);
            Stroke(r, With(Color.white, 0.11f), 1, 26);
            _ui.Hue = accent;
            _ui.Interactive &= !busy && _modalMotion.Opacity > 0.72f;
            var x = r.x + 34;
            var right = r.xMax - 34;
            var heading = batch.Failed ? Lang.T("未能导入的文件（{0}）", batch.Items.Count)
                : batch.Automatic ? Lang.T("发现 {0} 份新分享", batch.Items.Count) : Lang.T("批量导入");
            Fill(new Rect(x, r.y + 26, 42, 42), With(accent, 0.14f), 12);
            Icon(new Vector2(x + 21, r.y + 47), 22, batch.Failed ? "alert" : "download", accent);
            Label(new Rect(x + 58, r.y + 23, width - 172, 46), heading, 24, Text, Face.Display);
            if (_ui.Button("batchClose", new Rect(right - 38, r.y + 27, 38, 38), "", "close", ButtonKind.Ghost))
                _modal = null;

            var toggle = batch.All ? Lang.T("取消全选") : Lang.T("全选");
            var tw = Ui.ButtonWidth(toggle, null);
            var bar = new Rect(x, r.y + 82, tw, 34);
            if (_ui.Button("selectAllShares", bar, toggle)) batch.SelectAll(!batch.All);
            var summary = Lang.T("已选 {0} / {1} 份", batch.Selected.Count, batch.Items.Count) + "    ·    " + ShareSize(batch.Bytes);
            FitLabel(new Rect(bar.xMax + 18, bar.y, right - bar.xMax - 18, bar.height), summary, 15, Text2);
            var list = new Rect(x - 4, r.y + 132, right - x + 8, height - 260);
            BatchRows(list, batch);

            var hint = batch.Failed ? Lang.T("请检查文件和保存位置，或从导入窗口重新选择文件。")
                : Lang.T("只导入信任的文件。已有文件会保留。");
            FitLabel(new Rect(x, list.yMax + 8, list.width, 26), hint, 13, Text3);
            var y = r.yMax - 76;
            if (busy)
            {
                Fill(new Rect(x, y + 20, right - x, 5), With(Text, 0.1f), 3);
                var fraction = (float)batch.Done / Math.Max(1, batch.Total);
                if (fraction > 0) Fill(new Rect(x, y + 20, (right - x) * fraction, 5), accent, 3);
                Label(new Rect(x, y + 26, right - x, 28), Lang.T("正在导入 {0} / {1}", batch.Done, batch.Total), 13, Text2);
                return;
            }

            var label = batch.Failed ? Lang.T("重试所选（{0}）", batch.Selected.Count) : Lang.T("导入所选（{0}）", batch.Selected.Count);
            var actionWidth = Ui.ButtonWidth(label, "download", true) + 16;
            var action = new Rect(right - actionWidth, y, actionWidth, 46);
            var cancel = batch.Automatic ? Lang.T("稍后") : Lang.T("取消");
            var cw = Ui.ButtonWidth(cancel, null) + 12;
            if (_ui.Button("batchLater", new Rect(action.x - cw - 12, y, cw, 46), cancel))
                _modal = null;
            if (batch.Selected.Count == 0)
            {
                Fill(action, With(Text, 0.055f), 12);
                Label(action, label, 15, Text3, anchor: TextAnchor.MiddleCenter);
                return;
            }
            if (_ui.Button("batchImport", action, label, "download", ButtonKind.Primary, true))
                ImportSelected(batch);
            if (batch.Automatic)
            {
                var ignore = Lang.T("忽略所选");
                if (_ui.Button("batchIgnore", new Rect(x, y, Ui.ButtonWidth(ignore, null), 46), ignore, null, ButtonKind.Ghost))
                    IgnoreSelected(batch);
            }
        }
        finally
        {
            (Alpha, GUI.matrix, _ui.Hue, _ui.Interactive) = previous;
        }
    }

    private void BatchRows(Rect area, ShareBatch batch)
    {
        var limit = Mathf.Max(0, batch.Items.Count * ImportRowHeight - area.height);
        var e = Event.current;
        batch.Scroll = Mathf.Clamp(batch.Scroll, 0, limit);
        if (e.type == EventType.ScrollWheel && GUIUtility.hotControl == 0 && _ui.Over(area))
        {
            batch.Scroll = Mathf.Clamp(batch.Scroll + e.delta.y * 42, 0, limit);
            e.Use();
        }

        if (Motion.Reduced) batch.Position = batch.Scroll;
        else if (Repaint && GUIUtility.hotControl == 0) Motion.Feedback.Approach(ref batch.Position, ref batch.Speed, batch.Scroll, Motion.FrameSeconds);
        var clip = _ui.Clip;
        GUI.BeginGroup(area);
        _ui.Clip = new Rect(0, 0, area.width, area.height);
        try
        {
            var first = Mathf.Max(0, Mathf.FloorToInt(batch.Position / ImportRowHeight));
            var last = Mathf.Min(batch.Items.Count, Mathf.CeilToInt((batch.Position + area.height) / ImportRowHeight));
            for (var i = first; i < last; i++)
            {
                var row = new Rect(4, i * ImportRowHeight - batch.Position + 3, area.width - 16, ImportRowHeight - 7);
                var item = batch.Items[i];
                var appended = i >= batch.AppendStart;
                var since = appended ? batch.AppendAt : batch.Since;
                var order = i - (appended ? Math.Max(first, batch.AppendStart) : first);
                var t = Build(since, order * 0.025f, Motion.Page.Duration);
                Shifted(-14 * (1 - t), 0, t, () => BatchRow(row, item, batch));
            }

            if (limit > 0)
            {
                var h = Mathf.Max(32, area.height * area.height / (area.height + limit));
                Fill(new Rect(area.width - 6, (area.height - h) * batch.Position / limit, 4, h), With(Text3, 0.6f), 2);
            }
        }
        finally
        {
            GUI.EndGroup();
            _ui.Clip = clip;
        }
    }

    private void BatchRow(Rect r, FingeringShare.Item item, ShareBatch batch)
    {
        var id = "shareRow" + item.ContentKey;
        var selected = batch.Selected.Contains(item.ContentKey);
        var hue = item.Bundle ? Ok : Accent;
        var hover = _ui.Hover(id, r);
        var on = Motion.Animate(id + "check", selected ? 1 : 0, Motion.Feedback);
        Fill(r, Mix(With(Color.white, 0.035f + hover * 0.05f), With(hue, 0.065f + hover * 0.04f), on), 13);
        Stroke(r, With(hue, on * 0.25f + hover * 0.18f), 1, 13);
        var mark = new Rect(r.x + 18, r.center.y - 11, 22, 22);
        Stroke(mark, Mix(Text3, hue, on), 1.4f, 6);
        Fill(mark, With(hue, on), 6);
        if (on > 0.01f) Icon(mark.center, 15, "check", With(Ink, on));
        var x = mark.xMax + 18;
        var nameWidth = r.width - 528;
        var title = item.Song;
        Label(new Rect(x, r.y + 12, nameWidth, 27), Ellipsize(title, 17, nameWidth, Face.Body, true), 17, Text, bold: true);
        var file = Path.GetFileName(item.Source);
        var credit = item.Author.Length == 0 ? item.Artist : item.Author;
        var by = credit.Length == 0 ? file : credit + "   ·   " + file;
        Label(new Rect(x, r.y + 41, nameWidth, 21), Ellipsize(by, 13, nameWidth), 13, Text2);
        _ui.KeyTip(id, r, file);

        var graph = new Rect(r.xMax - 435, r.center.y - 17, 124, 34);
        for (var i = 0; i < item.Density.Length; i++)
        {
            var height = Mathf.Max(2, item.Density[i] * graph.height);
            var step = graph.width / item.Density.Length;
            Fill(new Rect(graph.x + step * i, graph.yMax - height, step - 1, height), With(hue, 0.40f + 0.42f * on), 1);
        }

        var stats = new Rect(r.xMax - 285, r.y + 12, 92, 26);
        Label(stats, item.Keys + "K", 16, Text, Face.Mono, true);
        FitLabel(new Rect(stats.x, stats.yMax, 94, 22), Lang.T("{0} 个音符", item.NoteCount), 12, Text3);
        var type = item.Bundle ? Lang.T("关卡与手序") : Lang.T("仅手序");
        FitLabel(new Rect(r.xMax - 178, stats.y, 155, 26), type, 15, hue);
        Label(new Rect(r.xMax - 178, stats.yMax, 155, 22), ShareSize(item.Size), 13, Text2, Face.Mono);
        if (_ui.Click(r)) batch.Toggle(item);
    }
}
