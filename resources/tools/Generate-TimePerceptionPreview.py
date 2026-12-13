"""Render a time-lapse GIF with generated artwork and the production time filter.

Uses the existing README headless-browser helpers. No application or visible
browser is opened; browser profiles and diagnostic frames stay in TestResults.
"""

import base64
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import re
import subprocess
import tempfile
import threading
import time
from http.server import ThreadingHTTPServer
from urllib.request import urlopen

from PIL import Image, ImageChops, ImageStat
import websocket


ROOT = Path(__file__).resolve().parents[2]
OUTPUT = ROOT / "resources/readme/time-perception"
PLAYER = ROOT / "src/VirtualPaper.PlayerWeb.Core/PLAYER_Web/js/base.js"
PLAYER_PAGE = PLAYER.parents[1] / "default.html"
PLAYER_ENTRY = PLAYER.parent / "default/run.js"
HOSTS = [ROOT / "src/VirtualPaper.PlayerWeb/Form1.cs",
         ROOT / "src/VirtualPaper.PlayerWeb.Core/WebView/Pages/PageWithPlaying.xaml.cs"]
WIDTH, HEIGHT, FRAME_MS = 800, 450, 120
PREVIEW_SCRIPT = """
window.renderTime=async(minutes,config)=>{
    Date.now=()=>new Date(2026,5,21).getTime()+minutes*60000;
    runTimePerception(config);
    await new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)));
    return document.getElementById('content').style.filter;
};
window.filterPalette=(colors,filter)=>{
    const source=document.createElement('canvas'); source.width=256; source.height=1;
    const context=source.getContext('2d'), pixels=context.createImageData(256,1);
    for(let i=0;i<256;i++) pixels.data.set([...colors.slice(i*3,i*3+3),255],i*4);
    context.putImageData(pixels,0,0);
    const target=document.createElement('canvas'); target.width=256; target.height=1;
    const filtered=target.getContext('2d'); filtered.filter=filter; filtered.drawImage(source,0,0);
    return Array.from(filtered.getImageData(0,0,256,1).data).filter((_,i)=>i%4!==3);
};
"""


def load_config():
    pattern = (r"(night|dawn|day|dusk)\s*=\s*new\s*\{\s*brightness\s*=\s*([-\d.]+),"
               r"\s*hue\s*=\s*([-\d.]+),\s*saturate\s*=\s*([-\d.]+),\s*warmth\s*=\s*([-\d.]+)\s*\}")
    configs = []
    for path in HOSTS:
        source = path.read_text(encoding="utf-8-sig")
        phases = {name: {"brightness": float(b), "hue": float(h), "saturate": float(s), "warmth": float(w)}
                  for name, b, h, s, w in re.findall(pattern, source)}
        if set(phases) != {"night", "dawn", "day", "dusk"}:
            raise ValueError(f"Could not read production time phases: {path}")
        transition = int(re.search(r"transitionMinutes\s*=\s*(\d+)", source)[1])
        configs.append(dict(enabled=True, sunrise="06:00", sunset="18:00",
                            transitionMinutes=transition, phases=phases))
    if configs[0] != configs[1]:
        raise ValueError("The two production hosts have different time configurations.")
    return configs[0]


def source_hash(path):
    data = path.read_bytes()
    if path.suffix in {".html", ".js", ".cs"}:
        data = data.replace(b"\r\n", b"\n")
    return hashlib.sha256(data).hexdigest()


def main():
    spec = importlib.util.spec_from_file_location("readme_previews", ROOT / "resources/readme/generate-previews.py")
    helper = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(helper)
    config = load_config()
    minutes, stages = [], []
    # Hold each named stage briefly; sample only the actual sunrise/sunset windows.
    # Dawn belongs to the next day, so the simulated clock never runs backwards.
    for name, hold, start, end in (
        ("day", 720, 1050, 1080), ("dusk", 1080, 1080, 1110),
        ("night", 1320, 1770, 1800), ("dawn", 1800, 1800, 1830)
    ):
        minutes.extend([hold] * 5 + [start + (end - start) * i / 7 for i in range(8)])
        stages.extend([name] * 13)
    (ROOT / "TestResults").mkdir(exist_ok=True)
    artifacts = Path(tempfile.mkdtemp(prefix="time-perception-", dir=ROOT / "TestResults"))
    profile = artifacts / "browser-profile"
    server = ThreadingHTTPServer(("127.0.0.1", 0), helper.Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    process = subprocess.Popen([
        helper.browser_path(None), "--headless=new", "--remote-debugging-port=0",
        f"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check",
        "--disable-background-networking", "--disable-extensions", "--disable-sync",
        "--disable-component-update", "--disable-breakpad", "--disable-gpu", "about:blank",
    ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    browser = page = None
    try:
        port_file = profile / "DevToolsActivePort"
        deadline = time.monotonic() + 20
        while not port_file.exists():
            if process.poll() is not None or time.monotonic() > deadline:
                raise RuntimeError("The private headless browser did not start.")
            time.sleep(0.1)
        port, endpoint = port_file.read_text().splitlines()[:2]
        browser = helper.Cdp(f"ws://127.0.0.1:{port}{endpoint}")
        base = f"http://127.0.0.1:{server.server_port}"
        target = browser.call("Target.createTarget", url=base + "/" + PLAYER_PAGE.relative_to(ROOT).as_posix())["targetId"]
        with urlopen(f"http://127.0.0.1:{port}/json/list", timeout=10) as response:
            info = next(item for item in json.load(response) if item["id"] == target)
        page = helper.Cdp(info["webSocketDebuggerUrl"])
        page.call("Emulation.setDeviceMetricsOverride", width=WIDTH, height=HEIGHT, deviceScaleFactor=1, mobile=False)
        deadline = time.monotonic() + 15
        while not page.evaluate("typeof resourceLoad==='function' && typeof runTimePerception==='function'"):
            if time.monotonic() > deadline:
                raise RuntimeError("The production time script did not load.")
            time.sleep(0.1)
        page.evaluate(PREVIEW_SCRIPT)
        page.evaluate("for(const [key,value] of Object.entries({Saturation:1,Hue:0,Brightness:1,Contrast:1,Scaling:2})) propertyListener(key,value)")
        page.evaluate(f"resourceLoad('RImage',{json.dumps(base + '/resources/readme/time-perception/source.png')})")
        deadline = time.monotonic() + 15
        while not page.evaluate("!!document.querySelector('#content .source')?.naturalWidth && document.getAnimations().every(a=>a.playState==='finished')"):
            if time.monotonic() > deadline:
                raise RuntimeError("The production image did not finish loading.")
            time.sleep(0.1)
        indexed, errors, filters, tone_matrices = [], [], [], []
        original = colors = None
        for index, minute in enumerate(minutes):
            filters.append(page.evaluate(f"window.renderTime({minute},{json.dumps(config)})"))
            tone_matrices.append(page.evaluate("document.querySelector('#vp-time-tone feColorMatrix')?.getAttribute('values') ?? null"))
            raw = base64.b64decode(page.call("Page.captureScreenshot", format="png", captureBeyondViewport=False)["data"])
            (artifacts / f"frame-{index:02}.png").write_bytes(raw)
            with Image.open(io.BytesIO(raw)) as frame:
                rendered = frame.convert("RGB")
            # Keep source indices stable, but evaluate each palette while the live
            # SVG matrix still belongs to this frame, before advancing the clock.
            if original is None:
                palette = rendered.quantize(colors=256, method=Image.Quantize.MEDIANCUT)
                original = rendered.quantize(palette=palette, dither=Image.Dither.FLOYDSTEINBERG)
                colors = original.getpalette()
            mapped = original.copy()
            mapped.putpalette(page.evaluate(f"window.filterPalette({json.dumps(colors)},{json.dumps(filters[-1])})"))
            indexed.append(mapped)
            rms = ImageStat.Stat(ImageChops.difference(rendered, mapped.convert('RGB'))).rms
            errors.append((sum(value * value for value in rms) / 3) ** 0.5)
        if max(errors) > 8:
            raise ValueError(f"GIF palette does not match production rendering: maximum RMSE {max(errors):.2f}")
        target = OUTPUT / "time-perception.gif"
        indexed[0].save(target, save_all=True, append_images=indexed[1:], duration=FRAME_MS,
                        loop=0, optimize=False, disposal=1)
        sources = [OUTPUT / "source.png", PLAYER_PAGE, PLAYER, PLAYER_ENTRY, *HOSTS]
        record = dict(kind="generated-artwork-production-filter-simulation", size=[WIDTH, HEIGHT],
                      durationMs=len(minutes) * FRAME_MS, samples=len(minutes), config=config,
                      minutes=minutes, stages=stages, filters=filters, toneMatrices=tone_matrices,
                      encoding="stable source indices with per-frame browser-filtered 256-color palettes",
                      frameRmse=errors, browser=browser.call("Browser.getVersion")["product"],
                      sourceHashNormalization="LF for .html/.js/.cs; binary bytes unchanged",
                      sources={str(path.relative_to(ROOT)).replace('\\', '/'): source_hash(path) for path in sources},
                      output=dict(path=target.name, bytes=target.stat().st_size,
                                  sha256=hashlib.sha256(target.read_bytes()).hexdigest()))
        (OUTPUT / "index.json").write_text(json.dumps(record, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"Rendered {target.relative_to(ROOT)}: {WIDTH}x{HEIGHT}, {record['durationMs']} ms, {target.stat().st_size / 1024:.0f} KiB")
        print(f"Diagnostic frames: {artifacts.relative_to(ROOT)}")
    finally:
        if page:
            page.socket.close()
        if browser:
            try:
                browser.call("Browser.close")
            except (OSError, websocket.WebSocketException):
                pass
            browser.socket.close()
        try:
            process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(timeout=5)
        server.shutdown()
        server.server_close()


if __name__ == "__main__":
    main()
