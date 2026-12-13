# VirtualPaper feature guide

[Back to the overview](../README.md) · [Download](../README.md#download) · [Developer documentation](README.md)

Detailed options and usage for the features in the main README. Availability in each published version is listed in the [release notes](https://github.com/PaperHammer/VirtualPaper/releases).

## Live wallpapers

Use your own images, GIFs, videos, and Web wallpapers. Keep them together in your library, preview a wallpaper, and apply it to your desktop.

When you first open the wallpaper library, VirtualPaper imports the still pictures available in Windows' `Web/Wallpaper` and `Web/touchkeyboard` folders through the normal import progress screen. `Web/Wallpaper/Spotlight` is excluded. This is a one-time attempt per user configuration: canceling, deleting imported pictures, or upgrading does not trigger it again.

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>🖼️ Images, videos, and more</h3>
      Choose a still image, play an animated wallpaper, or use an interactive Web wallpaper.
    </td>
    <td width="50%" valign="top">
      <h3>🌌 3D wallpapers</h3>
      Give a picture a sense of depth. Let the view follow your mouse or move slowly on its own, and adjust how much it moves.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🖥️ Multiple displays</h3>
      Use a different wallpaper on each display, show the same one on every display, or stretch one wallpaper across them all.
    </td>
    <td width="50%" valign="top">
      <h3>✨ Fit your screen</h3>
      Preview how a picture fills your display. Keep the whole image or crop to fill, and optionally enhance small images before applying them.
    </td>
  </tr>
</table>

## Supported formats

| Content | Formats |
| --- | --- |
| Still images | `.jpg`, `.jpeg`, `.bmp`, `.png`, `.svg`, `.webp` |
| Animated images | `.gif`, `.apng` |
| Video | `.mp4`, `.webm` |
| Web wallpaper packages | `.zip`, `.rar`, `.7z` containing a supported Web wallpaper project |
| Editable projects | `.vpd` for images; `.vpw` for Web projects |

Import wallpaper packages through the library. Open editable `.vpd` image projects and `.vpw` Web projects in the creation workspace.

## Organize your library

Search titles, descriptions, authors, and tags across the library, then combine file-type, tag, and favorites filters. Sort by date, title, or author; matching results load incrementally as you scroll. Add favorites and personal tags to several wallpapers at once without changing their original tags. Saved information updates open previews and details, with authors shown below the tags.

## Wallpaper slideshow

Organize library wallpapers into groups, add several wallpapers at once, and enable or disable individual items without removing them. A group of built-in wallpapers is included to get you started.

Open **Screen controls**, choose a group, and set a switching interval in seconds, minutes, or hours. Play in order or randomly, move to the previous or next wallpaper, and pause or resume the slideshow. Slideshows also follow your wallpaper playback rules.

<p align="center">
  <img src="../resources/readme/wallpaper-loop/groups.png" alt="Wallpaper slideshow groups with stacked thumbnails and individual wallpaper enable controls" width="560" />
</p>

[Group selection and playback controls](../resources/readme/wallpaper-loop/README.md)

## Parallax effects

Choose **regular parallax** to tilt the whole picture with your mouse, or **depth parallax** to move foreground and background by different amounts. Both views below use the same image and mouse movement; depth parallax uses the Standard preset.

<a href="../resources/readme/parallax.gif"><img src="../resources/readme/parallax.gif" alt="Synchronized comparison of regular whole-image tilt on the left and Standard depth parallax on the right, using the same green hills photograph" width="560" /></a>

Depth is estimated locally. Depth wallpapers also support slow automatic movement.

Depth wallpapers also offer **Depth of field** in their effects settings. Keep a chosen depth range sharp and soften other areas, with adjustable blur strength, focus position (far to near), and focus width. While adjusting, out-of-focus areas dim temporarily and an animated dashed outline marks the sharp depth range. It works independently of parallax and is off by default; an unavailable depth map leaves the original image unchanged.

The guide appears only while adjusting focus position or width, stays visible while you hold the slider, and hides 1.2 seconds after release.

## Atmosphere effects

Add **stardust, snow, fireflies, meteors, rain, petals, bokeh, mist, or light shafts** to your wallpaper. Choose a style and adjust the intensity. Use light or cool mist for a softer scene, or morning light and moonlight for gentle beams. The effects work with images, videos, 3D wallpapers, and Web wallpapers.

<table>
  <tr>
    <td width="50%" align="center">
      <img src="../resources/readme/snow.gif" alt="Snowflakes drifting across an illustrated mountain lake" width="400" /><br />
      <h3>Snow</h3>
    </td>
    <td width="50%" align="center">
      <img src="../resources/readme/fireflies.gif" alt="Glowing fireflies moving and fading over the same landscape" width="400" /><br />
      <h3>Fireflies</h3>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="../resources/readme/meteors.gif" alt="Meteors with glowing trails crossing the night sky" width="400" /><br />
      <h3>Meteors</h3>
    </td>
    <td width="50%" align="center">
      <img src="../resources/readme/petals.gif" alt="Pink petals gently falling and turning in front of the landscape" width="400" /><br />
      <h3>Petals</h3>
    </td>
  </tr>
</table>

## Music-reactive effects and audio spectrum

Allow **System audio capture** in **Settings - Privacy & permissions**, then enable **React to music** in a wallpaper's atmosphere settings. Effects respond to volume, low/mid/high frequencies, and musical onsets through changes such as brightness, particle size, wind, and light pulses.

The separate **Audio spectrum** controls can be enabled alongside an atmosphere effect. Choose from eight styles: **Bars · Thin**, **Bars · Medium**, **Ring · Smooth**, **Ring · Angular**, **Wave**, **Aurora silk**, **Orbital core**, and **Spectral terrain**. Adjust position, size, color, intensity, and sensitivity. Play music or other system audio to see a response; silence produces no active spectrum. The effects are available in desktop playback, ordinary previews, and the screen saver.

Capture is off by default and analyzes only system playback audio locally. It does not use the microphone or save or upload raw audio. Consent remains active across launches until you turn it off; disabling capture clears the audio response. See [Privacy & permissions](#privacy--permissions) for the permission controls.

[Renderer examples with simulated audio input](../resources/readme/music/README.md) show three of the available spectrum styles.

## Time-aware wallpaper

Enable **Time Perception** in a wallpaper's effects settings to let its brightness and color follow day, dusk, night, and dawn. Changes blend smoothly around sunrise and sunset, on top of your own effect settings.

<p align="center">
  <img src="../resources/readme/time-perception/time-perception.gif" alt="The same landscape gradually dims and shifts color from day through dusk and night, then brightens again at dawn" width="560" />
</p>

*Accelerated illustration using AI-generated artwork. Actual changes happen gradually throughout the day.*

## Screen saver

Use your desktop wallpaper, a library wallpaper, or a slideshow group as a screen saver on all displays or a selected display. Add animated effects, a clock, the date and the wallpaper title, with separate positions for the text. Preview your setup, choose when it starts, and exclude apps that should keep it from appearing.

<p align="center">
  <img src="../resources/readme/screen-saver/preview.png" alt="Screen saver with a clock, the date and the wallpaper title" width="560" />
</p>

[More screen saver previews and settings](../resources/readme/screen-saver/README.md)

## Lock screen pictures

Open the library's **Lock screen** tab and choose a picture from your wallpaper library, a local file, or your five recent pictures. Preview your choice, then select **Set as lock screen** to apply it. An **Unsaved** marker shows when the selection differs from the current picture; leaving the page discards an unapplied selection.

Supports **JPEG, PNG, BMP, and GIF**; GIFs appear as still pictures. After changing the lock screen in Windows settings, select **Refresh** to update the preview.

Use the link to Windows lock screen settings to switch to **Windows Spotlight** or a **slideshow**.

## Playback controls

- Choose whether wallpapers keep playing or pause when a fullscreen or focused app is running.
- Set separate playback rules for battery power, power saving, and Remote Desktop.
- Adjust wallpaper settings and effects from the library.

## Privacy & permissions

Open **Settings - Privacy & permissions** to review system audio capture, location access, wallpaper input forwarding, foreground-application rules, startup registration, and the local AI notice. The page shows their current state and provides the relevant management or Windows settings entry points.

Wallpaper input settings control what is forwarded to interactive wallpapers. Screen saver mouse and keyboard activity detection remains active while VirtualPaper is running, including when wallpaper input is off or set to mouse only. Web wallpaper permissions are managed separately by the browser.

## Create and customize

- **Edit pictures.** Work with layers, brushes, selections, and image effects.
- **Make Web wallpapers.** Edit your project and see the result in a live preview.
- **Improve image quality.** Enlarge small images, restore details, or try a different look with reference-image style transfer.
- **Match your desktop.** Choose a light or dark interface.

<img src="../resources/readme/editor-light-mica.jpg" alt="VirtualPaper image editor with an original blue mountain and lake drawing, brush settings, palette, and layers" width="560" />

Save your work as an editable project. Export images as PNG, BMP, JPEG, or JPEG XR, and Web wallpapers as packages for your library.

## Image enhancement

AI image tools process pictures locally on your PC. Results and processing time depend on the image and your hardware.

Choose **Quality Restore** to enhance an image at its original size, or **Super Resolution** to enlarge it. Images and videos share **1×, 2×, 4×, 8×** and **2K, 4K, 6K, 8K** output options. Resolution presets keep the source aspect ratio. 8× requires GPU processing to be selected; unavailable output sizes are checked before a task starts.

### Style transfer

Choose a reference from the built-in style library or a local image, adjust the style strength, and optionally keep the original colors. The result returns to the original image dimensions and preserves its transparency.

<table>
  <tr><th width="33%">Original</th><th width="33%">Style reference</th><th width="33%">Result</th></tr>
  <tr>
    <td align="center"><img src="../src/VirtualPaper.UI/Assets/intelligent/demo/style_transfer/origin.jpg" alt="Original landscape" width="240" /></td>
    <td align="center"><img src="../src/VirtualPaper.UI/Assets/intelligent/preset_styles/watercolor.jpg" alt="Watercolor reference used to generate the result" width="240" /></td>
    <td align="center"><img src="../resources/readme/style-watercolor-result.jpg" alt="Landscape processed by the application's style transfer model using the watercolor reference" width="240" /></td>
  </tr>
</table>

### Super resolution

<a href="../resources/readme/upscale-result-4k.jpg"><img src="../resources/readme/upscale-result-4k.jpg" alt="Sunrise beach and ocean waves upscaled from 960 by 540 to 3840 by 2160 pixels using VirtualPaper" width="560" /></a>

[960 × 540 input](../resources/readme/upscale-input-960.jpg) → [3840 × 2160 result](../resources/readme/upscale-result-4k.jpg). The input was prepared by downsampling a photograph.

<table>
  <tr><th width="50%">Bicubic 4×</th><th width="50%">Super resolution 4×</th></tr>
  <tr>
    <td align="center"><img src="../resources/readme/upscale-detail-bicubic.png" alt="Wave and sea foam detail from bicubic enlargement of the 960 by 540 input" width="360" /></td>
    <td align="center"><img src="../resources/readme/upscale-detail-model.png" alt="The same wave and sea foam detail from the model's 4K result" width="360" /></td>
  </tr>
</table>

The detail crops show the same region at the same display size, without additional sharpening.

### Video enhancement — experimental

Process low-resolution or low-frame-rate videos locally. Choose **Quality** for detail recovery or **Fast** for shorter processing times. Results depend on the source; long videos and large outputs can take considerable time.

- Supports MP4, M4V, MOV, MKV, AVI, WMV, ASF, 3GP and 3G2, with output kept in the source container and existing audio retained. Available output sizes depend on the container.
- Keep the source FPS, or choose **24, 30 or 60 FPS**. When increasing FPS, enable **AI frame interpolation** to generate intermediate frames. Choose **1×** to interpolate without super resolution; **Quality Restore** still enhances at the original size.
- **Compare** shows the source and result together with a draggable divider, synchronized playback and result audio enabled by default.
- **Preview** opens just the result in the normal wallpaper preview window; formats outside the wallpaper library use the associated player. Save the result, or import it into the library when its format is supported.

<img src="../resources/readme/video-enhancement/options.png" alt="Experimental video enhancement settings with a landscape thumbnail, 2× output, Fast processing and source FPS" width="560" />

<img src="../resources/readme/video-enhancement/comparison.png" alt="The real video comparison view showing the original and enhanced landscape, draggable divider, playback controls and result audio" width="560" />

These are cropped captures of the real application. The short illustration video pans over the bundled Emerald Morning still; it is not live-action footage or a video-quality benchmark. [Capture details](../resources/readme/video-enhancement/README.md).

## Installation and updates

The Microsoft Store and EXE editions offer the same features and are updated in sync. Choose the installation method you prefer.

The EXE installer checks for the **.NET 10 Desktop Runtime** and **ASP.NET Core 10 Runtime** (used by Web previews), and downloads them when needed. The **Microsoft Edge WebView2 Runtime** is also required. The Microsoft Store package includes its .NET dependencies.
