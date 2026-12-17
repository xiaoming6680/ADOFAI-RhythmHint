using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

internal static partial class LaneView
{
    /// <summary>只画允许被地砖遮住的内容。所有坐标仍是以面板左上角为原点的屏幕像素。</summary>
    internal static void DrawField(LaneMesh? mesh, OverlayFrame f, OverlayLayout l, Settings s, float shown)
    {
        var alpha = Painter.Alpha;
        var previous = Painter.Scene;
        try
        {
            Painter.Scene = mesh;
            Painter.Alpha = shown;
            Painter.Rect(new Rect(0, 0, l.PanelWidth, l.PanelHeight), Painter.PanelColor.WithAlpha(Mathf.Clamp01(s.PanelOpacity)));
            Painter.Alpha *= PanelMotion.ContentAlpha;
            DrawInside(f, l, s, field: true, hud: false);
        }
        finally
        {
            Painter.Scene = previous;
            Painter.Alpha = alpha;
        }
    }

    // OnGUI 只补黑边。在面板本来的坐标系中画，跨过画幅边缘的音符、长按两半才能对齐。
    private static void DrawMargins(OverlayFrame f, OverlayLayout l, Settings s, Rect covered)
    {
        if (covered.xMin > 0) Strip(new Rect(0, 0, covered.xMin, l.PanelHeight));
        if (covered.xMax < l.PanelWidth) Strip(new Rect(covered.xMax, 0, l.PanelWidth - covered.xMax, l.PanelHeight));
        if (covered.yMin > 0) Strip(new Rect(covered.x, 0, covered.width, covered.yMin));
        if (covered.yMax < l.PanelHeight) Strip(new Rect(covered.x, covered.yMax, covered.width, l.PanelHeight - covered.yMax));

        void Strip(Rect r)
        {
            GUI.BeginGroup(r);
            try
            {
                GUI.BeginGroup(new Rect(-r.x, -r.y, l.PanelWidth, l.PanelHeight));
                try { DrawField(null, f, l, s, Painter.Alpha); }
                finally { GUI.EndGroup(); }
            }
            finally { GUI.EndGroup(); }
        }
    }

    /// <summary>只叠加空心轮廓，实心音符和长按身体始终留在地砖后。回放中的多押逐键取实际时刻。</summary>
    private static void DrawOutlines(OverlayFrame f, OverlayLayout l, SkinLayer s, float hitY, float speed,
        double lookAhead, List<ActiveHold> holds, LaneOcclusion mask)
    {
        var alpha = Painter.Alpha;
        try
        {
            foreach (var h in holds)
                Draw(h.Lane, hitY, 0, (float)(h.Remaining * speed), Painter.NoteColor(h.Note));

            for (var i = f.VisibleEnd(lookAhead) - 1; i >= f.NextNote; i--)
            {
                if (PassedNote.Gone(ReplayLaneGhosts.TimeTo(f, i))) continue;
                var count = f.LanesOf(i, out var lanes, out var lengths);
                for (var j = 0; j < count; j++)
                {
                    var dt = ReplayLaneGhosts.TimeTo(f, i, lanes[j]);
                    var tail = lengths[j] > 0 ? (float)(ReplayLaneGhosts.HoldLength(f, i, lanes[j], lengths[j]) * speed) : 0;
                    Draw(lanes[j], hitY - (float)(dt * speed), dt, tail, Painter.NoteColor(f.Notes[i]));
                }
            }
        }
        finally { Painter.Alpha = alpha; }

        void Draw(int lane, float y, double dt, float tail, Color color)
        {
            var x = l.LaneCenter(lane);
            // 长按的身体和头分别判断。只有中间被挡住时，不能把判定处也点亮。
            if (tail != 0)
            {
                var symbol = s.BallNotes || s.ArrowNotes;
                var width = l.Sizing.NoteWidth * .5f;
                var body = symbol
                    ? BallSkin.HoldRect(x, y, y - tail, (s.ArrowNotes ? ArrowHoldRadius : BallRadius) * l.Unit,
                        (s.ArrowNotes ? ArrowRim : BallRim) * l.Scale, l.Sizing.HeightRatio)
                    : Painter.Span(x - width / 2, y, width, tail);
                var radius = symbol ? Mathf.Min(body.width, body.height) / 2 : 3 * l.Scale;
                var bodyAlpha = LaneLayers.Outline(dt, mask.Coverage(LaneFootprint.Bar(x, body.center.y, body.width, body.height, radius)));
                if (bodyAlpha > 0)
                {
                    Painter.Alpha = alpha * bodyAlpha;
                    Painter.Border(body, Color.black.WithAlpha(.85f), 3 * l.Scale, radius);
                    Painter.Border(body, Color.Lerp(color, Color.white, .32f), 1.5f * l.Scale, radius);
                }
            }

            var footprint = s.ArrowNotes
                ? LaneFootprint.Arrow(x, y, ArrowSize * l.Unit, ArrowSize * l.Sizing.VerticalUnit, ArrowShape.Direction(l.Keys, lane))
                : s.BallNotes
                    ? LaneFootprint.Ball(x, y, BallRadius * l.Unit, BallRadius * l.Sizing.VerticalUnit)
                    : LaneFootprint.Bar(x, y, l.Sizing.NoteWidth, l.Sizing.HeadHeight, 4 * l.Scale);
            var opacity = LaneLayers.Outline(dt, mask.Coverage(footprint));
            if (opacity <= 0) return;
            Painter.Alpha = alpha * opacity;
            Outline(l, s, lane, y, color);
        }
    }

    private static void Outline(OverlayLayout l, SkinLayer s, int lane, float y, Color color)
    {
        var center = new Vector2(l.LaneCenter(lane), y);
        var stroke = Mathf.Max(1.5f, 2 * l.Scale);
        var dark = Color.black.WithAlpha(.95f);
        var bright = Color.Lerp(color, Color.white, .32f);
        if (s.ArrowNotes)
        {
            var degrees = ArrowShape.Direction(l.Keys, lane);
            var size = ArrowSize * l.Unit;
            NoteSprites.Receptor(center, size, NoteSprites.ArrowPart.Ring, dark, stroke * 2, degrees, stretch: l.Sizing.HeightRatio);
            NoteSprites.Receptor(center, size, NoteSprites.ArrowPart.Ring, bright, stroke, degrees, stretch: l.Sizing.HeightRatio);
        }
        else if (s.BallNotes)
        {
            var radius = BallRadius * l.Unit;
            Painter.Ring(center, radius, dark, stroke * 2, l.Sizing.HeightRatio);
            Painter.Ring(center, radius, bright, stroke, l.Sizing.HeightRatio);
        }
        else
        {
            var bar = l.BarRect(lane, y);
            stroke = Mathf.Min(stroke, bar.height * 0.2f);
            Painter.Border(bar, dark, stroke * 2, 4 * l.Scale);
            Painter.Border(bar, bright, stroke, 4 * l.Scale);
        }
    }
}
