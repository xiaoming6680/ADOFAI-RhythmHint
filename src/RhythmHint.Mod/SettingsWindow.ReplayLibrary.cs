using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 设置窗口回放页的回放库（2026-12-14 用户：回放页用起来不方便，照示意页「回放页重做示意」重做）。三栏：
/// 左边关卡列表（搜索框、现在所在的关卡排最上并默认选中、其余按最近玩过排；右边难度图标，跟着「显示难度」开关），
/// 中间这一关的每一局（一局一行，筛选、排序；行尾播放键直接观看，双击也观看），
/// 右边选中这一局的详情和按钮（SettingsWindow.ReplayDetail.cs）。
/// 点一局只是选中，不会马上关窗口开播（原来点卡片就开播，点错了还要等载入关卡）。↑ ↓ 选一局，Enter 观看。
/// 动效（2026-12-14 用户：该有的动效都要有）：选中框弹簧滑到新的一行；换关卡、筛选、排序、搜索时列表依次出现；
/// 中间标题换关卡时淡入；保留的小旗子弹出；删掉的那一行收起、下面的行滑上来；播放键悬停放大变色。
/// </summary>
internal sealed partial class SettingsWindow
{
    // 三栏按比例分（2026-12-14 用户：左边关卡列表太窄、显示不了几个字，三栏比例协调一下）：关卡 35%、每一局 36%、详情 29%（不窄于 312）
    private const float LevelPaneShare = 0.35f;
    private const float DetailPaneShare = 0.29f;
    private const float DetailPaneMin = 312;
    private const float PaneGap = 12;
    private const float LevelRowHeight = 56;
    private const float LevelHeadingHeight = 26;
    private const float RunRowHeight = 58;
    private const float RowGap = 2;
    private const string ReplaySearchName = "rh-replay-search";

    /// <summary>没存成文件的那一局（自动保存关着时刚才这一局）在选中状态里的名字。</summary>
    private const string UnsavedRun = "<unsaved>";

    private string _replayLevel = string.Empty;  // 选中的关卡（关卡文件路径）；空时选现在所在的关卡，不在关卡里选最近玩过的
    private string _replayRun = string.Empty;    // 选中的那一局（回放文件路径或 UnsavedRun）；空时选列表第一局
    private string _replayQuery = string.Empty;
    private bool _replayQueryFocused;
    private ReplayFilter _replayFilter;
    private ReplaySort _replaySort;
    private float _replayClickedAt;               // 上次点中间一栏某一行的时间（双击观看）
    private string _replayListKey = string.Empty; // 中间一栏列的是哪一关、哪种筛选和排序（变了就滚回顶上、重新淡入）
    private ReplayFilter _replayListFilter;
    private ReplaySort _replayListSort;
    private readonly List<ReplaySummary> _runRows = new();
    private readonly List<float> _runHeights = new();
    private string[] _filterLabels = Array.Empty<string>();
    private string? _filterLanguage;

    private string[] ReplayFilters()
    {
        if (!string.Equals(_filterLanguage, Lang.Current, StringComparison.Ordinal))
        {
            _filterLanguage = Lang.Current;
            _filterLabels = new[] { Lang.T("全部"), Lang.T("通关"), Lang.T("死亡"), Lang.T("已保留") };
        }

        return _filterLabels;
    }

    /// <summary>中间一栏标题下的「共 N 局    最好成绩：…」（两项之间留空，不用间隔号拼接）。</summary>
    private string HeadingMeta(ReplayLevel level)
    {
        var (_, total, best) = LevelTexts(level);
        if (best.Length == 0)
        {
            return total;
        }

        if (!_names.TryGetValue((total, best), out var meta))
        {
            meta = total + "    " + Lang.T("最好成绩：{0}", best);
            _names[(total, best)] = meta;
        }

        return meta;
    }
    private string? _replayLevelsKey;             // 左栏的搜索词（变了就重新淡入）
    private string _replayHeadKey = string.Empty; // 中间标题是哪一关（变了就淡入）
    private bool _replayScrollToRun;              // 键盘换了一局：把它滚进可见区


    // 中间一栏这一遍列出的局和选中的那一局（键盘上下选、Enter 观看用）
    private List<ReplaySummary> _replayShown = new();
    private ReplaySummary? _replaySelected;

    private static string RunId(ReplaySummary run) => run.Path.Length > 0 ? run.Path : UnsavedRun;

    /// <summary>关掉窗口时调用：下次打开回放页时重新选中现在所在关卡最近的一局（刚死了打开窗口，选中的就是刚才这一局），列表重新淡入。</summary>
    private void ResetReplaySelection()
    {
        _replayLevel = string.Empty;
        _replayRun = string.Empty;
        _replayConfirm = string.Empty;
        _replayListKey = string.Empty;
        _replayLevelsKey = null;
        _replayHeadKey = string.Empty;
        _replayDetailKey = string.Empty;
        _detailRun = null;
    }

    // 一次列表变化只跑一个时钟。各行错开不到 80 毫秒，滚动中的行不反复播。
    private static float Stagger(float enter, int i) => Motion.Reduced ? enter
        : Motion.SpringEase((enter - (Mathf.Min(i, 6) * 0.04f)) / 0.76f);

    // 回放库这一节算出来的东西（合并刚才这一局、按关卡分组、选中的关卡、这一关筛选排序后的每一局、最新一局、搜索结果）：
    // 输入没变时直接用，原来每个界面事件都重新分组、排序（2026-12-14 验收：开着窗口待一会儿会卡）
    private IReadOnlyList<ReplaySummary>? _shelfSource;
    private ReplayRecording? _shelfLast;
    private bool _shelfUnsaved;
    private string? _shelfCurrent;
    private int _shelfTier = -1;
    private TufRating? _shelfOfficial;
    private (int Library, int Ratings) _shelfRevision;
    private string? _shelfLevelWanted;
    private ReplayFilter _shelfFilter;
    private ReplaySort _shelfSort;
    private string? _shelfQuery;
    private List<ReplaySummary> _shelfRuns = new();
    private List<ReplayLevel> _shelfLevels = new();
    private List<ReplayLevel> _shelfSearched = new();
    private ReplayLevel? _shelfLevel;
    private List<ReplaySummary> _shelfList = new();
    private ReplaySummary? _shelfNewest;

    private IReadOnlyList<ReplaySummary>? _sessionsSource;
    private ReplayRecording? _sessionsLast;
    private bool _sessionsUnsaved;
    private List<ReplaySession> _replaySessions = new();

    private void Shelf(LevelDifficulty difficulty)
    {
        var tier = difficulty.Tier;
        var source = ReplayRuns();
        var last = ReplayRecorder.Last;
        var current = CurrentReplayLevel;
        var revision = (EditorLayer.Instance?.RatingRevision ?? 0, Main.Overlay?.Ratings.Revision ?? -1);
        var needsSave = ReplayRecorder.LastNeedsSave;
        if (revision == _shelfRevision && ReferenceEquals(source, _shelfSource) && ReferenceEquals(last, _shelfLast) && needsSave == _shelfUnsaved
            && string.Equals(current, _shelfCurrent, StringComparison.Ordinal) && tier == _shelfTier && _shelfOfficial == difficulty.Official
            && string.Equals(_replayLevel, _shelfLevelWanted, StringComparison.Ordinal) && _replayFilter == _shelfFilter && _replaySort == _shelfSort
            && string.Equals(_replayQuery, _shelfQuery, StringComparison.Ordinal))
        {
            return;
        }

        var runs = source.ToList();
        if (UnsavedLast(runs) is { } unsaved)
        {
            runs.Insert(0, unsaved);
        }

        _shelfRuns = runs;
        _levelTexts.Clear();
        if (runs.Count > 0)
        {
            _shelfLevels = ReplayShelf.Group(runs, current, tier, difficulty.Official, path => EditorLayer.Instance?.LibraryDifficulty(path));
            _shelfLevel = _shelfLevels.Find(l => SamePath(l.LevelPath, _replayLevel)) ?? _shelfLevels[0]; // 现在所在的关卡排第一
            _shelfList = ReplayShelf.Runs(_shelfLevel, _replayFilter, _replaySort);
            _shelfNewest = runs.OrderByDescending(r => r.RecordedAt).First();
            _shelfSearched = ReplayShelf.Search(_shelfLevels, _replayQuery);
        }

        // 归成一次次游玩（整段观看用）：只看有哪些局，保留标记、筛选变了不用重算
        if (!ReferenceEquals(source, _sessionsSource) || !ReferenceEquals(last, _sessionsLast) || needsSave != _sessionsUnsaved)
        {
            _sessionsSource = source;
            _sessionsLast = last;
            _sessionsUnsaved = needsSave;
            _replaySessions = ReplaySessions.Group(runs);
            _sessionOfRun = null;
        }

        _shelfSource = source;
        _shelfLast = last;
        _shelfUnsaved = needsSave;
        _shelfCurrent = current;
        _shelfTier = tier;
        _shelfOfficial = difficulty.Official;
        _shelfRevision = revision;
        _shelfLevelWanted = _shelfLevel?.LevelPath ?? _replayLevel; // 下一帧 _replayLevel 会被设成选中的关卡：按它记，免得多算一次
        _shelfFilter = _replayFilter;
        _shelfSort = _replaySort;
        _shelfQuery = _replayQuery;
    }

    private void ReplayLibrarySection(Settings s, Overlay overlay, float height)
    {
        var showTier = s.ShowDifficulty;
        Shelf(showTier ? overlay.Current.Snapshot?.Difficulty ?? default : default);
        var runs = _shelfRuns;

        // 回放库是这一页最后一块，下面不再留卡片间距（留白交给滚动区底部），收起设置时正好一屏
        var area = new Rect(_ui.X, _ui.Y, _ui.Width, height);
        _ui.Y = area.yMax;
        if (runs.Count == 0)
        {
            EmptyLibrary(s, area);
            _ui.Mark("replaylib", area);
            return;
        }

        var level = _shelfLevel!;
        _replayLevel = level.LevelPath;
        var list = _shelfList;
        var run = FindRun(list, _replayRun) ?? (list.Count > 0 ? list[0] : null);
        _replayRun = run != null ? RunId(run) : string.Empty;
        _replayShown = list;
        _replaySelected = run;
        var newest = _shelfNewest!;

        var inner = area.width - (PaneGap * 2);
        var levelW = Mathf.Round(inner * LevelPaneShare);
        var detailW = Mathf.Max(DetailPaneMin, Mathf.Round(inner * DetailPaneShare));
        var detailX = area.xMax - detailW;
        var middleX = area.x + levelW + PaneGap;
        LevelPane(new Rect(area.x, area.y, levelW, area.height), _shelfSearched, level, showTier);
        RunPane(new Rect(middleX, area.y, detailX - PaneGap - middleX, area.height), level, list, run, newest, s, showTier);
        DetailPane(new Rect(detailX, area.y, detailW, area.height), run, s, overlay);
        _ui.Mark("replaylib", area); // 最后画：闪烁的框盖在三栏上面
    }

    /// <summary>这一行有没有露在滚动区里。</summary>
    private bool InView(Rect row) => row.yMax > _ui.Clip.y && row.y < _ui.Clip.yMax;

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static ReplaySummary? FindRun(List<ReplaySummary> list, string id)
    {
        foreach (var r in list)
        {
            if (RunId(r) == id)
            {
                return r;
            }
        }

        return null;
    }

    // 每关的「N 局」「最好成绩」：分组重算或换语言时清掉
    private readonly Dictionary<ReplayLevel, (string Count, string Total, string Best)> _levelTexts = new();
    private string? _levelTextsLanguage;

    private (string Count, string Total, string Best) LevelTexts(ReplayLevel level)
    {
        if (!string.Equals(_levelTextsLanguage, Lang.Current, StringComparison.Ordinal))
        {
            _levelTexts.Clear();
            _levelTextsLanguage = Lang.Current;
        }

        if (!_levelTexts.TryGetValue(level, out var texts))
        {
            texts = (Lang.T("{0} 局", level.Runs.Count), Lang.T("共 {0} 局", level.Runs.Count), LevelBest(level));
            _levelTexts[level] = texts;
        }

        return texts;
    }

    private readonly Dictionary<(string, string), string> _names = new();

    /// <summary>动画、悬停按回放、关卡拼名字（prefix + id）：同一组只拼一次（原来每行每个界面事件拼几次）。</summary>
    private string Name(string prefix, string id)
    {
        if (!_names.TryGetValue((prefix, id), out var name))
        {
            if (_names.Count > 4000)
            {
                _names.Clear();
            }

            name = prefix + id;
            _names[(prefix, id)] = name;
        }

        return name;
    }

    /// <summary>录制时没开自动保存或写入失败，之后切换设置也仍能手动保存。</summary>
    private static ReplaySummary? UnsavedLast(IReadOnlyList<ReplaySummary> runs)
    {
        var last = ReplayRecorder.Last;
        if (last == null || !ReplayRecorder.LastNeedsSave)
        {
            return null;
        }

        var current = ReplaySummary.Of(last);
        return runs.Any(run => ReplaySessions.SameRun(run, current)) ? null : current;
    }

    /// <summary>一栏的底：半透明的玻璃块（后面的色晕透过来），同设置窗口别处的卡片。</summary>
    private static void Pane(Rect r) => Glass(r, 16);

    /// <summary>选中框：主色从左往右淡去的底、细边、左边一道亮条，a 是显示多少（淡入淡出）。</summary>
    private void SelectionBox(Rect r, float a) => Chosen(r, _ui.Hue, a, 12);

    /// <summary>回放库是空的：占满三栏的位置，说明怎样才有回放；自动保存关着时给一个开启的按钮。</summary>
    private void EmptyLibrary(Settings s, Rect r)
    {
        Pane(r);
        var c = r.center;
        var bob = Mathf.Sin(Time.unscaledTime * 2f) * 2f; // 图标轻轻上下浮动
        var tile = new Rect(c.x - 28, c.y - 80 + bob, 56, 56);
        Fill(tile, With(_ui.Hue, 0.12f), 16);
        Icon(tile.center, 24, "play", _ui.HueLight);
        Label(new Rect(r.x, c.y - 12, r.width, 26), Lang.T("尚无回放"), 17, Text, bold: true, anchor: TextAnchor.MiddleCenter);
        Label(new Rect(r.x, c.y + 16, r.width, 22), Lang.T("开启自动保存后，每一局结束时都会保存回放。"), 13, Text3, anchor: TextAnchor.MiddleCenter);
        if (!s.AutoSaveReplays)
        {
            var label = Lang.T("开启自动保存");
            var w = Ui.ButtonWidth(label, "save");
            if (_ui.Button("enableAutosave", new Rect(c.x - (w / 2), c.y + 52, w, 36), label, "save", ButtonKind.Primary))
            {
                s.AutoSaveReplays = true;
            }
        }
    }

    // ---------- 左栏：关卡 ----------

    private void LevelPane(Rect r, List<ReplayLevel> levels, ReplayLevel selected, bool showTier)
    {
        Pane(r);
        var listTop = r.y + 8;
        if (GameInputBlock.Ready)
        {
            ReplaySearchBox(new Rect(r.x + 10, r.y + 10, r.width - 20, 38));
            listTop = r.y + 56;
        }
        else
        {
            _replayQuery = string.Empty; // 打字的键挡不住游戏时不放输入框（同首页搜索）
            _replayQueryFocused = false;
        }

        if (_replayLevelsKey != _replayQuery)
        {
            _replayLevelsKey = _replayQuery;
            Motion.Restart("replay:levels:in");
        }

        var enter = Motion.Progress("replay:levels:in", Motion.Reduced ? 0.12f : Motion.Navigation.Duration);
        var view = new Rect(r.x + 1, listTop, r.width - 2, r.yMax - listTop - 6);
        _ui.BeginScroll("replay:levels", view, 8, 2, false);
        if (levels.Count == 0)
        {
            Label(_ui.Take(48), Lang.T("没有符合条件的关卡。"), 13, Text3, anchor: TextAnchor.MiddleCenter);
        }

        // 先算选中那一关在列表里的位置，选中框弹簧滑过去（先画在下面，行画在上面）
        var top = _ui.Y;
        var offset = 0f;
        float? selectedY = null;
        for (var i = 0; i < levels.Count; i++)
        {
            offset += HasHeading(levels, i) ? LevelHeadingHeight : 0;
            if (SamePath(levels[i].LevelPath, selected.LevelPath))
            {
                selectedY = offset;
            }

            offset += LevelRowHeight + RowGap;
        }

        var shownY = Motion.Reduced ? selectedY ?? 0 : Motion.Animate("replay:lvSel", selectedY ?? 0, Motion.Navigation);
        SelectionBox(new Rect(_ui.X, top + shownY, _ui.Width, LevelRowHeight), Motion.Animate("replay:lvSel:a", selectedY != null ? 1 : 0, Motion.Feedback));

        for (var i = 0; i < levels.Count; i++)
        {
            var a = Stagger(enter, i);
            var saved = Alpha;
            Alpha *= a;
            var level = levels[i];
            if (HasHeading(levels, i))
            {
                LevelHeading(level.Current ? Lang.T("当前关卡") : Lang.T("其他关卡"), showTier && i == 0 ? Lang.T("难度") : null);
            }

            LevelRow(level, SamePath(level.LevelPath, selected.LevelPath), showTier);
            Alpha = saved;
        }

        _ui.EndScroll(6);
    }

    /// <summary>这一关上面有没有分组标题：现在所在的关卡一组（当前关卡），其余一组（其他关卡）。</summary>
    private static bool HasHeading(List<ReplayLevel> levels, int i) => levels[i].Current || i == 0 || levels[i - 1].Current;

    /// <summary>关卡搜索框：放大镜、输入框、有字时右边的清空按钮（清空按钮一直占着控件编号，同首页搜索框）。获得焦点时边框染上主色。</summary>
    private void ReplaySearchBox(Rect r)
    {
        var focus = Motion.Animate("replay:search:focus", _replayQueryFocused ? 1 : 0, Motion.Feedback);
        var hover = _ui.Hover("replay:search", r);
        if (focus > 0.01f)
        {
            Stroke(new Rect(r.x - 3, r.y - 3, r.width + 6, r.height + 6), With(_ui.Hue, 0.16f * focus), 3, 13);
        }

        Fill(r, With(Color.white, 0.04f + (0.02f * Mathf.Max(hover * 0.5f, focus))), 10);
        Stroke(r, Mix(With(Color.white, 0.07f), With(_ui.Hue, 0.8f), focus), 1, 10);
        Icon(new Vector2(r.x + 18, r.center.y), 15, "search", Mix(Text3, _ui.HueLight, focus));
        var clear = new Rect(r.xMax - 6 - 26, r.center.y - 13, 26, 26);
        var field = new Rect(r.x + 34, r.y + 6, clear.x - 4 - (r.x + 34), r.height - 12);
        if (_ui.Click(clear) && _replayQuery.Length > 0)
        {
            _replayQuery = string.Empty;
        }

        var clearShown = Motion.Animate("replay:search:clear", _replayQuery.Length > 0 ? 1 : 0, Motion.Feedback);
        if (clearShown > 0.01f)
        {
            Icon(clear.center, 13 * clearShown, "close", With(Mix(Text3, Text, _ui.Hover("replay:clear", clear)), clearShown));
        }

        if (_replayQuery.Length == 0 && Input.compositionString.Length == 0)
        {
            Label(field, Lang.T("搜索关卡"), 14, Text3);
        }

        _replayQuery = _ui.TextField(ReplaySearchName, field, _replayQuery, 14, out _replayQueryFocused);
        _replayQuery = TextLimit.Clip(_replayQuery, 60);
    }

    /// <summary>关卡列表里的分组标题（当前关卡、其他关卡）；第一组标题右边写「难度」，说明右边那一列图标。</summary>
    private void LevelHeading(string title, string? right)
    {
        var r = _ui.Take(LevelHeadingHeight);
        Label(new Rect(r.x + 6, r.y + 4, r.width - 12, 20), title, 12, Text3, bold: true);
        if (right != null)
        {
            Label(new Rect(r.x + 6, r.y + 4, r.width - 12, 20), right, 12, Text3, anchor: TextAnchor.MiddleRight);
        }
    }

    /// <summary>
    /// 关卡列表的一行：名字、几局和最好成绩，右边难度档位图标（没有估算时写「—」）。点了选中这一关。
    /// 选中框由 <see cref="LevelPane"/> 统一画（会滑动），这里只画悬停的浅底。
    /// </summary>
    private void LevelRow(ReplayLevel level, bool selected, bool showTier)
    {
        var row = _ui.Take(LevelRowHeight + RowGap);
        var hit = new Rect(row.x, row.y, row.width, LevelRowHeight);
        if (_ui.Click(hit) && !selected)
        {
            _replayLevel = level.LevelPath;
            _replayRun = string.Empty;
            _replayConfirm = string.Empty;
        }

        if (!InView(hit))
        {
            return; // 同 RunRow
        }

        var box = hit;
        var hover = _ui.Hover(Name("lv:", level.LevelPath), hit);
        if (!selected && hover > 0.01f)
        {
            Fill(box, With(Color.white, 0.04f * hover), 10);
        }

        var textW = box.width - 20 - (showTier ? 48 : 0);
        if (showTier)
        {
            var size = 38 + (2 * hover); // 悬停时图标稍微放大
            var icon = new Rect(box.xMax - 8 - 19 - (size / 2), box.center.y - (size / 2), size, size);
            if (level.Tier > 0)
            {
                if (level.Official is { HasIcon: false } special) DifficultyBadge.DrawSpecial(icon, special);
                else Picture(icon, DifficultyBadge.IconFor(level.Tier));
            }
            else
            {
                Label(icon, "—", 14, With(Text3, 0.7f), anchor: TextAnchor.MiddleCenter);
            }
        }

        Label(new Rect(box.x + 10, box.y + 8, textW, 22), Ellipsize(level.Title, 14, textW, Face.Body, true), 14, selected ? _ui.HueLight : Text, bold: true);
        var (count, _, best) = LevelTexts(level);
        var countW = Measure(count, 12).x + 10;
        Label(new Rect(box.x + 10, box.y + 31, countW, 18), count, 12, Text3);
        Label(new Rect(box.x + 10 + countW, box.y + 31, textW - countW, 18), Ellipsize(best, 12, textW - countW), 12, Text3);
    }

    /// <summary>一关的最好成绩：通关过的写准确率最高的那一局，没通关过写最远到第几块。</summary>
    private static string LevelBest(ReplayLevel level) => level.BestWon is { } won
        ? Lang.T("已通关 {0}", Accuracy(won))
        : level.Farthest is { } far ? Lang.T("最远到第 {0} 块", far.EndFloor) : string.Empty;

    private static string Accuracy(ReplaySummary run) => (run.Accuracy * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%";

    // ---------- 中栏：这一关的每一局 ----------

    private void RunPane(Rect r, ReplayLevel level, List<ReplaySummary> list, ReplaySummary? selected, ReplaySummary newest, Settings s, bool showTier)
    {
        Pane(r);
        RunPaneHeading(r, level, showTier);

        // 筛选和排序：排序是一个按钮，点一下在「最新在前」「准确率高在前」之间切换
        var tools = r.y + 72;
        var sortLabel = _replaySort == ReplaySort.Accuracy ? Lang.T("准确率高在前") : Lang.T("最新在前");
        var sortW = Ui.ButtonWidth(sortLabel, "sort");
        var sortX = Motion.Animate("replay:sort:x", r.xMax - 14 - sortW, Motion.Feedback); // 换标签时按钮宽度变了，左边平滑挪过去
        if (_ui.Button("replaySort", new Rect(sortX, tools, r.xMax - 14 - sortX, 34), sortLabel, "sort", ButtonKind.Ghost))
        {
            _replaySort = _replaySort == ReplaySort.Accuracy ? ReplaySort.Newest : ReplaySort.Accuracy;
        }

        var filters = ReplayFilters();
        var filterW = Mathf.Min(Ui.SegmentedWidth(filters), r.width - 28 - sortW - 8);
        _replayFilter = (ReplayFilter)_ui.Segmented("replayFilter", new Rect(r.x + 14, tools, filterW, 34), filters, (int)_replayFilter);
        Fill(new Rect(r.x + 1, tools + 45, r.width - 2, 1), With(Color.white, 0.045f));

        // 显示的行：刚删掉的那一局留一个收起中的影子（GhostRun），下面的行跟着滑上来
        var rows = _runRows; // 复用（原来每个界面事件新建列表、用 LINQ 算行高）
        rows.Clear();
        rows.AddRange(list);
        var ghost = GhostFor(level, list);
        if (ghost != null)
        {
            rows.Insert(Mathf.Clamp(_replayGhostIndex, 0, rows.Count), ghost);
        }

        var heights = _runHeights;
        heights.Clear();
        foreach (var row in rows)
        {
            heights.Add((RunRowHeight + RowGap) * (ReferenceEquals(row, ghost) ? 1 - GhostProgress() : 1));
        }

        var view = new Rect(r.x + 1, tools + 46, r.width - 2, r.yMax - (tools + 46) - 4);
        var reset = !string.Equals(level.LevelPath, _replayListKey, StringComparison.Ordinal) || _replayFilter != _replayListFilter || _replaySort != _replayListSort;
        _replayListKey = level.LevelPath;
        _replayListFilter = _replayFilter;
        _replayListSort = _replaySort;
        if (reset)
        {
            Motion.Restart("replay:runs:in");
        }

        var enter = Motion.Progress("replay:runs:in", Motion.Reduced ? 0.12f : Motion.Navigation.Duration);
        _ui.BeginScroll("replay:runs", view, 8, 6, reset);
        if (rows.Count == 0)
        {
            Label(_ui.Take(56), Lang.T("没有符合条件的回放。"), 13, Text3, anchor: TextAnchor.MiddleCenter);
        }

        // 选中框：弹簧滑到选中的那一行（换关卡、筛选时直接到位，不从上一关的位置滑过来）
        var top = _ui.Y;
        var offset = 0f;
        float? selectedY = null;
        for (var i = 0; i < rows.Count; i++)
        {
            if (selected != null && !ReferenceEquals(rows[i], ghost) && RunId(rows[i]) == RunId(selected))
            {
                selectedY = offset;
            }

            offset += heights[i];
        }

        if (reset)
        {
            Motion.Set("replay:runSel", selectedY ?? 0);
        }

        var shownY = Motion.Reduced ? selectedY ?? 0 : Motion.Animate("replay:runSel", selectedY ?? 0, Motion.Navigation);
        SelectionBox(new Rect(_ui.X, top + shownY, _ui.Width, RunRowHeight), Motion.Animate("replay:runSel:a", selectedY != null ? 1 : 0, Motion.Feedback));

        for (var i = 0; i < rows.Count; i++)
        {
            var run = rows[i];
            if (ReferenceEquals(run, ghost))
            {
                GhostRow(run, heights[i]);
                continue;
            }

            var a = Stagger(enter, i);
            var saved = Alpha;
            Alpha *= a;
            RunRow(run, selected != null && RunId(run) == RunId(selected), ReferenceEquals(run, newest), s, Motion.Move((a - 1) * 14));
            Alpha = saved;
        }

        _ui.EndScroll(6);
        if (_replayScrollToRun && selectedY is float y)
        {
            _ui.ScrollIntoView("replay:runs", y, y + RunRowHeight + 12, view.height);
            _replayScrollToRun = false;
        }
    }

    /// <summary>中间一栏的标题：难度图标、关卡名（现在所在的关卡带标签）、几局和最好成绩。换关卡时从左侧关卡列表的方向进入。</summary>
    private void RunPaneHeading(Rect r, ReplayLevel level, bool showTier)
    {
        if (_replayHeadKey != level.LevelPath)
        {
            _replayHeadKey = level.LevelPath;
            Motion.Set("replay:head:in", 0);
        }

        var a = Motion.Animate("replay:head:in", 1, Motion.Page);
        var saved = Alpha;
        Alpha *= a;
        var x = r.x + 16 - Motion.Move((1 - a) * 12);
        var top = r.y + 14;
        if (showTier && level.Tier > 0)
        {
            var icon = new Rect(x, top, 44, 44);
            if (level.Official is { HasIcon: false } special) DifficultyBadge.DrawSpecial(icon, special);
            else Picture(icon, DifficultyBadge.IconFor(level.Tier));
            x += 56;
        }

        var nameW = r.width - 32 - (showTier && level.Tier > 0 ? 56 : 0);
        var tag = level.Current ? Lang.T("当前关卡") : null;
        var tagW = tag != null ? Measure(tag, 11, Face.Body, true).x + 22 : 0;
        var name = Ellipsize(level.Title, 17, nameW - tagW, Face.Body, true);
        Label(new Rect(x, top, nameW, 24), name, 17, Text, bold: true);
        if (tag != null)
        {
            Ui.Tag(new Vector2(x + Measure(name, 17, Face.Body, true).x + 8, top + 2), tag, Ok);
        }

        var meta = HeadingMeta(level);
        if (showTier && level.Tier > 0)
        {
            var source = level.Official is { } official ? "TUF " + official.Name
                : Lang.T("估算难度 {0}", DifficultyTiers.Name(level.Tier));
            meta = source + "    " + meta;
        }

        Label(new Rect(x, top + 25, nameW, 20), Ellipsize(meta, 13, nameW), 13, Text3);
        Alpha = saved;
    }

    /// <summary>
    /// 中间一栏的一行：保留的小旗子、结果（颜色同结果）、标签（最近、未保存）、准确率；下面录制时间、从哪里开始和倍速、小进度条；行尾播放键。
    /// 点一下选中，再点一下（0.4 秒内，即双击）观看；播放键直接观看（从头开始）。从左侧关卡列表的方向滑入。
    /// </summary>
    private void RunRow(ReplaySummary run, bool selected, bool newest, Settings s, float dx)
    {
        var id = RunId(run);
        var row = _ui.Take(RunRowHeight + RowGap);
        var hit = new Rect(row.x + dx, row.y, row.width, RunRowHeight);
        var playHit = new Rect(hit.xMax - 10 - 32, hit.center.y - 16, 32, 32);
        var playClicked = _ui.Click(playHit, out var playPressed); // 播放键先取点击：它在行里面，先吃掉点击，这一行就不会同时被选中
        var clicked = _ui.Click(hit, out var pressed);
        if (playClicked)
        {
            Watch(run);
        }
        else if (clicked)
        {
            var again = selected && Time.unscaledTime - _replayClickedAt < 0.4f;
            _replayRun = id;
            _replayConfirm = string.Empty;
            _replayClickedAt = Time.unscaledTime;
            if (again)
            {
                Watch(run);
            }
        }

        if (!InView(hit))
        {
            return; // 滚出去的行不画（一关可能有几百局）；上面的点击每次都要调，控件编号才对得上
        }

        var hover = _ui.Hover(Name("run:", id), hit);
        var playHover = _ui.Hover(Name("play:", id), playHit);
        RunContent(hit, run, selected, newest, pressed ? 1 : hover, playHover, playPressed);
    }

    /// <summary>一行的内容（不管点击）：删掉后收起中的影子也用它画。</summary>
    private void RunContent(Rect box, ReplaySummary run, bool selected, bool newest, float hover, float playHover, bool playPressed)
    {
        var id = RunId(run);
        if (!selected && hover > 0.01f)
        {
            Fill(box, With(Color.white, 0.04f * hover), 10);
        }

        var play = new Rect(box.xMax - 10 - 32, box.center.y - 16 + (playPressed ? 1 : 0), 32, 32);
        Circle(play.center, 16 + (1.5f * playHover), Mix(With(Color.white, 0.07f + (0.05f * hover)), _ui.Hue, playHover));
        Icon(new Vector2(play.center.x + 1, play.center.y), 13, "play", Mix(Text2, Ink, playHover));

        var x = box.x + 12;
        var right = play.x - 10;
        // 保留的小旗子：标上时弹出来，结果文字跟着往右让
        var pop = Motion.Animate(Name("replay:flag:", id), run.Keep ? 1 : 0, Motion.Toggle);
        if (pop > 0.01f)
        {
            Icon(new Vector2(x + 6, box.y + 19), 13 * Mathf.Max(0, pop), "flag", _ui.HueLight);
            x += 18 * Mathf.Clamp01(pop);
        }

        var accuracy = run.Accuracy > 0 ? Accuracy(run) : string.Empty;
        var accW = accuracy.Length > 0 ? Measure(accuracy, 13, Face.Mono, true).x + 4 : 0;
        Label(new Rect(right - accW, box.y + 8, accW, 22), accuracy, 13, Text, Face.Mono, true);
        var tag = run.Path.Length == 0 ? Lang.T("未保存") : newest ? Lang.T("最近") : null;
        var tagW = tag != null ? Measure(tag, 11, Face.Body, true).x + 22 : 0;
        var resultW = right - accW - 8 - x - tagW;
        var result = Ellipsize(EndText(run), 14, resultW, Face.Body, true);
        Label(new Rect(x, box.y + 8, resultW, 22), result, 14, ResultColor(run), bold: true);
        if (tag != null)
        {
            Ui.Tag(new Vector2(x + Measure(result, 14, Face.Body, true).x + 8, box.y + 9), tag, _ui.Hue);
        }

        var time = run.RecordedAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        var timeW = Measure(time, 12, Face.Mono).x + 10;
        Label(new Rect(box.x + 12, box.y + 32, timeW, 18), time, 12, Text3, Face.Mono);
        var bar = new Rect(right - 90, box.y + 39, 90, 5);
        var fromW = bar.x - 8 - (box.x + 12 + timeW);
        Label(new Rect(box.x + 12 + timeW, box.y + 32, fromW, 18), Ellipsize(StartText(run), 12, fromW), 12, Text3);
        ProgressBar(bar, run, 3);
    }

    /// <summary>结果的文字颜色：通关偏绿、死亡偏红、退出灰（和正文混一点，深色底上不刺眼）。</summary>
    private static Color ResultColor(ReplaySummary run) => Mix(run.Won ? Ok : run.Died ? Danger : Text3, Text, 0.35f);

    /// <summary>这一局从哪里开始、倍速（从头、原速时为空）。</summary>
    private static string StartText(ReplaySummary run)
    {
        var from = run.StartFloor > 0 ? Lang.T("从第 {0} 块开始", run.StartFloor) : string.Empty;
        if (Math.Abs(run.Speed - 1) <= 1e-3)
        {
            return from;
        }

        var speed = run.Speed.ToString("0.##", CultureInfo.InvariantCulture);
        return from.Length > 0 ? Lang.T("{0}，{1} 倍速", from, speed) : Lang.T("{0} 倍速", speed);
    }

    /// <summary>
    /// 回放页的键盘：↑ ↓ 在中间一栏换一局，Enter 观看（从头开始）；搜索框里按 Esc 先清空，再按一次离开搜索框。
    /// 在别的输入框里打字、正在录快捷键时不管。
    /// </summary>
    private void ReplayKeys()
    {
        var e = Event.current;
        if (e.type != EventType.KeyDown || !Visible || _wizard >= 0 || _view != View.Detail || _category != Category.Replay || RecordingReplayKey)
        {
            return;
        }

        if (_replayQueryFocused)
        {
            if (e.keyCode == KeyCode.Escape)
            {
                if (_replayQuery.Length > 0)
                {
                    _replayQuery = string.Empty;
                }
                else
                {
                    GUIUtility.keyboardControl = 0;
                }

                e.Use();
            }

            return;
        }

        if (GUIUtility.keyboardControl != 0 || _replaySelected == null || _replayShown.Count == 0)
        {
            return;
        }

        if (e.keyCode is KeyCode.UpArrow or KeyCode.DownArrow)
        {
            var index = _replayShown.FindIndex(r => RunId(r) == RunId(_replaySelected));
            var next = Mathf.Clamp(index + (e.keyCode == KeyCode.DownArrow ? 1 : -1), 0, _replayShown.Count - 1);
            _replayRun = RunId(_replayShown[next]);
            _replayConfirm = string.Empty;
            _replayScrollToRun = true;
            e.Use();
        }
        else if (e.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
        {
            e.Use();
            Watch(_replaySelected);
        }
    }
}
