namespace RhythmHint.Core;

/// <summary>强弱拍只调整 4K 时间分组中的局部手序。关闭时完全跳过。</summary>
public enum AccentStrength
{
    Off,
    Regular,
    High,
}

/// <summary>排键参数（单位：秒）。对所有关卡一视同仁。</summary>
public sealed class FingeringOptions
{
    public AccentStrength Accent { get; set; } = AccentStrength.Off;

    /// <summary>用 2.0.0 之前的排法时是它的参数（见 <see cref="ClassicPlans"/>）；null 是时间分组。</summary>
    public Classic.FingeringOptions? Classic { get; set; }

    /// <summary>
    /// 4K、6K、8K 共用中间四键。6K、8K 还可用外侧手指处理同手三押、轮指和原生多击。
    /// </summary>
    public int Keys { get; set; } = 4;

    /// <summary>
    /// 读不到转角时（TileHit.Angle 是 NaN）才用：相邻两块相隔小于它才可能算同时按。包括伪双押：官方关卡常用两块相隔约 25–31 ms 的砖表示双押。
    /// 只看时间分不清多押和极快的连打（玩家反馈旧版把快速轮指段识别成双押），所以有转角时改看 ChordAngle。
    /// </summary>
    public double ChordWindow { get; set; } = 0.035;

    /// <summary>
    /// 多押转角上限（度）：相邻两块要按的砖之间星球转过的角度不超过它、而且相隔不超过 ChordMaxGap，就算同时按，
    /// 4K 只合并孤立的一对。6K、8K 也可合并跨度不超过 30 ms、间隔接近且两个转角都不超过 30° 的独立三连。
    /// 默认 30°：本机 37 张关卡上，均匀连打被误合成多押从 4220 处降到 7 处，小角度多押漏合从 92 处降到 3 处；
    /// 放宽到 45° 误合涨到 29 处，收紧到 20° 大多数 30° 的伪双押就合不上了。
    /// </summary>
    public double ChordAngle { get; set; } = 30;

    /// <summary>
    /// 小转角也要相隔不超过它才合并（秒），免得慢歌里转角小、实际隔得很开的两下被合成多押。
    /// 默认 60 ms：要盖住 120 BPM 下 15° 的伪双押（41.7 ms）。超过 ChordCloseGap 的只有谱面为此加速画的才合。
    /// </summary>
    public double ChordMaxGap { get; set; } = 0.06;

    /// <summary>
    /// 不加速时多押的间隔上限（秒）：转角小、相隔不超过它的照常合。超过它、到 ChordMaxGap 为止的，只有谱面为此加速画的才合，
    /// 即相隔不超过关卡起始 BPM 的 1/12 拍（换算到起始 BPM 转角不超过 15°，见 LevelBeat）。
    /// 复现（2026-11-30 fallingCB，Crossing Notes 工坊 3748910317）：160 BPM 不加速、22.5° 的之字形三块砖各隔 46.9 ms（32 分音符）
    /// 被合成三押；同一关同样的节奏别处画成 320 BPM 下 45°，本来就是连打。数据见 docs/开发说明.md「排键规则」第 11 条。
    /// </summary>
    public double ChordCloseGap { get; set; } = 0.035;

    /// <summary>
    /// 关卡起始 BPM 下一拍的秒数（游戏里 GameReader.Crotchet），用来认谱面为多押加速画的砖（ChordCloseGap）。
    /// 不知道时是 NaN：35–60 ms 的小转角照旧都合，和 1.5.1 及以前一样。
    /// </summary>
    public double LevelBeat { get; set; } = double.NaN;

    /// <summary>
    /// 主手重置间隔 R：和上一下隔得比它久，就回到右手食指（一根手指点得过来）；
    /// R/2 到 R 之间两只手的食指轮流；R/2 以内同一只手两根手指轮指。
    /// 默认 130 ms（2026-11-19 用户定，原来 165）：轮指线随之是 65 ms。依据 Avantgarde 严判完美通关视频（B 站 BV1cN411V7Pb）逐帧读出的 889 个音：
    /// 75 ms 的快段全是两指交替（原来的 82.5 ms 轮指线把它们排成了轮指），150 ms 基本单指连点；而 deleted（工坊 3386617648）
    /// 那种 50 ms 的旋转短串仍要轮指。改成 130 ms 后和视频 86% 一致（165 ms 时 44%），50 ms 短串的轮指不变。
    /// 更早的依据：原版「全节奏提示」作者交替 / 单指的分界约 160 ms，LaneReader 用 165。
    /// </summary>
    public double ResetWindow { get; set; } = 0.13;

    /// <summary>强弱拍避免新增同键短回指，多键展开时也用来检查轮指前后。</summary>
    public double JackWindow { get; set; } = 0.15;

    /// <summary>快到 R/2 以内时允许同手轮指。关闭时两手交替，4K 的具体用指由 Fingers4 决定。</summary>
    public bool UseRoll { get; set; } = true;

    /// <summary>兼容旧版离线调用的轮指方向。游戏中默认二号起、一号收，再按 4K 用指和手区互换分配键位。</summary>
    public bool OuterRoll { get; set; } = true;

    /// <summary>选定惯用手后，各手区的一号主力和二号辅助分别落在哪一轨。</summary>
    public HandRoles Roles { get; set; }

    /// <summary>4K 分手结束后按动作换指。不会改变 6K、8K 的分组或用指。</summary>
    public FourKeyFingering Fingers4 { get; set; } = new(0);

    /// <summary>
    /// 左撇子：以左手为主手，整套排法左右镜像（D↔K、F↔J）。慢的左手食指 F 连点、停下回左手、双押优先左手、
    /// 轮指 D F K J；双押同手、不出现食指→外侧手指这些约束镜像后照样成立。
    /// </summary>
    public bool LeftHanded { get; set; }

    /// <summary>
    /// 双押优先另一只手（玩家反馈：双押用手和惯用手分开设置）。右手为主手时双押优先左手 D+F，
    /// 紧挨着双押的单押改由主手按；左撇子时整体镜像，双押优先右手 J+K。双押同手这条照样成立。
    /// </summary>
    public bool ChordsOnOtherHand { get; set; }

    /// <summary>复制一份（只有值类型的属性，浅复制就够）。</summary>
    public FingeringOptions Copy() => (FingeringOptions)MemberwiseClone();
}
