# Video enhancement captures

Captured on 2026-12-09 from the real Release Core/UI launch path, using an isolated acceptance profile, the English interface and the dark theme.

| File | Scene |
| --- | --- |
| `options.png` | Video configuration with 2× output, Fast processing, source FPS and the experimental-feature notice. |
| `comparison.png` | The actual source/result video comparison, divider, synchronized playback controls and result-audio toggle. |

The input is a two-second, 320×180/24 FPS pan over the bundled [Emerald Morning](../../BuiltInWallpapers/README.md) still. It is an interface illustration, not live-action footage, a restoration benchmark or evidence that arbitrary low-quality video becomes true HD. Its existing artwork notice remains authoritative.

The production UI created a Fast 2× task and exported a real 640×360/24 FPS result. The application itself plays the source and result in the comparison. `VideoEnhancementTests` also checks the Quality option, 1× RIFE interpolation, normal preview, output frame counts, source protection, and confirmed closing during real inference.

`WindowSnapshot.Save` exports the native application window with PrintWindow, without a cursor or pointer-feedback overlay. Only rectangular crops were applied: the configuration crop omits unrelated notifications, local paths and the administrator warning; the comparison crop retains the media headers, picture and playback controls. No controls, labels, thumbnails or result pixels were repainted, retouched, sharpened or generated for the screenshot. The original full-window captures remain in the local acceptance report's artifacts. `index.json` records the image, input-artwork, source-code and application hashes and the exact crop rectangles.

Recreate through the existing isolated application case:

```powershell
pwsh -NoProfile -File test/Run-UIOperationTests.ps1 -Configuration Release -NoBuild `
  -Module Application.ModelInference.VideoInterpolateCompareAndClose `
  -ReportPath TestResults/video-readme-new.json -TimeoutSeconds 420
```

The report must be new. Build matching Release application/host binaries first, and use an unlocked desktop. This performs real local inference and temporarily occupies the foreground; it does not install an application, publish materials or use the daily profile.

## 中文

这两张图片于 2026-12-09 从真实 Release Core/UI 链路采集，使用隔离验收配置、英文界面和暗色主题。

- `options.png`：2× 输出、快速档、原始帧率与实验性功能说明
- `comparison.png`：真实原片／结果对比、拖动分割线、同步播放控制与结果音频开关

输入为内置 Emerald Morning 静态图的两秒平移，尺寸 320×180、24 FPS，仅用于界面演示，不是真实拍摄视频、修复质量基准或真实高清还原的证明。结果由正式 UI 提交的快速档任务实际生成，尺寸为 640×360、24 FPS；版权说明仍以原内置素材为准。

原生窗口导出不包含光标或指针高亮。图片仅裁切相应内容区，去掉通知、临时路径及管理员提示；未重绘控件、文字、缩略图或处理结果，未额外增强画面。完整截图保留在本地验收报告中，`index.json` 记录来源、哈希和裁切范围。上方命令使用现有隔离验收入口，实际运行质量／快速档、插帧、预览与关闭检查，不操作日常配置或安装程序。
