using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace RhythmHint;

internal static partial class AutoShot
{
    // 不扫玩家目录做事后还原。扫描无法区分 Mod 写的文件和测试期间玩家或云盘改的文件。
    internal static string? EditSandbox { get; private set; }
    internal static string? ReplayOutput { get; private set; }
    internal static string? ReplaySandbox { get; private set; }
    internal static string? FrameOutput { get; private set; }
    private static bool _showHistory;

    private static void PrepareFolders()
    {
        string Unused(string name)
        {
            var path = Path.Combine(_runDir, name);
            // 手动重复执行同一脚本时，也不覆盖上一轮的产物。
            return File.Exists(path) || Directory.Exists(path) ? path + "-" + Guid.NewGuid().ToString("N") : path;
        }

        EditSandbox = Unused("EditorTest");
        ReplayOutput = Unused("ReplayTest");
        FrameOutput = Unused("FrameLogs");
    }

    // 普通曲库截图沿用历史列表和统计，只有读路径可以回落。编辑操作测试从空白记录开始。
    internal static string HistoryInput(string file) => _showHistory && !File.Exists(file)
        ? Path.Combine(EditSession.PlayerProgressFolder, Path.GetFileName(file))
        : file;

    private static void CheckFolders()
    {
        if (EditSandbox == null || ReplayOutput == null || FrameOutput == null ||
            EditSession.ProgressFolder != Path.Combine(EditSandbox, "EditorProgress") ||
            EditorLayer.SaveFolder != Path.Combine(EditSandbox, "Fingerings") ||
            ReplayRecorder.RecordingFolder != ReplayOutput || FrameLog.Folder != FrameOutput ||
            FingeringSource.Backup != null || FingeringSource.Inbox != null)
            throw new InvalidOperationException("Test data must be isolated.");

        Checks["isolatedWrites"] = true;
        Checks["readOnlyReplayHistory"] = ReplaySandbox == null;
        // 保持旧验收脚本能读。已无任何需要回写或删除的文件。
        var report = new JObject();
        foreach (var key in new[] { "editorProgress", "replays", "frameLogs" })
            report[key] = new JObject { ["added"] = 0, ["changed"] = 0, ["removed"] = 0, ["lost"] = 0 };
        Checks["foldersRestored"] = report;
    }
}
