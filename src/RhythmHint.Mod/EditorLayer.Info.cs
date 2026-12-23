using System;
using System.IO;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 手序信息抽屉（示意页 v2 第 3 页）：从右边滑出、后面压暗。只放要填的三项（作者、说明、文件名）和保存位置，
/// 谱面信息只读；字号、间距大，一组之间留出整行空白。
/// 编辑页的抽屉分「手序信息」「快捷键」「编辑工具」三页；曲库页（<paramref name="s"/> 为 null）只有快捷键（见 .Shortcuts）。
/// </summary>
internal sealed partial class EditorLayer
{
    private const float DrawerWidth = 560;
    private const string AuthorField = "rh-ed-author";
    private const string CommentField = "rh-ed-comment";
    private const string FileField = "rh-ed-file";

    private string _fileText = string.Empty;  // 文件名输入框里的字（不含 .json；不合法时先留在框里）
    private string _fileFor = string.Empty;   // _fileText 是哪个文档、哪个文件名时填的
    private GUIStyle? _areaStyle;

    private void Drawer(EditSession? s, Rect whole)
    {
        if (!_drawerMotion.Drawing)
        {
            return;
        }

        var saved = Alpha;
        Alpha = saved * _drawerMotion.Dim;
        Fill(whole, With(Color.black, 0.45f));

        var shown = Motion.Reduced ? 1 : Mathf.Clamp01(_drawerMotion.Position);
        var r = new Rect(whole.xMax - (DrawerWidth * shown), 0, DrawerWidth, whole.height);
        if (_drawer && _ui.Interactive && Event.current.type == EventType.MouseDown && Event.current.mousePosition.x < r.x)
        {
            _drawer = false;
            GUIUtility.keyboardControl = 0;
            Event.current.Use();
        }

        // 面板和内容一起跟随同一位置，关到一半再打开时不再重播文字的入场。
        Alpha = saved * (Motion.Reduced ? _drawerMotion.Opacity : Mathf.Clamp01(shown * 5));
        Fill(r, new Color(0.07f, 0.075f, 0.088f, 1f));
        Fill(new Rect(r.x, r.y, 1, r.height), With(Color.white, 0.07f));
        var interactive = _ui.Interactive;
        _ui.Interactive = interactive && _drawer;
        DrawerContents(s, new Rect(r.x + 44, r.y + 40, r.width - 88, r.height - 80));
        _ui.Interactive = interactive;
        Alpha = saved;
    }

    private void DrawerContents(EditSession? s, Rect r)
    {
        if (_ui.Button("drawerclose", new Rect(r.xMax - 36, r.y + 2, 36, 36), string.Empty, "close", ButtonKind.Ghost))
        {
            _drawer = false;
            GUIUtility.keyboardControl = 0;
        }

        if (s == null)
        {
            Label(new Rect(r.x, r.y, r.width, 40), Lang.T("快捷键"), 25, Text, Face.Display);
        }
        else
        {
            var pages = new[] { Lang.T("手序信息"), Lang.T("快捷键"), Lang.T("编辑工具") };
            var picked = _ui.Segmented("drawertab", new Rect(r.x, r.y + 2, Mathf.Min(r.width - 44, Ui.SegmentedWidth(pages)), 36), pages, _drawerTab);
            if (picked != _drawerTab && picked >= 0)
            {
                _drawerTab = picked;
                GUIUtility.keyboardControl = 0;
            }
        }

        if (s == null || _drawerTab == 1)
        {
            ShortcutList(s, new Rect(r.x, r.y + 76, r.width, r.height - 76));
            return;
        }

        var content = new Rect(r.x, r.y + 76, r.width, r.height - 76);
        if (_drawerTab == 2) { EditingOptions(s, content); return; }

        var tab = s.Tab;
        var doc = tab.Doc;

        var y = r.y + 76;
        Section(r.x, ref y, Lang.T("手序"));
        FieldLabel(r.x, ref y, Lang.T("手序作者"));
        var author = TextBox(AuthorField, new Rect(r.x, y, r.width, 46), doc.Author);
        if (author != doc.Author)
        {
            doc.Author = author;
            s.Touched(tab);
        }

        y += 46 + 20;
        FieldLabel(r.x, ref y, Lang.T("说明"));
        var comment = Area(CommentField, new Rect(r.x, y, r.width, 96), doc.Comment);
        if (comment != doc.Comment)
        {
            doc.Comment = comment;
            s.Touched(tab);
        }

        y += 96 + 20;
        FieldLabel(r.x, ref y, Lang.T("文件名"));
        var key = doc.DraftId + "|" + doc.FileName;
        if (_fileFor != key && GUI.GetNameOfFocusedControl() != FileField)
        {
            _fileFor = key;
            _fileText = EditSaver.EditableStem(doc.FileName);
        }

        _fileText = NameField(FileField, new Rect(r.x, y, r.width, 46), _fileText);
        var wanted = EditSaver.FileNameFromInput(_fileText);
        var usable = EditSaver.ValidName(wanted);
        if (usable && wanted != doc.FileName)
        {
            doc.FileName = wanted;
            _fileFor = doc.DraftId + "|" + doc.FileName;
            s.Touched(tab);
        }

        y += 46 + 6;
        if (!usable)
        {
            FitLabel(new Rect(r.x, y, r.width, 20), FileNameError(wanted), 12, Danger);
        }

        y += 40;
        Section(r.x, ref y, Lang.T("谱面"));
        var chart = Lang.T("曲名 {0}　　曲师 {1}　　谱师 {2}", Blank(doc.Song), Blank(doc.Artist), Blank(doc.Charter));
        var ch = WrappedHeight(chart, 14, r.width);
        Label(new Rect(r.x, y, r.width, ch), chart, 14, Text2, wrap: true, anchor: TextAnchor.UpperLeft);
        y += ch + 8;
        Label(new Rect(r.x, y, r.width, 20), Lang.T("以上信息取自关卡文件，不可修改。"), 13, Text3);
        y += 56;

        Section(r.x, ref y, Lang.T("保存位置"));
        var path = Path.Combine(FingeringSource.Folder, doc.FileName);
        var box = new Rect(r.x, y, r.width, 44);
        Fill(box, With(Color.white, 0.04f), 10);
        Label(new Rect(box.x + 16, box.y, box.width - 32, box.height), Ellipsize(ShortPath(path), 12, box.width - 32, Face.Mono), 12, Text2, Face.Mono);
        y += 52;
        var note = Lang.T("同名文件属于其他谱面、其他键数或其他作者时，另存为「名称 (2).json」。他人分享的手序放入手序文件夹后，即可在曲库中看到。");
        var nh = WrappedHeight(note, 13, r.width);
        Label(new Rect(r.x, y, r.width, nh), note, 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);
        y += nh + 40;

        var folder = Lang.T("打开手序文件夹");
        if (_ui.Button("folder", new Rect(r.x, r.yMax - 44, Ui.ButtonWidth(folder, "folder") + 8, 44), folder, "folder"))
        {
            Main.Overlay?.OpenFingeringFolder();
        }
    }

    private static string Blank(string text) => text.Length > 0 ? text : "—";

    /// <summary>手序文件夹在 Mod 目录里，路径很长：从 Mods 开始写。</summary>
    private static string ShortPath(string path)
    {
        var i = path.IndexOf(Path.DirectorySeparatorChar + "Mods" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return i >= 0 ? path.Substring(i + 1) : path;
    }

    private static void Section(float x, ref float y, string title)
    {
        Label(new Rect(x, y, 300, 18), title, 12, Text3);
        y += 28;
    }

    private static void FieldLabel(float x, ref float y, string title)
    {
        Label(new Rect(x, y, 300, 20), title, 14, Text2, bold: true);
        y += 28;
    }

    private static string FileNameError(string name) =>
        name.Length <= 5 ? Lang.T("文件名不得为空。")
        : name.Length > 255 ? Lang.T("文件名过长，不得超过 250 个字符。")
        : EditDraft.InvalidFileCharacters(name) ? Lang.T("文件名不得包含 \\ / : * ? \" < > | 等字符。")
        : Lang.T("此文件名不可用，请换一个名称。");

    // 后缀是独立标签。光标、选择、复制和删除只作用于左侧输入框。
    private string NameField(string id, Rect r, string value, string? extension = null)
    {
        var badgeWidth = extension == FingeringShare.Extension ? 162 : 72;
        var badge = new Rect(r.xMax - badgeWidth, r.y, badgeWidth, r.height);
        Fill(badge, With(Color.white, 0.045f), 12);
        Label(badge, extension ?? EditSaver.Extension, 14, Text2, Face.Mono, anchor: TextAnchor.MiddleCenter);
        string Stem(string text) => extension == null ? EditSaver.EditableStem(text) : EditorExport.EditableStem(text);
        var typed = TextBox(id, new Rect(r.x, r.y, r.width - badgeWidth - 8, r.height), Stem(value));
        var stem = Stem(typed);
        if (typed != stem && GUIUtility.keyboardControl != 0 && GUI.GetNameOfFocusedControl() == id)
        {
            // 粘贴后同步 IMGUI 的编辑缓冲，避免下一帧光标仍在已经移除的后缀里。
            var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
            editor.text = stem;
            editor.cursorIndex = editor.selectIndex = stem.Length;
        }

        return stem;
    }

    private string TextBox(string name, Rect r, string text)
    {
        var focused = GUI.GetNameOfFocusedControl() == name;
        Fill(r, With(Color.white, focused ? 0.06f : 0.04f), 12);
        Stroke(r, focused ? With(Ok, 0.8f) : With(Color.white, 0.07f), focused ? 1.5f : 1, 12);
        var result = _ui.TextField(name, new Rect(r.x + 16, r.y, r.width - 32, r.height), text, 15, out _);
        return TextLimit.Clip(result, EditDocument.MaxNameLength);
    }

    /// <summary>多行输入框（说明）。</summary>
    private string Area(string name, Rect r, string text)
    {
        var focused = GUI.GetNameOfFocusedControl() == name;
        Fill(r, With(Color.white, focused ? 0.06f : 0.04f), 12);
        Stroke(r, focused ? With(Ok, 0.8f) : With(Color.white, 0.07f), focused ? 1.5f : 1, 12);
        if (!_ui.Interactive)
        {
            Label(new Rect(r.x + 16, r.y + 12, r.width - 32, r.height - 24), text, 14, Text, wrap: true, anchor: TextAnchor.UpperLeft);
            return text;
        }

        var style = InputStyle(14, Text);
        _areaStyle ??= new GUIStyle(style);
        _areaStyle.font = style.font;
        _areaStyle.fontSize = style.fontSize;
        _areaStyle.normal.textColor = style.normal.textColor;
        _areaStyle.focused.textColor = style.focused.textColor;
        _areaStyle.wordWrap = true;
        _areaStyle.alignment = TextAnchor.UpperLeft;
        GUI.SetNextControlName(name);
        var before = GUIUtility.hotControl;
        try
        {
            var result = GUI.TextArea(new Rect(r.x + 16, r.y + 12, r.width - 32, r.height - 24), text, EditDocument.MaxCommentLength, _areaStyle);
            return TextLimit.Clip(result, EditDocument.MaxCommentLength);
        }
        finally { _ui.TrackNativePointer(before); }
    }
}
