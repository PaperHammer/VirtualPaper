// Dependency-free browser/host integration regression tests.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const root = path.resolve(__dirname, '../../src/VirtualPaper.PlayerWeb.Core/PLAYER_Web');
const presetIds = [1, 2, 3, 4, 5, 6, 7, 8, 9];

function browser(onPaint, random) {
    const frames = new Map(), listeners = new Map(), canvases = [];
    let nextFrame = 0;
    function events(target) {
        return {
            addEventListener(name, handler) { listeners.set(`${target}:${name}`, handler); },
            removeEventListener(name) { listeners.delete(`${target}:${name}`); },
        };
    }
    const calls = [], gradients = [], typedArrays = [];
    class TrackedFloat32Array extends Float32Array {
        constructor(...args) { super(...args); typedArrays.push(this); }
    }
    function finiteCoordinates(...values) {
        values.forEach(value => assert.ok(Number.isFinite(value), 'drawing coordinates must stay finite'));
    }
    function gradient(...coordinates) {
        finiteCoordinates(...coordinates);
        const stops = [];
        gradients.push(stops);
        return { addColorStop(offset, color) {
            assert.ok(Number.isFinite(offset) && offset >= 0 && offset <= 1);
            stops.push([offset, color]);
        } };
    }
    let alpha = 1;
    const context2d = {
        setTransform(...args) { this.transform = args; },
        clearRect() { calls.push('clear'); },
        createRadialGradient: gradient,
        createLinearGradient: gradient,
        createConicGradient: gradient,
        fillRect() {}, beginPath() {}, closePath() {}, save() {}, restore() {},
        translate: finiteCoordinates, rotate: finiteCoordinates, scale: finiteCoordinates,
        moveTo: finiteCoordinates, lineTo: finiteCoordinates, bezierCurveTo: finiteCoordinates, quadraticCurveTo: finiteCoordinates,
        arc(...args) {
            finiteCoordinates(...args.slice(0, 5));
            if (args.length > 5) assert.equal(typeof args[5], 'boolean', 'arc direction is a boolean');
            calls.push('arc');
            onPaint?.({ kind: 'arc', alpha, radius: args[2] });
        }, fill() {}, stroke() {
            calls.push('stroke'); onPaint?.({ kind: 'stroke', alpha, width: this.lineWidth, color: this.strokeStyle,
                composite: this.globalCompositeOperation });
        },
        drawImage(sprite, ...args) {
            finiteCoordinates(...args); calls.push('image');
            onPaint?.({ kind: 'image', alpha, width: args[2] });
        },
    };
    Object.defineProperty(context2d, 'globalAlpha', {
        set(value) {
            assert.ok(Number.isFinite(value) && value >= 0 && value <= 1, 'opacity must stay in range');
            alpha = value;
        },
    });
    const body = { children: [], appendChild(node) { this.children.push(node); } };
    const document = {
        ...events('document'), body, hidden: false,
        createElement(name) {
            assert.equal(name, 'canvas', 'do not replace source content');
            const canvas = {
                style: {}, setAttribute() {}, getContext: () => context2d,
                remove() { body.children = body.children.filter(node => node !== this); },
            };
            canvases.push(canvas);
            return canvas;
        },
        querySelector() { throw Error('overlay must not touch source DOM'); },
    };
    const window = { ...events('window'), innerWidth: 1920, innerHeight: 1080, devicePixelRatio: 1 };
    const sandbox = vm.createContext({ window, document, console, Float32Array: TrackedFloat32Array,
        Math: random ? Object.assign(Object.create(Math), { random }) : Math,
        requestAnimationFrame(handler) { frames.set(++nextFrame, handler); return nextFrame; },
        cancelAnimationFrame(id) { frames.delete(id); },
    });
    const html = fs.readFileSync(path.join(root, 'default.html'), 'utf8');
    const scripts = [...html.matchAll(/<script src="(js\/(?:effects\/[^\"]+|atmosphere)\.js)"><\/script>/g)];
    for (const [, script] of scripts) {
        vm.runInContext(fs.readFileSync(path.join(root, script), 'utf8'), sandbox);
    }
    return { window, document, body, frames, canvases, calls, gradients, typedArrays, context2d, listeners, sandbox,
        emit(target, name) { listeners.get(`${target}:${name}`)?.(); },
        tick(now) { const pending = [...frames.values()]; frames.clear(); pending.forEach(handler => handler(now)); },
    };
}

// Default intensity must leave a readable footprint after all opacity factors are multiplied.
// A fixed midpoint particle makes these checks independent of a lucky random scene.
for (const [preset, kind, minAlpha, minSize] of [
    [1, 'image', 0.3, 0], [2, 'arc', 0.45, 2], [3, 'arc', 0, 1.5],
    [4, 'stroke', 0, 3.5], [5, 'stroke', 0.4, 1.4], [7, 'image', 0.2, 0],
    [8, 'image', 0.22, 0], [9, 'image', 0.17, 0],
]) {
    const paints = [], scene = browser(paint => paints.push(paint), () => 0.5);
    scene.window.vpAtmosphere.setPreset(preset);
    paints.length = 0;
    scene.tick(0); scene.tick(34);
    const visible = paints.filter(paint => paint.kind === kind);
    assert.ok(visible.length > 0, `preset ${preset}: must actually draw`);
    assert.ok(visible.every(paint => paint.alpha >= minAlpha), `preset ${preset}: default opacity is too faint`);
    assert.ok(visible.every(paint => (paint.radius ?? paint.width) >= minSize), `preset ${preset}: footprint is too small`);
    scene.window.vpAtmosphere.dispose();
}

const b = browser(), api = b.window.vpAtmosphere;
assert.equal(b.canvases.length, 0);
assert.equal(b.frames.size, 0, 'default disabled costs no frames/canvas');
api.setIntensity(70);
api.setStyle(1);
api.setStyle(0);
assert.equal(b.canvases.length, 0);
api.setPreset(1);
assert.equal(b.body.children.length, 1);
assert.match(b.body.children[0].style.cssText, /pointer-events:none/);
assert.equal(b.frames.size, 1);
b.tick(0); b.tick(34);
assert.ok(b.calls.includes('image'));
const scheduledFrame = [...b.frames.keys()][0];
api.setIntensity(70);
api.setPaused(false);
assert.equal([...b.frames.keys()][0], scheduledFrame, 'unchanged settings must not restart playback');
api.setPaused(true);
api.setStyle(1);
assert.equal(b.frames.size, 0, 'changing style preserves host pause');
api.setStyle(0);
assert.equal(b.frames.size, 0);
b.document.hidden = true; b.emit('document', 'visibilitychange');
b.document.hidden = false; b.emit('document', 'visibilitychange');
assert.equal(b.frames.size, 0, 'visibility cannot override host pause');
api.setPaused(false);
assert.equal(b.frames.size, 1);
b.document.hidden = true; b.emit('document', 'visibilitychange');
assert.equal(b.frames.size, 0);
api.setPaused(false);
assert.equal(b.frames.size, 0, 'host resume cannot override hidden document');
b.document.hidden = false; b.emit('document', 'visibilitychange');
b.tick(100000);
const previous = b.calls.length;
b.tick(100010);
assert.equal(b.calls.length, previous, 'throttle drawing to 30fps and reset time on resume');
b.window.innerWidth = 2560; b.window.innerHeight = 1440; b.window.devicePixelRatio = 2;
b.emit('window', 'resize');
assert.equal(b.body.children[0].width, 2560);
assert.equal(b.body.children[0].height, 1440);
assert.equal(b.context2d.transform[0], 1, 'bound high-DPI backing buffer');
api.setIntensity(0);
assert.equal(b.frames.size, 0);
assert.equal(b.body.children.length, 0, 'zero intensity releases canvas');
api.setIntensity(100);
// The wire feature envelope is smoothed once; repeated snapshots do not repeat one onset.
{
    const scene = browser(), controls = scene.window.vpAtmosphere, values = [];
    const effect = scene.window.vpAtmosphereEffects.presets[7], original = effect.draw;
    effect.draw = (ctx, particles, view, sprite) => { values.push({ ...view.audio, spectrum: Array.from(view.audio.spectrum) }); original(ctx, particles, view, sprite); };
    controls.setPreset(7); controls.setAudioReactive(true);
    scene.tick(0); scene.tick(34);
    let now = 34;
    const step = count => { for (let i = 0; i < count; i++) scene.tick(now += 34); };
    const features = { isAvailable: true, bass: .8, mid: .2, treble: .6, onset: 1, onsetSequence: 1 };
    controls.setAudioLevels(.5, .2, features); step(8);
    assert.equal(values.filter(v => v.trigger).length, 1);
    assert.ok(values.at(-1).bass > values.at(-1).mid, 'frequency bands remain independent');
    controls.setAudioLevels(.5, .2, features); step(8);
    assert.equal(values.filter(v => v.trigger).length, 1, 'same onset ID cannot retrigger on each snapshot');
    controls.setAudioLevels(.5, .2, { ...features, onsetSequence: 7 }); step(1);
    assert.equal(values.filter(v => v.trigger).length, 2, 'coalesced events produce one recent response, not a catch-up burst');
    controls.setPaused(true);
    controls.setAudioLevels(.5, .2, { ...features, onsetSequence: 8 });
    controls.setPaused(false); step(2);
    assert.equal(values.filter(v => v.trigger).length, 2, 'paused events must not replay on resume');
    controls.setAudioLevels(.5, .2, { ...features, onsetSequence: 4294967295 }); step(1);
    controls.setAudioLevels(.5, .2, { ...features, onsetSequence: 0 }); step(1);
    assert.equal(values.filter(v => v.trigger).length, 4, 'counter wrap is a new event, not an ordering comparison');
    controls.setAudioLevels(0, 0); step(180);
    assert.deepEqual(values.at(-1), { level: 0, bass: 0, mid: 0, treble: 0, pulse: 0, trigger: false, sequence: 4, spectrum: Array(32).fill(0) });
    controls.dispose();
}

// Assert actual paint/movement differences rather than merely checking the supplied feature values.
function paintResponse(id, audio) {
    const paints = [], origins = [], rotations = [], scene = browser(p => paints.push(p), () => .5);
    const effect = scene.window.vpAtmosphereEffects.presets[id];
    const particles = effect.createParticles(70, 0), sprite = effect.createSprite?.(0);
    paints.length = 0;
    scene.context2d.translate = (x, y) => origins.push([x, y]);
    scene.context2d.rotate = value => rotations.push(value);
    const view = { dt: .034, elapsed: 1, width: 1920, height: 1080, scale: 1, opacity: .8, style: 0, audio };
    effect.draw(scene.context2d, particles, view, sprite);
    return { paints, origins, rotations, particles, scene, effect, sprite, view };
}
const activeAudio = { level: .7, bass: .8, mid: .6, treble: .9, pulse: .9, trigger: true, sequence: 2 };
for (const id of presetIds) {
    const quiet = paintResponse(id, undefined), live = paintResponse(id, activeAudio);
    if ([1, 3, 5, 7, 8, 9].includes(id)) assert.notDeepEqual(live.paints, quiet.paints, `preset ${id}: audio must change visible drawing`);
    if ([2, 6].includes(id)) {
        assert.notEqual(live.particles[0].x, quiet.particles[0].x, 'weather responds through horizontal wind');
        assert.equal(live.particles[0].y, quiet.particles[0].y, 'weather keeps its natural falling speed');
    }
    if (id === 7) assert.ok(live.paints.some(p => p.kind === 'stroke'), 'bokeh accents produce an expanding ring');
    if (id === 4) {
        const running = value => value.particles.filter(p => p.age >= 0).length;
        assert.equal(running(live), running(quiet) + 1, 'one waiting meteor starts on a strong onset');
        const count = live.particles.length;
        live.effect.draw(live.scene.context2d, live.particles, { ...live.view, elapsed: 1.1 }, live.sprite);
        assert.equal(live.particles.length, count, 'meteor trigger uses the existing fixed slots');
        assert.equal(running(live), running(quiet) + 1, 'meteor cooldown prevents a burst of repeated spawns');
    }
    quiet.scene.window.vpAtmosphere.dispose(); live.scene.window.vpAtmosphere.dispose();
}

for (const preset of presetIds) {
  for (const style of [0, 1]) {
    api.setStyle(style);
    api.setPreset(preset);
    b.calls.length = 0;
    b.tick(0); b.tick(34); b.tick(100);
    const drawing = preset === 2 && style === 0 ? 'arc' : [4, 5].includes(preset) ? 'stroke' : 'image';
    assert.ok(b.calls.includes(drawing), `preset ${preset}, style ${style} must draw`);
    assert.equal(b.body.children.length, 1, 'switching presets replaces, never stacks canvases');
    assert.equal(b.frames.size, 1);
    assert.ok(b.calls.length < 1200, 'particle count and soft sprite passes are bounded');
  }
}
api.setPreset(999);
assert.equal(b.body.children.length, 0);
api.setPreset(1);
b.calls.length = 0;
for (let i = 0; i < 60; i++) b.tick(i * 1000 / 60);
assert.ok(b.calls.filter(call => call === 'clear').length <= 30, '60Hz callbacks must not exceed 30 draws/sec');
api.setPreset(2); b.emit('window', 'pagehide');
assert.equal(b.frames.size, 0);
assert.equal(b.body.children.length, 0);
assert.equal(b.listeners.size, 0);
api.setPreset(1); api.setIntensity(60); api.setPaused(false);
api.setStyle(1);
assert.equal(b.frames.size, 0, 'disposed page cannot restart');

// Run through respawns and wind changes in landscape and portrait viewports.
const longRun = browser();
longRun.window.vpAtmosphere.setIntensity(100);
for (const [width, height] of [[1920, 1080], [704, 960]]) {
    Object.assign(longRun.window, { innerWidth: width, innerHeight: height });
    longRun.emit('window', 'resize');
    for (const preset of presetIds) {
      for (const style of [0, 1]) {
        longRun.window.vpAtmosphere.setStyle(style);
        longRun.window.vpAtmosphere.setPreset(preset);
        for (let step = 0; step < 480; step++) {
            longRun.tick(step * 100);
            longRun.calls.length = 0;
        }
      }
    }
}
longRun.window.vpAtmosphere.dispose();

// Exercise the actual numeric property dispatcher and default playback hooks.
const host = browser();
vm.runInContext(fs.readFileSync(path.join(root, 'js/base.js'), 'utf8'), host.sandbox);
vm.runInContext(fs.readFileSync(path.join(root, 'js/default/run.js'), 'utf8'), host.sandbox);
vm.runInContext("propertyListener('Atmosphere', '2'); propertyListener('AtmosphereIntensity', '75'); propertyListener('AtmosphereStyle', '1');", host.sandbox);
host.document.getElementById = () => null;
vm.runInContext('playbackChanged(true)', host.sandbox);
assert.equal(host.frames.size, 0, 'non-video wallpapers pause overlay too');
vm.runInContext('play()', host.sandbox);
assert.equal(host.frames.size, 1);
for (const html of ['default.html', '3d_depth_map.html']) {
    const source = fs.readFileSync(path.join(root, html), 'utf8');
    const scripts = [...source.matchAll(/<script src="(js\/(?:effects\/[^\"]+|atmosphere)\.js)"><\/script>/g)]
        .map(match => match[1]);
    assert.deepEqual(scripts, ['js/effects/common.js', 'js/effects/stardust.js', 'js/effects/snow.js',
        'js/effects/fireflies.js', 'js/effects/meteor.js', 'js/effects/rain.js', 'js/effects/petals.js',
        'js/effects/bokeh.js', 'js/effects/fog.js', 'js/effects/light-shafts.js', 'js/effects/spectrum-premium.js', 'js/effects/spectrum.js', 'js/atmosphere.js'], `${html}: load helpers and effects before the player`);
}

// Broad atmosphere layers cache their gradients and sprites; frame count must not grow GPU/canvas resources.
for (const preset of [8, 9]) {
    let previousColors;
    for (const style of [0, 1]) {
        const scene = browser(), controls = scene.window.vpAtmosphere;
        controls.setStyle(style); controls.setPreset(preset); controls.setIntensity(100);
        const colors = JSON.stringify(scene.gradients);
        if (previousColors) assert.notEqual(colors, previousColors, 'the two styles must have distinct palettes');
        previousColors = colors;
        const canvasCount = scene.canvases.length, gradientCount = scene.gradients.length;
        for (let frame = 0; frame < 100; frame++) scene.tick(frame * 40);
        assert.equal(scene.canvases.length, canvasCount, 'drawing must reuse its cached sprite');
        assert.equal(scene.gradients.length, gradientCount, 'drawing must not build gradients per frame');
        const effect = scene.window.vpAtmosphereEffects.presets[preset];
        for (const intensity of [1, 50, 100])
            assert.ok(effect.createParticles(intensity, style).length <= 8, 'large translucent layers must stay bounded');
        controls.setPaused(true);
        assert.equal(scene.frames.size, 0);
        controls.setStyle(1 - style);
        assert.equal(scene.frames.size, 0, 'new effect styles cannot override host pause');
        controls.setPaused(false);
        controls.setIntensity(0);
        assert.equal(scene.body.children.length, 0); assert.equal(scene.frames.size, 0);
        controls.setIntensity(100);
        scene.emit('window', 'pagehide');
        assert.equal(scene.body.children.length, 0); assert.equal(scene.frames.size, 0); assert.equal(scene.listeners.size, 0);
    }
}
// Light shafts fan out from one offscreen source instead of separate parallel strips.
for (const style of [0, 1]) {
    const scene = browser(null, () => .5), origins = [], angles = [];
    scene.context2d.translate = (...values) => origins.push(values);
    scene.context2d.rotate = angle => angles.push(angle);
    const effect = scene.window.vpAtmosphereEffects.presets[9];
    const layers = effect.createParticles(100, style), sprite = effect.createSprite(style);
    const gradientCount = scene.gradients.length;
    effect.draw(scene.context2d, layers, { elapsed: 8, width: 1920, height: 1080, opacity: .8, audioPulse: 1 }, sprite);
    assert.ok(origins.length > 1);
    assert.ok(origins.every(([x, y]) => x === origins[0][0] && y === origins[0][1] && y < 0), 'rays share a source outside the wallpaper');
    assert.equal(new Set(angles).size, layers.length, 'rays diverge rather than remain parallel');
    assert.equal(scene.gradients.length, gradientCount, 'ray animation reuses its soft texture');
    scene.window.vpAtmosphere.dispose();
}
// Audio modulates live drawing only: it must not rebuild particles, sprites or saved intensity.
{
    const scene = browser(null, () => 0.5), audio = scene.window.vpAtmosphere;
    const reference = browser(null, () => 0.5), referenceEffect = reference.window.vpAtmosphereEffects.presets[1];
    const referenceDraw = referenceEffect.draw;
    let referenceDt = 0;
    referenceEffect.draw = (ctx, particles, view, sprite) => {
        referenceDt = view.dt; referenceDraw(ctx, particles, view, sprite);
    };
    reference.window.vpAtmosphere.setPreset(1); reference.tick(0); reference.tick(34);
    const draws = [], effect = scene.window.vpAtmosphereEffects.presets[1];
    const originalDraw = effect.draw;
    effect.draw = (ctx, particles, options, sprite) => {
        draws.push({ ...options, particles, audio: { ...options.audio } });
        originalDraw(ctx, particles, options, sprite);
    };
    vm.runInContext(fs.readFileSync(path.join(root, 'js/base.js'), 'utf8'), scene.sandbox);
    audio.setAudioReactive(true); audio.setAudioLevels(1, 1);
    assert.equal(scene.frames.size, 0, 'audio alone cannot start an atmosphere or allocate a canvas');
    assert.equal(scene.canvases.length, 0);
    audio.setAudioReactive(false); audio.setPreset(1);
    let now = 0;
    function advance(count = 1) { for (let i = 0; i < count; i++) { scene.tick(now += 34); reference.tick(now); } }
    scene.tick(0); advance();
    const baseline = draws.at(-1), canvasCount = scene.canvases.length, gradientCount = scene.gradients.length;
    assert.equal(baseline.scale, 1, 'music reaction is opt-in even when audio is available');
    vm.runInContext("propertyListener('AtmosphereMusicReactive', 'true'); systemAudioChanged(1, 0.5);", scene.sandbox);
    advance();
    const attack = draws.at(-1).audio.pulse;
    advance(2);
    const loud = draws.at(-1);
    assert.ok(attack > baseline.audio.pulse && attack < loud.audio.pulse, 'attack rises smoothly rather than jumping');
    assert.equal(loud.opacity, baseline.opacity, 'effect-specific responses keep the saved global opacity');
    assert.equal(loud.dt, referenceDt, 'audio must preserve the original movement speed');
    assert.equal(loud.scale, baseline.scale, 'size changes belong to individual effects');
    advance(180);
    const sustained = draws.at(-1);
    assert.ok(sustained.audio.pulse < loud.audio.pulse, 'steady audio settles instead of holding the initial accent');
    audio.setAudioLevels(.2, .05); advance(90);
    const quiet = draws.at(-1);
    audio.setAudioLevels(.9, .4); advance(3);
    assert.ok(draws.at(-1).audio.pulse > quiet.audio.pulse + .15, 'legacy volume-only packets still provide an accent fallback');
    for (let i = 0; i < 1000; i++) audio.setAudioLevels(i / 1000, i / 2000);
    advance();
    assert.equal(draws.at(-1).particles, baseline.particles, 'audio must reuse the existing particle array');
    assert.equal(scene.canvases.length, canvasCount);
    assert.equal(scene.gradients.length, gradientCount);
    audio.setAudioLevels(0, 0); advance();
    assert.ok(draws.at(-1).audio.pulse > baseline.audio.pulse, 'silence releases smoothly');
    advance(150);
    assert.equal(draws.at(-1).audio.pulse, baseline.audio.pulse);
    assert.equal(draws.at(-1).opacity, baseline.opacity, 'silence returns to the saved base intensity');
    vm.runInContext("propertyListener('AtmosphereMusicReactive', false); systemAudioChanged(1, 1);", scene.sandbox);
    advance(90);
    assert.equal(draws.at(-1).scale, baseline.scale, 'wallpaper toggle suppresses available audio');
    audio.setAudioReactive(true); audio.setAudioLevels(NaN, Infinity);
    advance();
    assert.equal(draws.at(-1).scale, baseline.scale, 'invalid packets are treated as silence');
    audio.dispose(); audio.setAudioLevels(1, 1); audio.setAudioReactive(true);
    assert.equal(scene.frames.size, 0); assert.equal(scene.body.children.length, 0);
    reference.window.vpAtmosphere.dispose();
}
for (const preset of presetIds) {
    const scene = browser(), audio = scene.window.vpAtmosphere;
    audio.setPreset(preset); audio.setIntensity(100);
    audio.setAudioReactive(true); audio.setAudioLevels(10, 10);
    for (let i = 0; i < 90; i++) scene.tick(i * 34);
    audio.setPaused(true); audio.setAudioLevels(0, 0);
    assert.equal(scene.frames.size, 0, 'audio updates cannot resume paused playback');
    audio.dispose();
}
// Spectrum requires actual detailed bands, and reuses one smoothing buffer for both layouts.
{
    const scene = browser(), controls = scene.window.vpAtmosphere, lines = [], buffers = new Set();
    const effect = scene.window.vpAtmosphereEffects.spectrum, original = effect.draw;
    let start, now = 0;
    scene.context2d.moveTo = (x, y) => { start = [x, y]; };
    scene.context2d.lineTo = (x, y) => lines.push([...start, x, y, scene.context2d.strokeStyle]);
    effect.draw = (ctx, particles, view, sprite) => { buffers.add(view.audio.spectrum); original(ctx, particles, view, sprite); };
    const step = count => { for (let i = 0; i < count; i++) scene.tick(now += 34); };
    const packet = bands => ({ isAvailable: true, spectrum: bands });
    scene.tick(0);
    controls.setAudioLevels(.5, .2, packet(Array(32).fill(.5))); step(10);
    assert.equal(lines.length, 0, 'available audio cannot bypass the per-wallpaper opt-in');
    controls.setSpectrumEnabled(true);
    const single = Array(32).fill(0); single[12] = .6;
    controls.setAudioLevels(.5, .2, packet(single)); step(5);
    lines.length = 0; step(1);
    assert.equal(lines.length, 32, 'quiet high bands retain their frequency positions while audio is active');
    assert.equal(lines.filter(line => line[1] - line[3] > 4).length, 1, 'only the actual frequency grows beyond the baseline ticks');
    assert.ok(lines[12][1] - lines[12][3] > 4, 'the energized bar stays at its own frequency');
    assert.equal(lines[0][0], lines[0][2], 'linear bars extend vertically');
    assert.ok(lines[0][1] > lines[0][3]);
    controls.setPaused(true); scene.calls.length = 0;
    controls.setAudioLevels(0, 0);
    assert.ok(scene.calls.includes('clear'), 'revoking audio clears a paused spectrum without waiting for another frame');
    assert.equal(scene.frames.size, 0, 'clearing revoked audio must not resume playback');
    controls.setPaused(false); lines.length = 0; step(2);
    assert.equal(lines.length, 0, 'resume cannot reveal the old revoked spectrum');
    vm.runInContext(fs.readFileSync(path.join(root, 'js/base.js'), 'utf8'), scene.sandbox);
    controls.setAudioLevels(.5, .2, packet(Array(32).fill(.7)));
    const palette = new Set();
    for (const [width, height] of [[1920, 1080], [704, 960]]) {
        Object.assign(scene.window, { innerWidth: width, innerHeight: height }); scene.emit('window', 'resize');
        for (const style of [0, 4]) for (const position of [0, 1, 2]) for (const size of [20, 60, 100]) {
            controls.setSpectrumOption('SpectrumStyle', style);
            controls.setSpectrumOption('SpectrumPosition', position); controls.setSpectrumOption('SpectrumSize', size);
            controls.setSpectrumOption('SpectrumColor', position); controls.setSpectrumOption('SpectrumSensitivity', 200);
            lines.length = 0; step(2);
            assert.ok(lines.length >= 32);
            for (const [x1, y1, x2, y2, color] of lines) {
                assert.ok([x1, x2].every(x => Number.isFinite(x) && x >= 0 && x <= width), 'bars fit the viewport width');
                assert.ok([y1, y2].every(y => Number.isFinite(y) && y >= 0 && y <= height), 'bars fit all vertical positions');
                palette.add(color);
            }
        }
    }
    const canvasCount = scene.canvases.length;
    vm.runInContext("propertyListener('SpectrumColor', '3'); propertyListener('SpectrumSensitivity', '0');", scene.sandbox);
    lines.length = 0; step(2); assert.equal(lines.length, 0, 'zero sensitivity hides the spectrum');
    controls.setSpectrumOption('SpectrumSensitivity', 100); lines.length = 0; step(2);
    palette.add(lines.at(-1)[4]);
    for (const color of [4, 5, 6]) {
        controls.setSpectrumOption('SpectrumColor', color); lines.length = 0; step(2);
        assert.equal(new Set(lines.map(line => line[4])).size, 1, 'solid palettes use one color');
        palette.add(lines.at(-1)[4]);
    }
    assert.equal(palette.size, 7, 'original and added solid palettes remain distinct');
    controls.setSpectrumOption('SpectrumColor', 7);
    for (const style of [0, 4]) {
        controls.setSpectrumOption('SpectrumStyle', style); lines.length = 0; step(2);
        assert.equal(new Set(lines.map(line => line[4])).size, 32, 'rainbow colors follow individual frequency bands in both layouts');
    }
    const recoloredCanvasCount = scene.canvases.length;
    controls.setAudioLevels(.5, .2, packet([1, 2, 3])); step(150);
    lines.length = 0; step(2); assert.equal(lines.length, 0, 'partial/legacy bands clear instead of synthesizing a spectrum');
    controls.setAudioLevels(.5, .2, packet(Array(32).fill(NaN))); step(2);
    assert.equal(lines.length, 0, 'invalid values cannot produce invalid drawing coordinates');
    controls.setAudioLevels(.5, .2, packet(Array(32).fill(.8))); step(5);
    controls.setSpectrumEnabled(false); step(150); lines.length = 0; step(2);
    assert.equal(lines.length, 0, 'switch off returns the overlay to zero');
    assert.equal(recoloredCanvasCount, canvasCount, 'spectrum layout and color changes reuse the canvas');
    assert.equal(scene.canvases.length, recoloredCanvasCount, 'settings and packet updates must not rebuild canvases');
    assert.equal(buffers.size, 1, 'drawing reuses the same fixed spectrum buffer');
    controls.dispose(); assert.equal(scene.frames.size, 0); assert.equal(scene.listeners.size, 0);
}
// Weak high bands remain visible without a frequency-specific gain or a false idle signal.
{
    const widths = [], scene = browser(paint => { if (paint.kind === 'stroke') widths.push(paint.width); });
    const effect = scene.window.vpAtmosphereEffects.spectrum, lengths = [];
    let start;
    scene.context2d.moveTo = (x, y) => { start = [x, y]; };
    scene.context2d.lineTo = (x, y) => lengths.push(Math.hypot(x - start[0], y - start[1]));
    const settings = { position: 1, size: 60, color: 0, sensitivity: 100, style: 0, intensity: 50 };
    const bands = new Float32Array(32);
    const paint = () => effect.draw(scene.context2d, null, { width: 1920, height: 1080, audio: { spectrum: bands }, spectrumSettings: settings });
    for (const style of [0, 4]) {
        settings.style = style;
        widths.length = 0;
        const amplitude = 1080 * .24 * .6;
        for (const color of [0, 1, 4, 5, 7]) {
            settings.color = color;
            const responses = [];
            for (const band of [3, 18, 29]) {
                bands.fill(0); bands[band] = .01; lengths.length = 0; paint();
                assert.equal(lengths.length, 32, 'all frequency positions remain visible');
                assert.equal(lengths.filter(length => length > 4).length, 1, 'baseline ticks do not invent high-frequency energy');
                responses.push(lengths[band] / amplitude);
            }
            responses.forEach(value => assert.ok(value > .44 && value < .45, 'a -40 dB band has a visible but bounded response'));
            assert.ok(Math.max(...responses) - Math.min(...responses) < 1e-6, 'equal input levels respond equally at any position/color');
        }
        bands.fill(0); bands[29] = .1; lengths.length = 0; paint();
        assert.ok(lengths[29] / amplitude > .72 && lengths[29] / amplitude < .73, 'stronger bands must remain visibly stronger');
        settings.sensitivity = 50; lengths.length = 0; paint();
        assert.ok(lengths[29] / amplitude < .65, 'lower sensitivity still reduces the response');
        settings.sensitivity = 100; bands.fill(0); bands[29] = .0005; lengths.length = 0; paint();
        assert.ok(lengths[29] / amplitude > .08 && lengths[29] / amplitude < .09, 'very weak high bands retain a small visible response');
        bands.fill(.0002); lengths.length = 0; paint();
        assert.equal(lengths.length, 0, 'sub-threshold noise must not fabricate a spectrum');
        bands.fill(0); lengths.length = 0; paint(); assert.equal(lengths.length, 0);
        const maxWidth = style === 0 ? 5 : 12;
        assert.ok(widths.length > 0 && widths.every(value => value >= 1 && value <= maxWidth), 'bar widths are bounded for the selected variant');
        assert.ok(widths[0] > (style === 0 ? 4 : 10), 'medium and thin bars remain visibly distinct');
    }
}
// Continuous line/ring curves retain real bands, bounded geometry and the shared lifecycle.
{
    const paints = [], scene = browser(paint => paints.push(paint)), controls = scene.window.vpAtmosphere, points = [], styles = new Set();
    const original = scene.window.vpAtmosphereEffects.spectrum.draw;
    scene.window.vpAtmosphereEffects.spectrum.draw = (ctx, particles, view) => { styles.add(view.spectrumSettings.style); original(ctx, particles, view); };
    scene.context2d.bezierCurveTo = (...values) => points.push(values);
    scene.context2d.quadraticCurveTo = (...values) => points.push(values);
    let now = 0;
    const step = count => { for (let i = 0; i < count; i++) scene.tick(now += 34); };
    const bands = Array.from({ length: 32 }, (_, index) => index % 4 === 0 ? .3 : .008);
    controls.setSpectrumEnabled(true); scene.tick(0);
    scene.context2d.canvas = scene.body.children[0];
    controls.setAudioLevels(.5, .2, { isAvailable: true, spectrum: bands });
    for (const [width, height] of [[1920, 1080], [704, 960], [320, 240]]) {
        Object.assign(scene.window, { innerWidth: width, innerHeight: height }); scene.emit('window', 'resize');
        for (const style of [1, 2, 3]) for (const position of [0, 1, 2]) for (const size of [20, 100]) {
            controls.setSpectrumOption('SpectrumStyle', style); controls.setSpectrumOption('SpectrumPosition', position);
            controls.setSpectrumOption('SpectrumSize', size); controls.setSpectrumOption('SpectrumColor', 7);
            points.length = 0; step(3);
            assert.ok(points.length > 0, 'each curve style draws a continuous contour');
            for (const values of points) values.forEach((value, index) =>
                assert.ok(Number.isFinite(value) && value >= 0 && value <= (index % 2 === 0 ? width : height), 'curve controls stay inside the viewport'));
        }
    }
    assert.ok(paints.some(paint => paint.kind === 'stroke' && paint.width >= 8 && paint.alpha < .2), 'curves have a restrained color halo');
    assert.ok(paints.some(paint => paint.kind === 'stroke' && paint.width < 1 && paint.color === '#f4fbff'), 'a fine bright core defines the neon contour');
    assert.ok(styles.has(1) && styles.has(2) && styles.has(3), 'configuration dispatch preserves all three curve styles');
    const beforeDpiChange = scene.gradients.length;
    scene.window.devicePixelRatio = 1.5; scene.emit('window', 'resize'); step(2);
    assert.equal(scene.gradients.length, beforeDpiChange + 1, 'DPI-only changes must refresh gradient coordinates');
    const gradients = scene.gradients.length;
    const stops = scene.gradients.at(-1);
    assert.equal(stops[0][1], stops.at(-1)[1], 'circular rainbow has no color seam');
    step(100); assert.equal(scene.gradients.length, gradients, 'unchanged geometry reuses its gradient');
    assert.equal(scene.canvases.length, 1); assert.equal(scene.frames.size, 1, 'new styles do not create an extra frame loop');
    for (const style of [1, 2, 3]) {
        controls.setSpectrumOption('SpectrumStyle', style); controls.setSpectrumOption('SpectrumSensitivity', 0);
        points.length = 0; step(3); assert.equal(points.length, 0, 'zero sensitivity hides curves too');
        controls.setSpectrumOption('SpectrumSensitivity', 100); controls.setSpectrumOption('SpectrumColor', 5);
        step(3); assert.ok(points.length > 0, 'solid palettes also render continuous curves');
        controls.setPaused(true); points.length = 0; controls.setAudioLevels(0, 0);
        assert.equal(points.length, 0, 'revocation cannot leave an idle curve while paused');
        assert.equal(scene.frames.size, 0);
        controls.setPaused(false); step(3); assert.equal(points.length, 0, 'resuming cannot resurrect revoked bands');
        controls.setAudioLevels(.5, .2, { isAvailable: true, spectrum: bands }); step(3);
    }
    controls.setAudioLevels(0, 0); step(150); points.length = 0; step(2);
    assert.equal(points.length, 0, 'silence hides the baseline as well as the peaks');
    controls.dispose(); assert.equal(scene.frames.size, 0); assert.equal(scene.listeners.size, 0);
}
// Peak-preserving curves do not average away an isolated band, and decoration has a fixed cost.
{
    const paints = [], scene = browser(paint => paints.push(paint)), endpoints = [];
    const effect = scene.window.vpAtmosphereEffects.spectrum;
    scene.context2d.bezierCurveTo = (...values) => endpoints.push(values.slice(-2));
    const bands = Array(32).fill(0); bands[12] = .1;
    effect.draw(scene.context2d, null, { width: 1920, height: 1080, audio: { spectrum: bands },
        spectrumSettings: { position: 1, size: 60, color: 7, sensitivity: 100, style: 2, intensity: 50 } });
    const peakY = 1080 * .57 - 1080 * .28 * .6 * (52 / 72);
    assert.ok(endpoints.some(([, y]) => Math.abs(y - peakY) < .01), 'the main path passes through the actual peak instead of its neighbor midpoint');
    assert.ok(paints.some(paint => paint.kind === 'arc'), 'actual local peaks receive a small highlight');
    paints.length = 0;
    const edges = Array(32).fill(0); edges[0] = .1; edges[31] = .2;
    effect.draw(scene.context2d, null, { width: 1920, height: 1080, audio: { spectrum: edges },
        spectrumSettings: { position: 1, size: 60, color: 7, sensitivity: 100, style: 2, intensity: 50 } });
    assert.equal(paints.filter(paint => paint.kind === 'arc').length, 2, 'linear endpoints are independent peaks, not adjacent frequencies');
    for (const style of [2, 3]) {
        paints.length = 0;
        effect.draw(scene.context2d, null, { width: 1920, height: 1080, audio: { spectrum: Array(32).fill(.1) },
            spectrumSettings: { position: 1, size: 60, color: 7, sensitivity: 100, style, intensity: 50 } });
        assert.ok(paints.filter(paint => paint.kind === 'stroke').length <= 40, 'decoration remains bounded by the fixed 32 bands');
    }
}
// Smooth and angular rings are separate styles; the enhanced wave remains the only linear curve.
{
    const scene = browser(), effect = scene.window.vpAtmosphereEffects.spectrum;
    let smoothSegments = 0, angularSegments = 0;
    scene.context2d.quadraticCurveTo = () => smoothSegments++;
    scene.context2d.bezierCurveTo = () => angularSegments++;
    for (const style of [1, 2, 3]) {
        smoothSegments = angularSegments = 0;
        effect.draw(scene.context2d, null, { width: 1920, height: 1080, audio: { spectrum: Array(32).fill(.1) },
            spectrumSettings: { position: 1, size: 60, color: 7, sensitivity: 100, style, intensity: 50 } });
        assert.equal(smoothSegments > 0, style === 1, 'only the smooth ring averages the contour');
        assert.equal(angularSegments > 0, style !== 1, 'wave and angular ring retain peak-preserving contours');
    }
}
// Premium styles consume real bands, stay bounded and reuse their buffers/paints.
for (const style of [5, 6, 7]) {
    const scene = browser(), controls = scene.window.vpAtmosphere, positions = [];
    const initialArrays = scene.typedArrays.length;
    let now = 0, capture = true;
    const point = (x, y) => { assert.ok(Number.isFinite(x) && Number.isFinite(y)); if (capture) positions.push(x, y); };
    scene.context2d.moveTo = point; scene.context2d.lineTo = point;
    const packet = { isAvailable: true, bass: .8, mid: .7, treble: .6, onset: .8, onsetSequence: 1,
        spectrum: Array.from({ length: 32 }, (_, i) => .01 + (i % 5) * .08) };
    const step = count => { for (let i = 0; i < count; i++) scene.tick(now += 34); };
    controls.setSpectrumOption('SpectrumStyle', style); controls.setSpectrumEnabled(true); scene.tick(0);
    controls.setAudioLevels(.6, .3, packet);
    scene.context2d.canvas = scene.body.children[0];
    for (const [width, height] of [[1920, 1080], [704, 960], [320, 240]]) {
        Object.assign(scene.window, { innerWidth: width, innerHeight: height }); scene.emit('window', 'resize');
        for (const position of [0, 1, 2]) for (const size of [20, 100]) for (const color of [0, 5, 7]) {
            controls.setSpectrumOption('SpectrumPosition', position); controls.setSpectrumOption('SpectrumSize', size);
            controls.setSpectrumOption('SpectrumColor', color); positions.length = 0; step(3);
            assert.ok(positions.length > 0, `style ${style} must draw from the input bands`);
            positions.forEach((value, i) => assert.ok(value >= 0 && value <= (i % 2 ? height : width), `style ${style} fits each size/position`));
        }
    }
    capture = false;
    const allocations = scene.typedArrays.length, gradientCount = scene.gradients.length;
    step(300);
    assert.equal(scene.typedArrays.length, allocations, `style ${style} reuses fixed geometry/history buffers`);
    assert.equal(scene.gradients.length, gradientCount, `style ${style} does not allocate a gradient each frame`);
    assert.equal(scene.body.children.length, 1); assert.equal(scene.frames.size, 1);
    const geometry = scene.typedArrays.slice(initialArrays).filter(array => array.length > 32);
    controls.setPaused(true); controls.setAudioLevels(0, 0);
    geometry.forEach(array => assert.ok(array.every(value => value === 0), 'revocation zeroes retained feature and geometry buffers'));
    assert.equal(scene.frames.size, 0, 'revocation must not resume the shared loop');
    controls.setPaused(false); positions.length = 0; capture = true; step(3);
    assert.equal(positions.length, 0, 'old premium content cannot reappear after revocation');
    controls.dispose(); assert.equal(scene.frames.size, 0); assert.equal(scene.listeners.size, 0);
}
// Position choices separate the complete effect while retaining its size and keeping the orbit in frame.
for (const style of [0, 1, 2, 3, 4, 5, 6, 7]) {
    const scene = browser(), effect = scene.window.vpAtmosphereEffects.spectrum, ys = [];
    scene.context2d.moveTo = scene.context2d.lineTo = (_x, y) => ys.push(y);
    scene.context2d.arc = (_x, y) => ys.push(y);
    const view = { width: 1920, height: 1080, dt: 0,
        audio: { spectrum: Float32Array.from({ length: 32 }, (_, i) => .005 + (i % 7) * .02) },
        spectrumSettings: { position: 1, size: 100, color: 0, sensitivity: 100, style, intensity: 50 } };
    if (style === 7) {
        view.dt = .1;
        for (let i = 0; i < 20; i++) effect.draw(scene.context2d, null, view);
        view.dt = 0;
    }
    for (const size of [60, 100]) {
        view.spectrumSettings.size = size;
        const bounds = [];
        for (const position of [2, 1, 0]) {
            view.spectrumSettings.position = position; ys.length = 0;
            effect.draw(scene.context2d, null, view);
            bounds.push([Math.min(...ys), Math.max(...ys)]);
        }
        const centers = bounds.map(([top, bottom]) => (top + bottom) / 2);
        assert.ok(centers[1] - centers[0] > view.height * .1 && centers[2] - centers[1] > view.height * .1,
            `style ${style}: top/center/bottom remain distinct even at maximum size`);
        const heights = bounds.map(([top, bottom]) => bottom - top);
        assert.ok(Math.max(...heights) - Math.min(...heights) < .01,
            `style ${style}: moving the effect must not compress its frequency amplitude`);
    }
}
// Paused layout changes translate the same data; returning to center cannot accumulate screen offsets or history.
for (const style of [5, 6, 7]) {
    const scene = browser(), effect = scene.window.vpAtmosphereEffects.spectrum, points = [];
    scene.context2d.moveTo = scene.context2d.lineTo = (x, y) => points.push(x, y);
    const view = { width: 704, height: 960, dt: .1,
        audio: { spectrum: Float32Array.from({ length: 32 }, (_, i) => .005 + (i % 7) * .02) },
        spectrumSettings: { position: 1, size: 100, color: 7, sensitivity: 100, style, intensity: 50 } };
    for (let i = 0; i < 20; i++) effect.draw(scene.context2d, null, view);
    view.dt = 0; points.length = 0; effect.draw(scene.context2d, null, view);
    const centered = points.slice(), allocations = scene.typedArrays.length;
    const history = scene.typedArrays.find(array => array.length === 16 * 32), savedHistory = history ? Array.from(history) : null;
    for (let repeat = 0; repeat < 10; repeat++) {
        for (const position of [2, 0, 1]) {
            view.spectrumSettings.position = position; points.length = 0;
            effect.draw(scene.context2d, null, view);
        }
        assert.deepEqual(points, centered, 'paused repositioning cannot progressively distort or drift the original shape');
    }
    assert.equal(scene.typedArrays.length, allocations, 'layout changes reuse fixed coordinate buffers');
    if (history) assert.deepEqual(Array.from(history), savedHistory, 'screen coordinates must not be written back into normalized audio history');
}
// Default-strength premium contours have both contrast and bright cores, including on light wallpapers.
for (const style of [5, 6, 7]) {
    const paints = [], scene = browser(paint => paints.push(paint)), effect = scene.window.vpAtmosphereEffects.spectrum;
    const bands = new Float32Array(32).fill(.03);
    const view = { width: 1920, height: 1080, dt: .1, audio: { spectrum: bands },
        spectrumSettings: { position: 1, size: 60, color: 7, sensitivity: 100, style, intensity: 50 } };
    for (let i = 0; i < 20; i++) effect.draw(scene.context2d, null, view);
    paints.length = 0; effect.draw(scene.context2d, null, view);
    const strokes = paints.filter(paint => paint.kind === 'stroke');
    assert.ok(strokes.some(paint => paint.color === '#020919' && paint.composite === 'source-over' && paint.alpha >= .3),
        'local dark contours provide contrast without relying on additive light on a bright photo');
    assert.ok(strokes.some(paint => paint.width >= 1.3 && typeof paint.color !== 'string' && paint.alpha >= .5),
        'default intensity includes a substantial colored core, not only transparent hairlines');
    assert.ok(strokes.some(paint => ['#efffff', '#ffffff', '#f0ffff'].includes(paint.color) && paint.alpha >= .5),
        'a hot highlight separates the energy contour from the colored halo');
    assert.ok(strokes.length <= 128, 'layers remain bounded by fixed segments/history, not an accumulating trail');
    bands.fill(0); paints.length = 0; effect.draw(scene.context2d, null, view);
    assert.equal(paints.length, 0, 'decorative light and dark contours both disappear with silence');
}
// Terrain history represents actual 100ms samples, not redraws or unlimited frame backlog.
{
    const scene = browser(), effect = scene.window.vpAtmosphereEffects.spectrum;
    const bands = new Float32Array(32).fill(.1);
    const view = { width: 1920, height: 1080, dt: .1, audio: { spectrum: bands },
        spectrumSettings: { position: 1, size: 60, color: 7, sensitivity: 100, style: 7, intensity: 50 } };
    effect.draw(scene.context2d, null, view);
    const history = scene.typedArrays.find(array => array.length === 16 * 32);
    assert.ok(history); assert.equal(Array.from(history).filter(value => value > 0).length, 32, 'initial state is one actual row');
    const count = scene.typedArrays.length;
    view.dt = 0; for (let i = 0; i < 30; i++) effect.draw(scene.context2d, null, view);
    assert.equal(Array.from(history).filter(value => value > 0).length, 32, 'resize and paused redraws do not invent history');
    view.dt = .05; effect.draw(scene.context2d, null, view);
    assert.equal(Array.from(history).filter(value => value > 0).length, 32);
    effect.draw(scene.context2d, null, view);
    assert.equal(Array.from(history).filter(value => value > 0).length, 64, 'only elapsed history intervals append a row');
    view.dt = .1; for (let i = 0; i < 100; i++) effect.draw(scene.context2d, null, view);
    assert.equal(Array.from(history).filter(value => value > 0).length, 512, 'history stays bounded to 16 rows');
    assert.equal(scene.typedArrays.length, count, 'history never grows or allocates per frame');
    effect.reset(scene.context2d); assert.ok(history.every(value => value === 0));
    effect.draw(scene.context2d, null, view);
    const fresh = scene.typedArrays.filter(array => array.length === 512 && array !== history).at(-1);
    assert.equal(Array.from(fresh).filter(value => value > 0).length, 32, 'returning to terrain starts a new timeline');
}
// Orbit coordinates stay finite across counter-rotation and the bounded phase wrap.
{
    const scene = browser(), effect = scene.window.vpAtmosphereEffects.spectrum;
    const view = { width: 704, height: 960, dt: .1, audio: { spectrum: new Float32Array(32).fill(.1) },
        spectrumSettings: { position: 1, size: 100, color: 7, sensitivity: 100, style: 6, intensity: 50 } };
    for (let i = 0; i < 10000; i++) effect.draw(scene.context2d, null, view);
}
// Spectrum-only effects receive envelopes/onsets without enabling atmosphere music reaction.
{
    const scene = browser(), controls = scene.window.vpAtmosphere, snapshots = [];
    const premium = scene.window.vpAtmosphereEffects.spectrumPremium, original = premium.draw;
    premium.draw = (ctx, levels, view, palette) => { snapshots.push({ ...view.spectrumAudio }); original(ctx, levels, view, palette); };
    let now = 0;
    const step = count => { for (let i = 0; i < count; i++) scene.tick(now += 34); };
    controls.setSpectrumOption('SpectrumStyle', 6); controls.setSpectrumEnabled(true); scene.tick(0);
    const packet = { isAvailable: true, spectrum: Array(32).fill(.1), bass: .8, mid: .4, treble: .2, onset: .8, onsetSequence: 1 };
    controls.setAudioLevels(.5, .2, packet); step(8);
    assert.ok(snapshots.some(value => value.bass > .4 && value.mid > .2 && value.treble > .1 && value.pulse > .5));
    step(40); controls.setAudioLevels(.5, .2, packet); snapshots.length = 0; step(1);
    assert.ok(snapshots.every(value => value.pulse < .05), 'the same onset cannot retrigger each packet');
    controls.setPaused(true); controls.setAudioLevels(.5, .2, { ...packet, onsetSequence: 2 });
    controls.setPaused(false); snapshots.length = 0; step(2);
    assert.ok(snapshots.every(value => value.pulse < .05), 'pause discards pending accents');
    controls.dispose();
}
// Each premium style releases derived history/geometry on every owning lifecycle boundary.
for (const action of ['style', 'disable', 'intensity', 'incomplete', 'dispose']) {
    const scene = browser(), controls = scene.window.vpAtmosphere;
    let now = 0;
    controls.setSpectrumOption('SpectrumStyle', 7); controls.setSpectrumEnabled(true); scene.tick(0);
    controls.setAudioLevels(.5, .2, { isAvailable: true, spectrum: Array(32).fill(.1) });
    for (let i = 0; i < 20; i++) scene.tick(now += 34);
    const history = scene.typedArrays.find(array => array.length === 512);
    assert.ok(history.some(value => value > 0));
    if (action === 'style') controls.setSpectrumOption('SpectrumStyle', 5);
    if (action === 'disable') controls.setSpectrumEnabled(false);
    if (action === 'intensity') controls.setSpectrumOption('SpectrumIntensity', 0);
    if (action === 'incomplete') controls.setAudioLevels(.5, .2, { isAvailable: true, spectrum: [1, 2, 3] });
    if (action === 'dispose') controls.dispose();
    assert.ok(history.every(value => value === 0), `${action}: derived feature history must be zeroed`);
    controls.dispose();
}
// Rapid opt-out/zeroing drops unpainted accents and old bands before a fresh packet arrives.
for (const option of ['enabled', 'SpectrumIntensity', 'SpectrumSensitivity']) {
    const scene = browser(), controls = scene.window.vpAtmosphere, pulses = [];
    const premium = scene.window.vpAtmosphereEffects.spectrumPremium, original = premium.draw;
    premium.draw = (ctx, levels, view, palette) => { pulses.push(view.spectrumAudio.pulse); original(ctx, levels, view, palette); };
    let now = 0;
    const step = count => { for (let i = 0; i < count; i++) scene.tick(now += 34); };
    controls.setSpectrumOption('SpectrumStyle', 6); controls.setSpectrumEnabled(true); scene.tick(0);
    const packet = { isAvailable: true, spectrum: Array(32).fill(.1), bass: .8, mid: .4, treble: .2, onset: .8, onsetSequence: 1 };
    controls.setAudioLevels(.5, .2, packet); // Deliberately do not draw the queued onset.
    if (option === 'enabled') { controls.setSpectrumEnabled(false); controls.setSpectrumEnabled(true); }
    else { controls.setSpectrumOption(option, 0); controls.setSpectrumOption(option, option === 'SpectrumIntensity' ? 50 : 100); }
    step(3);
    if (option === 'enabled') assert.equal(pulses.length, 0, 're-enabling the checkbox requires fresh bands');
    else assert.ok(pulses.every(value => value === 0), 'restoring a display slider cannot replay a queued accent');
    pulses.length = 0;
    controls.setAudioLevels(.5, .2, { ...packet, onset: 0 }); step(3);
    assert.ok(pulses.length > 0 && pulses.every(value => value === 0), 'an old queued onset cannot flash after re-enable');
    controls.dispose();
}
// Independent layers do not consume one another's queued onsets.
{
    const scene = browser(), controls = scene.window.vpAtmosphere, atmospherePulses = [], spectrumPulses = [];
    const snow = scene.window.vpAtmosphereEffects.presets[2], snowDraw = snow.draw;
    const premium = scene.window.vpAtmosphereEffects.spectrumPremium, premiumDraw = premium.draw;
    snow.draw = (ctx, particles, view, sprite) => { atmospherePulses.push(view.audio.pulse); snowDraw(ctx, particles, view, sprite); };
    premium.draw = (ctx, levels, view, palette) => { spectrumPulses.push(view.spectrumAudio.pulse); premiumDraw(ctx, levels, view, palette); };
    let now = 0;
    const step = () => { for (let i = 0; i < 4; i++) scene.tick(now += 34); };
    controls.setPreset(2); controls.setAudioReactive(true); controls.setSpectrumEnabled(true);
    controls.setSpectrumOption('SpectrumStyle', 6); scene.tick(0);
    const packet = { isAvailable: true, spectrum: Array(32).fill(.1), bass: .8, mid: .4, treble: .2, onset: .8, onsetSequence: 1 };
    controls.setAudioLevels(.5, .2, packet); controls.setSpectrumEnabled(false); step();
    assert.ok(atmospherePulses.some(value => value > .5), 'closing spectrum cannot consume the atmosphere onset');
    controls.setSpectrumEnabled(true); controls.setAudioLevels(.5, .2, { ...packet, onsetSequence: 2 });
    controls.setAudioReactive(false); spectrumPulses.length = 0; step();
    assert.ok(spectrumPulses.some(value => value > .5), 'closing atmosphere reaction cannot consume the spectrum onset');
    controls.dispose();
}
// Frequency envelopes change premium geometry/accents rather than only animation speed.
for (const style of [5, 6]) {
    const scene = browser(), effect = scene.window.vpAtmosphereEffects.spectrum, points = [], radii = [];
    scene.context2d.lineTo = (x, y) => points.push(x, y);
    scene.context2d.arc = (_x, _y, radius) => radii.push(radius);
    const view = { width: 1920, height: 1080, dt: 0, audio: { spectrum: new Float32Array(32).fill(.1) },
        spectrumSettings: { position: 1, size: 100, color: 7, sensitivity: 100, style, intensity: 50 },
        spectrumAudio: { bass: 0, mid: 0, treble: 0, pulse: 0 } };
    effect.draw(scene.context2d, null, view);
    const baseline = points.slice(), baselineRadius = Math.max(0, ...radii);
    points.length = radii.length = 0; view.spectrumAudio.bass = .8;
    effect.draw(scene.context2d, null, view); assert.notDeepEqual(points, baseline, 'bass changes spatial shape with time frozen');
    points.length = radii.length = 0; view.spectrumAudio.bass = 0; view.spectrumAudio.mid = .8;
    effect.draw(scene.context2d, null, view); assert.notDeepEqual(points, baseline, 'mid changes folds/orbital tilt with time frozen');
    if (style === 6) {
        radii.length = 0; view.spectrumAudio.treble = .8; view.spectrumAudio.pulse = .7;
        effect.draw(scene.context2d, null, view); assert.ok(Math.max(...radii) > baselineRadius, 'treble/onset brighten the orbital nodes');
    }
}
// Atmosphere and spectrum are independent layers, sharing one canvas and frame owner.
{
    const scene = browser(), controls = scene.window.vpAtmosphere;
    const snow = scene.window.vpAtmosphereEffects.presets[2], spectrum = scene.window.vpAtmosphereEffects.spectrum;
    const snowDraw = snow.draw, spectrumDraw = spectrum.draw;
    let snowCalls = 0, spectrumCalls = 0, now = 0;
    snow.draw = (...args) => { snowCalls++; snowDraw(...args); };
    spectrum.draw = (...args) => { spectrumCalls++; spectrumDraw(...args); };
    const step = () => { scene.tick(now += 34); scene.tick(now += 34); };
    controls.setPreset(2); controls.setSpectrumEnabled(true);
    controls.setAudioLevels(.5, .2, { isAvailable: true, spectrum: Array(32).fill(.5) });
    scene.tick(0); step();
    assert.ok(snowCalls > 0 && spectrumCalls > 0, 'both layers draw while atmosphere music reaction is off');
    assert.equal(scene.body.children.length, 1); assert.equal(scene.frames.size, 1);
    controls.setSpectrumEnabled(false);
    const oldSpectrumCalls = spectrumCalls, oldSnowCalls = snowCalls;
    step(); assert.equal(spectrumCalls, oldSpectrumCalls); assert.ok(snowCalls > oldSnowCalls);
    controls.setSpectrumEnabled(true); controls.setIntensity(0);
    const pausedSnowCalls = snowCalls, activeSpectrumCalls = spectrumCalls;
    step(); assert.equal(snowCalls, pausedSnowCalls); assert.ok(spectrumCalls > activeSpectrumCalls);
    controls.setPreset(0); const spectrumOnlyCalls = spectrumCalls;
    step(); assert.ok(spectrumCalls > spectrumOnlyCalls, 'spectrum works with no atmosphere selected');
    controls.setSpectrumOption('SpectrumIntensity', 0);
    assert.equal(scene.frames.size, 0); assert.equal(scene.body.children.length, 0);
    controls.dispose(); assert.equal(scene.listeners.size, 0);
}
console.log('Atmosphere: eight spectrum styles, premium geometry/history/buffer reuse, independent onset lifecycles, composition, opt-in, pause/visibility, resize/DPI and disposal passed.');
require('./test-time-perception.cjs');
require('./test-player-content.cjs')().catch(error => { console.error(error); process.exitCode = 1; });
