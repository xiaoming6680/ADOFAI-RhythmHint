using System;

namespace RhythmHint.Core;

/// <summary>曲库试听片段，以音频文件内的秒数计。显式的零起点与未指定起点不同。</summary>
public readonly record struct PreviewTiming(double Start, double Length)
{
    public static PreviewTiming Resolve(double duration, double? start, double length)
    {
        if (!(duration > 0) || double.IsInfinity(duration)) return default;
        var at = start is >= 0 && start.Value < duration ? start.Value : duration / 3;
        var span = length > 0 && !double.IsInfinity(length) ? length : 15;
        return new PreviewTiming(at, Math.Min(span, duration - at));
    }

    public double TimeAt(double fraction) => Start + Math.Min(1, Math.Max(0, fraction)) * Length;
}

/// <summary>编辑器的循环标记用谱面秒数，换键数或改变试听速度不会改变范围。</summary>
public sealed class EditLoop
{
    public const double Minimum = 0.05;
    public double? A { get; private set; }
    public double? B { get; private set; }
    public bool Active => A.HasValue && B.HasValue && B.Value - A.Value >= Minimum - 1e-9;
    public bool TooShort => A.HasValue && B.HasValue && !Active;

    public void Set(bool first, double time)
    {
        if (double.IsNaN(time) || double.IsInfinity(time)) return;
        if (first) A = time;
        else B = time;
        if (A > B) (A, B) = (B, A);
    }

    public double Wrap(double time) => Active && time >= B!.Value
        ? A!.Value + ((time - B.Value) % (B.Value - A.Value)) : time;

    public void Clear() => A = B = null;
}
