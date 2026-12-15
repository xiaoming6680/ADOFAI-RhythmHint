using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace RhythmHint;

/// <summary>
/// 把 <see cref="TrackScene"/> 在某一时刻的样子画进一张贴图（手序编辑器的轨道预览）：游戏的砖块网格和材质、游戏的星球贴图，
/// 位置、旋转、缩放、透明度、颜色全按时间算（<see cref="TrackMotion"/>、<see cref="TrackPaint"/>），所以往回拖也对；不碰游戏的对象。
/// 用命令缓冲区（CommandBuffer）直接画进 RenderTexture、自己给正交投影，不经过摄像机（上一版借游戏的摄像机画，2026-12-14 用户截图是一整块灰底）。
/// 只画镜头范围内的砖；每帧不分配（列表、属性块、命令缓冲区都复用）。
/// </summary>
internal sealed class TrackRenderer : IDisposable
{
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int AlphaId = Shader.PropertyToID("_Alpha");
    private static readonly int FlashId = Shader.PropertyToID("_Flash");
    private static readonly int MainTexId = Shader.PropertyToID("_MainTex");

    /// <summary>
    /// 星球已经到过的砖画多淡（透明度乘这个数）：看得出预览里的星球什么时候碰到砖块（2026-12-14 用户）。
    /// 网页编辑器的轨道预览没有这一项；用户说「稍微」变淡，和落点圈一起看，取 0.7。
    /// </summary>
    public const float Played = 0.7f;

    // 落点圈、拖尾：照网页编辑器 track.js 的样子（落点圈 0.35 秒淡掉，半径 0.3 + 1.2 × 秒，透明度 0.7 起，线宽 2 像素；
    // 拖尾 8 个点、透明度到 0.3、半径到 0.2）。网页按帧记，这里按时间往回取，往回拖也对。
    private const float RingLife = 0.35f;
    private const int TrailCount = 8;
    private const float TrailStep = 1 / 60f; // 网页每帧记一个点，约 60 帧每秒
    private const int RingSegments = 48;

    private readonly Vector3[] _ringVerts = new Vector3[RingSegments * 2];
    private Mesh? _ring;

    private readonly CommandBuffer _cb = new() { name = "RhythmHint track preview" };
    private readonly MaterialPropertyBlock _props = new();
    private readonly List<int> _near = new();
    private RenderTexture? _rt;
    private Material? _plain;   // 自己的材质（星球读不到、砖块读不到时用）
    private Texture2D? _disc;   // 圆形贴图（星球、光晕的退路）
    private Mesh? _quad;

    public Texture? Texture => _rt;

    /// <summary>画砖时出过错（着色器、材质不能用）：之后不再画，预览退回自己画的样式。</summary>
    public bool Broken { get; private set; }

    /// <summary>
    /// 画一帧：镜头中心 <paramref name="center"/>（世界坐标），画面高 <paramref name="viewHeight"/> 个世界单位，贴图 w×h 像素。
    /// 返回红、蓝星球这一刻的位置（预览上面再画选中的砖等要用）。
    /// </summary>
    public void Render(TrackScene scene, double t, Vector2 center, float viewHeight, int w, int h, out Vector2 red, out Vector2 blue)
    {
        Planets(scene, t, out red, out blue);
        if (Broken || w < 8 || h < 8)
        {
            return;
        }

        try
        {
            EnsureTarget(w, h);
            var halfH = viewHeight / 2;
            var halfW = halfH * w / h;
            _cb.Clear();
            _cb.SetRenderTarget(_rt);
            _cb.ClearRenderTarget(true, true, scene.Background);
            BackgroundImage(scene, w, h);
            var view = Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.Translate(new Vector3(-center.x, -center.y, 10));
            _cb.SetViewProjectionMatrices(view, Matrix4x4.Ortho(-halfW, halfW, -halfH, halfH, 0.1f, 100f));

            // 镜头范围内的砖：先画后面的砖（砖号大的在下面，同游戏），出现、消失、移动都按时间算
            scene.Motion.Near(t, center.x - halfW, center.y - halfH, center.x + halfW, center.y + halfH, scene.Step * 1.5, _near);
            for (var k = _near.Count - 1; k >= 0; k--)
            {
                Floor(scene, _near[k], t);
            }

            var pixel = viewHeight / h; // 一个像素多少世界单位
            var k0 = Locate(scene.Time, t);
            Trail(scene, t, k0 % 2 == 0 ? scene.Blue.Color : scene.Red.Color);
            Ring(scene, t, k0, k0 % 2 == 0 ? red : blue, pixel);
            Planet(scene.Red, red);
            Planet(scene.Blue, blue);
            Graphics.ExecuteCommandBuffer(_cb);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NullReferenceException)
        {
            // 游戏的材质或着色器这里用不了：不再试，预览退回自己画的样式
            Broken = true;
            Main.Mod.Logger.Warning($"手序编辑器：轨道预览画不出游戏的砖块，改用简化画法：{ex.Message}");
        }
    }

    /// <summary>关卡的背景图：铺满画面（按比例放大到盖住，多的裁掉），乘上背景图颜色；不跟镜头动（游戏里多数关卡的背景也固定在屏幕上）。</summary>
    private void BackgroundImage(TrackScene scene, int w, int h)
    {
        if (scene.BackgroundImage is not { } image)
        {
            return;
        }

        EnsurePlain();
        var imageAspect = (float)image.width / Mathf.Max(1, image.height);
        var aspect = (float)w / Mathf.Max(1, h);
        var sx = imageAspect > aspect ? imageAspect / aspect : 1;
        var sy = imageAspect > aspect ? 1 : aspect / imageAspect;
        _cb.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.identity);
        _props.Clear();
        _props.SetTexture(MainTexId, image);
        _props.SetColor(ColorId, scene.BackgroundTint);
        _cb.DrawMesh(_quad!, Matrix4x4.Scale(new Vector3(2 * sx, 2 * sy, 1)), _plain!, 0, 0, _props);
    }

    /// <summary>
    /// 刚落到要按的砖：从落点扩出一个白圈，0.35 秒淡掉（同网页编辑器）。按「当前时间 − 这块砖的进入时间」算，往回拖也对。
    /// </summary>
    private void Ring(TrackScene scene, double t, int k, Vector2 at, float pixel)
    {
        var since = (float)(t - scene.Time[k]);
        if (!scene.Hit[k] || since < 0 || since >= RingLife)
        {
            return;
        }

        EnsurePlain();
        var radius = 0.3f + (since * 1.2f);
        var half = pixel; // 线宽 2 像素
        for (var j = 0; j < RingSegments; j++)
        {
            var a = j * Mathf.PI * 2 / RingSegments;
            var d = new Vector3(Mathf.Cos(a), Mathf.Sin(a));
            _ringVerts[j * 2] = d * (radius - half);
            _ringVerts[(j * 2) + 1] = d * (radius + half);
        }

        _ring!.vertices = _ringVerts;
        _props.Clear();
        _props.SetTexture(MainTexId, Texture2D.whiteTexture);
        _props.SetColor(ColorId, new Color(1, 1, 1, 0.7f * (1 - (since / RingLife))));
        _cb.DrawMesh(_ring, Matrix4x4.Translate(at), _plain!, 0, 0, _props);
    }

    /// <summary>绕行的那颗星球留一点拖尾：往回取前几帧（按 60 帧每秒）它在哪，越早越淡越小（同网页编辑器）。</summary>
    private void Trail(TrackScene scene, double t, Color color)
    {
        EnsurePlain();
        var k = Locate(scene.Time, t);
        for (var j = 1; j < TrailCount; j++)
        {
            var past = t - (j * TrailStep);
            if (Locate(scene.Time, past) != k)
            {
                break; // 换了中心星球：之前那段是另一颗在绕
            }

            Planets(scene, past, out var r, out var b);
            var at = k % 2 == 0 ? b : r;
            var f = (float)(TrailCount - j) / TrailCount;
            _props.Clear();
            _props.SetTexture(MainTexId, _disc!);
            _props.SetColor(ColorId, color with { a = f * 0.3f });
            var size = 0.4f * f; // 网页半径 0.2，这里是直径
            _cb.DrawMesh(_quad!, Matrix4x4.TRS(at, Quaternion.identity, new Vector3(size, size, 1)), _plain!, 0, 0, _props);
        }
    }

    private void Floor(TrackScene scene, int i, double t)
    {
        var mesh = scene.Meshes[i];
        var material = scene.Materials[i];
        var st = scene.Motion.State(i, t);
        var rv = scene.Motion.Reveal(i, t);
        var tile = scene.Appearance(i, t, st, rv);
        var alpha = tile.Alpha * (scene.Time[i] <= t ? Played : 1);
        if (alpha <= 0.003f)
        {
            return;
        }

        var p = scene.Base[i];
        var pos = new Vector3(p.x + (float)(st.Dx + rv.Dx), p.y + (float)(st.Dy + rv.Dy), 0);
        var scale = new Vector3(tile.Sx, tile.Sy, 1);
        var c = tile.Color;
        if (mesh == null || material == null)
        {
            // 部分砖的游戏资源读不到时，也要和整关退回简化画法时一样能看清路线。
            EnsurePlain();
            var side = scene.Step * 0.62f;
            _props.Clear();
            _props.SetTexture(MainTexId, Texture2D.whiteTexture);
            _props.SetColor(ColorId, new Color(c.R, c.G, c.B, Mathf.Clamp01(c.A * alpha)));
            _cb.DrawMesh(_quad!, Matrix4x4.TRS(pos, Quaternion.Euler(0, 0, (float)(st.Rot + rv.Rot)),
                new Vector3(side * scale.x, side * scale.y, 1)), _plain!, 0, 0, _props);
            return;
        }

        // 砖块本身的朝向（贴图砖靠它转到各自方向）+ 轨道事件的旋转，再叠上画砖那个物体相对砖块的变换（子物体的旋转、翻转）
        var matrix = Matrix4x4.TRS(pos, Quaternion.Euler(0, 0, scene.Spin[i] + (float)(st.Rot + rv.Rot)), scale) * scene.Local[i];
        _props.Clear();
        _props.SetColor(ColorId, new Color(c.R, c.G, c.B, c.A));
        _props.SetFloat(AlphaId, alpha);
        _props.SetFloat(FlashId, 0);
        if (scene.Textures[i] is { } tex)
        {
            // 贴图砖：材质是共用的，贴图、透明度放在属性块里
            _props.SetTexture(MainTexId, tex);
            _props.SetColor(ColorId, new Color(c.R, c.G, c.B, c.A * alpha));
        }

        _cb.DrawMesh(mesh, matrix, material, 0, -1, _props);
    }

    /// <summary>
    /// 两颗星球这一刻的位置：星球到第 k 块砖时落在它上面（砖号是偶数时红色在下、蓝色绕，奇数反过来），
    /// 另一颗绕着它转，转过的角度按时间在这块砖的转角（angleLength）里均匀分，到时刻正好转到下一块砖的方向；逆时针砖反方向转。
    /// 砖被移动时跟着砖走。最后一块砖之后停住。
    /// </summary>
    public static void Planets(TrackScene scene, double t, out Vector2 red, out Vector2 blue)
    {
        var times = scene.Time;
        var last = scene.Count - 1;
        var k = Locate(times, t);
        var pivot = At(scene, k, t);
        Vector2 other;
        if (k >= last)
        {
            var prev = At(scene, Math.Max(0, last - 1), t);
            other = prev;
        }
        else
        {
            var next = At(scene, k + 1, t);
            var span = times[k + 1] - times[k];
            var f = span > 1e-6 ? Mathf.Clamp01((float)((t - times[k]) / span)) : 1;
            var dir = next - pivot;
            var toNext = Mathf.Atan2(dir.y, dir.x);
            var sign = scene.Ccw[k] ? 1f : -1f;
            var angle = toNext - (sign * scene.AngleLength[k] * (1 - f));
            other = pivot + (new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * scene.Step);
        }

        if (k % 2 == 0)
        {
            red = pivot;
            blue = other;
        }
        else
        {
            blue = pivot;
            red = other;
        }
    }

    /// <summary>t 时刻星球落在哪块砖上（最后一个进入时间不晚于 t 的砖）。</summary>
    public static int Locate(double[] times, double t)
    {
        int lo = 0, hi = times.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (times[mid] <= t)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return lo;
    }

    private static Vector2 At(TrackScene scene, int i, double t)
    {
        var (x, y) = scene.Motion.TileAt(i, t);
        return new Vector2((float)x, (float)y);
    }

    private void Planet(TrackScene.Planet planet, Vector2 at)
    {
        EnsurePlain();
        var glow = planet.Glow != null ? TrackScene.SpriteMesh(planet.Glow) : _quad!;
        _props.Clear();
        _props.SetTexture(MainTexId, planet.Glow != null ? planet.Glow.texture : _disc!);
        _props.SetColor(ColorId, planet.GlowColor with { a = planet.GlowColor.a * 0.6f });
        var gs = planet.Glow != null ? planet.GlowSize / Mathf.Max(0.01f, planet.Glow.bounds.size.x) : planet.GlowSize;
        _cb.DrawMesh(glow, Matrix4x4.TRS(at, Quaternion.identity, new Vector3(gs, gs, 1)), _plain!, 0, 0, _props);

        _props.Clear();
        if (planet.Sprite != null && planet.Material != null)
        {
            var s = planet.Size / Mathf.Max(0.01f, planet.Sprite.bounds.size.x);
            _props.SetTexture(MainTexId, planet.Sprite.texture);
            _props.SetColor(ColorId, planet.Color);
            _cb.DrawMesh(TrackScene.SpriteMesh(planet.Sprite), Matrix4x4.TRS(at, Quaternion.identity, new Vector3(s, s, 1)), planet.Material, 0, -1, _props);
            return;
        }

        _props.SetTexture(MainTexId, _disc!);
        _props.SetColor(ColorId, planet.Color);
        _cb.DrawMesh(_quad!, Matrix4x4.TRS(at, Quaternion.identity, new Vector3(planet.Size, planet.Size, 1)), _plain!, 0, 0, _props);
    }

    private void EnsureTarget(int w, int h)
    {
        if (_rt != null && _rt.width == w && _rt.height == h)
        {
            return;
        }

        if (_rt != null)
        {
            _rt.Release();
            UnityEngine.Object.Destroy(_rt);
        }

        _rt = new RenderTexture(w, h, 16, RenderTextureFormat.ARGB32) { antiAliasing = 4, name = "RhythmHint track preview", hideFlags = HideFlags.DontSave };
        _rt.Create();
    }

    /// <summary>自己的材质（Sprites/Default）、圆形贴图、单位方块：星球读不到时、光晕用。</summary>
    private void EnsurePlain()
    {
        if (_plain != null)
        {
            return;
        }

        _plain = new Material(Shader.Find("Sprites/Default")) { hideFlags = HideFlags.DontSave };
        const int n = 64;
        _disc = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[n * n];
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var d = new Vector2(x + 0.5f - (n / 2f), y + 0.5f - (n / 2f)).magnitude / (n / 2f);
                var a = Mathf.Clamp01((1 - d) * n / 2f);
                px[(y * n) + x] = new Color32(255, 255, 255, (byte)(a * 255));
            }
        }

        _disc.SetPixels32(px);
        _disc.Apply();
        _quad = new Mesh
        {
            vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(0.5f, -0.5f), new Vector3(0.5f, 0.5f), new Vector3(-0.5f, 0.5f) },
            uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) },
            triangles = new[] { 0, 2, 1, 0, 3, 2 },
            hideFlags = HideFlags.DontSave,
        };
        var tris = new int[RingSegments * 6];
        for (var j = 0; j < RingSegments; j++)
        {
            int a = j * 2, b = a + 1, c = ((j + 1) % RingSegments) * 2, d = c + 1;
            tris[j * 6] = a;
            tris[(j * 6) + 1] = c;
            tris[(j * 6) + 2] = b;
            tris[(j * 6) + 3] = b;
            tris[(j * 6) + 4] = c;
            tris[(j * 6) + 5] = d;
        }

        _ring = new Mesh { vertices = _ringVerts, triangles = tris, hideFlags = HideFlags.DontSave };
        _ring.MarkDynamic();
    }

    public void Dispose()
    {
        _cb.Release();
        if (_rt != null)
        {
            _rt.Release();
            UnityEngine.Object.Destroy(_rt);
            _rt = null;
        }

        if (_plain != null)
        {
            UnityEngine.Object.Destroy(_plain);
            UnityEngine.Object.Destroy(_disc);
            UnityEngine.Object.Destroy(_quad);
            UnityEngine.Object.Destroy(_ring);
            _plain = null;
        }
    }
}
