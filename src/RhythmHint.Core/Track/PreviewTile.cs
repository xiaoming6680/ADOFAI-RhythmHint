using System;

namespace RhythmHint.Core;

/// <summary>
/// 有些谱面用装饰物代替真实轨道。编辑器不重放装饰物，给被藏起来的砖留一层虚影，
/// 移动、出现和消失仍按谱面时间计算，不影响游戏中的砖块。
/// </summary>
public readonly record struct PreviewTile(float Sx, float Sy, float Alpha, Rgba Color)
{
    public static PreviewTile Resolve(TileMove move, TileReveal reveal, Rgba color, bool lightBackground)
    {
        const float ghost = 0.38f;
        var opacity = (float)move.Alpha;
        var strength = Math.Min(opacity, 1) * color.A;
        var flat = Math.Min(Math.Abs(move.Sx), Math.Abs(move.Sy)) < 0.05;
        if (flat || strength < ghost)
        {
            // 轨道色本身也可能全透明或很暗。随透明度平滑混入与背景反差大的颜色。
            var ink = lightBackground ? new Rgba(0.11f, 0.16f, 0.23f, 1) : new Rgba(0.78f, 0.86f, 1, 1);
            var mix = flat ? 0 : Math.Max(0, strength / ghost);
            color = Rgba.Lerp(ink, color, mix);
            opacity = ghost / color.A;
        }

        return new PreviewTile(
            (float)((flat ? 1 : move.Sx) * reveal.Scale),
            (float)((flat ? 1 : move.Sy) * reveal.Scale),
            (float)(opacity * reveal.Alpha), color);
    }
}
