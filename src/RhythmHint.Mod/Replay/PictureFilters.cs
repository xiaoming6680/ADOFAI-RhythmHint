using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 认出游戏画面的摄像机（scrCamera.camobj）上开着的、会挪动像素的画面后处理：关卡的「设置滤镜」事件把 CameraFilterPack 的滤镜组件挂在 camobj 上
/// （普通版用预先挂好的 Legacy 那套，高级版按类名 AddComponent），屏幕平铺、屏幕滚动和隧道滤镜（PolarScreen）也是 camobj 上的 OnRenderImage。
/// 这些开着时画面被拉扯、平移、翻转，回放的砖上标记要画进画面才对得上（见 ReplayHud.Picture.cs）。
/// 滤镜的算法只在编译后的着色器里，只能按类名认：类名里带扭曲、鱼眼、醉酒、地震、镜像、翻转、旋转、故障、碎屏、水滴、气泡、多屏、黑洞、
/// 立体错位、复眼、录像带抖动这些词的算会挪动像素；调色、模糊、泛光、雪花、像素化这类不算（标记照旧画在滤镜之后，不被调色、模糊）。
/// </summary>
internal static class PictureFilters
{
    /// <summary>CameraFilterPack（含 Legacy）类名里带这些词的会挪动像素，不分大小写（Distort 同时认 Distortion_* 和 TV_Distorted）。</summary>
    private static readonly string[] Words =
    {
        "Distort", "FishEye", "Drunk", "EarthQuake", "Mirror", "Flip", "Rotation", "Glitch", "Broken", "WaterDrop", "Light_Water",
        "Bubble", "FX_Screens", "BlackHole", "Video3D", "Fly_Vision", "VHS", "TV_Vcr",
    };

    /// <summary>游戏自己的画面效果：隧道滤镜、屏幕平铺、屏幕滚动。</summary>
    private static readonly string[] GameEffects = { "PolarScreen", "ScreenTile", "ScreenScroll" };

    private static readonly Dictionary<Type, bool> Known = new();
    private static readonly List<MonoBehaviour> Found = new();
    private static bool _mirrorsBroken;

    /// <summary>
    /// camera 是游戏画面的摄像机时，返回它上面第一个开着的、会挪动像素的效果的类名（没有时为空字符串），
    /// mirrors 是镜厅开着没有（scrController.homEnabled：画面不清屏，画进去的东西会留残影）；不是游戏画面的摄像机时返回 null。
    /// scrController.camy、scrCamera.camobj 同 TileProjector 只写在不内联的方法里，旧版游戏缺了时第一次调用就抛 MissingMemberException，由调用处接住。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string? Moving(Camera camera, out bool mirrors)
    {
        mirrors = false;
        var controller = ADOBase.controller;
        var game = controller != null ? controller.camy : null;
        if (game == null || game.camobj != camera)
        {
            return null;
        }

        var moving = string.Empty;
        camera.GetComponents(Found);
        foreach (var effect in Found)
        {
            if (effect != null && effect.enabled && Moves(effect.GetType()))
            {
                moving = effect.GetType().Name;
                break;
            }
        }

        Found.Clear();
        if (moving.Length > 0)
        {
            mirrors = Mirrors(controller!);
        }

        return moving;
    }

    private static bool Moves(Type type)
    {
        if (Known.TryGetValue(type, out var moves))
        {
            return moves;
        }

        var name = type.Name;
        moves = Array.IndexOf(GameEffects, name) >= 0;
        if (!moves && name.StartsWith("CameraFilterPack", StringComparison.Ordinal))
        {
            foreach (var word in Words)
            {
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    moves = true;
                    break;
                }
            }
        }

        return Known[type] = moves;
    }

    /// <summary>镜厅开着没有；旧版游戏没有这个字段时当作没开（只影响要不要画进画面，不关回放的功能）。</summary>
    private static bool Mirrors(scrController controller)
    {
        if (_mirrorsBroken)
        {
            return false;
        }

        try
        {
            return ReadMirrors(controller);
        }
        catch (MissingMemberException ex)
        {
            _mirrorsBroken = true;
            Main.Mod.Logger.Warning($"回放：读不到游戏的镜厅开关（{ex.Message}），当作没开");
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ReadMirrors(scrController controller) => controller.homEnabled;
}
