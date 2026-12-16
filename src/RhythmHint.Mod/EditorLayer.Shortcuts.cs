using System.Linq;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 快捷键（2026-12-14 用户：界面上尽量不要显示快捷键）：按钮上不再画键帽，鼠标在按钮上停约半秒后，按钮下方淡出一个很淡的小提示写快捷键（和设置窗口共用 Ui.KeyTip）；
/// 全部快捷键列在右上抽屉的「快捷键」分页里（编辑页的抽屉和手序信息分两页，曲库右上的键盘图标打开只有这一页的抽屉）。快捷键本身照常能用。
/// </summary>
internal sealed partial class EditorLayer
{
    private int _drawerTab;  // 抽屉的分页：0 手序信息，1 快捷键，2 编辑工具（曲库只有快捷键）

    /// <summary>打开快捷键列表（曲库右上的键盘图标）。</summary>
    private void OpenShortcuts()
    {
        _drawerTab = 1;
        _drawer = true;
        GUIUtility.keyboardControl = 0;
    }

    /// <summary>快捷键列表：分组（编辑页、曲库、试玩、游戏中），每行左边键帽（同宽）、右边说明。</summary>
    private void ShortcutList(EditSession? s, Rect r)
    {
        var lanes = s != null ? string.Join(" ", s.Doc.KeyLabels.Select(KeyBindings.Display)) : Lang.T("轨道键");
        var y = r.y;
        Group(Lang.T("编辑页"), new[]
        {
            (lanes, Lang.T("更改到此轨道")),
            ("↑ ↓", Lang.T("上一个、下一个音符")),
            ("Shift ↑ ↓", Lang.T("扩展选择")),
            ("Shift ← →", Lang.T("左右移动")),
            ("Ctrl C / Ctrl V", Lang.T("复制、粘贴手序")),
            ("← →", Lang.T("上一个、下一个差异")),
            ("Ctrl A", Lang.T("全选")),
            ("M", Lang.T("镜像")),
            ("Backspace", Lang.T("还原")),
            ("Enter", Lang.T("确认待检查的音符")),
            ("N", Lang.T("下一处待检查")),
            ("Ctrl Z / Ctrl Y", Lang.T("撤销、重做")),
            (Lang.T("空格"), Lang.T("播放、暂停")),
            ("[ / ]", Lang.T("设置循环起点和终点")),
            ("PgUp / PgDn", Lang.T("向前、向后翻页")),
            ("Home / End", Lang.T("跳至开头、结尾")),
            ("T", Lang.T("从此处试玩")),
            ("Ctrl S", Lang.T("保存")),
            ("Esc", Lang.T("返回曲库")),
        });
        Group(Lang.T("曲库"), new[]
        {
            ("↑ ↓", Lang.T("选择关卡")),
            (Lang.T("空格"), Lang.T("试听、暂停")),
            ("Enter", Lang.T("开始编辑")),
            ("Tab", Lang.T("切换分页")),
            ("Ctrl F", Lang.T("搜索")),
            ("Esc", Lang.T("返回游戏")),
        });
        Group(Lang.T("试玩"), new[]
        {
            ("Esc", Lang.T("返回编辑")),
            ("R", Lang.T("再次试玩")),
        });
        if (Overlay.EditorKey.Length > 0)
        {
            Group(Lang.T("游戏中"), new[]
            {
                (Overlay.EditorKey, Lang.T("在关卡中或在关卡编辑器中试玩时，打开手序编辑器编辑当前关卡")),
            });
        }

        void Group(string title, (string Key, string What)[] lines)
        {
            if (y + 60 > r.yMax)
            {
                return;
            }

            Label(new Rect(r.x, y, r.width, 18), title, 12, Text3);
            y += 24;
            const float keyW = 128;
            foreach (var (key, what) in lines)
            {
                if (y + 26 > r.yMax)
                {
                    break;
                }

                var cap = new Rect(r.x, y + 3, keyW, 22);
                Fill(cap, With(Color.white, 0.06f), 6);
                Stroke(cap, With(Color.white, 0.08f), 1, 6);
                Label(cap, Ellipsize(key, 12, keyW - 10, Face.Mono, true), 12, Text2, Face.Mono, true, TextAnchor.MiddleCenter);
                var ww = r.width - keyW - 14;
                Label(new Rect(cap.xMax + 14, y, ww, 28), Ellipsize(what, 13, ww), 13, Text2);
                y += 27;
            }

            y += 12;
        }
    }
}
