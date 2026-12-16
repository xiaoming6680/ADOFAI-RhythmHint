using System;
using System.Diagnostics;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>
/// 重演：让游戏重开这一关，每帧在游戏取按键之前，扔掉玩家的真实按键、把到点的录制按键放进异步输入队列。
/// 星球、长按、死亡由游戏自己算；判定按录制结果钉住（倍速不是 1× 时游戏的判定窗口会变）。
/// 跳转和换倍速都是「从附近的砖重开」：游戏不支持在一关中途换位置或换速度。
/// </summary>
internal static class ReplayPlayer
{
    /// <summary>控制栏上的倍速档位（第四版原型）。</summary>
    public static readonly float[] Speeds = { 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f, 3f }; // 3 倍：2026-12-14 用户

    private static readonly Stopwatch RestartWatch = new();

    /// <summary>退出回放后多久（秒）内仍挡住玩家的按键（见 <see cref="ExitGuard"/>）。</summary>
    private const double ExitGuardSeconds = 0.5;

    private static readonly Stopwatch ExitWatch = new();

    /// <summary>
    /// 重开最多等多久（秒）：游戏还没开始重置关卡、或者重置后停在「按任意键开始」超过这么久，就退出回放（见 <see cref="Tick"/>）。
    /// 倒计时、检查点前的预备拍不算（慢放时会很长）；正常擦黑加重置一两秒。
    /// </summary>
    private const double RestartTimeout = 10;

    private static ReplayExpectations? _expectations;

    private static int _cursor;

    private static int _firstKey;

    private static int _fromFloor;

    private static int _savedCheckpoint;

    private static float _savedNextSpeed;

    /// <summary>回放前这一关的倍速（GCS.currentSpeedTrial）：练习模式下就是练习速度，退出时按它还原（见 <see cref="_practiceSpeedAfter"/>）。</summary>
    private static float _savedSpeed = 1f;

    /// <summary>
    /// 练习模式下回放结束后，游戏下一次重开时要换回的练习速度；没有时 null（见 <see cref="TakePracticeSpeed"/>）。
    /// 练习模式里回放直接写了 currentSpeedTrial（见 ReplayApi.Restart），结束时还原 nextSpeedRun 不管用。照不是练习模式时「下一局才换回原速」的样子，
    /// 这一局的砖块、歌曲 pitch 和判定保持回放的倍速（彼此一致），游戏下一次重开时再写回、重建砖块（ReplayHooks.ResetCustomLevelPrefix）。
    /// Left 是回放结束时的速度：这期间玩家自己在练习时间轴上改了速度的，听玩家的、不再换回。
    /// </summary>
    private static (float Restore, float Left)? _practiceSpeedAfter;

    /// <summary>
    /// 关掉 Mod 时（Main.OnToggle，在 <see cref="Stop"/> 之后）：清掉回放结束后还挂着、等游戏下一次重开才处理的东西（待换回的练习速度）。
    /// 补丁随后撤掉，没人再换回；不清的话重新打开 Mod 后第一次看回放会把它当成回放前的练习速度。
    /// 练习速度这时停在回放的倍速（这一局的砖块、pitch 和判定彼此一致），玩家可以在练习时间轴上自己改回。
    /// </summary>
    public static void Forget() => _practiceSpeedAfter = null;

    /// <summary>取走回放结束后要换回的练习速度（游戏重开关卡时调一次）；不用换回时 null。</summary>
    public static float? TakePracticeSpeed()
    {
        var pending = _practiceSpeedAfter;
        _practiceSpeedAfter = null;
        return pending is { } p && Math.Abs(ReplayApi.SpeedState().CurrentSpeed - p.Left) < 1e-3f ? p.Restore : null;
    }

    /// <summary>退出回放后离开关卡（回放前不在这一关）；否则从 <see cref="_exitFloor"/> 重开。见 <see cref="ExitPlan"/>。</summary>
    private static bool _exitLeaves;

    /// <summary>离开关卡后过一会儿记一次游戏的输入状态（见 <see cref="ReportAfterLeave"/>）。</summary>
    private static readonly Stopwatch LeftWatch = new();

    /// <summary>
    /// 注入暂停过（游戏暂停、窗口失去焦点）：下一次注入前核对游戏收到的按键数，少了的重新注入（见 <see cref="Inject"/>）。
    /// </summary>
    private static bool _resync;

    private static int _exitFloor;

    private static bool _waitingForStart;

    /// <summary>重开前游戏等过几次「按任意键开始」（见 <see cref="ResetStarted"/>）。</summary>
    private static int _waitCount;

    /// <summary>重开后见到过不是 PlayerControl 的状态（读不到游戏的计数时的退路）。</summary>
    private static bool _resetSeen;

    /// <summary>计数涨了以后见到过新一局的开局状态（Start、倒计时、检查点）：之后的 PlayerControl 才是新一局的。</summary>
    private static bool _sawNewRun;

    /// <summary>上一次重开还没完成时又要跳转：记下最后一次要去的地方，等上一次完成后再重开。</summary>
    private static (int Floor, double Time, RestartReason Reason)? _queued;

    /// <summary>已经为对齐重开过的那一下（录制里的砖号）：同一处再对不上就不再重开，照常停下。</summary>
    private static int _realignFloor = -1;

    /// <summary>注入时游戏的时间起点（offsetTick + 歌曲零点 + 输入偏移，秒）：变了就记日志（之后的按键本来就按新起点换算）。</summary>
    private static double? _clockOrigin;

    /// <summary>
    /// 录制里这一下属于别的砖、游戏却拿它判这块砖时，偏差相差超过这么多（毫秒）就不按录制结果判定。
    /// 伪双押同一时刻的几下可能换个顺序判，偏差只差几十毫秒；差得多说明重演已经和录制错开（见 <see cref="BeginJudging"/>）。
    /// </summary>
    private const double ForceToleranceMs = 100;

    private static string _state = string.Empty;

    /// <summary>
    /// 重开后游戏停在「按任意键开始」（scrController.WaitForStartCo 一直等 AnyValidInputWasTriggered）。回放里玩家的按键都被扔掉、
    /// 这个方法也被补丁压成 false，所以由回放替玩家按（2026-12-09 实测卡在这里）。只在这次重开真的开始等了以后才按：
    /// 擦黑期间旧的一局可能也停在开始前，替它按了会让旧的一局开跑；同一次等待里多按几帧没关系，游戏收到第一下就不再问。
    /// </summary>
    public static bool StartPressDue => Active && _waitingForStart && !_exitQueued && _state == "Start" && ResetStarted && ReplayApi.SongReady() && !ReplayApi.InLevelEditor();

    /// <summary>
    /// 这次重开已经把关卡重置好、开始等「按任意键开始」了：游戏每重置一次关卡就新开一次等待（scnGame.Play → WaitForStartCo，
    /// 计数 waitForStartCoCallCount 加一）。不能只看状态名：擦黑要半秒左右，这段时间旧的一局还停在 PlayerControl，
    /// 2026-12-09 日志里第二次跳转就因此「0 毫秒重开完成」，提前开始注入，按键时间基准错开约 75 秒。
    /// </summary>
    private static bool ResetStarted
    {
        get
        {
            if (_editorRestart)
            {
                return true; // 编辑器里没有「按任意键开始」，重开当场完成（ReplayApi.RestartInEditor），等计数永远不涨
            }

            var count = ReplayApi.WaitForStartCount();
            return count >= 0 ? count > _waitCount : _resetSeen;
        }
    }

    /// <summary>这次重开是在关卡编辑器里（见 <see cref="ResetStarted"/>）。</summary>
    private static bool _editorRestart;

    /// <summary>回放开始前自动播放开着（编辑器里按 A），回放时关掉、结束后还原。</summary>
    private static bool _savedAutoPlay;

    /// <summary>回放开始前控制器的不死模式；回放照录制时的设（<see cref="Core.ReplayRecording.NoFail"/>），结束后还原。没有记下时为 null。</summary>
    private static bool? _savedNoFail;

    /// <summary>回放开始前这一次游玩的死亡次数、已用检查点和判定累计，结束后还原（见 <see cref="ReplayCounters"/>）。</summary>
    private static object? _savedCounters;

    /// <summary>原地退出后的重开还没完成时，上面这份留着再还原一次死亡次数（见 <see cref="TickExit"/>）。</summary>
    private static object? _exitCounters;

    /// <summary>
    /// 回放开始前关卡编辑器里选中的那块砖（试玩中是开始试玩前选中的，见 ReplayApi.EditorSelection）；结束时选回它，不在编辑器里或认不出时 null。
    /// 回放在编辑器里重开时选中起点那块砖再试玩，游戏记下的「开始试玩前选中的砖」就成了回放的起点，原来退出后选中的是它，不是玩家原来选的。
    /// </summary>
    private static int? _editorSelection;

    private static int _forcedCount;

    private static int _forcedChanged;

    public static bool Active { get; private set; }

    /// <summary>回放前玩家所在的地方（回放自己载入了这一关时），退出回放时回到这里；就在这一关里开始的为 null。</summary>
    public static ReplayOrigin? Origin { get; private set; }

    public static ReplayRecording? Recording { get; private set; }

    public static ReplayAnalysis? Analysis { get; private set; }

    /// <summary>整段观看的播放队列（一次游玩的各次尝试连着播，见 <see cref="TickQueue"/>）；看单独一局时为 null。</summary>
    public static ReplayQueue? Queue { get; private set; }

    /// <summary>
    /// 玩家自己选的倍速；没有选过、或者选回了这一局录制时的速度为 null。整段观看时选过的倍速一直用下去，没选过时每一次按各自录制时的速度播。
    /// </summary>
    private static float? _chosenSpeed;

    /// <summary>核对过关卡和录制时是不是同一张谱（每次打开回放只核对一次，见 <see cref="CheckChart"/>）。</summary>
    private static bool _chartChecked;

    public static float Speed { get; private set; } = 1f;

    /// <summary>正在重开（跳转、换倍速），画面在擦黑。</summary>
    public static bool Busy => Active && _waitingForStart;

    /// <summary>刚开始播、第一次重开还没完成（加载过渡盖着画面，见 ReplayHud.Opening）。</summary>
    public static bool Starting => Busy && _reason == RestartReason.Start;

    private static RestartReason _reason;

    /// <summary>整段观看正在切到另一次尝试（重开中）。</summary>
    public static bool EnteringAttempt => Busy && (_queued?.Reason ?? _reason) == RestartReason.Next;

    /// <summary>
    /// 重开中、画面已经到了新的位置（擦黑结束、新一局进了开局状态：等开始、倒计时、检查点），只差预备拍走完。
    /// 顶部「正在跳转」到这时就收起（2026-12-09 用户：实际上已经跳转过去了，提示要等倒计时结束才消失）。
    /// </summary>
    public static bool Arrived => Busy && _sawNewRun;

    /// <summary>播到录制的结尾（死亡、通关、退出的地方）了，或者重演在半路断了（见 <see cref="Interrupted"/>）。</summary>
    public static bool Ended { get; private set; }

    /// <summary>死亡后最多等游戏的死亡动画这么久再弹本局总结（游戏进不了死亡画面时不一直等）。</summary>
    private const float DeathAnimationMax = 3f;

    private static float _endedAt;

    /// <summary>整段观看：这一次播完了，稍后自动进下一次（不弹本局总结）。</summary>
    public static bool HandingOff => Ended && Queue is { AutoNext: true };

    /// <summary>本局总结可以弹出了：播完、死亡动画也放完了；整段观看时后面还会自动播就不弹。</summary>
    public static bool SummaryReady => Settled && !HandingOff;

    /// <summary>
    /// 这一局播完、游戏的死亡动画也放完了：死亡时等游戏的死亡动画（星球炸开）放完、进到死亡画面（Fail2）再弹，最多等 <see cref="DeathAnimationMax"/> 秒
    /// （2026-12-14 用户：死亡的时候最好看到死亡动画再跳总结）；通关、播到录制结尾马上弹。
    /// </summary>
    private static bool Settled => Ended
        && (EndState != "Fail" || ReplayApi.State() != "Fail" || UnityEngine.Time.unscaledTime - _endedAt > DeathAnimationMax);

    /// <summary>停下时游戏的状态（Fail、Fail2、Won；播到录制结尾自己停住时是 end）。</summary>
    public static string EndState { get; private set; } = string.Empty;

    /// <summary>停下时星球所在的砖、歌曲时间。</summary>
    public static int EndFloor { get; private set; }

    public static double EndTime { get; private set; }

    /// <summary>
    /// 重演在录制没有死的地方死了（游戏死了，录制却是通关、退出，或者死在别处）：本局总结写「重演中断」，不写录制的结果
    /// （2026-12-09 用户：按 Win 键强制死亡后还弹出通关界面）。
    /// </summary>
    public static bool Interrupted => Ended && EndState is "Fail" or "Fail2" && Recording != null && !_outlived
        && !(Recording.Result.StartsWith("died", StringComparison.Ordinal) && Math.Abs(EndFloor - Recording.EndFloor) <= 1);

    /// <summary>停下时录制已经结束、录制里没有死（见 <see cref="ReplayPlan.Outlived"/>）：之后没有按键了，游戏里死掉不算中断。</summary>
    private static bool _outlived;

    /// <summary>回放中暂停时不弹游戏的暂停菜单。</summary>
    public static bool SuppressPauseMenu => Active;

    /// <summary>回放中倍速不是录制时的速度时，过载条不涨。</summary>
    public static bool SuppressOverload => Active && Recording != null && Math.Abs(Speed - Recording.Speed) > 1e-3;

    /// <summary>游戏正在判定注入的这一下时，录制里这一下的判定名字；其余时候 null。</summary>
    public static string? ForcedMargin { get; private set; }

    /// <summary>倍速不能用时（倍速相关补丁没装上）只能原速。</summary>
    public static bool SpeedAvailable => ReplayPatches.ForceReady;

    /// <summary>这次重开是为了换倍速（顶部显示「正在切换到 0.5×」，否则显示「正在跳转到 1:23.4」）。</summary>
    public static bool PendingSpeedChange { get; private set; }

    /// <summary>跳转、重开前的歌曲时间（画面擦黑时进度条停在这里）。</summary>
    public static double PendingTime { get; private set; }

    /// <summary>
    /// 开始播一局。origin：这一关是回放自己载入的时，载入前玩家所在的地方（菜单、选关界面、自制关卡列表，或在别的关卡里点了 F8 回放库）；
    /// 就在这一关里开始时为 null。
    /// </summary>
    /// <param name="startAt">从这个歌曲时间开始、直接播放（死亡画面上看刚才这一局时从死亡前几秒开始，见 ReplayPlan.StartNearEnd）；null 从头开始。</param>
    /// <param name="backToWindow">从设置窗口的回放库打开：正常退出回放后回到回放库（见 <see cref="Exit"/>）。</param>
    /// <param name="queue">整段观看：recording 是队列里现在这一次，播完自动往下（见 <see cref="TickQueue"/>）；null 只看这一局。</param>
    public static void Start(ReplayRecording recording, ReplayOrigin? origin = null, double? startAt = null, bool backToWindow = false, ReplayQueue? queue = null)
    {
        if (!Active)
        {
            (_savedCheckpoint, _savedNextSpeed, var current) = ReplayApi.SpeedState();
            _savedSpeed = TakePracticeSpeed() ?? current; // 上一次回放结束后还没重开过时，练习速度还是上一次回放的倍速，按要换回的算
            // 自动播放开着时星球自己走、注入的按键会打乱它（编辑器里试玩常开着）：回放期间关掉，结束后还原
            _savedAutoPlay = ReplayApi.AutoPlay();
            if (_savedAutoPlay)
            {
                ReplayApi.SetAutoPlay(false);
            }

            _savedNoFail = ReplayApi.NoFail();
            _savedCounters = ReplayCounters.Save();
            _editorSelection = ReplayApi.EditorSelection(); // 编辑器里重开要选中起点那块砖，结束时选回玩家原来选的

            Origin = origin;
            (_exitLeaves, _exitFloor) = ExitPlan(origin != null);
            PanelOverride.Clear();
        }

        Queue = queue;
        _chosenSpeed = null;
        _chartChecked = false;
        _backToWindow = backToWindow; // 换看另一局时按这一局是从哪里打开的
        Play(recording, new ReplayAnalysis(recording), startAt, RestartReason.Start);
    }

    /// <summary>
    /// 换成这一局、重开关卡开始播（打开回放，或整段观看切到另一次尝试）。回放前的倍速、检查点这些在 <see cref="Start"/> 里已经记下，
    /// 切换尝试时不动它们，退出时还原的还是打开回放之前的样子。
    /// </summary>
    private static void Play(ReplayRecording recording, ReplayAnalysis analysis, double? startAt, RestartReason reason)
    {
        Recording = recording;
        Analysis = analysis;
        Active = true;
        _exitQueued = false; // 换看另一局：之前排着的退出作废（整段观看自动切换前先看有没有排着的退出，见 TickQueue）
        _realignFloor = -1;
        ReplayApi.LockOtherInputs(true);
        ReplayApi.SetNoFail(recording.NoFail); // 照录制时：开着不死模式录的一局，漏按的地方星球要自己走过去，不然在第一处漏按就死
        Speed = _chosenSpeed ?? (float)recording.Speed;
        Main.Mod.Logger.Log($"回放：开始（{(Queue != null ? $"整段观看第 {Queue.Session.NumberOf(Queue.Index)} / {Queue.Session.Total} 次，" : string.Empty)}{recording.DisplayTitle}，{recording.Hits.Count} 次判定，第 {recording.StartFloor}–{recording.EndFloor} 块，{recording.Result}"
            + $"{(recording.NoFail ? "，不死模式" : string.Empty)}）");
        _arrive = null;
        if (startAt is double at)
        {
            RestartAt(ReplayPlan.SeekFloor(recording, at, canStart: ReplayApi.CanRestartAt), at, reason);
            return;
        }

        RestartAt(recording.StartFloor, recording.Hits.Count > 0 ? recording.Hits[0].T : 0, reason);
    }

    /// <summary>
    /// 整段观看（2026-12-16 玩家：一首歌死了很多次，每次死亡都是单独一段短回放，没法连着看）：后台预读下一次尝试；这一次播完、
    /// 死亡动画放完后稍停一下，自动重开进下一次，和当时死后重来一样；玩家点了别的一次时读好就切过去。返回是否切换了。
    /// 窗口失焦、设置窗口或编辑器开着、正在拖进度条时不往下走，免得玩家没在看时播过去、拖到一半换了一局。
    /// 点了退出在等重置完成、或者已经在换看另一局（加载过渡正盖上）时也不切。
    /// </summary>
    private static bool TickQueue()
    {
        if (Queue is not { } queue || _exitQueued || ReplayController.Loading)
        {
            return false;
        }

        while (queue.TakeProblem() is { } problem)
        {
            var number = queue.Session.NumberOf(problem.Index);
            Main.Mod.Logger.Warning($"回放：整段观看跳过第 {number} 次尝试（{problem.Reason}）：{queue.Session.Attempts[problem.Index].Path}");
            ReplayHud.Notice(Lang.M("第 {0} 次尝试的回放无法读取，已跳过。", number));
        }

        var watching = Focused && !ReplayController.KeysTaken && !ReplayHud.Dragging;
        if (queue.Tick(UnityEngine.Time.unscaledDeltaTime, Settled && watching) is not { } next)
        {
            return false;
        }

        queue.Enter(next.Index);
        Play(next.Replay.Recording, next.Replay.Analysis, null, RestartReason.Next);
        return true;
    }

    /// <summary>整段观看：换到上一次（-1）、下一次（1）尝试；没有了就不动。</summary>
    public static void GoAttempt(int direction)
    {
        if (!Active || Queue is not { } queue)
        {
            return;
        }

        var from = queue.Wanted >= 0 ? queue.Wanted : queue.Index; // 连按时从刚点的那一次接着数
        queue.Choose(direction > 0 ? queue.Next(from) : queue.Previous(from));
    }

    /// <summary>
    /// 播放键、空格：播放中暂停或继续；播完后从头重看。整段观看时，正要自动进下一次的先停住（弹出这一次的总结），停住的接着往下播。
    /// </summary>
    public static void PlayOrPause()
    {
        if (HandingOff)
        {
            Queue!.SetHeld(true);
        }
        else if (Ended && Queue is { AutoAdvance: false, HasNext: true })
        {
            GoAttempt(1);
        }
        else if (Ended && Queue is { Held: true, HasNext: true })
        {
            Queue.SetHeld(false);
        }
        else if (Ended)
        {
            SeekTo(0);
        }
        else
        {
            TogglePause();
        }
    }

    /// <summary>
    /// 现在的关卡和录制时是不是同一张谱（砖块数、最后一块砖的时间，见 <see cref="ReplaySessions.SameChart(int, double, int, double)"/>）：
    /// 关卡更新过时录下的按键多半对不上，先说明，免得玩家以为是回放坏了；照样播，对不上时停在「重演中断」。
    /// </summary>
    private static void CheckChart()
    {
        if (_chartChecked || Recording is not { FloorCount: > 0 } recording)
        {
            return;
        }

        _chartChecked = true;
        var (_, floors, _, length) = ReplayApi.EndInfo();
        if (ReplaySessions.SameChart(recording.FloorCount, recording.SongLength, floors, length))
        {
            return;
        }

        if (Queue != null)
        {
            Queue.ChartChanged = true;
        }

        Main.Mod.Logger.Warning($"回放：谱面和录制时不同（录制时 {recording.FloorCount} 块、{recording.SongLength:0.###} 秒，现在 {floors} 块、{length:0.###} 秒）");
        ReplayHud.Notice(Lang.M("关卡已更改，与录制时不同，重演可能中断。"));
    }

    /// <summary>
    /// 跳到某个歌曲时间：从它之前最后一块被打到的砖重开（游戏会先放几拍预备）。pauseThere：播到这个时间后暂停
    /// （往回逐下、从死亡前几秒开始）。停点在重开完成后才生效：跳转被排队时（上一次重开还在擦黑）不会被清掉。
    /// </summary>
    public static void SeekTo(double songTime, bool pauseThere = false)
    {
        if (!Active || Recording == null)
        {
            return;
        }

        if (Queue is { HasNext: true } && songTime >= Recording.EndT && !pauseThere)
        {
            GoAttempt(1); // 整段观看：快进过了这一次的结尾就进下一次，不在死亡前来回重开
            return;
        }

        var target = Math.Max(0, Math.Min(songTime, Recording.EndT));
        _arrive = pauseThere ? target : null;
        RestartAt(ReplayPlan.SeekFloor(Recording, target, canStart: ReplayApi.CanRestartAt), target, RestartReason.Seek);
    }

    /// <summary>重开完成后要播到并暂停的歌曲时间（见 <see cref="SeekTo"/>）。</summary>
    private static double? _arrive;

    // 音乐检查（见 CheckMusic）：这一段可以操作、没暂停起过了多久（负数为还没开始算）；这一段查过没有
    private static float _musicSince = -1f;
    private static bool _musicChecked;

    public static void SetSpeed(float speed)
    {
        if (!Active || Recording == null || Math.Abs(speed - Speed) < 1e-3 || (!SpeedAvailable && Math.Abs(speed - Recording.Speed) > 1e-3))
        {
            return;
        }

        Speed = speed;
        _chosenSpeed = Math.Abs(speed - Recording.Speed) < 1e-3 ? null : speed;
        var now = Now;
        RestartAt(ReplayPlan.SeekFloor(Recording, now, canStart: ReplayApi.CanRestartAt), now, RestartReason.Speed);
    }

    /// <summary>
    /// 回放现在播到的歌曲时间。正在重开（擦黑、等开始）时游戏的歌曲进度还是旧的或乱的，用要跳去的时间
    /// （2026-12-09 日志：卡在开始前时点倍速，按游戏的进度从第 1132 块重开了）；播完时是这一局结束的时间。
    /// </summary>
    public static double Now => !Active || Recording == null ? ReplayApi.SongPosition() : Busy ? PendingTime : Ended ? Recording.EndT : ReplayApi.SongPosition();

    /// <summary>游戏窗口有焦点。测试版的自动截图在屏幕外测回放时当作有（只在那个测试进程里，见 AutoShot.ActFocused）。</summary>
    internal static bool Focused =>
#if RHYTHMHINT_DEV
        AutoShot.ActFocused ||
#endif
        UnityEngine.Application.isFocused;

    /// <summary>
    /// 窗口失去焦点（按 Win 键、切到别的程序）时暂停回放：游戏的 UpdateInput 在失焦时每帧清空按键队列（AsyncInputManager.ClearKeys），
    /// 注入的按键会被清掉、星球冲过去死掉（2026-12-09 用户：按 Win 键会强制死亡；日志里注入 257 个、游戏只收到 252 个）。
    /// 回来后按空格继续。
    /// </summary>
    public static void PauseForFocusLoss()
    {
        if (!Active || _waitingForStart || Ended || ReplayApi.Paused() || ReplayApi.State() != "PlayerControl")
        {
            return;
        }

        ReplayApi.TogglePause();
        Main.Mod.Logger.Log("回放：窗口失去焦点，已暂停（游戏失焦时会清空按键队列）");
    }

    /// <summary>游戏暂停着（回放中暂停复用游戏自己的暂停；玩家按 Esc 暂停也算）。</summary>
    public static bool Paused => Active && ReplayApi.Paused();

    public static void TogglePause()
    {
        if (!Active || _waitingForStart || Ended)
        {
            return;
        }

        if (ReplayApi.State() != "PlayerControl" && !ReplayApi.Paused())
        {
            return;
        }

        ReplayApi.TogglePause();
    }

    /// <summary>暂停时逐下：往后是接着播到下一下再停住（不用重开）；往前要从附近的砖重开，停在上一下。</summary>
    public static void Step(int direction)
    {
        if (!Active || Analysis == null || (_waitingForStart && !ResetStarted))
        {
            return;
        }

        var now = Now;
        var current = Analysis.LastAt(now);
        if (direction > 0)
        {
            var next = current + 1;
            if (next >= Analysis.Presses.Count || Ended)
            {
                return;
            }

            _stepTarget = Analysis.Presses[next].T;
            if (ReplayApi.Paused())
            {
                ReplayApi.TogglePause();
            }
        }
        else if (current > 0)
        {
            SeekTo(Analysis.Presses[current - 1].T, pauseThere: true); // 重开后播到上一下停住
        }
    }

    private static double? _stepTarget;

    /// <summary>
    /// 刚退出回放：点「退出回放」的那一下还会被游戏收到（按钮在鼠标按下时响应，异步输入里的鼠标按键晚一帧才进队列），
    /// 停在死亡、通关画面时游戏会拿它再重开一次或离开关卡，擦黑音效响两声（2026-12-09 用户）。这段时间里照回放中一样挡住；
    /// 原地退出后的重开（<see cref="ExitRestarting"/>）没完成时也挡住，玩家的按键不交给正要被重置掉的旧的一局。
    /// </summary>
    public static bool ExitGuard => ExitRestarting || (ExitWatch.IsRunning && ExitWatch.Elapsed.TotalSeconds < ExitGuardSeconds);

    /// <summary>
    /// 原地退出回放后游戏重开这一关之前的等待计数（见 <see cref="ResetStarted"/>）；没有在等这次重开时为 null。
    /// 退出时先结束回放（<see cref="Active"/> 为假）再让游戏重开，擦黑的半秒左右旧的一局还在走、没有按键：
    /// 原来星球会死一次，SaveCustom 不再被跳过，官方关卡还会存「继续」进度。见 <see cref="ExitRestarting"/>。
    /// </summary>
    private static int? _exitWait;

    /// <summary>记下 <see cref="_exitWait"/> 时的关卡控制器（scrController.instance）：场景整个重载后换成新的、计数从 0 重新数，比不出变化，换了就算重开好。</summary>
    private static object? _exitController;

    /// <summary>
    /// 记下 <see cref="_exitWait"/> 以后见过游戏在擦黑（读不到等待计数时的退路：擦黑完了、新一局到了开局状态才算重开好）。
    /// 原来的退路是「状态和退出时不同」，排队的退出是在开局前（Start）执行的，新一局也停在 Start，永远比不出来。
    /// </summary>
    private static bool _exitSawWipe;

    /// <summary>
    /// 原地退出回放后游戏还在擦黑、重置这一关，新的一局还没停到「按任意键开始」：这段时间补丁照回放中一样不判死、
    /// 不写成绩和「继续」进度（<see cref="GuardsGame"/>）。自己带上限：从退出算起最多 <see cref="RestartTimeout"/> 秒，
    /// 不靠 TickExit 每帧被调到（离开关卡、回放控制器停了的时候保护也不会一直挂着）。
    /// </summary>
    public static bool ExitRestarting => _exitWait != null && ExitWatch.Elapsed.TotalSeconds <= RestartTimeout;

    /// <summary>回放中，或原地退出回放后的重开还没完成：补丁不让游戏写成绩、「继续」进度（只在这段时间，平时照常）。</summary>
    public static bool GuardsGame => Active || ExitRestarting;

    /// <summary>回放重开、原地退出后的重开期间：旧的一局不判死（scrPlayer.Die 补丁）。</summary>
    public static bool HoldsDeath => Busy || ExitRestarting;

    /// <summary>
    /// 在跳转的擦黑里点了退出：等这次重置好再退出（见 <see cref="Exit"/>）。擦黑途中再重开，游戏不回调，重开会一直等；
    /// 离开关卡换场景同样要擦黑。
    /// </summary>
    private static bool _exitQueued;

    /// <summary>
    /// 退出回放后去哪（2026-12-09 用户：退出后人在关卡里，倒计时已经开始，没操作就死了两次）。回放前不在这一关
    /// （从菜单、选关界面、别的关卡的 F8 回放库载入的）：离开关卡，同游戏暂停菜单里的退出。回放前在这一关：
    /// 死亡画面、开局前从游戏本来要重开的地方（这一局的检查点）重开；通关画面从头重开。
    /// 通关后游戏不清检查点，打到通关时 GCS.checkpointNum 还是最后经过的检查点（Avantgarde 打到通关后是第 634 块），
    /// 原来退出时还原它再重开，就成了「从第 634 块继续」。
    /// </summary>
    private static (bool Leave, int Floor) ExitPlan(bool loaded)
    {
        if (loaded)
        {
            return (true, 0);
        }

        return ReplayApi.State() == "Won" ? (false, 0) : (false, Math.Max(0, ReplayApi.SpeedState().Checkpoint));
    }

    /// <summary>
    /// 退出回放：还原倍速，回到进回放之前的地方（见 <see cref="ExitPlan"/>）。重开时重建砖块（同暂停菜单的重新开始），
    /// 停在「按任意键开始」，由玩家自己开始。
    /// </summary>
    public static void Exit()
    {
        if (!Active)
        {
            return;
        }

        if (_waitingForStart && !ResetStarted)
        {
            // 正在跳转的擦黑里：这时再重开会和这次叠在一起（同 RestartAt），换场景也要擦黑。等这次重置好再退出（见 Tick）
            if (!_exitQueued)
            {
                _exitQueued = true;
                Main.Mod.Logger.Log("回放：正在重开，等重置完成后退出");
            }

            return;
        }

        _exitQueued = false;
        var back = _backToWindow; // ExitHere 里的 Stop 会清掉它
        ExitHere();
        if (back)
        {
            ReplayController.AfterExit(); // 从设置窗口回放库进来的：退出后回到回放库
        }
    }

    /// <summary>
    /// 这一局是从设置窗口的回放库打开的：正常退出（<see cref="Exit"/>）后回到回放库（2026-12-14 用户：从 F8 进的回放，退出时应回到 F8）。
    /// 跟着这一次回放走：开始时设，<see cref="Stop"/> 时清。原来记在 ReplayController 里，跳转超时、载入超时、没开异步输入这些失败路径不清，
    /// 之后用快捷键看任意一局、退出时都会弹出回放库。
    /// </summary>
    private static bool _backToWindow;

    private static void ExitHere()
    {
        // 练习模式下下一局的速度不看 nextSpeedRun，按回放前的练习速度重开（见 ReplayApi.Restart）
        var speed = ReplayApi.PracticeMode() ? _savedSpeed : _savedNextSpeed;
        var floor = _exitFloor;
        ExitWatch.Restart();
        if (_exitLeaves && Origin is { } origin)
        {
            // 照游戏暂停菜单的退出：先让关卡停住再离开（回放中暂停时不弹暂停菜单，这时 Active 还为真）
            ReplayApi.Freeze();
            Stop(unpause: false);
            Main.Mod.Logger.Log($"回放：退出后回到回放前所在的地方（{(origin.Scene.Length > 0 ? origin.Scene : "选关")}），关卡停住后离开");
            ReplayApi.LeaveTo(origin);
            LeftWatch.Restart();
            return;
        }

        if (ReplayApi.InLevelEditor())
        {
            // 编辑器里：退出回放就回到编辑（同试玩中按 Esc）。选中的是回放开始前玩家选的那块砖（试玩中开始看的，是开始试玩前选的）：
            // Stop 先把游戏记下的「开始试玩前选中的砖」改回它，回到编辑时游戏就选中它。原来是回放的起点那块砖。
            // 开始试玩前选的是装饰时，回到装饰旁的那块砖、不再选中装饰（游戏记装饰的字段是私有的，回放重开时被清掉了）
            Stop(unpause: false);
            ReplayApi.BackToEditing();
            Main.Mod.Logger.Log("回放：退出后回到关卡编辑器的编辑状态");
            return;
        }

        Stop();
        // 回放已经结束，但重开完成之前旧的一局还在走：照回放中一样不判死、不写成绩和进度、不收玩家的按键（见 ExitRestarting）
        GuardUntilNewRun(ReplayApi.WaitForStartCount());
        Main.Mod.Logger.Log($"回放：退出后从第 {floor} 块重开，停在「按任意键开始」");
        ReplayApi.Restart(floor, speed, rebuild: true);
    }

    /// <summary>
    /// 回放已经结束、旧的一局还在等游戏重置时，照回放中一样护住它（见 <see cref="ExitRestarting"/>）：before 是游戏这次重置之前的等待计数。
    /// 新一局到了开局状态、离开关卡（Stop）或过了 <see cref="RestartTimeout"/> 秒撤掉。
    /// </summary>
    private static void GuardUntilNewRun(int before)
    {
        _exitWait = before;
        _exitController = ReplayApi.Controller();
        _exitSawWipe = false;
        ExitWatch.Restart();
    }

    /// <summary>原地退出后的重开（见 <see cref="ExitRestarting"/>）：新的一局到了开局状态就算完成；超时也不再等。</summary>
    private static void TickExit(string state)
    {
        if (_exitWait is not int before)
        {
            return;
        }

        var count = ReplayApi.WaitForStartCount();
        var wiping = ReplayApi.Wiping();
        _exitSawWipe |= wiping;
        // 控制器换了：场景整个重载，新控制器的计数从 0 重新数，比不出变化，旧的一局已经没了
        var replaced = !ReferenceEquals(ReplayApi.Controller(), _exitController);
        // 读得到计数时看计数涨了没有；读不到时看擦黑：见过擦黑、现在擦完了（游戏擦黑后马上重置关卡）
        var reset = count >= 0 ? count > before : _exitSawWipe && !wiping;
        if (replaced || (reset && state is "Start" or "Countdown" or "Checkpoint"))
        {
            _exitWait = null;
            _exitController = null;
            ReplayCounters.RestoreDeaths(_exitCounters); // 在死亡动画里退出时，旧的一局随后还会进死亡画面，死亡次数又加了一
            _exitCounters = null;
            Main.Mod.Logger.Log($"回放：退出后的重开完成（{ExitWatch.ElapsedMilliseconds} 毫秒{(replaced ? "，关卡控制器已换成新的" : string.Empty)}）");
        }
        else if (ExitWatch.Elapsed.TotalSeconds > RestartTimeout)
        {
            _exitWait = null;
            _exitController = null;
            Main.Mod.Logger.Warning($"回放：退出后的重开 {RestartTimeout} 秒还没完成（游戏状态 {state}，等待计数 {count} / 退出前 {before}），不再挡住游戏");
        }
    }

    private static void RestartAt(int floor, double songTime, RestartReason reason)
    {
        if (_exitQueued)
        {
            return; // 已经点了退出、在等这次重置好：不再跳转
        }

        PendingTime = songTime;
        PendingSpeedChange = reason == RestartReason.Speed;
        if (_waitingForStart && !ResetStarted)
        {
            // 上一次重开还在擦黑：两次重开叠在一起，游戏会先后重置两遍，后一遍发生在已经开始注入以后，
            // 按键时间基准错开，之后还会卡在「按任意键开始」（2026-12-09 日志）；擦黑途中再擦黑，游戏不回调，重开会一直等。
            // 等这次重置好再跳到最后要去的地方。已经重置好、在走倒计时或检查点前的预备拍时直接重开，不等倒计时走完
            // （2026-12-12 用户：快进、慢放、快放都要等倒计时结束才执行；游戏暂停菜单在倒计时里重新开始也是这样）
            _queued = (floor, songTime, reason);
            return;
        }

        _queued = null;
        _reason = reason;
        _clockOrigin = null;

        ReplayApi.EnsureUnpaused();
        _fromFloor = floor;
        _firstKey = ReplayPlan.FirstKeyFrom(Recording!, floor);
        _cursor = _firstKey;
        _expectations = new ReplayExpectations(Recording!);
        _waitingForStart = true;
        _waitCount = ReplayApi.WaitForStartCount();
        _resetSeen = false;
        _sawNewRun = false;
        Ended = false;
        Queue?.Resume();
        _forcedCount = _forcedChanged = 0;
        _stepTarget = null;
        _musicSince = -1f;
        _musicChecked = false;

        ReplayRecorder.BeginReplaySegment();
        RestartWatch.Restart();
        _resync = false;
        // 开始播放、错开后对齐时重建砖块，和游戏暂停菜单里的「重新开始」一样（scrController 里那条路 remakeFloors 为 true）。
        // 游戏只有死后重开才不重建；通关后从不这样重开。2026-12-09 打完 Avantgarde 马上观看，不重建地重开后第 10 块那一下游戏没有判定，
        // 星球冲过去死掉；之后死后跳转到第 3 块（不重建）一直播到了后面
        // 整段观看进下一次时，停在死亡画面上就照游戏死后按键重来那样不重建（和当时一样，也不卡）；别的时候（中途切换、通关后）重建
        var rebuild = reason is RestartReason.Start or RestartReason.Realign || (reason == RestartReason.Next && _state is not ("Fail" or "Fail2"));
        var remake = ReplayApi.Restart(floor, Speed, rebuild);
        _editorRestart = ReplayApi.InLevelEditor();
        Main.Mod.Logger.Log($"回放：{(reason == RestartReason.Start ? "从头重演" : reason == RestartReason.Speed ? $"倍速改为 {Speed}×" : reason == RestartReason.Realign ? "对齐" : reason == RestartReason.Next ? "下一次尝试" : "跳转")}，从第 {floor} 块、{Speed}× 重开"
            + $"{(remake ? rebuild ? "（重建砖块）" : "（倍速变了，重建砖块）" : string.Empty)}，从第 {_firstKey} 个按键事件注入");
    }

    /// <summary>每帧由 ReplayController 调：等重开完成；播到录制结尾时停住。</summary>
    public static void Tick(string state)
    {
        _state = state;
        TickExit(state);
        if (!Active || Recording == null)
        {
            return;
        }

        if (TickQueue())
        {
            return;
        }

        if (_waitingForStart)
        {
            var started = ResetStarted;
            if (started && state != "PlayerControl")
            {
                _sawNewRun = true;
            }

            if (_exitQueued && started && _sawNewRun)
            {
                // 跳转的擦黑里点了退出（见 Exit）：这次已经重置好，现在退出
                Main.Mod.Logger.Log("回放：重置完成，执行之前点的退出");
                Exit();
                return;
            }

            if (_queued is { } waiting && started && _sawNewRun)
            {
                // 擦黑里又要去别处：这次已经重置好，马上再重开，不等倒计时走完（原来等到可以操作才去，
                // 整段观看连着点两下「下一次」时，标题已经是新的一次，画面却先把中间那一次的倒计时放完，2026-12-16 审查）
                _queued = null;
                RestartAt(waiting.Floor, waiting.Time, waiting.Reason);
                return;
            }

            if (started && state == "Checkpoint" && ReplayApi.FixStartVolume())
            {
                // 从检查点开局的淡入目标是 0（见 ReplayApi.FixStartVolume）：改成关卡音量，游戏自己的淡入就能淡上来
                Main.Mod.Logger.Warning($"回放：从检查点开局的目标音量是 0，改为关卡音量 {ReplayApi.LevelVolume():0.##}（载入关卡后第一次开局就从检查点开始时，游戏把清零后的音量记成了开局音量）");
            }

            if ((!started || state == "Start") && RestartWatch.Elapsed.TotalSeconds > RestartTimeout)
            {
                // 兜底：不让回放永远卡在「正在跳转」（2026-12-09 用户：经常性卡死）。退出后游戏停在开始前，玩家按任意键可以自己打
                Main.Mod.Logger.Warning($"回放：跳转 {RestartTimeout} 秒还没完成（游戏状态 {state}，重置{(started ? "已开始" : "未开始")}，"
                    + $"等待计数 {ReplayApi.WaitForStartCount()} / 跳转前 {_waitCount}），退出回放");
                var before = _waitCount;
                Stop();
                // 保护不能跟着 Stop 马上撤：重置还没开始时旧的一局还停在 PlayerControl，随后死掉，死亡画面会对自制关卡 SaveCustom、
                // 对官方关卡存「继续」进度，把回放这一局写进玩家的记录（2026-12-14 验收）。照原地退出那样护到新一局开局、离开关卡或 10 秒（排队的退出同样走这里）
                GuardUntilNewRun(before);
                ReplayHud.Notice(Lang.M("回放未能完成跳转，已退出回放。"));
                return;
            }

            if (state != "PlayerControl")
            {
                _resetSeen = true;
            }
            else if (started && _sawNewRun)
            {
                // 重开完成、开始可以操作。只看「计数涨了 + PlayerControl」不够：游戏重置关卡时计数当帧就涨，状态要到下一帧才换成 Start，
                // 那一帧读到的还是旧一局的 PlayerControl（2026-12-09 日志：暂停中跳到上一处失误，368 毫秒就「完成」，新一局停在开始前没人按）：清掉游戏记的「正按着的键」再开始注入（见 ReplayApi.ClearHeldKeys），收起开局提示
                _waitingForStart = false;
                ReplayApi.ClearHeldKeys();
                ReplayApi.HidePressToStart();
                var (pitch, drift) = ReplayApi.PitchDrift();
                Main.Mod.Logger.Log($"回放：重开到可以操作用了 {RestartWatch.ElapsedMilliseconds} 毫秒（含擦黑和预备拍）；{Speed}×，歌曲 pitch {pitch:0.###}，"
                    + $"砖块时间按 pitch 换算最大偏差 {drift:0.###} 毫秒（打击声按它排，应为 0）；音乐 {ReplayApi.Music().Detail}");
                CheckChart();
                if (_arrive is double arrive)
                {
                    _arrive = null;
                    _stepTarget = arrive;
                }
            }
        }

        if (_waitingForStart || Ended)
        {
            return;
        }

        CheckMusic(state);
        if (_stepTarget is double stop && state == "PlayerControl" && !ReplayApi.Paused() && ReplayApi.SongPosition() >= stop)
        {
            _stepTarget = null;
            ReplayApi.TogglePause();
            return;
        }

        if (state is "Fail" or "Fail2" && !ReplayPlan.Outlived(Recording, ReplayApi.SongPosition()) && Realign())
        {
            return;
        }

        if (state is "Fail" or "Fail2" or "Won")
        {
            Finish(state);
        }
        else if (state == "PlayerControl" && !ReplayApi.Paused() && Recording.EndT > 0 && ReplayApi.SongPosition() > ReplayPlan.StopTime(Recording))
        {
            // 录制在这里结束（中途退出；或倍速下没死在原处）：停住，显示本局总结
            ReplayApi.TogglePause();
            Finish("end");
        }
    }

    /// <summary>
    /// 音乐检查（2026-12-14 用户：看回放时有时没有音乐）：每次重开、暂停后继续，可以操作又没暂停满 0.8 秒时查一次歌曲音源
    /// （游戏的进度按音频时钟走，音乐没了回放照样播，所以要自己查）。听不见（没在放、全局声音还停着）时记下详情，
    /// 从按游戏进度该在的位置接着放；在放但位置错开只记日志（见 MusicCheck.NeedsResume）。
    /// </summary>
    private static void CheckMusic(string state)
    {
        if (state != "PlayerControl" || ReplayApi.Paused())
        {
            _musicSince = -1f;
            _musicChecked = false; // 暂停后继续时再查一次
            return;
        }

        if (_musicChecked)
        {
            return;
        }

        var now = UnityEngine.Time.unscaledTime;
        if (_musicSince < 0)
        {
            _musicSince = now;
            return;
        }

        if (now - _musicSince < 0.8f)
        {
            return;
        }

        _musicChecked = true;
        var music = ReplayApi.Music();
        var verdict = MusicCheck.Judge(music.HasClip, music.Playing, music.ListenerPaused, music.Time, music.Expected, music.Length, music.Volume, music.LevelVolume);
        if (verdict is MusicState.Fine or MusicState.NoSong or MusicState.OutOfRange)
        {
            return;
        }

        Main.Mod.Logger.Warning($"回放：音乐不对（{verdict}），歌曲进度 {ReplayApi.SongPosition():0.###} 秒：{music.Detail}");
        if (MusicCheck.NeedsResume(verdict))
        {
            var resumed = ReplayApi.ResumeMusic();
            Main.Mod.Logger.Log($"回放：{(resumed ? "已从该在的位置接着放音乐" : "没能接着放音乐")}：{ReplayApi.Music().Detail}");
        }
        else if (MusicCheck.NeedsVolume(verdict))
        {
            var restored = ReplayApi.RestoreSongVolume();
            Main.Mod.Logger.Log($"回放：{(restored ? "已把音乐音量恢复为关卡音量" : "没能恢复音乐音量")}：{ReplayApi.Music().Detail}");
        }
    }

    /// <summary>
    /// 重演在录制没有死的地方死了（游戏没有判定某一下、星球冲过去死掉，2026-12-09 Avantgarde 第 10 块）：
    /// 从第一处对不上的那一下之前的砖重开，接着播。同一处只试一次，再死就照常停下、本局总结写「重演中断」。
    /// </summary>
    private static bool Realign()
    {
        var recording = Recording!;
        var floor = ReplayApi.CurrentFloor();
        if (recording.Result.StartsWith("died", StringComparison.Ordinal) && Math.Abs(floor - recording.EndFloor) <= 1)
        {
            return false; // 录制也死在这里
        }

        var miss = ReplayPlan.FirstMismatch(recording.Hits, ReplayRecorder.Replayed, _fromFloor);
        if (miss == null || miss.Floor <= _realignFloor)
        {
            return false;
        }

        _realignFloor = miss.Floor;
        var target = Math.Max(0, miss.T - 0.05);
        var from = ReplayPlan.SeekFloor(recording, target, canStart: ReplayApi.CanRestartAt);
        Main.Mod.Logger.Warning($"回放：重演死在第 {floor} 块（{ReplayApi.SongPosition():0.###} 秒），录制没有死在这里；第一处对不上：{ReplayPlan.ExplainMismatch(miss, ReplayRecorder.Replayed)}。"
            + $"注入 {_cursor - _firstKey} 个按键事件、游戏收到 {ReplayRecorder.ReplayedKeyCount} 个，按录制结果判定 {_forcedCount} 下；从第 {from} 块重开对齐");
        RestartAt(from, target, RestartReason.Realign);
        ReplayHud.Notice(Lang.M("重演与录制不一致，已从第 {0} 块重新开始。", from));
        return true;
    }

    private static void Finish(string state)
    {
        Ended = true;
        EndState = state;
        _endedAt = UnityEngine.Time.unscaledTime;
        EndFloor = ReplayApi.CurrentFloor();
        EndTime = ReplayApi.SongPosition();
        var recording = Recording!;
        _outlived = ReplayPlan.Outlived(recording, EndTime);
        Queue?.End(Interrupted);
        var comparison = ReplayPlan.Compare(recording.Hits, ReplayRecorder.Replayed, _fromFloor);
        Main.Mod.Logger.Log($"回放：播到结尾（游戏 {state}；录制 {recording.Result}，第 {recording.EndFloor} 块；重演停在第 {ReplayApi.CurrentFloor()} 块），{Speed}×，"
            + $"注入 {_cursor - _firstKey} 个按键事件、游戏收到 {ReplayRecorder.ReplayedKeyCount} 个，按键时间最大差 {ReplayRecorder.MaxKeyTimeError(recording, _firstKey):0.####} 毫秒；"
            + $"按录制结果判定 {_forcedCount} 下，其中游戏自己会判得不同的 {_forcedChanged} 下；" + comparison.Describe());
    }

    /// <summary>补丁 UpdateInput 前置：回放中替换掉这一帧的按键。</summary>
    public static void Inject()
    {
        if (!Active || Recording == null)
        {
            if (ExitGuard)
            {
                ReplayApi.DrainKeyQueue(); // 退出回放的那一下不交给游戏（见 ExitGuard）
            }

            return;
        }

        ReplayApi.DrainKeyQueue();
        if (_waitingForStart || Ended || ReplayApi.Paused() || ReplayApi.State() != "PlayerControl" || !Focused)
        {
            _resync |= !_waitingForStart && !Ended; // 暂停、失焦：游戏可能清掉了已经注入、还没处理的按键
            return;
        }

        if (_resync)
        {
            _resync = false;
            Resync();
        }

        var keys = Recording.Keys;
        var (offset, zero, calibration, pitch) = ReplayApi.Clock();
        var origin = (offset / (double)ReplayTiming.TicksPerSecond) + zero + calibration;
        if (_clockOrigin is double before && Math.Abs(origin - before) > 0.002)
        {
            // 暂停再继续时游戏会挪歌曲零点；按键每帧按当时的起点换算，不受影响，这里只记下来（2026-12-09 排查重演中途死亡时要看）
            Main.Mod.Logger.Log($"回放：游戏的时间起点变了 {(origin - before) * 1000:0.#} 毫秒（歌曲时间 {ReplayApi.SongPosition():0.###} 秒，零点 {zero:0.####}），之后的按键按新起点换算");
        }

        _clockOrigin = origin;
        var frame = ReplayApi.FrameTick();
        while (_cursor < keys.Count)
        {
            var key = keys[_cursor];
            var tick = ReplayTiming.Tick(key.T, offset, zero, calibration, pitch);
            if (tick > frame)
            {
                break;
            }

            ReplayApi.EnqueueKey(tick, key.Down, key.Key, key.Label);
            _expectations?.Injected(tick, _cursor); // 松开也记：长按砖结尾判的是松开，倍速时也按录制的判定

            _cursor++;
        }
    }

    /// <summary>
    /// 暂停、失焦之后核对：游戏收到的按键事件比注入的少，就从第一个没收到的重新注入（按现在的时间起点换算）。
    /// 2026-12-09 日志：窗口失焦暂停又恢复的那一下（录制第 423 块）游戏没有判定，后面的按键被拿去判前一块砖，星球死掉，
    /// 靠重开对齐才救回来。只补最近 2 秒歌曲时间里的，免得别的原因少计的一下把很早的按键重放一遍。
    /// </summary>
    private static void Resync()
    {
        var received = _firstKey + ReplayRecorder.ReplayedKeyCount;
        var keys = Recording!.Keys;
        if (received >= _cursor || received >= keys.Count || keys[received].T < ReplayApi.SongPosition() - 2.0)
        {
            return;
        }

        Main.Mod.Logger.Log($"回放：暂停或失焦后游戏少收了 {_cursor - received} 个按键事件（第 {received} 个起，录制 {keys[received].T:0.###} 秒），重新注入");
        _cursor = received;
    }

    /// <summary>
    /// SwitchChosen 开始时（回放中）：找出录制里这一下的判定，接下来游戏算判定时换成它。ms 是游戏要判的这块砖算出的偏差（和录制同一单位）。
    /// 录制里这一下属于别的砖、偏差又差得远时不钉：重演已经错开（某一下游戏没有判定），钉成录制的判定会让星球跟着错一块，
    /// 2026-12-09 Avantgarde 第 11 块那一下被当成第 10 块的「完美」，晚了 1.2 秒。
    /// </summary>
    public static void BeginJudging(long? hitTick, int floor, double ms)
    {
        ForcedMargin = null;
        if (!Active || !SpeedAvailable || hitTick is not long tick || _expectations == null)
        {
            return;
        }

        var hit = _expectations.Take(tick, floor);
        if (hit != null && hit.Floor != floor && Math.Abs(hit.Ms - ms) > ForceToleranceMs)
        {
            Main.Mod.Logger.Warning($"回放：录制里第 {hit.Floor} 块的这一下（{hit.Ms:0.#} 毫秒）被游戏拿去判第 {floor} 块（{ms:0.#} 毫秒），重演已和录制错开，这一下照游戏自己的判定");
            return;
        }

        ForcedMargin = hit?.Margin;
    }

    public static void EndJudging() => ForcedMargin = null;

    public static void NoteForced(bool changed)
    {
        _forcedCount++;
        if (changed)
        {
            _forcedChanged++;
        }
    }

    /// <summary>离开关卡后 2.5 秒记一次游戏的输入状态（2026-12-09 用户：退出回放后选关界面按什么都没有反应；再出现时看是哪一项没还原）。</summary>
    public static void ReportAfterLeave()
    {
        if (!LeftWatch.IsRunning || LeftWatch.Elapsed.TotalSeconds < 2.5)
        {
            return;
        }

        LeftWatch.Reset();
        Main.Mod.Logger.Log($"回放：离开关卡后游戏的状态：{ReplayApi.InputState()}");
    }

    /// <summary>结束回放。unpause：确实解除暂停（离开关卡时为 false：照游戏暂停菜单的退出，停着离开）。</summary>
    public static void Stop(bool unpause = true)
    {
        // 离开关卡、关掉 Mod 时退出后的重开也不再等（不在回放中时也清，免得在别的关卡里继续挡住判死、成绩）
        _exitWait = null;
        _exitController = null;
        _exitQueued = false;
        ReplayRecorder.Watching = null;
        _backToWindow = false; // 正常退出在 Exit 里已经先取走；其余停下的路（超时、出错、离开关卡）都不回回放库
        if (!Active)
        {
            _practiceSpeedAfter = null; // 已经离开了那一关：不再把练习速度带到别的关卡
            return;
        }

        if (unpause)
        {
            ReplayApi.EnsureUnpaused();
        }

        Active = false;
        Ended = false;
        Queue = null;
        PanelOverride.Clear(); // 播放条上临时开关的太鼓条、下落面板回到设置里的样子
        _waitingForStart = false;
        _queued = null;
        ForcedMargin = null;
        _expectations = null;
        ReplayApi.RestoreSpeedState(_savedCheckpoint, _savedNextSpeed);
        _practiceSpeedAfter = ReplayApi.PracticeMode() ? (_savedSpeed, ReplayApi.SpeedState().CurrentSpeed) : null; // 练习速度等游戏下一次重开时换回
        if (_savedAutoPlay)
        {
            ReplayApi.SetAutoPlay(true);
            _savedAutoPlay = false;
        }

        if (_savedNoFail is bool noFail)
        {
            ReplayApi.SetNoFail(noFail); // 记下的是这个场景的控制器进场景时读的选项（或编辑器的不死按钮）；已经换了场景时新控制器读的也是同一个选项
            _savedNoFail = null;
        }

        _exitCounters = _savedCounters;
        ReplayCounters.Restore(_savedCounters); // 在重开之前还原：从检查点重开时游戏退回到上一个检查点的判定累计
        _savedCounters = null;
        if (_editorSelection is int selection)
        {
            // 编辑器里：试玩中（退出回放）改回到编辑时要选的砖；已经回到编辑（试玩中按了 Esc，游戏选中了回放的起点）时直接选回它
            ReplayApi.RestoreEditorSelection(selection);
            _editorSelection = null;
        }

        _editorRestart = false;
        ReplayApi.LockOtherInputs(false);
        ReplayApi.ClearHeldKeys(); // 回放停在某个键按着时，不清掉的话玩家接着打时这个键的第一下不算
        Main.Mod.Logger.Log("回放：结束，倍速和检查点已还原");
    }
}

/// <summary>回放为什么重开：开始播放、跳转（拖进度条、逐下后退、跳到失误）、换倍速、对齐、切到另一次尝试。</summary>
internal enum RestartReason
{
    Start,
    Seek,
    Speed,

    /// <summary>重演在录制没死的地方死了，从对不上的那一下之前重开（见 ReplayPlayer.Realign）。</summary>
    Realign,

    /// <summary>整段观看切到另一次尝试（见 ReplayPlayer.TickQueue）。</summary>
    Next,
}
