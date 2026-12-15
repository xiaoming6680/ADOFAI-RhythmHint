using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>叠加层的各个部分：设置窗口里悬停一项设置时，在后方真实的画面上描出它改的是哪一块。</summary>
internal enum OverlayPart
{
    None,
    Lanes,
    Keys,
    JudgeLine,
    Judgments,
    Taiko,
    Bpm,
    Game,
}

/// <summary>
/// 设置窗口指着的叠加层部分（2026-12-09 设置窗口改版：窗口里不再画后方已经看得到的预览，改成悬停时描出后方的真实部件）。
/// 设置窗口每帧写 <see cref="Target"/>，叠加层画完以后调 <see cref="Draw"/> 在那一块外面描一圈呼吸的边框、写上名字。
/// 向导的速度、偏移两步让面板一直闪（<see cref="Steady"/>）。
/// </summary>
internal static class SettingsPointer
{
    public static OverlayPart Target { get; set; }

    /// <summary>向导里一直描着（不用悬停）。</summary>
    public static bool Steady { get; set; }

    public static Color Color { get; set; } = Accent;

    public static void Draw(OverlayLayout l, Settings s, RhythmHint.Core.ScreenMargins freed)
    {
        var shown = Motion.Animate("pointer:shown", Target != OverlayPart.None ? 1 : 0, Motion.Feedback);
        if (shown <= 0.01f || Target == OverlayPart.None || !Repaint)
        {
            return;
        }

        var (rect, name) = Target switch
        {
            OverlayPart.Lanes => (new Rect(l.PanelX, l.PanelY, l.PanelWidth, l.PanelHeight), Lang.T("下落面板")),
            OverlayPart.Keys => (KeysRect(l), Lang.T("按键框")),
            OverlayPart.JudgeLine => (HitBand(l, Mathf.Max(28, 36 * l.Scale)), Lang.T("判定线")),
            OverlayPart.Judgments => (l.Upward // 从下往上时判定小字在判定处下方
                ? new Rect(l.PanelX, l.KeysBottom + (8 * l.Scale), l.PanelWidth, 62 * l.Scale)
                : new Rect(l.PanelX, l.JudgeTop - (70 * l.Scale), l.PanelWidth, 62 * l.Scale), Lang.T("判定提示")),
            OverlayPart.Taiko => (new Rect(0, l.BarY, Screen.width, l.StripHeight), Lang.T("太鼓条")),
            OverlayPart.Bpm => (new Rect(l.BoxX, l.BoxY, l.PanelWidth, l.RowHeight), Lang.T("BPM 与剩余时间")),
            _ => (GameArea(l, s, freed), Lang.T("游戏画面")),
        };
        if (rect.width < 4 || rect.height < 4)
        {
            return;
        }

        var saved = Alpha;
        Alpha = shown;
        try
        {
            var inset = new Rect(rect.x + 3, rect.y + 3, rect.width - 6, rect.height - 6);
            var breath = 0.5f + (0.5f * Mathf.Sin(Time.unscaledTime * (Steady ? 4f : 6f)));
            Fill(inset, With(Color, 0.06f + (0.05f * breath)), 8);
            Stroke(inset, With(Color, 0.65f + (0.35f * breath)), 3, 8);
            // 字按 14 号排、跟着面板缩放放大画（原来直接要 14 × 缩放的字号，被归回 15，4K 屏上很小，2026-12-14 验收）
            var k = Mathf.Max(1, OverlayLayout.ScaleOf(s));
            var w = ScaledMeasure(name, 14, k, true).x + (22 * k);
            var tag = new Rect(inset.x + 10, inset.y + 10, w, (14 + 14) * k);
            Fill(tag, Color, 7 * k);
            ScaledLabel(tag, name, 14, Ink, k, true, TextAnchor.MiddleCenter);
        }
        finally
        {
            Alpha = saved;
        }
    }

    /// <summary>
    /// 按键框：判定处那一排接收器、判定圈（横条样式连同下面的键名），判定线位置往上抬时跟着走，下面的空面板不算。
    /// </summary>
    private static Rect KeysRect(OverlayLayout l)
    {
        var top = l.JudgeTop - (8 * l.Scale);
        return new Rect(l.PanelX, top, l.PanelWidth, l.KeysBottom + (6 * l.Scale) - top);
    }

    /// <summary>以音符到点的位置（<see cref="OverlayLayout.HitY"/>）为中线、上下各 half 高的一条，横贯面板。</summary>
    private static Rect HitBand(OverlayLayout l, float half) => new(l.PanelX, l.HitY - half, l.PanelWidth, half * 2);

    /// <summary>游戏画面让出面板以后剩下的区域（面板放中间时就是整个屏幕）。</summary>
    private static Rect GameArea(OverlayLayout l, Settings s, RhythmHint.Core.ScreenMargins freed)
    {
        if (freed != default)
        {
            return Rect.MinMaxRect((float)freed.Left, (float)freed.Top, Screen.width - (float)freed.Right, Screen.height - (float)freed.Bottom);
        }

        var lanes = s.ShowLanes && !s.LanesInCenter ? l.PanelWidth : 0;
        var x = l.LanesRight ? 0 : lanes;
        var y = l.TaikoBottom ? 0 : l.TopHeight;
        return new Rect(x, y, Screen.width - lanes, Screen.height - l.TopHeight);
    }
}
