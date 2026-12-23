using System;

namespace RhythmHint.Core;

/// <summary>沿用文件和输入框原有的 UTF-16 长度上限。截到代理对中间时，整个字符留到下一段。</summary>
internal static class TextLimit
{
    public static int PrefixLength(string text, int max)
    {
        var end = Math.Min(text.Length, max);
        return end > 0 && char.IsHighSurrogate(text[end - 1]) ? end - 1 : end;
    }

    public static string Clip(string? text, int max)
    {
        if (text == null) return string.Empty;
        var end = PrefixLength(text, max);
        return end == text.Length ? text : text.Substring(0, end);
    }
}
