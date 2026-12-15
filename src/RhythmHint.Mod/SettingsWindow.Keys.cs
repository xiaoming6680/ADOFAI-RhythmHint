using System;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 设置窗口：按键这一类。左边键数、右边打开设置窗口的快捷键，两列等高；下面整排是键位（点按键框直接按键录入，2026-12-09 起允许录键）；
/// 自动模式按谱面选择键数，关卡外的演示键数可单独选择。
/// </summary>
internal sealed partial class SettingsWindow
{
    private void KeysPage(Settings s)
    {
        _ui.BeginColumns("keys");
        _ui.BeginCard("count", "keyboard", Lang.T("键数"), stretch: true);
        _ui.Point = OverlayPart.Lanes;
        KeyCountRow(s, "keyn");
        _ui.Hint(s.AutoKeyCount
            ? Lang.T("自动模式比较整首和密集段的同指连按，并避开长按占用的键。差别小时优先少用键，专属手序优先。")
            : Lang.T("6K、8K 慢速段以一号键为主，快速连打可用更多手指。各手区的一号、二号可在「排键」页设置。"));
        _ui.EndCard();

        _ui.NextColumn();
        _ui.BeginCard("hotkey", "keyboard", Lang.T("快捷键"), stretch: true);
        _ui.Point = OverlayPart.None;
        _hotkeyPicker.Draw(_ui, s, "hotkey");
        _ui.Hint(Lang.T("也可在 Unity Mod Manager 中打开本窗口。"));
        _ui.EndCard();
        _ui.EndColumns();

        _ui.BeginCard("caps", "keyboard", Lang.T("键位"));
        _ui.Point = OverlayPart.Keys;
        _keyPicker.Draw(_ui, s, "keycaps");
        _ui.EndCard();

        More(Lang.T("演示键数"), new[] { "demokeys" }, () =>
        {
            _ui.Point = OverlayPart.Lanes;
            var preview = Array.IndexOf(KeyLayout.Modes, DemoPlayer.PreviewKeys);
            DemoPlayer.PreviewKeys = KeyLayout.Modes[_ui.Choice("demokeys", "play", Lang.T("演示键数"), Lang.T("选择自动键数时，关卡外的演示按此键数播放。"),
                Mathf.Max(0, preview), "4K", "6K", "8K")];
        });
    }

    /// <summary>
    /// 键数可以自动选择，也可以固定为 4K、6K 或 8K。
    /// </summary>
    private void KeyCountRow(Settings s, string id)
    {
        var selected = s.AutoKeyCount ? 0 : Array.IndexOf(KeyLayout.Modes, s.KeyCount) + 1;
        var picked = _ui.Choice(id, "keyboard", Lang.T("使用键数"), s.AutoKeyCount ? Lang.T("比较 4K、6K、8K 的实际排法") : null, selected,
            Lang.T("自动"), "4K", "6K", "8K");
        if (picked != selected)
        {
            SetKeyCount(s, picked);
        }
    }

    /// <summary>0 = 自动，1–3 = 4K、6K、8K。</summary>
    private static void SetKeyCount(Settings s, int choice)
    {
        s.AutoKeyCount = choice == 0;
        if (choice > 0)
        {
            s.KeyCount = KeyLayout.Modes[choice - 1];
        }
    }
}
