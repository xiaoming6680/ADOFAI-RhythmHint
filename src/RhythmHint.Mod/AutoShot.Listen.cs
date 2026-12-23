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
        var checkReads = (bool?)step["checkReads"] == true;
        var held = Window(overlay).Dragging;
        yield return Send(EventType.MouseUp, to);
        if (checkReads && _levelReads == startReads)
        {
            yield return WaitFor(() => _levelReads > startReads, 5);
            if (_waitProblem != null) throw new InvalidOperationException("Slider release did not refresh the level.");
        }
        yield return Wait(0.8f);
        seen.Add(new JArray(Main.Settings.ActiveResetWindowMs, overlay.LevelKeys, Window(overlay).Dragging));
        Checks[name] = seen;
        Checks[name + "TotalReads"] = _levelReads - startReads;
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
