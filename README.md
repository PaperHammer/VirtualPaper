<p align="center">
  <img src="resources/readme/hero.svg" alt="VirtualPaper with its real library in light and dark themes" width="100%" />
</p>

<p align="center">
  <strong>VirtualPaper is a free, open-source wallpaper application for Windows.</strong><br />
  Supports images, videos, animated images, and interactive Web wallpapers.<br />
  Includes atmosphere effects, 3D parallax, and built-in image editing.
</p>

<p align="center">
  <a href="https://github.com/PaperHammer/VirtualPaper/releases"><img src="https://img.shields.io/badge/release-v0.6.1.0-blue?style=flat-square" alt="Release" /></a>
  <a href="#download"><img src="https://img.shields.io/badge/Windows-10%20%2F%2011-5865B8?style=flat-square" alt="Windows 10 and 11" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-7862C8?style=flat-square" alt="GPL-3.0 license" /></a>
  <a href="https://github.com/PaperHammer/VirtualPaper/stargazers"><img src="https://img.shields.io/github/stars/PaperHammer/VirtualPaper?style=flat-square&amp;color=7862C8" alt="GitHub stars" /></a>
</p>

<p align="center">
  <a href="#features">Features</a> ·
  <a href="#download">Download</a> ·
  <a href="doc/features.md">Documentation</a> ·
  <a href="#support">Support</a>
</p>

## Features

### Wallpapers for every display

Use your own images, GIFs, videos, and interactive Web wallpapers. Apply a different wallpaper to each display, duplicate one across displays, or span the entire desktop. Built-in wallpapers and a one-time import of Windows' included pictures help you get started.

| Content | Formats |
| --- | --- |
| Still images | `.jpg`, `.jpeg`, `.bmp`, `.png`, `.svg`, `.webp` |
| Animated images | `.gif`, `.apng` |
| Video | `.mp4`, `.webm` |
| Web wallpaper packages | `.zip`, `.rar`, `.7z` containing a supported Web wallpaper project |
| Editable projects | `.vpd` for images; `.vpw` for Web projects |

Import wallpaper packages through the library; open editable projects in the creation workspace.

### Wallpaper slideshow

Organize library wallpapers into groups, add several at once, and enable or disable members without removing them. Open **Screen controls**, choose a group, and set an interval in seconds, minutes, or hours. Play in order or randomly, move to the previous/next wallpaper, and pause or resume. Slideshows also follow your playback rules.

<p align="left">
  <a href="resources/readme/wallpaper-loop/README.md"><img src="resources/readme/wallpaper-loop/groups.png" alt="Wallpaper slideshow groups with stacked thumbnails and member enable controls" width="520" /></a>
</p>

[Groups and playback controls](resources/readme/wallpaper-loop/README.md)

### Parallax effects

Choose **regular parallax** to tilt the whole picture, or locally estimated **depth parallax** to move foreground and background differently. Depth wallpapers also support slow automatic movement.

<p align="left">
  <a href="resources/readme/parallax.gif"><img src="resources/readme/parallax.gif" alt="Regular whole-image tilt on the left and depth parallax on the right using the same landscape and mouse movement" width="560" /></a>
</p>

**Depth of field** keeps a chosen depth range sharp and softens the rest. Adjust blur strength, focus position, and focus width; a temporary outline helps you see the sharp range while adjusting.

### Atmosphere effects

Add **stardust, snow, fireflies, meteors, rain, petals, bokeh, mist, or light shafts**. Choose a style and intensity, from drifting particles to soft mist and beams of light. These effects work with images, videos, 3D wallpapers, and Web wallpapers.

<table>
  <tr>
    <td width="25%" align="left"><img src="resources/readme/snow.gif" alt="Snow drifting across an illustrated landscape" width="176" /><br /><strong>Snow</strong></td>
    <td width="25%" align="left"><img src="resources/readme/fireflies.gif" alt="Glowing fireflies over the same landscape" width="176" /><br /><strong>Fireflies</strong></td>
    <td width="25%" align="left"><img src="resources/readme/meteors.gif" alt="Meteors with glowing trails" width="176" /><br /><strong>Meteors</strong></td>
    <td width="25%" align="left"><img src="resources/readme/petals.gif" alt="Pink petals drifting and turning" width="176" /><br /><strong>Petals</strong></td>
  </tr>
</table>

### Music-reactive effects and audio spectrum

Make atmosphere effects **react to music**, or overlay one of **eight audio spectrum styles**. Choose bars, rings, waves, aurora, orbital, or terrain effects and adjust position, size, color, intensity, and sensitivity.

<table>
  <tr>
    <td width="33%" align="left"><img src="resources/readme/music/ring.gif" alt="Rainbow angular-ring spectrum drawn by the production renderer with simulated bands" width="220" /><br /><strong>Ring · Angular</strong></td>
    <td width="33%" align="left"><img src="resources/readme/music/aurora.gif" alt="Aurora silk spectrum drawn by the production renderer with simulated bands" width="220" /><br /><strong>Aurora silk</strong></td>
    <td width="33%" align="left"><img src="resources/readme/music/orbital.gif" alt="Orbital core spectrum drawn by the production renderer with simulated bands" width="220" /><br /><strong>Orbital core</strong></td>
  </tr>
</table>

*Illustrations use the production drawing code with simulated audio input. [How these previews are made](resources/readme/music/README.md).*

Allow system audio capture in **Settings - Privacy & permissions**, then play music to see a response. Capture is opt-in and analyzed locally, with no microphone use or raw-audio saving or uploading. [Effects and audio setup](doc/features.md#music-reactive-effects-and-audio-spectrum).

### Time-aware wallpaper

Enable **Time Perception** to let brightness and color follow **day, dusk, night, and dawn**. Changes blend smoothly around sunrise and sunset, on top of your own effects.

<p align="left">
  <a href="resources/readme/time-perception/README.md"><img src="resources/readme/time-perception/time-perception.gif" alt="One landscape changes color from day through dusk and night, then brightens at dawn" width="520" /></a>
</p>

*Accelerated illustration using AI-generated artwork. Actual changes happen gradually throughout the day.*

### Screen saver

Use your desktop wallpaper, a library wallpaper, or a slideshow group as a screen saver on all displays or a selected display. Add effects, a clock, the date, and the wallpaper title, with separate positions for the text. Preview your setup and choose when it starts.

<p align="left">
  <a href="resources/readme/screen-saver/README.md"><img src="resources/readme/screen-saver/preview.png" alt="Screen saver with clock, date and wallpaper title" width="520" /></a>
</p>

[More screen saver previews and settings](resources/readme/screen-saver/README.md)

### Create and customize

Create layered image projects with brushes, selections, and effects, or edit Web wallpapers with a live preview. Save your work as editable **`.vpd`** or **`.vpw`** projects, and export finished images or wallpaper packages.

<p align="left">
  <a href="resources/readme/editor-light-mica.jpg"><img src="resources/readme/editor-light-mica.jpg" alt="VirtualPaper's layered image editor with brush and layer controls" width="560" /></a>
</p>

### Image enhancement

Local AI tools offer **style transfer**, **quality restoration**, and **super resolution**. Processing time and results depend on the source and your hardware.

#### Style transfer

Choose a built-in or custom reference, adjust style strength, and optionally keep the original colors. The result returns to the original dimensions and preserves transparency.

<table>
  <tr><th>Original</th><th>Style reference</th><th>Style transfer result</th></tr>
  <tr>
    <td align="left"><img src="src/VirtualPaper.UI/Assets/intelligent/demo/style_transfer/origin.jpg" alt="Original landscape" width="160" /></td>
    <td align="left"><img src="src/VirtualPaper.UI/Assets/intelligent/preset_styles/watercolor.jpg" alt="Watercolor reference" width="160" /></td>
    <td align="left"><img src="resources/readme/style-watercolor-result.jpg" alt="The real style transfer result from the pictured reference" width="160" /></td>
  </tr>
</table>

#### Super resolution

Restore image detail or enlarge small images with scale and resolution presets. The matching detail crops below compare bicubic enlargement with the real model result, without additional sharpening.

<table>
  <tr><th>Bicubic 4×</th><th>Super resolution 4×</th></tr>
  <tr>
    <td align="left"><a href="resources/readme/upscale-detail-bicubic.png"><img src="resources/readme/upscale-detail-bicubic.png" alt="Wave detail from bicubic enlargement" width="240" /></a></td>
    <td align="left"><a href="resources/readme/upscale-detail-model.png"><img src="resources/readme/upscale-detail-model.png" alt="Matching wave detail from the model's 4K result" width="240" /></a></td>
  </tr>
</table>

[View the full input and result](doc/features.md#image-enhancement). The input was prepared by downsampling a photograph.

#### Video enhancement — experimental

Restore or upscale low-resolution videos, choose **Quality** or **Fast** processing, and generate intermediate frames locally. Long videos and large outputs can take considerable time. [Options and real comparison captures](doc/features.md#video-enhancement--experimental).

### More features

- **Library organization:** search the whole library, filter by type/tags/favorites, and batch-edit personal tags.
- **Lock screen pictures:** preview a choice before applying it, with five recent pictures at hand.
- **Playback rules:** pause or mute wallpapers for fullscreen apps, battery use, power saving, or Remote Desktop.
- **Privacy controls:** review audio, location, wallpaper input, startup, and AI notices in one place.

[Supported formats and feature guide](doc/features.md) · [Example sources and capture details](resources/readme/README.md)

## Download

<p>
  <a href="https://apps.microsoft.com/detail/9PNNND6CC1J0"><img src="https://get.microsoft.com/images/en-us%20dark.svg" alt="Download from Microsoft Store" width="176" height="48" /></a>
  &nbsp;&nbsp;&nbsp;&nbsp;
  <a href="https://github.com/PaperHammer/VirtualPaper/releases/latest"><img src="resources/readme/download.svg" alt="Download the Windows EXE installer" width="176" height="48" /></a>
</p>

**Both editions are free, have the same features, and are updated in sync.** Choose Microsoft Store or the EXE installer according to your preference.

**Windows 10 version 2004 (build 19041) or later · Windows 11 · x64**

Install, add a wallpaper to your library, then preview and apply it. See the [feature guide](doc/features.md) for supported formats and settings, or [installation details](doc/features.md#installation-and-updates) for runtime requirements.

> [!NOTE]
> See the [release notes](https://github.com/PaperHammer/VirtualPaper/releases) for the features available in each version.

## Support

[Report a bug](https://github.com/PaperHammer/VirtualPaper/issues/new?template=bug_report.yml) · [Suggest a feature](https://github.com/PaperHammer/VirtualPaper/issues/new?template=feature_request.yml) · [Improve a translation](https://github.com/PaperHammer/VirtualPaper/issues/new?template=translation_issue.yml)

For bug reports, include your VirtualPaper version, Windows version, steps to reproduce, and relevant screenshots or logs. You can also help by contributing fixes, sharing the app, or starring this repository.

### Contribute

Start with the [contribution guide](CONTRIBUTING.md) and [code of conduct](CODE_OF_CONDUCT.md). See the [developer documentation](doc/README.md), [testing guide](test/README.md), and [workflow guide](.github/workflows/README.md). AI contributors can start with [AGENTS.md](AGENTS.md). Open pull requests against `dev`; discuss larger changes in an issue first.

Report security vulnerabilities through the [security policy](SECURITY.md).

## Made possible by open source

With thanks to [Lively Wallpaper](https://github.com/lively-community/lively), [XamlNexus](https://github.com/PaperHammer/XamlNexus), [WinUI 3](https://github.com/microsoft/microsoft-ui-xaml), and [Monaco Editor](https://github.com/microsoft/monaco-editor).

VirtualPaper is free and open source under the [GNU General Public License v3.0](LICENSE). Third-party components and models retain their respective licenses.

[Privacy policy](doc/legal/en-US/README.md#privacy-policy) · [AI processing and rights](doc/legal/en-US/README.md#ai-processing-and-rights) · [Copyright and licenses](doc/legal/en-US/README.md#copyright-and-licenses) · [Other languages](doc/legal/README.md)
