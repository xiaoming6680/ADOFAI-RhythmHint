using System;
using System.Collections.Generic;
using System.Globalization;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 设置窗口的总览和搜索（2026-12-14 外观升级，用户看过示意页第二版后定：总览 + 顶栏标签页）：
/// 标题栏里的搜索框（能搜设置的名字、常见说法和遇到的问题）、「遇到问题？」一行、可搜索的设置目录和问题表；总览页本身见 SettingsWindow.Overview.cs。
/// 搜索框里有字时，不论在哪个标签页，下面都换成搜索结果：开关能直接改，其余点「前往」跳到那一行并闪一下。
/// </summary>
internal sealed partial class SettingsWindow
{
    private const string SearchName = "rh-search";

    private string _query = string.Empty;
    private bool _searchFocused;
    private bool _focusSearch; // Ctrl+F：下一次画搜索框时把焦点放进去

    /// <summary>一项可搜索的设置：id 和详情页里那一行的 id 一样（跳过去闪它）；开关类的带读写，结果里直接改。</summary>
    private readonly record struct Entry(string Id, Category Cat, string Title, string Keys,
        Func<Settings, bool>? Get = null, Action<Settings, bool>? Set = null, Func<Settings, string>? Value = null);

    /// <summary>一个常见问题：去哪一类、顶上写什么建议、闪哪几行。</summary>
    private readonly record struct Problem(string Title, string Keys, Category Cat, string Tip, string[] Flash);

    /// <summary>搜索框里有字：下面显示搜索结果（不论原来在哪个标签页）。</summary>
    private bool Searching => _query.Trim().Length > 0;

    /// <summary>总览标签页，或者搜索结果（搜索框里有字时）。</summary>
    private void Home(Settings s, Overlay overlay, Rect body)
    {
        _ui.Hue = Accent;
        // 换页同详情页：一块一块错开出现
        var appear = Motion.Progress("page:in", PageTime);
        var saved = Alpha;
        Alpha *= PageOpacity(appear);
        _ui.BeginStagger(appear, _flyCategory.HasValue ? -1 : _slideDir);
        _ui.Scope = "home:";
        _ui.BeginScroll(Searching ? "search" : "home", PageArea(body, appear), 40, 14, _pageChanged);
        _pageChanged = false;
        var top = _ui.Y;
        SettingsNoticeCard();
        if (Searching)
        {
            SearchResults(s);
        }
        else
        {
            Overview(s, overlay, body.height, top);
        }

        _ui.EndScroll(HomeBottom);
        _ui.Scope = string.Empty;
        _ui.EndStagger();
        Alpha = saved;
    }

    /// <summary>搜索结果里快捷键这一项的当前值；禁用了写关闭。</summary>
    private static string HotkeyValue(string active) => active.Length > 0 ? KeyBindings.Display(active) : Lang.T("关闭");

    /// <summary>Ctrl+F 跳到首页的搜索框；搜索框里按 Esc 先清空，再按一次离开搜索框。</summary>
    private void SearchKeys()
    {
        var e = Event.current;
        if (e.type != EventType.KeyDown || !Visible || _wizard >= 0)
        {
            return;
        }

        if (e.keyCode == KeyCode.F && (e.control || e.command) && GameInputBlock.Ready)
        {
            _focusSearch = true;
            e.Use();
        }
        else if (e.keyCode == KeyCode.Escape && _searchFocused)
        {
            if (_query.Length > 0)
            {
                _query = string.Empty;
            }
            else
            {
                GUIUtility.keyboardControl = 0;
            }

            e.Use();
        }
    }

    /// <summary>总览、搜索结果最下面的留白：和左右边距一样是 40（2026-12-14 用户：底部留白要和左右一致；原来 28）。</summary>
    private const float HomeBottom = 40;

    /// <summary>顶栏搜索框。获得焦点时描边和外圈变成主色，返回左边界。</summary>
    private float SearchField(Rect r)
    {
        var hover = _ui.Hover("search", r);
        var focus = Motion.Animate("search:focus", _searchFocused ? 1 : 0, Motion.Feedback);
        if (focus > 0.01f)
        {
            Stroke(new Rect(r.x - 4, r.y - 4, r.width + 8, r.height + 8), With(_ui.Hue, 0.14f * focus), 4, 16);
        }

        Fill(r, With(Color.white, 0.05f + (0.02f * Mathf.Max(hover * 0.5f, focus))), 12);
        Stroke(r, Mix(With(Color.white, 0.07f), With(_ui.Hue, 0.9f), focus), 1 + (0.5f * focus), 12);
        Icon(new Vector2(r.x + 20, r.center.y), 17, "search", Mix(Text3, _ui.HueLight, focus));
        // 清空按钮一直占着控件编号（没字时不画、点了也不做什么）：原来打出第一个字后按钮才出现，排在输入框前面，
        // 输入框的编号跟着变、键盘焦点跳走，后面打的字丢了（2026-12-09 用户实测缺字）
        var clear = new Rect(r.xMax - 8 - 26, r.center.y - 13, 26, 26);
        var field = new Rect(r.x + 38, r.y + 6, clear.x - 4 - (r.x + 38), r.height - 12);
        // 快捷键 Ctrl F 原来写在框的右边（照示意页），2026-12-14 用户：界面上尽量不要显示快捷键。没在打字时悬停半秒后提示
        if (!_searchFocused)
        {
            _ui.KeyTip("search", r, "Ctrl F");
        }

        if (_ui.Click(clear) && _query.Length > 0)
        {
            _query = string.Empty;
        }

        if (_query.Length > 0)
        {
            Icon(clear.center, 14, "close", Mix(Text3, Text, _ui.Hover("clear", clear)));
        }
        else if (Input.compositionString.Length == 0)
        {
            // 输入法正在拼字时（拼音还没上屏）不画提示文字，免得两行字叠在一起
            // 空框没有清空图标，提示文字可以用满右侧空间。输入框本身仍为清空按钮留位。
            var hint = new Rect(field.x, field.y, r.xMax - 10 - field.x, field.height);
            FitLabel(hint, Lang.T("搜索设置或问题"), 14, Text3);
        }

        if (_focusSearch && _ui.Interactive)
        {
            GUI.FocusControl(SearchName);
            if (Event.current.type == EventType.Repaint)
            {
                _focusSearch = false;
            }
        }

        var before = _query;
        _query = _ui.TextField(SearchName, field, _query, 14, out _searchFocused);
        _query = TextLimit.Clip(_query, 60);

        if ((before.Trim().Length > 0) != (_query.Trim().Length > 0))
        {
            // 开始搜索或清空：切换内容，同时结束上一页的标题动画
            _flyCategory = null;
            _slideDir = 0;
            _pageChanged = true;
            Motion.Restart("page:in");
        }

        if (_ui.Click(r) && !_searchFocused)
        {
            _focusSearch = true;
        }

        return r.x;
    }

    // ---------- 遇到问题 ----------

    // 搜索表、问题表按界面语言缓存（2026-12-14 用户：打开设置窗口待一会儿后卡一下）：原来每个界面事件都整张新建一遍，
    // 总览七个分区还各数一次「全部 N 项」，每帧几十 KB 垃圾，攒多了垃圾回收一次停几百毫秒
    private static string? _tablesLanguage;
    private static Entry[]? _catalog;
    private static Problem[]? _problems;
    private static readonly Dictionary<Category, int> CatalogCounts = new();
    private static readonly Dictionary<Category, string> CatalogAllTexts = new();

    /// <summary>界面语言变了（或第一次用）时重建搜索表、问题表和每一类的条数。</summary>
    private static void EnsureTables()
    {
        if (_catalog != null && _problems != null && string.Equals(_tablesLanguage, Lang.Current, StringComparison.Ordinal))
        {
            return;
        }

        _tablesLanguage = Lang.Current;
        _catalog = BuildCatalog();
        _problems = BuildProblems();
        CatalogCounts.Clear();
        CatalogAllTexts.Clear();
        foreach (var e in _catalog)
        {
            CatalogCounts[e.Cat] = CatalogCounts.TryGetValue(e.Cat, out var n) ? n + 1 : 1;
        }
    }

    private static Problem[] Problems()
    {
        EnsureTables();
        return _problems!;
    }

    /// <summary>这一类在搜索表里有几项（总览分区标题右边的「全部 N 项」）。</summary>
    private static int CatalogCount(Category c)
    {
        EnsureTables();
        return CatalogCounts.TryGetValue(c, out var n) ? n : 0;
    }

    /// <summary>「全部 N 项」（按语言缓存）。</summary>
    private static string CatalogAllText(Category c)
    {
        var n = CatalogCount(c);
        if (!CatalogAllTexts.TryGetValue(c, out var text))
        {
            text = Lang.T("全部 {0} 项", n);
            CatalogAllTexts[c] = text;
        }

        return text;
    }

    /// <summary>跳到这个问题要调的设置。按拍分手没有换手间隔：改说明，跳到选排法。</summary>
    private void OpenProblem(Problem p)
    {
        if (!Main.Settings.UsesResetWindow && Array.IndexOf(p.Flash, "reset") >= 0)
        {
            Open(p.Cat, Lang.T("按拍分手不使用换手间隔，可改选其他排法。"), "plan");
            return;
        }

        Open(p.Cat, p.Tip, p.Flash);
    }

    private static Problem[] BuildProblems() => new[]
    {
        new Problem(Lang.T("音符太快看不清"), Lang.T("快 看不清 太快 速度 流速"), Category.Look,
            Lang.T("可调低下落速度；面板偏小时，同时调大面板缩放。"), new[] { "speed", "notewidth", "notethick", "scale" }),
        new Problem(Lang.T("底力不足，连打跟不上"), Lang.T("底力 地力 体力 耐力 手速 连打 跟不上 单点 换手 交替 纵连 爆发"), Category.Rules,
            Lang.T("底力不足时调高换手间隔，更多音符将改为左右手交替。"), new[] { "reset" }),
        new Problem(Lang.T("面板挡住画面"), Lang.T("挡住 遮挡 透明 位置 画面"), Category.Look,
            Lang.T("可把面板移到另一侧、开启自适应游戏画幅，或降低面板底色不透明度。"), new[] { "pos", "lanelayer", "shrink", "panelop", "dividerop" }),
        new Problem(Lang.T("画面与音乐对不上"), Lang.T("对不上 延迟 偏移 不同步 早 晚"), Category.Calib,
            Lang.T("对照演示的节拍调整画面偏移：音符偏晚时调高，偏早时调低。"), new[] { "offset" }),
        new Problem(Lang.T("键位不顺手"), Lang.T("键位 按键 换键 键盘"), Category.Keys,
            Lang.T("可选择使用的键数，并点击按键框录入自己的按键。"), new[] { "keycaps", "keyn" }),
        new Problem(Lang.T("查看刚才的失误"), Lang.T("出错 失误 死亡 回放 重看"), Category.Replay,
            Lang.T("死亡或通关后按观看回放的快捷键，可在游戏中重看刚才这一局，死亡后从死亡前 10 秒开始；回放库按关卡列出已保存的每一局，并可连续观看同一次游玩的各次尝试。"), new[] { "replaylib", "watchlast" }),
        new Problem(Lang.T("提示没有出现"), Lang.T("不显示 没有出现 消失 失效 报错"), Category.General,
            Lang.T("运行状态中列出 Mod 当前的状态与原因。"), new[] { "status" }),
    };

    /// <summary>
    /// 「遇到问题？」和一排问题胶囊，只占一行（2026-12-13 用户：不要换行）：放不下时依次收紧间距、缩小字号；
    /// 最小的一档还放不下时，只放得下的几条完整显示，末尾一颗「其余 N 项」，点一下翻到下一组（翻到最后回到开头）。
    /// 原来按比例压窄每一条，英、日、韩文都截成「Notes are too f...」几个字母，看不懂（2026-12-14 截图验收）。
    /// </summary>
    private void ProblemRow()
    {
        var label = Lang.T("遇到问题？");
        var lw = Measure(label, 14, Face.Body, true).x;
        var problems = Problems();
        // 灯泡图标占 22，标题后面留 20 再放胶囊（原来没算图标，第一个胶囊压到标题上，2026-12-09 用户截图）
        var left = _ui.X + 22 + lw + 20;
        var room = _ui.X + _ui.Width - left;
        if (_problemWidths.Length < problems.Length)
        {
            _problemWidths = new float[problems.Length];
        }

        var widths = _problemWidths;
        (int Size, float Pad, float Gap) fit = (12, 26, 5);
        foreach (var option in ProblemFits)
        {
            fit = option;
            if (Total(option) <= room)
            {
                break;
            }
        }

        // 从第 _problemStart 条起，放得下几条完整的；放不下全部时留出「其余 N 项」的位置
        var all = Total(fit) <= room;
        if (all)
        {
            _problemStart = 0;
        }

        var start = Mathf.Clamp(_problemStart, 0, problems.Length - 1);
        var count = problems.Length;
        var more = string.Empty;
        var moreW = 0f;
        if (!all)
        {
            more = Lang.T("其余 {0} 项", problems.Length);
            moreW = Measure(more, fit.Size, Face.Body, true).x + 24;
            var used = 0f;
            count = 0;
            for (var i = start; i < problems.Length; i++)
            {
                var next = used + (count > 0 ? fit.Gap : 0) + widths[i];
                if (next + fit.Gap + moreW > room && count > 0)
                {
                    break;
                }

                used = next;
                count++;
            }

            more = Lang.T("其余 {0} 项", problems.Length - count);
        }

        var lead = fit.Pad - 10; // 文字左边：圆点和它两边的空
        var row = _ui.Take(34);
        Icon(new Vector2(row.x + 8, row.y + 17), 16, "bulb", Warn);
        Label(new Rect(row.x + 22, row.y, lw, 34), label, 14, Text2);
        var x = left;
        for (var i = start; i < start + count; i++)
        {
            var p = problems[i];
            var r = new Rect(x, row.y, Mathf.Min(widths[i], left + room - x), 34);
            x += r.width + fit.Gap;
            var color = Info(p.Cat).Color;
            if (_ui.Click(r))
            {
                OpenProblem(p);
            }

            var hover = _ui.Hover(ProblemKeys[i % ProblemKeys.Length], r);
            // 2026-12-14 外观升级：不画胶囊底和边框（照手序编辑器示意页 v2 的图例），悬停时才出一层底色
            Fill(r, With(Color.white, 0.06f * hover), 10);
            Circle(new Vector2(r.x + lead - 10, r.center.y), 3.5f, color);
            var textW = r.width - lead - 6;
            Label(new Rect(r.x + lead, r.y, textW, r.height), Ellipsize(p.Title, fit.Size, textW), fit.Size, Mix(Text3, Text, hover));
        }

        if (!all)
        {
            var m = new Rect(x, row.y, moreW, 34);
            var hover = _ui.Hover("problemMore", m);
            Fill(m, With(Color.white, 0.04f + (0.05f * hover)), 10);
            Label(m, more, fit.Size, Mix(Text2, Text, hover), bold: true, anchor: TextAnchor.MiddleCenter);
            if (_ui.Click(m))
            {
                _problemStart = start + count >= problems.Length ? 0 : start + count;
            }
        }

        _ui.Gap(20);

        float Total((int Size, float Pad, float Gap) option)
        {
            var sum = option.Gap * (problems.Length - 1);
            for (var i = 0; i < problems.Length; i++)
            {
                widths[i] = Measure(problems[i].Title, option.Size).x + option.Pad;
                sum += widths[i];
            }

            return sum;
        }
    }

    private static readonly (int Size, float Pad, float Gap)[] ProblemFits = { (13, 34, 8), (13, 30, 6), (12, 30, 6), (12, 26, 5) };
    private static readonly string[] ProblemKeys = { "problem0", "problem1", "problem2", "problem3", "problem4", "problem5", "problem6", "problem7", "problem8", "problem9" };
    private float[] _problemWidths = new float[8];
    private int _problemStart; // 「遇到问题？」这一排放不下时，从第几条显示起

    /// <summary>拼板里的开关胶囊：图标、名字、右边亮着 / 灭着的圆点。返回有没有被点。</summary>
    private bool TileToggle(string id, Rect r, string icon, string label, bool on)
    {
        var clicked = _ui.Click(r);
        var hover = _ui.Hover(id, r);
        var t = Motion.Animate("tt:" + id, on ? 1 : 0, Motion.Feedback);
        // 2026-12-14 外观升级：开着的胶囊底色染上这一类的颜色、描一道主色细边，圆点带光
        Fill(r, Mix(With(Color.white, 0.05f + (0.03f * hover)), With(_ui.Hue, 0.16f), t), 12);
        Stroke(r, With(_ui.Hue, 0.45f * t), 1, 12);
        Icon(new Vector2(r.x + 18, r.center.y), 15, icon, Mix(Text3, _ui.HueLight, t));
        FitLabel(new Rect(r.x + 32, r.y, r.width - 54, r.height), label, 13, Mix(Text3, Text, t));
        var dot = new Vector2(r.xMax - 16, r.center.y);
        if (t > 0.01f)
        {
            Glow(new Rect(dot.x - 12, dot.y - 12, 24, 24), With(_ui.Hue, 0.6f * t));
        }

        Circle(dot, 4, Mix(With(Color.white, 0.2f), _ui.Hue, t));
        return clicked;
    }

    /// <summary>拼板里一行：左边小字名字，右边控件区。返回控件区。</summary>
    private static Rect TileRow(Rect r, float y, float h, string label, float controlW)
    {
        FitLabel(new Rect(r.x, y, r.width - controlW - 8, h), label, 13, Text2);
        return new Rect(r.xMax - controlW, y, controlW, h);
    }

    // ---------- 搜索 ----------

    private static Entry[] Catalog()
    {
        EnsureTables();
        return _catalog!;
    }

    /// <summary>可搜索的设置。名字和详情页里一样，Keys 是常见的别的说法（空格隔开）。</summary>
    private static Entry[] BuildCatalog() => new[]
    {
        new Entry("lanes", Category.Look, Lang.T("显示下落面板"), Lang.T("面板 轨道 下落 隐藏"), s => s.ShowLanes, (s, v) => s.ShowLanes = v),
        new Entry("pos", Category.Look, Lang.T("面板位置"), Lang.T("左边 右边 中间 位置 挡住"), Value: LanesSideName),
        new Entry("lanelayer", Category.Look, Lang.T("下落渲染"), Lang.T("前景 叠加 轨道 后置 混合 描边 遮挡 图层"),
            Value: s => s.LaneRenderMode switch
            {
                LaneLayers.Behind => Lang.T("轨道后置"),
                LaneLayers.Hybrid => Lang.T("混合渲染"),
                _ => Lang.T("前景叠加"),
            }),
        new Entry("dir", Category.Look, Lang.T("音符方向"), Lang.T("上落 下落 方向 反向 判定线在上 从下往上 从上往下 倒过来"),
            Value: s => s.NotesUpward ? Lang.T("从下往上") : Lang.T("从上往下")),
        new Entry("style", Category.Look, Lang.T("音符样式"), Lang.T("横条 圆形 箭头 皮肤 外观"), Value: NoteStyleName),
        new Entry("speed", Category.Look, Lang.T("下落速度"), Lang.T("速度 流速 快 慢 看不清"), Value: s => Times(s.LaneSpeed)),
        new Entry("judgeline", Category.Look, Lang.T("判定线位置"), Lang.T("判定线 判定 位置 高度 上移 太低 按键框 接收器"), Value: s => Percent(s.JudgeLineRaise)),
        new Entry("judg", Category.Look, Lang.T("判定提示"), Lang.T("判定 完美 早 晚 准度"), s => s.ShowJudgments, (s, v) => s.ShowJudgments = v),
        new Entry("perfect", Category.Look, Lang.T("显示完美判定"), Lang.T("判定 完美"), s => s.ShowPerfectJudgments, (s, v) => s.ShowPerfectJudgments = v),
        new Entry("taiko", Category.Look, Lang.T("显示太鼓条"), Lang.T("太鼓 横条 滚动 隐藏"), s => s.ShowTaiko, (s, v) => s.ShowTaiko = v),
        new Entry("tpos", Category.Look, Lang.T("太鼓条位置"), Lang.T("上面 下面 位置"), Value: s => s.TaikoAtBottom ? Lang.T("下面") : Lang.T("上面")),
        new Entry("tspeed", Category.Look, Lang.T("太鼓条滚动速度"), Lang.T("速度 太鼓 滚动"), Value: s => Times(s.TaikoSpeed)),
        new Entry("bpm", Category.Look, Lang.T("BPM 与剩余时间"), Lang.T("BPM 时间 剩余"), s => s.ShowBpm, (s, v) => s.ShowBpm = v),
        new Entry("diff", Category.Look, Lang.T("显示难度"), Lang.T("难度 档位 TUF"), s => s.ShowDifficulty, (s, v) => s.ShowDifficulty = v),
        new Entry("tuf", Category.Look, Lang.T("优先使用 TUF 评级"), Lang.T("难度 估算 联网 官方 离线 TUF"), s => s.PreferTuf, (s, v) => s.PreferTuf = v),
        new Entry("realbpm", Category.Look, Lang.T("实际 BPM"), Lang.T("BPM 手速 速度"), s => s.ShowRealBpm, (s, v) => s.ShowRealBpm = v),
        new Entry("chordnum", Category.Look, Lang.T("多押数字"), Lang.T("三押 四押 数字 紫色"), s => s.ShowChordCount, (s, v) => s.ShowChordCount = v),
        new Entry("notevalue", Category.Look, Lang.T("音符时值"), Lang.T("时值 几分音符 分音符 节奏 间隔 三连音 拍子 太鼓 数字"), s => s.ShowNoteValues, (s, v) => s.ShowNoteValues = v),
        new Entry("scale", Category.Look, Lang.T("面板缩放"), Lang.T("大小 尺寸 缩放 太小 太大"), Value: s => Times(s.UiScale)),
        new Entry("notewidth", Category.Look, Lang.T("音符宽度"), Lang.T("轨道宽度 加宽 大小 尺寸 看不清"), Value: s => Times(s.LaneNoteWidth)),
        new Entry("notethick", Category.Look, Lang.T("音符厚度"), Lang.T("高度 厚薄 加粗 大小 尺寸 看不清"), Value: s => Times(s.LaneNoteThickness)),
        new Entry("dividerop", Category.Look, Lang.T("辅助线不透明度"), Lang.T("透明 分割线 分隔线 竖线 黑线 轨道 隐藏 节拍线 节拍提示线 小节线 横线 太鼓条"), Value: s => Percent(s.LaneDividerOpacity)),
        new Entry("shrink", Category.Look, Lang.T("自适应游戏画幅"), Lang.T("画面 挡住 缩小 画幅"), s => s.ShrinkGameView, (s, v) => s.ShrinkGameView = v),
        new Entry("panelop", Category.Look, Lang.T("面板底色不透明度"), Lang.T("透明 底色 背景 挡住"), Value: s => Percent(s.PanelOpacity)),
        new Entry("noteop", Category.Look, Lang.T("音符不透明度"), Lang.T("透明 音符"), Value: s => Percent(s.NoteOpacity)),
        new Entry("keyn", Category.Keys, Lang.T("使用键数"), Lang.T("键数 4K 6K 8K 自动 几键 多K 多键"), Value: s => s.AutoKeyCount ? Lang.T("自动") : s.KeyCount + "K"),
        new Entry("keycaps", Category.Keys, Lang.T("键位"), Lang.T("按键 键位 换键 键盘 DFJK 改键 录键 按键框"), Value: s => KeyBindings.Display(s.KeyLabels)),
        new Entry("hotkey", Category.Keys, Lang.T("打开 / 关闭设置窗口"), Lang.T("快捷键 F8 打开 禁用 关闭 冲突"), Value: s => HotkeyValue(s.ActiveSettingsHotkey)),
        new Entry("six", Category.Keys, Lang.T("6K 起始档位"), Lang.T("6K 档位 难度"), Value: s => TierName(s.SixKeysFromTier)),
        new Entry("eight", Category.Keys, Lang.T("8K 起始档位"), Lang.T("8K 档位 难度"), Value: s => TierName(s.EightKeysFromTier)),
        new Entry("demokeys", Category.Keys, Lang.T("演示键数"), Lang.T("键数 4K 6K 8K 自动 几键 多K 多键"), Value: _ => DemoPlayer.PreviewKeys + "K"),
        new Entry("plan", Category.Rules, Lang.T("排法"), Lang.T("排法 标准 交替优先 按拍分手 右手稳拍 时间分组 强弱拍 旧版 之前 原来 切换"), Value: s => PlanName(s.ClassicStyle)),
        new Entry("rstyle", Category.Rules, Lang.T("强弱拍"), Lang.T("排法 标准 时间分组 强弱拍 中 高力度 4K 重音 强拍 弱拍 节奏 分手"), Value: AccentName),
        new Entry("ruler", Category.Rules, Lang.T("节奏分界"), Lang.T("时间分组 节奏分界 分界 色带 三档 慢速 较快 极快 轮指 交替 单点 阈值"), Value: s => Ms(s.ActiveResetWindowMs)),
        new Entry("reset", Category.Rules, Lang.T("换手间隔"), Lang.T("底力 地力 体力 耐力 手速 连打 跟不上 换手 交替 单点 分界 阈值 毫秒 BPM 纵连"), Value: s => Ms(s.ActiveResetWindowMs)),
        new Entry("zoneset", Category.Rules, Lang.T("手区"), Lang.T("一号 二号 主力 辅助 互换 键盘图 4K 6K 8K 多K 改键 食指 中指")),
        new Entry("hand", Category.Rules, Lang.T("惯用手"), Lang.T("左手 右手 左撇子 主手 利手 起手 镜像"), Value: s => s.LeftHanded ? Lang.T("左手") : Lang.T("右手")),
        new Entry("fingers4", Category.Rules, Lang.T("4K 用指"), Lang.T("用指预设 单点 交替 轮指 回拍 用指 左手 右手 顺序 右轮反向 双轮反向 交替换指 单点换指 整手互换 交替最短长度 轮指后的回拍 内轮 外轮 顺轮 逆轮 原排 自定义 手序示例")),
        new Entry("first", Category.Rules, Lang.T("6K / 8K 一号键"), Lang.T("一号 二号 食指 中指 主力 辅助 手指 单点 互换 换指"), Value: FirstKeyName),
        new Entry("chordhand", Category.Rules, Lang.T("多押用手"), Lang.T("双押 多押 三押 用手 同手 另一只手 叠键 和弦"), Value: s => (s.ClassicProfile?.ChordsOnOtherHand ?? s.ChordsOnOtherHand) ? Lang.T("另一只手") : Lang.T("同惯用手")),
        new Entry("roll", Category.Rules, Lang.T("极快时同手轮指"), Lang.T("轮指 快 手指 极快 同手 滚键 交互 爆发 外轮 内轮 roll trill"), s => s.ClassicProfile?.UseRoll ?? s.UseRoll,
            (s, v) =>
            {
                if (s.ClassicProfile is { } p) p.UseRoll = v;
                else s.UseRoll = v;
            }),
        new Entry("outer", Category.Rules, Lang.T("外侧手指先按"), Lang.T("轮指 顺序 手指"), s => s.ClassicProfile?.OuterRoll ?? true,
            (s, v) =>
            {
                if (s.ClassicProfile is { } p) p.OuterRoll = v;
            }),
        new Entry("focus", Category.Rules, Lang.T("多押前后让手"), Lang.T("多押 让手 叠键"), Value: s => Ms(s.ClassicProfile?.ChordFocusMs ?? 0)),
        new Entry("chordFollow", Category.Rules, Lang.T("多押优先用指定的手"), Lang.T("双押 多押 连打时多押跟随交替 换手 让手 轮指 旧版"),
            s => s.StandardPlan.PreferChordHandInRuns, (s, v) => s.StandardPlan.PreferChordHandInRuns = v),
        new Entry("minGap", Category.Rules, Lang.T("短串交替"), Lang.T("短串 交替 轮指 间隔 音符数")),
        new Entry("leftZone", Category.Rules, Lang.T("左手区"), Lang.T("手区 一号 二号 主力 辅助 键位 互换 轮指 内轮 外轮 顺轮 逆轮 连打 外侧 无名指 小指 6K 8K 多K")),
        new Entry("rightZone", Category.Rules, Lang.T("右手区"), Lang.T("手区 一号 二号 主力 辅助 键位 互换 轮指 内轮 外轮 顺轮 逆轮 连打 外侧 无名指 小指 6K 8K 多K")),
        new Entry("jack", Category.Rules, Lang.T("同键最短间隔"), Lang.T("连按 同键 纵连 叠键 jack 最短间隔"), Value: s => Ms(s.ClassicProfile?.JackWindowMs ?? s.JackWindowMs)),
        new Entry("angle", Category.Rules, Lang.T("合成多押的转角"), Lang.T("转角 多押 伪双押 伪多押 双押 三押 合成 角度 小角度"), Value: s => Degrees(s.ClassicProfile?.ChordAngleDeg ?? s.ChordAngleDeg)),
        new Entry("rebuild", Category.Rules, Lang.T("重新排键"), Lang.T("刷新 重排 重算 没变化 不更新")),
        new Entry("usecustom", Category.Custom, Lang.T("使用专属手序"), Lang.T("手序 专属 文件"), s => s.UseCustomFingering, (s, v) => s.UseCustomFingering = v),
        new Entry("edit", Category.Custom, Lang.T("手序编辑器"), Lang.T("编辑器 手序 改键 曲库 文件夹 快捷方式")),
        new Entry("editordefault", Category.Custom, Lang.T("默认手序编辑器"), Lang.T("游戏内 网页版 浏览器 F9"), Value: s => s.PreferWebEditor ? Lang.T("网页版") : Lang.T("游戏内")),
        new Entry("editorhotkey", Category.Custom, Lang.T("打开手序编辑器的快捷键"), Lang.T("编辑器 曲库 快捷键 F9 禁用 关闭 冲突"), Value: s => HotkeyValue(s.ActiveEditorHotkey)),
        new Entry("replaylib", Category.Replay, Lang.T("回放库"), Lang.T("回放 重看 失误 死亡 记录 搜索 关卡 难度 TUF 评级 整段 连续 尝试")),
        new Entry("autosave", Category.Replay, Lang.T("自动保存回放"), Lang.T("回放 保存 录制"), s => s.AutoSaveReplays, (s, v) => s.AutoSaveReplays = v),
        new Entry("replayhotkey", Category.Replay, Lang.T("观看回放的快捷键"), Lang.T("回放 快捷键 F7 禁用 关闭 冲突"), Value: s => HotkeyValue(s.ActiveReplayHotkey)),
        new Entry("replaybutton", Category.Replay, Lang.T("在结算画面显示观看按钮"), Lang.T("回放 观看 按钮 结算 死亡 通关 挡住 隐藏"), s => s.ShowReplayButton, (s, v) => s.ShowReplayButton = v),
        new Entry("replayfolder", Category.Replay, Lang.T("回放文件夹"), Lang.T("回放 文件夹 文件")),
        new Entry("replaykeep", Category.Replay, Lang.T("每关保留最近的回放"), Lang.T("回放 清理 删除 保留 数量")),
        new Entry("replaydelete", Category.Replay, Lang.T("删除回放"), Lang.T("回放 删除 回收站 文件 不要")),
        new Entry("offset", Category.Calib, Lang.T("画面偏移"), Lang.T("偏移 对不上 延迟 不同步 早 晚"), Value: s => Signed(s.VisualOffsetMs)),
        new Entry("preview", Category.Calib, Lang.T("关卡外播放演示"), Lang.T("演示 预览"), s => s.ShowPreview, (s, v) => s.ShowPreview = v),
        new Entry("lang", Category.General, Lang.T("界面语言"), Lang.T("语言 中文 英文"), Value: LanguageName),
        new Entry("autoupdate", Category.General, Lang.T("自动更新"), Lang.T("更新 新版本 下载"), s => s.AutoUpdate, (s, v) => s.AutoUpdate = v),
        new Entry("pacing", Category.General, Lang.T("对齐屏幕刷新"), Lang.T("流畅 卡顿 帧率 刷新率"), s => s.NativeFramePacing, (s, v) => s.NativeFramePacing = v),
        new Entry("uimotion", Category.General, Lang.T("界面动效"), Lang.T("动效 动画 过渡 精简 减少动画 眩晕 晃眼"), Value: s => s.ReduceMotion ? Lang.T("精简") : Lang.T("完整")),
        new Entry("wizard", Category.General, Lang.T("设置向导"), Lang.T("向导 引导 新手")),
        new Entry("intro", Category.General, Lang.T("引导动画"), Lang.T("动画 开场 片头 介绍 教程 重播 第一次")),
        new Entry("shortcuts", Category.General, Lang.T("快捷键"), Lang.T("快捷键 按键 键盘 热键 列表 空格 Esc")),
        new Entry("status", Category.General, Lang.T("运行状态"), Lang.T("不显示 报错 状态 日志")),
        new Entry("qq", Category.General, Lang.T("交流 QQ 群"), Lang.T("QQ 群 交流 反馈"), Value: _ => QqGroup),
    };

    private static bool Matches(string text, string[] words)
    {
        foreach (var word in words)
        {
            if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }
        }

        return true;
    }

    private string? _searchedQuery;
    private string? _searchedLanguage;
    private string? _searchedPlan;
    private bool _searchedCenter;
    private readonly List<Problem> _foundProblems = new();
    private readonly List<Entry> _foundEntries = new();

    /// <summary>搜索结果：先列相关的问题，再列设置（开关直接改，其余写当前值、点「前往」跳过去）。</summary>
    private void SearchResults(Settings s)
    {
        // 搜的字和界面语言没变时用上次的结果（原来每个界面事件都切词、给每一条拼字符串再查，2026-12-14 验收）
        if (!string.Equals(_query, _searchedQuery, StringComparison.Ordinal) || !string.Equals(Lang.Current, _searchedLanguage, StringComparison.Ordinal)
            || !string.Equals(s.FingeringPlan, _searchedPlan, StringComparison.Ordinal) || _searchedCenter != s.LanesInCenter)
        {
            _searchedCenter = s.LanesInCenter;
            _searchedPlan = s.FingeringPlan;
            _searchedQuery = _query;
            _searchedLanguage = Lang.Current;
            var words = _query.Trim().Split(new[] { ' ', '　', ',', '，' }, StringSplitOptions.RemoveEmptyEntries);
            _foundProblems.Clear();
            foreach (var p in Problems())
            {
                if (Matches(p.Title + " " + p.Keys, words))
                {
                    _foundProblems.Add(p);
                }
            }

            _foundEntries.Clear();
            foreach (var e in Catalog())
            {
                if (e.Id == "lanelayer" && !s.LanesInCenter) continue;
                if (PlanHas(s, e.Id) && Matches(e.Title + " " + e.Keys + " " + Info(e.Cat).Title, words))
                {
                    _foundEntries.Add(e);
                }
            }
        }

        var problems = _foundProblems;
        var entries = _foundEntries;

        var head = _ui.Take(28);
        Label(head, Lang.T("找到 {0} 项", problems.Count + entries.Count), 13, Text3);
        _ui.Gap(4);
        if (problems.Count + entries.Count == 0)
        {
            var r = _ui.Take(120);
            Icon(new Vector2(r.center.x, r.y + 36), 28, "search", Text3);
            Label(new Rect(r.x, r.y + 62, r.width, 24), Lang.T("没有找到相关设置。可换个说法，或清空搜索框从分类进入。"), 14, Text2, anchor: TextAnchor.MiddleCenter);
            return;
        }

        for (var i = 0; i < problems.Count; i++)
        {
            var p = problems[i];
            var r = ResultRow("p" + i, "bulb", Warn, p.Title, Lang.T("遇到问题：{0}", Info(p.Cat).Title), 0, out var row);
            if (_ui.Click(row))
            {
                OpenProblem(p);
            }
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var (icon, title, _, color) = Info(e.Cat);
            var toggle = e.Get != null && e.Set != null;
            var go = Lang.T("前往");
            var goW = Ui.ButtonWidth(go, "right");
            var value = e.Value?.Invoke(s);
            var valueW = value == null ? 0 : Mathf.Min(200, Measure(value, 13, Face.Mono).x + 8);
            var controlW = goW + (toggle ? 44 + 16 : valueW > 0 ? valueW + 16 : 0);
            var r = ResultRow("e" + i, icon, color, e.Title, title, controlW, out var row);
            var x = r.x;
            if (toggle)
            {
                _ui.Hue = color;
                var on = e.Get!(s);
                var sw = new Rect(x, r.center.y - 12, 44, 24);
                var now = _ui.SwitchControl("sr" + e.Id, sw, new Rect(sw.x - 6, sw.y - 6, 56, 36), on);
                if (now != on)
                {
                    e.Set!(s, now);
                }

                x += 44 + 16;
                _ui.Hue = Accent;
            }
            else if (value != null)
            {
                Label(new Rect(x, r.y, valueW, r.height), Ellipsize(value, 13, valueW, Face.Mono), 13, Text2, Face.Mono, anchor: TextAnchor.MiddleRight);
                x += valueW + 16;
            }

            if (_ui.Button("go" + e.Id, new Rect(x, r.center.y - 17, goW, 34), go, "right", ButtonKind.Ghost) | _ui.Click(row))
            {
                Open(e.Cat, null, e.Id);
                if (e.Id == "fingers4") _keyPicker.SelectCount(s, 4);
                if (e.Id == "first" && _keyPicker.SelectedCount(s) == 4) _keyPicker.SelectCount(s, 6);
            }
        }
    }

    /// <summary>搜索结果的一行：彩色图标块、名字、灰色的分类，右边留 controlW 给控件。返回控件区，row 是整行（点了进详情页）。</summary>
    private Rect ResultRow(string id, string icon, Color color, string title, string meta, float controlW, out Rect row)
    {
        row = _ui.Take(60);
        var item = new Rect(row.x, row.y + 3, row.width, 54);
        var hover = _ui.Hover("res" + id, item);
        Fill(item, Mix(Surface, Surface2, hover), 12);
        Stroke(item, Mix(Border, With(color, 0.5f), hover), 1, 12);
        var tile = new Rect(item.x + 12, item.y + 10, 34, 34);
        Fill(tile, With(color, 0.16f), 9);
        Icon(tile.center, 17, icon, Color.Lerp(color, Color.white, 0.15f));
        var textW = item.width - 70 - controlW - 16;
        FitLabel(new Rect(item.x + 58, item.y + 7, textW, 22), title, 15, Text);
        Label(new Rect(item.x + 58, item.y + 29, textW, 18), Ellipsize(meta, 12, textW), 12, Text3);
        row = item;
        return new Rect(item.xMax - 14 - controlW, item.y, controlW, item.height);
    }

    /// <summary>启动时读设置文件出了问题（见 Main.Load）：说清哪些改回了默认值、原文件另存在哪，玩家点「知道了」后不再显示。</summary>
    private void SettingsNoticeCard()
    {
        var notice = Main.SettingsNotice;
        if (notice.Source.Length == 0)
        {
            return;
        }

        var label = Lang.T("确定");
        _ui.BeginCard("settingsNotice", fill: new Color(0.17f, 0.12f, 0.115f), border: With(Danger, 0.35f));
        var r = _ui.Row("alert", Lang.T("设置文件读取出错"), Lang.T(notice), Ui.ButtonWidth(label, "check"), 36);
        if (_ui.Button("settingsNoticeOk", r, label, "check"))
        {
            Main.SettingsNotice = Message.Empty;
        }

        _ui.EndCard();
    }
}
