using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>只供编辑器显示。按推算拍线内插，在没有拍线的谱上按变速点分段累计。</summary>
public static class EditMeter
{
    public static double Beats(IReadOnlyList<BeatLine> grid, IReadOnlyList<(double Time, double Bpm)> tempo,
        double start, double end, double temporaryBpm = 0)
    {
        if (end <= start) return 0;
        if (grid.Count >= 2)
        {
            double Position(double time)
            {
                var i = Math.Max(0, Math.Min(grid.Count - 2, EditTimeline.LastAtOrBefore(grid, time)));
                var length = grid[i + 1].Time - grid[i].Time;
                return length > 0 ? i + (time - grid[i].Time) / length : double.NaN;
            }

            var span = Position(end) - Position(start);
            if (span > 0) return span;
        }

        if (temporaryBpm > 0) return (end - start) * temporaryBpm / 60;
        double result = 0, bpm = 0;
        foreach (var p in tempo)
        {
            if (!(p.Bpm > 0) || double.IsInfinity(p.Bpm)) continue;
            if (bpm == 0) bpm = p.Bpm;
            if (p.Time >= end) break;
            if (p.Time > start)
            {
                result += (p.Time - start) * bpm / 60;
                start = p.Time;
            }

            bpm = p.Bpm;
        }

        return result + (end - start) * bpm / 60;
    }

    public static (bool Even, double Min, double Max, double Mean) Spacing(IReadOnlyList<EditNote> notes)
    {
        if (notes.Count < 2) return default;
        double min = double.MaxValue, max = 0;
        for (var i = 1; i < notes.Count; i++)
        {
            var ms = (notes[i].Start - notes[i - 1].Start) * 1000;
            min = Math.Min(min, ms);
            max = Math.Max(max, ms);
        }

        return (max - min <= 0.01000001, min, max, (notes[notes.Count - 1].Start - notes[0].Start) * 1000 / (notes.Count - 1));
    }

    public static int Subdivisions(IReadOnlyList<EditNote> notes, int first, double start, double length, double pixels, int grid)
    {
        if (grid == 1) return 0;
        if (grid is 4 or 8 or 12 or 16 or 24 or 32 or 48 or 64) return grid / 4;
        for (var i = first; i < notes.Count && notes[i].Start < start + length; i++)
        {
            var position = (notes[i].Start - start) / length;
            if (Math.Abs(position - 1.0 / 3) < 0.022 || Math.Abs(position - 2.0 / 3) < 0.022)
                return pixels >= 240 ? 6 : pixels >= 78 ? 3 : 1;
        }

        return pixels >= 320 ? 8 : pixels >= 128 ? 4 : pixels >= 60 ? 2 : 1;
    }
}
