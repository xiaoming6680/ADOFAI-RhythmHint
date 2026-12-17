using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>
/// 一种旧排法自己的参数（2026-12-16 用户：各种排法各自独立，有些设置不互通）。标准、交替优先、按拍分手、右手稳拍各存一份，
/// 调其中一种不影响别的，也不影响时间分组。惯用手、键位、用几键是玩家自己的习惯，所有排法共用，不在这里。
/// 存进 Settings.xml：只加字段，不改名、不改类型。字段单位同设置窗口（毫秒、度）。
/// </summary>
public sealed record FingeringProfile
{
    /// <summary>换手间隔：比它慢主手食指连点，一半到它之间左右食指轮流，一半以内同手轮指。按拍分手不用。</summary>
    public int ResetWindowMs = 130;

    /// <summary>多押前后让手：隔得不超过它的单押放另一只手。按拍分手不用。</summary>
    public int ChordFocusMs = 450;

    /// <summary>仅标准排法使用。保留试用版的存档含义，只有选择跟随交替时才写入 XML。</summary>
    [System.ComponentModel.DefaultValue(false)]
    public bool ChordsFollowAlternation;

    /// <summary>设置页与搜索共用的正向开关。旧文件没有交替标志，默认优先用指定的手。</summary>
    [System.Xml.Serialization.XmlIgnore]
    public bool PreferChordHandInRuns
    {
        get => !ChordsFollowAlternation;
        set => ChordsFollowAlternation = !value;
    }

    /// <summary>同键最短间隔。按拍分手不用。</summary>
    public int JackWindowMs = 150;

    /// <summary>合成多押的转角（度）。</summary>
    public int ChordAngleDeg = 30;

    /// <summary>极快时同手轮指。</summary>
    public bool UseRoll = true;

    /// <summary>轮指时外侧手指先按。</summary>
    public bool OuterRoll = true;

    /// <summary>多押优先用惯用手之外的那只手。</summary>
    public bool ChordsOnOtherHand;

    // 只有交替优先用
    public int ReviewShortMinGapMs = 60;
    public float ReviewShortMaxGapMs = 82.5f;
    public int ReviewShortMinNotes = 4;
    public int ReviewShortMaxNotes = 5;
    public float ReviewTimingToleranceMs = 1;

    /// <summary>设置窗口滑块的范围，<see cref="Normalize"/> 按它夹。</summary>
    public const int MinReset = 100, MaxReset = 300, MaxFocus = 800, MinJack = 50, MaxJack = 300, MaxAngle = 60,
        MinShortGap = 35, MaxShortGap = 150, MinShortNotes = 2, MaxMinShortNotes = 8, MaxShortNotes = 16, MaxTolerance = 10;

    /// <summary>滑块把最小值拖过最大值时，最大值跟着走。</summary>
    public void KeepShortRangesOrdered()
    {
        ReviewShortMaxGapMs = Math.Max(ReviewShortMaxGapMs, ReviewShortMinGapMs);
        ReviewShortMaxNotes = Math.Max(ReviewShortMaxNotes, ReviewShortMinNotes);
    }

    /// <summary>读完设置后把超出范围的值夹回来（手改过文件、以后改了范围再降级），不然交替优先会抛异常。改了的字段记进 changed。</summary>
    public void Normalize(string name, List<string> changed)
    {
        var before = this with { };
        ResetWindowMs = Clamp(ResetWindowMs, MinReset, MaxReset);
        ChordFocusMs = Clamp(ChordFocusMs, 0, MaxFocus);
        JackWindowMs = Clamp(JackWindowMs, MinJack, MaxJack);
        ChordAngleDeg = Clamp(ChordAngleDeg, 0, MaxAngle);
        ReviewShortMinGapMs = Clamp(ReviewShortMinGapMs, MinShortGap, MaxShortGap);
        ReviewShortMaxGapMs = Clamp(ReviewShortMaxGapMs, MinShortGap, MaxShortGap, 82.5f);
        ReviewShortMinNotes = Clamp(ReviewShortMinNotes, MinShortNotes, MaxMinShortNotes);
        ReviewShortMaxNotes = Clamp(ReviewShortMaxNotes, MinShortNotes, MaxShortNotes);
        ReviewTimingToleranceMs = Clamp(ReviewTimingToleranceMs, 0, MaxTolerance, 1);
        if (ReviewShortMinGapMs > ReviewShortMaxGapMs)
        {
            (ReviewShortMinGapMs, ReviewShortMaxGapMs) = ((int)Math.Floor(ReviewShortMaxGapMs), ReviewShortMinGapMs);
        }

        if (ReviewShortMinNotes > ReviewShortMaxNotes)
        {
            (ReviewShortMinNotes, ReviewShortMaxNotes) = (ReviewShortMaxNotes, ReviewShortMinNotes);
        }

        if (!Equals(before))
        {
            changed.Add(name);
        }
    }

    /// <summary>换成秒，交给旧排法（<see cref="ClassicPlans"/>）。键数、惯用手、起始一拍由外层给。</summary>
    public Classic.FingeringOptions ToOptions(FingeringStyle style) => new()
    {
        Style = style,
        ResetWindow = ResetWindowMs / 1000.0,
        ChordFocusWindow = ChordFocusMs / 1000.0,
        ChordsFollowAlternation = style == FingeringStyle.TimeReset && ChordsFollowAlternation,
        JackWindow = JackWindowMs / 1000.0,
        ChordAngle = ChordAngleDeg,
        UseRoll = UseRoll,
        OuterRoll = OuterRoll,
        ChordsOnOtherHand = ChordsOnOtherHand,
        ReviewShortMinGap = ReviewShortMinGapMs / 1000.0,
        ReviewShortMaxGap = Math.Max(ReviewShortMinGapMs, ReviewShortMaxGapMs) / 1000.0,
        ReviewShortMinNotes = ReviewShortMinNotes,
        ReviewShortMaxNotes = Math.Max(ReviewShortMinNotes, ReviewShortMaxNotes),
        ReviewTimingTolerance = ReviewTimingToleranceMs / 1000.0,
    };

    private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

    private static float Clamp(float value, float min, float max, float fallback) =>
        float.IsNaN(value) || float.IsInfinity(value) ? fallback : Math.Max(min, Math.Min(max, value));
}
