using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 进游戏时右上角的加载提示（2026-12-09 用户：开局在右上角弹一个小提示说 Mod 正在加载，进游戏就预加载，
/// 加载完成后提示加载已完成，然后收回）。起因：面板第一次绘制要做的一次性工作（字体资源、纹理）原来落在第一次进关卡的开头，
/// 帧记录里那一帧画面板用了 1.5 秒，画面卡住、音乐照放。预加载做什么见 <see cref="Overlay"/> 的 WarmPanel。
/// 2026-12-14 外观升级（照示意页第二版第 5 节）：深色玻璃底，左边标志的四根竖条加载时按节奏跳动、完成时落成标志的高度，
/// 后面弹出一个对勾；底边一道七色进度线，加载时慢慢往前填，完成时填满淡出。完成后停 <see cref="Hold"/> 秒再滑出屏幕。
/// </summary>
internal static class StartupToast
{
    private const float Hold = 1.5f;
    private const float Slide = 0.25f;

    private static float _shownAt = -1;
    private static float _doneAt = -1;

    /// <summary>提示已经滑进来停稳（出现 0.3 秒后）：预加载里卡一下的那步等它，先让玩家看到「正在加载」。</summary>
    public static bool Settled => _shownAt >= 0 && Time.unscaledTime - _shownAt > 0.3f;

    /// <summary>提示已经收回，之后不再画。</summary>
    public static bool Finished => _doneAt >= 0 && Time.unscaledTime - _doneAt > Hold + Slide;

    /// <summary>预加载做完了：换成「加载完成」，停一会儿后收回。</summary>
    public static void Done()
    {
        if (_doneAt < 0)
        {
            _doneAt = Time.unscaledTime;
        }
    }

    /// <summary>在 OnGUI 里每次调用，只在 Repaint 时画。</summary>
    public static void Draw()
    {
        if (!WindowSkin.Repaint || Finished)
        {
            return;
        }

        var now = Time.unscaledTime;
        if (_shownAt < 0)
        {
            _shownAt = now;
        }

        var done = _doneAt >= 0;
        var enter = Mathf.Clamp01((now - _shownAt) / Slide);
        var leave = done ? Mathf.Clamp01((now - _doneAt - Hold) / Slide) : 0;
        var shown = Ease(enter) * (1 - Ease(leave));
        if (shown <= 0)
        {
            return;
        }

        var k = Mathf.Max(0.75f, Screen.height / 1080f);
        const int size = 16; // 1080p 的字号，按 k 放大画（ScaledLabel）
        var text = done ? Lang.T("全节奏提示加载完成") : Lang.T("全节奏提示正在加载");
        var eq = 22 * k;
        var padX = 16 * k;
        var gap = 12 * k;
        var check = done ? 22 * k : 0;
        var w = padX + eq + gap + WindowSkin.ScaledMeasure(text, size, k).x + check + padX;
        var h = 46 * k;
        var margin = 16 * k;
        // 从右边滑进来，收回时滑回右边
        var x = Screen.width - margin - w + Motion.Move((1 - shown) * (w + margin));
        var r = new Rect(x, margin, w, h);

        var alpha = WindowSkin.Alpha;
        WindowSkin.Alpha = shown;
        try
        {
            WindowSkin.Fill(r, WindowSkin.With(WindowSkin.Base, 0.92f), 12 * k);
            WindowSkin.Stroke(r, WindowSkin.With(Color.white, 0.08f), 1, 12 * k);

            // 四根竖条：加载时按节奏跳，完成后 0.3 秒内落成标志的高度
            var settle = done ? Ease(Mathf.Clamp01((now - _doneAt) / 0.3f)) : 0;
            var bar = eq / 5.2f;
            var barGap = (eq - (bar * 4)) / 3;
            var bottom = r.center.y + (9 * k);
            for (var i = 0; i < 4; i++)
            {
                var jump = 0.35f + (0.65f * Mathf.Abs(Mathf.Sin((now * 5.2f) + (i * 1.1f))));
                var bh = Mathf.Lerp(jump, LogoHeights[i], settle) * 18 * k;
                WindowSkin.Fill(new Rect(r.x + padX + (i * (bar + barGap)), bottom - bh, bar, bh), LogoColors[i], bar * 0.4f);
            }

            var label = new Rect(r.x + padX + eq + gap, r.y, w - padX - eq - gap - padX - check, h);
            WindowSkin.ScaledLabel(label, text, size, WindowSkin.Text, k);
            if (done)
            {
                var pop = Motion.Reduced ? 1 : Motion.SpringEase((now - _doneAt) / Motion.Toggle.Duration, Motion.Toggle);
                var savedAlpha = WindowSkin.Alpha;
                WindowSkin.Alpha = shown * pop;
                WindowSkin.Icon(new Vector2(r.xMax - padX - (9 * k), r.center.y), 18 * k * pop, "check", WindowSkin.Ok);
                WindowSkin.Alpha = savedAlpha;
            }

            // 底边七色进度线：加载时按时间慢慢逼近 85%，完成时填满、淡出
            var fill = done ? 1 : 0.85f * (1 - Mathf.Exp(-(now - _shownAt) * 0.9f));
            var line = new Rect(r.x + (12 * k), r.yMax - (3 * k), (r.width - (24 * k)) * fill, 2 * k);
            WindowSkin.Alpha = shown * (1 - settle);
            Spectrum(line, r.width - (24 * k));
        }
        finally
        {
            WindowSkin.Alpha = alpha;
        }
    }

    private static readonly float[] LogoHeights = { 0.5f, 0.82f, 1f, 0.64f };
    private static readonly Color[] LogoColors = { WindowSkin.Accent, WindowSkin.Blue, WindowSkin.Accent, WindowSkin.Purple };
    private static readonly Color[] SpectrumColors =
        { WindowSkin.Accent, WindowSkin.Blue, WindowSkin.Purple, WindowSkin.Ok, WindowSkin.Gold, WindowSkin.Teal, WindowSkin.Rose };

    /// <summary>七色线：full 是整条的长度，七种颜色按整条分段，r 只画出前面填到的部分。</summary>
    private static void Spectrum(Rect r, float full)
    {
        var seg = full / SpectrumColors.Length;
        for (var i = 0; i < SpectrumColors.Length; i++)
        {
            var from = r.x + (i * seg);
            var to = Mathf.Min(r.xMax, from + seg);
            if (to > from)
            {
                WindowSkin.Fill(new Rect(from, r.y, to - from + 0.5f, r.height), SpectrumColors[i]);
            }
        }
    }

    private static float Ease(float t) => Motion.SpringEase(t);
}
