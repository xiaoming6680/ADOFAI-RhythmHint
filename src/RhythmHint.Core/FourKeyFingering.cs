namespace RhythmHint.Core;

/// <summary>单点、连续交替中的单击和同手两音轮指。多押与长按不参与换指。</summary>
public enum FourKeyUse { Single = 0, Alternate = 1, Roll = 2 }

/// <summary>
/// 4K 的六种用指选择。每两位为一种动作，低位左手、高位右手。
/// 存档只记录相对手区一号、二号的互换。零值兼容旧设置，整手互换仍能同时反转该手的三项。
/// </summary>
public readonly record struct FourKeyFingering(int Overrides, int AlternateMin = 3, bool AlternateReturns = false)
{
    public const int All = 0b11_11_11;
    private const int Left = 0b01_01_01;
    private const int Right = 0b10_10_10;

    public static int Bit(FourKeyUse use, int hand) => 1 << (2 * (int)use + hand);

    public bool Swaps(FourKeyUse use, int hand) => (Overrides & Bit(use, hand)) != 0;

    // 试排台和设置面板使用物理位置。DFJK 下全零表示单点和交替 F/J，轮指 DF/KJ。
    public static int RoleMask(HandRoles roles) => (roles.Left4 ? Left : 0) | (roles.Right4 ? Right : 0);

    public int PhysicalMask(HandRoles roles) => Overrides ^ RoleMask(roles);
}
