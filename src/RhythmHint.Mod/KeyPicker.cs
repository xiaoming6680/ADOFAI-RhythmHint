using System;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 屏幕键盘：主键区、小键盘、其他按键（F1–F12、方向键区、鼠标中键和侧键）三页，全部用鼠标点。
/// 2026-12-09 起键位改为直接按键录入（<see cref="KeyRecorder"/>）；屏幕键盘只在挡游戏按键的补丁装不上时（旧版游戏）作后备。
/// 按键名存进设置，要能被 <see cref="KeyCodes.Parse"/> 认出来。
/// </summary>
internal sealed class KeyboardPanel
{
    private const float Unit = 40;
    private const float Gap = 5;

    /// <summary>主键区：每行开头的缩进和按键。</summary>
    private static readonly (float Indent, string[] Keys)[] MainRows =
    {
        (0, new[] { "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=" }),
        (22, new[] { "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]", "\\" }),
        (33, new[] { "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'" }),
        (55, new[] { "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/" }),
        (0, new[] { "LeftShift", "LeftControl", "LeftAlt", "Space", "RightAlt", "RightControl", "RightShift" }),
        (0, new[] { "Tab", "Return", "LeftArrow", "UpArrow", "DownArrow", "RightArrow" }),
    };

    /// <summary>其他按键：功能键、编辑键、鼠标（左右键要用来点界面，不放）。</summary>
    private static readonly (float Indent, string[] Keys)[] OtherRows =
    {
        (0, new[] { "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12" }),
        (0, new[] { "Insert", "Home", "PageUp", "Delete", "End", "PageDown", "CapsLock", "Backspace" }),
        (0, new[] { "Mouse2", "Mouse3", "Mouse4" }),
    };

    /// <summary>小键盘：按键、列、行、占几列、占几行（加号和回车两行高，0 两列宽）。屏幕上只写键面上的字。</summary>
    private static readonly (string Key, string Face, int Col, int Row, int Cols, int Rows)[] Numpad =
    {
        ("KeypadDivide", "/", 1, 0, 1, 1), ("KeypadMultiply", "*", 2, 0, 1, 1), ("KeypadMinus", "-", 3, 0, 1, 1),
        ("Keypad7", "7", 0, 1, 1, 1), ("Keypad8", "8", 1, 1, 1, 1), ("Keypad9", "9", 2, 1, 1, 1), ("KeypadPlus", "+", 3, 1, 1, 2),
        ("Keypad4", "4", 0, 2, 1, 1), ("Keypad5", "5", 1, 2, 1, 1), ("Keypad6", "6", 2, 2, 1, 1),
        ("Keypad1", "1", 0, 3, 1, 1), ("Keypad2", "2", 1, 3, 1, 1), ("Keypad3", "3", 2, 3, 1, 1), ("KeypadEnter", "Enter", 3, 3, 1, 2),
        ("Keypad0", "0", 0, 4, 2, 1), ("KeypadPeriod", ".", 2, 4, 1, 1),
    };

    private int _tab;

    /// <summary>翻到某个键所在的那一页（打开键盘时按当前的键选页）。</summary>
    public void ShowPageOf(string key)
    {
        _tab = Array.Exists(Numpad, k => KeyBindings.Same(k.Key, key)) ? 1
            : Array.Exists(OtherRows, r => Array.Exists(r.Keys, k => KeyBindings.Same(k, key))) ? 2
            : 0;
    }

    /// <summary>画在卡片里（左右留白），返回被点的键；没点为 null。state 给出每个键的状态。</summary>
    public string? Draw(Ui ui, string id, Func<string, KeyState> state)
    {
        var tabs = new[] { Lang.T("主键区"), Lang.T("小键盘"), Lang.T("其他按键") };
        var tabRect = ui.Take(36);
        _tab = ui.Segmented(id + ":tab", new Rect(tabRect.x + Ui.Pad, tabRect.y, Ui.SegmentedWidth(tabs), 34), tabs, _tab);
        ui.Gap(10);

        var height = _tab switch
        {
            1 => (5 * (Unit + 8 + Gap)) - Gap,
            2 => (3 * (Unit + Gap)) - Gap,
            _ => (6 * (Unit + Gap)) - Gap,
        };
        var well = new Rect(ui.X + Ui.Pad, ui.Y, ui.Width - (Ui.Pad * 2), height + 24);
        Fill(well, Well, 10);
        Stroke(well, Border, 1, 10);
        ui.Gap(well.height + 14);

        var origin = new Vector2(well.x + 12, well.y + 12);
        string? picked = null;
        switch (_tab)
        {
            case 1:
                // 小键盘稍大一点，四列放在键盘区正中
                var cell = Unit + 8;
                var left = well.center.x - (((4 * cell) + (3 * Gap)) / 2);
                foreach (var (key, face, col, row, cols, rows) in Numpad)
                {
                    var r = new Rect(left + (col * (cell + Gap)), origin.y + (row * (cell + Gap)),
                        (cols * cell) + ((cols - 1) * Gap), (rows * cell) + ((rows - 1) * Gap));
                    if (ui.Keycap(id + key, r, face, state(key), face.Length > 1 ? 13 : 16))
                    {
                        picked = key;
                    }
                }

                break;
            case 2:
                picked = Rows(ui, id, origin, OtherRows, state);
                break;
            default:
                picked = Rows(ui, id, origin, MainRows, state);
                break;
        }

        return picked;
    }

    private static string? Rows(Ui ui, string id, Vector2 origin, (float Indent, string[] Keys)[] rows, Func<string, KeyState> state)
    {
        string? picked = null;
        var y = origin.y;
        foreach (var (indent, keys) in rows)
        {
            var x = origin.x + indent;
            foreach (var key in keys)
            {
                var shown = KeyBindings.Display(key);
                var width = key == "Space" ? 170 : shown.Length <= 1 ? Unit : shown.Length <= 3 ? 48 : 72;
                if (ui.Keycap(id + key, new Rect(x, y, width, Unit), shown, state(key), shown.Length > 3 ? 12 : 14))
                {
                    picked = key;
                }

                x += width + Gap;
            }

            y += Unit + Gap;
        }

        return picked;
    }
}

/// <summary>
/// 录键（2026-12-09 设置窗口改版，用户去掉了「不录按键」的限制）：每帧查一遍键盘和鼠标中键、侧键，按下的第一个键就是录到的键，Esc 取消。
/// 游戏这时收不到这些按键（<see cref="GameInputBlock"/>）；补丁没装上时不录键，调用方退回屏幕键盘。
/// </summary>
internal sealed class KeyRecorder
{
    private int _frame = -1;
    private int _armed = -1; // 开始录的那一帧：点按键框的这一下鼠标不算

    public void Arm() => _armed = Time.frameCount;

    /// <summary>这一帧按下的键（设置里的写法，如 "D"、";"、"Mouse3"）；Esc 返回 <see cref="Cancel"/>；没按为 null。同一帧只报一次。</summary>
    public string? Poll()
    {
        if (_frame == Time.frameCount || Time.frameCount == _armed)
        {
            return null;
        }

        _frame = Time.frameCount;
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            return Cancel;
        }

        foreach (var key in KeyCodes.Recordable)
        {
            if (Input.GetKeyDown(key))
            {
                return KeyCodes.Label(key);
            }
        }

        return null;
    }

    public const string Cancel = "\u0018";
}

/// <summary>
/// 「键位」：4K、6K、8K 各一套，大号按键框一排；点一个框后直接在键盘上按，录进去并跳到下一个框，Esc 取消。
/// 已被其他框占用的键互换；打开设置窗口的快捷键不能用（不然打歌时按到会开关设置窗口）。挡游戏按键的补丁没装上时改用屏幕键盘选。
/// </summary>
internal sealed class KeyPicker
{
    private static readonly Settings Defaults = new();

    /// <summary>手区键盘图里二号键的描边和字色。</summary>
    private static readonly Color RoleBlue = new(0.59f, 0.69f, 0.84f);

    private int _boardCount;          // 手区键盘图上一帧画的是哪一套
    private float _boardAt = -10;     // 换成这一套的时刻（淡入从这里算）

    private readonly KeyboardPanel _keyboard = new();
    private readonly KeyRecorder _recorder = new();
    private int _slot = -1; // 正在录的按键框，-1 表示没在录
    private int _keys;      // 正在设哪一套（4、6、8），0 = 还没选过：按这一关 / 演示现在的键数
    private string _refused = string.Empty;
    private float _refusedUntil;

    /// <summary>正在录键（游戏这时收不到按键）。</summary>
    public bool Recording => _slot >= 0 && GameInputBlock.Ready;

    public void Close()
    {
        _slot = -1;
        _refusedUntil = 0;
    }

    /// <summary>这一关实际用几键（不在关卡里时 0），设置窗口每帧填进来（见 <see cref="KeyLayout.EditingKeys"/>）。</summary>
    public int LevelKeys { get; set; }

    /// <summary>手区、键位默认改哪一套：这次打开窗口后选过的，否则这一关用的，否则演示的。</summary>
    public int SelectedCount(Settings s) => KeyLayout.EditingKeys(_keys, LevelKeys, DemoPlayer.DemoKeys(s));

    /// <summary>重新打开设置窗口时忘掉上次选的那一套，按这一关重新选（上次在菜单里选了 4K，进 6K 关卡后不该还停在 4K）。</summary>
    public void ResetSelection()
    {
        Close();
        _keys = 0;
    }

    /// <summary>键数自动时让演示按正在设置的这一套播，改了马上看得到（排键页用）。</summary>
    public static void ShowInDemo(Settings s, int count)
    {
        if (s.AutoKeyCount && DemoPlayer.PreviewKeys != count)
        {
            DemoPlayer.PreviewKeys = count;
        }
    }

    /// <summary>换要设置的那一套（4K / 6K / 8K）：停止录键；键数自动时演示跟着换，看得到这一套键位画在面板上的样子。</summary>
    public void SelectCount(Settings s, int count)
    {
        Close();
        _keys = count;
        if (s.AutoKeyCount)
        {
            DemoPlayer.PreviewKeys = count;
        }
    }

    /// <summary>「要修改的键位」4K / 6K / 8K，加上这一套的按键框。</summary>
    public void Draw(Ui ui, Settings s, string id)
    {
        // 这一帧画什么在开头定好：点击改的是字段，下一帧才生效，同一帧里控件数量不变
        var count = SelectedCount(s);
        var tab = ui.Choice(id + "set", "keyboard", Lang.T("要修改的键位"), null, Mathf.Max(0, Array.IndexOf(KeyLayout.Modes, count)), "4K", "6K", "8K");
        if (KeyLayout.Modes[tab] != count)
        {
            SelectCount(s, KeyLayout.Modes[tab]);
        }

        var keys = Poll(s, count, false);
        var slot = _slot;
        Caps(ui, id, keys, slot);

        var defaults = Defaults.KeyLabelsFor(count);
        var reset = s.KeyLabelsFor(count) != defaults ? Lang.T("恢复默认键位") : null;
        var resetW = reset == null ? 0 : Ui.ButtonWidth(reset, "reset");
        var r2 = ui.Row(null, HintText(slot, false), null, resetW, 34);
        if (reset != null && ui.Button(id + "reset", r2, reset, "reset", ButtonKind.Ghost))
        {
            s.SetKeyLabels(count, defaults);
            Close();
        }

        ScreenKeyboard(ui, s, id, count, keys, slot, false);
    }

    /// <summary>一号（实心）、二号（描边）的小标签，中心在 x。</summary>
    private static void RoleBadge(string text, float x, float y, bool filled, Color hue)
    {
        var w = Measure(text, 12, Face.Body, true).x + 20;
        var b = new Rect(x - (w / 2), y, w, 20);
        if (filled)
        {
            Fill(b, hue, 10);
            Label(b, text, 12, Ink, bold: true, anchor: TextAnchor.MiddleCenter);
        }
        else
        {
            Stroke(b, With(RoleBlue, 0.55f), 1, 10);
            Label(b, text, 12, RoleBlue, bold: true, anchor: TextAnchor.MiddleCenter);
        }
    }

    /// <summary>面板标题后面的小标签（惯用手、双押优先）：出现、消失时淡入淡出，后面的标签跟着平滑挪位置。返回下一个标签的 x。</summary>
    private static float FadingTag(string key, bool shown, string text, Color color, float x, float y)
    {
        var t = Motion.Animate(key, shown ? 1 : 0, Motion.Page);
        if (t <= 0.01f)
        {
            return x;
        }

        var saved = Alpha;
        Alpha = saved * t;
        var w = Ui.Tag(new Vector2(x, y), text, color);
        Alpha = saved;
        return x + ((w + 6) * t);
    }

    /// <summary>
    /// 排键页的手区键盘图（2026-12-13 用户看过示意页「排键页重新设计」后定）：两只手各一块，键按键盘上的顺序排，键下标一号、二号
    /// （6K、8K 更外侧的标连打）；惯用手那块描橙框，多押优先的那块标「双押优先」；块底写单点、双押按哪几个键，右边互换一号二号。
    /// 点键帽后直接按键改键：一号、二号按下搭档的键等于互换（<see cref="Settings.AssignZoneKey"/>），外侧的键照键位页互换已占用的键。
    /// </summary>
    public void DrawZoneBoard(Ui ui, Settings s, int count)
    {
        var layout = KeyLayout.Of(count);
        var per = layout.FingersPerHand;
        var active = _slot >= 0 && _keys == count;
        var keys = active ? Poll(s, count, true) : KeyBindings.Split(s.KeyLabelsFor(count), count);
        var slot = active ? _slot : -1;
        var roles = s.Roles;
        var mainHand = s.LeftHanded ? 0 : 1;
        var chordHand = s.ChordsOnOtherHand ? 1 - mainHand : mainHand;

        const float gap = 10;
        const float panelGap = 28;
        var inner = ui.Width - (Ui.Pad * 2);
        var panelW = Mathf.Min(360, (inner - 44 - panelGap) / 2);
        var cap = Mathf.Min(64, (panelW - 40 - ((per - 1) * gap)) / per);
        var panelH = 16 + 22 + 14 + cap + 8 + 20 + 16 + 32 + 14;
        var board = ui.Take(panelH + 44 + 10);
        var well = new Rect(board.x + Ui.Pad, board.y, inner, panelH + 44);
        Fill(well, Well, 16);
        Stroke(well, Border, 1, 16);

        string Show(int hand, int role)
        {
            var key = KeyBindings.Display(keys[roles.Lane(layout, hand, role)]);
            return key.Length == 0 ? "—" : key;
        }

        // 换一套键位时键盘图淡入、上浮 6 像素（2026-12-13 用户：过渡的动效也要加进去）
        if (count != _boardCount)
        {
            _boardCount = count;
            _boardAt = Time.unscaledTime;
        }

        var appear = Mathf.Clamp01((Time.unscaledTime - _boardAt) / 0.22f);
        appear = Motion.SpringEase(appear);
        var (first, second, run) = (Lang.T("一号"), Lang.T("二号"), Lang.T("连打"));
        var swap = count == 4 ? Lang.T("整手互换") : Lang.T("互换一号、二号");
        var swapW = Ui.ButtonWidth(swap, "swap");
        var left = well.center.x - panelW - (panelGap / 2);
        for (var hand = 0; hand < 2; hand++)
        {
            var id = hand == 0 ? "leftZone" : "rightZone";
            var p = new Rect(left + (hand * (panelW + panelGap)), well.y + 22, panelW, panelH);
            var main = Motion.Animate("zone:main" + hand, hand == mainHand ? 1 : 0, Motion.Page);
            Fill(p, Mix(With(Color.white, 0.02f), With(Accent, 0.07f), main), 16);
            Stroke(p, Mix(With(Color.white, 0.07f), With(Accent, 0.45f), main), 1, 16);
            var title = hand == 0 ? Lang.T("左手区") : Lang.T("右手区");
            Label(new Rect(p.x + 20, p.y + 14, panelW - 40, 22), title, 15, Text, bold: true);
            var tx = p.x + 20 + Measure(title, 15, Face.Body, true).x + 10;
            tx = FadingTag("zone:tagmain" + hand, hand == mainHand, Lang.T("惯用手"), Accent, tx, p.y + 15);
            FadingTag("zone:tagchord" + hand, hand == chordHand, Lang.T("双押优先"), Teal, tx, p.y + 15);

            var saved = Alpha;
            Alpha = saved * appear;
            var cx = p.center.x - (((per * cap) + ((per - 1) * gap)) / 2);
            var cy = p.y + 52;
            float CapX(int i) => cx + (i * (cap + gap));

            // 一号、二号的描边和标签跟着角色走：互换时从一个键滑到另一个键上（按面板里的位置缓动，拖动窗口时不跟着拖尾）
            var lane0 = roles.Lane(layout, hand, 0);
            var lane1 = roles.Lane(layout, hand, 1);
            var x0 = p.x + Motion.Animate("zone:" + count + ":" + hand + ":first", CapX(lane0 - (hand * per)) - p.x, Motion.Page);
            var x1 = p.x + Motion.Animate("zone:" + count + ":" + hand + ":second", CapX(lane1 - (hand * per)) - p.x, Motion.Page);
            if (lane0 != slot)
            {
                Stroke(new Rect(x0 - 3, cy - 3, cap + 6, cap + 5), With(ui.Hue, 0.85f), 2, 11);
            }

            if (lane1 != slot)
            {
                Stroke(new Rect(x1 - 3, cy - 3, cap + 6, cap + 5), With(RoleBlue, 0.5f), 1.5f, 11);
            }

            for (var i = 0; i < per; i++)
            {
                var lane = (hand * per) + i;
                var r = new Rect(CapX(i), cy, cap, cap);
                Cap(ui, id + "cap" + i, r, keys, lane, slot);
                if (layout.Finger(lane) >= 2)
                {
                    Label(new Rect(r.x - 10, r.yMax + 8, cap + 20, 20), run, 12, Text3, anchor: TextAnchor.MiddleCenter);
                }
            }

            RoleBadge(first, x0 + (cap / 2), cy + cap + 8, true, ui.Hue);
            RoleBadge(second, x1 + (cap / 2), cy + cap + 8, false, ui.Hue);

            var fy = p.yMax - 14 - 32;
            // 「互换一号、二号」的译文长（英文 Swap primary and secondary），左边说明剩不到 120 时按钮只留图标（2026-12-14 验收：说明被挤得看不全）
            var iconOnly = panelW - 40 - swapW - 8 < 120;
            var bw = iconOnly ? 40 : swapW;
            var sw = panelW - 40 - bw - 8;
            var single = count == 4 && s.Fingers4.Swaps(FourKeyUse.Single, hand) ? 1 : 0;
            FitLabel(new Rect(p.x + 20, fy, sw, 32), Lang.T("单点 {0}，双押 {1} + {2}", Show(hand, single), Show(hand, 0), Show(hand, 1)), 13, Text2);
            if (ui.Button(id + "swap", new Rect(p.xMax - 20 - bw, fy, bw, 32), iconOnly ? string.Empty : swap, "swap"))
            {
                Close();
                s.SwapRoles(count, hand);
            }

            Alpha = saved;
            ui.Mark(id, p);
        }

        ui.Hint(HintText(slot, true), 8);
        ScreenKeyboard(ui, s, "zones", count, keys, slot, true);
    }

    /// <summary>
    /// 向导的「按键」（2026-12-13 用户：直接设置 4K、6K、8K 三套键位，不选键数）：三套各一排按键框，点哪一套的框就录哪一套，
    /// 每套右边一个恢复默认；键数自动时演示换成正在录的这一套。
    /// </summary>
    public void DrawAll(Ui ui, Settings s, string id)
    {
        var active = _slot >= 0 ? _keys : 0; // 正在录的是哪一套，0 = 没在录
        string[]? activeKeys = null;
        foreach (var count in KeyLayout.Modes)
        {
            var keys = count == active ? Poll(s, count, false) : KeyBindings.Split(s.KeyLabelsFor(count), count);
            if (count == active)
            {
                activeKeys = keys;
            }

            var defaults = Defaults.KeyLabelsFor(count);
            var reset = s.KeyLabelsFor(count) != defaults ? Lang.T("恢复默认键位") : null;
            var resetW = reset == null ? 0 : Ui.ButtonWidth(reset, "reset");
            var r = ui.Row(null, count + "K", CountDescription(count), resetW, 34, id: id + count);
            if (reset != null && ui.Button(id + "reset" + count, r, reset, "reset", ButtonKind.Ghost))
            {
                s.SetKeyLabels(count, defaults);
                Close();
            }

            Caps(ui, id + count + ":", keys, count == active ? _slot : -1);
        }

        if (_slot >= 0 && s.AutoKeyCount && DemoPlayer.PreviewKeys != _keys)
        {
            DemoPlayer.PreviewKeys = _keys; // 演示换成正在录的这一套，看得到它画在面板上的样子
        }

        ui.Hint(HintText(active > 0 ? _slot : -1, false), 10);
        if (activeKeys != null)
        {
            ScreenKeyboard(ui, s, id, active, activeKeys, _slot, false);
        }
    }

    private static string CountDescription(int count) => count switch
    {
        6 => Lang.T("六个按键，适合高难度关卡。"),
        8 => Lang.T("八个按键，适合极高难度关卡。"),
        _ => Lang.T("四个按键，适合大多数关卡。"),
    };

    /// <summary>正在录这一套时读这一帧按下的键（Esc 取消，快捷键不收），返回录完以后的这一套按键。</summary>
    private string[] Poll(Settings s, int count, bool zones)
    {
        var keys = KeyBindings.Split(s.KeyLabelsFor(count), count);
        if (_slot >= keys.Length)
        {
            _slot = -1;
        }

        if (Recording && _recorder.Poll() is { } pressed)
        {
            if (pressed == KeyRecorder.Cancel)
            {
                _slot = -1;
            }
            else if (KeyBindings.Same(pressed, s.SettingsHotkey) || KeyBindings.Same(pressed, s.ReplayHotkey.Trim()) || KeyBindings.Same(pressed, s.EditorHotkey.Trim()))
            {
                _refused = pressed;
                _refusedUntil = Time.unscaledTime + 3f;
            }
            else
            {
                Assign(s, count, pressed, zones);
                keys = KeyBindings.Split(s.KeyLabelsFor(count), count);
            }
        }

        return keys;
    }

    private string HintText(int slot, bool zones) =>
        Time.unscaledTime < _refusedUntil ? Lang.T("{0} 已用作快捷键，请换一个键。", KeyBindings.Display(_refused))
        : zones && slot >= 0 && GameInputBlock.Ready ? Lang.T("请为高亮位置按下新键，Esc 取消。")
        : zones && slot >= 0 ? Lang.T("请在下方键盘为高亮位置选键。")
        : slot >= 0 && GameInputBlock.Ready ? Lang.T("请按下第 {0} 个按键框的键，Esc 取消。", slot + 1)
        : slot >= 0 ? Lang.T("为第 {0} 个按键框选择按键；已被占用的键会互换。", slot + 1)
        : GameInputBlock.Ready ? Lang.T("点击按键框后直接按键即可录入；已被占用的键会互换。")
        : Lang.T("点击按键框可重新指定按键。");

    /// <summary>挡游戏按键的补丁没装上时：照旧用屏幕键盘点选。</summary>
    private void ScreenKeyboard(Ui ui, Settings s, string id, int count, string[] keys, int slot, bool zones)
    {
        if (slot < 0 || slot >= keys.Length || GameInputBlock.Ready)
        {
            return;
        }

        ui.Gap(6);
        var hotkey = s.SettingsHotkey;
        var picked = _keyboard.Draw(ui, id + "kb", key =>
            KeyBindings.Same(key, keys[slot]) ? KeyState.Selected
            : KeyBindings.Same(key, hotkey) || KeyBindings.Same(key, s.ReplayHotkey.Trim()) || KeyBindings.Same(key, s.EditorHotkey.Trim()) ? KeyState.Blocked
            : Array.Exists(keys, k => KeyBindings.Same(k, key)) ? KeyState.InUse
            : KeyState.Normal);
        ui.Hint(Lang.T("橙色键已分配给其他位置，灰色键已用作快捷键。"));
        if (picked != null)
        {
            Assign(s, count, picked, zones);
            if (_slot >= 0)
            {
                _keyboard.ShowPageOf(KeyBindings.Split(s.KeyLabelsFor(count), count)[_slot]);
            }
        }
    }

    private void Assign(Settings s, int count, string key, bool zones)
    {
        if (zones)
        {
            // 一号、二号：按下搭档的键等于互换（Settings.AssignZoneKey）；6K、8K 更外侧的键照键位页互换已占用的键
            if (KeyLayout.Of(count).Finger(_slot) <= 1)
            {
                s.AssignZoneKey(count, _slot, key);
            }
            else
            {
                s.SetKeyLabels(count, KeyBindings.Assign(s.KeyLabelsFor(count), _slot, key, count));
            }

            Close();
        }
        else
        {
            s.SetKeyLabels(count, KeyBindings.Assign(s.KeyLabelsFor(count), _slot, key, count));
            _slot = _slot + 1 < count ? _slot + 1 : -1; // 都录完就停
        }

        _recorder.Arm();
    }

    private void Cap(Ui ui, string id, Rect r, string[] keys, int lane, int slot)
    {
        if (lane == slot)
        {
            var pulse = 0.5f + (0.5f * Mathf.Sin(Time.unscaledTime * 5f));
            Stroke(new Rect(r.x - 4, r.y - 4, r.width + 8, r.height + 5), With(ui.Hue, 0.12f + (0.18f * pulse)), 4, 11);
        }

        var shown = KeyBindings.Display(keys[lane]);
        if (!ui.Keycap(id, r, shown.Length > 0 ? shown : "—", lane == slot ? KeyState.Selected : KeyState.Normal, shown.Length > 4 ? 13 : 18))
            return;

        _slot = lane == slot ? -1 : lane;
        _refusedUntil = 0;
        _recorder.Arm();
        if (_slot >= 0)
        {
            _keys = keys.Length;
            _keyboard.ShowPageOf(keys[lane]);
        }
    }

    private void Caps(Ui ui, string id, string[] keys, int slot)
    {
        var row = ui.Take(84);
        const float gap = 12;
        const float handGap = 30;
        var slotW = Mathf.Min(96, (row.width - (Ui.Pad * 2) - ((keys.Length - 2) * gap) - handGap) / keys.Length);
        var left = row.center.x - (((keys.Length * slotW) + ((keys.Length - 2) * gap) + handGap) / 2);
        for (var i = 0; i < keys.Length; i++)
        {
            var r = new Rect(left + (i * (slotW + gap)) + (i >= keys.Length / 2 ? handGap - gap : 0), row.y + 10, slotW, 62);
            Cap(ui, id + i, r, keys, i, slot);
        }

        ui.Mark(id, row);
    }
}

/// <summary>打开 / 关闭设置窗口的快捷键：点键帽后直接按新键（或从几个常用的里选）；已分给按键框的不能用。</summary>
internal sealed class HotkeyPicker
{
    private static readonly string[] Presets = { "F8", "F9", "F7", "F6", "Home", "Insert" };

    private readonly KeyboardPanel _keyboard = new();
    private readonly KeyRecorder _recorder = new();
    private bool _open; // 正在录（或补丁没装上时屏幕键盘开着）
    private string _refused = string.Empty;
    private bool _refusedLane; // 被拒的键是按键框的键（否则是别的快捷键）
    private float _refusedUntil;

    public bool Recording => _open && GameInputBlock.Ready;

    /// <summary>别的 Mod 快捷键（观看回放、打开编辑器）：不能和打开设置的快捷键是同一个（2026-12-14 验收：原来只查了按键框的键）。</summary>
    private static bool OtherHotkey(Settings s, string key) =>
        KeyBindings.Same(key, s.ReplayHotkey.Trim()) || KeyBindings.Same(key, s.EditorHotkey.Trim());

    public void Close() => _open = false;

    public void Draw(Ui ui, Settings s, string id)
    {
        // 4K、6K、8K 哪一套里的键都不能当快捷键（哪一关都可能用到）
        if (Recording && _recorder.Poll() is { } pressed)
        {
            if (pressed == KeyRecorder.Cancel)
            {
                _open = false;
            }
            else if (LaneKeys.Contains(s, pressed) || OtherHotkey(s, pressed))
            {
                _refused = pressed;
                _refusedLane = LaneKeys.Contains(s, pressed);
                _refusedUntil = Time.unscaledTime + 3f;
            }
            else
            {
                s.SettingsHotkey = pressed;
                _open = false;
            }
        }

        _open &= !s.SettingsHotkeyOff;
        var shown = KeyBindings.Display(s.SettingsHotkey);
        var capW = Mathf.Max(72, WindowSkin.Measure(shown, 18, WindowSkin.Face.Mono, true).x + 32);
        var sub = Time.unscaledTime < _refusedUntil
            ? _refusedLane ? Lang.T("{0} 已分给按键框，不能用作快捷键。", KeyBindings.Display(_refused)) : Lang.T("{0} 已用作快捷键，请换一个键。", KeyBindings.Display(_refused))
            : s.SettingsHotkeyOff ? Lang.T("已禁用，按下此键不再生效。")
            : _open && GameInputBlock.Ready ? Lang.T("请按下新的快捷键，Esc 取消。")
            : GameInputBlock.Ready ? Lang.T("点击键帽后直接按下新的快捷键，与其他 Mod 冲突时可关闭。")
            : null;
        var r = ui.Row("keyboard", Lang.T("打开 / 关闭设置窗口"), sub, Ui.HotkeyWidth(capW), 48, id: id);
        if (ui.Hotkey(id + "cap", r, shown, _open, ref s.SettingsHotkeyOff))
        {
            _open = !_open;
            _recorder.Arm();
            _keyboard.ShowPageOf(s.SettingsHotkey);
        }

        var row = ui.Take(46);
        var x = row.x + Ui.Pad;
        foreach (var preset in Presets)
        {
            var w = Mathf.Max(52, WindowSkin.Measure(preset, 14, WindowSkin.Face.Mono, true).x + 22);
            if (x + w > row.xMax - Ui.Pad)
            {
                break;
            }

            // 已经是观看回放、打开编辑器的快捷键的（常用里的 F7、F9）标成不可用，点了也不换
            var state = s.SettingsHotkeyOff || OtherHotkey(s, preset) ? KeyState.Blocked : KeyBindings.Same(preset, s.SettingsHotkey) ? KeyState.Selected : KeyState.Normal;
            if (ui.Keycap(id + preset, new Rect(x, row.y + 2, w, 38), preset, state) && state != KeyState.Blocked)
            {
                s.SettingsHotkey = preset;
                _open = false;
            }

            x += w + 8;
        }

        ui.Gap(8);
        if (!_open || GameInputBlock.Ready)
        {
            return;
        }

        var picked = _keyboard.Draw(ui, id + "kb", key =>
            KeyBindings.Same(key, s.SettingsHotkey) ? KeyState.Selected
            : LaneKeys.Contains(s, key) || OtherHotkey(s, key) ? KeyState.Blocked
            : KeyState.Normal);
        ui.Hint(Lang.T("灰色的键已分给按键框，不能用作快捷键。"));
        if (picked != null && !OtherHotkey(s, picked))
        {
            s.SettingsHotkey = picked;
        }
    }
}

/// <summary>
/// 4K、6K、8K 三套键位里所有按键框的键（快捷键不能用它们）：三套键位没变时不重拼。
/// 设置、观看回放、打开编辑器三行快捷键原来每帧用 LINQ 拼一遍（2026-12-14 验收）。
/// </summary>
internal static class LaneKeys
{
    private static readonly string?[] Labels = new string?[KeyLayout.Modes.Length];
    private static string[] _keys = Array.Empty<string>();

    public static string[] Of(Settings s)
    {
        var changed = false;
        for (var i = 0; i < KeyLayout.Modes.Length; i++)
        {
            var labels = s.KeyLabelsFor(KeyLayout.Modes[i]);
            if (!ReferenceEquals(labels, Labels[i]) && !string.Equals(labels, Labels[i], StringComparison.Ordinal))
            {
                Labels[i] = labels;
                changed = true;
            }
        }

        if (changed || _keys.Length == 0)
        {
            _keys = Array.ConvertAll(KeyLayout.Modes, k => KeyBindings.Split(s.KeyLabelsFor(k), k)).SelectMany(k => k).ToArray();
        }

        return _keys;
    }

    /// <summary>key 是某个按键框的键。</summary>
    public static bool Contains(Settings s, string key)
    {
        foreach (var k in Of(s))
        {
            if (KeyBindings.Same(k, key))
            {
                return true;
            }
        }

        return false;
    }
}
