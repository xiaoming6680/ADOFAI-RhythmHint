using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>当前帧投到下落面板上的物体。复用顶点和轮廓数组，不读回 GPU 或逐像素扫描画面。</summary>
public sealed class LaneOcclusion
{
    private readonly record struct Contour(int First, int End, float Left, float Top, float Right, float Bottom, float Alpha);
    private readonly List<(float X, float Y)> _vertices = new();
    private readonly List<Contour> _contours = new();
    private float _left, _top, _right, _bottom;

    public int Count => _contours.Count;

    public void Begin(float left, float top, float right, float bottom)
    {
        _vertices.Clear();
        _contours.Clear();
        _left = left;
        _top = top;
        _right = right;
        _bottom = bottom;
    }

    public void Add((float X, float Y)[] points, int count, float alpha)
    {
        if (count < 3 || !(alpha > 0)) return;
        var (left, top) = points[0];
        float right = left, bottom = top;
        for (var i = 1; i < count; i++)
        {
            var (x, y) = points[i];
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }

        left = Math.Max(_left, left);
        top = Math.Max(_top, top);
        right = Math.Min(_right, right);
        bottom = Math.Min(_bottom, bottom);
        if (!(right > left && bottom > top)) return;
        var first = _vertices.Count;
        for (var i = 0; i < count; i++) _vertices.Add(points[i]);
        _contours.Add(new Contour(first, _vertices.Count, left, top, right, bottom, Math.Min(1, alpha)));
    }

    /// <summary>有任意一部分被挡住就保护这枚音符。多块相邻地砖取最深的不透明度，避免接缝处叠亮。</summary>
    public float Coverage(LaneFootprint note)
    {
        var left = Math.Max(_left, note.X - note.HalfWidth);
        var top = Math.Max(_top, note.Y - note.HalfHeight);
        var right = Math.Min(_right, note.X + note.HalfWidth);
        var bottom = Math.Min(_bottom, note.Y + note.HalfHeight);
        if (!(right > left && bottom > top)) return 0;
        var alpha = 0f;
        foreach (var c in _contours)
        {
            if (c.Alpha <= alpha || right <= c.Left || left >= c.Right || bottom <= c.Top || top >= c.Bottom) continue;
            if (!Intersects(note, c, left, top, right, bottom)) continue;
            alpha = c.Alpha;
            if (alpha >= 1) break;
        }
        return alpha;
    }

    private bool Intersects(LaneFootprint note, Contour c, float left, float top, float right, float bottom)
    {
        // 若没有边穿过音符，它也可能整个落在大地砖里。用奇偶规则处理折返和凹角。
        var x = Math.Min(right, Math.Max(left, note.X));
        var y = Math.Min(bottom, Math.Max(top, note.Y));
        var inside = false;
        var a = _vertices[c.End - 1];
        for (var i = c.First; i < c.End; i++)
        {
            var b = _vertices[i];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            if ((a.Y > y) != (b.Y > y) && x < a.X + dx * ((y - a.Y) / dy)) inside = !inside;
            float start = 0, end = 1;
            if (Clip(a.X, dx, left, right, ref start, ref end) && Clip(a.Y, dy, top, bottom, ref start, ref end)
                && note.Touches(a.X + start * dx, a.Y + start * dy, a.X + end * dx, a.Y + end * dy)) return true;
            a = b;
        }
        return inside && note.Touches(x, y, x, y);
    }

    // 线段先裁进可见音符框，画幅黑边和长按超出面板的部分都不参与。
    private static bool Clip(float p, float d, float low, float high, ref float start, ref float end)
    {
        if (d == 0) return p >= low && p <= high;
        var a = (low - p) / d;
        var b = (high - p) / d;
        start = Math.Max(start, Math.Min(a, b));
        end = Math.Min(end, Math.Max(a, b));
        return end >= start;
    }
}

/// <summary>下落面板局部坐标，宽高各自可调。箭头复用绘制纹理用的有符号距离。</summary>
public readonly struct LaneFootprint
{
    internal readonly float X, Y, HalfWidth, HalfHeight;
    private readonly int _degrees;
    private readonly float _corner;

    private LaneFootprint(float x, float y, float halfWidth, float halfHeight, float corner, int degrees)
    {
        X = x;
        Y = y;
        HalfWidth = halfWidth;
        HalfHeight = halfHeight;
        _degrees = degrees;
        _corner = corner;
    }

    public static LaneFootprint Bar(float x, float y, float width, float height, float radius) =>
        new(x, y, width / 2, height / 2, Math.Min(radius, Math.Min(width, height) / 2), -1);

    public static LaneFootprint Ball(float x, float y, float radiusX, float radiusY) =>
        new(x, y, radiusX, radiusY, -1, -1);

    public static LaneFootprint Arrow(float x, float y, float width, float height, int degrees) =>
        new(x, y, width / 2, height / 2, 0, degrees);

    internal bool Touches(float x0, float y0, float x1, float y1)
    {
        x0 -= X;
        y0 -= Y;
        x1 -= X;
        y1 -= Y;
        if (_degrees >= 0)
        {
            // 已裁到箭头外接框。按到轮廓的距离推进，跳过箭头两侧的透明缺口。
            var x = x0 / HalfWidth;
            var y = y0 / HalfHeight;
            var dx = (x1 - x0) / HalfWidth;
            var dy = (y1 - y0) / HalfHeight;
            var length = Math.Sqrt(dx * dx + dy * dy);
            var tolerance = Math.Max(.005, .25 / Math.Max(HalfWidth, HalfHeight));
            for (double t = 0; t <= 1;)
            {
                var distance = -ArrowShape.Distance(x + dx * t, y + dy * t, _degrees);
                if (distance <= tolerance) return true;
                if (length == 0) break;
                t += distance / length;
            }
            return false;
        }

        if (_corner < 0)
            return HitsUnitCircle(x0 / HalfWidth, y0 / HalfHeight, x1 / HalfWidth, y1 / HalfHeight);

        // 圆角矩形的边段只要穿过中央十字就相交；剩下的只可能在同一个圆角。
        var w = HalfWidth - _corner;
        var h = HalfHeight - _corner;
        if (_corner == 0 || !(x0 < -w && x1 < -w || x0 > w && x1 > w)
            || !(y0 < -h && y1 < -h || y0 > h && y1 > h)) return true;
        return HitsUnitCircle((Math.Abs(x0) - w) / _corner, (Math.Abs(y0) - h) / _corner,
            (Math.Abs(x1) - w) / _corner, (Math.Abs(y1) - h) / _corner);
    }

    private static bool HitsUnitCircle(float x, float y, float x1, float y1)
    {
        var dx = x1 - x;
        var dy = y1 - y;
        var d = dx * dx + dy * dy;
        var t = d > 0 ? Math.Min(1, Math.Max(0, -(x * dx + y * dy) / d)) : 0;
        x += dx * t;
        y += dy * t;
        return x * x + y * y <= 1;
    }
}
