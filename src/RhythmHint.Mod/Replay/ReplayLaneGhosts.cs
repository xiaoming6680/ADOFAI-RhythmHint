using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 回放中下落面板和太鼓条的画法（2026-12-09 用户：把实际按下的做成实的，正确的时刻做成背景里虚的，时刻看得出按早了还是按晚了）：
/// <list type="bullet">
/// <item>实心音符按玩家实际按下的时刻落到判定处（谱面时刻 + 这一下的偏差），颜色照旧（单押、双押、多押）；双押、伪多押、三押四押
/// 每条轨道按这条轨道那个键各自按下的时刻画，看得出两根手指谁先谁后（2026-12-09 用户：实际按下的双押不该合成同一高度）；
/// 不完美的加一圈判定色的描边（稍快稍慢细、更差的粗），完美的不加，免得满屏都是颜色。</item>
/// <item>虚影是谱面本来的时刻：空心描边加一层很淡的底，画在音符下面。打中的那一刻（实心到判定处、消失的同一刻）跟着很快收掉
/// （2026-12-09 用户：虚影不会伴随着点击而消失）；按晚了时虚影先落过判定处，等到按下那一刻再收。没按的落过判定处再走一小段才淡掉。</item>
/// <item>两者之间连一道判定色的细线，偏差一眼看得出方向和大小。</item>
/// <item>漏打的（录制里这一下没按到，死在这里）只有红色虚影，旁边写「错过」；多按的（没打中砖）不在面板上画，砖上标签里有「未命中」。</item>
/// <item>长按：实心按实际按下到松开的长度画（按同一个键下一次松开算），虚影按谱面的长度。</item>
/// </list>
/// 太鼓条同理：球按实际时刻摆位（一个多押一个球，按几下的平均；分成几个球会看成几下），谱面时刻画一个空心圈，两者之间连一道横线，不完美的球加判定色描边。
/// 不在回放时一切照旧：LaneView、TopBarView 只在取「离判定还有多少秒」和长按长度时经过这里，另外各加两个挂钩画虚影和描边。
/// </summary>
internal static class ReplayLaneGhosts
{
    /// <summary>虚影落过判定处后还画多久（歌曲秒），之后淡掉。</summary>
    private const double GhostTail = 0.3;

    // 同 LaneView 的音符尺寸（虚影只是外轮廓，对不上一两个像素不要紧）
    private const float BarHeight = 16f;
    private const float BarInset = 6f;
    private const float BallRadius = 25f;
    private const float ArrowSize = 60f;

    private static readonly Color GhostLine = new(1, 1, 1, 0.5f);
    private static readonly Color GhostFill = new(1, 1, 1, 0.07f);
    private static readonly Color MissColor = new(0.94f, 0.36f, 0.36f);

    private static ReplayAnalysis? _analysis;
    private static IReadOnlyList<PlannedNote>? _notes;
    private static NoteActual[] _actual = Array.Empty<NoteActual>();
    private static readonly Dictionary<long, LaneActual> Lanes = new();

    internal static void Release()
    {
        _analysis = null;
        _notes = null;
        _actual = Array.Empty<NoteActual>();
        Lanes.Clear();
    }

    public static bool Active => ReplayPlayer.Active && ReplayPlayer.Analysis != null && ReplayPlayer.Recording != null;

    /// <summary>
    /// 第 i 个音符离判定还有多少秒（LaneView、TopBarView 画实心音符用）：回放中按玩家实际按下的时刻；漏打的返回 −1（实心不画，只有虚影）。
    /// 不在回放时同 <see cref="OverlayFrame.TimeTo"/>。
    /// </summary>
    public static double TimeTo(OverlayFrame f, int i)
    {
        var dt = f.TimeTo(i);
        if (!Ready(f))
        {
            return dt;
        }

        var a = _actual[i];
        return a.Count > 0 ? dt + a.Delta : a.Missed ? -1 : dt;
    }

    /// <summary>
    /// 第 i 个音符在这条轨道上离判定还有多少秒（LaneView 画实心音符用）：回放中按这条轨道那个键实际按下的时刻，
    /// 这条轨道对不上按键时用整个音符的（几下的平均）；不在回放时同 <see cref="OverlayFrame.TimeTo"/>。
    /// </summary>
    public static double TimeTo(OverlayFrame f, int i, int lane)
    {
        if (Ready(f) && Lanes.TryGetValue(LaneKey(i, lane), out var a))
        {
            return f.TimeTo(i) + a.Delta;
        }

        return TimeTo(f, i);
    }

    /// <summary>这条轨道上长按的长度（歌曲秒）：回放中按这个键实际按下到松开；找不到时同 <see cref="HoldLength(OverlayFrame, int, double)"/>。</summary>
    public static double HoldLength(OverlayFrame f, int i, int lane, double chart) =>
        chart > 0 && Ready(f) && Lanes.TryGetValue(LaneKey(i, lane), out var a) && a.Hold > 0 ? a.Hold : HoldLength(f, i, chart);

    /// <summary>长按的长度（歌曲秒）：回放中按实际按下到松开；找不到松开时用谱面的。</summary>
    public static double HoldLength(OverlayFrame f, int i, double chart) =>
        chart > 0 && Ready(f) && _actual[i].Hold > 0 ? _actual[i].Hold : chart;

    /// <summary>下落面板：谱面时刻的虚影（画在音符下面）。hitY 是音符到达处（横条是判定线，圆形、箭头是判定圈中心）。</summary>
    public static void DrawLaneGhosts(OverlayFrame f, OverlayLayout l, float hitY, float speed, double lookAhead)
    {
        if (!Ready(f) || !Origin(f, out var origin))
        {
            return;
        }

        for (var i = Math.Max(0, f.NextNote - 24); i < f.Notes.Count; i++)
        {
            var note = f.Notes[i];
            var dt = note.Time - origin;
            if (dt > lookAhead)
            {
                break;
            }

            var missed = _actual[i].Missed;
            var y = hitY - (float)(dt * speed);
            var shown = 0f;
            var laneCount = f.LanesOf(i, out var noteLanes, out var noteHolds); // 按下标读，不遍历 SortedDictionary（每帧都走，2026-12-14 验收）
            for (var k = 0; k < laneCount; k++)
            {
                var laneFade = GhostFade(i, dt, noteLanes[k]);
                if (laneFade <= 0)
                {
                    continue;
                }

                shown = Mathf.Max(shown, laneFade);
                var line = missed ? MissColor.WithAlpha(0.85f * laneFade) : GhostLine.WithAlpha(GhostLine.a * laneFade);
                var fill = missed ? MissColor.WithAlpha(0.14f * laneFade) : GhostFill.WithAlpha(GhostFill.a * laneFade);
                Shape(l, noteLanes[k], y, noteHolds[k] * speed, line, fill, 1.5f * l.Scale);
            }

            var fade = shown;
            if (fade <= 0)
            {
                continue;
            }

            if (missed)
            {
                var lane = 0;
                for (var k = 0; k < laneCount; k++)
                {
                    lane = Math.Max(lane, noteLanes[k]);
                }

                var size = Mathf.RoundToInt(12 * l.Scale);
                var x = Mathf.Min(l.LaneX(lane) + l.LaneWidth, l.PanelWidth - (40 * l.Scale));
                Painter.Text(new Rect(x - (40 * l.Scale), y - (30 * l.Scale), 80 * l.Scale, 18 * l.Scale), GameJudgments.Text(Judgment.Miss), size, MissColor.WithAlpha(fade), bold: true);
            }
        }
    }

    /// <summary>下落面板：实心音符上的判定色描边和到虚影的连线（画在音符上面）。</summary>
    public static void DrawLaneMarks(OverlayFrame f, OverlayLayout l, float hitY, float speed, double lookAhead)
    {
        if (!Ready(f) || !Origin(f, out var origin))
        {
            return;
        }

        for (var i = f.NextNote; i < f.Notes.Count; i++)
        {
            var note = f.Notes[i];
            var ghost = note.Time - origin;
            if (ghost > lookAhead + 0.3)
            {
                break;
            }

            var a = _actual[i];
            if (a.Count == 0)
            {
                continue;
            }

            var gy = hitY - (float)(ghost * speed);
            var laneCount = f.LanesOf(i, out var noteLanes, out _); // 按下标读，不遍历 SortedDictionary
            for (var k = 0; k < laneCount; k++)
            {
                var key = noteLanes[k];
                var judgment = Lanes.TryGetValue(LaneKey(i, key), out var lane) ? lane.Judgment : a.Worst;
                var dt = TimeTo(f, i, key);
                if (JudgmentRules.Severity(judgment) < 1 || dt < -0.15 || dt > lookAhead)
                {
                    continue;
                }

                var color = GameJudgments.Color(judgment);
                var y = hitY - (float)(dt * speed);
                var width = (JudgmentRules.Severity(judgment) >= 2 ? 3f : 2f) * l.Scale;
                var cx = l.LaneCenter(key);
                Painter.Rect(new Rect(cx - (1 * l.Scale), Mathf.Min(y, gy), 2 * l.Scale, Mathf.Abs(gy - y)), color.WithAlpha(0.7f));
                Shape(l, key, y, 0, color, Color.clear, width);
            }
        }
    }

    /// <summary>太鼓条：谱面时刻的空心圈（画在球下面）。</summary>
    public static void DrawTaikoGhosts(OverlayFrame f, OverlayLayout l, float judgeX, float cy, float speed, double lookAhead)
    {
        if (!Ready(f) || !Origin(f, out var origin))
        {
            return;
        }

        for (var i = Math.Max(0, f.NextNote - 24); i < f.Notes.Count; i++)
        {
            var note = f.Notes[i];
            var dt = note.Time - origin;
            if (dt > lookAhead)
            {
                break;
            }

            var fade = GhostFade(i, dt, -1);
            if (fade <= 0)
            {
                continue;
            }

            var missed = _actual[i].Missed;
            var r = (note.IsChord ? 40 : 34) * l.Scale;
            var c = new Vector2(judgeX + (float)(dt * speed), cy);
            Painter.Circle(c, r, missed ? MissColor.WithAlpha(0.14f * fade) : GhostFill.WithAlpha(GhostFill.a * fade));
            Painter.Ring(c, r, missed ? MissColor.WithAlpha(0.85f * fade) : GhostLine.WithAlpha(GhostLine.a * fade), 2 * l.Scale);
        }
    }

    /// <summary>太鼓条：不完美的球加判定色描边，球和空心圈之间连一道横线（画在球上面）。</summary>
    public static void DrawTaikoMarks(OverlayFrame f, OverlayLayout l, float judgeX, float cy, float speed, double lookAhead)
    {
        if (!Ready(f) || !Origin(f, out var origin))
        {
            return;
        }

        for (var i = f.NextNote; i < f.Notes.Count; i++)
        {
            var note = f.Notes[i];
            var ghost = note.Time - origin;
            if (ghost > lookAhead + 0.3)
            {
                break;
            }

            var a = _actual[i];
            var dt = TimeTo(f, i);
            if (a.Count == 0 || JudgmentRules.Severity(a.Worst) < 1 || dt < -0.15 || dt > lookAhead)
            {
                continue;
            }

            var color = GameJudgments.Color(a.Worst);
            var x = judgeX + (float)(dt * speed);
            var gx = judgeX + (float)(ghost * speed);
            var r = (note.IsChord ? 40 : 34) * l.Scale;
            Painter.Rect(new Rect(Mathf.Min(x, gx), cy - (1.5f * l.Scale), Mathf.Abs(gx - x), 3 * l.Scale), color.WithAlpha(0.8f));
            Painter.Ring(new Vector2(x, cy), r + (2 * l.Scale), color, (JudgmentRules.Severity(a.Worst) >= 2 ? 4f : 3f) * l.Scale);
        }
    }

    /// <summary>
    /// 虚影的不透明度（0 = 不画）：按过的音符，实际按下那一刻起 0.06 秒（真实时间）收掉，和实心一起消失（lane ≥ 0 时按这条轨道那个键）；
    /// 没按的（没录到、漏打的）落过判定处再走 <see cref="GhostTail"/> 秒淡掉。dt 是虚影离判定还有多少秒。
    /// </summary>
    private static float GhostFade(int i, double dt, int lane)
    {
        var a = _actual[i];
        if (a.Count > 0)
        {
            var actual = dt + (lane >= 0 && Lanes.TryGetValue(LaneKey(i, lane), out var l) ? l.Delta : a.Delta);
            var window = 0.06 * Math.Max(0.05, ReplayPlayer.Speed);
            return actual >= 0 ? 1 : (float)Math.Max(0, 1 + (actual / window));
        }

        return dt >= 0 ? 1 : (float)Math.Max(0, 1 - (-dt / GhostTail));
    }

    /// <summary>一个音符的外形（虚影、描边共用）：横条是圆角矩形，圆形是圆，箭头用接收器大小的圆。长按时虚影带一截尾巴的轮廓。</summary>
    private static void Shape(OverlayLayout l, int lane, float y, double tail, Color line, Color fill, float width)
    {
        var saved = Painter.Alpha;
        foreach (var skin in l.Skins)
        {
            Painter.Alpha = saved * skin.Weight;
            DrawShape(l, skin, lane, y, tail, line, fill, width);
        }
        Painter.Alpha = saved;
    }

    private static void DrawShape(OverlayLayout l, SkinLayer s, int lane, float y, double tail, Color line, Color fill, float width)
    {
        if (s.BallNotes || s.ArrowNotes)
        {
            var r = (s.ArrowNotes ? ArrowSize * 0.42f : BallRadius) * l.Unit;
            var c = new Vector2(l.LaneCenter(lane), y);
            if (tail != 0) // 从下往上（上落式）时为负：尾巴在下方
            {
                Painter.Border(Painter.Span(c.x - (r * 0.5f), y, r, (float)tail), line.WithAlpha(line.a * 0.6f), 1.2f * l.Scale, r * 0.5f);
            }

            if (fill.a > 0)
            {
                Painter.Circle(c, r, fill);
            }

            Painter.Ring(c, r, line, width);
            return;
        }

        var inset = BarInset * l.Unit;
        var x = l.LaneX(lane) + inset;
        var w = l.LaneWidth - (inset * 2);
        var h = BarHeight * l.Scale;
        if (tail != 0)
        {
            Painter.Border(Painter.Span(x + (w * 0.25f), y, w * 0.5f, (float)tail), line.WithAlpha(line.a * 0.6f), 1.2f * l.Scale, 3 * l.Scale);
        }

        var bar = new Rect(x, y - (h / 2), w, h); // 同 LaneView.DrawNotes：重叠式横条的中心在到点处（2026-12-09 起不再是下沿对齐）
        if (fill.a > 0)
        {
            Painter.Rect(bar, fill, 3 * l.Scale);
        }

        Painter.Border(bar, line, width, 3 * l.Scale);
    }

    /// <summary>
    /// 谱面时刻换成「离判定还有多少秒」的原点：dt = note.Time − origin。从下一个还没按的单块音符的 TimeTo 推回去，
    /// 和面板自己的时钟（含画面偏移）对齐；已经过去的音符 TimeTo 会停在 0，不能直接用。
    /// </summary>
    private static bool Origin(OverlayFrame f, out double origin)
    {
        for (var j = f.NextNote; j < f.Notes.Count && j < f.NextNote + 16; j++)
        {
            var n = f.Notes[j];
            var dt = f.TimeTo(j);
            if (n.TileIndex == n.LastTileIndex && dt > 0.001)
            {
                origin = n.Time - dt;
                return true;
            }
        }

        origin = 0;
        return false;
    }

    /// <summary>回放中、对得上这一份音符表时为 true（换了键数、换了回放时重新对一遍）。</summary>
    private static bool Ready(OverlayFrame f)
    {
        if (!Active)
        {
            return false;
        }

        var analysis = ReplayPlayer.Analysis!;
        if (!ReferenceEquals(analysis, _analysis) || !ReferenceEquals(f.Notes, _notes) || _actual.Length != f.Notes.Count)
        {
            Build(analysis, ReplayPlayer.Recording!, f.Notes);
        }

        return _actual.Length == f.Notes.Count;
    }

    /// <summary>
    /// 每个音符实际被按下的情况：录制里打中这个音符那几块砖的那几下，偏差换成歌曲秒（毫秒 × 录制时的 pitch）取平均，判定取最差的；
    /// 长按找同一个键按下后的下一次松开。这一局死了的话，录制范围内（检查点之后、死亡那块砖为止）一下都没按到的算漏打；通关、中途退出的不算。
    /// </summary>
    private static void Build(ReplayAnalysis analysis, ReplayRecording recording, IReadOnlyList<PlannedNote> notes)
    {
        _analysis = analysis;
        _notes = notes;
        var actual = new NoteActual[notes.Count];
        Lanes.Clear();
        var pitch = recording.Pitch > 0 ? recording.Pitch : 1;
        var lastFloor = -1;
        var order = 0;
        var skipped = new HashSet<int>(); // 不死模式下漏按的砖：没有按下，照漏打画
        foreach (var press in analysis.Presses)
        {
            if (!press.Timed)
            {
                if (press.Advanced && press.Key.Length == 0)
                {
                    skipped.Add(press.Floor);
                }

                continue; // 没打中砖的、长按结尾的松开、漏按都不是落在音符上的按下
            }

            order = press.Floor == lastFloor ? order + 1 : 0; // 同一块砖上的第几下（双押砖按几下对应几条轨道）
            lastFloor = press.Floor;
            var i = IndexOf(notes, press.Floor);
            if (i < 0)
            {
                continue;
            }

            var laneIndex = ReplayLanes.LaneFor(notes, press.Floor, order);
            if (laneIndex >= 0 && !Lanes.ContainsKey(LaneKey(i, laneIndex)))
            {
                Lanes[LaneKey(i, laneIndex)] = new LaneActual(press.Ms / 1000 * pitch, press.Judgment, HasHold(notes[i]) ? Release(recording, press) : 0);
            }

            var a = actual[i];
            a.Delta = ((a.Delta * a.Count) + (press.Ms / 1000 * pitch)) / (a.Count + 1);
            a.Count++;
            if (a.Count == 1 || JudgmentRules.Severity(press.Judgment) > JudgmentRules.Severity(a.Worst))
            {
                a.Worst = press.Judgment;
            }

            if (a.Hold <= 0 && HasHold(notes[i]))
            {
                a.Hold = Release(recording, press);
            }

            actual[i] = a;
        }

        for (var i = 0; i < notes.Count; i++)
        {
            var tile = notes[i].TileIndex;
            if (actual[i].Count == 0 && (skipped.Contains(tile)
                || (tile > recording.StartFloor && tile <= recording.EndFloor + 1 && recording.Result.StartsWith("died", StringComparison.Ordinal))))
            {
                actual[i].Missed = true;
            }
        }

        _actual = actual;
    }

    private static bool HasHold(PlannedNote note)
    {
        foreach (var length in note.Lanes.Values)
        {
            if (length > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>这一下按下到同一个键下一次松开的歌曲秒数；找不到为 0。</summary>
    private static double Release(ReplayRecording recording, ReplayPress press)
    {
        var keys = recording.Keys;
        var down = -1;
        for (var k = 0; k < keys.Count; k++)
        {
            if (keys[k].Down && keys[k].Label == press.Key && Math.Abs(keys[k].T - press.T) < 1e-4)
            {
                down = k;
                break;
            }
        }

        if (down < 0)
        {
            return 0;
        }

        for (var k = down + 1; k < keys.Count; k++)
        {
            if (!keys[k].Down && keys[k].Key == keys[down].Key)
            {
                return Math.Max(0, keys[k].T - keys[down].T);
            }
        }

        return 0;
    }

    /// <summary>打第 floor 块砖的音符的序号（音符按 TileIndex 从小到大排，伪多押占几块砖）；没有时 −1。</summary>
    private static int IndexOf(IReadOnlyList<PlannedNote> notes, int floor)
    {
        int lo = 0, hi = notes.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var note = notes[mid];
            if (floor < note.TileIndex)
            {
                hi = mid - 1;
            }
            else if (floor > note.LastTileIndex)
            {
                lo = mid + 1;
            }
            else
            {
                return mid;
            }
        }

        return -1;
    }

    private static long LaneKey(int note, int lane) => ((long)note << 8) | (uint)(lane & 0xff);

    /// <summary>一个音符在某条轨道上实际被按下的情况：偏差（歌曲秒）、判定、长按到松开的长度（不是长按为 0）。</summary>
    private readonly struct LaneActual
    {
        public LaneActual(double delta, Judgment judgment, double hold)
        {
            Delta = delta;
            Judgment = judgment;
            Hold = hold;
        }

        public double Delta { get; }

        public Judgment Judgment { get; }

        public double Hold { get; }
    }

    private struct NoteActual
    {
        public int Count;
        public double Delta;
        public Judgment Worst;
        public double Hold;
        public bool Missed;
    }
}
