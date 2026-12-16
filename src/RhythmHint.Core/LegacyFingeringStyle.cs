namespace RhythmHint.Core;

/// <summary>
/// 2.0.0 之前的排法（前四个，见 <see cref="ClassicPlans"/>），也是旧版 Settings.xml 里 Style 可能出现的值：不删、不改名，也不再加
/// （旧版读到不认识的枚举值会整份读失败）。后两个只在测试版里出现过。
/// </summary>
public enum FingeringStyle
{
    TimeReset,
    ReviewPreferenceV1,
    SteadyHands,
    ReviewedTime,
    Workbench4K,
    GroupedTime,
}
