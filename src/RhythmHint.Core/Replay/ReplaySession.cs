using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>
/// 录制时给每一局标上属于哪一次游玩（<see cref="ReplayRecording.Session"/>）、是其中第几次尝试（<see cref="ReplayRecording.Attempt"/>），
/// 回放库据此把一次游玩的多局归成一组、整段观看（2026-12-16 玩家：一首歌死了很多次，每次只能看一小段）。
/// 一次游玩从进关卡起，到通关或离开关卡止：死亡后重开、从检查点继续、暂停菜单里重开都算同一次。
/// </summary>
public sealed class ReplaySessionTracker
{
    private string _id = string.Empty;
    private int _attempts;
    private ReplaySummary? _last;

    /// <summary>上一局之后已经结束（通关了、离开了关卡），下一局算新的一次游玩。</summary>
    public bool Ended { get; private set; } = true;

    /// <summary>这一次游玩到现在存下了几局；还没有时为 0。</summary>
    public int Attempts => Ended ? 0 : _attempts;

    /// <summary>离开了关卡（换到别的场景、编辑器里回到编辑）。去校准再回来、暂停菜单里重开都不算离开，由调用方判断。</summary>
    public void Leave() => Ended = true;

    /// <summary>
    /// 一局结束、确定要记下来时调用（一下都没按的局不记，也不占序号）。换了关卡、谱面变了（重开会重新读关卡文件，谱师可能刚改过）也算新的一次。
    /// </summary>
    public void Assign(ReplayRecording recording)
    {
        var run = ReplaySummary.Of(recording);
        if (Ended || _last == null || !ReplaySessions.SameLevel(_last, run) || !ReplaySessions.SameChart(_last, run))
        {
            _id = Guid.NewGuid().ToString("N");
            _attempts = 0;
        }

        recording.Session = _id;
        recording.Attempt = ++_attempts;
        _last = run;
        Ended = run.Won;
    }
}

/// <summary>一次游玩：从进关卡到通关或离开，里面的每一次尝试按先后排好。</summary>
public sealed class ReplaySession
{
    internal ReplaySession(IReadOnlyList<ReplaySummary> attempts, bool recorded)
    {
        Attempts = attempts;
        Recorded = recorded;
        Total = recorded ? Math.Max(attempts.Count, attempts.Max(a => a.Attempt)) : attempts.Count;
        PlaySeconds = attempts.Sum(a => a.PlaySeconds);
    }

    /// <summary>每一次尝试，先打的在前。</summary>
    public IReadOnlyList<ReplaySummary> Attempts { get; }

    /// <summary>录制时就标好的；false 是旧回放，按录制时间和检查点推断出来的（见 <see cref="ReplaySessions"/>）。</summary>
    public bool Recorded { get; }

    /// <summary>这一次游玩一共几次尝试（含已经删掉的；旧回放不知道删没删过，就是现有的局数）。</summary>
    public int Total { get; }

    /// <summary>缺了几次（单独删掉、读不了的）。</summary>
    public int Missing => Total - Attempts.Count;

    /// <summary>各次尝试实际打了多久，加起来（秒，不含重开、倒计时）。</summary>
    public double PlaySeconds { get; }

    /// <summary>有两次以上的尝试，值得整段观看。</summary>
    public bool Watchable => Attempts.Count > 1;

    /// <summary>第 index 个是这次游玩里的第几次尝试（从 1 起；中间有删掉的，序号照录制时的，不重新编）。</summary>
    public int NumberOf(int index) => Recorded && Attempts[index].Attempt > 0 ? Attempts[index].Attempt : index + 1;

    /// <summary>这一局在里面排第几（从 0 起）；不在里面时为 -1。没有文件的一局（还没写完、没开自动保存）按录制时间认。</summary>
    public int IndexOf(ReplaySummary run)
    {
        for (var i = 0; i < Attempts.Count; i++)
        {
            // 复制出来的同一局文件不同，按序号认
            if (ReplaySessions.SameRun(Attempts[i], run) || (Recorded && run.Session == Attempts[i].Session && run.Attempt == Attempts[i].Attempt))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>
/// 把回放库里的每一局归成一次次游玩。有标识的（2.0.0 之后录的）照标识归；以前的回放没有标识，只有证据可靠时才归到一起：
/// 在整个回放库里时间上紧挨着、同一关同一张谱同一个倍速、上一局没有通关，并且
/// 从上一局打过的检查点继续（自制关卡一离开，游戏就把检查点清掉，所以一定还是那一次），间隔 <see cref="CheckpointGap"/> 以内；
/// 或者重开得很快（<see cref="RestartGap"/> 以内，来不及退出再进）。认不准的各算一次，不乱合并。
/// </summary>
public static class ReplaySessions
{
    /// <summary>从检查点继续时，上一局结束到这一局开始最多隔多久（秒）。暂停、看回放、去校准会隔得久一些。</summary>
    internal const double CheckpointGap = 180;

    /// <summary>从头重开时最多隔多久（秒）：含死亡动画、擦黑、倒计时；退出到选关再进来要更久。</summary>
    internal const double RestartGap = 15;

    /// <summary>两局的录制时间对不上（后一局开始得比前一局结束还早）最多差这么多（秒）仍算前后接着：录制时间只到秒附近、倍速按平均算。</summary>
    private const double Overlap = 2;

    /// <summary>归组。runs 要是整个回放库（别的关卡夹在中间说明中途离开过），顺序不限。返回的每一组按第一次尝试的时间排，先打的在前。</summary>
    public static List<ReplaySession> Group(IEnumerable<ReplaySummary> runs)
    {
        var ordered = runs.OrderBy(r => r.StartedAt).ThenBy(r => r.Attempt).ToList();
        var marked = new Dictionary<(string Session, string Level), (List<ReplaySummary> Runs, Dictionary<int, int> ByAttempt)>();
        var groups = new List<(List<ReplaySummary> Runs, bool Recorded)>();
        List<ReplaySummary>? guessed = null; // 正在往后接的那一组旧回放
        foreach (var run in ordered)
        {
            if (run.Session.Length > 0)
            {
                guessed = null;
                var key = (run.Session, run.LevelPath.ToUpperInvariant());
                if (!marked.TryGetValue(key, out var same))
                {
                    marked[key] = same = (new List<ReplaySummary>(), new Dictionary<int, int>());
                    groups.Add((same.Runs, true));
                }

                // 长时间练习可能有几千次重开。按尝试序号去重，重复文件优先展示玩家标记保留的那份。
                if (same.ByAttempt.TryGetValue(run.Attempt, out var index))
                {
                    if (run.Keep && !same.Runs[index].Keep) same.Runs[index] = run;
                }
                else
                {
                    same.ByAttempt.Add(run.Attempt, same.Runs.Count);
                    same.Runs.Add(run);
                }

                continue;
            }

            if (guessed != null)
            {
                var last = guessed[guessed.Count - 1];
                if (SameRun(last, run) || (SameLevel(last, run) && last.StartedAt == run.StartedAt))
                {
                    if (run.Keep && !last.Keep) guessed[guessed.Count - 1] = run;
                    continue; // 复制出来的同一局
                }

                if (Follows(last, run))
                {
                    guessed.Add(run);
                    continue;
                }
            }

            guessed = new List<ReplaySummary> { run };
            groups.Add((guessed, false));
        }

        foreach (var (list, recorded) in groups)
        {
            if (recorded)
            {
                list.Sort((a, b) => a.Attempt.CompareTo(b.Attempt)); // 打到一半改过系统时间时，序号比录制时间可靠
            }
        }

        return groups.Select(g => new ReplaySession(g.Runs, g.Recorded)).ToList();
    }

    /// <summary>这一局所在的那一次游玩；找不到时为 null。</summary>
    public static ReplaySession? Find(IEnumerable<ReplaySession> sessions, ReplaySummary run)
    {
        foreach (var session in sessions)
        {
            var first = session.Attempts[0];
            if (session.Recorded
                ? run.Session.Length > 0 && first.Session == run.Session && SameLevel(first, run)
                : run.Session.Length == 0 && session.IndexOf(run) >= 0)
            {
                return session;
            }
        }

        return null;
    }

    /// <summary>旧回放：next 是不是紧接着 last 打的（同一次游玩）。</summary>
    internal static bool Follows(ReplaySummary last, ReplaySummary next)
    {
        if (last.Won || !SameLevel(last, next) || !SameChart(last, next) || Math.Abs(last.Speed - next.Speed) > 1e-3)
        {
            return false;
        }

        var gap = (next.StartedAt - last.StartedAt).TotalSeconds - last.PlaySeconds;
        if (gap < -Overlap)
        {
            return false; // 时间叠在一起：改过系统时间，或者是从别处拷来的回放
        }

        var continued = next.StartFloor > 0 && next.StartFloor >= last.StartFloor && (last.EndFloor < 0 || next.StartFloor <= last.EndFloor);
        if (next.StartFloor > 0 && !continued)
        {
            return false; // 起点不在上一局打过的范围里：不是接着打的
        }

        // 官方关卡会存「继续」进度，离开再进来也能从检查点开始，不能当作没离开过的证据
        return gap <= (continued && IsLevelFile(next.LevelPath) ? CheckpointGap : RestartGap);
    }

    internal static bool SameLevel(ReplaySummary a, ReplaySummary b) =>
        a.LevelPath.Length > 0 || b.LevelPath.Length > 0
            ? string.Equals(a.LevelPath, b.LevelPath, StringComparison.OrdinalIgnoreCase)
            : a.LevelHash.Length > 0 && a.LevelHash == b.LevelHash; // 编辑器里还没保存过的新关卡没有路径（同 ReplayController.SameLevel）

    /// <summary>
    /// 同一张谱：砖块数和最后一块砖的时间都一样。这两个数由关卡算出，和倍速、从哪里开始、打到哪里都无关；谱面更新后几乎总会变。
    /// 缺了（没有录到）就不当作同一张。
    /// </summary>
    internal static bool SameChart(ReplaySummary a, ReplaySummary b) => SameChart(a.FloorCount, a.SongLength, b.FloorCount, b.SongLength);

    /// <summary>见 <see cref="SameChart(ReplaySummary, ReplaySummary)"/>；回放前拿录制时的数和现在的关卡比。</summary>
    public static bool SameChart(int floorsA, double lengthA, int floorsB, double lengthB) =>
        floorsA > 0 && floorsA == floorsB && Math.Abs(lengthA - lengthB) < 0.005;

    /// <summary>同一局：有文件的比文件。内存里的按游玩标识与尝试序号认，旧版才按录制时间。</summary>
    internal static bool SameRun(ReplaySummary a, ReplaySummary b) =>
        ReferenceEquals(a, b)
        || (a.Path.Length > 0 && b.Path.Length > 0
            ? string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase)
            : SameLevel(a, b) && (a.Session.Length > 0 && b.Session.Length > 0 && a.Attempt > 0 && b.Attempt > 0
                ? a.Session == b.Session && a.Attempt == b.Attempt
                : Math.Abs((a.StartedAt - b.StartedAt).TotalMilliseconds) < 1));

    /// <summary>是关卡文件，不是官方关卡的编号（「世界-关卡」）。</summary>
    private static bool IsLevelFile(string levelPath) => levelPath.IndexOfAny(new[] { '/', '\\' }) >= 0;
}
