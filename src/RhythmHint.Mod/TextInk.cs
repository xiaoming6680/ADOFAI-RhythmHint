using System;
using System.Collections.Generic;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 字形在框里实际画在哪（2026-12-16 用户：观看按钮、回放卡片里的字没有居中，很多地方可能都有）。
/// IMGUI 的 Middle 对齐把整行的行框居中，行框上下留白不一样多，字看上去偏上或偏下，各种字体、中文和数字偏得也不一样。
/// 原来只有回放界面补偿，用 TextGenerator（旧排字器）量字形，而 Unity 6 的 IMGUI 改用 TextCore 排字，两边行高不同，补过了头，字反而偏上约 3 像素。
/// 这里把样字真的用 IMGUI 画到一张小贴图上数像素，量出来的就是屏幕上的样子。
/// <para>
/// 按字体、粗细和字的种类各量一次（大写字母和数字、汉字、谚文，以及混排），不按每一段字量：同一种字挪得一样多，数字变动时不会上下跳。
/// 量的时候要在 OnGUI 最外层（没有窗口、裁剪组），所以第一次用到时先不挪、排进 <see cref="Pending"/>，由 <see cref="Measure"/> 下一次绘制时一起量。
/// </para>
/// </summary>
internal static class TextInk
{
    private const int SampleSize = 64;
    private const int Cell = 192;

    private enum Kind
    {
        Latin,
        Han,
        Hangul,
        LatinHan,
        LatinHangul,
    }

    // 样字按 Kind 的顺序：H、国、한，以及混排。写成编码：它们不是界面文字，不用翻译（TranslationTests 会查代码里的中文）
    private static readonly string[] Samples = { "H", "\u56fd", "\ud55c", "H\u56fd", "H\ud55c" };
    private const int Kinds = 5;

    // 下标：字体（WindowSkin.Face）× 2 + 粗体，再 × 种类数 + 种类。写一段字查一次，不碰字体对象（回放界面一帧几十段字）
    private const int Faces = (int)WindowSkin.Face.Symbol + 1;
    private static readonly Vector2[] Spans = new Vector2[Faces * 2 * Kinds];
    private static readonly bool[] Asked = new bool[Faces * 2 * Kinds];
    private static readonly List<int> Pending = new();
    private static bool _broken;

    /// <summary>
    /// 这段字按 Middle 对齐画在框里时，字形上边、下边离框中线多远（像素，向下为正）。还没量过时是 0。
    /// </summary>
    public static Vector2 Span(WindowSkin.Face face, bool bold, int size, string text)
    {
        if (_broken || KindOf(text) is not { } kind)
        {
            return Vector2.zero;
        }

        var index = (((((int)face) * 2) + (bold || face == WindowSkin.Face.Display ? 1 : 0)) * Kinds) + (int)kind;
        if (!Asked[index])
        {
            Asked[index] = true;
            Pending.Add(index);
        }

        return Spans[index] * size;
    }

    /// <summary>这段字要往下挪多少像素，字形才在框里上下居中（负数是往上）。</summary>
    public static float Shift(WindowSkin.Face face, bool bold, int size, string text)
    {
        var span = Span(face, bold, size, text);
        return -(span.x + span.y) / 2;
    }

    /// <summary>换了一套字体（界面语言变了）：重新量。</summary>
    public static void Reset()
    {
        Array.Clear(Spans, 0, Spans.Length);
        Array.Clear(Asked, 0, Asked.Length);
        Pending.Clear();
    }

    /// <summary>字的种类；全是空格时为 null。标点、符号跟着字母和数字算。</summary>
    private static Kind? KindOf(string text)
    {
        bool latin = false, han = false, hangul = false;
        foreach (var c in text)
        {
            if (c is >= '\uac00' and <= '\ud7a3') hangul = true;
            else if (c is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff') han = true;
            else if (c > ' ' && c != '\u00a0' && c != '\u3000') latin = true;
        }

        return hangul ? latin ? Kind.LatinHangul : Kind.Hangul : han ? latin ? Kind.LatinHan : Kind.Han : latin ? Kind.Latin : null;
    }

    /// <summary>
    /// 把排着队的样字量掉。在 OnGUI 最外层调用，没有要量的马上返回。样字画成一排，只从显卡读回一次。
    /// 第一格画一块只占上半格的白色，读回来不是正好半格时说明这台机器上画不到贴图或比例不对，这次运行都不挪。
    /// </summary>
    public static void Measure()
    {
        if (Pending.Count == 0 || _broken || Event.current.type != EventType.Repaint)
        {
            return;
        }

        var width = Cell * (Pending.Count + 1);
        var target = RenderTexture.GetTemporary(width, Cell, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var read = new Texture2D(width, Cell, TextureFormat.RGBA32, false, true);
        var active = RenderTexture.active;
        var matrix = GUI.matrix;
        var color = GUI.color;
        GL.PushMatrix();
        try
        {
            RenderTexture.active = target;
            GL.LoadPixelMatrix(0, width, Cell, 0);
            GL.Clear(false, true, Color.clear);
            GUI.matrix = Matrix4x4.identity;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(0, 0, Cell, Cell / 2f), Texture2D.whiteTexture);
            for (var i = 0; i < Pending.Count; i++)
            {
                var group = Pending[i] / Kinds;
                var style = new GUIStyle
                {
                    font = WindowSkin.FontOf((WindowSkin.Face)(group / 2)) ?? GUI.skin.font,
                    fontStyle = group % 2 == 1 ? FontStyle.Bold : FontStyle.Normal,
                    fontSize = SampleSize,
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Overflow,
                };
                style.normal.textColor = Color.white;
                var sample = (WindowSkin.Face)(group / 2) == WindowSkin.Face.Symbol ? "\U0001F31F" : Samples[Pending[i] % Kinds];
                style.Draw(new Rect(Cell * (i + 1), 0, Cell, Cell), new GUIContent(sample), false, false, false, false);
            }

            read.ReadPixels(new Rect(0, 0, width, Cell), 0, 0, false);
        }
        finally
        {
            GL.PopMatrix();
            GUI.matrix = matrix;
            GUI.color = color;
            RenderTexture.active = active;
            RenderTexture.ReleaseTemporary(target);
        }

        var pixels = read.GetPixels32();
        UnityEngine.Object.Destroy(read);
        var mark = Rows(pixels, width, 0);
        var flipped = mark.x < Cell / 4; // 第 0 行在贴图底部：白块画在上半格，读回来应当在行号大的一半；不是的话整张是倒的
        if (Mathf.Abs(mark.y - mark.x - (Cell / 2f)) > 1)
        {
            _broken = true;
            Main.Mod.Logger.Warning($"量不了字形的位置（标记读回 {mark.x}–{mark.y}，应占半格），这次运行文字按行框居中");
        }
        else
        {
            for (var i = 0; i < Pending.Count; i++)
            {
                var (low, high) = Rows(pixels, width, Cell * (i + 1)) is var rows && flipped ? (Cell - rows.y, Cell - rows.x) : (rows.x, rows.y);
                if (high > low)
                {
                    // 行号向上增大，换成离中线、向下为正，再除以字号
                    Spans[Pending[i]] = new Vector2((Cell / 2f) - high, (Cell / 2f) - low) / SampleSize;
                }
            }
        }

        Pending.Clear();
    }

    /// <summary>一格里有字的行：最低一行的下边、最高一行的上边（贴图行号，0 在底部）。</summary>
    private static Vector2 Rows(Color32[] pixels, int width, int left)
    {
        int low = Cell, high = 0;
        for (var y = 0; y < Cell; y++)
        {
            for (var x = left; x < left + Cell; x++)
            {
                if (pixels[(y * width) + x].r > 127)
                {
                    low = Math.Min(low, y);
                    high = y + 1;
                    break;
                }
            }
        }

        return new Vector2(low, high);
    }

#if RHYTHMHINT_DEV
    /// <summary>量到的全部结果（自动截图的 textInk 步骤写进检查项）：每种字偏下多少，按字号的百分比。</summary>
    internal static IEnumerable<(string Name, float Low)> Results()
    {
        for (var i = 0; i < Spans.Length; i++)
        {
            if (Asked[i])
            {
                yield return ($"{(WindowSkin.Face)(i / Kinds / 2)}{(i / Kinds % 2 == 1 ? "Bold" : string.Empty)}|{(Kind)(i % Kinds)}", (float)Math.Round((Spans[i].x + Spans[i].y) * 50, 2));
            }
        }
    }
#endif
}
