using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>IMGUI 和轨道后面的网格共用。把填充、描边和阴影缓存成一张纹理，
/// 每帧只改采样位置。横条和圆球从出现到消失始终使用同一套坐标。
/// 箭头（<see cref="ArrowShape"/>）同样烘成纹理：音符连颜色一起烘；接收器的底和轮廓烘成白色，画的时候再染色（按下、命中闪光的颜色一直在变，不能每种颜色烘一张）。</summary>
internal static class NoteSprites
{
    /// <summary>箭头烘哪一部分：音符（实心、白边、外圈暗影），接收器的底（白色实心），接收器的轮廓（白色描边）。</summary>
    public enum ArrowPart
    {
        None,
        Note,
        Fill,
        Ring,
    }

    private readonly record struct Shape(int Width, int Height, float Radius, float Rim, Color32 Color, bool Ball, ArrowPart Arrow = ArrowPart.None, int Degrees = 0, bool Mask = false);
    private static readonly Dictionary<Shape, Texture2D> Cache = new();
    private static readonly Queue<Shape> Created = new();

    /// <summary>
    /// 每种箭头（不计大小）这一帧和上一帧要的边长：连续两帧一样才烘这个精确大小，见 <see cref="DrawArrow"/>。
    /// 按 Time.frameCount 分帧：同一帧里同一种箭头会画好几个（几个音符、OnGUI 一帧调好几次），不能算作两帧。
    /// </summary>
    private static readonly Dictionary<Shape, (int Frame, int Size, int Previous)> LastArrowSize = new();

    private const int Pad = 2;

    /// <summary>箭头大小还在变（换键数、调缩放的过渡）时，按这么多像素一档烘纹理、缩放着画。</summary>
    private const int ArrowStep = 8;

    public static void Clear()
    {
        foreach (var texture in Cache.Values) { Object.Destroy(texture); }
        Cache.Clear();
        Created.Clear();
        LastArrowSize.Clear();
    }

    // 预画时实际可见的几拍不一定包含全部颜色。提前补齐太鼓条的单押、双押、三押。
    internal static void WarmStrip(float scale)
    {
        var rim = 4 * scale;
        var tap = Pixels(2 * (34 * scale) + rim);
        var chord = Pixels(2 * (40 * scale) + rim);
        Texture(new Shape(tap, tap, tap * .5f, rim, Painter.Orange, true));
        Texture(new Shape(chord, chord, chord * .5f, rim, Painter.Blue, true));
        Texture(new Shape(chord, chord, chord * .5f, rim, Painter.Purple, true));
    }

    public static void Bar(Rect rect, Color color, float scale) =>
        Draw(rect.center, new Shape(Pixels(rect.width), Pixels(rect.height), 4 * scale, 2 * scale, color, false));

    public static void Ball(Vector2 center, float radius, Color color, float rim, float stretch = 1)
    {
        var size = Pixels(2 * radius + rim);
        Draw(center, new Shape(size, size, size * .5f, rim, color, true), Color.white, stretch: stretch);
    }

    // 在绘制时调透明度，拖动设置滑杆时仍复用同一张节拍线纹理。
    public static void Beat(Rect rect, Color color, float opacity)
    {
        if (opacity <= 0) return;
        Draw(rect.center, new Shape(Pixels(rect.width), Pixels(rect.height), 0, 0, color, false), Color.white.WithAlpha(Mathf.Clamp01(opacity)));
    }

    /// <summary>箭头音符：size 是外接正方形的边长，rim 是白边粗细，degrees 见 <see cref="ArrowShape.Direction"/>。</summary>
    public static void Arrow(Vector2 center, float size, Color color, float rim, int degrees, float stretch = 1)
    {
        DrawArrow(center, size, new Shape(0, 0, 0, rim, color, false, ArrowPart.Note, degrees), Color.white, 1, stretch);
    }

    /// <summary>
    /// 接收器的底或轮廓（part 为 Fill 或 Ring），按 tint 染色；Ring 的粗细是 rim。
    /// grow 大于 1 时把同一张纹理放大画（命中时轮廓往外扩），不按每帧的大小重新烘。
    /// </summary>
    public static void Receptor(Vector2 center, float size, ArrowPart part, Color tint, float rim, int degrees, float grow = 1, float stretch = 1)
    {
        DrawArrow(center, size, new Shape(0, 0, 0, part == ArrowPart.Ring ? rim : 0, Color.white, false, part, degrees), tint, grow, stretch);
    }

    // 椭圆按目标矩形拉伸白色遮罩。按半像素量化描边，避免每帧闪光都生成一张新贴图。
    internal static Texture2D CircleMask(float rimFraction) =>
        Texture(new Shape(96, 96, 48, rimFraction > 0 ? Pixels(rimFraction * 96) * .5f : 0, Color.white, false, Mask: true));

    private static int Pixels(float value) => Mathf.Max(1, Mathf.RoundToInt(value));

    /// <summary>后置长按的圆角和描边共用小块白色遮罩，只拉伸中间和直边，不为每个长按长度建贴图。</summary>
    internal static Texture2D RoundedMask(float rimFraction) =>
        Texture(new Shape(34, 34, 16, rimFraction > 0 ? Pixels(rimFraction * 16) : 0, Color.white, false, Mask: true));

    /// <summary>
    /// 箭头烘一张要逐像素算到多边形的距离，比横条、圆球慢得多。换键数时轨道宽度每帧都在变（2026-12-08 用户：箭头样式切换 4K、6K、8K 时很卡），
    /// 按精确大小缓存会每帧为每个方向、颜色重烘几十张，缓存满了还整批清掉。所以：同一种箭头连续两帧大小相同才烘精确大小、按小数像素画；
    /// 大小还在变时用按 <see cref="ArrowStep"/> 像素一档烘的纹理缩放着画，过渡期间只烘几档。
    /// </summary>
    /// <param name="kind">大小记为 0 的箭头（部位、方向、颜色、白边粗细）。</param>
    private static void DrawArrow(Vector2 center, float size, Shape kind, Color tint, float grow, float stretch)
    {
        var px = Pixels(size);
        var exact = kind with { Width = px, Height = px };
        var frame = Time.frameCount;
        var seen = LastArrowSize.TryGetValue(kind, out var last);
        var previous = !seen ? -1 : last.Frame == frame ? last.Previous : last.Size;
        LastArrowSize[kind] = (frame, px, previous);
        var steady = previous == px;
        if (steady || (Cache.TryGetValue(exact, out var cached) && cached != null))
        {
            Draw(center, exact, tint, grow, stretch);
            return;
        }

        var step = Mathf.CeilToInt((float)px / ArrowStep) * ArrowStep;
        var texture = Texture(kind with { Width = step, Height = step });
        // 纹理四边各有 Pad 像素透明边，缩放时一起缩，箭头本身画成 size 大
        var k = size * grow / step;
        var w = texture.width * k;
        var h = texture.height * k * stretch;
        if (Painter.Scene is { } scene)
        {
            scene.Image(new Rect(center.x - w / 2, center.y - h / 2, w, h), texture, tint.WithAlpha(tint.a * Painter.Alpha));
            return;
        }

        var saved = GUI.color;
        GUI.color = new Color(saved.r * tint.r, saved.g * tint.g, saved.b * tint.b, saved.a * tint.a * Painter.Alpha);
        try
        {
            GUI.DrawTexture(new Rect(center.x - (w / 2), center.y - (h / 2), w, h), texture, ScaleMode.StretchToFill, true);
        }
        finally
        {
            GUI.color = saved;
        }
    }

    private static Texture2D Texture(Shape shape)
    {
        if (!Cache.TryGetValue(shape, out var texture) || texture == null)
        {
            // 缓存满时逐张替换。整批清空会让当前帧的所有音符重新逐像素生成。
            if (!Cache.ContainsKey(shape))
            {
                if (Created.Count >= 96)
                {
                    var oldest = Created.Dequeue();
                    Object.Destroy(Cache[oldest]);
                    Cache.Remove(oldest);
                }

                Created.Enqueue(shape);
            }
            Cache[shape] = texture = Bake(shape);
        }

        return texture;
    }

    private static void Draw(Vector2 center, Shape shape) => Draw(center, shape, Color.white);

    private static void Draw(Vector2 center, Shape shape, Color tint, float grow = 1, float stretch = 1)
    {
        var texture = Texture(shape);
        var w = texture.width;
        var h = Pixels(texture.height * stretch);
        if (Painter.Scene is { } scene)
        {
            // 网格顶点本身支持小数像素，不需要像 IMGUI 那样再偏移 UV。
            scene.Image(new Rect(center.x - w * grow / 2, center.y - h * grow / 2, w * grow, h * grow),
                texture, tint.WithAlpha(tint.a * Painter.Alpha));
            return;
        }

        var x = SpriteAxis.Place(center.x, w);
        var y = SpriteAxis.Place(center.y, h);
        // GUI 坐标向下，纹理坐标向上。两像素透明边防止双线性采样截掉轮廓。
        var uv = new Rect((float)-x.Shift / w, (float)y.Shift / h, 1, 1);
        var saved = GUI.color;
        GUI.color = new Color(saved.r * tint.r, saved.g * tint.g, saved.b * tint.b, saved.a * tint.a * Painter.Alpha);
        try
        {
            if (grow > 1)
            {
                GUI.DrawTexture(new Rect(center.x - (w * grow / 2), center.y - (h * grow / 2), w * grow, h * grow), texture, ScaleMode.StretchToFill, true);
            }
            else
            {
                GUI.DrawTextureWithTexCoords(new Rect(x.Start, y.Start, w, h), texture, uv, true);
            }
        }
        finally { GUI.color = saved; }
    }

    private static Texture2D Bake(Shape shape)
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Baking);
#endif
        var pad = shape.Mask ? 0 : Pad;
        int w = shape.Width + 2 * pad, h = shape.Height + 2 * pad;
        var pixels = shape.Arrow == ArrowPart.None ? BakeBox(shape, w, h) : BakeArrow(shape, w, h);
        var result = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "RhythmHint note",
            hideFlags = HideFlags.HideAndDontSave,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        result.SetPixels32(pixels);
        result.Apply(false, true);
        return result;
    }

    /// <summary>箭头：按 <see cref="ArrowShape.Distance"/> 的有符号距离（换成像素）抗锯齿。纹理行从下往上存，所以 y 要翻过来。</summary>
    private static Color32[] BakeArrow(Shape shape, int w, int h)
    {
        var pixels = new Color32[w * h];
        var half = shape.Width * .5f;
        Color fill = shape.Color;
        for (int y = 0; y < h; ++y)
        {
            for (int x = 0; x < w; ++x)
            {
                var sx = (x + .5f - (w * .5f)) / half;
                var sy = ((h * .5f) - (y + .5f)) / half;
                var d = (float)ArrowShape.Distance(sx, sy, shape.Degrees) * half; // 离边多少像素，里面为正
                Color c;
                switch (shape.Arrow)
                {
                    case ArrowPart.Note:
                        {
                            // 边往里 rim 像素是白边，往外 rim/2 是暗影
                            var white = Mathf.Clamp01(shape.Rim - d + .5f);
                            var body = Mathf.Clamp01(d + .5f);
                            c = Color.Lerp(fill, Color.white, white);
                            c = Color.Lerp(Color.black, c, body);
                            c.a = fill.a * Mathf.Clamp01(d + (shape.Rim * .5f) + .5f) * (.75f + (.25f * body));
                            break;
                        }

                    case ArrowPart.Ring:
                        c = Color.white;
                        c.a = Mathf.Clamp01(d + .5f) * Mathf.Clamp01(shape.Rim - d + .5f);
                        break;
                    default:
                        c = Color.white;
                        c.a = Mathf.Clamp01(d + .5f);
                        break;
                }

                pixels[(y * w) + x] = c;
            }
        }

        return pixels;
    }

    private static Color32[] BakeBox(Shape shape, int w, int h)
    {
        var pixels = new Color32[w * h];
        var radius = Mathf.Min(shape.Radius, Mathf.Min(shape.Width, shape.Height) * .5f);
        Color fill = shape.Color;
        // 横条、圆球和节拍线两轴对称。同一个采样写入四个象限，奇数尺寸的中心行列只算一次。
        for (int y = 0; y < (h + 1) / 2; ++y)
        {
            for (int x = 0; x < (w + 1) / 2; ++x)
            {
                var dx = Mathf.Abs(x + .5f - w * .5f) - shape.Width * .5f + radius;
                var dy = Mathf.Abs(y + .5f - h * .5f) - shape.Height * .5f + radius;
                var distance = radius - Mathf.Min(Mathf.Max(dx, dy), 0)
                    - Mathf.Sqrt(Mathf.Max(dx, 0) * Mathf.Max(dx, 0) + Mathf.Max(dy, 0) * Mathf.Max(dy, 0));
                if (shape.Mask)
                {
                    var opacity = Mathf.Clamp01(distance + .5f);
                    if (shape.Rim > 0) opacity *= Mathf.Clamp01(shape.Rim - distance + .5f);
                    pixels[y * w + x] = Color.white.WithAlpha(opacity);
                    continue;
                }

                var inside = distance - (shape.Ball ? shape.Rim * .5f : 0);
                var white = shape.Rim > 0 ? Mathf.Clamp01(shape.Rim - inside + .5f) : 0;
                var color = Color.Lerp(fill, Color.white, white * (shape.Ball ? 1 : .85f));
                var body = shape.Ball ? Mathf.Clamp01(inside + .5f) : 1;
                color = Color.Lerp(Color.black, color, body);
                color.a = fill.a * Mathf.Clamp01(distance + .5f) * (.75f + .25f * body);
                var right = w - 1 - x;
                var bottom = h - 1 - y;
                pixels[y * w + x] = pixels[y * w + right] =
                    pixels[bottom * w + x] = pixels[bottom * w + right] = color;
            }
        }

        return pixels;
    }
}
