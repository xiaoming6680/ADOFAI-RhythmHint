using System;
using System.Collections.Generic;
using System.IO;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 每帧决定画什么：在关卡里画关卡（换关时重新排键），在设置页里画演示，
/// 并处理入场 / 出场动画。绘制交给 TopBarView 和 LaneView。
/// </summary>
internal sealed class Overlay : MonoBehaviour
{
    /// <summary>最后一个音符过去多久后出场。</summary>
    private const double ExitAfterLastNote = 0.8;

    private readonly DisplayClock _clock = new();
    private readonly KeyPlanCache _keyPlans = new();
    internal TufRatings Ratings { get; } = new();
    private readonly SmoothSongClock _smooth = new();
    private readonly PresenceAnimator _presence = new();
    private readonly KeyInput _keys = new();
    private GameViewport _viewport = null!;

    /// <summary>提示面板从游戏画面四边让出去的宽度（像素）；回放的控制栏和卡片画在剩下的游戏画面里。</summary>
    internal ScreenMargins GameMargins => _viewport?.Freed ?? default;
    private readonly SettingsWindow _window = new();
    private readonly LaneScene _laneScene = new();
    private string _hotkeyText = string.Empty;
    private KeyCode _hotkey = KeyCode.None;
    private bool _hotkeyBroken;
    private DemoPlayer _demo = null!;
    private InputShield _shield = null!;
    private (int, int, int, double, bool)? _fingerprint;
    private int _hitCount;
    private bool _rebuildRequested;
    private bool _demoShowing;
    private float _previewPosition;
    private float _previewVelocity;
    private readonly PlayStateTracker<States> _editorPlay = new();
    private string _builtFingering = string.Empty;
    private bool _failed;
    private bool _preloaded;
    private StartupMotion? _startupMotion;
#if RHYTHMHINT_DEV
    private float _previewUntil;
#endif
    private Message _screenState = Message.Empty;
    private (States State, bool Editor, bool Playing)? _idleState;
    private Message _idleReason = Message.Empty;
    private string _screenStateText = string.Empty; // 原文，用来判断画面状态变没变
    private Message _levelStatus = Lang.M("尚未进入关卡");
    private readonly FingeringSource _fingerings = new();
    private readonly JudgmentReader _judgments = new();
    private bool _playing; // 上一帧在打歌（关卡显示中、没暂停、没开设置窗口）：手序文件夹少看几次
    private bool _pacing; // 这一帧对齐屏幕刷新（音符在动就对齐，设置窗口开着也一样，见 FrameCadence.Wanted）
    private LevelSnapshot? _snapshot;
    private bool _levelActive;
    private bool _panelWarmed; // 面板已经画过一次（预加载或真进了关卡），见 WarmPanel
    private bool _prepareMenu;

    // 帧记录（临时）用：这一帧关卡的控制器、游戏的歌曲进度、摊平后的进度
    private scrController? _logController;
    private double _logSong, _logSmooth;
    private (int, int, int, double, bool)? _waitingPrint; // 还没开始的那一关：读过的指纹、排键设置和快照
    private string _waitingKey = string.Empty;
    private LevelSnapshot? _waitingSnapshot;
    private Message _caption = Message.Empty;
    private float _captionUntil;
    private string _captionShownFor = string.Empty;
    private bool _beatsFailed;      // 节拍线推算出过错（只记一次日志）
    private bool _difficultyFailed; // 难度估算出过错（同上）
    private bool _drawFailed;       // 画面板出过错（同上）
    private ScreenKey _screenKey;   // 画面状态的原因（见 ReportScreen），变了才拼成文字

    internal OverlayFrame Frame { get; } = new();

    /// <summary>给设置页显示的当前状态（按当前界面语言）。</summary>
    internal string Status => _failed ? Lang.T(_levelStatus) : Lang.T("{0}\n画面：{1}", _levelStatus, _screenState);

    /// <summary>「重新排键」：下一帧按现在的设置重排，并在按钮下面说一声。</summary>
    internal void RequestRebuild()
    {
        _rebuildRequested = true;
        _waitingPrint = null;
        Report(RulesArea, (Lang.M("已按当前设置重新排键。"), true));
    }

    /// <summary>设置窗口按钮的结果（2026-11-18 用户：设置页面缺少反馈），在按下的那排按钮下面显示几秒。</summary>
    internal ActionFeedback Feedback { get; } = new();

    /// <summary>排键页「专属手序」那排按钮。</summary>
    internal const string EditorArea = "editor";

    /// <summary>排键页底部的「重新排键」。</summary>
    internal const string RulesArea = "rules";

    private void Report(string area, (Message Text, bool Ok) result) => Feedback.Show(area, result.Text, !result.Ok, Time.unscaledTime);

    /// <summary>正在游玩或在原生编辑器中打开的谱面（编辑本关手序用）。</summary>
    internal CurrentLevel<LevelSnapshot> Current { get; } = new();

    /// <summary>这一关实际用几键（不在关卡里时 0）：设置窗口开着时后方放的是演示，手区、键位要按这个选（见 KeyLayout.EditingKeys）。</summary>
    internal int LevelKeys => Current.Snapshot?.Fingering.Keys ?? 0;

    /// <summary>这一关用的是哪份手序（设置窗口显示）。</summary>
    internal string FingeringStatus => Current.Snapshot != null
        ? Lang.T(Current.Snapshot.Fingering.Status)
        : Lang.T("尚未载入谱面。进入关卡或在关卡编辑器中打开谱面后，会自动匹配专属手序。");

    /// <summary>
    /// 打开手序编辑器的按钮文字：关卡里打开的是这一关（「编辑本关手序」），关卡外打开的是曲库（「打开手序编辑器」）。
    /// 2026-12-14 用户看录屏：关卡外也写「编辑本关手序」，与点了之后的结果不符。
    /// </summary>
    internal string EditorLabel => Current.Snapshot == null ? Lang.T("打开手序编辑器") : Lang.T("编辑本关手序");

    /// <summary>
    /// 打开手序编辑器按钮下面的说明（按下后的结果见 <see cref="Feedback"/>）：关卡外说明曲库，关卡里说明能做什么。
    /// 原来都带上快捷键，2026-12-14 用户：界面上尽量不要显示快捷键（按钮上悬停半秒后提示，完整列表在通用 → 帮助）。
    /// </summary>
    internal string EditorMessage => Current.Snapshot == null
        ? Lang.T("从曲库选歌，或在关卡编辑器中打开谱面后直接编辑手序，无需试玩。")
        : Main.Settings.PreferWebEditor
            ? Lang.T("在浏览器中编辑本关，可切换键数、试听和导出谱包。")
            : Lang.T("在游戏内编辑本关的手序，可对照各排法并从任意位置试玩。");

    /// <summary>打开手序编辑器的快捷键（显示用）。</summary>
    internal static string EditorKey => KeyBindings.Display(Main.Settings.ActiveEditorHotkey);

    /// <summary>这一关在用的专属手序文件夹（游戏内手序编辑器挑手序、保存后换上）。</summary>
    internal FingeringSource Fingerings => _fingerings;

    /// <summary>
    /// 从此处试玩（游戏内手序编辑器）：这一关暂时改用编辑器里还没保存的音符，结束试玩时设回 null，换回平常挑的手序。
    /// 只认同一关（谱面指纹一样）；设了或清掉都马上重排。
    /// </summary>
    internal TrialNotes? Trial
    {
        get => _trial;
        set
        {
            _trial = value;
            _rebuildRequested = true;
        }
    }

    private TrialNotes? _trial;

    private float? _webRequested;

    /// <summary>只有起点，或读完后全是自动砖等不需按键的砖时，两个入口都回到曲库。还在载入时继续等。</summary>
    internal bool OpenLibraryInstead => !GameReader.HasEditorLevel()
        || (ADOBase.isLevelEditor && _waitingPrint.HasValue && _waitingSnapshot == null && Current.Snapshot == null);

    /// <summary>总览、专属手序主按钮和快捷键走同一入口。副按钮仅这一次反向选择。</summary>
    internal void OpenEditor(bool alternate = false)
    {
        _webRequested = null;
        // 编谱时可以原地改中间的砖、变速和歌曲信息，首砖、数量和总时长都不一定变。
        // 每次打开按当前内容重新取一次，不能复用上次编谱或试玩结束时的快照。
        if (ADOBase.isLevelEditor)
        {
            _waitingPrint = null;
            Current.Leave();
        }

        if (Main.Settings.PreferWebEditor != alternate)
        {
            // 在下一次 Tick 取本关的快照。未按键开始时，设置页不开也要读一次砖块。
            _webRequested = Time.unscaledTime;
        }
        else
        {
            EditorLayer.Instance?.Open();
        }
    }

    /// <summary>关上设置窗口（游戏内手序编辑器打开时：两个都是 GUI 窗口，设置窗口会盖在编辑器上面）。</summary>
    internal void CloseSettingsWindow()
    {
        if (_window.Visible)
        {
            _window.Toggle();
        }
    }

    private void OpenWebEditor(float requested)
    {
        _webRequested = null;
        try
        {
            if (OpenLibraryInstead)
            {
                Report(EditorArea, EditorLauncher.OpenLibrary(_fingerings));
                return;
            }

            if (Current.Snapshot is not { } snapshot || !GameReader.TryGetLevel(out var level, out _))
            {
                if (Time.unscaledTime - requested < 5f)
                {
                    _webRequested = requested;
                    return;
                }

                Report(EditorArea, (Lang.M("关卡载入超时，请重试。"), false));
                return;
            }

            EditorLayer.Instance?.PauseGame(level);
            Report(EditorArea, EditorLauncher.Open(snapshot, level, _fingerings));
        }
        catch (Exception ex)
        {
            // 入口现在也能从快捷键触发。导出失败只影响这次打开，不让 Overlay.Update 停用整个 Mod。
            Report(EditorArea, (Lang.M("打开手序编辑器失败：{0}", ex.Message), false));
            Main.Mod.Logger.LogException(ex);
        }
    }

    /// <summary>玩家给这一关选手序（文件名；空串 = 都不用；null = 忘掉选择，重新自动识别）。</summary>
    internal void ChooseFingering(string? name)
    {
        var snapshot = Current.Snapshot;
        if (snapshot == null || snapshot.Fingering.Chart.Length == 0)
        {
            return;
        }

        FingeringSource.Remember(Main.Settings, snapshot.Fingering.Chart, name);
        Main.Settings.Save(Main.Mod);
        _rebuildRequested = true;
        _waitingPrint = null;
    }

    /// <summary>「创建桌面快捷方式」：不开游戏也能打开编辑器。</summary>
    internal void CreateEditorShortcut()
    {
        try
        {
            Report(EditorArea, EditorLauncher.CreateShortcut());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Report(EditorArea, (Lang.M("无法创建桌面快捷方式：{0}", ex.Message), false));
            Main.Mod.Logger.LogException(ex);
        }
    }

    /// <summary>启动已安装的本地整谱审核工作台。</summary>
    internal void OpenWorkbench()
    {
        try
        {
            EditorLauncher.OpenWorkbench();
            Report(EditorArea, (Lang.M("已启动整谱审核工作台。"), true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Report(EditorArea, (Lang.M("无法启动整谱审核工作台：{0}", ex.Message), false));
            Main.Mod.Logger.LogException(ex);
        }
    }

    /// <summary>「打开手序文件夹」。</summary>
    internal void OpenFingeringFolder()
    {
        try
        {
            EditorLauncher.OpenFolder();
            Report(EditorArea, (Lang.M("已打开手序文件夹。"), true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report(EditorArea, (Lang.M("无法打开手序文件夹：{0}", ex.Message), false));
            Main.Mod.Logger.LogException(ex);
        }
    }

#if RHYTHMHINT_DEV
    /// <summary>自动截图可在不开设置的情况下单独展示演示面板。</summary>
    internal void RequestPreview() => _previewUntil = Time.unscaledTime + 0.6f;
#endif

    internal bool SettingsVisible => _window.Visible;

    internal bool RecordingSettingsKey => _window.RecordingKey;

    /// <summary>打开设置窗口的回放页（从回放库打开的回放退出后回到这里）。</summary>
    internal void OpenReplayPage() => _window.OpenReplay();

    /// <summary>打开独立设置窗口（UMM 页面的按钮调用）。</summary>
    internal void OpenSettings()
    {
        if (!_window.Visible)
        {
            _window.Toggle();
        }
    }

    private void Awake()
    {
        Ratings.Tick(null); // UMM 启用就开始读缓存、联网查重评，不必先进入关卡。
        if (Main.Settings.NeedsMotionCheck) _startupMotion = new StartupMotion();
        _demo = new DemoPlayer();
        _shield = new InputShield(transform, prepare: true);
        _viewport = new GameViewport(transform);
        _laneScene.Visibility.Install();
        try
        {
            GameInputBlock.Apply(); // 补丁装不上、Harmony 加载不了它自己接住；这里再兜一层，加载相关的异常不让 Awake 中断
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            // Ready 保持为假：设置窗口不放搜索框、键位退回屏幕键盘，其他功能照常
            Main.Mod.Logger.Warning($"设置窗口：挡住游戏输入的补丁加载不了（{ex.GetType().Name}：{ex.Message}），搜索框不能输入，键位改用屏幕键盘选择");
        }
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused) _window.CancelPointer();
    }

    private void OnDisable()
    {
        Ratings.Stop();
        _window.CancelPointer();
        _laneScene.Stop();
        NativePacing.Stop();
    }

    private void OnApplicationQuit()
    {
        EditorLayer.Instance?.FlushRatings();
        Ratings.Stop();
        FrameLog.Flush(sync: true); // 打到一半直接关游戏：帧记录也写出去
        ReplayRecorder.Finish("quit", -1); // 正在录的这一局也存下来（写文件在后台，下一行等它）
        BackgroundWork.Finish(); // 刚存的回放、帧记录还在后台写的，等它写完
    }

    private void OnDestroy()
    {
        _laneScene.Dispose();
        NoteSprites.Clear();
        GameInputBlock.Remove();
        // Mod 被关掉时把游戏画面还原；自动更新的协程跟着停了，把卡在中间的状态复位
        _viewport.Restore();
        AutoUpdater.Abort();
    }

    // 临时：测试版里超过 50 毫秒记日志（FrameLog.Slow）
    private void Update()
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Update);
#endif
        var slow = FrameLog.Start();
        try
        {
            BackgroundWork.Drain(); // 后台写文件的日志在主线程写出（叠加层停用了也照写）
            UpdateBody();
        }
        finally
        {
            FrameLog.Slow("Overlay.Update", slow);
        }
    }

    private void UpdateBody()
    {
        if (_failed)
        {
            return;
        }

        try
        {
            FrameLog.BeginUpdate(); // 临时：只在测试版里记
            Lang.Update(Main.Settings);
            if (!_preloaded)
            {
                _preloaded = true;
                AutoUpdater.Start(this);
                Preload();
            }

            UpdateNotice.Update(Main.Settings);
            ReadHotkey();
            Tick();
            Ratings.Tick(_keyPlans.Chart);
            NativePacing.Update(_pacing);
            FrameLog.Step(_playing, _logController, _logSong, _logSmooth, Frame.Now); // 临时：只在测试版里记

            // 设置窗口底下垫透明挡板：在窗口里点击、拖动不会被游戏当成击打或点到后面的按钮
            // 引导动画播放时、手序编辑器盖满屏幕时整屏都挡（点编辑器里的按钮不会点到后面的选关、菜单）
            _shield.Cover(Intro.Blocking || EditorLayer.ShieldsGame || LoadingScreen.Active ? new Rect(0, 0, Screen.width, Screen.height) : _window.ScreenRect);
        }
        catch (Exception ex)
        {
            // 游戏更新后接口变了之类的意外：记一次完整日志后停用叠加层，避免每帧刷屏、拖慢游戏
            NativePacing.Stop();
            _failed = true;
            Ratings.Stop();
            _laneScene.Stop();
            _window.Abort(); // 设置窗口之后不再画：关掉并复位挡键、录键，免得游戏一直收不到按键（2026-12-14 验收）
            Intro.Abort();
            _demo.Stop();
            _viewport.Restore();
            _shield.Cover(null);
            Frame.Presence = 0;
            _levelStatus = Lang.M("发生错误，已停用：{0}（详见 Unity Mod Manager 日志）", ex.Message);
            Main.Mod.Logger.LogException(ex);
        }
    }

    /// <summary>
    /// 游戏启动后第一帧（还在载入）先把设置窗口的图标和字形准备好，打开窗口、换页时不卡（见 WindowSkin.Preload）。
    /// 只是提速：出错就记日志，窗口照常能用（第一次画到时再读），所以这里接住所有异常，不让它停用整个叠加层。
    /// </summary>
    private static void Preload()
    {
        try
        {
            WindowSkin.Preload();
        }
        catch (Exception ex)
        {
            Main.Mod.Logger.Warning($"设置窗口预先准备失败，打开时再读：{ex.Message}");
            Main.Mod.Logger.LogException(ex);
        }

        WarmPlanner();
    }

    /// <summary>
    /// 6K、8K 的排键代码第一次跑时要先编译（2026-11-22 用户：第一次用 6K、8K 时进场会卡一下）：游戏启动时拿一小段谱
    /// （慢、中速、快连打、多押）各排一遍。出错只记日志，进关卡时照常排。
    /// </summary>
    private static void WarmPlanner()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var tiles = new List<TileHit>();
            var t = 1.0;
            foreach (var gap in new[] { 0.3, 0.3, 0.1, 0.1, 0.04, 0.04, 0.04, 0.04, 0.04, 0.04, 0.04, 0.3, 0.02, 0.02, 0.3 })
            {
                t += gap;
                tiles.Add(new TileHit(tiles.Count + 1, t, Angle: gap < 0.03 ? 15 : 180));
            }

            foreach (var keys in KeyLayout.Modes)
            {
                NotePlanner.Plan(tiles, new FingeringOptions { Keys = keys });
            }

            Main.Mod.Logger.Log($"排键：先跑一遍 4、6、8 键（{watch.ElapsedMilliseconds} 毫秒）");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Main.Mod.Logger.Warning($"排键预热失败，进关卡时照常排：{ex.Message}");
        }
    }

    /// <summary>设置窗口的快捷键（默认 F8）。按键名在设置里改，写错了就当没有快捷键。</summary>
    private void ReadHotkey()
    {
        GameInputBlock.Tick();
        if (_hotkeyBroken)
        {
            return;
        }

        if (Main.Settings.ActiveSettingsHotkey != _hotkeyText)
        {
            _hotkeyText = Main.Settings.ActiveSettingsHotkey;
            _hotkey = KeyCodes.Parse(_hotkeyText);
            GameInputBlock.SettingsKey = _hotkey; // 这个键不交给游戏
        }

        try
        {
            // 引导动画、手序编辑器、加载界面盖着时 F8 不开设置窗口；正在录键时按下的是要录的键，不关窗口（2026-12-14 验收）
            if (_hotkey != KeyCode.None && Input.GetKeyDown(_hotkey) && !Intro.Blocking && !EditorLayer.Covering && !LoadingScreen.Active && !_window.RecordingKey)
            {
                _window.Toggle();
            }
            else if (_window.Visible && Input.GetKeyDown(KeyCode.Escape) && !Intro.Active && !EditorLayer.Covering && !LoadingScreen.Active)
            {
                _window.Escape();
            }
        }
        catch (InvalidOperationException ex)
        {
            // 游戏关掉了旧版输入系统时会抛这个：只能从 UMM 页面的按钮打开设置窗口
            _hotkeyBroken = true;
            Main.Mod.Logger.Warning($"无法读取键盘输入，设置窗口只能从 Unity Mod Manager 页面打开：{ex.Message}");
        }
    }

    private void Tick()
    {
        var settings = Main.Settings;

        // 手序文件夹有变化（比如编辑器刚保存）：关卡里马上重排，换上新的手序
        if (_fingerings.Poll(_playing) && settings.UseCustomFingering)
        {
            _rebuildRequested = true;
            _waitingPrint = null;
        }

        // 编辑器拿到快照后，隐藏的提示面板无需继续读砖、跟踪判定和按键。
        // 手序轮询仍正常收取，_rebuildRequested 留到返回游戏或切换页面时消费。
        if (EditorLayer.EditingSnapshot && !_window.NeedsDraw && !_demoShowing && Frame.Presence <= 0)
        {
            _playing = _pacing = false;
            return;
        }

        var inLevel = GameReader.TryGetLevel(out var level, out var reason);
        var levelShown = inLevel && TickLevel(level, settings, out reason);
        var previewRequested = _window.Visible;
#if RHYTHMHINT_DEV
        if (previewRequested) _previewUntil = 0;
        else previewRequested = Time.unscaledTime < _previewUntil;
#endif
        var preview = !levelShown && !EditorLayer.ShieldsGame && settings.ShowPreview && previewRequested;
        // 演示和本关徽章一起滑出。取用和释放快照必须用同一个条件，否则编谱中关 F8
        // 会先清缓存，再为仍可见的徽章逐帧读完整关卡、重排手序，直到动画结束。
        var demoRunning = !levelShown && (preview || (_demoShowing && Frame.Presence > 0));
        if (_prepareMenu)
        {
            if (inLevel || demoRunning || !settings.ShowPreview || EditorLayer.ShieldsGame)
            {
                _prepareMenu = false;
            }
            else if (ADOBase.isLevelSelect)
            {
                // 只在首次加载菜单时补齐真实 BPM。音乐没开就沿用离屏演示，之后由正常播放跟随变化。
                _prepareMenu = false;
                try { _prepareMenu = !_demo.PrepareMenu(settings) && !StartupToast.Finished; }
                catch (Exception ex) { Main.Mod.Logger.Warning($"演示预排失败，打开设置时再排：{ex.Message}"); }
            }
        }

        var requestSnapshot = _window.Visible || _webRequested.HasValue || EditorLayer.WantsLevel || preview;
        var wantSnapshot = requestSnapshot || demoRunning;
        if (!inLevel)
        {
            _fingerprint = null;
            _editorPlay.Reset();
            _keyPlans.Leave();
            GameReader.ForgetStart();
        }

        if (!inLevel || (_waitingPrint.HasValue && (_levelActive || (!wantSnapshot && level.Editing))))
        {
            _waitingPrint = null;
            _waitingSnapshot = null;
        }

        // 能编辑这一关手序的时候：Mod 正显示这一关（游玩、暂停、死亡、通关画面），或者关卡已载入、还没按键开始；离开关卡就清掉
        if (inLevel && _levelActive && _snapshot != null && _fingerprint != null)
        {
            Current.Show(_snapshot);
            Frame.SetLevel(_snapshot, inLevel: true);
        }
        else if (inLevel && wantSnapshot && WaitingSnapshot(level, fading: !requestSnapshot) is { } waiting)
        {
            Current.Show(waiting);
        }
        else
        {
            Current.Leave();
        }

        if (_webRequested is { } requested)
        {
            OpenWebEditor(requested);
        }

        if (demoRunning)
        {
            if (!_demoShowing)
            {
                _previewPosition = Frame.Presence;
                _previewVelocity = 0;
            }

            _demo.Tick(Frame, settings, sampleJudgments: _window.OnLookPage);
            // 同一段演示可能跨过载入或退出关卡。每帧跟随当前关卡，不能依赖演示是否重排。
            Frame.SetLevel(Current.Snapshot, inLevel);
            _demoShowing = true;
            _fingerprint = null; // 演示用过 Frame，回到关卡时要重新装入关卡的音符
        }
        else
        {
            _demo.Stop();
            _demoShowing = false;
        }

        // 按 Esc 暂停时面板收起、游戏画面还原，不挡暂停菜单；暂停中打开本 Mod 的设置窗口时照常显示，方便看改设置的效果。
        // 回放的暂停不弹暂停菜单，面板照常显示、音符停在原处，方便对照这一下（2026-12-09 用户：回放暂停时不应该收回提示）
        var paused = levelShown && level.Controller.paused;
        var pausedHide = paused && !_window.Visible && !ReplayPlayer.Active;
        _playing = levelShown && !paused && !_window.Visible;
        var ready = StartupToast.Finished && _window.Prewarmed;
        if (_startupMotion != null)
        {
            var menuReady = ready && !inLevel && !_window.NeedsDraw && !demoRunning && !Intro.Active &&
                !EditorLayer.Covering && !LoadingScreen.Active && !ReplayPlayer.Active && ADOBase.isLevelSelect;
            if (!_startupMotion.Tick(settings, menuReady)) _startupMotion = null;
        }

        // 只推迟自动引导。F8 和进关始终可用，玩家不必等待检测或关闭提示。
        Intro.Tick(_window, inLevel, ready && _startupMotion == null);
        if (_startupMotion == null) _window.AutoOpen(inLevel);
        _pacing = FrameCadence.Wanted(settings.NativeFramePacing, PanelOverride.Lanes(settings) || PanelOverride.Taiko(settings), levelShown, paused, demoRunning);
        // 回放重开（跳转、换倍速、对齐）的那一两秒里关卡短暂读不到、砖块在重建：面板照原样留着，不收起再滑回来
        // （2026-12-14 用户：切换时提示栏会缩一下再起来；游戏画面让出的边距、回放控制栏的宽度也跟着一缩一放）
        var replayHold = ReplayPlayer.Busy && Frame.Presence > 0;
        var presence = (float)_presence.Update((levelShown && !pausedHide) || preview || replayHold, Time.unscaledDeltaTime);
        if (demoRunning && !replayHold)
        {
            // 快速开关 F8 时演示面板也要接住当前速度。真正的关卡入场、暂停和判定时钟仍按原来的时序走。
            var spec = Motion.Reduced ? Motion.Press : preview ? Motion.Panel : Motion.Disclosure;
            spec.Approach(ref _previewPosition, ref _previewVelocity, preview ? 1 : 0, Motion.FrameSeconds);
            presence = Mathf.Clamp01(_previewPosition);
        }

        Frame.Presence = presence;
        Frame.Judgments.Expire(Time.unscaledTime);

        // 主菜单和自制关卡选曲也有覆盖画布。相机与界面用同一份边距，不依赖上一帧是否在关卡中。
        PanelMotion.Update(settings, Frame.Keys, Frame.Presence > 0);
        _viewport.Apply(Frame, settings, demoRunning);
        _laneScene.Prepare(Frame, settings, levelShown && !demoRunning, inLevel ? level.Floors : null);
        ReportScreen(pausedHide, levelShown, level, preview, reason);
        _keys.Read(settings, Frame);
    }

    /// <returns>这一帧关卡是否应该显示；不显示时 reason 写明原因。</returns>
    private bool TickLevel(LevelState level, Settings settings, out Message reason)
    {
        // 编辑器不会清掉上一次留下的「通关 / 失败」：这次播放中状态变过以后才算通关或死亡（见 PlayStateTracker）
        var fresh = _editorPlay.Update(level.EditorPlaying, level.State);
        var stale = level.InEditor && !fresh;
        var won = level.Won && !stale;
        var failed = level.Failed && !stale;
        var continuing = _levelActive;
        _levelActive = false;

        if (!level.ShouldDraw)
        {
            if ((level.Editing || level.State == States.Start) && _trial == null && level.HasTiming)
            {
                if (!level.Editing) GameReader.RememberStart(level);
                if (!_window.Visible && !EditorLayer.WantsLevel && !_webRequested.HasValue)
                    _keyPlans.Prepare(level, settings);
            }
            var idle = (level.State, level.InEditor, level.EditorPlaying);
            if (_idleState != idle)
            {
                _idleState = idle;
                _idleReason = Lang.M("游戏状态：{0}", level.StateName);
            }
            reason = _idleReason;
            return false;
        }

        if (!level.HasTiming)
        {
            reason = Lang.M("砖块时间尚未计算完成");
            return false;
        }

        var fp = GameReader.Fingerprint(level);
        // 和 WaitingSnapshot 一样，滑条松手后只套用最终参数。换关、重开和手序文件变更照常处理。
        if (_rebuildRequested || _fingerprint != fp ||
            (!continuing && _snapshot != null && _snapshot.PlanDifficulty != _snapshot.Difficulty) ||
            (!_window.Dragging && settings.FingeringKey != _builtFingering && _keyPlans.ReadyForChange(settings)))
        {
            _rebuildRequested = false;
            var previous = continuing && _fingerprint == fp ? _snapshot : null;
            _fingerprint = fp;
            Rebuild(level, previous);
        }

        if (_hitCount == 0)
        {
            // 一块要按的砖都没有：不显示（否则一出来就判成「本关结束」），各类砖的数量已在 Rebuild 里写进日志
            reason = Lang.M("本关没有需要按键的砖块");
            return false;
        }

        _levelActive = true;
        EditorLauncher.RememberHitSound(level); // 存一份这一关的打击声，还没开始时打开编辑器也能用原声
        // 试玩面板正在用编辑器的整份手序。正常进关时选出的另一份手序的补齐提示不适用于这一帧。
        Frame.Caption = Time.unscaledTime < _captionUntil && !ReferenceEquals(Frame.Notes, _trial?.Notes)
            ? _caption : Message.Empty;

        // 游戏的歌曲进度每次对齐音频时钟都会跳一下，摊平成每帧均匀地走（见 SmoothSongClock）；
        // 失败画面期间定住，不让音符继续流动；重开或回检查点后恢复
        var conductor = level.Conductor;
        var song = _smooth.Advance(conductor.songposition_minusi, Time.unscaledTimeAsDouble,
            conductor.song != null ? conductor.song.pitch : 1f, !level.Controller.paused);
        Frame.Now = _clock.Advance(song + (settings.VisualOffsetMs / 1000.0), failed);
        (_logController, _logSong, _logSmooth) = (level.Controller, conductor.songposition_minusi, song);
        Frame.Bpm = GameReader.CurrentBpm(level);
        Frame.TrackHits(level.Controller.currentSeqID);
        Frame.RealBpm = (float)RealBpm.At(Frame.Notes, Frame.NextNote, conductor.song != null ? conductor.song.pitch : 1f);
        _judgments.Update(level, Frame, settings);

        if (won || (!failed && Frame.NextNote >= Frame.Notes.Count && Frame.Now > Frame.EndTime + ExitAfterLastNote))
        {
            reason = Lang.M("本关结束");
            return false; // 出场动画
        }

        reason = Message.Empty;
        return true;
    }

    /// <summary>读这一关：砖块、节拍线、BPM，以及要用的音符（文件夹里有这首歌的专属手序就用，对不上的地方用自动排键）。</summary>
    private LevelSnapshot ReadLevel(LevelState level, LevelSnapshot? previous = null)
    {
#if RHYTHMHINT_DEV
        using var readTimer = AutoShot.ReadingLevel();
#endif
        var hits = _keyPlans.ReadHits(level);
        if (_trial != null)
        {
            hits = new List<TileHit>(hits);
            EditorLayer.RestoreTrialStart(_trial.Session, hits);
        }
        var settings = Main.Settings;
        var (analysis, plans) = _keyPlans.Get(level, hits, settings);
        GameReader.LogPath(analysis.Path);

        // 节拍线从第 0 块砖开始算，编辑器轨道预览仍用关卡自己的变速点。
        var timing = analysis.Tempo;
        var tempo = BeatGrid.MusicalTempo(timing.Speeds, timing.Crotchet);
        var beats = InferBeats(analysis, tempo);

        // 采用同一份谱面已核对的评级。网络尚未返回时沿用本地模型，不阻塞首帧。
        // 比较各键数实际排法的同指连按和长按冲突，最后套专属手序（用上的手序是 4、6、8 键时自动模式听它的）
        var data = GameReader.LevelData();
        var pitch = data != null && data.pitch > 0 ? data.pitch / 100.0 : 1;
        var chart = hits.Count > 1 ? _keyPlans.Chart : null;
        // 本局途中重读设置、切换手序时依然使用开局时的评级，避免回包顺带改变键数。
        var official = previous != null && ReferenceEquals(previous.RatingChart, chart)
            ? previous.PlanDifficulty.Official : Ratings.ForStart(chart);
        var difficulty = new LevelDifficulty(EstimateTier(analysis, pitch), official);
        var keyChoice = settings.KeyCountFor(plans, pitch, difficulty.Tier);
        var info = GameReader.ReadInfo(level);
        var chosen = hits.Count > 0
            ? _fingerings.Choose(analysis, plans, settings, keyChoice)
            : new FingeringResult(plans.Automatic(keyChoice.Keys), new List<bool>(), string.Empty, null, Message.Empty, Message.Empty)
            {
                KeyChoice = keyChoice,
                Keys = keyChoice.Keys,
            };

        var bpm = tempo.ConvertAll(t => (t.Time, 60 / t.SecondsPerBeat));
        return new LevelSnapshot(hits, chosen, info, beats, bpm, difficulty.Estimate, timing.Crotchet)
        {
            RatingChart = chart,
            PlanDifficulty = difficulty,
        };
    }

    /// <summary>
    /// 节拍线和小节（BeatGrid.Infer）。只是画出来看的：推算出错（关卡数据异常）时退回按关卡变速直接画（BeatGrid.Build），
    /// 不让它停用整个 Mod；只在第一次出错时记日志，免得每次重排都刷一遍。
    /// </summary>
    private List<BeatLine> InferBeats(LevelAnalysis analysis, List<(double Time, double SecondsPerBeat)> tempo)
    {
        try
        {
            var grid = analysis.Grid;
            Main.Mod.Logger.Log($"节拍线：{grid.Summary()}");
            return grid.Lines;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ArithmeticException or IndexOutOfRangeException)
        {
            // 纯计算遇到异常数据会抛的这几种（空序列、参数越界、溢出）：节拍线改用关卡变速直接画
            if (!_beatsFailed)
            {
                _beatsFailed = true;
                Main.Mod.Logger.Warning($"节拍线推算出错，改按关卡变速画（之后再出错不再记录）：{ex.Message}");
                Main.Mod.Logger.LogException(ex);
            }

            return BeatGrid.Build(tempo, analysis.Tempo.Start, analysis.End);
        }
    }

    /// <summary>计算本地备用档位。即使估算失败，仍可显示核对过的 TUF 评级。</summary>
    private int EstimateTier(LevelAnalysis analysis, double pitch)
    {
        try
        {
            var difficulty = analysis.Estimate(pitch);
            Main.Mod.Logger.Log($"难度估算：{DifficultyTiers.Name(difficulty.Tier)}（{difficulty.Score:F1}，音高 {pitch:0.##}，{(difficulty.SequenceValues != null ? "时序模型" : "基础模型")}）");
            return analysis.Hits.Count > 1 ? difficulty.Tier : 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ArithmeticException or IndexOutOfRangeException)
        {
            // 同 InferBeats：只是一个参考徽章，算不出来就不画
            if (!_difficultyFailed)
            {
                _difficultyFailed = true;
                Main.Mod.Logger.Warning($"难度估算出错，这一关不显示难度（之后再出错不再记录）：{ex.Message}");
                Main.Mod.Logger.LogException(ex);
            }

            return 0;
        }
    }

    /// <summary>
    /// 关卡已载入、还没按键开始（Start），或原生编辑器停在编辑模式时的快照。只在手序编辑器或设置窗口需要时取。
    /// 不是这种情况、或者没有要按的砖时为 null。
    /// 复现（2026-11-18 用户）：进关卡先按 F8，点「编辑本关手序」没反应——原来只有 Mod 正显示这一关时才能编辑。
    /// </summary>
    private LevelSnapshot? WaitingSnapshot(LevelState level, bool fading)
    {
        if (!level.HasTiming || (level.InEditor ? level.EditorPlaying : level.State != States.Start))
        {
            return null;
        }

        var print = GameReader.Fingerprint(level);
        // 关窗时滑条也会松开。淡出的徽章只沿用同一关的旧快照，重排留到真正要用时。
        if (fading) return _waitingPrint == print ? _waitingSnapshot : null;
        var key = Main.Settings.FingeringKey;
        if (_waitingPrint == print && (_window.Dragging || (_waitingKey != key && !_keyPlans.ReadyForChange(Main.Settings))))
        {
            // 拖排键的滑条时每动一格都会走到这里：整关重读、重排一遍要几十毫秒，画面一顿一顿，自动键数也会在拖的中途换掉。松手后再读一次
            return _waitingSnapshot;
        }

        if (_waitingPrint != print || _waitingKey != key ||
            (_waitingSnapshot is { } ready && ready.Difficulty != ready.PlanDifficulty && Main.Settings.AutoKeyCount))
        {
            _waitingPrint = print;
            _waitingKey = key;
            var snapshot = ReadLevel(level);
            _waitingSnapshot = snapshot.Hits.Count > 0 ? snapshot : null;
        }

        return _waitingSnapshot;
    }

    private void Rebuild(LevelState level, LevelSnapshot? previous)
    {
        var snapshot = ReadLevel(level, previous);
        var hits = snapshot.Hits;
        _hitCount = hits.Count;
        _builtFingering = Main.Settings.FingeringKey;
        var end = hits.Count > 0 ? hits[hits.Count - 1].Time : 0;
        var info = snapshot.Info;
        var chosen = snapshot.Fingering;

        // 从此处试玩：同一关时换成编辑器里还没保存的音符（键数跟着编辑器那一份）；快照仍是平常挑的，编辑器回来时照它建文档
        var trial = _trial != null && hits.Count > 0 && _trial.Chart == CustomFingering.ChartPrint(hits) ? _trial : null;
        var notes = trial?.Notes ?? chosen.Notes;
        var keys = trial?.Keys ?? chosen.Keys;
        Frame.Load(notes, hits, snapshot.Beats, end, keys);
        _judgments.Reset();
        Frame.Caption = Message.Empty;
        _snapshot = hits.Count > 0 ? snapshot : null;
        Frame.SetLevel(snapshot, inLevel: true);

        // 对不上、差别太大：开局在面板上提醒一下（同一首歌、同一个结果只提醒一次，重开不再提醒）
        var captionKey = $"{info.Artist}|{info.Song}|{chosen.UsedFile}|{chosen.Caption}";
        if (chosen.Caption.Source.Length == 0 || trial != null)
        {
            _captionUntil = 0;
        }
        else if (captionKey != _captionShownFor)
        {
            _caption = chosen.Caption;
            _captionUntil = Time.unscaledTime + 8;
            _captionShownFor = captionKey;
        }

        var chords = new int[keys + 1]; // 按几个键：双押、三押、四押及以上各几个
        var laneUse = new int[keys];
        for (var i = 0; i < notes.Count; i++)
        {
            var count = Frame.LanesOf(i, out var lanes, out _);
            chords[count]++;
            foreach (var lane in lanes)
            {
                laneUse[lane]++;
            }
        }

        var many = 0;
        for (var k = 4; k <= keys; k++)
        {
            many += chords[k];
        }

        var byAngle = hits.Exists(h => !double.IsNaN(h.Angle));
        _levelStatus = Lang.M("本关使用 {0} 键（{1}），共 {2} 次按键，生成 {3} 个提示（双押 {4}、三押 {5}、四押及以上 {6} 个，{7}），各轨道音符数 [{8}]{9}",
            keys, KeyReason(chosen.KeyChoice, chosen.UsedFile.Length > 0, snapshot.PlanDifficulty.Official != null), hits.Count, notes.Count, chords[2], chords[3], many,
            byAngle ? Lang.M("按转角判断") : Lang.M("按时间判断"),
            string.Join(", ", laneUse), hits.Count == 0 ? Lang.M("；{0}", GameReader.DescribeFloors(level)) : Message.Empty);
        Main.Mod.Logger.Log(_levelStatus.ToString());
    }

    /// <summary>这一关为什么按这个键数显示（状态和日志里写）。</summary>
    private static Message KeyReason(KeyCountChoice choice, bool usedFingering, bool official) => choice.Reason switch
    {
        KeyCountReason.Manual => Lang.M("手动设置"),
        _ when usedFingering => Lang.M("依据专属手序"),
        KeyCountReason.Difficulty => official ? Lang.M("依据 TUF 评级") : Lang.M("依据估算难度"),
        KeyCountReason.NoEstimate => Lang.M("无法估算难度"),
        KeyCountReason.Multitap => Lang.M("按同一块砖需要同时按下的键数选择"),
        _ => Lang.M("按本关的同指连按和长按情况选择"),
    };

    /// <summary>
    /// 这一帧画面状态的原因（只有值）：每帧比一次，变了才拼成消息和文字（原来每帧拼一次约 270 字节）。
    /// Kind：1 暂停收起、2 显示关卡、3 显示演示、4 隐藏（隐藏的原因另外按内容比，见 <see cref="SameMessage"/>）。
    /// </summary>
    private readonly record struct ScreenKey(int Kind, States State, bool Editor, bool EditorPlaying, bool Music, double SecondsPerBeat);

    private Message _hiddenReason = Message.Empty;

    private void ReportScreen(bool pausedHide, bool levelShown, LevelState level, bool preview, Message reason)
    {
        var key = pausedHide ? new ScreenKey(1, default, false, false, false, 0)
            : levelShown ? new ScreenKey(2, level.State, level.InEditor, level.EditorPlaying, false, 0)
            : preview ? new ScreenKey(3, default, false, false, _demo.FollowingMusic, _demo.SecondsPerBeat)
            : new ScreenKey(4, default, false, false, false, 0);
        if (key == _screenKey && (key.Kind != 4 || SameMessage(reason, _hiddenReason)))
        {
            return;
        }

        _screenKey = key;
        _hiddenReason = reason;
        Report(key.Kind switch
        {
            1 => Lang.M("已暂停，面板收起"),
            2 => Lang.M("显示关卡（{0}）", level.StateName),
            3 => Lang.M("显示演示（{0}）", _demo.Mode),
            _ => Lang.M("隐藏（{0}）", reason),
        });
    }

    /// <summary>两句话的原文和参数都一样（参数里的消息也逐层比），不用拼成文字就能比。</summary>
    private static bool SameMessage(Message a, Message b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a.Source != b.Source || a.Args.Length != b.Args.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Args.Length; i++)
        {
            var same = a.Args[i] is Message x && b.Args[i] is Message y ? SameMessage(x, y) : Equals(a.Args[i], b.Args[i]);
            if (!same)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>画面状态（显示什么 / 为什么隐藏）变化时记一行日志，方便查「为什么没显示」。</summary>
    private void Report(Message state)
    {
        var text = state.ToString();
        if (text == _screenStateText)
        {
            return;
        }

        _screenState = state;
        _screenStateText = text;
        Main.Mod.Logger.Log($"画面：{text}");
    }

    // 临时：测试版里超过 50 毫秒记日志（FrameLog.Slow）
    private void OnGUI()
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.OverlayGui);
#endif
        var slow = FrameLog.Start();
        try
        {
            OnGUIBody();
        }
        finally
        {
            FrameLog.Slow("Overlay.OnGUI", slow);
        }
    }

    private void OnGUIBody()
    {
        GUI.depth = 100; // 让 UMM 设置窗口等其它界面盖在上面
        TextInk.Measure();
        var drawn = false;
        if (Frame.Presence > 0 && Event.current.type == EventType.Repaint)
        {
            try
            {
                FrameLog.BeginDraw();
                DrawOverlay();
                FrameLog.EndDraw();
                drawn = true;
            }
            catch (Exception ex) when (ex is not ExitGUIException)
            {
                // 画到一半出错（不该发生）：这一帧不画完，下一帧照常再画；完整日志只记一次，免得每帧刷错误拖慢游戏。
                // 画面板用的裁剪组（GUI.BeginGroup）要在 try/finally 里关上，否则后面的设置窗口也会被裁进去
                if (!_drawFailed)
                {
                    _drawFailed = true;
                    Main.Mod.Logger.Error($"画提示面板出错（之后再出错不再记录）：{ex.Message}");
                    Main.Mod.Logger.LogException(ex);
                }
            }
        }

        // 设置窗口要处理鼠标、键盘等所有事件，不能只在 Repaint 时画；关掉后还要画完淡出动画
        var drawWindow = _window.NeedsDraw && !_failed;
        if (drawWindow)
        {
            _window.Draw(this);
        }

        if (drawn)
        {
            NativePacing.Drawn(); // 对齐屏幕刷新按「开帧到画完」估开销：设置窗口盖在面板上，开着时算到窗口画完
        }

        if (!drawWindow && !_failed)
        {
            _window.Prewarm(this); // 还没打开过：趁游戏载入时在后台把每一页排一遍，打开、换页时不卡
        }

        if (!_failed && Event.current.type == EventType.Repaint && Frame.Presence <= 0 && Time.frameCount % 30 == 0)
        {
            LaneView.Prewarm(Main.Settings); // 面板没显示时把键名字形先排好，进场时不卡；隔一会儿看一次，没变化时直接返回
        }

        if (drawn)
        {
            _panelWarmed = true; // 预加载还没轮到就进了关卡：真画过一次也算
        }

        if (!_failed && !StartupToast.Finished)
        {
            if (!_panelWarmed && StartupToast.Settled && Frame.Presence <= 0 && !_window.Visible && Event.current.type == EventType.Repaint)
            {
                WarmPanel();
            }

            if (_preloaded && _panelWarmed && _window.Prewarmed)
            {
                StartupToast.Done();
            }

            StartupToast.Draw();
        }

        if (!_failed) _startupMotion?.Draw();
    }

    /// <summary>
    /// 进游戏就把面板画一遍（2026-12-09 帧记录：没开过设置窗口就进关卡时，面板第一次绘制用了 1.5 秒，画面卡住、音乐照放，
    /// 开过设置窗口时演示已经替它画过，不卡）。用设置页的演示谱填一帧，画进离屏贴图，防止被裁掉的元素仍在开窗时首次绘制。
    /// 字体资源、纹理这些第一次画才做的事照样做完，屏幕上看不出来。之后清掉演示的状态，进关卡时照常装入关卡。
    /// </summary>
    private void WarmPanel()
    {
        _panelWarmed = true;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var presence = Frame.Presence;
        var caption = Frame.Caption;
        var saved = RenderTexture.active;
        RenderTexture? target = null;
        try
        {
            LaneView.Prewarm(Main.Settings);
            if (Main.Settings.ShowTaiko) NoteSprites.WarmStrip(OverlayLayout.ScaleOf(Main.Settings));
            _demo.Tick(Frame, Main.Settings, sampleJudgments: true);
            _prepareMenu = Main.Settings.ShowPreview && !_demo.FollowingMusic;
            // 预览键数和上一帧可能不同。用最终键宽和真实标签预画，避免开窗后临时生成另一组文字。
            PanelMotion.Update(Main.Settings, Frame.Keys, false);
            PanelMotion.Update(Main.Settings, Frame.Keys, true);
            _keys.Read(Main.Settings, Frame);
            // 第一帧只定位，正常前进一组才会走到轨道和太鼓条的击打反馈。离屏画完立即回卷。
            if (Frame.NextNote < Frame.Notes.Count) Frame.TrackHits(Frame.Notes[Frame.NextNote].LastTileIndex);
            Frame.Presence = 1;
            if (Main.Settings.ShrinkGameView) _viewport.Apply(Frame, Main.Settings, demo: true, preparing: true);
            target = RenderTexture.GetTemporary(Math.Max(1, Screen.width), Math.Max(1, Screen.height), 0);
            RenderTexture.active = target;
            TopBarView.WarmNumbers(OverlayLayout.ScaleOf(Main.Settings));
            DrawOverlay();
            // 预画时菜单音乐可能还没开始，提前准备两种文案。
            var layout = new OverlayLayout(Main.Settings, Frame.Keys, PanelMotion.Pose);
            Frame.Caption = DemoPlayer.Caption(!_demo.FollowingMusic, Frame.Bpm);
            TopBarView.DrawCaption(Frame, layout, Main.Settings);
#if RHYTHMHINT_DEV
            AutoShot.ReportPrewarm("panel", true);
#endif
            Main.Mod.Logger.Log($"预加载：先把面板画了一遍（{watch.ElapsedMilliseconds} 毫秒）");
        }
        catch (Exception ex) when (ex is not ExitGUIException)
        {
            // 只是提速：出错就算了，第一次进关卡时照常现画
#if RHYTHMHINT_DEV
            AutoShot.ReportPrewarm("panel", false);
#endif
            Main.Mod.Logger.Warning($"预加载：先画面板出错，第一次进关卡时再画：{ex.Message}");
        }
        finally
        {
            RenderTexture.active = saved;
            if (target != null)
            {
                RenderTexture.ReleaseTemporary(target);
            }

            Frame.Caption = caption;
            Frame.Presence = presence;
            Frame.Rewind();
            _demo.Stop();
            _fingerprint = null; // 演示用过 Frame，进关卡时重新装入关卡的音符
        }
    }

    private void DrawOverlay()
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Panel);
#endif
        // 游戏画面缩进去之后，让出来的区域没有摄像机在画，会残留旧画面：先铺纯黑，再画面板
        var freed = _viewport.Freed;
        Black(new Rect(0, 0, (float)freed.Left, Screen.height));
        Black(new Rect(Screen.width - (float)freed.Right, 0, (float)freed.Right, Screen.height));
        Black(new Rect(0, 0, Screen.width, (float)freed.Top));
        Black(new Rect(0, Screen.height - (float)freed.Bottom, Screen.width, (float)freed.Bottom));

        var settings = Main.Settings;
        var layout = new OverlayLayout(settings, Frame.Keys, PanelMotion.Pose);
        var p = Frame.Presence;
        // 面板从它那一边滑入 / 滑出：左边往左、右边往右，在中间时往下（换位置的途中按份量混合）。
        // 只剩 BPM 框（太鼓条关着）时它跟着面板那一列滑；设置里关掉下落面板时面板自己滑出去
        var pose = layout.Pose;
        var lanesShown = p * PanelMotion.LanesShown;
        Painter.Alpha = p;
        var saved = GUI.matrix;
        try
        {
            var row = Mathf.Max(pose.Taiko, pose.Bpm);
            if (row > 0.001f)
            {
                // 进出关卡时太鼓条从它那一边（上或下）滑入 / 滑出；只剩 BPM 框（太鼓条关着）时框跟着下落面板那一列滑。
                // 设置里开关太鼓条、BPM 框时（pose.Taiko、pose.Bpm 在缓动）位置由 OverlayLayout 算，这里再按显示了多少淡入淡出
                var away = new Vector3(0, (1 - p) * (layout.RowHeight + 8) * ((2 * pose.Bottom) - 1), 0);
                GUI.matrix = saved * Matrix4x4.Translate(away);
                if (pose.Taiko > 0.001f)
                {
                    Painter.Alpha = p * pose.Taiko;
                    TopBarView.DrawStrip(Frame, layout, settings);
                }

                if (pose.Bpm > 0.001f)
                {
                    Painter.Alpha = p * pose.Bpm;
                    GUI.matrix = saved * Matrix4x4.Translate(Vector3.Lerp(layout.PanelOffset(p, bpm: true), away, pose.Taiko));
                    TopBarView.DrawBox(Frame, layout, settings);
                    GUI.matrix = saved * Matrix4x4.Translate(away);
                }

                if (pose.Taiko > 0.001f)
                {
                    Painter.Alpha = p * pose.Taiko;
                    TopBarView.DrawLine(layout);
                }

                if (_demoShowing && settings.ShrinkGameView)
                {
                    // 说明只在留白已经够高时出现，缩回时先隐去，避免压到太鼓条或选曲画面。
                    GUI.matrix = saved;
                    var freeEdge = (float)(layout.TaikoBottom ? freed.Bottom : freed.Top);
                    var room = freeEdge - (p * layout.StripHeight);
                    Painter.Alpha = Mathf.InverseLerp(26 * layout.Scale, 35 * layout.Scale, room);
                    if (Painter.Alpha > 0)
                    {
                        TopBarView.DrawCaption(Frame, layout, settings, freeEdge);
                    }
                }
                else
                {
                    Painter.Alpha = p * row;
                    TopBarView.DrawCaption(Frame, layout, settings);
                }
            }

            if (lanesShown > 0.001f)
            {
                Painter.Alpha = lanesShown;
                GUI.matrix = saved * Matrix4x4.Translate(layout.PanelOffset(lanesShown));
                LaneView.Draw(Frame, layout, settings, _laneScene.Rendered);
            }
        }
        finally
        {
            GUI.matrix = saved;
            Painter.Alpha = 1f;
        }

        SettingsPointer.Draw(layout, settings, freed); // 设置窗口悬停一项设置时，描出它改的是后方哪一块
    }

    private static void Black(Rect r)
    {
        if (r.width > 0 && r.height > 0)
        {
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, false, 0f, Color.black, 0f, 0f);
        }
    }
}
