using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>轨道预览的一块砖：游戏里的砖号、世界坐标（已含 PositionTrack 的挪动，游戏里读的就是挪过的）、星球到达的时刻（秒）。按路径顺序排。</summary>
public readonly record struct TrackTile(int Tile, double X, double Y, double Time);

/// <summary>
/// 一块砖在某一时刻的移动状态（MoveTrack、PositionTrack 定的）：位移（世界坐标）、旋转（度，逆时针）、缩放（1 是原样）、透明度（1 是不透明，谱面可能超过 1）。
/// </summary>
public readonly record struct TileMove(double Dx, double Dy, double Rot, double Sx, double Sy, double Alpha)
{
    /// <summary>没有事件的砖：不动、原样。</summary>
    public static readonly TileMove Still = new(0, 0, 0, 1, 1, 1);
}

/// <summary>出现 / 消失动画（AnimateTrack、关卡设置）在某一时刻对一块砖的影响：透明度、缩放倍数、位移、旋转（度），叠在 <see cref="TileMove"/> 上。</summary>
public readonly record struct TileReveal(double Alpha, double Scale, double Dx, double Dy, double Rot)
{
    /// <summary>不在出现 / 消失动画里的砖：原样。</summary>
    public static readonly TileReveal Shown = new(1, 1, 0, 0, 0);

    /// <summary>还没出现或已经消失完的砖。</summary>
    public static readonly TileReveal Hidden = new(0, 1, 0, 0, 0);
}

/// <summary>展开以后的一次事件触发：哪个事件、ThisTile 按哪块砖算（路径下标）、换算拍数用的一拍几秒、触发时刻（秒）。</summary>
public readonly record struct TrackFiring(JObject Action, int Index, double Spb, double T0);

/// <summary>
/// 轨道预览的动画：按关卡事件算出任一时刻每块砖的位移、旋转、缩放、透明度，以及砖块的出现 / 消失动画。
/// 移植自网页版手序编辑器的 trackfx.js（逐条对应，测试也照搬），游戏内手序编辑器自己画轨道时用：
/// 所有结果都是时间的纯函数，任意时刻 t 都能直接算出来，往前往后拖都对得上（游戏原生的轨道没法倒退）。
/// <para>
/// 范围（2026-11-18 用户定）：MoveTrack、PositionTrack、AnimateTrack；不含颜色和轨道样式；
/// 镜头不用谱面自带的（MoveCamera），只跟着星球（见 <see cref="PlayerAt"/>）。
/// 重复事件（RepeatEvents）照游戏重放带标签的移动轨道，条件事件（SetConditionalEvents）按全程完美处理。
/// </para>
/// <para>
/// 依据（详见 docs/专属手序.md「轨道预览」）：按事件参数的含义、编辑器社区文档和开源的重写实现（AdoCpp、Re_ADOJAS）做，没看游戏的实现。
/// 缓动用 DOTween 同名缓动的公式和默认参数；位移以砖长（1.5）为单位；出现 / 消失动画的具体形态和时长是近似。
/// </para>
/// <para>
/// 这里只算数，不画。构造时把事件展开、建好时间线（可以分配内存）；每帧调的 <see cref="State"/>、<see cref="Reveal"/>、<see cref="Gone"/>、
/// <see cref="Near"/>、<see cref="TileAt"/>、<see cref="PlayerAt"/> 不分配内存。<see cref="Near"/> 用了每帧的缓存，只能在一个线程上调。
/// </para>
/// </summary>
public sealed partial class TrackMotion
{
    /// <summary>一块砖长（游戏世界坐标）：MoveTrack 的位移以它为单位。</summary>
    public const double TileLength = 1.5;

    private readonly TrackTile[] _path;
    private readonly int _last;
    private readonly double[] _beatTime;
    private readonly double[] _beatSpb;
    private readonly Func<double, double>? _fallbackSpb;
    private readonly Dictionary<int, int> _indexOf = new();
    private readonly List<TrackFiring> _firings = new();
    private readonly Dictionary<int, TileBase> _base = new();
    private readonly Channel[] _channels = new Channel[PropCount];
    private readonly AnimKind[] _appear;
    private readonly AnimKind[] _disappear;
    private readonly double[] _showFrom;
    private readonly double[] _appearEnd;
    private readonly double[] _fadeFrom;
    private readonly double[] _showUntil;
    private double[]? _beatSum;
    private long _stamp; // 筛一帧加一：同组的值一帧只算一次（见 Near）

    /// <param name="path">砖块，按路径顺序。</param>
    /// <param name="fx">
    /// <c>{ settings, actions, beat }</c>（<see cref="TrackEffects.Extract"/> 和 <see cref="TrackEffects.AddBeats"/> 生成）；null 是静止的轨道。
    /// </param>
    /// <param name="spbAt">某一时刻一拍几秒：fx.beat 没有（或没有能用的项）时才用。</param>
    public TrackMotion(IReadOnlyList<TrackTile> path, JObject? fx, Func<double, double> spbAt)
    {
        if (path == null)
        {
            throw new ArgumentNullException(nameof(path));
        }

        var n = path.Count;
        _path = new TrackTile[n];
        for (var i = 0; i < n; i++)
        {
            _path[i] = path[i];
            _indexOf[path[i].Tile] = i; // 砖号重复时后面的算数（同 trackfx.js 的 Map）
        }

        _last = n - 1;

        // 事件的拍数按砖块当时的速度换算（fx.beat：[时间, 一拍几秒]，Mod 按砖块速度算好）；
        // 节拍线的 BPM 把 ×2、×0.5 当成只改疏密，用它换算会差很多（工坊 2802147583：8 拍的镜头事件只剩 0.02 秒）
        (_beatTime, _beatSpb) = ReadBeats(fx?["beat"]);
        if (_beatTime.Length == 0)
        {
            _fallbackSpb = spbAt ?? throw new ArgumentNullException(nameof(spbAt));
        }

        var settings = fx?["settings"] as JObject;
        Expand(ReadActions(fx?["actions"]));

        // 缓动按属性分开存，受同一串事件影响、底值也相同的砖合成一组、共用一份缓动列表（整轨事件多的谱不用每块砖各存一份）
        BuildBase();
        BuildMoves();

        _appear = new AnimKind[n];
        _disappear = new AnimKind[n];
        _showFrom = new double[n];
        _appearEnd = new double[n];
        _fadeFrom = new double[n];
        _showUntil = new double[n];
        BuildAnimations(settings);
        _blocks = IndexBlocks();
    }

    /// <summary>砖块数。下标 i 都按路径顺序，0..Count-1。</summary>
    public int Count => _path.Length;

    /// <summary>展开以后的全部事件触发（按展开顺序：事件原来的顺序，重复事件的几次紧挨着）。给测试和排查用。</summary>
    public IReadOnlyList<TrackFiring> Firings => _firings;

    /// <summary>缓动：u 是 0–1 的进度（超出的先限进 0–1）；名字同 DOTween，不认识的（比如 Flash 系列）按线性。</summary>
    public static double Ease(string? name, double u) => TrackEase.Evaluate(TrackEase.Parse(name), u);

    /// <summary>某一时刻一拍几秒：构造时选定的那一份（fx.beat 有就按它查，没有就是传入的 spbAt）。颜色等别的事件换算时间也用它。</summary>
    public double SpbAt(double t)
    {
        if (_beatTime.Length == 0)
        {
            return _fallbackSpb!(t);
        }

        int lo = 0, hi = _beatTime.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (_beatTime[mid] <= t + 1e-6)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return _beatSpb[lo];
    }

    /// <summary>某块砖在 t 时刻的移动状态。路径外的下标返回 <see cref="TileMove.Still"/>。</summary>
    public TileMove State(int i, double t)
    {
        if ((uint)i >= (uint)_path.Length)
        {
            return TileMove.Still;
        }

        return new TileMove(
            Sample(_channels[Dx], i, t), Sample(_channels[Dy], i, t), Sample(_channels[Rot], i, t),
            Sample(_channels[Sx], i, t), Sample(_channels[Sy], i, t), Sample(_channels[Alpha], i, t));
    }

    /// <summary>t 时刻这块砖完全看不见：还没开始出现（showFrom 及以前）或已经消失完（showUntil 及以后）。路径外的下标为 false。</summary>
    public bool Gone(int i, double t) => (uint)i < (uint)_path.Length && (t <= _showFrom[i] || t >= _showUntil[i]);

    /// <summary>出现 / 消失动画在 t 时刻对这块砖的影响。路径外的下标返回 <see cref="TileReveal.Shown"/>。</summary>
    public TileReveal Reveal(int i, double t)
    {
        if ((uint)i >= (uint)_path.Length)
        {
            return TileReveal.Shown;
        }

        if (t <= _showFrom[i] || t >= _showUntil[i])
        {
            return TileReveal.Hidden;
        }

        double alpha = 1, scale = 1, dx = 0, dy = 0, rot = 0;
        if (t < _appearEnd[i])
        {
            var k = TrackEase.Evaluate(TrackEaseKind.OutCubic, (t - _showFrom[i]) / (_appearEnd[i] - _showFrom[i]));
            Shape(_appear[i], 1 - k, i, ref alpha, ref scale, ref dx, ref dy, ref rot);
        }

        if (t > _fadeFrom[i])
        {
            var k = TrackEase.Evaluate(TrackEaseKind.InCubic, (t - _fadeFrom[i]) / (_showUntil[i] - _fadeFrom[i]));
            Shape(_disappear[i], k, i, ref alpha, ref scale, ref dx, ref dy, ref rot);
        }

        return new TileReveal(alpha, scale, dx, dy, rot);
    }

    /// <summary>
    /// t 时刻可能在画面里的砖，按砖号顺序填进 <paramref name="into"/>（先清空）。
    /// 画面是世界坐标的 x0..x1、y0..y1，外加边距 margin（再按砖的缩放放大）；砖的中心（含移动和出现消失的位移）在里面才算，看不见的不算。
    /// 先按出现消失的时刻、每组共用的位移和缩放粗筛，留下的砖再由调用方取 <see cref="State"/>、<see cref="Reveal"/>
    /// （2 万块砖的谱逐块算完整状态太慢）。用了每帧的缓存，只能在一个线程上调。
    /// </summary>
    public void Near(double t, double x0, double y0, double x1, double y1, double margin, List<int> into)
    {
        if (into == null)
        {
            throw new ArgumentNullException(nameof(into));
        }

        into.Clear();
        var stamp = ++_stamp;
        Channel dx = _channels[Dx], dy = _channels[Dy], sx = _channels[Sx], sy = _channels[Sy];
        for (var first = 0; first < _path.Length; first += BlockSize)
        {
            ref readonly var block = ref _blocks[first / BlockSize];
            if (t <= block.From || t >= block.Until) continue;

            // 只有整段共用同一组位移、缩放，且没有出现或消失动画时，才能按整段的包围盒排除。
            // 沿用逐砖计算的运算顺序，保证边界上的砖不会被误裁。
            if (block.Uniform && t >= block.Appeared && t <= block.Fading)
            {
                var moveX = Memo(dx, first, t, stamp);
                var moveY = Memo(dy, first, t, stamp);
                var pad = margin * Math.Max(1, Math.Max(Math.Abs(Memo(sx, first, t, stamp)), Math.Abs(Memo(sy, first, t, stamp))));
                if (block.MaxX + moveX < x0 - pad || block.MinX + moveX > x1 + pad ||
                    block.MaxY + moveY < y0 - pad || block.MinY + moveY > y1 + pad) continue;
            }

            var end = Math.Min(first + BlockSize, _path.Length);
            for (var i = first; i < end; i++)
            {
                if (t <= _showFrom[i] || t >= _showUntil[i])
                {
                    continue;
                }

                var rv = t < _appearEnd[i] || t > _fadeFrom[i] ? Reveal(i, t) : TileReveal.Shown;
                var x = _path[i].X + Memo(dx, i, t, stamp) + rv.Dx;
                var y = _path[i].Y + Memo(dy, i, t, stamp) + rv.Dy;
                var m = margin * Math.Max(1, Math.Max(Math.Abs(Memo(sx, i, t, stamp) * rv.Scale), Math.Abs(Memo(sy, i, t, stamp) * rv.Scale)));
                if (x < x0 - m || x > x1 + m || y < y0 - m || y > y1 + m)
                {
                    continue;
                }

                into.Add(i);
            }
        }
    }

    private const int BlockSize = 32;
    private readonly Block[] _blocks;

    private struct Block
    {
        public double From, Until, Appeared, Fading, MinX, MaxX, MinY, MaxY;
        public bool Uniform;
    }

    private Block[] IndexBlocks()
    {
        var blocks = new Block[(_path.Length + BlockSize - 1) / BlockSize];
        for (var first = 0; first < _path.Length; first += BlockSize)
        {
            ref var b = ref blocks[first / BlockSize];
            b.From = b.Fading = b.MinX = b.MinY = double.PositiveInfinity;
            b.Until = b.Appeared = b.MaxX = b.MaxY = double.NegativeInfinity;
            b.Uniform = true;
            var end = Math.Min(first + BlockSize, _path.Length);
            for (var i = first; i < end; i++)
            {
                b.From = Math.Min(b.From, _showFrom[i]);
                b.Until = Math.Max(b.Until, _showUntil[i]);
                b.Appeared = Math.Max(b.Appeared, _appearEnd[i]);
                b.Fading = Math.Min(b.Fading, _fadeFrom[i]);
                b.MinX = Math.Min(b.MinX, _path[i].X);
                b.MaxX = Math.Max(b.MaxX, _path[i].X);
                b.MinY = Math.Min(b.MinY, _path[i].Y);
                b.MaxY = Math.Max(b.MaxY, _path[i].Y);
                b.Uniform &= _channels[Dx].Of[i] == _channels[Dx].Of[first] && _channels[Dy].Of[i] == _channels[Dy].Of[first]
                    && _channels[Sx].Of[i] == _channels[Sx].Of[first] && _channels[Sy].Of[i] == _channels[Sy].Of[first];
            }
        }

        return blocks;
    }

    /// <summary>某块砖 t 时刻的位置（含 MoveTrack 位移，不含出现消失动画）。i 须在 0..Count-1。</summary>
    public (double X, double Y) TileAt(int i, double t)
    {
        var p = _path[i];
        return (p.X + Sample(_channels[Dx], i, t), p.Y + Sample(_channels[Dy], i, t));
    }

    /// <summary>星球沿砖块走到哪（相邻两块砖之间按时间插值，砖块被移动时跟着走）：镜头对准它。没有砖时是原点。</summary>
    public (double X, double Y) PlayerAt(double t)
    {
        if (_path.Length == 0)
        {
            return (0, 0);
        }

        int lo = 0, hi = _last;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (_path[mid].Time <= t)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        var i = Math.Min(lo, Math.Max(0, _last - 1));
        var j = Math.Min(i + 1, _last);
        var a = TileAt(i, t);
        var b = TileAt(j, t);
        var span = _path[j].Time - _path[i].Time;
        var f = span > 0 ? Math.Max(0, Math.Min(1, (t - _path[i].Time) / span)) : 1;
        return (a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
    }

    /// <summary>一组砖某个属性在 t 时刻的值：二分找最后一段已开始的缓动，还没开始就是底值。</summary>
    private static double Sample(Group g, double t)
    {
        var list = g.Tweens;
        if (list.Count == 0 || list[0].T0 > t)
        {
            return g.Base;
        }

        int lo = 0, hi = list.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (list[mid].T0 <= t)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        var w = list[lo];
        if (t >= w.T1)
        {
            return w.To;
        }

        return w.From + (w.To - w.From) * TrackEase.Evaluate(w.Ease, (t - w.T0) / (w.T1 - w.T0));
    }

    private static double Sample(Channel ch, int i, double t) => Sample(ch.Groups[ch.Of[i]], t);

    /// <summary>一个属性每组这一帧的值（Near 用）：组在建好以后不再变，按组号缓存，同一帧（stamp）只算一次。</summary>
    private static double Memo(Channel ch, int i, double t, long stamp)
    {
        var g = ch.Of[i];
        if (ch.MemoStamp[g] != stamp)
        {
            ch.MemoStamp[g] = stamp;
            ch.MemoValue[g] = Sample(ch.Groups[g], t);
        }

        return ch.MemoValue[g];
    }

    /// <summary>
    /// 出现 / 消失动画的形态。gone：离原样有多远（0 是原样，1 是完全没出现 / 完全消失）。
    /// 散开、聚拢的方向每块砖一个，按砖下标定（<see cref="ScatterAngle"/>）。形态和距离是近似。
    /// </summary>
    private static void Shape(AnimKind kind, double gone, int i, ref double alpha, ref double scale, ref double dx, ref double dy, ref double rot)
    {
        switch (kind)
        {
            case AnimKind.Fade:
                alpha *= 1 - gone;
                break;
            case AnimKind.Grow:
                scale *= 1 - gone;
                break;
            case AnimKind.GrowSpin:
                scale *= 1 - gone;
                rot += gone * 360;
                break;
            case AnimKind.Scatter:
            case AnimKind.ScatterFar:
                var dir = ScatterAngle(i);
                var far = (kind == AnimKind.Scatter ? 2 : 8) * TileLength;
                dx += Math.Cos(dir) * gone * far;
                dy += Math.Sin(dir) * gone * far;
                alpha *= 1 - gone;
                break;
            case AnimKind.Drop:
                dy += gone * 3 * TileLength;
                alpha *= 1 - gone;
                break;
            case AnimKind.Rise:
                dy -= gone * 3 * TileLength;
                alpha *= 1 - gone;
                break;
            default:
                break;
        }
    }

    /// <summary>每块砖一个稳定的「随机」方向（弧度，散开 / 聚拢动画用），同一块砖每次一样。</summary>
    internal static double ScatterAngle(int i)
    {
        var x = Math.Sin(i * 12.9898 + 78.233) * 43758.5453;
        return (x - Math.Floor(x)) * 2 * Math.PI;
    }
}
