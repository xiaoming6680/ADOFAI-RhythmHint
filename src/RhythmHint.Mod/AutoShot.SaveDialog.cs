using System;
using System.Collections;
using System.IO;
using RhythmHint.Core;
using GUIUtility = UnityEngine.GUIUtility;

namespace RhythmHint;

/// <summary>只操作编辑测试目录中的固定样例，不接受脚本传入路径或要覆盖的文件名。</summary>
internal static partial class AutoShot
{
    private static IEnumerator CheckNamedSave(EditorLayer editor, EditSession s)
    {
        if (!_savesBlocked || EditSandbox == null || EditorLayer.SaveFolder != Path.Combine(EditSandbox, "Fingerings"))
        {
            throw new InvalidOperationException("Named save requires an isolated editor test.");
        }

        var stem = Lang.T("练习稿") + " 4K";
        var name = stem + ".json";
        var folder = EditorLayer.SaveFolder;
        var file = Path.Combine(folder, name);
        var copy = Path.Combine(folder, stem + " (2).json");
        if (Directory.Exists(folder))
        {
            throw new InvalidOperationException("Named save requires a fresh folder.");
        }

        var type = typeof(EditorLayer);
        void Open(string author, string comment)
        {
            Call(editor, type, "Save", s);
            editor.SampleSaveName(name);
            SetField(editor, type, "_saveAuthor", author);
            SetField(editor, type, "_saveComment", comment);
        }

        void Confirm(string expected, bool exists)
        {
            if ((string?)GetField(editor, type, "_saveFile") != stem)
                throw new InvalidOperationException("The extension must be outside the editable field.");
            if (GetField(editor, type, "_saveTarget") is not EditSaver.Target target || target != new EditSaver.Target(expected, exists))
            {
                throw new InvalidOperationException("The save preview does not match the expected target.");
            }

            Call(editor, type, "ConfirmSave", s);
            if (s.Doc.FileName != expected || s.Doc.MetaDirty || s.History.Dirty)
            {
                throw new InvalidOperationException("The file was not saved as previewed.");
            }
        }

        Open("XIAOMING6680", "1");
        yield return Wait(0.75f);
        Confirm(name, false);
        yield return Wait(0.6f);
        Main.Settings.EditorAuthor = "My nickname";
        // 网盘暂时独占了要预览的同名文件。解锁后不用改名或重填说明就能重试，重试不能直接写。
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // 刚保存后，拖动中再次按 Ctrl+S。新弹窗不能继承旧提示或拖动。
            var ui = (Ui)GetField(editor, type, "_ui")!;
            if (GUIUtility.hotControl != 0) throw new InvalidOperationException("Expected a free pointer.");
            try
            {
                ui.CapturePointer(123456789, slider: true);
                Open("XIAOMING6680", "2");
                Checks["saveReleasedPointer"] = GUIUtility.hotControl == 0 && !ui.Dragging;
            }
            finally { ui.ReleasePointer(); }
            yield return WaitFor(() => GetField(editor, type, "_saveError") is string { Length: > 0 }, 5);
            yield return Wait(0.75f);
            if (GetField(editor, type, "_saveTarget") != null)
                throw new InvalidOperationException("Locked save target was not blocked.");
            yield return Shot("save-locked");
            Checks["saveClearedNotice"] = !((WindowMotion)GetField(editor, type, "_toastMotion")!).Drawing;
            if (!Checks.Value<bool>("saveReleasedPointer") || !Checks.Value<bool>("saveClearedNotice"))
                throw new InvalidOperationException("Reopening Save kept a stale drag or success notification.");
            Checks["saveBusyMessage"] = GetField(editor, type, "_saveError") as string == Lang.T("文件正在使用中。请稍后重试，或换个文件名另存。");
        }
        Call(editor, type, "ConfirmSave", s);
        yield return WaitFor(() => GetField(editor, type, "_saveTarget") != null, 5);
        if (GetField(editor, type, "_saveTarget") is not EditSaver.Target { Exists: true } ||
            GetField(editor, type, "_saveComment") as string != "2" || CustomFingering.Parse(File.ReadAllText(file)).Comment != "1")
            throw new InvalidOperationException("Save retry lost input, stayed blocked or overwrote without confirmation.");
        Checks["savePreviewRetry"] = true;
        yield return Wait(0.45f);
        yield return Shot("save-overwrite");
        Confirm(name, true);
        if (Main.Settings.EditorAuthor != "My nickname")
            throw new InvalidOperationException("Preserving the file author changed the player's default author.");
        Checks["keptAuthor"] = true;
        yield return Wait(0.6f);
        Open(string.Empty, "3");
        yield return Wait(0.75f);
        yield return Shot("save-copy");
        Confirm(Path.GetFileName(copy), false);
        if (CustomFingering.Parse(File.ReadAllText(file)).Comment != "2" ||
            CustomFingering.Parse(File.ReadAllText(copy)).Comment != "3")
        {
            throw new InvalidOperationException("The original and the copy did not survive.");
        }

        // 在临时文件已写、目标还没被替换的间隙，模拟外部程序写了一个同长度的版本。
        var other = Path.Combine(EditSandbox, "save-race.txt");
        var original = new string('A', 8192) + "1";
        var changed = new string('A', 8192) + "2";
        File.WriteAllText(other, original);
        var replaced = AtomicFile.TryReplaceText(other, original, output =>
        {
            AtomicFile.WriteText(output, "local");
            File.WriteAllText(other, changed);
        });
        if (replaced || File.ReadAllText(other) != changed || Directory.GetFiles(EditSandbox, "*.tmp").Length != 0)
            throw new InvalidOperationException("Concurrent change lost or temporary file left behind.");
        Checks["saveLastChange"] = true;
        Checks["namedSave"] = true;
    }
}
