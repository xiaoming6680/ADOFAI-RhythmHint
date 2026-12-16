using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 不开下落面板时：每打一下，在被打的砖上标毫秒数（深色小圆角标签，只写「+8」「−11」，颜色是判定色，2026-12-09 用户：前面的小圆点去掉），
/// 播放时约 1.5 秒（真实时间，和倍速无关）后弹出消失，暂停时最近 6 下一直留着、下面多一行键名，当前这一下加白色描边。
/// 位置：贴在被按的那块砖上、偏向上一块砖（已经走过的路），不压星球和接下来要走的两块砖。
/// 位置在标签出现那一刻定好，之后只跟着那块砖走，不再被挤动（同一天用户：标签被挤得乱跳）。位置记成相对那块砖的世界坐标偏移，
/// 加上按「1 个世界单位在屏幕上多少像素」折算的推开量，镜头缩放、旋转、砖块移动时一起跟着走（同一天用户：画面缩放这类特效时对不上）。只有新出现的标签去避让已有的标签、
/// 提前标记、星球和后两块砖，避不开时缩小、变淡，不挪旧的。出现时弹入（0.6 倍放大、略过头再回到 1 倍，同时淡入），消失时弹出（缩小、淡出）。
/// 没打中砖的按键标在星球旁，写「未命中」。开着下落面板时不画（面板判定线旁已经标了，见 <see cref="ReplayLaneMarks"/>）。
/// 游戏自己显示判定字（「完美！」「稍快！」）时，±毫秒改成贴在那行字旁边（同一天用户：放在游戏的判定提示旁边观感好很多）：
/// 和它一起出现、跟着走、按它的透明度一起淡出，大小按它在屏幕上的高度缩放（屏幕上不小于 14 像素）。后来用户说读不清：
/// 改成深色半透明小胶囊里写提亮的判定色数字、加一圈判定色细边，在亮背景、彩色特效上也看得清；默认放在字右边留出约半个字宽，
/// 压到别的判定字或别的标签时依次换到下方、左边、上方，换到哪边在标签出现时定好，之后不来回跳；上面这套砖上标签只在这一局回放一次都没见到判定字时用（判定字关了、读不到）。
/// 失误提前标记（同一天用户：失误的地方提前在砖块上标出来；后来又说不显眼、跟不上）：快、慢及更差的那几下（同「上一处 / 下一处失误」），
/// 砖进画面之前就准备好，砖上一圈粗的判定色环、环内填色、外圈光晕，环随呼吸放大缩小，上方一个实心判定色的标签写偏了多少（同样出现时定好位置）；
/// 每帧按这一帧的摄像机换算，环紧贴着砖；打到这一下的那一帧立刻换成毫秒标签，环向外扩散消失。
/// 只是叠在画面上的标记，不改砖块的颜色和贴图；开不开下落面板都画。
/// 层级（2026-12-16 用户）：在游戏画面之上，游戏的界面文字（歌名）、提示面板、太鼓条和回放的卡片之下，由 <see cref="MarkCamera"/> 排。
/// 关卡开着扭曲类滤镜时，这些标记改为画进游戏画面、在滤镜之前（跟着画面一起扭），画法见 ReplayHud.Picture.cs；画图、量字宽都经过那里的 Mark* 两套画法。
/// </summary>
internal sealed partial class ReplayHud
{
    private const int MaxTileLabels = 6;

    /// <summary>提前标记往后看多少歌曲时间、多少下：远一点，砖进画面前就准备好。</summary>
    private const double AheadSeconds = 12;
    private const int AheadPresses = 256;

    /// <summary>打到失误那一下以后，环扩散消失的时间（真实秒）。</summary>
    private const float BurstSeconds = 0.3f;

    private readonly List<Rect> _labelRects = new();
    private readonly List<TileLabel> _tileLabels = new();
    private readonly List<LabelPick> _picks = new();
    private readonly Dictionary<int, LabelPlace> _labelPlaces = new();
    private readonly HashSet<int> _labelsNow = new();
    private readonly List<AheadMark> _aheadMarks = new();
    private readonly Dictionary<int, AheadPlace> _aheadPlaces = new();
    private readonly HashSet<int> _aheadNow = new();
    private readonly List<int> _gone = new();
    private readonly List<HitText> _hitTexts = new();
    private readonly List<TextLabel> _textLabels = new();
    private readonly List<Rect?> _textBoxes = new();
    private readonly List<Rect> _textTaken = new();
    private readonly Dictionary<int, int> _textSides = new();
    private readonly HashSet<int> _textNow = new();
    private ReplayRecording? _textsFor;
    private bool _textsSeen;
    private bool _labelsBroken;

    private void DrawTileLabels(ReplayAnalysis analysis, double now)
    {
        if (_labelsBroken || ReplayPlayer.Busy)
        {
            _labelPlaces.Clear();
            _aheadPlaces.Clear();
            return;
        }

        if (_paintedFrame == Time.frameCount)
        {
            return; // 这一帧已经在摄像机渲染时画过了（见 ReplayHud.Picture.cs）
        }

        try
        {
            if (!TileProjector.TryCreate(out var projector, _inPicture))
            {
                return;
            }

            // 先占位置的：已有的标签、已有的提前标记、星球和后两块砖；然后新出现的标签、新的提前标记去避让
            if (!_inPicture)
            {
                LogCamera(projector); // 画进画面时换算方式固定（camobj 自己的画面），换画法时另记一行（NotePictureState）
            }

            _labelRects.Clear();
            _tileLabels.Clear();
            var labels = !PanelOverride.Lanes(Main.Settings);
            _textLabels.Clear();
            if (labels && BesideGameTexts(projector, analysis, now))
            {
                labels = false; // 贴在游戏判定字旁边，砖上标签不用
                _labelPlaces.Clear();
            }

            if (labels)
            {
                PickLabels(projector, analysis, now);
            }
            else
            {
                _picks.Clear();
                _labelPlaces.Clear();
            }

            CollectAheadMarks(projector, analysis, now);
            BlockPlanet(projector);
            if (labels)
            {
                PlaceNewLabels(projector, analysis, now);
            }

            PlaceNewAheadTags();

            // 提示面板、太鼓条盖住的和屏幕外的不画（照样占着位置，滚进来时不用重排）
            var area = _painting && !_inPicture ? GameArea() : new Rect(0, 0, Screen.width, Screen.height);
            var reach = S(60);
            var seen = new Rect(area.x - reach, area.y - reach, area.width + (reach * 2), area.height + (reach * 2));
            foreach (var mark in _aheadMarks)
            {
                if (seen.Contains(mark.Tile)) DrawAheadRing(mark);
            }

            MarkLayer();

            for (var i = _tileLabels.Count - 1; i >= 0; i--)
            {
                DrawLabel(_tileLabels[i]); // 旧的先画，最新的一下在最上面
                MarkLayer(); // 最多 6 个，可能互相盖着，各自一层
            }

            foreach (var label in _textLabels)
            {
                DrawTextLabel(label);
            }

            MarkLayer();

            foreach (var mark in _aheadMarks)
            {
                if (mark.Tag is { } tag && seen.Overlaps(tag)) DrawAheadTag(mark);
            }
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            _labelsBroken = true;
            Main.Mod.Logger.Warning($"回放：读游戏摄像机的接口缺失（{ex.Message}），这次运行不在砖旁标毫秒数");
        }
    }

    /// <summary>星球所在的砖和接下来两块砖：标签不压在上面。</summary>
    private void BlockPlanet(TileProjector projector)
    {
        var here = ReplayApi.CurrentFloor();
        for (var j = 0; j <= 2; j++)
        {
            if (Project(projector, here + j, out var p, out var u))
            {
                var half = Mathf.Max(S(14), u * 0.4f);
                _labelRects.Add(new Rect(p.x - half, p.y - half, half * 2, half * 2));
            }
        }
    }

    /// <summary>这一帧要显示的那几下（新的在前）；已经出现过的按记下的位置（相对它那块砖的偏移）先占住。</summary>
    private void PickLabels(TileProjector projector, ReplayAnalysis analysis, double now)
    {
        _picks.Clear();
        var paused = ReplayPlayer.Paused || ReplayPlayer.Ended;
        var speed = Math.Max(0.05, ReplayPlayer.Speed);
        for (var i = analysis.LastAt(now); i >= 0 && _picks.Count < MaxTileLabels; i--)
        {
            var press = analysis.Presses[i];
            var age = (now - press.T) / speed; // 真实秒数：慢放时不拖长、快放时不缩短
            if (paused ? now - press.T > 6 : age > 1.5)
            {
                break;
            }

            _picks.Add(new LabelPick(i, press, age, null));
        }

        _labelsNow.Clear();
        foreach (var pick in _picks)
        {
            _labelsNow.Add(pick.Index);
        }

        Forget(_labelPlaces, _labelsNow);
        for (var k = 0; k < _picks.Count; k++)
        {
            var pick = _picks[k];
            if (_labelPlaces.TryGetValue(pick.Index, out var place) && Locate(projector, place.Floor, place.WorldOffset, place.Push, out var center, out _))
            {
                var size = LabelSize(pick.Press, paused) * place.Scale;
                var rect = new Rect(center.x - (size.x / 2), center.y - (size.y / 2), size.x, size.y);
                _picks[k] = pick with { Rect = rect };
                _labelRects.Add(rect);
            }
        }
    }

    /// <summary>新出现的标签找位置（避让已经占住的，避不开就缩小、变淡，不挪旧的），然后排好这一帧要画的标签和弹入弹出。</summary>
    private void PlaceNewLabels(TileProjector projector, ReplayAnalysis analysis, double now)
    {
        var paused = ReplayPlayer.Paused || ReplayPlayer.Ended;
        var here = ReplayApi.CurrentFloor();
        var last = analysis.LastAt(now);
        var ghostSlot = 0;
        for (var k = 0; k < _picks.Count; k++)
        {
            var pick = _picks[k];
            if (pick.Rect != null || !Anchor(pick.Press, here, out var floor, out var worldOffset, out var push)
                || !Locate(projector, floor, worldOffset, push, out var desired, out var unit))
            {
                continue;
            }

            if (pick.Press.Ghost)
            {
                desired.y += ghostSlot++ * S(40);
            }

            var size = LabelSize(pick.Press, paused);
            var rest = Separate(new Rect(desired.x - (size.x / 2), desired.y - (size.y / 2), size.x, size.y), out var clear);
            var scale = clear ? 1f : 0.8f;
            var pushed = push + ((rest.center - desired + (pick.Press.Ghost ? new Vector2(0, (ghostSlot - 1) * S(40)) : Vector2.zero)) / Mathf.Max(1, unit));
            _labelPlaces[pick.Index] = new LabelPlace(floor, worldOffset, pushed, scale, clear ? 1f : 0.7f, Time.unscaledTime);
            var scaled = new Rect(rest.center.x - (size.x * scale / 2), rest.center.y - (size.y * scale / 2), size.x * scale, size.y * scale);
            _picks[k] = pick with { Rect = scaled };
            _labelRects.Add(scaled);
        }

        for (var k = 0; k < _picks.Count; k++)
        {
            var pick = _picks[k];
            if (pick.Rect is not Rect r || !_labelPlaces.TryGetValue(pick.Index, out var place))
            {
                continue;
            }

            // 弹入：0.28 秒从 0.6 倍放大、略过头再回到 1 倍，前 0.12 秒淡入；弹出：最后 0.25 秒缩到 0.7 倍、淡出。暂停时只有弹入
            var since = Time.unscaledTime - place.Born;
            var scale = Mathf.LerpUnclamped(0.6f, 1, Motion.SpringEase(Mathf.Clamp01(since / 0.28f), Motion.Toggle));
            var alpha = Mathf.Clamp01(since / 0.12f) * place.Alpha;
            if (!paused && pick.Age > 1.25)
            {
                var popOut = Mathf.Clamp01(((float)pick.Age - 1.25f) / 0.25f);
                scale *= Mathf.Lerp(1, 0.7f, popOut * popOut);
                alpha *= 1 - popOut;
            }
            else if (paused)
            {
                alpha *= Mathf.Max(0.35f, 1 - (k * 0.1f));
            }

            _tileLabels.Add(new TileLabel(r, pick.Press, alpha, scale, paused, paused && pick.Index == last));
        }
    }

    /// <summary>
    /// 标签跟着哪块砖、放在哪：被按的那块砖往上一块砖方向挪 45%（世界坐标，还在这块砖上，压的是已经走过的路）；
    /// 第一块砖没有上一块时放在砖下方 0.7 个单位。没打中砖的按键跟着星球所在的砖，放在右边。push 按世界单位长度记（屏幕上换算成像素）。
    /// </summary>
    private static bool Anchor(ReplayPress press, int here, out int floor, out Vector3 worldOffset, out Vector2 push)
    {
        worldOffset = Vector3.zero;
        push = Vector2.zero;
        floor = press.Ghost ? here : press.Floor;
        if (ReplayApi.FloorPosition(floor) is not Vector3 tile)
        {
            return false;
        }

        if (press.Ghost)
        {
            push = new Vector2(1.3f, -0.2f);
        }
        else if (ReplayApi.FloorPosition(press.Floor - 1) is Vector3 previous && (previous - tile).sqrMagnitude > 1e-6f)
        {
            worldOffset = (previous - tile) * 0.45f;
        }
        else
        {
            push = new Vector2(0, 0.7f);
        }

        return true;
    }

    /// <summary>标签中心在屏幕上的位置：那块砖现在的位置加世界偏移，换算到屏幕，再加推开量 × 这一处 1 个世界单位的像素数。</summary>
    private static bool Locate(TileProjector projector, int floor, Vector3 worldOffset, Vector2 push, out Vector2 center, out float unit)
    {
        center = default;
        unit = 0;
        if (ReplayApi.FloorPosition(floor) is not Vector3 tile || !projector.TryProject(tile + worldOffset, out var gui, out unit))
        {
            return false;
        }

        center = gui + (push * unit);
        return true;
    }

    private static bool Project(TileProjector projector, int floor, out Vector2 gui, out float unit)
    {
        gui = default;
        unit = 0;
        return floor >= 0 && ReplayApi.FloorPosition(floor) is Vector3 world && projector.TryProject(world, out gui, out unit);
    }

    /// <summary>把新标签从已经占住的地方推开：每次沿重叠较少的方向挪出去，最多挪 8 轮。clear 为 false 时还压着别的。</summary>
    private Rect Separate(Rect r, out bool clear)
    {
        var gap = S(3);
        for (var round = 0; round < 8; round++)
        {
            var moved = false;
            foreach (var other in _labelRects)
            {
                var dx = Mathf.Min(r.xMax, other.xMax) - Mathf.Max(r.x, other.x) + gap;
                var dy = Mathf.Min(r.yMax, other.yMax) - Mathf.Max(r.y, other.y) + gap;
                if (dx <= 0 || dy <= 0)
                {
                    continue;
                }

                if (dx < dy)
                {
                    r.x += r.center.x >= other.center.x ? dx : -dx;
                }
                else
                {
                    r.y += r.center.y >= other.center.y ? dy : -dy;
                }

                moved = true;
            }

            if (!moved)
            {
                clear = true;
                return r;
            }
        }

        clear = false;
        return r;
    }

    /// <summary>不在这一帧里的记录删掉：下次出现时重新定位置、重新弹入。</summary>
    private void Forget<T>(Dictionary<int, T> map, HashSet<int> keep)
    {
        if (map.Count <= keep.Count)
        {
            return;
        }

        _gone.Clear();
        foreach (var key in map.Keys)
        {
            if (!keep.Contains(key))
            {
                _gone.Add(key);
            }
        }

        foreach (var key in _gone)
        {
            map.Remove(key);
        }
    }

    private Vector2 LabelSize(ReplayPress press, bool withKey)
    {
        var valueWidth = MarkWidth(LabelValue(press), Font(13), WindowSkin.Face.Display, true);
        var subWidth = withKey ? MarkWidth(LabelSub(press), Font(10.5f)) : 0;
        return new Vector2(Mathf.Max(valueWidth + S(18), subWidth + S(16)), withKey ? S(36) : S(22));
    }

    private static string LabelValue(ReplayPress press) => press.Judgment == Judgment.Miss ? GameJudgments.Text(press.Judgment) : Signed(press.Ms, 0);

    private static string LabelSub(ReplayPress press) => press.Ghost ? Lang.T("未命中 {0}", press.Key) : press.Key;

    /// <summary>画一个标签。缩放（弹入弹出、避不开时缩小）用 GUI 矩阵绕中心缩放，字号不变：字号每帧变的话系统字体每帧都要重新排字。</summary>
    private void DrawLabel(TileLabel label)
    {
        var press = label.Press;
        var color = GameJudgments.Color(press.Judgment);
        var size = LabelSize(press, label.WithKey);
        var center = label.Rect.center;
        // 总缩放 = 避让时的缩小（已在 Rect 的大小里）× 弹入弹出
        var scale = (label.Rect.width / Mathf.Max(1, size.x)) * label.Scale;
        var r = new Rect(center.x - (size.x / 2), center.y - (size.y / 2), size.x, size.y);
        var saved = WindowSkin.Alpha;
        var matrix = MarkScale(center, scale);
        WindowSkin.Alpha = label.Alpha;
        MarkShadow(r, S(7), 0.8f);
        MarkFill(r, new Color(14 / 255f, 15 / 255f, 18 / 255f, 0.86f), S(7));
        if (label.Selected)
        {
            MarkStroke(new Rect(r.x - S(1), r.y - S(1), r.width + S(2), r.height + S(2)), new Color(1, 1, 1, 0.9f), S(1.5f), S(8));
        }

        MarkText(new Rect(r.x, r.y, r.width, S(22)), LabelValue(press), Font(13), color, WindowSkin.Face.Display, true, TextAnchor.MiddleCenter);
        var sub = LabelSub(press);
        if (label.WithKey && sub.Length > 0)
        {
            MarkText(new Rect(r.x, r.y + S(18), r.width, S(16)), sub, Font(10.5f), new Color(1, 1, 1, 0.62f), anchor: TextAnchor.MiddleCenter);
        }

        WindowSkin.Alpha = saved;
        MarkUnscale(matrix);
    }

    /// <summary>
    /// 往后找还没打到的失误（快、慢及更差，打中了砖的），砖在画面里或快进画面（屏幕外扩一圈）的就标；刚打到的那几下画扩散消失的环。
    /// 已经标过的按记下的偏移先占住标签位置，新的留给 <see cref="PlaceNewAheadTags"/>。
    /// </summary>
    private void CollectAheadMarks(TileProjector projector, ReplayAnalysis analysis, double now)
    {
        _aheadMarks.Clear();
        _aheadNow.Clear();
        var margin = S(160);
        var screen = new Rect(-margin, -margin, Screen.width + (margin * 2), Screen.height + (margin * 2));
        var presses = analysis.Presses;
        var last = analysis.LastAt(now);
        var speed = Math.Max(0.05, ReplayPlayer.Speed);

        // 刚打到的失误：打到那一帧起，环向外扩散消失（真实时间 BurstSeconds）
        for (var i = last; i >= 0 && (now - presses[i].T) / speed < BurstSeconds; i--)
        {
            var press = presses[i];
            if (!press.Ghost && press.Advanced && press.Severity >= 2 && Project(projector, press.Floor, out var tile, out var unit))
            {
                var burst = (float)((now - press.T) / speed) / BurstSeconds;
                _aheadMarks.Add(new AheadMark(-1, press, tile, RingRadius(unit), unit, null, 1, burst));
            }
        }

        for (var i = last + 1; i < presses.Count && i <= last + AheadPresses; i++)
        {
            var press = presses[i];
            if (press.T - now > AheadSeconds)
            {
                break;
            }

            if (press.Ghost || !press.Advanced || press.Severity < 2 || !Project(projector, press.Floor, out var tile, out var unit) || !screen.Contains(tile))
            {
                continue;
            }

            _aheadNow.Add(i);
            Rect? tag = null;
            var appear = 0f;
            if (_aheadPlaces.TryGetValue(i, out var place))
            {
                var size = AheadTagSize(press);
                var center = tile + (place.Push * unit);
                tag = new Rect(center.x - (size.x / 2), center.y - (size.y / 2), size.x, size.y);
                _labelRects.Add(tag.Value);
                appear = Mathf.Clamp01((Time.unscaledTime - place.Born) / 0.3f);
            }

            _aheadMarks.Add(new AheadMark(i, press, tile, RingRadius(unit), unit, tag, appear, -1));
        }

        Forget(_aheadPlaces, _aheadNow);
    }

    /// <summary>新的提前标记定下标签位置（砖的上方，避让已经占住的），记下相对砖的偏移，之后不再动。</summary>
    private void PlaceNewAheadTags()
    {
        for (var k = 0; k < _aheadMarks.Count; k++)
        {
            var mark = _aheadMarks[k];
            if (mark.Index < 0 || mark.Tag != null)
            {
                continue;
            }

            var size = AheadTagSize(mark.Press);
            var tag = Separate(new Rect(mark.Tile.x - (size.x / 2), mark.Tile.y - mark.Radius - S(8) - size.y, size.x, size.y), out _);
            _aheadPlaces[mark.Index] = new AheadPlace((tag.center - mark.Tile) / Mathf.Max(1, mark.Unit), Time.unscaledTime);
            _labelRects.Add(tag);
            _aheadMarks[k] = mark with { Tag = tag, Appear = 0 };
        }
    }

    private Vector2 AheadTagSize(ReplayPress press) => new(MarkWidth(LabelValue(press), Font(15), WindowSkin.Face.Display, true) + S(20), S(26));

    private float RingRadius(float unit) => Mathf.Max(S(15), unit * 0.46f);

    private void DrawAheadRing(AheadMark mark)
    {
        var color = GameJudgments.Color(mark.Press.Judgment);
        var bright = Color.Lerp(color, Color.white, 0.2f);
        var saved = WindowSkin.Alpha;
        if (mark.Burst >= 0)
        {
            // 打到了：环放大到 1.7 倍、变细、淡出
            var b = mark.Burst;
            var r = mark.Radius * Mathf.Lerp(1, 1.7f, 1 - ((1 - b) * (1 - b)));
            WindowSkin.Alpha = saved * (1 - b);
            var burstRing = new Rect(mark.Tile.x - r, mark.Tile.y - r, r * 2, r * 2);
            MarkStroke(burstRing, new Color(bright.r, bright.g, bright.b, 0.95f), Mathf.Lerp(S(4), S(1.5f), b), r);
            WindowSkin.Alpha = saved;
            return;
        }

        var pop = Mathf.LerpUnclamped(0.6f, 1, Motion.SpringEase(mark.Appear, Motion.Toggle));
        var pulse = 0.5f + (0.5f * Mathf.Sin(Time.unscaledTime * Mathf.PI * 2 * 1.4f)); // 呼吸：每秒 1.4 次
        var radius = mark.Radius * pop * (1 + (0.07f * pulse));
        WindowSkin.Alpha = saved * Mathf.Clamp01(mark.Appear / 0.4f);
        var glow = radius + S(7) + (S(3) * pulse);
        MarkFill(new Rect(mark.Tile.x - glow, mark.Tile.y - glow, glow * 2, glow * 2), new Color(color.r, color.g, color.b, 0.12f + (0.1f * pulse)), glow);
        var ring = new Rect(mark.Tile.x - radius, mark.Tile.y - radius, radius * 2, radius * 2);
        MarkFill(ring, new Color(color.r, color.g, color.b, 0.24f + (0.12f * pulse)), radius);
        MarkStroke(ring, new Color(bright.r, bright.g, bright.b, 0.98f), S(4), radius);
        WindowSkin.Alpha = saved;
    }

    private void DrawAheadTag(AheadMark mark)
    {
        if (mark.Burst >= 0 || mark.Tag is not Rect r)
        {
            return;
        }

        var color = GameJudgments.Color(mark.Press.Judgment);
        var luminance = (0.299f * color.r) + (0.587f * color.g) + (0.114f * color.b);
        var ink = luminance > 0.6f ? new Color(0.08f, 0.08f, 0.1f) : Color.white;
        var saved = WindowSkin.Alpha;
        var matrix = MarkScale(r.center, Mathf.LerpUnclamped(0.6f, 1, Motion.SpringEase(mark.Appear, Motion.Toggle)));
        WindowSkin.Alpha = saved * Mathf.Clamp01(mark.Appear / 0.4f);
        MarkShadow(r, S(8), 1);
        MarkFill(r, new Color(color.r, color.g, color.b, 0.96f), S(8));
        MarkText(r, LabelValue(mark.Press), Font(15), ink, WindowSkin.Face.Display, true, TextAnchor.MiddleCenter);
        WindowSkin.Alpha = saved;
        MarkUnscale(matrix);
    }

    /// <summary>
    /// 按游戏的判定字贴 ±毫秒：这一局回放里见过判定字才用（一次都没见过就退回砖上标签，返回 false）。
    /// 显示着的判定字新的在前，这一边的按键也新的在前，每一下配最新的、判定相同的那一行字；配不上的不标（游戏没给它显示字）。
    /// </summary>
    private bool BesideGameTexts(TileProjector projector, ReplayAnalysis analysis, double now)
    {
        if (!ReferenceEquals(_textsFor, ReplayPlayer.Recording))
        {
            _textsFor = ReplayPlayer.Recording;
            _textsSeen = false;
        }

        if (!ReplayHitTexts.Collect(_hitTexts))
        {
            return false;
        }

        _textsSeen |= _hitTexts.Count > 0;
        if (!_textsSeen)
        {
            return false;
        }

        var paused = ReplayPlayer.Paused || ReplayPlayer.Ended;
        var speed = Math.Max(0.05, ReplayPlayer.Speed);
        var used = new bool[_hitTexts.Count];
        var last = analysis.LastAt(now);
        _textBoxes.Clear();
        _textTaken.Clear();
        _textNow.Clear();
        foreach (var hit in _hitTexts)
        {
            Rect? box = TextBox(projector, hit.Bounds, out var b) ? b : null;
            _textBoxes.Add(box);
            if (box is Rect taken)
            {
                _textTaken.Add(taken); // 判定字本身占的地方，标签不压上去
            }
        }

        for (var i = last; i >= 0 && i > last - 32; i--)
        {
            var press = analysis.Presses[i];
            if (paused ? now - press.T > 6 : (now - press.T) / speed > 2)
            {
                break;
            }

            for (var j = 0; j < _hitTexts.Count; j++)
            {
                var text = _hitTexts[j];
                if (used[j] || (text.Judgment != null && text.Judgment != press.Judgment))
                {
                    continue;
                }

                used[j] = true;
                if (_textBoxes[j] is Rect box)
                {
                    _textNow.Add(press.Index);
                    _textLabels.Add(PlaceTextLabel(press, box, text.Alpha));
                }

                break;
            }
        }

        Forget(_textSides, _textNow);
        return true;
    }

    /// <summary>
    /// 给一下选位置：右边（留出约半个字宽）、下方、左边、上方，依次试，第一个不压到判定字和别的标签的就用；
    /// 选过的这一下以后一直用同一边（记在 <see cref="_textSides"/>），不随判定字的抖动来回换。四边都压到时用右边。
    /// </summary>
    private TextLabel PlaceTextLabel(ReplayPress press, Rect box, float alpha)
    {
        var size = Font(15);
        var value = LabelValue(press);
        var baseSize = new Vector2(MarkWidth(value, size, WindowSkin.Face.Display, true) + S(16), size * 1.5f);
        var scale = Mathf.Clamp(box.height / S(30), 14f / size, 1.6f); // 按那行字缩放，屏幕上不小于 14 像素
        var w = baseSize.x * scale;
        var h = baseSize.y * scale;
        var gap = Mathf.Max(S(6), box.height * 0.3f);
        Rect At(int side) => side switch
        {
            1 => new Rect(box.center.x - (w / 2), box.yMax + S(4), w, h),
            2 => new Rect(box.x - gap - w, box.center.y - (h / 2), w, h),
            3 => new Rect(box.center.x - (w / 2), box.y - S(4) - h, w, h),
            _ => new Rect(box.xMax + gap, box.center.y - (h / 2), w, h),
        };

        if (!_textSides.TryGetValue(press.Index, out var chosen))
        {
            chosen = 0;
            for (var side = 0; side < 4; side++)
            {
                if (!Overlaps(At(side)))
                {
                    chosen = side;
                    break;
                }
            }

            _textSides[press.Index] = chosen;
        }

        var rect = At(chosen);
        _textTaken.Add(rect);
        return new TextLabel(rect, press, alpha, scale);
    }

    private bool Overlaps(Rect r)
    {
        foreach (var other in _textTaken)
        {
            if (r.Overlaps(other))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>判定字在屏幕上占的矩形（世界包围盒四个角换算到屏幕取外框，镜头转了也对）。</summary>
    private static bool TextBox(TileProjector projector, Bounds b, out Rect box)
    {
        box = default;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (var k = 0; k < 4; k++)
        {
            var corner = new Vector3(k % 2 == 0 ? b.min.x : b.max.x, k < 2 ? b.min.y : b.max.y, b.center.z);
            if (!projector.TryPoint(corner, out var p))
            {
                return false;
            }

            minX = Mathf.Min(minX, p.x);
            maxX = Mathf.Max(maxX, p.x);
            minY = Mathf.Min(minY, p.y);
            maxY = Mathf.Max(maxY, p.y);
        }

        box = Rect.MinMaxRect(minX, minY, maxX, maxY);
        return box.height > 1;
    }

    /// <summary>
    /// 贴在判定字旁的 ±毫秒：深色半透明小胶囊、提亮的判定色数字、一圈判定色细边（原来只有判定色字和一层淡阴影，用户说读不清）。
    /// 字号固定、按 GUI 矩阵缩放到算好的大小（字号每帧变的话系统字体每帧都要重新排字）；透明度跟着判定字。
    /// </summary>
    private void DrawTextLabel(TextLabel label)
    {
        var size = Font(15);
        var value = LabelValue(label.Press);
        var w = MarkWidth(value, size, WindowSkin.Face.Display, true) + S(16);
        var h = size * 1.5f;
        var center = label.Rect.center;
        var r = new Rect(center.x - (w / 2), center.y - (h / 2), w, h);
        var color = GameJudgments.Color(label.Press.Judgment);
        var saved = WindowSkin.Alpha;
        var matrix = MarkScale(center, label.Scale);
        WindowSkin.Alpha = saved * label.Alpha;
        MarkFill(r, new Color(0.05f, 0.05f, 0.07f, 0.82f), h / 2);
        MarkStroke(r, new Color(color.r, color.g, color.b, 0.6f), S(1.2f), h / 2);
        MarkText(r, value, size, Color.Lerp(color, Color.white, 0.25f), WindowSkin.Face.Display, true, TextAnchor.MiddleCenter);
        WindowSkin.Alpha = saved;
        MarkUnscale(matrix);
    }

    /// <summary>贴在判定字旁的一个标签：屏幕上的位置（已按 Scale 缩放后的大小）、哪一下、透明度、缩放。</summary>
    private readonly record struct TextLabel(Rect Rect, ReplayPress Press, float Alpha, float Scale);

    private readonly record struct LabelPick(int Index, ReplayPress Press, double Age, Rect? Rect);

    private readonly record struct TileLabel(Rect Rect, ReplayPress Press, float Alpha, float Scale, bool WithKey, bool Selected);

    /// <summary>标签出现时定下的位置：跟着哪块砖、相对那块砖的世界偏移、推开量（世界单位长度）、避不开时的缩小和变淡、出现的时刻（真实时间）。</summary>
    private readonly record struct LabelPlace(int Floor, Vector3 WorldOffset, Vector2 Push, float Scale, float Alpha, float Born);

    /// <summary>提前标记的标签第一次放下时相对砖的偏移（世界单位长度）和时刻（真实时间）。</summary>
    private readonly record struct AheadPlace(Vector2 Push, float Born);

    /// <summary>
    /// 镜头换算方式变了（正交大小变了一成以上、换了视口或角度、画到贴图、自定义帧率）时在日志里记一行，
    /// 附上星球所在砖换算到的屏幕位置和 1 个单位多少像素，方便和画面截图对照（最多每秒一行）。
    /// </summary>
    private void LogCamera(TileProjector projector)
    {
        if (Time.unscaledTime - _cameraLogAt < 1 || projector.Key == _cameraKey)
        {
            return;
        }

        _cameraKey = projector.Key;
        _cameraLogAt = Time.unscaledTime;
        var here = ReplayApi.CurrentFloor();
        var found = Project(projector, here, out var p, out var u);
        var r = projector.Viewport;
        var planets = ReplayApi.PlanetPositions();
        var tile = ReplayApi.FloorPosition(here);
        var red = planets is var (r1, _) ? At(projector, r1) : "-";
        var blue = planets is var (_, b1) ? At(projector, b1) : "-";
        var tileAt = tile is Vector3 t1 ? At(projector, t1) : "-";
        var tex = projector.TextureInfo;
        // 世界坐标那一段给日志对照（2026-12-14 用户截图：编辑器里提前标记的圈和砖块错开半块砖左右，方向一致）：
        // 砖和其中一颗星球世界坐标相同、屏幕位置却和画面对不上时是换算的问题，世界坐标就不同时是读砖块位置的问题
        Main.Mod.Logger.Log($"回放：镜头 正交大小 {projector.Zoom:0.###}，视口 ({r.x:0.###}, {r.y:0.###}, {r.width:0.###}, {r.height:0.###})，镜头角度 {projector.Angle:0.#}°，"
            + (projector.ToTexture ? "画到贴图再显示" : "直接画到屏幕") + (projector.CustomFrame ? "，自定义帧率（按拷图时的矩阵换算）" : string.Empty) + "；"
            + (found ? $"第 {here} 块砖换算到屏幕 ({p.x:0}, {p.y:0})，1 个单位 {u:0.#} 像素" : "星球所在的砖换算不出来")
            + $"；世界坐标 → 屏幕：第 {here} 块砖 {tileAt}，红星球 {red}，蓝星球 {blue}"
            + (tex is { } x
                ? $"；面片 ({x.Quad.x:0.###}, {x.Quad.y:0.###}) 大小 ({x.QuadScale.x:0.###}, {x.QuadScale.y:0.###})，Overlaycam ({x.Overlay.x:0.###}, {x.Overlay.y:0.###}) 正交大小 {x.OverlayZoom:0.###} "
                    + $"视口 ({x.OverlayRect.x:0.###}, {x.OverlayRect.y:0.###}, {x.OverlayRect.width:0.###}, {x.OverlayRect.height:0.###})，贴图 {x.TextureWidth}×{x.TextureHeight}，屏幕 {Screen.width}×{Screen.height}"
                : string.Empty));
    }

    /// <summary>世界坐标和它换算到的屏幕坐标（日志用）；换算不出时屏幕坐标写 -。</summary>
    private static string At(TileProjector projector, Vector3 world) =>
        $"({world.x:0.###}, {world.y:0.###}) → " + (projector.TryPoint(world, out var gui) ? $"({gui.x:0}, {gui.y:0})" : "-");

    private string _cameraKey = string.Empty;
    private float _cameraLogAt = float.NegativeInfinity;

    /// <summary>一个提前标记：Burst ≥ 0 时是刚打到、正在扩散消失的环（0–1，Index 为 -1），否则 Appear 是弹入进度（0–1）。</summary>
    private readonly record struct AheadMark(int Index, ReplayPress Press, Vector2 Tile, float Radius, float Unit, Rect? Tag, float Appear, float Burst);
}
