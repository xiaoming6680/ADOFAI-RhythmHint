using System;
using System.Collections.Generic;
using RhythmHint.Core;

namespace RhythmHint;

/// <summary>
/// 设置（Mods\RhythmHint\Settings.xml）的字段、默认值和不依赖游戏的逻辑。和 Mod 的 Settings.cs 是同一个类（partial）：
/// Mod 把 Core 的源码编进自己的 DLL，在那边加上 UMM 的 ModSettings 基类和保存；这里不引用 Unity，测试直接拿它读写设置文件。
/// <para>
/// 字段必须是 public 才会被存下来。设置文件已经在玩家手里（1.2.x、1.3.0、1.3.1 写的），XmlSerializer 按元素名读写，
/// 以后只能这样改（SettingsFileTests 拿各版本写出的样例守着）：只加字段，默认值写在字段初始值里；不改名（改名等于老文件里的值静默丢掉）；
/// 不改类型；不用 Dictionary、接口类型；公开字段不改成只读属性；枚举值不删不改名。
/// 1.3.x 读到不认识的枚举值会整份读失败，所以 Style 只能写 1.3.x 认识的值，以后加排法要另存新字段。
/// </para>
/// </summary>
public sealed partial class Settings
{
    /// <summary>设置页打开时播放演示。</summary>
    public bool ShowPreview = true;

    /// <summary>仅用于兼容旧设置。演示不再生成提示音。</summary>
    public bool PreviewSound = true;

    /// <summary>兼容旧设置中的提示音音量。</summary>
    public float PreviewVolume = 0.6f;

    /// <summary>
    /// 自适应游戏画幅：提示面板出现时，游戏画面和界面文字（连击数、判定、暂停菜单等）一起缩到面板以外的区域，面板收起时还原。
    /// 试验阶段界面文字曾是单独的 ShrinkGameUi 开关，合并后旧设置文件里的那个字段读的时候会被忽略。
    /// </summary>
    public bool ShrinkGameView = true;

    public bool ShowLanes = true;

    /// <summary>居中时选用的下落渲染方式。移动到两侧仍保留这个选择。</summary>
    public int LaneRenderMode = LaneLayers.Overlay;

    [System.Xml.Serialization.XmlIgnore]
    public int ActiveLaneRenderMode => LanesInCenter ? LaneRenderMode : LaneLayers.Overlay;

    /// <summary>
    /// 对齐屏幕刷新（试验性，2026-12-08）：Windows 120 Hz 以上、窗口化或无边框、没开垂直同步时，按 DWM 报的刷新时刻在每帧开头最多等 2.5 ms，
    /// 让提示画完的时刻落在两次刷新之间，音符移动更均匀；代价是游戏帧率降到刷新率附近。关掉后音符仍按小数像素绘制（见 Mod 的 NativePacing、NoteSprites）。
    /// </summary>
    public bool NativeFramePacing = true;

    /// <summary>
    /// 界面动效精简（2026-12-14 外观升级，通用页「界面动效：完整 / 精简」，用户定）：精简时设置窗口只留淡入淡出，
    /// 不滑入、不浮上、标题不飞、开关没有涟漪、数字不滚动。只影响设置窗口、向导这类界面，不影响打歌时的提示。
    /// </summary>
    public bool ReduceMotion;

    /// <summary>首次检测完成或玩家已明确选过动效。与引导版本无关，更新和重播引导不重复检测。</summary>
    public bool MotionConfigured;

    // 旧设置中的精简是主动开启的，升级后沿用。旧版的完整与默认值相同，无法区分。
    public bool NeedsMotionCheck => !MotionConfigured && !ReduceMotion;

    public void SelectMotion(bool reduced)
    {
        ReduceMotion = reduced;
        MotionConfigured = true;
    }

    /// <summary>
    /// 看过的引导动画版本（2026-12-14 外观升级）：小于 Mod 里的 Intro.IntroRevision 时在关卡外播一次（第一次安装、从旧版升级），开始播放时记下。
    /// 只加字段；旧设置文件没有它，读进来是 0，所以升级的玩家也会看到一次。
    /// </summary>
    public int IntroVersion;

    /// <summary>四轨的音符画成和顶部太鼓条一样的圆球，按键框换成判定圈；关掉是横条（按键框是比横条略大一圈的同形框，2026-12-09 起；原来是判定线下面一排方形按键框）。</summary>
    public bool RoundNotes;

    /// <summary>
    /// 音符样式的扩展编号（2026-12-08 加，只加字段）：0 照 <see cref="RoundNotes"/> 画横条或圆形，1 画箭头（配空心箭头接收器）。
    /// 用整数不用枚举：旧版读到不认识的枚举值会整份读失败，整数不会；以后加皮肤往下编号，认不出的编号退回 <see cref="RoundNotes"/>。
    /// 旧版不认识这个字段，箭头会显示成横条或圆形。
    /// </summary>
    public int NoteShape;

    /// <summary>
    /// 下落面板的音符从下往上移动、判定线和按键框在面板上方（上落式；2026-12-14 用户：玩家要上落式显示）。
    /// 只加的字段：旧版不认识，照从上往下画。名字仍叫下落面板、下落速度。
    /// </summary>
    public bool NotesUpward;

    // 内置编辑器的显示偏好，独立于打歌设置。方向 0 跟随游戏、1 下落、2 上落。
    public int EditorDirection;
    public bool EditorAutoAdvance = true;
    public bool EditorShowPageLine = true;
    public int EditorPagePercent = 70;
    public bool EditorEvenSpacing;
    public int EditorGrid; // 0 自适应，1 只画小节线，其余为音符分母

    /// <summary>四轨画箭头（<see cref="NoteShape"/> = 1）。只读属性，不写进设置文件。</summary>
    public bool ArrowNotes => NoteShape == 1;

    /// <summary>四轨画圆形：选了箭头时不算。只读属性，不写进设置文件。</summary>
    public bool BallNotes => RoundNotes && !ArrowNotes;

    public bool ShowTaiko = true;
    public bool ShowBpm = true;

    /// <summary>显示难度徽章。仅控制显示，不影响选键或联网。</summary>
    public bool ShowDifficulty = true;

    /// <summary>在本地核对 TUF 公开数据，匹配时优先采用官方评级。关闭后仅用本地模型。</summary>
    public bool PreferTuf = true;

    /// <summary>
    /// BPM 框里「BPM」那一行左边显示实际 BPM（60 ÷ 两下按键的间隔，2026-11-26 玩家：打雪花、直线这类匀速段时当按键速度的参考）。
    /// 所有人默认开；BPM 框关掉时也不画。1.3.x 不认这个字段，不画。
    /// </summary>
    public bool ShowRealBpm = true;

    /// <summary>
    /// 太鼓条上三押、四押的紫球中间写 3、4（2026-11-19 用户：只开太鼓条的玩家看不懂紫色，要能关）。
    /// 1.3.1 之后新加的字段：老版本读到会跳过，老文件里没有它就是默认值。
    /// </summary>
    public bool ShowChordCount = true;

    /// <summary>
    /// 太鼓条上每个音符下方写到下一个音符是几分音符（8、12、16……，<see cref="NoteValues"/>；2026-12-14 玩家看了全节奏提示视频后建议，
    /// 用户定所有人默认开）。2.0.0 之后新加的字段：老版本读到会跳过，老文件里没有它就是默认值。
    /// </summary>
    public bool ShowNoteValues = true;

    /// <summary>
    /// 下落面板判定线上方显示每一下的判定（2026-11-23 用户：多 K 面板上加判定提示，但不能喧宾夺主）：文字和颜色用游戏自己的，
    /// 在按的那条轨道上方出一行小字、很快淡掉。所有人默认开。1.3.x 不认这个字段，不画。
    /// </summary>
    public bool ShowJudgments = true;

    /// <summary>
    /// 判定提示里完美的也显示。1.5.0、1.5.1 默认关（只显示不完美的，怕太密），2026-12-08 用户改成默认开；
    /// 老设置文件里还是关的由 <see cref="MigrateDefaults"/> 换成开一次。
    /// </summary>
    public bool ShowPerfectJudgments = true;

    /// <summary>四轨面板放在屏幕右边（默认左边）。</summary>
    public bool LanesOnRight;

    /// <summary>太鼓条（连同 BPM 框）放在屏幕下面（默认上面）。</summary>
    public bool TaikoAtBottom;

    /// <summary>
    /// 下落面板放在屏幕中间（2026-11-22 用户：多键的面板宽，想像下落式音游那样放中间）；开着时不看 <see cref="LanesOnRight"/>。
    /// 面板盖在游戏画面上（画面不让位），太鼓条那一行的 BPM 框放在左边。1.3.x 不认这个字段，照 LanesOnRight 放。
    /// </summary>
    public bool LanesInCenter;

    /// <summary>整体缩放（在按屏幕高度 1080 换算的基础上再乘）。</summary>
    public float UiScale = 1f;

    /// <summary>只调整下落音符和按键框。宽度带动整块下落面板，厚度以音符中心为准。</summary>
    public float LaneNoteWidth = 1f;

    public float LaneNoteThickness = 1f;

    /// <summary>轨道分隔线、下落面板及太鼓条的节拍线和小节线共用。0 隐藏辅助线，不影响判定线。</summary>
    public float LaneDividerOpacity = 1f;

    /// <summary>下落速度倍率，1 = 每秒 1100 像素（1080p）。</summary>
    public float LaneSpeed = 1f;

    /// <summary>太鼓条滚动速度倍率，1 = 每秒 650 像素（1080p）。</summary>
    public float TaikoSpeed = 1f;

    /// <summary>面板底色不透明度，越高越不受游戏背景影响。2026-11-22 用户：面板放中间时要能调得更透明，下限从 30% 改成 0。</summary>
    public float PanelOpacity = 0.92f;

    /// <summary>
    /// 音符（下落面板和太鼓条上的音符、长按）的不透明度，判定线、按键框不变（2026-11-22 用户：面板放中间时音符挡画面）。
    /// 1.3.x 不认这个字段，照不透明画。
    /// </summary>
    public float NoteOpacity = 1f;

    /// <summary>
    /// 下落面板判定线的位置（2.0.0，GitHub Issue #2 玩家：判定位置不能调）：判定处连同按键框（横条、箭头的接收器，圆形的判定圈）
    /// 从默认位置往上抬面板高度的这么多比例，0 = 默认位置，最多 <see cref="JudgeLinePosition.MaxRaise"/>。
    /// 存比例不存像素，换分辨率、面板缩放后位置不变（见 <see cref="JudgeLinePosition"/>）。1.x 不认这个字段，照默认位置画。
    /// </summary>
    public float JudgeLineRaise;

    /// <summary>画面整体提前（正数）或推后（负数），毫秒。只影响显示，不影响判定。</summary>
    public int VisualOffsetMs;

    /// <summary>
    /// 四个按键框对应的键，用空格隔开：Unity 按键名或符号本身（如 D、;、LeftShift、Space），没指定的写 None。
    /// 按键框上显示它（长名字缩写），按下时点亮。设置窗口里可选预设，或用屏幕键盘自定义。
    /// </summary>
    public string KeyLabels = "D F J K";

    /// <summary>6K 的六个按键框（每只手无名指、中指、食指），写法同 <see cref="KeyLabels"/>。2026-11-22 新加的字段：老版本读到会跳过。</summary>
    public string KeyLabels6 = "S D F J K L";

    /// <summary>8K 的八个按键框（再加上小指）。</summary>
    public string KeyLabels8 = "A S D F J K L ;";

    /// <summary>
    /// 按下时点亮按键框。2026-11-23 起不再读它、设置窗口也不再提供（用户：设置项太多），按下时总是点亮；
    /// 字段留着：老设置文件里有它，1.3.x 也认它（只加字段、不删字段）。
    /// </summary>
    public bool LightKeysOnPress = true;

    /// <summary>打开 / 关闭独立设置窗口的按键（Unity 按键名）。</summary>
    public string SettingsHotkey = "F8";

    /// <summary>主按钮和编辑快捷键共用的打开方式。旧设置没有这个字段时，仍在游戏内打开。</summary>
    public bool PreferWebEditor;

    /// <summary>打开手序编辑器的按键（Unity 按键名，默认 F9）。关卡里打开这一关，关卡外打开曲库。</summary>
    public string EditorHotkey = "F9";

    /// <summary>
    /// 分别禁用上面两个快捷键和观看回放的快捷键（2026-12-16 用户：可能和别的 Mod 冲突）。禁用后原来设的键留着，重新启用时不用再录；
    /// 这个键照常交给游戏和别的 Mod。读快捷键用 <see cref="ActiveSettingsHotkey"/> 这三个，禁用时为空。
    /// </summary>
    public bool SettingsHotkeyOff;
    public bool EditorHotkeyOff;
    public bool ReplayHotkeyOff;

    public string ActiveSettingsHotkey => SettingsHotkeyOff ? string.Empty : SettingsHotkey.Trim();

    public string ActiveEditorHotkey => EditorHotkeyOff ? string.Empty : EditorHotkey.Trim();

    public string ActiveReplayHotkey => ReplayHotkeyOff ? string.Empty : ReplayHotkey.Trim();

    /// <summary>
    /// 手序编辑器曲库另外扫描的常用文件夹，多个用 | 隔开（Windows 路径里不会有 |）：里面的关卡和创意工坊的一起列在「自制关卡」。
    /// 2026-12-14 用户定：曲库加打开文件和常用文件夹（原来只扫文档里的 Worlds 和创意工坊，玩家放在别处的谱打不开）。
    /// </summary>
    public string EditorFolders = string.Empty;

    /// <summary>手序编辑器「打开文件」上次浏览到的文件夹（空为从文档里的 Worlds 开始）。</summary>
    public string EditorBrowseFolder = string.Empty;

    /// <summary>上次成功导出谱包的目录。空串使用文档下的 RhythmHint/Exports，不参与曲库扫描。</summary>
    public string EditorExportFolder = string.Empty;

    /// <summary>曲库里提示下载文件夹中尚未导入的手序。忽略记录只保存文件内容摘要。</summary>
    public bool EditorDetectDownloads = true;
    public string EditorIgnoredDownloads = string.Empty;

    /// <summary>手序编辑器上次保存时填的手序作者：新建的手序保存时预填（2026-12-14 用户：保存时应提示填写说明之类）。</summary>
    public string EditorAuthor = string.Empty;

    /// <summary>手序编辑器曲库的试听关掉了（2026-12-14 用户：曲库要有网页示意页那样的试听；默认开着）。</summary>
    public bool EditorPreviewOff;

    /// <summary>
    /// 回放（试验性，2.0.0 起）：每一局结束时把回放存进「文档\RhythmHint\Replays」（2026-12-09 用户：应该自动保存所有回放）。
    /// 关掉后只留在内存里，退出游戏前仍可观看刚才这一局。
    /// </summary>
    public bool AutoSaveReplays = true;

    /// <summary>观看刚才这一局的按键（Unity 按键名，默认 F7：游戏不把 F1–F12 当作游戏按键，死亡画面按它不会重开）。</summary>
    public string ReplayHotkey = "F7";

    /// <summary>
    /// 每关保留最近几局回放（2026-12-09 用户：每打一把就记录，要能清理）：保存新回放时删掉这一关更早的，标了保留的不删。
    /// 同一次游玩的各次尝试一起留、一起删（见 ReplayLibrary.Prune），实际留下的可能比这个数多。
    /// 0 = 不清理（默认：删文件是玩家自己选的事，不替玩家默认打开）。设置窗口里可选 0、20、50、100。
    /// </summary>
    public int ReplaysPerLevel;

    /// <summary>
    /// 死亡、通关画面上显示「观看这一局」按钮（2026-12-09 用户：按钮挡住结算文字，要能关掉）。关掉后快捷键照样能看。
    /// 默认开；老设置文件里没有这一项，读进来是开着的。
    /// </summary>
    public bool ShowReplayButton = true;

    /// <summary>回放画面上显示按键面板（本局按过的每个键一行；2026-12-14 用户）。回放控制栏里的开关改它，下次回放沿用。默认开。</summary>
    public bool ShowReplayKeys = true;

    /// <summary>同一次游玩中的各次尝试自动连播，控制栏可切换。</summary>
    public bool ReplayAutoNext = true;

    /// <summary>
    /// 按键面板常驻（2026-12-14 用户：按键面板也应能控制是否常驻，右上角放钉子）：开着时控制栏收起后面板仍显示、滑到控制栏的位置；
    /// 关着时跟着控制栏一起淡出。面板右上角的钉子改它，下次回放沿用。默认开。
    /// </summary>
    public bool PinReplayKeys = true;

    /// <summary>
    /// 已不再使用（2026-12-14 用户：打开回放一律从头，去掉这个设置；只有死亡画面上看刚才这一局时固定从死亡前 10 秒开始，见 ReplayController.NearDeathSeconds）。
    /// 设置文件只加字段，字段留着、不读。原来是快捷键、结算按钮、回放库观看时从死亡前几秒开始并暂停（0、5、10，默认 10）。
    /// </summary>
    public int ReplayStartSeconds = 10;

    /// <summary>界面语言代码（见 Core 的 Languages.All）；空 = 跟随游戏的语言。</summary>
    public string Language = string.Empty;

    /// <summary>UMM 查到过的最新版本号（见 UpdateNotice）；空 = 没查到过。设置窗口里不显示，恢复默认值也不清。</summary>
    public string LatestVersion = string.Empty;

    /// <summary>启动游戏时检查新版本，在后台下载安装，下次启动生效（AutoUpdater）。</summary>
    public bool AutoUpdate = true;

    /// <summary>
    /// 设置窗口的首次引导看过第几版（0 = 没看过：第一次打开窗口时自动播放；看完或跳过后记下）。
    /// 引导内容大改时把 SettingsWindow.GuideRevision 加一，老玩家也会再看一次。恢复默认值不清。
    /// </summary>
    public int GuideVersion;

    /// <summary>多押转角上限（度）：相邻两块砖转角不超过它、又挨得近，就合成一个多押（见 FingeringOptions.ChordAngle）。</summary>
    /// <remarks>
    /// 1.1.0 之前按时间合并（PseudoChordWindowMs，毫秒；更早叫 ChordWindowMs），分不清多押和极快的连打，
    /// 旧设置文件里的这两个字段读的时候会被忽略。
    /// </remarks>
    public int ChordAngleDeg = 30;

    // 1.0.0 起排键改成「时间重置法」，旧设置文件里的 UltraWindowMs、PhraseBreakMs、PatternRoll1243 等字段读的时候会被忽略

    /// <summary>
    /// 主手重置间隔：比它慢右手食指连点，一半到它之间左右食指轮流，一半以内同手轮指。
    /// 默认 130 ms（2026-11-19 用户，原来 165）：75 ms 的快段两指交替，50 ms 的短串仍轮指，依据见 FingeringOptions.ResetWindow。
    /// </summary>
    public int ResetWindowMs = 130;

    /// <summary>紧挨着多押、隔得不超过它的单押放另一只手，让按多押的手专心按多押。</summary>
    public int ChordFocusMs = 450;

    /// <summary>同一条轨道连续按两下至少隔这么久。</summary>
    public int JackWindowMs = 150;

    /// <summary>很快的地方同一只手轮指。关闭时用两只手的一号键交替。</summary>
    public bool UseRoll = true;

    /// <summary>兼容旧设置。原来选了内侧先按的玩家迁移为左右手区都互换。</summary>
    public bool OuterRoll = true;

    // 按 4K / 6K / 8K 分开保存，与同一套 KeyLabels 共用键位。互换角色不移动已有的键位。
    public bool SwapLeft4;
    public bool SwapRight4;
    public bool SwapLeft6;
    public bool SwapRight6;
    public bool SwapLeft8;
    public bool SwapRight8;

    public int FourKeyOverrides;
    public int AlternateMin4 = 3;
    public bool AlternateReturns4;

    [System.Xml.Serialization.XmlIgnore]
    public FourKeyFingering Fingers4 => new(FourKeyOverrides, AlternateMin4, AlternateReturns4);

    [System.Xml.Serialization.XmlIgnore]
    public int FourKeyMask
    {
        get => Fingers4.PhysicalMask(Roles);
        set => FourKeyOverrides = (value & FourKeyFingering.All) ^ FourKeyFingering.RoleMask(Roles);
    }

    [System.Xml.Serialization.XmlIgnore]
    public HandRoles Roles => new(SwapLeft4, SwapRight4, SwapLeft6, SwapRight6, SwapLeft8, SwapRight8);

    /// <summary>只互换这套键位中指定手区的一号、二号。0 左手，1 右手。</summary>
    public void SwapRoles(int keys, int hand)
    {
        if (!KeyLayout.IsMode(keys)) throw new ArgumentOutOfRangeException(nameof(keys));
        switch (keys, hand)
        {
            case (4, 0): SwapLeft4 = !SwapLeft4; break;
            case (4, 1): SwapRight4 = !SwapRight4; break;
            case (6, 0): SwapLeft6 = !SwapLeft6; break;
            case (6, 1): SwapRight6 = !SwapRight6; break;
            case (8, 0): SwapLeft8 = !SwapLeft8; break;
            case (8, 1): SwapRight8 = !SwapRight8; break;
            default: throw new ArgumentOutOfRangeException(nameof(hand));
        }
    }

    /// <summary>手区录键时，按下搭档键等同于互换角色，其他按键沿用键位页的去重逻辑。</summary>
    public void AssignZoneKey(int count, int lane, string key)
    {
        if (!KeyLayout.IsMode(count)) throw new ArgumentOutOfRangeException(nameof(count));
        var layout = KeyLayout.Of(count);
        if (lane < 0 || lane >= count || layout.Finger(lane) > 1) throw new ArgumentOutOfRangeException(nameof(lane));
        var hand = layout.HandOf(lane);
        var labels = KeyLabelsFor(count);
        var partner = layout.Lane(hand, 1 - layout.Finger(lane));
        if (KeyBindings.Same(KeyBindings.Split(labels, count)[partner], key))
        {
            SwapRoles(count, hand);
            return;
        }

        SetKeyLabels(count, KeyBindings.Assign(labels, lane, key, count));
    }

    /// <summary>4K 的强弱拍插件。新装和旧配置均从纯时间分组开始。</summary>
    public AccentStrength Accent = AccentStrength.Off;

    /// <summary>
    /// 现在用哪种排法（2026-12-16 用户：群里很多人觉得之前的好用，旧排法全部放回来、各自独立，时间分组也保留）：
    /// 空 = 时间分组，否则是 <see cref="FingeringStyle"/> 前四个的名字。存成字符串：以后加排法，降级后不认识的当时间分组，不会整份读失败。
    /// 用 <see cref="ClassicStyle"/> 读写。
    /// </summary>
    public string FingeringPlan = string.Empty;

    // 四种旧排法各自的参数。时间分组用上面平铺的那些（ResetWindowMs、JackWindowMs、ChordAngleDeg、UseRoll、ChordsOnOtherHand、Swap*、Accent）
    public FingeringProfile StandardPlan = new();
    public FingeringProfile AlternatePlan = new();
    public FingeringProfile BeatPlan = new();
    public FingeringProfile SteadyPlan = new();

    /// <summary>现在用的旧排法；null 是时间分组。</summary>
    [System.Xml.Serialization.XmlIgnore]
    public FingeringStyle? ClassicStyle
    {
        get => FingeringPlan switch
        {
            nameof(FingeringStyle.TimeReset) => FingeringStyle.TimeReset,
            nameof(FingeringStyle.ReviewPreferenceV1) => FingeringStyle.ReviewPreferenceV1,
            nameof(FingeringStyle.SteadyHands) => FingeringStyle.SteadyHands,
            nameof(FingeringStyle.ReviewedTime) => FingeringStyle.ReviewedTime,
            _ => null,
        };
        set
        {
            FingeringPlan = value?.ToString() ?? string.Empty;
            if (value is not { } style) return;

            // 1.5.x 及以前认这三个字段：降级后还是这种排法。Style 只写 1.3.x 认识的前两个值
            UseSteadyHands = style == FingeringStyle.SteadyHands;
            UseReviewedTime = style == FingeringStyle.ReviewedTime;
            if (!UseSteadyHands && !UseReviewedTime) Style = style;
        }
    }

    /// <summary>某种旧排法的参数。</summary>
    public FingeringProfile ProfileOf(FingeringStyle style) => style switch
    {
        FingeringStyle.ReviewPreferenceV1 => AlternatePlan,
        FingeringStyle.SteadyHands => BeatPlan,
        FingeringStyle.ReviewedTime => SteadyPlan,
        _ => StandardPlan,
    };

    /// <summary>现在用的旧排法的参数；时间分组时为 null。</summary>
    [System.Xml.Serialization.XmlIgnore]
    public FingeringProfile? ClassicProfile => ClassicStyle is { } style ? ProfileOf(style) : null;

    /// <summary>现在用的排法的换手间隔（总览的小卡片、搜索结果、页头）。按拍分手不用它，见 <see cref="UsesResetWindow"/>。</summary>
    [System.Xml.Serialization.XmlIgnore]
    public int ActiveResetWindowMs
    {
        get => ClassicProfile?.ResetWindowMs ?? ResetWindowMs;
        set
        {
            if (ClassicProfile is { } p) p.ResetWindowMs = value;
            else ResetWindowMs = value;
        }
    }

    /// <summary>按拍分手看拍子，不看换手间隔、多押前后让手和同键最短间隔。</summary>
    [System.Xml.Serialization.XmlIgnore]
    public bool UsesResetWindow => ClassicStyle != FingeringStyle.SteadyHands;

    // 2.0.0 之前选排法的字段：读老文件时迁移一次（见 MigrateDefaults），之后只为降级写着，排键看 FingeringPlan
    public FingeringStyle Style = FingeringStyle.TimeReset;
    public bool UseSteadyHands;
    public bool UseReviewedTime;
    public bool UseWorkbench4K;
    public bool UseGroupedTime;

    /// <summary>
    /// 默认值改过几次（见 <see cref="MigrateDefaults"/>）。0 = 老设置文件或新装；新装时本来就是新默认，迁移不改什么。
    /// </summary>
    public int DefaultsRevision;

    // 2.0.0 之前交替优先的参数：迁移进 AlternatePlan 后只为往返留着。
    public int ReviewShortMinGapMs = 60;
    public float ReviewShortMaxGapMs = 82.5f;
    public int ReviewShortMinNotes = 4;
    public int ReviewShortMaxNotes = 5;
    public float ReviewTimingToleranceMs = 1;

    /// <summary>进到有专属手序的歌时自动使用（Mods/RhythmHint/Fingerings 里的文件）。</summary>
    public bool UseCustomFingering = true;

    /// <summary>玩家在分不清时选的手序：一行「谱面指纹 Tab 文件名」，文件名为空表示这一关不用专属手序。</summary>
    public string FingeringChoices = string.Empty;

    /// <summary>左撇子：以左手为主手，整套排法左右镜像（D↔K、F↔J）。</summary>
    public bool LeftHanded;

    /// <summary>
    /// 多押优先另一只手（玩家反馈：双押用手和惯用手分开设置；三押跟着它走）。存的是相对惯用手的选择：默认跟惯用手，
    /// 老设置文件读进来不变；换惯用手时多押跟着换边。
    /// </summary>
    public bool ChordsOnOtherHand;

    /// <summary>
    /// 按整首实际排法自动选几键。关掉时用 <see cref="KeyCount"/>。
    /// 用上的专属手序是 4、6、8 键时按它的键数显示（见 <see cref="KeyCountChooser"/>）。
    /// </summary>
    public bool AutoKeyCount = true;

    /// <summary>不自动选时用几键：4、6、8（别的数读进来改成 4）。</summary>
    public int KeyCount = 4;

    /// <summary>旧排法自动选键数：从哪一档（1–60，P1–U20）起用 6K，61 是不用。默认 G1，和 1.5.1 一样。时间分组不看它。</summary>
    public int SixKeysFromTier = 21;

    /// <summary>旧排法自动选键数：从哪一档起用 8K。默认 U6，和 1.5.1 一样。</summary>
    public int EightKeysFromTier = 46;

    // 以下不是 public 字段，不存进设置文件

    /// <summary>
    /// 设置窗口滑块的范围（SettingsWindow*.cs 里写的数；范围跟着别的设置变的，取最宽的那种），<see cref="Normalize"/> 按它夹。
    /// 测试按源码比对两边一致：改滑块范围时这里一起改。
    /// </summary>
    public static IReadOnlyDictionary<string, (double Min, double Max)> SliderRanges { get; } = new Dictionary<string, (double, double)>
    {
        [nameof(UiScale)] = (0.5, 2),
        [nameof(LaneNoteWidth)] = (0.5, 2.5),
        [nameof(LaneNoteThickness)] = (0.5, 2.5),
        [nameof(LaneDividerOpacity)] = (0, 1),
        [nameof(LaneSpeed)] = (0.3, 3),
        [nameof(TaikoSpeed)] = (0.3, 3),
        [nameof(PanelOpacity)] = (0, 1),
        [nameof(NoteOpacity)] = (0.1, 1),
        [nameof(JudgeLineRaise)] = (0, JudgeLinePosition.MaxRaise),
        [nameof(VisualOffsetMs)] = (-200, 200),
        [nameof(ChordAngleDeg)] = (0, 60),
        [nameof(ResetWindowMs)] = (100, 300),
        [nameof(JackWindowMs)] = (50, 300),
    };

    // 排键相关设置上次的值和据此拼出的指纹（见 FingeringKey）
    private PlanInputs _keyInputs;
    private string? _key;

    /// <summary>
    /// 默认值改过时，把老设置文件里的旧默认换成新默认，每次改动只换一次（之后玩家自己调的不动）。返回有没有改。
    /// 2：主手重置间隔默认 165 → 130 ms，还是 165 的换成 130。（1 是 1.3.0 测试版里已删掉的拍点交替用过的，跳过）
    /// 3：显示完美判定默认关 → 开（2026-12-08 用户），还是关的换成开。
    /// 4：2.0.0 把 6K、8K 的起始档位默认从 G1、U6 换成 P20、U3（没有派上用场，同一版就改成了比较各套手序），现在不换了。
    /// 5：旧排法放回来（2026-12-16）。各排法的参数从原来共用的那一份抄一次；1.5.x 及以前直接升上来的沿用原来选的排法，
    /// 2.0.0 的设置留在时间分组。新装用时间分组。6K、8K 的起始档位随旧排法重新起作用，2.0.0 换成的 P20、U3 换回 G1、U6。
    /// </summary>
    /// <param name="newInstall">没有设置文件，不是从旧版升上来的。</param>
    public bool MigrateDefaults(bool newInstall = false)
    {
        var from = DefaultsRevision;
        var outerRoll = OuterRoll;
        var changed = MigrateSharedDefaults();
        if (from >= 5) return changed;
        if (!newInstall) SeedClassicProfiles(from, outerRoll);
        // 2.0.0 的设置窗口里没有这两项，这一对只可能是那次换的
        if (SixKeysFromTier == 20 && EightKeysFromTier == 43)
        {
            SixKeysFromTier = 21;
            EightKeysFromTier = 46;
        }

        DefaultsRevision = 5;
        return true;
    }

    private void SeedClassicProfiles(int from, bool outerRoll)
    {
        foreach (var style in new[] { FingeringStyle.TimeReset, FingeringStyle.ReviewPreferenceV1, FingeringStyle.SteadyHands, FingeringStyle.ReviewedTime })
        {
            var p = ProfileOf(style);
            p.ChordAngleDeg = ChordAngleDeg;
            p.UseRoll = UseRoll;
            p.OuterRoll = outerRoll;
            p.ChordsOnOtherHand = ChordsOnOtherHand;
            if (style == FingeringStyle.SteadyHands) continue; // 不用下面这几项，留默认值：自动键数的检测会读到
            p.ResetWindowMs = ResetWindowMs;
            p.ChordFocusMs = ChordFocusMs;
            p.JackWindowMs = JackWindowMs;
        }

        AlternatePlan.ReviewShortMinGapMs = ReviewShortMinGapMs;
        AlternatePlan.ReviewShortMaxGapMs = ReviewShortMaxGapMs;
        AlternatePlan.ReviewShortMinNotes = ReviewShortMinNotes;
        AlternatePlan.ReviewShortMaxNotes = ReviewShortMaxNotes;
        AlternatePlan.ReviewTimingToleranceMs = ReviewTimingToleranceMs;

        if (from < 4 && !UseGroupedTime && !UseWorkbench4K)
        {
            ClassicStyle = UseReviewedTime ? FingeringStyle.ReviewedTime : UseSteadyHands ? FingeringStyle.SteadyHands
                : Style == FingeringStyle.ReviewPreferenceV1 ? Style : FingeringStyle.TimeReset;
        }
    }

    private bool MigrateSharedDefaults()
    {
        var migratedRoll = !OuterRoll;
        if (migratedRoll)
        {
            SwapLeft4 = SwapRight4 = SwapLeft6 = SwapRight6 = SwapLeft8 = SwapRight8 = true;
            OuterRoll = true;
        }

        if (DefaultsRevision >= 4)
        {
            return migratedRoll;
        }

        if (DefaultsRevision < 2 && ResetWindowMs == 165)
        {
            ResetWindowMs = 130;
        }

        // 升级本地 1.3.x 的四键排法时保留键数。迁移一次，之后玩家仍可开启自动选键。
        if (DefaultsRevision == 2 && KeyCount == Lanes.Count && (UseGroupedTime || UseWorkbench4K))
        {
            AutoKeyCount = false;
        }

        if (DefaultsRevision < 3)
        {
            ShowPerfectJudgments = true;
        }

        DefaultsRevision = 4;
        return true;
    }

    /// <summary>
    /// 排键参数；<paramref name="keys"/> 是这一关按几键显示（<see cref="KeyCountFor"/>），<paramref name="levelBeat"/> 是这一关起始 BPM 下一拍的秒数
    /// （认谱面为多押加速画的砖，见 <see cref="FingeringOptions.LevelBeat"/>；不传时不看加速）。
    /// </summary>
    public FingeringOptions ToFingering(int keys = 4, double levelBeat = double.NaN)
    {
        var options = PlanInputs.Of(this).ToOptions();
        options.Keys = keys;
        options.LevelBeat = levelBeat;
        return options;
    }

    /// <summary>
    /// 这一关用几键。手动时按选的；自动时时间分组比较本关各键数的排法，旧排法沿用 2.0.0 之前按难度选的办法（2026-12-16 用户）。
    /// 专属手序仍可覆盖结果。
    /// </summary>
    public KeyCountChoice KeyCountFor(LevelPlans plans, double playbackRate, int tier) =>
        !AutoKeyCount ? KeyCountChooser.Manual(KeyCount)
        : plans.IsClassic ? KeyCountChooser.ByTier(SixKeysFromTier, EightKeysFromTier, tier)
        : KeyCountChooser.Choose(plans, playbackRate, tier);

    /// <summary>这个键数的按键框写法（4K 是 <see cref="KeyLabels"/>）。</summary>
    public string KeyLabelsFor(int keys) => keys switch
    {
        6 => KeyLabels6,
        8 => KeyLabels8,
        _ => KeyLabels,
    };

    /// <summary>改这个键数的按键框。</summary>
    public void SetKeyLabels(int keys, string labels)
    {
        switch (keys)
        {
            case 6:
                KeyLabels6 = labels;
                break;
            case 8:
                KeyLabels8 = labels;
                break;
            default:
                KeyLabels = labels;
                break;
        }
    }

    /// <summary>
    /// 排键相关设置的指纹，变了就要重排。关卡里、演示时每帧都要比：设置没变时返回上次那个字符串，不重新拼、不分配内存。
    /// 和 <see cref="ToFingering"/> 读的是同一组值（<see cref="PlanInputs"/>），加排键参数时不会漏掉其中一处。
    /// </summary>
    public string FingeringKey
    {
        get
        {
            var now = PlanInputs.Of(this);
            if (_key == null || !now.Equals(_keyInputs))
            {
                _keyInputs = now;
                _key = now.ToString();
            }

            return _key;
        }
    }

    /// <summary>
    /// 读完设置后修正一遍（Main.Load）：数值夹到设置窗口滑块的范围（<see cref="SliderRanges"/>，界面上调得出来的值都不动）、
    /// 最小值大于最大值时交换、小数不是有限数时换回默认值、字符串为 null 时换回默认值。
    /// 正常操作界面碰不到这些（滑块夹住了），手改 Settings.xml、以后改了滑块范围再降级时会出现；
    /// 不修的话交替优先排法的参数不合法会让排键抛异常、整个 Mod 停用。返回改了哪些字段（写日志）。
    /// </summary>
    public List<string> Normalize()
    {
        var d = new Settings();
        var changed = new List<string>();
        PreviewVolume = Fix(nameof(PreviewVolume), PreviewVolume, d.PreviewVolume, changed);
        UiScale = Fix(nameof(UiScale), UiScale, d.UiScale, changed);
        LaneNoteWidth = Fix(nameof(LaneNoteWidth), LaneNoteWidth, d.LaneNoteWidth, changed);
        LaneNoteThickness = Fix(nameof(LaneNoteThickness), LaneNoteThickness, d.LaneNoteThickness, changed);
        LaneDividerOpacity = Fix(nameof(LaneDividerOpacity), LaneDividerOpacity, d.LaneDividerOpacity, changed);
        LaneSpeed = Fix(nameof(LaneSpeed), LaneSpeed, d.LaneSpeed, changed);
        TaikoSpeed = Fix(nameof(TaikoSpeed), TaikoSpeed, d.TaikoSpeed, changed);
        PanelOpacity = Fix(nameof(PanelOpacity), PanelOpacity, d.PanelOpacity, changed);
        NoteOpacity = Fix(nameof(NoteOpacity), NoteOpacity, d.NoteOpacity, changed);
        JudgeLineRaise = Fix(nameof(JudgeLineRaise), JudgeLineRaise, d.JudgeLineRaise, changed);
        VisualOffsetMs = Fix(nameof(VisualOffsetMs), VisualOffsetMs, changed);
        ChordAngleDeg = Fix(nameof(ChordAngleDeg), ChordAngleDeg, changed);
        ResetWindowMs = Fix(nameof(ResetWindowMs), ResetWindowMs, changed);
        ChordFocusMs = Fix(nameof(ChordFocusMs), ChordFocusMs, changed);
        JackWindowMs = Fix(nameof(JackWindowMs), JackWindowMs, changed);
        ReviewShortMinGapMs = Fix(nameof(ReviewShortMinGapMs), ReviewShortMinGapMs, changed);
        ReviewShortMaxGapMs = Fix(nameof(ReviewShortMaxGapMs), ReviewShortMaxGapMs, d.ReviewShortMaxGapMs, changed);
        ReviewShortMinNotes = Fix(nameof(ReviewShortMinNotes), ReviewShortMinNotes, changed);
        ReviewShortMaxNotes = Fix(nameof(ReviewShortMaxNotes), ReviewShortMaxNotes, changed);
        ReviewTimingToleranceMs = Fix(nameof(ReviewTimingToleranceMs), ReviewTimingToleranceMs, d.ReviewTimingToleranceMs, changed);

        if (ReviewShortMinGapMs > ReviewShortMaxGapMs)
        {
            (ReviewShortMinGapMs, ReviewShortMaxGapMs) = ((int)Math.Floor(ReviewShortMaxGapMs), ReviewShortMinGapMs);
            changed.Add(nameof(ReviewShortMinGapMs) + "↔" + nameof(ReviewShortMaxGapMs));
        }

        if (ReviewShortMinNotes > ReviewShortMaxNotes)
        {
            (ReviewShortMinNotes, ReviewShortMaxNotes) = (ReviewShortMaxNotes, ReviewShortMinNotes);
            changed.Add(nameof(ReviewShortMinNotes) + "↔" + nameof(ReviewShortMaxNotes));
        }

        KeyLabels = Fix(nameof(KeyLabels), KeyLabels, d.KeyLabels, changed);
        KeyLabels6 = Fix(nameof(KeyLabels6), KeyLabels6, d.KeyLabels6, changed);
        KeyLabels8 = Fix(nameof(KeyLabels8), KeyLabels8, d.KeyLabels8, changed);
        if (LaneRenderMode != LaneLayers.Overlay && !LaneLayers.InScene(LaneRenderMode))
        {
            LaneRenderMode = d.LaneRenderMode;
            changed.Add(nameof(LaneRenderMode));
        }

        if (!KeyLayout.IsMode(KeyCount))
        {
            KeyCount = d.KeyCount;
            changed.Add(nameof(KeyCount));
        }

        if (FourKeyOverrides is < 0 or > FourKeyFingering.All)
        {
            FourKeyOverrides = d.FourKeyOverrides;
            changed.Add(nameof(FourKeyOverrides));
        }
        if (AlternateMin4 is < 2 or > 4)
        {
            AlternateMin4 = d.AlternateMin4;
            changed.Add(nameof(AlternateMin4));
        }

        SixKeysFromTier = Fix(nameof(SixKeysFromTier), SixKeysFromTier, changed);
        EightKeysFromTier = Fix(nameof(EightKeysFromTier), EightKeysFromTier, changed);
        if (SixKeysFromTier > EightKeysFromTier)
        {
            (SixKeysFromTier, EightKeysFromTier) = (EightKeysFromTier, SixKeysFromTier);
            changed.Add(nameof(SixKeysFromTier) + "↔" + nameof(EightKeysFromTier));
        }

        SettingsHotkey = Fix(nameof(SettingsHotkey), SettingsHotkey, d.SettingsHotkey, changed);
        EditorHotkey = Fix(nameof(EditorHotkey), EditorHotkey, d.EditorHotkey, changed);
        EditorFolders = Fix(nameof(EditorFolders), EditorFolders, d.EditorFolders, changed);
        EditorBrowseFolder = Fix(nameof(EditorBrowseFolder), EditorBrowseFolder, d.EditorBrowseFolder, changed);
        EditorExportFolder = Fix(nameof(EditorExportFolder), EditorExportFolder, d.EditorExportFolder, changed);
        EditorIgnoredDownloads = Fix(nameof(EditorIgnoredDownloads), EditorIgnoredDownloads, d.EditorIgnoredDownloads, changed);
        EditorAuthor = Fix(nameof(EditorAuthor), EditorAuthor, d.EditorAuthor, changed);
        ReplayHotkey = Fix(nameof(ReplayHotkey), ReplayHotkey, d.ReplayHotkey, changed);
        if (ReplaysPerLevel < 0 || ReplaysPerLevel > 1000)
        {
            ReplaysPerLevel = d.ReplaysPerLevel;
            changed.Add(nameof(ReplaysPerLevel));
        }

        if (ReplayStartSeconds < 0 || ReplayStartSeconds > 60)
        {
            ReplayStartSeconds = d.ReplayStartSeconds;
            changed.Add(nameof(ReplayStartSeconds));
        }

        Language = Fix(nameof(Language), Language, d.Language, changed);
        LatestVersion = Fix(nameof(LatestVersion), LatestVersion, d.LatestVersion, changed);
        FingeringChoices = Fix(nameof(FingeringChoices), FingeringChoices, d.FingeringChoices, changed);
        FingeringPlan = Fix(nameof(FingeringPlan), FingeringPlan, d.FingeringPlan, changed);
        (StandardPlan ??= new()).Normalize(nameof(StandardPlan), changed);
        (AlternatePlan ??= new()).Normalize(nameof(AlternatePlan), changed);
        (BeatPlan ??= new()).Normalize(nameof(BeatPlan), changed);
        (SteadyPlan ??= new()).Normalize(nameof(SteadyPlan), changed);
        return changed;
    }

    // 不在 SliderRanges 里的几项：兼容回退用的旧值，以及只有旧排法用的起始档位。
    private static (double Min, double Max) RangeOf(string name) => name switch
    {
        nameof(SixKeysFromTier) or nameof(EightKeysFromTier) => (1, KeyCountChooser.Never),
        nameof(PreviewVolume) => (0, 1),
        nameof(ChordFocusMs) => (0, 800),
        nameof(ReviewShortMinGapMs) or nameof(ReviewShortMaxGapMs) => (35, 150),
        nameof(ReviewShortMinNotes) => (2, 8),
        nameof(ReviewShortMaxNotes) => (2, 16),
        nameof(ReviewTimingToleranceMs) => (0, 10),
        _ => SliderRanges[name],
    };

    private static float Fix(string name, float value, float fallback, List<string> changed)
    {
        var (min, max) = RangeOf(name);
        var result = float.IsNaN(value) || float.IsInfinity(value) ? fallback : (float)Math.Max(min, Math.Min(max, value));
        if (!result.Equals(value))
        {
            changed.Add(name);
        }

        return result;
    }

    private static int Fix(string name, int value, List<string> changed)
    {
        var (min, max) = RangeOf(name);
        var result = (int)Math.Max(min, Math.Min(max, value));
        if (result != value)
        {
            changed.Add(name);
        }

        return result;
    }

    private static string Fix(string name, string? value, string fallback, List<string> changed)
    {
        if (value != null)
        {
            return value;
        }

        changed.Add(name);
        return fallback;
    }

    // 设置窗口每一页的「恢复本页默认值」：默认值只写在上面的字段初始值里，这里从一个新实例抄回来

    /// <summary>「校准」页：演示和画面偏移。</summary>
    public void ResetPreview()
    {
        var d = new Settings();
        ShowPreview = d.ShowPreview;
        PreviewSound = d.PreviewSound;
        PreviewVolume = d.PreviewVolume;
        VisualOffsetMs = d.VisualOffsetMs;
    }

    /// <summary>「外观」页：音符样式、位置、判定线位置、显示内容、自适应游戏画幅、尺寸与速度。按键框的键位 2026-11-22 搬到按键页，见 <see cref="ResetKeys"/>。</summary>
    public void ResetDisplay()
    {
        var d = new Settings();
        ShowLanes = d.ShowLanes;
        LaneRenderMode = d.LaneRenderMode;
        RoundNotes = d.RoundNotes;
        NoteShape = d.NoteShape;
        NotesUpward = d.NotesUpward;
        ShowTaiko = d.ShowTaiko;
        LanesOnRight = d.LanesOnRight;
        LanesInCenter = d.LanesInCenter;
        TaikoAtBottom = d.TaikoAtBottom;
        ShowBpm = d.ShowBpm;
        ShowDifficulty = d.ShowDifficulty;
        PreferTuf = d.PreferTuf;
        ShowRealBpm = d.ShowRealBpm;
        ShowChordCount = d.ShowChordCount;
        ShowNoteValues = d.ShowNoteValues;
        ShowJudgments = d.ShowJudgments;
        ShowPerfectJudgments = d.ShowPerfectJudgments;
        ShrinkGameView = d.ShrinkGameView;
        UiScale = d.UiScale;
        LaneNoteWidth = d.LaneNoteWidth;
        LaneNoteThickness = d.LaneNoteThickness;
        LaneDividerOpacity = d.LaneDividerOpacity;
        LaneSpeed = d.LaneSpeed;
        TaikoSpeed = d.TaikoSpeed;
        PanelOpacity = d.PanelOpacity;
        NoteOpacity = d.NoteOpacity;
        JudgeLineRaise = d.JudgeLineRaise;
        LightKeysOnPress = d.LightKeysOnPress;
    }

    /// <summary>
    /// 「按键」页：三套按键框键位、旧版兼容字段、打开设置窗口的快捷键。用几键（自动还是手动选的哪种）不动：那是玩家自己的选择。
    /// </summary>
    public void ResetKeys()
    {
        var d = new Settings();
        KeyLabels = d.KeyLabels;
        KeyLabels6 = d.KeyLabels6;
        KeyLabels8 = d.KeyLabels8;
        SixKeysFromTier = d.SixKeysFromTier;
        EightKeysFromTier = d.EightKeysFromTier;
        ResetHotkey();
    }

    /// <summary>
    /// 「排键」页的参数，只恢复现在用的这种排法，别的排法和选哪种排法不动。惯用手、多押用手和专属手序开关不动：那是玩家自己的习惯，
    /// 不是调出来的参数。键数在按键页，见 <see cref="ResetKeys"/>。
    /// </summary>
    public void ResetFingering()
    {
        if (ClassicStyle is { } style)
        {
            var fresh = new FingeringProfile { ChordsOnOtherHand = ProfileOf(style).ChordsOnOtherHand };
            switch (style)
            {
                case FingeringStyle.ReviewPreferenceV1: AlternatePlan = fresh; break;
                case FingeringStyle.SteadyHands: BeatPlan = fresh; break;
                case FingeringStyle.ReviewedTime: SteadyPlan = fresh; break;
                default: StandardPlan = fresh; break;
            }

            return;
        }

        var d = new Settings();
        ChordAngleDeg = d.ChordAngleDeg;
        ResetWindowMs = d.ResetWindowMs;
        ChordFocusMs = d.ChordFocusMs;
        JackWindowMs = d.JackWindowMs;
        UseRoll = d.UseRoll;
        OuterRoll = d.OuterRoll;
        FourKeyOverrides = d.FourKeyOverrides;
        AlternateMin4 = d.AlternateMin4;
        AlternateReturns4 = d.AlternateReturns4;
        SwapLeft4 = SwapRight4 = SwapLeft6 = SwapRight6 = SwapLeft8 = SwapRight8 = false;
        Accent = d.Accent;
        Style = d.Style;
        UseSteadyHands = UseReviewedTime = UseWorkbench4K = UseGroupedTime = false;
        ReviewShortMinGapMs = d.ReviewShortMinGapMs;
        ReviewShortMaxGapMs = d.ReviewShortMaxGapMs;
        ReviewShortMinNotes = d.ReviewShortMinNotes;
        ReviewShortMaxNotes = d.ReviewShortMaxNotes;
        ReviewTimingToleranceMs = d.ReviewTimingToleranceMs;
    }

    /// <summary>打开设置窗口、手序编辑器的快捷键（按键页恢复默认时一起恢复）。</summary>
    public void ResetHotkey()
    {
        var d = new Settings();
        SettingsHotkey = d.SettingsHotkey;
        EditorHotkey = d.EditorHotkey;
        SettingsHotkeyOff = d.SettingsHotkeyOff;
        EditorHotkeyOff = d.EditorHotkeyOff;
    }

    /// <summary>「通用」这一类：自动更新、对齐屏幕刷新（界面语言不动；快捷键 2026-11-22 搬到按键页）。</summary>
    public void ResetGeneral()
    {
        var d = new Settings();
        AutoUpdate = d.AutoUpdate;
        NativeFramePacing = d.NativeFramePacing; // 2.0.0 起「对齐屏幕刷新」放在通用这一类
        SelectMotion(d.ReduceMotion);
    }

    /// <summary>回放：自动保存、每关保留几局、观看刚才这一局的按键和从哪里开始、结算画面的观看按钮、按键面板。</summary>
    public void ResetReplay()
    {
        var d = new Settings();
        AutoSaveReplays = d.AutoSaveReplays;
        ReplaysPerLevel = d.ReplaysPerLevel;
        ReplayHotkey = d.ReplayHotkey;
        ReplayHotkeyOff = d.ReplayHotkeyOff;
        ShowReplayButton = d.ShowReplayButton;
        ShowReplayKeys = d.ShowReplayKeys;
        ReplayAutoNext = d.ReplayAutoNext;
        PinReplayKeys = d.PinReplayKeys;
        ReplayStartSeconds = d.ReplayStartSeconds;
    }

    /// <summary>
    /// 影响排键的设置（<see cref="ToFingering"/> 用到的全部，加上专属手序开关）。只有值、没有引用，每帧比一次不分配内存；
    /// 变了才拼成 <see cref="FingeringKey"/>。
    /// </summary>
    private readonly record struct PlanInputs(
        int ChordAngleDeg, int ResetWindowMs, int JackWindowMs, bool UseRoll, HandRoles Roles, AccentStrength Accent,
        FourKeyFingering Fingers4, bool LeftHanded, bool ChordsOnOtherHand, bool UseCustomFingering,
        bool AutoKeyCount, int KeyCount, ClassicInputs? Classic)
    {
        // 旧排法：时间分组自己的手区互换、强弱拍不起作用，其余从这种排法自己的参数里取（自动键数的检测也按它算）
        public static PlanInputs Of(Settings s) => s.ClassicStyle is { } style && s.ProfileOf(style) is var p
            ? new(p.ChordAngleDeg, p.ResetWindowMs, p.JackWindowMs, p.UseRoll, default, AccentStrength.Off, default,
                s.LeftHanded, p.ChordsOnOtherHand, s.UseCustomFingering,
                s.AutoKeyCount, s.KeyCount, ClassicInputs.Of(style, p, s))
            : new(s.ChordAngleDeg, s.ResetWindowMs, s.JackWindowMs, s.UseRoll, s.Roles, s.Accent, s.Fingers4,
                s.LeftHanded, s.ChordsOnOtherHand, s.UseCustomFingering,
                s.AutoKeyCount, s.KeyCount, null);

        public FingeringOptions ToOptions() => new()
        {
            Classic = Classic?.ToOptions(this),
            ChordAngle = ChordAngleDeg,
            ResetWindow = ResetWindowMs / 1000.0,
            JackWindow = JackWindowMs / 1000.0,
            UseRoll = UseRoll,
            Roles = Roles,
            Fingers4 = Fingers4,
            Accent = Accent,
            LeftHanded = LeftHanded,
            ChordsOnOtherHand = ChordsOnOtherHand,
        };
    }

    /// <summary>旧排法比时间分组多出来的参数。</summary>
    private readonly record struct ClassicInputs(FingeringStyle Style, int ChordFocusMs, bool ChordsFollowAlternation, bool OuterRoll,
        int ShortMinGapMs, float ShortMaxGapMs, int ShortMinNotes, int ShortMaxNotes, float ToleranceMs, int SixFrom, int EightFrom)
    {
        // 起始档位不进排键参数，但换了要重新选键数
        public static ClassicInputs Of(FingeringStyle style, FingeringProfile p, Settings s) => new(style, p.ChordFocusMs,
            style == FingeringStyle.TimeReset && p.ChordsFollowAlternation, p.OuterRoll,
            p.ReviewShortMinGapMs, p.ReviewShortMaxGapMs, p.ReviewShortMinNotes, p.ReviewShortMaxNotes, p.ReviewTimingToleranceMs,
            s.SixKeysFromTier, s.EightKeysFromTier);

        public Core.Classic.FingeringOptions ToOptions(PlanInputs shared) => new FingeringProfile
        {
            ResetWindowMs = shared.ResetWindowMs,
            ChordFocusMs = ChordFocusMs,
            ChordsFollowAlternation = ChordsFollowAlternation,
            JackWindowMs = shared.JackWindowMs,
            ChordAngleDeg = shared.ChordAngleDeg,
            UseRoll = shared.UseRoll,
            OuterRoll = OuterRoll,
            ChordsOnOtherHand = shared.ChordsOnOtherHand,
            ReviewShortMinGapMs = ShortMinGapMs,
            ReviewShortMaxGapMs = ShortMaxGapMs,
            ReviewShortMinNotes = ShortMinNotes,
            ReviewShortMaxNotes = ShortMaxNotes,
            ReviewTimingToleranceMs = ToleranceMs,
        }.ToOptions(Style);
    }
}
