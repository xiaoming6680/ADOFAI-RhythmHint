using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 设置窗口：回放这一类（试验性，2.0.0 起；回放本身见 Mod 的 Replay/）。2026-12-14 用户：原来的回放页「用起来不方便」，照示意页「回放页重做示意」重做：
/// 回放库放到最上面、占满这一页，分三栏（左边关卡列表带搜索和估算难度，中间这一关的每一局，右边选中这一局的详情和按钮，见 SettingsWindow.ReplayLibrary.cs）；
/// 原来上面两张设置卡片收成一行「回放设置」，标题行写着当前值，点开才展开（展开后仍是保存、观看两张卡片），从搜索、遇到问题跳到里面的某一项时自动展开。
/// 打开回放文件夹和已存几局在页头右上角。首页另有「最近一局」拼板，「遇到问题」里有「查看刚才的失误」。
/// </summary>
internal sealed partial class SettingsWindow
{
    /// <summary>「每关保留最近的回放」的几档（0 = 不清理）。</summary>
    private static readonly int[] PerLevelChoices = { 0, 20, 50, 100 };

    /// <summary>「回放设置」里的几行（搜索、遇到问题跳到这些行时自动展开）。</summary>
    private static readonly string[] ReplaySettingIds = { "autosave", "replaykeep", "replayhotkey", "replaybutton" };

    private readonly KeyRecorder _replayKeyRecorder = new();
    private bool _recordingReplayKey;
    private string _replayRefused = string.Empty;
    private float _replayRefusedUntil;
    private const float ReplayHeaderHeight = 60;
    private bool _replaySettingsOpen; // 「回放设置」展开着（只在这次运行里记着，同「更多设置」）

    // 回放库每秒读一次（列文件夹、按修改时间取缓存的概要），不每帧读
    private IReadOnlyList<ReplaySummary> _replayRuns = Array.Empty<ReplaySummary>();
    private float _replayRunsAt = float.NegativeInfinity;

    /// <summary>正在录观看回放的快捷键（游戏这时收不到按键）。</summary>
    private bool RecordingReplayKey => _recordingReplayKey && GameInputBlock.Ready;

    /// <summary>现在在自制关卡里时那一关的文件，不在关卡里为空（回放库里这一关排第一、标「当前关卡」）。</summary>
    private static string CurrentReplayLevel => ReplayController.State.Length > 0 ? ReplayController.LevelPath : string.Empty;

    private IReadOnlyList<ReplaySummary> ReplayRuns()
    {
        // 每 3 秒才去列一次文件夹（原来每秒；Core 那边按文件夹修改时间缓存，这里先把调用频率降下来，2026-12-14 验收）
        if (Time.unscaledTime - _replayRunsAt > 3f)
        {
            _replayRuns = ReplayLibrary.List(ReplayRecorder.ReplayFolder, int.MaxValue); // 不设上限：截断了旧的一次游玩会不完整；列表只画看得见的几行
            _replayRunsAt = Time.unscaledTime;
            _shelfSource = null; // 重新读过（或保留、删除过）：分组结果重算一次，哪怕读回来的还是同一个列表（保留是改原来的对象）
        }

        return _replayRuns;
    }

    private void ReplayPage(Settings s, Overlay overlay, float available)
    {
        if (!AsyncInputOn())
        {
            available -= 38;
            var r = _ui.Take(30);
            Icon(new Vector2(r.x + 9, r.center.y), 16, "alert", Warn);
            Label(new Rect(r.x + 26, r.y, r.width - 26, r.height), Lang.T("回放须开启游戏的异步输入。"), 13, Mix(Warn, Text, 0.3f));
            _ui.Gap(8);
        }

        // 展开时整块回放库下移，列表高度保持不变，收起后正好一屏。
        ReplaySettings(s);
        ReplayLibrarySection(s, overlay, Mathf.Max(360, available - ReplayHeaderHeight - Ui.CardGap));
    }

    /// <summary>
    /// 「回放设置」：一张可展开的圆角卡片（同「更多设置」，2026-12-14 用户：把展开去掉、整个换成纯圆角卡片）：
    /// 收起时一行（标题、几颗写当前值的胶囊），点整行展开，保存、观看两组设置在同一张卡片里（两列底边对齐）。
    /// </summary>
    private void ReplaySettings(Settings s)
    {
        var open = _replaySettingsOpen || RecordingReplayKey;
        if (!open && _ui.Flashing(ReplaySettingIds))
        {
            open = _replaySettingsOpen = true;
        }

        BeginFoldCard("replaySettings");
        var row = _ui.Take(ReplayHeaderHeight - 8);
        var head = new Rect(row.x, row.y - 4, row.width, ReplayHeaderHeight);
        if (_ui.Click(head, out var pressed))
        {
            open = _replaySettingsOpen = !open;
        }

        var hover = _ui.Hover("replaySettings", head);
        FoldHeadBack(head, hover, pressed, open);
        var tile = new Rect(head.x + Ui.Pad - 4, head.center.y - 15, 30, 30);
        Fill(tile, With(_ui.Hue, 0.14f), 9);
        Icon(tile.center, 16, "gear", _ui.HueLight);
        var title = Lang.T("回放设置");
        var tw = Measure(title, 15, Face.Body, true).x;
        Label(new Rect(tile.xMax + 10, head.y, tw + 4, head.height), title, 15, Text, bold: true);

        // 当前值的胶囊：放不下的不画（窄窗口、长译文）；最右边是展开箭头（同「更多设置」）
        var right = FoldChevron("replaySettings", head, hover, open) - 14;
        var x = tile.xMax + 10 + tw + 16;
        // 让移动中的标题先通过这一行，避免和自动保存、保留局数的文字相叠。
        var saved = Alpha;
        Alpha *= TitleNeighborOpacity;
        foreach (var chip in ReplayChips(s))
        {
            var w = Ui.ChipWidth(chip);
            if (x + w > right)
            {
                break;
            }

            x += Ui.Chip(new Vector2(x, head.center.y - 12), chip) + 6;
        }

        Alpha = saved;
        if (_ui.BeginFold("replaySettings", open))
        {
            ReplaySettingCards(s);
        }

        _ui.EndFold();
        _ui.EndCard();
    }

    /// <summary>「回放设置」标题行上的当前值（不写快捷键，2026-12-14 用户：界面上尽量不要显示快捷键）。</summary>
    private static IEnumerable<string> ReplayChips(Settings s)
    {
        yield return s.AutoSaveReplays ? Lang.T("自动保存：开启") : Lang.T("自动保存：关闭");
        yield return s.ReplaysPerLevel > 0 ? Lang.T("每关保留：{0} 局", s.ReplaysPerLevel) : Lang.T("每关保留：不清理");
    }

    /// <summary>展开后的两张卡片：左边保存（自动保存、每关保留几局），右边观看（快捷键、结算画面的观看按钮）。</summary>
    private void ReplaySettingCards(Settings s)
    {
        _ui.BeginColumns("replay");
        _ui.BeginCard("save", "save", Lang.T("保存"), stretch: true);
        var autosave = Lang.T("每一局结束时保存回放。关闭后仍可观看刚才这一局。");
        s.AutoSaveReplays = _ui.Switch("autosave", "save", Lang.T("自动保存回放"), BySentence(autosave, RowTextWidth(44)), s.AutoSaveReplays);

        // 分段选择放在说明下面一行：放在右边时说明只剩很窄一条、折成好几行，量出的行数容易比实际少，字压到分隔线上（2026-12-09 截图）
        var index = Math.Max(0, Array.IndexOf(PerLevelChoices, s.ReplaysPerLevel));
        var options = new[] { Lang.T("不清理"), "20", "50", "100" };
        _ui.Row("flag", Lang.T("每关保留最近的回放"), BySentence(Lang.T("保存新回放时删除这一关更早的回放。同一次游玩的各次尝试一并保留或删除。含有已保留回放的游玩不删除。"), RowTextWidth(0)), 0, 0, id: "replaykeep");
        var line = _ui.Take(46);
        var picked = _ui.Segmented("replaykeep", new Rect(_ui.X + Ui.Pad + 34, line.y, Ui.SegmentedWidth(options), 36), options, index);
        if (picked != index)
        {
            s.ReplaysPerLevel = PerLevelChoices[picked]; // 手动改成别的数（设置文件）时不点就不动
        }

        _ui.EndCard();

        _ui.NextColumn();
        _ui.BeginCard("replayKeys", "play", Lang.T("观看"), stretch: true);
        ReplayHotkeyRow(s);
        s.ShowReplayButton = _ui.Switch("replaybutton", "play", Lang.T("在结算画面显示观看按钮"),
            s.ReplayHotkeyOff ? null : BySentence(Lang.T("关闭后仍可按快捷键观看刚才这一局。"), RowTextWidth(44)), s.ShowReplayButton);
        _ui.EndCard();
        _ui.EndColumns();
    }

    /// <summary>卡片里一行（左边有图标、右边控件宽 control）留给名字和说明的宽度，和 Ui.Row 的算法一样。</summary>
    private float RowTextWidth(float control) => _ui.Width - (Ui.Pad * 2) - 34 - control - (control > 0 ? 18 : 0);

    /// <summary>
    /// 说明快占满一行时按句子分行：刚好在折行边上的说明，量的时候是一行、画出来常常折成两行，被下一行压住（2026-12-09 截图里「自动保存回放」的说明）。
    /// 分成每句一行后行数是确定的。
    /// </summary>
    private static string BySentence(string text, float width)
    {
        if (Measure(text, 13).x < width * 0.8f)
        {
            return text;
        }

        var stop = ((char)0x3002).ToString(); // 中日文的句号
        return text.Replace(stop, stop + "\n").Replace(". ", ".\n").TrimEnd('\n');
    }

    private IReadOnlyList<ReplaySummary>? _countedRuns;
    private int _countedLevels;

    // 文件列表刷新时再分组，避免每次布局和绘制都重复统计。
    private string ReplayCount()
    {
        var runs = ReplayRuns();
        if (runs.Count == 0)
        {
            return Lang.T("尚无回放。");
        }

        if (!ReferenceEquals(runs, _countedRuns))
        {
            _countedRuns = runs;
            _countedLevels = runs.Select(run => run.LevelPath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        }

        return Lang.T("已保存 {0} 局，共 {1} 个关卡", runs.Count, _countedLevels);
    }

    /// <summary>游戏的异步输入开着（回放靠它）。读不到游戏的设置时当作开着，不误报。</summary>
    private static bool AsyncInputOn()
    {
        try
        {
            return ReplayApi.AsyncInputChosen();
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            return true;
        }
    }

    /// <summary>
    /// 这一局怎么结束的：通关、死在第几块（按太快、同时按下的键过多另写原因）、中途退出；从检查点开始的一局后面写明从第几块开始
    /// （2026-12-09：游戏死后按键从检查点重来，录下的一局从中途开始，玩家以为回放是从中间截的）。
    /// </summary>
    private static string ResultText(ReplaySummary run) => run.StartFloor > 0
        ? Lang.T("{0}（从第 {1} 块开始）", EndText(run), run.StartFloor)
        : EndText(run);

    // 「按太快」（died-overload）：游戏叫过载，太快没打中砖的一下涨半格、每拍回落 0.4 格，超过一格就死（scrFailBar），也就是短时间里连着几下都按太快
    // （2026-12-16 用户：看不懂过载是什么，直接写按太快）
    internal static string EndText(ReplaySummary run) => run.Result switch
    {
        "won" => Lang.T("已通关"),
        "died-overload" => Lang.T("死亡于第 {0} 块（{1}）", run.EndFloor, Lang.T("按太快")),
        "died-multipress" => Lang.T("死亡于第 {0} 块（{1}）", run.EndFloor, Lang.T("同时按下的键过多")),
        _ when run.Died => Lang.T("死亡于第 {0} 块", run.EndFloor),
        _ => Lang.T("中途退出"),
    };

    /// <summary>观看回放的快捷键不能用的键：按键框的键、打开设置和打开编辑器的快捷键。</summary>
    private static bool ReplayKeyTaken(Settings s, string key) =>
        LaneKeys.Contains(s, key) || KeyBindings.Same(key, s.SettingsHotkey) || KeyBindings.Same(key, s.EditorHotkey.Trim());

    /// <summary>观看刚才这一局的快捷键：点键帽后直接按新键；按键框的键和打开设置窗口的键不能用。录键用不了（补丁没装上）时从几个常用的里选。</summary>
    private void ReplayHotkeyRow(Settings s)
    {
        if (RecordingReplayKey && _replayKeyRecorder.Poll() is { } pressed)
        {
            if (pressed == KeyRecorder.Cancel)
            {
                _recordingReplayKey = false;
            }
            else if (ReplayKeyTaken(s, pressed))
            {
                _replayRefused = pressed;
                _replayRefusedUntil = Time.unscaledTime + 3f;
            }
            else
            {
                s.ReplayHotkey = pressed;
                _recordingReplayKey = false;
            }
        }

        _recordingReplayKey &= !s.ReplayHotkeyOff;
        var shown = KeyBindings.Display(s.ReplayHotkey.Trim());
        var capW = Mathf.Max(72, Measure(shown, 18, Face.Mono, true).x + 32);
        var sub = Time.unscaledTime < _replayRefusedUntil ? Lang.T("{0} 已被占用，不能用作观看回放的快捷键。", KeyBindings.Display(_replayRefused))
            : s.ReplayHotkeyOff ? Lang.T("已禁用，按下此键不再生效。")
            : RecordingReplayKey ? Lang.T("请按下新的快捷键，Esc 取消。")
            : GameInputBlock.Ready ? Lang.T("点击键帽后直接按下新的快捷键，与其他 Mod 冲突时可关闭。")
            : null;
        var r = _ui.Row("keyboard", Lang.T("观看回放的快捷键"), sub, Ui.HotkeyWidth(capW), 48, id: "replayhotkey");
        if (_ui.Hotkey("replayCap", r, shown, _recordingReplayKey, ref s.ReplayHotkeyOff) && GameInputBlock.Ready)
        {
            _recordingReplayKey = !_recordingReplayKey;
            _replayKeyRecorder.Arm();
        }

        if (GameInputBlock.Ready)
        {
            return;
        }

        // 2026-12-14 回放页重做：常用键这一排只在不能录键时显示（能录键时点键帽直接按就行）
        var row = _ui.Take(46);
        var x = row.x + Ui.Pad;
        foreach (var preset in new[] { "F7", "F6", "F9", "F10" })
        {
            var w = Mathf.Max(52, Measure(preset, 14, Face.Mono, true).x + 22);
            var blocked = s.ReplayHotkeyOff || ReplayKeyTaken(s, preset);
            var state = blocked ? KeyState.Blocked : KeyBindings.Same(preset, s.ReplayHotkey.Trim()) ? KeyState.Selected : KeyState.Normal;
            if (_ui.Keycap("replay" + preset, new Rect(x, row.y + 2, w, 38), preset, state))
            {
                s.ReplayHotkey = preset;
                _recordingReplayKey = false;
            }

            x += w + 8;
        }

        _ui.Gap(6);
    }

    private ReplaySummary? _lastRun;
    private float _lastRunAt = -10;
    private string? _lastRunLanguage;
    private (string Title, string Time, string Result) _lastRunText;

    /// <summary>
    /// 最近一局（总览「回放」分区）：最多每秒去回放文件夹看一次，显示的几段字跟着这一局和界面语言缓存
    /// （2026-12-14 用户：打开设置窗口待一会儿后卡一下；原来每个界面事件都列一次文件夹、拼一遍字）。
    /// </summary>
    private ReplaySummary? LastRun()
    {
        if (Time.unscaledTime - _lastRunAt < 1f && string.Equals(_lastRunLanguage, Lang.Current, StringComparison.Ordinal))
        {
            return _lastRun;
        }

        _lastRunAt = Time.unscaledTime;
        var last = ReplayLibrary.List(ReplayRecorder.ReplayFolder, 1).FirstOrDefault();
        if (last != null && (!ReferenceEquals(last, _lastRun) || !string.Equals(_lastRunLanguage, Lang.Current, StringComparison.Ordinal)))
        {
            _lastRunText = (Lang.T("最近一局：{0}", ReplayShelf.TitleOf(last.DisplayTitle, last.LevelPath)),
                last.RecordedAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture), ResultText(last));
        }

        _lastRun = last;
        _lastRunLanguage = Lang.Current;
        return last;
    }

    /// <summary>首页「回放」拼板：最近一局（关卡、时间、进度条、结果）、自动保存和结算画面观看按钮两个开关。</summary>
    private void ReplayTile(Settings s, Rect r)
    {
        var last = LastRun();
        if (last == null)
        {
            FitLabel(new Rect(r.x, r.y, r.width, 40), Lang.T("尚无回放。开启自动保存后，每一局结束时都会保存回放。"), 13, Text3);
        }
        else
        {
            var (title, time, result) = _lastRunText;
            var tw = Measure(time, 12, Face.Mono).x;
            FitLabel(new Rect(r.x, r.y, r.width - tw - 12, 20), title, 13, Text);
            Label(new Rect(r.xMax - tw, r.y, tw + 2, 20), time, 12, Text3, Face.Mono);
            ProgressBar(new Rect(r.x, r.y + 28, r.width, 6), last, 5);
            var color = last.Won ? Ok : last.Died ? Danger : Text3;
            FitLabel(new Rect(r.x, r.y + 38, r.width, 20), result, 12, Mix(color, Text, 0.4f));
        }

        // 下面两行（2026-12-14 用户截图：原来两个半宽的胶囊，字被截成「自动保…」「观看…」）：名字在左，开关在右，同其他分区。
        // 第二行原来是「观看刚才这一局」和快捷键键帽，同一天用户说界面上尽量不要显示快捷键，换成结算画面的观看按钮开关
        var y2 = r.yMax - 34;
        var y1 = Mathf.Max(r.y + 62, y2 - 42);
        var sw = new Rect(r.xMax - 46, y1 + 4, 46, 26);
        FitLabel(new Rect(r.x, y1, r.width - 56, 34), Lang.T("自动保存回放"), 14, Text2);
        s.AutoSaveReplays = _ui.SwitchControl("autoSaveReplays", sw, new Rect(r.x, y1, r.width, 34), s.AutoSaveReplays);

        var sw2 = new Rect(r.xMax - 46, y2 + 4, 46, 26);
        FitLabel(new Rect(r.x, y2, r.width - 56, 34), Lang.T("在结算画面显示观看按钮"), 14, Text2);
        s.ShowReplayButton = _ui.SwitchControl("showReplayButton", sw2, new Rect(r.x, y2, r.width, 34), s.ShowReplayButton);
    }

    /// <summary>
    /// 一局的进度条：从检查点开始的从那一块画起，颜色是结果（通关绿、死亡红、退出灰），死亡处一道红线（上下各伸出 tick 像素）。
    /// 首页拼板、回放库每一行、详情都用它。
    /// </summary>
    private static void ProgressBar(Rect bar, ReplaySummary run, float tick) =>
        ProgressBar(bar, run, tick, (float)run.StartProgress, (float)run.Progress, 1);

    /// <summary>同上，两头的位置（0–1）和死亡红线出来多少由调用方给（详情的动画）。</summary>
    private static void ProgressBar(Rect bar, ReplaySummary run, float tick, float from, float to, float mark)
    {
        from = Mathf.Min(from, to);
        var radius = bar.height / 2;
        Fill(bar, Border2, radius);
        Fill(new Rect(bar.x + (bar.width * from), bar.y, bar.width * (to - from), bar.height), With(OutcomeColor(run), 0.85f), radius);
        if (run.Died && mark > 0)
        {
            Fill(new Rect(bar.x + (bar.width * to) - 1, bar.y - (tick * mark), 2, bar.height + (tick * 2 * mark)), With(Danger, mark), 1);
        }
    }
}
