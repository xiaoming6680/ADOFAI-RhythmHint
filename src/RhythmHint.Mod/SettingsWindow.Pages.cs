using System;
using System.Collections.Generic;
using System.Globalization;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>设置窗口：显示、校准、通用三类的详情页。排键和专属手序见 SettingsWindow.Fingering.cs，按键见 SettingsWindow.Keys.cs。</summary>
internal sealed partial class SettingsWindow
{
    private string? _copied; // 刚复制到剪贴板的内容，对应的按钮显示「已复制」一会儿
    private float _copiedUntil;
    private bool _showStatus; // 通用页「运行状态」展开了没有
    private bool _showKeys; // 通用页「快捷键」展开了没有

    // 快捷键列表的缓存（只在语言、三个可改的快捷键变了时重排，免得展开时每帧拼字）
    private (string Keys, string Action)[] _keyRows = Array.Empty<(string, string)>();
    private float _keyColumn;
    private string? _keyRowsLanguage;
    private string? _keyRowsSettings;
    private string? _keyRowsReplay;
    private string? _keyRowsEditor;

    // ---------- 显示 ----------

    /// <summary>
    /// 显示：左边下落面板，右边下落音符、太鼓条与 BPM 框、整体缩放。拖动滑条时直接看后方画面。
    /// 每一行悬停时在后方描出它改的那一块。
    /// </summary>
    private void LookPage(Settings s)
    {
        var labels = SettingsArt.KeyLabels(s);
        _ui.BeginColumns("look");
        _ui.BeginCard("lanes", "lanes", Lang.T("下落面板"), stretch: true);
        _ui.Point = OverlayPart.Lanes;
        s.ShowLanes = _ui.Switch("lanes", "lanes", Lang.T("显示下落面板"), null, s.ShowLanes);
        // 左边 / 中间 / 右边（2026-11-22 用户加中间）：中间存在 LanesInCenter，1.3.x 不认它、照 LanesOnRight 放
        var side = _ui.Choice("pos", "layout", Lang.T("面板位置"), null, s.LanesInCenter ? 1 : s.LanesOnRight ? 2 : 0, Lang.T("左边"), Lang.T("中间"), Lang.T("右边"));
        s.LanesInCenter = side == 1;
        s.LanesOnRight = side == 2;
        if (_ui.BeginFold("lanelayer", s.LanesInCenter))
        {
            s.LaneRenderMode = _ui.Choice("lanelayer", "layout", Lang.T("下落渲染"),
                Lang.T("混合时为被遮挡的音符描边。"),
                s.LaneRenderMode, Lang.T("前景叠加"), Lang.T("轨道后置"), Lang.T("混合渲染"));
        }
        _ui.EndFold();

        // 从下往上（上落式，2026-12-14 玩家要）：判定线、按键框移到面板上方（BPM 框下面），下面的样式插图跟着翻过来
        s.NotesUpward = _ui.Choice("dir", "fall", Lang.T("音符方向"), null, s.NotesUpward, Lang.T("从上往下"), Lang.T("从下往上"));

        // 音符样式三张卡片（2026-12-08 加箭头）。箭头存在 NoteShape：选横条、圆形时清回 0，RoundNotes 照旧（旧版只认它）
        _ui.Gap(6);
        var style = Options("style", new (string, string?, string, Action<Rect>?, bool)[]
        {
            (Lang.T("横条"), null, Lang.T("音符为横条，按键框为略大一圈的同形框。横条与按键框重合时按下。"), r => SettingsArt.LanePreview(r, false, labels, upward: s.NotesUpward), !s.BallNotes && !s.ArrowNotes),
            (Lang.T("圆形"), null, Lang.T("音符与太鼓条一致为圆球，按键框为判定圈。"), r => SettingsArt.LanePreview(r, true, labels, upward: s.NotesUpward), s.BallNotes),
            (Lang.T("箭头"), null, Lang.T("音符为箭头，按键框为空心箭头。箭头与按键框重合时按下。"), r => SettingsArt.LanePreview(r, false, labels, arrow: true, upward: s.NotesUpward), s.ArrowNotes),
        }, 112);
        switch (style)
        {
            case 0:
                s.RoundNotes = false;
                s.NoteShape = 0;
                break;
            case 1:
                s.RoundNotes = true;
                s.NoteShape = 0;
                break;
            case 2:
                s.NoteShape = 1;
                break;
        }

        _ui.Gap(4);
        s.LaneSpeed = _ui.Slider("speed", "fall", Lang.T("下落速度"), null, s.LaneSpeed, 0.3f, 3f, 0.05f, Times, solo: true);
        // 判定线位置（2.0.0，GitHub Issue #2）：连同按键框、判定圈、接收器往上抬，按面板高度的比例存（JudgeLineRaise，0 = 原来的位置）
        _ui.Point = OverlayPart.JudgeLine;
        s.JudgeLineRaise = _ui.Slider("judgeline", "layout", Lang.T("判定线位置"),
            s.NotesUpward ? Lang.T("判定线与按键框自默认位置下移的距离，以面板高度的百分比表示。下移后音符的可见时间相应缩短。")
                : Lang.T("判定线与按键框自默认位置上移的距离，以面板高度的百分比表示。上移后音符的可见时间相应缩短。"),
            s.JudgeLineRaise, 0f, JudgeLinePosition.MaxRaise, 0.01f, Percent, solo: true);
        _ui.Point = OverlayPart.Judgments;
        JudgmentChoice(s);
        _ui.EndCard();

        _ui.NextColumn();
        _ui.BeginCard("lanesize", "scale", Lang.T("下落音符"));
        _ui.Point = OverlayPart.Lanes;
        s.LaneNoteWidth = _ui.Slider("notewidth", "scale", Lang.T("音符宽度"), Lang.T("同时调整轨道宽度，键位始终居中。"),
            s.LaneNoteWidth, 0.5f, 2.5f, 0.05f, Times, solo: true);
        s.LaneNoteThickness = _ui.Slider("notethick", "scale", Lang.T("音符厚度"), null,
            s.LaneNoteThickness, 0.5f, 2.5f, 0.05f, Times, solo: true);
        s.LaneDividerOpacity = _ui.Slider("dividerop", "opacity", Lang.T("辅助线不透明度"), Lang.T("同时调节轨道分隔线和两种面板的节拍线。0% 仍保留判定线。"),
            s.LaneDividerOpacity, 0f, 1f, 0.05f, Percent, solo: true);
        _ui.EndCard();

        _ui.BeginCard("taiko", "drum", Lang.T("太鼓条与 BPM 框"));
        _ui.Point = OverlayPart.Taiko;
        s.ShowTaiko = _ui.Switch("taiko", "drum", Lang.T("显示太鼓条"), null, s.ShowTaiko);
        s.TaikoAtBottom = _ui.Choice("tpos", "layout", Lang.T("太鼓条位置"), null, s.TaikoAtBottom, Lang.T("上面"), Lang.T("下面"));
        s.TaikoSpeed = _ui.Slider("tspeed", "scroll", Lang.T("太鼓条滚动速度"), null, s.TaikoSpeed, 0.3f, 3f, 0.05f, Times, solo: true);
        s.ShowChordCount = _ui.Switch("chordnum", "chord", Lang.T("多押数字"), Lang.T("太鼓条上的三押、四押音符中间显示 3、4。"), s.ShowChordCount);
        s.ShowNoteValues = _ui.Switch("notevalue", "drum", Lang.T("音符时值"),
            Lang.T("太鼓条上的音符下方显示与下一个音符的间隔为几分音符，例如 16 表示四分之一拍；间隔为一拍及以上时不显示。"), s.ShowNoteValues);
        _ui.Point = OverlayPart.Bpm;
        s.ShowBpm = _ui.Switch("bpm", "gauge", Lang.T("BPM 与剩余时间"), Lang.T("在太鼓条一端显示当前 BPM 与本关剩余时间。"), s.ShowBpm);
        s.ShowRealBpm = _ui.Switch("realbpm", "gauge", Lang.T("实际 BPM"),
            Lang.T("在 BPM 数值下方显示实际按键速度，即 60 除以相邻两次按键的间隔秒数；多押按一次计，停顿超过 2 秒时不显示。"), s.ShowRealBpm);
        // 估算难度是试验性功能（2026-11-19 用户：试验阶段的功能统一标「试验性」）
        s.ShowDifficulty = _ui.Switch("diff", "medal", Lang.T("显示难度"),
            Lang.T("徽章下方的 TUF 表示已核对的评级。「估算」表示本地计算结果。隐藏徽章不影响选键。"), s.ShowDifficulty, Lang.T("试验性"));
        s.PreferTuf = _ui.Switch("tuf", "medal", Lang.T("优先使用 TUF 评级"),
            Lang.T("按砖数联网查询，在本机核对公开谱面。未匹配时使用本地估算。开局后收到的评级从下一局起用于选键。"), s.PreferTuf);
        _ui.EndCard();

        _ui.BeginCard("size", "scale", Lang.T("尺寸"), stretch: true);
        _ui.Point = OverlayPart.Lanes;
        s.UiScale = _ui.Slider("scale", "scale", Lang.T("面板缩放"), Lang.T("同时缩放下落面板、太鼓条和 BPM 框。"), s.UiScale, 0.5f, 2f, 0.05f, Times, solo: true);
        _ui.EndCard();
        _ui.EndColumns();

        More(Lang.T("面板底色 {0}，音符 {1}", Percent(s.PanelOpacity), Percent(s.NoteOpacity)),
            new[] { "perfect", "shrink", "panelop", "noteop" }, () =>
            {
                _ui.Point = OverlayPart.Judgments;
                s.ShowPerfectJudgments = _ui.Switch("perfect", "sparkle", Lang.T("显示完美判定"), Lang.T("关闭时仅显示非完美判定。"), s.ShowPerfectJudgments);
                _ui.Point = OverlayPart.Game;
                s.ShrinkGameView = _ui.Switch("shrink", "monitor", Lang.T("自适应游戏画幅"), Lang.T("面板显示时，游戏画面和界面文字缩到面板以外的区域。"), s.ShrinkGameView);
                _ui.Point = OverlayPart.Lanes;
                s.PanelOpacity = _ui.Slider("panelop", "opacity", Lang.T("面板底色不透明度"), null, s.PanelOpacity, 0f, 1f, 0.05f, Percent, solo: true);
                s.NoteOpacity = _ui.Slider("noteop", "opacity", Lang.T("音符不透明度"), Lang.T("作用于下落面板和太鼓条上的音符，不影响判定线与按键框。"),
                    s.NoteOpacity, 0.1f, 1f, 0.05f, Percent, solo: true);
            });
    }

    /// <summary>
    /// 判定提示（2026-11-23 用户）：判定线上方的小字，文字和颜色仿照游戏默认的（2026-11-28 用户）。开着显示这一类时后面的演示出示例判定。
    /// 旧版游戏缺判定的接口时（<see cref="GameJudgments.Available"/>）用一行说明代替开关，玩家的设置不改。
    /// </summary>
    private void JudgmentChoice(Settings s)
    {
        if (!GameJudgments.Available)
        {
            _ui.Hint(Lang.T("当前游戏版本不支持判定提示，游戏更新至最新版本后方可使用。"), 8);
            return;
        }

        s.ShowJudgments = _ui.Switch("judg", "target", Lang.T("判定提示"),
            s.NotesUpward ? Lang.T("在下落面板判定线下方显示判定文字，文字与颜色采用游戏的默认样式。")
                : Lang.T("在下落面板判定线上方显示判定文字，文字与颜色采用游戏的默认样式。"), s.ShowJudgments);
    }

    // ---------- 校准 ----------

    /// <summary>校准：画面偏移和关卡外的演示。</summary>
    private void CalibPage(Settings s)
    {
        _ui.Point = OverlayPart.Lanes;
        _ui.BeginCard("offset", "clock", Lang.T("画面偏移"));
        OffsetControls(s, "offset");
        _ui.Hint(Lang.T("对照演示的节拍：音符偏晚时调高，偏早时调低。仅影响显示，不影响判定。"));
        _ui.EndCard();

        _ui.Point = OverlayPart.None;
        _ui.BeginCard("preview", "play", Lang.T("演示预览"));
        s.ShowPreview = _ui.Switch("preview", "play", Lang.T("关卡外播放演示"), Lang.T("不在关卡中时，后方播放一段演示，修改设置后可直接查看效果。"), s.ShowPreview);
        _ui.EndCard();
    }

    /// <summary>
    /// 画面偏移（校准页和向导共用）：居中的大数字、整行的偏移示意、居中的 −10 −1 归零 +1 +10、居中的滑块。
    /// 沿用 2.0.0 之前校准页的版式（2026-12-09 用户：画面偏移用旧版的界面）；示意要占整行，窄了圆点会跑到框外。
    /// </summary>
    private void OffsetControls(Settings s, string id)
    {
        var value = Signed(s.VisualOffsetMs).Replace(" ms", string.Empty);
        var big = _ui.Take(66);
        var vw = Measure(value, 52, Face.Display, true).x;
        var uw = Measure("ms", 18).x;
        var vx = big.center.x - ((vw + 6 + uw) / 2);
        Label(new Rect(vx, big.y, vw + 4, 66), value, 52, Text, Face.Display, true);
        Label(new Rect(vx + vw + 6, big.y + 22, uw + 2, 30), "ms", 18, Text3);

        var viz = _ui.Take(58);
        SettingsArt.Offset(new Rect(viz.x + Ui.Pad, viz.y + 6, viz.width - (Ui.Pad * 2), 46), s.VisualOffsetMs, Lang.T("提前显示"), Lang.T("推后显示"));

        var nudges = new[] { "−10", "−1", Lang.T("归零"), "+1", "+10" };
        var widths = Array.ConvertAll(nudges, n => Mathf.Max(60, Ui.ButtonWidth(n, n == nudges[2] ? "reset" : null)));
        var total = -8f;
        foreach (var w in widths)
        {
            total += w + 8;
        }

        var nr = _ui.Take(52);
        var x = nr.center.x - (total / 2);
        for (var i = 0; i < nudges.Length; i++)
        {
            if (_ui.Button(id + "n" + i, new Rect(x, nr.y + 8, widths[i], 36), nudges[i], i == 2 ? "reset" : null))
            {
                s.VisualOffsetMs = i switch
                {
                    0 => s.VisualOffsetMs - 10,
                    1 => s.VisualOffsetMs - 1,
                    3 => s.VisualOffsetMs + 1,
                    4 => s.VisualOffsetMs + 10,
                    _ => 0,
                };
            }

            x += widths[i] + 8;
        }

        var sr = _ui.Take(46);
        var sw = Mathf.Min(520, sr.width - (Ui.Pad * 2));
        s.VisualOffsetMs = Mathf.RoundToInt(_ui.Slider(id, new Rect(sr.center.x - (sw / 2), sr.y + 8, sw, 30), s.VisualOffsetMs, -200, 200, 1,
            v => Signed(Mathf.RoundToInt(v))));
        s.VisualOffsetMs = Mathf.Clamp(s.VisualOffsetMs, -200, 200);
        _ui.Mark(id, new Rect(big.x, big.y, big.width, sr.yMax - big.y)); // 悬停时后方描出下落面板；搜索跳过来时闪这一块
    }

    // ---------- 通用 ----------

    /// <summary>通用：新版本卡片、界面语言；左边更新与性能、右边帮助（向导、运行状态），两列等高；最下面关于。</summary>
    private void GeneralPage(Settings s, Overlay overlay)
    {
        UpdateCard(Main.Mod.Info.HomePage);

        _ui.BeginCard("language", "globe", Lang.T("界面语言"));
        LanguageGrid(s, "lang");
        _ui.Hint(Lang.T("跟随游戏时使用游戏的语言；没有对应翻译的语言显示英文。"));
        _ui.EndCard();

        _ui.BeginColumns("general");
        _ui.BeginCard("update", "download", Lang.T("更新与性能"), stretch: true);
        s.AutoUpdate = _ui.Switch("autoupdate", "refresh", Lang.T("自动更新"), Lang.T("启动游戏时检查新版本并在后台下载安装，下次启动游戏时生效。"), s.AutoUpdate);
        _ui.Point = OverlayPart.Lanes;
        s.NativeFramePacing = _ui.Switch("pacing", "monitor", Lang.T("对齐屏幕刷新"),
            Lang.T("在刷新率不低于 120 Hz 的 Windows 显示器上，按屏幕刷新时刻安排每帧的开始时间，使音符移动更均匀。游戏帧率可能降至屏幕刷新率附近，输入采样频率随之降低。关闭后音符仍按小数像素位置绘制。"),
            s.NativeFramePacing, Lang.T("试验性"));
        _ui.Point = OverlayPart.None;
        var modes = new[] { Lang.T("完整"), Lang.T("精简") };
        var motion = _ui.Row("sparkle", Lang.T("界面动效"),
            Lang.T("精简时设置窗口与回放界面只保留淡入淡出，不使用滑动、浮动与数字滚动。不影响打歌时的提示。"), Ui.SegmentedWidth(modes), 36, id: "uimotion");
        MotionChoice(s, "uimotion", motion, modes);
        _ui.EndCard();

        _ui.NextColumn();
        _ui.BeginCard("help", "help", Lang.T("帮助"), stretch: true);
        var again = Lang.T("重新运行");
        var r = _ui.Row("sparkle", Lang.T("设置向导"), Lang.T("按步骤设置语言、外观、按键、惯用手、速度与画面偏移。"), Ui.ButtonWidth(again, "play"), 36, id: "wizard");
        if (_ui.Button("wizardAgain", r, again, "play"))
        {
            StartWizard();
        }

        // 引导动画（2026-12-14 外观升级）：第一次安装、升级后自动播过一次，这里可以重播，播完回到这一页
        var replay = Lang.T("重播");
        r = _ui.Row("play", Lang.T("引导动画"), Lang.T("重新播放第一次进入时的引导动画，播放完毕后回到本页。"), Ui.ButtonWidth(replay, "play"), 36, id: "intro");
        if (_ui.Button("introAgain", r, replay, "play"))
        {
            Close();
            Intro.Replay();
        }

        // 快捷键（2026-12-14 用户：界面上尽量不要显示快捷键）：各处不再写按键，控件上悬停半秒后提示，完整的列在这里，跟着当前设置的快捷键
        _showKeys |= _ui.Flashing("shortcuts");
        var keysView = _showKeys ? Lang.T("收起") : Lang.T("查看");
        r = _ui.Row("keyboard", Lang.T("快捷键"), Lang.T("列出设置窗口、回放与引导动画中可用的按键。"), Ui.ButtonWidth(keysView, "info"), 36, id: "shortcuts");
        if (_ui.Button("shortcutsView", r, keysView, "info"))
        {
            _showKeys = !_showKeys;
        }

        if (_ui.BeginFold("shortcuts", _showKeys))
        {
            ShortcutList(s);
        }

        _ui.EndFold();

        _showStatus |= _ui.Flashing("status");
        var view = _showStatus ? Lang.T("收起") : Lang.T("查看");
        r = _ui.Row("log", Lang.T("运行状态"), Lang.T("提示没有出现时，这里列出 Mod 当前的状态与原因。"), Ui.ButtonWidth(view, "info"), 36, id: "status");
        if (_ui.Button("statusView", r, view, "info"))
        {
            _showStatus = !_showStatus;
        }

        if (_ui.BeginFold("status", _showStatus))
        {
            var status = overlay.Status;
            var sw = _ui.Width - (Ui.Pad * 2) - 28;
            var sh = WrappedHeight(status, 13, sw, Face.Mono);
            var box = _ui.Take(sh + 34);
            var well = new Rect(box.x + Ui.Pad, box.y + 4, box.width - (Ui.Pad * 2), sh + 24);
            Fill(well, Well, 9);
            Stroke(well, Border, 1, 9);
            Label(new Rect(well.x + 14, well.y + 12, sw, sh), status, 13, Text2, Face.Mono, wrap: true, anchor: TextAnchor.UpperLeft);
        }

        _ui.EndFold();
        _ui.EndCard();
        _ui.EndColumns();

        AboutCard();
    }

    /// <summary>快捷键列表：左边按键（等宽字），右边做什么；直接画在帮助卡片里，不另套底框。</summary>
    private void ShortcutList(Settings s)
    {
        var rows = ShortcutRows(s);
        const float rowH = 28;
        var box = _ui.Take((rows.Length * rowH) + 12);
        var x = box.x + Ui.Pad;
        var w = box.width - (Ui.Pad * 2);
        for (var i = 0; i < rows.Length; i++)
        {
            var row = new Rect(x, box.y + 2 + (i * rowH), w, rowH);
            Label(new Rect(row.x, row.y, _keyColumn + 4, rowH), rows[i].Keys, 13, Text, Face.Mono, true);
            var aw = row.width - _keyColumn - 18;
            Label(new Rect(row.x + _keyColumn + 18, row.y, aw, rowH), Ellipsize(rows[i].Action, 13, aw), 13, Text2);
        }
    }

    /// <summary>快捷键列表的内容：可改的三个快捷键按当前设置写，没设的不列。</summary>
    private (string Keys, string Action)[] ShortcutRows(Settings s)
    {
        var settings = s.ActiveSettingsHotkey;
        var replay = s.ActiveReplayHotkey;
        var editor = s.ActiveEditorHotkey;
        if (string.Equals(_keyRowsLanguage, Lang.Current, StringComparison.Ordinal) && string.Equals(_keyRowsSettings, settings, StringComparison.Ordinal)
            && string.Equals(_keyRowsReplay, replay, StringComparison.Ordinal) && string.Equals(_keyRowsEditor, editor, StringComparison.Ordinal))
        {
            return _keyRows;
        }

        _keyRowsLanguage = Lang.Current;
        _keyRowsSettings = settings;
        _keyRowsReplay = replay;
        _keyRowsEditor = editor;
        var rows = new List<(string Keys, string Action)>();
        if (settings.Length > 0)
        {
            rows.Add((KeyBindings.Display(settings), Lang.T("打开 / 关闭设置窗口")));
        }

        rows.Add(("Ctrl F", Lang.T("搜索设置或问题")));
        rows.Add(("↑ ↓", Lang.T("在回放库中切换选中的一局")));
        rows.Add(("Enter", Lang.T("观看回放库中选中的一局")));
        if (ReplayController.Hotkey != KeyCode.None)
        {
            rows.Add((KeyBindings.Display(replay.Trim()), Lang.T("在死亡或通关画面观看刚才这一局")));
        }

        rows.Add((Lang.T("空格"), Lang.T("回放中播放或暂停")));
        rows.Add(("← →", Lang.T("回放中后退或前进 5 秒，暂停时逐下移动")));
        rows.Add(("[ ]", Lang.T("回放中跳到上一处或下一处失误")));
        rows.Add(("PageUp PageDown", Lang.T("整段观看中切换到上一次或下一次尝试")));
        rows.Add(("Tab", Lang.T("回放中收起或展开右侧卡片")));
        if (editor.Trim().Length > 0)
        {
            rows.Add((KeyBindings.Display(editor.Trim()), Lang.T("打开手序编辑器")));
        }

        rows.Add(("Esc", Lang.T("关闭设置窗口；跳过引导动画；清空搜索框；录入按键时取消")));
        _keyRows = rows.ToArray();
        _keyColumn = 0;
        foreach (var row in _keyRows)
        {
            _keyColumn = Mathf.Max(_keyColumn, Measure(row.Keys, 13, Face.Mono, true).x);
        }

        return _keyRows;
    }

    /// <summary>语言：名字用它自己的文字写（不翻译），「跟随游戏」翻译；三个一行（通用页和向导第一步共用）。</summary>
    private void LanguageGrid(Settings s, string id)
    {
        var names = new string[Languages.All.Count + 1];
        var codes = new string[names.Length];
        names[0] = Lang.T("跟随游戏");
        codes[0] = string.Empty;
        for (var i = 0; i < Languages.All.Count; i++)
        {
            names[i + 1] = Languages.All[i].Name;
            codes[i + 1] = Languages.All[i].Code;
        }

        var current = Math.Max(0, Array.IndexOf(codes, s.Language)); // 设置文件里写了不认识的值：当作跟随游戏
        var w = (_ui.Width - (Ui.Pad * 2) - 16) / 3;
        var rows = (names.Length + 2) / 3;
        var grid = _ui.Take((rows * 52) + 8);
        for (var i = 0; i < names.Length; i++)
        {
            var r = new Rect(grid.x + Ui.Pad + ((i % 3) * (w + 8)), grid.y + 4 + ((i / 3) * 52), w, 44);
            if (LanguageChip(id + i, r, names[i], i == 0, i == current))
            {
                s.Language = codes[i];
            }
        }

        _ui.Mark(id, grid);
        _ui.Gap(8);
    }

    private bool LanguageChip(string id, Rect r, string name, bool follow, bool on)
    {
        var clicked = _ui.Click(r);
        var hover = _ui.Hover(id, r);
        var t = Motion.Animate("lang:" + id, on ? 1 : 0, Motion.Feedback);
        Glass(r, 12, hover * (1 - t));
        Chosen(r, _ui.Hue, t, 12);
        var x = r.x + 14;
        if (follow)
        {
            Icon(new Vector2(x + 8, r.center.y), 16, "globe", Text3);
            x += 26;
        }

        Label(new Rect(x, r.y, r.xMax - x - 34, r.height), Ellipsize(name, 14, r.xMax - x - 34), 14, Text);
        var pop = Motion.Animate("lang:" + id + ":c", on ? 1 : 0, Motion.Toggle);
        if (pop > 0.01f)
        {
            Icon(new Vector2(r.xMax - 20, r.center.y), 16 * pop, "check", _ui.HueLight);
        }

        return clicked;
    }

    /// <summary>
    /// 新版本卡片（和自动更新开关同一类）：自动更新装好了（重启生效）、正在下载、失败了（重试 / 下载页），
    /// 或者只知道有新版本（自动更新关着、测试版）时照旧给 UMM 更新和下载页。
    /// </summary>
    private void UpdateCard(string? home)
    {
        var state = AutoUpdater.State;
        if (state == UpdateState.Installed)
        {
            _ui.BeginCard("newer", fill: new Color(0.11f, 0.16f, 0.13f), border: With(Ok, 0.35f));
            _ui.Row(null, Lang.T("已安装新版本 {0}", AutoUpdater.Version), Lang.T("重启游戏后生效。旧版文件备份于 Mod 文件夹的 .update 目录。"), 0, 36);
            _ui.EndCard();
            return;
        }

        if (state == UpdateState.Downloading)
        {
            _ui.BeginCard("newer", fill: new Color(0.17f, 0.155f, 0.11f), border: With(Warn, 0.35f));
            _ui.Row(null, Lang.T("正在下载新版本 {0}", AutoUpdater.Version), Lang.T("下载并安装完成后，重启游戏即可生效。"), 0, 36);
            _ui.EndCard();
            return;
        }

        if (UpdateNotice.Newer is not { } newer)
        {
            return;
        }

        _ui.BeginCard("newer", fill: new Color(0.17f, 0.155f, 0.11f), border: With(Warn, 0.35f));
        var failed = state == UpdateState.Failed;
        var text = failed
            ? Lang.T("自动更新失败（{0}）。可重试，或从交流 QQ 群的群文件、夸克网盘下载。", Lang.T(AutoUpdater.Error))
            : Lang.T("可在 UMM 安装器的 Mods 页右键本 Mod，选择 Update 进行更新；也可从交流 QQ 群的群文件下载。");
        var retry = Lang.T("重试");
        var label = Lang.T("打开下载页");
        var rw = failed ? Ui.ButtonWidth(retry, "refresh") : 0;
        var dw = string.IsNullOrEmpty(home) ? 0 : Ui.ButtonWidth(label, "download");
        var gap = rw > 0 && dw > 0 ? 8 : 0;
        var r = _ui.Row(null, Lang.T("有新版本 {0}", newer), text, rw + gap + dw, 36);
        if (rw > 0 && _ui.Button("retry", new Rect(r.x, r.y, rw, r.height), retry, "refresh", ButtonKind.Primary) && Main.Overlay != null)
        {
            AutoUpdater.Start(Main.Overlay, now: true);
        }

        if (dw > 0 && _ui.Button("download", new Rect(r.xMax - dw, r.y, dw, r.height), label, "download", failed ? ButtonKind.Normal : ButtonKind.Primary))
        {
            Browser.Open(home + "/releases/latest");
        }

        _ui.EndCard();
    }

    /// <summary>关于：标志、名字和版本，作者、交流 QQ 群（复制）、GitHub 仓库（打开、复制）。作者和仓库地址取自 Info.json。</summary>
    private void AboutCard()
    {
        var info = Main.Mod.Info;
        _ui.BeginCard("about", "info", Lang.T("关于"));
        var id = _ui.Take(78);
        Logo(new Rect(id.x + Ui.Pad + 4, id.y + 14, 48, 44), 0.6f);
        Label(new Rect(id.x + 90, id.y + 10, id.width - 110, 30), Lang.T("全节奏提示 RhythmHint"), 18, Text, Face.Display, true);
        Label(new Rect(id.x + 90, id.y + 40, id.width - 110, 36), Lang.T("版本 {0}。仅提供视觉提示，不修改判定；运行日志见 UMM 的 Log.txt。", info.Version), 13, Text3,
            wrap: true, anchor: TextAnchor.UpperLeft);
        LinkRow("author", "user", Purple, Lang.T("作者"), info.Author, Array.Empty<(string, string)>());
        if (LinkRow("qq", "chat", Accent, Lang.T("交流 QQ 群"), QqGroup, (CopyLabel(QqGroup, Lang.T("复制群号")), CopyIcon(QqGroup))) == 0)
        {
            Copy(QqGroup);
        }

        if (!string.IsNullOrEmpty(info.HomePage))
        {
            switch (LinkRow("repo", "repo", Blue, Lang.T("GitHub 仓库"), info.HomePage,
                (Lang.T("在浏览器中打开"), "external"), (CopyLabel(info.HomePage, Lang.T("复制链接")), CopyIcon(info.HomePage))))
            {
                case 0: Browser.Open(info.HomePage); break;
                case 1: Copy(info.HomePage); break;
            }
        }

        _ui.EndCard();
    }

    /// <summary>关于里的一行：彩色小图标块、名字、内容（等宽字），右边几个按钮。返回被点的按钮，没点为 -1。</summary>
    private int LinkRow(string id, string icon, Color color, string title, string value, params (string Label, string Icon)[] buttons)
    {
        var widths = Array.ConvertAll(buttons, b => Ui.ButtonWidth(b.Label, b.Icon));
        var total = 0f;
        foreach (var bw in widths)
        {
            total += bw + 8;
        }

        var r = _ui.Row(null, string.Empty, null, Mathf.Max(0, total - 8), 36, id: id);
        var row = _ui.LastRow;
        var tile = new Rect(row.x + Ui.Pad, row.center.y - 17, 34, 34);
        Fill(tile, With(color, 0.15f), 9);
        Icon(tile.center, 17, icon, Mix(color, Color.white, 0.3f));
        var textW = r.x - tile.xMax - 30;
        Label(new Rect(tile.xMax + 14, row.center.y - 21, textW, 22), title, 15, Text, bold: true);
        Label(new Rect(tile.xMax + 14, row.center.y + 1, textW, 20), Ellipsize(value, 13, textW, Face.Mono), 13, Text2, Face.Mono);
        var clicked = -1;
        var x = r.x;
        for (var i = 0; i < buttons.Length; i++)
        {
            if (_ui.Button(id + i, new Rect(x, r.y, widths[i], 36), buttons[i].Label, buttons[i].Icon))
            {
                clicked = i;
            }

            x += widths[i] + 8;
        }

        return clicked;
    }

    private void Copy(string text)
    {
        GUIUtility.systemCopyBuffer = text;
        _copied = text;
        _copiedUntil = Time.unscaledTime + 2f;
    }

    private bool JustCopied(string text) => _copied == text && Time.unscaledTime < _copiedUntil;

    /// <summary>复制按钮的文字：刚复制过这一项的 2 秒内显示「已复制」。</summary>
    private string CopyLabel(string text, string label) => JustCopied(text) ? Lang.T("已复制") : label;

    private string CopyIcon(string text) => JustCopied(text) ? "check" : "copy";
}
