using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;
using RhythmHint.Core;
using GUIUtility = UnityEngine.GUIUtility;

namespace RhythmHint;

internal static partial class AutoShot
{
    private static (EditTab Tab, double Time, int Undo, int[] Selected) _beforeExport;

    private static string CheckEditorFiles(EditSession session)
    {
        if (!TestingImport || EditSandbox == null || !_savesBlocked || EditorLayer.SaveFolder != Path.Combine(EditSandbox, "Fingerings"))
            throw new InvalidOperationException("Isolated files required.");
        var inbox = Directory.CreateDirectory(Path.Combine(EditSandbox, "Inbox")).FullName;
        var folder = EditorLayer.SaveFolder;
        var backup = Path.Combine(EditSandbox, "Backup");
        var restored = Path.Combine(EditSandbox, "Restored");
        var empty = Path.Combine(inbox, "empty.json");
        File.WriteAllBytes(empty, Array.Empty<byte>());
        var name = $"transfer-{session.Doc.Keys}K.json";
        var text = session.Doc.ToFingering(DateTimeOffset.UtcNow).ToJson();
        var source = Path.Combine(inbox, name);
        File.WriteAllText(source, text);
        using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            if (FingeringInbox.MoveInto(inbox, folder).Count != 0)
                throw new InvalidOperationException("Moved an unfinished file.");
        }
        var moved = FingeringInbox.MoveInto(inbox, folder, out var error);
        if (moved.Count != 1 || moved[0] != name || !File.Exists(empty) || FingeringInbox.HasPending(inbox)
            || File.ReadAllText(Path.Combine(folder, name)) != text)
            throw new InvalidOperationException("Inbox transfer failed. " + error);
        var revision = CustomFingering.Parse(text);
        revision.Comment = "revised in web editor";
        text = revision.ToJson();
        File.WriteAllText(source, text);
        moved = FingeringInbox.MoveInto(inbox, folder, out error);
        if (moved.Count != 1 || moved[0] != name || File.ReadAllText(Path.Combine(folder, name)) != text)
            throw new InvalidOperationException("Inbox failed to update an existing fingering. " + error);
        Checks["inboxReplace"] = true;
        if (!FingeringBackup.Mirror(folder, backup, new System.Collections.Generic.HashSet<string>())
            || FingeringBackup.Restore(restored, backup).Restored.Count != 1
            || File.ReadAllText(Path.Combine(restored, name)) != text)
            throw new InvalidOperationException("Backup or restore failed.");
        Checks["reopenFiles"] = true;
        // 模拟第二份安装与本地同时编辑。只在本次测试刚还原的目录内改动。
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var local = Path.Combine(restored, name);
        var shared = Path.Combine(backup, name);
        if (!FingeringBackup.Mirror(restored, backup, seen)) throw new InvalidOperationException("Could not track existing backup.");
        var version = CustomFingering.Parse(text);
        version.Comment = "edit B";
        var external = version.ToJson();
        File.WriteAllText(shared, external);
        version.Comment = "edit A";
        var own = version.ToJson();
        File.WriteAllText(local, own);
        if (!FingeringBackup.Mirror(restored, backup, seen) || File.ReadAllText(shared) != external ||
            File.ReadAllText(Path.Combine(backup, FingeringInbox.Numbered(name, 2))) != own)
            throw new InvalidOperationException("Shared backup lost one of two edits.");
        File.Move(local, Path.Combine(EditSandbox, "moved-out.json"));
        if (!FingeringBackup.Mirror(restored, backup, seen) || File.ReadAllText(shared) != external ||
            Directory.GetFiles(backup, "*.json").Length != 1)
            throw new InvalidOperationException("Shared backup did not retain the external edit.");
        Checks["sharedBackupPreserved"] = true;
        var sourceCache = new FingeringSource();
        using (File.Open(Path.Combine(folder, name), FileMode.Open, FileAccess.Read, FileShare.None))
            Checks["reopenBusy"] = sourceCache.Get(name) == null;
        Checks["reopenRetry"] = sourceCache.Get(name) != null;
        return name;
    }

    // 从游戏内直接进编辑器。第一张截图前不能先打开曲库，否则会掩盖封面丢失的问题。
    private static IEnumerator CheckEditorCover(EditorLayer editor, string expected)
    {
        var type = typeof(EditorLayer);
        var library = (LevelLibrary)GetField(editor, type, "_library")!;
        var s = (EditSession)GetField(editor, type, "_session")!;
        if (library.Scanning || library.Levels.Count != 0) throw new InvalidOperationException("Expected a cold library.");
        yield return WaitFor(() => s.Artwork.CoverTried, 8);
        yield return Shot("direct-cover");
        if (_waitProblem != null || s.Artwork.PreviewImage != expected || (expected.Length == 0
            ? s.Artwork.Cover != null || s.Artwork.Points.Count < 2
            : s.Artwork.Cover == null || s.Artwork.Palette?.Length != 4))
            throw new InvalidOperationException($"Missing preview {expected}, got {s.Artwork.PreviewImage} for {s.LevelPath}.");
        var cover = s.Artwork.Cover;
        Checks["directArtwork"] = expected;
        yield return EditTools(new JObject { ["action"] = "export" });
        var initial = GetField(editor, type, "_exportFormat");
        var stem = (string)GetField(editor, type, "_exportStem")!;
        yield return Shot("export-cover");
        float Progress() => (float)GetField(editor, type, "_phiraProgress")!;
        var ui = (Ui)GetField(editor, type, "_ui")!;
        foreach (var entering in new[] { true, false })
        {
            var name = entering ? "phira-in" : "phira-out";
            if (entering) Call(editor, type, "ChooseExportFormat", ExportFormat.Phira);
            else
            {
                if (!_savesBlocked || GUIUtility.hotControl != 0) throw new InvalidOperationException("Expected free pointer in sandbox.");
                try
                {
                    ui.CapturePointer(123456789);
                    Call(editor, type, "Escape");
                    Checks["phiraCaptureReleased"] = GUIUtility.hotControl == 0;
                    if (GUIUtility.hotControl != 0) throw new InvalidOperationException("Escape left the pointer captured.");
                }
                finally { ui.ReleasePointer(); }
            }
            yield return WaitFor(() => Progress() is > .25f and < .75f, 2);
            if (_waitProblem != null) throw new InvalidOperationException("No intermediate frame: " + name);
            yield return Shot(name);
            yield return WaitFor(() => Progress() == (entering ? 1 : 0), 3);
            if (_waitProblem != null) throw new InvalidOperationException("Page did not settle: " + name);
            yield return Shot(name + "-settled");
        }
        if (s.Artwork.Cover != cover || !Equals(initial, GetField(editor, type, "_exportFormat")) ||
            !Equals(stem, GetField(editor, type, "_exportStem")) || library.Scanning || library.Levels.Count != 0)
            throw new InvalidOperationException("Phira round trip changed the export or started a scan.");
        Checks["phiraRoundTrip"] = true;
        // 刚进 Phira 就撤回，不能跳出导出页，也不能丢失草稿或自定义文件名。
        var draft = GetField(editor, type, "_phira");
        SetField(editor, type, "_exportStem", "custom-test-name");
        Call(editor, type, "ChooseExportFormat", ExportFormat.Phira);
        yield return WaitFor(() => Progress() > .1f, 2);
        if (_waitProblem != null) throw new InvalidOperationException("Could not re-enter Phira.");
        if (GUIUtility.hotControl != 0) throw new InvalidOperationException("Expected free pointer after re-entry.");
        const int otherControl = 123456790;
        try
        {
            ui.CapturePointer(123456789);
            GUIUtility.hotControl = otherControl;
            Call(editor, type, "Escape");
            Checks["phiraOtherCapture"] = GUIUtility.hotControl == otherControl;
            if (GUIUtility.hotControl != otherControl) throw new InvalidOperationException("Escape released another window's pointer.");
        }
        finally
        {
            ui.ReleasePointer();
            if (GUIUtility.hotControl == otherControl) GUIUtility.hotControl = 0;
        }
        yield return WaitFor(() => Progress() == 0, 3);
        if (_waitProblem != null || Page(editor) != "Export" || draft != GetField(editor, type, "_phira") ||
            !Equals("custom-test-name", GetField(editor, type, "_exportStem")))
            throw new InvalidOperationException("Interrupted Phira navigation lost the draft.");
        SetField(editor, type, "_exportStem", stem);
        Checks["phiraInterrupted"] = true;
        yield return EditTools(new JObject { ["action"] = "back" });
        yield return CheckCoverRetry();
    }

    private static IEnumerator CheckCoverRetry()
    {
        if (!_savesBlocked || EditSandbox == null) throw new InvalidOperationException("Isolated files required.");
        var folder = Directory.CreateDirectory(Path.Combine(EditSandbox, "CoverRetry")).FullName;
        var sample = new LevelCover(Path.Combine(folder, "main.adofai"), "retry.png", "Retry", Array.Empty<(float, float)>());
        var library = new LevelLibrary();
        bool Finished()
        {
            library.TickCover(sample, 1);
            return sample.CoverTried;
        }

        try
        {
            yield return WaitFor(Finished, 5);
            if (_waitProblem != null || sample.Cover != null) throw new InvalidOperationException("Expected missing cover.");
            using (var image = typeof(AutoShot).Assembly.GetManifestResourceStream("RhythmHint.SettingsIcons.check.png")!)
            using (var output = new FileStream(Path.Combine(folder, sample.PreviewImage), FileMode.CreateNew, FileAccess.Write))
                image.CopyTo(output);

            if (!Finished()) throw new InvalidOperationException("The same selection retried every frame.");
            library.TickCover(null, 0);
            yield return WaitFor(Finished, 5);
            Checks["coverRetry"] = sample.Cover != null && sample.Palette?.Length == 4;
            if (_waitProblem != null || sample.Cover == null || sample.Palette?.Length != 4)
                throw new InvalidOperationException("Reopening the level did not pick up the restored cover.");
        }
        finally { library.StopCover(); }
    }

    private static IEnumerator EditTools(JObject step)
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        var action = Text(step, "action", "");
        var onExport = action is "bundle" or "json" or "chartFormat" or "mcz" or "osz" or "pez" or "phiraLayout" or "phiraFine" or "phiraBack" or "back" or "invalidOffset" or "exportFolder" or "exportDetails";
        if (EditSandbox == null || !_savesBlocked || Page(editor) != (onExport ? "Export" : "Edit") ||
            GetField(editor, type, "_session") is not EditSession s)
            throw new InvalidOperationException("Edit test needs an open level and isolated progress.");

        SetField(editor, type, "_drawer", false);
        switch (action)
        {
            case "namedSave":
                yield return CheckNamedSave(editor, s);
                break;
            case "tools":
            case "info":
                SetField(editor, type, "_drawerTab", action == "tools" ? 2 : 0);
                SetField(editor, type, "_drawer", true);
                break;
            case "autoDraft":
                // 模拟停手后开始自动保存，后台写入期间又改了一次。强制保存不能让前一次覆盖最后的值。
                var live = s.Tab;
                var originalComment = live.Doc.Comment;
                live.Doc.Comment = "draft-1";
                s.Touched(live);
                live.ChangedAt -= 2;
                s.WriteDrafts(force: false);
                if (live.DraftPending) throw new InvalidOperationException("Auto-save did not start.");
                live.Doc.Comment = "draft-2";
                s.Touched(live);
                s.FinishDraft();
                if (EditSession.LoadDraft(live.Doc.DraftId)?.Comment != "draft-1" || !live.DraftPending)
                    throw new InvalidOperationException("Auto-save did not keep its own snapshot.");
                s.WriteDrafts(force: true);
                if (EditSession.LoadDraft(live.Doc.DraftId)?.Comment != "draft-2")
                    throw new InvalidOperationException("Latest edit was not saved.");
                live.Doc.Comment = originalComment;
                s.Touched(live);
                s.WriteDrafts(force: true);
                Checks["autoDraft"] = true;
                break;
            case "unsavedEdit":
                var firstTap = s.Doc.Notes.First(n => !n.IsChord);
                s.Tab.Select(firstTap.Id);
                Call(editor, type, "LaneKey", s, (firstTap.Lanes[0].Lane + 1) % s.Doc.Keys);
                if (!s.History.Dirty) throw new InvalidOperationException("Expected an unsaved edit.");
                break;
            case "mirrorAll":
                s.Tab.Select(0);
                s.Tab.Select(s.Doc.Notes.Count - 1, true);
                Call(editor, type, "Mirror", s);
                if (!s.History.Dirty) throw new InvalidOperationException("Expected a mirrored draft.");
                break;
            case "undoEdit":
                Call(editor, type, "Undo", s);
                break;
            case "chartFormat":
                Call(editor, type, "ChooseExportFormat", ExportFormat.Malody);
                break;
            case "export":
                _beforeExport = (s.Tab, s.ViewTime, s.History.Current, s.Tab.Selected.ToArray());
                Call(editor, type, "OpenExport", s);
                var initial = (bool)GetField(editor, type, "_canBundle")! ? ExportFormat.Bundle : ExportFormat.Fingering;
                if (Page(editor) != "Export" || (ExportFormat)GetField(editor, type, "_exportFormat")! != initial)
                    throw new InvalidOperationException("Wrong initial export format.");
                break;
            case "back":
                Call(editor, type, "Escape");
                if (Page(editor) != "Edit" || s.Tab != _beforeExport.Tab || s.ViewTime != _beforeExport.Time ||
                    s.History.Current != _beforeExport.Undo || !s.Tab.Selected.SequenceEqual(_beforeExport.Selected))
                    throw new InvalidOperationException("Returning from export changed the editing state.");
                Checks["exportReturn"] = true;
                break;
            case "phiraBack":
                Call(editor, type, "Escape");
                if (Page(editor) != "Export" || (ExportFormat)GetField(editor, type, "_exportFormat")! == ExportFormat.Phira)
                    throw new InvalidOperationException("Phira did not return to the export formats.");
                break;
            case "phiraFine":
                var detail = GetField(editor, type, "_phira")!;
                SetField(detail, detail.GetType(), "Fine", true);
                break;
            case "phiraLayout":
                Call(editor, type, "ChooseExportFormat", ExportFormat.Phira);
                yield return WaitFor(() => (float)GetField(editor, type, "_phiraProgress")! == 1, 3);
                if (_waitProblem != null) throw new InvalidOperationException("Phira page did not settle.");
                var draft = GetField(editor, type, "_phira")!;
                var split = PhiraLayout.Default(s.Doc.Keys);
                split.Lines = PhiraLayout.Assignments(s.Doc.Keys, 1);
                Call(editor, type, "ApplyLayout", draft, split);
                SetField(draft, draft.GetType(), "Scope", 1);
                yield return AdjustLine("phiraY", 335f / 900);
                yield return AdjustLine("phiraSpeed", 13.75f / 29.75f);
                var icon = Path.Combine(Main.Mod.Path, "Editor", "phira.png");
                SetField(editor, type, "_coverBrowser", true);
                Call(editor, type, "SetPhiraCover", icon);
                if (GetField(draft, draft.GetType(), "Cover") is not byte[] image || !image.SequenceEqual(File.ReadAllBytes(icon)))
                    throw new InvalidOperationException("Could not select a valid PNG for Phira.");
                break;
            case "exportDetails":
                Call(editor, type, "ToggleExportMore");
                break;
            case "exportFolder":
                yield return CheckExportFolder(editor, s);
                break;
            case "invalidOffset":
                Call(editor, type, "ChooseExportFormat", ExportFormat.Malody);
                var offset = (string)GetField(editor, type, "_exportOffset")!;
                SetField(editor, type, "_exportOffset", "NaN");
                Call(editor, type, "StartExport", s);
                if (GetField(editor, type, "_packing") != null || string.IsNullOrEmpty((string?)GetField(editor, type, "_exportMessage")))
                    throw new InvalidOperationException("Invalid offset was accepted.");
                SetField(editor, type, "_exportOffset", offset);
                Checks["exportValidation"] = true;
                break;
            case "bundle":
            case "json":
            case "mcz":
            case "osz":
            case "pez":
                if (GetField(editor, type, "_exportDoc") != s.Doc) throw new InvalidOperationException("Open export first.");
                var format = action == "bundle" ? ExportFormat.Bundle : action == "json" ? ExportFormat.Fingering
                    : action == "mcz" ? ExportFormat.Malody : action == "pez" ? ExportFormat.Phira : ExportFormat.Mania;
                Call(editor, type, "ChooseExportFormat", format);
                var before = (s.Doc.FileName, s.History.Current, s.History.Dirty, s.Doc.SavedBase, s.Doc.MetaDirty);
                var priorOffset = (string)GetField(editor, type, "_exportOffset")!;
                if (action == "json") SetField(editor, type, "_exportOffset", "NaN");
                Call(editor, type, "StartExport", s);
                SetField(editor, type, "_exportOffset", priorOffset);
                yield return WaitFor(() => GetField(editor, type, "_packing") == null, 30);
                var file = (string?)GetField(editor, type, "_exportPath");
                if (!File.Exists(file) || !file!.EndsWith(action == "bundle" ? FingeringShare.Extension : "." + action, StringComparison.Ordinal))
                    throw new InvalidOperationException("Export failed: " + GetField(editor, type, "_exportMessage"));
                if (before != (s.Doc.FileName, s.History.Current, s.History.Dirty, s.Doc.SavedBase, s.Doc.MetaDirty))
                    throw new InvalidOperationException("Export altered the working document.");
                if (action is "osz" or "mcz" or "pez") CheckChart(file!, s.Doc, action, (bool?)step["split"] ?? false);
                if (action == "json")
                {
                    var received = CustomFingering.Parse(File.ReadAllText(file!));
                    var auto = NotePlanner.Plan(s.Doc.Hits, new FingeringOptions { Keys = s.Doc.Keys });
                    var match = FingeringMatcher.Apply(received, s.Doc.Hits, auto, s.Doc.LeftHanded, s.Doc.Keys);
                    if (received.Keys != s.Doc.Keys || match.MatchedHits != s.Doc.Hits.Count ||
                        match.Notes.Count != s.Doc.Notes.Count || s.Doc.Notes.Any(n =>
                            n.Tile != match.Notes[n.Id].TileIndex || n.LastTile != match.Notes[n.Id].LastTileIndex ||
                            !n.Lanes.Select(p => p.Lane).SequenceEqual(match.Notes[n.Id].Lanes.Keys)))
                        throw new InvalidOperationException("Received fingering did not match the edited notes.");
                    Checks["shared" + received.Keys + "K"] = match.MatchedHits;
                }
                break;
            case "keys":
                var wanted = (int)Num(step, "keys", 4);
                if (!KeyLayout.IsMode(wanted)) throw new ArgumentOutOfRangeException(nameof(wanted));
                Call(editor, type, "SwitchKeys", s, wanted);
                if (s.Doc.Keys != wanted) throw new InvalidOperationException("Key count did not change.");
                break;
            case "selection":
                var first = (int)Num(step, "index", 20);
                var count = (int)Num(step, "count", 2);
                s.Tab.Select(first);
                s.Tab.Select(first + count - 1, true);
                s.ViewTime = s.Doc.Notes[first].Start - 0.25;
                break;
            case "exercise":
                Call(editor, type, "SwitchKeys", s, 4);
                Call(editor, type, "SwitchAccent", s, AccentStrength.Off);
                var off = s.Tab;
                var index = s.Doc.Notes.First(n => !n.IsChord).Id;
                off.Select(index);
                var tile = s.Doc.Notes[index].Tile;
                var lane = (s.Doc.Notes[index].Lanes[0].Lane + 1) % 4;
                Call(editor, type, "LaneKey", s, lane);
                off.Select(index);
                Call(editor, type, "CopyNotes", s);
                Call(editor, type, "SwitchAccent", s, AccentStrength.High);
                if (s.History.CanUndo || !s.Doc.IsDraftReference("accentOff") || s.Doc.DraftId == off.Doc.DraftId)
                    throw new InvalidOperationException("Accent drafts are not independent.");
                s.WriteDrafts(force: true);
                var progress = EditSession.LoadDraft(off.Doc.DraftId);
                if (progress == null || !progress.Matches(off.Doc) || EditSession.LoadDraft(s.Doc.DraftId) != null)
                    throw new InvalidOperationException("Draft did not round-trip independently.");
                Checks["draftIsolation"] = true;
                Call(editor, type, "SwitchAccent", s, AccentStrength.Regular);
                Call(editor, type, "SwitchAccent", s, AccentStrength.Off);
                if (s.Tab != off || !s.History.CanUndo) throw new InvalidOperationException("Lost undo history.");
                Call(editor, type, "Undo", s);
                foreach (var keys in new[] { 6, 8 })
                {
                    Call(editor, type, "SwitchKeys", s, keys);
                    if (s.Tab.Selected.Count != 0) throw new InvalidOperationException("Stale selection.");
                    Call(editor, type, "PasteNotes", s);
                    var pasted = s.Tab.Single;
                    if (pasted == null || pasted.Tile != tile || pasted.Lanes[0].Lane != lane + (keys - 4) / 2)
                        throw new InvalidOperationException("Cross-layout paste mismatch.");
                    if (s.History.CanUndo) Call(editor, type, "Undo", s);
                }
                Call(editor, type, "SwitchKeys", s, 4);
                if (s.Doc.Notes.FirstOrDefault(n => n.Lanes.Count == 2) is { } chord)
                {
                    s.Tab.Select(chord.Id);
                    var target = chord.Lanes[0].Lane == 0 ? 2 : 0;
                    Call(editor, type, "LaneKey", s, target);
                    if (s.History.CanUndo) throw new InvalidOperationException("Incomplete chord was applied.");
                    Call(editor, type, "LaneKey", s, target + 1);
                    if (!s.History.CanUndo || chord.Lanes[0].Lane != target) throw new InvalidOperationException("Chord edit failed.");
                    Call(editor, type, "Undo", s);
                    Checks["chordEdit"] = true;
                }
                editor.TestRestoreScope(s, progress);
                Checks["restoreScope"] = true;
                Checks["editTools"] = true;
                break;
            default:
                throw new ArgumentException("Unknown editing action: " + action);
        }

        yield return Wait(Num(step, "settle", 0.8f));
    }

    private static IEnumerator AdjustLine(string id, float value)
    {
        foreach (var type in new[] { UnityEngine.EventType.MouseDown, UnityEngine.EventType.MouseDrag, UnityEngine.EventType.MouseUp })
        {
            _sliderInput = (id, type, type == UnityEngine.EventType.MouseDown ? .5f : value);
            yield return WaitFor(() => _sliderInput == null, 3);
            if (_waitProblem != null) throw new InvalidOperationException("Phira slider did not receive " + type);
        }
    }

    private static void CheckChart(string path, EditDocument doc, string format, bool split = false)
    {
        using var stream = File.OpenRead(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var extension = format == "osz" ? ".osu" : format == "pez" ? ".json" : ".mc";
        using var reader = new StreamReader(zip.Entries.Single(e => e.Name.EndsWith(extension, StringComparison.Ordinal)).Open());
        var text = reader.ReadToEnd();
        (int Lane, bool Hold)[] presses;
        if (format == "osz")
        {
            var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            var audio = lines.Single(line => line.StartsWith("AudioFilename:", StringComparison.Ordinal));
            if (!(zip.GetEntry(audio.Substring("AudioFilename:".Length).Trim())?.Length > 0))
                throw new InvalidOperationException("Missing osu!mania audio file.");
            presses = lines.Skip(Array.IndexOf(lines, "[HitObjects]") + 1).Select(line => line.Split(','))
                .Select(parts => (int.Parse(parts[0]) * doc.Keys / 512, (int.Parse(parts[3]) & 128) != 0)).ToArray();
        }
        else if (format == "pez")
        {
            var chart = JObject.Parse(text);
            var meta = chart["META"]!;
            if ((int)meta["RPEVersion"]! != 160 || zip.GetEntry("info.txt") == null
                || !(zip.GetEntry((string)meta["background"]!)?.Length > 0) || !(zip.GetEntry((string)meta["song"]!)?.Length > 0))
                throw new InvalidOperationException("Incomplete Phira package.");
            var positions = doc.Keys switch
            {
                4 => new[] { -319.74, -106.58, 106.58, 319.74 },
                6 => new[] { -390.79, -248.68, -106.58, 106.58, 248.68, 390.79 },
                _ => new[] { -532.89, -390.79, -248.68, -106.58, 106.58, 248.68, 390.79, 532.89 },
            };
            if (split)
            {
                using var picture = zip.GetEntry((string)meta["background"]!)!.Open();
                using var copy = new MemoryStream();
                picture.CopyTo(copy);
                if (!copy.ToArray().SequenceEqual(File.ReadAllBytes(Path.Combine(Main.Mod.Path, "Editor", "phira.png"))))
                    throw new InvalidOperationException("Exported Phira cover differs from the selected PNG.");
                for (var i = 0; i < 2; i++)
                {
                    var line = chart["judgeLineList"]![i]!;
                    var layer = line["eventLayers"]![0]!;
                    var expected = doc.Notes.SelectMany(n => n.Lanes).Where(p => p.Lane * 2 / doc.Keys == i).Select(p => (positions[p.Lane], p.Hold > 0));
                    if ((double)layer["moveYEvents"]![0]!["start"]! != (i == 0 ? -300 : -115)
                        || (double)layer["speedEvents"]![0]!["start"]! != (i == 0 ? 10 : 14)
                        || !line["notes"]!.Select(n => ((double)n["positionX"]!, (int)n["type"]! == 2)).SequenceEqual(expected))
                        throw new InvalidOperationException("Phira line differs from preview.");
                }
                Checks["pezSplit" + doc.Keys + "K"] = true;
                return;
            }
            presses = chart["judgeLineList"]!.SelectMany(l => l["notes"]!)
                .Select(n => (Array.IndexOf(positions, (double)n["positionX"]!), (int)n["type"]! == 2)).ToArray();
        }
        else
        {
            presses = JObject.Parse(text)["note"]!.Where(n => n["column"] != null)
                .Select(n => ((int)n["column"]!, n["endbeat"] != null)).ToArray();
        }
        if (!presses.SequenceEqual(doc.Notes.SelectMany(n => n.Lanes.Select(l => (l.Lane, l.Hold > 0)))))
            throw new InvalidOperationException("Exported columns or holds differ from the active document: " + format);
        Checks[format + doc.Keys + "K" + (doc.Untouched ? "Original" : "Edited")] = presses.Length;
    }

    // 用只有单键的工坊谱生成一份旧版手序。正常进关，不经过曲库手动选择，检查实际绘制用的轨道。
    private static IEnumerator FollowFingering(bool repair)
    {
        if (!TestingImport || !_savesBlocked || EditSandbox == null ||
            EditorLayer.SaveFolder != Path.Combine(EditSandbox, "Fingerings") || Directory.Exists(EditorLayer.SaveFolder) ||
            GetField(Editor(), typeof(EditorLayer), "_session") is not EditSession session)
            throw new InvalidOperationException("Requires an isolated level with an empty fingering folder.");
        var doc = session.Doc;
        var old = doc.ToFingering(DateTimeOffset.UtcNow);
        if (old.Hits.Count < 32 || old.Notes.Count != old.Hits.Count || old.Notes.Any(n => n.Lanes.Count != 1) ||
            !doc.Notes.Any(n => n.Changed))
            throw new InvalidOperationException("Use an edited level with at least 32 single notes.");
        var changed = new[] { 5, 12, 19 };
        foreach (var i in changed) old.Hits[i] = old.Hits[i] with { Angle = old.Hits[i].Angle + 15 };
        old.Charts.Clear();
        old.Charts.Add(CustomFingering.ChartPrint(old.Hits));
        Directory.CreateDirectory(EditorLayer.SaveFolder);
        File.WriteAllText(Path.Combine(EditorLayer.SaveFolder, "partial.json"), old.ToJson());
        Main.Settings.FingeringChoices = "";
        Main.Settings.UseCustomFingering = true;
        Main.Settings.AutoKeyCount = true;
        yield return PlayLevel(new JObject
        {
            ["path"] = session.LevelPath, ["stop"] = false,
            ["shots"] = new JArray(new JObject { ["at"] = 6, ["name"] = "partial" }),
        });
        var overlay = Main.Overlay!;
        var result = overlay.Current.Snapshot?.Fingering;
        if (result == null || result.UsedFile != "partial.json" || result.ChosenByPlayer || result.Keys != doc.Keys ||
            old.Charts.Contains(result.Chart) || result.FromAuto.Count != old.Notes.Count ||
            !changed.SequenceEqual(Enumerable.Range(0, old.Notes.Count).Where(i => result.FromAuto[i])))
            throw new InvalidOperationException("Unexpected automatic match: " + result?.Status);
        for (var i = 0; i < old.Notes.Count; i++)
        {
            if (result.FromAuto[i]) continue;
            if (overlay.Frame.LanesOf(i, out var lanes, out _) != 1 || lanes[0] != doc.Notes[i].Lanes[0].Lane)
                throw new InvalidOperationException("Wrong lane at note " + i);
        }
        Checks["followed"] = result.Status.ToString();
        if (repair)
        {
            yield return OpenEditor(30);
            yield return CheckRepair(old, changed);
        }
        StopLevel();
    }

    private static IEnumerator CheckRepair(CustomFingering old, int[] changed)
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        var folder = EditorLayer.SaveFolder;
        var path = Path.Combine(folder, "partial.json");
        var before = File.ReadAllText(path);
        var s = editor.TestFingering("partial.json");
        if (s.Doc.AutoFilledHits != changed.Length || !s.Doc.ReviewList().SequenceEqual(changed))
            throw new InvalidOperationException("Wrong repair sections.");
        yield return Wait(1);
        yield return Shot("repair");
        editor.TestRepairButton(Lang.T("检查补齐处"));
        if (s.Tab.Single?.Id != changed[0]) throw new InvalidOperationException("Skipped the first gap.");
        yield return Wait(0.8f);
        yield return Shot("repair-review");
        Call(editor, type, "Save", s);
        yield return WaitFor(() => GetField(editor, type, "_saveTarget") != null, 8);
        if (_waitProblem != null) throw new InvalidOperationException(_waitProblem);
        yield return Wait(0.5f);
        yield return Shot("repair-save");
        Call(editor, type, "ConfirmSave", s);
        if (s.Doc.FileName != "partial (2).json" || File.ReadAllText(path) != before)
            throw new InvalidOperationException("Did not save a separate repair.");
        var exact = editor.TestFingering(s.Doc.FileName);
        if (exact.Doc.UsedFile != s.Doc.FileName || exact.Doc.AutoFilledHits != 0 || GetField(editor, type, "_modal") != null ||
            !exact.Doc.Notes.Select(n => n.Lanes[0].Lane).SequenceEqual(s.Doc.Notes.Select(n => n.Lanes[0].Lane)))
            throw new InvalidOperationException("Saved copy was not an exact match.");
        Call(editor, type, "ConfirmDelete", path);
        yield return Wait(0.65f);
        yield return Shot("prompt-delete");
        editor.TestRepairButton(Lang.T("取消"));
        Call(editor, type, "ApplyReference", exact, exact.Doc.References.Keys.First(), true);
        yield return Wait(0.65f);
        yield return Shot("prompt-apply");
        editor.TestRepairButton(Lang.T("取消"));
        editor.TestMissingLevel();
        yield return Wait(0.65f);
        yield return Shot("prompt-import");
        editor.TestFingering(s.Doc.FileName, play: true);
        yield return Wait(0.65f);
        yield return Shot("prompt-play");
        editor.TestRepairButton(Lang.T("取消"));
        editor.TestFingering(s.Doc.FileName);
        editor.TestRepairDraft();
        yield return Wait(0.65f);
        yield return Shot("prompt-draft");
        editor.TestRepairButton(Lang.T("恢复进度"));
        void Mismatch(string name, int start)
        {
            for (var i = start; i < old.Hits.Count; i++) old.Hits[i] = old.Hits[i] with { Angle = 12345 };
            old.Charts.Clear();
            old.Charts.Add(CustomFingering.ChartPrint(old.Hits));
            File.WriteAllText(Path.Combine(folder, name), old.ToJson());
        }

        Mismatch("low.json", old.Hits.Count / 2);
        editor.TestFingering("low.json", play: true);
        yield return Wait(0.6f);
        yield return Shot("repair-low-play");
        var low = editor.TestRepairButton(Lang.T("打开修复"));
        if (low.Doc.UsedFile != "low.json" || low.Doc.AutoFilledHits < old.Hits.Count / 3 ||
            low.Doc.AutoFilledHits == old.Hits.Count || Main.Settings.FingeringChoices.Length != 0)
            throw new InvalidOperationException("Unexpected low-match repair or changed selection.");
        yield return Wait(0.6f);
        yield return Shot("repair-low");
        editor.TestRepairButton(Lang.T("返回曲库"));
        Mismatch("none.json", 0);
        var zero = editor.TestFingering("none.json");
        if (zero.Doc.AutoFilledHits != old.Hits.Count) throw new InvalidOperationException("Expected no matching tiles.");
        yield return Wait(0.6f);
        yield return Shot("repair-none");
        editor.TestRepairButton(Lang.T("返回曲库"));
        Checks["repair"] = exact.Doc.Hits.Count;
    }

    private static IEnumerator CheckExportFolder(EditorLayer editor, EditSession s)
    {
        var type = typeof(EditorLayer);
        var original = Path.Combine(EditSandbox!, "Exports");
        var stem = Lang.T("练习稿") + ".v2";
        var target = Path.Combine(original, stem);
        var library = Main.Settings.EditorBrowseFolder;
        Directory.CreateDirectory(target);
        string Value(string key) => (string)GetField(editor, type, key)!;
        if (Value("_exportFolder") != original) throw new InvalidOperationException("Unexpected export folder.");
        Call(editor, type, "BrowseForExport");
        yield return WaitFor(() => Value("_browseDir") == original, 8);
        if (_waitProblem != null) throw new InvalidOperationException(_waitProblem);
        yield return Wait(0.7f);
        yield return Shot("folder-picker");
        Call(editor, type, "Escape");
        if (Page(editor) != "Export" || Value("_exportFolder") != original)
            throw new InvalidOperationException("Cancel changed export location.");
        yield return Wait(0.5f);

        SetField(editor, type, "_exportFolder", Path.Combine(original, "missing"));
        Call(editor, type, "StartExport", s);
        if (GetField(editor, type, "_packing") != null || Value("_exportMessage").Length == 0)
            throw new InvalidOperationException("Missing folder was accepted.");
        SetField(editor, type, "_exportFolder", original);
        Call(editor, type, "BrowseForExport");
        Call(editor, type, "Navigate", target);
        yield return WaitFor(() => Value("_browseDir") == target, 8);
        if (_waitProblem != null) throw new InvalidOperationException(_waitProblem);
        Call(editor, type, "SelectExportFolder", Value("_browseDir"));
        SetField(editor, type, "_exportStem", stem + ".OSZ.mcz");
        yield return Wait(0.7f);
        if (Value("_exportFolder") != target || Value("_exportStem") != stem || library != Main.Settings.EditorBrowseFolder)
            throw new InvalidOperationException("Wrong folder, stem, or library setting.");
        Checks["exportFolder"] = true;
    }
}

internal sealed partial class EditorLayer
{
    internal void TestRestoreScope(EditSession s, EditDraft draft)
    {
        if (AutoShot.EditSandbox == null || s != _session || !draft.Matches(s.Doc)) throw new InvalidOperationException();
        var original = s.Tab;
        original.Restored = EditProgress.Apply(s.Doc, s.History, draft);
        AfterSwitch((null, original.Restored));
        var discard = _toastDo ?? throw new InvalidOperationException("Expected a discard action.");
        SwitchKeys(s, 6);
        var stale = _toastDo != null;
        discard();
        if (stale || original.Restored == null) throw new InvalidOperationException("6K could still discard a 4K draft.");
        SwitchKeys(s, 4);
        if (s.Tab != original) throw new InvalidOperationException("Did not return to the restored tab.");
        DiscardRestored(original);
        if (original.Restored != null) throw new InvalidOperationException("Could not discard the active draft.");
    }

    internal void TestRepairDraft()
    {
        if (!AutoShot.TestingImport || _session == null) throw new InvalidOperationException();
        var draft = EditDraft.Of(_session.Doc, false, DateTimeOffset.UtcNow);
        draft.Changed = 3;
        AfterSwitch((draft, null));
    }

    internal EditSession TestFingering(string name, bool play = false)
    {
        if (!AutoShot.TestingImport || CurrentLevelEntry() is not { } entry) throw new InvalidOperationException();
        DismissModal();
        ShowLibrary(fromEdit: true);
        StartLevel(entry, name, play);
        return _session!;
    }

    internal EditSession TestRepairButton(string label)
    {
        if (!AutoShot.TestingImport || _modal == null) throw new InvalidOperationException("Missing prompt for " + label);
        _modal.Buttons.Single(b => b.Label == label).Do();
        return _session!;
    }
}
