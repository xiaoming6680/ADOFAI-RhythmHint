using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>编辑一种键数：文档、撤销记录、套上的进度（可放弃）、选中的音符和检查器里点选的键。</summary>
internal sealed class EditTab
{
    public EditTab(SessionVariant variant)
    {
        Doc = EditDocument.FromVariant(variant);
        Selected = new EditSelection(Doc);
        History = new EditHistory(Doc);
        References = variant.AdditionalReferences;
    }

    public EditDocument Doc { get; }

    public Dictionary<string, IReadOnlyList<PlannedNote>> References { get; }

    public EditHistory History { get; }

    /// <summary>打开时自动套上的进度（顶上提示里可以放弃）；放弃或之后保存了为 null。</summary>
    public DraftRestore? Restored { get; set; }

    /// <summary>
    /// 硬盘上有一份对不上的旧进度、玩家还没选恢复或放弃（「发现未保存的编辑进度」弹窗按 Esc 关掉、或没选就离开）：这时不写这份进度，
    /// 免得旧进度被新改动覆盖（2026-12-14 主会话审查：按 Esc 关掉后改一处，约 1.5 秒后旧进度就没了）。选了以后才恢复写。
    /// </summary>
    public EditDraft? PendingRestore { get; set; }

    /// <summary>同一份编辑稿只在初次打开时提示补齐情况，来回切键数不打断编辑。</summary>
    public bool RepairPromptShown { get; set; }

    /// <summary>下次离开或保存时，把这一版放进网页曲库。与游戏自己的进度文件分开。</summary>
    public bool WebCopyPending { get; set; } = true;

    /// <summary>选中的音符（按时间排）。</summary>
    public EditSelection Selected { get; }

    /// <summary>Shift 连选的起点。</summary>
    public int Anchor { get; set; } = -1;

    /// <summary>检查器里给多押点选的键（点够了才改）。</summary>
    public List<int> Pick { get; } = new();

    /// <summary>上次写进度以后又改过（作者、说明、文件名也算），过一会儿写一次。</summary>
    public bool DraftPending { get; set; }

    /// <summary>上次改动的时间（不缩放），进度在停手一会儿后再写。</summary>
    public float ChangedAt { get; set; }

    /// <summary>每个对照和这一份不同的音符数（按撤销记录的步编号缓存，改了才重算）。</summary>
    public Dictionary<string, int> RefDiffs { get; } = new(StringComparer.Ordinal);

    public int RefDiffStep { get; set; } = -1;

    /// <summary>单选的那一个；没选或多选时 null。</summary>
    public EditNote? Single => Selected.Count == 1 ? Doc.Notes[Selected.Min] : null;

    public IReadOnlyList<EditNote> SelectedNotes() => Selected.Notes;

    public void Select(int id, bool extend = false)
    {
        Pick.Clear();
        if (!extend || Anchor < 0)
        {
            Selected.Clear();
            Selected.Add(id);
            Anchor = id;
            return;
        }

        Selected.Clear();
        for (var i = Math.Min(Anchor, id); i <= Math.Max(Anchor, id); i++)
        {
            Selected.Add(i);
        }
    }

    public void Toggle(int id)
    {
        Pick.Clear();
        if (!Selected.Remove(id))
        {
            Selected.Add(id);
            Anchor = id;
        }
    }

    public void SelectRange(double from, double to, bool add, int firstLane, int lastLane)
    {
        Pick.Clear();
        if (!add)
        {
            Selected.Clear();
        }

        foreach (var n in Doc.Notes)
        {
            if (n.HintTime >= from && n.HintTime <= to && n.Lanes.Any(l => l.Lane >= firstLane && l.Lane <= lastLane))
            {
                Selected.Add(n.Id);
            }
        }

        Anchor = Selected.Count > 0 ? Selected.Min : -1;
    }

    public void ClearSelection()
    {
        Selected.Clear();
        Pick.Clear();
        Anchor = -1;
    }

    /// <summary>每个对照和这一份不一样的音符有多少（对照里没有这个音符的不算）。</summary>
    public int RefDiff(string name)
    {
        if (RefDiffStep != History.Current)
        {
            RefDiffs.Clear();
            RefDiffStep = History.Current;
        }

        if (!RefDiffs.TryGetValue(name, out var count))
        {
            count = 0;
            foreach (var n in Doc.Notes)
            {
                var r = Doc.ReferenceLanes(n, name);
                if (r != null && !SameLanes(r, n.Lanes))
                {
                    count++;
                }
            }

            RefDiffs[name] = count;
        }

        return count;
    }

    public static bool SameLanes(IReadOnlyList<LanePress> a, IReadOnlyList<LanePress> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Lane != b[i].Lane)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// 游戏内手序编辑器正在编辑的这一关：每种键数一份（切换键数时才建，建一份要排一遍参考、对一遍手序文件），
/// 这一关的砖块、节拍线、音乐偏移，以及进度存档放在哪。从 Overlay 的快照建（和网页版编辑器拿到的数据一样，见 EditorLauncher.Keyed）。
/// </summary>
internal sealed class EditSession
{
    // 主稿保留打开时的专属手序。按键数、4K 强弱拍档位分别缓存，切稿不重载歌曲。
    private readonly Dictionary<(int Keys, AccentStrength? Mode), EditTab> _tabs = new();
    private readonly string _planKey = Main.Settings.FingeringKey;
    private DateTimeOffset? _lastOwnSave;
    private readonly AccentStrength _gameAccent = Main.Settings.ToFingering().Accent;
    private AccentStrength? _lastFour;
    private bool _openedFour;
    public bool HasFileTab => _tabs.ContainsKey((4, null));
    public AccentStrength? Mode => Doc.Keys == 4 ? _lastFour : null;
    public bool CompareDrafts { get; set; } = true;
    public double TemporaryBpm { get; set; }
    public string BpmInput = "";
    public bool Upward => Main.Settings.EditorDirection switch { 1 => false, 2 => true, _ => Main.Settings.NotesUpward };
    public double BeatsBetween(double start, double end) => EditMeter.Beats(Snapshot.Beats, Snapshot.Tempo, start, end, TemporaryBpm);
    public static string AccentKey(AccentStrength strength) => strength switch
    {
        AccentStrength.Regular => "accentRegular",
        AccentStrength.High => "accentHigh",
        _ => "accentOff",
    };

    public void RefreshReferences()
    {
        Tab.RefDiffs.Clear();
        Doc.ClearReferenceDrafts();
        if (Doc.Keys != 4 || !CompareDrafts) return;
        foreach (var item in _tabs)
        {
            if (item.Key.Mode is { } strength && item.Value != Tab && item.Value.Doc.Notes.Any(n => n.Changed))
                Doc.UseReferenceDraft(AccentKey(strength), item.Value.Doc);
        }
    }

    private readonly LevelPlans _plans;

    /// <summary>用的是 2.0.0 之前的排法：没有强弱拍三档，自动稿只有一份。</summary>
    public bool ClassicPlan => _plans.IsClassic;

    private string PlainRef => ClassicPlan ? "plan" : "accentOff";

    private readonly FingeringSource _source;
    private readonly IReadOnlyList<FingeringCandidate> _files;
    private readonly IReadOnlyList<PathPoint> _path;
    private readonly double _pitch;
    private readonly double _calibration;

    private EditSession(LevelSnapshot snapshot, IReadOnlyList<PathPoint> path, ChartTempo tempo, FingeringSource source, string? preferFile, string levelPath, double musicOffset, TrackScene? track)
    {
        Snapshot = snapshot;
        _path = path;
        _plans = new LevelPlans(snapshot.Hits, Main.Settings.ToFingering(levelBeat: snapshot.LevelBeat), path, tempo);
        var pitch = GameReader.LevelData()?.pitch ?? 100;
        _pitch = pitch > 0 ? pitch / 100.0 : 1;
        _calibration = scrConductor.calibration_v;
        _source = source;
        _files = source.EditorFiles();
        PreferFile = preferFile;
        LevelPath = levelPath;
        MusicOffset = musicOffset;
        Chart = CustomFingering.ChartPrint(snapshot.Hits);
        End = snapshot.Hits.Count > 0 ? snapshot.Hits[snapshot.Hits.Count - 1].Time : 0;
        Track = track;
        track?.MarkHits(snapshot.Hits);
    }

    /// <summary>轨道预览用的这一关（建会话时游戏已载入这一关，从场景里读一次）；读不到为 null。</summary>
    public TrackScene? Track { get; }

    public LevelSnapshot Snapshot { get; }

    /// <summary>谱面指纹：重新打开同一关时接着用这一份（撤销记录都在）。</summary>
    public string Chart { get; }

    /// <summary>关卡文件（官方关卡是编号）；最近编辑记它。</summary>
    public string LevelPath { get; }

    public LevelCover Artwork { get; private set; } = null!;

    // 关卡内按 F9 时，游戏已经有试听图文件名和轨道。关卡编辑器里也可能刚换过图片。
    public void ResolveArtwork(LibraryLevel? known)
    {
        var data = GameReader.LevelData();
        var image = data?.previewImage ?? string.Empty;
        if (known != null && (data == null || known.PreviewImage == image))
        {
            Artwork = known;
            return;
        }
        var path = LevelPath;
        if (!Path.IsPathRooted(path) && !ADOBase.isLevelEditor && data != null)
            path = ADOBase.levelPath ?? path;
        if (Artwork != null && Artwork.Path == path && Artwork.PreviewImage == image) return;
        var points = _path.Take(LevelCover.CoverTiles + 1).Select(p => ((float)p.X, (float)p.Y)).ToArray();
        Artwork = new LevelCover(path, image, Snapshot.Info.Song + Snapshot.Info.Artist, points);
    }

    /// <summary>编谱时改整体偏移、双押数、音高或轨形可能不改变手序指纹。只在重新打开时核对。</summary>
    internal bool MatchesEditor(LevelSnapshot next, LevelState level)
    {
        var pitch = GameReader.LevelData()?.pitch ?? 100;
        return Snapshot.Info == next.Info
            && Snapshot.LevelBeat == next.LevelBeat && _pitch == (pitch > 0 ? pitch / 100.0 : 1)
            && MusicOffset == MusicTiming.Offset(next.Info.Offset, GameReader.Crotchet(level), level.Conductor.adjustedCountdownTicks - 1)
            && Snapshot.Tempo.SequenceEqual(next.Tempo)
            && Snapshot.Hits.SequenceEqual(next.Hits) && _path.SequenceEqual(GameReader.ReadPath(level, next.Hits));
    }

    internal void FileChanged(string name, DateTimeOffset? savedAt)
    {
        _source.FileChanged(name);
        // 冲突时也要忘掉上次保存的时间。外部程序可能只改了按键，没有改文件里的 updatedAt。
        if (string.Equals(name, PreferFile ?? Snapshot.Fingering.UsedFile, StringComparison.OrdinalIgnoreCase))
            _lastOwnSave = savedAt;
    }

    internal bool SourceChanged(LevelSnapshot next)
    {
        if (Dirty) return false;
        if (_planKey != Main.Settings.FingeringKey) return true;
        var name = PreferFile ?? Snapshot.Fingering.UsedFile;
        if (PreferFile == null && (name != next.Fingering.UsedFile || Snapshot.Fingering.Keys != next.Fingering.Keys)) return true;
        if (name.Length == 0) return false;

        // 同名手序可能刚从网页保存或被重新导入。自己刚写的那一版要保留撤销记录。
        var current = PreferFile == null ? next.Fingering.Used : _source.Get(name);
        if (current == null || current.UpdatedAt == _lastOwnSave) return false;
        var original = _files.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))?.File;
        return !ReferenceEquals(current, original);
    }

    internal void RefreshBindings()
    {
        foreach (var tab in _tabs.Values)
            tab.Doc.RefreshKeyLabels(Main.Settings.KeyLabelsFor(tab.Doc.Keys).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>音乐文件里的位置 = 谱面时间 + 这个数（EditorLauncher.MusicOffset）。</summary>
    public double MusicOffset { get; }

    /// <summary>进度条左端、首次打开和 Home 共用起点，所有时间仍使用原谱秒数。</summary>
    public double Start => MusicTiming.Start(Doc.Notes.Count > 0 ? Doc.Notes[0].HintTime : 0, MusicOffset);

    /// <summary>最后一块砖的时间。</summary>
    public double End { get; }

    /// <summary>从曲库选了某一份手序打开（空串是新建、从自动排键开始）；null 是游戏这一关在用的那份。</summary>
    public string? PreferFile { get; }

    public EditTab Tab { get; private set; } = null!;

    public EditDocument Doc => Tab.Doc;

    public EditHistory History => Tab.History;

    public IEnumerable<EditTab> Tabs => _tabs.Values;

    /// <summary>判定线对着的时间（谱面时间，秒）。</summary>
    public double ViewTime { get; set; }

    public EditLoop Loop { get; } = new();

    /// <summary>每秒多少像素（缩放）。</summary>
    public float PixelsPerSecond { get; set; } = 630;

    /// <summary>不显示的对照列（名字）。</summary>
    public HashSet<string> HiddenRefs { get; } = new(StringComparer.Ordinal);

    private float[]? _density;

    /// <summary>全曲分成几段、每段音符多少（最多的一段为 1），概览条画疏密用。音符的时间不会变，算一次。</summary>
    public float[] Density(int buckets)
    {
        if (_density != null && _density.Length == buckets)
        {
            return _density;
        }

        var notes = Doc.Notes;
        var start = Start;
        var length = Math.Max(1, End + 1 - start);
        var counts = new float[buckets];
        foreach (var n in notes)
        {
            counts[Math.Min(buckets - 1, Math.Max(0, (int)((n.HintTime - start) / length * buckets)))]++;
        }

        var most = counts.Length > 0 ? counts.Max() : 0;
        for (var i = 0; i < counts.Length && most > 0; i++)
        {
            counts[i] /= most;
        }

        _density = counts;
        return counts;
    }

    private int[]? _measures;

    /// <summary>每条节拍线属于第几小节（从 1 数），音符区左边写小节号用。</summary>
    public int[] MeasureNumbers => _measures ??= EditTimeline.MeasureNumbers(Snapshot.Beats);

    /// <summary>进度存档的文件夹：文档\RhythmHint\EditorProgress（找不到文档文件夹时放在 Mod 目录下）。</summary>
    public static string ProgressFolder
    {
        get
        {
#if RHYTHMHINT_DEV
            if (AutoShot.EditSandbox != null) return Path.Combine(AutoShot.EditSandbox, "EditorProgress");
#endif
            return PlayerProgressFolder;
        }
    }

    internal static string PlayerProgressFolder
    {
        get
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return string.IsNullOrEmpty(documents)
                ? Path.Combine(Main.Mod.Path, "EditorProgress")
                : Path.Combine(documents, "RhythmHint", "EditorProgress");
        }
    }

    /// <summary>最近编辑的列表文件（和进度放在一起）。</summary>
    public static string RecentFile => Path.Combine(ProgressFolder, "recent.json");

    /// <summary>从这一关现在的快照建；没有要按的砖时为 null。</summary>
    public static EditSession? Build(LevelSnapshot snapshot, LevelState level, FingeringSource source, string? preferFile, string levelPath)
    {
        if (snapshot.Hits.Count == 0)
        {
            return null;
        }

        var path = GameReader.ReadPath(level, snapshot.Hits);
        // 建好后由调用方 Switch 到这一关显示的键数（Switch 的返回值里有要不要接上进度）
        return new EditSession(snapshot, path, GameReader.ReadTempo(level), source, preferFile, levelPath, EditorLauncher.MusicOffset(level, snapshot.Info), TrackScene.Read(level, levelPath));
    }

    /// <summary>换到 keys 键的那一份（没建过就现建，并按进度存档接上上次没保存的修改）。返回这次要不要问玩家接不接上进度。</summary>
    public (EditDraft? Ask, DraftRestore? Restored) Switch(int keys) =>
        SwitchTo(keys, keys == 4 ? _lastFour : null);

    public (EditDraft? Ask, DraftRestore? Restored) SwitchTo(int keys, AccentStrength? mode)
    {
        if (keys != 4) mode = null;
        _density = null;
        if (_tabs.TryGetValue((keys, mode), out var tab))
        {
            Tab = tab;
            if (keys == 4) _lastFour = mode;
            RefreshReferences();
            return (tab.PendingRestore, null);
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var settings = Main.Settings;
        var hits = Snapshot.Hits;
        FingeringResult result;
        if (mode.HasValue)
            result = _source.ChooseWith(hits, k => _plans.For(mode.Value, k), settings, keys, string.Empty);
        else if (PreferFile != null)
            result = _source.ChooseWith(hits, _plans.Automatic, settings, keys, PreferFile);
        else if (keys == Snapshot.Fingering.Keys)
            result = Snapshot.Fingering;
        else
            result = _source.ChooseFor(hits, _plans.Automatic, settings, keys);

        var variant = EditorLauncher.Keyed(Snapshot, _source, result, _plans, _files);
        if (keys == 4)
        {
            if (!_openedFour && result.UsedFile.Length == 0) mode ??= _gameAccent;
            if (mode.HasValue)
            {
                variant.AdditionalReferences.Remove(AccentKey(mode.Value));
                if (mode != AccentStrength.Off && !ClassicPlan)
                {
                    variant.AdditionalReferences.Add("accentOff", _plans.For(AccentStrength.Off, 4));
                    variant.Id += mode == AccentStrength.Regular ? ".mid" : ".high";
                }
            }
            else
            {
                variant.AdditionalReferences.Add(PlainRef, _plans.For(AccentStrength.Off, 4));
                // 原文件来自另一键数时，Keyed 会清空 UsedFile，防止与关闭强弱拍的自动稿共用进度。
                if (variant.UsedFile.Length == 0) variant.Id += ".file";
                HiddenRefs.Add(PlainRef);
            }

            _lastFour = mode;
            _openedFour = true;
        }

        tab = new EditTab(variant);
        _tabs[(keys, mode)] = tab;
        Tab = tab;
        RefreshReferences();
        Main.Mod.Logger.Log($"手序编辑器：建好 {keys} 键的文档（{tab.Doc.Notes.Count} 个音符，参考 {tab.Doc.References.Count} 份，{watch.ElapsedMilliseconds} 毫秒）");

        var draft = LoadDraft(tab.Doc.DraftId);
        switch (EditProgress.Check(tab.Doc, draft))
        {
            case DraftVerdict.Restore:
                tab.Restored = EditProgress.Apply(tab.Doc, tab.History, draft!);
                return (null, tab.Restored);
            case DraftVerdict.Ask:
                return (draft, null);
            default:
                return (null, null);
        }
    }

    /// <summary>读一份进度；读不了当作没有（坏文件已在 EditProgressStore 里跳过）。</summary>
    public static EditDraft? LoadDraft(string id)
    {
        try
        {
            return new EditProgressStore(ProgressFolder).Load(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Main.Mod.Logger.Warning($"手序编辑器：读进度 {id} 失败：{ex.Message}");
            return null;
        }
    }

    // 离开关卡时场景可能已经切换。只用建会话时记录的轨形、节奏和参考，不重新读取当前场景或复制音频。
    private void CopyToWeb(EditTab tab)
    {
        var now = DateTimeOffset.Now;
        var doc = tab.Doc;
        var session = new EditorSession
        {
            Id = doc.SessionId,
            Fingering = doc.ToFingering(now),
            FromAuto = doc.NeedsRepairCopy ? doc.Notes.Select(n => n.Filled).ToArray() : Array.Empty<bool>(),
            LevelPath = LevelPath,
            FileName = doc.FileName,
            UsedFile = doc.UsedFile,
            KeyLabels = doc.KeyLabels,
            SaveFolder = FingeringSource.Inbox ?? FingeringSource.Folder,
            SaveStartIn = FingeringSource.Inbox != null ? "documents" : string.Empty,
            RoundNotes = Main.Settings.RoundNotes,
            ArrowNotes = Main.Settings.ArrowNotes,
            NotesUpward = Main.Settings.NotesUpward,
            AdditionalReferences = tab.References,
            Path = _path,
            Beats = Snapshot.Beats,
            Tempo = Snapshot.Tempo,
            Audio = new SessionAudio { File = EditorLauncher.OriginalAudio(Snapshot.Info), Offset = MusicOffset, Pitch = _pitch, Calibration = _calibration },
        };
        WebSongLibrary.RememberNative(EditorLauncher.Folder, doc.DraftId, session, now);
    }

    // 每个会话最多一份进度在写。后台只接触独立快照，之后的新修改留在 DraftPending。
    private Task? _savingDraft;
    private EditTab? _writingTab;

    public void FinishDraft()
    {
        if (_savingDraft == null) return;
        var tab = _writingTab!;
        try
        {
            _savingDraft.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // 临时占用、磁盘错误等下次再试，不能让一次写失败关掉整个编辑器。
            Touched(tab);
            Main.Mod.Logger.Warning($"手序编辑器：写进度失败（{tab.Doc.DraftId}）：{ex.Message}");
        }
        finally
        {
            _savingDraft = null;
            _writingTab = null;
        }
    }

    /// <summary>编辑时异步写盘。切换关卡、主动保存、试玩、退出前按顺序落盘，避免旧进度覆盖新进度。</summary>
    public void WriteDrafts(bool force)
    {
        if (!force && _savingDraft is { IsCompleted: false }) return;
        FinishDraft();
        var now = Time.unscaledTime;
        var refreshLibrary = false;
        var publish = force;
#if RHYTHMHINT_DEV
        // 自动截图使用隔离的进度，不把试验会话写进玩家的网页曲库。
        publish &= !AutoShot.Active;
#endif
        foreach (var tab in _tabs.Values)
        {
            if (publish && tab.WebCopyPending && tab.PendingRestore == null)
            {
                try
                {
                    CopyToWeb(tab);
                    tab.WebCopyPending = false;
                    refreshLibrary = true;
                }
                catch (Exception ex)
                {
                    // 曲库副本失败也不能挡住游戏自己的进度存档。
                    Main.Mod.Logger.Warning($"手序编辑器：无法更新网页曲库：{ex.Message}");
                }
            }

            if (!tab.DraftPending || tab.PendingRestore != null || (!force && now - tab.ChangedAt < 1.5f)) continue;
            try
            {
                var store = new EditProgressStore(ProgressFolder);
                var id = tab.Doc.DraftId;
                var draft = EditProgress.ToWrite(tab.Doc, tab.History, DateTimeOffset.Now);
                if (force)
                {
                    StoreDraft(store, id, draft);
                }
                else
                {
                    _writingTab = tab;
                    _savingDraft = Task.Run(() => StoreDraft(store, id, draft));
                }
                tab.DraftPending = false;
                if (!force) return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Touched(tab);
                Main.Mod.Logger.Warning($"手序编辑器：写进度失败（{tab.Doc.DraftId}）：{ex.Message}");
            }
        }

        if (refreshLibrary)
        {
            EditorLauncher.PublishLibrary(_source);
        }
    }

    private static void StoreDraft(EditProgressStore store, string id, EditDraft? draft)
    {
        if (draft == null) store.Delete(id);
        else if (store.Save(draft)) store.Prune(id);
    }

    /// <summary>有没有没保存的修改（任何一种键数）。</summary>
    public bool Dirty
    {
        get
        {
            // 曲库每画一张卡片都问一次：不用 LINQ，免得每次新建委托
            foreach (var t in _tabs.Values)
            {
                if (t.History.Dirty || t.Doc.MetaDirty)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>这一种键数改了文档（键位、作者、说明、文件名）：之后写进度。</summary>
    public void Touched(EditTab tab)
    {
        tab.WebCopyPending = true;
        tab.DraftPending = true;
        tab.ChangedAt = Time.unscaledTime;
    }

    /// <summary>对照的显示名：强弱拍两档用中文名，手序文件去掉 .json。</summary>
    public static string RefName(string key) => key switch
    {
        "plan" => Lang.T("自动排键"),
        "accentOff" => Lang.T("强弱拍 关"),
        "accentRegular" => Lang.T("强弱拍 中"),
        "accentHigh" => Lang.T("强弱拍 高"),
        _ when key.StartsWith("file:", StringComparison.Ordinal) => Path.GetFileNameWithoutExtension(key.Substring(5)),
        _ => key,
    };

    /// <summary>第一个时间不早于 time 的音符（二分查找，音符按时间排）；都早于时为音符数。</summary>
    public int FirstAtOrAfter(double time)
    {
        var notes = Doc.Notes;
        int lo = 0, hi = notes.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (notes[mid].HintTime < time)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
