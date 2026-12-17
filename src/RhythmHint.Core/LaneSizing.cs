using System;

namespace RhythmHint.Core;

/// <summary>下落区和预览共用的像素尺寸。宽度只改变横向布局，厚度不改变落点时刻、滚速和长按时长。</summary>
public readonly struct LaneSizing
{
    public const float BarHeight = 16;
    public const float BarPadding = 8;
    public const float BarInset = 6;
    public const float BaseLane = 68;

    public static float LaneBase(int keys) => keys switch { 6 => 56, 8 => 48, _ => BaseLane };

    /// <param name="baseWidth">原始面板宽度，包含换键数和整体缩放的过渡。BPM 框仍用这个宽度。</param>
    /// <param name="screenWidth">面板宽度不能超过屏幕。靠边让位时给关卡留出空间。</param>
    public LaneSizing(Settings settings, int keys, float scale, float baseWidth, float screenWidth)
    {
        var shrinkSide = settings.ShrinkGameView && !settings.LanesInCenter;
        var limit = Math.Min(screenWidth, Math.Max(baseWidth, (float)Math.Floor(screenWidth * (shrinkSide ? .70f : .95f))));
        Width = Math.Min(limit, (float)Math.Round(baseWidth * settings.LaneNoteWidth));
        LaneWidth = Width / keys;
        Unit = LaneWidth / BaseLane;
        BaseUnit = baseWidth / keys / BaseLane;
        VerticalUnit = BaseUnit * settings.LaneNoteThickness;
        HeightRatio = Unit > 0 ? VerticalUnit / Unit : 1;
        HeadHeight = BarHeight * scale * settings.LaneNoteThickness;
        BoxHeight = HeadHeight + BarPadding * scale;
        LabelUnit = Math.Min(Unit, BaseUnit);
    }

    public float Width { get; }
    public float LaneWidth { get; }
    public float BaseUnit { get; }
    public float Unit { get; }
    public float VerticalUnit { get; }
    public float HeightRatio { get; }
    public float HeadHeight { get; }
    public float BoxHeight { get; }
    public float LabelUnit { get; }
    public float Inset => BarInset * Unit;
    public float NoteWidth => LaneWidth - 2 * Inset;

    /// <summary>按原设定放判定线。只有按键框或键名将被裁掉时才向里让出必要距离。</summary>
    public float HitFromEdge(float height, float scale, float raise, bool symbols, float labelHeight)
    {
        var nominal = JudgeLinePosition.Hit(height, scale, BaseUnit, raise);
        var extent = symbols ? JudgeLinePosition.CircleRadius * VerticalUnit : BoxHeight / 2 + labelHeight;
        return Math.Max(nominal, extent + 2 * scale);
    }
}
