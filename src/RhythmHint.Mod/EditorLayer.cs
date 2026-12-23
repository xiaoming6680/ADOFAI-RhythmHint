using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 游戏内手序编辑器（2026-12-14 用户：手序编辑器整个搬进游戏、重做所有页面、加上选曲；放弃不开游戏也能改和旧草稿迁移）。
/// 盖满整个屏幕（用户定：要看游戏用「从此处试玩」），两页：曲库（关卡外打开时）和编辑（关卡里打开、或从曲库开始编辑）。
/// 外观和设置窗口同一套（WindowSkin、WindowKit，照手序编辑器示意页 v2）；编辑规则在 Core 的 Editing/（照网页版 model.js）。
/// 画在一个占满屏幕的 GUI.Window 里，按 1080p 的设计尺寸缩放（和设置窗口一样：窗口里鼠标坐标跟着缩放、盖在普通 GUI 上面）。
/// 快捷键在 Update 里读（输入框有焦点时不读），开着时游戏收不到按键和点击（GameInputBlock.EditorOpen、Overlay 的整屏挡板）。
/// </summary>
internal sealed partial class EditorLayer : MonoBehaviour
{
    private const int WindowId = 0x52484544; // "RHED"

    /// <summary>载入关卡最多等多久（秒），超时回到曲库并说明。</summary>
    private const float LoadTimeout = 30;

    private readonly Ui _ui = new();
    private readonly LevelLibrary _library = new();
    private EditorPlayer _player = null!;
    private bool _visible;
    private float _blockUntil;      // 关上后到这个时间之前仍挡游戏输入（见 UpdateBody）
    private Page _page = Page.Library;
    private EditSession? _session;
    private string _hotkeyText = "\0";
    private KeyCode _hotkey = KeyCode.None;
    private bool _hotkeyBroken;
    private float _width = 1920;
    private float _height = 1080;
    private string _errorLogged = string.Empty;

    // 从曲库开始编辑：等游戏载入这一关（关卡文件、选的手序、开始等的时间）；关卡里打开时还没读好快照也走这里（路径为空）
    private string? _loadingPath;
    private bool _loadingForPlay;
    private string? _loadingPrefer;
    private float _loadingSince;

    // 顶上的提示（保存成功、改不了的原因）
    private string _toast = string.Empty;
    private bool _toastOk;
    private float _toastAt = -10;
    private string _toastAction = string.Empty;
    private Action? _toastDo;
    private Rect _toastBounds;
    private int _toastPointer;

    // 盖在中间的对话框（接不接上进度、整首套用对照前确认）
    private Modal? _modal;
    private Modal? _shownModal;

    internal static EditorLayer? Instance { get; private set; }

    /// <summary>编辑器盖着屏幕：挡住游戏输入（整屏挡板、GameInputBlock），F8 不开设置窗口。</summary>
    internal static bool Covering => Instance != null && Instance._visible;

    // 试玩中交给游戏，出现结果按钮时才需要鼠标。
    internal static bool WantsCursor => Instance != null && Instance.isActiveAndEnabled && (Instance._visible || Instance.TrialBlocking);

    internal static bool ShieldsGame => Instance != null && (Instance._visible || Instance._editorMotion.Opacity > 0.06f);

    /// <summary>要这一关的快照：编辑器开着、或在等从曲库载入的关卡（关卡载入后还没开始时 Overlay 也现读，见 Overlay.Tick）。</summary>
    internal static bool WantsLevel => Instance != null && (Instance._visible || Instance._loadingPath != null);

    private enum Page
    {
        Library,
        Edit,
        Export,
    }

    private sealed class Modal
    {
        public Modal(string title, string body, params (string Label, ButtonKind Kind, Action Do)[] buttons)
        {
            Title = title;
            Body = body;
            Buttons = buttons;
        }

        public string Title { get; }

        public PromptKind Kind { get; set; }
        public string Subject { get; set; } = string.Empty;
        public MatchPreview? Match { get; set; }

        public ShareCard? Share { get; set; }
        public FingeringShare.Item? SingleDownload { get; set; }
        public ShareBatch? Batch { get; set; }

        public string Body { get; }

        public (string Label, ButtonKind Kind, Action Do)[] Buttons { get; }
    }

    private void Awake()
    {
        Instance = this;
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused) CancelPointer();
    }

    private void OnDestroy()
    {
        CancelPointer();
        _player?.ReleaseMusic();
        _session?.WriteDrafts(force: true);
        // 在 UMM 里关掉 Mod 时也不留东西：轨道预览的贴图、命令缓冲区、材质，贴图砖和星球的网格，试听的声音（2026-12-14 主会话审查）
        if (_densityTexture != null) Destroy(_densityTexture);
        _selectedMarks.Dispose();
        _changedMarks.Dispose();
        _track?.Dispose();
        _track = null;
        TrackScene.ReleaseMeshes();
        _library.StopCover();
        _library.StopScanning();
        LevelLibrary.ReleaseCovers();
        ClearCoverTracks();
        _preview.Dispose();
        _estimator.Cancel();
        _refreshRating.Cancel();
        _library.FlushStats();
        Main.Overlay?.Ratings.Select(null);
        GameInputBlock.EditorOpen = false;
        if (Instance == this)
        {
            Instance = null;
        }
    }

    private void OnApplicationQuit() => _session?.WriteDrafts(force: true);

    private void Update()
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Editor);
#endif
        try
        {
            RestoreCameras(); // 失焦、最小化等情形未收到上一帧的帧末回调时兜底
            UpdateBody();
            TickPreview();
        }
        catch (Exception ex)
        {
            // 游戏接口变了之类的意外：关掉编辑器、记一次完整日志（同一种错只记一次），下次按快捷键再试
            Fail("Update", ex);
        }
    }

    private void UpdateBody()
    {
        ReadHotkey();
        // 在倒计时或检查点进入时，游戏可能暂时不允许暂停。只跟随打开时的这一次游玩。
        if (_pendingPause != null)
        {
            if ((!_visible && !CoverPending) || !GameReader.TryGetLevel(out var level, out _) ||
                !ReferenceEquals(_pendingPause, level.Controller)) _pendingPause = null;
            else PauseGame(level);
        }
        TickCover();
        TickLoading();
        TickTrack();
        TickTrial();
        PollExport();
        PollImports();
        if (LoadingScreen.Active)
        {
            // 加载界面盖着：不读编辑器的快捷键（盖着时关掉编辑器，加载界面会等不到准备好）
        }
        else if (_visible && _modal == null && !Typing)
        {
            if (Pressed(KeyCode.Escape))
            {
                Escape();
            }
            else if (_browsing)
            {
                BrowseKeys();
            }
            else if (_saving)
            {
                if ((Pressed(KeyCode.Return) || Pressed(KeyCode.KeypadEnter)) && _session != null)
                {
                    ConfirmSave(_session); // 保存对话框开着：Enter 保存，编辑页的快捷键不读
                }
            }
            else if (_page == Page.Edit && _session != null && !_drawer)
            {
                EditKeys(_session);
            }
            else if (_page == Page.Library && !_drawer)
            {
                LibraryKeys();
            }
        }
        else if (_visible && _modal != null && Pressed(KeyCode.Escape))
        {
            DismissModal();
        }
        else if (_visible && Typing)
        {
            if (Pressed(KeyCode.Escape))
            {
                // 搜索框里有字时 Esc 先清空，再按一下离开输入框；其他输入框直接离开（Esc 一层一层往回退）
                if (GUI.GetNameOfFocusedControl() == SearchField && _libQuery.Length > 0)
                {
                    _libQuery = string.Empty;
                }
                else
                {
                    GUIUtility.keyboardControl = 0;
                }
            }
            else if ((Pressed(KeyCode.Return) || Pressed(KeyCode.KeypadEnter)) && !InComment())
            {
                if (_saving && _session != null && GUI.GetNameOfFocusedControl() is SaveAuthorField or SaveFileField)
                {
                    ConfirmSave(_session); // 文件名和作者框按 Enter 确认，说明里 Enter 换行
                }
                else if (_browsing && GUI.GetNameOfFocusedControl() == PathField)
                {
                    // 打开文件的地址栏：交给界面那边跳转（这里先清焦点的话，界面里就认不出是在地址栏里按的；2026-12-14 主会话审查）
                    _browseSubmit = true;
                    GUIUtility.keyboardControl = 0;
                }
                else
                {
                    GUIUtility.keyboardControl = 0; // Enter 离开输入框（输入框不自己放焦点）；说明框里 Enter 是换行
                }
            }
        }

        if (_session != null)
        {
            var loadingMusic = _player.LoadingMusic;
            _player.Update(_session.Doc.Notes, _session.End);
            if (_player.Playing)
            {
                if (loadingMusic && !_player.LoadingMusic)
                {
                    if (!_player.HasMusic) Toast(MusicUnavailable, false);
                    else if (_toast == MusicUnavailable) DismissToast();
                }
                _session.ViewTime = _player.Position;
            }

            _session.WriteDrafts(force: false);
        }

        if (_library.Poll())
        {
            LibraryChanged();
        }

        // 关上后幕布收回期间（再加 0.2 秒）仍挡游戏的输入：关上的那一下和紧接着的第二下 Esc 不漏给游戏
        // （2026-12-14 用户：按两下 Esc 直接跳到游戏界面）
        GameInputBlock.EditorOpen = _visible || TrialBlocking || Now < _blockUntil || CoverPending;
    }

    /// <summary>说明框有焦点：Enter 是换行，不当作离开输入框。</summary>
    private static bool InComment() => GUI.GetNameOfFocusedControl() is CommentField or SaveCommentField;

    /// <summary>输入框有焦点（打字时）：快捷键不读。</summary>
    private static bool Typing => GUIUtility.keyboardControl != 0;

    private static bool Ctrl => Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

    private static bool Shift => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

    private static bool Pressed(KeyCode key) => Input.GetKeyDown(key);

    /// <summary>打开编辑器的快捷键（设置里的 EditorHotkey，默认 F9；写错了就当没有，只能从设置窗口打开）。</summary>
    private void ReadHotkey()
    {
        if (_hotkeyBroken)
        {
            return;
        }

        if (Main.Settings.ActiveEditorHotkey != _hotkeyText)
        {
            _hotkeyText = Main.Settings.ActiveEditorHotkey;
            _hotkey = KeyCodes.Parse(_hotkeyText);
            GameInputBlock.EditorKey = _hotkey;
        }

        try
        {
            // 引导动画播放时不开（编辑器是 GUI.Window，会盖在动画上面）
            if (_hotkey != KeyCode.None && Input.GetKeyDown(_hotkey) && !Typing && Main.Overlay?.RecordingSettingsKey != true && !ReplayPlayer.Active && !Intro.Blocking && !LoadingScreen.Active)
            {
                if (_visible)
                {
                    Close();
                }
                else if (_trial != null)
                {
                    Open(); // 试玩返回正在编辑的那一份，即使平时优先使用网页。
                }
                else
                {
                    Main.Overlay?.OpenEditor();
                }
            }
        }
        catch (InvalidOperationException ex)
        {
            // 游戏关掉了旧版输入系统：只能从设置窗口打开编辑器
            _hotkeyBroken = true;
            Main.Mod.Logger.Warning($"手序编辑器：读不了键盘，快捷键不可用：{ex.Message}");
        }
    }

    /// <summary>
    /// 打开（F9、专属手序页的「编辑本关手序」）：在关卡里打开这一关，关卡外打开曲库。打歌中途打开时先替玩家暂停，关掉后仍停在暂停菜单。
    /// </summary>
    internal void Open() => OpenEditor(false);

    internal void OpenImportLibrary() => OpenEditor(true);

    private void OpenEditor(bool import)
    {
        if (_trial != null)
        {
            EndTrial(returnToEditor: true);
            return;
        }

        if (_visible || CoverPending || LoadingScreen.Active)
        {
            return;
        }

        // 进入编辑器就由游戏正式暂停，不能等整段遮盖动画结束才暂停，否则转场中仍会漏按。
        var inLevel = GameReader.HasEditorLevel();
        if (inLevel && GameReader.TryGetLevel(out var level, out _)) PauseGame(level);

        // 连按 F9 时画面仍在退场，接着原来的会话反向展开。进入别的场景则仍走完整载入。
        if (!import && _editorMotion.Drawing && _canResume && _trial == null)
        {
            _visible = true;
            _blockUntil = 0;
            return;
        }

        // 先盖上统一的加载界面，盖满后再打开（见 EditorLayer.Cover）
        if (import)
        {
            Cover(Lang.T("曲库"), Lang.T("正在打开曲库"), () =>
            {
                WindowSkin.Rewarm();
                Main.Overlay?.CloseSettingsWindow();
                _visible = true;
                _flySource = null;
                DeferPage();
                ShowLibrary();
                OpenImport();
            }, () => _visible, () => _visible ? 1 : 0.3f);
            return;
        }

        var song = CustomFingering.PlainText(Main.Overlay?.Current.Snapshot?.Info.Song ?? string.Empty);
        Cover(!inLevel ? Lang.T("曲库") : song.Length > 0 ? song : Lang.T("编辑本关手序"),
            inLevel ? Lang.T("正在准备本关的手序") : Lang.T("正在打开曲库"), OpenNow,
            () => !_visible || _loadingPath == null, () => !_visible ? 0.3f : _loadingPath == null ? 1 : 0.6f);
    }

    /// <summary>加载界面盖满以后真正打开：关卡里打开这一关，关卡外打开曲库。</summary>
    private void OpenNow()
    {
        WindowSkin.Rewarm();
        Main.Overlay?.CloseSettingsWindow(); // 设置窗口是另一个 GUI 窗口，开着会盖在编辑器上面
        _visible = true;
        _flySource = null;
        DeferPage();
        _modal = null;
        _drawer = false;
        if (Main.Overlay?.OpenLibraryInstead ?? true)
        {
            ShowLibrary();
            return;
        }

        if (GameReader.TryGetLevel(out var level, out _))
        {
            PauseGame(level);
            if (Main.Overlay?.Current.Snapshot is { } snapshot)
            {
                OpenLevel(snapshot, level, null, LevelPathNow());
                return;
            }
        }

        // 还在载谱，或刚按快捷键、快照还没读（Overlay 下一帧现读）。
        _loadingForPlay = false;
        _loadingPath = string.Empty;
        _loadingPrefer = null;
        _loadingSince = Time.unscaledTime;
        _page = Page.Library;
    }

    private bool _canResume;

    /// <summary>关上（F9、Esc、右上角返回游戏）：停播放、写进度。暂停着的关卡留在暂停菜单。</summary>
    internal void Close()
    {
        if (!_visible)
        {
            return;
        }

        CancelPointer();
        SaveEditorPreferences();
        _canResume = _loadingPath == null && _modal == null && !LoadingScreen.Active;
        _visible = false;
        _browsing = false;
        _browseForPlay = _browsePicked = null;
        _browseSubmit = false;
        _saving = _saveFocus = false;
        ReleaseSavePreview();
        if (LoadingScreen.Active && LoadingScreen.Covered)
        {
            _editorMotion.Snap(false);
            ClearSurfaces();
        }
        _blockUntil = Now + CurtainOut + 0.2f;
        _player?.ReleaseMusic();
        _session?.WriteDrafts(force: true);
        _modal = null;
        _drawer = false;
        _loadingPath = null;
        GUIUtility.keyboardControl = 0;
        GameInputBlock.EditorOpen = TrialBlocking || _editorMotion.Drawing;
    }

    private void DismissModal()
    {
        _modal = null;
        // 未裁决的旧草稿不能覆盖，也不能让玩家在暂停自动保存的状态下继续改。
        if (_page == Page.Edit && _session?.Tab.PendingRestore != null)
            ShowLibrary(fromEdit: true);
    }

    private void Escape()
    {
        CancelPointer();
        if (_browsing)
        {
            CloseBrowser();
        }
        else if (_saving)
        {
            CancelSave();
        }
        else if (_drawer)
        {
            _drawer = false;
        }
        else if (_page == Page.Export)
        {
            if (_exportFormat == ExportFormat.Phira) ChooseExportFormat(_beforePhira);
            else ReturnFromExport();
        }
        else if (_page == Page.Edit && _session != null && _session.Tab.Selected.Count > 0 && _session.Tab.Pick.Count > 0)
        {
            _session.Tab.Pick.Clear();
        }
        else if (_page == Page.Edit && _session != null)
        {
            // 编辑页：和点左上角返回箭头一样回到曲库（改动照旧随时存进进度，不丢）；在曲库按 Esc 才关闭编辑器
            // （2026-12-14 用户：按 Esc 应返回上级页面，在选取页面按 Esc 才关闭手序编辑器）
            ShowLibrary(fromEdit: true);
        }
        else
        {
            Close();
        }
    }

    /// <summary>编辑这一关：同一关（谱面指纹一样、手序来源一样）接着用原来那一份（撤销记录都在），否则新建一份。</summary>
    private void OpenLevel(LevelSnapshot snapshot, LevelState level, string? prefer, string levelPath)
    {
        // 两个音乐音源和十二个打击声音源到真正编辑时再建。浏览曲库和普通游玩都不用。
        _player ??= new EditorPlayer(gameObject);
        var chart = CustomFingering.ChartPrint(snapshot.Hits);
        // 改惯用手、排键或自动键数不会改变谱面。未保存的手改稿优先，单独换键位也不应丢失撤销历史。
        if (_session == null || _session.Chart != chart || !SamePath(_session.LevelPath, levelPath) ||
            (prefer != null && _session.PreferFile != prefer) || _session.SourceChanged(snapshot) ||
            (level.InEditor && !_session.MatchesEditor(snapshot, level)))
        {
            _session?.WriteDrafts(force: true);
            _player.Stop();
            EditSession? session;
            try
            {
                session = EditSession.Build(snapshot, level, Main.Overlay!.Fingerings, prefer, levelPath);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or FormatException)
            {
                // 这一关的数据凑不成一份手序（不该发生）：回曲库并说明
                Main.Mod.Logger.LogException(ex);
                ShowLibrary();
                Toast(Lang.T("无法编辑这一关：{0}", ex.Message), false);
                return;
            }

            if (session == null)
            {
                ShowLibrary();
                Toast(Lang.T("本关没有需要按键的砖块。"), false);
                return;
            }

            _session = session;
            // 手动点选的卡片按文件本身的键数打开，避免 4K 模式下编辑 8K 时静默换成自动稿。
            var keys = snapshot.Fingering.Keys;
            if (prefer is { Length: > 0 } && Main.Overlay!.Fingerings.Get(prefer) is { } chosen && KeyLayout.IsMode(chosen.Keys))
                keys = chosen.Keys;
            AfterSwitch(session.Switch(keys));
            if (_clipboard != null && !_clipboard.Matches(session.Doc)) _clipboard = null;
            Remember(session, snapshot);
            RememberRating(levelPath, snapshot);

            // 打到一半打开：判定线对着游戏现在的位置；还没开始（或从曲库载入）时保留完整前奏
            var started = !level.Editing && (level.State is States.PlayerControl or States.Fail or States.Fail2 || level.Controller.paused);
            var now = started ? level.Conductor.songposition_minusi : -1;
            session.ViewTime = now > 0 && now < session.End ? now : session.Start;
            var near = session.FirstAtOrAfter(session.ViewTime - 0.001);
            if (near < session.Doc.Notes.Count)
            {
                session.Tab.Select(near);
            }
        }
        else
        {
            _session.RefreshBindings();
            if (_session.Tab.PendingRestore is { } pending) AfterSwitch((pending, null));
        }

        // 接着用原来的会话也要重新接歌。已经开始的关卡需要独立试听，停在编谱界面时可以复用原曲。
        var playing = level.EditorPlaying || (!level.InEditor && level.State is States.PlayerControl or States.Countdown or States.Checkpoint);
        var song = SongClip(level);
        var independent = (playing || song == null) && !snapshot.Info.Official &&
            (level.InEditor || !ReplayApi.IsInternalLevel(levelPath));
        _player.Load(song, HitClip(level), _session.MusicOffset, _session.Loop, independent ? snapshot.Info.SongFile : null);

        ResetFieldState();
        _session.ResolveArtwork(_library.Find(_session.LevelPath));
        if (_page != Page.Edit)
        {
            // 换到编辑页：封面从曲库的大封面（或载入时屏幕中间的封面）飞到顶栏，编辑页分批搭起来
            var lib = _session.Artwork;
            _pageAt = Mathf.Max(_pageAt, Now);
            BeginCoverFlight(true, _flySource, lib, lib.Hue);
        }

        _page = Page.Edit;
        _flySource = null;
        _loadingPath = null;
    }

    /// <summary>新建文档时接进度的结果：自动接上了提示一句（可放弃），对不上的问一下。</summary>
    private void AfterSwitch((EditDraft? Ask, DraftRestore? Restored) result)
    {
        if (_toastDo != null) DismissToast();
        var session = _session!;
        var tab = session.Tab;
        if (result.Restored is { Count: 0, Saved: false })
        {
            // 没有一处修改的进度：不提示（2026-12-14 主会话截图：「已恢复上次未保存的 0 处修改」）
        }
        else if (result.Restored is { } restored)
        {
            Toast(restored.Saved ? Lang.T("已恢复上次的编辑进度。") : Lang.T("已恢复上次未保存的 {0} 处修改。", restored.Count), true,
                Lang.T("放弃恢复"), () => DiscardRestored(tab));
        }
        else if (result.Ask is { } draft)
        {
            tab.PendingRestore = draft; // 选之前不写这份进度（按 Esc 关掉等于稍后再说）
            _modal = new Modal(Lang.T("发现未保存的编辑进度"),
                Lang.T("手序文件已更改。恢复进度会把上次的修改套到当前手序上，放弃则从当前文件开始。"),
                (Lang.T("恢复进度"), ButtonKind.Primary, () =>
                {
                    tab.PendingRestore = null;
                    tab.Restored = EditProgress.Apply(tab.Doc, tab.History, draft);
                    session.Touched(tab);
                    _modal = null;
                    OfferRepair(session);
                }
            ),
                (Lang.T("放弃"), ButtonKind.Normal, () =>
                {
                    tab.PendingRestore = null;
                    DeleteDraft(tab.Doc.DraftId);
                    _modal = null;
                    OfferRepair(session);
                }
            ))
            {
                Kind = PromptKind.Draft,
                Subject = Lang.T("{0} 处修改未保存", draft.Changed) + "    ·    " + tab.Doc.FileName,
            };
            return;
        }

        OfferRepair(session);
    }

    // 等草稿决定后再看待检查的段落，跳过玩家已经改好或确认过的部分。
    private void OfferRepair(EditSession session)
    {
        var tab = session.Tab;
        var doc = tab.Doc;
        if (tab.RepairPromptShown || !doc.NeedsRepairCopy) return;
        tab.RepairPromptShown = true;
        var total = doc.Hits.Count;
        var matched = total - doc.AutoFilledHits;
        var pending = doc.ReviewList().Count;
        if (pending == 0) return;

        void Back()
        {
            _modal = null;
            ShowLibrary(fromEdit: true);
        }

        void Check()
        {
            _modal = null;
            _drawer = false;
            tab.ClearSelection();
            NextReview(session);
        }

        if (matched == 0)
        {
            _modal = new Modal(Lang.T("手序与关卡不匹配"),
                Lang.T("没有一块砖对上原手序。当前显示的是自动排键，原文件未改动。请检查是否选对了关卡版本。"),
                (Lang.T("继续编辑"), ButtonKind.Normal, () => _modal = null),
                (Lang.T("返回曲库"), ButtonKind.Primary, Back))
            { Kind = PromptKind.Warning, Subject = doc.UsedFile };
            return;
        }

        var preview = new MatchPreview(matched, total, doc, pending);
        var subject = doc.Keys + "K    ·    " + doc.UsedFile;
        if ((double)matched / total < FingeringMatcher.MinRatio)
        {
            _modal = new Modal(Lang.T("手序与关卡不匹配"), Lang.T("差异较大，建议先核对关卡版本。"),
                (Lang.T("返回曲库"), ButtonKind.Normal, Back),
                (Lang.T("检查补齐处"), ButtonKind.Primary, Check))
            { Kind = PromptKind.Repair, Subject = subject, Match = preview };
            return;
        }

        _modal = new Modal(Lang.T("手序已自动补齐"), Lang.T("保存时会另存一份，保留原文件。"),
            (Lang.T("继续编辑"), ButtonKind.Ghost, () => _modal = null),
            (Lang.T("另存副本"), ButtonKind.Normal, () => { _modal = null; Save(session); }
        ),
            (Lang.T("检查补齐处"), ButtonKind.Primary, Check))
        { Kind = PromptKind.Repair, Subject = subject, Match = preview };
    }

    private void DiscardRestored(EditTab tab)
    {
        if (tab.Restored == null || !_visible || _page != Page.Edit || _session == null || _session.Tab != tab)
        {
            return;
        }

        var clean = EditProgress.Discard(tab.Doc, tab.History, tab.Restored);
        tab.Restored = null;
        if (clean)
        {
            DeleteDraft(tab.Doc.DraftId);
        }
        else
        {
            _session.Touched(tab);
        }

        Toast(Lang.T("已放弃恢复的修改。"), true);
    }

    private void DeleteDraft(string id)
    {
        _session?.FinishDraft();
        try
        {
            new EditProgressStore(EditSession.ProgressFolder).Delete(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Main.Mod.Logger.Warning($"手序编辑器：删进度 {id} 失败：{ex.Message}");
        }
    }

    /// <summary>记进「最近编辑」（写不了只记日志）。</summary>
    private void Remember(EditSession session, LevelSnapshot snapshot)
    {
        if (session.LevelPath.Length == 0)
        {
            return;
        }

        try
        {
            _recent = new EditRecent(EditSession.RecentFile).Touch(new RecentLevel(session.LevelPath, snapshot.Info.Song, snapshot.Info.Artist,
                DateTimeOffset.Now));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Main.Mod.Logger.Warning($"手序编辑器：写最近编辑失败：{ex.Message}");
        }
    }

    private static double FirstTime(EditSession session) => session.Doc.Notes.Count > 0 ? session.Doc.Notes[0].HintTime : 0;

    /// <summary>
    /// 等关卡：从曲库载入的关卡读好了（砖块、歌、快照都有了）就进编辑；关卡里打开时等快照。超时回曲库。
    /// </summary>
    private void TickLoading()
    {
        if (_loadingPath == null)
        {
            return;
        }

        // 关卡里打开、只等快照时等几秒就够；从曲库载入关卡要等游戏读谱读歌
        if (Time.unscaledTime - _loadingSince > (_loadingPath.Length == 0 ? 5 : LoadTimeout))
        {
            _loadingPath = null;
            ShowLibrary();
            Toast(Lang.T("关卡载入超时，请重试。"), false);
            return;
        }

        if (Main.Overlay?.OpenLibraryInstead ?? true)
        {
            if (_loadingPath.Length == 0)
            {
                _loadingPath = null;
                ShowLibrary();
            }

            return;
        }

        // 编谱时应使用原生编辑器的砖，不能等游戏场景的列表和歌曲。缺音乐也能编辑。
        if (!GameReader.TryGetLevel(out var level, out _) || (!ADOBase.isLevelEditor && !ReplayApi.LevelReady()))
        {
            return;
        }

        var snapshot = Main.Overlay?.Current.Snapshot;
        if (snapshot == null)
        {
            return;
        }

        var path = _loadingPath.Length > 0 ? _loadingPath : LevelPathNow();
        if (_loadingPath.Length > 0 && !SamePath(path, LevelPathNow()))
        {
            return; // 还是上一关的快照：等新关卡
        }

        var prefer = _loadingPrefer;
        _loadingPath = null;
        if (!_visible)
        {
            return;
        }

        if (_loadingForPlay && prefer != null)
        {
            _loadingForPlay = false;
            UseForPlay(path, prefer, snapshot);
            return;
        }

        PauseGame(level);
        OpenLevel(snapshot, level, prefer, path);
    }

    /// <summary>两个关卡路径是不是同一个（不分大小写、斜杠方向；官方关卡的编号原样比）。</summary>
    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        || string.Equals(Normal(a), Normal(b), StringComparison.OrdinalIgnoreCase);

    private static string Normal(string path)
    {
        if (path.IndexOfAny(new[] { '\\', '/' }) < 0)
        {
            return path;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path; // 不是合法路径：原样比
        }
    }

    private object? _pendingPause;

    /// <summary>游戏正在打这一关、没暂停：替玩家暂停（编辑器盖着时游戏不该继续走）。</summary>
    internal void PauseGame(LevelState level)
    {
        _pendingPause = null;
        if (level.Editing || level.Controller.paused || ReplayPlayer.Active) return;
        if (level.State == States.PlayerControl || level.EditorPlaying) ReplayApi.TogglePause();
        if (!level.Controller.paused && level.State is States.Countdown or States.Checkpoint or States.PlayerControl)
            _pendingPause = level.Controller;
    }

    /// <summary>现在这一关的关卡文件（官方关卡是编号）；读不到为空。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static string LevelPathNow()
    {
        // 从官方关进入原生编辑器时，GCS 可能还记着上一关的编号。未保存的新谱也不能借用那个编号。
        if (ADOBase.isLevelEditor)
        {
            var edited = ADOBase.editor.customLevel;
            return edited != null ? edited.levelPath ?? string.Empty : string.Empty;
        }

        var custom = ADOBase.customLevel;
        if (!string.IsNullOrEmpty(GCS.internalLevelName))
        {
            return GCS.internalLevelName;
        }

        return custom != null && custom.levelPath != null ? custom.levelPath : string.Empty;
    }

    /// <summary>这一关的歌（游戏已经载入的；没有为 null）。</summary>
    private static AudioClip? SongClip(LevelState level)
    {
        var song = level.Conductor.song;
        return song != null ? song.clip : null;
    }

    /// <summary>这一关的打击声：游戏已经载入的那个，没有时找默认的 Kick。</summary>
    private static AudioClip? HitClip(LevelState level) =>
        EditorLauncher.FindLoadedClip(EditorLauncher.HitSoundName(level.Conductor.hitSound), false)
        ?? EditorLauncher.FindLoadedClip(EditorLauncher.DefaultHitSound, true);

    private void Toast(string text, bool ok, string action = "", Action? run = null)
    {
        DismissToast();
        _toast = text;
        _toastOk = ok;
        _toastAt = Time.unscaledTime;
        _toastAction = action;
        _toastDo = run;
    }

    private void DismissToast()
    {
        // 替换、过期或切页时，旧提示的按钮可能还没收到 MouseUp。
        if (_toastPointer != 0 && GUIUtility.hotControl == _toastPointer) _ui.ReleasePointer();
        _toastPointer = 0;
        _toastDo = null;
        _toastAt = -10;
    }

    private void Fail(string where, Exception ex)
    {
        var key = where + ":" + ex.GetType().Name + ":" + ex.Message;
        if (key != _errorLogged)
        {
            _errorLogged = key;
            Main.Mod.Logger.Error($"手序编辑器出错（{where}），已关闭：{ex.Message}");
            Main.Mod.Logger.LogException(ex);
        }

        CancelPointer();
        _ui.Unwind();
        Alpha = 1;
        _visible = false;
        _editorMotion.Snap(false);
        _modal = null;
        _drawer = _saving = _browsing = false;
        ReleaseSavePreview();
        ClearSurfaces();
        ReleaseCover(); // 加载界面盖着时出错：让它揭开
        _player?.ReleaseMusic();
        _loadingPath = null;
        GameInputBlock.EditorOpen = false;
    }

    // ---------- 画 ----------

    private GUI.WindowFunction? _editorWindow;

    private void OnGUI()
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Editor);
#endif
        var wasDrawing = _editorMotion.Drawing;
        _editorMotion.Advance(_visible);
        AdvanceTrialHud();
        var trialHud = TrialHudShown;
        var showing = Showing;
        if (wasDrawing && !showing)
        {
            ClearSurfaces();
        }
        if (!showing && !trialHud)
        {
            return;
        }

        try
        {
            Ensure();
            var scale = ScreenScale;
            _width = Screen.width / scale;
            _height = Screen.height / scale;
            var saved = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            if (trialHud)
            {
                // 从试玩回编辑时先绘制退出中的结果卡片，再由编辑器从右侧覆盖。
                GUI.depth = 0;
                TrialHud();
                Alpha = 1;
            }

            if (showing)
            {
                GUI.Window(WindowId, new Rect(0, 0, _width, _height), _editorWindow ??= _ => Contents(), GUIContent.none, GUIStyle.none);
                if (_visible && !LoadingScreen.Active)
                {
                    GUI.BringWindowToFront(WindowId); // 加载界面盖着时让它在最前
                }
            }
            GUI.matrix = saved;
        }
        catch (Exception ex) when (ex is not ExitGUIException)
        {
            Fail("OnGUI", ex);
        }
    }

    private void Contents()
    {
#if RHYTHMHINT_DEV
        using var timer = AutoShot.Measure(AutoShot.Section.Windows);
#endif
        // 编辑页本体使用固定 Rect，没有 GUILayout 的测量阶段。输入框和弹窗仍走完整事件。
        if (Event.current.type == EventType.Layout && _page == Page.Edit && !_awaitReveal &&
            !_drawerMotion.Drawing && !_saveMotion.Drawing && !_modalMotion.Drawing && !_browserMotion.Drawing &&
            !_drawer && !_saving && !_browsing && _modal == null) return;
        _ui.BeginFrame();
        Alpha = Presence;
        var whole = new Rect(0, 0, _width, _height);
        if (!_drawer && Repaint) SaveEditorPreferences();
        AdvanceSurfaces();
        if (Repaint && _awaitReveal && LoadingScreen.Active && LoadingScreen.Covered)
        {
            PrepareDialogs(whole);
        }

        var live = _visible && !LoadingScreen.Active;
        var canEdit = live && _modal == null && !_modalMotion.Drawing;
        var main = canEdit && !_browsing && !_saving && !_browserMotion.Drawing && !_saveMotion.Drawing;
        _ui.Interactive = main && !_drawer && !_drawerMotion.Drawing;
        ShieldToast(Event.current);
        _ui.Clip = whole;
        _ui.Scope = "ed:";
        _ui.Hue = _page == Page.Edit ? Ok : Accent; // 精简动效由 Motion.Reduced 直接读设置

        // 幕布扫过的地方才露出编辑器：外层组裁出露出的范围，里层组把坐标挪回整屏
        var curtain = CurtainClip();
        if (curtain is { } c)
        {
            GUI.BeginGroup(c);
            GUI.BeginGroup(new Rect(-c.x, -c.y, _width, _height));
        }

        try
        {
            if (_page == Page.Export && _session != null)
            {
                ExportPage(_session, whole);
            }
            else if (_page == Page.Edit && _session != null)
            {
                EditPage(_session, whole);
            }
            else
            {
#if RHYTHMHINT_DEV
                var drawStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                LibraryPage(whole);
#if RHYTHMHINT_DEV
                AutoShot.LibraryTicks += System.Diagnostics.Stopwatch.GetTimestamp() - drawStart;
#endif
            }

            if (_page != Page.Export) DrawFlight(_heroCover);
            _ui.Interactive = main;
            Drawer(_page == Page.Edit ? _session : null, whole);

            if (_browserMotion.Drawing && (_page == Page.Library || ChoosingExportFolder))
            {
                _ui.Interactive = canEdit && _browsing;
                DrawBrowser(whole);
            }

            if (_saveMotion.Drawing && _page == Page.Edit && _session != null)
            {
                _ui.Interactive = canEdit && _saving;
                DrawSaveDialog(whole, _session);
            }

            _ui.Interactive = main && !_drawer && !_drawerMotion.Drawing;
            DrawToast(whole);
            if (_modalMotion.Drawing && _shownModal != null)
            {
                _ui.Interactive = live && _modal != null;
                DrawModal(whole, _shownModal);
            }

            _ui.DrawKeyTip(whole);
        }
        finally
        {
            if (curtain != null)
            {
                GUI.EndGroup();
                GUI.EndGroup();
            }
        }

        CurtainEdge(curtain);
        Alpha = 1;
    }

    // 顶栏先于提示绘制。提示内的按下只交给提示自身，弹窗仍在提示上面。
    private void ShieldToast(Event e)
    {
        if (!_toastMotion.Drawing || _modalMotion.Drawing || !_toastBounds.Contains(e.mousePosition)) return;
        if (e.type == EventType.ScrollWheel || (e.type == EventType.MouseDown && (_toastDo == null || !_ui.Interactive)))
            e.Use();
        if (_page == Page.Edit) _ui.Interactive = false;
    }

    /// <summary>顶上居中的提示：成功绿色、失败红色，带一个可选的按钮（放弃恢复），几秒后淡出。</summary>
    private void DrawToast(Rect whole)
    {
        var age = Time.unscaledTime - _toastAt;
        var hold = _toastDo != null ? 8f : 3.5f;
        var active = _visible && _toast.Length > 0 && age < hold;
        if (!active && _toastDo != null) DismissToast();
        _toastMotion.Advance(active);
        if (!_toastMotion.Drawing)
        {
            _toastBounds = default;
            return;
        }

        var saved = Alpha;
        Alpha *= _toastMotion.Opacity;
        var color = _toastOk ? Ok : Danger;
        var tw = Measure(_toast, 14).x;
        var aw = _toastAction.Length > 0 ? Ui.ButtonWidth(_toastAction, null) + 12 : 0;
        var w = Mathf.Min(whole.width - 80, tw + 74 + aw);
        // 提示条以中心为轴伸缩，操作结束后的最后一帧仍保留原宽。
        var r = new Rect(whole.center.x - (w / 2), 22, w, 46);
        var open = _toastMotion.Position;
        var matrix = GUI.matrix;
        var scale = Motion.Reduced ? Vector2.one : new Vector2(Mathf.LerpUnclamped(0.91f, 1, open), Mathf.LerpUnclamped(0.97f, 1, open));
        if (Repaint)
        {
            var size = Vector2.Scale(r.size, scale);
            _toastBounds = new Rect(r.center - (size * .5f), size);
        }
        if (open != 1 && !Motion.Reduced)
        {
            GUIUtility.ScaleAroundPivot(scale, r.center);
        }

        Fill(r, new Color(0.07f, 0.08f, 0.09f, 0.96f), 23);
        Stroke(r, With(color, 0.55f), 1, 23);
        Icon(new Vector2(r.x + 26, r.center.y), 16, _toastOk ? "check" : "alert", color);
        Label(new Rect(r.x + 44, r.y, r.width - 60 - aw, r.height), Ellipsize(_toast, 14, r.width - 60 - aw), 14, Text);
        if (_toastAction.Length > 0)
        {
            var before = GUIUtility.hotControl;
            var interactive = _ui.Interactive;
            _ui.Interactive &= active && _toastDo != null;
            var clicked = _ui.Button("toast", new Rect(r.xMax - aw - 6, r.y + 6, aw - 6, 34), _toastAction, null, ButtonKind.Ghost);
            _ui.Interactive = interactive;
            if (before == 0) _toastPointer = GUIUtility.hotControl;
            else if (GUIUtility.hotControl != _toastPointer) _toastPointer = 0;
            if (clicked && active && _toastDo is { } run)
            {
                DismissToast();
                run();
            }
        }

        GUI.matrix = matrix;
        Alpha = saved;
    }

    private void DrawModal(Rect whole, Modal modal)
    {
        if (modal.Batch != null)
        {
            DrawShareBatch(whole, modal.Batch);
            return;
        }
        if (modal.Share != null)
        {
            DrawShareCard(whole, modal, modal.Share);
            return;
        }

        DrawPrompt(whole, modal);
    }
}
