using System;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 回放的砖上标记（偏差数字、失误的圈）单独的一台摄像机，只为了排对先后：游戏的摄像机都画完之后、游戏的界面文字（歌名、倒计时）之前。
/// 标记原来在 OnGUI 里画，IMGUI 总在游戏的 uGUI 之后，盖住了歌名（2026-12-16 用户：这些东西的层级应该在提示框和标题之后）。
/// 这台摄像机什么都不拍（cullingMask 为 0）、不清屏，只借它的 Camera.onPostRender 用 GL 画（见 ReplayHud.Picture.cs），
/// 标记在游戏画面的滤镜之后，不会被调色、模糊。
/// <para>
/// 界面文字有两种画法，都排在它后面：面板给画面让位时由 <see cref="GameCanvases"/> 的摄像机拍（depth 比所有别的摄像机至少高 1，
/// 这台只比游戏的高 0.5）；不让位时是覆盖模式的画布，Unity 在所有摄像机之后画。
/// </para>
/// </summary>
internal static class MarkCamera
{
    private static Camera? _camera;
    private static Camera[] _all = new Camera[8];

    /// <summary>是不是这台摄像机（给游戏画面让位时不缩它：标记按整个屏幕的坐标画）。</summary>
    public static bool Owns(Camera camera) => _camera && camera == _camera;

    /// <summary>回放时每帧调用：没有就建，排到游戏的摄像机后面。</summary>
    /// <param name="own">Mod 自己的对象，摄像机挂在它下面；同样挂在它下面的（界面文字那台）不算游戏的摄像机。</param>
    public static void Show(Transform own)
    {
        if (!_camera)
        {
            var go = new GameObject("RhythmHint Mark Camera");
            go.transform.SetParent(own, false);
            _camera = go.AddComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.Nothing;
            _camera.cullingMask = 0;
            _camera.orthographic = true;
            _camera.allowHDR = false;
            _camera.allowMSAA = false;
            _camera.useOcclusionCulling = false;
        }

        if (_all.Length < Camera.allCamerasCount)
        {
            _all = new Camera[Camera.allCamerasCount + 4];
        }

        var count = Camera.GetAllCameras(_all);
        var top = float.MinValue;
        for (var i = 0; i < count; i++)
        {
            if (_all[i].targetTexture == null && !_all[i].transform.IsChildOf(own))
            {
                top = Mathf.Max(top, _all[i].depth);
            }
        }

        Array.Clear(_all, 0, count); // 不留着已经不用的摄像机的引用
        var depth = top > float.MinValue ? top + 0.5f : 0;
        if (_camera!.depth != depth) _camera.depth = depth;
        if (!_camera.enabled) _camera.enabled = true;
    }

    public static void Hide()
    {
        if (_camera && _camera!.enabled)
        {
            _camera.enabled = false;
        }
    }
}
