using System;
using System.Collections.Generic;
using System.Globalization;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 回放的界面（第四版原型，以第一轮效果图 C 版为骨架，2026-12-09 用户定下）：顶部居中的回放标记，
/// 底部控制栏（偏差曲线进度条、播放键、时间、上一处 / 下一处失误、倍速档位、退出回放），右侧常驻卡片（这一下、整局偏差分布、统计），
/// 播完时的本局总结。只画在游戏画面里（提示面板让出去的部分不画）。按 1280×720 设计，按屏幕高度缩放。
/// IMGUI 画的界面游戏的 uGUI 看不见，底下垫透明挡板（同设置窗口），点控制栏不会点到游戏自己的按钮。
/// </summary>
internal sealed partial class ReplayHud : MonoBehaviour
{
    private static readonly Color Surface = new(18 / 255f, 19 / 255f, 23 / 255f, 0.95f); // 2026-12-14：0.86 时关卡里的字透过来，和卡片上的字叠在一起
    private static readonly Color Surface2 = new(26 / 255f, 28 / 255f, 33 / 255f, 0.96f);
    private static readonly Color Tint = new(1, 1, 1, 0.045f);
    private static readonly Color Tint2 = new(1, 1, 1, 0.08f);
    private static readonly Color Text1 = new(0.95f, 0.953f, 0.96f);
    private static readonly Color Text2 = new(0.667f, 0.69f, 0.73f);
    private static readonly Color Text3 = new(0.43f, 0.455f, 0.5f);
    private static readonly Color Accent = new(0.96f, 0.47f, 0.16f);
    private static readonly Color Accent2 = new(1f, 0.61f, 0.36f);

    // 回放这一类的颜色（2026-12-14 外观升级，同设置窗口的回放页、加载过渡）：播放键、主按钮、进度、开关的主色由橙换成金色；
    // 偏快、偏慢这类有含义的颜色不动（偏慢仍是橙色 Accent2）
    private static readonly Color Brand = WindowSkin.Gold;
    private static readonly Color Brand2 = new(0.97f, 0.83f, 0.47f);
    private static readonly Color BrandInk = WindowSkin.Ink;

    /// <summary>一行里几项之间的空隙（全角空格）。</summary>
    private const string Gap = "\u3000";

    private static bool _cardOpen = true;

    private static Message? _notice;

    private static float _noticeAt = -100;

    private InputShield? _barShield;
    private InputShield? _cardShield;
    private InputShield? _keysShield;
    private InputShield? _hintShield;
    private Rect? _hintRect;
    private float _hintSince = -1;
    internal bool WantsCursor { get; private set; }
    private Texture2D? _timeline;
    private ReplayRecording? _timelineFor;
    private int _timelineWidth;
    private float _lastActivity;
    private Vector3 _lastMouse;
    private readonly WindowMotion _controls = Motion.Sheet();
    private readonly WindowMotion _drawer = Motion.Sheet();
    private readonly WindowMotion _keyPanel = Motion.Sheet();
    private readonly WindowMotion _summary = Motion.Dialog();
    private readonly WindowMotion _hint = Motion.Notification();
    private readonly WindowMotion _notification = Motion.Notification();
    private float _shown => _controls.Opacity;
    private float CardPosition => Motion.Reduced ? (_drawer.Drawing ? 1 : 0) : Mathf.Clamp01(_drawer.Position);
    private bool _interactive;
    private bool _wasActive;
    private double _displayTime;
    private ReplayRecording? _displayRecording;
    private ReplayAnalysis? _displayAnalysis;
    private bool _displayPaused;
    private bool _displayEnded;
    private Rect _displayArea;
    private double? _hoverTime;
    private static bool _dragging;

    /// <summary>正在拖进度条（松开才跳过去）。</summary>
    internal static bool Dragging => _dragging;

    private float _s = 1;

    /// <summary>Tab：收起或展开右侧卡片。</summary>
    public static void ToggleCard() => _cardOpen = !_cardOpen;

    /// <summary>在游戏画面顶部显示一句说明（约 3 秒），同时写日志（例如按 F7 时为什么不能播放）。</summary>
    public static void Notice(Message message)
    {
        _notice = message;
        _noticeAt = Time.unscaledTime;
        Main.Mod.Logger.Log("回放：" + message);
    }

    /// <summary>
    /// 鼠标正停在死亡、通关画面的「观看这一局」按钮上：这时游戏的「按任意键重来」不算（点按钮的这一下鼠标也是游戏按键，
    /// 见 ReplayHooks.AnyValidInputPostfix）。
    /// </summary>
    internal static bool PointerOverButton { get; private set; }

    private void OnDestroy()
    {
        if (_timeline != null)
        {
            Destroy(_timeline);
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
            FrameLog.Slow("ReplayHud.Update", slow);
        }
    }

    private void UpdateBody()
    {
        var active = ReplayPlayer.Active && ReplayPlayer.Recording != null && ReplayPlayer.Analysis != null;
        var hint = !active && WantsHint();
        WatchReplayCamera(active);
        if (!active && !_wasActive && !hint && _hintSince < 0 && !_hint.Drawing &&
            _displayAnalysis == null && !_notification.Drawing && (_notice == null || Time.unscaledTime - _noticeAt >= 2.95f))
        {
            return;
        }

        if (hint) _hintShield ??= new InputShield(transform);
        if (active)
        {
            _barShield ??= new InputShield(transform);
            _cardShield ??= new InputShield(transform);
            if (Main.Settings.ShowReplayKeys) _keysShield ??= new InputShield(transform);
        }
        _hintSince = hint ? (_hintSince < 0 ? Time.unscaledTime : _hintSince) : -1;
        _hint.Advance(hint && Time.unscaledTime - _hintSince >= 0.35f);
        _notification.Advance(_notice != null && Time.unscaledTime - _noticeAt < 2.95f);
        if (!hint)
        {
            _hintRect = null;
        }

        _hintShield?.Cover(_hintRect);
        var mouse = Input.mousePosition;
        PointerOverButton = _hintRect is Rect r && r.Contains(new Vector2(mouse.x, Screen.height - mouse.y));
        if (active && !_wasActive)
        {
            _lastActivity = Time.unscaledTime;
        }

        _wasActive = active;
        if (!active)
        {
            _dragging = false;
            _hoverTime = null;
            _barShield?.Cover(null);
            _cardShield?.Cover(null);
            _keysShield?.Cover(null);
        }

        // Tab 只开关统计抽屉，不唤出控制栏。切场景时等加载幕布开始揭开再展示。
        if (active && (Input.mousePosition != _lastMouse || (Input.anyKeyDown && !Input.GetKeyDown(KeyCode.Tab))))
        {
            _lastMouse = Input.mousePosition;
            _lastActivity = Time.unscaledTime;
        }

        var ready = active && (!LoadingScreen.Active || LoadingScreen.Revealing || (_controls.Drawing && !LoadingScreen.Covered));
        var summary = ready && ReplayPlayer.SummaryReady;
        // 整段观看自动进下一次时不弹出控制栏：每死一次就弹一下很吵，只在按键面板上方写一行（见 ReplayHud.Attempts.cs）
        var passing = ReplayPlayer.HandingOff || ReplayPlayer.EnteringAttempt;
        var wantShown = ready && ((!passing && (ReplayPlayer.Paused || ReplayPlayer.Ended || ReplayPlayer.Busy)) || _dragging || Time.unscaledTime - _lastActivity < 2.5f);
        UpdateAttempts(active, ready);
        _controls.Advance(wantShown);
        _drawer.Advance(ready && !summary && _cardOpen);
        _keyPanel.Advance(ready && Main.Settings.ShowReplayKeys);
        _summary.Advance(summary);
        if (summary && _summarySince < 0)
        {
            _summarySince = Time.unscaledTime;
        }
        else if (!_summary.Drawing)
        {
            _summarySince = -1;
        }

        if (!active)
        {
            if (!_controls.Drawing && !_drawer.Drawing && !_keyPanel.Drawing && !_summary.Drawing)
            {
                if (_displayRecording != null)
                {
                    ReplayLaneGhosts.Release();
                    _keyRowsFor = _timelineFor = _textsFor = null;
                    _keyRows = Array.Empty<ReplayKeyRow>();
                    if (_timeline != null) Destroy(_timeline);
                    _timeline = null;
                }
                _displayRecording = null;
                _displayAnalysis = null;
                _displayQueue = null;
                _strip = null;
                _groupFor = _histogramFor = null;
                _group = Array.Empty<ReplayPress>();
            }

            WantsCursor = hint;
            return;
        }

        WantsCursor = wantShown;
    }

    // 临时：测试版里超过 50 毫秒记日志（FrameLog.Slow）
    private void OnGUI()
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Replay);
#endif
        var slow = FrameLog.Start();
        try
        {
            OnGUIBody();
        }
        finally
        {
            FrameLog.Slow("ReplayHud.OnGUI", slow);
        }
    }

    private void OnGUIBody()
    {
        if (Event.current.type == EventType.Layout) return;
        GUI.depth = 101; // 画在提示面板（100）底下：面板放在游戏画面中间时盖得住控制栏，设置窗口照样在最上面
        var active = ReplayPlayer.Active && ReplayPlayer.Recording != null && ReplayPlayer.Analysis != null;
        var hint = !active && _hint.Drawing;
        var retiring = !active && _displayRecording != null && _displayAnalysis != null && WindowSkin.Repaint;
        if (!active && !retiring && !_notification.Drawing && !hint)
        {
            return;
        }

        var saved = WindowSkin.Alpha;
        try
        {
            WindowSkin.Ensure();
            var area = GameArea();
            // 按屏幕高度缩放，不按游戏画面：每次开局、跳转，提示面板滑进来那半秒游戏画面每帧都在变，
            // 跟着它缩放的话字号每帧都换，系统字体每帧都要重新排字（2026-12-09 帧记录：回放开始、跳转后连续十几帧每帧 25 毫秒）
            // 2026-12-14 用户：卡片整体缩小（原来按 720 算，1600 高的屏幕放大 2.2 倍，和游戏画面搅在一起）
            _s = Mathf.Clamp(Screen.height / 960f, 0.6f, 2f);
            _interactive = active && !LoadingScreen.Active;
            if (active)
            {
                _displayRecording = ReplayPlayer.Recording;
                _displayAnalysis = ReplayPlayer.Analysis;
                _displayQueue = ReplayPlayer.Queue;
                _displayTime = ReplayPlayer.Now;
                _displayPaused = ReplayPlayer.Paused;
                _displayEnded = ReplayPlayer.Ended;
                _displayArea = area;
            }

            // 回放结束后只重画最后的界面。立即交还游戏控制权，不让动画延长回放或触发操作。
            if (active || retiring)
            {
                Draw(_displayArea, _displayRecording!, _displayAnalysis!, active);
            }

            if (hint)
            {
                _interactive = _hintSince >= 0 && !LoadingScreen.Active;
                DrawHint(area);
            }

            if (_notification.Drawing && _notice != null)
            {
                WindowSkin.Alpha = _notification.Opacity;
                DrawNotice(area, Lang.T(_notice));
            }
        }
        catch (Exception ex) when (ex is not ExitGUIException)
        {
            if (!_failed)
            {
                _failed = true;
                Main.Mod.Logger.Error($"回放：画界面出错（之后不再记录）：{ex}");
            }
        }
        finally
        {
            WindowSkin.Alpha = saved;
            _interactive = false;
        }
    }

    private bool _failed;

    /// <summary>游戏画面所在的区域（提示面板让出去的部分不算）。</summary>
    private static Rect GameArea()
    {
        var margins = Main.Overlay != null ? Main.Overlay.GameMargins : default;
        return new Rect((float)margins.Left, (float)margins.Top, Screen.width - (float)(margins.Left + margins.Right), Screen.height - (float)(margins.Top + margins.Bottom));
    }

    /// <summary>死亡、通关画面上放「观看这一局」按钮（刚结束的这一局录下了、回放能用、设置里没关掉时）。</summary>
    private static bool WantsHint() =>
        ReplayController.State is "Fail" or "Fail2" or "Won"
        && Main.Settings.ShowReplayButton
        && ReplayPatches.PlayReady
        && ReplayRecorder.LastIsLatestRun
        && ReplayRecorder.Last is { AsyncInput: true } last
        && string.Equals(last.LevelPath, ReplayController.LevelPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 死亡、通关画面的「观看这一局」按钮（2026-12-09 用户：原来底部居中的小提示位置不好、要能用鼠标点、样子要好看；
    /// 看了效果图选了方案 B）：一颗橙色胶囊按钮（播放三角、标题、快捷键键帽）。游戏结算稳定后从左侧滑入，消失时立即取消点击。
    /// 放在游戏画面左下角（2026-12-09 用户：放在下方居中时挡住了结算的「精准度」「已用检查点」；各关结算的行数、位置不同，
    /// 角落一般空着，右下角有游戏自己的圆形图标、底部中间有准度条），下面原来那行「已通关 准确率」去掉，结算画面上本来就有。
    /// 设置里可关（ShowReplayButton），关掉后快捷键照样能看。
    /// 通关画面上，这一次游玩打了不止一次时，右边多一颗「整段观看」（2026-12-16）；死亡画面不放：还在打，按任意键就重来了。
    /// </summary>
    private void DrawHint(Rect area)
    {
        var ease = _hint.Opacity;
        var key = ReplayController.Hotkey != KeyCode.None ? KeyBindings.Display(Main.Settings.ReplayHotkey.Trim()) : string.Empty;
        var offset = Motion.Move(S(20) * (1 - _hint.Position));
        WindowSkin.Alpha = ease;
        var at = new Vector2(area.x + S(24) - offset, area.yMax - S(24) - S(38));
        var r = HintButton(at, Lang.T("观看这一局"), true, out var hover, out var clicked);
        var all = r;
        var attempts = ReplayController.State == "Won" && Main.Settings.AutoSaveReplays ? ReplayRecorder.SavedInSession : 0;
        if (attempts > 1)
        {
            var session = HintButton(new Vector2(r.xMax + S(10), at.y), Lang.T("整段观看（{0} 次尝试）", attempts), false, out _, out var whole);
            all = Rect.MinMaxRect(r.x, r.y, session.xMax, r.yMax);
            if (whole)
            {
                ReplayController.StartLastSession();
            }
        }

        _hintRect = _interactive ? all : null;
        // 快捷键不写在按钮上（2026-12-14 用户：界面上尽量不要显示快捷键；原来右边套着一颗键帽），悬停半秒后在上方淡淡提示
        if (hover && key.Length > 0)
        {
            var dwell = KeyDwell("hint");
            if (dwell > 0)
            {
                Tip(r, key, true, dwell * ease);
            }
        }

        if (clicked)
        {
            ReplayController.StartLast();
        }
    }

    /// <summary>结算画面的一颗胶囊按钮，返回它占的位置；primary 是金色实底，另一种深色底、金色字。</summary>
    private Rect HintButton(Vector2 at, string title, bool primary, out bool hover, out bool clicked)
    {
        var titleSize = Font(13.5f);
        var titleWidth = MeasureText(title, titleSize, WindowSkin.Face.Body, true).x;
        var h = S(38);
        var r = new Rect(at.x, at.y, S(15) + S(10) + S(9) + titleWidth + S(15), h);
        hover = Hover(r);
        var ink = primary ? new Color(0.1f, 0.05f, 0.01f) : hover ? Brand2 : Brand;
        if (primary)
        {
            WindowSkin.Glow(new Rect(r.x - S(14), r.y - S(10), r.width + S(28), r.height + S(20)), new Color(Brand.r, Brand.g, Brand.b, hover ? 0.5f : 0.32f));
            WindowSkin.Fill(r, hover ? Brand2 : Brand, h / 2);
        }
        else
        {
            WindowSkin.Fill(r, hover ? Surface2 : Surface, h / 2);
            WindowSkin.Stroke(r, new Color(Brand.r, Brand.g, Brand.b, hover ? 0.9f : 0.55f), S(1.2f), h / 2);
        }

        WindowSkin.Icon(new Vector2(r.x + S(15) + S(5), r.center.y), S(13), "play", ink);
        MidText(new Rect(r.x + S(15) + S(10) + S(9), r.y, titleWidth + S(4), r.height), title, titleSize, ink, WindowSkin.Face.Body, true);
        clicked = Clicked(r);
        return r;
    }

    private void DrawNotice(Rect area, string text)
    {
        var size = Font(12.5f);
        var w = MeasureText(text, size).x + S(32);
        var r = new Rect(area.center.x - (w / 2), area.y + S(20), w, S(32));
        WindowSkin.Fill(r, Surface2, S(10));
        Text(r, text, size, Text1, anchor: TextAnchor.MiddleCenter);
    }

    private void Draw(Rect area, ReplayRecording recording, ReplayAnalysis analysis, bool active)
    {
        var now = _displayTime;
        var length = Math.Max(recording.SongLength, recording.EndT + 1);
        var bar = BarRect(area);
        if (active)
        {
            _barShield?.Cover(_shown > 0.05f ? bar : null);
            WindowSkin.Alpha = 1;
            DrawTileLabels(analysis, now);
        }

        WindowSkin.Alpha = _shown;
        _magnifierAt = null;
        DrawBar(bar, recording, analysis, now, length);

        // 钉住时按键面板常驻，控制栏的收放只改变它的位置。两者各自保留反向时的速度。
        var keysAlpha = Mathf.Lerp(_shown, 1, KeysPinned);
        WindowSkin.Alpha = keysAlpha;
        var keyPanel = keysAlpha > 0.01f ? KeyPanelRect(area, bar, recording, analysis) : null;
        if (active)
        {
            _keysShield?.Cover(keysAlpha > 0.05f ? keyPanel : null);
        }

        if (keyPanel is Rect keys)
        {
            DrawKeyPanel(keys, recording, now);
        }

        if (active)
        {
            DrawAttemptToast(bar, Mathf.Min(keyPanel?.y ?? area.yMax - S(16), Mathf.Lerp(area.yMax - S(16), bar.y, _shown)));
        }

        var interactive = _interactive;
        if (!_summary.Drawing || _drawer.Drawing)
        {
            WindowSkin.Alpha = (1 - _summary.Opacity) * (active ? 1 : _drawer.Opacity);
            _interactive = interactive && !_summary.Drawing;
            DrawDrawer(area, analysis, now);
        }

        if (_magnifierAt is { } magnifier && active)
        {
            WindowSkin.Alpha = _shown;
            DrawMagnifier(magnifier.Line, analysis, recording, magnifier.T, magnifier.X);
        }

        if (_summary.Drawing)
        {
            _interactive = interactive && ReplayPlayer.SummaryReady;
            DrawSummary(area, recording, analysis);
        }

        _interactive = interactive;
        WindowSkin.Alpha = 1;
    }

    /// <summary>本局总结开始显示的时刻；-1 没在显示。</summary>
    private float _summarySince = -1;

    private float S(float v) => v * _s;

    /// <summary>字号（按 1280×720 设计，跟画面一起缩放成屏幕像素）。</summary>
    private int Font(float size) => Mathf.Max(8, Mathf.RoundToInt(size * _s));

    private static readonly GUIContent TextContent = new();
    private static readonly Dictionary<(string, int, WindowSkin.Face, bool), Vector2> TextSizes = new();
    private static GUIStyle? _textStyle;

    /// <summary>
    /// 回放界面的字：借设置窗口的字体，按屏幕像素的字号画（不用 WindowSkin.Label：它把字号归到窗口的几档，
    /// 正文最大 15、标题直接跳到 25、52，回放界面按屏幕缩放后正文变小、数字变大，2026-12-09 实测控制栏的倍速挤在一起）。
    /// </summary>
    private static GUIStyle TextStyle(int size, WindowSkin.Face face, bool bold, TextAnchor anchor)
    {
        _textStyle ??= new GUIStyle(GUI.skin.label) { padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0), wordWrap = false, clipping = TextClipping.Overflow, richText = false };
        _textStyle.font = WindowSkin.FontOf(face) ?? GUI.skin.font;
        _textStyle.fontSize = size;
        _textStyle.fontStyle = bold || face == WindowSkin.Face.Display ? FontStyle.Bold : FontStyle.Normal;
        _textStyle.alignment = anchor;
        return _textStyle;
    }

    private static void Text(Rect r, string text, int size, Color color, WindowSkin.Face face = WindowSkin.Face.Body, bool bold = false, TextAnchor anchor = TextAnchor.MiddleLeft)
    {
        if (!WindowSkin.Repaint || text.Length == 0)
        {
            return;
        }

        var style = TextStyle(size, face, bold, anchor);
        style.normal.textColor = WindowSkin.Fade(color);
        TextContent.text = text;
        style.Draw(r, TextContent, false, false, false, false);
    }

    /// <summary>
    /// 按字形实际的上下边在 r 里竖直居中（2026-12-09 用户：卡片里的字似乎没有居中）。IMGUI 的 Middle 对齐把整行的行框（含字体自带的上下留白）居中，
    /// 西文、数字和中文几种字体的留白不一样，字看上去偏上或偏下；这里量出字形实际占的高度（<see cref="GlyphSpan"/>），把它的中线挪到 r 的中线。
    /// 只用于 Middle 对齐（左、中、右都行）。
    /// </summary>
    private static void MidText(Rect r, string text, int size, Color color, WindowSkin.Face face = WindowSkin.Face.Body, bool bold = false, TextAnchor anchor = TextAnchor.MiddleLeft)
    {
        var span = GlyphSpan(text, size, face, bold);
        Text(new Rect(r.x, r.y - ((span.x + span.y) / 2), r.width, r.height), text, size, color, face, bold, anchor);
    }

    /// <summary>
    /// 一段字按 Middle 对齐画在框里时，字形实际的上边、下边离框中线多远（像素，向下为正）。用 TextGenerator 排一遍取字形网格的上下边，
    /// 没有字形的（空格）跳过；按字、字号、字体、粗细缓存。排不出来时返回 0（不挪）。
    /// </summary>
    private static Vector2 GlyphSpan(string text, int size, WindowSkin.Face face, bool bold)
    {
        var key = (text, size, face, bold);
        if (GlyphSpans.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (GlyphSpans.Count > 2000)
        {
            GlyphSpans.Clear();
        }

        var span = Vector2.zero;
        var font = WindowSkin.FontOf(face) ?? GUI.skin.font;
        if (font != null && text.Length > 0)
        {
            _generator ??= new TextGenerator();
            var settings = new TextGenerationSettings
            {
                font = font,
                fontSize = size,
                fontStyle = bold || face == WindowSkin.Face.Display ? FontStyle.Bold : FontStyle.Normal,
                textAnchor = TextAnchor.MiddleCenter,
                generationExtents = new Vector2(10000, 1000),
                pivot = new Vector2(0.5f, 0.5f),
                richText = false,
                scaleFactor = 1,
                color = Color.white,
                lineSpacing = 1,
                horizontalOverflow = HorizontalWrapMode.Overflow,
                verticalOverflow = VerticalWrapMode.Overflow,
                generateOutOfBounds = true,
            };
            if (_generator.PopulateWithErrors(text, settings, null))
            {
                var verts = _generator.verts;
                float min = float.MaxValue, max = float.MinValue;
                for (var i = 0; i + 3 < verts.Count; i += 4)
                {
                    var a = verts[i].position.y;
                    var c = verts[i + 2].position.y;
                    if (Mathf.Abs(a - c) < 0.01f)
                    {
                        continue; // 空格这类没有字形的
                    }

                    min = Mathf.Min(min, Mathf.Min(a, c));
                    max = Mathf.Max(max, Mathf.Max(a, c));
                }

                if (min < max)
                {
                    span = new Vector2(-max, -min); // TextGenerator 向上为正，换成向下为正
                }
            }
        }

        return GlyphSpans[key] = span;
    }

    private static readonly Dictionary<(string, int, WindowSkin.Face, bool), Vector2> GlyphSpans = new();
    private static TextGenerator? _generator;

    private static Vector2 MeasureText(string text, int size, WindowSkin.Face face = WindowSkin.Face.Body, bool bold = false)
    {
        var key = (text, size, face, bold);
        if (TextSizes.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (TextSizes.Count > 2000)
        {
            TextSizes.Clear();
        }

        TextContent.text = text;
        return TextSizes[key] = TextStyle(size, face, bold, TextAnchor.MiddleLeft).CalcSize(TextContent);
    }

    private Rect BarRect(Rect area)
    {
        var height = S(146) + AttemptRowHeight; // 顶上一行是回放标题（2026-12-09 起从画面顶部挪进来），整段观看时下面多一行尝试条
        // 底部居中的浮动控制栏（2026-12-14 外观升级，示意页第二版第 6 节）：宽屏上不再横贯整个画面，最宽 1160（按 1280×720 设计）
        var width = Mathf.Min(area.width - S(40), S(1160));
        return new Rect(area.center.x - (width / 2), area.yMax - S(16) - height, width, height);
    }

    // ---------------- 顶部标记 ----------------

    /// <summary>
    /// 控制栏顶上一行（2026-12-09 用户：原来放在画面顶部正中，和游戏自己的关卡名大字重叠）：左边回放和关卡名、录制时间，
    /// 右边几个胶囊（整段观看的第几次尝试、正在跳转、从第几块开始、倍速、已暂停），在原位展开，旁边的内容平滑让位，倍速换档时宽度渐变。
    /// 放进控制栏是因为控制栏是回放自己的界面，在游戏画面里不会压到游戏自带的字，面板放在哪边都一样；控制栏淡出时它也一起淡出，
    /// 暂停、跳转中控制栏一直显示，「已暂停」「正在跳转」照样看得到。「正在跳转」画面到了新位置（<see cref="ReplayPlayer.Arrived"/>）就收起。
    /// </summary>
    private static readonly string[] PillKeys = { "replay:pill:attempt", "replay:pill:jump", "replay:pill:from", "replay:pill:speed", "replay:pill:paused" };
    private static readonly string[] PillWidthKeys = { "replay:pillw:attempt", "replay:pillw:jump", "replay:pillw:from", "replay:pillw:speed", "replay:pillw:paused" };
    private readonly (string Text, bool Show, Color Back, Color Fore, bool Spinner)[] _pills = new (string, bool, Color, Color, bool)[5];
    private readonly float[] _pillShown = new float[5];
    private readonly float[] _pillWidths = new float[5];
    private int _fromFloor = -1;
    private string? _fromLanguage;
    private string _fromText = string.Empty;

    private void DrawBarHeader(Rect header, ReplayRecording recording)
    {
        var size = Font(12);
        if (Math.Abs(ReplayPlayer.Speed - 1) > 1e-3)
        {
            _speedPill = Speed(ReplayPlayer.Speed); // 回到 1× 时胶囊淡出，期间还写着原来的倍速
        }

        var jumping = ReplayPlayer.Busy && !ReplayPlayer.Arrived;
        if (jumping)
        {
            _jumpText = ReplayPlayer.EnteringAttempt ? Lang.T("正在切换")
                : ReplayPlayer.PendingSpeedChange
                ? Lang.T("正在切换到 {0}", Speed(ReplayPlayer.Speed))
                : Lang.T("正在跳转到 {0}", Clock(ReplayPlayer.PendingTime));
        }

        // 几颗胶囊、动画名、出现程度和宽度都复用（原来每帧新建三个数组、拼八个名字，2026-12-14 验收）
        if (recording.StartFloor != _fromFloor || !string.Equals(_fromLanguage, Lang.Current, StringComparison.Ordinal))
        {
            _fromFloor = recording.StartFloor;
            _fromLanguage = Lang.Current;
            _fromText = Lang.T("从第 {0} 块开始", recording.StartFloor);
        }

        var pills = _pills;
        pills[0] = (AttemptPill(), _displayQueue != null, new Color(Brand.r, Brand.g, Brand.b, 0.2f), Brand2, false);
        pills[1] = (_jumpText, jumping, Tint2, Text1, true);
        pills[2] = (_fromText, recording.StartFloor > 0, Tint2, Text2, false);
        pills[3] = (_speedPill, Math.Abs(ReplayPlayer.Speed - 1) > 1e-3, Brand, BrandInk, false);
        pills[4] = (Lang.T("已暂停"), ReplayPlayer.Paused && !ReplayPlayer.Ended, Tint2, Text1, false);
        var shown = _pillShown;
        var widths = _pillWidths;
        var total = 0f;
        for (var i = 0; i < pills.Length; i++)
        {
            shown[i] = Motion.Animate(PillKeys[i], pills[i].Show ? 1 : 0, Motion.Feedback);
            var measured = MeasureText(pills[i].Text, size).x + S(pills[i].Spinner ? 40 : 22);
            widths[i] = Motion.Animate(PillWidthKeys[i], measured, Motion.Feedback);
            total += (widths[i] + S(6)) * shown[i];
        }

        var x = header.xMax - total + S(6);
        for (var i = 0; i < pills.Length; i++)
        {
            var t = shown[i];
            if (t > 0.01f && pills[i].Text.Length > 0)
            {
                var r = new Rect(x, header.y, widths[i] * t, S(24));
                var saved = WindowSkin.Alpha;
                WindowSkin.Alpha *= t;
                WindowSkin.Fill(r, pills[i].Back, S(12));
                if (r.width < S(pills[i].Spinner ? 40 : 22))
                {
                    WindowSkin.Alpha = saved;
                    x += (widths[i] + S(6)) * t;
                    continue;
                }

                WindowSkin.Alpha = saved * t * t;
                var textX = r.x + S(11);
                if (pills[i].Spinner)
                {
                    WindowSkin.Icon(new Vector2(r.x + S(16), r.center.y), S(11), "spinner", Brand, Time.unscaledTime * 360f);
                    textX += S(16);
                }

                Text(new Rect(textX, r.y, r.xMax - textX, r.height), pills[i].Text, size, pills[i].Fore);
                WindowSkin.Alpha = saved;
            }

            x += (widths[i] + S(6)) * t;
        }

        // 左边：回放和关卡名、录制时间，放不下时截短
        var room = header.width - total - S(20);
        WindowSkin.Circle(new Vector2(header.x + S(4), header.center.y), S(3), Brand);
        var title = Lang.T("回放") + Gap + ReplayShelf.TitleOf(recording.DisplayTitle, recording.LevelPath) + Gap + recording.RecordedAt.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        Text(new Rect(header.x + S(14), header.y, room, header.height), Fit(title, size, room), size, Text2);
    }

    /// <summary>一行字放不下时截短，末尾加省略号。</summary>
    private string Fit(string text, int size, float room)
    {
        if (room <= 0)
        {
            return string.Empty;
        }

        if (MeasureText(text, size).x <= room)
        {
            return text;
        }

        var cut = text.Length;
        while (cut > 1 && MeasureText(text.Substring(0, cut) + "…", size).x > room)
        {
            cut--;
        }

        return text.Substring(0, cut) + "…";
    }

    private string _speedPill = string.Empty;
    private string _jumpText = string.Empty;


    /// <summary>
    /// 悬停时在上方出一个小提示（名字或对应的键），播放条上的按钮用。key 为 true 时是快捷键：等宽字、底和字都淡一些，
    /// 调用方先用 <see cref="KeyDwell"/> 等悬停半秒（2026-12-14 用户：界面上尽量不要显示快捷键）。alpha 是淡入程度。
    /// </summary>
    private void Tip(Rect anchor, string text, bool key, float alpha = 1)
    {
        var saved = WindowSkin.Alpha;
        WindowSkin.Alpha *= alpha;
        var size = Font(11.5f);
        var mono = key && text.Length > 0 && text[0] < 128; // 「空格」这类译名用正文字体（等宽字体不一定有中文）
        var face = mono ? WindowSkin.Face.Mono : WindowSkin.Face.Body;
        var w = Mathf.Max(S(28), MeasureText(text, size, face, mono).x + S(16));
        var tip = new Rect(anchor.center.x - (w / 2), anchor.y - S(30), w, S(24));
        WindowSkin.Fill(tip, new Color(0.05f, 0.05f, 0.06f, key ? 0.82f : 0.95f), S(7));
        Text(tip, text, size, key ? Text2 : Text1, face, mono, TextAnchor.MiddleCenter);
        WindowSkin.Alpha = saved;
    }

    private string? _dwellId;
    private float _dwellSince;
    private int _dwellFrame = -10;

    /// <summary>
    /// 快捷键提示的淡入程度：鼠标在 id 这个按钮上停满 <see cref="Ui.KeyTipDelay"/> 秒前是 0，之后 0.12 秒内到 1（同设置窗口的 <see cref="Ui.KeyTip"/>）。
    /// 悬停时每帧调用；换了按钮或中间有一帧没悬停就重新计时。
    /// </summary>
    private float KeyDwell(string id)
    {
        if (!string.Equals(_dwellId, id, StringComparison.Ordinal) || Time.frameCount - _dwellFrame > 1)
        {
            _dwellId = id;
            _dwellSince = Time.unscaledTime;
        }

        _dwellFrame = Time.frameCount;
        return Mathf.Clamp01((Time.unscaledTime - _dwellSince - Ui.KeyTipDelay) / 0.12f);
    }

    // ---------------- 控制栏 ----------------

    private void DrawBar(Rect bar, ReplayRecording recording, ReplayAnalysis analysis, double now, double length)
    {
        if (_shown <= 0.01f)
        {
            return;
        }
        var inset = Motion.Move(S(12) * (1 - _controls.Position));
        var plate = new Rect(bar.x + inset, bar.y, bar.width - (2 * inset), bar.height);
        WindowSkin.Alpha = Motion.SurfaceAlpha(_shown);
        WindowSkin.Fill(plate, Surface, S(18));
        WindowSkin.Stroke(plate, new Color(1, 1, 1, 0.07f), 1, S(18));
        WindowSkin.Alpha = _shown; // 2026-12-14 外观升级：玻璃底的细白边
        WindowSkin.Fill(new Rect(bar.x + S(18), bar.y, bar.width - S(36), 1), new Color(1, 1, 1, 0.06f));

        DrawBarHeader(new Rect(bar.x + S(16), bar.y + S(12), bar.width - S(32), S(24)), recording);
        var line = new Rect(bar.x + S(16), bar.y + S(42) + AttemptRowHeight, bar.width - S(32), S(46));
        DrawTimeline(line, recording, analysis, now, length);
        if (_displayQueue is { Index: >= 0 } queue)
        {
            DrawAttempts(new Rect(line.x, bar.y + S(40), line.width, S(22)), queue, now);
        }

        var row = new Rect(bar.x + S(16), line.yMax + S(8), bar.width - S(32), S(40));
        var x = row.x;

        // 播放 / 暂停
        var play = new Rect(x, row.y, S(40), S(40));
        WindowSkin.Glow(new Rect(play.x - S(10), play.y - S(8), play.width + S(20), play.height + S(20)), new Color(Brand.r, Brand.g, Brand.b, Hover(play) ? 0.55f : 0.35f));
        WindowSkin.Gradient(play, Hover(play) ? Color.white : Brand2, Brand, S(20));
        PlaybackIcon.Draw("replay:playIcon", play, S(18), (!ReplayPlayer.Paused && !ReplayPlayer.Ended) || ReplayPlayer.HandingOff, new Color(0.1f, 0.05f, 0.01f), Brand);
        if (Hover(play))
        {
            var dwell = KeyDwell("play");
            if (dwell > 0)
            {
                Tip(play, Lang.T("空格"), true, dwell);
            }
        }

        if (Clicked(play))
        {
            ReplayPlayer.PlayOrPause();
        }

        x = play.xMax + S(14);
        var fine = ReplayPlayer.Paused || ReplayPlayer.Ended; // 暂停时显示到毫秒（逐下时看得出差别）
        var timeText = Clock(now, fine) + " / " + Clock(length, fine);
        var timeSize = Font(14);
        var timeWidth = MeasureText(timeText, timeSize, WindowSkin.Face.Display, true).x;
        Text(new Rect(x, row.y, timeWidth + S(4), row.height), timeText, timeSize, Text1, WindowSkin.Face.Display, true);
        x += timeWidth + S(14);

        // 先量好两头要多宽（2026-12-14 用户截图：加了 3 倍速和按键开关后，右边那组图标压在「下一处失误」上）：
        // 放不下时失误按钮只留图标（悬停显示名字），还放不下再收窄倍速档位
        var prevText = Lang.T("上一处失误");
        var nextText = Lang.T("下一处失误");
        var exitText = Lang.T("退出回放");
        var exitWidth = MeasureText(exitText, Font(12.5f)).x + S(42);
        var fixedRight = exitWidth + S(20) + S(6) + S(20) + ToggleGroupWidth;
        var room = row.xMax - x - S(12);
        var fullChips = ChipWidth(prevText) + S(6) + ChipWidth(nextText);
        var compactChips = (CompactChip * 2) + S(6);
        var cell = SpeedCell;
        var compact = fullChips + fixedRight + (cell * ReplayPlayer.Speeds.Length) > room;
        if (compact)
        {
            cell = Mathf.Clamp((room - compactChips - fixedRight) / ReplayPlayer.Speeds.Length, S(32), SpeedCell);
        }

        // 上一处 / 下一处失误（2026-12-09 用户：紧跟在时间右边）
        x = Chip(new Vector2(x, row.center.y), prevText, "prev", true, () => JumpMistake(analysis, -1), "[", compact) + S(6);
        Chip(new Vector2(x, row.center.y), nextText, "next", false, () => JumpMistake(analysis, 1), "]", compact);

        // 右边：倍速档位 | 退出回放
        var right = row.xMax;
        var exit = new Rect(right - exitWidth, row.center.y - S(16), exitWidth, S(32));
        Button(exit, exitText, "exit", ReplayPlayer.Exit);
        right = exit.x - S(10);
        WindowSkin.Fill(new Rect(right - 1, row.center.y - S(10), 1, S(20)), new Color(1, 1, 1, 0.1f));
        right -= S(10);
        right = DrawSpeeds(right, row.center.y, recording, cell) - S(10);

        // 太鼓条、下落面板的临时开关（2026-12-09 用户：只针对回放界面；不改设置，退出回放就恢复，见 PanelOverride）
        WindowSkin.Fill(new Rect(right - 1, row.center.y - S(10), 1, S(20)), new Color(1, 1, 1, 0.1f));
        right -= S(10);
        var s = Main.Settings;
        // 按键面板的开关和它们放在一起（2026-12-14 用户）；它记进设置，下次回放沿用
        var keys = new Rect(right - S(34), row.center.y - S(17), S(34), S(34));
        var lanes = new Rect(keys.x - S(6) - S(34), keys.y, S(34), S(34));
        var taiko = new Rect(lanes.x - S(6) - S(34), lanes.y, S(34), S(34));
        if (ToggleButton(keys, "keyboard", s.ShowReplayKeys, Lang.T("按键")))
        {
            s.ShowReplayKeys = !s.ShowReplayKeys;
            s.Save(Main.Mod);
        }

        if (ToggleButton(taiko, "drum", PanelOverride.Taiko(s), Lang.T("太鼓条")))
        {
            PanelOverride.ToggleTaiko(s);
        }

        if (ToggleButton(lanes, "lanes", PanelOverride.Lanes(s), Lang.T("下落面板")))
        {
            PanelOverride.ToggleLanes(s);
        }
    }

    /// <summary>
    /// 播放条上的开关钮（太鼓条、下落面板）：开着时淡橙底、图标亮橙，关着时只有灰色图标；切换时颜色渐变，悬停时上方出名字。
    /// 面板滑出滑入、游戏画面让位的过渡由 PanelMotion 做。
    /// </summary>
    private bool ToggleButton(Rect r, string icon, bool on, string name)
    {
        var hover = Hover(r);
        var t = Motion.Animate("replay:toggle:" + icon, on ? 1 : 0, Motion.Feedback);
        WindowSkin.Fill(r, Color.Lerp(hover ? Tint2 : Tint, new Color(Brand.r, Brand.g, Brand.b, 0.22f), t), S(10));
        WindowSkin.Icon(r.center, S(17), icon, Color.Lerp(hover ? Text1 : Text3, Brand2, t));
        if (hover)
        {
            Tip(r, name, false);
        }

        return Clicked(r);
    }

    /// <summary>倍速档位一格的宽度（放得下时）。</summary>
    private float SpeedCell => S(46);

    /// <summary>太鼓条、下落面板、按键三个开关一共多宽。</summary>
    private float ToggleGroupWidth => (S(34) * 3) + (S(6) * 2);

    /// <summary>只留图标时失误按钮的宽度。</summary>
    private float CompactChip => S(36);

    private float ChipWidth(string text) => MeasureText(text, Font(12.5f)).x + S(40);

    /// <summary>倍速档位，右边贴着 right，每格宽 cell。返回左边缘。</summary>
    private float DrawSpeeds(float right, float centerY, ReplayRecording recording, float cell)
    {
        var speeds = ReplayPlayer.Speeds;
        var width = (cell * speeds.Length) + S(6);
        var r = new Rect(right - width, centerY - S(16), width, S(32));
        WindowSkin.Fill(r, new Color(0, 0, 0, 0.28f), S(11));
        for (var i = 0; i < speeds.Length; i++)
        {
            var speed = speeds[i];
            var c = new Rect(r.x + S(3) + (i * cell), r.y + S(3), cell, S(26));
            var current = Math.Abs(speed - ReplayPlayer.Speed) < 1e-3;
            var usable = ReplayPlayer.SpeedAvailable || Math.Abs(speed - recording.Speed) < 1e-3;
            if (current)
            {
                WindowSkin.Fill(c, Text1, S(8));
            }
            else if (usable && Hover(c))
            {
                WindowSkin.Fill(c, Tint2, S(8));
            }

            Text(c, Speed(speed), Font(12.5f), current ? new Color(0.07f, 0.07f, 0.09f) : usable ? Text2 : Text3, WindowSkin.Face.Display, true, TextAnchor.MiddleCenter);
            if (usable && !current && Clicked(c))
            {
                ReplayPlayer.SetSpeed(speed);
            }
        }

        return r.x;
    }

    /// <summary>
    /// 跳到上一处、下一处失误：停在失误前一段，看着星球走过去（2026-12-09 用户：不要直接落在失误那块砖上，稍微提前几个，配合提前标记）。
    /// 往前留的长度见 <see cref="MistakeLead"/>。连按时从刚才跳到的那一处接着找，不会因为往前留了一段又找回同一处。
    /// </summary>
    private static void JumpMistake(ReplayAnalysis analysis, int direction)
    {
        var now = ReplayPlayer.Now;
        var from = _jumpTarget is double last && now > last - 5 && now < last + 0.05 ? last : now;
        if (analysis.NextMistake(from, direction) is double t)
        {
            _jumpTarget = t;
            ReplayPlayer.SeekTo(t - MistakeLead(analysis, t, ReplayPlayer.Speed));
        }
    }

    private static double? _jumpTarget;

    /// <summary>
    /// 跳到失误时往前留多少歌曲时间：失误之前 5 下所占的时间，夹在 1–2.5 秒之间（快段多留几块砖、慢段不至于退太远）；
    /// 慢放时再按真实时间封顶 4 秒（0.25× 时最多退 1 秒歌曲时间），免得等太久。
    /// </summary>
    internal static double MistakeLead(ReplayAnalysis analysis, double t, double speed)
    {
        var index = analysis.LastAt(t);
        var before = index >= 5 ? analysis.Presses[index - 5].T : index >= 0 ? analysis.Presses[0].T : t;
        var lead = Math.Max(1.0, Math.Min(2.5, t - before));
        return speed < 1 ? Math.Min(lead, Math.Max(0.6, 4 * speed)) : lead;
    }

    /// <summary>带图标的小按钮（上一处失误、下一处失误）；compact 时只留图标，悬停显示名字。返回右边缘。</summary>
    private float Chip(Vector2 leftCenter, string text, string icon, bool iconFirst, Action action, string? key = null, bool compact = false)
    {
        var size = Font(12.5f);
        var w = compact ? CompactChip : ChipWidth(text);
        var r = new Rect(leftCenter.x, leftCenter.y - S(16), w, S(32));
        WindowSkin.Fill(r, Hover(r) ? Tint2 : Tint, S(10));
        if (compact)
        {
            WindowSkin.Icon(r.center, S(14), icon, Hover(r) ? Text1 : Text2);
            if (Hover(r))
            {
                // 只有图标时名字马上出；快捷键悬停半秒后才接在名字后面（2026-12-14 用户：界面上尽量不要显示快捷键）
                var dwell = key != null ? KeyDwell(icon) : 0;
                Tip(r, dwell > 0 ? text + "  " + key : text, false);
            }
        }
        else
        {
            var iconX = iconFirst ? r.x + S(16) : r.xMax - S(16);
            WindowSkin.Icon(new Vector2(iconX, r.center.y), S(14), icon, Hover(r) ? Text1 : Text2);
            var textX = iconFirst ? r.x + S(28) : r.x + S(12);
            Text(new Rect(textX, r.y, w - S(40), r.height), text, size, Hover(r) ? Text1 : Text2);
            if (key != null && Hover(r))
            {
                var dwell = KeyDwell(icon);
                if (dwell > 0)
                {
                    Tip(r, key, true, dwell);
                }
            }
        }

        if (Clicked(r))
        {
            action();
        }

        return r.xMax;
    }

    private void Button(Rect r, string text, string icon, Action action)
    {
        WindowSkin.Fill(r, Hover(r) ? Tint2 : Tint, S(10));
        WindowSkin.Icon(new Vector2(r.x + S(17), r.center.y), S(16), icon, Text1);
        Text(new Rect(r.x + S(30), r.y, r.width - S(34), r.height), text, Font(12.5f), Text1);
        if (Clicked(r))
        {
            action();
        }
    }

    private static string Speed(float speed) => speed.ToString("0.##", CultureInfo.InvariantCulture) + "×";

    /// <param name="fine">到毫秒（暂停时）；否则到 0.1 秒。</param>
    private static string Clock(double seconds, bool fine = false)
    {
        seconds = Math.Max(0, seconds);
        var minutes = (int)(seconds / 60);
        return minutes.ToString(CultureInfo.InvariantCulture) + ":" + (seconds - (minutes * 60)).ToString(fine ? "00.000" : "00.0", CultureInfo.InvariantCulture);
    }

    private bool Hover(Rect r) => _interactive && r.Contains(Event.current.mousePosition);

    private bool Clicked(Rect r)
    {
        var e = Event.current;
        if (_interactive && e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
        {
            e.Use();
            return true;
        }

        return false;
    }
}
