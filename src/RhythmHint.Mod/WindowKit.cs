using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>按钮的样子：普通、主按钮（橙色）、幽灵（只有字，悬停时出底色）、危险（红色，确认用）。</summary>
internal enum ButtonKind
{
    Normal,
    Primary,
    Ghost,
    Danger,
}

/// <summary>屏幕键盘上一个键的状态。</summary>
internal enum KeyState
{
    Normal,

    /// <summary>正在选的这个框现在用的键（橙底）。</summary>
    Selected,

    /// <summary>分给了别的框（橙字），点了会互换。</summary>
    InUse,

    /// <summary>不能选（灰字），比如已经是打开设置窗口的快捷键。</summary>
    Blocked,
}

/// <summary>
/// 设置窗口的排版和控件。手写竖排游标（不用 GUILayout）：每个控件都拿到确定的矩形，动画、折叠、平滑滚动都好做，
/// 也不会出现 GUILayout 布局和绘制两遍控件数对不上的问题。
/// 卡片背景要先画、却要等里面画完才知道多高：用上一帧量到的高度（变化时晚一帧，有动画盖着看不出来）。
/// 坐标是当前 GUI 组里的；只认 <see cref="Clip"/> 以内的点击（滚出可见区的控件点不到）。
/// </summary>
internal sealed class Ui
{
    /// <summary>卡片内左右留白。</summary>
    public const float Pad = 18;

    /// <summary>卡片之间的空隙。</summary>
    public const float CardGap = 16;

    /// <summary>两列之间的空隙：一组设置不画卡片以后（2026-12-14），两列之间靠留白分开，比卡片间距宽。</summary>
    public const float ColumnGap = 40;

    /// <summary>滑块（含加减按钮和数值框）的总宽。</summary>
    public const float SliderWidth = 380;

    private const float RowMin = 54;

    /// <summary>量换行高度时比实际宽度少算的像素（见 <see cref="Row"/>）。</summary>
    private const float MeasureSlack = 14;

    private readonly Dictionary<string, float> _measured = new();
    private readonly Stack<Block> _blocks = new();
    private readonly Stack<(float Alpha, Matrix4x4 Matrix)> _staggerSaved = new();
    private float _staggerAppear = 1;
    private int _staggerDir;
    private int _staggerIndex;
    private readonly Stack<Group> _groups = new();
    private readonly Stack<(string Key, float Top, float Width, Rect Art)> _splits = new();

    // 套在别的滚动区里、内容比可见区高的滚动区（回放页的关卡列表、每一局列表）的屏幕位置和层数：上一遍画的（_nested）、这一遍画的（_nestedNext）。
    // 鼠标在这样的里层上滚动时外层不接滚轮，交给里层（滚轮事件里外层先画，只能用上一遍记下的位置判断）
    private readonly List<(Rect Screen, int Depth)> _nested = new();
    private readonly List<(Rect Screen, int Depth)> _nestedNext = new();

    /// <summary>当前这一栏的左边、宽度和游标（往下排）。</summary>
    public float X { get; set; }

    public float Y { get; set; }

    public float Width { get; set; }

    /// <summary>当前坐标系里看得见、点得到的区域。</summary>
    public Rect Clip { get; set; }

    /// <summary>关掉时控件只画不响应（窗口淡出中、引导盖在上面时）。</summary>
    public bool Interactive { get; set; } = true;

    /// <summary>动画和缓存高度的名字前缀（每页一个，不同页的同名控件互不影响）。</summary>
    public string Scope { get; set; } = string.Empty;

    /// <summary>最近一行（<see cref="Row"/>）的整行矩形：开关行点整行都能切换。</summary>
    public Rect LastRow { get; private set; }

    /// <summary>这一页控件的主色（2026-12-09 设置窗口改版：每一类设置一种颜色，开关、滑块、选中的卡片跟着这一类的颜色）。</summary>
    public Color Hue { get; set; } = Accent;

    /// <summary>主色亮一档（选中的字、悬停）。</summary>
    public Color HueLight => Color.Lerp(Hue, Color.white, 0.22f);

    /// <summary>
    /// 要闪一下的那一行（从搜索结果、「遇到问题」跳过来）：id 和控件的 id 一样，闪到 <see cref="FlashUntil"/>。
    /// 画到这一行时记下它在滚动区里的位置（<see cref="FlashContentY"/>），页面据此滚过去。
    /// </summary>
    public HashSet<string> FlashIds { get; } = new();

    public float FlashUntil { get; set; }

    /// <summary>这一帧画到要闪的那一行时，它在滚动内容里的纵坐标；没画到为 null。</summary>
    public float? FlashContentY { get; private set; }

    /// <summary>接下来画的几行改的是后方哪一块（悬停时在后方描出来）。</summary>
    public OverlayPart Point { get; set; }

    /// <summary>这一帧鼠标停在哪一块对应的行上。</summary>
    public OverlayPart Pointed { get; private set; }

    // 当前组（滚动区、折叠段）的原点在滚动区可见范围里的纵坐标、滚动区已滚过的距离：算闪烁那一行在内容里的位置
    private float _originY;
    private float _scrolled;

    // 两列：开始时的游标、每列不算拉伸的末尾、这一列拉伸过的高度
    private string _columns = string.Empty;
    private float _colTop;
    private float _colX;
    private float _colWidth;
    private float _colGap;
    private float _colStretch;
    private float _colEnd0;
    private float _colActual0;

    private string Key(string id) => Scope + id;

    private readonly Dictionary<(string, string, string, string), string> _keys = new();

    /// <summary>
    /// 动画、量过的高度这类按名字记的值：名字 = scope + prefix + id + suffix，同一组只拼一次、之后从缓存取。
    /// 原来各控件每个界面事件都拼几次字符串，设置窗口开着时一直在产生垃圾，攒多了卡一下（2026-12-14 验收）。拼出来的名字和原来一样。
    /// </summary>
    private string K(string scope, string prefix, string id, string suffix = "")
    {
        var k = (scope, prefix, id, suffix);
        if (!_keys.TryGetValue(k, out var key))
        {
            if (_keys.Count > 8000)
            {
                _keys.Clear();
            }

            key = scope + prefix + id + suffix;
            _keys[k] = key;
        }

        return key;
    }

    /// <summary>带当前 <see cref="Scope"/> 的名字（同 Key(prefix + id + suffix)，但只拼一次）。</summary>
    private string SK(string prefix, string id, string suffix = "") => K(Scope, prefix, id, suffix);

    /// <summary>悬停程度，名字已经拼好（<see cref="SK"/>）：同 <see cref="Hover"/>。</summary>
    private float HoverKeyed(string key, Rect r) => Motion.Animate(key, Over(r) && GUIUtility.hotControl == 0 ? 1 : 0, Motion.Feedback);

    /// <summary>卡片的圆角（2026-12-14 外观升级从 12 加大到 18）。</summary>
    public const float CardRadius = 18;

    private readonly Dictionary<string, float> _ripples = new();  // 开关刚打开的时刻（涟漪）
    private readonly Dictionary<string, float> _sheens = new();   // 主按钮刚悬停上的时刻（扫光）

    /// <summary>主按钮扫光：鼠标刚移上去时，一道窄高光从左扫到右（0.6 秒），只扫一次。精简动效时不扫。</summary>
    private void Sheen(string id, Rect body, float hover)
    {
        var key = SK("sheen:", id);
        if (hover < 0.05f)
        {
            _sheens.Remove(key);
            return;
        }

        if (!_sheens.TryGetValue(key, out var since))
        {
            _sheens[key] = since = Time.unscaledTime;
        }

        var p = (Time.unscaledTime - since) / 0.6f;
        if (Motion.Reduced || p >= 1 || !Repaint)
        {
            return;
        }

        var w = Mathf.Min(48, body.width * 0.3f);
        var x = body.x + 6 + ((body.width - 12 - w) * (p < 0.5f ? 2 * p * p : 1 - (2 * (1 - p) * (1 - p))));
        Glow(new Rect(x, body.y + 2, w, body.height - 4), With(Color.white, 0.35f * Mathf.Sin(p * Mathf.PI)));
    }

    // ---------- 鼠标 ----------

    public bool Over(Rect r)
    {
        var m = Event.current.mousePosition;
        return Interactive && Clip.Contains(m) && r.Contains(m);
    }

    private float _cardGapAt = float.NaN; // 最近一张卡片（或两列卡片）后面那段间距的结束位置

    // ---------- 快捷键提示 ----------

    /// <summary>鼠标停多久才出快捷键提示（秒）。</summary>
    public const float KeyTipDelay = 0.5f;

    private string? _keyTipId;
    private float _keyTipSince;
    private int _keyTipFrame = -10;
    private Vector2 _keyTipTop;
    private Vector2 _keyTipBottom;
    private string _keyTipText = string.Empty;

    /// <summary>
    /// 控件的快捷键（2026-12-14 用户：界面上尽量不要显示快捷键）：平时不写在控件上，鼠标在 r 上停 <see cref="KeyTipDelay"/> 秒后，
    /// 控件下方淡淡出一小行。这里只记下来，整个窗口画完后由 <see cref="DrawKeyTip"/> 画在最上面，免得被后画的卡片盖住；
    /// 位置先换成屏幕坐标再换回窗口最外层的坐标，滚动区、折叠段里的控件也对得上。完整的列表在通用 → 帮助。
    /// </summary>
    public void KeyTip(string id, Rect r, string keys)
    {
        if (keys.Length == 0 || !Over(r) || GUIUtility.hotControl != 0)
        {
            return;
        }

        // 换了控件，或者中间有一帧没悬停（移开又回来），重新计时
        if (!string.Equals(_keyTipId, id, StringComparison.Ordinal) || Time.frameCount - _keyTipFrame > 1)
        {
            _keyTipId = id;
            _keyTipSince = Time.unscaledTime;
        }

        _keyTipFrame = Time.frameCount;
        _keyTipText = keys;
        _keyTipTop = GUIUtility.GUIToScreenPoint(new Vector2(r.center.x, r.y));
        _keyTipBottom = GUIUtility.GUIToScreenPoint(new Vector2(r.center.x, r.yMax));
    }

    /// <summary>画快捷键提示：窗口内容画完后在最外层调用，area 是窗口范围（下面放不下时放到控件上方，左右挪进窗口）。</summary>
    public void DrawKeyTip(Rect area)
    {
        if (_keyTipId == null || _keyTipFrame != Time.frameCount)
        {
            return; // 这一帧没有控件报悬停
        }

        var shown = Mathf.Clamp01((Time.unscaledTime - _keyTipSince - KeyTipDelay) / 0.12f);
        if (shown <= 0)
        {
            return;
        }

        var w = Measure(_keyTipText, 12, Face.Mono, true).x + 16;
        const float h = 22;
        var below = GUIUtility.ScreenToGUIPoint(_keyTipBottom);
        var tip = new Rect(below.x - (w / 2), below.y + 6, w, h);
        if (tip.yMax > area.yMax - 6)
        {
            tip.y = GUIUtility.ScreenToGUIPoint(_keyTipTop).y - 6 - h;
        }

        tip.x = Mathf.Clamp(tip.x, area.x + 6, Mathf.Max(area.x + 6, area.xMax - 6 - w));
        var saved = Alpha;
        Alpha *= shown;
        Fill(tip, With(Base, 0.9f), 6);
        Stroke(tip, With(Color.white, 0.08f), 1, 6);
        Label(tip, _keyTipText, 12, Text2, Face.Mono, true, TextAnchor.MiddleCenter);
        Alpha = saved;
    }

    /// <summary>悬停程度 0–1（淡入淡出）。按住别的控件拖动时不算悬停。</summary>
    public float Hover(string id, Rect r)
    {
        // 键（Scope + "hv:" + id）缓存起来：原来每个控件每个界面事件拼两次字符串，设置窗口开着时每帧都在产生垃圾（2026-12-14 用户：待一会儿后卡一下）
        if (!_hoverKeys.TryGetValue((Scope, id), out var key))
        {
            if (_hoverKeys.Count > 4000)
            {
                _hoverKeys.Clear();
            }

            key = SK("hv:", id);
            _hoverKeys[(Scope, id)] = key;
        }

        return Motion.Animate(key, Over(r) && GUIUtility.hotControl == 0 ? 1 : 0, Motion.Feedback);
    }

    private readonly Dictionary<(string Scope, string Id), string> _hoverKeys = new();

    /// <summary>「row:行的纵坐标」：行的悬停键，按纵坐标缓存（同上，免得每行每个事件拼一次字符串）。</summary>
    private static string RowKey(int y)
    {
        if (!RowKeys.TryGetValue(y, out var key))
        {
            if (RowKeys.Count > 4000)
            {
                RowKeys.Clear();
            }

            key = "row:" + y.ToString(System.Globalization.CultureInfo.InvariantCulture);
            RowKeys[y] = key;
        }

        return key;
    }

    private static readonly Dictionary<int, string> RowKeys = new();
    private int _rowIndex; // 这一帧这一页画到第几行（行悬停的动画名）

    /// <summary>
    /// 拖动的控件用按名字定死的编号，不按画到第几个控件来排（GUIUtility.GetControlID）。复现（2026-12-16 用户）：在等待开始的关卡里
    /// 拖换手间隔，自动键数从 4K 变成 6K，上面键盘图多画两个键帽，滑条的编号跟着后移，正在拖的就断了，要松手重按。
    /// 从 2^30 起，碰不到 Unity 自己排的小编号。
    /// </summary>
    private static int DragControl(string key) => (key.GetHashCode() & 0x3FFFFFFF) | 0x40000000;

    private int _dragControl;
    private int _pointer;

    public void CapturePointer(int id, bool slider = false)
    {
        GUIUtility.hotControl = _pointer = id;
        _dragControl = slider ? id : 0;
    }

    // 文本选区和标题栏拖动的编号由 Unity 分配。只认本次调用刚取得的鼠标，不能接管别的窗口。
    public void TrackNativePointer(int before)
    {
        if (before != 0 || GUIUtility.hotControl == 0) return;
        _pointer = GUIUtility.hotControl;
        _dragControl = 0;
    }

    // 切页、失焦和快捷键关窗都可能使原控件收不到 MouseUp。hotControl 为整个游戏共用。
    public void ReleasePointer()
    {
        if (_pointer != 0 && GUIUtility.hotControl == _pointer) GUIUtility.hotControl = 0;
        _pointer = _dragControl = 0;
        _soloHeld = false;
    }

    /// <summary>正按着一条滑条拖。</summary>
    public bool Dragging => _dragControl != 0 && GUIUtility.hotControl == _dragControl;

    /// <summary>
    /// 点击：在 r 里按下、又在 r 里松开才算（按下后移出去松开就取消，和系统按钮一样）。pressed 是正按着。
    /// 每个控件每次绘制都要调用一次，控件编号才对得上。
    /// </summary>
    public bool Click(Rect r, out bool pressed)
    {
        var id = GUIUtility.GetControlID(FocusType.Passive);
        var e = Event.current;
        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown:
                if (e.button == 0 && Over(r))
                {
                    CapturePointer(id);
                    e.Use();
                }

                break;
            case EventType.MouseDrag:
                if (GUIUtility.hotControl == id)
                {
                    e.Use();
                }

                break;
            case EventType.MouseUp:
                if (GUIUtility.hotControl == id)
                {
                    ReleasePointer();
                    e.Use();
                    pressed = false;
                    return Over(r);
                }

                break;
        }

        pressed = GUIUtility.hotControl == id;
        return false;
    }

    public bool Click(Rect r) => Click(r, out _);

    // ---------- 排版 ----------

    public Rect Take(float height)
    {
        var r = new Rect(X, Y, Width, height);
        Y += height;
        return r;
    }

    public void Gap(float height) => Y += height;

    /// <summary>页标题：彩色图标块、大标题、一句说明。</summary>
    public void PageHeader(string icon, string title, string desc)
    {
        var textX = X + 62;
        var textW = Width - 62;
        var descH = WrappedHeight(desc, 14, textW);
        var r = Take(Mathf.Max(48, 34 + descH));
        var tile = new Rect(X, r.y + 1, 46, 46);
        Fill(tile, With(Accent, 0.14f), 12);
        Icon(tile.center, 24, icon, Accent2);
        Label(new Rect(textX, r.y - 2, textW, 32), title, 25, Text, Face.Display, true);
        Label(new Rect(textX, r.y + 32, textW, descH), desc, 14, Text3, wrap: true);
        Gap(20);
    }

    /// <summary>
    /// 开始一组设置，和 <see cref="EndCard"/> 配对。2026-12-14 用户在游戏里看过卡片式后说不用卡片式（照示意页第二版）：
    /// 一组设置不画底和边框，标题是一行灰色小字、右边一道细线到行尾，靠间距和标题分组；
    /// 给了 fill、border、bar 或 box 的（提示框、回放设置这类自成一块的）才画成卡片（圆角底、细边框，标题带图标）。
    /// note 是标题旁边的一句灰色说明，放不下时换到标题下面。
    /// </summary>
    public void BeginCard(string id, string? icon = null, string? title = null, Color? fill = null, Color? border = null, Color? bar = null,
        string? note = null, bool stretch = false, bool box = false)
    {
        var key = SK("card:", id);
        var top = Y;
        var staggered = _blocks.Count == 0; // 一页里最外层的每组设置各算一块，错开出现
        if (staggered)
        {
            PushStagger();
        }

        _measured.TryGetValue(key, out var height);
        var r = new Rect(X, top, Width, height);
        var boxed = box || fill != null || border != null || bar != null;
        if (boxed)
        {
            Fill(r, fill ?? With(Color.white, 0.035f), CardRadius);
            Stroke(r, border ?? With(Color.white, 0.055f), 1, CardRadius);
        }

        if (bar is { } color)
        {
            // 左边一道彩色竖条：附属于上面某个选项的一组参数
            Fill(new Rect(r.x, r.y, 3, r.height), color, new Vector4(CardRadius, 0, 0, CardRadius));
        }

        _blocks.Push(new Block(key, top) { Stretch = stretch, Staggered = staggered });
        if (title == null)
        {
            Gap(boxed ? 4 : 0);
            return;
        }

        if (!boxed)
        {
            GroupHeading(title, note);
            return;
        }

        var head = Take(42);
        var textX = head.x + Pad;
        if (icon != null)
        {
            Icon(new Vector2(head.x + Pad + 8, head.y + 25), 17, icon, Text3);
            textX += 26;
        }

        Label(new Rect(textX, head.y + 13, head.width - (textX - head.x) - Pad, 24), title, 14, Text2, bold: true);
        if (string.IsNullOrEmpty(note))
        {
            return;
        }

        var noteX = textX + Measure(title, 14, Face.Body, true).x + 12;
        var room = head.xMax - Pad - noteX;
        if (Measure(note!, 13).x <= room)
        {
            Label(new Rect(noteX, head.y + 13, room, 24), note!, 13, Text3);
            return;
        }

        var width = head.xMax - Pad - textX;
        var below = Take(WrappedHeight(note!, 13, width) + 6);
        Label(new Rect(textX, below.y - 2, width, below.height), note!, 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);
    }

    /// <summary>不画成卡片的一组设置的标题：灰色小字（和行的文字左对齐），后面可跟一句说明，再一道细线到行尾。</summary>
    public void GroupHeading(string title, string? note = null)
    {
        var head = Take(36);
        var x = head.x + Pad;
        var right = head.xMax - Pad;
        var tw = Measure(title, 13, Face.Body, true).x;
        Label(new Rect(x, head.y + 8, tw + 4, 22), title, 13, Text3, bold: true);
        x += tw + 12;
        if (!string.IsNullOrEmpty(note))
        {
            var shown = Ellipsize(note!, 12, Mathf.Max(0, right - x - 24));
            Label(new Rect(x, head.y + 8, right - x, 22), shown, 12, Text3);
            x += Measure(shown, 12).x + 12;
        }

        if (right - x > 8)
        {
            Fill(new Rect(x, head.y + 19, right - x, 1), With(Color.white, 0.07f));
        }
    }

    public void EndCard()
    {
        Gap(4);
        var b = _blocks.Pop();
        var natural = Y - b.Top;
        var height = natural;
        if (b.Stretch && _columns.Length > 0 && _measured.TryGetValue(SK("cols:", _columns), out var tall))
        {
            // 两列里这一列的最后一张卡片拉长到和另一列一样高（上一帧量到的高度，不算拉长的部分，免得只增不减）
            height = Mathf.Max(natural, _colTop + tall - CardGap - b.Top);
            _colStretch += height - natural;
            Y = b.Top + height;
        }

        _measured[b.Key] = height;
        Gap(CardGap);
        _cardGapAt = Y; // 卡片后面跟着的那段间距：滚动区收尾时如果最后就是它，不算进底部留白（见 EndScroll）
        if (b.Staggered)
        {
            PopStagger();
        }
    }

    // ---------- 换页时一块一块错开出现 ----------

    private const float StaggerDistance = 18;

    /// <summary>
    /// 换页的进场（2026-12-14 用户：往上弹出、从上往下揭开都难看，换一个更好的）：页里的东西一块一块错开出现，
    /// 每块（最外层的一组设置、总览的一个分区）晚一点，淡入并顺着换页方向（dir：1 从右边、-1 从左边、0 不滑）滑进来，到位前慢慢收住。
    /// appear 是这一页的线性时间进度。每块用整段的 78%，依次晚 4.5%，最多错开 22%。
    /// 精简动效时不错开。和 <see cref="EndStagger"/> 配对。
    /// </summary>
    public void BeginStagger(float appear, int dir)
    {
        _staggerAppear = Motion.Reduced ? 1 : appear;
        _staggerDir = dir;
        _staggerIndex = 0;
    }

    public void EndStagger() => _staggerAppear = 1;

    /// <summary>开始画一块：按它是这一页第几块算出现了多少，透明度和水平位置跟着变。和 <see cref="PopStagger"/> 配对。</summary>
    public void PushStagger()
    {
        _staggerSaved.Push((Alpha, GUI.matrix));
        if (_staggerAppear >= 1)
        {
            return;
        }

        var delay = Mathf.Min(_staggerIndex++ * 0.045f, 0.22f);
        var p = (_staggerAppear - delay) / 0.78f;
        var e = Motion.SpringEase(p, Motion.Navigation);
        Alpha *= Mathf.Lerp(0.52f, 1, Mathf.Clamp01(e * 1.45f));
        var dx = _staggerDir * StaggerDistance * (1 - e);
        if (Mathf.Abs(dx) > 0.01f)
        {
            GUI.matrix *= Matrix4x4.Translate(new Vector3(dx, 0, 0));
        }
    }

    public void PopStagger()
    {
        if (_staggerSaved.Count > 0)
        {
            var (alpha, matrix) = _staggerSaved.Pop();
            Alpha = alpha;
            GUI.matrix = matrix;
        }
    }

    /// <summary>
    /// 开始并排两列（和 <see cref="NextColumn"/>、<see cref="EndColumns"/> 配对）：当前宽度对半分，先排左列。
    /// 每列最后一张卡片用 BeginCard(stretch: true) 时拉长到两列一样高，底边对齐。不能嵌套。
    /// </summary>
    public void BeginColumns(string id, float gap = ColumnGap)
    {
        _columns = id;
        _colTop = Y;
        _colX = X;
        _colWidth = Width;
        _colGap = gap;
        _colStretch = 0;
        Width = (Width - gap) / 2;
    }

    public void NextColumn()
    {
        _colEnd0 = Y - _colStretch;
        _colActual0 = Y;
        _colStretch = 0;
        X = _colX + Width + _colGap;
        Y = _colTop;
    }

    public void EndColumns()
    {
        var end1 = Y - _colStretch;
        _measured[SK("cols:", _columns)] = Mathf.Max(_colEnd0, end1) - _colTop;
        Y = Mathf.Max(_colActual0, Y);
        X = _colX;
        Width = _colWidth;
        _columns = string.Empty;
        _cardGapAt = Y; // 两列的最后都是卡片，底下同样跟着一段卡片间距
    }

    /// <summary>
    /// 卡片里左右分栏：左边排设置行，右边一张插图（宽 artWidth、按 aspect 定高，不留黑边）。返回插图的矩形，调用方自己画；和 <see cref="EndSplit"/> 配对。
    /// 行比插图高时插图上下居中（用上一帧量到的行高）。
    /// </summary>
    public Rect BeginSplit(string id, float artWidth, float aspect, float gap = 22)
    {
        var key = SK("split:", id);
        _measured.TryGetValue(key, out var rows);
        var h = artWidth / aspect;
        var art = new Rect(X + Width - Pad - artWidth, Y + Mathf.Max(12, (rows - h) / 2), artWidth, h);
        _splits.Push((key, Y, Width, art));
        Width -= artWidth + gap;
        return art;
    }

    public void EndSplit()
    {
        var (key, top, width, art) = _splits.Pop();
        _measured[key] = Y - top;
        Width = width;
        Y = Mathf.Max(Y, art.yMax + 12);
    }

    /// <summary>
    /// 当前坐标（在滚动区、折叠段里）换到最外层、也就是窗口里的坐标：加上外面每一层的左上角。标题飞行用
    /// （原来经屏幕坐标换算，窗口缩放和 GUI.matrix 叠在一起时算偏，2026-12-14 用户：飞的位置不对）。
    /// </summary>
    public Vector2 ToWindow(Vector2 p)
    {
        foreach (var g in _groups)
        {
            p += g.Origin;
        }

        return p;
    }

    /// <summary>
    /// 一行画完时调用：鼠标停在这一行上时记下它改的是后方哪一块（<see cref="Point"/>）；它是要闪的那一行时画一圈闪烁、记下位置。
    /// 自己排的行（不经过 <see cref="Row"/>）也调它。
    /// </summary>
    public void Mark(string? id, Rect r)
    {
        if (Point != OverlayPart.None && Over(r))
        {
            Pointed = Point;
        }

        if (id == null || Time.unscaledTime > FlashUntil || !FlashIds.Contains(id))
        {
            return;
        }

        FlashContentY = Mathf.Min(FlashContentY ?? float.MaxValue, _originY + r.y + _scrolled);
        var left = Mathf.Clamp01((FlashUntil - Time.unscaledTime) / 0.6f);
        var pulse = 0.5f + (0.5f * Mathf.Sin(Time.unscaledTime * 7f));
        var box = new Rect(r.x + 4, r.y + 3, r.width - 8, r.height - 6);
        Fill(box, With(Hue, left * (0.08f + (0.1f * pulse))), 9);
        Stroke(box, With(Hue, left * (0.45f + (0.4f * pulse))), 1.5f, 9);
    }

    /// <summary>
    /// 输入框（搜索）：IMGUI 的 TextField，字体跟窗口一样，光标和选中的底色用主色。focused 是这一帧有没有键盘焦点。
    /// 打字时游戏收不到按键靠 <see cref="GameInputBlock"/>；补丁没装上时调用方不放输入框。
    /// </summary>
    public string TextField(string name, Rect r, string text, int size, out bool focused)
    {
        var result = text;
        if (Interactive)
        {
            GUI.SetNextControlName(name);
            var skin = GUI.skin.settings;
            var (cursor, selection) = (skin.cursorColor, skin.selectionColor);
            var before = GUIUtility.hotControl;
            try
            {
                skin.cursorColor = Hue;
                skin.selectionColor = With(Hue, 0.35f);
                result = GUI.TextField(r, text, InputStyle(size, Text));
            }
            finally
            {
                // IMGUI 可在处理输入时提前退出。皮肤与游戏共用，不能把搜索框的配色带回去。
                skin.cursorColor = cursor;
                skin.selectionColor = selection;
                TrackNativePointer(before);
            }
        }
        else
        {
            Label(r, text, size, Text);
        }

        focused = Interactive && GUI.GetNameOfFocusedControl() == name;
        return result;
    }

    /// <summary>
    /// 卡片里的一行：左边图标、名字和一句说明（可没有），右边留给控件，返回控件的矩形（右对齐、上下居中）。
    /// 名字和说明在左边那一栏里换行，英文、韩文长一些也放得下。
    /// </summary>
    public Rect Row(string? icon, string title, string? sub, float controlWidth, float controlHeight, string? tag = null, Color? tagColor = null, string? id = null)
    {
        var textX = X + Pad + (icon != null ? 34 : 0);
        var textW = Width - (textX - X) - Pad - controlWidth - (controlWidth > 0 ? 18 : 0);
        var tagW = string.IsNullOrEmpty(tag) ? 0 : Measure(tag!, 11, Face.Body, true).x + 24;
        var titleW = textW - tagW;
        // 窗口按 GUI.matrix 放大画，放大后的字形略宽，有时比按 1080p 量的多折一行（2026-12-09 实测：两列里的说明被下一行压住）：按略窄的宽度量，宁可多留一行
        var titleH = Mathf.Max(22, WrappedHeight(title, 15, titleW - MeasureSlack));
        var subH = string.IsNullOrEmpty(sub) ? 0 : WrappedHeight(sub!, 13, textW - MeasureSlack);
        var content = titleH + (subH > 0 ? subH + 2 : 0);
        var r = Take(Mathf.Max(RowMin, Mathf.Max(content, controlHeight) + 20));
        LastRow = r;
        Mark(id, r);
        if (_blocks.Count > 0)
        {
            _blocks.Peek().Rows++;
        }

        // 行与行之间不画线（2026-12-14 外观升级），鼠标停在哪一行，那一行整行亮一点。
        // 动画名按这一页里第几行取（BeginFrame 时从 0 数起，Scope 区分各页）：原来按行的 y 取，y 含滚动距离，滚动时每像素一个新名字，
        // 悬停高亮断掉、动画值只增不减（2026-12-14 验收）
        var rowHover = Hover(RowKey(_rowIndex++), r);
        if (rowHover > 0.01f)
        {
            Fill(new Rect(r.x + 6, r.y + 2, r.width - 12, r.height - 4), With(Color.white, 0.035f * rowHover), 12);
        }

        var top = r.y + ((r.height - content) / 2);
        if (icon != null)
        {
            Icon(new Vector2(X + Pad + 10, top + 11), 19, icon, Text3);
        }

        Label(new Rect(textX, top, titleW, titleH), title, 15, Text, wrap: true, anchor: TextAnchor.UpperLeft);
        if (tagW > 0)
        {
            // 名字后面的小标签（试验性）：跟在名字第一行的末尾
            var shown = Mathf.Min(Measure(title, 15).x, titleW);
            Tag(new Vector2(textX + shown + 10, top + 1), tag!, tagColor ?? Warn);
        }

        if (subH > 0)
        {
            Label(new Rect(textX, top + titleH + 2, textW, subH), sub!, 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);
        }

        return new Rect(r.xMax - Pad - controlWidth, r.y + ((r.height - controlHeight) / 2), controlWidth, controlHeight);
    }

    /// <summary>卡片里的一段说明（灰色小字，左右留白）。</summary>
    public void Hint(string text, float bottom = 14)
    {
        if (text.Length == 0)
        {
            return;
        }

        var w = Width - (Pad * 2);
        var h = WrappedHeight(text, 13, w - MeasureSlack);
        Label(new Rect(X + Pad, Y, w, h), text, 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);
        Gap(h + bottom);
    }

    /// <summary>
    /// 可折叠的一段（高级参数等）：展开 / 收起时高度和透明度一起动，超出部分裁掉。
    /// 返回要不要画里面的内容（完全收起时不画，也就点不到）；不管返回什么都要调用 <see cref="EndFold"/>。
    /// </summary>
    public bool BeginFold(string id, bool open)
    {
        var key = SK("fold:", id);
        var t = Motion.Animate(SK("fold:", id, ":t"), open ? 1 : 0, Motion.Disclosure);
        if (Motion.Reduced)
        {
            t = open ? 1 : 0;
        }
        _measured.TryGetValue(key, out var height);
        var visible = new Rect(X, Y, Width, height * t);
        _groups.Push(new Group(key, X, Y + visible.height, Clip, Alpha, visible.position, t) { OriginY = _originY, Enabled = Interactive });
        Interactive &= open; // 收起中只画内容，鼠标松开不能触发里面的按钮
        _originY += visible.y;
        GUI.BeginGroup(visible);
        Clip = Intersect(new Rect(Clip.x - visible.x, Clip.y - visible.y, Clip.width, Clip.height), new Rect(0, 0, visible.width, visible.height));
        X -= visible.x;
        Y = 0;
        Alpha *= Mathf.Clamp01(t * 2.5f);
        return open || t > 0.001f;
    }

    /// <summary>每次画窗口前调用：清掉上一次（比如出过错）没配对留下的折叠段、滚动区和卡片记录。GUI 自己的裁剪栈 Unity 每个事件会重置。</summary>
    public void BeginFrame()
    {
        BeginSolo();
        _groups.Clear();
        _blocks.Clear();
        _staggerSaved.Clear();
        _staggerAppear = 1;
        _splits.Clear();
        _nested.Clear();
        _nested.AddRange(_nestedNext);
        _nestedNext.Clear();
        Pointed = OverlayPart.None;
        Point = OverlayPart.None;
        FlashContentY = null;
        _originY = 0;
        _scrolled = 0;
        _columns = string.Empty;
        _rowIndex = 0;
    }

    /// <summary>
    /// 画到一半出错时调用：把还没关的折叠段、滚动区（GUI.BeginGroup）全部关上，清掉卡片栈，坐标和透明度回到最外层。
    /// </summary>
    public void Unwind()
    {
        ReleasePointer();
        while (_groups.Count > 0)
        {
            var g = _groups.Pop();
            GUI.EndGroup();
            X = g.X;
            Y = g.After;
            Clip = g.Clip;
            Alpha = g.Alpha;
        }

        _blocks.Clear();
        _staggerSaved.Clear();
        _staggerAppear = 1;
    }

    public void EndFold()
    {
        var g = _groups.Pop();
        _measured[g.Key] = Y;
        Interactive = g.Enabled;
        _originY = g.OriginY;
        GUI.EndGroup();
        X = g.X;
        Y = g.After;
        Clip = g.Clip;
        Alpha = g.Alpha;
    }

    /// <summary>
    /// 开始一块能滚动的区域（滚轮平滑滚动、右边细滚动条可拖）。里面从 (padX, padTop) 开始排，宽度扣掉两边留白。
    /// 和 <see cref="EndScroll"/> 配对。<paramref name="reset"/> 为真时回到顶部（换页）。
    /// </summary>
    public void BeginScroll(string id, Rect viewport, float padX, float padTop, bool reset)
    {
        var key = K(string.Empty, "scroll:", id);
        _measured.TryGetValue(key, out var content);
        _measured.TryGetValue(K(string.Empty, "scroll:", id, ":target"), out var target);
        var max = Mathf.Max(0, content - viewport.height);
        var e = Event.current;
        var depth = _groups.Count;
        if (depth > 0 && max > 0)
        {
            var min = GUIUtility.GUIToScreenPoint(viewport.min);
            _nestedNext.Add((new Rect(min, GUIUtility.GUIToScreenPoint(viewport.max) - min), depth));
        }

        if (e.type == EventType.ScrollWheel && Over(viewport) && !InnerTakesWheel(depth))
        {
            target += e.delta.y * 18;
            e.Use();
        }

        target = reset ? 0 : Mathf.Clamp(target, 0, max);
        _measured[K(string.Empty, "scroll:", id, ":target")] = target;
        if (reset)
        {
            Motion.Set(key, 0);
        }

        var shown = Motion.Animate(key, target, Motion.Feedback);
        if (shown > max)
        {
            // 内容变短了（收起「更多设置」）：滚动位置马上跟到新的底，不慢慢追，免得底下先空出一大块再收回去
            Motion.Set(key, max);
            shown = max;
        }

        _groups.Push(new Group(key, X, Y, Clip, Alpha, viewport.position, shown) { Width = Width, Viewport = viewport, Max = max, OriginY = _originY });
        _originY = 0;
        _scrolled = shown;
        GUI.BeginGroup(viewport);
        Clip = Intersect(new Rect(Clip.x - viewport.x, Clip.y - viewport.y, Clip.width, Clip.height), new Rect(0, 0, viewport.width, viewport.height));
        X = padX;
        Width = viewport.width - (padX * 2);
        Y = padTop - shown;
    }

    /// <summary>鼠标停在比 depth 更里层、还能滚动的滚动区上（上一遍画时记下的位置）。</summary>
    private bool InnerTakesWheel(int depth)
    {
        var p = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
        foreach (var n in _nested)
        {
            if (n.Depth > depth && n.Screen.Contains(p))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 滚动区收尾。padBottom 是滚到底时最后一样东西下面的留白：最后是卡片（或两列卡片）时不再加卡片后面那段间距，
    /// 留白正好是 padBottom（2026-12-14 用户：滚到底时下面的留白要和左右边距一样，展开、收起都不变）。
    /// </summary>
    public void EndScroll(float padBottom)
    {
        var g = _groups.Pop();
        var shown = g.T;
        var end = Mathf.Approximately(Y, _cardGapAt) ? Y - CardGap : Y;
        _measured[g.Key] = end + shown + padBottom;
        DrawScrollbar(g);
        _originY = g.OriginY;
        GUI.EndGroup();
        X = g.X;
        Y = g.After;
        Width = g.Width;
        Clip = g.Clip;
    }

    /// <summary>右边的细滚动条：内容比可见区高时出现，悬停或拖动时变粗变亮，可以拖。</summary>
    private void DrawScrollbar(Group g)
    {
        var id = DragControl(K(string.Empty, g.Key, string.Empty, ":bar"));
        if (g.Max <= 0)
        {
            if (GUIUtility.hotControl == id)
            {
                ReleasePointer();
            }

            return;
        }

        var view = g.Viewport.size;
        var content = view.y + g.Max;
        var thumbH = Mathf.Max(40, view.y * view.y / content);
        var track = new Rect(view.x - 12, 6, 10, view.y - 12);
        var thumb = new Rect(track.x, track.y + ((track.height - thumbH) * (g.T / g.Max)), track.width, thumbH);
        var e = Event.current;
        var key = K(string.Empty, g.Key, string.Empty, ":target");
        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown:
                if (e.button == 0 && Over(track))
                {
                    CapturePointer(id);
                    _measured[K(string.Empty, g.Key, string.Empty, ":grab")] = thumb.Contains(e.mousePosition) ? e.mousePosition.y - thumb.y : thumbH / 2;
                    e.Use();
                }

                break;
            case EventType.MouseDrag:
                if (GUIUtility.hotControl == id)
                {
                    var grab = _measured.TryGetValue(K(string.Empty, g.Key, string.Empty, ":grab"), out var held) ? held : thumbH / 2;
                    var y = e.mousePosition.y - grab - track.y;
                    _measured[key] = Mathf.Clamp(y / Mathf.Max(1, track.height - thumbH) * g.Max, 0, g.Max);
                    Motion.Set(g.Key, _measured[key]);
                    e.Use();
                }

                break;
            case EventType.MouseUp:
                if (GUIUtility.hotControl == id)
                {
                    ReleasePointer();
                    e.Use();
                }

                break;
        }

        var active = GUIUtility.hotControl == id ? 1 : Motion.Animate(K(string.Empty, g.Key, string.Empty, ":hv"), Over(track) ? 1 : 0, Motion.Feedback);
        var w = Mathf.Lerp(4, 7, active);
        Fill(new Rect(thumb.xMax - w - 1, thumb.y, w, thumb.height), With(Color.white, Mathf.Lerp(0.14f, 0.28f, active)), w / 2);
    }

    // ---------- 控件 ----------

    /// <summary>一行：名字和开关。点整行都能切换（和以前一样，点名字也行）。</summary>
    public bool Switch(string id, string? icon, string title, string? sub, bool value, string? tag = null)
    {
        var r = Row(icon, title, sub, 44, 24, tag, id: id);
        return SwitchControl(id, r, LastRow, value);
    }

    /// <summary>开关本身：橙色为开，圆点弹到右边；按住时圆点变宽。hit 是能点的范围。</summary>
    public bool SwitchControl(string id, Rect r, Rect hit, bool value)
    {
        if (Click(hit, out var pressed))
        {
            value = !value;
            if (value)
            {
                _ripples[SK("sw:", id)] = Time.unscaledTime;
            }
        }

        var t = Motion.Animate(SK("sw:", id), value ? 1 : 0, Motion.Toggle);
        var hover = HoverKeyed(SK("hv:sw:", id), hit);
        var on = Mathf.Clamp01(t);
        if (on > 0.01f)
        {
            Glow(new Rect(r.x - 12, r.y - 10, r.width + 24, r.height + 20), With(Hue, 0.32f * on));
        }

        var track = Mix(Mix(With(Color.white, 0.12f), Hue, on), Color.white, hover * 0.07f);
        Fill(r, track, r.height / 2);
        if (!Motion.Reduced && _ripples.TryGetValue(SK("sw:", id), out var since))
        {
            var p = (Time.unscaledTime - since) / 0.44f;
            if (p < 1)
            {
                var radius = (r.height / 2) + (10 * Motion.SpringEase(p));
                var c = new Vector2(r.xMax - (r.height / 2), r.center.y);
                Stroke(new Rect(c.x - radius, c.y - radius, radius * 2, radius * 2), With(Hue, 0.7f * (1 - p)), 2, radius);
            }
            else
            {
                _ripples.Remove(SK("sw:", id));
            }
        }
        // 圆钮按开关高度算，四周各留 3：原来写死 18 高，只合 24 高的开关；手序编辑器播放条的打拍声开关 26 高，圆钮偏上（2026-12-14 用户）
        var knob = r.height - 6;
        var knobW = knob + Motion.Move(5 * Motion.Animate(SK("press:sw:", id), pressed ? 1 : 0, Motion.Press));
        var x = Mathf.LerpUnclamped(r.x + 3, r.xMax - 3 - knobW, t);
        Fill(new Rect(x, r.y + 3, knobW, knob), Color.white, knob / 2); // 不画投影（2026-12-14 用户：不要加阴影；原来圆钮底下一道黑色偏移）
        return value;
    }

    /// <summary>快捷键一行右边的控件有多宽：键帽，再加禁用的开关。</summary>
    public static float HotkeyWidth(float cap) => cap + 16 + 44;

    /// <summary>
    /// 快捷键一行右边的控件：键帽，右边一个开关，关掉就是禁用（2026-12-16 用户：可能和别的 Mod 冲突）。禁用时键帽变灰、点不动，原来设的键还写在上面。
    /// 返回键帽有没有点到。
    /// </summary>
    public bool Hotkey(string id, Rect r, string shown, bool recording, ref bool off)
    {
        var sw = new Rect(r.xMax - 44, r.center.y - 12, 44, 24);
        off = !SwitchControl(id + "on", sw, new Rect(sw.x - 8, r.y, sw.width + 16, r.height), !off);
        return Keycap(id, new Rect(r.x, r.y, r.width - 44 - 16, r.height), shown, off ? KeyState.Blocked : recording ? KeyState.Selected : KeyState.Normal, 18);
    }

    /// <summary>分段选择的总宽。</summary>
    public static float SegmentedWidth(string[] labels)
    {
        var w = 6f;
        foreach (var label in labels)
        {
            w += Measure(label, 14, Face.Body, true).x + 28;
        }

        return w + (2 * (labels.Length - 1));
    }

    /// <summary>
    /// 分段选择：选中的那段是亮一档的底、橙色字和细橙边，换选项时这块底弹簧滑过去。
    /// r 比 <see cref="SegmentedWidth"/> 窄时各段按比例收窄，不伸出 r（2026-12-13 用户截图：首页排键拼板的强弱拍「高力度」伸出拼板）。
    /// </summary>
    private Rect[] _segItems = new Rect[8];

    public int Segmented(string id, Rect r, string[] labels, int selected) => Segmented(id, r, labels, selected, out _);

    public int Segmented(string id, Rect r, string[] labels, int selected, out bool clicked)
    {
        clicked = false;
        Fill(r, With(Color.white, 0.05f), 10);
        var x = r.x + 3;
        if (_segItems.Length < labels.Length)
        {
            _segItems = new Rect[labels.Length];
        }

        var items = _segItems; // 复用（原来每个界面事件新建）
        var fit = Mathf.Min(1, (r.width - 6 - (2 * (labels.Length - 1))) / (SegmentedWidth(labels) - 6 - (2 * (labels.Length - 1))));
        for (var i = 0; i < labels.Length; i++)
        {
            var w = (Measure(labels[i], 14, Face.Body, true).x + 28) * fit;
            items[i] = new Rect(x, r.y + 3, w, r.height - 6);
            x += w + 2;
            if (Click(items[i]))
            {
                clicked = true;
                selected = i;
            }
        }

        if (selected >= 0 && selected < items.Length)
        {
            // 选中框的位置相对这排选项算：整排在动（手序编辑器的抽屉滑出、设置窗口换页滑进来）时选中框跟着一起走，
            // 只在换选项时滑过去。原来追屏幕上的绝对位置，整排一动选中框就落在后面、和选项错开（2026-12-14 用户）
            var target = items[selected];
            var local = new Rect(target.x - r.x, target.y, target.width, target.height);
            var pill = Motion.Selection(local, SK("seg:", id, ":head"), SK("seg:", id, ":tail"), SK("seg:", id, ":w"));
            pill.x += r.x;
            Fill(pill, With(Color.white, 0.12f), 8);
            Stroke(pill, With(Hue, 0.45f), 1, 8);
        }

        for (var i = 0; i < labels.Length; i++)
        {
            var hover = HoverKeyed(SK("hv:seg:", id, TextCache.Int(i)), items[i]);
            var color = i == selected ? Text : Mix(Text3, Text2, hover);
            Label(items[i], labels[i], 14, color, bold: i == selected, anchor: TextAnchor.MiddleCenter);
        }

        return selected;
    }

    /// <summary>一行：名字和分段选择。</summary>
    public int Choice(string id, string? icon, string title, string? sub, int selected, params string[] options)
    {
        var r = Row(icon, title, sub, SegmentedWidth(options), 36, id: id);
        return Segmented(id, r, options, selected);
    }

    /// <summary>两个选项的分段选择（前一个对应 false）。</summary>
    public bool Choice(string id, string? icon, string title, string? sub, bool value, string no, string yes) =>
        Choice(id, icon, title, sub, value ? 1 : 0, no, yes) == 1;

    /// <summary>这一行的 id 是不是正要闪的（从搜索、遇到问题跳过来），用来自动展开它所在的折叠段。</summary>
    public bool Flashing(params string[] ids) => Time.unscaledTime < FlashUntil && Array.Exists(ids, FlashIds.Contains);

    /// <summary>让滚动区滚到内容里的 y（下一帧起平滑滚过去）。</summary>
    public void ScrollTo(string id, float y) => _measured[K(string.Empty, "scroll:", id, ":target")] = Mathf.Max(0, y);

    /// <summary>让内容里 top–bottom 这一段出现在高 view 的可见区里：已经看得见就不动，否则滚最少的距离（键盘上下选中时用）。</summary>
    public void ScrollIntoView(string id, float top, float bottom, float view)
    {
        var key = K(string.Empty, "scroll:", id, ":target");
        _measured.TryGetValue(key, out var target);
        if (top < target)
        {
            target = top;
        }
        else if (bottom > target + view)
        {
            target = bottom - view;
        }

        _measured[key] = Mathf.Max(0, target);
    }

    /// <summary>一行：名字和滑块。窄的地方（两列、拼板）滑块跟着缩短，名字至少留四成宽。</summary>
    public float Slider(string id, string? icon, string title, string? sub, float value, float min, float max, float step, Func<float, string> format, bool solo = false)
    {
        var dim = ShowSolo(id);
        var r = Row(icon, title, sub, Mathf.Min(SliderWidth, (Width - (Pad * 2)) * 0.58f), 30, id: id);
        var row = LastRow;
        value = Slider(id, r, value, min, max, step, format, solo: solo);
        Dim = dim;
        if (string.Equals(_soloId, id, StringComparison.Ordinal))
        {
            _soloRect = new Rect(row.x + 6, row.y + 2, row.width - 12, row.height - 4); // 下一帧在这一行底下垫底色
        }

        return value;
    }

    // ---------- 拖滑条时只留这一行 ----------

    private string? _soloId;   // 正在拖（或刚松手、还在淡回来）的滑条
    private bool _soloHeld;
    private float _soloSince;
    private float _soloFrom;
    private Rect _soloRect;

    /// <summary>
    /// 拖滑条时窗口淡出了多少（0–1）。2026-12-16 用户：下落面板放在中间时会被设置窗口挡住，拖不透明度、缩放这些时看不到效果，
    /// 要把窗口除滑条那一块以外的都藏起来。只用在改画面的滑条上（Slider 的 solo）；松手淡回来。
    /// </summary>
    public float Solo { get; private set; }

    /// <summary>每次画窗口开头算淡出多少，写进 <see cref="WindowSkin.Dim"/>；画完由 SettingsWindow 还原成 1。</summary>
    private void BeginSolo()
    {
        _soloHeld &= GUIUtility.hotControl != 0 && Interactive;
        Solo = _soloId == null ? 0 : Mathf.Clamp01(Motion.Animate("win:solo", _soloHeld ? 1 : 0, Motion.Feedback));
        if (!_soloHeld && Solo < 0.01f && GUIUtility.hotControl == 0)
        {
            _soloId = null;
            Solo = 0;
        }

        Dim = 1 - Solo;
    }

    /// <summary>id 是留下来的那一条时，垫上底色、让接下来画的不淡出。返回原来的 Dim，画完要写回去。</summary>
    private float ShowSolo(string id)
    {
        var dim = Dim;
        if (Solo > 0 && string.Equals(_soloId, id, StringComparison.Ordinal))
        {
            Dim = 1;
            Fill(_soloRect, With(Base, 0.86f * Solo), 12);
            Stroke(_soloRect, With(Color.white, 0.1f * Solo), 1, 12);
        }

        return dim;
    }

    /// <summary>这一条正在拖：拖动了几像素，或者按住超过 0.15 秒才开始淡出，只点一下滑轨时窗口不闪。</summary>
    private void HoldSolo(string id, float mouse)
    {
        if (!string.Equals(_soloId, id, StringComparison.Ordinal))
        {
            _soloId = id;
            _soloSince = Time.unscaledTime;
            _soloFrom = mouse;
            _soloHeld = false;
            Motion.Set("win:solo", 0);
        }

        _soloHeld |= Mathf.Abs(mouse - _soloFrom) > 3 || Time.unscaledTime - _soloSince > 0.15f;
    }

    /// <summary>
    /// 整数滑块（毫秒、音符数、角度）。故意不和 <see cref="Slider(string, string?, string, string?, float, float, float, float, Func{float, string})"/> 同名：
    /// 同名重载时这里转调小数版，整数参数会被编译器挑回这个重载自己，无限递归把游戏撑崩（2026-11-19 引导翻到排键页时崩溃）。
    /// </summary>
    public int SliderInt(string id, string? icon, string title, string? sub, int value, int min, int max, int step, Func<int, string> format, bool solo = false)
    {
        // 转成小数版要用的格式化：委托只建一次，这一次的格式化放在字段里（原来每次调用都新建一个带闭包的委托，2026-12-14 验收）
        _intFormat = format;
        _intFormatAsFloat ??= v => _intFormat!(Mathf.RoundToInt(v));
        return Mathf.RoundToInt(Slider(id, icon, title, sub, (float)value, min, max, step, _intFormatAsFloat, solo));
    }

    private DragVelocity _sliderVelocity;
    private float _sliderPosition;
    private Func<int, string>? _intFormat;
    private Func<float, string>? _intFormatAsFloat;

    /// <summary>
    /// 滑块：两边加减按钮（每次一格），中间可拖的条，右边数值框。值按 step 取整。
    /// 点加减时圆点滑过去，拖动时跟手。valueBox 为假时不画右边的数值框（总览的小卡片，数值写在卡片右上角）。
    /// </summary>
    /// <param name="solo">拖的时候窗口其余部分淡出，只留这一条（改画面的滑条用，见 <see cref="Solo"/>）。</param>
    public float Slider(string id, Rect r, float value, float min, float max, float step, Func<float, string> format, bool compact = false,
        bool valueBox = true, bool solo = false)
    {
        var alone = solo && compact && string.Equals(_soloId, id, StringComparison.Ordinal) && Solo > 0;
        var dim = Dim;
        if (alone)
        {
            _soloRect = new Rect(r.x - 10, r.y - 4, r.width + 20, r.height + 8);
            ShowSolo(id);
            valueBox = true; // 另写的数值跟着窗口淡出了：弹出数值气泡
        }

        var cy = r.center.y;
        var minus = new Rect(r.x, cy - 13, 26, 26);
        var box = valueBox ? new Rect(r.xMax - 72, cy - 14, 72, 28) : new Rect(r.xMax + 8, cy - 14, 0, 28);
        var plus = new Rect(box.x - 8 - 26, cy - 13, 26, 26);
        var track = compact ? new Rect(r.x + 8, cy - 11, r.width - 16, 22) : new Rect(minus.xMax + 10, cy - 11, plus.x - 10 - (minus.xMax + 10), 22);
        var range = max - min;
        var key = SK("sl:", id);
        // 玩家这一帧动了这个滑块才取整、写回；没动就原样返回。打开页面、后台预排（SettingsWindow.Prewarm）都会走到这里，
        // 原来会把手改的、旧版本留下的不在刻度上的值悄悄改掉（2026-11-19 游戏实测：Settings.xml 里的 131 没开排键页就成了 130）
        var original = value;
        var touched = false;
        if (!compact && StepButton(id + "-", minus, "minus"))
        {
            value -= step;
            touched = true;
        }

        if (!compact && StepButton(id + "+", plus, "plus"))
        {
            value += step;
            touched = true;
        }

        var cid = DragControl(key);
#if RHYTHMHINT_DEV
        using var simulated = AutoShot.SliderInput(id, track);
        if (AutoShot.SliderPressed(id) is { } at)
        {
            Press(track.x + (track.width * at));
        }
#endif
        var e = Event.current;
        switch (e.GetTypeForControl(cid))
        {
            case EventType.MouseDown:
                if (e.button == 0 && range > 0 && Over(new Rect(track.x - 8, track.y, track.width + 16, track.height)))
                {
                    Press(e.mousePosition.x);
                    e.Use();
                }

                break;
            case EventType.MouseDrag:
                if (Interactive && GUIUtility.hotControl == cid)
                {
                    _sliderPosition = Mathf.InverseLerp(track.x, track.xMax, e.mousePosition.x);
                    _sliderVelocity.Sample(_sliderPosition, Time.realtimeSinceStartup);
                    value = min + (_sliderPosition * range);
                    touched = true;
                    e.Use();
                }

                break;
            case EventType.MouseUp:
                if (GUIUtility.hotControl == cid)
                {
                    ReleasePointer();
                    if (Interactive && !Motion.Reduced)
                    {
                        var speed = _sliderVelocity.Release(Time.realtimeSinceStartup, 200 / Mathf.Max(1, track.width));
                        Motion.Set(key, _sliderPosition, speed);
                    }

                    e.Use();
                }

                break;
        }

        void Press(float x)
        {
            CapturePointer(cid, slider: true);
            _sliderPosition = Mathf.InverseLerp(track.x, track.xMax, x);
            _sliderVelocity.Begin(_sliderPosition, Time.realtimeSinceStartup);
            value = min + (_sliderPosition * range);
            touched = true;
        }

        value = Mathf.Clamp(value, min, max);
        if (step > 0)
        {
            // 按格取整；小数步长四舍五入到 4 位，免得 0.05 累加成 0.30000001
            value = (float)Math.Round(min + (Mathf.Round((value - min) / step) * step), 4);
            value = Mathf.Clamp(value, min, max);
        }

        var dragging = Interactive && GUIUtility.hotControl == cid;
        var t = range > 0 ? (value - min) / range : 1;
        // 手指下的圆钮连续移动。取整只影响设置数值，松手后再从当前位置滑到刻度。
        if (dragging || Motion.Reduced)
        {
            Motion.Set(key, dragging ? _sliderPosition : t);
        }

        if (solo && dragging)
        {
            HoldSolo(id, e.mousePosition.x);
        }

        var shown = Mathf.Clamp01(Motion.Animate(key, t, Motion.Feedback));
        var hover = dragging ? 1 : HoverKeyed(SK("hv:sl:", id), track);
        var line = new Rect(track.x, cy - 2.5f, track.width, 5);
        Fill(line, With(Color.white, 0.1f), 2.5f);
        var filled = new Rect(line.x, line.y, line.width * shown, 5);
        if (filled.width > 1)
        {
            Glow(new Rect(filled.x - 8, cy - 11, filled.width + 16, 22), With(Hue, 0.3f));
        }

        Fill(filled, Hue, 2.5f);
        var knob = new Vector2(track.x + (track.width * shown), cy);
        Circle(knob, 9 + (hover * 5), With(Hue, 0.22f * hover));
        Circle(knob, 9 + (hover * 0.8f), Color.white);
        if (hover > 0.01f && compact && valueBox)
        {
            // 数值气泡：拖动或悬停时浮在圆点上方。只给哪里都看不到数值的滑条（紧凑、调用方也没另写数值，比如编辑器的音量）；
            // 右边有数值框或调用方自己写了数值的不弹（2026-12-14 用户：右边已经有数值了，鼠标放上去不要再显示）。valueBox: false 表示调用方另写了数值
            var label = format(touched ? value : original);
            var bw = Measure(label, 12, Face.Mono, true).x + 16;
            var bubble = new Rect(knob.x - (bw / 2), cy - 38 + Motion.Move(3 * (1 - hover)), bw, 24);
            var saved = Alpha;
            Alpha *= hover;
            Fill(bubble, Hue, 7);
            Label(bubble, label, 12, Ink, Face.Mono, true, TextAnchor.MiddleCenter);
            Alpha = saved;
        }

        if (!compact && valueBox)
        {
            Fill(box, With(Color.white, 0.05f), 8);
            Stroke(box, With(Color.white, 0.07f), 1, 8);
            Label(box, format(touched ? value : original), 13, Text, Face.Mono, true, TextAnchor.MiddleCenter);
        }

        Dim = dim;
        return touched ? value : original;
    }

    /// <summary>加减按钮：小图标，悬停出底色。</summary>
    private bool StepButton(string id, Rect r, string icon)
    {
        var clicked = Click(r, out var pressed);
        var hover = HoverKeyed(SK("hv:st:", id), r);
        Fill(r, With(Surface3, hover + (pressed ? 0.4f : 0)), 7);
        Icon(r.center, 15, icon, Mix(Text3, Text, hover));
        return clicked;
    }

    /// <summary>按钮宽度（按文字量）。</summary>
    public static float ButtonWidth(string label, string? icon, bool big = false) =>
        Measure(label, big ? 16 : 14, Face.Body, true).x + (icon != null ? 26 : 0) + (big ? 40 : 28);

    /// <summary>按钮：悬停变亮，按下时下沉 1 像素；主按钮带一圈橙色柔光。</summary>
    public bool Button(string id, Rect r, string label, string? icon = null, ButtonKind kind = ButtonKind.Normal, bool big = false)
    {
        var clicked = Click(r, out var pressed);
        var hover = HoverKeyed(SK("hv:bt:", id), r);
        // 按住时只收紧按钮的轮廓，松开后复位；文字中线和可点击范围不变。
        var down = Motion.Animate(SK("press:bt:", id), pressed ? 1 : 0, Motion.Press);
        var inset = Motion.Move(down * Mathf.Min(1.4f, r.height * 0.04f));
        var body = new Rect(r.x + inset, r.y + inset, r.width - (2 * inset), r.height - (2 * inset));
        Color text;
        switch (kind)
        {
            case ButtonKind.Primary:
                // 2026-12-14 外观升级（照手序编辑器示意页 v2）：唯一的实色主按钮，这一类颜色的渐变，底下一团柔光，悬停时光变强、扫过一道高光
                Glow(new Rect(body.x - 22, body.y - 4, body.width + 44, body.height + 34), With(Hue, 0.3f + (0.18f * hover)));
                Gradient(body, Color.Lerp(Hue, Color.white, 0.42f), Hue, 12);
                Fill(new Rect(body.x + 6, body.y + 1, body.width - 12, 1), With(Color.white, 0.4f));
                Sheen(id, body, hover);
                text = Ink;
                break;
            case ButtonKind.Ghost:
                Fill(body, With(Surface2, hover), 8);
                text = Mix(Text3, Text2, hover);
                break;
            case ButtonKind.Danger:
                Fill(body, With(Danger, 0.16f + (0.06f * hover)), 8);
                Stroke(body, With(Danger, 0.6f), 1, 8);
                text = new Color(1f, 0.6f, 0.6f);
                break;
            default:
                Fill(body, With(Color.white, 0.06f + (0.04f * hover)), 10);
                Stroke(body, With(Color.white, 0.08f), 1, 10);
                text = Text;
                break;
        }

        if (down > 0.01f)
        {
            Fill(body, With(Color.black, 0.12f * down), 9);
        }

        if (label.Length == 0 && icon != null)
        {
            // 只有图标的按钮：图标放正中（原来按「图标 + 文字」排，偏左 4 像素，2026-12-14 用户截图里回放库的文件夹按钮）
            Icon(body.center, 17, icon, kind is ButtonKind.Normal ? Text2 : text);
            return clicked;
        }

        var size = big ? 16 : 14;
        var textW = Measure(label, size, Face.Body, kind == ButtonKind.Primary).x;
        var contentW = textW + (icon != null ? 26 : 0);
        var x = body.center.x - (contentW / 2);
        if (icon != null)
        {
            Icon(new Vector2(x + 9, body.center.y), 17, icon, kind is ButtonKind.Normal ? Text2 : text);
            x += 26;
        }

        Label(new Rect(x, body.y, textW + 4, body.height), label, size, text, bold: kind == ButtonKind.Primary);
        return clicked;
    }

    /// <summary>
    /// 一排按钮（卡片里，左右留白），放不下时换行；靠左或靠右。返回被点的下标，没点为 -1。
    /// </summary>
    public int Buttons(string id, bool right, params (string Label, string? Icon, ButtonKind Kind)[] items)
    {
        // 分行只记每行从第几个开始（复用同一个列表；原来每次新建嵌套列表，按钮名也每次拼，2026-12-14 验收）
        var clicked = -1;
        var left = X + Pad;
        var avail = Width - (Pad * 2);
        var starts = _buttonRows;
        starts.Clear();
        starts.Add(0);
        var used = 0f;
        for (var i = 0; i < items.Length; i++)
        {
            var w = ButtonWidth(items[i].Label, items[i].Icon);
            if (i > starts[starts.Count - 1] && used + 8 + w > avail)
            {
                starts.Add(i);
                used = 0;
            }

            used += (i > starts[starts.Count - 1] ? 8 : 0) + w;
        }

        for (var row = 0; row < starts.Count; row++)
        {
            var from = starts[row];
            var to = row + 1 < starts.Count ? starts[row + 1] : items.Length;
            var total = 0f;
            for (var i = from; i < to; i++)
            {
                total += ButtonWidth(items[i].Label, items[i].Icon) + 8;
            }

            var x = right ? left + avail - total + 8 : left;
            var r = Take(36);
            for (var i = from; i < to; i++)
            {
                var w = ButtonWidth(items[i].Label, items[i].Icon);
                if (Button(K(string.Empty, id, TextCache.Int(i)), new Rect(x, r.y, w, 36), items[i].Label, items[i].Icon, items[i].Kind))
                {
                    clicked = i;
                }

                x += w + 8;
            }

            Gap(8);
        }

        return clicked;
    }

    private readonly List<int> _buttonRows = new();

    /// <summary>
    /// 按钮的结果（<see cref="ActionFeedback"/>）：成功绿色、失败红色，浅色底加左边一道色条；出现时往下展开，几秒后淡出收起。
    /// </summary>
    public void Feedback(ActionFeedback feedback, string area, float inset = Pad)
    {
        var alpha = (float)feedback.Opacity(area, Time.unscaledTime);
        var open = Motion.Animate(SK("fb:", area), alpha > 0 ? 1 : 0, Motion.Feedback);
        if (open <= 0.001f)
        {
            return;
        }

        var text = Lang.T(feedback.Message);
        var w = Width - (inset * 2);
        var h = WrappedHeight(text, 14, w - 46) + 18;
        var r = new Rect(X + inset, Y, w, h);
        Gap((h + 10) * open);
        FeedbackBox(r, text, 14, feedback.IsError, alpha * open);
    }

    /// <summary>
    /// 在固定位置显示结果（首页拼板上的按钮用：拼板里没有流式排版）。返回显示到几成（0–1），调用方据此淡出原来那块的内容；
    /// 框比 r 矮时贴着 r 的顶边。
    /// </summary>
    public float FeedbackAt(ActionFeedback feedback, string area, Rect r)
    {
        var alpha = (float)feedback.Opacity(area, Time.unscaledTime);
        var open = Motion.Animate(SK("fbAt:", area), alpha > 0 ? 1 : 0, Motion.Feedback);
        if (open <= 0.001f)
        {
            return 0;
        }

        var text = Lang.T(feedback.Message);
        var h = Mathf.Min(WrappedHeight(text, 13, r.width - 46) + 16, r.height);
        FeedbackBox(new Rect(r.x, r.y, r.width, h), text, 13, feedback.IsError, alpha * open);
        return open;
    }

    private void FeedbackBox(Rect r, string text, int size, bool error, float a)
    {
        var color = error ? Danger : Ok;
        var pad = size >= 14 ? 9 : 8;
        Fill(r, With(color, 0.14f * a), 8);
        Fill(new Rect(r.x, r.y, 3, r.height), With(color, a), new Vector4(8, 0, 0, 8));
        Icon(new Vector2(r.x + 22, r.y + pad + 10), 16, error ? "alert" : "check", With(color, a));
        var textColor = Mix(color, Color.white, 0.45f);
        Label(new Rect(r.x + 40, r.y + pad, r.width - 50, r.height - (2 * pad)), text, size, With(textColor, a), wrap: true, anchor: TextAnchor.UpperLeft);
    }

    /// <summary>选项卡片（音符样式、排法）的高度。</summary>
    public static float OptionHeight(float width, string desc, float artHeight) =>
        12 + (artHeight > 0 ? artHeight + 12 : 0) + 24 + WrappedHeight(desc, 13, width - 24 - MeasureSlack) + 14;

    /// <summary>
    /// 选项卡片：上面一张小图（可没有）、名字、标签、说明。选中时橙色描边加柔光，右上角弹出对勾。返回有没有被点。
    /// </summary>
    public bool Option(string id, Rect r, bool selected, string title, string? tag, Color tagColor, string desc, float artHeight, Action<Rect>? art)
    {
        var clicked = Click(r, out _);
        var hover = HoverKeyed(SK("hv:op:", id), r);
        var sel = Motion.Animate(SK("op:", id), selected ? 1 : 0, Motion.Feedback);
        var card = r; // 悬停不上浮，只变亮（同按钮）
        if (sel > 0)
        {
            Stroke(new Rect(card.x - 4, card.y - 4, card.width + 8, card.height + 8), With(Hue, 0.12f * sel), 4, 15);
        }

        Fill(card, Mix(With(Color.white, 0.045f + (0.025f * hover)), With(Hue, 0.14f), sel), 14);
        Stroke(card, Mix(With(Color.white, 0.07f), With(Hue, 0.85f), sel), 1 + (sel * 0.5f), 14);
        var y = card.y + 12;
        if (artHeight > 0 && art != null)
        {
            art(new Rect(card.x + 12, y, card.width - 24, artHeight));
            y += artHeight + 12;
        }

        var titleW = Measure(title, 15, Face.Body, true).x;
        Label(new Rect(card.x + 12, y, titleW + 4, 22), title, 15, Text, bold: true);
        if (!string.IsNullOrEmpty(tag))
        {
            Tag(new Vector2(card.x + 12 + titleW + 10, y + 1), tag!, tagColor);
        }

        var descH = WrappedHeight(desc, 13, card.width - 24);
        Label(new Rect(card.x + 12, y + 26, card.width - 24, descH), desc, 13, Text3, wrap: true, anchor: TextAnchor.UpperLeft);

        var pop = Motion.Animate(SK("opc:", id), selected ? 1 : 0, Motion.Toggle);
        if (pop > 0.01f)
        {
            var c = new Vector2(card.xMax - 20, card.y + 20);
            Circle(c, 11 * pop, Hue);
            Icon(c, 14 * pop, "check", Ink);
        }

        return clicked;
    }

    /// <summary>小标签（默认、试验性）：浅色底、彩色字。返回宽度。</summary>
    public static float Tag(Vector2 at, string text, Color color)
    {
        var w = Measure(text, 11, Face.Body, true).x + 14;
        var r = new Rect(at.x, at.y, w, 20);
        Fill(r, With(color, 0.15f), 10);
        Label(r, text, 11, color, bold: true, anchor: TextAnchor.MiddleCenter);
        return w;
    }

    /// <summary>胶囊形的小块文字（状态、数值）。返回宽度。</summary>
    public static float Chip(Vector2 at, string text, Face face = Face.Body)
    {
        var w = Measure(text, 12, face).x + 18;
        var r = new Rect(at.x, at.y, w, 24);
        Fill(r, With(Color.white, 0.07f), 10);
        Label(r, text, 12, Text2, face, anchor: TextAnchor.MiddleCenter);
        return w;
    }

    public static float ChipWidth(string text, Face face = Face.Body) => Measure(text, 12, face).x + 18;

    /// <summary>键帽：有厚度的圆角方块（底下一道深色），按下时下沉；状态见 <see cref="KeyState"/>。</summary>
    public bool Keycap(string id, Rect r, string text, KeyState state, int size = 14, bool piano = false)
    {
        var clicked = Click(r, out var pressed);
        var hover = state == KeyState.Blocked ? 0 : HoverKeyed(SK("hv:kc:", id), r);
        var sel = Motion.Animate(SK("kc:", id), state == KeyState.Selected ? 1 : 0, Motion.Feedback);
        var sink = pressed ? 2 : 0;
        var radius = piano ? Mathf.Min(15, r.width * 0.21f) : 7;
        if (piano && sel > 0.001f) Glow(new Rect(r.x - 24, r.y - 20, r.width + 48, r.height + 48), With(Hue, 0.32f * sel));
        Fill(new Rect(r.x, r.y + 3, r.width, r.height - 3), Mix(new Color(0.09f, 0.1f, 0.11f), Color.Lerp(Hue, Color.black, 0.55f), sel), radius);
        var face = new Rect(r.x, r.y + sink, r.width, r.height - 3);
        var rest = piano ? new Color(0.13f, 0.14f, 0.16f) : Surface3;
        var fill = Mix(Mix(rest, new Color(0.2f, 0.22f, 0.25f), hover), Hue, sel);
        if (piano) Gradient(face, Color.Lerp(fill, Color.white, 0.16f * sel), fill, radius);
        else Fill(face, fill, radius);
        Stroke(face, With(Color.white, 0.05f + (0.05f * hover)), 1, radius);
        var color = state switch
        {
            KeyState.Selected => Ink,
            KeyState.InUse => HueLight,
            KeyState.Blocked => With(Text3, 0.55f),
            _ => Text,
        };
        Label(face, text, size, color, Face.Mono, true, TextAnchor.MiddleCenter);
        return clicked && state != KeyState.Blocked;
    }

    private static Rect Intersect(Rect a, Rect b)
    {
        var x = Mathf.Max(a.x, b.x);
        var y = Mathf.Max(a.y, b.y);
        return new Rect(x, y, Mathf.Max(0, Mathf.Min(a.xMax, b.xMax) - x), Mathf.Max(0, Mathf.Min(a.yMax, b.yMax) - y));
    }

    private sealed class Block
    {
        public Block(string key, float top)
        {
            Key = key;
            Top = top;
        }

        /// <summary>这一块在换页时错开出现（<see cref="PushStagger"/>），结束时要还原透明度和矩阵。</summary>
        public bool Staggered { get; init; }

        public string Key { get; }

        public float Top { get; }

        public int Rows { get; set; }

        /// <summary>两列里拉长到和另一列一样高。</summary>
        public bool Stretch { get; set; }
    }

    /// <summary>折叠段或滚动区：进去前的游标、可见区和透明度，出来时还原。</summary>
    private sealed class Group
    {
        public Group(string key, float x, float after, Rect clip, float alpha, Vector2 origin, float t)
        {
            Key = key;
            X = x;
            After = after;
            Clip = clip;
            Alpha = alpha;
            Origin = origin;
            T = t;
        }

        public string Key { get; }

        public float X { get; }

        /// <summary>出来以后游标接着排的位置。</summary>
        public float After { get; }

        public Rect Clip { get; }

        public float Alpha { get; }

        public Vector2 Origin { get; }

        /// <summary>折叠段：展开程度；滚动区：当前滚到哪。</summary>
        public float T { get; }

        public float Width { get; set; }

        public Rect Viewport { get; set; }

        public float Max { get; set; }

        /// <summary>进去前的 <see cref="Ui._originY"/>。</summary>
        public float OriginY { get; set; }

        public bool Enabled { get; init; }
    }
}
