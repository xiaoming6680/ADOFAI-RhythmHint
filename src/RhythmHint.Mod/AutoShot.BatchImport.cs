using System;
using System.Collections;
using System.IO;
using System.Linq;
using RhythmHint.Core;

namespace RhythmHint;

internal static partial class AutoShot
{
    private static IEnumerator TestBatchImport()
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        if (!_savesBlocked || !TestingImport || EditSandbox == null || Page(editor) != "Edit" ||
            GetField(editor, type, "_session") is not EditSession source) throw new InvalidOperationException("Isolated import only.");
        var downloads = Path.Combine(EditSandbox, "Downloads");
        var hands = Path.Combine(EditSandbox, "Fingerings");
        var worlds = Path.Combine(EditSandbox, "Worlds");
        if (EditorLayer.SaveFolder != hands || Directory.Exists(hands) || Directory.Exists(worlds) || Directory.Exists(downloads))
            throw new InvalidOperationException("Batch test needs a fresh sandbox.");
        Directory.CreateDirectory(downloads);
        Main.Settings.EditorDetectDownloads = true;
        Main.Settings.EditorIgnoredDownloads = "";
        var original = source.Doc.ToFingering(DateTimeOffset.UtcNow);
        void Make(int index, bool pack)
        {
            original.Author = "XIAOMING6680";
            original.Comment = "Version " + index;
            var name = "Take " + index.ToString("00");
            var doc = EditDocument.FromFingering(original);
            if (pack) FingeringShare.Prepare(doc, source.LevelPath, downloads, name, DateTimeOffset.UtcNow)();
            else EditorExport.PrepareFingering(doc, downloads, name, DateTimeOffset.UtcNow)();
        }

        Make(1, true);
        Make(2, false);
        var exports = Path.Combine(EditSandbox, "Exports");
        var extra = Directory.Exists(exports) ? Directory.GetFiles(exports, "*" + FingeringShare.Extension).FirstOrDefault() : null;
        if (extra == null) Make(3, true);
        else File.Copy(extra, Path.Combine(downloads, Path.GetFileName(extra)));
        var expectedLevels = extra == null ? 1 : 2;
        Make(4, false);
        File.Copy(Path.Combine(downloads, "Take 01" + FingeringShare.Extension), Path.Combine(downloads, "Copy" + FingeringShare.Extension));
        File.WriteAllText(Path.Combine(downloads, "unrelated.json"), "{}");
        Call(editor, type, "ShowLibrary", true);
        yield return WaitFor(() => editor.BatchCounts == (4, 4), 15);
        if (editor.BatchCounts != (4, 4)) throw new InvalidOperationException("Four unique uploads should be selected.");
        yield return Wait(0.65f);
        yield return Shot("batch-ready");
        editor.BatchTestAction("toggle");
        for (var i = 5; i <= 10; i++) Make(i, false);
        SetField(editor, type, "_scanAfter", 0f);
        yield return WaitFor(() => editor.BatchCounts == (10, 3), 12);
        if (editor.BatchCounts != (10, 3)) throw new InvalidOperationException("New files changed an existing selection.");
        yield return Wait(0.5f);
        yield return Shot("batch-new");
        editor.BatchTestAction("scroll");
        yield return Wait(0.6f);
        yield return Shot("batch-bottom");
        editor.BatchTestAction("ignore-one");
        if (editor.BatchCounts != (9, 0) || Directory.Exists(hands) || Directory.Exists(worlds))
            throw new InvalidOperationException("Ignoring a file installed or removed other items.");
        var retryPath = Path.Combine(downloads, "Take 07.json");
        var originalBytes = File.ReadAllBytes(retryPath);
        File.WriteAllText(retryPath, "{}");
        editor.BatchTestAction("all-import");
        yield return WaitFor(() => editor.BatchCounts == (1, 1), 20);
        if (editor.BatchCounts != (1, 1) || Directory.GetFiles(hands, "*.json").Length != 8)
            throw new InvalidOperationException("Only the changed file should have failed.");
        yield return Wait(0.6f);
        yield return Shot("batch-failure");
        File.WriteAllBytes(retryPath, originalBytes);
        editor.BatchTestAction("all-import");
        yield return WaitFor(() => editor.BatchCounts == (0, 0), 10);
        if (Directory.GetFiles(hands, "*.json").Length != 9 || Directory.GetDirectories(worlds).Length != expectedLevels)
            throw new InvalidOperationException("Retry or level deduplication failed.");
        Main.Settings.EditorDetectDownloads = false;
        Main.Settings.ReduceMotion = true;
        Make(11, false);
        yield return Wait(0.8f);
        Call(editor, type, "OpenImport");
        yield return WaitFor(() => (string?)GetField(editor, type, "_browseDir") == downloads, 8);
        yield return Wait(0.65f);
        yield return Shot("batch-folder");
        Call(editor, type, "ScanCurrentFolder");
        yield return WaitFor(() => editor.BatchCounts == (2, 2), 15);
        if (editor.BatchCounts != (2, 2)) throw new InvalidOperationException("Manual scan must offer the ignored and new file.");
        yield return Wait(0.5f);
        yield return Shot("batch-manual");
        editor.BatchTestAction("all-import");
        yield return WaitFor(() => editor.BatchCounts == (0, 0), 12);
        if (Directory.GetFiles(hands, "*.json").Length != 11 || Directory.GetDirectories(worlds).Length != expectedLevels || Page(editor) != "Library")
            throw new InvalidOperationException("Batch install did not stay in library.");
        Checks["batchInstalled"] = 11;
        Checks["batchLevels"] = Directory.GetDirectories(worlds).Length;
        Checks["batchRetried"] = true;
        yield return Wait(0.7f);
        yield return Shot("batch-done");
        editor.ShowTestCards();
        yield return Wait(1.1f);
        yield return Shot("batch-first-page");
        editor.ShowTestCards(next: true);
        yield return Wait(0.6f);
        yield return Shot("batch-more-cards");
        editor.CheckSelectedCard();
        yield return Wait(1);
        yield return Shot("picked-card");
        editor.CheckDraftConflict();
        Checks["reopenedDraft"] = true;
    }
}

internal sealed partial class EditorLayer
{
    internal void CheckSelectedCard()
    {
        if (!AutoShot.TestingImport || _libCard == null) throw new InvalidOperationException();
        Main.Settings.UseCustomFingering = false;
        Main.Settings.AutoKeyCount = false;
        Main.Settings.KeyCount = 8;
        var card = _libCard;
        StartEdit(_entries[_libSelected]);
        if (_session?.Doc.UsedFile != card || _session.Doc.Keys != 4)
            throw new InvalidOperationException("Did not open the selected 4K card.");
    }

    internal void CheckDraftConflict()
    {
        if (!AutoShot.TestingImport || _session == null) throw new InvalidOperationException();
        var s = _session;
        s.Doc.Comment = "restorable";
        s.Touched(s.Tab);
        s.WriteDrafts(force: true);
        var draft = EditSession.LoadDraft(s.Doc.DraftId) ?? throw new InvalidOperationException("Missing test draft.");
        AfterSwitch((draft, null));
        DismissModal();
        if (_page != Page.Library || s.Tab.PendingRestore == null) throw new InvalidOperationException("Lost draft on Escape.");
        StartLevel(CurrentLevelEntry()!, s.PreferFile, false);
        if (_modal == null || _page != Page.Edit) throw new InvalidOperationException("Skipped draft decision.");
        _modal.Buttons[0].Do();
        if (s.Tab.PendingRestore != null) throw new InvalidOperationException("Draft saving still blocked.");
        s.Doc.Comment = "after resolution";
        s.Touched(s.Tab);
        s.WriteDrafts(force: true);
        if (EditSession.LoadDraft(s.Doc.DraftId)?.Comment != "after resolution")
            throw new InvalidOperationException("Autosave did not resume.");
    }

    internal void ShowTestCards(bool next = false)
    {
        if (!AutoShot.TestingImport) throw new InvalidOperationException("Isolated import only.");
        if (next)
        {
            var entry = _entries[_libSelected];
            var cards = CardsFor(entry);
            if (cards.Count < 5) throw new InvalidOperationException("Missing imported cards: " + cards.Count);
            ChangeCardPage(1);
            _libCard = cards[3].Name;
            return;
        }

        SwitchTab(0);
        _libQuery = "";
        _entriesKey.Tab = -1;
        BuildEntries();
        _libSelected = 0;
        Motion.Set("ed:wheel", 0);
    }

    internal (int Count, int Selected) BatchCounts =>
        _modal?.Batch is { } batch ? (batch.Items.Count, batch.Selected.Count) : (0, 0);

    internal void BatchTestAction(string action)
    {
        if (!AutoShot.TestingImport || _modal?.Batch is not { } batch) throw new InvalidOperationException("No batch dialog.");
        switch (action)
        {
            case "toggle":
                batch.Toggle(batch.Items[0]);
                break;
            case "scroll":
                batch.Scroll = (batch.Items.Count - 7) * ImportRowHeight;
                break;
            case "ignore-one":
                batch.SelectAll(false);
                batch.Toggle(batch.Items.First(i => Path.GetFileName(i.Source) == "Take 02.json"));
                IgnoreSelected(batch);
                break;
            case "all-import":
                batch.SelectAll(true);
                ImportSelected(batch);
                break;
        }
    }
}
