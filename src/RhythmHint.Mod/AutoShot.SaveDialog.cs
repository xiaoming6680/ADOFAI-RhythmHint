using System;
using System.Collections;
using System.IO;
using RhythmHint.Core;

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
        Open("XIAOMING6680", "2");
        yield return Wait(0.75f);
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

        Checks["namedSave"] = true;
    }
}
