using System;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 回放控制：每帧看游戏状态，开始、结束录制，处理回放的快捷键。
/// 游戏不把 F1–F12 当作游戏按键（RDInputType_Keyboard 的忽略列表），死亡画面按 F7 不会触发重开。
/// </summary>
internal sealed class ReplayController : MonoBehaviour
{
    private static string _hotkeyText = string.Empty;

    private static KeyCode _hotkey = KeyCode.None;

    /// <summary>载入别的关卡时最多等多久（秒）；超时放弃这次回放。</summary>
    private const float PendingTimeout = 30f;

    private static Core.ReplayRecording? _pending;

    private static float _pendingSince;

    /// <summary>为播 <see cref="_pending"/> 载入关卡之前玩家所在的地方（退出回放时回到这里）。</summary>
    private static ReplayOrigin? _pendingOrigin;

    private bool _disabled;

    /// <summary>游戏现在的状态（scrController 状态机的名字）；不在自制关卡里时空字符串。</summary>
    internal static string State { get; private set; } = string.Empty;

    /// <summary>现在这一关的关卡文件（进关卡时读一次）。</summary>
    internal static string LevelPath { get; private set; } = string.Empty;

    /// <summary>观看刚才这一局的按键（设置里的 ReplayHotkey，写错了就当没有）。</summary>
    internal static KeyCode Hotkey
    {
        get
        {
            if (Main.Settings.ActiveReplayHotkey != _hotkeyText)
            {
                _hotkeyText = Main.Settings.ActiveReplayHotkey;
                _hotkey = KeyCodes.Parse(_hotkeyText);
            }

            return _hotkey;
        }
    }

    /// <summary>启动时在后台预热回放库和读回放用的 JSON（见 ReplayLibrary.Warm），第一次打开 F8 回放页、点观看时不卡。</summary>
    private void Start()
    {
        var folder = ReplayRecorder.ReplayFolder;
        System.Threading.Tasks.Task.Run(() => Warm(folder));
    }

    private static void Warm(string folder)
    {
        try
        {
            Core.ReplayLibrary.Warm(folder);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // 只是预热：读不了就算了，第一次真正用到时会再读一遍（那时读不了会提示），只是慢一点
        }
    }

    // 临时：测试版里超过 50 毫秒记日志（FrameLog.Slow）
    private void Update()
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Replay);
#endif
        var slow = FrameLog.Start();
        try
        {
            UpdateBody();
        }
        finally
        {
            FrameLog.Slow("ReplayController.Update", slow);
        }
    }

    private void UpdateBody()
    {
        // 回放库读不了、跳过的文件（Core 不引用日志库，攒着由这里在主线程写出；每个文件只记一次，没有时不分配）
        var problems = Core.ReplayLibrary.TakeProblems();
        for (var i = 0; i < problems.Count; i++) // 按下标取：每帧都走这里，不经接口枚举器
        {
            Main.Mod.Logger.Warning(problems[i]);
        }

        if (_disabled || !ReplayPatches.RecordReady)
        {
            return;
        }

        try
        {
            ReplayPlayer.ReportAfterLeave();
            Step();
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            _disabled = true;
            ReplayPlayer.Stop();
            Main.Mod.Logger.Warning($"回放：读游戏的接口缺失（{ex.Message}），这次运行关闭回放");
        }
    }

    private void Step()
    {
        // 幕布盖满再动手；万一过渡没在画（出错），最多等 1.5 秒。刚原地退出回放、游戏还在重开这一关时等它完成
        // （两次重开叠在一起，擦黑途中再擦黑游戏不回调；ExitRestarting 自己最多等 10 秒）
        if (_launch != null && (ReplayHud.CoverReady || Time.unscaledTime - _launchAt > 1.5f) && !ReplayPlayer.ExitRestarting)
        {
            var launch = _launch;
            _launch = null;
            launch();
        }

        if (_pending != null)
        {
            TryStartPending();
        }

        // 关卡里：正式游玩，或关卡编辑器里在试玩（2026-12-14 用户：回放要支持关卡编辑器里的关卡）。编辑器里回放刚重开的那几帧也算，
        // 免得重开途中游戏短暂停着时被当成回到了编辑
        var inLevel = ReplayApi.InCustomGame() || ReplayApi.InEditorPlaytest() || (ReplayPlayer.Active && ReplayPlayer.Busy && ReplayApi.InLevelEditor());
        if (!inLevel)
        {
            if (State.Length > 0)
            {
                ReplayRecorder.Finish("quit", -1);
                ReplayPlayer.Stop();
                State = string.Empty;
            }

            if (!ReplayRecorder.Sessions.Ended && ReplayApi.LeftLevel())
            {
                ReplayRecorder.Sessions.Leave(); // 再打就是新的一次游玩（先存完上面这一局再断开）
            }

            // 菜单、选关界面里也能按快捷键看最近一局（会先载入那一关）；关卡编辑器里看这一关的最近一局，在编辑器里当场重演、不换场景
            if (HotkeyDown())
            {
                StartLast();
            }

            return;
        }

        var state = ReplayApi.State();
        if (state != State)
        {
            var before = State;
            State = state;
            if (before.Length == 0)
            {
                LevelPath = ReplayApi.Level().Path;
            }

            OnStateChanged(before, state);
        }

        ReplayRecorder.Track(state);
        ReplayPlayer.Tick(state);
        if (!ReplayPlayer.Focused)
        {
            ReplayPlayer.PauseForFocusLoss(); // 重开期间失焦的：重开完成后的第一帧暂停
        }

        HandleKeys();
    }

    /// <summary>窗口失去焦点时暂停回放（见 ReplayPlayer.PauseForFocusLoss）。失焦的那一帧先到这里，赶在游戏清空按键队列之前。</summary>
    private void OnApplicationFocus(bool focused)
    {
        if (!focused && !_disabled && !ReplayPlayer.Focused)
        {
            try
            {
                ReplayPlayer.PauseForFocusLoss();
            }
            catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
            {
                _disabled = true;
                Main.Mod.Logger.Warning($"回放：读游戏的接口缺失（{ex.Message}），这次运行关闭回放");
            }
        }
    }

    private static void OnStateChanged(string before, string state)
    {
        if (state == "PlayerControl" && before != "PlayerControl")
        {
            if (ReplayPlayer.Active)
            {
                return;
            }

            ReplayRecorder.Finish("quit", -1);
            var (path, hash, title) = ReplayApi.Level();
            LevelPath = path;
            if (ReplayApi.AutoPlay())
            {
                // 自动播放（编辑器里按 A）：星球自己走、没有按键，录下来也回放不了
                Main.Mod.Logger.Log("回放：自动播放开着，这一局不录制");
                return;
            }

            var (checkpoint, _, _) = ReplayApi.SpeedState();
            var speed = ReplayApi.PlaySpeed(); // 编辑器里是试玩速度（按住 Ctrl 试玩时不是 1）
            var pitch = ReplayApi.Clock().Pitch;
            var (_, floorCount, _, songLength) = ReplayApi.EndInfo(); // 中途退出时已经读不到这一关了，开始时先记下
            ReplayRecorder.Begin(new Core.ReplayRecording
            {
                ModVersion = Main.Mod.Info.Version,
                LevelPath = path,
                LevelHash = hash,
                Title = title,
                RecordedAt = DateTime.Now,
                StartFloor = checkpoint,
                Speed = speed,
                Pitch = pitch,
                AsyncInput = ReplayApi.AsyncInputActive(),
                NoFail = ReplayApi.NoFail(),
                FloorCount = floorCount,
                SongLength = songLength,
            });
            Main.Mod.Logger.Log($"回放：开始录制（第 {checkpoint} 块起，{speed}×，pitch {pitch}，异步输入{(ReplayApi.AsyncInputActive() ? "开" : "关")}"
                + $"{(ReplayApi.NoFail() ? "，不死模式" : string.Empty)}）");
        }
        else if (state is "Fail" or "Fail2" && before is not ("Fail" or "Fail2"))
        {
            ReplayRecorder.Finish("died", ReplayApi.CurrentFloor());
        }
        else if (state == "Won")
        {
            ReplayRecorder.Finish("won", ReplayApi.CurrentFloor());
        }
        else if (state is "Countdown" or "Checkpoint" or "Start" && before == "PlayerControl")
        {
            ReplayRecorder.Finish("quit", -1); // 新的一局已经在开局，现在读到的是它的
        }
    }

    /// <summary>
    /// 回放的快捷键（第四版原型）：空格播放或暂停；播放时 ← → 前后 5 秒，暂停时逐下；[ ] 上一处或下一处失误；Tab 收起或展开右侧卡片；
    /// 整段观看时 PageUp、PageDown 上一次、下一次尝试。
    /// F7 在死亡或通关画面看刚才这一局。回放中游戏的按键已被扔掉，这些键不会打到砖上；死亡、通关画面的「按任意键」也已屏蔽。
    /// 设置窗口、手序编辑器开着时都不响应（见 <see cref="KeysTaken"/>）。
    /// </summary>
    private static void HandleKeys()
    {
        if (KeysTaken)
        {
            return;
        }

        if (!ReplayPlayer.Active)
        {
            // 正在打（含打到一半按 Esc 暂停）时不响应：免得误触打断这一局；死亡、通关画面和开始前可以（F8 回放页、死亡画面的按钮随时能点）
            if (HotkeyDown() && State != "PlayerControl")
            {
                StartLast();
            }

            return;
        }

        var analysis = ReplayPlayer.Analysis;
        if (Input.GetKeyDown(KeyCode.Space))
        {
            ReplayPlayer.PlayOrPause();
        }
        else if (Input.GetKeyDown(KeyCode.PageUp) || Input.GetKeyDown(KeyCode.PageDown))
        {
            ReplayPlayer.GoAttempt(Input.GetKeyDown(KeyCode.PageDown) ? 1 : -1);
        }
        else if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.LeftArrow))
        {
            var direction = Input.GetKeyDown(KeyCode.RightArrow) ? 1 : -1;
            if (ReplayPlayer.Paused)
            {
                ReplayPlayer.Step(direction);
            }
            else
            {
                ReplayPlayer.SeekTo(ReplayPlayer.Now + (5 * direction));
            }
        }
        else if ((Input.GetKeyDown(KeyCode.RightBracket) || Input.GetKeyDown(KeyCode.LeftBracket)) && analysis != null)
        {
            var target = analysis.NextMistake(ReplayPlayer.Now + (Input.GetKeyDown(KeyCode.LeftBracket) ? -1.2 : 1.2), Input.GetKeyDown(KeyCode.RightBracket) ? 1 : -1);
            if (target is double t)
            {
                ReplayPlayer.SeekTo(t - 1.2);
            }
        }
        else if (Input.GetKeyDown(KeyCode.Tab))
        {
            ReplayHud.ToggleCard();
        }
    }

    /// <summary>
    /// 键盘这时归设置窗口（开着，或引导动画挡着）或手序编辑器：回放的快捷键、观看回放的快捷键都不处理。
    /// 回放中按 F8 打开设置窗口后，在搜索框里打空格、[ ]，按方向键、Tab，或者录键位时原来都会操作回放（2026-12-14 验收）。
    /// 两个标记由设置窗口、编辑器每帧写（GameInputBlock 只在不在回放时据此挡游戏的输入，这里只读）。
    /// </summary>
    internal static bool KeysTaken => GameInputBlock.Capturing || GameInputBlock.EditorOpen;

    private static bool HotkeyDown() => Hotkey != KeyCode.None && !KeysTaken && Input.GetKeyDown(Hotkey);

    /// <summary>
    /// 刚死在这一关、在死亡画面看这一局时从死亡前几秒开始，直接播放（2026-12-14 用户：打开回放一律从头，只有游戏里死亡后看的那一局从死亡前 10 秒开始；
    /// 原来是设置 ReplayStartSeconds，快捷键、结算按钮、回放库都按它，并且到起点暂停，用户嫌一进去就暂停、不是从头）。
    /// </summary>
    private const int NearDeathSeconds = 10;

    /// <summary>载入关卡后要从哪个歌曲时间开始，null 从头。</summary>
    private static double? _pendingStart;

    /// <summary>正在为播一局等过渡盖满或载入关卡（加载过渡盖着画面，见 ReplayHud.Opening）。</summary>
    internal static bool Loading => _pending != null || _launch != null;

    /// <summary>等加载过渡盖满再开始的那一步（载入关卡或重开）；null 没有在等。</summary>
    private static Action? _launch;

    private static float _launchAt;

    /// <summary>
    /// 正在等过渡盖满：这时死亡、通关画面的「按任意键重来」不算（按快捷键、点按钮的这一下不能让游戏自己重开这一关）。
    /// </summary>
    internal static bool Launching => _launch != null;

    /// <summary>为播 <see cref="_pending"/> 载入关卡的这一局是从设置窗口的回放库打开的（开始播时交给 ReplayPlayer.Start，见 ReplayPlayer 的 _backToWindow）。</summary>
    private static bool _pendingFromWindow;

    /// <summary>为整段观看载入关卡：载入好后交给 ReplayPlayer.Start；看单独一局时为 null。</summary>
    private static ReplayQueue? _pendingQueue;

    /// <summary>
    /// 等加载过渡盖满（<see cref="ReplayHud.CoverReady"/>）再做 launch；已经盖满时马上做。刚原地退出回放、游戏还在重开这一关时
    /// （<see cref="ReplayPlayer.ExitRestarting"/>）一律排队，由 Step 等它完成：原来已经盖满（上一次过渡还没揭开就又开始一局）时当场执行，
    /// 绕过了这个等待，两次重开叠在一起。
    /// </summary>
    private static void Launch(bool covered, Action launch)
    {
        if (covered && !ReplayPlayer.ExitRestarting)
        {
            _launch = null;
            launch();
            return;
        }

        _launch = launch;
        _launchAt = Time.unscaledTime;
    }

    /// <summary>从回放库打开的这一局正常退出后（<see cref="ReplayPlayer.Exit"/>）：重新打开设置窗口的回放页，选中的还是这一局。</summary>
    internal static void AfterExit() => Main.Overlay?.OpenReplayPage();

    /// <summary>加载过渡上写的从哪里开始：从死亡前几秒开始、整段观看时写明，从头时为 null（过渡按这一局写从头或从第几块开始）。</summary>
    private static string? StartNote(double? startAt, ReplayQueue? queue) => queue is { Index: >= 0 }
        ? Lang.T("第 {0} 次尝试，共 {1} 次", queue.Session.NumberOf(queue.Index), queue.Session.Total)
        : startAt != null ? Lang.T("从死亡前 {0} 秒开始", NearDeathSeconds) : null;

    /// <summary>
    /// 看刚才这一局（快捷键、死亡和通关画面的按钮、设置窗口）：在关卡里时先找这次运行里这一关录的，没有时从回放库找这一关最近一局；
    /// 不在关卡里时是最近录的那一局（任何关卡），先载入那一关再播。停在死亡画面时从死亡前 <see cref="NearDeathSeconds"/> 秒开始，其余从头。
    /// </summary>
    internal static void StartLast()
    {
        // 在关卡里或关卡编辑器里（编辑中也算）：只找这一关的
        if (State.Length > 0 || ReplayApi.InLevelEditor())
        {
            var (path, hash, _) = ReplayApi.Level();
            var died = State is "Fail" or "Fail2"; // 死亡画面（编辑器里试玩死后也停在 Fail2）
            // 还没保存过的新关卡（路径为空）回放库里没有它的，Saved 返回 null
            Begin(ReplayRecorder.Last is { } last && SameLevel(last, path, hash) ? last : Saved(path), Lang.M("这一关尚无可回放的记录。"), died, fromWindow: false);
        }
        else
        {
            Begin(ReplayRecorder.Last ?? Saved(null), Lang.M("尚无回放。"), nearDeath: false, fromWindow: false);
        }
    }

    /// <summary>从选中的尝试起播。保留同一次游玩的上下文，控制栏随时可以切换连播。</summary>
    internal static void StartAttempt(ReplaySummary run, ReplaySession? session)
    {
        ReplayQueue? queue = null;
        var index = session is { Watchable: true } ? session.IndexOf(run) : -1;
        if (index >= 0)
        {
            queue = CreateQueue(session!);
            queue.Enter(index);
        }
        if (run.Path.Length > 0) StartFile(run.Path, queue);
        else Begin(ReplayRecorder.Last, Lang.M("尚无回放。"), nearDeath: false, fromWindow: true, queue);
    }

    /// <summary>设置窗口回放库里点「观看」：播回放库里的某一局，随时都能点，从头开始；不在那一关时先载入那一关。退出后回到回放库。</summary>
    internal static void StartFile(string path, ReplayQueue? queue = null)
    {
        Core.ReplayRecording recording;
        try
        {
            recording = Core.ReplayLibrary.Load(path);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or Newtonsoft.Json.JsonException)
        {
            Main.Mod.Logger.Warning($"回放：读不了 {path}（{ex.Message}）");
            ReplayHud.Notice(Lang.M("这一局的回放文件无法读取。"));
            return;
        }

        Begin(recording, Lang.M("这一局的回放文件无法读取。"), nearDeath: false, fromWindow: true, queue);
    }

    private static ReplayQueue CreateQueue(ReplaySession session)
    {
        var last = ReplayRecorder.Last;
        var queue = new ReplayQueue(session, BackgroundWork.Run, run => run.Path.Length > 0 || last == null ? Core.ReplayLibrary.Load(run.Path) : last);
        queue.SetAutoAdvance(Main.Settings.ReplayAutoNext);
        return queue;
    }

    // 当前一局写完会触发自动清理，在 Finish 之前保护将播放的整组文件。
    private static void ProtectQueue(ReplayQueue? queue) =>
        ReplayRecorder.Watching = queue == null ? null :
            new System.Collections.Generic.HashSet<string>(queue.Session.Attempts.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 整段观看（2026-12-16）：从第一次尝试开始，把这一次游玩的每一次尝试按先后连着播，退出后回到打开它的地方（同单局回放）。
    /// 只当场读第一次的文件，后面的在播放中由后台预读（<see cref="ReplayQueue"/>）。
    /// </summary>
    /// <param name="fromWindow">从设置窗口的回放库打开：退出后回到回放库。</param>
    internal static void StartSession(ReplaySession session, bool fromWindow)
    {
        var queue = CreateQueue(session);
        var first = queue.First();
        while (queue.TakeProblem() is { } problem)
        {
            Main.Mod.Logger.Warning($"回放：整段观看跳过第 {session.NumberOf(problem.Index)} 次尝试（{problem.Reason}）：{session.Attempts[problem.Index].Path}");
        }

        Main.Mod.Logger.Log($"回放：整段观看，{session.Attempts.Count} 次尝试{(session.Missing > 0 ? $"（缺 {session.Missing} 次）" : string.Empty)}"
            + $"{(session.Recorded ? string.Empty : "，旧回放，按录制时间归组")}");
        Begin(first?.Recording, Lang.M("这一次游玩的回放文件无法读取。"), nearDeath: false, fromWindow, queue);
    }

    /// <summary>通关画面上的「整段观看」：刚打完的这一次游玩（刚才这一局可能还在后台写文件，先用内存里的）。</summary>
    internal static void StartLastSession()
    {
        if (ReplayRecorder.Last is not { } last)
        {
            return;
        }

        var runs = Core.ReplayLibrary.List(ReplayRecorder.ReplayFolder, int.MaxValue).ToList();
        var current = ReplaySummary.Of(last);
        if (!runs.Exists(r => r.Session == last.Session && r.Attempt == last.Attempt))
        {
            runs.Add(current);
        }

        if (ReplaySessions.Find(ReplaySessions.Group(runs), current) is { } session)
        {
            StartSession(session, fromWindow: false);
        }
    }

    /// <summary>
    /// 开始播一局。就在这一关里时直接重开重演；否则先载入那一关（同自制关卡选关界面开始一关），载入好了在 <see cref="TryStartPending"/> 里开始。
    /// 先把条件都核对完，再结束正在录的这一局（点错、读失败时不会把正在录的截断）。
    /// </summary>
    /// <param name="nearDeath">从死亡前 <see cref="NearDeathSeconds"/> 秒开始（<see cref="Core.ReplayPlan.StartNearEnd"/>：通关、中途退出的局仍从头）；否则从头。</param>
    /// <param name="fromWindow">从设置窗口的回放库打开：退出回放后回到回放库。</param>
    /// <param name="queue">整段观看的播放队列，recording 是它的第一次尝试；看单独一局时为 null。</param>
    private static void Begin(Core.ReplayRecording? recording, Message missing, bool nearDeath, bool fromWindow, ReplayQueue? queue = null)
    {
        if (!ReplayPatches.PlayReady)
        {
            ReplayHud.Notice(Lang.M("回放所需的游戏接口缺失，无法播放。"));
            return;
        }

        if (recording == null)
        {
            ReplayHud.Notice(missing);
            return;
        }

        if (!recording.AsyncInput)
        {
            ReplayHud.Notice(Lang.M("这一局录制时未开启异步输入，无法回放。"));
            return;
        }

        if (!ReplayApi.AsyncInputChosen())
        {
            ReplayHud.Notice(Lang.M("回放须开启游戏的异步输入。"));
            return;
        }

        // 游戏自带、DLC 的关卡：存的是关卡编号，不是文件；回放它要多几个补丁（官方关卡另写成绩、进度、尝试次数）
        var official = IsInternalLevel(recording.LevelPath);
        if (official && !ReplayPatches.OfficialReady)
        {
            ReplayHud.Notice(Lang.M("回放所需的游戏接口缺失，无法播放。"));
            return;
        }

        // 就在这一关里（关卡编辑器里编辑中也算：在编辑器里选中起点的砖开始试玩，不换场景）
        if ((State.Length > 0 || ReplayApi.InLevelEditor()) && IsHere(recording))
        {
            if (!ReplayApi.AsyncInputActive())
            {
                ReplayHud.Notice(Lang.M("回放须开启游戏的异步输入。"));
                return;
            }

            if (ReplayApi.InLevelEditor() && !ReplayApi.InEditorPlaytest() && !ReplayApi.EditorReady())
            {
                ReplayHud.Notice(Lang.M("关卡编辑器中的关卡尚未就绪，暂时无法回放。"));
                return;
            }

            _pending = null;
            var startAt = nearDeath ? Core.ReplayPlan.StartNearEnd(recording, NearDeathSeconds) : null;
            // 先让加载过渡盖满再重开：游戏自己的擦黑、星球跳回起点都在幕布后面
            Launch(ReplayHud.Opening(recording, StartNote(startAt, queue)), () =>
            {
                ProtectQueue(queue);
                ReplayRecorder.Finish("quit", ReplayApi.CurrentFloor());
                ReplayPlayer.Start(recording, null, startAt, fromWindow, queue);
            });
            return;
        }

        if (ReplayApi.InLevelEditor())
        {
            ReplayHud.Notice(Lang.M("须先退出关卡编辑器，才能观看其他关卡的回放。"));
            return;
        }

        if (!official && !System.IO.File.Exists(recording.LevelPath))
        {
            ReplayHud.Notice(Lang.M("找不到这一局的关卡文件，可能已被移动或删除。"));
            return;
        }

        var pendingStart = nearDeath ? Core.ReplayPlan.StartNearEnd(recording, NearDeathSeconds) : null;
        // 先让加载过渡盖满再载入：换场景的擦黑、面板滑进来都在幕布后面（幕布上写着在载入哪一关，不再另弹「正在载入关卡」的提示：
        // 那行提示淡出时幕布跟着一闪一闪，2026-12-14 用户录屏）
        Launch(ReplayHud.Opening(recording, StartNote(pendingStart, queue)), () =>
        {
            ProtectQueue(queue);
            if (State.Length > 0)
            {
                ReplayRecorder.Finish("quit", ReplayApi.CurrentFloor());
            }

            // 回放里再从回放库换看别的关卡：仍回到最初进回放之前的地方
            _pendingOrigin = ReplayPlayer.Active && ReplayPlayer.Origin is { } before ? before : ReplayApi.CurrentPlace();
            ReplayPlayer.Stop();
            ProtectQueue(queue); // Stop 释放了上一组的保护，等待关卡载入时继续保护新队列。
            _pending = recording;
            _pendingStart = pendingStart;
            _pendingFromWindow = fromWindow;
            _pendingQueue = queue;
            _pendingSince = Time.unscaledTime;
            Main.Mod.Logger.Log($"回放：正在载入关卡：{ReplayShelf.TitleOf(recording.DisplayTitle, recording.LevelPath)}");
            Main.Mod.Logger.Log($"回放：载入{(official ? "游戏自带关卡" : string.Empty)} {recording.LevelPath} 后播放 {recording.RecordedAt:yyyy-MM-dd HH:mm:ss} 那一局");
            if (official)
            {
                ReplayApi.LoadInternalLevel(recording.LevelPath);
            }
            else
            {
                ReplayApi.LoadCustomLevel(recording.LevelPath);
            }
        });
    }

    /// <summary>
    /// 载入别的关卡后开始播：等到进了那一关、砖块都生成、游戏停在开始前（或已经开始）时再重开重演。超时（载入失败、玩家中途离开）放弃。
    /// </summary>
    private static void TryStartPending()
    {
        var recording = _pending!;
        if (Time.unscaledTime - _pendingSince > PendingTimeout)
        {
            _pending = null;
            ReplayHud.Notice(Lang.M("关卡未能载入，已取消回放。"));
            return;
        }

        if (ReplayPlayer.Active || !ReplayApi.InCustomGame() || !IsHere(recording) || !ReplayApi.LevelReady()
            || ReplayApi.State() is not ("Start" or "Countdown" or "Checkpoint" or "PlayerControl"))
        {
            return; // 还在擦黑、换场景，或还停在原来那一关
        }

        _pending = null;
        if (!ReplayApi.AsyncInputActive())
        {
            ReplayHud.Notice(Lang.M("回放须开启游戏的异步输入。"));
            return;
        }

        ReplayRecorder.Finish("quit", ReplayApi.CurrentFloor());
        ReplayPlayer.Start(recording, _pendingOrigin ?? ReplayApi.CurrentPlace(), _pendingStart, _pendingFromWindow, _pendingQueue);
        _pendingQueue = null;
    }

    /// <summary>
    /// 关卡编号还是文件（见 <see cref="ReplayApi.IsInternalLevel"/>）。设置窗口的回放库在它自己的 OnGUI 里调到这里，
    /// 读游戏关卡表的接口缺了也只当作自制关卡，不让异常落到设置窗口里。
    /// </summary>
    private static bool IsInternalLevel(string levelPath)
    {
        try
        {
            return ReplayApi.IsInternalLevel(levelPath);
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            Main.Mod.Logger.Warning($"回放：读不了游戏的关卡表（{ex.Message}），{levelPath} 按自制关卡处理");
            return false;
        }
    }

    /// <summary>
    /// 这一局录的是不是 path、hash 这一关。都有关卡文件时比路径（不分大小写）。关卡编辑器里还没保存过的新关卡路径是空串，
    /// 两边都没有路径时比游戏的关卡标识（LevelData.Hash，由作者、曲师、曲名算出），标识也是空的就不算同一关：
    /// 原来只比路径，SameLevel("", "") 为真，未保存的新关卡互相串回放（2026-12-14 验收）。作者、曲师、曲名都一样的两个未保存关卡仍认作同一关。
    /// </summary>
    private static bool SameLevel(Core.ReplayRecording recording, string path, string hash) =>
        recording.LevelPath.Length > 0 || path.Length > 0
            ? string.Equals(recording.LevelPath, path, StringComparison.OrdinalIgnoreCase)
            : hash.Length > 0 && string.Equals(recording.LevelHash, hash, StringComparison.Ordinal);

    /// <summary>这一局录的就是现在所在的这一关（调用前确认在关卡里或关卡编辑器里，见 <see cref="SameLevel"/>）。</summary>
    private static bool IsHere(Core.ReplayRecording recording)
    {
        var (path, hash, _) = ReplayApi.Level();
        return SameLevel(recording, path, hash);
    }

    /// <summary>回放库里这一关最近一局（level 为 null 时是所有关卡里最近一局）；读不了时记日志、当作没有。</summary>
    private static Core.ReplayRecording? Saved(string? level)
    {
        var summary = level != null
            ? Core.ReplayLibrary.Latest(ReplayRecorder.ReplayFolder, level)
            : Core.ReplayLibrary.List(ReplayRecorder.ReplayFolder, 1).FirstOrDefault();
        if (summary == null)
        {
            return null;
        }

        try
        {
            return Core.ReplayLibrary.Load(summary.Path);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or Newtonsoft.Json.JsonException)
        {
            Main.Mod.Logger.Warning($"回放：读不了 {summary.Path}（{ex.Message}）");
            return null;
        }
    }
}
