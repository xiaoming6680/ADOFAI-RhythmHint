using System;
using System.Collections;
using System.Linq;
using Newtonsoft.Json.Linq;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

internal static partial class AutoShot
{
    // 开发脚本验证曲库顶栏，仍走真实 IMGUI 控件编号、按下、释放和数据刷新。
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

    // 同上，换成滑条收到的：走真实的按下、拖动、松开，用来核对拖到一半控件数量变了也不断
    private static (string Id, EventType Type, float At)? _sliderInput;

    internal static TabEvent SliderInput(string id, Rect track)
    {
        if (_sliderInput is not { } pending || pending.Id != id || pending.Type == EventType.MouseDown || Event.current.type != EventType.Repaint) return default;
        _sliderInput = null;
        return new TabEvent(new Event { type = pending.Type, button = 0, mousePosition = new Vector2(track.x + (track.width * pending.At), track.center.y) });
    }

    /// <summary>按下单独处理：Unity 把窗口里伪造的 MouseDown 当成鼠标不在窗口内而忽略，直接走滑条自己的按下那一段。返回按在滑轨的哪里。</summary>
    internal static float? SliderPressed(string id)
    {
        if (_sliderInput is not { Type: EventType.MouseDown } pending || pending.Id != id || Event.current.type != EventType.Repaint) return null;
        _sliderInput = null;
        return pending.At;
    }

    /// <summary>
    /// slideThrough：（有 path 时先载入那一关，停在开始前）在排键页上按住 id 这条滑条，从 from 一格一格拖到 to（0–1），松手。checks 记每一步的换手间隔、这一关的键数和拖动有没有断。
    /// </summary>
    private static IEnumerator SlideThrough(JObject step)
    {
        var id = Text(step, "id", "reset");
        var name = Text(step, "name", "slide");
        var (from, to) = (Num(step, "from", 0.15f), Num(step, "to", 0.6f));
        var overlay = Main.Overlay!;
        if (Text(step, "path", string.Empty) is { Length: > 0 } path)
        {
            // 载入一关、停在「按任意键开始」：用户就是在这时打开设置拖的
            path = ExpandPath(path);
            var old = Controller();
            LoadLevel(path);
            yield return WaitFor(() => WaitingToStart(path, old), Num(step, "timeout", 60));
            if (_waitProblem != null) throw new InvalidOperationException("Level did not load.");
            yield return Wait(1);
        }

        yield return OpenSettings("rules", 1, 2.5f, id);
        var seen = new JArray();
        var startReads = _levelReads;
        var startScans = _floorScans;
        IEnumerator Send(EventType type, float at)
        {
            _sliderInput = (id, type, at);
            yield return WaitFor(() => _sliderInput == null, 3);
            if (_waitProblem != null) throw new InvalidOperationException("Slider did not receive " + type);
            yield return Wait(0.06f);
            seen.Add(new JArray(Main.Settings.ActiveResetWindowMs, overlay.LevelKeys, Window(overlay).Dragging));
        }

        yield return Send(EventType.MouseDown, from);
        for (var i = 1; i <= 12; i++) yield return Send(EventType.MouseDrag, Mathf.Lerp(from, to, i / 12f));
        yield return Shot(name);
        var dragReads = _levelReads - startReads;
        Checks[name + "DragReads"] = dragReads;
        Checks[name + "DragScans"] = _floorScans - startScans;
        var checkReads = (bool?)step["checkReads"] == true;
        var held = Window(overlay).Dragging;
        if ((bool?)step["closeHeld"] == true)
        {
            if (!held) throw new InvalidOperationException("No slider held before F8.");
            var window = Window(overlay);
            window.Toggle();
            Checks[name + "ReleasedOnClose"] = GUIUtility.hotControl == 0;
            yield return Wait(0.8f);
            Checks[name + "CloseReads"] = _levelReads - startReads;
            Checks[name + "CloseScans"] = _floorScans - startScans;
            if (checkReads && _floorScans != startScans)
                throw new InvalidOperationException("Closing settings scanned the chart again for background planning.");
            if (checkReads && _levelReads != startReads)
                throw new InvalidOperationException("The closing animation unnecessarily reread the level.");
            window.Toggle();
            yield return Wait(0.5f);
            var free = !window.Dragging && GUIUtility.hotControl == 0;
            Checks[name + "FreeAfterReopen"] = free;
            if (!free || (bool?)Checks[name + "ReleasedOnClose"] != true)
                throw new InvalidOperationException("Closing settings during a drag left the mouse captured.");
        }
        else if ((bool?)step["blurHeld"] == true)
        {
            if (!held) throw new InvalidOperationException("No slider held before focus loss.");
            Call(overlay, typeof(Overlay), "OnApplicationFocus", false);
            Checks[name + "ReleasedOnBlur"] = !Window(overlay).Dragging && GUIUtility.hotControl == 0;
            if ((bool?)Checks[name + "ReleasedOnBlur"] != true)
                throw new InvalidOperationException("Focus loss left the mouse captured.");
        }
        else yield return Send(EventType.MouseUp, to);
        if (checkReads && _levelReads == startReads)
        {
            yield return WaitFor(() => _levelReads > startReads, 5);
            if (_waitProblem != null) throw new InvalidOperationException("Slider release did not refresh the level.");
        }
        yield return Wait(0.8f);
        seen.Add(new JArray(Main.Settings.ActiveResetWindowMs, overlay.LevelKeys, Window(overlay).Dragging));
        Checks[name] = seen;
        Checks[name + "TotalReads"] = _levelReads - startReads;
        Checks[name + "TotalScans"] = _floorScans - startScans;
        if (checkReads && _floorScans - startScans != 1)
            throw new InvalidOperationException("Expected a single floor scan when applying the slider change.");
        yield return Shot(name + "-released");
        if (checkReads && (!held || Window(overlay).Dragging || dragReads != 0 || _levelReads - startReads != 1))
            throw new InvalidOperationException("Expected one level read on release and none while dragging.");
    }

    internal static TabEvent TabInput(int index, Rect r)
    {
        if (_tabInput is not { } pending || pending.Index != index || Event.current.type != EventType.Layout) return default;
        _tabInput = null;
        var x = pending.Outside ? r.x - 40 : pending.Close ? r.xMax - 10 : r.x + 20;
        return new TabEvent(new Event { type = pending.Type, button = 0, mousePosition = new Vector2(x, r.center.y) });
    }

    private static IEnumerator ClickTab(int index, bool close = false, bool outside = false)
    {
        foreach (var type in new[] { EventType.MouseDown, EventType.MouseUp })
        {
            _tabInput = (index, type, close, outside && type == EventType.MouseUp);
            yield return WaitFor(() => _tabInput == null, 2);
            if (_waitProblem != null) throw new InvalidOperationException("Library control " + index + " did not receive " + type);
            yield return Wait(0.28f);
        }
        if (GUIUtility.hotControl != 0) throw new InvalidOperationException("Mouse capture leaked.");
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

            yield return ClickTab(2, false);
            if (Tab() != 2 || editor.PerfCount < 1) throw new InvalidOperationException("Could not select folder.");
            yield return Wait(1.2f); // 标题与统计数字的动画都结束再截，方便核对
            if ((bool?)step["checkTitle"] == true)
            {
                var hero = GetField(editor, typeof(EditorLayer), "_hero")!;
                var title = (string)GetField(hero, hero.GetType(), "Title")!;
                var subtitle = (string?)GetField(hero, hero.GetType(), "Subtitle") ?? string.Empty;
                if (title.Length == 0 || subtitle.Length == 0)
                    throw new InvalidOperationException("Expected a long title split across two lines.");
                var utf8 = new System.Text.UTF8Encoding(false, true);
                utf8.GetByteCount(title);
                utf8.GetByteCount(subtitle);
                Checks["folderTitleLines"] = new JArray(title, subtitle);
            }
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
            if ((bool?)step["checkOverflow"] == true)
            {
                settings.EditorFolders = string.Join("|", Enumerable.Range(1, 12)
                    .Select(i => System.IO.Path.Combine(_runDir, "Folder " + i + " - RhythmHint test")));
                yield return Wait(3.5f); // 等移除文件夹的提示收起。
                yield return Shot("tabs-first");
                yield return ClickTab(-2, false);
                int First() => (int)GetField(editor, typeof(EditorLayer), "_firstTab")!;
                if (Tab() < 2 || First() < 1) throw new InvalidOperationException("Cannot page through folder tabs.");
                yield return Shot("tabs-next");
                var first = First();
                yield return ClickTab(-1, false);
                if (Tab() >= first || First() >= first) throw new InvalidOperationException("Cannot page back.");
                Checks["folderTabOverflow"] = true;
            }
        }
        finally
        {
            _tabInput = null;
            settings.EditorFolders = original;
        }
    }

    private static IEnumerator TestRatingControls()
    {
        if (!Active || RatingFolders == null || !_savesBlocked) throw new InvalidOperationException("Isolated library required.");
        var editor = Editor();
        var worker = (LibraryEstimator)GetField(editor, typeof(EditorLayer), "_estimator")!;
        bool Cancelled() => (bool)GetField(editor, typeof(EditorLayer), "_cancelledBatch")!;
        try
        {
            yield return WaitFor(() => worker.Running && worker.Online, 5);
            if (_waitProblem != null) throw new InvalidOperationException("No active batch.");
            yield return Shot("rating-active");
            yield return ClickTab(-3);
            yield return WaitFor(() => Cancelled() && !worker.Running, 5);
            if (_waitProblem != null) throw new InvalidOperationException("Cancellation did not stop the batch.");
            yield return Wait(1.6f);
            if (worker.Running || !Cancelled()) throw new InvalidOperationException("Unexpected restart.");
            yield return Shot("rating-cancelled");
            yield return ClickTab(-4);
            if (Cancelled() || !worker.Online) throw new InvalidOperationException("Retry did not start a new online batch.");
            Checks["ratingControls"] = true;
        }
        finally { _tabInput = null; }
    }

    internal static void RatingRefresh(int number, string status)
    {
        Checks["ratingRefresh" + number] = status.Length == 0 ? "ok" : status;
        Logger.Log("TUF " + number + " " + Checks["ratingRefresh" + number]);
    }

    // 只读取本轮隔离曲库的状态，不选歌、不打开界面、不代替待验的自动查询。
    private static IEnumerator CheckLibraryScale(JObject step)
    {
        if (!Active || RatingFolders == null || !_savesBlocked) throw new InvalidOperationException("Isolated library required.");
        var editor = Editor();
        var library = (LevelLibrary)GetField(editor, typeof(EditorLayer), "_library")!;
        var worker = (LibraryEstimator)GetField(editor, typeof(EditorLayer), "_estimator")!;
        var count = (int)Num(step, "count", 0);
        var failures = (int)Num(step, "failures", 0);
        var local = (int)Num(step, "local", 0);
        var jobs = (int)Num(step, "jobs", count);
        var ratings = Main.Overlay!.Ratings;
        yield return WaitFor(() => library.RatingFiles?.Count == count && library.StatsReady &&
            GetField(editor, typeof(EditorLayer), "_checkedFiles") == library.RatingFiles &&
            GetField(editor, typeof(EditorLayer), "_collecting") == null &&
            !worker.Running && worker.Done == jobs, Num(step, "timeout", 60));
        var known = 0;
        var unverified = 0;
        var current = 0;
        if (library.RatingFiles != null)
        {
            foreach (var item in library.RatingFiles)
            {
                var stats = library.StatsOf(item.Key);
                if (!stats.Current(item.Value) || stats.Tier <= 0) continue;
                current++;
                if (stats.BeyondTufLimit) unverified++;
                if (ratings.Known(stats.TufKey)) known++;
            }
        }
        Checks["libraryScale"] = new JObject
        {
            ["files"] = library.RatingFiles?.Count, ["done"] = worker.Done, ["total"] = worker.Total,
            ["failed"] = worker.Failed, ["current"] = current, ["cached"] = known, ["local"] = unverified,
        };
        if (_waitProblem != null || worker.Failed != failures || current != count - failures ||
            known != current - local || unverified != local || worker.Total != jobs)
            throw new InvalidOperationException("Unexpected library scale: " + Checks["libraryScale"]);
        yield return Wait(1);
    }

    private static IEnumerator CheckRatings(JObject step)
    {
        if (RatingFolders == null) throw new InvalidOperationException("Specify ratingFolders before starting the mod.");
        var editor = Editor();
        var library = (LevelLibrary)GetField(editor, typeof(EditorLayer), "_library")!;
        var worker = (LibraryEstimator)GetField(editor, typeof(EditorLayer), "_estimator")!;
        var ratings = Main.Overlay!.Ratings;
        var name = Text(step, "name", "ratings");
        var expected = (JArray?)step["expect"] ?? new JArray();
        bool Match()
        {
            if ((bool?)step["online"] == false) return ratings.Client == null && !worker.Running;
            if (!ratings.LastRefreshSucceeded || !library.StatsReady || library.RatingFiles == null || worker.Running) return false;
            foreach (var entry in expected)
            {
                var path = (string)entry["path"]!;
                var stats = library.StatsOf(path);
                if (!library.Current(path, stats) || stats.Tier < 1 || !ratings.Known(stats.TufKey)) return false;
                if ((ratings.Get(stats.TufKey)?.Code ?? "") != (string)entry["code"]!) return false;
            }
            return true;
        }
        yield return WaitFor(Match, Num(step, "timeout", 50));
        var rows = new JArray();
        foreach (var entry in expected)
        {
            var path = (string)entry["path"]!;
            var stats = library.StatsOf(path);
            var rating = ratings.Get(stats.TufKey);
            rows.Add(new JObject
            {
                ["current"] = library.Current(path, stats), ["estimate"] = stats.Tier, ["official"] = rating?.Code,
                ["id"] = rating?.LevelId, ["known"] = ratings.Known(stats.TufKey),
            });
        }
        Checks[name] = new JObject
        {
            ["editorOpen"] = EditorLayer.Covering, ["refreshes"] = ratings.Refreshed, ["connected"] = ratings.LastRefreshSucceeded,
            ["enabled"] = ratings.Client != null, ["total"] = worker.Total, ["done"] = worker.Done, ["rows"] = rows,
        };
        if (_waitProblem != null) throw new InvalidOperationException("Unexpected ratings: " + Checks[name]);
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
        // 正常循环也会归零。必须同时看到真实音频采样和游标前进，停在非零位置也算失败。
        var sampleAt = preview.SampleTime;
        var cursorAt = preview.Progress;
        yield return WaitFor(() => preview.Playing == editor.SampleSong && preview.Progress > 0 &&
            Math.Abs(preview.SampleTime - sampleAt) > 0.005 && Math.Abs(preview.Progress - cursorAt) > 0.0001, 1);
        if (_waitProblem != null) throw new InvalidOperationException("Stalled preview.");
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

    // 从原生编辑器进 F9。只在测试进程里让原生编辑器和手序编辑器同帧读到一次空格。
    private static IEnumerator NativeTransport(string mode)
    {
        if (mode is not ("edit" or "play" or "auto" or "paused")) throw new ArgumentException(nameof(mode));
        KeepFocus();
        PatchTestKeys();
        _autoBefore ??= AutoPlayOn();
        SetAutoPlay(mode is "auto" or "paused");
        var native = ADOBase.editor;
        if (mode != "edit")
        {
            native.Play();
            yield return WaitFor(() => native.playMode && (mode == "play" ||
                (StateName() == "PlayerControl" && ReplayApi.CurrentFloor() >= 5)), 35);
            if (_waitProblem != null) throw new InvalidOperationException("Native play did not start: " + StateName());
            if (mode == "paused") ReplayApi.TogglePause();
        }

        yield return OpenEditor(30);
        yield return Wait(1.3f);
        var editor = Editor();
        if (Page(editor) != "Edit" || GetField(editor, typeof(EditorLayer), "_session") is not EditSession s)
            throw new InvalidOperationException("F9 failed to load the native chart.");
        var player = (EditorPlayer)GetField(editor, typeof(EditorLayer), "_player")!;
        var music = (AudioSource)GetField(player, typeof(EditorPlayer), "_music")!;
        var from = Math.Max(4, 4 - s.MusicOffset);
        Call(editor, typeof(EditorLayer), "SeekView", s, from);
        player.SetSpeed(1);
        player.HitSounds = false;
        var before = SongTime();
        var original = scrConductor.instance.song;
        var sample = original.timeSamples;
        var paused = ReplayApi.Paused();
        var listener = AudioListener.pause;
        var floor = ReplayApi.CurrentFloor();
        Checks["nativeMode"] = mode;
        Checks["nativeBefore"] = new JArray(native.playMode, AutoPlayOn(), paused, listener, floor, before);
        var trace = new JArray();
        Checks["nativeTrace"] = trace;
        void Observe() => trace.Add(new JArray(original.isPlaying, original.timeSamples, music.isPlaying,
            music.timeSamples, s.ViewTime, AudioListener.pause, SongTime()));
        Observe();
        Checks["nativeAudio"] = new JArray(original.clip.loadType.ToString(), original.clip.frequency, original.clip == music.clip,
            original.ignoreListenerPause, music.ignoreListenerPause, s.MusicOffset);
        Call(editor, typeof(EditorLayer), "TogglePlay", s);
        yield return Wait(.5f);
        Observe();
        Call(editor, typeof(EditorLayer), "TogglePlay", s);
        yield return Wait(.25f);
        Observe();
        Call(editor, typeof(EditorLayer), "SeekView", s, from);
        _spaceAt = Time.frameCount + 1;
        for (var i = 0; i < 6; i++)
        {
            yield return Wait(.2f);
            Observe();
        }
        var delta = Math.Abs(SongTime() - before);
        var gap = Math.Abs(s.ViewTime + s.MusicOffset - (double)music.timeSamples / music.clip.frequency);
        Checks["nativeSongSamples"] = original.timeSamples - sample;
        Checks["nativeAfter"] = new JArray(native.playMode, AutoPlayOn(), ReplayApi.Paused(), AudioListener.pause,
            ReplayApi.CurrentFloor(), SongTime(), player.Playing, music.isPlaying, s.ViewTime - from, gap);
        yield return Shot("native-" + mode);
        if (!player.Playing || !music.isPlaying || s.ViewTime - from < .85 || gap > .1 ||
            native.playMode != (mode != "edit") || (!paused && mode != "edit") || paused != ReplayApi.Paused()
            || listener != AudioListener.pause || original.timeSamples != sample
            || (native.playMode && (delta > .05 || ReplayApi.CurrentFloor() != floor)))
            throw new InvalidOperationException("Space failed to advance only the editor.");
        _spaceAt = Time.frameCount + 1;
        yield return Wait(.35f);
        Observe();
        if (player.Playing || music.isPlaying || ReplayApi.Paused() != paused || listener != AudioListener.pause)
            throw new InvalidOperationException("Space failed to pause only the editor.");
        Checks["nativeSpace"] = true;
        if (mode is "auto" or "paused")
        {
            if (mode == "paused")
            {
                editor.Close();
                editor.Open();
                yield return Wait(.75f);
                _spaceAt = Time.frameCount + 1;
                yield return Wait(.8f);
                if (!player.Playing || !music.isPlaying || original.timeSamples != sample)
                    throw new InvalidOperationException("F9 did not resume the editor after a rapid reopen.");
                Checks["nativeReopened"] = true;

                yield return CheckUnavailableMusic(editor, s, player, original, music, sample);
            }
            editor.Close();
            yield return Wait(1);
            Observe();
            if (!ReplayApi.Paused() || GameInputBlock.EditorOpen)
                throw new InvalidOperationException("Closing F9 did not retain the native pause.");
            var running = _gameRunning;
            _gameRunning = true;
            _spaceAt = Time.frameCount + 1;
            yield return Wait(.65f);
            _gameRunning = running;
            Observe();
            if (ReplayApi.Paused() || SongTime() - before < .25 || original.timeSamples <= sample)
                throw new InvalidOperationException("Native Space was not released after F9.");
            Checks["nativeResumed"] = true;
        }
    }

    // 原关卡已载入，试听文件临时不可用。只换测试用的路径，不移动玩家文件。
    private static IEnumerator CheckUnavailableMusic(EditorLayer editor, EditSession s, EditorPlayer player,
        AudioSource original, AudioSource music, int sample)
    {
        if (EditSandbox == null) throw new InvalidOperationException("Isolated audio directory required.");
        System.IO.Directory.CreateDirectory(EditSandbox);
        var unavailable = System.IO.Path.Combine(EditSandbox, Guid.NewGuid() + ".wav");
        var firstNote = s.Doc.Notes[0].HintTime;
        player.Load(original.clip, null, 2 - firstNote, s.Loop, unavailable);
        Call(editor, typeof(EditorLayer), "SeekView", s, firstNote);
        Call(editor, typeof(EditorLayer), "TogglePlay", s);
        yield return Wait(.8f);
        var progress = s.ViewTime - firstNote;
        Checks["nativeMissing"] = new JArray(firstNote, progress, original.timeSamples - sample,
            player.HasMusic, music.isPlaying, music.clip == original.clip);
        if (!player.Playing || progress < .45 || original.timeSamples != sample || player.HasMusic ||
            music.isPlaying || player.MusicClip != original.clip)
            throw new InvalidOperationException("Unavailable preview file interfered with the original song or cursor.");
        editor.TestMusicNotice(true);
        Checks["toastShield"] = true;
        yield return Shot("native-missing");
        Call(editor, typeof(EditorLayer), "TogglePlay", s);
        using (var stream = new System.IO.FileStream(unavailable, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
        using (var wav = new AudioDump(stream, 1, 16000, 1))
        {
            var silence = new float[16000 * 10];
            wav.Write(silence, silence.Length);
            wav.Finish();
            SetField(editor, typeof(EditorLayer), "_toast", "");
            Call(editor, typeof(EditorLayer), "TogglePlay", s);
            var requested = player.LoadingMusic;
            yield return Wait(.65f);
            Checks["nativeLocked"] = new JArray(requested, player.HasMusic, original.timeSamples - sample);
            if (!player.Playing || player.HasMusic || original.timeSamples != sample ||
                string.IsNullOrEmpty(GetField(editor, typeof(EditorLayer), "_toast") as string))
                throw new InvalidOperationException("Locked music file started the original song or failed silently.");
            Call(editor, typeof(EditorLayer), "TogglePlay", s);
        }
        var retryAt = s.ViewTime;
        Call(editor, typeof(EditorLayer), "TogglePlay", s);
        yield return Wait(.9f);
        var error = Math.Abs(s.ViewTime + 2 - firstNote - (double)music.timeSamples / 16000);
        Checks["nativeRetry"] = new JArray(s.ViewTime - retryAt, error, original.timeSamples - sample);
        if (!player.Playing || !music.isPlaying || music.clip == original.clip || s.ViewTime < retryAt + .45 ||
            error > .1 || original.timeSamples != sample)
            throw new InvalidOperationException("F9 did not reconnect to the restored file at the current cursor.");
        editor.TestMusicNotice(false);
        yield return Shot("native-restored");
    }

    // 在真实关卡中给 F9 两份只差音乐偏移的快照。不改原生编辑器、关卡文件或游戏音源。
    private static IEnumerator CheckEditorReopen()
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        if (!_savesBlocked || Page(editor) != "Edit" || !GameReader.TryGetLevel(out var level, out _) || !level.Editing)
            throw new InvalidOperationException("Use nativeEditor with transport edit.");
        EditSession Current() => (EditSession)GetField(editor, type, "_session")!;
        var first = Current();
        var snap = first.Snapshot;
        if (!System.IO.File.Exists(snap.Info.SongFile)) throw new InvalidOperationException("Local audio required.");
        void Reopen(LevelSnapshot next) => Call(editor, type, "OpenLevel", next, level, null, first.LevelPath);
        Reopen(snap);
        var reused = ReferenceEquals(first, Current());
        var adjusted = new LevelSnapshot(snap.Hits, snap.Fingering, snap.Info with { Offset = snap.Info.Offset + .25 },
            snap.Beats, snap.Tempo, snap.Tier, snap.LevelBeat);
        Reopen(adjusted);
        var shift = Current().MusicOffset - first.MusicOffset;
        Checks["reopenSame"] = reused;
        Checks["reopenShift"] = shift;
        Reopen(snap);

        // F8 改惯用手不会改变谱面指纹。新开自动稿要跟随新设置，没保存的手改稿要留下。
        var settings = Main.Settings;
        var handed = settings.LeftHanded;
        var original = Current();
        var doc = original.Doc;
        var comment = doc.Comment;
        var bindings = settings.KeyLabelsFor(doc.Keys);
        try
        {
            settings.LeftHanded = !handed;
            var labels = bindings.StartsWith("F11 ", StringComparison.Ordinal) ? "F10" : "F11";
            settings.SetKeyLabels(doc.Keys, KeyBindings.Assign(bindings, 0, labels, doc.Keys));
            var changed = (LevelSnapshot)Call(Main.Overlay, typeof(Overlay), "ReadLevel", level, null)!;
            doc.Comment = comment.Length == 0 ? "test" : "";
            Reopen(changed);
            Checks["reopenDirty"] = ReferenceEquals(original, Current()) && Current().Dirty;
            Checks["reopenBinding"] = Current().Doc.KeyLabels[0] == labels;
            doc.Comment = comment;
            Reopen(changed);
            Checks["reopenHand"] = Current().Doc.LeftHanded == !handed;
        }
        finally
        {
            doc.Comment = comment;
            settings.SetKeyLabels(doc.Keys, bindings);
            settings.LeftHanded = handed;
            Reopen(snap);
        }
        // 关卡文件可读，但游戏还没有给出 clip。快速关闭再打开后，试听仍须重新得到独立音源。
        var player = (EditorPlayer)GetField(editor, type, "_player")!;
        var music = (AudioSource)GetField(player, typeof(EditorPlayer), "_music")!;
        var s = Current();
        player.Load(null, null, s.MusicOffset, s.Loop, snap.Info.SongFile);
        yield return WaitFor(() => music.clip != null, 8);
        if (music.clip == null) throw new InvalidOperationException("Initial preview stream failed.");
        editor.Close();
        editor.Open();
        yield return Wait(.55f);
        var from = Math.Max(4, 4 - s.MusicOffset);
        Call(editor, type, "SeekView", s, from);
        Call(editor, type, "TogglePlay", s);
        yield return Wait(.95f);
        var advanced = player.Playing && music.isPlaying && music.clip != null && music.timeSamples > 0 && s.ViewTime > from + .4;
        Checks["reopenStream"] = advanced;
        Checks["reopenPosition"] = s.ViewTime - from;
        yield return Shot("reopened");
        player.Pause();
        Reopen(snap);
        var file = CheckEditorFiles(Current());
        void OpenFile() => Call(editor, type, "OpenLevel", snap, level, file, first.LevelPath);
        OpenFile();
        var beforeUpdate = Current();
        var updated = beforeUpdate.Doc.ToFingering(DateTimeOffset.UtcNow);
        updated.Comment = "updated in web editor";
        AtomicFile.WriteAllText(System.IO.Path.Combine(EditorLayer.SaveFolder, file), updated.ToJson());
        var prior = beforeUpdate.Doc.Comment;
        beforeUpdate.Doc.Comment = "unsaved in game";
        OpenFile();
        Checks["reopenConflict"] = ReferenceEquals(beforeUpdate, Current()) && Current().Dirty;
        beforeUpdate.Doc.Comment = prior;
        OpenFile();
        Checks["reopenUpdated"] = beforeUpdate.Doc.UsedFile == file && Current().Doc.Comment == updated.Comment;
        var saved = Current();
        var result = Call(editor, type, "SaveNow", saved,
            new EditSaver.Input(file, saved.Doc.Author, "saved in game"), new EditSaver.Target(file, true));
        OpenFile();
        Checks["reopenOwnSave"] = result is true && ReferenceEquals(saved, Current()) && Current().Doc.Comment == "saved in game";
        // 预览已显示「覆盖」后，网页写回同作者同键数的新版。即使时间和大小也相同，旧确认也不能覆盖它。
        if (EditSandbox == null) throw new InvalidOperationException("Use isolated editor data.");
        Call(editor, type, "Save", saved);
        yield return WaitFor(() => GetField(editor, type, "_saveTarget") != null, 5);
        if (GetField(editor, type, "_saveTarget") is not EditSaver.Target { Exists: true } preview || preview.Name != file)
            throw new InvalidOperationException("Could not preview the existing file.");
        var path = System.IO.Path.Combine(EditorLayer.SaveFolder, file);
        var originalTime = System.IO.File.GetLastWriteTimeUtc(path);
        var previous = System.IO.File.ReadAllText(path);
        var external = previous.Replace("saved in game", "saved on disk");
        if (external == previous) throw new InvalidOperationException("Missing saved comment.");
        AtomicFile.WriteAllText(path, external);
        System.IO.File.SetLastWriteTimeUtc(path, originalTime);
        var stale = Call(editor, type, "SaveNow", saved, new EditSaver.Input(file, saved.Doc.Author, "overwrite"), preview);
        Checks["saveConflict"] = stale is false && System.IO.File.ReadAllText(path) == external && saved.Doc.Comment == "saved in game";
        Call(editor, type, "CancelSave");
        if (!Checks.Value<bool>("saveConflict")) throw new InvalidOperationException("Stale save confirmation replaced another edit.");
        OpenFile();
        Checks["saveConflictReload"] = Current().Doc.Comment == "saved on disk";
        if (!Checks.Value<bool>("saveConflictReload")) throw new InvalidOperationException("Conflict left a stale editor file in the cache.");
        if (!Checks.Value<bool>("reopenBusy") || !Checks.Value<bool>("reopenRetry") || !Checks.Value<bool>("reopenUpdated")
            || !Checks.Value<bool>("reopenConflict") || !Checks.Value<bool>("reopenOwnSave"))
            throw new InvalidOperationException("An externally updated fingering was stale or permanently unavailable.");
        if (!Checks.Value<bool>("reopenHand") || !Checks.Value<bool>("reopenDirty") || !Checks.Value<bool>("reopenBinding"))
            throw new InvalidOperationException("Reopen lost the edited document or kept outdated bindings / handedness.");
        if (!reused || Math.Abs(shift - .25) > .001 || !advanced)
            throw new InvalidOperationException("Reopen lost timing, edit history or local audio.");
    }

    // 从关卡暂停菜单进 F9：原歌必须停着，编辑器里的音乐、进度条和音符却要一起走。
    private static IEnumerator CheckPausedPlayback()
    {
        var editor = Editor();
        var type = typeof(EditorLayer);
        if (!_savesBlocked || !ReplayApi.Paused() || GetField(editor, type, "_session") is not EditSession s)
            throw new InvalidOperationException("Paused editor required.");
        var player = (EditorPlayer)GetField(editor, type, "_player")!;
        var source = (AudioSource)GetField(player, typeof(EditorPlayer), "_music")!;
        player.SetSpeed(1);
        // 复现录屏中从音乐前的空白起播，检查空白不能跳过，也不能等到音乐进来才开始移动。
        var lead = Math.Max(s.Start, -s.MusicOffset - 0.6);
        if (lead + s.MusicOffset < -0.45)
        {
            Call(editor, type, "SeekView", s, lead);
            Call(editor, type, "TogglePlay", s);
            yield return Wait(0.25f);
            Checks["silentLeadAdvance"] = s.ViewTime - lead;
            if (s.ViewTime <= lead + 0.1 || source.timeSamples != 0)
                throw new InvalidOperationException("Silent lead did not advance or music started early.");
            yield return Wait(0.65f);
            var at = (double)source.timeSamples / source.clip.frequency;
            Checks["leadAudioSeconds"] = at;
            if (at <= 0 || Math.Abs(at - s.ViewTime - s.MusicOffset) > 0.08)
                throw new InvalidOperationException("Music did not join the timeline after the silent lead.");
            Call(editor, type, "TogglePlay", s);
        }
        var from = Math.Max(1.276, 1.276 - s.MusicOffset);
        Call(editor, type, "SeekView", s, from);
        var dsp = AudioSettings.dspTime;
        var start = Time.realtimeSinceStartupAsDouble;
        var paused = AudioListener.pause;
        Call(editor, type, "TogglePlay", s);
        var samples = new JArray();
        Checks["pausedPlayback"] = samples;
        var next = 0.1;
        var maxGap = 0d;
        var last = from;
        var frames = 0;
        var still = 0;
        while (true)
        {
            yield return null;
            var elapsed = Time.realtimeSinceStartupAsDouble - start;
            if (elapsed > 0.25)
            {
                frames++;
                if (s.ViewTime == last) still++;
            }
            last = s.ViewTime;
            if (elapsed < next) continue;
            next += 0.1;
            var audio = (double)source.timeSamples / source.clip.frequency - s.MusicOffset;
            samples.Add(new JArray(elapsed, AudioSettings.dspTime - dsp, s.ViewTime, audio, AudioListener.pause));
            if (elapsed > 0.25) maxGap = Math.Max(maxGap, Math.Abs(s.ViewTime - audio));
            if (elapsed >= 1.3) break;
        }
        Checks["pausedPlaybackMaxGap"] = maxGap;
        Checks["pausedPlaybackFrames"] = frames;
        Checks["pausedPlaybackStill"] = still;
        if (!player.Playing || s.ViewTime < from + 1 || !source.isPlaying || maxGap > 0.1 ||
            !ReplayApi.Paused() || AudioListener.pause != paused)
            throw new InvalidOperationException("Editor timeline stalled or detached from audio while game paused.");
        Call(editor, type, "TogglePlay", s);
        var stopped = s.ViewTime;
        yield return Wait(0.3f);
        if (Math.Abs(s.ViewTime - stopped) > 0.005 || source.isPlaying)
            throw new InvalidOperationException("Editor audio or timeline continued after pause.");
        if (paused && frames > 100 && still > frames / 4)
            throw new InvalidOperationException("Timeline only moves on audio buffer boundaries.");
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

    internal void TestMusicNotice(bool visible)
    {
        if (!_visible || _page != Page.Edit || _toastMotion.Drawing != visible ||
            (_toastBounds.width > 0) != visible || (visible && _toast != MusicUnavailable))
            throw new InvalidOperationException("Unexpected preview notification.");
        if (!visible) return;
        var interactive = _ui.Interactive;
        try
        {
            _ui.Interactive = true;
            var down = new Event { type = EventType.MouseDown, mousePosition = _toastBounds.center };
            ShieldToast(down);
            if (down.type != EventType.Used || _ui.Interactive) throw new InvalidOperationException("Toast leaked a click.");
            _ui.Interactive = true;
            down.type = EventType.MouseDown;
            down.mousePosition = _toastBounds.center + Vector2.down * _toastBounds.height;
            ShieldToast(down);
            if (down.type != EventType.MouseDown || !_ui.Interactive) throw new InvalidOperationException("Toast blocked an outside click.");
        }
        finally { _ui.Interactive = interactive; }
    }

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
