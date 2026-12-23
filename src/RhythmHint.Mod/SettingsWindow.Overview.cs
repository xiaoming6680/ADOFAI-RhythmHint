using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 设置窗口的总览标签页（2026-12-14 外观升级，用户看过示意页第二版后定：总览 + 顶栏标签页；第一版做成曲库那样的选取界面，用户说设置不是选取界面）：
/// 上面一排是当前关卡和两张常调数值的小卡片（下落速度、换手间隔），中间一行「遇到问题？」，
/// 下面七个分区，每区放这一类最常用的两三项，点分区标题进这一类的标签页（标题飞成分类页的大标题），从分类页点「总览」时标题飞回分区。
/// 一页摆全、不上下滚动（2026-12-14 用户）：分区按剩下的高度分，窗口太矮时才滚动。
/// </summary>
internal sealed partial class SettingsWindow
{
    private const float ZoneGap = 16;
    private const float HeroHeight = 164;

    private static float PageTime => Motion.Reduced ? 0.12f : Motion.Page.Duration;

    // 换页直接带入背景和控件，避免只剩标题的空白帧。标题旁的文字等它接近终点再出现。
    private static float PageOpacity(float appear)
    {
        if (Motion.Reduced)
        {
            return Motion.SpringEase(appear);
        }

        return Mathf.Lerp(0.54f, 1, Motion.SpringEase(appear / 0.74f));
    }

    private float TitleNeighborOpacity => !_flyCategory.HasValue ? 1 :
        Motion.SpringEase((Motion.Progress("page:in", PageTime) - 0.66f) / 0.34f);

    // 七个分区的悬停键（按 Category 的顺序，预先拼好）
    private static readonly string[] ZoneKeys = { "zoneLook", "zoneKeys", "zoneRules", "zoneCustom", "zoneReplay", "zoneCalib", "zoneGeneral" };

    // 同一个标题的两个端点，用左边中点对齐。0 是总览，1 是分类页；中途返回只换目标。
    private readonly record struct TitlePose(Vector2 Left, float Scale);
    private readonly TitlePose?[] _zoneTitles = new TitlePose?[Categories.Length];
    private TitlePose? _heroTitle;
    private Category? _flyCategory;
    private float _flyProgress;
    private float _flySpeed;
    private float _flyClock;

    // 下落速度变了时数字上下滚动：上一次显示的字、变的时刻、方向
    private readonly Dictionary<string, (string Text, float At, int Dir)> _rolls = new();

    /// <summary>换页时内容所在的区域：往右边的标签页走时从右边滑进来，往左从左边（精简动效时不滑）。</summary>
    private Rect PageArea(Rect body, float appear) =>
        new(body.x + Motion.Move(24 * _slideDir * (1 - Motion.SpringEase(appear, Motion.Navigation))), body.y, body.width, body.height);

    /// <param name="viewHeight">总览可见区的高度。</param>
    /// <param name="top">滚动区里内容从哪里排起（上面留白之后）。</param>
    private void Overview(Settings s, Overlay overlay, float viewHeight, float top)
    {
        // 换页时上面一排、遇到问题、每个分区各算一块，错开出现（_ui.PushStagger）
        _ui.PushStagger();
        OverviewHero(s, overlay);
        _ui.PopStagger();
        _ui.Gap(16);
        _ui.PushStagger();
        ProblemRow();
        SectionLabel(Lang.T("全部设置"));
        _ui.PopStagger();
        // 分区用可见区里剩下的高度：减去上边留白（14）、上面已经排的、下边留白（HomeBottom，和左右边距一样）
        Zones(s, overlay, viewHeight - 14 - (_ui.Y - top) - HomeBottom);
    }

    // ---------- 当前关卡和两个数值 ----------

    /// <summary>
    /// 上面一排：左边当前关卡，右边两张小卡片：下落速度（大号数字加减）、换手间隔（原来的节奏分界色带动画和滑条）。
    /// 2026-12-14 用户：换手间隔保留原来的滑条和色带动画；画面偏移的卡片和下面的校准分区重复，去掉（偏移的加减放在校准分区里）。
    /// </summary>
    private void OverviewHero(Settings s, Overlay overlay)
    {
        const float gap = 12;
        var row = _ui.Take(HeroHeight);
        var cardW = Mathf.Clamp((row.width - 360 - gap - 24) / 2, 240, 300);
        var x = row.xMax - (cardW * 2) - gap;
        LevelIdentity(s, overlay, new Rect(row.x, row.y, x - row.x - 24, row.height));
        SpeedCard(s, new Rect(x, row.y, cardW, row.height));
        GapCard(s, new Rect(x + cardW + gap, row.y, cardW, row.height));
    }

    /// <summary>
    /// 常调数值的小卡片底：很淡的白底、右上一团这一项颜色的柔光，悬停时浮起、描边染色；左上小字名字，右上当前值（可没有）。
    /// 悬停时在后方描出下落面板。返回浮起后的卡片。
    /// </summary>
    private Rect TuneCard(string id, Rect r, string label, string? value, Color color)
    {
        var hover = _ui.Hover("tune:" + id, r);
        var card = r; // 悬停不上浮（字按整像素落位，浮 3 像素时一顿一顿），只变亮、描边染色
        Fill(card, With(Color.white, 0.04f + (0.02f * hover)), 20);
        Glow(new Rect(card.xMax - (card.width * 0.72f), card.y - 12, card.width * 0.76f, card.height * 0.8f), With(color, 0.2f + (0.1f * hover)));
        Stroke(card, Mix(With(Color.white, 0.06f), With(color, 0.4f), hover), 1, 20);
        _ui.Point = OverlayPart.Lanes;
        _ui.Mark(null, card);
        _ui.Point = OverlayPart.None;
        Label(new Rect(card.x + 18, card.y + 13, card.width - 120, 24), label, 13, Text3);
        if (value != null)
        {
            Label(new Rect(card.xMax - 118, card.y + 12, 100, 26), value, 16, Text, Face.Mono, true, TextAnchor.MiddleRight);
        }

        return card;
    }

    /// <summary>下落速度：右上加减两颗圆按钮，中间大号数字（变了时上下滚动），底下一道范围条（橙色，带光）。</summary>
    private void SpeedCard(Settings s, Rect r)
    {
        var card = TuneCard("speed", r, Lang.T("下落速度"), null, Accent);
        var value = s.LaneSpeed;
        var step = 0;
        if (RoundButton("dial-:speed", new Rect(card.xMax - 84, card.y + 10, 30, 30), "minus", Accent))
        {
            step = -1;
        }

        if (RoundButton("dial+:speed", new Rect(card.xMax - 48, card.y + 10, 30, 30), "plus", Accent))
        {
            step = 1;
        }

        if (step != 0)
        {
            var next = Mathf.Clamp((float)Math.Round(value + (step * 0.05f), 2), 0.3f, 3f);
            if (!Mathf.Approximately(next, value))
            {
                // 只在点了加减时写回：没动就不碰（手改的、不在刻度上的值保持原样，同 Ui.Slider）
                _rolls["speed"] = (SpeedText(value), Time.unscaledTime, step);
                s.LaneSpeed = next;
                value = next;
            }
        }

        RollNumber("speed", new Vector2(card.x + 16, card.y + 54), SpeedText(value), "×");
        var bar = new Rect(card.x + 18, card.yMax - 28, card.width - 36, 4);
        Fill(bar, With(Color.white, 0.08f), 2);
        var t = Motion.Animate("dialbar:speed", Mathf.InverseLerp(0.3f, 3f, value), Motion.Page);
        var fill = new Rect(bar.x, bar.y, Mathf.Max(4, bar.width * t), 4);
        Glow(new Rect(fill.x - 6, fill.y - 8, fill.width + 12, 20), With(Accent, 0.4f));
        Fill(fill, Accent, 2);
    }

    private static string SpeedText(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>大号数字（40 号）：变了时旧的往上（减时往下）滑走、新的从另一边滑进来，0.28 秒；后面跟一个灰色小单位。</summary>
    private void RollNumber(string id, Vector2 at, string text, string unit)
    {
        const int size = 40;
        var num = new Rect(at.x, at.y, Measure(text, size, Face.Display, true).x + 8, 56);
        var saved = Alpha;
        if (!Motion.Reduced && _rolls.TryGetValue(id, out var roll) && Time.unscaledTime - roll.At < 0.28f)
        {
            var p = 1 - Mathf.Pow(1 - ((Time.unscaledTime - roll.At) / 0.28f), 3);
            Alpha = saved * (1 - p);
            Label(new Rect(num.x, num.y - (roll.Dir * 22 * p), num.width + 40, num.height), roll.Text, size, Text, Face.Display, true);
            Alpha = saved * p;
            Label(new Rect(num.x, num.y + (roll.Dir * 22 * (1 - p)), num.width, num.height), text, size, Text, Face.Display, true);
            Alpha = saved;
        }
        else
        {
            Label(num, text, size, Text, Face.Display, true);
        }

        Label(new Rect(num.xMax, num.y + 14, 40, 40), unit, 14, Text3, Face.Mono);
    }

    private const int OffsetNudge = 5; // 校准分区里画面偏移每按一下加减多少毫秒（细调在校准页的滑条）

    /// <summary>换手间隔：右上当前值，中间原来的节奏分界色带（带动画），底下原来的滑条（带加减）。</summary>
    private void GapCard(Settings s, Rect r)
    {
        if (!s.UsesResetWindow)
        {
            // 按拍分手看拍子，不看间隔：留着卡片的位置写明，点不动的滑条不画
            var none = TuneCard("reset", r, Lang.T("换手间隔"), string.Empty, Purple);
            Label(new Rect(none.x + 18, none.y + 46, none.width - 36, none.height - 60), Lang.T("按拍分手不使用换手间隔。"), 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);
            return;
        }

        var gap = s.ActiveResetWindowMs;
        var card = TuneCard("reset", r, Lang.T("换手间隔"), Ms(gap), Purple);
        _ui.Hue = Purple;
        FitLabel(new Rect(card.x + 18, card.y + 35, card.width - 36, 18), Lang.T("底力不足时调高"), 12, Mix(Purple, Text, 0.55f));
        SettingsArt.Ruler(new Rect(card.x + 16, card.y + 56, card.width - 32, 62), gap, string.Empty, string.Empty, string.Empty, string.Empty, compact: true);
        var moved = Mathf.RoundToInt(_ui.Slider("tileReset", new Rect(card.x + 12, card.yMax - 44, card.width - 24, 36), gap, 100, 300, 5, v => Ms(v), valueBox: false));
        if (moved != gap) s.ActiveResetWindowMs = moved;
        _ui.Hue = Accent;
    }

    private readonly List<(string Text, Color Color)> _identityTags = new();

    private static string KeyCountText(int keys) => keys switch
    {
        4 => "4K",
        6 => "6K",
        8 => "8K",
        _ => keys.ToString(CultureInfo.InvariantCulture) + "K",
    };

    /// <summary>当前关卡：关卡里写曲名和曲师（左上一颗绿点一呼一吸），关卡外写演示；下面几颗当前状态（键数、强弱拍、估算难度）。曲名太长时缩到 32 号。</summary>
    private void LevelIdentity(Settings s, Overlay overlay, Rect r)
    {
        var snapshot = overlay.Current.Snapshot;
        var inLevel = snapshot != null;
        var eyebrow = inLevel ? Lang.T("当前关卡") : Lang.T("关卡外");
        var dot = new Vector2(r.x + 4, r.y + 16);
        Circle(dot, 4, inLevel ? Ok : Text3);
        if (inLevel && !Motion.Reduced)
        {
            var p = Mathf.Repeat(Time.unscaledTime * 0.7f, 1f);
            Circle(dot, 4 + (7 * p), With(Ok, 0.3f * (1 - p)));
        }

        Label(new Rect(r.x + 16, r.y + 4, r.width - 16, 24), eyebrow, 13, Text2);
        var title = snapshot != null ? Plain(snapshot.Info.Song) : s.ShowPreview ? Lang.T("正在播放演示") : Lang.T("未进入关卡");
        title = title.Length > 0 ? title : Lang.T("当前关卡");
        var size = Measure(title, 40, Face.Display, true).x <= r.width ? 40 : 32;
        Label(new Rect(r.x - 2, r.y + 30, r.width, 56), Ellipsize(title, size, r.width, Face.Display, true), size, Text, Face.Display, true);
        var sub = snapshot != null ? Plain(snapshot.Info.Artist) : Lang.T("进入关卡后，这里显示本关的曲名与状态。");
        FitLabel(new Rect(r.x, r.y + 88, r.width, 24), sub, 14, Text2);

        var tags = _identityTags; // 复用同一个列表，不每个界面事件新建
        tags.Clear();
        tags.Add((KeyCountText(snapshot?.Fingering.Keys ?? overlay.Frame.Keys), Blue));
        if (s.AutoKeyCount)
        {
            tags.Add((Lang.T("自动选择键数"), Blue));
        }

        var accent = AccentTag(s);
        if (accent.Length > 0)
        {
            tags.Add((accent, Purple));
        }

        if (s.ShowDifficulty && snapshot is { Difficulty: { Tier: > 0 } difficulty })
        {
            tags.Add((difficulty.Official != null ? "TUF " + difficulty.Name : Lang.T("估算难度 {0}", difficulty.Name), Gold));
        }

        var x = r.x;
        foreach (var (text, color) in tags)
        {
            var w = Measure(text, 12).x + 30;
            if (x + w > r.xMax)
            {
                break;
            }

            var chip = new Rect(x, r.y + 126, w, 30);
            Fill(chip, With(Color.white, 0.05f), 10);
            Circle(new Vector2(chip.x + 13, chip.center.y), 3.5f, color);
            Label(new Rect(chip.x + 22, chip.y, w - 24, chip.height), text, 12, Text2);
            x += w + 8;
        }
    }

    /// <summary>圆形的加减按钮：半透明底，悬停时染上这一项的颜色，按下缩小一点。</summary>
    private bool RoundButton(string id, Rect r, string icon, Color color)
    {
        var clicked = _ui.Click(r, out var pressed);
        var hover = _ui.Hover(id, r);
        var shrink = Motion.Animate("round:press:" + id, pressed ? 2 : 0, Motion.Feedback);
        var c = new Rect(r.x + shrink, r.y + shrink, r.width - (shrink * 2), r.height - (shrink * 2));
        Fill(c, Mix(With(Color.white, 0.07f), With(color, 0.35f), hover), c.width / 2);
        Icon(c.center, (icon == "close" ? 19 : 16) - shrink, icon, Mix(Text2, Text, hover));
        return clicked;
    }

    /// <summary>一段内容上面的小标签，右边一道细线（照手序编辑器示意页 v2 的分组标签）。</summary>
    private void SectionLabel(string text)
    {
        var r = _ui.Take(22);
        var w = Measure(text, 13).x;
        Label(new Rect(r.x, r.y, w + 4, r.height), text, 13, Text3);
        Fill(new Rect(r.x + w + 14, r.center.y, r.width - w - 14, 1), With(Color.white, 0.07f));
        _ui.Gap(12);
    }

    // ---------- 七个分区 ----------

    /// <summary>
    /// 七个分区，四列两行：显示占上面一行的两格，按键、排键各一格；下面一行专属手序、回放、校准、通用。
    /// 两行平分 room（可见区里剩下的高度），不矮于 206（里面放得下）、不高于 236。
    /// </summary>
    private void Zones(Settings s, Overlay overlay, float room)
    {
        var colW = (_ui.Width - (ZoneGap * 3)) / 4;
        var rowH = Mathf.Clamp((room - ZoneGap) / 2, 206, 236);
        var top = _ui.Y;
        Rect Area(int col, int row, int cols) =>
            new(_ui.X + (col * (colW + ZoneGap)), top + (row * (rowH + ZoneGap)), (cols * colW) + ((cols - 1) * ZoneGap), rowH);

        Zone(Area(0, 0, 2), Category.Look, r => LookZone(s, r));
        Zone(Area(2, 0, 1), Category.Keys, r => KeysZone(s, overlay, r));
        Zone(Area(3, 0, 1), Category.Rules, r => RulesZone(s, r));
        Zone(Area(0, 1, 1), Category.Custom, r => CustomZone(s, overlay, r));
        Zone(Area(1, 1, 1), Category.Replay, r => ReplayTile(s, r));
        Zone(Area(2, 1, 1), Category.Calib, r => CalibZone(s, r));
        Zone(Area(3, 1, 1), Category.General, r => GeneralZone(s, r));
        _ui.Take((rowH * 2) + ZoneGap);
        _ui.Hue = Accent;
    }

    /// <summary>
    /// 一个分区：很淡的白底，左上角一团这一类颜色的柔光；标题行是图标块、名字和「全部 N 项」，点标题或空白处进这一类（标题飞过去）。
    /// 悬停时描边染上这一类的颜色。里面的控件先画先响应。
    /// </summary>
    private void Zone(Rect r, Category c, Action<Rect> content)
    {
        _ui.PushStagger();
        try
        {
            ZoneBody(r, c, content);
        }
        finally
        {
            _ui.PopStagger();
        }
    }

    private void ZoneBody(Rect r, Category c, Action<Rect> content)
    {
        var (icon, title, _, color) = Info(c);
        _ui.Hue = color;
        var hover = _ui.Hover(ZoneKeys[(int)c], r);
        var z = r; // 悬停不上浮，只变亮、描边染色
        Fill(z, With(Color.white, 0.035f + (0.02f * hover)), 22);
        Glow(new Rect(z.x - 90, z.y - 110, Mathf.Min(360, z.width * 1.1f), 240), With(color, 0.2f + (0.08f * hover)));
        Stroke(z, Mix(With(Color.white, 0.055f), With(color, 0.4f), hover), 1, 22);

        var tile = new Rect(z.x + 18, z.y + 16, 34, 34);
        Fill(tile, With(color, 0.2f), 11);
        Icon(tile.center, 18, icon, Color.Lerp(color, Color.white, 0.2f));
        // 标题、「试验性」标签和右边「全部 N 项」排一行，标题优先完整显示（2026-12-14 截图验收：英文「Replay」被截成「Rep...」）：
        // 放不下时先省略数量，再把试验性标记挪到下一行，最后按剩余宽度缩放文字。
        var tag = c == Category.Replay ? Lang.T("试验性") : null;
        var tagW = tag != null ? Measure(tag, 11, Face.Body, true).x + 14 + 10 : 0;
        var fullWidth = Mathf.Max(1, Measure(title, 40, Face.Display, true).x);
        var tw = fullWidth * (18f / 40f);
        var all = CatalogAllText(c);
        var aw = Measure(all, 13).x;
        var titleX = tile.xMax + 12;
        var showAll = titleX + tw + tagW + 12 <= z.xMax - 20 - aw - 16;
        var allRect = showAll ? new Rect(z.xMax - 20 - aw - 16, tile.y, aw + 18, tile.height) : new Rect(z.xMax - 20 - 18, tile.y, 18, tile.height);
        var space = allRect.x - 12 - titleX;
        var tagBelow = tag != null && tw + tagW > space;
        var shownW = Mathf.Min(tw, Mathf.Max(1, space));
        var titleRect = new Rect(titleX, tile.center.y - 12.6f - (tagBelow ? 7 : 0), shownW + 4, 25.2f);
        PageTitle(c, titleRect, title, shownW / fullWidth);

        if (tag != null)
        {
            var saved = Alpha;
            if (_flyCategory == c)
            {
                Alpha *= TitleNeighborOpacity;
            }

            if (tagBelow)
            {
                Label(new Rect(titleX, titleRect.yMax - 3, space, 14), tag, 11, Warn, bold: true); // 标题下面一行，只写字不画底，省地方
            }
            else
            {
                Ui.Tag(new Vector2(titleRect.x + shownW + 10, tile.center.y - 10), tag, Warn);
            }

            Alpha = saved;
        }

        if (showAll)
        {
            Label(new Rect(allRect.x, allRect.y, aw + 4, allRect.height), all, 13, Mix(Text3, color, hover));
        }

        Icon(new Vector2(allRect.xMax - 4 + Motion.Move(2 * hover), allRect.center.y), 14, "right", Mix(Text3, color, hover));

        content(new Rect(z.x + 20, z.y + 62, z.width - 40, z.height - 62 - 16));
        if (_ui.Click(z))
        {
            Open(c, null);
        }
    }

    private void LookZone(Settings s, Rect r)
    {
        var w = (r.width - 20) / 3;
        if (TileToggle("lanes", new Rect(r.x, r.y, w, 34), "lanes", Lang.T("下落面板"), s.ShowLanes))
        {
            s.ShowLanes = !s.ShowLanes;
        }

        if (TileToggle("taiko", new Rect(r.x + w + 10, r.y, w, 34), "drum", Lang.T("太鼓条"), s.ShowTaiko))
        {
            s.ShowTaiko = !s.ShowTaiko;
        }

        if (TileToggle("bpm", new Rect(r.x + ((w + 10) * 2), r.y, w, 34), "gauge", Lang.T("BPM 框"), s.ShowBpm))
        {
            s.ShowBpm = !s.ShowBpm;
        }

        var half = (r.width - 28) / 2;
        var labels = TileLabels();
        var pos = labels.Pos;
        var shapes = labels.Shapes;
        var y = r.y + 46;
        var side = _ui.Segmented("pos", TileRow(new Rect(r.x, 0, half, 0), y, 36, Lang.T("位置"), Mathf.Min(half - 60, Ui.SegmentedWidth(pos))), pos,
            s.LanesInCenter ? 1 : s.LanesOnRight ? 2 : 0);
        s.LanesInCenter = side == 1;
        s.LanesOnRight = side == 2;
        var shape = _ui.Segmented("shape", TileRow(new Rect(r.x + half + 28, 0, half, 0), y, 36, Lang.T("样式"), Mathf.Min(half - 60, Ui.SegmentedWidth(shapes))), shapes,
            s.ArrowNotes ? 2 : s.BallNotes ? 1 : 0);
        if (shape != (s.ArrowNotes ? 2 : s.BallNotes ? 1 : 0))
        {
            s.RoundNotes = shape == 1;
            s.NoteShape = shape == 2 ? 1 : 0;
        }

        var arrows = Arrows;
        var dir = TileRow(new Rect(r.x, 0, half, 0), y + 46, 36, Lang.T("音符方向"), Ui.SegmentedWidth(arrows));
        s.NotesUpward = _ui.Segmented("tileDir", dir, arrows, s.NotesUpward ? 1 : 0) == 1;

        // 面板缩放（2026-12-14 用户：音符方向右边这块空着，放一条整体的缩放条）：同一行左边名字，右边一条不带加减的滑条、最右写当前倍数
        var scale = TileRow(new Rect(r.x + half + 28, 0, half, 0), y + 46, 36, Lang.T("面板缩放"), half - 84);
        Label(new Rect(scale.xMax - 46, scale.y, 46, scale.height), Times(s.UiScale), 12, Text, Face.Mono, true, TextAnchor.MiddleRight);
        s.UiScale = _ui.Slider("tileScale", new Rect(scale.x, scale.y, scale.width - 54, scale.height), s.UiScale, 0.5f, 2f, 0.05f, Times, compact: true,
            valueBox: false, solo: true);
    }

    private static readonly string[] Arrows = { "↓", "↑" };
    private (string[] Pos, string[] Shapes, string[] Modes, string[] Accents) _tileLabels;
    private string? _tileLabelsLanguage;

    /// <summary>拼板里分段选择的选项文字：界面语言没变时不重建（原来每帧新建几个数组，2026-12-14 验收）。</summary>
    private (string[] Pos, string[] Shapes, string[] Modes, string[] Accents) TileLabels()
    {
        if (!string.Equals(_tileLabelsLanguage, Lang.Current, StringComparison.Ordinal))
        {
            _tileLabelsLanguage = Lang.Current;
            _tileLabels = (new[] { Lang.T("左边"), Lang.T("中间"), Lang.T("右边") }, new[] { Lang.T("横条"), Lang.T("圆形"), Lang.T("箭头") },
                new[] { Lang.T("自动"), "4K", "6K", "8K" }, new[] { Lang.T("关闭"), Lang.T("中"), Lang.T("高力度") });
        }

        return _tileLabels;
    }

    private string _overviewLabels = string.Empty;
    private string[] _overviewCaps = Array.Empty<string>();

    private void KeysZone(Settings s, Overlay overlay, Rect r)
    {
        var modes = TileLabels().Modes;
        var selected = s.AutoKeyCount ? 0 : Array.IndexOf(KeyLayout.Modes, s.KeyCount) + 1;
        var picked = _ui.Segmented("keyn", new Rect(r.x, r.y, r.width, 36), modes, selected);
        if (picked != selected)
        {
            SetKeyCount(s, picked);
        }

        var count = overlay.Frame.Keys;
        var labels = s.KeyLabelsFor(count);
        if (_overviewLabels != labels || _overviewCaps.Length != count)
        {
            _overviewLabels = labels;
            _overviewCaps = Array.ConvertAll(KeyBindings.Split(labels, count), KeyBindings.Display);
        }
        var keys = _overviewCaps;
        var capW = Mathf.Min(40, (r.width - ((keys.Length - 1) * 6) - 12) / keys.Length);
        var x = r.x;
        for (var i = 0; i < keys.Length; i++)
        {
            SettingsArt.Cap(new Rect(x, r.y + 56, capW, 38), keys[i], false, keys[i].Length > 2 ? 11 : 14);
            x += capW + 6 + (i == (keys.Length / 2) - 1 ? 12 : 0);
        }
    }

    private void RulesZone(Settings s, Rect r)
    {
        var (_, _, right, left) = Hands(s);
        var hands = new[] { right, left };
        var seg = TileRow(r, r.y, 36, Lang.T("惯用手"), Mathf.Min(r.width - 70, Ui.SegmentedWidth(hands)));
        s.LeftHanded = _ui.Segmented("hand", seg, hands, s.LeftHanded ? 1 : 0) == 1;
        if (s.ClassicStyle is { } style)
        {
            // 旧排法没有强弱拍：这一行写现在的排法，点一下去排键页换
            var name = PlanName(style);
            var button = TileRow(r, r.y + 50, 36, Lang.T("排法"), Mathf.Min(r.width - 70, Ui.ButtonWidth(name, "right")));
            if (_ui.Button("tilePlan", button, Ellipsize(name, 14, button.width - 50), "right"))
            {
                Open(Category.Rules, null, "plan");
            }
        }
        else if (AccentApplies(s))
        {
            var accents = TileLabels().Accents;
            var row = TileRow(r, r.y + 50, 36, Lang.T("强弱拍"), Mathf.Min(r.width - 70, Ui.SegmentedWidth(accents)));
            s.Accent = (AccentStrength)_ui.Segmented("tileAccent", row, accents, (int)s.Accent);
        }
    }

    private void CustomZone(Settings s, Overlay overlay, Rect r)
    {
        // 点「编辑本关手序」的结果（不在关卡里、打开失败、已打开）显示在说明文字的位置，说明文字先淡出（2026-12-13 用户：首页这里点了没有任何提示）
        var status = new Rect(r.x, r.y, r.width, 40);
        var shown = _ui.FeedbackAt(overlay.Feedback, Overlay.EditorArea, status);
        FitLabel(status, overlay.FingeringStatus, 13, With(Text3, 1 - shown));
        var sw = new Rect(r.xMax - 46, r.y + 54, 46, 26);
        FitLabel(new Rect(r.x, r.y + 50, r.width - 56, 34), Lang.T("使用专属手序"), 14, Text2);
        s.UseCustomFingering = _ui.SwitchControl("useCustom", sw, new Rect(r.x, r.y + 50, r.width, 34), s.UseCustomFingering);
        var label = overlay.EditorLabel;
        if (_ui.Button("tileEditor", new Rect(r.x, r.yMax - 38, r.width, 38), label, "edit"))
        {
            overlay.OpenEditor();
        }
    }

    /// <summary>校准分区：画面偏移（右边两颗加减圆按钮，每下 <see cref="OffsetNudge"/> 毫秒）、关卡外播放演示。</summary>
    private void CalibZone(Settings s, Rect r)
    {
        var step = 0;
        if (RoundButton("dial-:offset", new Rect(r.xMax - 60, r.y + 3, 28, 28), "minus", Teal))
        {
            step = -1;
        }

        if (RoundButton("dial+:offset", new Rect(r.xMax - 28, r.y + 3, 28, 28), "plus", Teal))
        {
            step = 1;
        }

        if (step != 0)
        {
            s.VisualOffsetMs = Mathf.Clamp(s.VisualOffsetMs + (step * OffsetNudge), -200, 200);
        }

        var value = Signed(s.VisualOffsetMs);
        var vw = Measure(value, 15, Face.Mono, true).x;
        FitLabel(new Rect(r.x, r.y, r.width - 76 - vw, 34), Lang.T("画面偏移"), 14, Text2);
        Label(new Rect(r.x, r.y, r.width - 70, 34), value, 15, Text, Face.Mono, true, TextAnchor.MiddleRight);
        var sw = new Rect(r.xMax - 46, r.y + 54, 46, 26);
        FitLabel(new Rect(r.x, r.y + 50, r.width - 56, 34), Lang.T("关卡外播放演示"), 14, Text2);
        s.ShowPreview = _ui.SwitchControl("tilePreview", sw, new Rect(r.x, r.y + 50, r.width, 34), s.ShowPreview);
    }

    private void GeneralZone(Settings s, Rect r)
    {
        var lang = new Rect(r.x, r.y, r.width, 36);
        var hover = _ui.Hover("tileLang", lang);
        Fill(lang, With(Color.white, 0.05f + (0.03f * hover)), 12);
        Icon(new Vector2(lang.x + 18, lang.center.y), 15, "globe", _ui.Hue);
        FitLabel(new Rect(lang.x + 34, lang.y, lang.width - 42, lang.height), LanguageName(s), 14, Text);
        if (_ui.Click(lang))
        {
            Open(Category.General, null, "lang");
        }

        var modes = new[] { Lang.T("完整"), Lang.T("精简") };
        var seg = TileRow(r, r.y + 50, 36, Lang.T("界面动效"), Mathf.Min(r.width - 90, Ui.SegmentedWidth(modes)));
        MotionChoice(s, "tileMotion", seg, modes);
    }

    private void MotionChoice(Settings s, string id, Rect r, string[] modes)
    {
        var choice = _ui.Segmented(id, r, modes, s.ReduceMotion ? 1 : 0, out var clicked);
        if (clicked) s.SelectMotion(choice == 1);
    }

    // ---------- 标题飞行 ----------

    private void BeginFly(Category category, bool hasSource)
    {
        if (!hasSource || !Visible || Motion.Reduced || _wizard >= 0)
        {
            _flyCategory = null;
            return;
        }

        if (_flyCategory != category)
        {
            _flyProgress = _view == View.Home ? 0 : 1;
            _flySpeed = 0;
        }

        _flyCategory = category;
        _flyClock = Motion.Now;
        _slideDir = 0;
    }

    /// <summary>只记录实际画出来的位置。移动期间这一处留空，最上层画唯一一份字，与卡片进场的透明度无关。</summary>
    private void PageTitle(Category category, Rect rect, string text, float scale)
    {
        if (!Repaint)
        {
            return;
        }

        var left = new Vector2(rect.x, rect.center.y);
        var pose = new TitlePose(_ui.ToWindow(left), scale);
        if (NeedsDraw)
        {
            var visible = _ui.Clip.Contains(left);
            if (_view == View.Home)
            {
                _zoneTitles[(int)category] = visible ? pose : null;
            }
            else
            {
                _heroTitle = visible ? pose : null;
            }

            if (_flyCategory == category)
            {
                if (visible && !Motion.Reduced)
                {
                    return;
                }

                _flyCategory = null;
            }
        }

        DrawTitle(text, left, pose);
    }

    // 静止和移动共用同一套 40 号字形，避免落到卡片时突然换字号和字距。
    private void DrawTitle(string text, Vector2 left, TitlePose pose)
    {
        var saved = GUI.matrix;
        var pivot = (Vector3)(_rect.position + pose.Left);
        // 字形先排在整数像素上，矩阵负责剩下的小数位，慢速收尾也不会逐像素跳。
        var pixel = new Vector2(Mathf.Round(left.x), Mathf.Round(left.y));
        var origin = pivot + (Vector3)(pixel - left);
        GUI.matrix = saved * Matrix4x4.Translate(pivot) * Matrix4x4.Scale(new Vector3(pose.Scale, pose.Scale, 1)) * Matrix4x4.Translate(-origin);
        Label(new Rect(pixel.x, pixel.y - 28, 900, 56), text, 40, Text, Face.Display, true);
        GUI.matrix = saved;
    }

    private void DrawFly()
    {
        if (!Repaint || _flyCategory is not { } c)
        {
            return;
        }

        if (Searching || _wizard >= 0 || _zoneTitles[(int)c] is not { } zone || _heroTitle is not { } hero)
        {
            _flyCategory = null;
            return;
        }

        var now = Motion.Now;
        var target = _view == View.Home ? 0f : 1f;
        Motion.TitleFly.Step(ref _flyProgress, ref _flySpeed, target, now - _flyClock);
        _flyClock = now;
        var t = _flyProgress;
        if (Mathf.Abs(t - target) < 0.0001f && Mathf.Abs(_flySpeed) < 0.001f && Motion.Progress("page:in", PageTime) >= 1)
        {
            t = target;
            _flyCategory = null; // 这一帧仍要画，下一帧才交给页内标题
        }

        // 进度和速度都沿同一条弧线续接，包括回弹和中途反向。
        var at = Motion.Arc(zone.Left, hero.Left, t);
        DrawTitle(Info(c).Title, at, new TitlePose(at, Mathf.LerpUnclamped(zone.Scale, hero.Scale, t)));
    }

    private static readonly Dictionary<string, string> PlainTexts = new();

    /// <summary>去掉关卡里的富文本标签：按原文记下结果（总览每帧都画曲名、曲师，原来每帧跑一遍正则，2026-12-14 验收）。</summary>
    private static string Plain(string text)
    {
        text ??= string.Empty;
        if (!PlainTexts.TryGetValue(text, out var plain))
        {
            if (PlainTexts.Count > 256)
            {
                PlainTexts.Clear();
            }

            plain = Regex.Replace(text, "<[^>]*>", string.Empty).Trim();
            PlainTexts[text] = plain;
        }

        return plain;
    }
}
