# Screen saver captures

Captured on December 4, 2026, during real Release UI acceptance through the production Core launch path, using an isolated profile and the English interface. The background is the bundled [Emerald Morning wallpaper](../../BuiltInWallpapers/vp-emerald-morning/NOTICE.txt); its existing notices apply.

| File | Content | Size |
| --- | --- | --- |
| [preview.png](preview.png) | Fullscreen layout with clock, date and wallpaper title | 1280 × 720 |
| [information-settings.png](information-settings.png) | Independent text positions, formats, size, opacity and movement | 1325 × 332 |

![Screen saver layout](preview.png)

![Information settings](information-settings.png)

PrintWindow exports only a window owned by the test screen saver, excluding the cursor, taskbar and unrelated windows. The fullscreen PNG is resized proportionally; the settings image is cropped to exclude an import notification and unrelated controls. No interface pixels were repainted. Documentation uses still PNGs, without GIF recording.

For effect demonstrations, match the background to the effect: meteors and fireflies need a dark/night scene. Check snow and rain against both bright and dark images. A settings or layout screenshot does not establish effect visibility. These retained layout captures precede the latest effect-visibility adjustment; [`index.json`](index.json) records their original source revision, local changes and hashes.

The formal report verifies settings persistence, whitelist operations, all eight preview effect choices, rendered wallpaper/text and normal input exit. A separate lifecycle report verifies 12 UI generations. See the [acceptance procedure](../../../test/README.md#screen-saver-settings). Raw reports and diagnostic stills stay under ignored `TestResults`.

## 中文

于 2026 年 12 月 4 日通过正式 Core 启动链路进行真实 Release UI 验收时采集，使用隔离配置和英文界面。背景仅使用内置 Emerald Morning 壁纸，版权说明见上方链接。

- `preview.png`：时间、日期与标题分别定位的全屏布局
- `information-settings.png`：真实设置页中的位置、格式、字号、不透明度及文字浮动选项

原生窗口导出不包含光标、任务栏或其他窗口。全屏图等比缩小，设置图裁切到相关控件区域，未重绘界面。文档使用静态 PNG，不录制 GIF。

展示特效时应选择匹配的背景：流星、萤火使用暗色／夜景，飘雪和细雨同时检查亮暗背景下的可见性。布局或设置截图不代表特效可见性验证。当前保留的布局图采集于最新效果增强之前，`index.json` 保留原始来源及哈希。
