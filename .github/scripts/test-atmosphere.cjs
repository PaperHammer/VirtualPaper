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
    const calls = [], gradients = [];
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
        fillRect() {}, beginPath() {}, closePath() {}, save() {}, restore() {},
        translate: finiteCoordinates, rotate: finiteCoordinates, scale: finiteCoordinates,
        moveTo: finiteCoordinates, lineTo: finiteCoordinates, bezierCurveTo: finiteCoordinates,
        arc(...args) {
            finiteCoordinates(...args); calls.push('arc');
            onPaint?.({ kind: 'arc', alpha, radius: args[2] });
        }, fill() {}, stroke() {
            calls.push('stroke'); onPaint?.({ kind: 'stroke', alpha, width: this.lineWidth });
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
    const sandbox = vm.createContext({ window, document, console,
        Math: random ? Object.assign(Object.create(Math), { random }) : Math,
        requestAnimationFrame(handler) { frames.set(++nextFrame, handler); return nextFrame; },
        cancelAnimationFrame(id) { frames.delete(id); },
    });
    const html = fs.readFileSync(path.join(root, 'default.html'), 'utf8');
    const scripts = [...html.matchAll(/<script src="(js\/(?:effects\/[^\"]+|atmosphere)\.js)"><\/script>/g)];
    for (const [, script] of scripts) {
        vm.runInContext(fs.readFileSync(path.join(root, script), 'utf8'), sandbox);
    }
    return { window, document, body, frames, canvases, calls, gradients, context2d, listeners, sandbox,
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
    effect.draw = (ctx, particles, view, sprite) => { values.push({ ...view.audio }); original(ctx, particles, view, sprite); };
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
    assert.deepEqual(values.at(-1), { level: 0, bass: 0, mid: 0, treble: 0, pulse: 0, trigger: false, sequence: 4 });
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
    const drawing = preset === 2 && style === 0 ? 'arc' : preset === 4 || preset === 5 ? 'stroke' : 'image';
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
        'js/effects/bokeh.js', 'js/effects/fog.js', 'js/effects/light-shafts.js', 'js/atmosphere.js'], `${html}: load helpers and effects before the player`);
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
console.log('Atmosphere: presets, music smoothing/opt-in/reuse, config dispatch, pause/visibility, resize/DPI, frame limit and disposal passed.');
require('./test-time-perception.cjs');
require('./test-player-content.cjs')().catch(error => { console.error(error); process.exitCode = 1; });
