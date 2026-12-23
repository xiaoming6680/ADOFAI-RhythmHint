using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 引导动画的几个场景：下落面板（音符落下、命中时按键框闪光），太鼓条与 BPM 框，缩小的设置窗口（F8 键帽展开、总览、标签页下划线扫到回放），
/// 回放页和放大后的回放画面。颜色照游戏里的面板（Painter、LaneView）和设置窗口（WindowSkin），排法照示意页。
/// </summary>
internal static partial class Intro
{
    private static readonly Rect WinBox = new(70, 118, 620, 476);

    // ---------- 下落面板、太鼓条、BPM 框 ----------
    // 2026-12-14 用户：引导动画里提示的样式要和 Mod 的一模一样。不再另画一份，直接用打歌时的绘制代码（LaneView、TopBarView）：
    // 音符是设置窗口演示的那段节奏（DemoChart，200 BPM），按玩家现在的排键设置排、按玩家的样式画；
    // 位置固定在屏幕左边、太鼓条在上面（说明写在右边），四键。

    private const double DemoBpm = 200;
    private const double DemoEnd = 88;     // BPM 框里的剩余时间按一首 88 秒的歌倒数
    private const float FirstHit = 4.1f;   // 演示谱第一下到达判定处的时刻
    private const float LanesIn = 3.0f;    // 面板（标志竖条拉成的）换成真实的下落面板
    private const float RowIn = 5.45f;     // 太鼓条和 BPM 框从上面滑进来，面板跟着让出这一行
    private const float PlayOut = 7.55f;   // 一起退场：面板往左、太鼓条往上

    private static readonly OverlayFrame Demo = new();
    private static double[] _demoTimes = System.Array.Empty<double>();
    private static string? _demoFingering;
    private static string? _demoLabels;

    /// <summary>面板的位置：宽度照设置（四键、界面缩放），在左边、太鼓条在上面；row 是太鼓条那一行出来了多少。</summary>
    private static PanelPose DemoPose(Settings s, float row) =>
        new(Mathf.Round(OverlayLayout.LaneBase(Lanes.Count) * Lanes.Count * OverlayLayout.ScaleOf(s)), 0, 0, 0, row, row, LaneFlow.At(s.NotesUpward));

    /// <summary>太鼓条还没出来时下落面板占的范围（舞台坐标）：开场标志的四根竖条拉成这四条轨道。</summary>
    private static Rect PanelStage()
    {
        var l = new OverlayLayout(Main.Settings, Lanes.Count, DemoPose(Main.Settings, 0));
        var sc = ScreenScale;
        return new Rect(((l.PanelX / sc) - _o.x) / _k, ((l.PanelY / sc) - _o.y) / _k, l.PanelWidth / sc / _k, l.PanelHeight / sc / _k);
    }

    /// <summary>排键设置、键位变了（或第一次用）时重排演示谱。设置没变时两样都是同一个字符串，不新建东西。</summary>
    private static void EnsureDemo(Settings s, bool reload)
    {
        var fingering = s.FingeringKey;
        var labels = s.KeyLabelsFor(Lanes.Count);
        if (!reload && ReferenceEquals(fingering, _demoFingering) && labels == _demoLabels)
        {
            return;
        }

        _demoFingering = fingering;
        _demoLabels = labels;
        var demo = DemoChart.BuildForSettings(DemoBpm, Lanes.Count, s.ClassicStyle);
        var tiles = DemoChart.Repeat(demo, 2);
        _demoTimes = tiles.ConvertAll(t => t.Time).ToArray();
        var beats = BeatGrid.Build(new[] { (0.0, demo.SecondsPerBeat) }, 0, demo.LoopSeconds * 2);
        var notes = DemoPlayer.PlanDemo(demo, tiles, beats, s, Lanes.Count);
        Demo.Load(notes, tiles, beats, DemoEnd, Lanes.Count);
        Demo.DemoTier = DifficultyEstimator.Estimate(tiles).Tier;
        Demo.Bpm = (float)DemoBpm;
        Demo.Presence = 1;
        Demo.KeyLabels = System.Array.ConvertAll(KeyBindings.Split(labels, Lanes.Count), KeyBindings.Display);
    }

    /// <summary>每帧走一次（<see cref="Advance"/>）：演示谱走到动画时间对应的位置，经过的音符点亮按键框、出示例判定（同设置窗口的演示）。</summary>
    private static void TickDemo()
    {
        if (_t < LanesIn - 0.1f || _t > PlayOut + 0.4f)
        {
            return;
        }

        var s = Main.Settings;
        EnsureDemo(s, false);
        Demo.Now = _t - FirstHit;
        Demo.EndTime = DemoEnd;
        var i = System.Array.BinarySearch(_demoTimes, Demo.Now);
        Demo.TrackHits(i >= 0 ? i + 1 : ~i);
        Demo.RealBpm = (float)RealBpm.At(Demo.Notes, Demo.NextNote, 1);
        foreach (var note in Demo.Passed)
        {
            var judgment = JudgmentRules.DemoAt(note.TileIndex);
            if (GameJudgments.Shows(judgment, s))
            {
                Demo.Judgments.Add(note.Lanes.Keys, judgment, Time.unscaledTime, GameJudgments.MinGap(Demo.Keys));
            }
        }

        Demo.Judgments.Expire(Time.unscaledTime);
    }

    /// <summary>
    /// 3.0–7.9 秒：真实的下落面板接过标志拉成的四条轨道（淡入 0.2 秒），音符落下；5.45 秒起太鼓条和 BPM 框从上面滑进来，
    /// 面板跟着让出这一行（同设置里打开太鼓条时的过渡）；7.55 秒起面板往左、太鼓条往上滑出（同离开关卡时）。按屏幕像素画，不走舞台缩放。
    /// </summary>
    private static void Playfield()
    {
        if (_t < LanesIn || _t > PlayOut + 0.35f)
        {
            return;
        }

        var s = Main.Settings;
        var row = Motion.SpringEase(Seg(RowIn, RowIn + 0.5f));
        var layout = new OverlayLayout(s, Lanes.Count, DemoPose(s, row));
        var leave = 1 - Motion.SpringEase(1 - Seg(PlayOut, PlayOut + 0.32f));
        var savedMatrix = GUI.matrix;
        var savedPainter = Painter.Alpha;
        try
        {
            if (row > 0.001f)
            {
                GUI.matrix = Matrix4x4.Translate(new Vector3(0, -leave * (layout.RowHeight + 8), 0));
                Painter.Alpha = 1;
                TopBarView.DrawStrip(Demo, layout, s);
                var level = Main.Overlay?.Current.Snapshot;
                Demo.SetLevel(level, level != null);
                TopBarView.DrawBox(Demo, layout, s);
                TopBarView.DrawLine(layout);
            }

            GUI.matrix = Matrix4x4.Translate(new Vector3(-leave * (layout.PanelWidth + 8), 0, 0));
            Painter.Alpha = Motion.SpringEase(Seg(LanesIn, LanesIn + 0.22f));
            LaneView.Draw(Demo, layout, s);
        }
        finally
        {
            GUI.matrix = savedMatrix;
            Painter.Alpha = savedPainter;
        }
    }

    // ---------- 设置窗口 ----------

    // 几段跟界面语言有关的字：开始播放时准备一次（PrepareTexts），画的时候不再每帧新建数组、拼字
    private static (string Title, Color Color)[] _tabs = System.Array.Empty<(string, Color)>();
    private static (string When, string Result)[] _runs = System.Array.Empty<(string, string)>();
    private static (string Value, string Label)[] _metrics = System.Array.Empty<(string, string)>();
    private static (string Label, string Value, Color Color, float Fill)[] _dials = System.Array.Empty<(string, string, Color, float)>();
    private static string[] _cardTitles = System.Array.Empty<string>();
    private static string _hotkeyLine = string.Empty;
    private static string _hotkeyCap = "F8"; // 键帽上写的打开设置的快捷键（按玩家的设置）
    private static string _autoKeys = string.Empty;
    private static readonly (int Col, int Row, int Span)[] Cells = { (0, 0, 2), (2, 0, 1), (3, 0, 1), (0, 1, 1), (1, 1, 1), (2, 1, 1), (3, 1, 1) };
    private static readonly string[] Levels = { "Linear Ring", "Crimson Tidal", "Glass Orbit", "Afterglow Engine" };
    private static readonly Color[] LevelDots = { Rose, Purple, Purple, Purple };

    private static void PrepareTexts()
    {
        _tabs = new[]
        {
            (Lang.T("总览"), Accent), (Lang.T("显示"), Accent), (Lang.T("按键"), Blue), (Lang.T("排键"), Purple),
            (Lang.T("专属手序"), Ok), (Lang.T("回放"), Gold), (Lang.T("校准"), Teal), (Lang.T("通用"), Rose),
        };
        _runs = new[]
        {
            ("20:31", Lang.T("死亡于第 {0} 块", 412)), ("20:24", Lang.T("死亡于第 {0} 块", 268)),
            ("23:08", Lang.T("已通关")), ("22:51", Lang.T("死亡于第 {0} 块", 530)),
        };
        // 同现在的回放页详情：准确率、进度、歌曲时间、倍速四格（2026-12-14 验收）
        _metrics = new[] { ("96.12%", Lang.T("准确率")), ("78%", Lang.T("进度")), ("1:42 / 2:11", Lang.T("歌曲时间")), (Lang.T("{0} 倍", "1"), Lang.T("倍速")) };
        _dials = new[] { (Lang.T("下落速度"), "1.00", Accent, 0.26f), (Lang.T("换手间隔"), "130", Purple, 0.15f) };
        _cardTitles = new[] { Lang.T("这一下"), Lang.T("整局偏差分布"), Lang.T("准确率") };
        _hotkeyCap = KeyBindings.Display(Main.Settings.SettingsHotkey);
        _hotkeyLine = Main.Settings.SettingsHotkeyOff
            ? Lang.T("可在 Unity Mod Manager 页面打开设置窗口。")
            : Lang.T("按 {0} 可随时打开设置窗口。", _hotkeyCap);
        _autoKeys = "4K   " + Lang.T("自动选择键数");
    }

    private static (string Title, Color Color)[] Tabs() => _tabs;

    /// <summary>每个标签页的第二种色晕颜色（同设置窗口的 PageHues）。</summary>
    private static readonly Color[] TabHue2 = { Blue, Rose, Purple, Blue, Teal, Accent, Blue, Purple };

    /// <summary>
    /// 7.7–11.9 秒：画面中间一颗 F8 键帽浮上来、按下（一圈涟漪），展开成设置窗口；色晕淡入，总览（当前关卡、两个数值、七个分区）展开，
    /// 停一会儿后标签页下划线从总览一路扫到回放（色晕跟着变色），回放页从右侧滑入，按「观看这一局」，偏差曲线框放大成回放画面；11.6 秒起整个窗口缩小淡出。
    /// </summary>
    private static void SettingsScene()
    {
        if (_t < 7.7f || _t > 11.9f)
        {
            return;
        }

        var kc = WinBox.center;
        var keyIn = Motion.SpringEase(Seg(7.72f, 7.98f));
        var press = _t >= 8.04f ? Mathf.Sin(Mathf.PI * Seg(8.04f, 8.16f)) : 0;
        var open = Motion.SpringEase(Seg(8.15f, 8.55f));
        if (_t < 8.6f)
        {
            var rp = Seg(8.06f, 8.5f);
            if (rp > 0 && rp < 1)
            {
                var rr = 40 + (90 * Motion.SpringEase(rp));
                Stroke(new Rect(kc.x - rr, kc.y - rr, rr * 2, rr * 2), With(Accent, 0.6f * (1 - rp)), 2, rr);
            }

            if (press > 0)
            {
                GlowAt(kc.x, kc.y, 120, Accent, 0.25f * press);
            }
        }

        var s = Mathf.Lerp(0.8f, 1, keyIn) * (1 - (0.08f * press));
        var kw = 78 * s;
        var kh = 66 * s;
        var r = new Rect(
            Mathf.Lerp(kc.x - (kw / 2), WinBox.x, open),
            Mathf.Lerp(kc.y - (kh / 2), WinBox.y, open),
            Mathf.Lerp(kw, WinBox.width, open),
            Mathf.Lerp(kh, WinBox.height, open));
        var gone = Seg(11.6f, 11.85f);
        var tabF = 5 * Motion.SpringEase(Seg(9.25f, 9.75f));
        var (hue, hue2) = HueAtTab(tabF);
        var saved = ScaleAround(WinBox.center, 1 - (0.08f * Motion.SpringEase(gone)));
        var a = keyIn * (1 - gone);
        Alpha = a;
        if (open < 1)
        {
            var radius = Mathf.Lerp(10, 22, open);
            Fill(r, Mix(Surface3, Base, open), radius);
            Stroke(r, With(Color.white, 0.12f), 1, radius);
            Alpha = a * (1 - Seg(8.15f, 8.28f));
            // 写玩家实际设的快捷键（原来写死 F8，2026-12-14 验收）；名字长（Insert、Home）时字小一点
            var capSize = _hotkeyCap.Length > 3 ? 18 : 26;
            Say(_hotkeyCap, r.center.x, r.center.y - 2, Mathf.Max(8, Mathf.RoundToInt(capSize * s)), Text, Face.Mono, true, 0);
        }
        else
        {
            var washIn = Seg(8.45f, 8.9f);
            Wash(WinBox, Mix(Base, hue, washIn), Mix(Base, hue2, washIn), 22);
            Stroke(WinBox, With(Color.white, 0.08f), 1, 22);
            MiniTop(a * Seg(8.45f, 8.7f), tabF, hue);

            var ovOut = Seg(9.22f, 9.36f);
            if (ovOut < 1)
            {
                var m = Shift(-24 * Motion.SpringEase(ovOut), 0);
                Alpha = a * Motion.SpringEase(Seg(8.55f, 8.9f)) * (1 - ovOut);
                OverviewMini();
                GUI.matrix = m;
            }

            var rIn = Motion.SpringEase(Seg(9.68f, 9.98f));
            if (rIn > 0)
            {
                var m = Shift(24 * (1 - rIn), 0);
                Alpha = a * rIn * (1 - Seg(10.15f, 10.28f));
                ReplayMini(Mathf.Sin(Mathf.PI * Seg(10.0f, 10.15f)), _t >= 10.15f);
                GUI.matrix = m;
            }

            if (_t >= 9.22f && _t < 10.28f)
            {
                Alpha = a * (1 - Seg(10.15f, 10.28f));
                // 示意窗口也沿用真实窗口的标题弧线，补上总览消失到回放页出现之间的空档。
                var t = Motion.SpringEase(Seg(9.22f, 9.72f), Motion.TitleFly);
                var at = Motion.Arc(MiniZone(ReplayZone).position + new Vector2(34, 19), new Vector2(WinBox.x + 22, WinBox.y + 76), t);
                var m = ScaleAround(at, Mathf.Lerp(18f / 25f, 1, t));
                Say(Lang.T("回放"), at.x, at.y, 30, Text, Face.Display, true);
                GUI.matrix = m;
            }

            if (_t >= 10.15f)
            {
                Alpha = a;
                ReplayView(Motion.SpringEase(Seg(10.15f, 10.55f)), a);
            }
        }

        GUI.matrix = saved;
        Alpha = 1;
    }

    private static (Color Hue, Color Hue2) HueAtTab(float f)
    {
        var tabs = Tabs();
        var i = Mathf.Clamp(Mathf.FloorToInt(f), 0, 7);
        var j = Mathf.Min(7, i + 1);
        var k = f - i;
        return (Color.Lerp(tabs[i].Color, tabs[j].Color, k), Color.Lerp(TabHue2[i], TabHue2[j], k));
    }

    /// <summary>
    /// 缩小的标题栏（同现在的设置窗口）：标志、名字、八个标签页（下划线在第 tabF 个，可以是小数，带光），右边搜索框、返回游戏。
    /// 放不下时标签页字号缩小。
    /// </summary>
    private static void MiniTop(float a, float tabF, Color hue)
    {
        var saved = Alpha;
        Alpha = a;
        var top = WinBox.y;
        Logo(new Rect(WinBox.x + 18, top + 16, 16, 14));
        var brand = Lang.T("全节奏提示");
        Say(brand, WinBox.x + 40, top + 23, 12, Text, Face.Display, true);
        // 标签页从名字后面 12 排起（原来起点写死，名字比它宽，压住了「总览」；迷你窗口比真窗口窄得多，不画版本号胶囊，2026-12-14 截图验收）
        var tabsX = WinBox.x + 40 + Measure(brand, 12, Face.Display, true).x + 12;
        var back = Lang.T("返回游戏");
        var backW = Measure(back, 10).x;
        var backX = WinBox.xMax - 30 - backW;
        Say(back, backX, top + 23, 10, Text2); // 同真窗口：不写快捷键（2026-12-14 用户：界面上尽量不要显示快捷键）
        // 搜索框只画放大镜（迷你窗口放不下整个框）
        var search = new Rect(backX - 14 - 22, top + 12, 22, 22);
        Fill(search, With(Color.white, 0.05f), 7);
        Stroke(search, With(Color.white, 0.07f), 1, 7);
        Icon(search.center, 11, "search", Text3);

        // 八个标签页按 10 号排（舞台坐标里正文字号会被归到 12，原来逐号缩小量出来的宽度不变，等于没缩）：
        // 量出整排实际多宽，放不下时以起点为中心整体缩小到正好放下，下划线、光跟着一起缩（2026-12-14 截图验收：「回放 校准 通用」压到搜索框）
        var tabs = Tabs();
        const int size = 10;
        var room = search.x - 10 - tabsX;
        var natural = TabsWidth(tabs, size) - 13;
        var k = natural > room ? Mathf.Max(0.5f, room / natural) : 1;
        var savedMatrix = ScaleAround(new Vector2(tabsX, top + 23), k);

        // 八个标签页（总览上也有，同现在的设置窗口），下划线从总览一路扫到回放（tabF 可以是小数）
        var x = tabsX;
        var ux = 0f;
        var uw = 0f;
        var i0 = Mathf.Clamp(Mathf.FloorToInt(tabF), 0, 7);
        var f = tabF - i0;
        for (var i = 0; i < tabs.Length; i++)
        {
            var w = Measure(tabs[i].Title, size).x;
            var on = Mathf.Max(0, 1 - Mathf.Abs(i - tabF));
            if (i > 0)
            {
                Circle(new Vector2(x - 5, top + 23), 2, With(tabs[i].Color, 0.8f));
            }

            Say(tabs[i].Title, x, top + 23, size, Mix(Text3, Text, on), Face.Body, on > 0.5f);
            if (i == i0)
            {
                ux = x;
                uw = w;
            }
            else if (i == i0 + 1)
            {
                ux = Mathf.Lerp(ux, x, f);
                uw = Mathf.Lerp(uw, w, f);
            }

            x += w + 13;
        }

        Glow(new Rect(ux - 6, top + 26, uw + 12, 12), With(hue, 0.6f));
        Fill(new Rect(ux, top + 31, uw, 2), hue, 1);
        GUI.matrix = savedMatrix;
        Alpha = saved;
    }

    private static float TabsWidth((string Title, Color Color)[] tabs, int size)
    {
        var sum = 0f;
        foreach (var (title, _) in tabs)
        {
            sum += Measure(title, size).x + 13;
        }

        return sum;
    }

    /// <summary>缩小的总览（同现在的设置窗口）：当前关卡、两个常调数值的小卡片、七个分区（显示占两格，依次淡入）。</summary>
    private static void OverviewMini()
    {
        var x0 = WinBox.x + 22;
        var y0 = WinBox.y + 52;
        Circle(new Vector2(x0 + 3, y0 + 8), 3, Ok);
        Say(Lang.T("当前关卡"), x0 + 12, y0 + 8, 9, Text2);
        Say("Crimson Tidal", x0, y0 + 36, 26, Text, Face.Display, true);
        Say(_autoKeys, x0, y0 + 62, 10, Text3);
        var dials = _dials;
        for (var i = 0; i < dials.Length; i++)
        {
            var d = new Rect(WinBox.xMax - 22 - ((dials.Length - i) * 112) + 6, y0, 106, 72);
            Fill(d, With(Color.white, 0.045f), 12);
            Glow(new Rect(d.xMax - 60, d.y - 10, 66, 60), With(dials[i].Color, 0.35f));
            Say(dials[i].Label, d.x + 10, d.y + 14, 8, Text3);
            Say(dials[i].Value, d.x + 10, d.y + 38, 20, Text, Face.Mono, true);
            Fill(new Rect(d.x + 10, d.y + 57, d.width - 20, 3), With(Color.white, 0.1f), 1.5f);
            Fill(new Rect(d.x + 10, d.y + 57, (d.width - 20) * dials[i].Fill, 3), dials[i].Color, 1.5f);
        }

        var tabs = Tabs();
        var saved = Alpha;
        for (var i = 0; i < Cells.Length; i++)
        {
            var (title, color) = tabs[i + 1];
            var p = Motion.SpringEase(Seg(8.62f + (i * 0.05f), 8.92f + (i * 0.05f)));
            Alpha = saved * p;
            var z = MiniZone(i);
            Fill(z, With(Color.white, 0.04f), 12);
            Glow(new Rect(z.x - 30, z.y - 30, 120, 90), With(color, 0.3f));
            Fill(new Rect(z.x + 10, z.y + 10, 18, 18), With(color, 0.22f), 6);
            Circle(new Vector2(z.x + 19, z.y + 19), 3.5f, color);
            if (i != ReplayZone || _t < 9.22f)
            {
                Say(Ellipsize(title, 12, z.width - 44, Face.Display, true), z.x + 34, z.y + 19, 12, Text, Face.Display, true);
            }

            Fill(new Rect(z.x + 10, z.y + 42, z.width * 0.45f, 5), With(Color.white, 0.16f), 2.5f);
            Fill(new Rect(z.xMax - 46, z.y + 40, 36, 10), With(color, 0.55f), 5);
            Fill(new Rect(z.x + 10, z.y + 62, z.width * 0.35f, 5), With(Color.white, 0.1f), 2.5f);
        }

        Alpha = saved;
    }

    private const int ReplayZone = 4;

    private static Rect MiniZone(int i)
    {
        const float gap = 8;
        var (col, row, span) = Cells[i];
        var gy = WinBox.y + 152;
        var cw = (WinBox.width - 44 - (gap * 3)) / 4;
        var rh = (WinBox.yMax - 22 - gy - gap) / 2;
        return new Rect(WinBox.x + 22 + (col * (cw + gap)), gy + (row * (rh + gap)), (span * cw) + ((span - 1) * gap), rh);
    }

    /// <summary>回放页上偏差曲线框的位置（放大成回放画面的起点）。</summary>
    private static Rect ReplayBox => new(WinBox.x + 360, WinBox.y + 196, WinBox.width - 382, 74);

    /// <summary>
    /// 缩小的回放页（同现在的回放页）：关卡列表、这一关的每一局、详情（准确率、进度、歌曲时间、倍速四格和偏差曲线框）、
    /// 金色的「从头观看」（press 时按下去），左下一行收起的「回放设置」。
    /// </summary>
    private static void ReplayMini(float press, bool hideBox)
    {
        var x = WinBox.x + 22;
        var top = WinBox.y;
        var tag = Lang.T("试验性");
        var tagW = Measure(tag, 8, Face.Body, true).x + 12;
        var tx = x + Measure(Lang.T("回放"), 30, Face.Display, true).x + 10;
        Fill(new Rect(tx, top + 66, tagW, 16), With(Warn, 0.16f), 4);
        Say(tag, tx + (tagW / 2), top + 74, 8, Warn, Face.Body, true, 0);

        var levels = Levels;
        var dots = LevelDots;
        for (var i = 0; i < levels.Length; i++)
        {
            var y = top + 112 + (i * 34);
            if (i == 0)
            {
                Gradient(new Rect(x, y - 13, 148, 28), With(Gold, 0.25f), With(Color.white, 0.02f), 8);
                Fill(new Rect(x - 1, y - 6, 2, 14), Color.white, 1);
            }

            Circle(new Vector2(x + 14, y), 7, dots[i]);
            Say(levels[i], x + 28, y, 10, Text, Face.Body, true);
        }

        var runs = _runs;
        for (var i = 0; i < runs.Length; i++)
        {
            var y = top + 112 + (i * 34);
            if (i == 0)
            {
                Fill(new Rect(x + 164, y - 13, 160, 28), With(Color.white, 0.06f), 8);
            }

            Say(runs[i].When, x + 174, y, 9, i == 0 ? Text : Text2, Face.Mono);
            Say(Ellipsize(runs[i].Result, 9, 100), x + 210, y, 9, i == 0 ? Text : Text2);
        }

        var dx = WinBox.x + 360;
        var dy = top + 96;
        Say("Linear Ring", dx, dy + 12, 18, Text, Face.Display, true);
        var metrics = _metrics;
        for (var i = 0; i < metrics.Length; i++)
        {
            var mx = dx + (i % 2 * 118);
            var my = dy + 40 + (i / 2 * 30);
            Say(Ellipsize(metrics[i].Value, 12, 112, Face.Mono, true), mx, my, 12, Text, Face.Mono, true);
            Say(Ellipsize(metrics[i].Label, 8, 112), mx, my + 13, 8, Text3);
        }

        // 回放设置：收起的一张圆角卡片，右边一个小箭头（同回放页）
        var settings = new Rect(x, top + 256, 324, 30);
        Fill(settings, With(Color.white, 0.045f), 9);
        Stroke(settings, With(Color.white, 0.075f), 1, 9);
        Icon(new Vector2(settings.x + 16, settings.center.y), 11, "gear", Gold);
        Say(Ellipsize(Lang.T("回放设置"), 10, 260, Face.Body, true), settings.x + 30, settings.center.y, 10, Text, Face.Body, true);
        Icon(new Vector2(settings.xMax - 14, settings.center.y), 11, "chev", Text3);

        if (!hideBox)
        {
            var b = ReplayBox;
            Fill(b, With(Color.black, 0.3f), 10);
            Curve(new Rect(b.x + 6, b.y, b.width - 12, b.height), 1, 5, With(Gold, 0.9f));
        }

        CtaButton(new Rect(dx, top + 290, 150, 38), Lang.T("从头观看"), Gold, press);
    }

    /// <summary>偏差曲线：一串小方点连成的起伏线（IMGUI 没有画线，用 1.6 像素的小方块排成），p 是从左往右画出来的比例。</summary>
    private static void Curve(Rect r, float p, float amp, Color c)
    {
        const int n = 160;
        var last = Mathf.RoundToInt(n * Mathf.Clamp01(p));
        for (var k = 0; k <= last; k++)
        {
            var u = k / (float)n * 60;
            var x = r.x + (r.width * k / n);
            var y = r.center.y - (Mathf.Sin(u * 0.5f) * amp * Mathf.Cos(u * 0.13f)) - (u > 42 && u < 45 ? amp * 2.4f : 0);
            Fill(new Rect(x - 0.8f, y - 0.8f, 1.6f, 1.6f), c);
        }
    }

    /// <summary>
    /// 渐变主按钮（同设置窗口的主按钮）：亮到暗的渐变、底下一团光、按下时缩小一点；播放图标和字居中。
    /// 原来右边还有一颗 Enter 键帽，设置窗口的主按钮没有，也是按钮里再套一个框（2026-12-14 用户：类似的地方都做成一整块），去掉了。
    /// </summary>
    private static void CtaButton(Rect r, string label, Color hue, float press)
    {
        var saved = ScaleAround(r.center, 1 - (0.04f * press));
        GlowAt(r.center.x, r.center.y + 8, r.width * 0.7f, hue, 0.35f + (0.25f * press));
        Gradient(r, Color.Lerp(hue, Color.white, 0.45f), hue, r.height * 0.32f);
        var size = Mathf.RoundToInt(r.height * 0.36f);
        var text = Ellipsize(label, size, r.width - 52, Face.Body, true);
        var x = r.center.x - ((Measure(text, size, Face.Body, true).x + 20) / 2);
        Icon(new Vector2(x + 6, r.center.y), size + 1, "play", Ink);
        Say(text, x + 20, r.center.y, size, Ink, Face.Body, true);
        GUI.matrix = saved;
    }

    /// <summary>
    /// 回放画面：偏差曲线框（共享元素）放大到整个窗口内容区；砖块浮现，顶上「回放」小胶囊落下，底部居中的浮动控制栏升上来
    /// （播放键、时间、进度条和偏差曲线、倍速），右边三张玻璃卡片依次滑进来（这一下、整局偏差分布、准确率）。
    /// </summary>
    private static void ReplayView(float ex, float a)
    {
        var from = ReplayBox;
        var to = new Rect(WinBox.x + 1, WinBox.y + 42, WinBox.width - 2, WinBox.height - 43);
        var r = new Rect(Mathf.Lerp(from.x, to.x, ex), Mathf.Lerp(from.y, to.y, ex), Mathf.Lerp(from.width, to.width, ex), Mathf.Lerp(from.height, to.height, ex));
        Alpha = a;
        var radius = Mathf.Lerp(10, 0, ex);
        Gradient(r, Color.Lerp(new Color(0.063f, 0.067f, 0.078f, 1), new Color(0.114f, 0.133f, 0.2f, 1), ex), new Color(0.043f, 0.047f, 0.063f, 1),
            Mathf.Max(radius, 0.01f));
        Glow(new Rect(r.x, r.y, r.width * 0.8f, r.height * 0.8f), With(Gold, 0.22f));

        Alpha = a * Seg(10.37f, 10.67f);
        for (var k = 0; k < 9; k++)
        {
            Fill(new Rect(to.x + 70 + (k * 44), to.y + 150 + (Mathf.Sin(k * 0.8f) * 24), 36, 36), k == 4 ? With(Gold, 0.55f) : With(Color.white, 0.08f), 6);
        }

        var t1 = Motion.SpringEase(Seg(10.42f, 10.67f));
        Alpha = a * t1;
        var tagText = Lang.T("回放");
        var tagW = Measure(tagText, 12, Face.Body, true).x + 44;
        var tag = new Rect(to.center.x - (tagW / 2), to.y + 14 - ((1 - t1) * 22), tagW, 26);
        Fill(tag, new Color(0.063f, 0.071f, 0.09f, 0.78f), 13);
        Circle(new Vector2(tag.x + 16, tag.center.y), 4, Gold);
        Say(tagText, tag.x + 28, tag.center.y, 12, Text, Face.Body, true);

        // 底部居中的浮动控制栏
        var t2 = Motion.SpringEase(Seg(10.47f, 10.77f));
        Alpha = a * t2;
        var bar = new Rect(to.center.x - 210, to.yMax - 64 + ((1 - t2) * 40), 420, 48);
        Fill(bar, new Color(0.063f, 0.071f, 0.09f, 0.78f), 18);
        Stroke(bar, With(Color.white, 0.08f), 1, 18);
        var play = new Vector2(bar.x + 26, bar.center.y);
        GlowAt(play.x, play.y, 30, Gold, 0.4f);
        Gradient(new Rect(play.x - 16, play.y - 16, 32, 32), Color.Lerp(Gold, Color.white, 0.4f), Gold, 16);
        Icon(play, 16, "play", Ink);
        Say("0:42", bar.x + 52, bar.center.y, 13, Text, Face.Mono, true);
        var track = new Rect(bar.x + 96, bar.center.y - 1, bar.width - 156, 2);
        Fill(track, With(Color.white, 0.1f));
        var cp = Motion.SpringEase(Seg(10.59f, 11.17f));
        Fill(new Rect(track.x, track.y, track.width * 0.31f * cp, 2), Gold);
        Curve(new Rect(track.x, track.y - 14, track.width, 12), cp, 3, With(Gold, 0.85f));
        Say("1×", bar.xMax - 30, bar.center.y, 12, Text2, Face.Mono, true, 0);

        // 右边三张玻璃卡片
        var titles = _cardTitles;
        for (var i = 0; i < titles.Length; i++)
        {
            var c = Motion.SpringEase(Seg(10.59f + (i * 0.07f), 10.89f + (i * 0.07f)));
            Alpha = a * c;
            var card = new Rect(to.xMax - 164 + ((1 - c) * 60), to.y + 52 + (i * 60), 150, 52);
            Fill(card, new Color(0.063f, 0.071f, 0.09f, 0.72f), 12);
            Say(Ellipsize(titles[i], 10, card.width - 24), card.x + 12, card.y + 15, 10, Text3);
            if (i == 0)
            {
                Say(Lang.T("{0} 毫秒", "+12"), card.x + 12, card.y + 35, 14, Warn, Face.Mono, true);
            }
            else if (i == 1)
            {
                for (var k = 0; k < 12; k++)
                {
                    var hh = 20 * Mathf.Exp(-Mathf.Pow((k - 5.5f) / 2.4f, 2));
                    Fill(new Rect(card.x + 12 + (k * 11), card.y + 46 - hh, 8, hh), With(Gold, 0.8f), 2);
                }
            }
            else
            {
                Say("97.84%", card.x + 12, card.y + 35, 14, Text, Face.Mono, true);
            }
        }

        Alpha = a;
    }
}
