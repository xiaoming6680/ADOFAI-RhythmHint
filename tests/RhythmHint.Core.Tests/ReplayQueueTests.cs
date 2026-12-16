using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RhythmHint.Core;
using Xunit;

namespace RhythmHint.Core.Tests;

/// <summary>整段观看的播放队列：按先后自动往下、后台预读、跳过坏文件、玩家停住和切换。</summary>
public sealed class ReplayQueueTests
{
    private readonly Queue<Action> _work = new(); // 后台排着的活，测试里自己决定什么时候做完
    private readonly List<int> _read = new();     // 读过哪几次（尝试的序号）
    private readonly HashSet<int> _broken = new();

    private ReplayQueue Queue(int attempts)
    {
        var tracker = new ReplaySessionTracker();
        var runs = Enumerable.Range(0, attempts).Select(i => ReplaySessionTests.Run(i * 30, 20, i == attempts - 1 ? "won" : "died")).ToList();
        runs.ForEach(tracker.Assign);
        var session = Assert.Single(ReplaySessions.Group(runs.Select(ReplaySummary.Of)));
        return new ReplayQueue(session, _work.Enqueue, summary =>
        {
            _read.Add(summary.Attempt);
            return _broken.Contains(summary.Attempt) ? throw new InvalidDataException("坏了") : runs[summary.Attempt - 1];
        });
    }

    [Fact]
    public void AutoAdvanceSwitchSurvivesSeekingAndManualSelectionAndStopsAtTheEnd()
    {
        var queue = Queue(4);
        queue.Enter(1); // 在回放库里从选中的那一次开始
        Assert.True(queue.AutoNext);
        queue.SetAutoAdvance(false);
        queue.End(false);
        Frame(queue);
        FinishBackgroundWork();
        Assert.Equal(-1, Frame(queue, 5));
        queue.Choose(2);
        Assert.Equal(2, Frame(queue));
        queue.Resume();
        queue.End(false);
        Assert.False(queue.AutoNext);
        Assert.Equal(-1, Frame(queue, 5));
        FinishBackgroundWork();
        queue.SetAutoAdvance(true);
        Assert.Equal(-1, Frame(queue, 5, settled: false));
        Assert.Equal(3, Frame(queue, ReplayQueue.Hold));
        queue.End(false);
        Assert.False(queue.AutoNext);
        Assert.Equal(-1, Frame(queue, 10));
    }

    [Fact]
    public void SwitchingAutoAdvanceDoesNotBypassPlaybackMismatchProtection()
    {
        var queue = Queue(3);
        queue.Enter(0);
        queue.ChartChanged = true;
        queue.End(true);
        queue.SetAutoAdvance(false);
        queue.SetAutoAdvance(true);
        Assert.True(queue.GaveUp);
        Assert.False(queue.AutoNext);
    }

    private void FinishBackgroundWork()
    {
        while (_work.Count > 0)
        {
            _work.Dequeue()();
        }
    }

    /// <summary>照 ReplayPlayer 的用法走一帧：交出来就进去播。返回进了第几个，没有切换时为 -1。</summary>
    private static int Frame(ReplayQueue queue, double seconds = 0.1, bool settled = true)
    {
        if (queue.Tick(seconds, settled) is not { } next)
        {
            return -1;
        }

        queue.Enter(next.Index);
        return next.Index;
    }

    /// <summary>一直走到切换为止，返回进了第几个和用了几秒；10 秒还没切换时为 -1。</summary>
    private static (int Index, double Seconds) RunUntilSwitch(ReplayQueue queue)
    {
        for (var i = 1; i <= 100; i++)
        {
            var index = Frame(queue);
            if (index >= 0)
            {
                return (index, i * 0.1);
            }
        }

        return (-1, 10);
    }

    [Fact]
    public void PlaysEveryAttemptInOrderWithoutInput()
    {
        var queue = Queue(5);
        Assert.Equal(1, queue.First()!.Recording.Attempt);
        var played = new List<int> { queue.Index };
        while (queue.HasNext)
        {
            Frame(queue, settled: false); // 播放中：预读下一次
            FinishBackgroundWork();
            queue.End(interrupted: false);
            played.Add(RunUntilSwitch(queue).Index);
        }

        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, played);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, _read); // 每个文件只读一次
        queue.End(false);
        Assert.False(queue.AutoNext); // 播完最后一次：停下来给总结
        Assert.Equal(-1, RunUntilSwitch(queue).Index);
    }

    [Fact]
    public void OnlyTheCurrentAndNextAttemptStayInMemory()
    {
        var queue = Queue(200);
        queue.First();
        for (var i = 0; i < 50; i++)
        {
            Frame(queue, settled: false);
            FinishBackgroundWork();
            Assert.InRange(queue.InMemory, 1, 2);
            queue.End(false);
            Assert.Equal(i + 1, RunUntilSwitch(queue).Index);
        }

        Assert.Equal(51, _read.Count); // 没有一口气全读
    }

    [Fact]
    public void WaitsForTheDeathToBeSeenBeforeMovingOn()
    {
        var queue = Queue(2);
        queue.First();
        Frame(queue, settled: false);
        FinishBackgroundWork();

        Assert.Equal(-1, Frame(queue, 100)); // 还在播，没有结束：不往下走
        queue.End(false);
        Assert.Equal(-1, Frame(queue, 100, settled: false)); // 死亡动画还没放完
        Assert.Equal(0, queue.HoldProgress);

        var (index, seconds) = RunUntilSwitch(queue);
        Assert.Equal(1, index);
        Assert.InRange(seconds, ReplayQueue.Hold, ReplayQueue.Hold + 0.21);
    }

    [Fact]
    public void ASlowDiskDelaysTheSwitchInsteadOfBlocking()
    {
        var queue = Queue(2);
        queue.First();
        queue.End(false);

        Assert.Equal(-1, RunUntilSwitch(queue).Index); // 下一次还没读好：继续等，不卡住主线程
        Assert.Single(_work); // 只排了一次读取
        FinishBackgroundWork();
        Assert.Equal(1, Frame(queue)); // 读好马上切，停顿早就够了
    }

    [Fact]
    public void BrokenFilesAreSkippedAndReportedOnce()
    {
        _broken.UnionWith(new[] { 1, 3, 4 });
        var queue = Queue(6);

        Assert.Equal(2, queue.First()!.Recording.Attempt); // 第一次就坏了：从第二次开始
        Assert.Equal((0, "InvalidDataException：坏了"), queue.TakeProblem());
        Assert.Null(queue.TakeProblem());

        Frame(queue, settled: false);
        FinishBackgroundWork();
        Frame(queue, settled: false); // 第 3 次坏了，接着读第 4 次
        FinishBackgroundWork();
        Frame(queue, settled: false);
        FinishBackgroundWork();
        queue.End(false);

        Assert.Equal(4, RunUntilSwitch(queue).Index); // 跳过 3、4，直接第 5 次
        Assert.Equal(new[] { 2, 3 }, new[] { queue.TakeProblem()!.Value.Index, queue.TakeProblem()!.Value.Index });
        Assert.Null(queue.TakeProblem());
        Assert.Equal(1, queue.Previous(4));
    }

    [Fact]
    public void NothingReadableMeansNoPlayback()
    {
        _broken.UnionWith(new[] { 1, 2 });
        var queue = Queue(2);

        Assert.Null(queue.First());
        Assert.Equal(-1, queue.Index);
        Assert.False(queue.HasNext);
    }

    [Fact]
    public void RunsWithoutAsyncInputOrHitsCannotBePlayed()
    {
        var sync = ReplaySessionTests.Run(0, 5);
        sync.AsyncInput = false;
        var empty = ReplaySessionTests.Run(10, 5);
        empty.Hits.Clear();
        var good = ReplaySessionTests.Run(20, 5);
        var all = new[] { sync, empty, good };
        var tracker = new ReplaySessionTracker();
        foreach (var run in all)
        {
            tracker.Assign(run);
        }

        var queue = new ReplayQueue(ReplaySessions.Group(all.Select(ReplaySummary.Of))[0], _work.Enqueue, s => all[s.Attempt - 1]);
        Assert.Same(good, queue.First()!.Recording);
    }

    [Fact]
    public void TheLastAttemptBeingBrokenEndsTheSessionThere()
    {
        _broken.Add(3);
        var queue = Queue(3);
        queue.First();
        Frame(queue, settled: false);
        FinishBackgroundWork();
        queue.End(false);
        Assert.Equal(1, RunUntilSwitch(queue).Index);

        Frame(queue, settled: false);
        FinishBackgroundWork();
        queue.End(false);
        Assert.False(queue.HasNext); // 后面都读不了：照常给总结，不一直等
        Assert.False(queue.AutoNext);
    }

    [Fact]
    public void HoldingStaysOnTheAttemptUntilReleased()
    {
        var queue = Queue(3);
        queue.First();
        Frame(queue, settled: false);
        FinishBackgroundWork();
        queue.End(false);
        queue.SetHeld(true);

        Assert.False(queue.AutoNext);
        Assert.Equal(-1, RunUntilSwitch(queue).Index);
        queue.SetHeld(false);
        Assert.Equal(1, Frame(queue)); // 接着往下时不用再等
        Assert.False(queue.Held);
    }

    [Fact]
    public void ReplayingTheEndingStillMovesOnAfterwards()
    {
        var queue = Queue(2);
        queue.First();
        Frame(queue, settled: false);
        FinishBackgroundWork();
        queue.End(false);
        queue.SetHeld(true);
        queue.Resume(); // 玩家点了「从死亡前 10 秒重看」

        Assert.Equal(-1, Frame(queue, 100)); // 正在重看
        queue.End(false);
        Assert.Equal(1, RunUntilSwitch(queue).Index);
    }

    [Fact]
    public void ChoosingAnAttemptSwitchesAsSoonAsItIsRead()
    {
        var queue = Queue(10);
        queue.First();
        queue.Choose(7);

        Assert.Equal(7, queue.Wanted);
        Assert.Equal(-1, Frame(queue, settled: false)); // 还没读好，接着播现在这一次
        FinishBackgroundWork();
        Assert.Equal(7, Frame(queue, settled: false)); // 不用等这一次播完
        Assert.Equal(-1, queue.Wanted);

        queue.Choose(queue.Previous(queue.Index));
        queue.Choose(queue.Previous(queue.Wanted)); // 连按两下
        FinishBackgroundWork();
        Assert.Equal(5, Frame(queue, settled: false));

        queue.Choose(99); // 不存在的不理
        queue.Choose(-1);
        Assert.Equal(-1, queue.Wanted);
    }

    [Fact]
    public void ChoosingABrokenAttemptStaysWhereItWas()
    {
        _broken.Add(5);
        var queue = Queue(6);
        queue.First();
        queue.Choose(4);
        Frame(queue, settled: false);
        FinishBackgroundWork();

        Assert.Equal(-1, Frame(queue, settled: false));
        Assert.Equal(-1, queue.Wanted);
        Assert.Equal(0, queue.Index);
        Assert.Equal(4, queue.TakeProblem()!.Value.Index);
    }

    [Fact]
    public void TheWholeSessionCanBeWatchedAgain()
    {
        var queue = Queue(2);
        queue.First();
        Frame(queue, settled: false);
        FinishBackgroundWork();
        queue.End(false);
        Assert.Equal(1, RunUntilSwitch(queue).Index);
        queue.End(false);

        queue.Choose(queue.Next(-1));
        FinishBackgroundWork();
        Assert.Equal(0, Frame(queue));
        Assert.True(queue.HasNext);
    }

    [Fact]
    public void GivesUpWhenTheReplayKeepsBreaking()
    {
        var queue = Queue(5);
        queue.First();
        Frame(queue, settled: false);
        FinishBackgroundWork();
        queue.End(interrupted: true);
        Assert.Equal(1, RunUntilSwitch(queue).Index); // 偶尔断一次：接着播下一次

        Frame(queue, settled: false);
        FinishBackgroundWork();
        queue.End(interrupted: true);
        Assert.True(queue.GaveUp);
        Assert.Equal(-1, RunUntilSwitch(queue).Index); // 接连断：停下来，不一次次断下去

        queue.Choose(queue.Next(queue.Index)); // 玩家仍可以自己往下
        FinishBackgroundWork();
        Assert.Equal(2, Frame(queue));
        Frame(queue, settled: false);
        FinishBackgroundWork();
        queue.End(interrupted: false);
        Assert.True(queue.AutoNext);
    }

    [Fact]
    public void AChangedChartStopsAtTheFirstBreak()
    {
        var queue = Queue(3);
        queue.First();
        queue.ChartChanged = true;
        queue.End(interrupted: true);

        Assert.False(queue.AutoNext);
    }
}
