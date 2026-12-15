using System;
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
    private Task<FingeringShare.Preview?>? _checkingShare;
    private Task<FingeringShare.Installed>? _importTask;
    private FingeringShare.Preview? _pendingShare;
    private bool _fromDownloads;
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
        if (_importTask != null || _browsing || _modal != null) return;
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
        var area = new Rect(row.x, row.y, Mathf.Min(row.width - 170, Measure(label, 14).x + 76), row.height);
        FitLabel(new Rect(area.x + 60, area.y, area.width - 60, area.height), label, 14, Text2);
        var enabled = _ui.SwitchControl("detectShares", new Rect(area.x, area.y + 7, 46, 26), area, settings.EditorDetectDownloads);
        if (enabled == settings.EditorDetectDownloads) return;
        settings.EditorDetectDownloads = enabled;
        settings.Save(Main.Mod);
        _scanAfter = 0;
    }

    private void InspectImport(string path)
    {
        if (!_browsing || !_importBrowser || _importTask != null) return;
        CloseBrowser();
        _fromDownloads = false;
        _checkingShare = Task.Run<FingeringShare.Preview?>(() => FingeringShare.Inspect(path));
    }

    private bool CanPrompt => _visible && _page == Page.Library && !_drawer && !_browsing && _modal == null
        && !_drawerMotion.Drawing && !_browserMotion.Drawing && !_modalMotion.Drawing && !LoadingScreen.Active && !Typing;

    private void PollImports()
    {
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

        if (_importTask != null || !CanPrompt) return;
        if (_checkingShare != null)
        {
            if (!_checkingShare.IsCompleted) return;
            var task = _checkingShare;
            _checkingShare = null;
            var failed = task.Exception != null;
            if (_fromDownloads && !Main.Settings.EditorDetectDownloads) return;
            if (failed)
            {
                if (!_fromDownloads) Toast(Lang.T("不是可用的手序文件或关卡分享包。"), false);
                return;
            }

            if (task.Result is { } preview) AskImport(preview, _fromDownloads);
            return;
        }

        if (!Main.Settings.EditorDetectDownloads || Time.unscaledTime < _scanAfter) return;
        _scanAfter = Time.unscaledTime + 10;
        var folder = DownloadsFolder;
        if (folder.Length == 0) return;
        var hands = SaveFolder;
        var worlds = ImportWorlds;
        var ignored = Main.Settings.EditorIgnoredDownloads;
        _fromDownloads = true;
        _checkingShare = Task.Run(() =>
        {
            lock (_downloads) return _downloads.Next(folder, hands, worlds, ignored);
        });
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
    }

    private void IgnoreShare(string id)
    {
        _modal = null;
        var settings = Main.Settings;
        settings.EditorIgnoredDownloads = string.Join("|", new[] { id }.Concat(settings.EditorIgnoredDownloads.Split('|'))
            .Where(k => k.Length == 64).Distinct().Take(128));
        settings.Save(Main.Mod);
    }

    private void InstallShare(FingeringShare.Preview preview)
    {
        if (_importTask != null || _modal == null) return;
        _modal = null;
        _shareKeys = preview.File.Keys;
        _pendingShare = preview;
        var hands = SaveFolder;
        var worlds = ImportWorlds;
        _importTask = Task.Run(() => FingeringShare.Install(preview, hands, worlds));
        _scanAfter = Time.unscaledTime + 10;
    }
}
