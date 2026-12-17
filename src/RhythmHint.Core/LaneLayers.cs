using System;

namespace RhythmHint.Core;

/// <summary>只管下落提示的显示，不参与排键或判定。设置文件用整数，旧设置缺这一项时继续前景叠加。</summary>
public static class LaneLayers
{
    public const int Overlay = 0;
    public const int Behind = 1;
    public const int Hybrid = 2;

    public static bool InScene(int mode) => mode is Behind or Hybrid;

    /// <summary>只要当前画面里有遮挡就描边。越过判定点后，轮廓和音符一起消失。</summary>
    public static float Outline(double seconds, float occlusion) =>
        occlusion > 0 && !PassedNote.Gone(seconds) ? Math.Min(1, occlusion) * PassedNote.Opacity(seconds) : 0;

    /// <summary>相机画到的面板范围（面板局部像素）。黑边按像素中心取整，滑出屏幕的部分不用补画。</summary>
    public static (float Start, float End) CameraSpan(float panel, float length, float viewStart, float viewEnd, float screen)
    {
        var start = viewStart <= 0 ? 0 : (float)Math.Round(viewStart - panel);
        var end = viewEnd >= screen ? length : (float)Math.Round(viewEnd - panel);
        return (Math.Max(0, Math.Min(length, start)), Math.Max(0, Math.Min(length, end)));
    }

    /// <summary>把一条轴裁进面板，同时保留对应的纹理取样范围。长按尾伸出面板时不能把整条压短。</summary>
    public static bool Clip(float start, float size, float limit, out float begin, out float end, out float u, out float v)
    {
        begin = Math.Max(0, start);
        end = Math.Min(limit, start + size);
        u = v = 0;
        if (!(end > begin) || float.IsInfinity(size)) return false;
        u = (begin - start) / size;
        v = (end - start) / size;
        return true;
    }
}
