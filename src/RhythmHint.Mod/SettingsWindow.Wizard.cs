using System;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 设置向导（2026-12-08 用户：新版本之后第一次打开的玩家先过一遍设置，一页设置完点下一页，带着把最基础的配置好）。
/// 八步：语言、提示内容、外观、按键、惯用手、下落速度、画面偏移、完成。选项卡片和设置窗口里的一样（带插图、选中打勾）；
/// 每一步默认选中的就是玩家现在用的，一路点下一步等于全部保留。改了马上生效，速度、偏移两步让后方的下落面板一直闪着描边。
/// 走完、跳过或中途关掉都记进 <see cref="Settings.GuideVersion"/>，以后不再自动弹；通用页「帮助」里的「重新运行」可以再走一遍（标题栏原来的「设置向导」按钮已挪进通用页）。
/// </summary>
internal sealed partial class SettingsWindow
{
    /// <summary>向导的版本：内容大改时加一，走过旧版的玩家也会再走一次（2：2026-11-22 的引导；3：2026-12-09 2.0.0 改成设置向导）。</summary>
    private const int GuideRevision = 3;

    private const int WizardSteps = 8;

    private int _wizard = -1;

    private static readonly string[] StepNumbers = { "01 / 08", "02 / 08", "03 / 08", "04 / 08", "05 / 08", "06 / 08", "07 / 08", "08 / 08" };
    private bool _wizardChanged;

    // 选项卡片插图用的几份设置（只改要演示的那几项，别的照玩家现在的）
    private readonly Settings _artA = new();
    private readonly Settings _artB = new();
    private readonly Settings _artC = new();

    private void StartWizard()
    {
        _slideDir = 0;
        _wizard = 0;
        _wizardChanged = true;
        _keyPicker.Close();
        _hotkeyPicker.Close();
        GUIUtility.keyboardControl = 0;
        Motion.Restart("wiz:in");
    }

    private void EndWizard()
    {
        _wizard = -1;
        _keyPicker.Close();
        if (MarkGuideSeen())
        {
            Main.Settings.Save(Main.Mod);
        }
    }

    private static bool MarkGuideSeen()
    {
        if (Main.Settings.GuideVersion >= GuideRevision)
        {
            return false;
        }

        Main.Settings.GuideVersion = GuideRevision;
        return true;
    }

    private void WizardStep(int step)
    {
        _keyPicker.Close();
        if (step >= WizardSteps)
        {
            EndWizard();
            GoHome();
            return;
        }

        _slideDir = Math.Sign(Mathf.Max(0, step) - _wizard);
        _wizard = Mathf.Max(0, step);
        _wizardChanged = true;
        Motion.Restart("wiz:in");
    }

    /// <summary>向导这一步让后方哪一块一直描着：外观、速度、偏移是下落面板，按键是按键框。</summary>
    private OverlayPart WizardPoint() => !Visible ? OverlayPart.None : _wizard switch
    {
        2 or 5 or 6 => OverlayPart.Lanes,
        3 => OverlayPart.Keys,
        _ => OverlayPart.None,
    };

    private void Wizard(Settings s, Overlay overlay, Rect body)
    {
        _keyPicker.LevelKeys = overlay.LevelKeys;
        _ui.Hue = Accent;

        // 步骤条在标题栏里（WizardTrack）；内容按上一步、下一步的方向横着滑进来（2026-12-14 外观升级）
        var content = new Rect(body.x, body.y + 8, body.width, body.height - 8 - 76);
        var appear = Motion.Progress("wiz:in", PageTime);
        var saved = Alpha;
        Alpha *= PageOpacity(appear);
        _ui.BeginStagger(appear, _slideDir == 0 ? 1 : _slideDir); // 同设置窗口换页：一块一块错开出现，顺着上一步、下一步的方向滑进来
        var (scope, scrollId) = WizardName(_wizard);
        _ui.Scope = scope;
        content.x += Motion.Move(46 * _slideDir * (1 - Motion.SpringEase(appear, Motion.Navigation)));
        _ui.BeginScroll(scrollId, content, 110, 6, _wizardChanged || _pageChanged);
        _wizardChanged = false;
        _pageChanged = false;
        switch (_wizard)
        {
            case 1:
                HintsStep(s);
                break;
            case 2:
                LookStep(s);
                break;
            case 3:
                KeysStep(s);
                break;
            case 4:
                HandStep(s);
                break;
            case 5:
                SpeedStep(s);
                break;
            case 6:
                OffsetStep(s, overlay);
                break;
            case 7:
                DoneStep(s);
                break;
            default:
                WelcomeStep(s);
                break;
        }

        _ui.EndScroll(16);
        _ui.Scope = string.Empty;
        _ui.EndStagger();
        Alpha = saved;
        Footer(new Rect(body.x, body.yMax - 76, body.width, 76));
    }

    /// <summary>
    /// 标题栏里的八步进度轨道（2026-12-14 外观升级，照示意页第二版）：一条细轨道，走过的部分是主色、带光，
    /// 一颗发光的白点弹簧滑到当前这一步；下面写每一步的名字，当前这一步白色粗体。
    /// </summary>
    private void WizardTrack(Rect r)
    {
        var names = new[] { Lang.T("语言"), Lang.T("提示"), Lang.T("外观"), Lang.T("按键"), Lang.T("惯用手"), Lang.T("速度"), Lang.T("偏移"), Lang.T("完成") };
        var track = new Rect(r.x, r.y + 8, r.width, 3);
        var step = r.width / names.Length;
        var center = step * (_wizard + 0.5f);
        var head = track.x + (Motion.Reduced ? center : Motion.Animate("wiz:head", center, Motion.Navigation));
        Fill(track, With(Color.white, 0.08f), 1.5f);
        var done = new Rect(track.x, track.y, Mathf.Max(0, head - track.x), 3);
        Glow(new Rect(done.x - 6, done.y - 8, done.width + 12, 19), With(Accent, 0.45f));
        Fill(done, Accent, 1.5f);
        Glow(new Rect(head - 14, track.center.y - 14, 28, 28), With(Accent, 0.8f));
        Circle(new Vector2(head, track.center.y), 5.5f, Color.white);
        for (var i = 0; i < names.Length; i++)
        {
            var color = i == _wizard ? Text : i < _wizard ? Text2 : Text3;
            Label(new Rect(track.x + (step * i), r.y + 18, step, 22), Ellipsize(names[i], 12, step - 4), 12, color, bold: i == _wizard, anchor: TextAnchor.MiddleCenter);
        }
    }

    private void Footer(Rect r)
    {
        // 底栏不铺底色（2026-12-14 外观升级）：左边跳过、中间第几步，右边唯一的主按钮
        Fill(new Rect(r.x + 28, r.y, r.width - 56, 1), With(Color.white, 0.06f));
        var y = r.center.y - 18;
        var last = _wizard == WizardSteps - 1;
        if (!last)
        {
            var skip = Lang.T("跳过向导");
            if (_ui.Button("skip", new Rect(r.x + 28, y, Ui.ButtonWidth(skip, null), 36), skip, null, ButtonKind.Ghost))
            {
                EndWizard();
                GoHome();
                return;
            }
        }

        Label(new Rect(r.x, y, r.width, 36), Lang.T("第 {0} 步，共 {1} 步", _wizard + 1, WizardSteps), 13, Text3, anchor: TextAnchor.MiddleCenter);
        // 最后一步不放「完成」：清单下面已经有「开始游戏」「打开完整设置」两个去处
        var next = _wizard == 0 ? Lang.T("开始设置") : Lang.T("下一步");
        var nw = Ui.ButtonWidth(next, "right");
        var nextRect = last ? new Rect(r.xMax - 18, y - 2, 0, 40) : new Rect(r.xMax - 28 - nw - 16, y - 2, nw + 16, 40);
        if (!last && _ui.Button("next", nextRect, next, "right", ButtonKind.Primary))
        {
            WizardStep(_wizard + 1);
            return;
        }

        if (_wizard > 0)
        {
            var prev = Lang.T("上一步");
            var pw = Ui.ButtonWidth(prev, null);
            if (_ui.Button("prev", new Rect(nextRect.x - 10 - pw, y, pw, 36), prev, null, ButtonKind.Ghost))
            {
                WizardStep(_wizard - 1);
            }
        }
    }

    /// <summary>
    /// 每一步的标题和一句说明（照示意页第二版）：上面一行小字「03 / 08　设置向导」（编号用这一步的主色、等宽字），
    /// 下面大标题（放不下时缩小），再下面一句说明。
    /// </summary>
    private void StepTitle(string title, string desc)
    {
        var eyebrow = _ui.Take(22);
        var no = StepNumbers[Mathf.Clamp(_wizard, 0, StepNumbers.Length - 1)];
        var nw = Measure(no, 12, Face.Mono, true).x;
        Label(eyebrow, no, 12, _ui.Hue, Face.Mono, true);
        Label(new Rect(eyebrow.x + nw + 12, eyebrow.y, eyebrow.width - nw - 12, eyebrow.height), Lang.T("设置向导"), 13, Text2);
        _ui.Gap(8);
        var size = 52;
        var tw = Measure(title, size, Face.Display, true).x;
        if (tw > _ui.Width)
        {
            size = Mathf.Max(30, Mathf.FloorToInt(size * _ui.Width / tw));
        }

        var r = _ui.Take(64);
        Label(r, title, size, Text, Face.Display, true);
        var h = WrappedHeight(desc, 15, _ui.Width);
        Label(new Rect(_ui.X, _ui.Y + 6, _ui.Width, h), desc, 15, Text2, wrap: true, anchor: TextAnchor.UpperLeft);
        _ui.Gap(h + 26);
    }

    /// <summary>浅色底的一段说明，左边一个图标。</summary>
    private void Callout(string icon, string text, Color color)
    {
        var w = _ui.Width - 60;
        var h = Mathf.Max(48, WrappedHeight(text, 14, w) + 24);
        var r = _ui.Take(h);
        Fill(r, With(color, 0.1f), 12);
        Stroke(r, With(color, 0.3f), 1, 12);
        Icon(new Vector2(r.x + 25, r.y + 24), 18, icon, Color.Lerp(color, Color.white, 0.2f));
        Label(new Rect(r.x + 46, r.y + 12, w, h - 24), text, 14, Text, wrap: true, anchor: TextAnchor.UpperLeft);
        _ui.Gap(16);
    }

    /// <summary>选项卡片插图用的设置：照玩家现在的，再改几项。</summary>
    private static Settings ArtSettings(Settings target, Settings s, bool lanes, bool taiko, int side)
    {
        target.ShowLanes = lanes;
        target.ShowTaiko = taiko;
        target.ShowBpm = s.ShowBpm;
        target.LanesInCenter = side == 1;
        target.LanesOnRight = side == 2;
        target.TaikoAtBottom = s.TaikoAtBottom;
        target.ShrinkGameView = s.ShrinkGameView;
        target.RoundNotes = s.RoundNotes;
        target.NoteShape = s.NoteShape;
        target.ShowChordCount = s.ShowChordCount;
        target.ShowNoteValues = s.ShowNoteValues;
        return target;
    }

    private static int Side(Settings s) => s.LanesInCenter ? 1 : s.LanesOnRight ? 2 : 0;

    // ---------- 各步 ----------

    private void WelcomeStep(Settings s)
    {
        StepTitle(Lang.T("欢迎使用全节奏提示"), Lang.T("接下来用几步完成最基础的设置，每一步都可以稍后在设置窗口中修改。"));
        var plans = new (string Icon, string Step, string Text)[]
        {
            ("lanes", Lang.T("第 2–3 步"), Lang.T("选择提示内容与外观")),
            ("keyboard", Lang.T("第 4–5 步"), Lang.T("设置按键与惯用手")),
            ("target", Lang.T("第 6–7 步"), Lang.T("调整下落速度与画面偏移")),
        };
        const float gap = 12;
        var w = (_ui.Width - (gap * 2)) / 3;
        var row = _ui.Take(84);
        for (var i = 0; i < plans.Length; i++)
        {
            var card = new Rect(row.x + (i * (w + gap)), row.y, w, row.height);
            Fill(card, Surface2, 12);
            Stroke(card, Border, 1, 12);
            var tile = new Rect(card.x + 14, card.y + 22, 40, 40);
            Fill(tile, With(Accent, 0.14f), 10);
            Icon(tile.center, 20, plans[i].Icon, Accent2);
            Label(new Rect(tile.xMax + 12, card.y + 20, w - 80, 20), plans[i].Step, 12, Accent2, bold: true);
            Label(new Rect(tile.xMax + 12, card.y + 40, w - 80, 24), Ellipsize(plans[i].Text, 14, w - 80), 14, Text);
        }

        _ui.Gap(20);
        _ui.BeginCard("language", "globe", Lang.T("界面语言"));
        LanguageGrid(s, "wlang");
        _ui.EndCard();
        Callout("info", Lang.T("已读取当前设置。每一步默认选中的即为当前使用的选项，连续点击下一步可全部保留；也可随时跳过向导。"), Blue);
    }

    private void HintsStep(Settings s)
    {
        StepTitle(Lang.T("选择要显示的提示"), Lang.T("下落面板显示按轨道下落的音符，太鼓条显示横向滚动的音符。修改即时生效，可在后方查看效果。"));
        var side = Side(s);
        var a = ArtSettings(_artA, s, true, true, side);
        var b = ArtSettings(_artB, s, true, false, side);
        var c = ArtSettings(_artC, s, false, true, side);
        var picked = Options("hints", new (string, string?, string, Action<Rect>?, bool)[]
        {
            (Lang.T("下落面板与太鼓条"), Lang.T("默认"), Lang.T("两种提示同时显示，适合大多数玩家。"), r => SettingsArt.ScreenLayout(r, a, "wa"), s.ShowLanes && s.ShowTaiko),
            (Lang.T("仅下落面板"), null, Lang.T("只显示按轨道下落的音符。"), r => SettingsArt.ScreenLayout(r, b, "wb"), s.ShowLanes && !s.ShowTaiko),
            (Lang.T("仅太鼓条"), null, Lang.T("只显示横向滚动的音符，遮挡画面最少。"), r => SettingsArt.ScreenLayout(r, c, "wc"), !s.ShowLanes && s.ShowTaiko),
        }, 132, 0);
        if (picked >= 0)
        {
            s.ShowLanes = picked != 2;
            s.ShowTaiko = picked != 1;
        }

        // 音符时值（2026-12-14 用户：向导里也要有、配插图）：太鼓条开着时才问；两张卡片的插图是同一段太鼓条，写与不写数字
        if (s.ShowTaiko)
        {
            _ui.Gap(14);
            _ui.Point = OverlayPart.Taiko;
            var values = Options("wvalues", new (string, string?, string, Action<Rect>?, bool)[]
            {
                (Lang.T("显示音符时值"), Lang.T("默认"), Lang.T("太鼓条上的音符下方显示与下一个音符的间隔为几分音符，例如 16 表示四分之一拍。"), r => TaikoArt(r, s, 1, true), s.ShowNoteValues),
                (Lang.T("不显示音符时值"), null, Lang.T("太鼓条上仅显示音符与节拍线。"), r => TaikoArt(r, s, 1, false), !s.ShowNoteValues),
            }, 88, 0);
            _ui.Point = OverlayPart.None;
            if (values >= 0)
            {
                s.ShowNoteValues = values == 0;
            }
        }
    }

    private void LookStep(Settings s)
    {
        StepTitle(Lang.T("选择面板位置、音符方向与样式"), Lang.T("下落面板可放在屏幕左侧、中间或右侧；音符可向下落或向上升，并可显示为横条、圆形或箭头。"));
        var a = ArtSettings(_artA, s, true, s.ShowTaiko, 0);
        var b = ArtSettings(_artB, s, true, s.ShowTaiko, 1);
        var c = ArtSettings(_artC, s, true, s.ShowTaiko, 2);
        var side = Side(s);
        var picked = Options("wpos", new (string, string?, string, Action<Rect>?, bool)[]
        {
            (Lang.T("左边"), Lang.T("默认"), Lang.T("面板位于屏幕左侧，游戏画面让出相应区域。"), r => SettingsArt.ScreenLayout(r, a, "wa"), side == 0),
            (Lang.T("中间"), null, Lang.T("面板位于屏幕中间，覆盖在游戏画面上方。"), r => SettingsArt.ScreenLayout(r, b, "wb"), side == 1),
            (Lang.T("右边"), null, Lang.T("面板位于屏幕右侧，游戏画面让出相应区域。"), r => SettingsArt.ScreenLayout(r, c, "wc"), side == 2),
        }, 118, 0);
        if (picked >= 0)
        {
            s.LanesInCenter = picked == 1;
            s.LanesOnRight = picked == 2;
        }

        _ui.Gap(14);
        var labels = SettingsArt.KeyLabels(s);
        // 音符方向（上落式，2026-12-14）：两张卡片，插图照当前选的样式画
        var dir = Options("wdir", new (string, string?, string, Action<Rect>?, bool)[]
        {
            (Lang.T("从上往下"), Lang.T("默认"), Lang.T("判定线与按键框在面板下方，音符自上而下移动。"),
                r => SettingsArt.LanePreview(r, s.BallNotes, labels, s.ArrowNotes, animate: false, appearance: s), !s.NotesUpward),
            (Lang.T("从下往上"), null, Lang.T("判定线与按键框在面板上方，音符自下而上移动。"),
                r => SettingsArt.LanePreview(r, s.BallNotes, labels, s.ArrowNotes, upward: true, animate: false, appearance: s), s.NotesUpward),
        }, 118, 0);
        if (dir >= 0)
        {
            s.NotesUpward = dir == 1;
        }

        _ui.Gap(14);
        var style = Options("wstyle", new (string, string?, string, Action<Rect>?, bool)[]
        {
            (Lang.T("横条"), Lang.T("默认"), Lang.T("音符为横条，按键框为略大一圈的同形框。横条与按键框重合时按下。"), r => SettingsArt.LanePreview(r, false, labels, upward: s.NotesUpward), !s.BallNotes && !s.ArrowNotes),
            (Lang.T("圆形"), null, Lang.T("音符与太鼓条一致为圆球，按键框为判定圈。"), r => SettingsArt.LanePreview(r, true, labels, upward: s.NotesUpward), s.BallNotes),
            (Lang.T("箭头"), null, Lang.T("音符为箭头，按键框为空心箭头。箭头与按键框重合时按下。"), r => SettingsArt.LanePreview(r, false, labels, arrow: true, upward: s.NotesUpward), s.ArrowNotes),
        }, 118, 0);
        if (style >= 0)
        {
            s.RoundNotes = style == 1;
            s.NoteShape = style == 2 ? 1 : 0;
        }

        _ui.Gap(14);
        _ui.BeginCard("wscale");
        _ui.Point = OverlayPart.Lanes;
        s.UiScale = _ui.Slider("wscale", "scale", Lang.T("面板缩放"), Lang.T("同时缩放下落面板、太鼓条和 BPM 框。"), s.UiScale, 0.5f, 2f, 0.05f, Times, solo: true);
        _ui.Point = OverlayPart.None;
        _ui.EndCard();
    }

    /// <summary>
    /// 按键（2026-12-13 用户：直接设置 4K、6K、8K 键位，不选键数，默认自动）：三套键位各一排按键框，键数不在这里选；
    /// 说明里写清现在是自动还是固定，固定的可在设置窗口改回自动。
    /// </summary>
    private void KeysStep(Settings s)
    {
        var count = s.AutoKeyCount
            ? Lang.T("自动比较各套排法，选择更适合本关的键数。也可以在按键页固定键数。")
            : Lang.T("当前固定使用 {0}，可在设置窗口的按键页中改为自动选择。", s.KeyCount + "K");
        // 挡游戏按键的补丁没装上时不能直接按键录入，改用屏幕键盘点选：说明按实际情况写（2026-12-14 验收）
        StepTitle(Lang.T("设置按键"), GameInputBlock.Ready
            ? Lang.T("分别设置 4K、6K、8K 的按键。点击按键框后直接按键即可录入。{0}", count)
            : Lang.T("分别设置 4K、6K、8K 的按键。点击按键框后，在下方的屏幕键盘中点选按键。{0}", count));
        _ui.BeginCard("wcaps", "keyboard", Lang.T("键位"));
        _ui.Point = OverlayPart.Keys;
        _keyPicker.DrawAll(_ui, s, "wcaps");
        _ui.Point = OverlayPart.None;
        _ui.EndCard();
    }

    /// <summary>
    /// 惯用手（2026-12-14 用户：照现在的排键页重做）：和排键页用同一套卡片，手区（<see cref="ZoneCard"/>：4K、6K、8K 键盘图，互换、点键帽改键，
    /// 惯用手、一号键、多押用手）和时间分组（<see cref="GroupingCard"/>：节奏分界色带、换手间隔、极快时同手轮指），两边改一处另一处跟着变；
    /// 最后按玩家现在的设置写出 4K 三档速度和双押各按哪几个键（排键页去掉了这块示例，只留在向导里）。
    /// </summary>
    private void HandStep(Settings s)
    {
        StepTitle(Lang.T("设置惯用手与手区"), s.ClassicStyle == null
            ? Lang.T("惯用手负责慢速单点和停顿后起手。选择 4K 可分别指定单点、交替和轮指。之后也可在排键页修改。")
            : Lang.T("惯用手的一号键负责慢速单点和停顿后起手。此处的设置与排键页相同，之后可在设置窗口的排键页修改。"));
        var count = _keyPicker.SelectedCount(s);
        KeyPicker.ShowInDemo(s, count);
        if (s.ClassicStyle is { } classic)
        {
            // 选了旧排法：和排键页一样只调它自己的
            _ui.Point = OverlayPart.Lanes;
            ClassicHands(s, s.ProfileOf(classic));
            ClassicRhythm(s, s.ProfileOf(classic), classic);
            _ui.Point = OverlayPart.None;
            return;
        }

        ZoneCard(s, count);
        _ui.Point = OverlayPart.Lanes;
        GroupingCard(s);
        _ui.BeginCard("wtiers", "gauge", Lang.T("按当前设置的 4K 示例"));
        TiersRow(s, 4);
        _ui.EndCard();
        _ui.Point = OverlayPart.None;
    }

    /// <summary>
    /// 音符速度（2026-12-09 用户：原来一个大数字加一排按钮做得不好，要重新设计，并且能同时调太鼓条的速度）：
    /// 下落面板、太鼓条各一张卡片，卡片里四个速度预设（选项卡片，插图按那个速度播放），下面一行微调。
    /// 鼠标停在哪张卡片上，后方就描哪一块；没停时常亮描着下落面板。
    /// </summary>
    private void SpeedStep(Settings s)
    {
        StepTitle(Lang.T("调整音符速度"), Lang.T("音符太快、看不清时调低；音符太挤、来不及分辨时调高。修改即时生效，后方会描边显示正在调整的部分。"));
        var labels = SettingsArt.KeyLabels(s);
        var presets = new[] { 0.8f, 1f, 1.4f, 2f };

        _ui.BeginCard("wlanes", "lanes", Lang.T("下落面板"));
        _ui.Point = OverlayPart.Lanes;
        var lanes = Options("wlanespeed", Array.ConvertAll(presets, p =>
            ((string, string?, string, Action<Rect>?, bool))(Times(p), p == 1f ? Lang.T("默认") : null, string.Empty,
                new Action<Rect>(r => SettingsArt.LanePreview(r, s.BallNotes, labels, s.ArrowNotes, p, s.NotesUpward, appearance: s)), Mathf.Abs(s.LaneSpeed - p) < 0.001f)), 112);
        if (lanes >= 0)
        {
            s.LaneSpeed = presets[lanes];
        }

        s.LaneSpeed = _ui.Slider("wspeed", "fall", Lang.T("下落速度"), null, s.LaneSpeed, 0.3f, 3f, 0.05f, Times, solo: true);
        _ui.EndCard();

        _ui.BeginCard("wtaiko", "drum", Lang.T("太鼓条"));
        _ui.Point = OverlayPart.Taiko;
        var taiko = Options("wtaikospeed", Array.ConvertAll(presets, p =>
            ((string, string?, string, Action<Rect>?, bool))(Times(p), p == 1f ? Lang.T("默认") : null, string.Empty,
                new Action<Rect>(r => TaikoArt(r, s, p, s.ShowNoteValues)), Mathf.Abs(s.TaikoSpeed - p) < 0.001f)), 40);
        if (taiko >= 0)
        {
            s.TaikoSpeed = presets[taiko];
        }

        s.TaikoSpeed = _ui.Slider("wtspeed", "scroll", Lang.T("太鼓条滚动速度"), null, s.TaikoSpeed, 0.3f, 3f, 0.05f, Times, solo: true);
        _ui.Point = OverlayPart.None;
        _ui.EndCard();
    }

    /// <summary>太鼓条速度预设、音符时值选项的插图：深色底上一段按这个速度滚动的太鼓条（插图矮于约 64 像素时字太小，不写时值）。</summary>
    private static void TaikoArt(Rect r, Settings s, float speed, bool noteValues)
    {
        Fill(r, Well, 8);
        var inner = new Rect(r.x + 4, r.y + 2, r.width - 8, r.height - 4);
        var k = inner.height / 128f;
        SettingsArt.TaikoTrack(inner, k, 650 * k * speed, s.ShowChordCount, noteValues);
    }

    private void OffsetStep(Settings s, Overlay overlay)
    {
        StepTitle(Lang.T("校准画面偏移"), Lang.T("对照后方演示的节拍：音符偏晚时调高，偏早时调低。仅影响显示，不影响判定。"));
        if (!s.ShowPreview && overlay.Current.Snapshot == null)
        {
            _ui.BeginCard("wpreview");
            s.ShowPreview = _ui.Switch("wshow", "play", Lang.T("关卡外播放演示"), Lang.T("当前未播放演示；开启后可对照演示调整。"), s.ShowPreview);
            _ui.EndCard();
        }

        _ui.BeginCard("woffset", "clock", Lang.T("画面偏移"));
        OffsetControls(s, "woff");
        _ui.EndCard();
    }

    private void DoneStep(Settings s)
    {
        StepTitle(Lang.T("设置完成"), Lang.T("以下为当前设置，均可在设置窗口中随时修改。"));
        var count = s.AutoKeyCount ? DemoPlayer.DemoKeys(s) : s.KeyCount;
        var hints = s.ShowLanes && s.ShowTaiko ? Lang.T("下落面板与太鼓条") : s.ShowLanes ? Lang.T("仅下落面板") : s.ShowTaiko ? Lang.T("仅太鼓条") : Lang.T("不显示");
        var items = new (string Icon, string Label, string Value)[]
        {
            ("globe", Lang.T("界面语言"), LanguageName(s)),
            ("lanes", Lang.T("提示内容"), hints),
            ("layout", Lang.T("面板位置"), LanesSideName(s)),
            ("palette", Lang.T("音符样式"), s.NotesUpward ? Lang.T("{0}，从下往上", NoteStyleName(s)) : NoteStyleName(s)),
            ("keyboard", Lang.T("使用键数"), s.AutoKeyCount ? Lang.T("自动") : s.KeyCount + "K"),
            ("keyboard", Lang.T("键位"), KeyBindings.Display(s.KeyLabelsFor(count))),
            ("hand", Lang.T("惯用手"), s.LeftHanded ? Lang.T("左手") : Lang.T("右手")),
            ("fall", Lang.T("下落速度"), Times(s.LaneSpeed)),
            ("clock", Lang.T("画面偏移"), Signed(s.VisualOffsetMs)),
            ("save", Lang.T("自动保存回放"), s.AutoSaveReplays ? Lang.T("开启") : Lang.T("关闭")),
        };
        // 两列清单（照示意页：每行一个对勾、名字、值，底下一道细线），按列从上往下排；随这一步滑进来时一行一行出现
        const float colGap = 40;
        const float rowH = 52;
        var colW = (_ui.Width - colGap) / 2;
        var rows = (items.Length + 1) / 2;
        var appear = Motion.Progress("wiz:in", PageTime);
        for (var i = 0; i < rows; i++)
        {
            var row = _ui.Take(rowH);
            for (var c = 0; c < 2; c++)
            {
                var index = (c * rows) + i;
                if (index >= items.Length)
                {
                    continue;
                }

                var (_, label, value) = items[index];
                var p = Motion.SpringEase((appear - Mathf.Min(index * 0.05f, 0.4f)) / 0.6f);
                var saved = Alpha;
                Alpha = saved * p;
                var cell = new Rect(row.x + (c * (colW + colGap)) + Motion.Move((1 - p) * -14), row.y, colW, rowH);
                Icon(new Vector2(cell.x + 11, cell.center.y), 20, "check", new Color(0.56f, 0.94f, 0.74f));
                var valueW = Mathf.Min(colW * 0.55f, Measure(value, 15, Face.Body, true).x + 4);
                Label(new Rect(cell.x + 36, cell.y, cell.width - 36 - valueW - 12, rowH), Ellipsize(label, 15, cell.width - 48 - valueW, Face.Body, true), 15, Text, bold: true);
                Label(new Rect(cell.xMax - valueW, cell.y, valueW, rowH), Ellipsize(value, 15, valueW, Face.Body, true), 15, Text2, bold: true, anchor: TextAnchor.MiddleRight);
                Fill(new Rect(cell.x, cell.yMax - 1, cell.width, 1), With(Color.white, 0.06f));
                Alpha = saved;
            }
        }

        // 主按钮靠左（照示意页）：大号「开始游戏」，旁边「打开完整设置」
        _ui.Gap(34);
        var open = Lang.T("打开完整设置");
        var play = Lang.T("开始游戏");
        var ow = Ui.ButtonWidth(open, "sliders", true);
        var pw = Mathf.Max(200, Ui.ButtonWidth(play, "play", true) + 40);
        var r = _ui.Take(60);
        if (_ui.Button("play", new Rect(r.x, r.y, pw, 56), play, "play", ButtonKind.Primary, true))
        {
            Close();
        }

        var x = r.x + pw + 16;
        if (_ui.Button("full", new Rect(x, r.y + 5, ow, 46), open, "sliders", ButtonKind.Normal, true))
        {
            EndWizard();
            GoHome();
        }
    }
}
