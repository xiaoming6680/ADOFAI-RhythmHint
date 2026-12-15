using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// Mod 界面的动效，交互动画共用苹果式弹簧。
/// 两种用法：
/// <list type="bullet">
/// <item>有状态的弹簧 <see cref="Animate"/>：按名字记住值和速度，每帧向目标走；换目标时保留速度（可以打断，不从头重播、不先停住再反向）。
/// 用在交互触发的动画上（悬停、展开、选中条、窗口、面板移动）。</item>
/// <item>无状态的弹簧曲线 <see cref="SpringEase"/>：同一个弹簧的阶跃响应，归一化到 0–1，当缓动函数用在按时间编排的动画上（换页进场、引导动画、加载过渡），不破坏时间轴。</item>
/// </list>
/// IMGUI 一帧里会调用好几次（布局、绘制、鼠标事件），同一帧只前进一次；第一次用到时直接等于目标，刚出现的东西不从 0 动起来。
/// 用不缩放的时间（游戏暂停时照常动），每帧最多走 1/30 秒（卡一帧不跳一大截）。
/// 跟音乐、时间对齐的（下落音符、节拍线、太鼓条、判定字的时长、BPM、回放进度）不走这里。
/// </summary>
internal static class Motion
{
    public static readonly SpringSpec Window = new(0.30f, 0f);

    public static void Step(ref float value, ref float velocity, float target, SpringSpec spec, float dt) =>
        spec.Step(ref value, ref velocity, target, dt);

    // ---------- 预设（同一类用同一个） ----------

    /// <summary>设置页标题沿弧线移动，落到位时轻轻回弹。</summary>
    public static readonly SpringSpec TitleFly = new(0.38f, 0.18f);

    /// <summary>位置选择和水平导航。先行端快一些，尾端跟上，选中条在移动中稍微拉长。</summary>
    public static readonly SpringSpec Lead = new(0.23f, 0.10f);
    public static readonly SpringSpec Navigation = new(0.31f, 0.10f);

    /// <summary>按住和松开、展开收起。裁剪边界不回弹。</summary>
    public static readonly SpringSpec Press = new(0.13f);
    public static readonly SpringSpec Disclosure = new(0.30f);

    /// <summary>换页、分组入场、颜色晕染。</summary>
    public static readonly SpringSpec Page = new(0.35f, 0f);

    /// <summary>小反馈：悬停变亮、按下、颜色和透明度变化、提示淡入、滚动。</summary>
    public static readonly SpringSpec Feedback = new(0.20f, 0f);

    /// <summary>开关的圆钮、勾选、选中时弹出的小图标：带一点苹果开关那种回弹。</summary>
    public static readonly SpringSpec Toggle = new(0.25f, 0.15f);

    /// <summary>面板和界面整体移动（换键数、换位置、开关面板，窗口挪位置和改大小，回放控制栏、卡片显隐）。</summary>
    public static readonly SpringSpec Panel = new(0.40f, 0f);

    /// <summary>数字滚动（本局总结往上数这类）。</summary>
    public static readonly SpringSpec Count = new(0.35f, 0f);

    // 每次创建独立状态，窗口间共用参数。离场稍快，不把短暂的收尾当作业务操作的等待条件。
    public static WindowMotion SettingsWindow() => new(new SpringSpec(0.36f, 0.16f), new SpringSpec(0.24f), 0.20f, 0.17f);
    public static WindowMotion Dialog() => new(new SpringSpec(0.34f, 0.16f), new SpringSpec(0.22f));
    public static WindowMotion Sheet() => new(new SpringSpec(0.34f, 0.05f), new SpringSpec(0.26f), 0.20f, 0.21f);
    public static WindowMotion Notification() => new(new SpringSpec(0.26f, 0.12f), new SpringSpec(0.2f), 0.15f, 0.14f);

    private const float MaxFrame = 1f / 30f;

    public static float FrameSeconds => Mathf.Min(Time.unscaledDeltaTime, MaxFrame);

    public static void Advance(this WindowMotion window, bool open) =>
        window.Advance(Time.frameCount, FrameSeconds, open, Reduced);


    private static readonly Dictionary<string, Track> Tracks = new();

    /// <summary>
    /// 精简动效（通用页「界面动效：精简」，2026-12-14 外观升级）：只留淡入淡出，去掉滑入、浮上、标题飞行、涟漪和数字滚动。
    /// 直接读设置，设置窗口、回放界面里都跟着。
    /// </summary>
    public static bool Reduced => Main.Settings?.ReduceMotion ?? false;

    /// <summary>位移类动效的距离（滑入、浮上多少像素）：精简时为 0。</summary>
    public static float Move(float distance) => Reduced ? 0 : distance;

    /// <summary>整个音符区共用一条无过冲弹簧。精简动效、首次出现时直接就位。</summary>
    public static LaneFlow Flow(string id, bool upward, bool snap = false)
    {
        var target = upward ? 1f : 0f;
        if (snap || Reduced)
        {
            Set(id, target);
            return LaneFlow.At(upward);
        }

        return new LaneFlow(Animate(id, target, Panel));
    }

    /// <summary>有状态的弹簧：id 这个值向 target 走，返回这一帧的值。换目标时保留当前速度。</summary>
    public static float Animate(string id, float target, SpringSpec spec)
    {
        var t = Get(id, target, out var dt);
        if (dt > 0 && (t.Value != target || t.Velocity != 0))
        {
            spec.Step(ref t.Value, ref t.Velocity, target, dt);
            if (Mathf.Abs(target - t.Value) < 0.001f && Mathf.Abs(t.Velocity) < 0.01f)
            {
                t.Value = target;
                t.Velocity = 0;
            }
        }

        return t.Value;
    }

    public static float SpringEase(float p, float bounce = 0f) => (float)SpringSpec.Ease(p, bounce);

    public static float SpringEase(float p, SpringSpec spec) => SpringEase(p, spec.Bounce);

    /// <summary>底板先遮住背后的字，退出时也比前景晚一点退尽，避免两层字混在一起。</summary>
    public static float SurfaceAlpha(float opacity)
    {
        var left = 1 - opacity;
        return 1 - (left * left * left);
    }

    /// <summary>位置按父容器的局部坐标算，让一整排移动时选中框始终跟着。宽度随两端的速度差短暂拉伸。</summary>
    public static Rect Selection(Rect target, string lead, string trail, string width)
    {
        var a = Animate(lead, target.center.x, Lead);
        var b = Animate(trail, target.center.x, Navigation);
        var w = Animate(width, target.width, Navigation);
        if (Reduced)
        {
            return target;
        }

        w += Mathf.Min(w * 0.38f, Mathf.Abs(a - b) * 0.66f);
        return new Rect((a + b - w) / 2, target.y, w, target.height);
    }

    /// <summary>小标题、封面、标志沿同一条二次曲线往返。限制上拱高度，避免扫进顶栏。允许 t 略超出端点。</summary>
    public static Vector2 Arc(Vector2 from, Vector2 to, float t)
    {
        var gap = from - to;
        var bow = new Vector2(gap.y * 0.15f, -Mathf.Min(Mathf.Abs(gap.x) * 0.15f, Mathf.Abs(gap.y) * 0.20f));
        return Vector2.LerpUnclamped(from, to, t) + (4 * t * (1 - t) * bow);
    }

    // ---------- 按时间走的一段（换页进场） ----------

    private static readonly Dictionary<string, float> Starts = new();
    private static float _now;
    private static int _nowFrame = -1;

    /// <summary>
    /// 界面动画的时钟（秒）：每帧最多走 1/30 秒。第一次画某一页、换场景这类重活卡住的那一帧过后接着走，
    /// 动画不会一下跳过一大截。
    /// </summary>
    public static float Now
    {
        get
        {
            var frame = Time.frameCount;
            if (frame != _nowFrame)
            {
                _nowFrame = frame;
                _now += FrameSeconds;
            }

            return _now;
        }
    }

    /// <summary>从现在开始重新走 id 这一段（换页时）。</summary>
    public static void Restart(string id) => Starts[id] = Now;

    /// <summary>id 这一段走了多少（0–1，按 <see cref="Now"/> 线性走 seconds 秒）；没开始过的算走完。要缓动时再套 <see cref="SpringEase(float, float)"/>。</summary>
    public static float Progress(string id, float seconds) =>
        Starts.TryGetValue(id, out var at) ? Mathf.Clamp01((Now - at) / Mathf.Max(0.001f, seconds)) : 1;

    // ---------- 状态 ----------

    public static float Velocity(string id) => Tracks.TryGetValue(id, out var track) ? track.Velocity : 0;

    /// <summary>手势结束时传入对应坐标系的速度，下一帧弹簧从松手处继续。</summary>
    public static void Set(string id, float value, float velocity = 0)
    {
        var t = Get(id, value, out _);
        t.Value = value;
        t.Velocity = velocity;
    }

    /// <summary>忘掉一个动画值：下次用到时直接等于目标，不从旧值动过去（后台预排页面以后，导航选中条不该从预排的页滑回来）。</summary>
    public static void Forget(string id) => Tracks.Remove(id);

    /// <summary>忘掉名字不以 keep 里任何一个开头的动画值（后台预排完设置窗口各页后用：留下的选中条、色晕不该在第一次打开时从预排的页动回来）。</summary>
    public static void ForgetAllExcept(params string[] keep)
    {
        foreach (var key in Tracks.Keys)
        {
            if (!System.Array.Exists(keep, k => key.StartsWith(k, System.StringComparison.Ordinal)))
            {
                Stale.Add(key);
            }
        }

        foreach (var key in Stale)
        {
            Tracks.Remove(key);
        }

        Stale.Clear();
    }

    private static Track Get(string id, float initial, out float dt)
    {
        var frame = Time.frameCount;
        if (!Tracks.TryGetValue(id, out var t))
        {
            if (Tracks.Count >= 4096)
            {
                Prune(frame);
            }

            t = new Track { Value = initial, Frame = frame };
            Tracks[id] = t;
            dt = 0;
            return t;
        }

        // 一帧最多走 1/30 秒：卡顿或很久没画（换到别的页）回来时不会一下跳完
        dt = frame == t.Frame ? 0 : FrameSeconds;
        t.Frame = frame;
        return t;
    }

    private static readonly List<string> Stale = new();

    /// <summary>动画值太多时清掉 600 帧（约 10 秒）没用过的：名字按内容拼的动画值（列表行、回放局）只增不减，开得久了会越积越多（2026-12-14 验收）。</summary>
    private static void Prune(int frame)
    {
        foreach (var pair in Tracks)
        {
            if (frame - pair.Value.Frame > 600)
            {
                Stale.Add(pair.Key);
            }
        }

        foreach (var key in Stale)
        {
            Tracks.Remove(key);
        }

        Stale.Clear();
    }

    private sealed class Track
    {
        public float Value;
        public float Velocity;
        public int Frame;
    }
}
