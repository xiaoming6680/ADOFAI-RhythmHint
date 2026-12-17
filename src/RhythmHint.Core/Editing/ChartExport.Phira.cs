using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace RhythmHint.Core;

public sealed partial class ChartExport
{
    private readonly string? _background;
    private readonly string? _info;

    private readonly byte[]? _customCover;

    private (string Chart, string Info) PhiraChart(PhiraLayout layout, List<Point> map, List<Key> presses,
        string title, string artist, string creator, string level, string id, double duration)
    {
        var groups = presses.ToLookup(p => layout.Lines[p.Lane]);
        object Note(Key p) => new
        {
            type = p.End.HasValue ? 2 : 1,
            startTime = Beat(p.Start),
            endTime = Beat(p.End ?? p.Start),
            positionX = layout.X[p.Lane],
            above = 1,
            alpha = 255,
            isFake = 0,
            size = 1,
            speed = 1,
            visibleTime = 999999,
            yOffset = 0,
        };
        var chart = new
        {
            BPMList = map.Select(p => new { bpm = Math.Round(60000 / p.Length, 8), startTime = Beat(p.Tick) }),
            META = new
            {
                RPEVersion = 160,
                background = _background,
                charter = creator,
                composer = artist,
                duration,
                id,
                illustration = "",
                level,
                name = title,
                offset = Round(map[0].At),
                song = _audio,
            },
            chartTime = 0,
            judgeLineGroup = new[] { "Default" },
            multiLineString = "",
            multiScale = 1,
            judgeLineList = Enumerable.Range(0, PhiraLayout.LineCount).Select(i => PhiraLine(i, groups[i].Select(Note).ToArray(), layout)),
        };
        var stamp = DateTime.Now.ToString("yyyy_M_d_H_m_s_", CultureInfo.InvariantCulture);
        var info = string.Join("\r\n", new[]
        {
            "#", "Name: " + title, "Path: " + id, "Song: " + _audio, "Picture: " + _background, "Chart: " + _entry,
            "Level: " + level, "Composer: " + artist, "Charter: " + creator, "LastEditTime: " + stamp,
            "Length: " + duration.ToString("F3", CultureInfo.InvariantCulture), "EditTime: 0", "Group: Default", "",
        });
        return (JsonConvert.SerializeObject(chart), info);
    }

    private static object PhiraLine(int index, object[] notes, PhiraLayout layout)
    {
        var active = notes.Length > 0;
        var startTime = Beat(0);
        var endTime = Beat(Ticks);
        var speed = active ? layout.Speed[index] : 10;
        object Constant(double value) => new[]
        {
            new
            {
                startTime, endTime, start = value, end = value, linkgroup = 0, bezier = 0,
                bezierPoints = new int[4], easingType = 1, easingLeft = 0, easingRight = 1,
            },
        };
        object Controls(string key, int value) => new[] { 0, 9999999 }.Select(x =>
            new Dictionary<string, int> { ["x"] = x, ["easing"] = 1, [key] = value });
        var layer = new
        {
            alphaEvents = Constant(active ? 255 : 0),
            moveXEvents = Constant(0),
            moveYEvents = Constant(active ? layout.Y[index] : 0),
            rotateEvents = Constant(0),
            speedEvents = new[] { new { startTime, endTime, start = speed, end = speed, linkgroup = 0 } },
        };
        return new
        {
            Group = 0,
            Name = "Line " + index,
            Texture = "line.png",
            father = -1,
            anchor = new[] { .5, .5 },
            bpmfactor = 1,
            isCover = 1,
            isGif = false,
            zOrder = 0,
            numOfNotes = notes.Length,
            notes,
            alphaControl = Controls("alpha", 1),
            posControl = Controls("pos", 1),
            sizeControl = Controls("size", 1),
            skewControl = Controls("skew", 0),
            yControl = Controls("y", 1),
            eventLayers = new[] { layer },
            extended = new { inclineEvents = Constant(0) },
        };
    }
}
