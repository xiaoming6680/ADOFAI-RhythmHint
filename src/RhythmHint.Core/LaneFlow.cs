using System;

namespace RhythmHint.Core;

/// <summary>
/// 音符方向切换。判定线连续换边，前后两组音符沿各自的方向以原有间隔进出画面。
/// 不能插值带正负号的速度，否则切到一半所有音符都会挤到判定线上。
/// </summary>
public readonly struct LaneFlow
{
    public LaneFlow(float position)
    {
        Position = Math.Max(0, Math.Min(1, position));
        var t = Math.Max(0, Math.Min(1, (Position - 0.2f) / 0.6f));
        Up = t * t * (3 - (2 * t));
    }

    public float Position { get; }
    public float Up { get; }
    public float Down => 1 - Up;
    public bool Upward => Position >= 0.5f;
    public float Line(float top, float bottom) => ((1 - Position) * bottom) + (Position * top);
    public static LaneFlow At(bool upward) => new(upward ? 1 : 0);
}
