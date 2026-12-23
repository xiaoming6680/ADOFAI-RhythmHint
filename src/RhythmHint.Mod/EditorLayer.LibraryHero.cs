using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 曲库右边的主角区（照示意页 v2 的 .hero2 还原）：圆角大封面（底下托着一团这一关的颜色），右边估算难度（TUF 图标、试验性）、大标题、曲师和谱师、
/// 几个数字（BPM、时长、次按键、份手序）；下面一排本关手序卡片（头像、文件名、状态，选中的绿色描边加勾），最后是唯一的主按钮「开始编辑」
/// （绿色渐变带光）、两行说明和右边的次要操作（在文件夹中显示、删除）。
/// 动效：封面由大到正常、由淡到实，标题从左往右擦出来，数字往上数，卡片一张张滑进来，主按钮最后亮起；精简动效时只淡入。
/// 封面右侧的信息块底部是试听行。播放、暂停及在试听片段内定位见 EditorLayer.Preview。
/// </summary>
internal sealed partial class EditorLayer
{
    /// <summary>手序卡片的大小和间距（示意页 .fc：252×146，间距 16）。</summary>
    private const float CardW = 252;

    private int _cardPage;
    private readonly Dictionary<(string Name, int Width), string> _cardLabels = new();

    // 同名副本的 (2)、(3) 在末尾，留出后缀并按完整字符截断。只在首次显示或宽度变化时计算。
    private string CardLabel(string name, float width)
    {
        var key = (name, Mathf.FloorToInt(width));
        if (_cardLabels.TryGetValue(key, out var cached)) return cached;
        var text = Path.GetFileNameWithoutExtension(name);
        if (Measure(text, 12).x > width)
        {
            var starts = StringInfo.ParseCombiningCharacters(text);
            var lo = 0;
            var hi = starts.Length - 1;
            string Shorten(int count)
            {
                var tail = count / 2;
                var end = tail == 0 ? "" : text.Substring(starts[starts.Length - tail]);
                return text.Substring(0, starts[count - tail]).TrimEnd() + "…" + end;
            }

            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (Measure(Shorten(mid), 12).x <= width) lo = mid;
                else hi = mid - 1;
            }
            text = Shorten(lo);
        }

        if (_cardLabels.Count >= 256) _cardLabels.Clear();
        return _cardLabels[key] = text;
    }
    private const float CardH = 146;

    private const float CardGap = 16;
    private static readonly int[] TitleSizes = { 68, 60, 52, 46, 40, 36 };

    private void ChangeCardPage(int page)
    {
        _cardPage = page;
        _libCard = null;
    }

    /// <summary>
    /// 主角区：since 是这一关开始搭的时间（各块按先后错开），live 为假时是淡出中的上一关（不记封面位置、不响应）。
    /// </summary>
    private void Hero(LibEntry entry, Rect r, float since, bool live)
    {
        if (live && _libCardFor != entry.Path)
        {
            _libCard = null; // 换了关卡：上一关点过的卡片作废
            _libCardFor = entry.Path;
            _cardPage = 0;
        }

        float B(float delay, float duration = 0.55f) => live ? Build(since, delay, duration) : 1;

        var size = Mathf.Min(340, r.width * 0.32f, r.height * 0.36f);
        var cover = new Rect(r.x, r.y + 54, size, size);
        if (live)
        {
            _heroCover = cover;
        }

        // 封面：底下托着一团这一关的颜色；由大到正常、由淡到实；正在从编辑页飞回来时先不画（飞到了再出现）
        var pc = B(0, 0.6f);
        if (!(live && _coverMoving && !_flightToEdit))
        {
            var a = Alpha;
            Alpha = a * pc;
            Glow(new Rect(cover.x - 90, cover.y + (cover.height * 0.3f), cover.width + 180, cover.height * 1.0f), With(entry.Hue, 0.4f));
            var matrix = GUI.matrix;
            if (pc < 1 && !Motion.Reduced)
            {
                GUIUtility.ScaleAroundPivot(Vector2.one * Mathf.Lerp(1.06f, 1, pc), cover.center);
            }

            CoverArt(cover, entry.Level?.Cover, entry.Hue, entry.Level?.CoverTried == true ? entry.Level.Points : null, 28);
            GUI.matrix = matrix;
            Alpha = a;
        }

        // 快速滚动时，上一首没来得及出现的文字和按钮不在退场时突然完整画出来。
        if (!live && !Motion.Reduced && _heroPrevAge < 0.12f) return;
        HeroInfo(entry, new Rect(cover.xMax + 44, cover.y, r.xMax - cover.xMax - 44, cover.height), since, live);

        if (!live && !Motion.Reduced && _heroPrevAge < 0.28f) return;
        // 本关手序：每份一张卡片，最后一张是新建；一张张从右边滑进来
        var cards = CardsFor(entry);
        var y = cover.yMax + 58;
        var pl = B(0.28f, 0.5f);
        var lineY = y;
        Shifted(0, 0, pl, () =>
        {
            var label = Lang.T("本关手序");
            var lw = Measure(label, 12).x;
            Label(new Rect(r.x, lineY, lw + 4, 18), label, 12, Text3);
            Fill(new Rect(r.x + lw + 14, lineY + 9, (r.width - lw - 14) * pl, 1), With(Color.white, 0.07f));
        });
        y += 32;
        var cardW = Mathf.Min(CardW, (r.width - (3 * CardGap)) / 4);
        var fit = Mathf.Max(1, (int)((r.width + CardGap) / (cardW + CardGap)));
        var count = Math.Max(1, fit - 1);
        var pages = Math.Max(1, (cards.Count + count - 1) / count);
        var used = InUseFile(entry);
        if (live)
        {
            if (_libCard is { Length: > 0 } && !cards.Exists(c => c.Name == _libCard)) _libCard = null;
            _cardPage = Math.Min(_cardPage, pages - 1);
            if (pages > 1)
            {
                var controls = new Rect(r.xMax - 134, lineY - 10, 134, 36);
                Fill(controls, new Color(0.08f, 0.08f, 0.09f, 1), 14);
                if (_ui.Button("handPrev", new Rect(controls.x, controls.y, 36, 36), "", "prev", ButtonKind.Ghost))
                    ChangeCardPage((_cardPage + pages - 1) % pages);
                if (_ui.Button("handNext", new Rect(controls.xMax - 36, controls.y, 36, 36), "", "next", ButtonKind.Ghost))
                    ChangeCardPage((_cardPage + 1) % pages);
                Label(controls, $"{_cardPage + 1} / {pages}", 13, Text2, anchor: TextAnchor.MiddleCenter);
            }
        }

        var offset = live ? _cardPage * count : 0;
        var shown = Mathf.Min(cards.Count - offset, count);
        for (var i = 0; i <= shown; i++)
        {
            var pi = B(0.32f + (i * 0.06f), 0.5f);
            var card = new Rect(r.x + (i * (cardW + CardGap)), y, cardW, CardH);
            if (i < shown)
            {
                var file = cards[offset + i];
                var selected = _libCard == file.Name || (_libCard == null && used.Length > 0 && string.Equals(used, file.Name, StringComparison.OrdinalIgnoreCase));
                Shifted(30 * (1 - pi), 0, pi, () => FingeringCard(entry, file, card, selected, live));
            }
            else
            {
                Shifted(30 * (1 - pi), 0, pi, () => NewCard(card, _libCard == string.Empty, live));
            }
        }

        y += CardH;

        // 这一关有没保存的修改：提示开始编辑后接着改（示意页 .resume）
        if (_session != null && SamePath(_session.LevelPath, entry.Path) && _session.Dirty)
        {
            var pr = B(0.4f, 0.5f);
            var ry = y + 18;
            Shifted(0, 0, pr, () =>
            {
                Icon(new Vector2(r.x + 9, ry + 10), 17, "alert", Warn);
                Label(new Rect(r.x + 26, ry, r.width - 26, 20), Lang.T("本关有未保存的修改，开始编辑后可继续编辑。"), 14, Mix(Warn, Text, 0.35f));
            });
        }

        // 保留提示行高度，换到有草稿的关卡时主按钮不跳位。
        HeroActions(entry, new Rect(r.x, y + 90, r.width, 64), B(0.44f, 0.5f), live);
    }

    /// <summary>长标题断成两行：第一行尽量多放（优先在空格处断），第二行放不下时末尾加省略号。</summary>
    private static (string First, string Second) SplitTitle(string title, int size, float width)
    {
        if (title.Length == 0) return (string.Empty, string.Empty);
        var cut = FittingPrefix(title, size, width, Face.Display);
        if (cut == 0) cut = char.IsSurrogatePair(title, 0) ? 2 : 1;

        var space = title.LastIndexOf(' ', Mathf.Max(0, cut - 1));
        if (space > cut / 2)
        {
            cut = space;
        }

        var rest = title.Substring(cut).TrimStart();
        return (title.Substring(0, cut).TrimEnd(), Ellipsize(rest, size, width, Face.Display));
    }

    /// <summary>封面右边：估算难度一行、大标题（太长时缩小字号，再放不下换两行）、曲师和谱师、几个数字。整块和封面底边对齐（示意页 align-items:flex-end）。</summary>
    private void HeroInfo(LibEntry entry, Rect r, float since, bool live)
    {
        float B(float delay, float duration = 0.55f) => live ? Build(since, delay, duration) : 1;

        // 1920×1080 时和原型一样底部对齐。窄屏或双行曲名优先压缩间距，始终为试听保留独立一行。
        if (live && !Motion.Reduced && since != _pageAt && Now - since < 0.12f)
        {
            // 连滚时复用列表已经排好的字号，右侧仍显示当前曲名，不排刚刚掠过的每一首的详情。
            if (_browsingFast && Repaint)
            {
                var ink = With(Text, 1 - Settle(Phase(since, 0.08f, 0.12f)));
                Label(new Rect(r.x, r.center.y - 24, r.width, 48), Ellipsize(entry.Song, 25, r.width, Face.Display), 25, ink, Face.Display);
            }
            return;
        }
        if (entry.TitleWidth != r.width)
        {
            entry.TitleWidth = r.width;
            entry.Title = entry.Song;
            entry.Subtitle = null;
            foreach (var size in TitleSizes)
            {
                entry.TitleSize = size;
                entry.TitleHeight = Mathf.Ceil(size * 1.06f);
                if (Measure(entry.Song, size, Face.Display, true).x <= r.width) break;
            }
            if (Measure(entry.Song, entry.TitleSize, Face.Display, true).x > r.width)
            {
                entry.TitleSize = 34;
                (entry.Title, entry.Subtitle) = SplitTitle(entry.Song, entry.TitleSize, r.width - 10);
                entry.TitleHeight = 84;
            }
        }
        var title = entry.Title;
        var titleSize = entry.TitleSize;
        var titleH = entry.TitleHeight;
        var second = entry.Subtitle;
        var stats = Metrics(entry);
        var difficulty = DifficultyOf(entry);
        var eyebrow = Main.Settings.ShowDifficulty || entry.Current;
        var listen = entry.Level != null;
        var fixedHeight = (eyebrow ? 40 : 0) + titleH + 26 + 50 + (listen ? 46 : 0);
        var space = Mathf.Clamp((r.height - 6 - fixedHeight) / ((eyebrow ? 18 : 0) + 14 + 30 + (listen ? 30 : 0)), 0.15f, 1);
        var blockH = fixedHeight + ((eyebrow ? 18 : 0) + 14 + 30 + (listen ? 30 : 0)) * space;
        var y = r.yMax - 6 - blockH;

        if (eyebrow)
        {
            var pe = B(0.08f, 0.45f);
            var ey = y;
            var noHits = difficulty.Tier <= 0 && _library.NoHits(entry.Path);
            Shifted(18 * (1 - pe), 0, pe, () => Eyebrow(entry, difficulty, noHits, new Rect(r.x, ey, r.width, 40)));
            y += 40 + 18 * space;
        }

        var pt = live ? Settle(Phase(since, 0.12f, 0.55f)) : 1;
        if (second != null)
        {
            var ty = y;
            var line1 = title;
            var line2 = second;
            Shifted(18 * (1 - pt), 0, pt, () =>
            {
                Label(new Rect(r.x - 2, ty, r.width + 4, 42), line1, 34, Text, Face.Display);
                Label(new Rect(r.x - 2, ty + 42, r.width + 4, 42), line2, 34, Text, Face.Display);
            });
        }
        else
        {
            Wipe(new Rect(r.x - 2, y, r.width + 4, titleH), title, titleSize, Text, Face.Display, pt, bold: true);
        }

        y += titleH + 14 * space;
        var pb = B(0.2f, 0.5f);
        var by = y;
        Shifted(18 * (1 - pb), 0, pb, () =>
        {
            var x = r.x;
            if (entry.Artist.Length > 0)
            {
                var aw = Mathf.Min(Measure(entry.Artist, 18, Face.Display).x, r.width * 0.55f);
                Label(new Rect(x, by, aw + 4, 26), Ellipsize(entry.Artist, 18, aw, Face.Display), 18, Text2, Face.Display);
                x += aw + 22;
            }

            if (entry.Charter.Length > 0 && x < r.xMax - 60)
            {
                var label = Lang.T("谱师");
                var lw = Measure(label, 18, Face.Display).x;
                Label(new Rect(x, by, lw + 4, 26), label, 18, Text3, Face.Display);
                var cw = r.xMax - x - lw - 8;
                Label(new Rect(x + lw + 8, by, cw, 26), Ellipsize(entry.Charter, 18, cw, Face.Display), 18, Text2, Face.Display);
            }
        });
        y += 26 + 30 * space;

        // 数字：往上数
        var count = live ? Settle(Phase(since, 0.24f, 0.9f)) : 1;
        var ps = B(0.22f, 0.5f);
        var sy = y;
        Shifted(0, 0, ps, () =>
        {
            var x = r.x;
            foreach (var (value, format, label) in stats)
            {
                var text = format(value * count);
                var vw = Mathf.Max(Measure(format(value), 26, Face.Display, true).x, Measure(label, 12).x);
                Label(new Rect(x, sy, vw + 6, 34), text, 26, Text, Face.Display, true);
                Label(new Rect(x, sy + 34, vw + 6, 18), label, 12, Text3);
                x += vw + 40;
            }
        });

        if (listen)
        {
            var lp = B(0.26f, Motion.Panel.Duration);
            var row = new Rect(r.x, r.yMax - 52, r.width, 46);
            Shifted(18 * (1 - lp), 0, lp, () => ListenRow(entry, row, live));
        }
    }

    /// <summary>标明难度来源。仅本地估算带「试验性」，区间评级保留完整范围。</summary>
    private static void Eyebrow(LibEntry entry, LevelDifficulty difficulty, bool noHits, Rect r)
    {
        var x = r.x;
        if (Main.Settings.ShowDifficulty)
        {
            if (difficulty.Tier > 0)
            {
                TierIcon(new Rect(x, r.y, 40, 40), difficulty.Tier, official: difficulty.Official);
                x += 52;
                var label = difficulty.Official != null ? Lang.T("TUF 评级") : Lang.T("估算难度");
                var lw = Measure(label, 14).x;
                Label(new Rect(x, r.y, lw + 4, r.height), label, 14, Text2);
                var name = difficulty.Name;
                var nw = Measure(name, 13, Face.Mono, true).x;
                Label(new Rect(x + lw + 6, r.y, nw + 4, r.height), name, 13, Text2, Face.Mono, true);
                x += lw + 6 + nw + 12;
                if (difficulty.Official == null) x += Ui.Tag(new Vector2(x, r.center.y - 10), Lang.T("试验性"), Warn) + 10;
            }
            else
            {
                var none = noHits ? Lang.T("无可按砖块") : Lang.T("尚未估算难度");
                Label(new Rect(x, r.y, Measure(none, 14).x + 4, r.height), none, 14, Text3);
                x += Measure(none, 14).x + 14;
            }
        }

        if (entry.Current)
        {
            Ui.Tag(new Vector2(x, r.center.y - 10), Lang.T("当前关卡"), Ok);
        }
    }

    /// <summary>
    /// 这一关的几个数字：BPM（关卡设置）、时长、次按键（游戏里载入过或有回放时才知道），不知道按键数时退回关卡文件里的砖数；份手序。
    /// 每项是（值、怎么写、标签），值从 0 往上数时也用同一种写法。
    /// </summary>
    private List<(float Value, Func<float, string> Format, string Label)> Metrics(LibEntry entry)
    {
        var stats = _library.StatsOf(entry.Path);
        if (stats.Seconds <= 0 && entry.Level != null && entry.Level == _previewLevel && _preview.Duration > 0)
            stats = new LevelStats(stats.Tier, _preview.Duration, stats.Hits);
        var key = (stats, CardsFor(entry).Count);
        if (entry.Metrics != null && key == entry.MetricsKey) return entry.Metrics;
        entry.MetricsKey = key;
        var list = entry.Metrics = new List<(float, Func<float, string>, string)>();
        var header = entry.Level?.Header;
        if (header != null && header.Bpm > 0)
        {
            var whole = header.Bpm % 1 == 0;
            list.Add(((float)header.Bpm, v => Math.Round(v, whole ? 0 : 1).ToString(CultureInfo.InvariantCulture), "BPM"));
        }

        if (stats.Seconds > 0)
        {
            list.Add(((float)stats.Seconds, v => $"{(int)v / 60}:{(int)v % 60:00}", Lang.T("时长")));
        }

        if (stats.Hits > 0)
        {
            list.Add((stats.Hits, v => Mathf.RoundToInt(v).ToString("N0", CultureInfo.InvariantCulture), Lang.T("次按键")));
        }
        else if (header != null && header.Tiles > 0)
        {
            list.Add((header.Tiles, v => Mathf.RoundToInt(v).ToString("N0", CultureInfo.InvariantCulture), Lang.T("块砖")));
        }

        list.Add((key.Item2, v => Mathf.RoundToInt(v).ToString(CultureInfo.InvariantCulture), Lang.T("份手序")));
        return list;
    }

    /// <summary>游戏这一关正在用的手序文件名（只认得出现在所在的关卡）；不知道为空串。</summary>
    private static string InUseFile(LibEntry entry) =>
        entry.Current && Main.Overlay?.Current.Snapshot is { } snapshot ? snapshot.Fingering.UsedFile : string.Empty;

    /// <summary>
    /// 一份手序的卡片（示意页 .fc）：头像（作者名首字，颜色按名字定）、作者、键数，文件名，底下一行状态；
    /// 选中的绿色渐变打底、绿色描边、右上角一个勾；悬停时底色变亮（不上浮：字按整像素落位，浮两三个像素会一顿一顿）。
    /// </summary>
    private void FingeringCard(LibEntry entry, FingeringCandidate file, Rect r, bool selected, bool live)
    {
        var hover = live ? _ui.Hover("card" + file.Name, r) : 0;
        var lit = live ? Motion.Animate("ed:card:" + file.Name, selected ? 1 : 0, Motion.Feedback) : (selected ? 1 : 0);
        Fill(r, With(Color.white, (0.045f + (0.025f * hover)) * (1 - lit)), 20);
        if (lit > 0.01f)
        {
            var a = Alpha;
            Alpha = a * lit;
            Gradient(r, With(Ok, 0.2f), With(Ok, 0.05f), 20);
            Alpha = a;
        }

        Stroke(r, Color.Lerp(With(Color.white, 0.07f + (0.05f * hover)), new Color(0.49f, 0.94f, 0.71f, 0.75f), lit), 1 + (0.5f * lit), 20);

        // 作者去掉标签和空白后可能是空的（全是空白、或整个被尖括号包住，如 <Rain>）：那时写「未署名」（2026-12-14 主会话审查：原来取首字越界，编辑器被关掉）
        var plainAuthor = CleanAuthor(file.File.Author);
        var author = plainAuthor.Length > 0 ? plainAuthor : Lang.T("未署名");
        var avatar = new Vector2(r.x + 20 + 17, r.y + 18 + 17);
        Circle(avatar, 17, AvatarColor(author));
        Label(new Rect(avatar.x - 17, avatar.y - 17, 34, 34), System.Globalization.StringInfo.GetNextTextElement(author).ToUpperInvariant(), 14, new Color(0.04f, 0.04f, 0.04f), Face.Body, true,
            TextAnchor.MiddleCenter);
        var keys = file.File.Keys + "K";
        var kw = Measure(keys, 12, Face.Mono, true).x + 14;
        var nameW = r.width - 40 - 34 - 11 - kw - 8;
        Label(new Rect(avatar.x + 17 + 11, avatar.y - 14, nameW, 28), Ellipsize(author, 15, nameW, Face.Body, true), 15, Text, bold: true);
        if (lit < 0.99f)
        {
            var a = Alpha;
            Alpha = a * (1 - lit);
            LibKey(new Rect(r.xMax - 20 - kw, avatar.y - 11, kw, 22), keys, Text2, With(Color.white, 0.08f));
            Alpha = a;
        }

        if (lit > 0.01f)
        {
            var tick = new Vector2(r.xMax - 14 - 11, r.y + 14 + 11);
            Circle(tick, 11 * lit, Ok);
            Icon(tick, 13 * lit, "check", Ink);
        }

        if (live) _ui.KeyTip("handFile" + file.Name, r, file.Name);
        Label(new Rect(r.x + 20, avatar.y + 17 + 10, r.width - 40, 20), CardLabel(file.Name, r.width - 40), 12, Text3);
        var (text, color) = CardState(entry, file);
        var sy = r.yMax - 18 - 10;
        Circle(new Vector2(r.x + 24, sy), 4, color);
        var statusWidth = r.width - 54 - (lit > 0.5f ? kw : 0);
        Label(new Rect(r.x + 34, sy - 10, statusWidth, 20), Ellipsize(text, 13, statusWidth), 13, Text2);
        if (lit > 0.5f)
        {
            Label(new Rect(r.xMax - 20 - kw, sy - 10, kw, 20), keys, 12, Text3, Face.Mono, true, TextAnchor.MiddleRight);
        }

        if (live && _ui.Click(r))
        {
            _libCard = selected && _libCard != null ? null : file.Name;
        }
    }

    /// <summary>
    /// 卡片底下的状态：游戏这一关正在用的、这次编辑有没保存的修改；现在所在的关卡还看文件记的谱面和这一关对不对得上；
    /// 别的关卡写最后修改的日期。
    /// </summary>
    private (string Text, Color Color) CardState(LibEntry entry, FingeringCandidate file)
    {
        if (_session != null && SamePath(_session.LevelPath, entry.Path) && _session.Dirty
            && string.Equals(Path.GetFileNameWithoutExtension(_session.Doc.FileName), Path.GetFileNameWithoutExtension(file.Name), StringComparison.OrdinalIgnoreCase))
        {
            return (Lang.T("有未保存的修改"), Warn);
        }

        if (entry.Current)
        {
            if (string.Equals(InUseFile(entry), file.Name, StringComparison.OrdinalIgnoreCase))
            {
                return (Lang.T("游戏正在使用"), Ok);
            }

            if (_currentChart.Length > 0 && file.File.Charts.Count > 0)
            {
                return file.File.Charts.Contains(_currentChart) ? (Lang.T("谱面一致"), Text3) : (Lang.T("谱面不一致，将按节奏对齐"), Warn);
            }
        }

        var updated = file.File.UpdatedAt;
        return updated != default
            ? (Lang.T("更新于 {0}", updated.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), With(Text3, 0.6f))
            : (string.Empty, With(Text3, 0.6f));
    }

    /// <summary>头像的颜色：按名字定一个色相，柔和的亮色（示意页 avColor：hsl(h 70% 70%)）。</summary>
    private static Color AvatarColor(string name)
    {
        var sum = 0;
        foreach (var c in name)
        {
            sum += c;
        }

        return Color.HSVToRGB((sum % 360) / 360f, 0.48f, 0.91f);
    }

    /// <summary>「新建手序」卡片（示意页 .fc.new）：没有底色，一圈实线细边，中间一个加号、两行字；选中时边变绿、带勾。</summary>
    private void NewCard(Rect r, bool selected, bool live)
    {
        var hover = live ? _ui.Hover("cardnew", r) : 0;
        var lit = live ? Motion.Animate("ed:card:new", selected ? 1 : 0, Motion.Feedback) : (selected ? 1 : 0);
        Fill(r, With(Color.white, (0.03f * hover) + (0.04f * lit)), 20);
        Stroke(r, Color.Lerp(With(Color.white, 0.12f + (0.06f * hover)), new Color(0.49f, 0.94f, 0.71f, 0.75f), lit), 1.5f, 20);
        var c = new Vector2(r.center.x, r.y + 44);
        Circle(c, 21, With(Color.white, 0.06f + (0.04f * hover)));
        Icon(c, 18, "plus", Mix(Text2, Text, hover));
        Label(new Rect(r.x, r.y + 74, r.width, 22), Lang.T("新建手序"), 15, Text2, bold: true, anchor: TextAnchor.MiddleCenter);
        Label(new Rect(r.x, r.y + 98, r.width, 20), Lang.T("从自动排键开始"), 12, Text3, anchor: TextAnchor.MiddleCenter);
        if (lit > 0.01f)
        {
            var tick = new Vector2(r.xMax - 14 - 11, r.y + 14 + 11);
            Circle(tick, 11 * lit, Ok);
            Icon(tick, 13 * lit, "check", Ink);
        }

        if (live && _ui.Click(r))
        {
            _libCard = selected ? null : string.Empty;
        }
    }

    /// <summary>
    /// 主按钮一行（示意页 .ctarow）：「开始编辑」绿色渐变带光（快捷键 Enter 悬停时提示）、悬停时光变强、按下下沉；旁边两行说明；右边次要操作——
    /// 在文件夹中显示（选了手序卡片时选中那个文件，否则打开关卡文件夹）、删除（只在选了手序卡片时出现，先确认，移入回收站）。
    /// </summary>
    private void HeroActions(LibEntry entry, Rect r, float p, bool live)
    {
        Shifted(0, 0, p, () =>
        {
            var label = Lang.T("开始编辑");
            var textW = Measure(label, 18, Face.Display).x;
            var cta = new Rect(r.x, r.y, Mathf.Max(196, 34 + textW + 34), r.height);
            var hover = live ? _ui.Hover("lstart", cta) : 0;
            var down = false;
            var clicked = live && _ui.Click(cta, out down);
            var body = new Rect(cta.x, cta.y + (down ? 1 : 0), cta.width, cta.height);
            Glow(new Rect(body.x - 30, body.y - 6, body.width + 60, body.height + 50), With(Ok, (0.3f + (0.16f * hover)) * p));
            Gradient(body, new Color(0.49f, 0.94f, 0.71f), new Color(0.13f, 0.66f, 0.63f), 20);
            Fill(new Rect(body.x + 12, body.y + 1, body.width - 24, 1), With(Color.white, 0.45f));
            Label(body, label, 19, Ink, Face.Display, true, TextAnchor.MiddleCenter);
            if (live)
            {
                _ui.KeyTip("lstart", cta, "Enter");
            }

            if (clicked)
            {
                StartEdit(entry);
            }

            var note = entry.Current ? Lang.T("编辑当前关卡，无需重新载入。")
                : ADOBase.isLevelEditor ? Lang.T("关卡编辑器中只能编辑当前关卡。")
                : Lang.T("先载入此关卡，再进入编辑。");
            // 次要操作：靠右排；同示意页 .ghost，平时只有图标和字，悬停时出浅底、字变亮
            var x = r.xMax;
            var selected = _libCardFor == entry.Path ? _libCard : null;
            var file = selected is { Length: > 0 } ? Path.Combine(SaveFolder, selected) : null;
            if (file != null && RecycleBin.Available && MinorButton("ldelete", ref x, r.center.y, Lang.T("删除"), "trash", live))
            {
                ConfirmDelete(file);
            }

            if ((file != null || entry.Level != null) && MinorButton("lreveal", ref x, r.center.y, Lang.T("在文件夹中显示"), "folder", live))
            {
                if (file != null)
                {
                    RevealFile(file);
                }
                else
                {
                    Reveal(entry.Level!.Folder);
                }
            }

            var space = x - cta.xMax - 24;
            if (file != null && !ADOBase.isLevelEditor && !ReplayPlayer.Active)
            {
                var play = Lang.T("直接游玩");
                var button = new Rect(cta.xMax + 16, r.center.y - 23, Mathf.Min(space, Ui.ButtonWidth(play, "play") + 22), 46);
                if (live && _ui.Button("handPlay", button, play, "play"))
                    StartLevel(entry, selected, true);
            }
            else if (space > 100)
            {
                Label(new Rect(cta.xMax + 20, r.y, Mathf.Min(space, 300), r.height), note, 13, Text3, wrap: true);
            }
        });
    }

    /// <summary>次要操作按钮：从 right 往左排一个（图标加文字），排完 right 移到它左边。返回点了没有。</summary>
    private bool MinorButton(string id, ref float right, float centerY, string label, string icon, bool live)
    {
        var w = 14 + 17 + 8 + Measure(label, 14).x + 16;
        var r = new Rect(right - w, centerY - 20, w, 40);
        right = r.x - 8;
        var hover = live ? _ui.Hover(id, r) : 0;
        var down = false;
        var clicked = live && _ui.Click(r, out down);
        var body = new Rect(r.x, r.y + (down ? 1 : 0), r.width, r.height);
        Fill(body, With(Color.white, 0.06f * hover), 12);
        var color = Mix(Text2, Text, hover);
        Icon(new Vector2(body.x + 14 + 8.5f, body.center.y), 17, icon, color);
        Label(new Rect(body.x + 14 + 17 + 8, body.y, w, body.height), label, 14, color);
        return clicked;
    }

    /// <summary>删除选中的手序：先问，确认后移入回收站（可从回收站恢复）；游戏这一关正用着它时，手序文件夹的监视会换回别的手序。</summary>
    private void ConfirmDelete(string file)
    {
        var name = Path.GetFileName(file);
        _modal = new Modal(Lang.T("删除手序"), Lang.T("文件将移入回收站。需要时，可以从回收站恢复。"),
            (Lang.T("取消"), ButtonKind.Normal, () => _modal = null),
            (Lang.T("移入回收站"), ButtonKind.Danger, () =>
            {
                _modal = null;
                if (RecycleBin.Send(file))
                {
                    _libCard = null;
                    _filesAt = float.NegativeInfinity; // 下一帧重新列手序文件夹
                    Toast(Lang.T("已移入回收站：{0}", name), true);
                }
                else
                {
                    Toast(Lang.T("无法移入回收站：{0}", name), false);
                }
            }
        ))
        { Kind = PromptKind.Delete, Subject = name };
    }
}
