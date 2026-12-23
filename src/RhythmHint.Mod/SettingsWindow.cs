using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 独立的设置窗口（默认按 F8 打开 / 关闭，UMM 页面里也有按钮）。2026-12-09 整体重做（2.0.0，用户：原来太平、找不到想要的，要完全重新设计）：
/// 首页是搜索框、「遇到问题」和六块大小不一的彩色拼板（拼板上直接放最常用的开关），点拼板进这一类的详情页；
/// 每一类一种颜色，详情页按两列等高的卡片排，不常用的收进「更多设置」。窗口后方就是实时画面：窗口里不再画后方已经看得到的预览，
/// 悬停一项设置时在后方描出它改的是哪一块（<see cref="SettingsPointer"/>）。升级到 2.0.0 后第一次打开时先走设置向导（SettingsWindow.Wizard.cs）。
/// 窗口放在提示面板以外区域的正中，面板换边时自动让开（玩家拖过就不再自动挪）。开着时演示照常播放，改什么都立刻看得到；关窗口时保存。
/// </summary>
internal sealed partial class SettingsWindow
{
    private const int WindowId = 0x52484D57; // "RHMW"
    // 窗口大小（1080p 设计尺寸）：2026-12-14 外观升级先做成占满面板以外的画面（最大 1464 × 936），用户在游戏里看过后说太大，
    // 缩回接近 2.0.0 的 1080 × 800；标题栏里多了八个标签页，宽一些。放不下时缩到屏幕以内
    private const float WindowWidth = 1180;
    private const float WindowHeight = 820;
    private const float HeaderHeight = 64;
    private const float Corner = 22;

    /// <summary>交流 QQ 群（关于一栏）。编辑器的关于页也写着它，tests/about.test.cjs 核对两边一致。</summary>
    private const string QqGroup = "1136407588";

    private static readonly Category[] Categories =
        { Category.Look, Category.Keys, Category.Rules, Category.Custom, Category.Replay, Category.Calib, Category.General };

    private readonly Ui _ui = new();
    private readonly KeyPicker _keyPicker = new();
    private readonly HotkeyPicker _hotkeyPicker = new();
    private Rect _rect = new(0, 0, WindowWidth, WindowHeight);
    private bool _placed;
    private bool _userMoved;
    private View _view = View.Home;
    private Category _category = Category.Look;
    private bool _pageChanged = true;
    private bool _scrollPending; // 刚从搜索、遇到问题跳过来：画完这一页后滚到要闪的那一行
    private string? _tip;        // 从「遇到问题」跳过来时详情页顶上的一句建议
    private readonly WindowMotion _windowMotion = Motion.SettingsWindow();
    private float _open => _windowMotion.Opacity;
    private Vector2 _releasedAt;
    private DragVelocity _moveX;
    private DragVelocity _moveY;
    private bool _draggingWindow;
    private (string Level, string Run)? _watchSelection;
    private string _slowLogged = string.Empty; // 已经记过「一帧太慢」的页，同一页只记一次
    private int _prewarmed;      // 后台预排、预画到第几步（首页、各类详情页、向导各步），做完以后不再做
    private int _prewarmLaidOut = -1; // 这一帧的布局事件里排好了第几步，等同一帧的绘制事件画它
    private long _prewarmTicks;

    // 打开后一段时间里记下慢帧（2026-12-14 用户：第一次打开 F8 非常卡，是间歇性的卡顿）
    private const float HitchWatchSeconds = 15f;
    private const float HitchMs = 50f;
    private const int HitchLines = 40;
    private float _openedAt = -1f;
    private int _hitchLogged;
    private int _gcSeen;
    private bool _everOpened;
    private bool _autoOpened;
    private int _slideDir;       // 换标签页时内容从哪边滑进来：往右边的标签页为 1，往左为 -1，同一页（或从别处进来）为 0（位置固定）

    private enum View
    {
        Home,
        Detail,
    }

    /// <summary>设置的分类：首页一块拼板、详情页一页。</summary>
    private enum Category
    {
        Look,
        Keys,
        Rules,
        Custom,
        Replay,
        Calib,
        General,
    }

    public bool Visible { get; private set; }

    /// <summary>正拖着窗口里的一条滑条。</summary>
    public bool Dragging => Visible && _ui.Dragging;

    /// <summary>要不要画：开着，或者正在淡出。</summary>
    public bool NeedsDraw => Visible || _windowMotion.Drawing;

    /// <summary>窗口开着、在显示这一类（或向导的外观、提示两步）：演示里出示例判定，让玩家看到判定提示的样子。</summary>
    public bool OnLookPage => Visible && (_wizard >= 0 ? _wizard is 1 or 2 : _view == View.Detail && _category == Category.Look);

    /// <summary>窗口在屏幕上的位置（像素，左上角为原点）；没显示时为 null。给 InputShield 挡住这块区域的鼠标用。</summary>
    public Rect? ScreenRect
    {
        get
        {
            if ((!Visible && _open < 0.06f) || !_placed)
            {
                return null;
            }

            var scale = ScreenScale;
            return new Rect(_rect.x * scale, _rect.y * scale, _rect.width * scale, _rect.height * scale);
        }
    }

    public void Toggle(bool prepareOnly = false)
    {
        if (Visible)
        {
            if (!prepareOnly) Close();
            return;
        }

        WindowSkin.Rewarm();
        _keyPicker.ResetSelection(); // 手区、键位按这一关的键数重新选
        if (prepareOnly) return; // 启动预排只准备字体和键位，不改可见性、不挡输入、不写设置
        Visible = true;
        GameInputBlock.Capturing = true; // 在第一次绘制之前就挡住输入
        _watchSelection = null;
        if (FrameLog.Enabled)
        {
            _openedAt = Time.unscaledTime;
            _gcSeen = GC.CollectionCount(0);
            if (!_everOpened)
            {
                _everOpened = true;
                Main.Mod.Logger.Log($"设置窗口：第一次打开（后台预排、预画{(_prewarmed >= PrewarmSteps ? "已做完" : $"做到第 {_prewarmed} / {PrewarmSteps} 步")}）");
            }
        }

        if (Main.Settings.GuideVersion < GuideRevision && _wizard < 0)
        {
            StartWizard(); // 升级后第一次打开：先走设置向导
        }
    }

    public void Close()
    {
        if (!Visible)
        {
            return;
        }

        Visible = false;
        if (_wizard >= 0)
        {
            MarkGuideSeen();
        }

        // 输入和保存立即结束。画面留在原页，直到最后一个可见帧，期间按 F8 可以直接反向。
        ResetInput();
        _confirmReset = false;
        _replayConfirm = string.Empty;
        if (!_windowMotion.Drawing)
        {
            FinishHide();
        }

        Main.Settings.Save(Main.Mod);
    }

    /// <summary>
    /// 按 Esc（2026-12-16 用户：F8 窗口按 Esc 也能关闭），一层一层往回退：正在录键、光标在搜索框里时 Esc 另有用途（取消、清空），不关窗口；
    /// 「删除」「恢复本页默认值」点了一次在等确认时先取消；其余关掉窗口。这一下不交给游戏，否则会同时暂停。
    /// </summary>
    internal void Escape()
    {
        if (!Visible || RecordingKey || _searchFocused || (_replayQueryFocused && _view == View.Detail && _category == Category.Replay))
        {
            return;
        }

        GameInputBlock.TakeEscape();
        var confirming = (_confirmReset && Time.unscaledTime < _confirmUntil) || (_replayConfirm.Length > 0 && Time.unscaledTime < _replayConfirmUntil);
        if (confirming)
        {
            _confirmReset = false;
            _replayConfirm = string.Empty;
            return;
        }

        Close();
    }

    private void FinishHide()
    {
        _wizard = -1;
        _plainOpen = false;
        _flyCategory = null;
        _heroTitle = null;
        Array.Clear(_zoneTitles, 0, _zoneTitles.Length);
        ResetReplaySelection();
        if (_watchSelection is { } picked)
        {
            (_replayLevel, _replayRun) = picked;
            _watchSelection = null;
        }
    }

    /// <summary>正在录键（键位、打开设置、观看回放、打开编辑器的快捷键）：这时按下的键是要录的键，打开设置的快捷键不关窗口。</summary>
    internal bool RecordingKey => Visible && (_keyPicker.Recording || _hotkeyPicker.Recording || RecordingReplayKey || RecordingEditorKey);

    /// <summary>
    /// 关窗口时复位输入相关的状态：录键、键位选择、给游戏挡的按键、后方描出的部件、键盘焦点。
    /// 漏掉 Capturing 的话游戏会一直收不到按键（2026-12-14 验收）。
    /// </summary>
    private void ResetInput()
    {
        CancelPointer();
        _keyPicker.Close();
        _hotkeyPicker.Close();
        _recordingReplayKey = false;
        _recordingEditorKey = false;
        GameInputBlock.Capturing = false;
        SettingsPointer.Target = OverlayPart.None;
        _focusSearch = false;
        if (_searchFocused || _replayQueryFocused)
        {
            GUIUtility.keyboardControl = 0;
            _searchFocused = _replayQueryFocused = false;
        }
    }

    internal void CancelPointer()
    {
        _ui.ReleasePointer();
        if (!_draggingWindow) return;
        _draggingWindow = false;
        Motion.Set("win:x", _releasedAt.x);
        Motion.Set("win:y", _releasedAt.y);
    }

    /// <summary>
    /// 出错时收尾（窗口画到一半出错、叠加层整体停用）：立刻关掉窗口（不播关闭动画），复位和 <see cref="Close"/> 一样的输入状态，再保存一次设置。
    /// 保存失败只记日志：这里已经在处理别的错误，不再往外抛。
    /// </summary>
    internal void Abort()
    {
        _ui.Unwind();
        Alpha = 1;
        Visible = false;
        _windowMotion.Snap(false);
        FinishHide();
        ResetInput();
        try
        {
            Main.Settings.Save(Main.Mod);
        }
        catch (Exception ex)
        {
            Main.Mod.Logger.Warning($"设置窗口出错后保存设置失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 升级到 2.0.0 后（向导没走过）在关卡外自动打开一次（2026-12-08 用户：新版本之后第一次打开游戏的玩家都主动弹出设置，一页一页设置好）。
    /// 进游戏几秒、不在关卡里时才弹，免得盖住载入画面；这次运行只弹一次。
    /// </summary>
    public void AutoOpen(bool inLevel)
    {
        // 引导动画要播时等它（它放完自己打开向导）；进游戏半分钟还没播起来就不等了
        var introPending = Intro.Active || (Main.Settings.IntroVersion < Intro.IntroRevision && Time.unscaledTime < 30f);
        if (_autoOpened || Visible || inLevel || introPending || Time.unscaledTime < 4f || Main.Settings.GuideVersion >= GuideRevision)
        {
            return;
        }

        _autoOpened = true;
        Toggle();
    }

    public void Draw(Overlay overlay, bool preparing = false)
    {
        Ensure();
        _windowMotion.Advance(Visible);
        if (!preparing && !NeedsDraw)
        {
            FinishHide();
            return;
        }

        var scale = ScreenScale;
        Place(overlay, scale);
        var saved = GUI.matrix;

        // 从窗口中心展开，关掉时原路缩回。引导动画收尾打开时只淡入（标志从动画里飞过来，正好落在标题栏的标志上，
        // 窗口再放大、上浮就对不上了，2026-12-14 用户：飞回去的那一下没对准）
        var motion = _plainOpen || Motion.Reduced ? 1 : _windowMotion.Position;
        var grow = Mathf.LerpUnclamped(0.90f, 1f, motion);
        // Unity 把文字框对齐到设备像素后再换算回窗口坐标。比例每帧微变，会让整页文字不断重新排版。
        grow = WindowMotion.AlignCenteredZoom(grow, Mathf.Max(_rect.width, _rect.height) * scale);
        var pivot = new Vector3(_rect.center.x, _rect.center.y, 0);
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1))
            * Matrix4x4.Translate(pivot)
            * Matrix4x4.Scale(new Vector3(grow, grow, 1))
            * Matrix4x4.Translate(-pivot);
        // 不画投影（2026-12-14 用户：不要加阴影，窗口底下那一圈暗影难看）
        _drawing = overlay;
        _windowFunction ??= _ => Contents(_drawing!); // 委托只建一次（原来每次画都新建一个带闭包的委托，2026-12-14 验收）
        var input = Event.current.rawType;
        if (input == EventType.MouseDown && Visible)
        {
            _moveX.Begin(_rect.x, Time.realtimeSinceStartup);
            _moveY.Begin(_rect.y, Time.realtimeSinceStartup);
        }

        try
        {
            // Unity 会在 OnGUI 返回后回调窗口。预加载只在屏幕外注册一个空窗口，不参与输入或保存。
            var bounds = preparing ? new Rect(-100, -100, 1, 1) : _rect;
            var moved = GUI.Window(WindowId, bounds, _windowFunction, GUIContent.none, GUIStyle.none);
            if (preparing) return;
            if (Visible && moved.position != _rect.position)
            {
                _userMoved = true;
                _draggingWindow = true;
                _releasedAt = _rect.position = ClampToScreen(moved.position, scale);
                _moveX.Sample(_rect.x, Time.realtimeSinceStartup);
                _moveY.Sample(_rect.y, Time.realtimeSinceStartup);
            }

            if (_draggingWindow && (input == EventType.MouseUp || !Visible || GUIUtility.hotControl == 0))
            {
                _draggingWindow = false;
                // 投放位置仍是鼠标松开的地方。只交接可见的短段速度，避免甩出屏幕。
                var now = Time.realtimeSinceStartup;
                Motion.Set("win:x", _rect.x, Motion.Move(_moveX.Release(now, 620)));
                Motion.Set("win:y", _rect.y, Motion.Move(_moveY.Release(now, 620)));
            }
        }
        finally
        {
            GUI.matrix = saved;
        }

        // 每帧告诉叠加层：后方要描出哪一块、游戏要不要收按键
        if (Event.current.type == EventType.Repaint)
        {
            // 拖滑条看效果时不描边、不着色（Solo）。鼠标停在哪一行就描哪一块；没停在设置上时，向导的这一步常亮描着它在调的那一块
            var steady = WizardPoint();
            SettingsPointer.Target = !Visible || _ui.Solo > 0 ? OverlayPart.None : _ui.Pointed != OverlayPart.None ? _ui.Pointed : steady;
            SettingsPointer.Steady = steady != OverlayPart.None;
            SettingsPointer.Color = _ui.Hue;
            if (FrameLog.Enabled) WatchHitches();
        }

        // 窗口开着就挡住游戏的输入（2026-12-13 用户：在设置界面操作时屏蔽游戏操作）：原来只在搜索框打字、录键时挡，
        // 点窗口里的按钮、按方向键时游戏照样收到，菜单里星球会转、关卡里会判定
        GameInputBlock.Capturing = Visible || Intro.Blocking;
    }

    /// <summary>后台预排、预画的步数：首页、各类详情页、向导的每一步。</summary>
    private static int PrewarmSteps => 1 + Categories.Length + WizardSteps;

    /// <summary>后台预排已经做完（或出错放弃）：进游戏时的加载提示（<see cref="StartupToast"/>）等它。打开过窗口也算做完。</summary>
    public bool Prewarmed => _prewarmed >= PrewarmSteps || Visible;

    /// <summary>
    /// 窗口还没打开时，每帧在后台把一页（首页、各类详情页、向导的每一步）排版、再画一遍：和真正打开时同一套代码、同样的缩放。
    /// 排版（布局事件）提前算好字形、字的宽高（2026-11-19 用户：第一次点进选项卡还是会卡）；同一帧的绘制事件再真正画一遍
    /// （2026-12-14 用户：第一次打开 F8 非常卡，间歇性的；预加载时尽量把能加载的都加载好）：原来只排版不画，第一次真正画时
    /// 圆角形状的着色器、每段字的网格、插图都要现做（2026-12-13 日志：第一次打开首页绘制 244 毫秒）。
    /// 画进一张临时贴图、透明度为 0（窗口没打开时 <see cref="WindowSkin.Alpha"/> 是 0），屏幕上看不到；不改玩家的设置。
    /// </summary>
    public void Prewarm(Overlay overlay)
    {
        var total = PrewarmSteps;
        var type = Event.current.type;
        if (_prewarmed >= total || Visible || (type != EventType.Layout && type != EventType.Repaint))
        {
            return;
        }

        if (type == EventType.Repaint && _prewarmLaidOut != _prewarmed)
        {
            return; // 这一步这一帧还没排版：等下一帧的布局事件
        }

        Ensure();
        var started = Stopwatch.GetTimestamp();
        var scale = ScreenScale;
        var saved = (_view, _category, _pageChanged, _wizard, GUI.matrix);
        var savedPainter = Painter.Alpha;
        var savedTarget = RenderTexture.active;
        RenderTexture? target = null;
        if (!_placed)
        {
            _rect.width = Mathf.Min(WindowWidth, (Screen.width / scale) - 16);
            _rect.height = Mathf.Min(WindowHeight, (Screen.height / scale) - 16);
        }

        if (type == EventType.Repaint)
        {
            target = RenderTexture.GetTemporary(Math.Max(1, Screen.width), Math.Max(1, Screen.height), 0);
            RenderTexture.active = target;
            Painter.Alpha = 0; // 难度图标这类按 Painter.Alpha 画的也看不见
        }

        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
        GUI.BeginGroup(new Rect(0, 0, _rect.width, _rect.height));
        try
        {
            var step = _prewarmed;
            _view = step == 0 ? View.Home : View.Detail;
            _category = step >= 1 && step <= Categories.Length ? Categories[step - 1] : Category.Look;
            _wizard = step > Categories.Length ? step - Categories.Length - 1 : -1;
            _pageChanged = true;
            if (step == 0 && !_placed)
            {
                if (type == EventType.Layout)
                {
                    WarmTitle();
                    Toggle(prepareOnly: true);
                }
                var bounds = _rect;
                try { Draw(overlay, preparing: true); }
                finally
                {
                    _rect = bounds;
                    _placed = false;
                }
            }
            DrawContents(overlay);
            // 预排时控件不可交互，搜索栏走的是普通标签。另预画真正的文本输入控件，
            // 避免第一次按 F8 才初始化输入样式和 Unity 的文本编辑器。
            if (type == EventType.Repaint && step == 0 && GameInputBlock.Ready)
            {
                var enabled = GUI.enabled;
                var interactive = _ui.Interactive;
                try
                {
                    GUI.enabled = false;
                    _ui.Interactive = true;
                    _ui.TextField("RhythmHintWarmSearch", new Rect(0, 0, 240, 26), string.Empty, 14, out _);
                }
                finally
                {
                    _ui.Interactive = interactive;
                    GUI.enabled = enabled;
                }
            }
            if (type == EventType.Layout)
            {
                _prewarmLaidOut = step;
            }
            else
            {
                _prewarmed++;
#if RHYTHMHINT_DEV
                if (_prewarmed == total) AutoShot.ReportPrewarm("settings", true);
#endif
            }
        }
        catch (Exception ex) when (ex is not ExitGUIException)
        {
            // 只是提速：出错就不再预排，打开窗口时照常现排
            _ui.Unwind();
            _prewarmed = total;
#if RHYTHMHINT_DEV
            AutoShot.ReportPrewarm("settings", false);
#endif
            Main.Mod.Logger.Warning($"设置窗口后台预排失败，打开时再排：{ex.Message}");
            Main.Mod.Logger.LogException(ex);
        }
        finally
        {
            GUI.EndGroup();
            (_view, _category, _pageChanged, _wizard, GUI.matrix) = saved;
            Alpha = 1;
            Painter.Alpha = savedPainter;
            if (target != null)
            {
                RenderTexture.active = savedTarget;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        _prewarmTicks += Stopwatch.GetTimestamp() - started;
        if (_prewarmed == total && type == EventType.Repaint)
        {
            // 预排把每一页、向导每一步都画过一遍，标签页下划线停在最后一页、色晕是向导的颜色：清掉，第一次打开时直接在总览上，
            // 不从「通用」滑回来、不从向导的颜色渐变过来（2026-12-14 验收）。打歌面板、回放界面的动画值正在用，留着
            Motion.ForgetAllExcept("panel:", "replay:", "intro:");
            Main.Mod.Logger.Log($"设置窗口：后台预排、预画完首页、{Categories.Length} 类详情页和 {WizardSteps} 步向导，共用了 {_prewarmTicks * 1000 / Stopwatch.Frequency} 毫秒");
        }
    }

    /// <summary>
    /// 打开窗口后 <see cref="HitchWatchSeconds"/> 秒内，一帧超过 <see cref="HitchMs"/> 毫秒就记一条（最多 <see cref="HitchLines"/> 条）：
    /// 打开后第几秒、在哪一页、这期间有没有垃圾回收（间歇性的卡顿多半是它或第一次画某样东西）。每帧在绘制事件里调用。
    /// </summary>
    private void WatchHitches()
    {
        if (_openedAt < 0 || !Visible)
        {
            return;
        }

        var since = Time.unscaledTime - _openedAt;
        if (since > HitchWatchSeconds || _hitchLogged >= HitchLines)
        {
            _openedAt = -1f;
            return;
        }

        var ms = Time.unscaledDeltaTime * 1000f;
        var gc = GC.CollectionCount(0);
        if (ms > HitchMs && since > 0.05f)
        {
            _hitchLogged++;
            Main.Mod.Logger.Log($"设置窗口：打开后 {since:0.00} 秒一帧 {ms:F0} 毫秒（{_view} {_category} 页，向导第 {_wizard} 步"
                + $"{(gc > _gcSeen ? $"，这期间垃圾回收 {gc - _gcSeen} 次" : string.Empty)}，托管堆 {GC.GetTotalMemory(false) / 1048576} MB）");
        }

        _gcSeen = gc;
    }

    /// <summary>
    /// 窗口该放的位置（1080p 设计尺寸）：提示面板、太鼓条以外那块区域的正中。面板显示时（关卡里，或者设置窗口开着播放演示）才让开；
    /// 面板在中间时窗口放屏幕正中（两边都放不下，盖在面板上）；太鼓条那一边再让出演示说明的一行（2026-12-14 用户截图：窗口上沿压住了演示说明）。
    /// </summary>
    private (Vector2 Size, Rect Free) Planned(Overlay overlay, float scale)
    {
        var s = Main.Settings;
        var screenW = Screen.width / scale;
        var screenH = Screen.height / scale;
        var panels = s.ShowPreview || overlay.Current.Snapshot != null;
        var layout = new OverlayLayout(s, overlay.Frame.Keys);
        var (left, right) = layout.SideMargins(panels && s.ShowLanes ? layout.PanelWidth / scale : 0);
        var top = panels ? (layout.TopHeight + layout.CaptionHeight) / scale : 0;
        var free = new Rect(left, s.TaikoAtBottom ? 0 : top, screenW - left - right, screenH - top);
        return (new Vector2(Mathf.Min(WindowWidth, screenW - 16), Mathf.Min(WindowHeight, screenH - 16)), free);
    }

    /// <summary>
    /// 标题栏里标志的位置（1080p 设计尺寸）：窗口已经摆好时按它现在的位置，还没打开时按打开后会放的位置。
    /// 引导动画收尾时标志飞到这里，窗口在那里打开，标志正好接上。
    /// </summary>
    private bool _plainOpen; // 这次打开只淡入（引导动画收尾）

    public Rect PlannedLogo()
    {
        var at = _rect.position;
        if ((!_placed || (!Visible && !_userMoved)) && Main.Overlay is { } overlay)
        {
            var (size, free) = Planned(overlay, ScreenScale);
            at = InsideScreen(new Vector2(free.x + ((free.width - size.x) / 2), free.y + ((free.height - size.y) / 2)), ScreenScale, size);
        }

        return new Rect(at.x + 28, at.y + 21, 24, 22);
    }

    /// <summary>引导动画收尾时调用：打开窗口；第一次的引导接着走设置向导，从通用页重播的回到通用页。</summary>
    public void AfterIntro(bool replay)
    {
        if (!Visible)
        {
            _plainOpen = true;
            Toggle(); // 向导没走过时 Toggle 自己开始向导
        }

        if (_wizard >= 0)
        {
            return;
        }

        if (replay)
        {
            Open(Category.General, null, "intro");
        }
        else if (Main.Settings.GuideVersion < GuideRevision)
        {
            StartWizard();
        }

        // 向导已经走过（引导动画开始前按了打开设置、或者自动弹出的向导先走完了）：不再走第二遍，停在总览（2026-12-14 验收）
    }

    /// <summary>
    /// 窗口放在提示面板以外区域的正中（2026-11-18 用户：原来贴右边压着面板）；面板换边、开关时平滑挪过去。玩家拖过以后只保证不出屏幕。
    /// 空余区域比窗口窄（4:3、5:4 屏幕，或者面板很宽）时，整个窗口仍留在屏幕里，盖住一部分面板（原来按空余区域居中，右侧伸出屏幕，2026-12-14 验收）。
    /// </summary>
    private void Place(Overlay overlay, float scale)
    {
        var (size, free) = Planned(overlay, scale);
        if (!_placed || _userMoved || GUIUtility.hotControl != 0)
        {
            _rect.size = !_placed ? size : _rect.size;
        }
        else
        {
            _rect.width = Motion.Animate("win:w", size.x, Motion.Panel);
            _rect.height = Motion.Animate("win:h", size.y, Motion.Panel);
        }

        if (!_placed)
        {
            Motion.Set("win:w", size.x);
            Motion.Set("win:h", size.y);
        }

        var target = InsideScreen(new Vector2(free.x + ((free.width - _rect.width) / 2), free.y + ((free.height - _rect.height) / 2)), scale, _rect.size);
        if (!_placed)
        {
            _placed = true;
            _rect.position = target;
            Motion.Set("win:x", target.x);
            Motion.Set("win:y", target.y);
        }
        else if (!_userMoved)
        {
            // 按住控件（拖滑块）时先不挪：拖「面板缩放」时面板变宽、窗口跟着居中，会把滑块从鼠标底下带走。松手后再平滑挪过去
            if (GUIUtility.hotControl == 0)
            {
                _rect.x = Motion.Animate("win:x", target.x, Motion.Panel);
                _rect.y = Motion.Animate("win:y", target.y, Motion.Panel);
            }
        }
        else
        {
            _releasedAt = ClampToScreen(_releasedAt, scale);
            _rect.position = _draggingWindow || Motion.Reduced ? _releasedAt : ClampToScreen(new Vector2(
                Motion.Animate("win:x", _releasedAt.x, Motion.Feedback),
                Motion.Animate("win:y", _releasedAt.y, Motion.Feedback)), scale);
        }
    }

    /// <summary>自动摆放时整个窗口都在屏幕里（四边留 8）：放不下的那一边贴着屏幕边。</summary>
    private static Vector2 InsideScreen(Vector2 p, float scale, Vector2 size)
    {
        var screenW = Screen.width / scale;
        var screenH = Screen.height / scale;
        return new Vector2(Mathf.Clamp(p.x, 8, Mathf.Max(8, screenW - size.x - 8)), Mathf.Clamp(p.y, 8, Mathf.Max(8, screenH - size.y - 8)));
    }

    /// <summary>玩家拖过的窗口：至少留标题栏的一截在屏幕里，拖不丢。width 是窗口宽度（默认现在的宽度）。</summary>
    private Vector2 ClampToScreen(Vector2 p, float scale, float? width = null)
    {
        var screenW = Screen.width / scale;
        var screenH = Screen.height / scale;
        return new Vector2(Mathf.Clamp(p.x, 160 - (width ?? _rect.width), screenW - 160), Mathf.Clamp(p.y, 0, screenH - HeaderHeight));
    }

    private void Contents(Overlay overlay)
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Windows);
#endif
        // 固定坐标控件不依赖 GUILayout。预加载单独调用 DrawContents，仍会完成量字和预画。
        if (Event.current.type == EventType.Layout) return;
        if (!NeedsDraw)
        {
            // 空窗口也预备拖动区域的绘制，绝不接收鼠标事件。
            if (Event.current.type == EventType.Repaint) GUI.DragWindow(default);
            return;
        }
        var started = Stopwatch.GetTimestamp();
        try
        {
            DrawContents(overlay);
        }
        catch (Exception ex) when (ex is not ExitGUIException)
        {
            // 画到一半出错：收起还没关的裁剪组、关掉窗口（复位录键、挡键、后方描出的部件并保存，同 Close），
            // 只记一次日志，不让它每帧刷错误拖慢游戏（重新打开会再试一次）
            Abort();
            Main.Mod.Logger.Error($"设置窗口出错，已关闭（{_view} {_category} 页，向导第 {_wizard} 步）：{ex.Message}");
            Main.Mod.Logger.LogException(ex);
        }
        finally
        {
            Dim = 1; // 拖滑条时整窗淡出，别的界面不跟着淡
        }

        // 一次事件超过 100 毫秒就记下来是哪一页、哪种事件（打开时字体、图标首次载入会慢一点；每页只记一次）
        var ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        if (ms <= 100)
        {
            return; // 不慢就不拼名字：原来每个界面事件都拼一个字符串，窗口开着时每帧都在产生垃圾
        }

        var key = _view + ":" + _category + ":" + _wizard + ":" + Event.current.type;
        if (!_slowLogged.Contains("|" + key + "|"))
        {
            _slowLogged += "|" + key + "|";
            Main.Mod.Logger.Warning($"设置窗口：{key} 用了 {ms:F0} 毫秒");
        }
    }

    private void DrawContents(Overlay overlay)
    {
        _ui.BeginFrame();
        var s = Main.Settings;
        Alpha = Motion.SurfaceAlpha(_open);
        var whole = new Rect(0, 0, _rect.width, _rect.height);
        _ui.Interactive = Visible;
        _ui.Clip = whole;
        _ui.Scope = string.Empty;
        _ui.Hue = Accent;
        var (hue, hue2) = PageHues();
        Wash(whole, EaseColor("win:hue", hue), EaseColor("win:hue2", hue2), Corner);
        Alpha = _open;
        SearchKeys();
        ReplayKeys();
        Header(s, overlay, whole.width);
        var body = new Rect(0, HeaderHeight, whole.width, whole.height - HeaderHeight);
        if (_wizard >= 0)
        {
            Wizard(s, overlay, body);
        }
        else if (_view == View.Home || Searching)
        {
            Home(s, overlay, body);
        }
        else
        {
            Detail(s, overlay, body);
        }

        DrawFly();
        _ui.DrawKeyTip(whole);
        Stroke(whole, With(Color.white, 0.07f), 1, Corner);
        if (Visible)
        {
            var before = GUIUtility.hotControl;
            GUI.DragWindow(new Rect(0, 0, whole.width, HeaderHeight));
            _ui.TrackNativePointer(before);
        }

        Alpha = 1;
    }

    // ---------- 标题栏 ----------

    /// <summary>
    /// 标题栏（2026-12-14 外观升级，用户看过示意页第二版后定：总览 + 顶栏标签页）：透明底，左边标志、名字、版本，
    /// 中间八个标签页（总览和七类，代替原来详情页顶上的胶囊和「全部设置」按钮），右边搜索框、新版本提示、返回游戏。设置向导在通用页「帮助」里。
    /// 向导进行时标签页换成八步的进度轨道。
    /// </summary>
    private void Header(Settings s, Overlay overlay, float width)
    {
        Logo(new Rect(28, 21, 24, 22));
        var name = Lang.T("全节奏提示");
        var nameW = Measure(name, 18, Face.Display, true).x;
        Label(new Rect(62, 0, nameW + 4, HeaderHeight), name, 18, Text, Face.Display, true);
        var x = 62 + nameW + 10;
        x += Ui.Chip(new Vector2(x, 20), Main.Mod.Info.Version, Face.Mono) + 22;

        // 右边：返回游戏、新版本、搜索框。设置向导不放在这里（2026-12-14 用户：设置向导放到通用里，给标签页腾出空间），
        // 在通用页「帮助」里重新运行，搜索「向导」也跳到那里。返回游戏上不写快捷键（同一天用户：界面上尽量不要显示快捷键），悬停半秒后提示
        var close = new Rect(width - 60, 14, 36, 36);
        _ui.KeyTip("close", close, Lang.T("返回游戏") + "  " + (s.SettingsHotkeyOff ? "Esc" : KeyBindings.Display(s.ActiveSettingsHotkey)));
        if (RoundButton("close", close, "close", Danger))
        {
            Close();
        }

        var right = UpdatePill(close.x - 12);
        if (_wizard >= 0)
        {
            WizardTrack(new Rect(x + 12, 10, right - x - 40, 44));
            return;
        }

        if (GameInputBlock.Ready)
        {
            // 搜索框：放得下时最宽 280，一般不窄于 200；标签页用最小的一档还放不下（英文）时，搜索框再让到 160，
            // 保证最后一个标签右边离搜索框还有 10（2026-12-14 截图验收：英文的「General」被搜索框盖住）
            var searchW = Mathf.Clamp(right - x - TabsWidth(14, 22) - 28, 200, 280);
            var smallest = TabsWidth(SmallestTabs.Size, SmallestTabs.Pad);
            if (right - x - searchW - 16 - 10 < smallest)
            {
                searchW = Mathf.Max(160, right - x - 16 - 10 - smallest);
            }
            right = SearchField(new Rect(right - searchW, 12, searchW, 40)) - 16;
        }
        else
        {
            _searchFocused = false;
            _query = string.Empty;
        }

        // 标签页总览和分类页都显示（2026-12-14 用户先说总览上太挤、只在分类页显示，看过以后又让加回来，同时把设置向导挪进通用页腾出位置）
        Tabs(new Rect(x, 8, right - x - 10, 48));
    }

    private static readonly (int Size, float Pad) SmallestTabs = (11, 6f);

    /// <summary>标签页的总宽：字号 size、每个标签左右留白 pad，分类标签前面多一个颜色圆点。</summary>
    private static float TabsWidth(int size, float pad)
    {
        var w = Measure(Lang.T("总览"), size, Face.Body, true).x + pad;
        foreach (var c in Categories)
        {
            w += Measure(Info(c).Title, size, Face.Body, true).x + pad + 12;
        }

        return w;
    }

    /// <summary>八个标签页：当前这一页白色粗体，下面一道带光的下划线（弹簧滑过去，颜色跟着这一类）；放不下时缩小字号、收紧留白。</summary>
    private void Tabs(Rect room)
    {
        // 粗体正文只有 11、13、14、15 几档（12 会归到 13），所以最小一档用 11 号、留白收到 6
        var (size, pad) = TabsWidth(14, 22) <= room.width ? (14, 22f) : TabsWidth(13, 14) <= room.width ? (13, 14f)
            : TabsWidth(13, 8) <= room.width ? (13, 8f) : (SmallestTabs.Size, SmallestTabs.Pad);
        var current = _view == View.Home || Searching ? 0 : Array.IndexOf(Categories, _category) + 1;
        var x = room.x;
        var selected = Rect.zero;
        for (var i = 0; i <= Categories.Length; i++)
        {
            var title = i == 0 ? Lang.T("总览") : Info(Categories[i - 1]).Title;
            var dot = i > 0 ? 12f : 0f;
            var tw = Measure(title, size, Face.Body, true).x;
            var r = new Rect(x, room.y, tw + pad + dot, room.height);
            x = r.xMax;
            if (_ui.Click(r) && (i != current || Searching))
            {
                if (i == 0)
                {
                    GoHome();
                    _query = string.Empty;
                }
                else
                {
                    Open(Categories[i - 1], null);
                }
            }

            var hover = _ui.Hover(TabKeys[i], r);
            var on = Motion.Animate(TabOnKeys[i], i == current ? 1 : 0, Motion.Feedback);
            if (i == current)
            {
                selected = r;
            }

            var tx = r.x + (pad / 2);
            if (i > 0)
            {
                Circle(new Vector2(tx + 3, r.center.y), 3, With(Info(Categories[i - 1]).Color, 0.75f + (0.25f * on)));
                tx += dot;
            }

            Label(new Rect(tx, r.y, tw + 4, r.height), title, size, Mix(Mix(Text3, Text2, hover), Text, on), bold: true);
        }

        if (selected.width > 0)
        {
            var track = new Rect(selected.x + (pad / 2), room.yMax - 7, selected.width - pad, 3);
            var line = Motion.Selection(track, "tab:head", "tab:tail", "tab:w");
            Glow(new Rect(line.x - 8, line.y - 8, line.width + 16, 19), With(_ui.Hue, 0.55f));
            Fill(line, _ui.Hue, 1.5f);
        }
    }

    // 八个标签页的悬停、选中动画的键（预先拼好，免得每个界面事件拼一次字符串）
    private static readonly string[] TabKeys = { "tab0", "tab1", "tab2", "tab3", "tab4", "tab5", "tab6", "tab7" };
    private static readonly string[] TabOnKeys = { "tab:on0", "tab:on1", "tab:on2", "tab:on3", "tab:on4", "tab:on5", "tab:on6", "tab:on7" };

    /// <summary>这一页的两团色晕：总览橙和蓝，向导橙和玫红，各类是自己的颜色加一种搭配色。</summary>
    private (Color Hue, Color Hue2) PageHues() =>
        _wizard >= 0 ? (Accent, Rose) : _view == View.Home || Searching ? (Accent, Blue) : (Info(_category).Color, Info2(_category));

    private static Color Info2(Category c) => c switch
    {
        Category.Keys => Purple,
        Category.Rules => Blue,
        Category.Custom => Teal,
        Category.Replay => Accent,
        Category.Calib => Blue,
        Category.General => Purple,
        _ => Rose,
    };

    /// <summary>颜色按通道缓动（换标签页时色晕 0.5 秒渐变过去）。</summary>
    private static readonly Dictionary<string, string[]> ColorKeys = new();

    /// <summary>颜色按三个通道各自缓动；三个通道的动画名按 id 拼一次（原来每帧拼三次，2026-12-14 验收）。</summary>
    private static Color EaseColor(string id, Color target)
    {
        if (!ColorKeys.TryGetValue(id, out var k))
        {
            k = new[] { id + ":r", id + ":g", id + ":b" };
            ColorKeys[id] = k;
        }

        return new Color(Motion.Animate(k[0], target.r, Motion.Page), Motion.Animate(k[1], target.g, Motion.Page), Motion.Animate(k[2], target.b, Motion.Page), 1);
    }

    private Overlay? _drawing; // 这一次画窗口用的 Overlay（给只建一次的窗口委托用）
    private GUI.WindowFunction? _windowFunction;

    /// <summary>各类详情页、向导每一步的 Scope 和滚动区名字：预先拼好（原来每帧拼）。</summary>
    private static readonly Dictionary<Category, (string Scope, string Scroll)> DetailNames = new();
    private static readonly Dictionary<int, (string Scope, string Scroll)> WizardNames = new();

    private static (string Scope, string Scroll) DetailName(Category c)
    {
        if (!DetailNames.TryGetValue(c, out var n))
        {
            n = (c + ":", "detail:" + c);
            DetailNames[c] = n;
        }

        return n;
    }

    private static (string Scope, string Scroll) WizardName(int step)
    {
        if (!WizardNames.TryGetValue(step, out var n))
        {
            n = ("wiz" + step + ":", "wiz" + step);
            WizardNames[step] = n;
        }

        return n;
    }

    /// <summary>当前标签页的序号：总览 0，各类 1–7。</summary>
    private int TabIndex() => _view == View.Home ? 0 : Array.IndexOf(Categories, _category) + 1;

    /// <summary>有新版本、正在下载、装好了：标题栏右边一颗黄色胶囊，点了进通用这一类。返回剩下的右边界。</summary>
    private float UpdatePill(float right)
    {
        var text = AutoUpdater.State switch
        {
            UpdateState.Installed => Lang.T("重启后更新到 {0}", AutoUpdater.Version),
            UpdateState.Downloading => Lang.T("正在下载新版本 {0}", AutoUpdater.Version),
            _ => UpdateNotice.Newer is { } newer ? Lang.T("有新版本 {0}", newer) : null,
        };
        if (text == null)
        {
            // 没有胶囊时也占着它的控件编号（同搜索框的清空按钮）：胶囊排在搜索框前面取编号，原来它一出现搜索框的编号就变了，
            // 正在打字时焦点跳走、后面打的字丢了（2026-12-14 验收）
            GUIUtility.GetControlID(FocusType.Passive);
            return right;
        }

        var w = Measure(text, 13, Face.Body, true).x + 46;
        var pill = new Rect(right - w, 17, w, 30);
        if (_ui.Click(pill))
        {
            Open(Category.General, null);
        }

        var hover = _ui.Hover("update", pill);
        var pulse = 0.5f + (0.5f * Mathf.Sin(Time.unscaledTime * 2.6f));
        Stroke(new Rect(pill.x - 3, pill.y - 3, pill.width + 6, pill.height + 6), With(Warn, 0.18f * pulse), 3, 18);
        Fill(pill, With(Warn, 0.14f + (0.08f * hover)), 15);
        Icon(new Vector2(pill.x + 18, pill.center.y), 16, "sparkle", Warn);
        Label(new Rect(pill.x + 32, pill.y, w - 36, pill.height), text, 13, Warn, bold: true);
        return pill.x - 8;
    }

    // ---------- 分类、跳转 ----------

    /// <summary>每一类的图标、名字、一句说明和颜色（拼板、详情页、搜索结果共用）。</summary>
    private static (string Icon, string Title, string Sub, Color Color) Info(Category c) => c switch
    {
        Category.Keys => ("keyboard", Lang.T("按键"), Lang.T("键数、键位、快捷键"), Blue),
        Category.Rules => ("hand", Lang.T("排键"), Lang.T("排法、节奏分界、惯用手"), Purple),
        Category.Custom => ("file", Lang.T("专属手序"), Lang.T("为一首歌定制并分享"), Ok),
        Category.Replay => ("play", Lang.T("回放"), Lang.T("回放库、自动保存与快捷键"), Gold),
        Category.Calib => ("target", Lang.T("校准"), Lang.T("画面偏移与演示预览"), Teal),
        Category.General => ("gear", Lang.T("通用"), Lang.T("语言、更新与关于"), Rose),
        _ => ("palette", Lang.T("显示"), Lang.T("音符、位置、显示内容与大小"), Accent),
    };

    /// <summary>
    /// 进某一类的详情页。从「遇到问题」来时带一句建议（顶上一条提示），flash 是要闪一下、滚过去的那几行。
    /// </summary>
    private void Open(Category c, string? tip, params string[] flash)
    {
        var to = Array.IndexOf(Categories, c) + 1;
        _slideDir = _wizard >= 0 || Searching ? 0 : Math.Sign(to - TabIndex());
        var fromHome = _view == View.Home && !Searching && tip == null && flash.Length == 0;
        BeginFly(c, fromHome && _zoneTitles[(int)c].HasValue);
        _pageChanged = fromHome || _category != c || tip != null || flash.Length > 0 || _pageChanged;
        _view = View.Detail;
        _category = c;
        _tip = tip;
        _ui.FlashIds.Clear();
        foreach (var id in flash)
        {
            _ui.FlashIds.Add(id);
        }

        _ui.FlashUntil = flash.Length > 0 ? Time.unscaledTime + 2.6f : 0;
        // 只在跳转时展开，闪烁提示期间也能立即收起。
        if (c == Category.Rules && _ui.Flashing("fingers4", "altMin4", "return4"))
        {
            _fourKeyOpen = true;
            _fourKeyCustom = _ui.Flashing("altMin4", "return4") || (Searching
                ? SearchForCustomFingers()
                : Array.IndexOf(FourKeyPresets, Main.Settings.FourKeyMask) < 0);
        }

        CancelPointer();
        _scrollPending = flash.Length > 0;
        _confirmReset = false;
        _keyPicker.Close();
        _hotkeyPicker.Close();
        _recordingReplayKey = false;
        _planOpen = false;
        _query = string.Empty; // 从搜索结果、遇到问题、标签页过来：下面换成这一类
        GUIUtility.keyboardControl = 0;
        Motion.Restart("page:in");
    }

    /// <summary>打开窗口并进回放页（从回放库打开的回放退出后，<see cref="ReplayController.AfterExit"/>）。</summary>
    public void OpenReplay()
    {
        if (!Visible)
        {
            Toggle();
        }

        if (_wizard < 0)
        {
            Open(Category.Replay, null);
        }
    }

    private void GoHome()
    {
        _slideDir = Searching ? 0 : -Math.Sign(TabIndex());
        BeginFly(_category, _view == View.Detail && !Searching && _heroTitle.HasValue);
        _view = View.Home;
        _tip = null;
        _confirmReset = false;
        _keyPicker.Close();
        _hotkeyPicker.Close();
        _recordingReplayKey = false;
        Motion.Restart("page:in");
    }

    /// <summary>强弱拍的档位名（首页拼板、搜索结果）。</summary>
    private static string AccentName(Settings s) => s.Accent switch
    {
        AccentStrength.Regular => Lang.T("中"),
        AccentStrength.High => Lang.T("高力度"),
        _ => Lang.T("关闭"),
    };

    /// <summary>强弱拍只有时间分组的 4K 用：旧排法、固定用 6K、8K 时不起作用。</summary>
    private static bool AccentApplies(Settings s) => s.ClassicStyle == null && (s.AutoKeyCount || s.KeyCount == Lanes.Count);

    /// <summary>
    /// 标题栏、排键页标题行写的强弱拍：开着且用得上时是「强弱拍 · 中」，否则为空。
    /// </summary>
    private static string AccentTag(Settings s) =>
        s.Accent == AccentStrength.Off || !AccentApplies(s) ? string.Empty
        : s.Accent == AccentStrength.Regular ? Lang.T("强弱拍：中") : Lang.T("强弱拍：高力度");

}
