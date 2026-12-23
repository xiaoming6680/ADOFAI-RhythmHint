using System;
using System.Collections.Generic;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 编辑页的音符区（示意页 v2：音符区是主角）：时间往上走，判定线在下面，判定线对着 <see cref="EditSession.ViewTime"/>。
/// 从左到右：判定线这里的时间、当前手序（最宽最亮）、和前一个音符的间隔、各对照（窄、压暗，只有和当前不同的地方亮起来）。
/// 音符和判定线上的接收器用下落面板原本的样式（<see cref="LaneView"/> 的编辑器入口，横条、圆形、箭头跟着设置；2026-12-14 用户：不要单独去做）。
/// 打击效果同面板（2026-12-14 用户：尽量还原游戏里的，尤其是按键受打击、长按时的效果）：判定线这里的时间到了音符，就当作按下——
/// 音符不再画，接收器命中闪光、按下变亮，长按缩短着钉在接收器上、接收器染色并亮着光；全由谱面时间算出，播放、拖动时间、往回拖都一样，
/// 画法和面板共用 LaneView 的同一套函数。整块按内容宽度排，由编辑页居中（见 EditPage）。
/// 点音符选中（Shift 连选、Ctrl 加选），在空白处拖动框选一段时间，把音符的某个键拖到别的轨道就是改那个键；滚轮前后滚，Ctrl + 滚轮缩放。
/// </summary>
internal sealed partial class EditorLayer
{
    private const float RulerWidth = 96;
    private const float HeadHeight = 50;

    /// <summary>音符区判定线以下、以上各能看到多少秒（键盘换选中时判断要不要滚）。</summary>
    private (double Below, double Above) _fieldSpan = (0.4, 2);

    // 拖动：按下的音符和键、拖到的轨道；在空白处按下时是框选（起止时间）
    private DragVelocity _laneVelocity;
    private int _dragNote = -1;
    private int _dragFrom = -1;
    private int _dragTo = -1;
    private float _dragX = -1;                          // 拖着的键画在哪条轨道上（跟着鼠标，可在两条轨道之间）；没拖动为 -1
    private bool _boxing;
    private double _boxStart;
    private double _boxEnd;
    private int _boxFirst, _boxLast;
    private bool _dragPageLine;
    private Vector2 _pressAt;

    private float _fieldAt = -10;                       // 换键数的时间（音符区重新淡入）

    /// <summary>
    /// 清掉音符区的拖动、框选、平滑滚动目标和换键动画：换页、换关卡、换键数时调用，留着的话按旧文档的音符号去取新文档会越界
    /// （2026-12-14 主会话审查）。
    /// </summary>
    private void ResetFieldState()
    {
        CancelPointer();
        _viewTarget = double.NaN;
        _viewSpeed = 0;
        _laneMoves.Clear();
        _slideFrom.Clear();
    }

    private void CancelPointer()
    {
        _ui.ReleasePointer();
        _toastPointer = 0;
        _seekPointer = 0;
        _dragNote = -1;
        _dragFrom = -1;
        _dragTo = -1;
        _dragX = -1;
        _boxing = false;
        if (_dragPageLine) _preferencesChanged = true;
        _dragPageLine = false;
    }
    private readonly float[] _laneFlash = new float[8]; // 每条轨道最近一次改到这条轨道的时间（接收器闪一下）

    /// <summary>播放、拖动时间时每下单押按住多久（秒，接收器亮起）：编辑器没有真实按键，按满打时手指按下抬起的大致时长算。</summary>
    private const double PressSeconds = 0.1;

    // 当前时刻每条轨道的样子（LaneStates 每帧按谱面时间算）：按下、按住中的长按颜色、命中闪光剩多少和颜色；按住中的长按（音符、第几个键、颜色、还剩多长）
    private readonly bool[] _autoPressed = new bool[8];
    private readonly Color?[] _autoHeld = new Color?[8];
    private readonly float[] _autoFlash = new float[8];
    private readonly Color[] _autoFlashColor = new Color[8];
    private readonly List<(int Note, int Index, Color Color, float Tail)> _activeHolds = new();
    private EditDocument? _holdDoc;
    private double _maxHold;
    private readonly Dictionary<string, float> _refSince = new(); // 每列对照开始显示的时间（新显示的一列淡入）
    private readonly List<string> _refGone = new();

    private readonly struct FieldLayout
    {
        public FieldLayout(Rect area, int keys, int refCount, float pps, double view, LaneFlow flow, bool upward)
        {
            Area = area;
            Keys = keys;
            LaneW = LaneWidth(keys);
            Sign = upward ? -1 : 1;
            Skins = SkinMix.Sample(Main.Settings);
            var margin = Mathf.Max(58, LaneView.EditorReceptorBelow(Skins, LaneW) + 16);
            Flow = flow;
            JudgeY = flow.Line(HeadHeight + margin, area.height - margin);
            Travel = upward ? area.height - JudgeY : JudgeY - HeadHeight;
            FullTravel = area.height - HeadHeight - margin;
            LanesX = RulerWidth;
            GapX = LanesX + (LaneW * keys) + 18;
            RefLaneW = RefLaneWidth(keys);
            RefsX = GapX + GapColumn;
            RefGap = 26;
            var room = area.width - RefsX;
            RefCount = Math.Max(0, Math.Min(refCount, (int)((room + RefGap) / ((RefLaneW * keys) + RefGap))));
            Pps = pps;
            View = view;
        }

        public const float GapColumn = 96;

        public Rect Area { get; }

        public int Keys { get; }

        public float JudgeY { get; }
        public LaneFlow Flow { get; }
        public SkinMix Skins { get; }
        public float FullTravel { get; }
        public float Travel { get; }
        public int Sign { get; }
        public bool Up => Sign < 0;
        public float Distance(float y) => (JudgeY - y) * Sign;
        public float At(float distance) => JudgeY - distance * Sign;
        public bool InField(float y) => Distance(y) >= -10 && Distance(y) <= Travel;

        public float LaneW { get; }

        public float LanesX { get; }

        public float LanesW => LaneW * Keys;

        public float GapX { get; }

        public float RefLaneW { get; }

        public float RefsX { get; }

        public float RefGap { get; }

        public int RefCount { get; }

        public float Pps { get; }

        public double View { get; }

        /// <summary>内容的右边（最后一列对照，没有对照时是间隔列）。</summary>
        public float Right => RefCount > 0 ? RefX(RefCount - 1) + (RefLaneW * Keys) : GapX + GapColumn;

        public float RefX(int i) => RefsX + (i * ((RefLaneW * Keys) + RefGap));

        public float Y(double t) => At((float)((t - View) * Pps));

        public double TimeAt(float y) => View + (Distance(y) / Pps);

        public float LaneX(float lane) => LanesX + (lane * LaneW);

        public Rect LaneBox(float lane, float y) => new(LanesX + (lane * LaneW) + 6, y - 8, LaneW - 12, 16);

        /// <summary>x 落在当前手序的哪条轨道；不在轨道上为 -1。</summary>
        public int LaneAt(float x) => x < LanesX || x >= LanesX + LanesW ? -1 : (int)((x - LanesX) / LaneW);

        public static float LaneWidth(int keys) => keys switch { 4 => 84f, 6 => 64f, _ => 52f };

        public static float RefLaneWidth(int keys) => keys switch { 4 => 26f, 6 => 18f, _ => 14f };

        /// <summary>放下 refCount 列对照时整块要多宽（编辑页按它居中）。</summary>
        public static float Width(int keys, int refCount) =>
            RulerWidth + (LaneWidth(keys) * keys) + 18 + GapColumn + (refCount * ((RefLaneWidth(keys) * keys) + 26)) + 8;
    }

    /// <param name="reveal">打开编辑页时音符区从判定线往上展开到哪（0–1）。</param>
    internal LaneFlow SampleFlow { get; private set; }

    private void Field(EditSession s, Rect area, float reveal)
    {
        if (reveal <= 0.001f)
        {
            return;
        }

        var doc = s.Doc;
        var tab = s.Tab;
        var refs = _shownRefs;
        TrackRefs(refs);

        // 展开：外层组只露出判定线往上的一截，里层组把坐标挪回整块音符区
        var flow = Motion.Flow("ed:flow", s.Upward, reveal < 0.1f);
        SampleFlow = flow;
        var top = area.y + ((1 - flow.Position) * area.height * (1 - reveal));
        GUI.BeginGroup(new Rect(area.x, top, area.width, area.height * reveal));
        GUI.BeginGroup(new Rect(0, area.y - top, area.width, area.height));
        var savedAlpha = Alpha;
        var savedPainter = Painter.Alpha;
        Alpha = savedAlpha * Mathf.Clamp01(reveal * 1.6f) * Mathf.Lerp(0.25f, 1, Build(_fieldAt, 0, 0.4f));
        Painter.Alpha = Alpha; // 面板样式的音符、接收器走 Painter 的透明度
        var savedClip = _ui.Clip;
        _ui.Clip = new Rect(0, 0, area.width, area.height);
        try
        {
            // 仅改变纵向音符间距。绘制、点选和框选共用当前倍率，音乐时钟始终独立。
            var pps = Motion.Reduced ? s.PixelsPerSecond : Motion.Animate("ed:pps", s.PixelsPerSecond, Motion.Press);
            var l = new FieldLayout(area, doc.Keys, refs.Count, pps, s.ViewTime, flow, flow.Upward);
            _fieldSpan = ((area.height - HeadHeight - l.FullTravel) / l.Pps, l.FullTravel / l.Pps);

            // 整块音符区一张底（和右栏卡片同一种颜色），当前手序的轨道、各列对照只在上面再浅浅分出来
            // （2026-12-14 用户：当前手序列和对照列底色深浅不一，像几块半透明叠在一起）
            Fill(new Rect(l.LanesX - 14, 0, l.Right - l.LanesX + 28, area.height), CardFill, 16);
            Stroke(new Rect(l.LanesX - 14, 0, l.Right - l.LanesX + 28, area.height), CardEdge, 1, 16);
            Fill(new Rect(l.LanesX - 4, HeadHeight, l.LanesW + 8, area.height - HeadHeight), With(Color.white, 0.025f), 10);
            var laneTop = HeadHeight + ((area.height - HeadHeight - l.FullTravel) * flow.Position);
            for (var lane = 1; lane < l.Keys; lane++)
            {
                Fill(new Rect(l.LaneX(lane), laneTop, 1, l.FullTravel), With(Color.white, l.Keys > 4 && lane * 2 == l.Keys ? 0.1f : 0.035f));
            }

            for (var i = 0; i < l.RefCount; i++)
            {
                Fill(new Rect(l.RefX(i) - 4, HeadHeight, (l.RefLaneW * l.Keys) + 8, area.height - HeadHeight), With(Color.white, 0.018f * RefAlpha(refs[i])), 8);
            }

            // 音符只画到判定线（越过判定线半个音符就不画，不压在接收器下面的键名上）
            // 判定线只绘制一次。转向途中，两侧各自保持音符间距；输入始终只认较清晰的一侧。
            var weight = l.Up ? flow.Up : flow.Down;
            var other = weight < 1 ? new FieldLayout(area, doc.Keys, refs.Count, l.Pps, l.View, flow, !l.Up) : default;
            if (weight < 1)
            {
                FieldStream(s, other, refs, 1 - weight, true);
            }

            FieldStream(s, l, refs, weight, true);

            // 同面板的先后：节拍线、接收器底下的光、接收器，再是按住中的长按和音符（压在接收器上）
            PageLine(s, l);
            LaneStates(s, l, s.ViewTime);
            Judge(s, l);
            if (weight < 1)
            {
                FieldStream(s, other, refs, 1 - weight, false);
            }

            FieldStream(s, l, refs, weight, false);
            if (_boxing)
            {
                var y0 = l.Y(Math.Max(_boxStart, _boxEnd));
                var y1 = l.Y(Math.Min(_boxStart, _boxEnd));
                var box = new Rect(l.LaneX(_boxFirst), Mathf.Min(y0, y1), (_boxLast - _boxFirst + 1) * l.LaneW, Mathf.Abs(y1 - y0));
                Fill(box, With(Accent, 0.08f), 6);
                Stroke(box, With(Accent, 0.45f), 1, 6);
            }

            Heads(s, tab, l, refs);
            FieldInput(s, l, refs);
        }
        finally
        {
            _ui.Clip = savedClip;
            Alpha = savedAlpha;
            Painter.Alpha = savedPainter;
            GUI.EndGroup();
            GUI.EndGroup();
        }

        if (_pageHelp > 0 && Repaint) DrawPageHelp(area);
        if (reveal < 1 && !Motion.Reduced)
        {
            // 展开的前沿一道淡光
            Glow(new Rect(area.x - 40, (s.Upward ? area.y + area.height * reveal : top) - 18, area.width * 0.6f, 36), With(Ok, 0.25f * (1 - reveal)));
        }
    }

    private void FieldStream(EditSession s, in FieldLayout l, List<string> refs, float weight, bool grid)
    {
        // 点选、框选、拖动由 FieldInput / PageLine 处理，音符和网格只在重画时计算。
        if (!Repaint) return;
        var half = (LaneView.EditorNoteBounds(l.Skins, 0, l.LaneW, 0).height / 2) + 2;
        var clip = l.Up ? new Rect(0, l.JudgeY - half, l.Area.width, l.Travel + half)
            : new Rect(0, 0, l.Area.width, l.JudgeY + half);
        var saved = Alpha;
        var interactive = _ui.Interactive;
        _ui.Interactive &= l.Flow.Upward == l.Up;
        Alpha = Painter.Alpha = saved * weight;
        GUI.BeginGroup(clip);
        GUI.BeginGroup(new Rect(0, -clip.y, l.Area.width, l.Area.height));
        try
        {
            var t0 = l.View - (40 / l.Pps);
            var t1 = l.View + ((l.Travel + 20) / l.Pps);
            if (grid)
            {
                BeatLines(s, l, t0, t1);
                Watermark(s, l);
            }
            else
            {
                ActiveHolds(s, l);
                Notes(s, l, refs, t0, t1);
            }
        }
        finally
        {
            GUI.EndGroup();
            GUI.EndGroup();
            Alpha = Painter.Alpha = saved;
            _ui.Interactive = interactive;
        }
    }

    private float _pageHelp;
    private float _pageHandleY;
    private float _pageGrabOffset;
    private float _pageIntroUntil;
    private bool _pageIntroduced;
    private int _pageControl;

    private void PageLine(EditSession s, FieldLayout l)
    {
        _pageHelp = 0;
        var settings = Main.Settings;
        if (_dragPageLine && GUIUtility.hotControl != _pageControl)
        {
            _dragPageLine = false;
            _preferencesChanged = true;
        }
        if (_player.Playing || !settings.EditorAutoAdvance || !settings.EditorShowPageLine ||
            (!_dragPageLine && s.Tab.Selected.Count == 0 && !_drawer))
        {
            if (_dragPageLine && GUIUtility.hotControl == _pageControl) _ui.ReleasePointer();
            if (_dragPageLine) _preferencesChanged = true;
            _dragPageLine = false;
            return;
        }

        var y = l.JudgeY + (2 * l.Flow.Position - 1) * l.FullTravel * Mathf.Clamp(settings.EditorPagePercent, 20, 95) / 100f;
        var handle = new Rect(l.LanesX - 94, y - 23, 88, 46);
        var e = Event.current;
        var id = GUIUtility.GetControlID(FocusType.Passive);
        var over = _ui.Interactive && handle.Contains(e.mousePosition);
        if (!_pageIntroduced && _ui.Interactive && Repaint)
        {
            _pageIntroduced = true;
            _pageIntroUntil = Now + 5;
        }
        if (e.type == EventType.MouseDown && e.button == 0 && over)
        {
            _ui.CapturePointer(_pageControl = id);
            _pageGrabOffset = e.mousePosition.y - y;
            _dragPageLine = true;
            e.Use();
        }
        else if (_dragPageLine && e.type is EventType.MouseDrag or EventType.MouseUp)
        {
            settings.EditorPagePercent = Mathf.Clamp(Mathf.RoundToInt(l.Distance(e.mousePosition.y - _pageGrabOffset) * 100 / l.FullTravel), 20, 95);
            if (e.type == EventType.MouseUp)
            {
                _dragPageLine = false;
                _ui.ReleasePointer();
                _preferencesChanged = true;
                _pageIntroUntil = 0;
            }
            e.Use();
        }

        if (!Repaint) return;
        var light = Motion.Animate("ed:pageHandle", over || _dragPageLine ? 1 : 0, Motion.Feedback);
        _pageHelp = Motion.Animate("ed:pageHelp", _ui.Interactive && (over || _dragPageLine || Now < _pageIntroUntil) ? 1 : 0, Motion.Feedback);
        _pageHandleY = y;
        var blue = new Color(0.40f, 0.79f, 1f);
        var line = With(blue, 0.76f + light * 0.22f);
        Fill(new Rect(l.LanesX, y - 4, l.LanesW, 8), With(blue, 0.055f + light * 0.05f), 4);
        for (float offset = 0; offset < l.LanesW; offset += 14)
            Fill(new Rect(l.LanesX + offset, y - 1, Mathf.Min(9, l.LanesW - offset), 2), line, 1);
        Fill(new Rect(handle.xMax, y - 1, 10, 2), line);
        Circle(new Vector2(l.LanesX, y), 3.5f, blue);
        Fill(handle, new Color(0.065f, 0.14f, 0.21f), 11);
        Fill(handle, With(blue, 0.05f + light * 0.20f), 11);
        Stroke(handle, With(blue, 0.48f + light * 0.45f), 1, 11);
        for (var i = 0; i < 6; i++)
            Circle(new Vector2(handle.x + 9 + i % 2 * 4, y - 5 + i / 2 * 5), 1.2f, blue);
        var text = new Rect(handle.x + 17, handle.y + 3, handle.width - 21, 20);
        var title = Lang.T("自动翻页");
        Label(text, title, Measure(title, 13, bold: true).x > text.width - 4 ? 12 : 13, Text, bold: true, anchor: TextAnchor.MiddleCenter);
        text.y += 19;
        Label(text, settings.EditorPagePercent + "%", 13, blue, Face.Mono, true, TextAnchor.MiddleCenter);
    }

    // 放在轨道外，窄屏空间不足时用同一段悬停提示，避免遮住音符。
    private void DrawPageHelp(Rect area)
    {
        var message = Lang.T("改键后，选中的音符到达这条线就会翻页。上下拖动可调整位置。");
        var w = Mathf.Min(234, area.x - 32);
        if (w < 150)
        {
            _ui.KeyTip("pageLine", new Rect(area.x + 2, area.y + _pageHandleY - 23, 88, 46), message);
            return;
        }
        var h = WrappedHeight(message, 13, w - 28) + 24;
        var box = new Rect(area.x - w - 10 - Motion.Move((1 - _pageHelp) * 8),
            Mathf.Clamp(area.y + _pageHandleY - h / 2, area.y, area.yMax - h), w, h);
        var saved = Alpha;
        Alpha *= _pageHelp;
        Fill(box, CardFill, 12);
        Stroke(box, With(Painter.Blue, 0.24f), 1, 12);
        Label(new Rect(box.x + 14, box.y + 12, w - 28, h - 24), message, 13, Text2, wrap: true);
        Alpha = saved;
    }

    private static void BeatLines(EditSession s, FieldLayout l, double t0, double t1)
    {
        var beats = s.Snapshot.Beats;
        var grid = Main.Settings.EditorGrid;
        void Draw(double at, bool measure, int number, double length)
        {
            var y = l.Y(at);
            if (l.Distance(y) >= -2 && l.Distance(y) <= l.Travel && (measure || grid != 1))
            {
                Fill(new Rect(l.LanesX, y, l.Right - l.LanesX, 1), With(Color.white, measure ? 0.13f : 0.055f));
                if (measure && y > HeadHeight + 18)
                    Label(new Rect(l.LanesX + 6, y - 17, 60, 16), TextCache.Int(number), 11, With(Text3, 0.85f), Face.Mono);
            }

            if (!(length > 0)) return;
            var parts = EditMeter.Subdivisions(s.Doc.Notes, s.FirstAtOrAfter(at), at, length, length * l.Pps, grid);
            for (var j = 1; j < parts; j++)
            {
                y = l.Y(at + j * length / parts);
                if (l.Distance(y) >= 0 && l.Distance(y) <= l.Travel)
                    Fill(new Rect(l.LanesX, y, l.Right - l.LanesX, 1), With(Color.white, 0.032f));
            }
        }

        if (beats.Count < 2 && s.TemporaryBpm > 0)
        {
            var length = 60 / s.TemporaryBpm;
            var first = s.Doc.Notes[0].Start;
            for (var i = Math.Max(0, (int)Math.Floor((t0 - first) / length)); first + i * length <= t1; i++)
                Draw(first + i * length, i % 4 == 0, i / 4 + 1, length);
            return;
        }

        for (var i = Math.Max(0, EditTimeline.LastAtOrBefore(beats, t0)); i < beats.Count && beats[i].Time <= t1; i++)
            Draw(beats[i].Time, beats[i].IsMeasure, s.MeasureNumbers[i], i + 1 < beats.Count ? beats[i + 1].Time - beats[i].Time : 0);
    }

    /// <summary>判定线这里是第几小节：大号淡色数字垫在轨道里、判定线上方（示意页 v2 的「83」），整个落在轨道里不被裁。</summary>
    private static void Watermark(EditSession s, in FieldLayout l)
    {
        var i = EditTimeline.LastAtOrBefore(s.Snapshot.Beats, l.View + 0.0001);
        if (i < 0)
        {
            return;
        }

        Label(new Rect(l.LanesX + 12, l.Up ? l.JudgeY + 36 : l.JudgeY - 132, l.LanesW - 24, 96), TextCache.Int(s.MeasureNumbers[i]), 52, With(Color.white, 0.05f), Face.Display,
            anchor: TextAnchor.LowerLeft);
    }

    private void Notes(EditSession s, in FieldLayout l, List<string> refs, double t0, double t1)
    {
        var doc = s.Doc;
        var tab = s.Tab;
        var notes = doc.Notes;
        var mouse = Event.current.mousePosition;
        var hoverNote = _ui.Interactive && _ui.Clip.Contains(mouse) ? NoteAt(s, l, mouse, refs.Count) : (-1, -1);
        var lastGapY = float.MaxValue;
        for (var i = s.FirstAtOrAfter(t0 - Math.Max(4, MaxHold(doc))); i < notes.Count && notes[i].HintTime <= t1; i++)
        {
            var n = notes[i];
            var y = l.Y(n.HintTime);
            if (l.Distance(y) > l.Travel + 40)
            {
                continue;
            }

            var selected = tab.Selected.Contains(i);
            var color = NoteColor(n);
            if (l.Distance(y) < -40)
            {
                // 头已经过了判定线：按过的长按由 ActiveHolds 画在接收器上；暂停时选中的不算按过（见 Passed），
                // 长按的尾巴可能还在画面里，照常画（2026-12-14 主会话审查：往后拖到头越过判定线 40 像素以上，整条长按消失）
                if (!Passed(s, i, s.ViewTime) && l.Distance(l.Y(n.HintTime + LongestHold(n))) >= -40)
                {
                    NoteLanes(s, l, i, y, selected, color, hoverNote);
                }

                continue;
            }

            if (!Passed(s, i, s.ViewTime))
            {
                NoteLanes(s, l, i, y, selected, color, hoverNote);
            }

            // 间隔（和前一个音符；挤在一起时跳过，免得字叠在一起）
            if (i > 0 && Mathf.Abs(lastGapY - y) >= 18)
            {
                var gap = n.HintTime - notes[i - 1].HintTime;
                var ms = Mathf.RoundToInt((float)(gap * 1000));
                var fraction = EditTimeline.Fraction(s.BeatsBetween(notes[i - 1].Start, n.Start), 1);
                Label(new Rect(l.GapX, y - 9, 44, 18), TextCache.Int(ms), 12, Text3, Face.Mono);
                if (fraction.Length > 0)
                {
                    Label(new Rect(l.GapX + 44, y - 9, 50, 18), fraction, 12, With(Text3, 0.7f), Face.Mono);
                }

                lastGapY = y;
            }

            // 对照：和当前一样的压暗，不一样的亮起来、底下垫一道
            var a0 = Alpha;
            for (var k = 0; k < l.RefCount; k++)
            {
                var r = doc.ReferenceLanes(n, refs[k]);
                if (r == null)
                {
                    continue;
                }

                Alpha = a0 * RefAlpha(refs[k]);

                var x = l.RefX(k);
                var same = EditTab.SameLanes(r, n.Lanes);
                if (!same)
                {
                    Fill(new Rect(x - 4, y - 9, (l.RefLaneW * l.Keys) + 8, 18), With(Color.white, 0.05f), 4);
                }

                for (var p = 0; p < r.Count; p++)
                {
                    var press = r[p];
                    Fill(new Rect(x + (press.Lane * l.RefLaneW) + 2, y - 4, l.RefLaneW - 4, 8), With(color, same ? 0.25f : 0.95f), 3);
                }
            }

            Alpha = a0;
        }
    }

    /// <summary>
    /// 当前手序一列里的一个音符（还没到判定线的；到了的同面板一样按掉，见 <see cref="Passed"/>）：选中、待检查、改过的标记，多押连线，各个键。
    /// </summary>
    private void NoteLanes(EditSession s, in FieldLayout l, int i, float y, bool selected, Color color, (int Note, int Lane) hoverNote)
    {
        var n = s.Doc.Notes[i];
        // 选中：这一行在轨道里垫一道这个音符颜色的渐变（原来在轨道左边画一个空的深色块）
        if (selected)
        {
            Gradient(new Rect(l.LanesX - 4, y - 18, l.LanesW + 8, 36), With(color, 0.16f), With(color, 0.02f), 8);
        }

        // 待检查：黄色虚线框住这一行；改过的：左边一道绿
        if (n.NeedsReview)
        {
            Dashed(new Rect(l.LanesX - 2, y - 15, l.LanesW + 4, 30), With(Warn, 0.85f));
        }

        if (n.Changed)
        {
            Fill(new Rect(l.LanesX - 14, y - 7, 4, 14), With(Ok, 0.9f), 2);
        }

        // 多押之间连一道细线
        if (n.Lanes.Count > 1)
        {
            var a = l.LaneX(DrawnLane(n, 0, n.Lanes[0].Lane)) + (l.LaneW / 2);
            var b = l.LaneX(DrawnLane(n, n.Lanes.Count - 1, n.Lanes[n.Lanes.Count - 1].Lane)) + (l.LaneW / 2);
            Fill(new Rect(a, y - 1, b - a, 2), With(color, 0.35f));
        }

        var ripple = selected ? RippleFor(i) : null;
        for (var j = 0; j < n.Lanes.Count; j++)
        {
            var press = n.Lanes[j];
            var lane = DrawnLane(n, j, press.Lane);
            var x = l.LaneX(lane);
            var bounds = LaneView.EditorNoteBounds(l.Skins, x, l.LaneW, y);
            var radius = LaneView.EditorNoteRadius(l.Skins, bounds);
            var dragging = Dragging(n, j);
            var hover = hoverNote.Item1 == i && hoverNote.Item2 == press.Lane;
            var tail = press.Hold > 0 ? y - l.Y(n.HintTime + press.Hold) : 0;
            if (dragging && _dragTo != _dragFrom)
            {
                // 落点：松手后滑进的轨道描一圈
                var ghost = LaneView.EditorNoteBounds(l.Skins, l.LaneX(_dragTo), l.LaneW, y);
                Stroke(Grow(ghost, 4), With(Color.white, 0.45f), 2, LaneView.EditorNoteRadius(l.Skins, ghost) + 4);
            }

            if (selected)
            {
                Glow(new Rect(bounds.x - 14, bounds.y - 12, bounds.width + 28, bounds.height + 24), With(color, 0.45f));
            }

            LaneView.EditorNote(l.Skins, x, l.LaneW, y, press.Lane, l.Keys, hover || dragging ? Color.Lerp(color, Color.white, 0.25f) : color, tail);
            if (selected)
            {
                Stroke(Grow(bounds, 4), Color.white, 2, radius + 4);
            }

            if (ripple is { } rp)
            {
                Stroke(Grow(bounds, 4 + rp.Grow), With(Color.white, rp.Alpha), 1.5f, radius + 4 + rp.Grow);
            }
        }
    }

    /// <summary>音符第 index 个键是不是正被鼠标拖着（拖出 5 像素以后才算，只是点一下不动）。</summary>
    private bool Dragging(EditNote note, int index) =>
        _dragX >= 0 && _dragNote == note.Id && index < note.Lanes.Count && note.Lanes[index].Lane == _dragFrom;

    /// <summary>音符第 index 个键画在哪条轨道上：正被拖着的跟着鼠标，其余的见 <see cref="LaneOf"/>（换键后滑过去）。</summary>
    private float DrawnLane(EditNote note, int index, int lane) => Dragging(note, index) ? _dragX : LaneOf(note, index, lane);

    /// <summary>记下每列对照什么时候开始显示（新勾上的一列淡入；取消的清掉，下次勾上再淡入）。</summary>
    private void TrackRefs(List<string> refs)
    {
        foreach (var k in refs)
        {
            if (!_refSince.ContainsKey(k))
            {
                _refSince[k] = Now;
            }
        }

        _refGone.Clear();
        foreach (var k in _refSince.Keys)
        {
            if (!refs.Contains(k))
            {
                _refGone.Add(k);
            }
        }

        foreach (var k in _refGone)
        {
            _refSince.Remove(k);
        }
    }

    private float RefAlpha(string key) => _refSince.TryGetValue(key, out var at) ? Build(at, 0, 0.35f) : 1;

    /// <summary>
    /// 第 i 个音符在 t 时是否已经按过（同面板：到判定线就按掉，不再画音符，长按改由 <see cref="ActiveHolds"/> 画在接收器上）。
    /// 正好停在判定线上的不算；暂停时选中的音符照常画出来，免得看不到选中了什么。
    /// </summary>
    private bool Passed(EditSession s, int i, double t) =>
        t - s.Doc.Notes[i].HintTime > 0.0001 && (_player.Playing || !s.Tab.Selected.Contains(i));

    /// <summary>这个音符最长的长按（秒，没有长按为 0）。</summary>
    private static double LongestHold(EditNote n)
    {
        var hold = 0.0;
        foreach (var p in n.Lanes)
        {
            hold = Math.Max(hold, p.Hold);
        }

        return hold;
    }

    /// <summary>文档里最长的长按（秒）：往回找按住中的长按找到这里为止（长按跟着键走，换键不改变它）。</summary>
    private double MaxHold(EditDocument doc)
    {
        if (!ReferenceEquals(doc, _holdDoc))
        {
            _holdDoc = doc;
            _maxHold = 0;
            foreach (var n in doc.Notes)
            {
                foreach (var p in n.Lanes)
                {
                    _maxHold = Math.Max(_maxHold, p.Hold);
                }
            }
        }

        return Math.Min(_maxHold, Holds.MaxHoldSeconds);
    }

    /// <summary>
    /// t 时每条轨道的样子（同面板打歌时的效果，按满打算：每个音符在判定线上按下）：命中闪光（<see cref="LaneView.FlashSeconds"/> 内淡掉）、
    /// 按下（按住 <see cref="PressSeconds"/>，长按按到松开）、按住中的长按。只由谱面时间算出来，往回拖也对，不读真实的按键。
    /// </summary>
    private void LaneStates(EditSession s, in FieldLayout l, double t)
    {
        Array.Clear(_autoPressed, 0, _autoPressed.Length);
        Array.Clear(_autoHeld, 0, _autoHeld.Length);
        Array.Clear(_autoFlash, 0, _autoFlash.Length);
        _activeHolds.Clear();
        var notes = s.Doc.Notes;
        var reach = Math.Max(MaxHold(s.Doc), Math.Max(PressSeconds, LaneView.FlashSeconds));
        // 从最近按下的往前找：每条轨道先找到的是最近一次（同面板 Flash 记最近一次命中）
        for (var i = Math.Min(s.FirstAtOrAfter(t), notes.Count) - 1; i >= 0 && t - notes[i].HintTime <= reach; i--)
        {
            if (!Passed(s, i, t))
            {
                continue;
            }

            var n = notes[i];
            var dt = t - n.HintTime;
            var color = NoteColor(n);
            for (var j = 0; j < n.Lanes.Count; j++)
            {
                var p = n.Lanes[j];
                // 换键滑动中的键：闪光、按下、长按染色跟着它画在哪条轨道（四舍五入），和长按身体对得上（2026-12-14 主会话审查）
                var lane = Mathf.Clamp(Mathf.RoundToInt(LaneOf(n, j, p.Lane)), 0, _autoFlash.Length - 1);
                if (p.Lane < 0 || p.Lane >= _autoFlash.Length)
                {
                    continue;
                }

                if (dt < LaneView.FlashSeconds && _autoFlash[lane] <= 0)
                {
                    _autoFlash[lane] = 1 - (float)(dt / LaneView.FlashSeconds);
                    _autoFlashColor[lane] = color;
                }

                if (dt < Math.Max(p.Hold, PressSeconds))
                {
                    _autoPressed[lane] = true;
                }

                if (p.Hold > 0 && dt < p.Hold)
                {
                    _autoHeld[lane] ??= color;
                    _activeHolds.Add((i, j, color, (float)((p.Hold - dt) * l.Pps)));
                }
            }
        }
    }

    /// <summary>按住中的长按（同面板）：身体下端钉在接收器上、上端随时间往下缩，头停在接收器上亮一档。</summary>
    private void ActiveHolds(EditSession s, in FieldLayout l)
    {
        var notes = s.Doc.Notes;
        var time = (float)s.ViewTime;
        foreach (var (i, j, color, tail) in _activeHolds)
        {
            var n = notes[i];
            var lane = n.Lanes[j].Lane;
            LaneView.EditorActiveHold(l.Skins, l.LaneX(LaneOf(n, j, lane)), l.LaneW, l.JudgeY, lane, l.Keys, color, l.Sign * tail, time);
        }
    }

    /// <summary>这条轨道的闪光：谱面时间到了的命中闪光和刚改到这条轨道的改键闪光，取亮的那个（改键闪光用选中音符的颜色）。</summary>
    private (float Flash, Color Color) LaneFlash(int lane, Color marked)
    {
        var auto = lane < _autoFlash.Length ? _autoFlash[lane] : 0;
        var edit = lane < _laneFlash.Length ? Mathf.Clamp01(1 - ((Now - _laneFlash[lane]) / 0.3f)) : 0;
        return auto >= edit ? (auto, lane < _autoFlashColor.Length ? _autoFlashColor[lane] : marked) : (edit, marked);
    }

    private static Rect Grow(Rect r, float by) => new(r.x - by, r.y - by, r.width + (by * 2), r.height + (by * 2));

    /// <summary>虚线框（待检查）：四条边分段画。</summary>
    private static void Dashed(Rect r, Color c)
    {
        const float dash = 6;
        const float gap = 4;
        for (var x = r.x; x < r.xMax; x += dash + gap)
        {
            var w = Mathf.Min(dash, r.xMax - x);
            Fill(new Rect(x, r.y, w, 1.5f), c);
            Fill(new Rect(x, r.yMax - 1.5f, w, 1.5f), c);
        }

        for (var y = r.y; y < r.yMax; y += dash + gap)
        {
            var h = Mathf.Min(dash, r.yMax - y);
            Fill(new Rect(r.x, y, 1.5f, h), c);
            Fill(new Rect(r.xMax - 1.5f, y, 1.5f, h), c);
        }
    }

    /// <summary>
    /// 判定线和接收器（下落面板的样子，点接收器等于按这条轨道的键）、判定线这里的时间。
    /// 接收器亮起只表示按下或命中（同面板）；选中音符按的轨道在接收器下方画一道音符颜色的短色条（2026-12-14 用户：原来接收器染色，
    /// 选中后一直亮着像卡键，也会和打击效果混在一起），播放时不画。刚改到某条轨道时接收器闪一下。
    /// </summary>
    private void Judge(EditSession s, in FieldLayout l)
    {
        var unit = LaneView.EditorUnit(l.LaneW);
        Glow(new Rect(l.LanesX - 30, l.JudgeY - 16, l.LanesW + 60, 32), With(Ok, 0.16f));
        LaneView.EditorJudgeLine(l.LanesX, l.LanesW, l.JudgeY, unit);
        Fill(new Rect(l.LanesX + l.LanesW + 4, l.JudgeY, l.Right - l.LanesX - l.LanesW, 1), With(Color.white, 0.1f));
        Label(new Rect(0, l.JudgeY - 10, RulerWidth - 20, 20), EditTimeline.Clock(s.ViewTime).Substring(0, 8), 12, With(Ok, 0.9f), Face.Mono, true,
            TextAnchor.MiddleRight);

        var single = s.Tab.Single;
        if (single != null)
        {
            Ripple(single.Id);
        }

        var below = LaneView.EditorReceptorBelow(l.Skins, l.LaneW);
        var marked = single != null ? NoteColor(single) : Color.white;

        // 光柱、柔光先全部画完再画接收器（同面板），免得后一条轨道的光盖住前一个接收器；
        // 改键闪光和命中闪光一样带光柱、柔光（2026-12-14 主会话审查：原来只闪接收器）
        for (var lane = 0; lane < l.Keys && lane < _autoFlash.Length; lane++)
        {
            var (flash, flashColor) = LaneFlash(lane, marked);
            LaneView.EditorLaneGlow(l.Skins, l.LaneX(lane), l.LaneW, l.JudgeY, _autoHeld[lane], flash, flashColor, (float)s.ViewTime, l.Flow);
        }

        for (var lane = 0; lane < l.Keys; lane++)
        {
            var x = l.LaneX(lane);
            var hit = new Rect(x + 2, Mathf.Lerp(l.JudgeY + 10, l.JudgeY - below - 4, l.Flow.Up), l.LaneW - 4, below - 6);
            var hover = _ui.Hover("lane" + lane, hit);
            var clicked = _ui.Click(hit, out var pressed);
            var label = lane < s.Doc.KeyLabels.Count ? KeyBindings.Display(s.Doc.KeyLabels[lane]) : (lane + 1).ToString();
            // 接收器亮起只表示按下或命中，同面板：谱面时间到了这条轨道的音符（LaneStates）、鼠标按住接收器、刚用这条轨道的键改了音符；
            // 选中音符用的轨道在接收器下方另画色条，播放时不画
            var held = lane < _autoHeld.Length ? _autoHeld[lane] : null;
            var (flash, flashColor) = LaneFlash(lane, marked);
            LaneView.EditorReceptor(l.Skins, x, l.LaneW, l.JudgeY, lane, l.Keys, pressed || (lane < _autoPressed.Length && _autoPressed[lane]), held,
                flash, flashColor, label, l.Flow);
            if (!_player.Playing && single != null && single.Lanes.Any(p => p.Lane == lane))
            {
                LaneView.EditorLaneMarker(l.Skins, x, l.LaneW, l.JudgeY, marked, l.Flow);
            }
            else if (hover > 0.01f)
            {
                LaneView.EditorLaneMarker(l.Skins, x, l.LaneW, l.JudgeY, Color.white.WithAlpha(0.35f * hover), l.Flow); // 悬停：同一位置一道淡白色条，表示可点
            }

            if (clicked)
            {
                LaneKey(s, lane);
            }
        }
    }

    /// <summary>
    /// 每一列的标题（盖在音符上面，下面一段渐隐，只铺到内容的宽度）：当前手序和作者、间隔、对照。
    /// 对照标题两行：名字、和当前不同的地方有几处（原来数字紧跟在名字后面，看不出意思）；有选中的音符时点标题把这一列套用到选中的音符。
    /// </summary>
    private void Heads(EditSession s, EditTab tab, in FieldLayout l, List<string> refs)
    {
        // 表头盖在滚动的音符上面：和音符区同一种颜色、更实，下面一段渐隐
        var x0 = l.LanesX - 13;
        var width = l.Right - l.LanesX + 26;
        var band = new Color(CardFill.r, CardFill.g, CardFill.b, 0.97f);
        for (var i = 0; i < 6; i++)
        {
            Fill(new Rect(x0, HeadHeight + (i * 4), width, 4), With(band, 0.6f - (i * 0.1f)));
        }

        Fill(new Rect(x0, 1, width, HeadHeight - 1), band, 15);
        var author = s.Doc.Author.Length > 0 ? CustomFingering.PlainText(s.Doc.Author) : Lang.T("未署名");
        var current = Lang.T("当前手序") + (s.Mode is not { } mode ? "" : " · " + EditSession.RefName(s.ClassicPlan ? "plan" : EditSession.AccentKey(mode)));
        Label(new Rect(l.LanesX, 6, l.LanesW, 22), current, 14, Text, bold: true);
        Label(new Rect(l.LanesX, 26, l.LanesW, 18), Ellipsize(author + "  " + s.Doc.Keys + "K", 12, l.LanesW), 12, Text3);
        Label(new Rect(l.GapX, 6, FieldLayout.GapColumn, 22), Lang.T("间隔"), 12, Text3);
        for (var k = 0; k < l.RefCount; k++)
        {
            var x = l.RefX(k);
            var w = l.RefLaneW * l.Keys;
            var head = new Rect(x - 4, 3, w + 8, HeadHeight - 6);
            var can = tab.Selected.Count > 0;
            var hover = can ? _ui.Hover("rh" + refs[k], head) : 0;
            if (hover > 0.01f)
            {
                Fill(head, With(Color.white, 0.06f * hover), 7);
            }

            var a0 = Alpha;
            Alpha = a0 * RefAlpha(refs[k]);
            var diff = tab.RefDiff(refs[k]);
            Label(new Rect(x, 6, w, 20), Ellipsize(ReferenceTitle(s, refs[k]), 12, w), 12, Mix(Text2, Text, hover));
            var note = diff > 0 ? Lang.T("{0} 处不同", diff) : Lang.T("与当前一致");
            Label(new Rect(x, 25, w, 18), Ellipsize(note, 11, w), 11, diff > 0 ? Gold : Text3);
            Alpha = a0;
            if (can && _ui.Click(head))
            {
                ApplyReference(s, refs[k], whole: false);
            }
        }
    }

    /// <summary>鼠标下的音符和键：在当前手序里按轨道和时间认（音符上下 9 像素内）；在对照列和间隔列里只按时间认，键为 -1。</summary>
    private static (int Note, int Lane) NoteAt(EditSession s, in FieldLayout l, Vector2 p, int refCount)
    {
        var right = l.Right;
        if (!l.InField(p.y) || p.x < l.LanesX - 18 || p.x > right)
        {
            return (-1, -1);
        }

        var lane = l.LaneAt(p.x);
        var notes = s.Doc.Notes;
        var t = l.TimeAt(p.y);
        var best = -1;
        var bestD = 10f;
        for (var i = Math.Max(0, s.FirstAtOrAfter(t - (12 / l.Pps)) - 1); i < notes.Count && notes[i].HintTime <= t + (12 / l.Pps); i++)
        {
            var d = Mathf.Abs(l.Y(notes[i].HintTime) - p.y);
            if (d >= bestD)
            {
                continue;
            }

            if (lane >= 0 && !notes[i].Lanes.Any(x => x.Lane == lane))
            {
                continue; // 在轨道上点：只认这条轨道上有键的音符
            }

            best = i;
            bestD = d;
        }

        return (best, best >= 0 && lane >= 0 ? lane : -1);
    }

    private void FieldInput(EditSession s, in FieldLayout l, List<string> refs)
    {
        var e = Event.current;
        var id = GUIUtility.GetControlID(FocusType.Passive);
        var tab = s.Tab;
        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown when e.button == 0 && _ui.Interactive && _ui.Clip.Contains(e.mousePosition)
                && l.InField(e.mousePosition.y):
                {
                    var (note, lane) = NoteAt(s, l, e.mousePosition, refs.Count);
                    _pressAt = e.mousePosition;
                    if (note >= 0)
                    {
                        if (Ctrl)
                        {
                            tab.Toggle(note);
                        }
                        else if (Shift)
                        {
                            tab.Select(note, extend: true);
                        }
                        else if (!tab.Selected.Contains(note))
                        {
                            tab.Select(note);
                        }

                        _dragNote = lane >= 0 ? note : -1;
                        _laneVelocity.Begin(lane, Time.realtimeSinceStartup);
                        _dragFrom = lane;
                        _dragTo = lane;
                    }
                    else if (e.mousePosition.x >= l.LanesX - 18)
                    {
                        _boxing = true;
                        _boxFirst = 0;
                        _boxLast = l.Keys - 1;
                        _boxStart = _boxEnd = l.TimeAt(e.mousePosition.y);
                    }

                    _ui.CapturePointer(id);
                    e.Use();
                    break;
                }

            case EventType.MouseDrag when _ui.Interactive && GUIUtility.hotControl == id:
                if (_dragNote >= 0 && (_dragX >= 0 || Mathf.Abs(e.mousePosition.x - _pressAt.x) > 5))
                {
                    // 拖着的键跟着鼠标横着走（只动横向，时间不变），落点是它中线最近的轨道
                    _dragX = Mathf.Clamp(_dragFrom + ((e.mousePosition.x - _pressAt.x) / l.LaneW), 0, l.Keys - 1);
                    _laneVelocity.Sample(_dragX, Time.realtimeSinceStartup);
                    _dragTo = Mathf.RoundToInt(_dragX);
                }
                else if (_boxing)
                {
                    var distance = l.Distance(e.mousePosition.y);
                    _boxEnd = l.View + Mathf.Clamp(distance, 0, l.Travel) / l.Pps;
                    var startLane = l.LaneAt(_pressAt.x);
                    if (startLane >= 0)
                    {
                        var endLane = Mathf.Clamp(Mathf.FloorToInt((e.mousePosition.x - l.LanesX) / l.LaneW), 0, l.Keys - 1);
                        _boxFirst = Math.Min(startLane, endLane);
                        _boxLast = Math.Max(startLane, endLane);
                    }

                    if (distance > l.Travel - 30) s.ViewTime += 0.02 * (1 + (distance - l.Travel + 30) / 20);
                    else if (distance < 20) s.ViewTime -= 0.02 * (1 + (20 - distance) / 20);
                    s.ViewTime = Math.Max(Math.Min(s.Start, FirstTime(s) - 2), Math.Min(s.End + 1, s.ViewTime));
                }

                e.Use();
                break;
            case EventType.MouseUp when GUIUtility.hotControl == id:
                _ui.ReleasePointer();
                if (!_ui.Interactive)
                {
                    _dragNote = _dragFrom = _dragTo = -1;
                    _dragX = -1;
                    _boxing = false;
                }
                else if (_dragNote >= 0 && _dragX >= 0)
                {
                    // 松手：从鼠标的位置滑进落下的轨道；没换成（落回原轨道、那条轨道已有这个音符的键）就滑回原来的轨道
                    var n = s.Doc.Notes[_dragNote];
                    var moved = false;
                    if (_dragTo != _dragFrom)
                    {
                        var change = tab.Selected.Count > 1 && tab.Selected.Contains(n.Id)
                            ? EditOps.Shift(s.Doc, tab.SelectedNotes(), _dragTo - _dragFrom)
                            : n.IsChord ? EditOps.MoveKey(s.Doc, n, _dragFrom, _dragTo) : EditOps.ToLane(s.Doc, new[] { n }, _dragTo);
                        moved = Apply(s, change, tab.Selected.Count > 1 ? Lang.T("无法更改到此轨道。") : Lang.T("该轨道已有此音符的键。"));
                    }

                    if (!moved)
                    {
                        SlideFrom(n);
                    }
                }
                else if (_boxing)
                {
                    if ((e.mousePosition - _pressAt).magnitude > 5)
                    {
                        tab.SelectRange(Math.Min(_boxStart, _boxEnd), Math.Max(_boxStart, _boxEnd), Shift || Ctrl, _boxFirst, _boxLast);
                    }
                    else if (!Shift && !Ctrl)
                    {
                        tab.ClearSelection();
                    }
                }
                else if (_dragNote >= 0 && !Shift && !Ctrl && (e.mousePosition - _pressAt).magnitude <= 5)
                {
                    tab.Select(_dragNote); // 点的是多选里的一个：只留它
                }

                _dragNote = _dragFrom = _dragTo = -1;
                _dragX = -1;
                _boxing = false;
                e.Use();
                break;
            case EventType.ScrollWheel when _ui.Interactive && _ui.Clip.Contains(e.mousePosition):
                if (Ctrl)
                {
                    s.PixelsPerSecond = Mathf.Clamp(s.PixelsPerSecond * (e.delta.y > 0 ? 0.88f : 1.14f), 90, 1400);
                }
                else
                {
                    // 往下滚看更早的（时间往上走）
                    SeekView(s, (double.IsNaN(_viewTarget) ? s.ViewTime : _viewTarget) - (l.Sign * e.delta.y * 30 / l.Pps));
                }

                e.Use();
                break;
        }
    }
}
