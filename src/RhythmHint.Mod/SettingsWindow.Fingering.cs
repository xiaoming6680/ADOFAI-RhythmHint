using System;
using System.Globalization;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>设置窗口：排键和专属手序两类的详情页。键数、键位和快捷键在 SettingsWindow.Keys.cs。</summary>
internal sealed partial class SettingsWindow
{
    /// <summary>多押里相邻两块最多隔多久（毫秒）：平常、谱面为此加速时。只读 FingeringOptions 的默认值，不在设置里调。</summary>
    private static readonly int CloseChordGapMs = Mathf.RoundToInt((float)(new FingeringOptions().ChordCloseGap * 1000));

    private static readonly int MaxChordGapMs = Mathf.RoundToInt((float)(new FingeringOptions().ChordMaxGap * 1000));

    private static (string Main, string Other, string Right, string Left) Hands(Settings s)
    {
        var (right, left) = (Lang.T("右手"), Lang.T("左手"));
        return s.LeftHanded ? (left, right, right, left) : (right, left, right, left);
    }

    // ---------- 排键 ----------

    /// <summary>
    /// 排键页（2026-12-13 用户看过示意页「排键页重新设计」后定）：手区（键盘图、惯用手、一号键、多押用手）放最上面，
    /// 下面时间分组（节奏分界色带、换手间隔、极快时同手轮指；三档示例 2026-12-13 用户去掉了，只留在向导里）、强弱拍（三张选项卡片，只有 4K），
    /// 同键最短间隔、合成多押的转角收进更多设置；重新排键在页头右上角（<see cref="Hero"/>）。键盘图按这一关（不在关卡里时按演示）现在的键数画。
    /// </summary>
    private void RulesPage(Settings s, Overlay overlay)
    {
        var count = _keyPicker.SelectedCount(s);
        KeyPicker.ShowInDemo(s, count);
        _ui.Feedback(overlay.Feedback, Overlay.RulesArea, 0);
        // 最上面选排法（2026-12-16 用户），下面只有这种排法自己的设置，换了排法淡入
        var style = s.ClassicStyle;
        _ui.Point = OverlayPart.Lanes;
        PlanPicker(s);
        var saved = Alpha;
        Alpha *= Motion.SpringEase(Motion.Progress("plan:in", PageTime));
        if (style is { } classic)
        {
            ClassicPage(s, classic);
            _ui.Point = OverlayPart.None;
            Alpha = saved;
            return;
        }

        ZoneCard(s, count);
        _ui.Point = OverlayPart.Lanes;
        GroupingCard(s);
        AccentCard(s);

        var showJack = s.Accent != AccentStrength.Off || s.AutoKeyCount || s.KeyCount > Lanes.Count;
        var ids = showJack ? new[] { "jack", "angle" } : new[] { "angle" };
        More(Lang.T("合成多押的转角 {0}°", s.ChordAngleDeg), ids, () => AdvancedRows(s, showJack));
        _ui.Point = OverlayPart.None;
        Alpha = saved;
    }

    /// <summary>手区：先选要设置的那一套，下面两只手的键盘图（互换、点键帽改键），再下面惯用手、一号键、多押用手，改了图上马上变。</summary>
    private void ZoneCard(Settings s, int count)
    {
        var (right, left) = (Lang.T("右手"), Lang.T("左手"));
        _ui.BeginCard("zones", "keyboard", Lang.T("手区"));
        _ui.Point = OverlayPart.Keys;
        var tab = _ui.Choice("zoneset", "keyboard", Lang.T("要修改的键位"),
            Lang.T("点击键帽改键。互换一号和二号会一起切换这只手的用指。各套键位单独保存。"),
            Mathf.Max(0, Array.IndexOf(KeyLayout.Modes, count)), "4K", "6K", "8K");
        if (KeyLayout.Modes[tab] != count)
        {
            _keyPicker.SelectCount(s, KeyLayout.Modes[tab]);
        }

        _ui.Gap(4);
        _keyPicker.DrawZoneBoard(_ui, s, count);
        _ui.Point = OverlayPart.Lanes;
        s.LeftHanded = _ui.Choice("hand", "hand", Lang.T("惯用手"), Lang.T("负责慢速单点和停顿后起手"), s.LeftHanded, right, left);
        if (count != 4) FirstKeyChoice(s, "first");
        s.ChordsOnOtherHand = _ui.Choice("chordhand", "chord", Lang.T("多押用手"), Lang.T("双押由同一只手的一号、二号一起按"), s.ChordsOnOtherHand, Lang.T("同惯用手"), Lang.T("另一只手"));
        _ui.EndCard();
        if (count == 4) FourKeyCard(s);
    }

    /// <summary>
    /// 时间分组：节奏分界色带（2026-12-13 用户：原来的动画加回来；拖换手间隔时分界线滑过去），
    /// 再调分界（换手间隔）和极快时要不要同手轮指，色带跟着变。
    /// </summary>
    private void GroupingCard(Settings s)
    {
        _ui.BeginCard("grouping", "gauge", Lang.T("时间分组"));
        _ui.Hint(Lang.T("按间隔分组，慢速用惯用手单点，较快时左右交替，极快时可同手轮指。"), 10);
        var alternate = Lang.T("左右交替");
        var ruler = _ui.Take(110);
        SettingsArt.Ruler(new Rect(ruler.x + Ui.Pad, ruler.y + 6, ruler.width - (Ui.Pad * 2), 100), s.ResetWindowMs,
            s.UseRoll ? Lang.T("同手轮指") : alternate, alternate, Lang.T("{0}单点", Hands(s).Main), Lang.T("相邻两块砖的间隔"));
        _ui.Mark("ruler", ruler);
        s.ResetWindowMs = _ui.SliderInt("reset", "clock", Lang.T("换手间隔"),
            Lang.T("底力不足时调高此值。"),
            s.ResetWindowMs, 100, 300, 5, v => Ms(v));
        s.UseRoll = _ui.Switch("roll", "roll", Lang.T("极快时同手轮指"), Lang.T("关闭后极快段也由左右手交替。"), s.UseRoll);
        _ui.EndCard();
    }

    /// <summary>
    /// 6K、8K 两只手统一修改一号键，4K 在独立用指卡片里设置。
    /// 在更多设置里给某一套、某只手单独互换过时两个都不选，再选一次就统一。
    /// </summary>
    private void FirstKeyChoice(Settings s, string id)
    {
        var swaps = new[] { s.SwapLeft6, s.SwapRight6, s.SwapLeft8, s.SwapRight8 };
        var selected = swaps.All(v => !v) ? 0 : swaps.All(v => v) ? 1 : -1;
        var sub = selected < 0 ? Lang.T("各套键位已分别设置，重新选择将统一修改") : Lang.T("负责慢速单点的手指");
        var picked = _ui.Choice(id, "hand", Lang.T("6K / 8K 一号键"), sub, selected, Lang.T("食指"), Lang.T("中指"));
        if (picked >= 0 && picked != selected)
        {
            var swap = picked == 1;
            s.SwapLeft6 = s.SwapRight6 = s.SwapLeft8 = s.SwapRight8 = swap;
        }
    }

    /// <summary>一号键现在用哪根手指（搜索结果里显示）；各套键位分开设置过时写「各套不同」。</summary>
    private static string FirstKeyName(Settings s)
    {
        var swaps = new[] { s.SwapLeft6, s.SwapRight6, s.SwapLeft8, s.SwapRight8 };
        return swaps.All(v => !v) ? Lang.T("食指") : swaps.All(v => v) ? Lang.T("中指") : Lang.T("各套不同");
    }

    private string _tiersKeys = string.Empty; // 示例上一帧的键（变了就从那一刻起淡入）
    private float _tiersAt = -10;

    /// <summary>三档速度和双押的示例（四块并排）：换手、互换、改键后键帽淡入（拖换手间隔只改间隔数字，不闪）。</summary>
    private void TiersRow(Settings s, int count)
    {
        var items = TierItems(s, count);
        var keys = count + ":" + string.Join("|", Array.ConvertAll(items, t => string.Join(",", t.Keys)));
        if (keys != _tiersKeys)
        {
            _tiersAt = _tiersKeys.Length == 0 ? -10 : Time.unscaledTime;
            _tiersKeys = keys;
        }

        var t = Mathf.Clamp01((Time.unscaledTime - _tiersAt) / 0.25f);
        var r = _ui.Take(100);
        SettingsArt.Tiers(new Rect(r.x + Ui.Pad, r.y + 2, r.width - (Ui.Pad * 2), 88), items, 1 - ((1 - t) * (1 - t)));
        _ui.Mark("tiers", r);
    }

    /// <summary>
    /// 按玩家现在的设置算出某个键数下三档速度和双押各按哪几个键，和 NotePlanner 的时间分组一致（2026-12-13 用排键代码核对过：
    /// 默认 4K 慢速 J J J、较快 J F J F、极快 K J D F、双押 J+K；左手、一号换成中指、多押换手都对得上）。不含强弱拍的调整。
    /// </summary>
    private static (string Title, string Range, string[] Keys, Color Color, bool Chord)[] TierItems(Settings s, int count)
    {
        var layout = KeyLayout.Of(count);
        var keys = Array.ConvertAll(KeyBindings.Split(s.KeyLabelsFor(count), count), KeyBindings.Display);
        var roles = s.Roles;
        var main = s.LeftHanded ? 0 : 1;
        var other = 1 - main;
        string Key(int hand, int role, FourKeyUse use = FourKeyUse.Single)
        {
            if (count == 4 && s.Fingers4.Swaps(use, hand)) role = 1 - role;
            var key = keys[roles.Lane(layout, hand, role)];
            return key.Length > 0 ? key : "—";
        }

        var reset = s.ResetWindowMs;
        var half = (reset / 2f).ToString("0.#", CultureInfo.InvariantCulture);
        var a = Key(main, 0, FourKeyUse.Alternate);
        var b = Key(other, 0, FourKeyUse.Alternate);
        var alternate = new[] { a, b, a, b };
        string Roll(int hand, int role) => Key(hand, role, FourKeyUse.Roll);
        var chordHand = s.ChordsOnOtherHand ? other : main;
        var chord = new[] { roles.Lane(layout, chordHand, 0), roles.Lane(layout, chordHand, 1) }
            .OrderBy(lane => lane).Select(lane => keys[lane].Length > 0 ? keys[lane] : "—").ToArray();
        return new[]
        {
            (Lang.T("慢速"), string.Format(CultureInfo.InvariantCulture, "> {0} ms", reset), new[] { Key(main, 0), Key(main, 0), Key(main, 0) }, Accent, false),
            (Lang.T("较快"), string.Format(CultureInfo.InvariantCulture, "{0}–{1} ms", half, reset), alternate, Blue, false),
            (Lang.T("极快"), string.Format(CultureInfo.InvariantCulture, "≤ {0} ms", half),
                s.UseRoll ? new[] { Roll(main, 1), Roll(main, 0), Roll(other, 1), Roll(other, 0) } : alternate, Purple, false),
            (Lang.T("双押"), s.ChordsOnOtherHand ? Lang.T("另一只手") : Lang.T("同惯用手"), chord, Teal, true),
        };
    }

    /// <summary>强弱拍：关闭、中、高力度三张选项卡片（2026-12-13 示意页定），只有 4K 用，固定用 6K、8K 时只写一句说明。</summary>
    private void AccentCard(Settings s)
    {
        _ui.BeginCard("style", "drum", Lang.T("强弱拍"));
        if (!s.AutoKeyCount && s.KeyCount != Lanes.Count)
        {
            _ui.Hint(Lang.T("强弱拍仅适用于 4K。切回 4K 后将恢复上次选择。"), 10);
        }
        else
        {
            _ui.Hint(Lang.T("仅调整 4K 自动排键"), 10);
            var picked = Options("rstyle", new (string, string?, string, Action<Rect>?, bool)[]
            {
                (Lang.T("关闭"), null, Lang.T("只按时间分组，慢速单点，快速交替，极快时可同手轮指。"), null, s.Accent == AccentStrength.Off),
                (Lang.T("中"), null, Lang.T("按重复的长短间隔和轨形分手，优先保持主手节奏。"), null, s.Accent == AccentStrength.Regular),
                (Lang.T("高力度"), null, Lang.T("在中档基础上，等距直角段可重新分手。前后拍点对齐时，交替会延续到中间的直线。"), null, s.Accent == AccentStrength.High),
            }, 0);
            if (picked >= 0)
            {
                s.Accent = (AccentStrength)picked;
            }

            _ui.Gap(4);
        }

        _ui.EndCard();
    }

    private void AdvancedRows(Settings s, bool showJack)
    {
        if (showJack)
        {
            s.JackWindowMs = _ui.SliderInt("jack", "repeat", Lang.T("同键最短间隔"),
                s.UseRoll && (s.AutoKeyCount || s.KeyCount > Lanes.Count)
                    ? Lang.T("6K、8K 允许轮指后回主指，保护间隔上限为换手间隔的 75%。")
                    : Lang.T("强弱拍和多键轮指会避免新增短于此间隔的同键连按。"), s.JackWindowMs, 50, 300, 5, v => Ms(v));
        }
        s.ChordAngleDeg = _ui.SliderInt("angle", "angle", Lang.T("合成多押的转角"),
            Lang.T("双押间隔上限为 {0} 毫秒，谱面加速时为 {1} 毫秒。6K、8K 还会识别首尾 30 毫秒内、间隔接近的两次小转角，三押同排。", CloseChordGapMs, MaxChordGapMs),
            s.ChordAngleDeg, 0, 60, 1, v => v.ToString(CultureInfo.InvariantCulture) + "°");
    }

    // ---------- 专属手序 ----------

    /// <summary>专属手序：上面编辑入口（缩略图、按钮、手序文件夹），下面左边本关手序、右边使用方法，两列等高。</summary>
    private void CustomPage(Settings s, Overlay overlay)
    {
        EditorCard(overlay);
        _ui.BeginColumns("custom");
        FingeringStatusCard(s, overlay, overlay.Current.Snapshot?.Fingering);
        _ui.NextColumn();
        HowToCard();
        _ui.EndColumns();
    }

    /// <summary>编辑器入口：示意图、大号「编辑本关手序」（关卡外为「打开手序编辑器」）、结果说明；同一排是打开手序文件夹、桌面快捷方式。</summary>
    private void EditorCard(Overlay overlay)
    {
        _ui.BeginCard("editor", "edit", Lang.T("手序编辑器"));
        var settings = Main.Settings;
        var label = overlay.EditorLabel;
        var message = overlay.EditorMessage;
        const float artW = 200;
        var textX = _ui.X + Ui.Pad + artW + 22;
        var textW = _ui.Width - (textX - _ui.X) - Ui.Pad;
        var mh = WrappedHeight(message, 13, textW);
        var r = _ui.Take(Mathf.Max(128, 8 + 46 + 12 + mh + 14 + 36 + 8));
        SettingsArt.EditorArt(new Rect(r.x + Ui.Pad, r.y + 6, artW, r.height - 12), SettingsArt.KeyLabels(Main.Settings));
        var y = r.y + 8;
        var bw = Ui.ButtonWidth(label, "edit", true);
        _ui.KeyTip("open", new Rect(textX, y, bw, 46), Overlay.EditorKey); // 快捷键不写在说明里（2026-12-14 用户），悬停半秒后提示
        if (_ui.Button("open", new Rect(textX, y, bw, 46), label, "edit", ButtonKind.Primary, true))
        {
            overlay.OpenEditor();
        }

        var import = Lang.T("导入");
        var iw = Mathf.Min(Ui.ButtonWidth(import, "download"), textW - bw - 10);
        if (iw >= 60)
        {
            var ir = new Rect(textX + bw + 10, y, iw, 46);
            _ui.KeyTip("importHand", ir, Lang.T("导入手序或分享包"));
            if (_ui.Button("importHand", ir, import, "download")) EditorLayer.Instance?.OpenImportLibrary();
        }

        Label(new Rect(textX, y + 58, textW, mh), message, 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);

        // 桌面快捷方式是 Windows 的 .lnk，别的系统不显示
        var x = textX;
        var by = y + 58 + mh + 14;
        var folder = Lang.T("打开手序文件夹");
        var fw = Ui.ButtonWidth(folder, "folder");
        if (_ui.Button("folder", new Rect(x, by, fw, 36), folder, "folder"))
        {
            overlay.OpenFingeringFolder();
        }

        // 临时用另一版，不改变下次按快捷键的选择。
        var alternate = settings.PreferWebEditor ? Lang.T("在游戏内编辑") : Lang.T("在浏览器中编辑");
        var icon = settings.PreferWebEditor ? "edit" : "external";
        var ww = Mathf.Min(Ui.ButtonWidth(alternate, icon), textW);
        x += fw + 8;
        if (x + ww > textX + textW)
        {
            x = textX;
            by = _ui.Take(44).y;
        }

        if (_ui.Button("alternate", new Rect(x, by, ww, 36), alternate, icon, ButtonKind.Ghost))
        {
            overlay.OpenEditor(alternate: true);
        }

        if (Application.platform == RuntimePlatform.WindowsPlayer)
        {
            var shortcut = Lang.T("创建桌面快捷方式");
            var sx = x + ww + 8;
            var sw = Mathf.Min(Ui.ButtonWidth(shortcut, "shortcut"), textW);
            if (sx + sw > textX + textW)
            {
                sx = textX;
                by = _ui.Take(44).y;
            }

            if (_ui.Button("shortcut", new Rect(sx, by, sw, 36), shortcut, "shortcut", ButtonKind.Ghost))
            {
                overlay.CreateEditorShortcut();
            }
        }

        if (Application.platform == RuntimePlatform.WindowsPlayer && EditorLauncher.HasWorkbench)
        {
            var workbench = _ui.Take(40);
            if (_ui.Button("workbench", new Rect(textX, workbench.y, textW, 36), Lang.T("整谱审核工作台"), "edit"))
            {
                overlay.OpenWorkbench();
            }
        }

        _ui.Mark("edit", r);
        _ui.Gap(6);
        _ui.Feedback(overlay.Feedback, Overlay.EditorArea);
        settings.PreferWebEditor = _ui.Choice("editordefault", "edit", Lang.T("默认手序编辑器"),
            Lang.T("适用于主按钮和打开编辑器的快捷键。"), settings.PreferWebEditor, Lang.T("游戏内"), Lang.T("网页版"));
        EditorHotkeyRow(settings);
        _ui.EndCard();
    }

    private readonly KeyRecorder _editorKeyRecorder = new();
    private bool _recordingEditorKey;
    private string _editorRefused = string.Empty;
    private float _editorRefusedUntil;

    private bool RecordingEditorKey => _recordingEditorKey && Visible && GameInputBlock.Ready;

    /// <summary>
    /// 打开游戏内手序编辑器的快捷键（默认 F9）：点键帽后直接按新键；按键框的键、设置窗口和观看回放的快捷键不能用。
    /// 录键用不了（补丁没装上）时从几个常用的里选。同观看回放的快捷键那一行。
    /// </summary>
    /// <summary>打开编辑器的快捷键不能用的键：按键框的键、打开设置和观看回放的快捷键。</summary>
    private static bool EditorKeyTaken(Settings s, string key) =>
        LaneKeys.Contains(s, key) || KeyBindings.Same(key, s.SettingsHotkey) || KeyBindings.Same(key, s.ReplayHotkey.Trim());

    private void EditorHotkeyRow(Settings s)
    {
        if (RecordingEditorKey && _editorKeyRecorder.Poll() is { } pressed)
        {
            if (pressed == KeyRecorder.Cancel)
            {
                _recordingEditorKey = false;
            }
            else if (EditorKeyTaken(s, pressed))
            {
                _editorRefused = pressed;
                _editorRefusedUntil = Time.unscaledTime + 3f;
            }
            else
            {
                s.EditorHotkey = pressed;
                _recordingEditorKey = false;
            }
        }

        _recordingEditorKey &= !s.EditorHotkeyOff;
        var shown = KeyBindings.Display(s.EditorHotkey.Trim());
        var capW = Mathf.Max(72, Measure(shown, 18, Face.Mono, true).x + 32);
        var sub = Time.unscaledTime < _editorRefusedUntil ? Lang.T("{0} 已被占用，无法用作打开手序编辑器的快捷键。", KeyBindings.Display(_editorRefused))
            : s.EditorHotkeyOff ? Lang.T("已禁用，按下此键不再生效。")
            : RecordingEditorKey ? Lang.T("请按下新的快捷键，Esc 取消。")
            : Lang.T("在关卡中按下时编辑本关，在关卡外按下时打开曲库。与其他 Mod 冲突时可关闭。");
        var r = _ui.Row("keyboard", Lang.T("打开手序编辑器的快捷键"), sub, Ui.HotkeyWidth(capW), 48, id: "editorhotkey");
        if (_ui.Hotkey("editorCap", r, shown, _recordingEditorKey, ref s.EditorHotkeyOff) && GameInputBlock.Ready)
        {
            _recordingEditorKey = !_recordingEditorKey;
            _editorKeyRecorder.Arm();
        }

        if (GameInputBlock.Ready)
        {
            return;
        }

        var row = _ui.Take(46);
        var x = row.x + Ui.Pad;
        foreach (var preset in new[] { "F9", "F6", "F10", "F11" })
        {
            var w = Mathf.Max(52, Measure(preset, 14, Face.Mono, true).x + 22);
            var blocked = s.EditorHotkeyOff || EditorKeyTaken(s, preset);
            var state = blocked ? KeyState.Blocked : KeyBindings.Same(preset, s.EditorHotkey.Trim()) ? KeyState.Selected : KeyState.Normal;
            if (_ui.Keycap("editor" + preset, new Rect(x, row.y + 2, w, 38), preset, state))
            {
                s.EditorHotkey = preset;
                _recordingEditorKey = false;
            }

            x += w + 8;
        }

        _ui.Gap(6);
    }

    /// <summary>本关用的是哪份手序 + 开关；分不清是哪份、或者玩家选过时列出候选（选择按谱面指纹记住）。</summary>
    private void FingeringStatusCard(Settings s, Overlay overlay, FingeringResult? fingering)
    {
        _ui.BeginCard("fingering", "file", Lang.T("本关手序"), stretch: true);
        s.UseCustomFingering = _ui.Switch("usecustom", "file", Lang.T("使用专属手序"), overlay.FingeringStatus, s.UseCustomFingering);
        if (fingering != null && (fingering.Candidates.Count > 0 || fingering.ChosenByPlayer))
        {
            _ui.Gap(6);
            for (var i = 0; i < fingering.Candidates.Count; i++)
            {
                var c = fingering.Candidates[i];
                if (Candidate("cand" + i, c.Name, Lang.T("对上 {0}/{1}", c.MatchedHits, c.TotalHits), fingering.UsedFile == c.Name))
                {
                    overlay.ChooseFingering(c.Name);
                }
            }

            if (Candidate("none", Lang.T("都不用"), null, fingering.ChosenByPlayer && fingering.UsedFile.Length == 0))
            {
                overlay.ChooseFingering(string.Empty);
            }

            if (fingering.ChosenByPlayer && Candidate("auto", Lang.T("重新自动识别"), null, false, "refresh"))
            {
                overlay.ChooseFingering(null);
            }

            _ui.Gap(8);
        }

        _ui.EndCard();
    }

    /// <summary>候选手序的一行：单选圆点、名字、右边对上了多少。</summary>
    private bool Candidate(string id, string name, string? meta, bool selected, string? icon = null)
    {
        var r = _ui.Take(46);
        var item = new Rect(r.x + Ui.Pad, r.y, r.width - (Ui.Pad * 2), 40);
        var clicked = _ui.Click(item);
        var hover = _ui.Hover(id, item);
        var t = Motion.Animate("custom:" + id, selected ? 1 : 0, Motion.Feedback);
        Fill(item, Mix(Surface2, Surface3, hover), 9);
        Stroke(item, Mix(Border, With(_ui.Hue, 0.6f), t), 1, 9);
        var dot = new Vector2(item.x + 22, item.center.y);
        if (icon != null)
        {
            Icon(dot, 16, icon, Text2);
        }
        else
        {
            Stroke(new Rect(dot.x - 8, dot.y - 8, 16, 16), Mix(Border2, _ui.Hue, t), 2, 8);
            Circle(dot, 4 * t, _ui.Hue);
        }

        var metaW = meta == null ? 0 : Measure(meta, 12, Face.Mono).x;
        Label(new Rect(item.x + 42, item.y, item.width - 60 - metaW, item.height), Ellipsize(name, 14, item.width - 60 - metaW), 14, Text);
        if (meta != null)
        {
            Label(new Rect(item.xMax - 14 - metaW, item.y, metaW + 2, item.height), meta, 12, Text3, Face.Mono);
        }

        return clicked;
    }

    /// <summary>使用方法：三步竖排，编号圆圈之间一条虚线。</summary>
    private void HowToCard()
    {
        var steps = new (string Icon, string Title, string Desc)[]
        {
            ("play", Lang.T("打开手序编辑器"), Lang.T("在关卡中打开时编辑本关；不在关卡中时从曲库选择关卡。")),
            ("edit", Lang.T("逐个音符改键"), Lang.T("可对照各排法、从任意位置试玩，保存后立即生效。")),
            ("share", Lang.T("自动使用与分享"), Lang.T("再次进入这首歌时自动使用；也可以把文件发给他人。")),
        };
        _ui.BeginCard("howto", "flag", Lang.T("使用方法"), stretch: true);
        var textX = _ui.X + Ui.Pad + 52;
        var textW = _ui.Width - (textX - _ui.X) - Ui.Pad;
        for (var i = 0; i < steps.Length; i++)
        {
            var dh = WrappedHeight(steps[i].Desc, 13, textW);
            var r = _ui.Take(Mathf.Max(54, 26 + dh + 12));
            var circle = new Vector2(_ui.X + Ui.Pad + 19, r.y + 22);
            if (i < steps.Length - 1)
            {
                for (var d = circle.y + 24; d < r.yMax + 2; d += 8)
                {
                    Fill(new Rect(circle.x, d, 1, 4), Border2);
                }
            }

            Circle(circle, 18, Surface3);
            Stroke(new Rect(circle.x - 18, circle.y - 18, 36, 36), Border2, 1, 18);
            Icon(circle, 17, steps[i].Icon, _ui.HueLight);
            Label(new Rect(textX, r.y + 2, textW, 22), (i + 1).ToString(CultureInfo.InvariantCulture) + ". " + steps[i].Title, 14, Text, bold: true);
            Label(new Rect(textX, r.y + 26, textW, dh), steps[i].Desc, 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);
        }

        _ui.Gap(4);
        _ui.Hint(Lang.T("收到朋友的文件？点「导入」选择 .json 或 .rhythmhint.zip，无需解压。只有手序时需要对应关卡。批量导入后，在曲库选关并点击手序卡片，就能直接游玩。"));
        _ui.EndCard();
    }
}
