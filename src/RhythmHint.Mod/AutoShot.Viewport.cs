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
}
