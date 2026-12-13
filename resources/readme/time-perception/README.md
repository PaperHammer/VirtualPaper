# Time-aware wallpaper illustration

`time-perception.gif` illustrates **Time Perception** on the same generated landscape throughout the cycle. Production brightness, saturation and white-balance adjustments give dusk a warm tone, dawn a softer warmth and night a cool tone. Daylight stays neutral. Scene geometry, clouds and objects stay unchanged; there is no UI, cursor, watermark or simulated application chrome.

The GIF is 800 × 450 pixels and loops in 6.24 seconds: day → dusk → night → dawn. Each stage pauses briefly so its appearance can be seen. Time is accelerated for explanation; the simulated clock advances into the next day for dawn. The example uses sunrise at 06:00 and sunset at 18:00; the application calculates its own times from the system location.

`source.png` was created with the built-in imagegen tool for VirtualPaper documentation, without supplying a third-party reference image. The GIF loads the complete production [`default.html`](../../../src/VirtualPaper.PlayerWeb.Core/PLAYER_Web/default.html), [`base.js`](../../../src/VirtualPaper.PlayerWeb.Core/PLAYER_Web/js/base.js) and default player script in a private headless browser. It uses the production image-loading, time-interpolation and filter functions without replacing them. Host parameters are read from the two production hosts and must match. The user effect values stay at their normal defaults.

The GIF retains a fixed source-pixel index map and filters its 256-color palette in the browser for each time, while that frame's production SVG white-balance matrix is active. This gives every frame its own colors without remapping scene detail between frames. Raw browser frames are retained for comparison; `index.json` includes the color error introduced by GIF encoding. No additional lighting, objects or scene changes are added. These are illustrative renders, not application or desktop recordings.

[`index.json`](index.json) records the configuration, sampled times/stages, actual filter strings and white-balance matrices, renderer version, encoding error and source/output hashes. Source text hashes normalize CRLF to LF to match Git's stored source across platforms; image hashes use the original bytes. Identical consecutive frames can be merged by the GIF encoder without changing the duration. Diagnostic PNGs and the isolated browser profile remain under ignored `TestResults/time-perception-*` directories.

## Regenerate the GIF

With the existing README-preview requirements (Python, Pillow, websocket-client and Chrome or Edge), run from the repository root:

```powershell
python resources/tools/Generate-TimePerceptionPreview.py
```

The tool reuses the saved source image. It does not generate new AI artwork, launch VirtualPaper, read the daily browser profile or change system settings.

## Source artwork prompt

Built-in imagegen; opaque background; no reference image:

```text
Use case: photorealistic-natural. Asset type: original wallpaper artwork for the VirtualPaper README time-aware color-adjustment demonstration. Generate a single high-resolution landscape photograph, widescreen 16:9 composition. A tranquil remote alpine valley with a still blue-green lake, a dark green pine forest along the shore, a few smooth pale granite rocks and delicate grasses in the foreground, layered mountain ridges receding into the distance, and a clear pale-blue sky with a few soft white clouds. Neutral soft daylight, natural restrained colors, realistic fine texture, refined photographic clarity, no oversaturated or fantasy lighting. Horizon in the upper third; balanced scene suitable as a desktop wallpaper. The image will be shown repeatedly with subtle programmatic brightness, hue and saturation changes, so use readable midtones and retain detail in shadows. No sun disk, moon, stars, artificial lights, buildings, people, animals, text, captions, collage, borders, logo, watermark or cursor. Create an original scene rather than copying any existing artwork or recognizable photograph.
```

## 中文

`time-perception.gif` 在同一张生成风景上展示时间感知：白天 → 黄昏 → 夜晚 → 清晨。尺寸为 800 × 450，约 6.24 秒循环，每个阶段短暂停留；时间已加速，清晨使用次日时间，实际功能随一天中的时间逐渐变化。示例日出为 06:00、日落为 18:00，应用实际根据系统位置计算时刻。

底图通过内置 imagegen 工具为项目文档生成，没有提供第三方参考图片，完整提示词见上方。动画直接加载完整正式 `default.html`、`base.js` 和默认播放器脚本，调用原有素材加载、时间插值与滤镜函数，不另写一套效果。两个播放器宿主的参数必须一致。通过亮度、饱和度和冷暖白平衡，让黄昏偏暖、清晨轻暖、夜晚偏冷，白天保持中性；云、物体及构图不变。不采集实机，不包含光标、界面元素或水印，也不将白天图片重新生成夜景。

GIF 固定底图的像素索引，在每帧正式 SVG 白平衡矩阵生效时，用浏览器过滤 256 色调色板。每帧保留自己的颜色，避免跨阶段共用少量颜色和反复量化场景细节。原始浏览器帧留作对比；`index.json` 记录实际矩阵及 GIF 编码产生的色彩误差。

`index.json` 记录实际滤镜、时间样本和文件哈希。文本源码统一按 LF 换行计算哈希，与 Git 保存的源码保持一致，图片按原始字节计算。上方命令可使用保存的底图重新生成 GIF；不会启动应用、访问日常浏览器配置或修改系统设置。诊断帧与独立浏览器配置留在被忽略的 `TestResults` 目录。
