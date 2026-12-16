using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RhythmHint;

/// <summary>
/// 在摄像机渲染过程中画进这台摄像机自己的画面：Camera.onPostRender 时场景已经画完、画面后处理（OnRenderImage，关卡的滤镜）还没开始，
/// 这时直接画的东西会和场景一起交给滤镜处理（回放的砖上标记用，见 ReplayHud.Picture.cs）。
/// 坐标和 IMGUI、<see cref="TileProjector"/> 一样：原点左上角、单位像素、y 是 Screen.height 减去摄像机的屏幕坐标，
/// 画到贴图（camRT）、带滤镜时先画到中间贴图，都按这台摄像机的视口对上（见 <see cref="Begin"/>）。
/// 形状（圆角矩形、圆、描边）自己算圆角多边形，边缘 1 像素渐变抗锯齿；字用 TextGenerator（旧版排字，ReplayHud.GlyphSpan 也用它）
/// 排同一套系统字体，按字体贴图画。材质复制 UI 默认材质（Canvas.GetDefaultCanvasMaterial，游戏的 uGUI 一直在用），
/// 画的时候把 unity_GUIZTestMode 临时设成 Always，不和场景的深度比。只在 <see cref="Begin"/> 和 <see cref="End"/> 之间调用。
/// <para>
/// 顶点先攒在列表里，<see cref="Flush"/> 时拼成网格一次画掉：先画这一组的全部形状，再画全部字。原来用 GL.Begin、GL.Vertex3 一个顶点一个顶点地交，
/// 回放平时也走这里以后每帧多花 2.6 毫秒（2026-12-16 自动验收量到）。一组里的形状互相照先后盖，字总在这一组的形状上面，
/// 所以互相盖着的两层（圈和标签）要在中间 Flush。
/// </para>
/// </summary>
internal static class PicturePainter
{
    private static readonly int ZTestMode = Shader.PropertyToID("unity_GUIZTestMode");
    private static readonly List<UIVertex> Scratch = new();
    private static readonly Dictionary<GlyphKey, UIVertex[]> Glyphs = new();
    private static readonly Dictionary<GlyphKey, float> Widths = new();
    private static TextGenerator? _generator;
    private static Material? _shape;
    private static Material? _glyph;
    private static float _zTest;
    private static bool _linear;
    private static bool _active;
    private static bool _watching;
    private static Vector2 _pivot;
    private static float _scale = 1;

    /// <summary>攒着的一批三角形（同一种材质、同一张贴图）。网格轮着用：同一帧里刚画过的网格马上改写，显卡可能还没画完。</summary>
    private sealed class Batch
    {
        private Vector3[] _points = new Vector3[1024];
        private Color32[] _colors = new Color32[1024];
        private Vector2[] _uvs = new Vector2[1024];
        private int[] _triangles = new int[4096];
        private readonly Mesh?[] _meshes = new Mesh?[8];
        private int _count;
        private int _corners;
        private int _next;

        public Texture? Texture;

        /// <summary>要放 points 个顶点、corners 个三角形顶点：地方不够就加倍。返回第一个顶点的编号。</summary>
        public int Reserve(int points, int corners)
        {
            if (_count + points > _points.Length)
            {
                var size = Mathf.Max(_points.Length * 2, _count + points);
                Array.Resize(ref _points, size);
                Array.Resize(ref _colors, size);
                Array.Resize(ref _uvs, size);
            }

            if (_corners + corners > _triangles.Length)
            {
                Array.Resize(ref _triangles, Mathf.Max(_triangles.Length * 2, _corners + corners));
            }

            return _count;
        }

        /// <summary>放一个顶点（先 <see cref="Reserve"/>），按现在的缩放挪好。</summary>
        public void Add(float x, float y, Color32 c, float u, float v)
        {
            if (_scale != 1)
            {
                x = _pivot.x + ((x - _pivot.x) * _scale);
                y = _pivot.y + ((y - _pivot.y) * _scale);
            }

            _points[_count] = new Vector3(x, y, 0);
            _colors[_count] = c;
            _uvs[_count++] = new Vector2(u, v);
        }

        public void Triangle(int a, int b, int c)
        {
            _triangles[_corners++] = a;
            _triangles[_corners++] = b;
            _triangles[_corners++] = c;
        }

        public void Draw(Material material)
        {
            if (_corners > 0)
            {
                _next = (_next + 1) % _meshes.Length;
                var mesh = _meshes[_next];
                if (mesh == null)
                {
                    mesh = _meshes[_next] = new Mesh { name = "RhythmHint Marks", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
                    mesh.MarkDynamic();
                }

                mesh.Clear();
                mesh.SetVertices(_points, 0, _count);
                mesh.SetColors(_colors, 0, _count);
                mesh.SetUVs(0, _uvs, 0, _count);
                mesh.SetTriangles(_triangles, 0, _corners, 0, false);
                material.mainTexture = Texture;
                material.SetPass(0);
                Graphics.DrawMeshNow(mesh, Matrix4x4.identity);
            }

            Clear();
        }

        public void Clear()
        {
            _count = 0;
            _corners = 0;
        }
    }

    private static readonly Batch Shapes = new();
    private static readonly List<Batch> Letters = new(); // 每张字体贴图一批

    /// <summary>
    /// 开始在这台摄像机的画面上画：坐标换成 IMGUI 那样的像素坐标。x 从视口左边 pixelRect.xMin 到右边 xMax；
    /// y 是 Screen.height − 摄像机的屏幕 y（和 TileProjector 一样），视口下边对 Screen.height − yMin、上边对 Screen.height − yMax。
    /// 摄像机画到贴图、或者带滤镜先画到和视口一样大的中间贴图时，GL 的像素矩阵都是对着当前视口的，所以同一套坐标都对。
    /// 取不到 UI 默认材质时返回 false（不画）。
    /// </summary>
    public static bool Begin(Camera camera)
    {
        if (_active || !Ready())
        {
            return false;
        }

        var r = camera.pixelRect;
        GL.PushMatrix();
        GL.LoadPixelMatrix(r.xMin, r.xMax, Screen.height - r.yMin, Screen.height - r.yMax);
        _zTest = Shader.GetGlobalFloat(ZTestMode);
        Shader.SetGlobalFloat(ZTestMode, (float)CompareFunction.Always);
        _linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
        _scale = 1;
        Shapes.Clear();
        foreach (var batch in Letters) batch.Clear();
        _active = true;
        return true;
    }

    /// <summary>画完：还原矩阵和深度测试的全局设置。没有 Begin 过时什么也不做。</summary>
    public static void End()
    {
        if (!_active)
        {
            return;
        }

        Flush();
        GL.PopMatrix();
        Shader.SetGlobalFloat(ZTestMode, _zTest);
        _active = false;
    }

    /// <summary>把攒着的画掉：先形状后字。之后画的盖在这些上面。</summary>
    public static void Flush()
    {
        if (!_active)
        {
            return;
        }

        Shapes.Texture = Texture2D.whiteTexture;
        Shapes.Draw(_shape!);
        foreach (var batch in Letters)
        {
            batch.Draw(_glyph!);
        }
    }

    /// <summary>之后画的东西绕 pivot 缩放（同 GUIUtility.ScaleAroundPivot），用 <see cref="PopScale"/> 还原。不能套着用。</summary>
    public static void PushScale(Vector2 pivot, float scale) => (_pivot, _scale) = (pivot, scale);

    public static void PopScale() => _scale = 1;

    /// <summary>圆角矩形（radius 不小于短边一半时是圆或胶囊），同 WindowSkin.Fill。</summary>
    public static void Fill(Rect r, Color c, float radius)
    {
        if (!_active || c.a <= 0.002f || r.width < 0.5f || r.height < 0.5f)
        {
            return;
        }

        // 边往里收半个像素的多边形实心填满，边外再放 1 像素从实到透明的渐变（覆盖的总面积和原来的形状一样）
        Rings[0] = -0.5f;
        Rings[1] = 0.5f;
        Shape(r, radius, Out(c), 2, 0, true);
    }

    /// <summary>r 外面一圈由实到透明的软边，宽 width，里面填满：标签底下的暗影，一层就够。</summary>
    public static void Soft(Rect r, Color c, float width, float radius)
    {
        if (!_active || c.a <= 0.002f)
        {
            return;
        }

        Rings[0] = 0;
        Rings[1] = width;
        Shape(r, radius, Out(c), 2, 0, true);
    }

    /// <summary>描边：外沿是 r，往里 width 像素（同 WindowSkin.Stroke，IMGUI 的边框也画在矩形里面）。圆角不小于线宽。</summary>
    public static void Stroke(Rect r, Color c, float width, float radius)
    {
        if (!_active || c.a <= 0.002f || width <= 0 || r.width < 0.5f || r.height < 0.5f)
        {
            return;
        }

        if (width * 2 >= Mathf.Min(r.width, r.height))
        {
            Fill(r, c, radius);
            return;
        }

        if (width < 1)
        {
            c.a *= width; // 不到 1 像素的细线画成 1 像素、按粗细变淡
            width = 1;
        }

        // 从里到外四圈：内沿 1 像素渐变、中间实心、外沿 1 像素渐变（1 像素的线中间那条带宽度为 0）
        Rings[0] = -width - 0.5f;
        Rings[1] = -width + 0.5f;
        Rings[2] = -0.5f;
        Rings[3] = 0.5f;
        Shape(r, Mathf.Max(radius, width + 0.5f), Out(c), 4, 1, false);
    }

    private static readonly float[] Rings = new float[4];

    /// <summary>
    /// 沿圆角矩形的边放 count 圈顶点，离外沿 <see cref="Rings"/> 那么远（向外为正，从里到外），相邻两圈连成带。最外一圈透明，
    /// 最里 clear 圈也透明，其余是实色；fill 时最里一圈以内填满。
    /// 圆角夹在 [1 像素, 短边一半] 之间（不到 1 像素的直角也当 1 像素的圆角，抗锯齿才有方向）；每个角的段数按半径取，弦离弧不到 0.15 像素。
    /// </summary>
    private static void Shape(Rect r, float radius, Color32 solid, int count, int clear, bool fill)
    {
        var most = Mathf.Min(r.width, r.height) / 2;
        var rad = Mathf.Clamp(radius, Mathf.Min(1f, most), most);
        var segments = rad < 1 ? 2 : Mathf.Clamp(Mathf.CeilToInt(Mathf.PI / 4 / Mathf.Acos(1 - (0.15f / rad))), 2, 24);
        var normals = NormalsOf(segments);
        var n = normals.Length;
        var faint = solid;
        faint.a = 0;
        var first = Shapes.Reserve((n * count) + 1, ((n * 2 * (count - 1)) + n) * 3);
        for (var i = 0; i < n; i++)
        {
            var normal = normals[i];
            var corner = i / (segments + 1); // 左上、右上、右下、左下
            var x = corner is 0 or 3 ? r.xMin + rad : r.xMax - rad;
            var y = corner < 2 ? r.yMin + rad : r.yMax - rad;
            for (var k = 0; k < count; k++)
            {
                var d = rad + Rings[k];
                Shapes.Add(x + (normal.x * d), y + (normal.y * d), k < clear || k == count - 1 ? faint : solid, 0.5f, 0.5f);
            }
        }

        var center = first + (n * count);
        Shapes.Add(r.center.x, r.center.y, solid, 0.5f, 0.5f);
        for (var i = 0; i < n; i++)
        {
            var a = first + (i * count);
            var b = first + ((i + 1) % n * count);
            if (fill)
            {
                Shapes.Triangle(center, a, b);
            }

            for (var k = 0; k + 1 < count; k++)
            {
                Shapes.Triangle(a + k, b + k, b + k + 1);
                Shapes.Triangle(a + k, b + k + 1, a + k + 1);
            }
        }
    }

    private static readonly Vector2[]?[] NormalCache = new Vector2[]?[25];

    /// <summary>四个角各 segments 段圆弧上每个点朝外的方向（左上、右上、右下、左下，y 向下），算一次留着。</summary>
    private static Vector2[] NormalsOf(int segments)
    {
        if (NormalCache[segments] is { } cached)
        {
            return cached;
        }

        var normals = new Vector2[(segments + 1) * 4];
        for (var corner = 0; corner < 4; corner++)
        {
            for (var k = 0; k <= segments; k++)
            {
                var angle = (180 + (90 * corner) + (90f * k / segments)) * Mathf.Deg2Rad;
                normals[(corner * (segments + 1)) + k] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }
        }

        return NormalCache[segments] = normals;
    }

    /// <summary>
    /// 在 r 里按 anchor 对齐写一段字（同 ReplayHud.Text：不换行、超出不裁）。整体挪到整像素上，字边缘清楚（同 uGUI 的 Text）。
    /// 字体贴图没准备好、排不出字时不画。
    /// </summary>
    public static void Text(Rect r, string text, Font font, int size, FontStyle style, TextAnchor anchor, Color c)
    {
        if (!_active || text.Length == 0 || c.a <= 0.002f)
        {
            return;
        }

        var glyphs = Layout(text, font, size, style, anchor, r.size);
        var texture = font.material != null ? font.material.mainTexture : null;
        if (glyphs.Length < 4 || texture == null)
        {
            return;
        }

        // TextGenerator 的坐标以 r 的中心为原点、向上为正
        var first = glyphs[0].position;
        var origin = r.center;
        if (anchor is TextAnchor.MiddleLeft or TextAnchor.MiddleCenter or TextAnchor.MiddleRight)
        {
            // 上下居中按字本身的高度算：排字按整行的高度居中，而界面字体的行高上面留得多，标签里的数字偏下约 6 像素（2026-12-16 截图核对）
            float low = float.MaxValue, high = float.MinValue;
            foreach (var v in glyphs)
            {
                low = Mathf.Min(low, v.position.y);
                high = Mathf.Max(high, v.position.y);
            }

            origin.y += (low + high) / 2;
        }

        origin.x += Mathf.Round(origin.x + first.x) - (origin.x + first.x);
        origin.y += Mathf.Round(origin.y - first.y) - (origin.y - first.y);
        var batch = LettersOf(texture);
        Color32 ink = Out(c);
        var quads = glyphs.Length / 4;
        var at = batch.Reserve(quads * 4, quads * 6);
        for (var i = 0; i < quads * 4; i++)
        {
            var v = glyphs[i];
            batch.Add(origin.x + v.position.x, origin.y - v.position.y, ink, v.uv0.x, v.uv0.y);
        }

        for (var i = 0; i < quads; i++, at += 4)
        {
            batch.Triangle(at, at + 1, at + 2);
            batch.Triangle(at, at + 2, at + 3);
        }
    }

    private static Batch LettersOf(Texture texture)
    {
        foreach (var batch in Letters)
        {
            if (batch.Texture == texture)
            {
                return batch;
            }
        }

        Letters.RemoveAll(b => b.Texture == null); // 字体贴图重建后旧的已经销毁
        var added = new Batch { Texture = texture };
        Letters.Add(added);
        return added;
    }

    /// <summary>一段字排出来多宽（像素，按 TextGenerator 量，和 <see cref="Text"/> 画出来的一致）。按字、字体、字号、粗细缓存。</summary>
    public static float Width(string text, Font font, int size, FontStyle style)
    {
        var key = new GlyphKey(text, font, size, style, TextAnchor.MiddleLeft, 0, 0);
        if (Widths.TryGetValue(key, out var width))
        {
            return width;
        }

        if (Widths.Count > 1024)
        {
            Widths.Clear();
        }

        _generator ??= new TextGenerator();
        return Widths[key] = _generator.GetPreferredWidth(text, Settings(font, size, style, TextAnchor.MiddleLeft, Vector2.zero));
    }

    /// <summary>
    /// 复制 UI 默认材质两份：形状用白贴图；字用字体贴图，字体贴图只有透明通道，加 (1,1,1,0) 当白色字（同 uGUI 画 Text 的做法）。
    /// 字体贴图重建时（Font.textureRebuilt）字形在贴图上的位置会变，缓存的排字结果全部作废。
    /// </summary>
    private static bool Ready()
    {
        if (_shape != null && _glyph != null)
        {
            return true;
        }

        var ui = Canvas.GetDefaultCanvasMaterial();
        if (ui == null)
        {
            return false;
        }

        _shape = new Material(ui) { name = "RhythmHint Picture Shape", hideFlags = HideFlags.HideAndDontSave, mainTexture = Texture2D.whiteTexture };
        _glyph = new Material(ui) { name = "RhythmHint Picture Glyph", hideFlags = HideFlags.HideAndDontSave };
        _glyph.SetVector("_TextureSampleAdd", new Vector4(1, 1, 1, 0));
        if (!_watching)
        {
            Font.textureRebuilt += _ => Glyphs.Clear();
            _watching = true;
        }

        return true;
    }

    /// <summary>线性色彩空间时顶点色要先换成线性值（IMGUI、uGUI 自己会换，直接画网格不会）。</summary>
    private static Color Out(Color c) => _linear ? new Color(Mathf.GammaToLinearSpace(c.r), Mathf.GammaToLinearSpace(c.g), Mathf.GammaToLinearSpace(c.b), c.a) : c;

    /// <summary>排字结果（位置以 extents 的中心为原点、向上为正），按字、字体、字号、粗细、对齐、框的大小缓存。</summary>
    private static UIVertex[] Layout(string text, Font font, int size, FontStyle style, TextAnchor anchor, Vector2 extents)
    {
        var key = new GlyphKey(text, font, size, style, anchor, Mathf.RoundToInt(extents.x), Mathf.RoundToInt(extents.y));
        if (Glyphs.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (Glyphs.Count > 512)
        {
            Glyphs.Clear();
        }

        _generator ??= new TextGenerator();
        if (!_generator.PopulateWithErrors(text, Settings(font, size, style, anchor, new Vector2(key.Width, key.Height)), null))
        {
            return Array.Empty<UIVertex>(); // 排不出来时不缓存，下次再试
        }

        _generator.GetVertices(Scratch);
        return Glyphs[key] = Scratch.ToArray();
    }

    private static TextGenerationSettings Settings(Font font, int size, FontStyle style, TextAnchor anchor, Vector2 extents) => new()
    {
        font = font,
        fontSize = size,
        fontStyle = style,
        textAnchor = anchor,
        generationExtents = extents,
        pivot = new Vector2(0.5f, 0.5f),
        richText = false,
        scaleFactor = 1,
        color = Color.white,
        lineSpacing = 1,
        horizontalOverflow = HorizontalWrapMode.Overflow,
        verticalOverflow = VerticalWrapMode.Overflow,
        generateOutOfBounds = true,
    };

    private readonly record struct GlyphKey(string Text, Font Font, int Size, FontStyle Style, TextAnchor Anchor, int Width, int Height);
}
