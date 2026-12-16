using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;
using RhythmHint.Core;

namespace RhythmHint;

internal static partial class AutoShot
{
    private static (EditTab Tab, double Time, int Undo, int[] Selected) _beforeExport;

    private static IEnumerator EditTools(JObject step)
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        var action = Text(step, "action", "");
        var onExport = action is "bundle" or "json" or "chartFormat" or "mcz" or "osz" or "back" or "invalidOffset" or "exportFolder" or "exportDetails";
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
                Call(editor, type, "ChooseExportFormat", EditorLayer.ExportFormat.Malody);
                break;
            case "export":
                _beforeExport = (s.Tab, s.ViewTime, s.History.Current, s.Tab.Selected.ToArray());
                Call(editor, type, "OpenExport", s);
                var initial = (bool)GetField(editor, type, "_canBundle")! ? EditorLayer.ExportFormat.Bundle : EditorLayer.ExportFormat.Fingering;
                if (Page(editor) != "Export" || (EditorLayer.ExportFormat)GetField(editor, type, "_exportFormat")! != initial)
                    throw new InvalidOperationException("Wrong initial export format.");
                break;
            case "back":
                Call(editor, type, "Escape");
                if (Page(editor) != "Edit" || s.Tab != _beforeExport.Tab || s.ViewTime != _beforeExport.Time ||
                    s.History.Current != _beforeExport.Undo || !s.Tab.Selected.SequenceEqual(_beforeExport.Selected))
                    throw new InvalidOperationException("Returning from export changed the editing state.");
                Checks["exportReturn"] = true;
                break;
            case "exportDetails":
                Call(editor, type, "ToggleExportMore");
                break;
            case "exportFolder":
                yield return CheckExportFolder(editor, s);
                break;
            case "invalidOffset":
                Call(editor, type, "ChooseExportFormat", EditorLayer.ExportFormat.Malody);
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
                if (GetField(editor, type, "_exportDoc") != s.Doc) throw new InvalidOperationException("Open export first.");
                var format = action == "bundle" ? EditorLayer.ExportFormat.Bundle : action == "json" ? EditorLayer.ExportFormat.Fingering
                    : action == "mcz" ? EditorLayer.ExportFormat.Malody : EditorLayer.ExportFormat.Mania;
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
                if (action is "osz" or "mcz") CheckChart(file!, s.Doc, action);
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
                Checks["editTools"] = true;
                break;
            default:
                throw new ArgumentException("Unknown editing action: " + action);
        }

        yield return Wait(Num(step, "settle", 0.8f));
    }

    private static void CheckChart(string path, EditDocument doc, string format)
    {
        using var stream = File.OpenRead(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.Entries.Single(e => e.Name.EndsWith(format == "osz" ? ".osu" : ".mc")).Open());
        var text = reader.ReadToEnd();
        (int Lane, bool Hold)[] presses;
        if (format == "osz")
        {
            var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            presses = lines.Skip(Array.IndexOf(lines, "[HitObjects]") + 1).Select(line => line.Split(','))
                .Select(parts => (int.Parse(parts[0]) * doc.Keys / 512, (int.Parse(parts[3]) & 128) != 0)).ToArray();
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
