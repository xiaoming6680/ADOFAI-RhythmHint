using UnityModManagerNet;

namespace RhythmHint;

/// <summary>
/// 保存在 Mods\RhythmHint\Settings.xml。字段、默认值和修正都在 Core 的 SettingsFields.cs（同一个类的另一半，可以单测），
/// 这里只接上 UMM：基类 ModSettings 和保存。读由 Main.Load 自己来（不用 UMM 的 ModSettings.Load，原因见那里）。
/// 这一半不要加公开字段或属性：测试只看得到 Core 那一半，加在这里的不受兼容测试保护。
/// </summary>
public sealed partial class Settings : UnityModManager.ModSettings
{
    /// <summary>
    /// 读设置时出了问题、又没能另存原文件（或者文件打不开）：这次运行不保存，免得把玩家原来的设置覆盖掉（见 Main.Load）。
    /// 静态属性不会被存进设置文件。
    /// </summary>
    internal static bool SaveBlocked { get; set; }

    private static bool _loggedBlocked;

    public override void Save(UnityModManager.ModEntry modEntry)
    {
#if RHYTHMHINT_DEV
        if (AutoShot.Active)
        {
            // 后台自动截图（开发用，见 AutoShot）运行时一律不落盘：脚本会开关设置窗口、播放引导动画、走设置向导，
            // 这些都会顺手保存设置（还有 UMM 退出时的保存），而自动截图不能改玩家的设置文件
            AutoShot.CountBlockedSave();
            return;
        }
#endif

        if (SaveBlocked)
        {
            if (!_loggedBlocked)
            {
                _loggedBlocked = true;
                modEntry.Logger.Warning("设置：读取时出了问题、原文件没能另存，这次运行不保存设置，以免覆盖原文件");
            }

            return;
        }

        var path = GetPath(modEntry);
        try
        {
            Core.SettingsFile.Save(path, this);
        }
        catch (System.Exception ex)
        {
            modEntry.Logger.Error($"设置：保存 {path} 失败。");
            modEntry.Logger.LogException(ex);
        }
    }
}
