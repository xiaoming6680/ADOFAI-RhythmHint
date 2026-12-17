using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 手序编辑器按任意位置画音符和接收器（2026-12-14 用户：「这个按键的样式用原 mode 的样式，不要单独去做」）。
/// 和下落面板同一套画法：横条、圆形、箭头三种跟着设置（<see cref="Settings.BallNotes"/>、<see cref="Settings.ArrowNotes"/>），
/// 尺寸按编辑器的轨道宽缩放（unit = 轨道宽 ÷ 面板 4K 的轨道宽 68）。不读 <see cref="OverlayFrame"/>，按下、命中由编辑器自己给。
/// 编辑器的淡入淡出走 WindowSkin.Alpha，调用前要同步给 <see cref="Painter.Alpha"/>（见 EditorLayer 的 PainterAlpha）。
/// </summary>
internal static partial class LaneView
{
    /// <summary>面板 4K 时的轨道宽（1080p 像素）：编辑器的尺寸按它缩放。</summary>
    private const float PanelLaneWidth = 68f;

    internal static float EditorUnit(float laneWidth) => laneWidth / PanelLaneWidth;

    /// <summary>音符占的范围（中线在 y）：选中框、拖动时的落点都按它画。</summary>
    internal static Rect EditorNoteBounds(SkinMix skins, float laneX, float laneWidth, float y)
    {
        var size = Vector2.zero;
        foreach (var skin in skins)
            size += EditorNoteBounds(skin, laneX, laneWidth, y).size * skin.Weight;
        return new Rect(new Vector2(laneX + laneWidth / 2, y) - size / 2, size);
    }

    private static Rect EditorNoteBounds(SkinLayer s, float laneX, float laneWidth, float y)
    {
        var unit = EditorUnit(laneWidth);
        var cx = laneX + (laneWidth / 2);
        if (s.ArrowNotes)
        {
            var size = ArrowSize * unit * 0.87f; // 箭头本身约占纹理的 0.87
            return new Rect(cx - (size / 2), y - (size / 2), size, size);
        }

        if (s.BallNotes)
        {
            var r = BallRadius * unit;
            return new Rect(cx - r, y - r, r * 2, r * 2);
        }

        var inset = 6 * unit;
        var h = 16 * unit;
        return new Rect(laneX + inset, y - (h / 2), laneWidth - (inset * 2), h);
    }

    /// <summary>音符选中框的圆角：圆形、箭头是圆，横条是小圆角。</summary>
    internal static float EditorNoteRadius(SkinMix skins, Rect bounds) => Mathf.Lerp(bounds.width / 2, 5, skins.Bars);

    /// <summary>一个音符（中线在 y）；tail 是长按尾巴往上画多少像素（0 为不是长按）。</summary>
    internal static void EditorNote(SkinMix skins, float laneX, float laneWidth, float y, int lane, int keys, Color color, float tail)
    {
        var alpha = Painter.Alpha;
        foreach (var skin in skins)
        {
            Painter.Alpha = alpha * skin.Weight;
            EditorNote(skin, laneX, laneWidth, y, lane, keys, color, tail);
        }
        Painter.Alpha = alpha;
    }

    private static void EditorNote(SkinLayer s, float laneX, float laneWidth, float y, int lane, int keys, Color color, float tail)
    {
        var unit = EditorUnit(laneWidth);
        var x = laneX + (laneWidth / 2);
        if (s.ArrowNotes)
        {
            var rim = ArrowRim * unit;
            if (tail != 0)
            {
                BallSkin.HoldBody(x, y, y - tail, ArrowHoldRadius * unit, color, rim);
            }

            NoteSprites.Arrow(new Vector2(x, y), ArrowSize * unit, color, rim, ArrowShape.Direction(keys, lane));
        }
        else if (s.BallNotes)
        {
            var r = BallRadius * unit;
            var rim = BallRim * unit;
            if (tail != 0)
            {
                BallSkin.HoldBody(x, y, y - tail, r, color, rim);
            }

            NoteSprites.Ball(new Vector2(x, y), r, color, rim);
        }
        else
        {
            var bar = EditorNoteBounds(s, laneX, laneWidth, y);
            if (tail != 0)
            {
                Painter.Rect(Painter.Span(bar.x + (bar.width * 0.25f), y, bar.width * 0.5f, tail), color.WithAlpha(0.6f), 3 * unit);
            }

            NoteSprites.Bar(bar, color, unit);
        }
    }

    /// <summary>判定线：一条细线串起各条轨道（和面板一样的颜色）。</summary>
    internal static void EditorJudgeLine(float x, float width, float hitY, float unit) =>
        Painter.Rect(new Rect(x, hitY - unit, width, 2 * unit), JudgeLine);

    /// <summary>
    /// 一条轨道的接收器（中心在 hitY），和面板同一套画法（<see cref="BarReceptor"/>、<see cref="BallSkin.Judge"/>、<see cref="ArrowReceptor"/>）：
    /// pressed 是按下（底色变亮、描边变白），held 是按住中的长按的颜色（横条样式整个染上，没有为 null），
    /// flash 是 0–1 的命中闪光（颜色 flashColor），label 是键名。横条样式的键名写在接收器下面，圆形、箭头写在里面。
    /// 接收器亮起只表示按下或命中；选中音符用的轨道另画 <see cref="EditorLaneMarker"/>，不染接收器
    /// （2026-12-14 用户：选中音符后这条轨道的接收器一直亮着，像卡键）。
    /// </summary>
    internal static void EditorReceptor(SkinMix skins, float laneX, float laneWidth, float hitY, int lane, int keys, bool pressed, Color? held, float flash, Color flashColor, string label, LaneFlow flow)
    {
        var alpha = Painter.Alpha;
        foreach (var skin in skins)
        {
            Painter.Alpha = alpha * skin.Weight;
            EditorReceptor(skin, laneX, laneWidth, hitY, lane, keys, pressed, held, flash, flashColor);
        }
        Painter.Alpha = alpha;
        var unit = EditorUnit(laneWidth);
        SkinLabel(skins, laneX + laneWidth / 2, hitY, laneWidth, unit, unit, flow.Up, label, 1);
    }

    private static void EditorReceptor(SkinLayer s, float laneX, float laneWidth, float hitY, int lane, int keys, bool pressed, Color? held, float flash, Color flashColor)
    {
        var unit = EditorUnit(laneWidth);
        var c = new Vector2(laneX + (laneWidth / 2), hitY);
        if (s.ArrowNotes)
        {
            var size = ReceptorSize * unit;
            ArrowReceptor(c, size, ReceptorRim * unit, ArrowShape.Direction(keys, lane), pressed, flash, flashColor, 1);
        }
        else if (s.BallNotes)
        {
            var r = JudgeRadius * unit;
            BallSkin.Judge(c, r, BallRim * unit, pressed, flash, flashColor);
        }
        else
        {
            var inset = OverlayLayout.BarReceptorInset * unit;
            var h = OverlayLayout.BarReceptorHeight * unit;
            var box = new Rect(laneX + inset, hitY - (h / 2), laneWidth - (inset * 2), h);
            BarReceptor(box, pressed, held, flash, flashColor, 1, unit);
        }
    }

    /// <summary>
    /// 接收器底下的光（先于接收器画），同面板：横条样式是从接收器往上的光柱（命中时一闪、按住长按时一直亮着并脉动），
    /// 圆形样式是判定圈周围的柔光（命中一闪、按住长按时一呼一吸），箭头样式只有按住长按时的柔光（命中闪在接收器上）。
    /// held 是按住中的长按的颜色（没有为 null），time 是谱面时间（脉动按它算，往回拖也一样）。
    /// </summary>
    internal static void EditorLaneGlow(SkinMix skins, float laneX, float laneWidth, float hitY, Color? held, float flash, Color flashColor, float time, LaneFlow flow)
    {
        var alpha = Painter.Alpha;
        foreach (var skin in skins)
        {
            Painter.Alpha = alpha * skin.Weight;
            EditorLaneGlow(skin, laneX, laneWidth, hitY, held, flash, flashColor, time, flow);
        }
        Painter.Alpha = alpha;
    }

    private static void EditorLaneGlow(SkinLayer s, float laneX, float laneWidth, float hitY, Color? held, float flash, Color flashColor, float time, LaneFlow flow)
    {
        var unit = EditorUnit(laneWidth);
        var c = new Vector2(laneX + (laneWidth / 2), hitY);
        if (s.ArrowNotes)
        {
            if (held is { } h)
            {
                HoldGlow(c, ReceptorSize * unit, h, HoldBreathAt(time));
            }
        }
        else if (s.BallNotes)
        {
            var r = JudgeRadius * unit;
            if (held is { } h)
            {
                HoldGlow(c, r * 2, h, HoldBreathAt(time));
            }

            if (flash > 0)
            {
                CircleFlashGlow(c, r, flashColor, flash);
            }
        }
        else
        {
            if (flash > 0)
            {
                Beam(FlashBeamColor(flashColor, flash));
            }

            if (held is { } h)
            {
                Beam(HoldBeamColor(h, HoldPulse(time)));
            }

            void Beam(Color color)
            {
                if (flow.Down > 0)
                {
                    LaneBeam(false, laneX, laneWidth, hitY, unit, color.WithAlpha(color.a * flow.Down));
                }

                if (flow.Up > 0)
                {
                    LaneBeam(true, laneX, laneWidth, hitY, unit, color.WithAlpha(color.a * flow.Up));
                }
            }
        }
    }

    /// <summary>
    /// 按住中的长按（同面板）：身体下端钉在接收器上、上端随时间往下缩（tail 是还剩的长度，像素），头停在接收器上亮一档；
    /// 横条样式的头随时间脉动（time 是谱面时间）。
    /// </summary>
    internal static void EditorActiveHold(SkinMix skins, float laneX, float laneWidth, float hitY, int lane, int keys, Color color, float tail, float time)
    {
        var alpha = Painter.Alpha;
        foreach (var skin in skins)
        {
            Painter.Alpha = alpha * skin.Weight;
            EditorActiveHold(skin, laneX, laneWidth, hitY, lane, keys, color, tail, time);
        }
        Painter.Alpha = alpha;
    }

    private static void EditorActiveHold(SkinLayer s, float laneX, float laneWidth, float hitY, int lane, int keys, Color color, float tail, float time)
    {
        var unit = EditorUnit(laneWidth);
        var x = laneX + (laneWidth / 2);
        if (s.ArrowNotes)
        {
            ArrowActiveHold(x, hitY, tail, ArrowSize * unit, ArrowHoldRadius * unit, ArrowRim * unit, color, ArrowShape.Direction(keys, lane));
        }
        else if (s.BallNotes)
        {
            BallActiveHold(x, hitY, tail, BallRadius * unit, BallRim * unit, color);
        }
        else
        {
            var inset = LaneSizing.BarInset * unit;
            var height = LaneSizing.BarHeight * unit;
            var head = new Rect(laneX + inset, hitY - (height / 2), laneWidth - (inset * 2), height);
            BarActiveHold(head, tail, color, HoldPulse(time), unit);
        }
    }

    /// <summary>
    /// 选中音符按的轨道：接收器（连同键名）下方一道短的圆角色条，颜色同音符。面板上没有这个记号，
    /// 不会被看成按下或命中（接收器本身不变）。
    /// </summary>
    internal static void EditorLaneMarker(SkinMix s, float laneX, float laneWidth, float hitY, Color color, LaneFlow flow)
    {
        var unit = EditorUnit(laneWidth);
        var w = laneWidth * 0.36f;
        var h = Mathf.Max(2, 3 * unit);
        var y = hitY + ((flow.Down - flow.Up) * (EditorReceptorBelow(s, laneWidth) + (4 * unit))) - (flow.Up * h);
        Painter.Rect(new Rect(laneX + ((laneWidth - w) / 2), y, w, h), color, h / 2);
    }

    /// <summary>接收器连同键名在判定线下面占多高（编辑器给它留地方）。</summary>
    internal static float EditorReceptorBelow(SkinMix skins, float laneWidth)
    {
        var below = 0f;
        foreach (var skin in skins)
            below += EditorReceptorBelow(skin, laneWidth) * skin.Weight;
        return below;
    }

    private static float EditorReceptorBelow(SkinLayer s, float laneWidth)
    {
        var unit = EditorUnit(laneWidth);
        return s.ArrowNotes ? ReceptorSize * unit / 2
            : s.BallNotes ? JudgeRadius * unit
            : (OverlayLayout.BarReceptorHeight * unit / 2) + (OverlayLayout.BarLabelGap * unit) + (OverlayLayout.BarLabelSize * unit * 1.4f);
    }
}
