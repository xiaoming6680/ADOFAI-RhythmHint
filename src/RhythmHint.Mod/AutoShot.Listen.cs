using System;
using System.Collections;
using System.Linq;
using Newtonsoft.Json.Linq;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

internal static partial class AutoShot
{
    // 仅在开发脚本中替换页签收到的鼠标事件，仍走真实 IMGUI 控件编号、按下、释放和数据刷新。
    private static (int Index, EventType Type, bool Close, bool Outside)? _tabInput;

    internal readonly struct TabEvent : IDisposable
    {
        private readonly Event? _saved;
        public TabEvent(Event simulated)
        {
            _saved = Event.current;
            Event.current = simulated;
        }

        public void Dispose()
        {
            if (_saved != null) Event.current = _saved;
        }
    }

    internal static TabEvent TabInput(int index, Rect r)
    {
        if (_tabInput is not { } pending || pending.Index != index || Event.current.type != EventType.Layout) return default;
        _tabInput = null;
        var x = pending.Outside ? r.x - 40 : pending.Close ? r.xMax - 10 : r.x + 20;
        return new TabEvent(new Event { type = pending.Type, button = 0, mousePosition = new Vector2(x, r.center.y) });
    }

    private static IEnumerator TestFolderTabs(JObject step)
    {
        if (!_savesBlocked || !Active) throw new InvalidOperationException("Test settings required.");
        var folder = System.IO.Path.GetDirectoryName(ExpandPath(Text(step, "path", "")));
        if (string.IsNullOrEmpty(folder)) throw new ArgumentException("Missing level folder.");
        var settings = Main.Settings;
        var original = settings.EditorFolders;
        var editor = Editor();
        try
        {
            settings.EditorFolders = folder + "|" + System.IO.Path.Combine(_runDir, "ADOFAI");
            yield return EditorLibrary(30, 1.5f);
            yield return WaitFor(() => editor.PrepareWheel(), 15);
            if (_waitProblem != null) throw new InvalidOperationException("Library not ready.");
            yield return Wait(0.5f);
            int Tab() => (int)GetField(editor, typeof(EditorLayer), "_libTab")!;
            IEnumerator ClickTab(int index, bool close, bool outside = false)
            {
                foreach (var type in new[] { EventType.MouseDown, EventType.MouseUp })
                {
                    _tabInput = (index, type, close, outside && type == EventType.MouseUp);
                    yield return WaitFor(() => _tabInput == null, 2);
                    if (_waitProblem != null) throw new InvalidOperationException("Tab did not receive " + type);
                    yield return Wait(0.28f);
                }
                if (GUIUtility.hotControl != 0) throw new InvalidOperationException("Mouse capture leaked.");
            }

            yield return ClickTab(2, false);
            if (Tab() != 2 || editor.PerfCount < 1) throw new InvalidOperationException("Could not select folder.");
            yield return Shot("folder-selected");
            yield return ClickTab(2, true, true);
            if (Tab() != 2 || EditorLayer.CommonFolders().Count != 2) throw new InvalidOperationException("Drag out did not cancel.");
            yield return ClickTab(3, false);
            if (Tab() != 3 || editor.PerfCount != 0) throw new InvalidOperationException("Could not select empty folder.");
            yield return ClickTab(2, true);
            if (Tab() != 2 || EditorLayer.CommonFolders().Count != 1 || editor.PerfCount != 0)
                throw new InvalidOperationException("Selection lost after removing preceding folder.");
            yield return ClickTab(2, true);
            if (Tab() != 1 || settings.EditorFolders.Length != 0) throw new InvalidOperationException("Could not remove selected folder.");
            yield return Shot("folder-removed");
            Checks["folderTabClicks"] = true;
        }
        finally
        {
            _tabInput = null;
            settings.EditorFolders = original;
        }
    }

    private static IEnumerator TestListen(string path)
    {
        var editor = Editor();
        if (Page(editor) != "Library") throw new InvalidOperationException("Open editor library first.");
        Main.Settings.EditorPreviewOff = false;
        Main.Settings.EditorDetectDownloads = false;
        yield return WaitFor(() => editor.SampleLibrarySelection(path), 15);
        if (_waitProblem != null) throw new InvalidOperationException("Missing library entry.");
        var preview = (LibraryPreview)GetField(editor, typeof(EditorLayer), "_preview")!;
        yield return WaitFor(() => preview.Ready && preview.Playing.Length != 0 && preview.Playing == editor.SampleSong, 18);
        if (_waitProblem != null) throw new InvalidOperationException("No preview playback.");
        yield return Wait(1.4f);
        var library = (LevelLibrary)GetField(editor, typeof(EditorLayer), "_library")!;
        yield return WaitFor(() => library.Find(path) is { } level && library.StatsOf(path).Current(level), 5);
        Checks["libraryTier"] = library.StatsOf(path).Tier;
        Checks["librarySeconds"] = library.StatsOf(path).Seconds;
        Checks["libraryRated"] = _waitProblem == null;
        Checks["previewStart"] = preview.Span.Start;
        Checks["previewLength"] = preview.Span.Length;
        yield return WaitFor(() => preview.Peaks.Length == PreviewEnvelope.Bars, 8);
        if (_waitProblem != null) throw new InvalidOperationException("No complete waveform.");
        var waveform = preview.Peaks.ToArray();
        Checks["previewPeaks"] = waveform.Count(v => v > 0);
        if (!waveform.Any(v => v > 0)) throw new InvalidOperationException("Expected non-silent audio fixture.");
        if (preview.Progress <= 0) throw new InvalidOperationException("Stalled preview.");
        Call(editor, typeof(EditorLayer), "SeekPreview", 0.3f);
        yield return Wait(0.22f);
        yield return Shot("library-playing");
        Call(editor, typeof(EditorLayer), "TogglePreview");
        yield return Wait(0.2f);
        var at = preview.Progress;
        yield return Wait(0.4f);
        if (Math.Abs(at - preview.Progress) > 0.001f || preview.Playing.Length != 0)
            throw new InvalidOperationException("Pause changed preview position.");
        yield return Shot("library-paused");
        Call(editor, typeof(EditorLayer), "TogglePreview");
        yield return Wait(0.18f);
        if (preview.Progress <= at) throw new InvalidOperationException("Preview did not resume.");
        Call(editor, typeof(EditorLayer), "SeekPreview", 0.999f);
        yield return Wait(0.4f);
        if (preview.Progress > 0.6f) throw new InvalidOperationException("Preview did not loop.");
        Call(editor, typeof(EditorLayer), "SeekPreview", 0.56f);
        yield return Wait(0.7f);
        Checks["previewMeasuredBars"] = preview.Peaks.Count(v => v > 0);
        Checks["previewAudioTime"] = preview.SampleTime;
        Checks["previewCursorTime"] = preview.Span.TimeAt(preview.Progress);
        if (Math.Abs(preview.SampleTime - preview.Span.TimeAt(preview.Progress)) > 0.2)
            throw new InvalidOperationException("Preview source and cursor diverged.");
        if (!waveform.SequenceEqual(preview.Peaks)) throw new InvalidOperationException("Waveform changed during playback.");
        Checks["previewStable"] = true;
        Checks["previewSeekPauseLoop"] = true;
        yield return Shot("library-loop");
    }

    private static IEnumerator TestIntroAudio()
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        if (GetField(editor, type, "_session") is not EditSession s || Page(editor) != "Edit")
            throw new InvalidOperationException("Editor required.");
        var player = (EditorPlayer)GetField(editor, type, "_player")!;
        if (player.Playing || !player.HasMusic || s.ViewTime != s.Start || s.Start > 0 || s.Start + s.MusicOffset > 0)
            throw new InvalidOperationException($"Opening position {s.ViewTime} / offset {s.MusicOffset}");
        Checks["introStart"] = s.ViewTime;
        Checks["introOffset"] = s.MusicOffset;
        Checks["introFirstNote"] = s.Doc.Notes[0].HintTime;
        Call(editor, type, "TogglePlay", s);
        var src = (AudioSource)GetField(player, typeof(EditorPlayer), "_music")!;
        var limit = Time.realtimeSinceStartup + 15;
        while (src.timeSamples == 0 && Time.realtimeSinceStartup < limit) yield return null;
        var audible = (double)src.timeSamples / src.clip.frequency;
        Checks["introFirstSampleSeconds"] = audible;
        if (audible <= 0 || audible > 0.1) throw new InvalidOperationException("Intro was skipped or audio never started.");
        Call(editor, type, "TogglePlay", s);
        Call(editor, type, "SeekView", s, 12d);
        Call(editor, type, "ToStart", s);
        Call(editor, type, "TogglePlay", s);
        if (Math.Abs(player.Position - s.Start) > 0.015) throw new InvalidOperationException("Home skipped the intro.");
        Call(editor, type, "TogglePlay", s);
        Checks["introHome"] = true;
    }

    private static IEnumerator TestEditorLoop()
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        if (!_savesBlocked || Page(editor) != "Edit" || GetField(editor, type, "_session") is not EditSession s)
            throw new InvalidOperationException("Editor must be open.");
        var player = (EditorPlayer)GetField(editor, type, "_player")!;
        Checks["loadedTier"] = Main.Overlay?.Current.Snapshot?.Tier ?? 0;
        Checks["loadedSeconds"] = s.End;
        if (!player.HasMusic) throw new InvalidOperationException("No music for loop test.");
        const double start = 78.011;
        const double end = start + 0.8;
        Call(editor, type, "SeekView", s, start);
        Call(editor, type, "TogglePlay", s);
        if (Math.Abs(player.Position - start) > 0.015) throw new InvalidOperationException("Play started before the seek destination.");
        yield return Wait(0.2f);
        Call(editor, type, "Reveal", s, start + 12);
        yield return Wait(0.45f);
        Call(editor, type, "TogglePlay", s);
        var paused = s.ViewTime;
        yield return Wait(0.5f);
        if (Math.Abs(s.ViewTime - paused) > 0.005) throw new InvalidOperationException("A paused jump drifted.");
        Checks["pauseAfterJump"] = true;
        Call(editor, type, "SeekView", s, start);
        Call(editor, type, "MarkLoop", s, true);
        Call(editor, type, "SeekView", s, end);
        Call(editor, type, "MarkLoop", s, false);
        if (!s.Loop.Active || s.Loop.A != start || s.Loop.B != end) throw new InvalidOperationException("Wrong markers.");
        Call(editor, type, "ToStart", s);
        Call(editor, type, "TogglePlay", s);
        foreach (var speed in new[] { 1f, 0.75f, 0.5f })
        {
            player.SetSpeed(speed);
            var t = Time.unscaledTime;
            var previous = player.Position;
            var wraps = 0;
            var count = 0;
            var maxGap = 0.0;
            while (Time.unscaledTime - t < 2.2 / speed)
            {
                yield return null;
                var at = player.Position;
                if (at < start - 0.001 || at > end + 0.001) throw new InvalidOperationException("Outside the loop.");
                if (at < previous - 0.3) wraps++;
                previous = at;
                if (at > start + 0.16 && at < end - 0.12)
                {
                    var src = (AudioSource)GetField(player, typeof(EditorPlayer), "_music")!;
                    if (src.isPlaying)
                    {
                        count++;
                        maxGap = Math.Max(maxGap, Math.Abs((double)src.timeSamples / src.clip.frequency - at - s.MusicOffset));
                    }
                }
            }
            Checks["loopWraps" + speed] = wraps;
            Checks["loopSamples" + speed] = count;
            Checks["loopMaxGap" + speed] = maxGap;
            if (count < 5 || wraps < 2 || maxGap > 0.15) throw new InvalidOperationException("Loop source did not follow its time.");
            if (speed == 1) yield return Shot("loop-playing");
        }

        Call(editor, type, "TogglePlay", s);
        Call(editor, type, "ClearLoop", s);
        if (s.Loop.Active || player.Playing) throw new InvalidOperationException("Loop did not stop.");
        Checks["loopTest"] = true;
    }
}

internal sealed partial class EditorLayer
{
    internal string SampleSong => _previewSong;

    internal bool SampleLibrarySelection(string path)
    {
        if (_libTab != 1) SwitchTab(1);
        BuildEntries();
        var index = _entries.FindIndex(e => SamePath(path, e.Path));
        if (index < 0) return false;
        _libSelected = index;
        _libCard = null;
        return true;
    }
}
