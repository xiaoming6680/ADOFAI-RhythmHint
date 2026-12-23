using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 曲库（照示意页 v2 第 1 页还原，2026-12-14 用户：「尽量做得更还原一些」）：一屏只有一个主角——选中的这一关。
/// 背景是这一关模糊的试听图铺满整个窗口，左边压暗、往右透出颜色，左右连成一片；左边滚轮式列表（选中的一行放大，用这一关的颜色渐变打底，
/// 左边一道亮条，越远越淡越靠右，上下两端渐隐），每行左边是难度图标；右边主角区见 EditorLayer.LibraryHero.cs。
/// 两个分页：最近编辑（现在所在的关卡排第一）、自制关卡（文档里的 Worlds 和创意工坊订阅的）。
/// 不画投影（2026-12-14 用户：不要加阴影）。
/// </summary>
internal sealed partial class EditorLayer
{
    private const string SearchField = "rh-ed-search";

    /// <summary>列表一行的高度（选中的一行 128）和行距（示意页 .wi：84、92）。</summary>
    private const float RowHeight = 84;

    private const float RowStep = 92;

    /// <summary>顶栏高度和左右留白（示意页 .top2：96、56）。</summary>
    private const float TopBar = 96;

    private const float SidePad = 56;

    private IReadOnlyList<RecentLevel> _recent = Array.Empty<RecentLevel>();
    private readonly List<LibEntry> _tabEntries = new(); // 当前分页的全量结果。输入时只过滤，不重建条目或重算重名。
    private readonly List<LibEntry> _entries = new();
    private int _libTab;
    private int _firstTab;
    private readonly List<(string Label, string Count, float Width, float CountWidth)> _tabSizes = new();
    private int _libSelected;
    private string? _returnToLevel;
    private string _libQuery = string.Empty;
    private (int Tab, IReadOnlyList<LibraryLevel> Levels, IReadOnlyList<RecentLevel> Recent, LibEntry? Current, List<string> Folders, string Language) _entriesKey;
    private string? _entriesQuery;
    private List<string> _folderTabs = new();   // 常用文件夹（分页 2 起）
    private string _folderTabsFor = "\0";
    private string _libCardFor = string.Empty; // _libCard 是哪一关的卡片（换了选中的关卡就作废，见 Hero）
    private string? _libCard;        // 选中的手序卡片：文件名；空串是新建；null 是游戏会用的那份
    private float _filesAt = float.NegativeInfinity; // 上次按歌分组手序文件的时间（列目录要读盘，两秒最多一次）
    private Dictionary<string, List<FingeringCandidate>> _filesBySong = new();
    private static readonly List<FingeringCandidate> NoCards = new();
    private bool _focusSearch;
    private float _lastRowClick;
    private int _lastRowIndex = -1;
    private float _listAt = -10;     // 列表这一批开始搭的时间（打开、换分页、搜索）

    // 主角区：现在是哪一关、从什么时候开始搭；上一关（淡出中）
    private LibEntry? _hero;
    private float _heroAt = -10;
    private LibEntry? _heroPrev;
    private float _heroPrevAge;
    private bool _browsingFast;
    private int _warmIndex;
    private readonly HashSet<LibEntry> _warmedRows = new();
    private Rect _heroCover;          // 大封面这一帧画在哪（换到编辑页时封面从这里飞走）

    // 换到编辑页时封面从哪飞、等载入的是哪一关
    private Rect? _flySource;

    // 现在所在的关卡（每帧只读一次）和它的谱面指纹（仅在手序卡片要比较时取）
    private int _currentFrame = -1;
    private LibEntry? _currentEntry;
    private LevelSnapshot? _entrySnapshot;
    private string? _chartPrint;
    // 手序卡、分享导入都按需读取。长谱指纹会遍历全部按键，返回曲库时复用同一编辑快照。
    private string _currentChart => _entrySnapshot == null ? string.Empty
        : _chartPrint ??= _session != null && ReferenceEquals(_entrySnapshot, _session.Snapshot)
            ? _session.Chart : CustomFingering.ChartPrint(_entrySnapshot.Hits);

    /// <summary>列表里的一关：关卡文件（官方关卡是编号）、显示的名字（去掉了富文本标签）、曲库里读到的信息（最近编辑里不在曲库的为 null）。</summary>
    private sealed class LibEntry
    {
        public LibEntry(string path, string song, string artist, LibraryLevel? level, bool current)
        {
            Path = path;
            (Song, Artist, Charter) = LibraryLevel.LibraryLabel(path, song, artist, level?.Header);
            Level = level;
            Current = current;
            SongKey = CustomFingering.SongKey(song, artist);
        }

        public LibEntry(LibraryLevel level, bool current)
        {
            Path = level.Path;
            (Song, Artist, Charter) = level.Search;
            Level = level;
            Current = current;
            SongKey = level.SongKey;
        }

        public string Path { get; }

        public string Song { get; }

        /// <summary>列表里有同名的几关时用来区分的一行（谱师，或所在文件夹）；不重名时为空。</summary>
        public string Extra { get; set; } = string.Empty;

        public string Artist { get; }

        public string Charter { get; }

        public LibraryLevel? Level { get; }

        public bool Current { get; }

        public string SongKey { get; }

        private string? _tierMotion;
        public string TierMotion => _tierMotion ??= "ed:tierin:" + Path;

        private HeroData? _details;
        public HeroData Details => _details ??= new HeroData();

        /// <summary>这一关的颜色：试听图的平均色，没有试听图时按名字定的。</summary>
        private Color? _nameHue;
        public Color Hue => Level != null && Level.Palette != null ? Level.Hue : _nameHue ??= LevelLibrary.NameHue(Song + Artist);
    }

    // 只给打开过右侧详情的关卡留出标题排版和统计数据的空间。
    private sealed class HeroData
    {
        public (LevelStats Stats, int Cards) MetricsKey;
        public List<(float Value, Func<float, string> Format, string Label)>? Metrics;
        public float TitleWidth;
        public string Title = "";
        public string? Subtitle;
        public float TitleHeight;
        public int TitleSize;

    }

    /// <summary>回到曲库。fromEdit：从编辑页返回，封面从顶栏飞回大封面的位置。</summary>
    private void ShowLibrary(bool fromEdit = false)
    {
        if (_toastDo != null) DismissToast();
        ResetFieldState();
        _returnToLevel = fromEdit ? _session?.LevelPath : null;
        _lastRowIndex = -1;
        if (fromEdit && _session != null && !Motion.Reduced)
        {
            var level = _session.Artwork;
            BeginCoverFlight(false, null, level, level.Hue);
        }
        else
        {
            _coverMoving = false;
        }

        _page = Page.Library;
        _scanAfter = Time.unscaledTime + 1.2f;
        _pageAt = Mathf.Max(_pageAt, Now);
        _listAt = _pageAt;
        _hero = null;
        _heroPrev = null;
        _player?.ReleaseMusic();
        _library.Refresh();
        try
        {
            var file = EditSession.RecentFile;
#if RHYTHMHINT_DEV
            file = AutoShot.HistoryInput(file);
#endif
            _recent = new EditRecent(file).Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _recent = Array.Empty<RecentLevel>();
        }

        _entriesKey.Tab = -1;
        if (_recent.Count == 0 && _session == null)
        {
            _libTab = 1;
        }
    }

    private void LibraryChanged() => _entriesKey.Tab = -1;

    /// <summary>按分页和搜索词列出这一页的关卡（变了才重排，列表重新一行行进来）。</summary>
    private void BuildEntries()
    {
        FolderTabs(); // 从文件浏览器增删常用目录时，先校正选择，再按它筛选。
        var current = CurrentLevelEntry();

        // 每帧都要比（不拼字符串，免得每帧产生垃圾）
        var key = (_libTab, _library.Levels, _recent, current, _folderTabs, Lang.Current);
        var rebuild = key != _entriesKey;
        if (!rebuild && _libQuery == _entriesQuery)
        {
            return;
        }

        // F9 可以绕过曲库直接编辑。只在返回的第一次重建时优先选中刚编辑的关卡。
        var selectedPath = _returnToLevel ?? (_libSelected >= 0 && _libSelected < _entries.Count ? _entries[_libSelected].Path : current?.Path);
        if (rebuild)
        {
            BuildTab(current);
            _entriesKey = key;
        }
        _entriesQuery = _libQuery;
        _entries.Clear();
        var q = _libQuery.Trim();
        if (q.Length == 0) _entries.AddRange(_tabEntries);
        else
        {
            foreach (var entry in _tabEntries)
                if (Has(entry.Song, q) || Has(entry.Artist, q) || Has(entry.Charter, q))
                    _entries.Add(entry);
        }
        var found = -1;
        if (selectedPath != null)
        {
            var selected = Normal(selectedPath);
            for (var i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (_libTab == 0 ? SamePath(entry.Path, selectedPath)
                    : string.Equals(entry.Level!.SearchPath, selected, StringComparison.OrdinalIgnoreCase))
                {
                    found = i;
                    break;
                }
            }
        }
        if (_returnToLevel != null && found < 0 && (_libTab != 0 || _libQuery.Length != 0))
        {
            // 原分页或搜索条件挡住了目标，改到包含当前关卡的最近编辑页。最多重建一次。
            _libTab = 0;
            _libQuery = string.Empty;
            BuildEntries();
            return;
        }

        if (found < 0 && _returnToLevel != null && _session != null)
        {
            // 关卡快照和最近记录都还没就绪时，先用正在编辑的资料占位。
            _entries.Insert(0, new LibEntry(_returnToLevel, _session.Doc.Song, _session.Doc.Artist, _library.Find(_returnToLevel), false));
        }

        _returnToLevel = null;
        _libSelected = found >= 0 ? found : 0;
        _warmedRows.Clear();
        _warmIndex = 0;
        Motion.Set("ed:wheel", _libSelected);
        _listAt = Mathf.Max(_listAt, Now - 0.05f);

        static bool Has(string text, string q) => text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void BuildTab(LibEntry? current)
    {
        _tabEntries.Clear();
        if (_libTab == 0)
        {
            if (current != null)
            {
                current.Extra = string.Empty;
                _tabEntries.Add(current);
            }
            foreach (var r in _recent)
                if (current == null || !SamePath(r.LevelPath, current.Path))
                    _tabEntries.Add(new LibEntry(r.LevelPath, r.Song, r.Artist, _library.Find(r.LevelPath), false));
        }
        else
        {
            var root = _libTab >= 2 && _libTab - 2 < _folderTabs.Count ? FolderRoot(_folderTabs[_libTab - 2]) : null;
            var here = current != null ? Normal(current.Path) : null;
            foreach (var level in _library.Levels)
                if (root == null || level.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    _tabEntries.Add(new LibEntry(level, string.Equals(level.SearchPath, here, StringComparison.OrdinalIgnoreCase)));
        }
        MarkSameNames(_tabEntries);
    }

    /// <summary>
    /// 现在所在的关卡（打开编辑器时在关卡里）：排在最近编辑第一个。每帧只读一次。
    /// 顺便记下这一关的估算难度、时长和按键数（<see cref="LevelLibrary.Remember"/>），以后不在这一关时曲库也能显示。
    /// </summary>
    private LibEntry? CurrentLevelEntry()
    {
        if (_currentFrame == Time.frameCount)
        {
            return _currentEntry;
        }

        _currentFrame = Time.frameCount;
        var snapshot = Main.Overlay?.Current.Snapshot;
        if (snapshot == null || !GameReader.TryGetLevel(out _, out _) || !GameReader.HasEditorLevel())
        {
            _currentEntry = null;
            _entrySnapshot = null;
            return null;
        }

        var path = LevelPathNow();
        var level = _library.Find(path);
        // 关卡不在曲库时 level 也会一直是 null；此时同样不需要每帧对整首谱重新算指纹。
        if (_currentEntry != null && ReferenceEquals(snapshot, _entrySnapshot) &&
            string.Equals(path, _currentEntry.Path, StringComparison.Ordinal) && ReferenceEquals(_currentEntry.Level, level))
        {
            if (!ADOBase.isLevelEditor && snapshot.RatingChart?.ReadyKey is { } key && _library.StatsOf(path).TufKey != key)
                RememberRating(path, snapshot);
            return _currentEntry;
        }

        _entrySnapshot = snapshot;
        if (path.Length > 0) RememberRating(path, snapshot);
        _currentEntry = path.Length == 0 ? null : new LibEntry(path, snapshot.Info.Song, snapshot.Info.Artist, level, true);
        _chartPrint = null;
        return _currentEntry;
    }

    /// <summary>当前关卡用内存里的谱，磁盘条目仅采信文件版本相符且仍有效的官方评级。</summary>
    private LevelDifficulty DifficultyOf(LibEntry entry)
    {
        if (!Main.Settings.ShowDifficulty) return default;
        if (entry.Current && Main.Overlay?.Current.Snapshot is { } snapshot) return snapshot.Difficulty;
        var stats = _library.StatsOf(entry.Path);
        var official = _library.Current(entry.Path, stats) ? Main.Overlay?.Ratings.Get(stats.TufKey) : null;
        return new LevelDifficulty(stats.Tier, official);
    }

    private void LibraryKeys()
    {
        if (Pressed(KeyCode.UpArrow))
        {
            MoveSelection(-1);
        }
        else if (Pressed(KeyCode.DownArrow))
        {
            MoveSelection(1);
        }
        else if (Pressed(KeyCode.Space))
        {
            TogglePreview();
        }
        else if (Pressed(KeyCode.Return) || Pressed(KeyCode.KeypadEnter))
        {
            if (_libSelected >= 0 && _libSelected < _entries.Count)
            {
                StartEdit(_entries[_libSelected]);
            }
        }
        else if (Pressed(KeyCode.Tab))
        {
            SwitchTab((_libTab + 1) % (2 + FolderTabs().Count));
        }
        else if (Ctrl && Pressed(KeyCode.F))
        {
            _focusSearch = true;
        }
    }

    /// <summary>
    /// 常用文件夹各成一个分页（2026-12-14 用户：加入常用文件夹后，分类里应多出一个新的），只列这个文件夹里的关卡。
    /// 设置里的列表变了才重读。
    /// </summary>
    private List<string> FolderTabs()
    {
        if (_folderTabsFor != Main.Settings.EditorFolders)
        {
            var active = _libTab >= 2 && _libTab - 2 < _folderTabs.Count ? _folderTabs[_libTab - 2] : null;
            _folderTabsFor = Main.Settings.EditorFolders;
            _folderTabs = CommonFolders();
            if (active != null)
            {
                // 移除前面的标签时仍留在原来的目录，移除当前目录才回到自制关卡。
                var index = _folderTabs.FindIndex(path => SamePath(path, active));
                SwitchTab(index < 0 ? 1 : index + 2);
            }
        }

        return _folderTabs;
    }

    private static string FolderName(string folder)
    {
        var name = System.IO.Path.GetFileName(folder.TrimEnd('\\', '/'));
        return name.Length > 0 ? name : folder;
    }

    private static string FolderRoot(string folder) => folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

    /// <summary>不再把这个文件夹列为常用（文件不动）；正看着它的分页时回到「自制关卡」。</summary>
    private void RemoveFolderTab(string folder)
    {
        var folders = CommonFolders();
        folders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        SaveCommonFolders(folders);
        FolderTabs();
        _library.Refresh();
        Toast(Lang.T("已将 {0} 移出常用文件夹。", FolderName(folder)), true);
    }

    /// <summary>同名的几关：加一行区分（谱师不同时写谱师，否则写所在文件夹）。</summary>
    private static void MarkSameNames(List<LibEntry> entries)
    {
        if (entries.Count < 2) return;
        // 每首唯一曲名只记下第一次出现的位置，确实重名才需要列表。
        var first = new Dictionary<string, LibEntry>(entries.Count, StringComparer.OrdinalIgnoreCase);
        var duplicates = new Dictionary<string, List<LibEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (!first.TryGetValue(entry.Song, out var other))
            {
                first.Add(entry.Song, entry);
                continue;
            }
            if (!duplicates.TryGetValue(entry.Song, out var group))
                duplicates.Add(entry.Song, group = new List<LibEntry> { other });
            group.Add(entry);
        }
        var charters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var same in duplicates.Values)
        {
            charters.Clear();
            foreach (var e in same)
                if (!charters.Add(e.Charter)) break;
            foreach (var e in same)
            {
                e.Extra = charters.Count == same.Count && e.Charter.Length > 0
                    ? Lang.T("谱师 {0}", e.Charter)
                    : Lang.T("文件夹 {0}", FolderName(System.IO.Path.GetDirectoryName(e.Path) ?? e.Path));
            }
        }
    }

    private void SwitchTab(int tab)
    {
        if (tab == _libTab)
        {
            return;
        }

        _libTab = tab;
        _libCard = null;
        _listAt = Now;
    }

    // 在选曲停稳后逐帧预排附近曲目的文字，避免首次出现的字形全部挤在滚动那一帧。
    private void WarmNearby()
    {
        if (_warmIndex >= 48) return;
        var i = _warmIndex++;
        var ahead = i - i / 4 + 1;
        var row = _libSelected + (i % 4 == 3 ? -(i / 4 + 1) : ahead);
        if (row < 0 || row >= _entries.Count || !_warmedRows.Add(_entries[row])) return;
        var entry = _entries[row];
        // Unity 的测量缓存和实际绘制的字形缓存各自独立，透明预画一次包含首次出现的字符。
        var line = new Rect(0, 0, 1200, 32);
        Label(line, entry.Song, 25, Color.clear, Face.Display);
        Label(line, entry.Artist, 13, Color.clear);
        Label(line, entry.Charter, 18, Color.clear, Face.Display);
        Label(line, entry.Artist, 18, Color.clear, Face.Display);
    }

    private void MoveSelection(int delta)
    {
        if (_entries.Count == 0)
        {
            return;
        }

        _libSelected = Mathf.Clamp(_libSelected + delta, 0, _entries.Count - 1);
        _libCard = null;
    }

    private void LibraryPage(Rect whole)
    {
        if (_browsePicked is { } picked)
        {
            // 「打开文件」选中的关卡：和曲库里的一样载入、进编辑（打开后进「最近编辑」）
            _browsePicked = null;
            OpenFile(picked);
        }

        BuildEntries();
        var entry = _libSelected >= 0 && _libSelected < _entries.Count ? _entries[_libSelected] : null;
        // 换了一关：上一关留着淡出，这一关从现在开始搭
        if (entry?.Path != _hero?.Path)
        {
            _heroPrevAge = Now - _heroAt;
            _browsingFast = _hero != null && _heroPrevAge < 0.19f;
            _heroPrev = _hero;
            _hero = entry;
            _heroAt = _directSwap && _heroPrev == null ? _pageAt : Now;
            _warmIndex = 0;
        }

        // 背景：这一关封面颜色的几团柔光铺满整个窗口，换关卡时交叉淡化；左边列表那一栏平滑地压暗（示意页 .bgart + .bgshade）
        var swap = Settle(Phase(_heroAt, 0, 0.5f));
        Fill(whole, Base);
        if (_heroPrev != null && swap < 1)
        {
            Ambient(whole, PaletteOf(_heroPrev.Level, _heroPrev.Hue), 1 - swap);
        }

        if (_coverMoving && !_flightToEdit && entry?.Path != _coverPath)
        {
            _coverMoving = false; // 用户已经选中另一首，不把刚才的封面放到新曲名旁边
        }

        var hue = entry?.Hue ?? Ok;
        Ambient(whole, PaletteOf(entry?.Level, hue), _heroPrev == null ? (_directSwap ? 1 : Build(_pageAt, 0.05f, 0.8f)) : swap);
        LibraryShade(whole);

        var listW = Mathf.Min(560, whole.width * 0.3f);
        LibraryHeader(new Rect(SidePad, 0, whole.width - (SidePad * 2), TopBar));
        WheelList(new Rect(0, TopBar, SidePad + listW + 48, whole.height - TopBar), listW);
        var heroX = SidePad + listW + 104;
        var heroRect = new Rect(heroX, TopBar, whole.width - heroX - 64, whole.height - TopBar);
        if (entry == null)
        {
            EmptyLibrary(new Rect(heroRect.x, heroRect.y + 54, heroRect.width, heroRect.height - 54));
        }
        else
        {
            // 上一关往左淡出（不能点），这一关从右边进来
            if (Repaint && _heroPrev != null && swap < 1)
            {
                var interactive = _ui.Interactive;
                _ui.Interactive = false;
                var prev = _heroPrev;
                Shifted(-36 * swap, 0, 1 - Mathf.Clamp01(swap * 2.2f), () => Hero(prev, heroRect, -10, live: false));
                _ui.Interactive = interactive;
            }

            Hero(entry, heroRect, Mathf.Max(_heroAt, _pageAt), live: true);
        }

        if (Repaint && Now - _heroAt > 0.30f) WarmNearby();
        var legend = Build(_pageAt, 0.5f, 0.5f);
        Shifted(0, 0, legend, () =>
        {
            Legend(new Rect(SidePad + 22, whole.height - 52, listW, 24));

            // 键名在右上的快捷键列表里，这里只说明不必先试玩。
            var hint = Lang.T("在关卡编辑器中打开谱面后即可编辑手序，无需开始试玩。");
            Label(new Rect(whole.width - SidePad - 760, whole.height - 52, 760, 24), hint, 12, Text3, anchor: TextAnchor.MiddleRight);
        });
    }

    /// <summary>顶栏（示意页 .top2）：绿色圆角方块标志、标题、带数量的分页；右边搜索框（带 Ctrl F）和「Esc 返回游戏」。</summary>
    private void LibraryHeader(Rect r)
    {
        var left = Build(_pageAt, 0, 0.55f);
        var right = Build(_pageAt, 0.08f, 0.55f);
        Shifted(-24 * (1 - left), 0, left, () => HeaderLeft(r));
        Shifted(24 * (1 - right), 0, right, () => HeaderRight(r));
    }

    private static float SearchWidth(Rect r) => Mathf.Clamp(340 + (r.width - 1650) * 0.55f, 174, 340);

    private static float BackWidth() => 12 + 18 + 10 + Measure(Lang.T("返回游戏"), 14).x + 14;

    // 两端放不下所有目录时，按实际文字宽度翻页。键盘切换、打开目录或移除标签后也要看得到选中项。
    private (int First, int End) VisibleTabs(float space)
    {
        var count = _tabSizes.Count;
        _firstTab = Mathf.Clamp(_firstTab, 0, Mathf.Clamp(_libTab, 0, count - 1));
        var used = 0f;
        var end = _firstTab;
        while (end < count && (end == _firstTab || used + _tabSizes[end].Width + 6 <= space))
            used += _tabSizes[end++].Width + 6;
        if (_libTab >= end && _libTab < count)
        {
            _firstTab = _libTab;
            return VisibleTabs(space);
        }
        while (_firstTab > 0 && used + _tabSizes[_firstTab - 1].Width + 6 <= space)
            used += _tabSizes[--_firstTab].Width + 6;
        return (_firstTab, end);
    }

    // IMGUI 每帧会多次调用，没变的非可见分页无需反复裁字、测量、格式化。
    private (IReadOnlyList<LibraryLevel> Levels, IReadOnlyList<RecentLevel> Recent, LibEntry? Current, List<string> Folders, string Language) _tabLayout;
    private float _tabsWidth;

    private float TabWidths(List<string> folders)
    {
        var key = (_library.Levels, _recent, CurrentLevelEntry(), folders, Lang.Current);
        if (key == _tabLayout) return _tabsWidth;
        // 当前关卡已在最近编辑里时不重复计数（2026-12-14 主会话审查：数量多算 1）
        var current = 0;
        if (CurrentLevelEntry() is { } here)
        {
            current = 1;
            foreach (var seen in _recent)
            {
                if (SamePath(seen.LevelPath, here.Path))
                {
                    current = 0;
                    break;
                }
            }
        }
        var counts = FolderCounts(folders, _library.Levels);
        var needed = 0f;
        _tabSizes.Clear();
        for (var i = 0; i < 2 + folders.Count; i++)
        {
            var folder = i >= 2 ? folders[i - 2] : null;
            var label = i == 0 ? Lang.T("最近编辑") : i == 1 ? Lang.T("自制关卡") : Ellipsize(FolderName(folder!), 15, 180);
            var count = (i == 0 ? _recent.Count + current : i == 1 ? _library.Levels.Count : counts[i - 2]).ToString(CultureInfo.InvariantCulture);
            var lw = Mathf.Max(Measure(label, 15).x, Measure(label, 15, Face.Body, true).x);
            var cw = Measure(count, 12, Face.Mono).x;
            var width = 16 + lw + 6 + cw + (folder == null ? 16 : 36);
            _tabSizes.Add((label, count, width, cw));
            needed += width + 6;
        }

        _tabLayout = key;
        return _tabsWidth = needed;
    }

    private void HeaderLeft(Rect r)
    {
        var cy = r.center.y;
        var logo = new Rect(r.x, cy - 15, 30, 30);
        Gradient(logo, new Color(0.49f, 0.94f, 0.71f), new Color(0.13f, 0.66f, 0.63f), 9);
        Icon(logo.center, 17, "pen", Ink);
        var title = Lang.T("手序编辑器");
        var x = logo.xMax + 12;
        if (r.width >= 1280)
        {
            var tw = Measure(title, 18, Face.Display).x;
            Label(new Rect(x, cy - 20, tw + 4, 40), title, 18, Text, Face.Display);
            x += tw + 24;
        }
        var onX = 0f;
        var onW = 0f;
        var folders = FolderTabs();
        var importing = ImportBusy;
        var import = importing ? Lang.T("处理中…") : Lang.T("导入");
        var importWidth = Ui.ButtonWidth(import, "download");
        var openWidth = Measure(Lang.T("打开关卡文件"), 14, Face.Body, true).x + 58;
        var searchLeft = r.xMax - BackWidth() - 72 - SearchWidth(r);
        var room = searchLeft - 16 - x - 22 - openWidth - 12 - importWidth;
        // 窄屏先缩短进度条。两侧翻页箭头和一个完整的常用分页共需约 240。
        var estimate = Mathf.Min(EstimateWidth(), Mathf.Max(128, room - 252));
        var space = room - (estimate > 0 ? estimate + 12 : 0);
        var needed = TabWidths(folders);
        var overflow = needed > space;
        var first = 0;
        var end = _tabSizes.Count;
        if (overflow)
        {
            space -= 84;
            (first, end) = VisibleTabs(space);
            var prev = new Rect(x, cy - 18, 36, 36);
            var next = new Rect(x + space + 42, cy - 18, 36, 36);
#if RHYTHMHINT_DEV
            using var previousInput = AutoShot.TabInput(-1, prev);
            using var nextInput = AutoShot.TabInput(-2, next);
#endif
            if (IconButton("ltabprev", prev, "prev", first > 0)) SwitchTab(first - 1);
            if (IconButton("ltabnext", next, "next", end < _tabSizes.Count)) SwitchTab(end);
            x += 42;
        }
        else _firstTab = 0;

        var actions = x + (overflow ? space + 42 : needed);
        for (var i = first; i < end; i++)
        {
            var folder = i >= 2 ? folders[i - 2] : null;
            var on = _libTab == i;
            var (label, count, width, cw) = _tabSizes[i];
            var tr = new Rect(x, cy - 20, Mathf.Min(space - 6, width), 40);
            var lw = tr.width - 16 - 6 - cw - (folder == null ? 16 : 36);
            if (tr.width < width) label = Ellipsize(label, 15, lw, bold: on);
#if RHYTHMHINT_DEV
            using var tabInput = AutoShot.TabInput(i, tr);
#endif
            var hover = _ui.Hover("ltab" + i, tr);
            Fill(tr, With(Color.white, 0.05f * hover), 10); // 悬停时出浅底（同示意页 .tabs2）
            Label(new Rect(tr.x + 16, tr.y, lw + 4, tr.height), label, 15, on ? Text : Mix(Text3, Text2, hover), bold: on);
            Label(new Rect(tr.x + 16 + lw + 6, tr.y, cw + 4, tr.height), count, 12, With(Text3, 0.7f), Face.Mono);
            if (folder != null)
            {
                // 悬停会在按下后淡出。每次事件都注册相同的两个控件，且点击区域不重叠。
                var close = new Rect(tr.xMax - 32, tr.y, 32, tr.height);
                var select = new Rect(tr.x, tr.y, tr.width - close.width, tr.height);
                _ui.KeyTip("ltab" + i, select, folder);
                var xh = _ui.Hover("ltabx" + i, close);
                var remove = _ui.Click(close, out var pressed);
                var choose = _ui.Click(select);
                Circle(close.center, 9, With(pressed ? Danger : Color.Lerp(Text3, Danger, xh), 0.5f + 0.5f * hover));
                Icon(close.center, 11, "close", Ink);
                if (remove)
                {
                    RemoveFolderTab(folder);
                    return;
                }
                if (choose) SwitchTab(i);
            }
            else if (_ui.Click(tr)) SwitchTab(i);

            if (on)
            {
                onX = tr.x + 16;
                onW = lw + 6 + cw;
            }

            x = tr.xMax + 6;
        }

        var fx = OpenFileButton(new Rect(actions + 22, cy - 20, openWidth, 40));
        var ir = new Rect(fx + 12, cy - 20, importWidth, 40);
        if (importing)
        {
            Icon(new Vector2(ir.x + 19, cy), 16, "spinner", Ok, Motion.Reduced ? 0 : Now * 210);
            Label(new Rect(ir.x + 34, ir.y, ir.width - 34, 40), import, 14, Text2);
        }
        else if (_ui.Button("openImport", ir, import, "download"))
        {
            _browserAnchor = ir.center;
            OpenImport();
        }
        _ui.KeyTip("openImport", ir, Lang.T("导入手序或分享包"));
        EstimateAll(new Rect(ir.xMax + 12, cy - 20, estimate, 40));

        // 选中的分页下面一道带光的绿线，换分页时滑过去、宽度跟着变
        var line = Motion.Selection(new Rect(onX, cy + 17, onW, 3), "ed:tabHead", "ed:tabTail", "ed:tabWidth");
        Glow(new Rect(line.x - 12, cy + 12, line.width + 24, 16), With(Ok, 0.5f));
        Fill(line, Ok, 2);
    }

    /// <summary>
    /// 「打开关卡文件」：紧跟在分页后面，绿色的浅底和描边、带文件夹图标（2026-12-14 用户：打开文件不应靠右，而且应显眼一点，
    /// 让玩家知道可以导入文件。原来是搜索框旁边一个灰色小字按钮）。
    /// </summary>
    private float OpenFileButton(Rect at)
    {
        var label = Lang.T("打开关卡文件");
        var r = at;
        var hover = _ui.Hover("lopen", r);
        var clicked = _ui.Click(r, out var pressed);
        var body = pressed ? new Rect(r.x, r.y + 1, r.width, r.height) : r;
        var ink = Color.Lerp(Ok, Color.white, 0.55f);
        Fill(body, With(Ok, 0.14f + (0.08f * hover) + (pressed ? 0.06f : 0)), 12);
        Stroke(body, With(Ok, 0.45f + (0.3f * hover)), 1, 12);
        Icon(new Vector2(body.x + 22, body.center.y), 16, "folder", ink);
        Label(new Rect(body.x + 40, body.y, body.width - 40, body.height), label, 14, ink, bold: true);
        if (clicked)
        {
            _browserAnchor = r.center;
            OpenBrowser();
        }

        return r.xMax;
    }

    private void HeaderRight(Rect r)
    {
        var cy = r.center.y;

        // 「返回游戏」：图标加文字，整块可点；同示意页 .ghost，平时没有底，悬停时出浅底（快捷键 Esc 悬停时提示）
        var back = Lang.T("返回游戏");
        var bw = BackWidth();
        var br = new Rect(r.xMax - bw, cy - 20, bw, 40);
        var hover = _ui.Hover("lback", br);
        var pressed = _ui.Click(br, out var down);
        var body = new Rect(br.x, br.y + (down ? 1 : 0), br.width, br.height);
        Fill(body, With(Color.white, 0.06f * hover), 12);
        Icon(new Vector2(body.x + 21, body.center.y), 17, "exit", Mix(Text2, Text, hover));
        Label(new Rect(body.x + 12 + 18 + 10, body.y, bw, body.height), back, 14, Mix(Text2, Text, hover));
        _ui.KeyTip("lback", br, "Esc");
        if (pressed)
        {
            Close();
            return;
        }

        // 快捷键列表：键盘图标，打开右边的抽屉
        var keys = new Rect(br.x - 12 - 40, cy - 20, 40, 40);
        if (_ui.Button("lkeys", keys, string.Empty, "keyboard", ButtonKind.Ghost))
        {
            OpenShortcuts();
        }

        _ui.KeyTip("lkeys", keys, Lang.T("快捷键"));

        // 搜索框（示意页 .searchmini：340×44；快捷键 Ctrl F 悬停时提示）
        var sw = SearchWidth(r);
        var search = new Rect(keys.x - 20 - sw, cy - 22, sw, 44);
        var focused = GUI.GetNameOfFocusedControl() == SearchField;
        var lit = Motion.Animate("ed:searchlit", focused ? 1 : 0, Motion.Feedback);
        var sh = _ui.Hover("lsearch", search);
        Fill(search, With(Color.white, 0.05f + (0.02f * sh) + (0.02f * lit)), 14);
        Stroke(search, Color.Lerp(With(Color.white, 0.07f + (0.04f * sh)), With(Ok, 0.7f), lit), 1, 14);
        Icon(new Vector2(search.x + 24, search.center.y), 16, "search", Mix(Text3, Text, lit));
        if (_libQuery.Length == 0 && !focused)
        {
            var hint = Lang.T("搜索曲名、曲师或谱师");
            if (Measure(hint, 14).x > search.width - 60) hint = Lang.T("搜索关卡");
            Label(new Rect(search.x + 44, search.y, search.width - 60, search.height), hint, 14, Text3);
        }

        if (_focusSearch && Event.current.type == EventType.Repaint)
        {
            _focusSearch = false;
            GUI.FocusControl(SearchField);
        }

        var q = _ui.TextField(SearchField, new Rect(search.x + 44, search.y, search.width - 60, search.height), _libQuery, 14, out _);
        if (q != _libQuery)
        {
            _libQuery = q;
        }

        _ui.KeyTip("lsearch", search, "Ctrl F");
    }

    /// <summary>
    /// 滚轮式列表（示意页 .wheel）：选中的一行在中间偏上、放大到 128 高，上下的行依次排开，越远越淡（每行 −20%，最淡 18%）、越往右缩（每行 14 像素）；
    /// 上下两端再渐隐（上 12%、下 18%）。滚轮、方向键换选中时整列弹簧滑动。
    /// </summary>
    private void WheelList(Rect area, float listW)
    {
        if (_entries.Count == 0)
        {
            return;
        }

        var e = Event.current;
        if (e.type == EventType.ScrollWheel && _ui.Interactive && area.Contains(e.mousePosition))
        {
            MoveSelection(e.delta.y > 0 ? 1 : -1);
            e.Use();
        }

        var wheel = Motion.Reduced ? _libSelected : Motion.Animate("ed:wheel", _libSelected, Motion.Disclosure);
        var center = area.y + (area.height * 0.366f);
        var first = Mathf.Max(0, Mathf.FloorToInt(wheel - 6));
        var last = Mathf.Min(_entries.Count - 1, Mathf.CeilToInt(wheel + 8));
        var since = Mathf.Max(_pageAt, _listAt);
        for (var i = first; i <= last; i++)
        {
            var d = i - wheel;
            var focus = Mathf.Clamp01(1 - Mathf.Abs(d));
            var h = Mathf.Lerp(RowHeight, 128, focus);
            var top = RowTop(center, d);
            var mid = top + (h / 2);
            var edge = Mathf.InverseLerp(area.y, area.yMax, mid);
            var mask = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, 0.12f, edge)) * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.82f, 1, edge)));
            var fade = Mathf.Max(0.18f, 1 - (Mathf.Abs(d) * 0.2f)) * mask;
            if (fade <= 0.01f)
            {
                continue;
            }

            // 一行行从左边滑进来：离选中的越远越晚
            var build = Build(since, Mathf.Min(Mathf.Abs(i - _libSelected), 6) * 0.022f, Motion.Page.Duration);
            var row = new Rect(SidePad + (Mathf.Abs(d) * 14), top, listW, h);
            // 画面和点击使用同一行矩形，不为每行每帧创建闭包。
            row.x -= Motion.Move(30 * (1 - build));
            var savedAlpha = Alpha;
            Alpha *= fade * build;
            if (Repaint) Row(_entries[i], i, row, focus);
            Alpha = savedAlpha;
            if (build > 0.5f && fade > 0.1f && _ui.Click(row))
            {
                if (_lastRowIndex == i && Time.unscaledTime - _lastRowClick < 0.35f)
                {
                    StartEdit(_entries[i]);
                }
                else if (i != _libSelected)
                {
                    _libSelected = i;
                    _libCard = null;
                }

                _lastRowClick = Time.unscaledTime;
                _lastRowIndex = i;
            }
        }
    }

    /// <summary>第 d 行（d 是离选中的距离，可以是小数）的上边：选中的一行顶在 center − 64，上面一行顶在 center − 156，下面一行在 center + 72，再往外每行 92。</summary>
    private static float RowTop(float center, float d)
    {
        if (d >= 1)
        {
            return center + 72 + ((d - 1) * RowStep);
        }

        if (d <= -1)
        {
            return center - 156 + ((d + 1) * RowStep);
        }

        return d >= 0 ? Mathf.Lerp(center - 64, center + 72, d) : Mathf.Lerp(center - 64, center - 156, -d);
    }

    /// <summary>
    /// 列表的一行（示意页 .wi）：左边估算难度图标（46，选中 64），曲名、曲师，右边状态圆点（选中时带文字）。
    /// 选中的一行用这一关的颜色往右渐变打底、一圈细亮边、左边一道带光的白条；没选中的悬停时出浅底。
    /// </summary>
    private void Row(LibEntry entry, int index, Rect row, float focus)
    {
        var hue = entry.Hue;
        var hover = _ui.Hover("lrow" + index, row);
        if (focus < 0.98f && hover > 0.01f)
        {
            Fill(row, With(Color.white, 0.04f * hover * (1 - focus)), 20);
        }

        if (focus > 0.02f)
        {
            var a = Alpha;
            Alpha = a * focus;
            Gradient(row, With(Color.Lerp(hue, Color.black, 0.15f), 0.42f), With(Color.white, 0.03f), 20);
            Stroke(row, With(Color.white, 0.12f), 1, 20);
            var bar = new Rect(row.x - 1, row.y + 22, 4, row.height - 44);
            Glow(new Rect(bar.x - 14, bar.y - 10, bar.width + 28, bar.height + 20), With(Color.white, 0.35f));
            Fill(bar, Color.white, 2);
            Alpha = a;
        }

        var x = row.x + 22;
        if (Main.Settings.ShowDifficulty)
        {
            var icon = Mathf.Lerp(46, 64, focus);
            // 刚估算出来的难度：图标从小到大淡入（Motion.Animate 新 id 直接在目标值，早就有难度的不动）
            var difficulty = DifficultyOf(entry);
            var tier = difficulty.Tier;
            var shown = Motion.Reduced ? 1 : Motion.Animate(entry.TierMotion, tier > 0 ? 1 : 0, Motion.Toggle);
            var grow = tier > 0 ? Mathf.Lerp(0.6f, 1, shown) : 1;
            var saved = Alpha;
            Alpha = saved * (tier > 0 ? Mathf.Lerp(0.3f, 1, shown) : 1);
            TierIcon(new Rect(x + (icon * (1 - grow) / 2), row.center.y - (icon * grow / 2), icon * grow, icon * grow), tier, tier <= 0 && _library.NoHits(entry.Path), difficulty.Official);
            Alpha = saved;
            x += icon + 18;
        }

        // 字号、基线和状态栏宽度都跟着滚轮的连续位置走，经过半格时不切换字形。
        var status = Status(entry);
        var showStatus = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.4f, 1, focus));
        var statusW = status.Text.Length > 0 ? Mathf.Lerp(10, Measure(status.Text, 12).x + 18, showStatus) : 0;
        var tw = row.xMax - 22 - statusW - 12 - x;
        var scale = Mathf.Lerp(18f / 25f, 1, focus);
        var at = new Vector2(x, row.center.y - Mathf.Lerp(4, 9, focus));
        var matrix = GUI.matrix;
        GUIUtility.ScaleAroundPivot(Vector2.one * scale, at);
        Label(new Rect(x, at.y - 17, tw / scale, 34), Ellipsize(entry.Song, 25, tw / scale, Face.Display), 25, Text, Face.Display);
        GUI.matrix = matrix;
        var sub = entry.Current ? Lang.T("{0}　当前关卡", entry.Artist) : entry.Artist;
        if (entry.Extra.Length > 0)
        {
            sub = sub.Length > 0 ? sub + "    " + entry.Extra : entry.Extra;
        }

        Label(new Rect(x, row.center.y + Mathf.Lerp(4, 8, focus), tw, 20), Ellipsize(sub, 13, tw), 13, Mix(Text3, Text2, focus));

        if (status.Text.Length > 0)
        {
            var dotX = row.xMax - 22 - statusW + 4;
            Circle(new Vector2(dotX, row.center.y), 4, status.Color);
            if (showStatus > 0.9f)
            {
                Label(new Rect(dotX + 10, row.y, statusW, row.height), status.Text, 12, With(Text3, Mathf.InverseLerp(0.9f, 1, showStatus)));
            }
        }
    }

    /// <summary>
    /// TUF 估算难度图标（DifficultyBadge，TUF 官方图标，CC BY 4.0）；还没有估算时画一个写着「未估算」的浅色圆角块（示意页 .nod），
    /// 估算过、没有要按的砖时（<paramref name="noHits"/>）同样的块里写「无可按砖块」。
    /// </summary>
    private static void TierIcon(Rect r, int tier, bool noHits = false, TufRating? official = null)
    {
        if (official is { HasIcon: false })
        {
            DifficultyBadge.DrawSpecial(r, official);
            return;
        }

        if (tier > 0 && DifficultyBadge.IconFor(tier) is { } icon)
        {
            Picture(r, icon);
            return;
        }

        if (tier > 0)
        {
            Label(r, DifficultyTiers.Name(tier), 15, Text, Face.Mono, true, TextAnchor.MiddleCenter); // 图标资源缺失时写档位名
            return;
        }

        Fill(r, With(Color.white, 0.06f), r.width * 0.26f);
        if (!noHits)
        {
            Label(r, Lang.T("未估算"), 12, With(Text3, 0.8f), anchor: TextAnchor.MiddleCenter);
            return;
        }

        // 块只有 46–64 宽：一行放不下时缩到 11 号换行
        var text = Lang.T("无可按砖块");
        var inner = new Rect(r.x + 4, r.y, r.width - 8, r.height);
        if (Measure(text, 12).x <= inner.width)
        {
            Label(inner, text, 12, With(Text3, 0.8f), anchor: TextAnchor.MiddleCenter);
        }
        else
        {
            Label(inner, SpacedLines(text, 11, inner.width), 11, With(Text3, 0.8f), anchor: TextAnchor.MiddleCenter, wrap: true);
        }
    }

    private static readonly Dictionary<(string, int), string> SpaceBreaks = new();

    /// <summary>
    /// 有空格的字（英、韩文）在空格处断成几行，每行不超过 width；Unity 换行对韩文按字断，所以自己断。
    /// 没有空格的（中、日文）原样返回，交给 Unity 按字换行。结果按字和宽度记住（选中时块的宽度在动，最多十几种宽度）。
    /// </summary>
    private static string SpacedLines(string text, int size, float width)
    {
        var key = (text, Mathf.FloorToInt(width));
        if (SpaceBreaks.TryGetValue(key, out var shown))
        {
            return shown;
        }

        var lines = new List<string>();
        var line = string.Empty;
        foreach (var word in text.Split(' '))
        {
            var tryLine = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && Measure(tryLine, size).x > width)
            {
                lines.Add(line);
                line = word;
            }
            else
            {
                line = tryLine;
            }
        }

        lines.Add(line);
        return SpaceBreaks[key] = string.Join("\n", lines);
    }

    /// <summary>行尾的小圆点：有专属手序（绿）、有没保存的修改（橙，只认得出这次运行打开过的关卡）。</summary>
    private (string Text, Color Color) Status(LibEntry entry)
    {
        if (_session != null && SamePath(_session.LevelPath, entry.Path) && _session.Dirty)
        {
            return (Lang.T("有未保存的修改"), Warn);
        }

        return CardsFor(entry).Count > 0 ? (Lang.T("有专属手序"), Ok) : (string.Empty, Ok);
    }

    /// <summary>手序文件夹里认得出是这首歌的手序（按曲师和曲名比）。每帧每行都要问，文件夹两秒最多读一次。</summary>
    private List<FingeringCandidate> CardsFor(LibEntry entry)
    {
        if (Time.unscaledTime - _filesAt > 2 && (float.IsNegativeInfinity(_filesAt) || Now - _heroAt > 0.32f) && Main.Overlay != null)
        {
            _filesAt = Time.unscaledTime;
            var files = Main.Overlay.Fingerings.EditorFiles();
            _filesBySong = files.GroupBy(f => CustomFingering.SongKey(f.File.Song, f.File.Artist)).ToDictionary(g => g.Key, g => g.ToList());
        }

        return _filesBySong.TryGetValue(entry.SongKey, out var list) && entry.SongKey != "|" ? list : NoCards;
    }

    private void EmptyLibrary(Rect r)
    {
        string title;
        string body;
        if (_library.Scanning)
        {
            title = Lang.T("正在读取自制关卡");
            body = Lang.T("关卡较多时需要数秒。");
        }
        else if (_libQuery.Trim().Length > 0)
        {
            title = Lang.T("未找到匹配的关卡");
            body = Lang.T("请更换搜索词，或清空搜索框。");
        }
        else if (_libTab == 0)
        {
            title = Lang.T("尚无编辑过的关卡");
            body = Lang.T("可在「自制关卡」中选择关卡开始编辑，也可在关卡中直接打开手序编辑器编辑当前关卡。");
        }
        else
        {
            title = Lang.T("未找到自制关卡");
            body = Lang.T("可点击「打开关卡文件」选择任意文件夹中的关卡，并可将其加入常用文件夹；也可订阅创意工坊关卡。");
        }

        var p = Build(_pageAt, 0.1f, 0.6f);
        Shifted(24 * (1 - p), 0, p, () =>
        {
            Logo(new Rect(r.x, r.y + 40, 52, 44), _library.Scanning ? 1 : 0);
            Label(new Rect(r.x, r.y + 110, r.width, 40), title, 25, Text, Face.Display);
            Label(new Rect(r.x, r.y + 160, Mathf.Min(r.width, 640), 60), body, 14, Text3, wrap: true, anchor: TextAnchor.UpperLeft);
            if (_library.Error.Length > 0)
            {
                Label(new Rect(r.x, r.y + 230, r.width, 24), Lang.T("读取关卡时出错：{0}", _library.Error), 13, Danger);
            }
        });
    }

    /// <summary>左下角的图例（示意页 .libfoot）。</summary>
    private static void Legend(Rect r)
    {
        var x = r.x;
        foreach (var (label, color) in new[] { (Lang.T("有专属手序"), Ok), (Lang.T("有未保存的修改"), Warn) })
        {
            Circle(new Vector2(x + 4, r.center.y), 4, color);
            Label(new Rect(x + 14, r.y, 200, r.height), label, 12, With(Text3, 0.8f));
            x += Measure(label, 12).x + 36;
        }
    }

    /// <summary>小键帽（Esc、Ctrl F、Enter）：圆角浅底上等宽粗体字。</summary>
    private static void LibKey(Rect r, string key, Color text, Color back)
    {
        Fill(r, back, 6);
        Label(r, key, 12, text, Face.Mono, true, TextAnchor.MiddleCenter);
    }

    /// <summary>开始编辑：现在所在的关卡直接进编辑；别的关卡让游戏载入，载入好了再进（见 TickLoading）。封面从大封面飞走。</summary>
    /// <summary>编辑「打开文件」选中的关卡：曲库里认得出就用曲库的信息，否则先用文件夹名当曲名（载入后换成关卡里的）。</summary>
    private void OpenFile(string path)
    {
        var level = _library.Find(path);
        var current = CurrentLevelEntry();
        if (_browseForPlay is { } name)
        {
            _browseForPlay = null;
            var entry = current != null && SamePath(current.Path, path) ? current
                : new LibEntry(path, level?.Header.Song ?? Path.GetFileNameWithoutExtension(path), level?.Header.Artist ?? "", level, false);
            StartLevel(entry, name, true);
            return;
        }

        if (current != null && SamePath(current.Path, path))
        {
            StartEdit(current);
            return;
        }

        var folder = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty) ?? string.Empty;
        StartEdit(new LibEntry(path, level?.Header.Song ?? folder, level?.Header.Artist ?? string.Empty, level, false));
    }

    private void StartEdit(LibEntry entry)
    {
        // 没点卡片：用游戏这一关会用的那份。点过的卡片必须是这一关的（2026-12-14 主会话审查：搜索把选中换成 B 以后，
        // 仍用 A 的卡片打开 B，保存时把 A 的手序覆盖）
        var prefer = _libCardFor == entry.Path ? _libCard : null;
        if (prefer is { Length: > 0 } && !CardsFor(entry).Exists(f => f.Name == prefer))
        {
            prefer = null;
        }

        StartLevel(entry, prefer, false);
    }

    private void StartLevel(LibEntry entry, string? prefer, bool play)
    {
        _flySource = !play && _hero != null && SamePath(_hero.Path, entry.Path) ? _heroCover : null;
        if (entry.Current && Main.Overlay?.Current.Snapshot is { } snapshot && GameReader.TryGetLevel(out var level, out _))
        {
            if (play && prefer != null) UseForPlay(entry.Path, prefer, snapshot);
            else OpenLevel(snapshot, level, prefer, entry.Path);
            return;
        }

        if (ReplayPlayer.Active)
        {
            Toast(Lang.T("请先退出回放。"), false);
            return;
        }

        // 游戏的关卡编辑器里只能编辑本关：换关卡会换场景，关卡编辑器里没保存的改动全丢（2026-12-14 主会话审查）
        if (ADOBase.isLevelEditor)
        {
            Toast(Lang.T("在关卡编辑器中只能编辑当前关卡。如需编辑其他关卡，请先保存并退出关卡编辑器。"), false);
            return;
        }

        var internalLevel = ReplayApi.IsInternalLevel(entry.Path);
        if (!internalLevel && !File.Exists(entry.Path))
        {
            Toast(Lang.T("未找到关卡文件：{0}", entry.Path), false);
            return;
        }

        _player?.ReleaseMusic();
        _session?.WriteDrafts(force: true);

        // 盖上统一的加载界面，盖满后才让游戏换关卡；载入好、进了编辑（或失败、超时回曲库）后揭开
        Cover(CustomFingering.PlainText(entry.Song), Lang.T("正在载入关卡"), () => LoadLevel(entry, prefer, internalLevel, play), () => _loadingPath == null, LoadProgress);
    }

    /// <summary>加载条：等游戏读谱读歌时慢慢往前走，关卡就绪后跳到大半，进了编辑页填满。</summary>
    private float LoadProgress() =>
        _loadingPath == null ? 1 : ReplayApi.LevelReady() ? 0.8f : Mathf.Min(0.65f, 0.15f + ((Time.unscaledTime - _loadingSince) * 0.12f));

    /// <summary>加载界面盖满以后让游戏载入关卡，载入好了再进编辑（见 TickLoading）；页面等揭开时再搭。</summary>
    private void LoadLevel(LibEntry entry, string? prefer, bool internalLevel, bool play)
    {
        DeferPage();
        _loadingPath = entry.Path;
        _loadingPrefer = prefer;
        _loadingForPlay = play;
        _loadingSince = Time.unscaledTime;
        try
        {
            if (internalLevel)
            {
                ReplayApi.LoadInternalLevel(entry.Path);
            }
            else
            {
                ReplayApi.LoadCustomLevel(entry.Path);
            }

            Main.Mod.Logger.Log($"手序编辑器：载入关卡 {entry.Path}");
        }
        catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException or ArgumentException)
        {
            // 游戏这时不能换关卡（场景正在切换）：回曲库说明
            _loadingPath = null;
            Main.Mod.Logger.Warning($"手序编辑器：载入关卡失败：{ex.Message}");
            Toast(Lang.T("无法载入关卡：{0}", ex.Message), false);
        }
    }

    /// <summary>在资源管理器里打开关卡所在的文件夹。</summary>
    private void Reveal(string folder) => Explore("\"" + folder + "\"");

    /// <summary>在资源管理器里打开文件所在的文件夹并选中这个文件（手序卡片的「在文件夹中显示」）。</summary>
    private void RevealFile(string file) => Explore("/select,\"" + file + "\"");

    private void Explore(string arguments)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Toast(Lang.T("无法打开文件夹：{0}", ex.Message), false);
        }
    }
}
