using System;
using System.IO;
using System.Threading.Tasks;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 保存前填写文件名、作者和说明，检查会不会覆盖或另存。取消或写入失败不修改文档。
/// 作者预填：打开的是已有手序就用它原来的，新建的用上次保存时填的名字（<see cref="Settings.EditorAuthor"/>）。
/// 文件夹里同名的是别人的手序时会另存「名字 (2).json」（<see cref="EditSaver.TargetName"/>），对话框里说明不会覆盖原文件。
/// Enter 保存（作者框里按也算，说明框里 Enter 是换行），Esc 先离开输入框、再按取消；按钮上不写键，悬停时提示。窗口开着时游戏收不到按键（编辑器开着就挡）。
/// </summary>
internal sealed partial class EditorLayer
{
    private const string SaveFileField = "rh-ed-save-file";
    private const string SaveAuthorField = "rh-ed-save-author";
    private const string SaveCommentField = "rh-ed-save-comment";

    private bool _saving;
    private Vector2? _saveAnchor;
    private bool _saveFocus;
    private string _saveFile = string.Empty;
    private string _saveAuthor = string.Empty;
    private string _saveComment = string.Empty;
    private (string Author, string File)? _saveNameFor;
    private EditSaver.Target? _saveTarget;
    private Task<(EditSaver.Target? Target, Exception? Error)>? _saveCheck;
    private bool _savePreviewFailed;
    private string _saveError = string.Empty;

    // 预览和确认始终使用同一目录。自动截图的编辑测试只能写入本次运行的临时目录。
    internal static string SaveFolder
    {
        get
        {
#if RHYTHMHINT_DEV
            if (AutoShot.EditSandbox is { } sandbox)
            {
                return Path.Combine(sandbox, "Fingerings");
            }
#endif
            return FingeringSource.Folder;
        }
    }

    /// <summary>手序作者存进文件前的样子：去掉富文本标签和两头的空白（抽屉、保存对话框里填的都按它存）。</summary>
    private static string CleanAuthor(string author) => CustomFingering.PlainText(author).Trim();

    private static string SaveFailure(Exception error)
    {
        if (error is PathTooLongException) return Lang.T("文件名过长，请缩短后重试。");
        if (error is UnauthorizedAccessException)
            return Lang.T("无法访问保存位置。请检查文件夹权限和文件的只读属性。");
        if ((error.HResult & 0xffff) is 32 or 33)
            return Lang.T("文件正在使用中。请稍后重试，或换个文件名另存。");
        return Lang.T("保存失败：{0}", error.Message);
    }

    /// <summary>保存按钮和 Ctrl+S 走同一确认流程。</summary>
    private void Save(EditSession s)
    {
        // 拖动时也能按 Ctrl+S，上一轮成功提示不能和本次保存错误同时出现。
        CancelPointer();
        if (_toastOk && _toastDo == null) DismissToast();
        var doc = s.Tab.Doc;
        _saving = true;
        _saveFocus = true;
        _saveFile = EditSaver.EditableStem(doc.FileName);
        _saveAuthor = doc.Author.Length > 0 ? doc.Author : Main.Settings.EditorAuthor;
        _saveComment = doc.Comment;
        _saveNameFor = null;
        _saveTarget = null;
        _saveCheck = null;
        _savePreviewFailed = false;
        _saveError = string.Empty;
    }

    private void CancelSave()
    {
        _saving = _saveFocus = false;
        ReleaseSavePreview();
        GUIUtility.keyboardControl = 0;
    }

    private void ReleaseSavePreview()
    {
        _saveCheck = null;
        // 退场动画仍然显示目标名称，释放用于检查冲突的旧文件内容。
        if (_saveTarget is { } target) _saveTarget = new EditSaver.Target(target.Name, target.Exists);
    }

    /// <summary>确认和预览必须对应同一组输入。出错时留在原处，文件名和说明都保留。</summary>
    private void ConfirmSave(EditSession s)
    {
        if (!_saving || _saveNameFor is not { } fields ||
            fields.File != EditSaver.FileNameFromInput(_saveFile) || fields.Author != CleanAuthor(_saveAuthor))
        {
            return;
        }

        if (_savePreviewFailed)
        {
            // 文件刚才被占用。重试只检查位置，等玩家看清是否会覆盖后再次确认。
            _saveNameFor = null;
            RefreshSaveName(s);
            return;
        }
        if (_saveTarget is not { } target) return;
        var input = new EditSaver.Input(fields.File, fields.Author, _saveComment);
        // 编辑别人分享的文件时，保留原署名并不代表玩家要用它给今后的新手序署名。
        var rememberAuthor = input.Author.Length > 0 && input.Author != CleanAuthor(s.Tab.Doc.Author);
        if (!SaveNow(s, input, target))
        {
            return;
        }

        if (rememberAuthor && input.Author != Main.Settings.EditorAuthor)
        {
            Main.Settings.EditorAuthor = input.Author;
            Main.Settings.Save(Main.Mod);
        }

        CancelSave();
    }

    /// <summary>只有文件名或作者变化时才重新检查。同名的手序放在后台读，过期结果不会回写。</summary>
    private void RefreshSaveName(EditSession s)
    {
        var author = CleanAuthor(_saveAuthor);
        var name = EditSaver.FileNameFromInput(_saveFile);
        if (_saveNameFor != (author, name))
        {
            _saveNameFor = (author, name);
            _saveTarget = null;
            _saveCheck = null;
            _savePreviewFailed = false;
            _saveError = string.Empty;
            if (!EditSaver.ValidName(name))
            {
                _saveError = FileNameError(name);
                return;
            }

            var folder = SaveFolder;
            var check = EditSaver.PrepareTargetCheck(s.Tab.Doc, folder, author, DateTimeOffset.Now, name);
            if (check == null)
            {
                _saveTarget = new EditSaver.Target(name, false);
            }
            else
            {
                _saveCheck = Task.Run<(EditSaver.Target?, Exception?)>(() =>
                {
                    try
                    {
                        return (check(), null);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return (null, ex);
                    }
                });
            }
        }

        if (_saveCheck is { IsCompleted: true } finished)
        {
            _saveCheck = null;
            var result = finished.GetAwaiter().GetResult();
            _saveTarget = result.Target;
            _savePreviewFailed = result.Target == null;
            _saveError = result.Error == null ? string.Empty : SaveFailure(result.Error);
        }
    }

    /// <summary>对话框：背后压暗，面板由略小、由淡到实地出现（不透明，底下的编辑页不透上来）。</summary>
    private void DrawSaveDialog(Rect whole, EditSession s)
    {
        var saved = Alpha;
        var matrix = GUI.matrix;
        var w = Mathf.Min(720, whole.width - 160);
        const float h = 610;
        var r = new Rect(whole.center.x - (w / 2), whole.center.y - (h / 2), w, h);
        try
        {
            PresentDialog(whole, r, _saveMotion, _saveAnchor, 0.72f, new Color(0.06f, 0.064f, 0.08f, 1f), Ui.CardRadius);
            Stroke(r, With(Color.white, 0.08f), 1, Ui.CardRadius);
            var x = r.x + 36;
            var iw = r.width - 72;
            var y = r.y + 30;
            Label(new Rect(x, y, iw, 36), Lang.T("保存手序"), 25, Text, Face.Display);
            y += 40;
            Label(new Rect(x, y, iw, 20), Lang.T("作者和说明会写进手序文件，分享给他人时对方可以看到。"), 13, Text3);
            y += 36;

            Label(new Rect(x, y, iw, 20), Lang.T("文件名"), 13, Text2);
            y += 26;
            if (_ui.Interactive && _saveFocus && Event.current.type == EventType.Repaint)
            {
                _saveFocus = false;
                GUI.FocusControl(SaveFileField);
            }

            _saveFile = NameField(SaveFileField, new Rect(x, y, iw, 46), _saveFile);
            y += 46 + 16;
            Label(new Rect(x, y, iw, 20), Lang.T("手序作者"), 13, Text2);
            y += 26;
            _saveAuthor = TextBox(SaveAuthorField, new Rect(x, y, iw, 46), _saveAuthor);
            y += 46 + 16;

            var caption = Lang.T("说明");
            var offset = Measure(caption, 13).x + 12;
            Label(new Rect(x, y, offset, 20), caption, 13, Text2);
            FitLabel(new Rect(x + offset, y, iw - offset, 20), Lang.T("可不填，例如适用的键位习惯、参考的视频，或尚待调整的段落。"), 12, Text3);
            y += 26;
            _saveComment = Area(SaveCommentField, new Rect(x, y, iw, 124), _saveComment);
            y += 124 + 18;

            if (_saving)
            {
                RefreshSaveName(s);
            }

            var overwrite = _saveTarget is { Exists: true };
            var destination = _saveTarget?.Name ?? "…";
            if (_saveError.Length > 0)
            {
                Label(new Rect(x, y, iw, 62), _saveError, 13, Danger, wrap: true, anchor: TextAnchor.UpperLeft);
            }
            else
            {
                FitLabel(new Rect(x, y, iw, 20), Lang.T("将保存为 {0}", destination), 13, Text2);
                var notice = new Rect(x, y + 24, iw, 40);
                if (overwrite)
                {
                    Label(notice, Lang.T("将覆盖已有手序。如需保留原文件，请修改文件名。"), 12, Gold, wrap: true, anchor: TextAnchor.UpperLeft);
                }
                else if (s.Doc.NeedsRepairCopy)
                {
                    FitLabel(notice, Lang.T("保存时会另存一份，保留原文件。"), 13, Gold);
                }
                else if (_saveTarget != null && destination != _saveNameFor?.File)
                {
                    Label(notice, Lang.T("文件夹中已有同名的其他手序（其他谱面、其他键数或其他作者），本次将另存为新文件，不会覆盖原文件。"), 12, Gold, wrap: true, anchor: TextAnchor.UpperLeft);
                }
            }

            // 按钮：取消（Esc）、保存（Enter）
            var by = r.yMax - 30 - 46;
            var saveLabel = _savePreviewFailed ? Lang.T("重试") : overwrite ? Lang.T("覆盖保存") : Lang.T("保存");
            var icon = _savePreviewFailed ? "refresh" : "save";
            var sw = Ui.ButtonWidth(saveLabel, icon, true) + 36;
            var saveRect = new Rect(r.xMax - 36 - sw, by, sw, 46);
            var interactive = _ui.Interactive;
            var enabled = _savePreviewFailed || _saveTarget != null;
            _ui.Interactive &= enabled;
            var before = Alpha;
            Alpha *= enabled ? 1 : 0.38f;
            _ui.Hue = overwrite ? Gold : Ok;
            _ui.KeyTip("savedlg", saveRect, "Enter");
            var submit = _ui.Button("savedlg", saveRect, saveLabel, icon, ButtonKind.Primary, true);
            _ui.Hue = Accent;
            _ui.Interactive = interactive;
            Alpha = before;
            if (enabled && submit)
            {
                ConfirmSave(s);
                return;
            }

            var cancel = Lang.T("取消");
            var cw = Ui.ButtonWidth(cancel, "close") + 16;
            var cancelRect = new Rect(saveRect.x - 12 - cw, by + 3, cw, 40);
            _ui.KeyTip("savecancel", cancelRect, "Esc");
            if (_ui.Button("savecancel", cancelRect, cancel, "close", ButtonKind.Ghost))
            {
                CancelSave();
            }
        }
        finally
        {
            GUI.matrix = matrix;
            Alpha = saved;
        }
    }
}
