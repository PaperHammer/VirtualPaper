# Music spectrum illustrations

These examples run the production `spectrum.js` and `spectrum-premium.js` drawing code over the original `resources/readme/scene.svg` illustration. They use a deterministic simulated 32-band signal, not a recording or a test of the system audio analyzer. No system audio capture is enabled to create them.

| File | Production style |
| --- | --- |
| [ring.gif](ring.gif) | Ring · Angular (3) |
| [aurora.gif](aurora.gif) | Aurora silk (5) |
| [orbital.gif](orbital.gif) | Orbital core (6) |

Each GIF is 480 × 270, with 64 frames at 80 ms per frame (5.12 seconds, 12.5 FPS). The images contain no application window or cursor. They loop for illustration; actual motion follows the sound being played. No additional glow, particles or retouching are added beyond the production renderer.

Regenerate from the repository root with Python, Pillow, websocket-client and Chrome or Edge:

```powershell
python resources/readme/generate-previews.py --spectrum
```

The script uses an isolated headless browser and a loopback-only server. It does not open VirtualPaper or use the daily browser profile. `index.json` records renderer/scene hashes, settings and output hashes. A contact sheet stays under ignored `TestResults/readme-refresh-20261104/`.

## 中文

这些示例在原创 `scene.svg` 场景上运行正式频谱绘制代码，输入为固定公式生成的 32 个模拟频段，不是音乐录音或系统音频分析性能测试，也不需要开启系统音频采集。

三种样式分别为棱角环、极光丝带和轨道光核。每张 GIF 为 480 × 270，共 64 帧、每帧 80 ms，循环 5.12 秒；不包含光标或应用窗口，也不额外添加正式绘制逻辑之外的辉光、粒子或修图。实际响应取决于正在播放的音频。

上方命令使用隔离的无头浏览器及回环 HTTP 服务，不打开 VirtualPaper，不读取日常浏览器配置。`index.json` 保存绘制源码、场景、参数及结果哈希，预览拼图保留在已忽略的 TestResults 中。
