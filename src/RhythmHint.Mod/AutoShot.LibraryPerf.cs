using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace RhythmHint;

internal static partial class AutoShot
{
    internal static long LibraryTicks, CoverTicks;

    private static IEnumerator TestLibraryPerformance(JObject step)
    {
        var editor = Editor();
        var menu = ADOBase.conductor?.song;
        var muted = menu != null && menu.mute;
        void Music(string key)
        {
            Checks[key + "MenuPlaying"] = menu != null && menu.isPlaying;
            Checks[key + "MenuMuted"] = menu != null && menu.mute;
            Checks[key + "MenuVolume"] = menu == null ? -1 : menu.volume;
            Checks[key + "MenuTime"] = menu == null ? -1 : menu.time;
            Checks[key + "Preview"] = editor.PerfPreview;
            if (EditorLayer.Covering && menu != null && menu.isPlaying && !menu.mute)
                throw new InvalidOperationException("Menu music overlaps the editor.");
            Checks[key + "PreviewOutput"] = editor.PerfPlaying;
            Checks[key + "PreviewAt"] = editor.PerfTime;
        }
        Music("before");
        yield return EditorLibrary(30, 0.6f);
        yield return WaitFor(() => editor.PrepareWheel(), 20);
        if (_waitProblem != null) throw new InvalidOperationException("Need custom levels.");
        yield return Wait(1.5f);
        Music("editor");
        var count = Math.Min((int)Num(step, "count", 35), editor.PerfCount - 1);
        Checks["levelCount"] = editor.PerfCount;
        if (step["queries"] is JObject queries)
        {
            foreach (var query in queries.Properties())
            {
                editor.PerfSearch(query.Name);
                if (editor.PerfCount != (int)query.Value)
                    throw new InvalidOperationException("Unexpected filtered library size: " + editor.PerfCount);
                yield return null;
            }
            editor.PerfSearch("");
            if (!editor.PrepareWheel()) throw new InvalidOperationException("Could not restore library.");
            Checks["libraryQueries"] = queries.Count;
        }
        var interval = Num(step, "interval", 0.10f);
        yield return ScrollSample(editor, "idle", 0, (int)Num(step, "idle", 10), interval);
        yield return ScrollSample(editor, "cold", 1, count, interval);
        yield return ScrollSample(editor, "stop", 0, 13, 0.1f);
        Music("settled");
        if ((bool?)step["capture"] == true) yield return Shot("cover-check");
        if ((bool?)step["audio"] == true && !editor.PerfPlaying)
            throw new InvalidOperationException("No active audio source for the selected preview.");
        yield return ScrollSample(editor, "warm", -1, count, interval);
        yield return Wait(1.2f);
        Checks["coversReady"] = editor.PerfCovers;
        yield return Shot("library-settled");
        yield return CloseEditor(0.85f);
        Music("after");
        if (menu != null && menu.mute != muted)
            throw new InvalidOperationException("Menu mute state was not restored.");
    }

    private static IEnumerator ScrollSample(EditorLayer editor, string name, int delta, int count, float interval)
    {
        var frame = new List<double>(8192);
        var draw = new List<double>(8192);
        var cover = new List<double>(8192);
        var end = new WaitForEndOfFrame();
        var gc = GC.CollectionCount(0);
        var step = 0;
        var longest = 0.0;
        var scale = 1000.0 / Stopwatch.Frequency;
        yield return end;
        LibraryTicks = CoverTicks = 0;
        var start = Stopwatch.GetTimestamp();
        var prev = start;
        while (true)
        {
            var elapsed = (prev - start) * scale;
            if (step < count && elapsed >= step * interval * 1000)
            {
                if (delta != 0) editor.PerfScroll(delta);
                step++;
            }
            if (step == count && elapsed >= count * interval * 1000) break;
            yield return end;
            var now = Stopwatch.GetTimestamp();
            if ((now - prev) * scale > longest)
            {
                longest = (now - prev) * scale;
                Checks[name + "SlowStep"] = step;
                Checks[name + "SlowAt"] = Math.Round(elapsed, 1);
                Checks[name + "SlowDraw"] = Math.Round(LibraryTicks * scale, 2);
            }
            frame.Add((now - prev) * scale);
            draw.Add(LibraryTicks * scale);
            cover.Add(CoverTicks * scale);
            LibraryTicks = CoverTicks = 0;
            prev = now;
        }

        Checks[name + "GC"] = GC.CollectionCount(0) - gc;
        Checks[name + "Frames"] = frame.Count;
        Checks[name + "Over16"] = frame.Count(t => t > 1000.0 / 60);
        Checks[name + "Over33"] = frame.Count(t => t > 1000.0 / 30);
        Checks[name + "Covers"] = editor.PerfCovers;
        Summarize("Frame", frame);
        Summarize("UI", draw);
        Summarize("Cover", cover);
        void Summarize(string metric, List<double> samples)
        {
            samples.Sort();
            foreach (var q in new[] { 50, 95, 99, 100 })
                Checks[name + metric + q] = Math.Round(samples[(samples.Count - 1) * q / 100], 3);
            Checks[name + metric + "Total"] = Math.Round(samples.Sum(), 3);
        }
    }
}

internal sealed partial class EditorLayer
{
    internal bool PrepareWheel()
    {
        if (_libTab != 1) SwitchTab(1);
        BuildEntries();
        _libSelected = 0;
        return _entries.Count > 1 && !_library.Scanning;
    }

    internal int PerfCount => _entries.Count;
    internal int PerfCovers => _entries.Count(e => e.Level?.Cover != null);
    internal bool PerfPreview => _preview.Playing.Length > 0;
    internal bool PerfPlaying => _preview.OutputActive;
    internal double PerfTime => _preview.SampleTime;
    internal void PerfScroll(int delta) => MoveSelection(delta);

    internal void PerfSearch(string text)
    {
        _libQuery = text;
        BuildEntries();
    }
}
