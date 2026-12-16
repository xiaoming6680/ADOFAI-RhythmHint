# ADOFAI-RhythmHint 项目约定

开发前先读 [CLAUDE.md](CLAUDE.md) 中的项目约定和相关文档。

## Unity IMGUI 文字居中

IMGUI 的 Middle 对齐以行框为中心，字形仍可能偏移。项目实测 Segoe UI 的字形偏下约为字号的 7%–9%，Consolas 的西文和数字偏上约为字号的 7%。这些数值用于解释现象，不要写成固定偏移。

1. 画字只用 `WindowSkin.Label` 或 `ReplayHud.Text`，由 `TextInk` 自动补正。不要自建 `GUIStyle` 画字，也不要逐处加减像素。
2. 按钮、标签和其他单行文字的矩形用整个容器的高度。根据水平对齐方式选择 `MiddleLeft`、`MiddleCenter` 或 `MiddleRight`，不要手算文字的 `y` 坐标。
3. 目前 `wrap: true` 和 `Upper` 系列锚点不会触发补正。确定只有一行时不要开启换行。
4. `MidText` 和 `GlyphSpan` 已废弃。以 [开发说明](docs/开发说明.md) 中的「文字居中（TextInk）」为准。
5. 改完后放大查看游戏实机截图，按字形实际占用的像素行测量上下留白是否相等。只检查代码里的居中设置不算验收。
