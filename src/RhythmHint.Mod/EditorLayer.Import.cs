using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    private readonly ShareDownloads _downloads = new();
    private Task<ShareDownloads.ScanResult>? _checkingShare;
    private Task<ShareDownloads.ScanResult>? _downloadScan;
    private Task<ShareDownloads.ImportResult>? _batchImport;
    private ShareBatch? _workingBatch;
    private readonly HashSet<string> _handledShares = new(StringComparer.Ordinal);
    private bool ImportBusy => _importTask != null || _batchImport != null || _checkingShare != null;
    private Task<FingeringShare.Installed>? _importTask;
    private FingeringShare.Preview? _pendingShare;
    private float _scanAfter;
    private int _shareKeys;
    private string? _shareLevel;
    private static readonly Lazy<string> UserDownloads = new(FindDownloads);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    private static string FindDownloads()
    {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            try
            {
                if (SHGetKnownFolderPath(ref downloads, 0x4000, IntPtr.Zero, out var value) == 0)
                {
                    try { return Marshal.PtrToStringUni(value) ?? string.Empty; }
                    finally { Marshal.FreeCoTaskMem(value); }
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(home) ? "" : Path.Combine(home, "Downloads");
    }

    private static string DownloadsFolder
    {
        get
        {
#if RHYTHMHINT_DEV
            if (AutoShot.Active) return AutoShot.EditSandbox == null ? "" : Path.Combine(AutoShot.EditSandbox, "Downloads");
#endif
            return UserDownloads.Value;
        }
    }

    private static string ImportWorlds
    {
        get
        {
#if RHYTHMHINT_DEV
            if (AutoShot.EditSandbox != null) return Path.Combine(AutoShot.EditSandbox, "Worlds");
#endif
            return LevelLibrary.WorldsFolder();
        }
    }

    private void OpenImport()
    {
        if (ImportBusy || _browsing || _modal != null) return;
        _browsing = _importBrowser = true;
        _browseSubmit = false;
        _browseItems.Clear();
        _browseDir = _browseText = _browseError = "";
        GUIUtility.keyboardControl = 0;
        Navigate(DownloadsFolder);
    }

    private void DetectionToggle(Rect row)
    {
        var settings = Main.Settings;
        var label = Lang.T("提示下载文件夹里尚未导入的手序和分享包");
        var area = new Rect(row.x, row.y, Mathf.Min(row.width, Measure(label, 14).x + 76), row.height);
        FitLabel(new Rect(area.x + 60, area.y, area.width - 60, area.height), label, 14, Text2);
        var enabled = _ui.SwitchControl("detectShares", new Rect(area.x, area.y + 7, 46, 26), area, settings.EditorDetectDownloads);
        if (enabled == settings.EditorDetectDownloads) return;
        settings.EditorDetectDownloads = enabled;
        settings.Save(Main.Mod);
        _scanAfter = 0;
    }

    private void InspectImport(string path)
    {
        if (!_browsing || !_importBrowser || ImportBusy) return;
        CloseBrowser();
        _checkingShare = Task.Run(() => ShareDownloads.ScanResult.One(FingeringShare.Inspect(path)));
    }

    private void ScanCurrentFolder()
    {
        if (!_browsing || !_importBrowser || ImportBusy || _browseDir.Length == 0 || _browseLoad != null) return;
        var folder = _browseDir;
        var hands = SaveFolder;
        var worlds = ImportWorlds;
        CloseBrowser();
        // 手动入口也可找回曾经忽略或稍后处理的文件，不重复列出已安装内容。
        _checkingShare = Task.Run(() => new ShareDownloads().Scan(folder, hands, worlds, ""));
    }

    private bool CanPrompt => _visible && _page == Page.Library && !_drawer && !_browsing && _modal == null
        && !_drawerMotion.Drawing && !_browserMotion.Drawing && !_modalMotion.Drawing && !LoadingScreen.Active && !Typing;

    private void PollImports()
    {
        if (_batchImport != null)
        {
            if (_batchImport.IsCompleted) FinishBatch();
            return;
        }

        if (_importTask is { IsCompleted: true } finished)
        {
            // 快速导入也要等确认框退场。玩家已离开曲库时不强行切换场景。
            if (_visible && _page == Page.Library && _modalMotion.Drawing && _modal == null) return;
            _importTask = null;
            var failure = finished.Exception?.GetBaseException();
            if (failure != null)
            {
                _pendingShare = null;
                Toast(Lang.T("导入失败，请检查文件是否完整及目标文件夹是否可写。"), false);
                return;
            }

            var result = finished.Result;
            _library.Refresh();
            _entriesKey.Tab = -1;
            Main.Overlay?.RequestRebuild();
            if (result.LevelPath != null && CanPrompt && !ADOBase.isLevelEditor && !ReplayPlayer.Active)
            {
                _shareLevel = result.LevelPath;
                var level = new LibEntry(result.LevelPath, _pendingShare?.File.Song ?? "", _pendingShare?.File.Artist ?? "", null, false);
                _session?.WriteDrafts(force: true);
                Cover(CustomFingering.PlainText(level.Song), Lang.T("正在载入关卡"), () => LoadLevel(level, result.Name, false),
                    () => _loadingPath == null, LoadProgress);
            }
            else if (_visible)
            {
                Toast(result.LevelPath == null ? Lang.T("手序已导入。进入对应关卡即可使用。") : Lang.T("已导入关卡与手序。"), true);
            }

            _pendingShare = null;
            return;
        }

        if (_importTask != null) return;
        if (_checkingShare != null)
        {
            if (!_checkingShare.IsCompleted || !CanPrompt) return;
            var task = _checkingShare;
            _checkingShare = null;
            if (task.Exception != null) Toast(Lang.T("不是可用的手序文件或关卡分享包。"), false);
            else if (task.Result.Items.Count == 0) Toast(Lang.T("此文件夹没有待导入的手序或分享包。"), true);
            else ShowOffers(task.Result, false);
            return;
        }

        // 确认窗口停留期间也收取新下载，已有勾选不变。手动选择或正在安装时不打断玩家。
        var adding = _visible && _page == Page.Library && !LoadingScreen.Active &&
            (_modal?.SingleDownload != null || _modal?.Batch is { Automatic: true, Failed: false });
        if (!Main.Settings.EditorDetectDownloads || (!CanPrompt && !adding)) return;
        if (_downloadScan != null)
        {
            if (!_downloadScan.IsCompleted) return;
            var task = _downloadScan;
            _downloadScan = null;
            if (task.Exception == null && task.Result.Items.Count > 0) ShowOffers(task.Result, true);
            return;
        }

        if (Time.unscaledTime < _scanAfter) return;
        _scanAfter = Time.unscaledTime + (adding ? 4 : 10);
        var downloads = DownloadsFolder;
        if (downloads.Length == 0) return;
        var dest = SaveFolder;
        var levels = ImportWorlds;
        var ignored = Main.Settings.EditorIgnoredDownloads;
        _downloadScan = Task.Run(() => _downloads.Scan(downloads, dest, levels, ignored));
    }

    private void ShowOffers(ShareDownloads.ScanResult scan, bool automatic)
    {
        var items = scan.Items.Where(i => !automatic || !_handledShares.Contains(i.ContentKey)).ToList();
        if (items.Count == 0) return;
        if (automatic && _modal?.Batch is { } current)
        {
            current.Append(items);
            return;
        }
        if (automatic && _modal?.SingleDownload is { } first)
        {
            var batch = new ShareBatch(new[] { first }, true);
            batch.Append(items);
            ShowBatch(batch);
            return;
        }
        if (items.Count == 1 && scan.Single != null)
        {
            AskImport(scan.Single, automatic);
            return;
        }

        ShowBatch(new ShareBatch(items, automatic));
    }

    private void AskImport(FingeringShare.Preview preview, bool automatic)
    {
        var label = preview.Bundle && !ADOBase.isLevelEditor ? Lang.T("导入并打开") : Lang.T("导入");
        var title = automatic ? (preview.Bundle ? Lang.T("发现新的关卡分享包") : Lang.T("发现新的手序")) : Lang.T("确认导入");
        if (automatic)
        {
            _modal = new Modal(title, string.Empty,
                (Lang.T("忽略此文件"), ButtonKind.Ghost, () => IgnoreShare(preview.ContentKey)),
                (Lang.T("稍后"), ButtonKind.Normal, () => _modal = null),
                (label, ButtonKind.Primary, () => InstallShare(preview)));
        }
        else
        {
            _modal = new Modal(title, string.Empty, (Lang.T("取消"), ButtonKind.Normal, () => _modal = null),
                (label, ButtonKind.Primary, () => InstallShare(preview)));
        }

        _modal.Share = new ShareCard(preview, automatic);
        if (automatic)
        {
            _modal.SingleDownload = new FingeringShare.Item(preview);
            _scanAfter = Time.unscaledTime + 2;
        }
    }

    private void IgnoreShare(string id)
    {
        _modal = null;
        IgnoreShares(new[] { id });
    }

    private void IgnoreShares(string[] ids)
    {
        var settings = Main.Settings;
        _handledShares.UnionWith(ids);
        settings.EditorIgnoredDownloads = string.Join("|", ids.Concat(settings.EditorIgnoredDownloads.Split('|'))
            .Where(k => k.Length == 64).Distinct().Take(Math.Max(128, ids.Length)));
        settings.Save(Main.Mod);
    }

    private void InstallShare(FingeringShare.Preview preview)
    {
        if (_importTask != null || _modal == null) return;
        _modal = null;
        _shareKeys = preview.File.Keys;
        _handledShares.Add(preview.ContentKey);
        _pendingShare = preview;
        var hands = SaveFolder;
        var worlds = ImportWorlds;
        _importTask = Task.Run(() => FingeringShare.Install(preview, hands, worlds));
        _scanAfter = Time.unscaledTime + 10;
    }
}
