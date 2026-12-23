using System.Collections;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RhythmHint;

internal static partial class AutoShot
{
    // 只记录几何，避开画布内容、其他组件名称和玩家文件。
    private static IEnumerator ViewportShot(JObject step)
    {
        var preview = (bool?)step["preview"] ?? false;
        var until = Time.realtimeSinceStartup + Num(step, "settle", 0.9f);
        var overlay = Main.Overlay!;
        while (Time.realtimeSinceStartup < until)
        {
            if (preview)
            {
                overlay.RequestPreview();
            }

            yield return null;
        }

        yield return new WaitForEndOfFrame();
        if ((bool?)step["handoff"] == true)
        {
            yield return CheckCanvasHandoff(overlay);
        }

        var m = overlay.GameMargins;
        var cameras = new JArray();
        var overlays = 0;
        var converted = 0;
        static JArray PixelRect(Rect r) => new(r.x, r.y, r.width, r.height);
        foreach (var cam in Camera.allCameras)
        {
            cameras.Add(new JObject
            {
                ["rt"] = cam.targetTexture != null, ["pixels"] = PixelRect(cam.pixelRect),
                ["aspect"] = cam.aspect, ["own"] = cam.transform.IsChildOf(overlay.transform),
            });
        }

        foreach (var c in Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
        {
            if (!c.isRootCanvas || c.transform.IsChildOf(overlay.transform))
            {
                continue;
            }

            if (c.renderMode == RenderMode.ScreenSpaceOverlay)
            {
                overlays++;
            }
            else if (c.worldCamera && c.worldCamera.transform.IsChildOf(overlay.transform))
            {
                converted++;
            }
        }

        Capture(Text(step, "name", "viewport"), new JObject
        {
            ["scene"] = SceneName(), ["shrink"] = Main.Settings.ShrinkGameView,
            ["freed"] = new JArray(m.Left, m.Right, m.Top, m.Bottom),
            ["cameras"] = cameras, ["overlays"] = overlays, ["converted"] = converted,
        });
    }

    // 只用无内容的测试画布。模拟界面在面板仍显示时自行接管相机，或连文字缩放也一起换掉。
    private static IEnumerator CheckCanvasHandoff(Overlay overlay)
    {
        if (!_savesBlocked || overlay.GameMargins == default)
            throw new System.InvalidOperationException("Canvas handoff requires a protected run with a shrunken viewport.");
        var end = new WaitForEndOfFrame();
        foreach (var changed in new[] { false, true })
        {
            var go = new GameObject("RhythmHint Canvas Test");
            try
            {
                var canvas = go.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                var scaler = go.AddComponent<UnityEngine.UI.CanvasScaler>();
                scaler.dynamicPixelsPerUnit = 3;
                overlay.RequestPreview();
                yield return null;
                yield return end;
                if (canvas.renderMode != RenderMode.WorldSpace || !canvas.worldCamera ||
                    !canvas.worldCamera.transform.IsChildOf(overlay.transform) || scaler.dynamicPixelsPerUnit == 3)
                    throw new System.InvalidOperationException("Test canvas was not converted.");

                canvas.worldCamera = null;
                if (changed) scaler.dynamicPixelsPerUnit = 5;
                overlay.RequestPreview();
                yield return null;
                yield return end;
                var ok = !canvas.worldCamera && canvas.renderMode == RenderMode.WorldSpace &&
                    scaler.dynamicPixelsPerUnit == (changed ? 5 : 3);
                Checks[changed ? "keptNewScale" : "restoredScale"] = ok;
                if (!ok) throw new System.InvalidOperationException($"Canvas handoff left scale {scaler.dynamicPixelsPerUnit}.");
            }
            finally
            {
                Object.Destroy(go);
            }
        }
    }
}
