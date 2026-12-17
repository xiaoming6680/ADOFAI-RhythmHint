using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 下落面板（4、6、8 条轨道）：不透明底色、节拍线、橙色单押 / 蓝色双押 / 紫色三押和四押音符，判定处和按键框。
/// 音符有三种样式，都是重叠式（音符落进判定处的接收器、和它重合时按，判定处在 <see cref="OverlayLayout.HitY"/>）：
/// 横条（配比横条略大一圈的同形接收器，键名写在下面），圆形（和顶部太鼓条一样的球，配判定圈），
/// 箭头（配空心箭头接收器，方向见 <see cref="ArrowShape"/>）。
/// </summary>
internal static partial class LaneView
{
    private const float BaseSpeed = 1100f;
    internal const float FlashSeconds = 0.18f; // 命中闪光多久淡完（面板按不缩放的游戏时间，编辑器按谱面时间）

    // 圆形样式的尺寸（1080p、4K 时的像素）：轨道宽 68，判定圈比球大一圈，和太鼓条一样；6K、8K 轨道窄，按 OverlayLayout.Unit 缩。
    // 判定圈离面板底边多高在 Core 的 JudgeLinePosition（跟着设置里的判定线位置往上抬）
    internal const float BallRadius = 25f;
    private const float JudgeRadius = JudgeLinePosition.CircleRadius;
    private const float BallRim = 3f;
    private const float HoldBreath = 6f;      // 圆形长按按住时光晕一呼一吸的角速度（约 1 次/秒），不用横条那种快闪

    // 箭头样式的尺寸（1080p、4K 时的像素，纹理边长；箭头本身占约 0.87 倍）：接收器的箭头和判定圈一样宽（中心位置同圆形），
    // 音符小一圈，能整个落进接收器的轮廓里。2026-12-09 照参考皮肤加大：箭头约占轨道宽的八成，接收器比音符大一成
    internal const float ArrowSize = 60f;
    private const float ReceptorSize = 66f;
    private const float ArrowRim = 3f;
    private const float ReceptorRim = 3f;
    private const float ArrowHoldRadius = 19f; // 箭头长按身体的半宽，约为箭头宽的七成（同参考皮肤），看得出是拖在箭头后面

    private static readonly Color ReceptorFill = new(0.16f, 0.16f, 0.18f);
    private static readonly Color ReceptorFillLit = new(0.3f, 0.3f, 0.34f);
    private static readonly Color ReceptorEdge = new(0.5f, 0.5f, 0.55f);

    // 判定小字（1080p 像素）：字号、离判定线（圆形是判定圈上沿）多高、出来后往上飘多少
    private const float JudgmentSize = 15f;
    private const float JudgmentGap = 16f;
    private const float JudgmentRise = 10f;

    private static readonly Color JudgeLine = new(0.28f, 0.28f, 0.32f);

    private static (int Height, float Scale, string Language, string Four, string Six, string Eight)? _warmed;

    /// <summary>
    /// 先把按键框键名要用的字形排进字体贴图（2026-11-22 用户：第一次用 6K、8K 时面板进场会卡一下）。
    /// 键名字号跟着轨道宽变：6K、8K 比 4K 小，换键数的过渡途中还会经过一串中间字号；第一次画到某个字号时字体要临时排字形、重建贴图。
    /// 这里把三套键位在可能用到的字号都先排好，判定小字也一起排。屏幕大小、缩放、键位、界面语言变了再排一次。
    /// 只能在 OnGUI 里调用（要读 GUI.skin 的字体）。
    /// </summary>
    public static void Prewarm(Settings s)
    {
        var scale = OverlayLayout.ScaleOf(s);
        var state = (Screen.height, scale, Lang.Current, s.KeyLabelsFor(4), s.KeyLabelsFor(6), s.KeyLabelsFor(8));
        if (_warmed == state) return;
        var text = string.Empty;
        foreach (var keys in KeyLayout.Modes)
        {
            foreach (var key in KeyBindings.Split(s.KeyLabelsFor(keys), keys))
            {
                text += KeyBindings.Display(key);
            }
        }

        var judgments = GameJudgments.AllTexts(); // 判定小字跟界面语言走，换了语言也要再排
        var font = GUI.skin.label.font ? GUI.skin.label.font : GUI.skin.font;
        if (!font || !font.dynamic)
        {
            return;
        }

        _warmed = state;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // 轨道最窄：8 条挤在 4K 的宽度里（4K 换 8K 刚开始）；最宽：4 条撑满 8K 的宽度（8K 换 4K 刚开始）
        var narrow = OverlayLayout.LaneBase(4) * 4 / 8 / OverlayLayout.LaneBase(4);
        var wide = OverlayLayout.LaneBase(8) * 8 / 4 / OverlayLayout.LaneBase(4);
        // 键名 1080p、4K 时的字号：横条接收器下面 14、箭头接收器里 15、圆形判定圈里 20，都按轨道宽缩
        var from = Mathf.Max(1, Mathf.FloorToInt(OverlayLayout.BarLabelSize * narrow * scale));
        var to = Mathf.CeilToInt(20 * wide * scale);
        for (var size = from; size <= to; size++)
        {
            font.RequestCharactersInTexture(text, size, FontStyle.Bold);
        }

        font.RequestCharactersInTexture(judgments, Mathf.RoundToInt(JudgmentSize * scale), FontStyle.Bold);
        Main.Mod.Logger.Log($"下落面板：先排好键名 {from}–{to} 号字和判定文字的字形（{watch.ElapsedMilliseconds} 毫秒）");
    }

    public static void Draw(OverlayFrame f, OverlayLayout l, Settings s, LaneScene.Pass pass = default)
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Lanes);
#endif
        var panel = new Rect(l.PanelX, l.PanelY, l.PanelWidth, l.PanelHeight);
        if (pass.Mode == LaneLayers.Overlay)
        {
            Painter.Rect(panel, Painter.PanelColor.WithAlpha(Mathf.Clamp01(s.PanelOpacity)));
        }

        GUI.BeginGroup(panel);
        var alpha = Painter.Alpha;
        try
        {
            if (LaneLayers.InScene(pass.Mode)) DrawMargins(f, l, s, pass.Covered);
            Painter.Alpha = alpha * PanelMotion.ContentAlpha; // 换键数时轨道里的东西从淡到实（面板底色不跟着淡）
            DrawInside(f, l, s, field: !LaneLayers.InScene(pass.Mode), hud: true, mask: pass.Occlusion);
        }
        finally
        {
            Painter.Alpha = alpha;
            // 画到一半出错时也要关上裁剪组，否则后面画的东西（设置窗口）都被裁进这块面板里
            GUI.EndGroup();
        }
    }

    /// <summary>从当前判定线到音符进入侧的时间。两股音符在切换方向时分别裁剪。</summary>
    private static double LookAhead(OverlayLayout l, float hitY, float speed) =>
        ((speed < 0 ? l.PanelHeight - hitY : hitY) + Mathf.Max(40 * l.Scale, 34 * l.Sizing.VerticalUnit)) / Mathf.Abs(speed);

    /// <summary>音符到达的位置（面板内的 y）：横条、箭头是接收器中心，圆形是判定圈圆心（<see cref="OverlayLayout.HitY"/>）。</summary>
    private static float HitY(OverlayLayout l) => l.HitY - l.PanelY;

    /// <summary>下落速度（像素每秒）。</summary>
    private static float Speed(OverlayLayout l, Settings s) => BaseSpeed * Mathf.Max(0.2f, s.LaneSpeed) * l.Scale;

    // 前景同时画轨道和判定区。后置时相机画轨道，OnGUI 补画幅之外的区域，再画判定区、文字和遮挡描边。
    private static void DrawInside(OverlayFrame f, OverlayLayout l, Settings s, bool field, bool hud, LaneOcclusion? mask = null)
    {
        var hitY = HitY(l);
        var speed = Speed(l, s);
        var holds = f.ActiveHolds();
        if (field)
        {
            DrawDividers(new Rect(0, 0, l.PanelWidth, l.PanelHeight), l.Keys, 2 * l.Scale, s.LaneDividerOpacity);
        }

        // 判定线只有一条，按键框、命中光、回放和判定标记都跟着它移动。
        var alpha = Painter.Alpha;
        DrawBehind(f, l, s, holds, hitY, speed, alpha, l.Flow.Down, field, hud);
        DrawBehind(f, l, s, holds, hitY, -speed, alpha, l.Flow.Up, field, hud);
        if (hud)
        {
            // 后置时接收器的底色透明，音符到达时仍能看清。
            var opacity = field ? Mathf.Clamp01(s.PanelOpacity) : 0;
            Painter.Alpha = alpha;
            HintGlow.DrawJudgment(f, l, hitY);
            var line = new Rect(l.Padding, hitY - l.Scale, l.LaneWidth * l.Keys, 2 * l.Scale);
            Painter.Rect(line, field ? JudgeLine : JudgeLine.WithAlpha(.35f));
            foreach (var skin in l.Skins)
            {
                Painter.Alpha = alpha * skin.Weight;
                if (skin.ArrowNotes) DrawReceptors(f, l, hitY, holds, opacity);
                else if (skin.BallNotes) DrawJudgeCircles(f, l, hitY, holds, opacity);
                else DrawBarReceptors(f, l, hitY, holds, opacity);
            }

            Painter.Alpha = alpha;
            for (var i = 0; i < l.Keys && i < f.KeyLabels.Length; i++)
                SkinLabel(l.Skins, l.LaneCenter(i), hitY, l.LaneWidth, l.Unit, l.Scale, l.Flow.Up, f.KeyLabels[i], opacity, l.Sizing);
        }

        DrawStream(f, l, s, holds, hitY, speed, alpha, l.Flow.Down, field, hud, mask);
        DrawStream(f, l, s, holds, hitY, -speed, alpha, l.Flow.Up, field, hud, mask);
        Painter.Alpha = alpha;
        if (!hud) return;
        if (ReplayPlayer.Active && ReplayPlayer.Analysis != null)
        {
            ReplayLaneMarks.Draw(f, l, ReplayPlayer.Analysis, hitY);
        }
        else
        {
            var gap = JudgmentGap * l.Scale;
            DrawJudgments(f, l, Mathf.Lerp(l.JudgeTop - gap, l.KeysBottom + gap, l.Flow.Up) - l.PanelY);
        }
    }

    // 三个皮肤的键名共用一份文字，位置和字号跟随外观连续变化。
    internal static void SkinLabel(SkinMix skins, float x, float y, float width, float unit, float scale, float up, string label, float opacity, LaneSizing? sizing = null)
    {
        var labelUnit = sizing?.LabelUnit ?? unit;
        var symbolUnit = Mathf.Min(labelUnit, sizing?.VerticalUnit ?? unit);
        var barSize = Mathf.RoundToInt(OverlayLayout.BarLabelSize * labelUnit);
        var size = Mathf.RoundToInt(barSize * skins.Bars + symbolUnit * (20 * skins.Balls + 15 * skins.Arrows));
        if (size < 1) return;
        var box = sizing?.BoxHeight ?? OverlayLayout.BarReceptorHeight * scale;
        var edge = box / 2 + OverlayLayout.BarLabelGap * scale + barSize * 0.7f;
        y += edge * (1 - 2 * up) * skins.Bars;
        var inner = (JudgeRadius * 1.6f * skins.Balls + ReceptorSize * 0.64f * skins.Arrows) * unit;
        var w = inner + (width - 2 * OverlayLayout.BarReceptorInset * unit) * skins.Bars;
        var h = inner * (sizing?.HeightRatio ?? 1) + barSize * 1.4f * skins.Bars;
        Painter.FitText(new Rect(x - w / 2, y - h / 2, w, h), label, size, new Color(0.85f, 0.85f, 0.9f, Mathf.Max(opacity, 0.7f)), true);
    }

    private static void DrawBehind(OverlayFrame f, OverlayLayout l, Settings s, List<ActiveHold> holds, float y,
        float speed, float alpha, float weight, bool field, bool hud)
    {
        if (weight <= 0)
        {
            return;
        }

        Painter.Alpha = alpha * weight;
        var ahead = LookAhead(l, y, speed);
        if (field) DrawBeats(f, l, y, speed, ahead, s.LaneDividerOpacity);
        ReplayLaneGhosts.DrawLaneGhosts(f, l, y, speed, ahead, shapes: field, labels: hud);
        if (field) HintGlow.DrawNearNotes(f, l, y, speed);
        if (hud && l.Skins.Bars > 0)
        {
            Painter.Alpha *= l.Skins.Bars;
            DrawFlashes(f, l, y, holds, speed < 0);
        }
    }

    private static void DrawStream(OverlayFrame f, OverlayLayout l, Settings s, List<ActiveHold> holds, float y,
        float speed, float alpha, float weight, bool field, bool hud, LaneOcclusion? mask)
    {
        if (weight <= 0)
        {
            return;
        }

        var ahead = LookAhead(l, y, speed);
        var noteAlpha = alpha * weight * Mathf.Clamp01(s.NoteOpacity);
        foreach (var skin in l.Skins)
        {
            Painter.Alpha = noteAlpha * skin.Weight;
            if (!field)
            {
                if (mask is { Count: > 0 }) DrawOutlines(f, l, skin, y, speed, ahead, holds, mask);
            }
            else if (skin.ArrowNotes)
            {
                DrawArrowHolds(l, y, holds, speed);
                DrawArrowNotes(f, l, y, speed, ahead);
            }
            else if (skin.BallNotes)
            {
                DrawBallHolds(holds, l, y, speed);
                DrawBallNotes(f, l, y, speed, ahead);
            }
            else
            {
                DrawActiveHolds(holds, l, y, speed);
                DrawNotes(f, l, y, speed, ahead);
            }
        }

        if (hud && ReplayPlayer.Active && ReplayPlayer.Analysis != null)
        {
            Painter.Alpha = alpha * weight;
            ReplayLaneGhosts.DrawLaneMarks(f, l, y, speed, ahead);
        }
    }

    /// <summary>
    /// 判定小字（2026-11-23 用户：多 K 面板上加判定提示，但不能喧宾夺主）：文字和颜色仿照游戏默认的（<see cref="GameJudgments.Text"/>），
    /// 落在按的那条轨道（多押取几条轨道的中间）判定线上方，出来后往上飘一点、很快淡掉。字小、不加底框，
    /// 只在右下垫一层很淡的暗影，压在音符上也看得清。窄轨道上字可以比轨道宽，贴边时往里挪，不出面板。
    /// </summary>
    /// <param name="baseY">字的中线（还没往上飘时）。</param>
    private static void DrawJudgments(OverlayFrame f, OverlayLayout l, float baseY)
    {
        var items = f.Judgments.Items;
        if (items.Count == 0)
        {
            return;
        }

        var now = Time.unscaledTime;
        var size = Mathf.RoundToInt(JudgmentSize * l.Scale);
        var h = size * 1.6f;
        var shadow = Mathf.Max(1, Mathf.Round(l.Scale));
        foreach (var pop in items)
        {
            var age = (float)pop.Age(now);
            var a = 1 - (age * age * age); // 先停一下再淡
            var rise = JudgmentRise * l.Scale * (1 - ((1 - age) * (1 - age)));
            var text = GameJudgments.Text(pop.Value);
            var w = Mathf.Min(l.PanelWidth, Painter.TextWidth(text, size, true) + (6 * l.Scale));
            var x = Mathf.Clamp(l.Padding + ((float)pop.Center * l.LaneWidth) - (w / 2), 0, l.PanelWidth - w);
            var r = new Rect(x, baseY + ((l.Flow.Up - l.Flow.Down) * rise) - (h / 2), w, h);
            var color = GameJudgments.Color(pop.Value);
            // 框已经按字宽量好，直接按原字号画（FitText 只用框宽的九成，会把字缩小一号）
            Painter.Text(new Rect(r.x + shadow, r.y + shadow, r.width, r.height), text, size, new Color(0, 0, 0, 0.5f * a), bold: true);
            Painter.Text(r, text, size, color.WithAlpha(color.a * 0.92f * a), bold: true);
        }
    }

    private static void DrawDividers(Rect panel, int keys, float w, float opacity)
    {
        if (opacity <= 0) return;
        var sep = new Color(0.2f, 0.2f, 0.22f, Mathf.Clamp01(opacity));
        for (var i = 0; i <= keys; i++)
        {
            // 最外侧两条贴着面板边画在里面（轨道铺满面板，居中画会有一半在面板外被裁掉）
            var x = Mathf.Clamp((i * panel.width / keys) - (w / 2), 0, panel.width - w);
            Painter.Rect(new Rect(panel.x + x, panel.y, w, panel.height), sep);
        }
    }

    private static void DrawBeats(OverlayFrame f, OverlayLayout l, float hitY, float speed, double lookAhead, float opacity)
    {
        if (opacity <= 0) return;
        var width = l.LaneWidth * l.Keys;
        for (var i = BeatGrid.FirstAtOrAfter(f.Beats, f.Now); i < f.Beats.Count; i++)
        {
            var beat = f.Beats[i];
            var dt = beat.Time - f.Now;
            if (dt > lookAhead)
            {
                break;
            }

            var y = hitY - (float)(dt * speed);
            var h = (beat.IsMeasure ? 2f : 1f) * l.Scale;
            var c = beat.IsMeasure ? new Color(0.36f, 0.36f, 0.4f) : new Color(0.2f, 0.2f, 0.23f);
            NoteSprites.Beat(new Rect(l.Padding, y - (h / 2), width, h), c, opacity);
        }
    }

    /// <summary>
    /// 接收器处的光柱（高 200 × scale）：往音符来的方向淡出（从上往下时往上，从下往上时往下）。
    /// 颜色用 <see cref="FlashBeamColor"/>（命中）或 <see cref="HoldBeamColor"/>（按住中的长按）。
    /// 下落面板和手序编辑器共用（编辑器按自己的轨道宽、unit 缩放传进来）。
    /// </summary>
    internal static void LaneBeam(bool upward, float laneX, float laneWidth, float hitY, float scale, Color c)
    {
        var h = 200 * scale;
        var r = new Rect(laneX, upward ? hitY : hitY - h, laneWidth, h);
        if (upward)
        {
            Painter.FadeDown(r, c);
        }
        else
        {
            Painter.FadeUp(r, c);
        }
    }

    /// <summary>命中光柱的颜色（接收器处最亮，flash 是剩多少）。</summary>
    internal static Color FlashBeamColor(Color c, float flash) => c.WithAlpha(0.45f * flash);

    /// <summary>按住中的长按光柱的颜色（随时间轻微脉动）。</summary>
    internal static Color HoldBeamColor(Color c, float pulse) => c.WithAlpha(0.28f + (0.12f * pulse));

    /// <summary>横条样式按住长按时的脉动（0–1，约每秒 3 次）：time 是秒，面板用不缩放的游戏时间，编辑器用谱面时间。</summary>
    internal static float HoldPulse(float time) => 0.5f + (0.5f * Mathf.Sin(time * 18f));

    /// <summary>圆形、箭头样式按住长按时光晕的一呼一吸（0–1，约每秒 1 次）。</summary>
    internal static float HoldBreathAt(float time) => 0.5f + (0.5f * Mathf.Sin(time * HoldBreath));

    /// <summary>
    /// 横条样式的光柱：命中时这条轨道从接收器往上亮一段、很快淡掉；按住中的长按一直亮着、随时间轻微脉动。
    /// 先画光柱再画接收器，接收器压在光柱上。
    /// </summary>
    private static void DrawFlashes(OverlayFrame f, OverlayLayout l, float hitY, List<ActiveHold> holds, bool upward)
    {
        foreach (var kv in f.Flash)
        {
            var a = 1f - ((Time.unscaledTime - kv.Value.Time) / FlashSeconds);
            if (a > 0)
            {
                LaneBeam(upward, l.LaneX(kv.Key), l.LaneWidth, hitY, l.Scale, FlashBeamColor(kv.Value.Color, a));
            }
        }

        var pulse = HoldPulse(Time.unscaledTime);
        foreach (var hold in holds)
        {
            LaneBeam(upward, l.LaneX(hold.Lane), l.LaneWidth, hitY, l.Scale, HoldBeamColor(Painter.NoteColor(hold.Note), pulse));
        }
    }

    /// <summary>
    /// 横条样式按住中的长按：长条下端钉在接收器中心、从上往下被逐渐吃掉，接收器里留一个发光的头（同横条音符到点时的位置），松开时自然消失。
    /// </summary>
    private static void DrawActiveHolds(List<ActiveHold> holds, OverlayLayout l, float hitY, float speed)
    {
        var pulse = HoldPulse(Time.unscaledTime);
        foreach (var h in holds)
        {
            BarActiveHold(l.BarRect(h.Lane, hitY), (float)(h.Remaining * speed), Painter.NoteColor(h.Note), pulse, l.Scale);
        }
    }

    /// <summary>
    /// 横条长按（面板和编辑器共用）。head 是判定处的音符，tail 是剩余长度（像素，带方向），pulse 见 <see cref="HoldPulse"/>。
    /// </summary>
    internal static void BarActiveHold(Rect head, float tail, Color color, float pulse, float scale)
    {
        var x = head.x;
        var w = head.width;
        var hitY = head.center.y;
        Painter.Rect(Painter.Span(x + (w * 0.25f), hitY, w * 0.5f, tail), color.WithAlpha(0.85f), 3 * scale);
        Painter.Rect(Painter.Span(x + (w * 0.42f), hitY, w * 0.16f, tail), Color.white.WithAlpha(0.55f), 2 * scale);

        Painter.Rect(head, Color.Lerp(color, Color.white, 0.35f * pulse), 4 * scale);
        Painter.Border(head, Color.white, 2 * scale, 4 * scale);
    }

    /// <summary>
    /// 横条音符：到点时横条中心正好在接收器中心，横条整个落进接收器、上下留边相等（2026-12-09 用户：方框四 K 改成像圆形、箭头那样的重叠式）。
    /// 2.0.0 测试版里一度是「下沿压在判定线上」（玩家看下沿碰线就按、按早了），重叠式下按的信号是「重合」，接收器只比横条高 8，碰到和重合隔得近。
    /// 只改画的位置，判定不变。
    /// </summary>
    private static void DrawNotes(OverlayFrame f, OverlayLayout l, float hitY, float speed, double lookAhead)
    {
        var alpha = Painter.Alpha;
        for (var i = f.NextNote; i < f.Notes.Count; i++)
        {
            var note = f.Notes[i];
            var dt = ReplayLaneGhosts.TimeTo(f, i); // 回放中按实际按下的时刻（见 ReplayLaneGhosts）
            if (dt > lookAhead)
            {
                break;
            }

            if (PassedNote.Gone(dt))
            {
                continue; // 已经晚了很多还没按到（例如在等检查点），淡完了
            }

            var color = Painter.NoteColor(note);
            Painter.Alpha = alpha * PassedNote.Opacity(dt); // 越过判定点后边走边淡（2026-12-13 用户：原来突然消失）
            var laneCount = f.LanesOf(i, out var noteLanes, out var noteHolds); // 按下标读，不遍历 SortedDictionary
            for (var li = 0; li < laneCount; li++)
            {
                var lane = noteLanes[li];
                var hold = noteHolds[li];
                var y = hitY - (float)(ReplayLaneGhosts.TimeTo(f, i, lane) * speed); // 回放中每条轨道按这个键实际按下的时刻
                var bar = l.BarRect(lane, y);
                if (hold > 0)
                {
                    var tail = (float)(ReplayLaneGhosts.HoldLength(f, i, lane, hold) * speed);
                    Painter.Rect(Painter.Span(bar.x + (bar.width * 0.25f), y, bar.width * 0.5f, tail), color.WithAlpha(0.6f), 3 * l.Scale);
                }

                NoteSprites.Bar(bar, color, l.Scale);
            }
        }

        Painter.Alpha = alpha;
    }

    /// <summary>
    /// 横条样式的判定区（重叠式，2026-12-09 用户：方框四 K 改成像圆形、箭头那样的重叠式，从示意图的三种画法里选了「略大的底框」）：
    /// 一条细线串起各条轨道的接收器。接收器是比横条宽 6、高 8 的同形框（<see cref="OverlayLayout.BarReceptorHeight"/>），深色底、灰色描边，
    /// 横条整个落进框里、上下留边相等时按（同箭头样式：接收器比音符大一圈）。按下对应键时底色变亮、描边变白，
    /// 命中时染上音符颜色、描边往外扩一下，长按没松开前一直染着；键名写在接收器下面，到点时不被横条盖住。
    /// </summary>
    /// <param name="opacity">
    /// 接收器底色的不透明度，跟着「面板底色不透明度」（2026-11-22 用户：面板放中间时按键框挡住结算画面的准度）；
    /// 按下时的点亮、描边和键名至少留一点，调到全透明也看得出是哪个键。
    /// </param>
    private static void DrawBarReceptors(OverlayFrame f, OverlayLayout l, float hitY, List<ActiveHold> holds, float opacity)
    {
        var inset = OverlayLayout.BarReceptorInset * l.Unit;
        var h = l.Sizing.BoxHeight;
        for (var i = 0; i < l.Keys; i++)
        {
            var box = new Rect(l.LaneX(i) + inset, hitY - (h / 2), l.LaneWidth - (inset * 2), h);
            var held = -1; // 按下标找，不用带闭包的 FindIndex（每帧每条轨道都新建一个委托）
            for (var hi = 0; hi < holds.Count; hi++)
            {
                if (holds[hi].Lane == i)
                {
                    held = hi;
                    break;
                }
            }

            var flash = f.Flash.TryGetValue(i, out var hit) ? 1f - ((Time.unscaledTime - hit.Time) / FlashSeconds) : 0f;
            BarReceptor(box, f.KeysDown[i], held >= 0 ? Painter.NoteColor(holds[held].Note) : null, flash, hit.Color, opacity, l.Scale);
        }
    }

    /// <summary>
    /// 横条样式的一个接收器（面板和编辑器共用，键名另写）：lit 是按下，held 是按住中的长按的颜色（没有为 null），
    /// flash 是命中闪光剩多少（0–1），opacity 是底色不透明度（编辑器为 1）。
    /// </summary>
    internal static void BarReceptor(Rect box, bool lit, Color? held, float flash, Color flashColor, float opacity, float scale)
    {
        var radius = 5 * scale;
        var rim = 2 * scale;
        var edge = Mathf.Max(opacity, 0.5f);
        Painter.Rect(box, (lit ? ReceptorFillLit : ReceptorFill).WithAlpha(lit ? Mathf.Max(opacity, 0.7f) : opacity), radius);
        if (held is { } c)
        {
            Painter.Rect(box, c.WithAlpha(0.55f), radius); // 长按没松开前接收器一直染着
        }

        if (flash > 0)
        {
            Painter.Rect(box, flashColor.WithAlpha(0.55f * flash), radius);
        }

        Painter.Border(box, lit || held != null ? Color.white : ReceptorEdge.WithAlpha(edge), rim, radius);
        if (flash > 0)
        {
            var grow = 5 * scale * (1 - flash);
            Painter.Border(new Rect(box.x - grow, box.y - grow, box.width + (2 * grow), box.height + (2 * grow)), flashColor.WithAlpha(flash), rim, radius + grow);
        }
    }

    /// <summary>
    /// 圆形样式的判定区（代替判定线和按键框）：一条细线串起各条轨道的判定圈；命中、长按时判定圈周围亮一圈柔光（不用横条那种往上的光柱）；
    /// 判定圈按下对应键时变亮，命中时闪一下，圈里写键名。
    /// </summary>
    private static void DrawJudgeCircles(OverlayFrame f, OverlayLayout l, float hitY, List<ActiveHold> holds, float opacity)
    {
        var r = JudgeRadius * l.Unit;
        var rim = BallRim * l.Scale;
        // 光晕先全部画完再画判定圈，免得后一条轨道的光盖住前一个判定圈
        var breath = HoldBreathAt(Time.unscaledTime);
        foreach (var h in holds)
        {
            HoldGlow(new Vector2(l.LaneCenter(h.Lane), hitY), r * 2, Painter.NoteColor(h.Note), breath, l.Sizing.HeightRatio);
        }

        foreach (var kv in f.Flash)
        {
            var a = 1f - ((Time.unscaledTime - kv.Value.Time) / FlashSeconds);
            if (a > 0)
            {
                CircleFlashGlow(new Vector2(l.LaneCenter(kv.Key), hitY), r, kv.Value.Color, a, l.Sizing.HeightRatio);
            }
        }

        for (var i = 0; i < l.Keys; i++)
        {
            var c = new Vector2(l.LaneCenter(i), hitY);
            var flash = f.Flash.TryGetValue(i, out var hit) ? 1f - ((Time.unscaledTime - hit.Time) / FlashSeconds) : 0f;
            BallSkin.Judge(c, r, rim, f.KeysDown[i], flash, hit.Color, opacity, l.Sizing.HeightRatio);
        }
    }

    /// <summary>圆形、箭头样式按住长按时接收器周围的柔光（size 是光晕半径），一呼一吸（breath 见 <see cref="HoldBreathAt"/>）。面板和编辑器共用。</summary>
    internal static void HoldGlow(Vector2 center, float size, Color color, float breath, float stretch = 1) =>
        Painter.Glow(center, size, color.WithAlpha(0.3f + (0.2f * breath)), stretch);

    /// <summary>圆形样式命中时判定圈周围亮一圈的柔光（r 是判定圈半径，flash 是剩多少）。面板和编辑器共用。</summary>
    internal static void CircleFlashGlow(Vector2 center, float r, Color color, float flash, float stretch = 1) =>
        Painter.Glow(center, r * 2.2f, color.WithAlpha(0.7f * flash), stretch);

    /// <summary>
    /// 圆形样式按住中的长按：胶囊下端钉在判定圈上、上端随时间往下缩，松开时消失；
    /// 球停在判定圈上、稳定地亮一档（不闪），表示正按着。按下前后胶囊颜色不变，不会突然一跳。
    /// </summary>
    private static void DrawBallHolds(List<ActiveHold> holds, OverlayLayout l, float hitY, float speed)
    {
        var r = BallRadius * l.Unit;
        var rim = BallRim * l.Scale;
        foreach (var h in holds)
        {
            BallActiveHold(l.LaneCenter(h.Lane), hitY, (float)(h.Remaining * speed), r, rim, Painter.NoteColor(h.Note), l.Sizing.HeightRatio);
        }
    }

    /// <summary>圆形样式按住中的一个长按（面板和编辑器共用）：x 是轨道中线，tail 是还剩的长度（像素，带方向）。</summary>
    internal static void BallActiveHold(float x, float hitY, float tail, float r, float rim, Color color, float stretch = 1)
    {
        BallSkin.HoldBody(x, hitY, hitY - tail, r, color, rim, stretch);
        BallSkin.Note(new Vector2(x, hitY), r, Color.Lerp(color, Color.white, 0.3f), rim, stretch);
    }

    /// <summary>圆形样式的音符（同太鼓条）：从远到近画，近的压在上面；长按是和球一样宽的胶囊。</summary>
    private static void DrawBallNotes(OverlayFrame f, OverlayLayout l, float hitY, float speed, double lookAhead)
    {
        var r = BallRadius * l.Unit;
        var alpha = Painter.Alpha;
        for (var i = f.VisibleEnd(lookAhead) - 1; i >= f.NextNote; i--)
        {
            var note = f.Notes[i];
            var dt = ReplayLaneGhosts.TimeTo(f, i); // 回放中按实际按下的时刻（见 ReplayLaneGhosts）
            if (PassedNote.Gone(dt))
            {
                continue; // 已经晚了很多还没按到（例如在等检查点），淡完了
            }

            var color = Painter.NoteColor(note);
            Painter.Alpha = alpha * PassedNote.Opacity(dt); // 越过判定点后边走边淡
            var laneCount = f.LanesOf(i, out var noteLanes, out var noteHolds); // 按下标读，不遍历 SortedDictionary
            for (var li = 0; li < laneCount; li++)
            {
                var lane = noteLanes[li];
                var hold = noteHolds[li];
                var y = hitY - (float)(ReplayLaneGhosts.TimeTo(f, i, lane) * speed); // 回放中每条轨道按这个键实际按下的时刻
                var x = l.LaneCenter(lane);
                if (hold > 0)
                {
                    BallSkin.HoldBody(x, y, y - (float)(ReplayLaneGhosts.HoldLength(f, i, lane, hold) * speed), r, color, BallRim * l.Scale, l.Sizing.HeightRatio);
                }

                NoteSprites.Ball(new Vector2(x, y), r, color, BallRim * l.Scale, l.Sizing.HeightRatio);
            }
        }

        Painter.Alpha = alpha;
    }

    /// <summary>
    /// 箭头样式的判定区（代替判定线和按键框）：一条细线串起各条轨道的接收器（空心箭头轮廓，方向同这条轨道的音符）；
    /// 按下对应键时底色变亮、轮廓变白，命中时整个染上音符颜色、轮廓往外扩一下，长按时周围亮一圈柔光（同圆形）；接收器中间写键名。
    /// </summary>
    private static void DrawReceptors(OverlayFrame f, OverlayLayout l, float hitY, List<ActiveHold> holds, float opacity)
    {
        var size = ReceptorSize * l.Unit;
        var rim = ReceptorRim * l.Scale;
        var breath = HoldBreathAt(Time.unscaledTime);
        foreach (var h in holds)
        {
            HoldGlow(new Vector2(l.LaneCenter(h.Lane), hitY), size, Painter.NoteColor(h.Note), breath, l.Sizing.HeightRatio);
        }

        for (var i = 0; i < l.Keys; i++)
        {
            var c = new Vector2(l.LaneCenter(i), hitY);
            var flash = f.Flash.TryGetValue(i, out var hit) ? 1f - ((Time.unscaledTime - hit.Time) / FlashSeconds) : 0f;
            ArrowReceptor(c, size, rim, ArrowShape.Direction(l.Keys, i), f.KeysDown[i], flash, hit.Color, opacity, l.Sizing.HeightRatio);
        }
    }

    /// <summary>
    /// 箭头样式按住中的长按：身体下端钉在接收器中心、上端随时间往下缩，箭头停在接收器上、稳定地亮一档（同圆形），松开时消失。
    /// </summary>
    private static void DrawArrowHolds(OverlayLayout l, float hitY, List<ActiveHold> holds, float speed)
    {
        var size = ArrowSize * l.Unit;
        var rim = ArrowRim * l.Scale;
        foreach (var h in holds)
        {
            ArrowActiveHold(l.LaneCenter(h.Lane), hitY, (float)(h.Remaining * speed), size, ArrowHoldRadius * l.Unit, rim, Painter.NoteColor(h.Note), ArrowShape.Direction(l.Keys, h.Lane), l.Sizing.HeightRatio);
        }
    }

    /// <summary>
    /// 箭头样式的一个接收器（面板和编辑器共用，键名另写）：lit 是按下，flash 是命中闪光剩多少（0–1），opacity 是底色不透明度（编辑器为 1）。
    /// </summary>
    internal static void ArrowReceptor(Vector2 c, float size, float rim, int degrees, bool lit, float flash, Color flashColor, float opacity, float stretch = 1)
    {
        var edge = Mathf.Max(opacity, 0.5f);
        NoteSprites.Receptor(c, size, NoteSprites.ArrowPart.Fill, (lit ? ReceptorFillLit : ReceptorFill).WithAlpha(lit ? Mathf.Max(opacity, 0.7f) : opacity), rim, degrees, stretch: stretch);
        NoteSprites.Receptor(c, size, NoteSprites.ArrowPart.Ring, (lit ? Color.white : ReceptorEdge).WithAlpha(lit ? 1 : edge), rim, degrees, stretch: stretch);
        if (flash > 0)
        {
            NoteSprites.Receptor(c, size, NoteSprites.ArrowPart.Fill, flashColor.WithAlpha(0.55f * flash), rim, degrees, stretch: stretch);
            NoteSprites.Receptor(c, size, NoteSprites.ArrowPart.Ring, flashColor.WithAlpha(flash), rim, degrees, 1 + (0.3f * (1 - flash)), stretch);
        }
    }

    /// <summary>箭头样式按住中的一个长按（面板和编辑器共用）：x 是轨道中线，tail 是还剩的长度（像素，带方向）。</summary>
    internal static void ArrowActiveHold(float x, float hitY, float tail, float size, float bodyRadius, float rim, Color color, int degrees, float stretch = 1)
    {
        BallSkin.HoldBody(x, hitY, hitY - tail, bodyRadius, color, rim, stretch);
        NoteSprites.Arrow(new Vector2(x, hitY), size, Color.Lerp(color, Color.white, 0.3f), rim, degrees, stretch);
    }

    /// <summary>箭头样式的音符：从远到近画，近的压在上面；长按身体比箭头窄，拖在箭头后面。</summary>
    private static void DrawArrowNotes(OverlayFrame f, OverlayLayout l, float hitY, float speed, double lookAhead)
    {
        var size = ArrowSize * l.Unit;
        var rim = ArrowRim * l.Scale;
        var alpha = Painter.Alpha;
        for (var i = f.VisibleEnd(lookAhead) - 1; i >= f.NextNote; i--)
        {
            var note = f.Notes[i];
            var dt = ReplayLaneGhosts.TimeTo(f, i); // 回放中按实际按下的时刻（见 ReplayLaneGhosts）
            if (PassedNote.Gone(dt))
            {
                continue; // 已经晚了很多还没按到（例如在等检查点），淡完了
            }

            var color = Painter.NoteColor(note);
            Painter.Alpha = alpha * PassedNote.Opacity(dt); // 越过判定点后边走边淡
            var laneCount = f.LanesOf(i, out var noteLanes, out var noteHolds); // 按下标读，不遍历 SortedDictionary
            for (var li = 0; li < laneCount; li++)
            {
                var lane = noteLanes[li];
                var hold = noteHolds[li];
                var y = hitY - (float)(ReplayLaneGhosts.TimeTo(f, i, lane) * speed); // 回放中每条轨道按这个键实际按下的时刻
                var x = l.LaneCenter(lane);
                if (hold > 0)
                {
                    BallSkin.HoldBody(x, y, y - (float)(ReplayLaneGhosts.HoldLength(f, i, lane, hold) * speed), ArrowHoldRadius * l.Unit, color, rim, l.Sizing.HeightRatio);
                }

                NoteSprites.Arrow(new Vector2(x, y), size, color, rim, ArrowShape.Direction(l.Keys, lane), l.Sizing.HeightRatio);
            }
        }

        Painter.Alpha = alpha;
    }
}
