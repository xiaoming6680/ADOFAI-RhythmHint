using System;
using System.IO;
using RhythmHint.Core;
using UnityEngine;
using UnityModManagerNet;

namespace RhythmHint;

/// <summary>UMM 入口（Info.json 的 EntryMethod）。</summary>
public static class Main
{
    private static GameObject? _host;

    internal static UnityModManager.ModEntry Mod { get; private set; } = null!;

    internal static Settings Settings { get; private set; } = null!;

    internal static Overlay? Overlay { get; private set; }

    /// <summary>读设置文件时出的问题（给玩家看，设置窗口概览页显示到玩家点「知道了」为止）；没出问题为 Empty。</summary>
    internal static Message SettingsNotice { get; set; } = Message.Empty;

    public static bool Load(UnityModManager.ModEntry modEntry)
    {
        Mod = modEntry;
        Settings = LoadSettings(modEntry);
#if RHYTHMHINT_DEV
        AutoShot.Start(); // 开发用的后台静音自动截图：只有带 -rhythmhint-autoshot 启动时生效（docs/自动截图测试.md），要在下面那次保存之前
#endif

        // 读失败时 LoadSettings 已经先把原文件另存好（另存不了就不让保存），这里保存不会覆盖掉玩家原来的设置
        if (Settings.MigrateDefaults(_newInstall))
        {
            Settings.Save(modEntry);
            modEntry.Logger.Log("设置：已完成旧版设置迁移");
        }

        modEntry.OnToggle = OnToggle;
        modEntry.OnGUI = entry => SettingsGui.Draw(Settings, Overlay);
        modEntry.OnSaveGUI = entry => Settings.Save(entry);
        return true;
    }

    private static bool _newInstall; // 没有设置文件：第一次装，不按旧版升级处理

    /// <summary>
    /// 自己读 Settings.xml，不用 UMM 的 ModSettings.Load：它读失败时只记一句「Can't read …」就返回全默认的设置，
    /// 接着迁移默认值那次保存就把玩家原来的文件覆盖掉（连同各谱选过的手序）。这里读失败时先另存原文件、再逐项读回能读的值（见 Core 的 SettingsFile），
    /// 读完把数值夹回设置窗口的范围（Settings.Normalize）。
    /// </summary>
    private static Settings LoadSettings(UnityModManager.ModEntry modEntry)
    {
        var settings = new Settings();
        var path = settings.GetPath(modEntry);
        var load = SettingsFile.Load<Settings>(path, DateTime.Now);
        settings = load.Value;
        _newInstall = load.Result == SettingsReadResult.Missing;
        Settings.SaveBlocked = !load.CanSave;
        switch (load.Result)
        {
            case SettingsReadResult.Recovered:
                modEntry.Logger.Warning($"设置：{path} 整份读取失败（{load.Error}）；"
                    + (load.BadCopy.Length > 0 ? $"原文件已另存为 {load.BadCopy}" : $"原文件另存失败（{load.BackupError}），这次运行不保存设置")
                    + $"；逐项读回，没读进来、改用默认值的：{(load.Unread.Count > 0 ? string.Join("、", load.Unread) : "无")}"
                    + (load.Truncated ? "，以及文件损坏处之后的所有设置" : string.Empty));
                SettingsNotice = load.BadCopy.Length == 0
                    ? Lang.M("已尽量读回原有设置，但无法另存原文件（{0}）。为免覆盖原有设置，本次运行期间不保存设置。", load.BackupError)
                    : load.Unread.Count > 0 && !load.Truncated
                        ? Lang.M("已尽量读回原有设置，有 {0} 项改用默认值（具体项目见日志）。原文件已另存为 {1}。", load.Unread.Count, Path.GetFileName(load.BadCopy))
                        : Lang.M("已尽量读回原有设置，无法读取的项目改用默认值。原文件已另存为 {0}。", Path.GetFileName(load.BadCopy));
                break;
            case SettingsReadResult.Unreadable:
                modEntry.Logger.Warning($"设置：{path} 打不开（{load.Error}），先用默认设置，这次运行不保存，以免覆盖原文件");
                SettingsNotice = Lang.M("无法读取设置文件（{0}）。为免覆盖原有设置，本次运行期间不保存设置。", load.Error);
                break;
        }

        var fixedFields = settings.Normalize();
        if (fixedFields.Count > 0)
        {
            modEntry.Logger.Warning($"设置：这些值超出设置窗口的范围或不合法，已修正：{string.Join("、", fixedFields)}");
        }

        return settings;
    }

    private static bool OnToggle(UnityModManager.ModEntry modEntry, bool enabled)
    {
        if (enabled)
        {
            if (_host == null)
            {
                _host = new GameObject("RhythmHint");
                UnityEngine.Object.DontDestroyOnLoad(_host);
                Overlay = _host.AddComponent<Overlay>();
                _host.AddComponent<IntroLayer>();
                _host.AddComponent<EditorLayer>(); // 游戏内手序编辑器（F9）
                // 加载界面总要挂上：手序编辑器的打开、换关、试玩也用它，回放的补丁装不上时只关回放。
                // 原来挂在回放后面，补丁装不上时编辑器盖上的幕布永远盖不满，整屏挡板挡住鼠标，F8、F9 都失效
                _host.AddComponent<LoadingLayer>();
                _host.AddComponent<UiCursor>(); // 设置、编辑器都要用，回放补丁不可用时也照常工作
                if (ApplyReplayPatches())
                {
                    _host.AddComponent<ReplayController>();
                    _host.AddComponent<ReplayHud>();
                }
            }
        }
        else if (_host != null)
        {
            ReplayPlayer.Stop();
            ReplayPlayer.Forget(); // 不留待换回的练习速度（补丁马上撤掉，没人再换回）
            if (_replayLoaded)
            {
                ReplayPatches.Remove();
            }
            UnityEngine.Object.Destroy(_host);
            _host = null;
            Overlay = null;
        }

        return true;
    }

    private static bool _replayLoaded;

    /// <summary>
    /// 装回放的补丁。单个补丁装不上（目标找不到、按名字找不唯一、Harmony 生成替换方法时出错）由 ReplayPatches.Try 接住，只关用到它的部分。
    /// 这里再兜底：Harmony 是 UMM 自带的，万一加载不了（UMM 版本太旧、文件缺失），或者别的意外异常漏出来，撤掉已经装上的部分、只关回放，
    /// 不让异常抛出 OnToggle（UMM 会把整个 Mod 判为没启用）。设置窗口挡输入的补丁（GameInputBlock）在 Overlay.Awake 里另装、另有同样的处理。
    /// </summary>
    private static bool ApplyReplayPatches()
    {
        try
        {
            ReplayPatches.Apply();
            _replayLoaded = true;
        }
        catch (Exception ex)
        {
            // 接住全部异常：这里是 OnToggle 前的最后一道，漏出去整个 Mod 都启用不了；日志写明原因，回放关闭
            _replayLoaded = false;
            Mod.Logger.Warning($"回放：装补丁时出错（{ex.GetType().Name}：{ex.Message}），这次运行关闭回放，其他功能照常");
            try
            {
                ReplayPatches.Remove(); // 撤掉已经装上的部分（Harmony 加载不了时什么都没装上，Remove 不碰 Harmony 的类型）
            }
            catch (Exception removeEx)
            {
                // 同上，不能漏出 OnToggle；撤不干净时回放的补丁平时只读、不改判定，留着也只是空转
                Mod.Logger.Warning($"回放：撤掉已装的补丁时出错（{removeEx.GetType().Name}：{removeEx.Message}）");
            }
        }

        return _replayLoaded;
    }
}
