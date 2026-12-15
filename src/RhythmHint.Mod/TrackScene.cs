using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 轨道预览要用的这一关的底数据（2026-12-14 用户：轨道预览自己写一套、照游戏画、能往回拖，用上游戏里所有能用的资源）。
/// 建编辑会话时从游戏场景里读一次，之后只按时间算（<see cref="TrackMotion"/> 移动、出现消失，<see cref="TrackPaint"/> 颜色），不改游戏、不读游戏的当前状态：
/// <list type="bullet">
/// <item>每块砖的初始位置、进入时间、转过的角度、旋转方向（scrFloor.startPos、entryTime、angleLength、isCCW）。</item>
/// <item>砖块的样子直接用游戏的：网格是游戏按进出角度生成的那份（FloorMesh 的缓存），材质是这块砖自己的材质实例
///   （轨道样式、图标、纹理偏移都在上面），画的时候只用属性块盖掉颜色、透明度、闪光。老关卡的贴图砖用它的贴图。</item>
/// <item>颜色的初始设置读每块砖的 ffxChangeTrack（建关卡时定下，运行中不改）。</item>
/// <item>星球用游戏的星球贴图和颜色（scrController 的红、蓝星球）。</item>
/// </list>
/// 游戏对象被销毁（换了关卡）时 <see cref="Alive"/> 为假，预览退回自己画的样式。
/// </summary>
internal sealed class TrackScene
{
    private TrackScene(int count)
    {
        Count = count;
        Base = new Vector2[count];
        Time = new double[count];
        AngleLength = new float[count];
        Ccw = new bool[count];
        Meshes = new Mesh?[count];
        Spin = new float[count];
        Hit = new bool[count];
        Local = new Matrix4x4[count];
        for (var i = 0; i < count; i++)
        {
            Local[i] = Matrix4x4.identity;
        }

        Materials = new Material?[count];
        Textures = new Texture?[count];
    }

    public int Count { get; }

    /// <summary>每块砖的初始位置（世界坐标，含 PositionTrack 的挪动）。</summary>
    public Vector2[] Base { get; }

    /// <summary>星球到这块砖的时刻（秒，和音符同一个时钟）。</summary>
    public double[] Time { get; }

    /// <summary>星球在这块砖上转过的角度（弧度）。</summary>
    public float[] AngleLength { get; }

    /// <summary>这块砖上逆时针转（旋转方向反过来了）。</summary>
    public bool[] Ccw { get; }

    /// <summary>游戏为这块砖生成的网格；没有（读不到）为 null。</summary>
    public Mesh?[] Meshes { get; }

    /// <summary>
    /// 砖块本身的朝向（度，scrFloor.startRot.z：建关卡时定下，不含 PositionTrack 的旋转，那部分在 <see cref="TrackMotion"/> 的旋转里）。
    /// 2026-12-14 用户：老关卡（贴图砖）所有砖都朝一个方向。网格砖的转角做进了网格，朝向一般是 0；贴图砖是同一张贴图靠 transform 转到各自方向。
    /// </summary>
    public float[] Spin { get; }

    /// <summary>
    /// 画砖的那个物体相对砖块本身的变换（贴图砖的贴图挂在子物体上时，它自己的旋转、翻转、缩放；挂在砖块本身时为单位矩阵）。
    /// 照游戏实际用的 transform 读，所以网格砖不会被转两次。
    /// </summary>
    public Matrix4x4[] Local { get; }

    /// <summary>这块砖要按（音符落在这块砖上）：星球落到这样的砖时预览圈一下（同网页编辑器）。</summary>
    public bool[] Hit { get; }

    /// <summary>记下哪些砖要按（建编辑会话时，按这一关的音符）。</summary>
    public void MarkHits(IEnumerable<TileHit> hits)
    {
        foreach (var h in hits)
        {
            if (h.TileIndex >= 0 && h.TileIndex < Count)
            {
                Hit[h.TileIndex] = true;
            }
        }
    }

    /// <summary>这块砖自己的材质（游戏的对象，不归这里管）。</summary>
    public Material?[] Materials { get; }

    /// <summary>贴图砖（老关卡）的贴图；网格砖为 null。</summary>
    public Texture?[] Textures { get; }

    public TrackMotion Motion { get; private set; } = null!;

    public TrackPaint Paint { get; private set; } = null!;

    /// <summary>相邻两块砖一般隔多远（世界单位，前 200 块的中位数）：星球绕转的半径、预览的默认缩放按它。</summary>
    public float Step { get; private set; } = 1.5f;

    /// <summary>
    /// 底色：关卡设置的背景色（settings.backgroundColor），读不到时用主摄像机的背景色（2026-12-14 主会话截图：原来是一块平的灰底，砖块颜色看着不对）。
    /// </summary>
    public Color Background { get; private set; } = new(0.1f, 0.1f, 0.12f, 1);

    public PreviewTile Appearance(int i, double t, TileMove move, TileReveal reveal) =>
        PreviewTile.Resolve(move, reveal, Paint.ColorAt(i, t), Background.grayscale > 0.55f);

    /// <summary>关卡的背景图（settings.bgImage，读不到为 null）和它的颜色（bgImageColor）：预览铺满画面画在底色上。</summary>
    public Texture2D? BackgroundImage { get; private set; }

    public Color BackgroundTint { get; private set; } = Color.white;

    private static (string Path, Texture2D? Texture) _bgCache = (string.Empty, null);

    public Planet Red { get; private set; }

    public Planet Blue { get; private set; }

    /// <summary>游戏对象还在（没换关卡）：材质、网格都能用。</summary>
    public bool Alive => _probe != null;

    private Material? _probe;

    /// <summary>星球的样子：贴图、材质、颜色、世界尺寸；读不到时 Sprite 为 null（画成圆）。</summary>
    internal readonly record struct Planet(Sprite? Sprite, Material? Material, Color Color, float Size, Sprite? Glow, Color GlowColor, float GlowSize);

    /// <summary>从游戏场景读；读不到（游戏接口变了、没有砖）为 null，预览退回自己画的样式。</summary>
    public static TrackScene? Read(LevelState level, string levelPath)
    {
        var floors = level.Floors;
        if (floors == null || floors.Count < 2)
        {
            return null;
        }

        try
        {
            var scene = Build(floors, EditorLauncher.ReadEffects(level), GameReader.Crotchet(level));
            ReadBackground(scene, levelPath);
            return scene;
        }
        catch (Exception ex) when (ex is NullReferenceException or MissingMemberException or TypeLoadException or InvalidCastException)
        {
            // 游戏接口变了：只是轨道预览退回自己画的样式，编辑照常
            Main.Mod.Logger.Warning($"手序编辑器：读不到轨道的样子，轨道预览改用简化画法：{ex.Message}");
            return null;
        }
    }

    private static TrackScene Build(List<scrFloor> floors, JObject? fx, double crotchet)
    {
        var scene = new TrackScene(floors.Count);
        var path = new TrackTile[floors.Count];
        var paints = new FloorPaint[floors.Count];
        var meshes = 0;
        for (var i = 0; i < floors.Count; i++)
        {
            var f = floors[i];
            if (f == null)
            {
                var prev = i > 0 ? path[i - 1] : new TrackTile(i, 0, 0, 0);
                path[i] = prev with { Tile = i };
                scene.Base[i] = new Vector2((float)prev.X, (float)prev.Y);
                scene.Time[i] = prev.Time;
                paints[i] = i > 0 ? paints[i - 1] : new FloorPaint(TrackColorKind.Single, Rgba.White, Rgba.White, 2, TrackPulseKind.None, 10, 0, 0);
                continue;
            }

            scene.Base[i] = new Vector2(f.startPos.x, f.startPos.y);
            scene.Time[i] = f.entryTime;
            scene.AngleLength[i] = (float)f.angleLength;
            scene.Ccw[i] = f.isCCW;
            path[i] = new TrackTile(i, f.startPos.x, f.startPos.y, f.entryTime);
            paints[i] = PaintOf(f);
            meshes += Look(scene, f, i) ? 1 : 0;
        }

        scene.Motion = new TrackMotion(path, fx, _ => crotchet);
        var times = scene.Time;
        scene.Paint = new TrackPaint(paints, times, fx, scene.Motion.SpbAt, TrackMotion.Ease);
        scene.Step = MedianStep(scene.Base);
        var camera = Camera.main;
        if (camera != null)
        {
            scene.Background = camera.backgroundColor with { a = 1 };
        }

        ReadPlanets(scene);
        var hidden = 0;
        for (var i = 0; i < scene.Count; i++)
        {
            hidden += scene.Motion.State(i, times[0]).Alpha < 0.5 ? 1 : 0;
        }

        LogShape(floors, scene);
        Main.Mod.Logger.Log($"手序编辑器：轨道预览读入 {floors.Count} 块砖（游戏网格 {meshes} 块），{(fx?["actions"] as JArray)?.Count ?? 0} 个轨道事件，开头被轨道事件藏起来的砖 {hidden} 块");
        return scene;
    }

    /// <summary>
    /// 记下前几块砖的变换和网格范围（2026-12-14 用户截图 Triple Sec：砖块挤在预览上沿、和星球对不上，游戏外复现不了）：
    /// 砖块本身和画砖物体的位置、朝向、缩放，网格的中心和大小，预览按哪个矩阵画。只在读入时写一次。
    /// </summary>
    private static void LogShape(List<scrFloor> floors, TrackScene scene)
    {
        for (var i = 0; i < floors.Count && i < 3; i++)
        {
            var f = floors[i];
            if (f == null || scene.Meshes[i] is not { } mesh)
            {
                continue;
            }

            var drawn = f.floorRenderer != null && f.floorRenderer.renderer != null ? f.floorRenderer.renderer.transform : f.transform;
            var b = mesh.bounds;
            Main.Mod.Logger.Log($"手序编辑器：轨道预览第 {i} 块砖 {f.floorRenderer?.GetType().Name} pos={f.transform.position} startPos={f.startPos} rot={f.transform.eulerAngles} startRot={f.startRot} scale={f.transform.localScale}"
                + $" drawn={drawn.name} localPos={drawn.localPosition} localRot={drawn.localEulerAngles} localScale={drawn.localScale} meshCenter={b.center} meshSize={b.size} local={scene.Local[i].GetColumn(3)}");
        }
    }

    /// <summary>这块砖的样子：网格砖取游戏生成的网格和这块砖的材质，贴图砖取贴图和材质。</summary>
    private static bool Look(TrackScene scene, scrFloor f, int i)
    {
        scene.Spin[i] = f.startRot.z;
        switch (f.floorRenderer)
        {
            case FloorMeshRenderer mesh when mesh.material != null:
                var filter = mesh.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null)
                {
                    return false;
                }

                scene.Meshes[i] = filter.sharedMesh;
                scene.Local[i] = Relative(f.transform, filter.transform, false, false);
                scene.Materials[i] = mesh.material;
                scene._probe ??= mesh.material;
                return true;
            case FloorSpriteRenderer sprite when sprite.renderer is SpriteRenderer sr && sr.sprite != null:
                scene.Meshes[i] = SpriteMesh(sr.sprite);
                scene.Local[i] = Relative(f.transform, sr.transform, sr.flipX, sr.flipY);
                scene.Materials[i] = sr.sharedMaterial;
                scene.Textures[i] = sr.sprite.texture;
                scene._probe ??= sr.sharedMaterial;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// 画砖的物体相对砖块本身的变换：去掉砖块自己的位置、旋转、缩放（这些按时间算），留下子物体的旋转、翻转、缩放；
    /// 贴图翻转（SpriteRenderer.flipX/flipY）照游戏画成镜像。
    /// </summary>
    private static Matrix4x4 Relative(Transform floor, Transform drawn, bool flipX, bool flipY)
    {
        // 被缩成零的父砖没有可逆世界矩阵。直接沿子物体向上累计局部变换，保留贴图自身的翻转。
        var m = Matrix4x4.identity;
        for (var tr = drawn; tr != floor; tr = tr.parent)
        {
            if (tr == null)
            {
                m = floor.worldToLocalMatrix * drawn.localToWorldMatrix;
                break;
            }

            m = Matrix4x4.TRS(tr.localPosition, tr.localRotation, tr.localScale) * m;
        }
        return flipX || flipY ? m * Matrix4x4.Scale(new Vector3(flipX ? -1 : 1, flipY ? -1 : 1, 1)) : m;
    }

    private static readonly Dictionary<Sprite, Mesh> SpriteMeshes = new();

    /// <summary>放掉贴图做成的网格（编辑器销毁、关掉 Mod 时）。</summary>
    public static void ReleaseMeshes()
    {
        if (_bgCache.Texture != null)
        {
            UnityEngine.Object.Destroy(_bgCache.Texture);
        }

        _bgCache = (string.Empty, null);
        foreach (var mesh in SpriteMeshes.Values)
        {
            if (mesh != null)
            {
                UnityEngine.Object.Destroy(mesh);
            }
        }

        SpriteMeshes.Clear();
    }

    /// <summary>贴图做成网格（同一张贴图共用一份）：顶点、UV、三角形照贴图本身的（裁掉透明边的那种也对）。</summary>
    internal static Mesh SpriteMesh(Sprite sprite)
    {
        if (SpriteMeshes.TryGetValue(sprite, out var mesh) && mesh != null)
        {
            return mesh;
        }

        var v = sprite.vertices;
        var verts = new Vector3[v.Length];
        for (var k = 0; k < v.Length; k++)
        {
            verts[k] = v[k];
        }

        var tris = sprite.triangles;
        var indices = new int[tris.Length];
        for (var k = 0; k < tris.Length; k++)
        {
            indices[k] = tris[k];
        }

        mesh = new Mesh { vertices = verts, uv = sprite.uv, triangles = indices, hideFlags = HideFlags.DontSave };
        SpriteMeshes[sprite] = mesh;
        return mesh;
    }

    /// <summary>颜色的初始设置：读这块砖的 ffxChangeTrack（建关卡时定下的关卡设置和 ColorTrack，运行中不改）。</summary>
    private static FloorPaint PaintOf(scrFloor f)
    {
        var style = (int)f.initialTrackStyle;
        var c = f.changeTrack;
        if (c == null)
        {
            var now = Rgba.White;
            if (f.floorRenderer != null)
            {
                var col = f.floorRenderer.cachedColor;
                now = new Rgba(col.r, col.g, col.b, col.a);
            }

            return new FloorPaint(TrackColorKind.Single, now, now, 2, TrackPulseKind.None, 10, 0, style);
        }

        // 色1、色2 是全透明（没设）时游戏用砖当时的颜色
        var fallback = f.floorRenderer != null ? f.floorRenderer.cachedColor : Color.white;
        var c1 = c.color1 == Color.clear ? fallback : c.color1;
        var c2 = c.color2 == Color.clear ? fallback : c.color2;
        return new FloorPaint(
            (TrackColorKind)(int)c.colorType,
            new Rgba(c1.r, c1.g, c1.b, c1.a),
            new Rgba(c2.r, c2.g, c2.b, c2.a),
            c.colorAnimDuration,
            (TrackPulseKind)(int)c.pulseType,
            c.pulseLength,
            Math.Max(0, c.startOfColorChange),
            style);
    }

    /// <summary>关卡的背景色和背景图（关卡数据读不到时留着主摄像机的背景色）。背景图同一张只读一次，换了关卡时放掉旧的。</summary>
    private static void ReadBackground(TrackScene scene, string levelPath)
    {
        var data = GameReader.LevelData();
        if (data == null)
        {
            return;
        }

        scene.Background = data.backgroundColor with { a = 1 };
        scene.BackgroundTint = data.bgImageColor;
        var image = data.bgImage;
        var folder = System.IO.Path.GetDirectoryName(levelPath);
        if (string.IsNullOrEmpty(image) || string.IsNullOrEmpty(folder))
        {
            return;
        }

        var path = System.IO.Path.Combine(folder, image);
        if (_bgCache.Path != path)
        {
            if (_bgCache.Texture != null)
            {
                UnityEngine.Object.Destroy(_bgCache.Texture);
            }

            Texture2D? texture = null;
            try
            {
                if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length <= 32 << 20)
                {
                    texture = EmbeddedImage.FromBytes(System.IO.File.ReadAllBytes(path), mipmaps: true, readable: false);
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Main.Mod.Logger.Log($"手序编辑器：轨道预览读不了背景图 {image}，只用背景色：{ex.Message}");
            }

            _bgCache = (path, texture);
        }

        scene.BackgroundImage = _bgCache.Texture;
    }

    private static void ReadPlanets(TrackScene scene)
    {
        var controller = scrController.instance;
        scene.Red = PlanetOf(controller != null ? controller.planetRed : null, new Color(1, 0.3f, 0.3f));
        scene.Blue = PlanetOf(controller != null ? controller.planetBlue : null, new Color(0.3f, 0.55f, 1));
    }

    private static Planet PlanetOf(scrPlanet? planet, Color fallback)
    {
        var look = planet != null ? planet.planetRenderer : null;
        var body = look != null ? look.sprite : null;  // 星球本体是 PlanetSprite，真正画的是它的 SpriteRenderer
        var sr = body != null ? body.meshRenderer : null;
        if (sr == null || sr.sprite == null)
        {
            return new Planet(null, null, fallback, 0.5f, null, fallback, 1.6f);
        }

        var size = sr.sprite.bounds.size.x * Mathf.Abs(sr.transform.lossyScale.x);
        var glow = look!.glow;
        var glowSize = glow != null && glow.sprite != null ? glow.sprite.bounds.size.x * Mathf.Abs(glow.transform.lossyScale.x) : size * 3;
        return new Planet(sr.sprite, sr.sharedMaterial, sr.color with { a = 1 }, size > 0.01f ? size : 0.5f,
            glow != null ? glow.sprite : null, glow != null ? glow.color : fallback, glowSize);
    }

    private static float MedianStep(Vector2[] floors)
    {
        var d = new List<float>();
        for (var i = 1; i < floors.Length && i <= 200; i++)
        {
            var step = (floors[i] - floors[i - 1]).magnitude;
            if (step > 0.01f)
            {
                d.Add(step);
            }
        }

        if (d.Count == 0)
        {
            return 1.5f;
        }

        d.Sort();
        return d[d.Count / 2];
    }
}
