using System;
using System.Collections.Generic;
using System.Globalization;

namespace RhythmHint.Core;

/// <summary>
/// 游戏内手序编辑器里和时间有关的显示：时钟（01:49.002）、第几小节第几拍、两个音符相隔几分音符（1/8）。
/// 节拍线来自 <see cref="BeatGrid"/>（和提示面板、网页版编辑器同一份）。
/// </summary>
public static class EditTimeline
{
    /// <summary>认得出的几分音符（以拍为单位）：整拍、半拍、三连、四分之一拍……三十二分音符。</summary>
    private static readonly (double Beats, string Label)[] Fractions =
    {
        (4, "1/1"), (3, "3/4"), (2, "1/2"), (1.5, "3/8"), (4.0 / 3, "1/3"), (1, "1/4"), (0.75, "3/16"), (2.0 / 3, "1/6"),
        (0.5, "1/8"), (1.0 / 3, "1/12"), (0.25, "1/16"), (1.0 / 6, "1/24"), (0.125, "1/32"),
    };

    /// <summary>分:秒.毫秒（01:49.002）；负数按 0。</summary>
    public static string Clock(double seconds) => FormatClock(seconds, fine: true, "00");

    /// <summary>回放播放时到十分之一秒，暂停时到毫秒。先舍入再拆分，避免在整分前显示 0:60.0。</summary>
    public static string ReplayClock(double seconds, bool fine) => FormatClock(seconds, fine, "0");

    private static string FormatClock(double seconds, bool fine, string minutes)
    {
        var scale = fine ? 1000 : 10;
        var ticks = (long)Math.Round(Math.Max(0, seconds) * scale);
        var whole = ticks / scale;
        return (whole / 60).ToString(minutes, CultureInfo.InvariantCulture) + ":" + (whole % 60).ToString("00", CultureInfo.InvariantCulture)
            + "." + (ticks % scale).ToString(fine ? "000" : "0", CultureInfo.InvariantCulture);
    }

    /// <summary>分:秒（03:41），曲库和播放条的总长。</summary>
    public static string Short(double seconds)
    {
        var s = (long)Math.Round(Math.Max(0, seconds));
        return (s / 60).ToString("0", CultureInfo.InvariantCulture) + ":" + (s % 60).ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>左边标尺与右边选中音符的详情共用，每条节拍线对应一个小节号。</summary>
    public static int[] MeasureNumbers(IReadOnlyList<BeatLine> beats)
    {
        var result = new int[beats.Count];
        var measure = 0;
        for (var i = 0; i < beats.Count; i++)
        {
            if (i == 0 || beats[i].IsMeasure) measure++;
            result[i] = measure;
        }
        return result;
    }

    /// <summary>
    /// time 落在第几小节第几拍（都从 1 数）。传入这份节拍线的小节号时二分找到小节起点，避免每帧数完整首。
    /// 没有节拍线、在第一条线之前为 (0, 0)。
    /// </summary>
    public static (int Measure, int Beat) Position(IReadOnlyList<BeatLine> beats, double time, int[]? measures = null)
    {
        var i = LastAtOrBefore(beats, time + 1e-6);
        if (i < 0)
        {
            return (0, 0);
        }

        if (measures != null && measures.Length == beats.Count)
        {
            int lo = 0, hi = i;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (measures[mid] < measures[i]) lo = mid + 1;
                else hi = mid;
            }
            return (measures[i], i - lo + 1);
        }

        var measure = 0;
        var beat = 0;
        for (var k = 0; k <= i; k++)
        {
            if (beats[k].IsMeasure || k == 0)
            {
                measure++;
                beat = 1;
            }
            else
            {
                beat++;
            }
        }

        return (measure, beat);
    }

    /// <summary>time 那里一拍多长（秒）：前后两条节拍线的间隔；没有节拍线时为 0。</summary>
    public static double BeatLength(IReadOnlyList<BeatLine> beats, double time)
    {
        if (beats.Count < 2)
        {
            return 0;
        }

        var i = Math.Max(0, Math.Min(beats.Count - 2, LastAtOrBefore(beats, time)));
        return beats[i + 1].Time - beats[i].Time;
    }

    /// <summary>
    /// 间隔相当于几分音符（一拍是四分音符）：差不到 4% 时给出 1/8 这样的写法，认不出、没有节拍线时为空。
    /// </summary>
    public static string Fraction(double gap, double beatLength)
    {
        if (gap <= 0 || beatLength <= 0)
        {
            return string.Empty;
        }

        var beats = gap / beatLength;
        foreach (var (value, label) in Fractions)
        {
            if (Math.Abs(beats - value) <= value * 0.04)
            {
                return label;
            }
        }

        return string.Empty;
    }

    /// <summary>最后一条不晚于 time 的节拍线；都比 time 晚时为 -1（二分查找）。</summary>
    public static int LastAtOrBefore(IReadOnlyList<BeatLine> beats, double time)
    {
        int lo = 0, hi = beats.Count - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (beats[mid].Time <= time)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return found;
    }
}
