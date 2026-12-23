using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

// 只在 perf 步骤采样。帧末写入预分配的数组，统计和 JSON 序列化都在采样后。
internal static partial class AutoShot
{
    internal enum Section { Update, OverlayGui, Editor, Replay, Windows, Panel, Baking, Viewport, Strip, Lanes, Bpm, LevelRead, Count }

    private struct Sample
    {
        public long Ticks;
    }

    private static Sample[]? _current;
    private static long _accounted;
    private static int _levelReads;
    private static int _floorScans;

    internal static void CountFloorScan() => _floorScans++;

    internal static Timer ReadingLevel()
    {
        _levelReads++;
        return Measure(Section.LevelRead);
    }

    // 独立采样线程只读秒表。主线程出现尖峰时，检查同一时间别的托管线程能否正常调度。
    private sealed class Heartbeat
    {
        internal volatile bool Stop;
        internal long Latest;
        internal long LargestGap;

        internal void Record()
        {
            var last = Stopwatch.GetTimestamp();
            while (!Stop)
            {
                Thread.Sleep(2);
                var now = Stopwatch.GetTimestamp();
                Interlocked.Exchange(ref Latest, now);
                var previous = Interlocked.Read(ref LargestGap);
                while (now - last > previous)
                {
                    var observed = Interlocked.CompareExchange(ref LargestGap, now - last, previous);
                    if (observed == previous) break;
                    previous = observed;
                }
                last = now;
            }
        }
    }

    internal static Timer Measure(Section section) => _current == null ? default : new Timer(section);

    internal readonly struct Timer : IDisposable
    {
        private readonly Section _section;
        private readonly long _start, _before;

        public Timer(Section section)
        {
            _section = section;
            _before = _accounted;
            _start = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_start == 0 || _current == null) return;
            ref var s = ref _current[(int)_section];
            // Unity 可能在窗口注册时同步回调，也可能稍后回调。嵌套阶段从外层扣除。
            var exclusive = Stopwatch.GetTimestamp() - _start - (_accounted - _before);
            s.Ticks += exclusive;
            _accounted += exclusive;
        }
    }

    private static IEnumerator MeasureFrames(JObject step)
    {
        var editor = Editor();
        EditorLayer.KeepBackground = (bool?)step["background"] ?? false;
        var seconds = Mathf.Clamp(Num(step, "seconds", 3), .1f, 30);
        var name = Text(step, "name", "sample");
        const int sections = (int)Section.Count;
        var current = new Sample[sections];
        var capacity = Mathf.CeilToInt(seconds * 2048);
        var times = new double[sections + 2][];
        for (var i = 0; i < times.Length; i++) times[i] = new double[capacity];
        var heartbeat = new Heartbeat();
        var gaps = new double[capacity];
        new Thread(heartbeat.Record) { IsBackground = true, Name = "RhythmHint frame probe" }.Start();
        var end = new WaitForEndOfFrame();
        var scale = 1000.0 / Stopwatch.Frequency;
        var count = 0;
        var over120 = 0;
        var longFrames = 0;
        var worst = 0;
        var streak = 0;
        var longest = 0;
        yield return end;
        var toggle = (bool?)step["toggle"] ?? false;
        var overlay = Main.Overlay!;
        var window = Window(overlay);
        var wasVisible = window.Visible;
        var skipped = editor.SkippedWorldFrames;
        var gc = GC.CollectionCount(0);
        var glyphs = WindowSkin.FontRebuilds;
        var heap = GC.GetTotalMemory(false);
        var toggleMs = 0.0;
        var firstFrame = -1;
        var focused = 0;
        var paced = 0;
        var gcFrames = new int[capacity];
        var fontFrames = new int[capacity];
        var beforeReads = _levelReads;
        var beforeScans = _floorScans;
        var start = Stopwatch.GetTimestamp();
        var last = start;
        try
        {
            _current = current;
            do
            {
                if (toggle && firstFrame < 0 && (last - start) * scale >= 250)
                {
                    firstFrame = count;
                    var at = Stopwatch.GetTimestamp();
                    window.Toggle(); // 与 F8 的入口相同，跳过系统级模拟按键。
                    toggleMs = (Stopwatch.GetTimestamp() - at) * scale;
                }

                yield return end;
                var now = Stopwatch.GetTimestamp();
                var latest = Interlocked.Read(ref heartbeat.Latest);
                gaps[count] = Math.Max(latest == 0 ? 0 : now - latest, Interlocked.Exchange(ref heartbeat.LargestGap, 0)) * scale;
                if (Application.isFocused) focused++;
                if (NativePacing.Period > 0) paced++;
                gcFrames[count] = GC.CollectionCount(0) - gc;
                fontFrames[count] = WindowSkin.FontRebuilds - glyphs;
                var dt = times[sections][count] = (now - last) * scale;
                last = now;
                if (dt > times[sections][worst]) worst = count;
                if (dt > 1000.0 / 120) over120++;
                if (dt > 1000.0 / 60)
                {
                    longFrames++;
                    longest = Math.Max(longest, ++streak);
                }
                else streak = 0;
                for (var i = 0; i < sections; i++)
                {
                    times[i][count] = current[i].Ticks * scale;
                    times[sections + 1][count] += times[i][count];
                    current[i] = default;
                }
                count++;
            } while (count < capacity && (last - start) * scale < seconds * 1000);
        }
        finally
        {
            heartbeat.Stop = true;
            _current = null;
            EditorLayer.KeepBackground = false;
        }

        var reads = _levelReads - beforeReads;
        var collections = GC.CollectionCount(0) - gc;
        var heapDelta = GC.GetTotalMemory(false) - heap;
        var result = new JObject
        {
            ["frames"] = count, ["over8ms"] = over120, ["over16ms"] = longFrames, ["longestRun"] = longest, ["gc"] = collections,
            ["skippedWorld"] = editor.SkippedWorldFrames - skipped,
            ["panelPresence"] = Main.Overlay?.Frame.Presence, ["inReplay"] = ReplayPlaying(),
        };
        result["heapDeltaKB"] = heapDelta / 1024;
        result["levelReads"] = reads;
        result["floorScans"] = _floorScans - beforeScans;
        result["focused"] = focused;
        result["paced"] = paced;
        result["resolution"] = Screen.width + "x" + Screen.height;
        result["mode"] = Screen.fullScreenMode.ToString();
        result["hz"] = Screen.currentResolution.refreshRateRatio.value;
        result["fontRebuilds"] = fontFrames[count - 1];
        result["settings"] = window.Visible;
        result["toggleMs"] = Math.Round(toggleMs, 4);
        result["toggleIndex"] = firstFrame;
        var samples = new JArray();
        for (var i = 0; i < count; i++)
        {
            var gcDelta = gcFrames[i] - (i > 0 ? gcFrames[i - 1] : 0);
            var fontDelta = fontFrames[i] - (i > 0 ? fontFrames[i - 1] : 0);
            if (i != worst && i != firstFrame && times[sections][i] < 8.333 && gcDelta == 0 && fontDelta == 0) continue;
            if (samples.Count >= 128 && i != worst && i != firstFrame) continue;
            samples.Add(new JArray(i, Math.Round(times[sections][i], 3), Math.Round(times[sections + 1][i], 3),
                Math.Round(times[(int)Section.Windows][i], 3), gcDelta, fontDelta,
                Math.Round(times[(int)Section.Panel][i], 3), Math.Round(times[(int)Section.Baking][i], 3),
                Math.Round(times[(int)Section.Viewport][i], 3), Math.Round(times[(int)Section.OverlayGui][i], 3),
                Math.Round(times[(int)Section.Strip][i], 3), Math.Round(times[(int)Section.Lanes][i], 3),
                Math.Round(times[(int)Section.Bpm][i], 3), Math.Round(gaps[i], 3)));
        }
        result["events"] = samples;
        for (var i = 0; i < times.Length; i++)
        {
            var key = i < sections ? ((Section)i).ToString() : i == sections ? "Frame" : "Measured";
            var values = times[i];
            var stats = new JObject { ["atSlowestFrame"] = Math.Round(values[worst], 4) };
            Array.Sort(values, 0, count);
            foreach (var q in new[] { 50, 95, 99, 100 })
                stats["ms" + q] = Math.Round(values[(count - 1) * q / 100], 4);
            result[key] = stats;
        }

        result["settingsVisible"] = window.Visible;
        Checks["perf-" + name] = result;
        if (toggle && (firstFrame < 0 || wasVisible == window.Visible))
            throw new InvalidOperationException($"{name} did not toggle settings.");
        if ((bool?)step["settledClosed"] == true && (window.Visible || overlay.Frame.Presence > 0 || overlay.GameMargins != default))
            throw new InvalidOperationException($"{name} left settings or the demo viewport open.");
        if (step["maxReads"] is { } maxReads && reads > (int)maxReads)
            throw new InvalidOperationException($"{name} read the full chart {reads} times (limit {maxReads}).");
        if (step["maxScans"] is { } maxScans && _floorScans - beforeScans > (int)maxScans)
            throw new InvalidOperationException($"{name} traversed all floors {_floorScans - beforeScans} times (limit {maxScans}).");
        if ((bool?)step["checkShield"] == true)
        {
            var shield = GetField(overlay, typeof(Overlay), "_shield")!;
            var root = (GameObject)GetField(shield, typeof(InputShield), "_root")!;
            var raycaster = root.GetComponent<UnityEngine.UI.GraphicRaycaster>();
            bool Hits(Vector2 point)
            {
                if (!raycaster.isActiveAndEnabled) return false;
                var results = new List<UnityEngine.EventSystems.RaycastResult>();
                var data = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current)
                {
                    position = new Vector2(point.x, Screen.height - point.y)
                };
                raycaster.Raycast(data, results);
                return results.Count != 0;
            }

            var bounds = window.ScreenRect;
            var corner = new Vector2(2, 2);
            var correct = window.Visible
                ? bounds.HasValue && Hits(bounds.Value.center) && Hits(corner) == bounds.Value.Contains(corner)
                : !root.activeInHierarchy && !Hits(new Vector2(Screen.width / 2f, Screen.height / 2f));
            result["shieldCorrect"] = correct;
            if (!correct) throw new InvalidOperationException($"{name} left unexpected input coverage.");
        }
    }

    // 只在启动脚本的独立游戏进程操作。走原生编辑器的打开关卡入口，transport 可指定试玩状态。
    private static IEnumerator NativeEditor(JObject step)
    {
        var path = System.IO.Path.GetFullPath(ExpandPath(Text(step, "path", "")));
        if (!_savesBlocked || !GameInputBlock.Ready || !System.IO.File.Exists(path) ||
            !ADOBase.isLevelSelect || ADOBase.isLevelEditor)
            throw new InvalidOperationException("Start at level select with an existing .adofai and save protection.");
        GCS.sceneToLoad = "scnEditor";
        GCS.worldEntrance = null;
        ADOBase.loader.LoadSceneWithTransition(WipeDirection.StartsFromRight);
        yield return WaitFor(() => ADOBase.isLevelEditor && ADOBase.editor != null &&
            ADOBase.editor.initialized && !ADOBase.editor.isLoading, 30);
        if (_waitProblem != null) throw new InvalidOperationException("Editor failed to initialize.");
        yield return Wait(0.5f);
        ADOBase.editor.OpenLevel(path);
        yield return WaitFor(() => GameReader.TryGetLevel(out var level, out _) && level.Editing &&
            level.HasTiming && string.Equals(System.IO.Path.GetFullPath(EditorLayer.LevelPathNow()), path, StringComparison.OrdinalIgnoreCase), 60);
        if (_waitProblem != null || !GameReader.TryGetLevel(out var current, out _))
            throw new InvalidOperationException("Native editor did not load the requested chart.");
        Checks["nativeFloors"] = current.Floors.Count;
        yield return Wait(1.2f);
        if (step["transport"] is { } transport) yield return NativeTransport((string)transport!);
        if ((bool?)step["checkReopen"] == true) yield return CheckEditorReopen();
        if (step["editorCover"] is { } image)
        {
            yield return OpenEditor(30);
            yield return Wait(1.2f);
            yield return CheckEditorCover(Editor(), (string)image!);
        }
        if ((bool?)step["checkChanges"] == true) yield return CheckChartChanges(current);
    }

    // 用实机的砖块列表副本模拟中间一块被销毁。不改场景、游戏的列表或关卡文件。
    private static IEnumerator CheckChartChanges(LevelState current)
    {
        var floors = new List<scrFloor>(current.Floors);
        var level = new LevelState(current.Controller, current.Conductor, floors, current.FloorSource);
        var signature = GameReader.Fingerprint(level);
        var cache = new KeyPlanCache();
        var settings = new Settings { AutoKeyCount = false, KeyCount = 4 };
        var first = cache.Get(level, cache.ReadHits(level), settings);
        var hits = first.Analysis.Hits;
        if (hits.Count < 4) throw new InvalidOperationException("Use a chart with at least four playable tiles.");
        var i = floors.FindIndex(f => f != null && f.seqID == hits[hits.Count / 2].TileIndex);
        if (i <= 0 || i >= floors.Count - 1) throw new InvalidOperationException("Expected an interior floor.");
        var saved = floors[i];
        floors[i] = null!;
        var before = _floorScans;
        settings.KeyCount = 6;
        cache.Prepare(level, settings);
        if (_floorScans != before) throw new InvalidOperationException("Replanning rescanned the floors.");
        settings.KeyCount = 4;
        var edited = cache.Get(level, cache.ReadHits(level), settings);
        if (signature != GameReader.Fingerprint(level) || ReferenceEquals(edited.Plans, first.Plans) ||
            edited.Analysis.Hits.Exists(hit => hit.TileIndex == saved.seqID))
            throw new InvalidOperationException("Missed an interior chart change.");
        floors[i] = saved;
        var restored = cache.Get(level, cache.ReadHits(level), settings);
        if (restored.Analysis.Chart != first.Analysis.Chart || ReferenceEquals(restored.Analysis, edited.Analysis))
            throw new InvalidOperationException("Chart did not recover after undo.");

        settings.KeyCount = 6;
        cache.ReadyForChange(settings);
        settings.KeyCount = 8;
        settings.LeftHanded = true;
        yield return WaitFor(() => cache.ReadyForChange(settings), 10);
        if (_waitProblem != null) throw new InvalidOperationException("Replanning did not finish.");
        var last = cache.Get(level, cache.ReadHits(level), settings);
        var fresh = new KeyPlanCache().Get(level, GameReader.ReadHits(level), settings);
        if (!ReferenceEquals(restored.Analysis, last.Analysis) || ReferenceEquals(restored.Plans, last.Plans) ||
            !SameNotes(last.Plans.Automatic(8), fresh.Plans.Automatic(8)))
            throw new InvalidOperationException("A previous plan replaced the latest settings.");
        Checks["chartChanges"] = true;
    }

    private static bool SameNotes(List<Core.PlannedNote> a, List<Core.PlannedNote> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; ++i)
        {
            if (a[i].TileIndex != b[i].TileIndex || a[i].LastTileIndex != b[i].LastTileIndex ||
                a[i].Time != b[i].Time || a[i].Lanes.Count != b[i].Lanes.Count) return false;
            foreach (var pair in a[i].Lanes)
                if (!b[i].Lanes.TryGetValue(pair.Key, out var hold) || hold != pair.Value) return false;
        }
        return true;
    }
}
