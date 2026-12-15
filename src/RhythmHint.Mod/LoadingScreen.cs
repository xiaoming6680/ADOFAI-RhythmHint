using System;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// Mod 统一的加载界面（2026-12-14 用户：所有过渡的地方都套用 Mod 专属的加载界面，专门做一个加载界面）。
/// 原来只有回放有一段金色色带的过渡（ReplayHud.Cover），抽出来给回放、手序编辑器这些要载入关卡、换场景的地方共用。
/// <list type="bullet">
/// <item>盖上：七色色带（同引导动画的幕布）依次领着深色幕布从左往右扫过整个屏幕；盖满以后调用方才去载入（<see cref="Covered"/>），
/// 游戏自己的擦黑、换场景、面板滑进来都在幕布后面</item>
/// <item>幕布上：这一类颜色的一团柔光；标志四根竖条依次长出、载入时按节奏起伏；小标题从左边滑进来，标题从一道裁剪线下面升上来，
/// 说明淡入；加载条从中间往两边画出轨道，按调用方报的进度平滑地往前填，填过的部分有一道光扫过</item>
/// <item>揭开：调用方报准备好（<see cref="Status.Ready"/>）、盖够 <see cref="MinCover"/> 秒、画面连续 <see cref="SettleFrames"/> 帧不卡以后，
/// 文字缩小淡出，幕布往右扫走、色带跟在后面</item>
/// </list>
/// 通用页「界面动效：精简」时只淡入淡出整块幕布。动画时间每帧最多走 <see cref="MaxStep"/>（载入卡住的那一帧过后接着走，不跳一大截）。
/// 画在一个占满屏幕的 GUI.Window 里（<see cref="LoadingLayer"/>）：盖得住同样是窗口的手序编辑器；盖着时 Overlay 的挡板盖满屏幕，F8 不开设置窗口。
/// </summary>
internal static class LoadingScreen
{
    /// <summary>调用方每帧报的载入进度：Progress 是加载条该填到哪（0–1，按阶段给），Ready 表示载入完成、可以揭开。</summary>
    public readonly record struct Status(float Progress, bool Ready);

    private const int WindowId = 0x52484C44; // "RHLD"
    private const float Sweep = 0.42f;      // 幕布扫过屏幕用的时间
    private const float Lag = 0.012f;       // 七条色带依次落后的时间（盖上时色带在前、幕布在后，揭开时反过来）
    private const float FadeTime = 0.22f;   // 精简动效：整块幕布淡入淡出用的时间
    private const float ContentOut = 0.16f; // 揭开前文字淡出用的时间
    private const float MinCover = 0.9f;    // 最少盖多久：当场就能完成的载入，文字也要看得清
    private const float MaxStep = 1f / 30f;
    private const int SettleFrames = 8;     // 揭开前要连续这么多帧不卡（每帧不到 1/30 秒）
    private const float SettleMax = 0.3f;   // 准备好后最多再等这么久（电脑本来就慢时不一直等）

    private static readonly Color Ink = new(14 / 255f, 15 / 255f, 18 / 255f, 1f);
    private static readonly Color[] Spectrum = { Accent, Blue, Purple, Ok, Gold, Teal, Rose };

    private static Func<Status>? _status;
    private static bool _active;
    private static bool _failed;
    private static float _clock;            // 盖上以来动画走过的时间
    private static float _outClock = -1;    // 揭开以来动画走过的时间；-1 还没揭
    private static int _clockFrame = -1;
    private static float _fill;             // 加载条显示到哪（平滑追着进度走）
    private static float _fillVelocity;
    private static int _smooth;             // 连续几帧没卡
    private static float _readySince = -1;  // 报准备好的时刻（真实时间）
    private static float _started;
    private static int _hitches;
    private static Color _hue = Accent;
    private static string _kicker = string.Empty;
    private static string _title = string.Empty;
    private static string _note = string.Empty;
    private static string _detail = string.Empty;

    /// <summary>加载界面正在画（盖上、盖着或揭开中）。</summary>
    public static bool Active => _active;

    internal static bool Revealing => _active && _outClock >= (Motion.Reduced ? 0 : ContentOut);

    /// <summary>揭幕前加载文字先淡出，这段时间后面的页面仍被完全遮住。</summary>
    internal static float RevealDelay => _active && _outClock >= 0 && !Motion.Reduced ? Mathf.Max(0, ContentOut - _outClock) : 0;

    /// <summary>幕布已经盖满（或没在盖、出过错）：调用方可以载入关卡、换场景了。</summary>
    public static bool Covered => !_active || _failed || (_outClock < 0 && _clock >= InTime);

    private static float InTime => Motion.Reduced ? FadeTime : Sweep + (Spectrum.Length * Lag);

    /// <summary>
    /// 开始盖上。hue：这一类的颜色（小标题前的圆点、柔光、加载条）；kicker：小标题（如「回放」）；title：大标题（曲名）；
    /// note、detail：标题下面一行的说明和灰色补充（可为空）。status：每帧报进度，报准备好后揭开。
    /// 还没揭开时又开始一次（换了一局）：只换文字和进度，不重扫，返回 true（已经盖满时调用方马上动手）。
    /// </summary>
    public static bool Begin(Color hue, string kicker, string title, string note, string detail, Func<Status> status)
    {
        _hue = hue;
        _kicker = kicker;
        _title = title;
        _note = note;
        _detail = detail;
        _status = status;
        if (_failed)
        {
            // 出过错（之后不再画）：不再激活，直接当作已盖满，调用方照常载入；否则 _active 一直为真，
            // Overlay 的全屏挡板一直盖着、打开设置的快捷键也一直不响应（2026-12-14 验收）
            _active = false;
            return true;
        }

        var covered = _active && _outClock < 0 && _clock >= InTime;
        _outClock = -1;
        _readySince = -1;
        if (covered)
        {
            return true;
        }

        _active = true;
        _clock = 0;
        _fill = 0;
        _fillVelocity = 0;
        _smooth = 0;
        _clockFrame = Time.frameCount; // 这一帧（点按钮、读文件的这一帧）不算进动画，下一帧才开始走
        _started = Time.unscaledTime;
        _hitches = 0;
        return false;
    }

    /// <summary>由 <see cref="LoadingLayer"/> 每个 GUI 事件调用。</summary>
    internal static void Draw()
    {
        if (!_active || _failed)
        {
            return;
        }

        if (_clockFrame != Time.frameCount)
        {
            _clockFrame = Time.frameCount;
            Advance();
            if (!_active)
            {
                return;
            }
        }

        var scale = ScreenScale;
        var size = new Vector2(Screen.width / scale, Screen.height / scale);
        var saved = GUI.matrix;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
        try
        {
            GUI.Window(WindowId, new Rect(0, 0, size.x, size.y), _ => Contents(size), GUIContent.none, GUIStyle.none);
            GUI.BringWindowToFront(WindowId);
        }
        finally
        {
            GUI.matrix = saved;
        }
    }

    private static void Contents(Vector2 size)
    {
        var savedAlpha = Alpha;
        try
        {
            Ensure();
            Alpha = 1;
            Paint(new Rect(0, 0, size.x, size.y));
        }
        catch (Exception ex) when (ex is not ExitGUIException)
        {
            _failed = true;
            _active = false;
            Main.Mod.Logger.Error($"加载界面出错（之后不再画）：{ex}");
        }
        finally
        {
            Alpha = savedAlpha;
        }
    }

    /// <summary>每帧走一次：动画时间、加载条、要不要揭开、揭完清掉；超过 50 毫秒的帧记日志（最多 20 条）。</summary>
    private static void Advance()
    {
        var real = Time.unscaledDeltaTime;
        var dt = Mathf.Min(real, MaxStep);
        _smooth = real < MaxStep * 1.05f ? _smooth + 1 : 0;
        var status = SafeStatus();
        if (real > 0.05f && _hitches < 20)
        {
            _hitches++;
            Main.Mod.Logger.Log($"加载界面：一帧 {real * 1000:F0} 毫秒（{(_outClock >= 0 ? "揭开中" : _clock < InTime ? "盖上中" : status.Ready ? "等画面稳定" : $"载入中，进度 {status.Progress:0.00}")}）");
        }

        if (_outClock >= 0)
        {
            _outClock += dt;
            if (_outClock > OutTime)
            {
                _active = false;
                _status = null;
                Main.Mod.Logger.Log($"加载界面：共 {Time.unscaledTime - _started:0.00} 秒，其中 {_hitches} 帧超过 50 毫秒");
            }

            return;
        }

        _clock += dt;
        var target = status.Ready ? 1f : Mathf.Clamp(status.Progress, 0, 0.95f);
        var fillSpring = status.Ready ? Motion.Feedback : Motion.Panel;
        fillSpring.Approach(ref _fill, ref _fillVelocity, target, dt);
        if (!status.Ready || _clock < InTime)
        {
            _readySince = -1;
            return;
        }

        if (_readySince < 0)
        {
            _readySince = Time.unscaledTime;
        }

        var settled = _smooth >= SettleFrames || Time.unscaledTime - _readySince > SettleMax;
        if (_clock >= MinCover && settled && _fill >= 0.99f)
        {
            _outClock = 0;
        }
    }

    private static float OutTime => Motion.Reduced ? FadeTime : ContentOut + Sweep + (Spectrum.Length * Lag);

    /// <summary>读调用方的进度；它出错时当作准备好（不把玩家关在幕布后面）。</summary>
    private static Status SafeStatus()
    {
        try
        {
            return _status?.Invoke() ?? new Status(1, true);
        }
        catch (Exception ex)
        {
            Main.Mod.Logger.Warning($"加载界面：读进度出错，直接揭开：{ex.Message}");
            _status = null;
            return new Status(1, true);
        }
    }

    // ---------- 画 ----------

    private static void Paint(Rect area)
    {
        float contentAlpha;
        if (Motion.Reduced)
        {
            var a = _outClock < 0 ? Motion.SpringEase(_clock / FadeTime) : 1 - Motion.SpringEase(_outClock / FadeTime);
            Alpha = a;
            Fill(area, Ink);
            contentAlpha = a;
        }
        else if (_outClock < 0)
        {
            // 盖上：色带依次在前，幕布最后跟上；两者的右边从屏幕左边扫到右边
            for (var k = 0; k < Spectrum.Length; k++)
            {
                Band(area, 0, Motion.SpringEase((_clock - (k * Lag)) / Sweep), Spectrum[k]);
            }

            Band(area, 0, Motion.SpringEase((_clock - (Spectrum.Length * Lag)) / Sweep), Ink);
            contentAlpha = 1;
        }
        else
        {
            // 揭开：文字先淡出；幕布先走，色带倒着依次跟在后面，两者的左边扫到屏幕右边
            var wipe = _outClock - ContentOut;
            var n = Spectrum.Length;
            for (var k = 0; k < n; k++)
            {
                Band(area, Motion.SpringEase((wipe - ((n - k) * Lag)) / Sweep), 1, Spectrum[k]);
            }

            Band(area, Motion.SpringEase(wipe / Sweep), 1, Ink);
            contentAlpha = 1 - Motion.SpringEase(_outClock / ContentOut);
        }

        if (contentAlpha > 0.001f)
        {
            Content(area, contentAlpha);
        }

        Alpha = 1;
    }

    /// <summary>屏幕上从 from 到 to（占宽度的比例）的一段竖条。</summary>
    private static void Band(Rect area, float from, float to, Color color)
    {
        if (to - from > 0.0005f)
        {
            Fill(new Rect(area.x + (area.width * from), area.y, area.width * (to - from), area.height), color);
        }
    }

    /// <summary>
    /// 幕布上的东西，以屏幕中心排：柔光、标志、小标题、标题、说明、加载条。t 从幕布快盖满时（0.2 秒）算起，每样东西用不同的方式出来，
    /// 不全是往上浮。揭开前整体缩小一点、淡出。
    /// </summary>
    private static void Content(Rect area, float fade)
    {
        var reduced = Motion.Reduced;
        var t = _clock - (reduced ? 0 : 0.2f);
        var width = Mathf.Min(area.width - 160, 620f);
        var cx = area.center.x;
        var top = area.center.y - 96;
        var x = cx - (width / 2);

        // 揭开前：以中心为轴缩小到 0.97
        var shrink = _outClock >= 0 && !reduced ? 1 - (0.03f * Motion.SpringEase(_outClock / ContentOut)) : 1;
        var saved = GUI.matrix;
        if (shrink < 1)
        {
            var pivot = new Vector3(cx, area.center.y, 0);
            GUI.matrix = saved * Matrix4x4.Translate(pivot) * Matrix4x4.Scale(new Vector3(shrink, shrink, 1)) * Matrix4x4.Translate(-pivot);
        }

        try
        {
            // 柔光：这一类的颜色，慢慢亮起来、轻轻呼吸
            var breath = 0.85f + (0.15f * Mathf.Sin(Time.unscaledTime * 1.6f));
            Alpha = fade * Seg(t, 0, 0.6f) * breath;
            Glow(new Rect(cx - 520, area.center.y - 420, 1040, 840), With(_hue, 0.16f));
            Glow(new Rect(cx - 60, area.center.y - 60, 440, 360), With(Purple, 0.06f));

            // 标志：四根竖条从底线依次长出（略冲过头再回来），之后按节奏起伏
            Logo(new Rect(cx - 26, top, 52, 46), t, fade);

            // 小标题：圆点 + 字，从左边滑进来
            var k = Motion.SpringEase(Seg(t, 0.12f, 0.5f));
            Alpha = fade * k;
            var kickerY = top + 76;
            var slide = reduced ? 0 : (1 - k) * -18;
            var kickerW = Measure(_kicker, 15, Face.Body, true).x + 16;
            var kx = cx - (kickerW / 2) + slide;
            Circle(new Vector2(kx + 4, kickerY), 4, _hue);
            Label(new Rect(kx + 16, kickerY - 12, kickerW, 24), _kicker, 15, Text2, Face.Body, true);

            // 标题从中心展开，与下方进度线同向，长标题缩小字号放下
            var titleSize = 38;
            var titleW = Measure(_title, titleSize, Face.Display, true).x;
            if (titleW > width)
            {
                titleSize = Mathf.Max(20, Mathf.FloorToInt(titleSize * width / titleW));
            }

            var reveal = reduced ? 1 : Motion.SpringEase(Seg(t, 0.16f, 0.62f));
            Alpha = fade * (reduced ? Seg(t, 0, 0.3f) : 1);
            var titleRect = new Rect(x, kickerY + 18, width, 58);
            var half = (width / 2 + 20) * reveal;
            if (half > 0)
            {
                GUI.BeginGroup(new Rect(cx - half, titleRect.y, 2 * half, titleRect.height));
                var title = Ellipsize(_title, titleSize, width, Face.Display, true);
                Label(new Rect(half - (width / 2), 0, width, titleRect.height), title, titleSize, Text, Face.Display, true, TextAnchor.MiddleCenter);
                GUI.EndGroup();
            }

            // 说明：淡入；灰色补充跟在后面
            var noteA = Motion.SpringEase(Seg(t, 0.38f, 0.75f));
            Alpha = fade * noteA;
            var noteY = titleRect.yMax + 18;
            var noteW = _note.Length > 0 ? Measure(_note, 16).x : 0;
            var detailW = _detail.Length > 0 ? Measure(_detail, 16, Face.Mono).x : 0;
            var gap = noteW > 0 && detailW > 0 ? 14 : 0;
            var nx = cx - ((noteW + gap + detailW) / 2);
            Label(new Rect(nx, noteY - 12, noteW + 4, 24), _note, 16, Text2);
            Label(new Rect(nx + noteW + gap, noteY - 12, detailW + 4, 24), _detail, 16, Text3, Face.Mono);

            // 加载条：轨道从中间往两边画出来，填充平滑追着进度，填过的部分有一道光扫过，头上一个小亮点
            var draw = reduced ? 1 : Motion.SpringEase(Seg(t, 0.35f, 0.95f));
            Alpha = fade;
            var barW = Mathf.Min(width, 360);
            var line = new Rect(cx - (barW * draw / 2), noteY + 34, barW * draw, 3);
            if (line.width > 0.5f)
            {
                Fill(line, With(Color.white, 0.1f), 1.5f);
                var left = cx - (barW / 2);
                var filled = Mathf.Clamp(barW * _fill, 0, line.xMax - left) - Mathf.Max(0, line.x - left);
                if (filled > 0.5f)
                {
                    var fillRect = new Rect(line.x, line.y, filled, line.height);
                    Fill(fillRect, _hue, 1.5f);
                    var sweep = Mathf.Repeat(Time.unscaledTime * 0.7f, 1.4f) - 0.2f;
                    var sx = fillRect.x + (fillRect.width * sweep);
                    var shine = new Rect(Mathf.Max(fillRect.x, sx - 24), fillRect.y, Mathf.Max(0, Mathf.Min(fillRect.xMax, sx + 24) - Mathf.Max(fillRect.x, sx - 24)), fillRect.height);
                    if (shine.width > 0.5f)
                    {
                        Fill(shine, With(Color.white, 0.35f), 1.5f);
                    }

                    Glow(new Rect(fillRect.xMax - 14, fillRect.center.y - 14, 28, 28), With(_hue, 0.7f));
                }
            }
        }
        finally
        {
            GUI.matrix = saved;
        }
    }

    private static readonly float[] LogoHeights = { 0.5f, 0.82f, 1f, 0.64f };
    private static readonly Color[] LogoColors = { Accent, Blue, Accent, Purple };

    /// <summary>标志：第 i 根竖条在 0.05 × i 秒后用 0.4 秒长出来（回弹曲线），载入时按节奏轻轻起伏，揭开时停住。</summary>
    private static void Logo(Rect r, float t, float fade)
    {
        var bar = r.width / 5.2f;
        var gap = (r.width - (bar * 4)) / 3;
        var bounce = _outClock < 0 ? Motion.SpringEase(Seg(t, 0.6f, 1f)) : 0;
        for (var i = 0; i < 4; i++)
        {
            var grow = Motion.Reduced ? Seg(t, 0, 0.3f) : Motion.SpringEase(Seg(t, i * 0.05f, 0.4f + (i * 0.05f)), Motion.Toggle);
            var wave = 1 - (bounce * 0.3f * (0.5f + (0.5f * Mathf.Sin((Time.unscaledTime * 6.2f) - (i * 1.4f)))));
            var h = r.height * LogoHeights[i] * grow * wave;
            if (h <= 0.2f)
            {
                continue;
            }

            Alpha = fade * Mathf.Clamp01(grow * 3);
            Fill(new Rect(r.x + (i * (bar + gap)), r.yMax - h, bar, h), LogoColors[i], bar * 0.4f);
        }
    }

    // ---------- 曲线 ----------

    /// <summary>t 在 a–b 之间走了多少（0–1）。</summary>
    private static float Seg(float t, float a, float b) => Mathf.Clamp01((t - a) / (b - a));

}

/// <summary>
/// 加载界面单独的一层：在占满屏幕的 GUI.Window 里画（盖得住手序编辑器这类窗口），每帧提到最前面。
/// </summary>
internal sealed class LoadingLayer : MonoBehaviour
{
    private void OnGUI()
    {
        GUI.depth = 70;
        LoadingScreen.Draw();
    }
}
