using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.Core.EditorExport;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

internal sealed partial class EditorLayer
{
    private EditDocument? _exportDoc;
    private string _exportTitle = "", _exportArtist = "", _exportAuthor = "", _exportOffset = "";
    private string _exportMessage = "", _exportPath = "";
    private Task<string>? _packing;
    private EditDocument? _packingDoc;
    private static string ExportFolder => Path.Combine(Path.GetDirectoryName(EditSession.ProgressFolder)!, "Exports");

    private ExportFormat _exportFormat;
    // 两页一起滑动时，左边的列表仍然显示原来的格式和扩展名。
    private ExportFormat ListFormat => _exportFormat == ExportFormat.Phira ? _beforePhira : _exportFormat;
    private float _phiraProgress;
    private string _leavingStem = "";
    private string DisplayStem(ExportFormat format) => format == _exportFormat ? _exportStem : _leavingStem;
    private bool _canBundle;
    private bool Bundle => _exportFormat == ExportFormat.Bundle;
    private bool Sharing => Bundle || _exportFormat == ExportFormat.Fingering;
    private string _suggestedStem = "";
    private float _exportAt;
    private string _initialAuthor = "";
    private string _exportStem = "";
    private string _exportFolder = "";
    private bool _exportMore;

    private void ChooseExportFormat(ExportFormat format)
    {
        if (_packing != null || _exportDoc == null || (format == ExportFormat.Bundle && !_canBundle)) return;
        if (_exportFormat != format)
        {
            CancelPointer();
            _leavingStem = _exportStem;
            _exportMessage = _exportPath = "";
            if (format == ExportFormat.Phira)
            {
                _beforePhira = _exportFormat;
                _phira ??= new PhiraDraft(_exportDoc);
            }
            _exportFormat = format;
        }

        // 只替换自动建议的名字，玩家自己输入的主名跨格式保留。
        var suggested = Sharing ? EditSaver.EditableStem(_exportDoc.FileName)
            : Path.GetFileNameWithoutExtension(ChartExport.SuggestedName(_exportDoc, _exportTitle, _exportArtist, format));
        if (_exportStem == _suggestedStem) _exportStem = suggested;
        _suggestedStem = suggested;
        if (Sharing) _exportMore = false;
        GUIUtility.keyboardControl = 0;
    }

    private static string PreviousExportFolder()
    {
#if RHYTHMHINT_DEV
        if (AutoShot.Active) return ExportFolder;
#endif
        var path = Main.Settings.EditorExportFolder;
        return !string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path) ? path : ExportFolder;
    }

    private void ToggleExportMore()
    {
        if (Sharing) return;
        _exportMore = !_exportMore;
        GUIUtility.keyboardControl = 0;
    }

    private void OpenExport(EditSession s)
    {
        if (_page != Page.Edit || _saving || _drawer || _modal != null) return;
        // 离开导出页继续改键时，后台打包的仍是上一次点击时的快照。
        // 不要让它的完成回调把旧文件显示为新稿的导出结果。
        if (_packing != null)
        {
            Toast(ExportProgress(), true);
            return;
        }
        if (_player.Playing)
        {
            _player.Pause();
            s.ViewTime = _player.Position;
        }

        CancelPointer();
        _viewTarget = double.NaN;
        GUIUtility.keyboardControl = 0;
        _coverMoving = false;
        if (_toastDo != null) DismissToast();
        _page = Page.Export;
        _exportAt = Now;
        _phiraProgress = 0;
        Motion.Set("ed:phiraPage", 0);
        _exportMore = false;
        Motion.Set("ed:moreExport", 0);
        if (_exportFolder.Length == 0) _exportFolder = PreviousExportFolder();
        _phira = null;
        var doc = s.Doc;
        var author = ChartExport.Field(doc.Author, Main.Settings.EditorAuthor, doc.Charter, "RhythmHint");
        if (_exportDoc != doc)
        {
            _exportDoc = doc;
            _exportTitle = ChartExport.Field(doc.Song, Path.GetFileNameWithoutExtension(doc.FileName), "RhythmHint");
            _exportArtist = ChartExport.Field(doc.Artist, "Unknown");
            _exportAuthor = author;
            _exportStem = _suggestedStem = "";
            _exportOffset = (s.MusicOffset * 1000).ToString("0.###", CultureInfo.InvariantCulture);
            _exportMessage = _exportPath = "";
        }
        else if (_exportAuthor == _initialAuthor)
        {
            _exportAuthor = author;
        }

        _initialAuthor = author;
        _canBundle = FingeringShare.CanPackage(s.LevelPath) && File.Exists(s.LevelPath) && !ADOBase.isLevelEditor;
        _exportMessage = _exportPath = "";
        ChooseExportFormat(_canBundle ? ExportFormat.Bundle : ExportFormat.Fingering);
    }

    private void ReturnFromExport()
    {
        CancelPointer();
        GUIUtility.keyboardControl = 0;
        _phira = null;
        _page = Page.Edit;
        _fieldAt = Now;
    }

    private void PollExport()
    {
        if (_packing is not { IsCompleted: true } task) return;
        var failure = task.Exception?.GetBaseException();
        var message = failure is InvalidDataException ? Lang.T("无法打包关卡，请检查关卡文件和素材路径，或选择仅导出手序。")
            : failure != null ? Lang.T("导出失败：{0}", failure.Message) : "";
        if (failure == null)
        {
            if (_packedLayout != null) RememberPhira(_packedLayout);
            var folder = Path.GetDirectoryName(task.Result)!;
            var remember = string.Equals(folder, ExportFolder, StringComparison.OrdinalIgnoreCase) ? "" : folder;
            if (Main.Settings.EditorExportFolder != remember)
            {
                Main.Settings.EditorExportFolder = remember;
                Main.Settings.Save(Main.Mod);
            }
        }

        if (_packingDoc == _exportDoc)
        {
            _exportMessage = message;
            if (failure == null) _exportPath = task.Result;
        }

        if (_visible && (_page != Page.Export || _packingDoc != _exportDoc))
            Toast(failure == null ? Lang.T("已导出 {0}", Path.GetFileName(task.Result)) : message, failure == null);
        _packedLayout = null;
        _packing = null;
        _packingDoc = null;
    }

    private void ExportPage(EditSession s, Rect whole)
    {
        Fill(whole, Base);
        Ambient(whole, PaletteOf(s.Artwork, s.Artwork.Hue), 1);

        var target = _exportFormat == ExportFormat.Phira ? 1f : 0f;
        _phiraProgress = Motion.Animate("ed:phiraPage", target, Motion.Reduced ? Motion.Press : Motion.Panel);
        if (Mathf.Abs(_phiraProgress - target) > .01f)
        {
            // 只在换页的绘制事件画两页。两侧的输入框和导出按钮都不能误收这次点击。
            if (Repaint) DrawPhiraTransition(s, whole);
            return;
        }

        if (target == 1) PhiraPage(s, whole, _phira!);
        else ExportFormats(s, whole);
    }

    private void DrawPhiraTransition(EditSession s, Rect whole)
    {
        var interactive = _ui.Interactive;
        _ui.Interactive = false;
        try
        {
            var t = Mathf.SmoothStep(0, 1, _phiraProgress);
            // 两页沿同一条水平线进出，中间留一个卡片间距。精简动效只淡出、淡入，避免文字叠在一起。
            var distance = (ExportWidth(whole) + PhiraWidth(whole)) * .5f + 24;
            var list = Motion.Reduced ? Mathf.Clamp01(1 - 2 * t) : 1 - t * t;
            var detail = Motion.Reduced ? Mathf.Clamp01(2 * t - 1) : 1 - (1 - t) * (1 - t);
            Shifted(-distance * t, 0, list, () => ExportFormats(s, whole));
            Shifted(distance * (1 - t), 0, detail, () => PhiraPage(s, whole, _phira!));
        }
        finally
        {
            _ui.Interactive = interactive;
        }
    }

    private static float ExportWidth(Rect whole) => Mathf.Min(1176, whole.width - 112);

    private void ExportFormats(EditSession s, Rect whole)
    {
        var doc = s.Doc;
        var level = s.Artwork;
        var bundle = ListFormat == ExportFormat.Bundle;
        var sharing = bundle || ListFormat == ExportFormat.Fingering;
        var back = Lang.T("返回编辑");
        if (_ui.Button("exportBack", new Rect(Margin, HeaderTop + 6, Ui.ButtonWidth(back, "prev"), 40), back, "prev"))
        {
            ReturnFromExport();
            return;
        }

        var width = ExportWidth(whole);
        var x = whole.center.x - width / 2;
        var more = Motion.Animate("ed:moreExport", _exportMore ? 1 : 0, Motion.Disclosure);
        var height = 250 + FormatStep * (_canBundle ? 5 : 4);
        var y = whole.center.y - (height + 98) / 2 - 126 * more;
        var left = new Rect(x, y + 98, (width - 24) * 0.52f, height);
        var right = new Rect(left.xMax + 24, left.y, width - left.width - 24, left.height);
        var intro = Build(_exportAt, 0, Motion.Page.Duration);
        Shifted(-18 * (1 - intro), 0, intro, () =>
        {
            Label(new Rect(x, y, width, 52), bundle ? Lang.T("导出关卡与手序") : sharing ? Lang.T("导出手序") : Lang.T("导出谱面"), 36, Text, Face.Display);
            var summary = bundle ? Lang.T("对方在手序编辑器的曲库点「导入」，选择分享包即可打开，无需解压。")
                : sharing ? Lang.T("将 .json 发给其他玩家，对方放入 Mods/RhythmHint/Fingerings 即可使用。")
                : Lang.T("包含当前手序的未保存修改和音乐。请确认授权后再分享。");
            FitLabel(new Rect(x, y + 55, width, 24), summary, 15, Text2);
        });

        var a = Build(_exportAt, 0.04f, Motion.Panel.Duration);
        Shifted(-24 * (1 - a), 0, a, () =>
        {
            Card(left);
            var cover = new Rect(left.x + 32, left.y + 32, 76, 76);
            CoverArt(cover, level.Cover, level.Hue, level.FallbackPoints, 14);
            var name = CustomFingering.PlainText(doc.Song);
            var title = name.Length > 0 ? name : Lang.T("未命名");
            var tw = left.width - 160;
            Label(new Rect(cover.xMax + 20, cover.y + 3, tw, 36), Ellipsize(title, 22, tw, Face.Display), 22, Text, Face.Display);
            var summary = doc.Keys + "K    ·    " + EditTimeline.Short(s.End) + "    ·    " + Lang.T("{0} 个音符", doc.Notes.Count);
            FitLabel(new Rect(cover.xMax + 20, cover.y + 44, tw, 24), summary, 14, Text2);
            Fill(new Rect(left.x + 32, left.y + 134, left.width - 64, 1), CardEdge);
            ExportFields(left, more);
        });

        var b = Build(_exportAt, 0.08f, Motion.Panel.Duration);
        Shifted(24 * (1 - b), 0, b, () => ExportDestination(s, right));
        if (!sharing && more > 0.001f)
        {
            var details = new Rect(x, left.yMax + 22, width, 230);
            Shifted(0, -10 * (1 - more), more, () => ExportDetails(details));
        }
    }

    private void ExportFields(Rect panel, float more)
    {
        var x = panel.x + 32;
        var w = panel.width - 64;
        var y = panel.y + 158;
        var interactive = _ui.Interactive;
        _ui.Interactive &= _packing == null;
        FieldLabel(x, ref y, Lang.T("文件名"));
        var name = NameField("exportName", new Rect(x, y, w, 48), DisplayStem(ListFormat), ExtensionFor(ListFormat));
        if (_ui.Interactive && name != _exportStem)
        {
            _exportStem = name;
            _exportPath = _exportMessage = "";
        }

        y += 74;
        FieldLabel(x, ref y, Lang.T("保存位置"));
        var location = new Rect(x, y, w, 58);
        var hover = _ui.Hover("exportFolder", location);
        Fill(location, With(Color.white, 0.05f + 0.04f * hover), 12);
        Stroke(location, With(Accent, hover * 0.6f), 1, 12);
        var change = Lang.T("更改");
        var changeWidth = Measure(change, 14).x + 34;
        Icon(new Vector2(x + 24, location.center.y), 18, "folder", Text2);
        FitLabel(new Rect(x + 46, y + 6, w - 48 - changeWidth, 46), _exportFolder, 14, Text);
        Label(new Rect(location.xMax - changeWidth, y, changeWidth, 58), change, 14, Accent, bold: true, anchor: TextAnchor.MiddleCenter);
        if (_ui.Click(location))
        {
            _browserAnchor = location.center;
            BrowseForExport();
        }

        var extra = new Rect(x, panel.yMax - 82, w, 52);
        if (ListFormat is ExportFormat.Bundle or ExportFormat.Fingering)
        {
            var hint = ListFormat == ExportFormat.Bundle
                ? Lang.T("包含手序、关卡、音乐和关卡引用的素材。分享前请确认授权。")
                : Lang.T("包含当前改键、手序作者和说明，不含音乐。");
            FitLabel(new Rect(x, extra.y - 18, w, 70), hint, 14, Text2);
            _ui.Interactive = interactive;
            return;
        }

        var h = _ui.Hover("exportMore", extra);
        Fill(extra, With(Color.white, 0.04f + h * 0.05f), 12);
        Icon(new Vector2(x + 24, extra.center.y), 17, "sliders", Text2);
        Label(new Rect(x + 46, extra.y, w - 98, extra.height), Lang.T("更多设置"), 15, Text);
        Icon(new Vector2(extra.xMax - 25, extra.center.y), 16, "chev", Text2, 180 * more);
        if (_ui.Click(extra)) ToggleExportMore();
        _ui.Interactive = interactive;
    }

    private void ExportDetails(Rect panel)
    {
        Card(panel);
        var interactive = _ui.Interactive;
        _ui.Interactive &= _packing == null && _exportMore;
        var width = (panel.width - 96) / 2;
        string Field(int column, int row, string id, string label, string value)
        {
            var x = panel.x + 32 + column * (width + 32);
            var y = panel.y + 26 + row * 100;
            FieldLabel(x, ref y, label);
            var result = TextBox(id, new Rect(x, y, width, 48), value);
            if (result != value) _exportPath = _exportMessage = "";
            return result;
        }

        _exportTitle = Field(0, 0, "exportTitle", Lang.T("曲名"), _exportTitle);
        _exportArtist = Field(1, 0, "exportArtist", Lang.T("曲师"), _exportArtist);
        _exportAuthor = Field(0, 1, "exportAuthor", Lang.T("手序作者"), _exportAuthor);
        _exportOffset = Field(1, 1, "exportOffset", Lang.T("音乐偏移（毫秒）"), _exportOffset);
        _ui.Interactive = interactive;
    }

    private const int FormatStep = 62;

    private void ExportDestination(EditSession s, Rect panel)
    {
        Card(panel);
        var x = panel.x + 32;
        var y = panel.y + 30;
        var w = panel.width - 64;
        Label(new Rect(x, y, w, 32), Lang.T("导出格式"), 20, Text, Face.Display);
        y += 44;
        void Option(ExportFormat format, string title, string icon)
        {
            FormatOption(new Rect(x, y, w, FormatStep - 6), format, title, icon);
            y += FormatStep;
        }

        if (_canBundle) Option(ExportFormat.Bundle, Lang.T("关卡与手序"), "folder");
        Option(ExportFormat.Fingering, Lang.T("仅导出手序"), "rhythmhint");
        Option(ExportFormat.Malody, "Malody Key", "malody");
        Option(ExportFormat.Mania, "osu!mania", "osu");
        Option(ExportFormat.Phira, "Phira", "phira");

        ExportAction(s, ListFormat, new Rect(x, y, w, 76), new Rect(x, panel.yMax - 88, w, 54));
    }

    private void ExportAction(EditSession s, ExportFormat format, Rect feedback, Rect button)
    {
        var x = feedback.x;
        var w = feedback.width;
        var stem = DisplayStem(format);
        var valid = EditorExport.ValidStem(stem) && stem.Trim().Length + ExtensionFor(format).Length <= 255;
        if (!valid || _exportMessage.Length > 0)
        {
            var error = valid ? _exportMessage : format == ExportFormat.Bundle && stem.Trim().Length > 255 - FingeringShare.Extension.Length
                ? Lang.T("文件名过长，请缩短后重试。") : FileNameError(stem.Trim() + EditSaver.Extension);
            if (format == ExportFormat.Phira)
                FitLabel(new Rect(x, feedback.y - 17, w, feedback.height + 23), error, 14, Danger);
            else Label(feedback, error, 14, Danger, wrap: true);
        }
        else if (_exportPath.Length > 0 && format == ExportFormat.Phira)
        {
            // 导出结果只占标题行，成功、失败、再次导出时下方的按钮都不移动。
            var hover = _ui.Hover("phiraReveal", feedback);
            Fill(feedback, With(Ok, .09f + .1f * hover), 8);
            Icon(new Vector2(x + 16, feedback.center.y), 16, "check", Ok);
            FitLabel(new Rect(x + 32, feedback.y, w - 64, feedback.height), Lang.T("在文件夹中显示"), 14, Ok);
            Icon(new Vector2(feedback.xMax - 16, feedback.center.y), 14, "external", Ok);
            if (_ui.Click(feedback)) Browser.Reveal(_exportPath);
        }
        else if (_exportPath.Length > 0)
        {
            Icon(new Vector2(x + 9, feedback.y + 12), 18, "check", Ok);
            FitLabel(new Rect(x + 26, feedback.y, w - 26, 26), Lang.T("已导出 {0}", Path.GetFileName(_exportPath)), 14, Ok);
            var show = Lang.T("在文件夹中显示");
            if (_ui.Button("revealExport", new Rect(x, feedback.y + 34, Ui.ButtonWidth(show, "external"), 36), show, "external"))
                Browser.Reveal(_exportPath);
        }
        else
        {
            FitLabel(feedback, Lang.T("同名文件会自动编号，保留原文件。"), 14, Text3);
        }

        var label = format == ExportFormat.Bundle ? Lang.T("导出分享包") : Lang.T("导出") + "  " + ExtensionFor(format);
        if (_packing != null || !valid)
        {
            Fill(button, With(Accent, 0.14f), 12);
            Label(button, _packing == null ? label : ExportProgress(), 16, Text2, anchor: TextAnchor.MiddleCenter);
        }
        else if (_ui.Button("writePack", button, label, "download", ButtonKind.Primary, true))
            StartExport(s);
    }

    private string ExportProgress() => Bundle ? Lang.T("正在打包关卡与手序…") : Sharing ? Lang.T("正在导出手序…") : Lang.T("正在打包音乐与谱面…");

    private void FormatOption(Rect row, ExportFormat format, string label, string icon)
    {
        var extension = ExtensionFor(format);
        var id = "export-" + icon;
        var active = ListFormat == format;
        var hover = _ui.Hover(id, row);
        if (_packing == null && _ui.Click(row)) ChooseExportFormat(format);

        var amount = Motion.Animate("ed:format:" + id, active ? 1 : 0, Motion.Feedback);
        Fill(row, Mix(With(Color.white, 0.04f + hover * 0.05f), With(Accent, 0.10f), amount), 14);
        Stroke(row, Mix(CardEdge, With(Accent, 0.8f), amount), 1.5f, 14);
        if (format == ExportFormat.Bundle)
        {
            Fill(new Rect(row.x + 21, row.center.y - 22, 44, 44), With(Accent, 0.14f), 11);
            Icon(new Vector2(row.x + 43, row.center.y), 25, icon, Accent);
        }
        else
        {
            var iconRect = new Rect(row.x + 21, row.center.y - 22, 44, 44);
            if (format == ExportFormat.Phira) PhiraIcon(iconRect);
            else Icon(iconRect, id, Color.white);
        }
        var extWidth = format == ExportFormat.Bundle ? 180 : 76;
        FitLabel(new Rect(row.x + 86, row.y, row.width - extWidth - 154, row.height), label, 18, Text);
        Label(new Rect(row.xMax - extWidth - 64, row.y, extWidth, row.height), extension, format == ExportFormat.Bundle ? 14 : 16, active ? Accent : Text2,
            Face.Mono, true, TextAnchor.MiddleRight);
        var radio = new Vector2(row.xMax - 30, row.center.y);
        if (format == ExportFormat.Phira)
        {
            Icon(radio, 20, "chev", Mix(Text2, Accent, hover), -90);
            return;
        }
        Circle(radio, 10, Mix(Text3, Accent, amount));
        Circle(radio, 8, CardFill);
        if (amount > 0.01f) Circle(radio, 5 * amount, Accent);
    }

    private void StartExport(EditSession s)
    {
        if (_packing != null || _page != Page.Export || _exportDoc != s.Doc) return;
        GUIUtility.keyboardControl = 0;
        _exportPath = _exportMessage = "";
        var stem = EditorExport.EditableStem(_exportStem).Trim();
        if (!EditorExport.ValidStem(stem))
        {
            _exportMessage = FileNameError(stem + EditSaver.Extension);
            return;
        }

        try
        {
            _packedLayout = null;
            _packingDoc = s.Doc;
            var folder = _exportFolder;
            if (!string.Equals(folder, ExportFolder, StringComparison.OrdinalIgnoreCase) && !Directory.Exists(folder))
            {
                _exportMessage = Lang.T("保存位置不可用，请重新选择文件夹。");
                return;
            }
            if (Bundle)
            {
                if (!_canBundle) return;
                _packing = Task.Run(FingeringShare.Prepare(s.Doc, s.LevelPath, folder, stem, DateTimeOffset.Now));
                return;
            }

            if (Sharing)
            {
                // 先截取当前列，完全独立于歌曲、试听偏移以及游戏内保存流程。
                _packing = Task.Run(EditorExport.PrepareFingering(s.Doc, folder, stem, DateTimeOffset.Now));
                return;
            }

            if (!double.TryParse(_exportOffset, NumberStyles.Float, CultureInfo.InvariantCulture, out var offset)
                || !(Math.Abs(offset) < int.MaxValue))
            {
                _exportMore = true;
                _exportMessage = Lang.T("请输入有效的音乐偏移。");
                return;
            }

            var draft = _exportFormat == ExportFormat.Phira ? _phira : null;
            if (draft != null)
            {
                _exportMessage = draft.ValidateForExport();
                if (_exportMessage.Length != 0) return;
                _packedLayout = draft.Layout;
            }

            var file = s.Snapshot.Info.SongFile;
            var extension = MusicExtension(file);
            var chart = new ChartExport(s.Doc, s.Snapshot.Beats, s.Snapshot.Tempo, offset, extension ?? ".wav",
                _exportFormat, _exportTitle, _exportArtist, _exportAuthor, s.TemporaryBpm > 0 ? s.TemporaryBpm : 120,
                _player.MusicClip != null ? _player.MusicClip.length : s.End, _packedLayout, draft?.Level ?? "", draft?.Cover);
            if (extension != null)
            {
                _packing = Task.Run(() =>
                {
                    using var stream = File.OpenRead(file);
                    return chart.Save(folder, stream, stem);
                });
                return;
            }

            // Unity 的音频采样只能在主线程读。临时 WAV 交给后台写包，关闭流即自动清理。
            var clip = _player.MusicClip;
            if (clip == null || clip.loadState != AudioDataLoadState.Loaded || clip.samples <= 0)
            {
                _exportMessage = Lang.T("无法读取音乐，未导出谱包。");
                return;
            }

            var wav = new FileStream(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
            try
            {
                if (!EditorLauncher.TryDump(clip, wav, new SessionAudio()))
                {
                    wav.Dispose();
                    _exportMessage = Lang.T("无法读取音乐，未导出谱包。");
                    return;
                }

                wav.Position = 0;
                _packing = Task.Run(() => { using (wav) return chart.Save(folder, wav, stem); });
            }
            catch
            {
                wav.Dispose();
                throw;
            }
        }
        catch (ChartOverlap ex)
        {
            _exportMessage = Lang.T("第 {0} 块在第 {1} 轨与前一个音符重叠，请先换轨。", ex.Tile, ex.Lane);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException or UnityException)
        {
            _exportMessage = Lang.T("导出失败：{0}", ex.Message);
        }
    }

    private static string? MusicExtension(string file)
    {
        if (!File.Exists(file)) return null;
        using var music = File.OpenRead(file);
        using var reader = new BinaryReader(music);
        var b = reader.ReadBytes(12);
        if (b.Length < 12) return null;
        var header = System.Text.Encoding.ASCII.GetString(b);
        if (header.StartsWith("OggS", StringComparison.Ordinal)) return ".ogg";
        if (header.StartsWith("RIFF", StringComparison.Ordinal) && header.Substring(8) == "WAVE") return ".wav";
        if (header.StartsWith("ID3", StringComparison.Ordinal) || (b[0] == 255 && (b[1] & 0xe0) == 0xe0)) return ".mp3";
        return null;
    }
}
