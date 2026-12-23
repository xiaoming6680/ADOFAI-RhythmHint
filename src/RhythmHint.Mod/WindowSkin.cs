using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 设置窗口的外观：配色、字体、文字、圆角矩形、阴影和图标（IMGUI，只能在 OnGUI 里用）。
/// 配色和手序编辑器（src/RhythmHint.Editor/editor.css）同一套：深灰底、细边框、橙色强调。
/// 所有颜色都乘上 <see cref="Alpha"/>（开关窗口、换页时整体淡入淡出）；GUI.DrawTexture 带颜色参数时不看 GUI.color，所以自己乘。
/// </summary>
internal static class WindowSkin
{
    public static readonly Color Backdrop = Hex(0x141519);
    public static readonly Color Surface = Hex(0x1b1d22);
    public static readonly Color Surface2 = Hex(0x22252b);
    public static readonly Color Surface3 = Hex(0x2a2e35);
    public static readonly Color Well = Hex(0x15171b);
    public static readonly Color Border = Hex(0x2b2e35);
    public static readonly Color Border2 = Hex(0x383c45);
    public static readonly Color Text = Hex(0xe9ebef);
    public static readonly Color Text2 = Hex(0xb3b8c2);
    public static readonly Color Text3 = Hex(0x7d838e);
    public static readonly Color Accent = Hex(0xf57829);
    public static readonly Color Accent2 = Hex(0xff9550);
    public static readonly Color Blue = Hex(0x3d9ee0);
    public static readonly Color Purple = Hex(0xb273f2);
    public static readonly Color Warn = Hex(0xf2c14e);
    public static readonly Color Danger = Hex(0xef5b5b);
    public static readonly Color Ok = Hex(0x4cc38a);

    // 设置窗口各类设置的颜色（2026-12-09 改版）：显示橙、按键蓝、排键紫、专属手序绿用上面几种，另加校准青、通用玫红、回放金
    public static readonly Color Teal = Hex(0x2ec4b6);
    public static readonly Color Rose = Hex(0xec6a8e);
    public static readonly Color Gold = Hex(0xe9b949);

    /// <summary>橙色底上的字（深棕，比纯黑柔和）。</summary>
    public static readonly Color Ink = Hex(0x1a0d03);

    /// <summary>
    /// 设置窗口的底色（2026-12-14 外观升级，照手序编辑器示意页 v2：更深的底，上面铺两团分类色晕，见 <see cref="Wash"/>）。
    /// </summary>
    public static readonly Color Base = Hex(0x08090c);

    private static readonly GUIContent Content = new();
    private static readonly Dictionary<string, Texture2D?> Icons = new();

    // 量过的字（宽高、换行高度）：IMGUI 一帧要排好几遍（布局、绘制、鼠标事件），同样的字不重复排版。换字体时清空
    private static readonly Dictionary<(string, int, Face, bool), Vector2> Sizes = new();

    // 截断、放进框里的结果按（文字、字号、字体、宽度取整）记下来：原来每个界面事件都二分查找、新建子串（2026-12-14 验收）。换字体时和 Sizes 一起清
    private static readonly Dictionary<(string, int, Face, bool, int), string> Ellipsized = new();
    private static readonly Dictionary<(string, int, int, int), (int Size, bool Wrap, string Shown)> Fitted = new();
    private static readonly Dictionary<(string, int, int, Face, bool), float> Heights = new();
    private static GUIStyle _text = null!;
    private static readonly Dictionary<(Face, int, bool, TextAnchor, bool), GUIStyle> Styles = new();
    private static string? _glyphs;
    private static Texture2D _glow = null!;
    private static Texture2D _fadeRight = null!; // 左边不透明、往右淡出（渐变按钮）
    private static Texture2D _fadeUp = null!;    // 底部不透明、往上淡出（窗口底部压暗）
    private static bool _ready;

    private static Font? _body;
    private static Font? _display;
    private static Font? _mono;
    private static Font? _symbols;
    private static bool _checkedSymbols;
    private static readonly char[] PictureStarts = { '\ud83c', '\ud83d', '\ud83e' };
    private static readonly Dictionary<string, (string Text, bool Symbol)[]> PictureRuns = new();
    private static string? _fontLanguage;
    private static string[]? _installedFonts;

    /// <summary>每种界面语言的三套字体（换回来时直接用，不重建、不留下没人用的字体）。</summary>
    private static readonly Dictionary<string, (Font? Body, Font? Display, Font? Mono)> FontSets = new();

    /// <summary>字体：正文、标题（Segoe UI Variable Display）、等宽（数值、键帽）、图形符号。</summary>
    public enum Face
    {
        Body,
        Display,
        Mono,
        Symbol,
    }

    // 窗口里的字号（1080p 像素）只有这几档，别的字号就近归到这几档（一样近时取大的）：
    // 系统字体第一次排某个字号的字很慢，档位少，开窗口前要预先排好的字形就少（见 Preload）
    private static readonly int[] BodySizes = { 12, 13, 14, 15 };
    private static readonly int[] BodyBoldSizes = { 11, 13, 14, 15 };
    private static readonly int[] DisplaySizes = { 18, 25, 40, 52 }; // 标题字都是粗体；40 是分类页的大标题（2026-12-14 外观升级）
    private static readonly int[] MonoSizes = { 12, 13 };
    private static readonly int[] MonoBoldSizes = { 12, 13, 15, 18 };

    private const string IconPrefix = "RhythmHint.SettingsIcons.";

    /// <summary>预热时除了界面文字以外还要排好的字：数字、英文、键名和窗口里用到的符号。</summary>
    private static readonly string Extra = BuildAscii() + "×—…→←↑↓·−%°：，。、；（）「」！？";

    /// <summary>整体透明度，乘到每次绘制的颜色上。</summary>
    public static float Alpha { get; set; } = 1f;

    /// <summary>
    /// 再乘上一层透明度：拖滑条时设置窗口除那一行外都淡出（见 Ui.BeginSolo）。Alpha 在各处随时保存、还原、改写，
    /// 用它做不到整窗淡出又留一行，所以单独一个；平时是 1，设置窗口画完一定还原。
    /// </summary>
    public static float Dim { get; set; } = 1f;

    /// <summary>按 1080p 的设计尺寸缩放到当前屏幕。</summary>
    public static float ScreenScale => Math.Max(0.5f, Screen.height / 1080f);

    public static bool Repaint => Event.current.type == EventType.Repaint;

    /// <summary>第一次用时准备样式和贴图（要在 OnGUI 里，GUI.skin 才可用）；界面语言变了换一套中日韩字体的先后。</summary>
    public static void Ensure()
    {
        if (!_ready)
        {
            _ready = true;
            _text = new GUIStyle(GUI.skin.label)
            {
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                richText = false,
                clipping = TextClipping.Overflow,
            };
            _glow = GlowTexture();
            _fadeRight = FadeTexture(true);
            _fadeUp = FadeTexture(false);
        }

        if (_fontLanguage != Lang.Current)
        {
            UseLanguage(Lang.Current); // 换了界面语言：换字体并预热（会卡一下，换语言很少见）
            WarmGlyphs(GUI.skin.font);
        }

        // 窗口里的字有限（随设置变的说明、数值），缓存一般几百条；万一涨太多就清掉重来
        if (Sizes.Count > 4000 || Heights.Count > 4000 || Ellipsized.Count > 2000 || Fitted.Count > 2000)
        {
            Sizes.Clear();
            Heights.Clear();
            Ellipsized.Clear();
            Fitted.Clear();
        }
    }

    // ---------- 预先准备 ----------

    /// <summary>
    /// 提前准备（游戏启动后第一帧调用）：读好全部图标、建好当前语言的字体，把界面上会出现的字按用到的几档字号先排进字体贴图。
    /// 系统字体第一次排这些字很慢（2026-11-19 日志：第一次打开概览页 354 毫秒，第一次换到外观、排键页 130–140 毫秒，换语言 0.3–0.4 秒；
    /// 用户：每次点选项都卡一下），趁游戏还在载入时做掉。
    /// </summary>
    public static void Preload()
    {
        Font.textureRebuilt += LogRebuild;
        var started = Stopwatch.StartNew();
        var icons = PreloadIcons();
        var iconMs = started.ElapsedMilliseconds;
        UseLanguage(Lang.Current);
        var glyphs = WarmGlyphs(null);
        Main.Mod.Logger.Log($"设置窗口：预先读好 {icons} 个图标（{iconMs} 毫秒），排好 {glyphs} 个字的字形，共用了 {started.ElapsedMilliseconds} 毫秒");
    }

    /// <summary>打开窗口时调用：字形万一被别的字挤出字体贴图（比如曲名里的新字让贴图重建），一次补回来，不用等到换页时一页一页地卡。</summary>
    public static void Rewarm()
    {
        if (_fontLanguage == Lang.Current && (_warmGeneration != _rebuilds || _warmHeight != Screen.height))
        {
            WarmGlyphs(null);
        }
    }

    // 预画总览时还没有关卡，显示的是中文演示标题。也把西文曲名走一遍 IMGUI 量字，
    // 只调用 Font.RequestCharactersInTexture 不能省掉首次 CalcSize 的开销。
    internal static void WarmTitle() => Measure(Extra, 40, Face.Display, true);

    private static int PreloadIcons()
    {
        var count = 0;
        foreach (var resource in typeof(WindowSkin).Assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(IconPrefix, StringComparison.Ordinal) || !resource.EndsWith(".png", StringComparison.Ordinal))
            {
                continue;
            }

            var name = resource.Substring(IconPrefix.Length, resource.Length - IconPrefix.Length - 4);
            if (!Icons.ContainsKey(name))
            {
                Icons[name] = EmbeddedImage.Load(resource);
                count++;
            }
        }

        return count;
    }

    /// <summary>换成某种界面语言的字体（每种语言只建一次）；量过的字作废。</summary>
    private static void UseLanguage(string language)
    {
        _fontLanguage = language;
        TextInk.Reset();
        Styles.Clear();
        _glyphs = null;
        if (FontSets.TryGetValue(language, out var set))
        {
            (_body, _display, _mono) = set;
        }
        else
        {
            LoadFonts(language);
            FontSets[language] = (_body, _display, _mono);
        }

        Sizes.Clear();
        Heights.Clear();
        Ellipsized.Clear();
        Fitted.Clear();
    }

    /// <summary>
    /// 把当前语言会显示的字按窗口用到的各档字号、粗细排进字体贴图。已经排好的字很快就跳过。
    /// fallback 是没有系统字体时用的默认字体（只能在 OnGUI 里取到，别处传 null 就跳过它）。返回排了多少个不同的字。
    /// </summary>
    private static int WarmGlyphs(Font? fallback)
    {
        if (_glyphs == null)
        {
            var all = new HashSet<char>(Lang.AllText() + Extra);
            all.RemoveWhere(char.IsControl);
            _glyphs = new string(new List<char>(all).ToArray());
        }
        var text = _glyphs;
        var body = _body ?? fallback;
        var display = _display ?? body;
        var mono = _mono ?? fallback;
        Request(body, text, BodySizes, FontStyle.Normal);
        Request(body, text, BodyBoldSizes, FontStyle.Bold);
        Request(display, text, new[] { DisplaySizes[0], DisplaySizes[1] }, FontStyle.Bold);
        Request(display, Extra, new[] { DisplaySizes[2] }, FontStyle.Bold); // 画面偏移的大数字
        Request(mono, text, new[] { 13 }, FontStyle.Normal); // 运行状态是等宽字，里面有中文
        Request(mono, Extra, MonoSizes, FontStyle.Normal);
        Request(mono, text, new[] { 15 }, FontStyle.Bold); // 自定义快捷键的键帽写着「自定义：F8」
        Request(mono, Extra, MonoBoldSizes, FontStyle.Bold);
        _warmGeneration = _rebuilds;
        _warmHeight = Screen.height;
        return text.Length;
    }

    private static int _warmGeneration = -1;
    private static int _warmHeight;

    /// <summary>
    /// 按原字号和放大后的字号各排一遍：窗口按屏幕高度放大（GUI.matrix），字可能按放大后的字号排
    /// （2026-11-19 日志：只按原字号预热，第一次进每页仍然 115–343 毫秒）。
    /// </summary>
    private static void Request(Font? font, string text, int[] sizes, FontStyle style)
    {
        if (font == null || !font.dynamic)
        {
            return;
        }

        var scale = ScreenScale;
        foreach (var size in sizes)
        {
            font.RequestCharactersInTexture(text, size, style);
            var scaled = Mathf.RoundToInt(size * scale);
            if (scaled != size)
            {
                font.RequestCharactersInTexture(text, scaled, style);
            }
        }
    }

    private static int _rebuilds;
#if RHYTHMHINT_DEV
    internal static int FontRebuilds => _rebuilds;
#endif

    /// <summary>字体贴图每重建一次记一条日志（前 30 次）：新字放不下时 Unity 会把整张贴图重排一遍，打开窗口、换页卡顿多半是它。</summary>
    private static void LogRebuild(Font font)
    {
        if (font == _body || font == _display || font == _mono || font == null)
        {
            _rebuilds++;
            if (_rebuilds <= 30)
            {
                Main.Mod.Logger.Log($"设置窗口：字体贴图重建第 {_rebuilds} 次（{font?.name ?? "默认"}）");
            }
        }
    }

    private static string BuildAscii()
    {
        var chars = new char[95];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = (char)(32 + i);
        }

        return new string(chars);
    }

    /// <summary>把字号归到最近的一档（一样近时取大的）。</summary>
    private static int Snap(Face face, bool bold, int size)
    {
        if (face == Face.Symbol) return size; // 沿用这一行已经归档的字号
        var sizes = face switch
        {
            Face.Display => DisplaySizes,
            Face.Mono => bold ? MonoBoldSizes : MonoSizes,
            _ => bold ? BodyBoldSizes : BodySizes,
        };
        var best = sizes[0];
        foreach (var s in sizes)
        {
            if (Mathf.Abs(s - size) <= Mathf.Abs(best - size))
            {
                best = s;
            }
        }

        return best;
    }

    // ---------- 字体 ----------

    /// <summary>
    /// 用系统字体：标题 Segoe UI Variable Display、正文 Segoe UI，中日韩文字按界面语言排先后
    /// （日文用 Yu Gothic UI、韩文用 Malgun Gothic、繁中用 JhengHei，免得汉字是别国字形）。
    /// 只在 Windows 上用；一个都找不到或者建不出来时退回 IMGUI 默认字体（五种语言都能显示，用户确认过）。
    /// </summary>
    private static void LoadFonts(string language)
    {
        _body = _display = _mono = null;
        if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
        {
            return;
        }

        var cjk = language switch
        {
            "ja" => new[] { "Yu Gothic UI", "Meiryo UI", "Microsoft YaHei UI", "Malgun Gothic" },
            "ko" => new[] { "Malgun Gothic", "Microsoft YaHei UI", "Yu Gothic UI" },
            "zh-Hant" => new[] { "Microsoft JhengHei UI", "Microsoft YaHei UI", "Malgun Gothic", "Yu Gothic UI" },
            _ => new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Malgun Gothic", "Yu Gothic UI" },
        };
        var started = Stopwatch.StartNew();
        string[] installed;
        try
        {
            installed = _installedFonts ??= Font.GetOSInstalledFontNames();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            Main.Mod.Logger.Warning($"读不到系统字体列表，设置窗口使用默认字体：{ex.Message}");
            return;
        }

        _body = Create(installed, new[] { "Segoe UI Variable Text", "Segoe UI" }.Concat(cjk));
        _display = Create(installed, new[] { "Segoe UI Variable Display", "Segoe UI Semibold", "Segoe UI" }.Concat(cjk));
        _mono = Create(installed, new[] { "Cascadia Mono", "Consolas" }.Concat(cjk));
        Main.Mod.Logger.Log($"设置窗口：载入系统字体用了 {started.ElapsedMilliseconds} 毫秒（系统里有 {installed.Length} 种字体；"
            + $"正文 {_body?.name ?? "默认"}，标题 {_display?.name ?? "默认"}，等宽 {_mono?.name ?? "默认"}）");
    }

    /// <summary>
    /// 按顺序挑第一个能排字的系统字体，排在它后面的名字一起交给 Unity 当缺字时的备用；都不行返回 null（用默认字体）。
    /// 建好先试排：Unity 6 的 IMGUI 用 TextCore 排字，要先把字体转成 TextCore 的字体资源，有的系统字体转不出来，
    /// 这时 Unity 不报错，沿用上一次排字的设置，画出来的是上一段字
    /// （2026-11-19 玩家截图：等宽字写的版本号、关闭键上的快捷键、快捷键键帽、运行状态全变成了旁边的标题。玩家的 Player.log：等宽字体是 Cascadia Mono，
    /// 每画一次等宽字 Unity 就打两条找不到字体文件的警告，共 154 万次、日志 312 MB，一次重绘 251 毫秒；开发机的等宽字体是 Consolas，没出过）。
    /// </summary>
    private static Font? Create(string[] installed, IEnumerable<string> wanted)
    {
        var names = wanted.Where(n => Array.IndexOf(installed, n) >= 0).ToArray();
        for (var i = 0; i < names.Length; i++)
        {
            var font = Font.CreateDynamicFontFromOSFont(names.Skip(i).ToArray(), 16);
            if (font == null)
            {
                Main.Mod.Logger.Warning($"设置窗口：无法创建字体 {names[i]}，换下一个");
                continue;
            }

            var (one, ten) = TrialWidths(font);
            if (one > 0 && ten > one * 3)
            {
                return font;
            }

            Main.Mod.Logger.Warning($"设置窗口：字体 {names[i]} 排不了字（一个字宽 {one:F1}、十个字宽 {ten:F1}，Unity 转不出它的 TextCore 字体资源），换下一个");
            UnityEngine.Object.Destroy(font);
        }

        return null;
    }

    /// <summary>量一个字和十个字的宽度。能用的字体十个字宽得多；转不出字体资源时两次量到的都是上一次排过的字，一样宽。</summary>
    private static (float One, float Ten) TrialWidths(Font font)
    {
        var style = new GUIStyle { font = font, fontSize = 14, wordWrap = false };
        return (style.CalcSize(new GUIContent("0")).x, style.CalcSize(new GUIContent("0000000000")).x);
    }

    // ---------- 文字 ----------

    private static GUIStyle Style(Face face, int size, bool bold, TextAnchor anchor, bool wrap)
    {
        // 字体和字号只在首次遇到这种排版时交给 Unity。每帧只需更新字色。
        var snapped = Snap(face, bold, size);
        var key = (face, snapped, bold, anchor, wrap);
        if (Styles.TryGetValue(key, out var style)) return style;
        return Styles[key] = new GUIStyle(_text)
        {
            font = FontOf(face),
            fontSize = snapped,
            fontStyle = bold || face == Face.Display ? FontStyle.Bold : FontStyle.Normal,
            alignment = anchor,
            wordWrap = wrap,
        };
    }

    /// <summary>
    /// 窗口用的那套字体（正文、标题、等宽；没有时 null，用 IMGUI 默认字体）。回放的界面按屏幕像素画字，字号不归档，
    /// 只借这几种字体（见 ReplayHud.Text）。
    /// </summary>
    public static Font? FontOf(Face face) => face switch
    {
        Face.Display => _display ?? _body,
        Face.Mono => _mono,
        Face.Symbol => _symbols,
        _ => _body,
    };

    // Unity 6 不一定会为代理对选中备用字体（实测曲名中的星星显示为方框）。仅把 U+1F000–1FBFF
    // 交给系统符号字体，普通中英文保留原字重。量宽、截断、绘制都复用相同分段。
    private static (string Text, bool Symbol)[]? SplitPictures(string text, Face face)
    {
        if (face == Face.Symbol || text.Length < 2 || _installedFonts == null || text.IndexOfAny(PictureStarts) < 0
            || text.IndexOf('\n') >= 0) return null;
        if (!_checkedSymbols)
        {
            _checkedSymbols = true;
            try
            {
                _symbols = Create(_installedFonts, new[] { "Segoe UI Symbol", "Segoe UI Emoji" });
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
            {
                Main.Mod.Logger.Warning($"无法载入符号字体，沿用原字体：{ex.Message}");
            }
        }

        if (!_symbols) return null;
        if (PictureRuns.TryGetValue(text, out var cached)) return cached;
        var runs = new List<(string Text, bool Symbol)>();
        var start = 0;
        var symbol = false;
        for (var i = 0; i < text.Length; i++)
        {
            var pair = text[i] is >= '\ud83c' and <= '\ud83e' && char.IsSurrogatePair(text, i);
            var next = pair || (symbol && text[i] is '\ufe0e' or '\ufe0f' or '\u200d');
            if (next != symbol)
            {
                if (i > start) runs.Add((text.Substring(start, i - start), symbol));
                start = i;
                symbol = next;
            }
            if (pair) i++;
        }
        if (start == 0 && !symbol) return null;
        runs.Add((text.Substring(start), symbol));
        if (PictureRuns.Count >= 256) PictureRuns.Clear();
        return PictureRuns[text] = runs.ToArray();
    }

    /// <summary>
    /// 按屏幕像素画、又要跟着屏幕放大的字（启动提示、后方描出部件的标签）：字按 1080p 的字号 size 排，再用 GUI.matrix 放大 k 倍。
    /// 字号只有几档（正文 12–15），直接要 16 × 倍数这样的大字号会被归回 15，4K 屏上字很小（2026-12-14 验收）。
    /// </summary>
    public static void ScaledLabel(Rect r, string text, int size, Color color, float k, bool bold = false, TextAnchor anchor = TextAnchor.MiddleLeft)
    {
        if (k <= 1.01f)
        {
            Label(r, text, size, color, Face.Body, bold, anchor);
            return;
        }

        var saved = GUI.matrix;
        GUI.matrix = saved * Matrix4x4.Translate(new Vector3(r.x, r.y, 0)) * Matrix4x4.Scale(new Vector3(k, k, 1));
        Label(new Rect(0, 0, r.width / k, r.height / k), text, size, color, Face.Body, bold, anchor);
        GUI.matrix = saved;
    }

    /// <summary><see cref="ScaledLabel"/> 画出来的字有多宽（屏幕像素）。</summary>
    public static Vector2 ScaledMeasure(string text, int size, float k, bool bold = false) => Measure(text, size, Face.Body, bold) * Mathf.Max(1, k);

    /// <summary>写一段字（只在绘制事件里画）。wrap 时在 r 的宽度内换行。</summary>
    public static void Label(Rect r, string text, int size, Color color, Face face = Face.Body, bool bold = false,
        TextAnchor anchor = TextAnchor.MiddleLeft, bool wrap = false)
    {
        if (!Repaint || text.Length == 0)
        {
            return;
        }

        if (!wrap && SplitPictures(text, face) is { } runs)
        {
            var x = r.x;
            if (anchor is TextAnchor.UpperCenter or TextAnchor.MiddleCenter or TextAnchor.LowerCenter)
                x += (r.width - Measure(text, size, face, bold).x) / 2;
            else if (anchor is TextAnchor.UpperRight or TextAnchor.MiddleRight or TextAnchor.LowerRight)
                x += r.width - Measure(text, size, face, bold).x;
            var snapped = Snap(face, bold, size);
            foreach (var (part, symbol) in runs)
            {
                var font = symbol ? Face.Symbol : face;
                var width = Measure(part, snapped, font, !symbol && bold).x;
                Label(new Rect(x, r.y, width, r.height), part, snapped, color, font, !symbol && bold, anchor);
                x += width;
            }
            return;
        }

        var style = Style(face, size, bold, anchor, wrap);
        style.normal.textColor = Fade(color);
        Content.text = text;
        if (!wrap && anchor is TextAnchor.MiddleLeft or TextAnchor.MiddleCenter or TextAnchor.MiddleRight)
        {
            r.y += TextInk.Shift(face, bold, Snap(face, bold, size), text); // 字形在框里上下居中，不是行框居中（2026-12-16 用户：很多地方的字没有居中）
        }

        style.Draw(r, Content, false, false, false, false);
    }

    private static GUIStyle? _input;
    private static GUIStyleState[]? _inputStates;

    /// <summary>输入框（搜索）的样式：正文字体、不换行、没有底图（框由调用方画），字色随窗口淡入淡出。</summary>
    public static GUIStyle InputStyle(int size, Color color)
    {
        var text = Style(Face.Body, size, false, TextAnchor.MiddleLeft, false);
        _input ??= new GUIStyle(text) { clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0) };
        _input.font = text.font;
        _input.fontSize = text.fontSize;
        _input.fontStyle = FontStyle.Normal;
        _input.alignment = TextAnchor.MiddleLeft;
        _input.wordWrap = false;
        _input.contentOffset = new Vector2(0, TextInk.Shift(Face.Body, false, _input.fontSize, "0")); // 和没打字时的提示文字对齐（见 Label）
        var c = Fade(color);
        _inputStates ??= new[] { _input.normal, _input.focused, _input.hover, _input.active, _input.onNormal, _input.onFocused };
        foreach (var state in _inputStates)
        {
            state.textColor = c;
            state.background = null;
        }

        return _input;
    }

    /// <summary>一行字的宽高。</summary>
    public static Vector2 Measure(string text, int size, Face face = Face.Body, bool bold = false)
    {
        var key = (text, size, face, bold);
        if (!Sizes.TryGetValue(key, out var result))
        {
            if (SplitPictures(text, face) is { } runs)
            {
                var snapped = Snap(face, bold, size);
                foreach (var (part, symbol) in runs)
                {
                    var metrics = Measure(part, snapped, symbol ? Face.Symbol : face, !symbol && bold);
                    result.x += metrics.x;
                    result.y = Mathf.Max(result.y, metrics.y);
                }
            }
            else
            {
                Content.text = text;
                result = Style(face, size, bold, TextAnchor.MiddleLeft, false).CalcSize(Content);
            }
            Sizes[key] = result;
        }

        return result;
    }

    /// <summary>在 width 宽度内换行后的高度。</summary>
    public static float WrappedHeight(string text, int size, float width, Face face = Face.Body, bool bold = false)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        // 向下取整：按比画的宽度略窄的宽度量，临界时宁可多算一行，不让字掉出卡片（四舍五入会量宽、少算一行）
        var key = (text, size, Mathf.FloorToInt(width), face, bold);
        if (!Heights.TryGetValue(key, out var result))
        {
            Content.text = text;
            result = Style(face, size, bold, TextAnchor.UpperLeft, true).CalcHeight(Content, key.Item3);
            Heights[key] = result;
        }

        return result;
    }

    /// <summary>
    /// 放进一个固定的框：一行放得下照常画；放不下先把字号缩一两号（最小 12）；还放不下而框的高度够，换行画；最后才截断加省略号。
    /// 给拼板、小卡片里的短说明用，英、日、韩文长一些也尽量看得全（原来直接截断，2026-12-14 验收）。
    /// </summary>
    public static void FitLabel(Rect r, string text, int size, Color color)
    {
        var key = (text, size, Mathf.FloorToInt(r.width), Mathf.FloorToInt(r.height));
        if (!Fitted.TryGetValue(key, out var fit))
        {
            fit = Fit(text, size, key.Item3, key.Item4);
            Fitted[key] = fit;
        }

        Label(r, fit.Shown, fit.Size, color, wrap: fit.Wrap);
    }

    private static (int Size, bool Wrap, string Shown) Fit(string text, int size, float width, float height)
    {
        var smallest = Mathf.Min(size, 12);
        for (var s = size; s >= smallest; s--)
        {
            if (Measure(text, s).x <= width)
            {
                return (s, false, text);
            }
        }

        // 有空格的（英文、韩文）自己按词断行：Unity 换行对韩文按字断，「인터페이스 모션」会断在「모」和「션」之间（2026-12-14 截图验收）；
        // 一个词本身就放不下一行时不从中间断，截断加省略号。没有空格的（中文、日文）照旧按字换行
        if (text.IndexOf(' ') >= 0)
        {
            var lines = BreakAtSpaces(text, smallest, width);
            return lines != null && WrappedHeight(lines, smallest, 100000) <= height ? (smallest, false, lines) : (smallest, false, Ellipsize(text, smallest, width));
        }

        return WrappedHeight(text, smallest, width) <= height ? (smallest, true, text) : (smallest, false, Ellipsize(text, smallest, width));
    }

    /// <summary>按空格把字分成几行（每行不超过 width）；有一个词本身放不下一行时返回 null。</summary>
    private static string? BreakAtSpaces(string text, int size, float width)
    {
        var words = text.Split(' ');
        var result = new System.Text.StringBuilder();
        var line = string.Empty;
        foreach (var word in words)
        {
            if (Measure(word, size).x > width)
            {
                return null;
            }

            var tryLine = line.Length == 0 ? word : line + " " + word;
            if (Measure(tryLine, size).x <= width)
            {
                line = tryLine;
                continue;
            }

            result.Append(line).Append('\n');
            line = word;
        }

        return result.Append(line).ToString();
    }

    /// <summary>放不下时截短并加省略号（导航的说明、文件名这类一行的字）。</summary>
    public static string Ellipsize(string text, int size, float width, Face face = Face.Body, bool bold = false)
    {
        if (Measure(text, size, face, bold).x <= width)
        {
            return text;
        }

        var key = (text, size, face, bold, Mathf.FloorToInt(width));
        if (Ellipsized.TryGetValue(key, out var known))
        {
            return known;
        }

        var end = FittingPrefix(text, size, key.Item5, face, bold, "…");
        var shown = text.Substring(0, end).TrimEnd() + "…";
        Ellipsized[key] = shown;
        return shown;
    }

    /// <summary>二分查找一行能放下的最长前缀，测宽和实际断行都不能拆开一个字符。</summary>
    public static int FittingPrefix(string text, int size, float width, Face face, bool bold = false, string suffix = "")
    {
        var lo = 0;
        var hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (Measure(Core.TextLimit.Clip(text, mid) + suffix, size, face, bold).x <= width)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return Core.TextLimit.PrefixLength(text, lo);
    }

    // ---------- 形状 ----------

    public static void Fill(Rect r, Color c, float radius = 0)
    {
        if (Repaint && r.width > 0 && r.height > 0)
        {
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Fade(c), 0f, Radius(r, radius));
        }
    }

    /// <summary>四个角各自的圆角：左上、右上、右下、左下。</summary>
    public static void Fill(Rect r, Color c, Vector4 radii)
    {
        if (Repaint && r.width > 0 && r.height > 0)
        {
            var most = Mathf.Min(r.width, r.height) / 2;
            radii = new Vector4(Mathf.Min(radii.x, most), Mathf.Min(radii.y, most), Mathf.Min(radii.z, most), Mathf.Min(radii.w, most));
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Fade(c), Vector4.zero, radii);
        }
    }

    /// <summary>描边（细边框、选中框）。</summary>
    public static void Stroke(Rect r, Color c, float width, float radius = 0)
    {
        if (Repaint && r.width > 0 && r.height > 0)
        {
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, Fade(c), width, Radius(r, radius));
        }
    }

    public static void Circle(Vector2 center, float radius, Color c) =>
        Fill(new Rect(center.x - radius, center.y - radius, radius * 2, radius * 2), c, radius);

    /// <summary>柔光：中心最亮、往外淡出（主按钮的光晕、横幅右上角的橙光）。</summary>
    public static void Glow(Rect r, Color c)
    {
        if (Repaint)
        {
            GUI.DrawTexture(r, _glow, ScaleMode.StretchToFill, true, 0f, Fade(c), 0f, 0f);
        }
    }

    /// <summary>
    /// 渐变圆角块（主按钮）：右边是 right，往左渐渐变成 left。先铺 right，再叠一层往右淡出的 left。
    /// GUI.DrawTexture 带圆角参数时任何贴图都画成圆角，所以渐变也是圆角的。
    /// </summary>
    public static void Gradient(Rect r, Color left, Color right, float radius)
    {
        if (!Repaint || r.width <= 0 || r.height <= 0)
        {
            return;
        }

        Fill(r, right, radius);
        GUI.DrawTexture(r, _fadeRight, ScaleMode.StretchToFill, true, 0f, Fade(left), 0f, Radius(r, radius));
    }

    /// <summary>底部不透明、往上淡出的一块（窗口底部压暗、浮在画面上的控制条下方）。</summary>
    public static void FadeUp(Rect r, Color c, float radius = 0)
    {
        if (Repaint && r.width > 0 && r.height > 0)
        {
            GUI.DrawTexture(r, _fadeUp, ScaleMode.StretchToFill, true, 0f, Fade(c), 0f, Radius(r, radius));
        }
    }

    /// <summary>
    /// 窗口的底和氛围（2026-12-14 外观升级，照手序编辑器示意页 v2）：深底色，右上一团 hue、右下一团 hue2 的柔光，底部压暗。
    /// 柔光贴图是预先画好的（<see cref="GlowTexture"/>），不做实时模糊。色晕放在离四角较远的地方，圆角外面不漏色。
    /// </summary>
    public static void Wash(Rect r, Color hue, Color hue2, float radius)
    {
        Fill(r, Base, radius);
        Glow(new Rect(r.x + (r.width * 0.42f), r.y - (r.height * 0.18f), r.width * 0.62f, r.height * 0.78f), With(hue, 0.26f));
        Glow(new Rect(r.x + (r.width * 0.6f), r.y + (r.height * 0.55f), r.width * 0.5f, r.height * 0.62f), With(hue2, 0.16f));
        FadeUp(new Rect(r.x, r.y + (r.height * 0.6f), r.width, r.height * 0.4f), With(Base, 0.7f), radius);
    }

    private static readonly float[] LogoHeights = { 0.5f, 0.82f, 1f, 0.64f };
    private static readonly Color[] LogoColors = { Accent, Blue, Accent, Purple };

    /// <summary>
    /// 半透明的块（2026-12-14 用户：语言选择、回放库这些卡片和按钮和现在的风格不搭）：很淡的白底、细边，悬停时都亮一点。
    /// 后面的色晕能透过来，不用实色的 Surface 底和硬边框。
    /// </summary>
    public static void Glass(Rect r, float radius, float hover = 0)
    {
        Fill(r, With(Color.white, 0.035f + (0.03f * hover)), radius);
        Stroke(r, With(Color.white, 0.06f + (0.05f * hover)), 1, radius);
        // 上边缘一道 1 像素的高光（磨砂玻璃的受光边，2026-12-14）：两头让开圆角
        Fill(new Rect(r.x + radius, r.y, r.width - (radius * 2), 1), With(Color.white, 0.07f + (0.04f * hover)));
    }

    /// <summary>选中的一块：这一类颜色从左往右淡去的底、细边，左边一道亮条（同手序编辑器示意页的选中行）。a 是显示多少（淡入淡出）。</summary>
    public static void Chosen(Rect r, Color hue, float a, float radius)
    {
        if (a <= 0.01f)
        {
            return;
        }

        Gradient(r, With(hue, 0.22f * a), With(hue, 0.05f * a), radius);
        Stroke(r, With(hue, 0.4f * a), 1, radius);
        var bar = Mathf.Min(r.height - 16, 28);
        Fill(new Rect(r.x + 1, r.center.y - (bar / 2), 3, bar), With(Color.Lerp(hue, Color.white, 0.35f), a), 1.5f);
    }

    /// <summary>四根彩色竖条的标志（和编辑器、桌面图标一样）。bounce 0–1：竖条按节奏轻轻起伏。</summary>
    public static void Logo(Rect r, float bounce = 0)
    {
        var heights = LogoHeights;
        var colors = LogoColors;
        var bar = r.width / 5.2f;
        var gap = (r.width - (bar * 4)) / 3;
        var now = Time.unscaledTime;
        for (var i = 0; i < 4; i++)
        {
            var wave = bounce > 0 ? 1 - (bounce * 0.28f * (0.5f + (0.5f * Mathf.Sin((now * 3.9f) - (i * 1.6f))))) : 1;
            var h = r.height * heights[i] * wave;
            Fill(new Rect(r.x + (i * (bar + gap)), r.yMax - h, bar, h), colors[i], bar * 0.4f);
        }
    }

    // ---------- 图标 ----------

    /// <summary>画一个线条图标（白色 PNG 染成 c），名字见 SettingsIcons/icons.svg。</summary>
    public static void Icon(Rect r, string name, Color c, float radius = 0)
    {
        if (!Repaint)
        {
            return;
        }

        if (!Icons.TryGetValue(name, out var texture))
        {
            texture = EmbeddedImage.Load(IconPrefix + name + ".png");
            if (texture == null)
            {
                Main.Mod.Logger.Warning($"设置窗口图标缺失：{name}");
            }

            Icons[name] = texture;
        }

        if (texture != null)
        {
            GUI.DrawTexture(r, texture, ScaleMode.ScaleToFit, true, 0f, Fade(c), 0f, Radius(r, radius));
        }
    }

    /// <summary>
    /// 转一个角度画图标（折叠箭头展开时翻过来）。
    /// 不能直接调 RotateAroundPivot：它在没缩放的坐标里找圆心，却把旋转套在窗口的缩放（GUI.matrix）外面，
    /// 窗口按屏幕高度放大后圆心就错了，转 180° 时箭头飞到窗口左上角（2026-11-19 用户截图，1600 高的屏幕放大约 1.48 倍）。
    /// 这里先在单位矩阵下让它算出没缩放坐标里的旋转，再乘到窗口矩阵里面：先转、后缩放，圆心就是图标中心。
    /// </summary>
    public static void Icon(Vector2 center, float size, string name, Color c, float degrees)
    {
        if (!Repaint)
        {
            return;
        }

        var saved = GUI.matrix;
        GUI.matrix = Matrix4x4.identity;
        GUIUtility.RotateAroundPivot(degrees, center);
        GUI.matrix = saved * GUI.matrix;
        Icon(center, size, name, c);
        GUI.matrix = saved;
    }

    /// <summary>以 center 为中心画 size 大小的图标。</summary>
    public static void Icon(Vector2 center, float size, string name, Color c) =>
        Icon(new Rect(center.x - (size / 2), center.y - (size / 2), size, size), name, c);

    /// <summary>画一张彩色图片（不染色，跟着窗口淡入淡出），比如回放库里的难度档位图标。</summary>
    public static void Picture(Rect r, Texture2D? texture)
    {
        if (Repaint && texture != null)
        {
            GUI.DrawTexture(r, texture, ScaleMode.ScaleToFit, true, 0f, Fade(Color.white), 0f, 0f);
        }
    }

    // ---------- 颜色 ----------

    public static Color Fade(Color c) => new(c.r, c.g, c.b, c.a * Alpha * Dim);

    public static Color With(Color c, float alpha) => new(c.r, c.g, c.b, alpha);

    public static Color Mix(Color a, Color b, float t) => Color.Lerp(a, b, Mathf.Clamp01(t));

    private static Color Hex(int rgb) => new(((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, 1f);

    private static float Radius(Rect r, float radius) => Mathf.Min(radius, Mathf.Min(r.width, r.height) / 2);

    // ---------- 贴图 ----------

    /// <summary>一条 64 像素的淡出贴图：horizontal 为真时左边不透明、往右淡出；否则底部不透明、往上淡出（Unity 贴图第 0 行在底部）。</summary>
    private static Texture2D FadeTexture(bool horizontal)
    {
        const int size = 64;
        var t = new Texture2D(horizontal ? size : 1, horizontal ? 1 : size, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave,
        };
        for (var i = 0; i < size; i++)
        {
            var a = 1f - (i / (size - 1f));
            t.SetPixel(horizontal ? i : 0, horizontal ? 0 : i, new Color(1, 1, 1, a * a));
        }

        t.Apply();
        return t;
    }

    private static Texture2D GlowTexture()
    {
        const int size = 64;
        const float half = (size - 1) / 2f;
        var t = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave,
        };
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var a = 1f - Mathf.Clamp01(new Vector2(x - half, y - half).magnitude / half);
                t.SetPixel(x, y, new Color(1, 1, 1, a * a));
            }
        }

        t.Apply();
        return t;
    }
}
