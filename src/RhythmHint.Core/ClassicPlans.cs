using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>关卡的速度数据：起点砖的时间、每次变速（时间、倍率）、起始 BPM 下一拍的秒数。只有按拍分手用得到。</summary>
public sealed record ChartTempo(double Start, IReadOnlyList<(double Time, double Speed)> Speeds, double Crotchet);

/// <summary>
/// 2.0.0 之前的四种排法（标准、交替优先、按拍分手、右手稳拍）的入口。2026-12-16 用户：群里很多人觉得之前的好用，全部做回来、各自独立。
/// 规则放在 Classic 目录（基于合并 PR #3 之前的 ce74f17，标准排法可切换多押分手方式），和时间分组互不引用，改一边不影响另一边。
/// </summary>
public static class ClassicPlans
{
    /// <param name="options"><see cref="FingeringOptions.Classic"/> 不为空；键数、惯用手、起始一拍以外层的为准。</param>
    public static List<PlannedNote> Plan(IReadOnlyList<TileHit> tiles, FingeringOptions options, Classic.FingeringRhythm? rhythm = null)
    {
        var classic = (options.Classic ?? throw new ArgumentException("没有选旧排法。", nameof(options))).Copy();
        classic.Keys = options.Keys;
        classic.LeftHanded = options.LeftHanded;
        classic.LevelBeat = options.LevelBeat;
        return Classic.NotePlanner.Plan(tiles, classic, rhythm);
    }

    /// <summary>按拍分手要的拍线和进砖方向；别的排法返回 null。拍线推算出错（关卡数据异常）时按关卡变速直接画。</summary>
    internal static Classic.FingeringRhythm? Rhythm(IReadOnlyList<TileHit> hits, FingeringOptions options, ChartTempo? tempo,
        IReadOnlyDictionary<int, TrackAxis> axes)
    {
        if (options.Classic?.Style != FingeringStyle.SteadyHands || tempo == null || hits.Count == 0) return null;
        var musical = BeatGrid.MusicalTempo(tempo.Speeds, tempo.Crotchet);
        var end = hits[hits.Count - 1].Time + 2;
        IReadOnlyList<BeatLine> beats;
        try
        {
            beats = BeatGrid.InferForSteadyHands(hits, tempo.Speeds, tempo.Crotchet, tempo.Start, end).Lines;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ArithmeticException or IndexOutOfRangeException)
        {
            // 同 Overlay.InferBeats：纯计算遇到异常数据会抛的这几种，改用关卡变速直接画的拍线
            beats = BeatGrid.Build(musical, tempo.Start, end);
        }

        return new Classic.FingeringRhythm(tempo.Start, musical, axes, beats);
    }
}
