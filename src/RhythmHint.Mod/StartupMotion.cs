using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>首次进入主菜单，预加载完成后被动观察帧间隔。只在这一轮存在，不产生测试负载。</summary>
internal sealed class StartupMotion
{
    private const float Hold = 3.4f;
    private MotionAssessment? _sample;
    private int _width;
    private int _height;
    private float _age = -1;
    private string _title = "";
    private string _hint = "";

    internal bool Showing => _age >= 0;

    // 返回 false 后 Overlay 释放整次检测。提示不获取焦点，不挡游戏输入。
    internal bool Tick(Settings settings, bool menuReady)
    {
        var foreground = Application.isFocused;
#if RHYTHMHINT_DEV
        // 自动截图运行在屏幕外，只有专项用例允许采样。
        if (AutoShot.Active) foreground = true;
#endif
        if (Showing)
        {
            if (!menuReady) return false;
            if (foreground) _age += Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            return _age < Hold;
        }

        if (!settings.NeedsMotionCheck) return false;
        if (!menuReady || !foreground || Screen.width < 1 || Screen.height < 1)
        {
            _sample = null;
            return true;
        }

        if (_sample == null || _width != Screen.width || _height != Screen.height)
        {
            _sample = new MotionAssessment();
            _width = Screen.width;
            _height = Screen.height;
        }

        if (_sample.Sample(Time.unscaledDeltaTime) is not { } reduced) return true;
        settings.SelectMotion(reduced);
        _title = reduced ? Lang.T("性能检测完成，已选择精简动效") : Lang.T("性能检测完成，已选择完整动效");
        _hint = Lang.T("可在 {0} → 通用 → 界面动效 中更改", settings.SettingsHotkeyOff ? Lang.T("设置窗口") : KeyBindings.Display(settings.ActiveSettingsHotkey));
        _age = 0;
        settings.Save(Main.Mod);
        return true;
    }

    internal void Draw()
    {
        if (!Showing || !Repaint) return;
        var k = Mathf.Max(1, ScreenScale);
        var title = ScaledMeasure(_title, 16, k, true).x;
        var hint = ScaledMeasure(_hint, 13, k).x;
        var width = Mathf.Min(Screen.width - 24 * k, Mathf.Max(title, hint) + 68 * k);
        if (width < 100 * k) return;
        var r = new Rect(Screen.width - width - 12 * k, 16 * k, width, 72 * k);
        var alpha = Alpha;
        Alpha = Mathf.Clamp01(Mathf.Min(_age, Hold - _age) / 0.2f);
        try
        {
            Fill(r, With(Base, 0.96f), 14 * k);
            Stroke(r, With(Color.white, 0.12f), 1, 14 * k);
            var center = new Vector2(r.x + 26 * k, r.center.y);
            Circle(center, 13 * k, With(Ok, 0.16f));
            Icon(center, 16 * k, "check", Ok);
            var text = new Rect(r.x + 50 * k, r.y + 11 * k, width - 64 * k, 25 * k);
            ScaledLabel(text, Ellipsize(_title, 16, text.width / k, Face.Body, true), 16, Text, k, true);
            text.y += 25 * k;
            ScaledLabel(text, Ellipsize(_hint, 13, text.width / k), 13, Text2, k);
        }
        finally { Alpha = alpha; }
    }
}
