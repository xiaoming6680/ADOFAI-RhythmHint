using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>一帧的绘制数据：关卡模式和演示模式都往这里填，视图只读它。</summary>
internal sealed class OverlayFrame : INoteLanes
{
    public double Now;
    public float Bpm;

    /// <summary>将要按的这一下和上一下之间的实际 BPM（<see cref="RhythmHint.Core.RealBpm"/>）；0 表示没有（还没开始、停顿、按完了）。</summary>
    public float RealBpm;
    public double EndTime;
    public int NextNote;

    /// <summary>入场 / 出场动画进度，0..1。</summary>
    public float Presence;

    /// <summary>关卡外为 null。已进关但暂时估不出为 0，此时不拿演示谱的难度代替。</summary>
    public int? LevelTier;
    public TufRating? Official;
    public int DemoTier;
    public int DifficultyTier => LevelTier ?? DemoTier;

    public void SetLevel(LevelSnapshot? snapshot, bool inLevel)
    {
        var difficulty = snapshot?.Difficulty ?? default;
        LevelTier = inLevel ? difficulty.Tier : null;
        Official = inLevel ? difficulty.Official : null;
    }

    /// <summary>顶部条右侧的小字说明（演示模式用），画的时候按当前界面语言翻译；空表示不显示。</summary>
    public Message Caption = Message.Empty;

    public IReadOnlyList<PlannedNote> Notes = Array.Empty<PlannedNote>();

    /// <summary>每个音符的首砖提示时间（<see cref="HintTiming"/>），和 <see cref="Notes"/> 一一对应。</summary>
    private double[] _hintTimes = Array.Empty<double>();
    public IReadOnlyList<BeatLine> Beats = Array.Empty<BeatLine>();
    public readonly Dictionary<int, (float Time, Color Color)> Flash = new();
    public (float Time, Color Color) TaikoFlash = (-10f, Painter.Orange);
    /// <summary>每个按键框对应的键按着没有（最多 8 个，前 <see cref="Keys"/> 个有用）。</summary>
    public readonly bool[] KeysDown = new bool[8];
    public string[] KeyLabels = Array.Empty<string>();

    /// <summary>这一帧刚按过去的音符（<see cref="TrackHits"/> 填，倒退重新定位时为空）：读它们的判定用。</summary>
    public readonly List<PlannedNote> Passed = new();

    /// <summary>下落面板判定线上方的判定小字（关卡里是游戏记下的判定，演示里是编出来的示例），时钟是 Time.unscaledTime。</summary>
    public readonly JudgmentPops<Judgment> Judgments = new();

    /// <summary>按几键显示（4、6、8）：<see cref="Load"/> 时定，换关、换设置后跟着变。</summary>
    public int Keys { get; private set; } = 4;

    private int _lastSeq = -1;

    /// <summary>换了一套音符（换关、重开、进出演示）时调用。<paramref name="keys"/> 是音符按几键排的。</summary>
    /// <param name="hits">这套音符覆盖的原谱砖块。</param>
    public void Load(IReadOnlyList<PlannedNote> notes, IReadOnlyList<TileHit> hits, IReadOnlyList<BeatLine> beats, double endTime, int keys = 4)
    {
        // 重开同一关可以拿到同一份已排好的音符。只有换了音符才重建按键、长按和时间下标。
        if (!ReferenceEquals(notes, Notes))
        {
            Notes = notes;
            _lanes = new PlaybackLanes(notes);
            _hintTimes = HintTiming.Times(notes, hits);
        }
        Keys = keys;
        Beats = beats;
        EndTime = endTime;
        LevelTier = null;
        Official = null;
        DemoTier = 0;
        Rewind();
    }

    public void Rewind()
    {
        _holdsFrame = -1;
        NextNote = 0;
        TaikoFlash = (-10f, Painter.Orange);
        Flash.Clear();
        Passed.Clear();
        Judgments.Clear();
        _lastSeq = -1;
    }

    // ---------- 每帧要读的音符轨道（不分配） ----------

    private PlaybackLanes _lanes = new(Array.Empty<PlannedNote>());
    private readonly List<ActiveHold> _holds = new();
    private int _holdsFrame = -1;
    private double _holdsNow = double.NaN;
    private int _holdsNext = -1;

    public int LanesOf(int index, out int[] lanes, out double[] holds) => _lanes.LanesOf(index, out lanes, out holds);

    /// <summary>正在按住的长按（同 <see cref="Holds.Active(IReadOnlyList{PlannedNote}, int, double)"/>）：同一帧、同一时刻只算一次，复用同一个列表。</summary>
    public List<ActiveHold> ActiveHolds()
    {
        if (_holdsFrame != Time.frameCount || _holdsNow != Now || _holdsNext != NextNote)
        {
            _holdsFrame = Time.frameCount;
            _holdsNow = Now;
            _holdsNext = NextNote;
            _lanes.Active(NextNote, Now, _holds);
        }

        return _holds;
    }

    /// <summary>
    /// 砖块序号前进时，把刚经过的音符所在轨道点亮；倒退（检查点重来、演示循环）时重新定位。
    /// 伪多押由几块挨着的砖组成，都按过（LastTileIndex）才算这个提示过去。过去的音符记在 <see cref="Passed"/>。
    /// </summary>
    public void TrackHits(int seq)
    {
        Passed.Clear();
        if (seq < _lastSeq || _lastSeq < 0)
        {
            NextNote = FirstPending(seq);
        }
        else
        {
            while (NextNote < Notes.Count && Notes[NextNote].LastTileIndex <= seq)
            {
                var note = Notes[NextNote];
                LanesOf(NextNote, out var lanes, out _);
                TaikoFlash = (Time.unscaledTime, Painter.NoteColor(note));
                foreach (var lane in lanes)
                {
                    Flash[lane] = TaikoFlash;
                }
                Passed.Add(note);
                NextNote++;
            }
        }

        _lastSeq = seq;
    }

    /// <summary>
    /// 第 i 个音符离首砖判定还有多少秒。跨砖多押的第一块已经按到、还在等后面的砖时，
    /// 提示停在判定线，直到整组完成。
    /// </summary>
    public double TimeTo(int i)
    {
        var dt = _hintTimes[i] - Now;
        return dt < 0 && Notes[i].TileIndex <= _lastSeq ? 0 : dt;
    }

    /// <summary>从 NextNote 往后，到达时间在 lookAhead 秒以内的音符到哪里为止（不含）。从远往近画时用。</summary>
    public int VisibleEnd(double lookAhead)
    {
        var end = NextNote;
        while (end < Notes.Count && _hintTimes[end] - Now <= lookAhead)
        {
            end++;
        }

        return end;
    }

    private int FirstPending(int seq)
    {
        int lo = 0, hi = Notes.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (Notes[mid].LastTileIndex <= seq)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}

/// <summary>
/// 下落面板的宽度和位置、太鼓条在上还是在下、太鼓条和 BPM 框显示了多少。Right、Center 是面板在右边、中间的份量（0–1，左边 = 1 − Right − Center），
/// Bottom 是太鼓条在下面的份量，Taiko、Bpm 是太鼓条、BPM 框显示的份量；到位时都是 0 或 1，换位置、开关的途中在两者之间（<see cref="PanelMotion"/>）。
/// </summary>
internal readonly record struct PanelPose(float Width, float Right, float Center, float Bottom, float Taiko, float Bpm, LaneFlow Flow)
{
    public float Left => 1 - Right - Center;

    /// <summary>设置里选的位置、这个键数的面板宽度、开着哪些部分。</summary>
    public static PanelPose Target(Settings s, int keys) => new(
        Mathf.Round(OverlayLayout.LaneBase(keys) * keys * OverlayLayout.ScaleOf(s)),
        s.LanesInCenter || !s.LanesOnRight ? 0 : 1,
        s.LanesInCenter ? 1 : 0,
        s.TaikoAtBottom ? 1 : 0,
        PanelOverride.Taiko(s) ? 1 : 0,
        s.ShowBpm ? 1 : 0,
        LaneFlow.At(s.NotesUpward));
}

/// <summary>
/// 换键数、换位置时面板平滑过去（2026-11-22 用户：切换 K 数时面板宽度一下跳过去很生硬，类似的地方也加过渡）：
/// 宽度、左中右、太鼓条上下都缓动；换键数时轨道里的东西从淡到实；开关下落面板、太鼓条、BPM 框时滑出 / 滑入
/// （太鼓条和 BPM 框同一天用户要求补上，原来只有下落面板有）。面板没显示时直接到位，进关卡不会从上一关的宽度滑过来。
/// 曲线是弹簧预设「面板」（<see cref="Motion.Panel"/>，0.4 秒、不过冲）。
/// </summary>
internal static class PanelMotion
{
    private static int _keys;

    /// <summary>这一帧的位置和宽度（<see cref="Update"/> 算好的）。</summary>
    public static PanelPose Pose { get; private set; }

    /// <summary>轨道里的东西（节拍线、音符、按键框）的透明度：换键数时从淡到实。</summary>
    public static float ContentAlpha { get; private set; } = 1;

    /// <summary>下落面板显示了多少（0–1）：设置里开关下落面板时滑出 / 滑入，游戏画面跟着让位。</summary>
    public static float LanesShown { get; private set; } = 1;

    /// <summary>每帧调用一次，在游戏画面让位和画面板之前。</summary>
    public static void Update(Settings s, int keys, bool visible)
    {
        var target = PanelPose.Target(s, keys);
        var flow = Motion.Flow("panel:flow", s.NotesUpward, !visible || LanesShown <= 0.001f);
        if (!visible || Pose.Width <= 0)
        {
            Motion.Set("panel:w", target.Width);
            Motion.Set("panel:r", target.Right);
            Motion.Set("panel:c", target.Center);
            Motion.Set("panel:b", target.Bottom);
            Motion.Set("panel:taiko", target.Taiko);
            Motion.Set("panel:bpm", target.Bpm);
            Motion.Set("panel:fade", 1);
            Motion.Set("panel:lanes", PanelOverride.Lanes(s) ? 1 : 0);
            Pose = target;
            ContentAlpha = 1;
            LanesShown = PanelOverride.Lanes(s) ? 1 : 0;
            _keys = keys;
            return;
        }

        if (keys != _keys)
        {
            _keys = keys;
            Motion.Set("panel:fade", 0.2f);
        }

        Pose = new PanelPose(
            Motion.Animate("panel:w", target.Width, Motion.Panel),
            Motion.Animate("panel:r", target.Right, Motion.Panel),
            Motion.Animate("panel:c", target.Center, Motion.Panel),
            Motion.Animate("panel:b", target.Bottom, Motion.Panel),
            Motion.Animate("panel:taiko", target.Taiko, Motion.Panel),
            Motion.Animate("panel:bpm", target.Bpm, Motion.Panel),
            flow);
        ContentAlpha = Motion.Animate("panel:fade", 1, Motion.Page);
        LanesShown = Motion.Animate("panel:lanes", PanelOverride.Lanes(s) ? 1 : 0, Motion.Panel);
    }
}

/// <summary>
/// 按屏幕大小算出各部分的位置，基准是 1080p。下落面板在左边、中间或右边，太鼓条在上面或下面（设置里选，用户要求）；
/// 面板占满太鼓条以外的整个高度。坐标是 IMGUI 的：原点在左上角。
/// </summary>
internal readonly struct OverlayLayout
{
    /// <summary>
    /// 编辑器的横条接收器保留基准高度 24。游玩时按 Sizing.BoxHeight 画，始终比音符多留 8 个逻辑像素。
    /// </summary>
    public const float BarReceptorHeight = LaneSizing.BarHeight + LaneSizing.BarPadding;

    public const float BarReceptorInset = 3f;
    public const float BarLabelSize = 14f;
    public const float BarLabelGap = 2f;

    /// <summary>直接按设置到位（不带过渡）。</summary>
    /// <param name="keys">下落面板几条轨道（这一关按几键显示，<see cref="OverlayFrame.Keys"/>）。</param>
    public OverlayLayout(Settings s, int keys = 4)
        : this(s, keys, PanelPose.Target(s, keys))
    {
    }

    /// <param name="pose">面板的宽度和位置（换位置、换键数的途中是过渡中的值，<see cref="PanelMotion.Pose"/>）。</param>
    public OverlayLayout(Settings s, int keys, PanelPose pose)
    {
        Scale = ScaleOf(s);
        Keys = keys;
        Pose = pose;
        // 面板宽、太鼓条高取整到整数像素：边缘和游戏画面让出来的区域正好对齐，中间不留一列没人画的像素
        // （用户反馈「一直以来都漏画了几个像素」：小数宽度时摄像机视口取整，和面板之间空出一列）。
        // 轨道铺满整个面板，不再两侧各留 12 像素空边（同一次反馈：看着像轨道没画满）
        BoxWidth = Mathf.Round(pose.Width);
        Sizing = new LaneSizing(s, keys, Scale, BoxWidth, Screen.width);
        PanelWidth = Sizing.Width;
        LaneWidth = Sizing.LaneWidth;
        Unit = Sizing.Unit;
        Padding = 0;
        RowHeight = Mathf.Round(128 * Scale);
        // 关掉太鼓条时横条整个收起（2026-11-18 用户），BPM 框只占下落面板那一列的顶端（或底端）。
        // 开关的途中（pose.Taiko、pose.Bpm 在 0 和 1 之间）这一行从屏幕边滑进滑出，下落面板、游戏画面让出的高度跟着连续变
        TopHeight = Mathf.Round(RowHeight * Mathf.Max(pose.Taiko, pose.Bpm));
        StripHeight = Mathf.Round(RowHeight * pose.Taiko);
        LanesRight = pose.Right > 0.5f;
        TaikoBottom = pose.Bottom > 0.5f;
        PanelX = Mathf.Round((pose.Right + (pose.Center / 2)) * (Screen.width - PanelWidth));
        PanelY = Mathf.Round((1 - pose.Bottom) * TopHeight);
        PanelHeight = Screen.height - TopHeight;
        BarY = EdgeY(StripHeight, RowHeight, pose.Bottom);
        BoxY = EdgeY(TopHeight, RowHeight, pose.Bottom);
        // BPM 框：太鼓条开着时在面板那一侧（面板在中间时放左边），关着时在面板那一列；
        // 太鼓条开着时关掉 BPM 框，框往它那一侧的屏幕边滑出去（太鼓条关着时跟着这一行竖着滑出）
        var boxHome = Mathf.Round((pose.Right + (pose.Center / 2)) * (Screen.width - BoxWidth));
        BoxX = Mathf.Round(Mathf.Lerp(boxHome, pose.Right * (Screen.width - BoxWidth), pose.Taiko)
            + ((1 - pose.Bpm) * pose.Taiko * (BoxWidth + 8) * ((2 * pose.Right) - 1)));
        // 判定处：三种样式一样，默认离面板底边一个判定圈（横条 2026-12-09 改成重叠式后统一），
        // 设置里的判定线位置（2.0.0，Issue #2）再往上抬面板高度的一个比例
        // 从下往上（上落式，2026-12-14 用户）：判定处离面板顶边（BPM 框、太鼓条下面）同样远，判定线位置往下移
        Flow = pose.Flow;
        Skins = SkinMix.Sample(s);
        var labels = (BarLabelGap * Scale) + (Mathf.RoundToInt(BarLabelSize * Sizing.LabelUnit) * 1.4f);
        var fromEdge = Mathf.Lerp(
            Sizing.HitFromEdge(PanelHeight, Scale, s.JudgeLineRaise, true, 0),
            Sizing.HitFromEdge(PanelHeight, Scale, s.JudgeLineRaise, false, labels), Skins.Bars);
        HitY = Flow.Line(PanelY + fromEdge, PanelY + PanelHeight - fromEdge);
        var radius = JudgeLinePosition.CircleRadius * Sizing.VerticalUnit;
        JudgeTop = HitY - Mathf.Lerp(radius, Sizing.BoxHeight / 2 + Flow.Up * labels, Skins.Bars);
        KeysBottom = HitY + Mathf.Lerp(radius, Sizing.BoxHeight / 2 + Flow.Down * labels, Skins.Bars);
    }

    /// <summary>
    /// 高 row 的一行贴着屏幕上沿（或下沿）、露出 shown 那么高时它的上沿：完全露出时贴边，露出得少时往屏幕外退。
    /// bottom 是在下面的份量（上下换边的途中在两者之间）。
    /// </summary>
    private static float EdgeY(float shown, float row, float bottom) =>
        Mathf.Round(((1 - bottom) * (shown - row)) + (bottom * (Screen.height - shown)));

    /// <summary>1080p 时为 1，再乘设置里的缩放。</summary>
    public static float ScaleOf(Settings s) => Screen.height / 1080f * Mathf.Clamp(s.UiScale, 0.5f, 2f);

    /// <summary>面板的宽度和位置（过渡中的值）。</summary>
    public PanelPose Pose { get; }

    /// <summary>下落面板的进出动画，游戏相机和 OnGUI 必须使用同一份偏移。</summary>
    public Vector3 PanelOffset(float shown, bool bpm = false) => new(
        (1 - shown) * ((bpm ? BoxWidth : PanelWidth) + 8) * (Pose.Right - Pose.Left),
        (1 - shown) * PanelHeight * .35f * Pose.Center, 0);

    /// <summary>
    /// 太鼓条那一行里 BPM 框的左边：太鼓条开着时在面板那一侧（面板在中间时放左边），关着时在面板那一列的顶端（或底端）。
    /// </summary>
    public float BoxX { get; }

    /// <summary>太鼓条旁的 BPM 框独立于下落音符的宽度。</summary>
    public float BoxWidth { get; }

    public LaneSizing Sizing { get; }

    /// <summary>BPM 框的上沿（高 <see cref="RowHeight"/>）：和下落面板让出的那一截对齐，开关时跟着滑。</summary>
    public float BoxY { get; }

    /// <summary>游戏画面左右让出多少（面板在中间时不让，盖在画面上）；lanes 是要让的面板宽。</summary>
    public (float Left, float Right) SideMargins(float lanes) => (Mathf.Round(lanes * Pose.Left), Mathf.Round(lanes * Pose.Right));

    /// <summary>
    /// 1080p、缩放 1 时每条轨道多宽：4K 68、6K 56、8K 48（2026-11-22 用户：每轨稍窄、面板稍宽，6K 面板 336、8K 384）。
    /// </summary>
    public static float LaneBase(int keys) => LaneSizing.LaneBase(keys);

    /// <summary>几条轨道。</summary>
    public int Keys { get; }

    /// <summary>轨道中图形的横向缩放。纵向按 Sizing.VerticalUnit。</summary>
    public float Unit { get; }

    /// <summary>下落面板在右边（过渡途中过了一半算）。</summary>
    public bool LanesRight { get; }

    /// <summary>太鼓条在下面（过渡途中过了一半算）。</summary>
    public bool TaikoBottom { get; }

    /// <summary>四轨面板左上角和高度。</summary>
    public float PanelX { get; }

    public float PanelY { get; }

    public float PanelHeight { get; }

    /// <summary>太鼓条（横条）的上沿；高度是 <see cref="RowHeight"/>，开关的途中从屏幕边滑进滑出。</summary>
    public float BarY { get; }

    public float Scale { get; }

    public float LaneWidth { get; }

    public float Padding { get; }

    public float PanelWidth { get; }

    /// <summary>太鼓条那一行本身多高（太鼓条和 BPM 框都按这个高度画）。</summary>
    public float RowHeight { get; }

    /// <summary>太鼓条那一行让出的高度（太鼓条或 BPM 框开着时有，开关途中在 0 和 <see cref="RowHeight"/> 之间）；下落面板让出这么高。</summary>
    public float TopHeight { get; }

    /// <summary>横贯整个屏幕的太鼓条露出多高（太鼓条关掉时为 0）；游戏画面只让出这么高。</summary>
    public float StripHeight { get; }

    /// <summary>演示说明一行，24 高、两边各留 6。随整行出现收起，打歌时不占游戏区域。</summary>
    public float CaptionHeight => Mathf.Round(36 * Scale * Mathf.Max(Pose.Taiko, Pose.Bpm));

    /// <summary>
    /// 音符到点的位置（屏幕 y）：横条接收器中心、圆形判定圈圆心、箭头接收器中心，三种样式一样；
    /// 跟着设置里的判定线位置（<see cref="Settings.JudgeLineRaise"/>）往上抬。
    /// </summary>
    public float HitY { get; }

    /// <summary>音符从下往上（上落式，<see cref="Settings.NotesUpward"/>）：判定处在面板上方，判定提示写在判定处下面。</summary>
    public bool Upward => Flow.Upward;

    public LaneFlow Flow { get; }

    public SkinMix Skins { get; }

    /// <summary>判定处最上沿（屏幕 y）：横条是接收器上沿（从下往上时到接收器上面的键名为止），圆形、箭头是判定圈上沿。判定小字（从上往下时）、悬停描边从这里往上量。</summary>
    public float JudgeTop { get; }

    /// <summary>按键框那一排的下沿（屏幕 y）：横条到接收器下面的键名为止（从下往上时是接收器下沿），圆形、箭头是判定圈下沿。悬停描边、从下往上时的判定小字用。</summary>
    public float KeysBottom { get; }

    public float LaneX(int lane) => Padding + (lane * LaneWidth);

    public float LaneCenter(int lane) => LaneX(lane) + (LaneWidth / 2);

    public Rect BarRect(int lane, float y) =>
        new(LaneX(lane) + Sizing.Inset, y - (Sizing.HeadHeight / 2), Sizing.NoteWidth, Sizing.HeadHeight);
}
