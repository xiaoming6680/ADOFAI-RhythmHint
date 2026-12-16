using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>读好、可以马上播的一局（统计也在后台算好，切换时主线程不用等）。</summary>
public sealed class LoadedReplay
{
    public LoadedReplay(ReplayRecording recording)
    {
        Recording = recording;
        Analysis = new ReplayAnalysis(recording);
    }

    public ReplayRecording Recording { get; }

    public ReplayAnalysis Analysis { get; }
}

/// <summary>
/// 整段观看的播放队列（2026-12-16）：一次游玩的每一次尝试按先后连着播。只管「播到第几次、下一次是哪个、什么时候切过去」，不碰游戏；
/// 真正切换由 Mod 的 ReplayPlayer 做。每次尝试仍是原来的单局文件，死亡、重开都照原样重演，不拼成一局。
/// 内存里只留正在播的和下一次：一次游玩可能有上百局，不一次全读。文件在后台读（background），读不了的跳过。
/// 除了后台的读取，其余方法都在主线程调用。
/// </summary>
public sealed class ReplayQueue
{
    /// <summary>一次尝试播完（死亡动画放完）后停多久再进下一次（秒）：看得清死在哪里，又不用等。</summary>
    public const double Hold = 0.8;

    private readonly Action<Action> _background;
    private readonly Func<ReplaySummary, ReplayRecording> _load;
    private readonly object _gate = new();
    private readonly Slot[] _slots;
    private double _waited;
    private bool _ended;
    private int _interrupted;

    private enum SlotState
    {
        Empty,
        Loading,
        Ready,
        Failed,
    }

    private struct Slot
    {
        public SlotState State;
        public LoadedReplay? Replay;
        public string Problem;
        public bool Told;
    }

    /// <param name="background">把读文件放到后台去做（Mod 用共用的后台队列：排在保存后面，刚打完的一局写完了才读）。</param>
    /// <param name="load">读一局的全部内容。</param>
    public ReplayQueue(ReplaySession session, Action<Action> background, Func<ReplaySummary, ReplayRecording> load)
    {
        Session = session;
        _background = background;
        _load = load;
        _slots = new Slot[session.Attempts.Count];
    }

    public ReplaySession Session { get; }

    public int Count => _slots.Length;

    /// <summary>正在播的是第几个（从 0 起）；还没开始时为 -1。</summary>
    public int Index { get; private set; } = -1;

    /// <summary>玩家点了、正在等读完的那一个；没有时为 -1。</summary>
    public int Wanted { get; private set; } = -1;

    /// <summary>玩家让它停在这一次的结尾（看这一局的总结），不自动往下。</summary>
    public bool Held { get; private set; }

    /// <summary>录制时的谱面和现在的不一样（关卡更新过）：重演一断就停下，不再往后一次次断下去。</summary>
    public bool ChartChanged { get; set; }

    /// <summary>后面还有能播的。</summary>
    public bool HasNext => Next(Index) >= 0;

    /// <summary>控制栏的连续播放偏好。和空格临时停在本局结尾分开，换局、跳转不复位。</summary>
    public bool AutoAdvance { get; private set; } = true;

    public void SetAutoAdvance(bool enabled)
    {
        AutoAdvance = enabled;
        _waited = 0;
        if (enabled) Held = false;
    }

    /// <summary>这一次播完后会自动进下一次。</summary>
    public bool AutoNext => AutoAdvance && HasNext && !Held && !GaveUp;

    /// <summary>重演接连断掉（和录制对不上）：不再自动往下，交给玩家决定。</summary>
    public bool GaveUp => _interrupted >= (ChartChanged ? 1 : 2);

    /// <summary>切到下一次之前的停顿走了多少（0–1）。</summary>
    public double HoldProgress => _ended ? Math.Min(1, _waited / Hold) : 0;

    /// <summary>from 之后第一个没有读失败的；没有时为 -1。还没读过的当作能播。</summary>
    public int Next(int from) => Find(from, 1);

    /// <summary>from 之前第一个没有读失败的；没有时为 -1。</summary>
    public int Previous(int from) => Find(from, -1);

    /// <summary>这一个读不了（文件坏了、删掉了、录制时没开异步输入）。</summary>
    public bool Failed(int index)
    {
        lock (_gate)
        {
            return _slots[index].State == SlotState.Failed;
        }
    }

    /// <summary>
    /// 当场读出第一个能播的（打开整段观看时，读一个文件，和单局回放一样）；全都读不了时返回 null。
    /// </summary>
    public LoadedReplay? First()
    {
        for (var i = 0; i < Count; i++)
        {
            Load(i);
            if (Take(i) is { } replay)
            {
                Enter(i);
                return replay;
            }
        }

        return null;
    }

    /// <summary>玩家要看第 index 个：后台读好后由 <see cref="Tick"/> 交出来。读不了的、正在播的也可以选（正在播的就是从头重看）。</summary>
    public void Choose(int index)
    {
        if (index < 0 || index >= Count || Failed(index))
        {
            return;
        }

        Wanted = index;
        Prepare(index);
    }

    /// <summary>这一次播完了。interrupted：重演在录制没有死的地方断了。</summary>
    public void End(bool interrupted)
    {
        _ended = true;
        _waited = 0;
        _interrupted = interrupted ? _interrupted + 1 : 0;
    }

    /// <summary>这一次又开始播了（跳转、从死亡前重看、切到了别的一次）：之前的停顿作废，播完照样自动往下。</summary>
    public void Resume()
    {
        _ended = false;
        _waited = 0;
        Held = false;
    }

    /// <summary>停在这一次的结尾，或者接着往下（接着往下时不用再等）。</summary>
    public void SetHeld(bool held)
    {
        if (Held && !held)
        {
            _interrupted = 0; // 玩家自己要往下看
            _waited = Hold;
        }

        Held = held;
    }

    /// <summary>
    /// 每帧调用：先把下一次在后台读好；该切换时返回要播的那一个（已经读好），由调用方开始播、再调 <see cref="Enter"/>。
    /// </summary>
    /// <param name="seconds">这一帧过了多久（真实时间）。</param>
    /// <param name="settled">这一次播完、死亡动画也放完了；还没有时停顿不开始算。</param>
    public (int Index, LoadedReplay Replay)? Tick(double seconds, bool settled)
    {
        var next = Next(Index);
        if (next >= 0)
        {
            Prepare(next);
        }

        if (Wanted >= 0)
        {
            if (Failed(Wanted))
            {
                Wanted = -1; // 读不了：留在原来的地方（Problems 会说明）
            }
            else if (Take(Wanted) is { } chosen)
            {
                return (Wanted, chosen);
            }

            return null;
        }

        if (!_ended || !settled || !AutoNext)
        {
            return null;
        }

        _waited += Math.Max(0, seconds);
        return _waited >= Hold && Take(next) is { } ready ? (next, ready) : null;
    }

    /// <summary>开始播第 index 个：记下位置，放掉用不到的，只留它和下一个。</summary>
    public void Enter(int index)
    {
        Index = index;
        Wanted = -1;
        Resume();
        var next = Next(index);
        lock (_gate)
        {
            for (var i = 0; i < _slots.Length; i++)
            {
                if (i != index && i != next && _slots[i].State is SlotState.Ready)
                {
                    _slots[i] = default;
                }
            }
        }
    }

    /// <summary>取走新发现的读不了的（每个只报一次）：第几个、原因。没有时返回 null，不分配。</summary>
    public (int Index, string Reason)? TakeProblem()
    {
        lock (_gate)
        {
            for (var i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].State == SlotState.Failed && !_slots[i].Told)
                {
                    _slots[i].Told = true;
                    return (i, _slots[i].Problem);
                }
            }
        }

        return null;
    }

    /// <summary>内存里现在读好了几局。</summary>
    public int InMemory
    {
        get
        {
            lock (_gate)
            {
                var count = 0;
                foreach (var slot in _slots)
                {
                    count += slot.State == SlotState.Ready ? 1 : 0;
                }

                return count;
            }
        }
    }

    private int Find(int from, int step)
    {
        lock (_gate)
        {
            for (var i = from + step; i >= 0 && i < _slots.Length; i += step)
            {
                if (_slots[i].State != SlotState.Failed)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private LoadedReplay? Take(int index)
    {
        lock (_gate)
        {
            return _slots[index].State == SlotState.Ready ? _slots[index].Replay : null;
        }
    }

    private void Prepare(int index)
    {
        lock (_gate)
        {
            if (_slots[index].State != SlotState.Empty)
            {
                return;
            }

            _slots[index].State = SlotState.Loading;
        }

        _background(() => Load(index));
    }

    private void Load(int index)
    {
        LoadedReplay? replay = null;
        var problem = string.Empty;
        try
        {
            var recording = _load(Session.Attempts[index]);
            if (!recording.AsyncInput)
            {
                problem = "录制时没有开启异步输入";
            }
            else if (recording.Hits.Count == 0)
            {
                problem = "没有判定记录";
            }
            else
            {
                replay = new LoadedReplay(recording);
            }
        }
        catch (Exception ex)
        {
            // 这里接住全部异常：文件坏成什么样都有可能（值的类型不对、数组里有空项），漏掉一种就会一直停在「正在读取」，整段观看卡住。
            // 原因交给 TakeProblem，由 Mod 写日志、提示玩家跳过了哪一次
            problem = ex.GetType().Name + "：" + ex.Message;
        }

        lock (_gate)
        {
            _slots[index] = replay != null
                ? new Slot { State = SlotState.Ready, Replay = replay }
                : new Slot { State = SlotState.Failed, Problem = problem };
        }
    }
}
