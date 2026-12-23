using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// BPM 框左半边的难度徽章。区分已核对的 TUF 评级、本地估算和关卡外演示。
/// 图标来自 TUF 的 T21C-assets（CC BY 4.0，缩到 192 像素），编进 DLL。
/// </summary>
internal static class DifficultyBadge
{
    private static readonly Dictionary<int, Texture2D?> Icons = new();

    /// <summary>在 box（BPM 框）左半边画；tier 为 0 时不画。只能在 OnGUI 里调用。</summary>
    public static void Draw(Rect box, float scale, int tier, bool demo, TufRating? official)
    {
        if (tier <= 0)
        {
            return;
        }

        // WindowSkin 使用设计字号，整块徽章随 BPM 框缩放，保留面板的进出场动画。
        var matrix = GUI.matrix;
        var alpha = WindowSkin.Alpha;
        try
        {
            GUI.matrix = matrix * Matrix4x4.TRS(new Vector3(box.x, box.y, 0), Quaternion.identity, new Vector3(scale, scale, 1));
            WindowSkin.Alpha = Painter.Alpha;
            var r = new Rect(18, 10, 84, 84);
            if (official is { HasIcon: false })
            {
                DrawSpecial(r, official);
            }
            else if (IconFor(tier) is { } icon)
            {
                GUI.DrawTexture(r, icon, ScaleMode.ScaleToFit, true, 0f, new Color(1, 1, 1, Painter.Alpha), 0f, 0f);
            }
            else
            {
                WindowSkin.Label(r, DifficultyTiers.Name(tier), 25, Color.white, WindowSkin.Face.Display, anchor: TextAnchor.MiddleCenter);
            }

            var label = new Rect(12, r.yMax, 96, box.height / scale - r.yMax);
            WindowSkin.Label(label, demo ? Lang.T("演示") : official != null ? "TUF" : Lang.T("估算"), 15,
                new Color(0.78f, 0.84f, 0.95f), anchor: TextAnchor.MiddleCenter);
        }
        finally
        {
            WindowSkin.Alpha = alpha;
            GUI.matrix = matrix;
        }
    }

    /// <summary>区间评级没有单档图标。显示原始代码，BPM 框里同时标明它代表的范围。</summary>
    internal static void DrawSpecial(Rect r, TufRating rating)
    {
        var color = rating.Code[0] switch
        {
            'G' => new Color(1f, 0.66f, 0.36f),
            'U' => new Color(0.87f, 0.68f, 1f),
            _ => new Color(0.51f, 0.81f, 1f),
        };
        WindowSkin.Circle(r.center, r.width / 2, color);
        WindowSkin.Circle(r.center, r.width * 0.46f, new Color(0.1f, 0.105f, 0.15f));
        var split = r.height >= 80 && rating.Range.Length > 0;
        var top = split ? new Rect(r.x, r.y + r.height * 0.18f, r.width, r.height * 0.4f) : r;
        // 标题字体最小 18 号，在曲库的 40 像素小圆里会碰到外圈。
        var face = r.width < 54 ? WindowSkin.Face.Body : WindowSkin.Face.Display;
        WindowSkin.Label(top, rating.Code, Mathf.RoundToInt(r.width * 0.32f), Color.white, face, true, TextAnchor.MiddleCenter);
        if (split)
        {
            var bottom = new Rect(r.x, top.yMax, r.width, r.height * 0.22f);
            WindowSkin.Label(bottom, rating.Range, 13, color, WindowSkin.Face.Mono, true, TextAnchor.MiddleCenter);
        }
    }

    /// <summary>档位的图标（读过一次就缓存）；资源缺失时 null。设置窗口回放库也用它。</summary>
    internal static Texture2D? IconFor(int tier)
    {
        if (Icons.TryGetValue(tier, out var cached))
        {
            return cached;
        }

        var name = $"RhythmHint.DifficultyIcons.{DifficultyTiers.Name(tier)}.png";
        var texture = EmbeddedImage.Load(name); // 带 mipmap：192 像素缩到 1080p 下 84 像素时边缘不发毛
        if (texture == null)
        {
            Main.Mod.Logger.Warning($"难度图标缺失：{name}");
        }

        Icons[tier] = texture;
        return texture;
    }
}
