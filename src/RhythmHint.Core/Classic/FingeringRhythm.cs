using System;
using System.Collections.Generic;

namespace RhythmHint.Core.Classic;

/// <summary>按拍分手参考的节奏：关卡速度、进砖方向、节拍线。别的旧排法只看砖块间隔。</summary>
public sealed record FingeringRhythm(double Origin, IReadOnlyList<(double Time, double SecondsPerBeat)> Tempo,
    IReadOnlyDictionary<int, TrackAxis>? IncomingAxes = null, IReadOnlyList<BeatLine>? Beats = null);
