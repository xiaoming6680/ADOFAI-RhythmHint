using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 设置窗口：分类标签页的框架（2026-12-14 外观升级：七类之间改在标题栏的标签页切换，原来顶上的「全部设置」和分类胶囊去掉，
/// 恢复本页默认值挪到页头右边）。整页能滚动：从「遇到问题」来时的一句建议、页头（大标题、说明、当前值），然后是这一类的卡片（各类见 SettingsWindow.Pages.cs 等）。
/// 卡片两列并排、底边对齐；不常调的收进底部的「更多设置」，标题行写着当前值，不展开也看得到。版式沿用 2.0.0（2026-12-14 用户：详细的设置页尽量按现在的排版来）。
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly HashSet<Category> _moreOpen = new(); // 「更多设置」展开了的几类
    private bool _confirmReset;  // 「恢复本页默认值」点了一次、等确认
    private float _confirmUntil;

    private static string Ms(float v) => Mathf.RoundToInt(v).ToString(CultureInfo.InvariantCulture) + " ms";

    private static string Times(float v) => "×" + v.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Percent(float v) => Mathf.RoundToInt(v * 100).ToString(CultureInfo.InvariantCulture) + "%";

    private static string Signed(int ms) => (ms > 0 ? "+" : string.Empty) + ms.ToString(CultureInfo.InvariantCulture) + " ms";

    private void Detail(Settings s, Overlay overlay, Rect body)
    {
        _keyPicker.LevelKeys = overlay.LevelKeys;
        _ui.Hue = Info(_category).Color;

        // 换页：页头先淡入，下面的每组设置一组一组错开出现、顺着标签页的方向滑进来（2026-12-14 用户：往上弹出、从上往下揭开都难看）
        var appear = Motion.Progress("page:in", PageTime);
        var saved = Alpha;
        Alpha *= PageOpacity(appear);
        _ui.BeginStagger(appear, _flyCategory.HasValue ? 1 : _slideDir);
        var (scope, scrollId) = DetailName(_category);
        _ui.Scope = scope;
        // 左右边距 40：一组设置不画卡片以后行的文字缩进 Ui.Pad，滚动区少留这么多，行的文字、组标题和页头大标题左对齐
        _ui.BeginScroll(scrollId, PageArea(body, appear), 40 - Ui.Pad, 10, _pageChanged);
        _pageChanged = false;
        var contentTop = _ui.Y;
        if (_tip != null)
        {
            TipBar(_tip);
        }

        Hero(s, overlay);
        _ui.Feedback(overlay.Feedback, "reset:" + _category, 0);
        switch (_category)
        {
            case Category.Keys:
                KeysPage(s);
                break;
            case Category.Rules:
                RulesPage(s, overlay);
                break;
            case Category.Custom:
                CustomPage(s, overlay);
                break;
            case Category.Replay:
                ReplayPage(s, overlay, body.height - 10 - (_ui.Y - contentTop) - (40 - Ui.Pad));
                break;
            case Category.Calib:
                CalibPage(s);
                break;
            case Category.General:
                GeneralPage(s, overlay);
                break;
            default:
                LookPage(s);
                break;
        }

        _ui.Point = OverlayPart.None;
        _ui.EndScroll(40 - Ui.Pad); // 滚到底时下面的留白和左右边距一样（2026-12-14 用户：原来卡片间距加 28，和左右不一致）
        if (_scrollPending && _ui.FlashContentY is { } y)
        {
            _ui.ScrollTo(scrollId, y - 150); // 要闪的那一行停在可见区上部，上面留一点看得到它属于哪张卡片
            // 「更多设置」里的行：刚跳过来时还在展开，内容没那么高，目标会被截在当时的底部，所以展开完之前每次都重新定
            // （2026-12-16 截图核对：跳到面板底色不透明度时停在半路，那一行在屏幕外）。滚了滚轮就不再跟
            _scrollPending = Time.unscaledTime < _ui.FlashUntil - 1.6f && Event.current.type != EventType.ScrollWheel;
        }

        _ui.Scope = string.Empty;
        _ui.EndStagger();
        Alpha = saved;
    }

    /// <summary>这一类的「恢复本页默认值」做什么；没有可恢复的为 null。</summary>
    private Action? ResetAction(Settings s) => _category switch
    {
        Category.Look => s.ResetDisplay,
        Category.Keys => () => ResetKeysPage(s),
        Category.Rules => () => { _keyPicker.Close(); s.ResetFingering(); }
        ,
        Category.Replay => s.ResetReplay,
        Category.Calib => s.ResetPreview,
        Category.General => s.ResetGeneral,
        _ => null,
    };

    /// <summary>按键这一类恢复默认值：键位和快捷键回到默认，正在录的键一起停下。</summary>
    private void ResetKeysPage(Settings s)
    {
        s.ResetKeys();
        _keyPicker.Close();
        _hotkeyPicker.Close();
    }

    /// <summary>
    /// 恢复本页默认值：点一次变成红色的确认按钮（底下一道 3 秒倒计时条），3 秒内再点才恢复，免得误点把调好的设置清掉。
    /// </summary>
    private void ResetButton(Overlay overlay, Rect room, Action reset)
    {
        var confirming = _confirmReset && Time.unscaledTime < _confirmUntil;
        var label = confirming ? Lang.T("再次点击确认恢复") : Lang.T("恢复本页默认值");
        var icon = confirming ? "alert" : "reset";
        var bw = Ui.ButtonWidth(label, icon);
        var button = new Rect(room.xMax - bw, room.y, bw, room.height);
        if (_ui.Button("reset", button, label, icon, confirming ? ButtonKind.Danger : ButtonKind.Ghost))
        {
            if (confirming)
            {
                reset();
                _confirmReset = false;
                overlay.Feedback.Show("reset:" + _category, Lang.M("已恢复本页默认值。"), false, Time.unscaledTime);
            }
            else
            {
                _confirmReset = true;
                _confirmUntil = Time.unscaledTime + 3f;
            }
        }

        if (confirming)
        {
            var left = Mathf.Clamp01((_confirmUntil - Time.unscaledTime) / 3f);
            Fill(new Rect(button.x + 8, button.yMax - 4, (button.width - 16) * left, 2), new Color(1f, 0.48f, 0.48f), 1);
        }
    }

    /// <summary>左右各缩进 Ui.Pad：和一组设置里行的文字对齐。</summary>
    private static Rect Inset(Rect r) => new(r.x + Ui.Pad, r.y, r.width - (Ui.Pad * 2), r.height);

    /// <summary>从「遇到问题」跳过来时顶上的一句建议：浅色底、左边一道主色竖条、灯泡图标。</summary>
    private void TipBar(string tip)
    {
        var w = _ui.Width - 60 - (Ui.Pad * 2);
        var h = Mathf.Max(44, WrappedHeight(tip, 14, w) + 22);
        var r = Inset(_ui.Take(h));
        Fill(r, With(_ui.Hue, 0.12f), 10);
        Fill(new Rect(r.x, r.y, 3, r.height), _ui.Hue, new Vector4(10, 0, 0, 10));
        Icon(new Vector2(r.x + 24, r.y + 22), 17, "bulb", _ui.HueLight);
        Label(new Rect(r.x + 44, r.y + 11, w, h - 22), tip, 14, Text, wrap: true, anchor: TextAnchor.UpperLeft);
        _ui.Gap(14);
    }

    /// <summary>
    /// 页头（2026-12-14 外观升级）：40 号大标题（从总览分区标题飞过来时先不画，等它落到位），试验性的带标签；下面一句说明和当前值；
    /// 右上角恢复本页默认值（原来在顶栏），排键页多一个重新排键、回放页多一个打开回放文件夹。
    /// </summary>
    private void Hero(Settings s, Overlay overlay)
    {
        var (_, title, sub, _) = Info(_category);
        var r = Inset(_ui.Take(104));
        // 同一条中心线，常用操作靠最右边，恢复默认值放在它左边；二次确认变宽时不推走常用按钮。
        var right = r.xMax;
        var actions = new Rect(r.x, r.y + 14, r.width, 36);
        if (_category == Category.Rules)
        {
            var rebuild = Lang.T("重新排键");
            var rebuildW = Ui.ButtonWidth(rebuild, "refresh");
            var button = new Rect(right - rebuildW, actions.y, rebuildW, actions.height);
            right = button.x - 10;
            _ui.Mark("rebuild", button); // 搜索「重新排键」跳过来时闪这里
            if (_ui.Button("rebuild", button, rebuild, "refresh"))
            {
                overlay.RequestRebuild();
            }
        }
        else if (_category == Category.Replay)
        {
            var open = Lang.T("打开回放文件夹");
            var w = Ui.ButtonWidth(open, "folder");
            var folder = new Rect(right - w, actions.y, w, actions.height);
            right = folder.x - 10;
            _ui.Mark("replayfolder", folder);
            if (_ui.Button("openReplays", folder, open, "folder"))
            {
                ReplayRecorder.OpenFolder();
            }
        }

        var reset = ResetAction(s);
        if (reset != null)
        {
            actions.xMax = right;
            ResetButton(overlay, actions, reset);
        }

        var titleRect = new Rect(r.x, r.y + 4, Mathf.Max(80, Measure(title, 40, Face.Display, true).x + 8), 56);
        // 分类间直切也让字跟着方向走，回放标记与文字一起移动。
        var saved = Alpha;
        if (!Motion.Reduced && _slideDir != 0)
        {
            Alpha = _open;
            var t = Motion.SpringEase(Motion.Progress("page:in", Motion.TitleFly.Duration), Motion.TitleFly);
            titleRect.x += _slideDir * 10 * (1 - t);
            titleRect.y -= 24 * t * (1 - t);
        }

        PageTitle(_category, titleRect, title, 1);

        var neighbors = TitleNeighborOpacity;
        Alpha *= neighbors;
        if (_category == Category.Replay)
        {
            Ui.Tag(new Vector2(titleRect.xMax + 8, titleRect.center.y - 10), Lang.T("试验性"), Warn);
        }

        Alpha = saved * neighbors;

        // 说明一行和右边的当前值
        var chips = HeroChips(s, overlay);
        var chipsW = chips.Length > 0 ? -8f : 0f;
        foreach (var chip in chips)
        {
            chipsW += Ui.ChipWidth(chip) + 8;
        }

        var live = _category is Category.Look or Category.Keys or Category.Rules or Category.Calib;
        var line = live ? Lang.T("修改即时生效，可在后方的提示画面中查看效果。") : sub;
        var lineW = r.width - chipsW - 34;
        Icon(new Vector2(r.x + 8, r.y + 80), 14, live ? "check" : "info", live ? Ok : Text3);
        Label(new Rect(r.x + 22, r.y + 68, lineW, 24), Ellipsize(line, 14, lineW), 14, live ? Mix(Ok, Text2, 0.35f) : Text2);
        var x = r.xMax - chipsW;
        foreach (var chip in chips)
        {
            x += Ui.Chip(new Vector2(x, r.y + 68), chip) + 8;
        }

        Alpha = saved;
        _ui.Gap(16);
    }

    /// <summary>矮标题右边的当前值。</summary>
    private string[] HeroChips(Settings s, Overlay overlay) => _category switch
    {
        Category.Look => new[] { NoteStyleName(s), LanesSideName(s), Times(s.LaneSpeed) },
        Category.Keys => new[] { s.AutoKeyCount ? Lang.T("自动") : s.KeyCount + "K" }, // 不写快捷键（2026-12-14 用户：界面上尽量不要显示快捷键）
        Category.Rules => new[] { s.LeftHanded ? Lang.T("左手") : Lang.T("右手"), s.UsesResetWindow ? Ms(s.ActiveResetWindowMs) : string.Empty, AccentTag(s) }
            .Where(c => c.Length > 0).ToArray(),
        Category.Calib => new[] { Signed(s.VisualOffsetMs) },
        Category.Replay => new[] { ReplayCount() },
        Category.General => new[] { LanguageName(s), Main.Mod.Info.Version },
        _ => Array.Empty<string>(),
    };

    /// <summary>
    /// 「更多设置 · N 项」：不常调的收在每一类底部，标题行写着当前值；从搜索、遇到问题跳到里面的某一项时自动展开。
    /// </summary>
    private void More(string summary, string[] ids, Action items)
    {
        var open = _moreOpen.Contains(_category);
        if (!open && _ui.Flashing(ids))
        {
            open = true;
            _moreOpen.Add(_category);
        }

        // 整个是一张圆角卡片：标题行和展开的内容在同一张卡片里（2026-12-14 用户：把展开去掉，整个换成纯圆角卡片）
        BeginFoldCard("more");
        var now = FoldHeader("more", Lang.T("更多设置"), Lang.T("{0} 项", ids.Length), summary, open);
        if (now != open)
        {
            if (now)
            {
                _moreOpen.Add(_category);
            }
            else
            {
                _moreOpen.Remove(_category);
            }
        }

        if (_ui.BeginFold("more", now))
        {
            items();
            _ui.Gap(6);
        }

        _ui.EndFold();
        _ui.EndCard();
    }

    /// <summary>可展开的一张圆角卡片（「更多设置」「回放设置」）：比普通的一组设置略亮的底、细边，和 <see cref="Ui.EndCard"/> 配对。</summary>
    private void BeginFoldCard(string id) =>
        _ui.BeginCard(id, fill: With(Color.white, 0.045f), border: With(Color.white, 0.075f));

    /// <summary>
    /// 可展开卡片的标题行底：悬停时整行亮一点、按下再亮一点（字和图标不挪位置，免得按整像素落位一顿一顿）；
    /// 收起时四个角都圆，展开时只有上面两个角圆、下面接着展开的内容，再画一道细线分开。head 从卡片上沿算起。
    /// </summary>
    private void FoldHeadBack(Rect head, float hover, bool pressed, bool open)
    {
        var r = Ui.CardRadius;
        var bottom = open ? 0 : r;
        var a = (0.035f * hover) + (pressed ? 0.04f : 0);
        if (a > 0.002f)
        {
            Fill(head, With(Color.white, a), new Vector4(r, r, bottom, bottom));
        }

        if (open)
        {
            Fill(new Rect(head.x + Ui.Pad, head.yMax - 1, head.width - (Ui.Pad * 2), 1), With(Color.white, 0.06f));
        }
    }

    /// <summary>
    /// 可展开卡片的标题行（2026-12-14 用户：「更多设置」不显眼，玩家看不出能点；同一天又说把「展开」按钮去掉，整个换成纯圆角卡片）：
    /// 左边一个这一类颜色的图标圆片、名字、几项的小标签、灰色的一句摘要（写当前值），最右边一个不带底框的小箭头（<see cref="FoldChevron"/>）；
    /// 点整行任何地方都展开或收起，返回新的状态。
    /// </summary>
    private bool FoldHeader(string id, string title, string count, string summary, bool open)
    {
        var row = _ui.Take(52);
        var head = new Rect(row.x, row.y - 4, row.width, 58); // 从卡片上沿算起（BeginCard 在卡片顶上留了 4）
        if (_ui.Click(head, out var pressed))
        {
            open = !open;
        }

        var hover = _ui.Hover(id, head);
        var hue = _ui.Hue;
        FoldHeadBack(head, hover, pressed, open);

        var chip = new Vector2(head.x + Ui.Pad + 14, head.center.y);
        Circle(chip, 14, With(hue, 0.14f + (0.08f * hover)));
        Icon(chip, 16, "sliders", hue);

        var x = head.x + Ui.Pad + 38;
        var tw = Measure(title, 14, Face.Body, true).x;
        Label(new Rect(x, head.y, tw + 4, head.height), title, 14, Text, bold: true);
        x += tw + 10;
        var cw = Measure(count, 11, Face.Body, true).x + 14;
        var badge = new Rect(x, head.center.y - 10, cw, 20);
        Fill(badge, With(hue, 0.16f), 10);
        Label(badge, count, 11, Mix(hue, Color.white, 0.35f), bold: true, anchor: TextAnchor.MiddleCenter);
        x = badge.xMax + 12;
        var right = FoldChevron(id, head, hover, open) - 14;
        Label(new Rect(x, head.y, right - x, head.height), Ellipsize(summary, 12, Mathf.Max(0, right - x)), 12, Mix(Text3, Text2, hover));
        return open;
    }

    private readonly Dictionary<(Category, string), string> _chevronKeys = new();

    /// <summary>
    /// 可展开卡片标题行最右边的小箭头（2026-12-14 用户：去掉的是「展开」按钮，箭头要留着）：只是图标、不带底框，
    /// 收起时朝下，展开时转 180°，和卡片高度用同一个时长（0.26 秒）。返回箭头左边缘，摘要排到它前面为止。
    /// </summary>
    private float FoldChevron(string id, Rect head, float hover, bool open)
    {
        if (!_chevronKeys.TryGetValue((_category, id), out var key))
        {
            key = "fold:chev:" + _category + ":" + id; // 缓存起来，免得每个界面事件都拼一次
            _chevronKeys[(_category, id)] = key;
        }

        var turn = Motion.Animate(key, open ? 180 : 0, Motion.Disclosure);
        var center = new Vector2(head.xMax - Ui.Pad - 8, head.center.y);
        Icon(center, 16, "chev", Mix(Text3, Text, hover), turn);
        return center.x - 8;
    }

    /// <summary>
    /// 一排等宽等高的选项卡片（音符样式、排法、向导的各种选择），卡片里可带一张小图。返回被点的下标，没点为 -1。
    /// id 同时是这一排在搜索、遇到问题里的名字（闪烁、悬停时描出后方部件）。
    /// </summary>
    private int Options(string id, (string Title, string? Tag, string Desc, Action<Rect>? Art, bool Selected)[] items, float artHeight,
        float inset = Ui.Pad, int perRow = 0)
    {
        const float gap = 12;
        var n = perRow > 0 ? perRow : items.Length;
        var w = (_ui.Width - (inset * 2) - (gap * (n - 1))) / n;
        var h = 0f;
        foreach (var item in items)
        {
            h = Mathf.Max(h, Ui.OptionHeight(w, item.Desc, artHeight));
        }

        var clicked = -1;
        var top = _ui.Y;
        for (var i = 0; i < items.Length; i += n)
        {
            var row = _ui.Take(h + 8);
            for (var k = 0; k < n && i + k < items.Length; k++)
            {
                var o = items[i + k];
                var r = new Rect(row.x + inset + (k * (w + gap)), row.y + 4, w, h);
                var tagColor = o.Tag == Lang.T("试验性") ? Warn : _ui.HueLight;
                if (_ui.Option(id + (i + k), r, o.Selected, o.Title, o.Tag, tagColor, o.Desc, artHeight, o.Art))
                {
                    clicked = i + k;
                }
            }
        }

        _ui.Mark(id, new Rect(_ui.X, top, _ui.Width, _ui.Y - top));
        return clicked;
    }

    private static string NoteStyleName(Settings s) => s.ArrowNotes ? Lang.T("箭头") : s.BallNotes ? Lang.T("圆形") : Lang.T("横条");

    private static string LanesSideName(Settings s) => s.LanesInCenter ? Lang.T("中间") : s.LanesOnRight ? Lang.T("右边") : Lang.T("左边");

    private static string LanguageName(Settings s)
    {
        foreach (var language in Languages.All)
        {
            if (language.Code == s.Language)
            {
                return language.Name;
            }
        }

        return Lang.T("跟随游戏");
    }
}
