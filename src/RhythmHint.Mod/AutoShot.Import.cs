using System;
using System.Collections;
using System.IO;
using System.Linq;
using RhythmHint.Core;

namespace RhythmHint;

internal static partial class AutoShot
{
    private static IEnumerator TestImportEntry()
    {
        if (!_savesBlocked || !TestingImport || EditSandbox == null) throw new InvalidOperationException("Isolated import only.");
        var editor = Editor();
        Directory.CreateDirectory(Path.Combine(EditSandbox, "Downloads"));
        yield return OpenSettings("custom", 1, 1);
        editor.OpenImportLibrary();
        yield return WaitFor(() => !LoadingScreen.Active && EditorLayer.WantsLevel &&
            GetField(editor, typeof(EditorLayer), "_importBrowser") is true, 10);
        if (_waitProblem != null || Window(Main.Overlay!).Visible) throw new InvalidOperationException("F8 import failed.");
        yield return Wait(0.7f);
        yield return Shot("f8-import");
        Call(editor, typeof(EditorLayer), "Escape");
        if (GetField(editor, typeof(EditorLayer), "_browsing") is true || Page(editor) != "Library")
            throw new InvalidOperationException("Import should return to the library.");
        Checks["importEntry"] = true;
        yield return CloseEditor(1);
    }

    private static IEnumerator TestSharedLevel(bool capture, bool play)
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        if (!_savesBlocked || !TestingImport || EditSandbox == null || Page(editor) != "Edit" ||
            GetField(editor, type, "_session") is not EditSession source) throw new InvalidOperationException("Isolated import only.");
        var downloads = Path.Combine(EditSandbox, "Downloads");
        var exports = Path.Combine(EditSandbox, "Exports");
        var sourcePack = Directory.GetFiles(exports, "*" + FingeringShare.Extension).Single();
        var sourceHand = Directory.GetFiles(exports, "*.json").Single();
        var hands = Path.Combine(EditSandbox, "Fingerings");
        var worlds = Path.Combine(EditSandbox, "Worlds");
        if (EditorLayer.SaveFolder != hands || Directory.Exists(hands) || Directory.Exists(worlds))
            throw new InvalidOperationException("Import needs a clean sandbox.");
        Directory.CreateDirectory(downloads);
        File.WriteAllText(Path.Combine(downloads, "unrelated.json"), "{}");
        File.Copy(sourceHand, Path.Combine(downloads, "Shared.json"));
        Main.Settings.EditorDetectDownloads = true;
        Main.Settings.EditorIgnoredDownloads = "";
        Call(editor, type, "ShowLibrary", true);
        bool Prompt() => GetField(editor, type, "_modal") != null;
        yield return WaitFor(Prompt, 12);
        if (!Prompt()) throw new InvalidOperationException("Did not find downloaded JSON.");
        if (capture) yield return TraceShare("hand-in", 1.65f);
        else yield return Wait(0.6f);
        yield return Shot("download-hand");
        editor.ImportChoice(0);
        if (capture) yield return TraceShare("hand-out", 0.48f);
        if (Directory.Exists(hands) || Main.Settings.EditorIgnoredDownloads.Length == 0)
            throw new InvalidOperationException("Ignore wrote a file or failed.");
        yield return Wait(0.65f);

        Call(editor, type, "OpenImport");
        yield return WaitFor(() => (string?)GetField(editor, type, "_browseDir") == downloads, 6);
        yield return Wait(0.7f);
        yield return Shot("import-browser");
        Call(editor, type, "CloseBrowser");
        yield return Wait(0.08f);
        Call(editor, type, "OpenImport");
        yield return Wait(0.65f);
        Call(editor, type, "InspectImport", Path.Combine(downloads, "Shared.json"));
        yield return WaitFor(Prompt, 8);
        if (!Prompt()) throw new InvalidOperationException("No manual import confirmation.");
        yield return Wait(0.55f);
        yield return Shot("import-confirm");
        editor.ImportChoice(1);
        yield return WaitFor(() => Directory.Exists(hands) && GetField(editor, type, "_importTask") == null, 10);
        if (!Directory.Exists(hands) || Directory.GetFiles(hands, "*.json").Length != 1)
            throw new InvalidOperationException("JSON import failed.");
        Checks["manualImport"] = true;
        yield return WaitFor(Prompt, 5);
        yield return Wait(0.6f);
        yield return Shot("import-next");
        var original = Main.Settings.FingeringChoices;
        editor.ImportChoice(2);
        yield return WaitFor(Prompt, 10);
        yield return Wait(0.55f);
        yield return Shot("confirm-play");
        editor.ImportChoice(0);
        if (Main.Settings.FingeringChoices != original || !EditorLayer.WantsLevel)
            throw new InvalidOperationException("Cancelled selection changed gameplay.");
        Checks["cancelPlay"] = true;
        editor.TestMissingLevel();
        yield return Wait(0.6f);
        yield return Shot("missing-level");
        editor.ImportChoice(2);
        yield return Wait(0.6f);
        if (GetField(editor, type, "_browseForPlay") == null) throw new InvalidOperationException("Lost imported file.");
        Call(editor, type, "CloseBrowser");
        if (GetField(editor, type, "_browseForPlay") != null) throw new InvalidOperationException("Stale import selection.");
        Checks["missingLevel"] = true;
        yield return Wait(capture ? 4f : 0.8f);
        Main.Settings.ReduceMotion = !capture;
        File.Copy(sourcePack, Path.Combine(downloads, "Shared" + FingeringShare.Extension));
        SetField(editor, type, "_scanAfter", 0f);
        yield return WaitFor(Prompt, 16);
        if (!Prompt() || Directory.Exists(worlds)) throw new InvalidOperationException("No safe bundle confirmation.");
        if (capture) yield return TraceShare("pack-in", 2.1f);
        else yield return Wait(0.7f);
        yield return Shot("download-pack");
        editor.ImportChoice(2);
        if (capture) yield return TraceShare("pack-out", 0.42f);
        yield return WaitFor(Prompt, 15);
        yield return Wait(0.55f);
        yield return Shot("bundle-next");
        if (play)
        {
            if (!_startPatched) throw new InvalidOperationException("Start patch not installed.");
            Main.Settings.UseCustomFingering = false;
            Main.Settings.ShowLanes = false;
            Main.Settings.AutoKeyCount = false;
            Main.Settings.KeyCount = source.Doc.Keys == 4 ? 8 : 4;
            editor.ImportChoice(2);
            yield return WaitFor(() => Prompt() && !LoadingScreen.Active, 60);
            yield return Wait(0.6f);
            yield return Shot("bundle-confirm");
            editor.ImportChoice(1);
            yield return WaitFor(() => !EditorLayer.ShieldsGame && !LoadingScreen.Active && StateName() == "Start", 10);
            if (_waitProblem != null || !Main.Settings.ShowLanes || !Main.Settings.UseCustomFingering || !Main.Settings.AutoKeyCount)
                throw new InvalidOperationException("Shared level was not ready to play: " + StateName());
            _autoBefore ??= AutoPlayOn();
            SetAutoPlay(true);
            _gameRunning = true;
            _pressStart = true;
            yield return WaitFor(() => StateName() == "PlayerControl", 20);
            _pressStart = false;
            yield return Wait(1.1f);
            yield return Shot("bundle-game");
            var result = Main.Overlay?.Current.Snapshot?.Fingering;
            if (result?.Used != null && Main.Overlay?.Current.Snapshot is { } live)
            {
                var file = result.Used;
                Checks["matchDetails"] = $"{file.Charts[0]} / {result.Chart} chosen={result.ChosenByPlayer} keys={result.Keys} notes={result.Notes.Count}/{source.Doc.Notes.Count} fallback={result.FromAuto.Count(v => v)}";
            }
            if (_waitProblem != null || result == null || !result.ChosenByPlayer || result.FromAuto.Any(v => v) ||
                result.UsedFile != Path.GetFileName(Directory.GetFiles(hands, "*.json").Single()) ||
                result.Keys != source.Doc.Keys || result.Notes.Count != source.Doc.Notes.Count ||
                result.Notes.Where((n, i) => !EditTab.SameLanes(n.Lanes.Select(p => new LanePress(p.Key, p.Value)).ToArray(), source.Doc.Notes[i].Lanes)).Any())
                throw new InvalidOperationException("Shared level has incorrect notes: " + result?.UsedFile);
            Checks["directPlayNotes"] = result.Notes.Count;
            StopLevel();
            yield break;
        }

        editor.ImportChoice(1);
        yield return WaitFor(() => !LoadingScreen.Active && Page(editor) == "Edit"
            && GetField(editor, type, "_session") is EditSession s && s.LevelPath.StartsWith(worlds, StringComparison.OrdinalIgnoreCase), 55);
        if (_waitProblem != null || GetField(editor, type, "_session") is not EditSession current || current.Doc.UsedFile.Length == 0 ||
            current.Doc.Keys != source.Doc.Keys || current.Doc.Notes.Count != source.Doc.Notes.Count ||
            current.Doc.Notes.Any(n => !EditTab.SameLanes(n.Lanes, source.Doc.Notes[n.Id].Lanes))
            || Directory.GetFiles(hands, "*.json").Length != 1)
            throw new InvalidOperationException("Imported level did not use the shared fingering. " + _waitProblem
                + " files=" + Directory.GetFiles(hands, "*.json").Length);
        var player = (EditorPlayer)GetField(editor, type, "_player")!;
        if (!player.HasMusic) throw new InvalidOperationException("Imported music was not loaded.");
        Checks["importedNotes"] = current.Doc.Notes.Count;
        Checks["importedKeys"] = current.Doc.Keys;
        yield return Wait(0.8f);
        Call(editor, type, "TogglePlay", current);
        var at = current.ViewTime;
        yield return Wait(1.2f);
        if (!player.Playing || current.ViewTime <= at) throw new InvalidOperationException("Playback failed.");
        yield return Shot("received-playing");
        Call(editor, type, "TogglePlay", current);
        Checks["sharePlayback"] = true;
    }

    private static IEnumerator TraceShare(string name, float duration) =>
        TraceMotion(new Newtonsoft.Json.Linq.JObject
        {
            ["surface"] = "modal",
            ["name"] = name,
            ["seconds"] = duration,
            ["fps"] = 60,
        });
}

internal sealed partial class EditorLayer
{
    internal static bool SameTrialSource(EditSession s) => SamePath(LevelPathNow(), s.LevelPath);

    internal void TestMissingLevel()
    {
        if (!AutoShot.TestingImport || _session == null) throw new InvalidOperationException();
        var other = _session.Doc.ToFingering(DateTimeOffset.UtcNow);
        other.Charts.Clear();
        other.Song = "Missing level (test)";
        OfferImported(new FingeringShare.Installed("Missing.json", null), other);
    }

    internal void ImportChoice(int index)
    {
        if (!AutoShot.TestingImport || _modal == null) throw new InvalidOperationException("No import dialog");
        _modal.Buttons[index].Do();
    }
}
