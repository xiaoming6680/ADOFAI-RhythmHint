using System;
using System.Collections;
using System.Diagnostics;
using System.Threading;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

// 只在 perf 步骤采样。帧末写入预分配的数组，统计和 JSON 序列化都在采样后。
internal static partial class AutoShot
{
    internal enum Section { Update, OverlayGui, Editor, Replay, Windows, Panel, Baking, Viewport, Strip, Lanes, Bpm, Count }

    private struct Sample
    {
        public long Ticks;
    }

    private static Sample[]? _current;
    private static long _accounted;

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
        var window = Window(Main.Overlay!);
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

        var collections = GC.CollectionCount(0) - gc;
        var heapDelta = GC.GetTotalMemory(false) - heap;
        var result = new JObject
        {
            ["frames"] = count, ["over8ms"] = over120, ["over16ms"] = longFrames, ["longestRun"] = longest, ["gc"] = collections,
            ["skippedWorld"] = editor.SkippedWorldFrames - skipped,
            ["panelPresence"] = Main.Overlay?.Frame.Presence, ["inReplay"] = ReplayPlaying(),
        };
        result["heapDeltaKB"] = heapDelta / 1024;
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

        Checks["perf-" + name] = result;
    }
}
