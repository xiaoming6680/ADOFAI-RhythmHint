using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 编辑器的动效（2026-12-14 用户看录屏后：「动效不太合适……不要单纯用向上弹出的动画，多用一些合适的高级的动画」）。
/// 做法：
/// - 开关：一道主色的光带领着深色幕布从右往左扫过（和回放的加载过渡同一种手法），幕布扫过的地方才露出编辑器；关上时沿原路向右收回，反向时保留速度。
/// - 每一页分批搭起来：先是骨架和背景，再是内容，最后是颜色和光；列表一行行从侧面滑进来，标题从左往右擦出来，数字往上数，
///   封面由大到正常、由淡到实。到位都是全 Mod 统一的弹簧（Settle = Motion.SpringEase；交互触发的用 Motion.Animate 和预设），不回弹。
/// - 换页时留一个不动的锚点：曲库的封面飞到编辑页顶栏的小封面，返回时飞回去。
/// - 音符换键时键从原来画的位置滑到新轨道（弹簧，见 LaneOf）；拖动时键跟着鼠标，松手后滑进落下的轨道；选中时外面扩一圈光。
/// 界面动效设为「精简」（Motion.Reduced）时去掉位移、缩放和飞行，只留很短的淡入淡出。
/// </summary>
internal sealed partial class EditorLayer
{
    /// <summary>幕布扫过用多久（秒）。</summary>
    private const float CurtainIn = 0.46f;

    private const float CurtainOut = 0.3f;

    private readonly WindowMotion _editorMotion = new(new SpringSpec(CurtainIn), new SpringSpec(CurtainOut), 0.30f, 0.23f);
    private readonly WindowMotion _drawerMotion = Motion.Sheet();
    private readonly WindowMotion _browserMotion = Motion.Dialog();
    private readonly WindowMotion _saveMotion = Motion.Dialog();
    private readonly WindowMotion _modalMotion = Motion.Dialog();
    private readonly WindowMotion _toastMotion = Motion.Notification();

    private float _pageAt = -10;     // 这一页开始搭的时间
    private bool _directSwap;
    private float _editWeight;
    private float _editSpeed;

    // 换页时飞的封面：贴图（没有时用颜色画）、颜色、起点、开始时间、是飞进编辑页还是飞回曲库
    private Texture? _flightTexture;
    private Color _flightHue;
    private Rect _flightFrom;
    private IReadOnlyList<(float X, float Y)>? _flightPoints;
    private bool _coverMoving;
    private float _flightProgress;
    private float _coverSpeed;
    private int _coverFrame = -1;
    private string? _coverPath;
    private bool _flightToEdit;

    // 音符换键的滑动：正在滑的音符 Id → 最近一帧还没到位的帧号（每个键的位置是 Motion 里的弹簧，见 LaneOf）；
    // 刚换了键、还没画到的音符 Id → 换键前每个键的轨道、画面位置和速度
    private readonly Dictionary<int, int> _laneMoves = new();
    private readonly Dictionary<int, (int Lane, float At, float Speed)[]> _slideFrom = new();
    private int _rippleNote = -1;
    private float _rippleAt = -10;

    // 界面动画的时钟：每帧最多走 1/30 秒（Motion.Now），卡一帧时幕布、换页、封面飞行不会一下跳过一大截（同设置窗口，2026-12-14）
    private static float Now => Motion.Now;

    /// <summary>
    /// 按时间编排的动画到位的曲线（换页错开进来、幕布、封面飞行、弹窗、数字往上数）：全 Mod 统一的苹果式弹簧阶跃响应（Motion.SpringEase，不过冲；
    /// 2026-12-14 用户定：所有动画曲线换成同一套弹簧），时间轴不变。原来的四次方、指数、三次方缓出和缓入缓出都换成它。
    /// </summary>
    private static float Settle(float t) => Motion.SpringEase(Mathf.Clamp01(t));

    /// <summary>
    /// 从 since 起过了 delay 秒开始、duration 秒走完的进度（0–1，没缓动）。精简动效时不等、0.12 秒走完。
    /// </summary>
    private static float Phase(float since, float delay, float duration)
    {
        var elapsed = Now - since;
        return Motion.Reduced ? Mathf.Clamp01(elapsed / 0.12f) : Mathf.Clamp01((elapsed - delay) / duration);
    }

    /// <summary>这一页第 order 批内容的进度（缓出后）：批与批之间差 stagger 秒。</summary>
    private float Build(float since, float delay, float duration = 0.5f)
    {
        var t = Settle(Phase(since, delay, duration));
        if (!_directSwap || since != _pageAt || Motion.Reduced)
        {
            return t;
        }

        // 同一关在曲库和编辑页之间直接切换时，背景留在原位。先出现面板轮廓，避免清成黑屏。
        // 中途折返保留两页的相对位置，错开的内容再接着赶上来。
        var weight = _page == Page.Edit ? _editWeight : 1 - _editWeight;
        return Mathf.Lerp(0.30f, 1, Mathf.Lerp(weight, t, 0.35f));
    }

    /// <summary>
    /// 把一块内容挪开 (dx, dy)、乘上透明度后画（分批搭建时用）：用一个大的 GUI 组平移坐标，鼠标跟着一起算。
    /// </summary>
    private void Shifted(float dx, float dy, float alpha, Action draw)
    {
        if (alpha <= 0.002f)
        {
            return;
        }

        dx = Motion.Move(dx);
        dy = Motion.Move(dy);
        var saved = Alpha;
        Alpha = saved * alpha;
        var clip = _ui.Clip;
        if (Mathf.Abs(dx) < 0.01f && Mathf.Abs(dy) < 0.01f)
        {
            draw();
        }
        else
        {
            GUI.BeginGroup(new Rect(dx, dy, _width - dx + 4000, _height - dy + 4000));
            _ui.Clip = new Rect(clip.x - dx, clip.y - dy, clip.width, clip.height);
            try
            {
                draw();
            }
            finally
            {
                _ui.Clip = clip;
                GUI.EndGroup();
            }
        }

        Alpha = saved;
    }

    /// <summary>从左往右擦出来的一行字（标题）：progress 是露出来的比例，擦的前沿带一道淡光。</summary>
    private static void Wipe(Rect r, string text, int size, Color color, Face face, float progress, bool bold = false)
    {
        if (progress <= 0)
        {
            return;
        }

        if (progress >= 1 || Motion.Reduced)
        {
            Label(r, text, size, color, face, bold);
            return;
        }

        var shown = r.width * progress;
        GUI.BeginGroup(new Rect(r.x, r.y - 8, shown, r.height + 16));
        Label(new Rect(0, 8, r.width, r.height), text, size, color, face, bold);
        GUI.EndGroup();
        Glow(new Rect(r.x + shown - 26, r.y - 10, 52, r.height + 20), With(Color.white, 0.18f * (1 - progress)));
    }

    private bool Showing => _visible || _editorMotion.Drawing;
    private float Presence => Motion.Reduced ? _editorMotion.Opacity : Mathf.Clamp01(_editorMotion.Position * 6);

    /// <summary>载入时由统一加载界面揭幕。直接从试玩返回或关闭时，编辑器自己从同一侧进出。</summary>
    private Rect? CurtainClip()
    {
        var shown = Mathf.Clamp01(_editorMotion.Position);
        return Motion.Reduced || shown >= 1 ? null : new Rect(_width * (1 - shown), 0, _width * shown, _height);
    }

    // 子窗口退场时保留最后的内容，输入和动作由真实开关决定。完全离场后及时断开回调引用。
    private void ClearSurfaces()
    {
        _drawerMotion.Snap(false);
        _browserMotion.Snap(false);
        _saveMotion.Snap(false);
        _modalMotion.Snap(false);
        _toastMotion.Snap(false);
        _shownModal = null;
        _coverMoving = false;
        _flightTexture = null;
        _flightPoints = null;
        DismissToast();
        _toastBounds = default;
        _toast = string.Empty;
    }

    private void AdvanceSurfaces()
    {
        var ready = _visible && !_awaitReveal;
        var target = _page == Page.Edit ? 1 : 0;
        if (!_directSwap || Motion.Reduced)
        {
            _editWeight = target;
            _editSpeed = 0;
        }
        else if (Repaint)
        {
            Motion.Navigation.Approach(ref _editWeight, ref _editSpeed, target, Motion.FrameSeconds);
        }
        _drawerMotion.Advance(ready && _drawer);
        _browserMotion.Advance(ready && _browsing && (_page == Page.Library || ChoosingExportFolder));
        _saveMotion.Advance(ready && _saving && _page == Page.Edit);
        _modalMotion.Advance(ready && _modal != null);
        if (_modal != null)
        {
            _shownModal = _modal;
        }
        else if (!_modalMotion.Drawing)
        {
            _shownModal = null;
        }
    }

    /// <summary>弹窗朝入口方向收拢。大窗的偏移有上限，避免扫过整个屏幕。调用方负责恢复矩阵和透明度。</summary>
    private static void PresentDialog(Rect whole, Rect panel, WindowMotion motion, Vector2? source, float dim, Color background, float radius)
    {
        var parent = Alpha;
        Alpha = parent * motion.Dim;
        Fill(whole, With(Color.black, dim));
        if (!Motion.Reduced && motion.Position != 1)
        {
            var anchor = whole.center + Vector2.ClampMagnitude((source ?? whole.center) - whole.center, 410);
            GUIUtility.ScaleAroundPivot(Vector2.one * Mathf.LerpUnclamped(source.HasValue ? 0.92f : 0.895f, 1, motion.Position), anchor);
        }

        Alpha = parent * Motion.SurfaceAlpha(motion.Opacity);
        Fill(panel, background, radius);
        Alpha = parent * motion.Opacity;
    }

    /// <summary>幕布的前沿：一道亮线、往幕布里拖出一片主色的渐变、外面一圈柔光。</summary>
    private void CurtainEdge(Rect? clip)
    {
        if (clip is not { } r || r.width <= 0)
        {
            return;
        }

        var x = r.x;
        var hue = Accent;
        var saved = Alpha;
        Alpha *= Mathf.Clamp01((1 - _editorMotion.Position) * 12);
        Glow(new Rect(x - 90, -60, 180, _height + 120), With(hue, 0.4f));
        Gradient(new Rect(x, 0, 260, _height), With(hue, 0.3f), With(hue, 0f), 0);
        Fill(new Rect(x - 2, 0, 4, _height), Color.Lerp(hue, Color.white, 0.45f));
        Alpha = saved;
    }

    /// <summary>0 是曲库大封面，1 是编辑页小封面。同一关中途折返，保留位置和速度。</summary>
    private void BeginCoverFlight(bool toEdit, Rect? from, LevelCover? level, Color hue)
    {
        _directSwap = !_awaitReveal && !Motion.Reduced;
        var path = _session?.LevelPath;
        if (Motion.Reduced || path == null || (toEdit && (from == null || from.Value.width <= 0)))
        {
            _coverMoving = false;
            return;
        }

        if (!_coverMoving || path != _coverPath)
        {
            _flightProgress = toEdit ? 0 : 1;
            _coverSpeed = 0;
        }

        _coverMoving = true;
        _flightToEdit = toEdit;
        _coverPath = path;
        _flightFrom = from ?? _heroCover;
        _flightTexture = level?.Cover;
        _flightPoints = level?.Points;
        _flightHue = hue;
    }

    private static Rect EditThumb => new(Margin + 92, HeaderTop + 4, 44, 44);

    /// <summary>等遮罩揭开再动。进度只推进一次，落地这帧仍由同一份封面绘制。</summary>
    private void DrawFlight(Rect heroTarget)
    {
        if (!_coverMoving || !Repaint)
        {
            return;
        }

        var large = _flightToEdit ? _flightFrom : heroTarget;
        if (Motion.Reduced || large.width <= 0 || (!_flightToEdit && _hero?.Path != _coverPath))
        {
            _coverMoving = false;
            return;
        }

        var target = _flightToEdit ? 1f : 0f;
        if (!_awaitReveal && Now >= _pageAt && _coverFrame != Time.frameCount)
        {
            _coverFrame = Time.frameCount;
            Motion.Panel.Approach(ref _flightProgress, ref _coverSpeed, target, Motion.FrameSeconds);
        }

        var t = _flightProgress;
        var size = Vector2.Lerp(large.size, EditThumb.size, t);
        var center = Motion.Arc(large.center, EditThumb.center, t);
        var r = new Rect(center - (size / 2), size);
        CoverArt(r, _flightTexture, _flightHue, _flightPoints, Mathf.Lerp(28, 10, t));
        if (t == target && _coverSpeed == 0)
        {
            _coverMoving = false;
        }
    }

    /// <summary>
    /// 封面（示意页 v2 的 .cover）：圆角卡片，试听图铺满；没有试听图时照示意页的生成封面画——深底上左上一团这一关的颜色、右下一团偏紫的颜色，
    /// 中间一条发白光的轨道（前 160 块砖），起点一红一蓝两颗星球。上面一层左上亮、往下淡的光泽，四周压暗一点，一圈细亮边（内发光）。
    /// 不画投影（2026-12-14 用户：不要加阴影）。曲库大封面、飞行、编辑页顶栏的小封面共用。
    /// </summary>
    private static void CoverArt(Rect r, Texture? texture, Color hue, IReadOnlyList<(float X, float Y)>? points, float radius)
    {
        if (texture != null)
        {
            Fill(r, Base, radius);
            GUI.DrawTexture(r, texture, ScaleMode.StretchToFill, true, 0, Fade(Color.white), 0, radius);
        }
        else
        {
            // 两种颜色的渐变都用带圆角的贴图画（柔光贴图画不了圆角，裁在方框里四角会漏色）
            Color.RGBToHSV(hue, out var h, out var s, out var v);
            var second = Color.HSVToRGB((h + 0.82f) % 1, Mathf.Clamp01(s * 0.9f), Mathf.Clamp01(v * 0.75f));
            Fill(r, new Color(0.043f, 0.039f, 0.071f), radius); // 示意页的 #0b0a12
            Gradient(r, With(hue, 0.85f), With(second, 0.55f), radius);
            FadeUp(new Rect(r.x, r.y + (r.height * 0.35f), r.width, r.height * 0.65f), With(second, 0.6f), radius);
            if (points != null && points.Count > 1 && Repaint && r.width >= EditThumb.width)
            {
                var saved = Alpha;
                Alpha *= Mathf.Lerp(.68f, 1, Mathf.InverseLerp(EditThumb.width, 112, r.width));
                Track(r, points);
                Alpha = saved;
            }
        }

        // 光泽：左上亮、往下淡（示意页 .gloss，160° 的白色渐变）
        if (Repaint && r.width >= 24)
        {
            var matrix = GUI.matrix;
            var top = new Rect(r.x, r.y, r.width, r.height * 0.55f);
            GUIUtility.ScaleAroundPivot(new Vector2(1, -1), top.center);
            FadeUp(top, With(Color.white, 0.14f), radius);
            GUI.matrix = matrix;
            FadeUp(new Rect(r.x, r.y + (r.height * 0.5f), r.width, r.height * 0.5f), With(Color.black, 0.3f), radius);
        }

        Stroke(r, With(Color.white, 0.1f), 1, radius);
    }

    // 无试听图的关卡共用曲库轨道画法。白色路线只在第一次显示时生成，之后只画一张透明纹理。
    // 以实际点列表为键，重读同路径的新谱面不会用到旧路线。
    private const int CoverSide = 384;
    private static Color32[]? _trackPixels;
    private static readonly List<(IReadOnlyList<(float X, float Y)> Points, Texture2D Mask, Vector2 Start, Vector2 Next, float Size)> Tracks = new();

    private static void ClearCoverTracks()
    {
        foreach (var item in Tracks) Destroy(item.Mask);
        Tracks.Clear();
        _trackPixels = null;
    }

    private static void BakeTrack(IReadOnlyList<(float X, float Y)> points)
    {
        var r = new Rect(0, 0, CoverSide, CoverSide);
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var (px, py) in points)
        {
            minX = Mathf.Min(minX, px);
            maxX = Mathf.Max(maxX, px);
            minY = Mathf.Min(minY, py);
            maxY = Mathf.Max(maxY, py);
        }

        var scale = Mathf.Min((r.width * 0.74f) / Mathf.Max(1, maxX - minX), (r.height * 0.7f) / Mathf.Max(1, maxY - minY));
        scale = Mathf.Min(scale, r.width / 7);
        var ox = r.center.x - (((minX + maxX) / 2) * scale);
        var oy = r.center.y + (((minY + maxY) / 2) * scale);
        Vector2 At(int i) => new(ox + (points[i].X * scale), oy - (points[i].Y * scale));
        var thick = Mathf.Clamp(scale * 0.3f, 2.5f, 12);
        var step = Mathf.Max(1.5f, thick * 0.7f);
        var pixels = _trackPixels ??= new Color32[CoverSide * CoverSide];
        Array.Clear(pixels, 0, pixels.Length);
        for (var i = 1; i < points.Count; i++)
        {
            var a = At(i - 1);
            var b = At(i);
            var n = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / step));
            for (var k = 0; k < n; k++)
            {
                Stamp(Vector2.Lerp(a, b, k / (float)n));
            }
        }

        var mask = new Texture2D(CoverSide, CoverSide, TextureFormat.RGBA32, true)
        {
            filterMode = FilterMode.Trilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.HideAndDontSave,
        };
        mask.SetPixels32(pixels);
        mask.Apply(true, true);
        if (Tracks.Count >= 12)
        {
            Destroy(Tracks[0].Mask);
            Tracks.RemoveAt(0);
        }
        Tracks.Add((points, mask, At(0), At(1), thick * 1.7f));

        void Stamp(Vector2 p)
        {
            var left = Math.Max(0, (int)(p.x - thick - 1));
            var right = Math.Min(CoverSide - 1, (int)(p.x + thick + 1));
            var bottom = Math.Min(CoverSide - 1, (int)(p.y + thick + 1));
            for (var y = Math.Max(0, (int)(p.y - thick - 1)); y <= bottom; y++)
            {
                var dy = y + 0.5f - p.y;
                var row = (CoverSide - 1 - y) * CoverSide;
                for (var x = left; x <= right; x++)
                {
                    var dx = x + 0.5f - p.x;
                    var alpha = (byte)(255 * Mathf.Clamp01(thick + 0.5f - Mathf.Sqrt(dx * dx + dy * dy)));
                    if (alpha > pixels[row + x].a) pixels[row + x] = new Color32(255, 250, 240, alpha);
                }
            }
        }
    }

    private static void Track(Rect r, IReadOnlyList<(float X, float Y)> points)
    {
        var i = Tracks.Count - 1;
        while (i >= 0 && !ReferenceEquals(Tracks[i].Points, points)) i--;
        if (i < 0)
        {
            BakeTrack(points);
            i = Tracks.Count - 1;
        }

        var art = Tracks[i];
        GUI.DrawTexture(r, art.Mask, ScaleMode.StretchToFill, true, 0, Fade(With(Color.white, 0.95f)), 0, 0);
        Glow(new Rect(r.x + (r.width * 0.1f), r.y + (r.height * 0.1f), r.width * 0.8f, r.height * 0.8f), With(Color.white, 0.08f));
        var factor = r.width / CoverSide;
        var start = r.position + art.Start * factor;
        var next = r.position + art.Next * factor;
        var planet = art.Size * factor;
        Glow(new Rect(start.x - (planet * 3), start.y - (planet * 3), planet * 6, planet * 6), With(new Color(1, 0.3f, 0.3f), 0.6f));
        Circle(start, planet, new Color(1, 0.3f, 0.3f));
        Circle(next, planet, new Color(0.3f, 0.55f, 1));
        Stroke(new Rect(start.x - (planet * 2.6f), start.y - (planet * 2.6f), planet * 5.2f, planet * 5.2f), With(Color.white, 0.18f), 1.5f, planet * 2.6f);
    }

    /// <summary>
    /// 朦胧的背景（曲库、编辑页共用；2026-12-14 用户：背景的渐变不自然）：底色上叠四团很大的柔光，颜色取自封面的左上、右上、左下、右下，
    /// 互相融成一片，从哪看都没有硬边（原来把几十像素的模糊小图放大铺满，一块块的明暗和硬边都看得出来）。alpha 用于换关卡时交叉淡化。
    /// </summary>
    private void Ambient(Rect whole, Color[] palette, float alpha)
    {
        if (alpha <= 0.002f)
        {
            return;
        }

        var saved = Alpha;
        Alpha = saved * alpha;
        var w = whole.width;
        var h = whole.height;
        Glow(new Rect(whole.x - (w * 0.4f), whole.y - (h * 0.55f), w * 0.95f, h * 1.25f), With(palette[0], 0.22f)); // 左上
        Glow(new Rect(whole.x + (w * 0.3f), whole.y - (h * 0.6f), w * 1.05f, h * 1.35f), With(palette[1], 0.36f)); // 右上
        Glow(new Rect(whole.x - (w * 0.3f), whole.y + (h * 0.3f), w * 0.95f, h * 1.25f), With(palette[2], 0.24f)); // 左下
        Glow(new Rect(whole.x + (w * 0.4f), whole.y + (h * 0.25f), w * 0.95f, h * 1.3f), With(palette[3], 0.3f)); // 右下
        Alpha = saved;
    }

    private Color[] _hueCache = new Color[4];
    private Color _hueCacheFor = Color.clear;

    /// <summary>这一关背景的四个颜色：有试听图时取它的，没有时由这一关的颜色往两边偏一点色相（不每帧新建数组）。</summary>
    private Color[] PaletteOf(LevelCover? level, Color hue)
    {
        if (level?.Palette is { Length: 4 } palette)
        {
            return palette;
        }

        if (hue != _hueCacheFor)
        {
            _hueCacheFor = hue;
            Color.RGBToHSV(hue, out var h, out var s, out var v);
            _hueCache = new[]
            {
                Color.HSVToRGB((h + 0.94f) % 1, s, v),
                hue,
                Color.HSVToRGB((h + 0.1f) % 1, s * 0.9f, v * 0.85f),
                Color.HSVToRGB((h + 0.05f) % 1, s, v * 0.9f),
            };
        }

        return _hueCache;
    }

    private static Texture2D? _shade;

    /// <summary>
    /// 曲库的压暗：左边列表那一栏暗一些，往右平滑地变亮（照示意页 .bgshade 的走向），底部再压一点。
    /// 预先算好一张贴图（双线性过滤、不平铺）一次拉满整屏，暗部加极轻的抖动消色阶（2026-12-14 用户：渐变左下角会显示淡淡的网格线；
    /// 原来用 48 条竖条叠画、每条多 1 像素，重叠处透明度加倍成了竖线，底部压暗再叠一层出了横向接缝）。
    /// </summary>
    private static void LibraryShade(Rect whole)
    {
        if (Event.current.type != EventType.Repaint)
        {
            return;
        }

        _shade ??= ShadeTexture();
        GUI.DrawTexture(whole, _shade, ScaleMode.StretchToFill, true, 0f, Fade(Base), 0f, 0f);
    }

    private static Texture2D ShadeTexture()
    {
        const int w = 512;
        const int h = 256;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
        var px = new Color32[w * h];
        var random = new System.Random(7);
        for (var y = 0; y < h; y++)
        {
            // 贴图第 0 行在下面：v 从下往上 0–1
            var v = (y + 0.5f) / h;
            var bottom = v < 0.38f ? 0.7f * Mathf.SmoothStep(0, 1, 1 - (v / 0.38f)) : 0;
            for (var x = 0; x < w; x++)
            {
                var u = (x + 0.5f) / w;
                var left = u < 0.7f ? 0.78f * (1 - Mathf.SmoothStep(0, 1, u / 0.7f)) : 0;
                var a = 1 - ((1 - left) * (1 - bottom));
                var dither = (float)(random.NextDouble() - 0.5) / 255f;
                px[(y * w) + x] = new Color32(255, 255, 255, (byte)Mathf.Clamp(Mathf.RoundToInt((a + dither) * 255), 0, 255));
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        return tex;
    }

    /// <summary>记下这次编辑前每个音符的键画在哪（换键后从那里滑过去）。</summary>
    private void RememberLanes(EditDocument doc, EditChange change)
    {
        foreach (var id in change.Keys)
        {
            SlideFrom(doc.Notes[id]);
        }
    }

    /// <summary>
    /// 换键前调用：记下这个音符每个键现在画在哪（正在滑的取滑到的位置，正被拖着的取鼠标的位置 <see cref="_dragX"/>），
    /// 下次画它时再按换好的键配对，从这里滑到新的轨道（<see cref="LaneOf"/>）。精简动效时不记，直接跳过去。
    /// </summary>
    private void SlideFrom(EditNote note)
    {
        if (Motion.Reduced)
        {
            _laneMoves.Remove(note.Id);
            return;
        }

        var lanes = note.Lanes;
        var from = new (int Lane, float At, float Speed)[lanes.Count];
        for (var j = 0; j < lanes.Count; j++)
        {
            var at = DrawnLane(note, j, lanes[j].Lane);
            var speed = Dragging(note, j) ? _laneVelocity.Release(Time.realtimeSinceStartup, 8)
                : _laneMoves.ContainsKey(note.Id) ? Motion.Velocity(SlideKey(note.Id, j)) : 0;
            from[j] = (lanes[j].Lane, at, speed);
        }

        _slideFrom[note.Id] = from;
    }

    /// <summary>
    /// 音符第 index 个键现在画在哪条轨道上（可能在两条轨道之间，正在滑）：每个键是一个弹簧（小反馈 <see cref="Motion.Feedback"/>，
    /// 同悬停、按下这类小反馈），换键、撤销、重做、镜像、拖动松手都从原来画的位置滑到新的轨道，只动横向、不动时间。
    /// </summary>
    private float LaneOf(EditNote note, int index, float lane)
    {
        if (Motion.Reduced)
        {
            return lane;
        }

        if (_slideFrom.TryGetValue(note.Id, out var pending))
        {
            StartSlide(note, pending);
            _slideFrom.Remove(note.Id);
        }

        if (!_laneMoves.TryGetValue(note.Id, out var seen))
        {
            return lane;
        }

        var frame = Time.frameCount;
        if (frame - seen > 2)
        {
            _laneMoves.Remove(note.Id); // 几帧都到位了（或没再画到它）：之后直接画在轨道上
            return lane;
        }

        var at = Motion.Animate(SlideKey(note.Id, index), lane, Motion.Feedback);
        if (at != lane)
        {
            _laneMoves[note.Id] = frame;
        }

        return at;
    }

    /// <summary>
    /// 换好键后第一次画这个音符时给每个键定起点：没换轨道的键原地不动，换了的按顺序配上原来换走的键，从它原来画的位置出发。
    /// 键的速度和位置一起配对，拖动松手或多押换序时也能保持连续。
    /// </summary>
    private void StartSlide(EditNote note, (int Lane, float At, float Speed)[] from)
    {
        var lanes = note.Lanes;
        var used = new bool[from.Length];
        var start = new int[lanes.Count];
        for (var k = 0; k < lanes.Count; k++)
        {
            start[k] = Array.FindIndex(from, f => f.Lane == lanes[k].Lane);
            if (start[k] >= 0 && !used[start[k]])
            {
                used[start[k]] = true;
            }
            else
            {
                start[k] = -1;
            }
        }

        for (var k = 0; k < lanes.Count; k++)
        {
            if (start[k] >= 0)
            {
                continue;
            }

            start[k] = Array.IndexOf(used, false);
            if (start[k] >= 0)
            {
                used[start[k]] = true;
            }
        }

        for (var k = 0; k < lanes.Count; k++)
        {
            var index = start[k];
            Motion.Set(SlideKey(note.Id, k), index >= 0 ? from[index].At : lanes[k].Lane, index >= 0 ? from[index].Speed : 0);
        }

        _laneMoves[note.Id] = Time.frameCount;
    }

    private static readonly Dictionary<(int Note, int Index), string> SlideKeys = new();

    /// <summary>音符第 index 个键的弹簧名（缓存起来，不每帧拼字符串）。</summary>
    private static string SlideKey(int note, int index)
    {
        if (!SlideKeys.TryGetValue((note, index), out var key))
        {
            if (SlideKeys.Count > 4000)
            {
                SlideKeys.Clear();
            }

            key = "edit.lane." + note.ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            SlideKeys[(note, index)] = key;
        }

        return key;
    }

    /// <summary>选中了一个新的音符：外面扩一圈光（0.35 秒）。</summary>
    private void Ripple(int note)
    {
        if (note != _rippleNote)
        {
            _rippleNote = note;
            _rippleAt = Now;
        }
    }

    /// <summary>选中光圈现在的大小和亮度：(往外扩多少像素, 透明度)；没有为 null。</summary>
    private (float Grow, float Alpha)? RippleFor(int note)
    {
        if (note != _rippleNote || Motion.Reduced)
        {
            return null;
        }

        var t = (Now - _rippleAt) / 0.35f;
        return t >= 1 ? null : (Settle(t) * 14, 0.7f * (1 - t));
    }
}
