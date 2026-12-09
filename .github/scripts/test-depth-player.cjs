// Dependency-free lifecycle/layout regression tests; GPU shader quality needs visual testing.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const callbacks = new Map(), events = {}, loads = [], renderers = [];
const timers = new Map(), messages = [], errors = [];
let nextTimer = 0;
let nextFrame = 0;
class Vector2 {
    constructor() { this.set(0, 0); }
    set(x, y) { this.x = x; this.y = y; return this; }
    lerp(v, a) { this.x += (v.x - this.x) * a; this.y += (v.y - this.y) * a; }
    copy(v) { this.set(v.x, v.y); }
    distanceToSquared(v) { return (v.x - this.x) ** 2 + (v.y - this.y) ** 2; }
}
class Disposable { dispose() { this.disposed = true; } }
class Texture extends Disposable { constructor() { super(); this.image = { width: 200, height: 100 }; } }
class Renderer extends Disposable {
    constructor() { super(); if (Renderer.failCreation) throw Error('Renderer creation failed'); this.domElement = {}; this.renders = 0; renderers.push(this); }
    setClearAlpha() {} setPixelRatio() {} setSize() {} forceContextLoss() {}
    render() { if (this.failRendering) throw Error('First frame failed'); this.renders++; }
}
const context = vm.createContext({
    console: { ...console, error: (...args) => errors.push(args) }, Uint8Array,
    setTimeout: handler => { timers.set(++nextTimer, handler); return nextTimer; },
    clearTimeout: id => timers.delete(id),
    window: { innerWidth: 1000, innerHeight: 800, devicePixelRatio: 1,
        addEventListener: (k, f) => events[k] = f,
        chrome: { webview: { postMessage: message => messages.push(JSON.parse(JSON.stringify(message))) } } },
    document: { hidden: false, getElementById: () => null,
        querySelector: () => ({ appendChild() {} }),
        createElement: () => ({ setAttribute() {}, appendChild() {}, remove() {} }),
        addEventListener: (k, f) => events[k] = f },
    requestAnimationFrame: f => { callbacks.set(++nextFrame, f); return nextFrame; },
    cancelAnimationFrame: id => callbacks.delete(id),
    THREE: {
        Vector2, WebGLRenderer: Renderer, DataTexture: Texture,
        Scene: class { add() {} },
        PerspectiveCamera: class { constructor(fov) { this.fov = fov; this.position = { set(x, y, z) { this.z = z; } }; } updateProjectionMatrix() {} },
        TextureLoader: class { load(url, done, progress, fail) { const tex = new Texture(); loads.push({ tex, done, fail }); return tex; } },
        ShaderMaterial: class extends Disposable { constructor(options) { super(); Object.assign(this, options); } },
        PlaneGeometry: Disposable,
        Mesh: class { constructor(geometry, material) { Object.assign(this, { geometry, material, scale: { set(x, y) { this.x = x; this.y = y; } } }); } },
        MathUtils: { degToRad: x => x * Math.PI / 180 },
    },
});
const code = fs.readFileSync(path.join(__dirname, '../../src/VirtualPaper.PlayerWeb.Core/PLAYER_Web/js/3d_depth/run.js'), 'utf8');
vm.runInContext(code.replace(/^import .*;\r?\n/, ''), context);
const evaluate = expression => vm.runInContext(expression, context);
let now = 0;
function tick(ms = 1000 / 60) {
    now += ms;
    const pending = [...callbacks.values()]; callbacks.clear(); pending.forEach(f => f(now));
}
function drain() {
    let count = 0;
    while (callbacks.size) {
        assert.ok(++count < 100, 'render loop must settle');
        tick();
    }
}
function finishLoad() { loads.slice(-2).forEach(item => item.done(item.tex)); drain(); }
context.window.resourceLoad('a', 'depth');
assert.equal(callbacks.size, 0, 'wait for both textures');
loads.at(-2).done(loads.at(-2).tex);
assert.equal(messages.length, 0, 'the original texture alone is not ready');
loads.at(-1).done(loads.at(-1).tex); drain();
assert.equal(renderers[0].renders, 1, 'idle image renders once');
assert.deepEqual(messages, [{ type: 'wallpaperUpdate', requestId: null, success: true }], 'startup must acknowledge its first rendered frame');
assert.equal(timers.size, 0);
assert.equal(evaluate('current.mesh.material.uniforms.uStrength.value'), 0.024, 'default to standard strength');
context.window.startParallax();
events.mousemove({ clientX: 950, clientY: 50 });
events.mousemove({ clientX: 950, clientY: 50 });
assert.equal(callbacks.size, 1, 'coalesce events');
drain();
context.window.stopParallax(); drain();
assert.equal(evaluate('mouse.x'), 0);
context.window.updateFit3D('none'); drain();
const nativeScale = evaluate('current.mesh.scale.x');
context.window.updateFit3D('scale-down'); drain();
assert.equal(evaluate('current.mesh.scale.x'), nativeScale, 'small images do not upscale');
context.window.updateFit3D('contain'); drain();
assert.ok(evaluate('current.mesh.scale.x') > nativeScale);
context.window.resourceLoad('b', 'depth', 'stale');
const stale = loads.slice(-2);
context.window.resourceLoad('c', 'depth', 'latest');
assert.ok(renderers[0].disposed && renderers[1].disposed);
stale.forEach(item => item.done(item.tex));
assert.equal(evaluate('current.ready'), false, 'late callbacks cannot mutate replacement');
assert.deepEqual(messages.filter(message => message.requestId === 'stale'), [{ type: 'wallpaperUpdate', requestId: 'stale', success: false }]);
assert.equal(messages.filter(message => message.requestId === 'latest').length, 0);
finishLoad();
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'latest', success: true });
const atmospherePauses = [];
context.window.vpAtmosphere = { setPaused: value => atmospherePauses.push(value) };
context.window.playbackChanged(true);
context.window.updateFit3D('cover');
assert.equal(callbacks.size, 0, 'paused layout changes do not render');
context.window.playbackChanged(false); drain();
assert.deepEqual(atmospherePauses, [true, false], 'depth player forwards playback to the overlay');
// Exercise the shared dispatcher used by both the preview and desktop player.
vm.runInContext(fs.readFileSync(path.join(__dirname, '../../src/VirtualPaper.PlayerWeb.Core/PLAYER_Web/js/base.js'), 'utf8'), context);
for (const [value, expected] of [[0, 0.016], [2, 0.036], [1, 0.024], [99, 0.024]]) {
    evaluate(`propertyListener('ParallaxStrength', '${value}')`); drain();
    assert.equal(evaluate('current.mesh.material.uniforms.uStrength.value'), expected);
}
assert.equal(evaluate('current.mesh.material.uniforms.uBlurStrength.value'), 0, 'depth blur defaults off');
evaluate("propertyListener('DepthOfFieldStrength', '65')");
evaluate("propertyListener('DepthOfFieldFocus', '80')");
evaluate("propertyListener('DepthOfFieldRange', '10')");
evaluate("propertyListener('DepthOfField', true)");
assert.equal(callbacks.size, 1, 'parameter updates coalesce into one render');
drain();
assert.equal(evaluate('current.mesh.material.uniforms.uBlurStrength.value'), 0.65, 'blur works with mouse parallax disabled');
assert.equal(evaluate('current.mesh.material.uniforms.uFocusDepth.value'), 0.8);
assert.equal(evaluate('current.mesh.material.uniforms.uFocusRange.value'), 0.1);
const blurRenders = renderers.at(-1).renders; tick(1000);
assert.equal(renderers.at(-1).renders, blurRenders, 'static depth blur never starts a continuous render loop');
evaluate("propertyListener('DepthOfFieldGuideDragging', true)");
evaluate("propertyListener('DepthOfFieldGuide', true)"); tick();
for (let i = 0; i < 120; i++) tick();
assert.equal(evaluate('current.mesh.material.uniforms.uFocusGuide.value'), 1, 'holding a slider keeps the guide visible without movement');
assert.equal(timers.size, 0, 'dragging never schedules auto-hide');
evaluate("propertyListener('DepthOfFieldGuideDragging', false)");
assert.equal(timers.size, 1, 'pointer release starts the auto-hide countdown');
evaluate("propertyListener('DepthOfFieldGuideDragging', true)");
assert.equal(timers.size, 0, 'grabbing the slider again cancels the previous countdown');
evaluate("propertyListener('DepthOfFieldGuideDragging', false)");
[...timers.values()][0](); drain();
assert.equal(evaluate('current.mesh.material.uniforms.uFocusGuide.value'), 0, 'release countdown hides the guide');
assert.equal(callbacks.size, 0);

evaluate("propertyListener('DepthOfFieldGuideDragging', true)");
evaluate("propertyListener('DepthOfFieldGuide', false)"); drain();
assert.equal(evaluate('focusGuideDragging'), false, 'closing without changing a grabbed slider also clears the hold state');
evaluate("propertyListener('DepthOfFieldGuide', true)"); tick();
assert.equal(evaluate('current.mesh.material.uniforms.uFocusGuide.value'), 1, 'manual editing shows the focus region');
assert.equal(timers.size, 1, 'guide owns only one expiry timer');
const guideTimer = [...timers.keys()][0];
const guideDraws = renderers.at(-1).renders;
const guidePhase = evaluate('current.mesh.material.uniforms.uFocusGuidePhase.value');
for (let i = 0; i < 60; i++) tick();
assert.ok(renderers.at(-1).renders - guideDraws >= 28 && renderers.at(-1).renders - guideDraws <= 31,
    'the dashed guide stays near 30fps');
assert.notEqual(evaluate('current.mesh.material.uniforms.uFocusGuidePhase.value'), guidePhase, 'guide dashes move while shading remains steady');
assert.equal(callbacks.size, 1, 'visible guide owns one animation loop');
assert.ok(timers.has(guideTimer), 'rendering does not renew the 1.2 second expiry');
evaluate("propertyListener('DepthOfFieldGuide', true)"); tick();
assert.equal(timers.size, 1, 'continued editing replaces the previous guide timer');
evaluate("propertyListener('DepthOfFieldGuide', false)"); drain();
assert.equal(evaluate('current.mesh.material.uniforms.uFocusGuide.value'), 0, 'explicit close immediately removes the guide');
assert.equal(timers.size, 0);
assert.equal(callbacks.size, 0, 'hiding the guide settles the animation loop');
evaluate("propertyListener('DepthOfFieldGuide', true)"); tick();
[...timers.values()][0](); drain();
assert.equal(evaluate('current.mesh.material.uniforms.uFocusGuide.value'), 0, 'keyboard editing expires without an end notification');
assert.equal(timers.size, 0);
assert.equal(callbacks.size, 0, 'expiry also stops rendering');
evaluate("propertyListener('DepthOfFieldGuide', true)"); tick();
context.document.hidden = true; events.visibilitychange();
assert.equal(callbacks.size, 0, 'hiding the document stops guide animation');
assert.equal(timers.size, 0, 'hiding the document removes the guide timer');
context.document.hidden = false; events.visibilitychange(); drain();
evaluate("propertyListener('DepthOfFieldGuide', true)"); tick();
context.window.pause();
assert.equal(evaluate('current.mesh.material.uniforms.uFocusGuide.value'), 0, 'pausing removes the guide from the frozen frame');
assert.equal(timers.size, 0);
context.window.play(); drain();
evaluate("propertyListener('DepthOfFieldGuideDragging', true)");
evaluate("propertyListener('DepthOfFieldGuide', true)"); tick();
context.window.pause();
assert.equal(evaluate('focusGuideDragging'), false, 'pausing while held clears the drag state');
assert.equal(timers.size, 0);
assert.equal(callbacks.size, 0);
context.window.play(); drain();
assert.equal(evaluate('current.mesh.material.uniforms.uFocusGuide.value'), 0, 'resume cannot resurrect a cleared guide');
evaluate("propertyListener('DepthOfFieldGuideDragging', true)");
evaluate("propertyListener('DepthOfFieldGuide', true)"); tick();
evaluate("propertyListener('DepthOfField', false)"); drain();
assert.equal(evaluate('focusGuideDragging'), false, 'disabling depth blur while held clears the drag state');
assert.equal(evaluate('current.mesh.material.uniforms.uFocusGuide.value'), 0);
assert.equal(timers.size, 0);
assert.equal(callbacks.size, 0);
evaluate("propertyListener('DepthOfField', true)"); drain();
for (const [property, uniform] of [['DepthOfFieldStrength', 'uBlurStrength'], ['DepthOfFieldFocus', 'uFocusDepth'], ['DepthOfFieldRange', 'uFocusRange']]) {
    evaluate(`propertyListener('${property}', -1)`); drain();
    assert.equal(evaluate(`current.mesh.material.uniforms.${uniform}.value`), property === 'DepthOfFieldRange' ? 0.01 : 0);
    evaluate(`propertyListener('${property}', 200)`); drain();
    assert.equal(evaluate(`current.mesh.material.uniforms.${uniform}.value`), property === 'DepthOfFieldRange' ? 0.3 : 1);
    evaluate(`propertyListener('${property}', 'invalid')`);
    assert.equal(callbacks.size, 0, 'invalid values cannot schedule draws or introduce NaN uniforms');
}
evaluate("propertyListener('DepthOfFieldFocus', 75)");
evaluate("propertyListener('DepthOfFieldRange', 15)");
evaluate("propertyListener('DepthOfField', 'false')"); drain();
assert.equal(evaluate('current.mesh.material.uniforms.uBlurStrength.value'), 0);
evaluate("propertyListener('DepthOfField', 'true')"); drain();
context.window.updateFit3D('fill'); drain();
assert.equal(evaluate('current.mesh.material.uniforms.uBlurStep.value.x'), 12 / 1000);
assert.equal(evaluate('current.mesh.material.uniforms.uBlurStep.value.y'), 12 / 800);
context.window.pause();
evaluate("propertyListener('DepthOfFieldStrength', 55)");
assert.equal(callbacks.size, 0, 'effect changes do not bypass playback pause');
context.window.play(); drain();
assert.equal(evaluate('current.mesh.material.uniforms.uBlurStrength.value'), 0.55);
evaluate("propertyListener('ParallaxAutoDrift', true)");
const beforeDrift = renderers.at(-1).renders;
for (let i = 0; i < 120; i++) tick();
assert.equal(callbacks.size, 1, 'drift runs without enabling mouse parallax');
assert.ok(evaluate('Math.abs(mouse.x) + Math.abs(mouse.y)') > 0.05, 'auto drift visibly advances');
const driftDraws = renderers.at(-1).renders - beforeDrift;
assert.ok(driftDraws >= 55 && driftDraws <= 61, 'auto drift stays near 30fps despite timestamp rounding');
context.window.startParallax();
events.mousemove({ clientX: 1000, clientY: 0 });
for (let i = 0; i < 60; i++) tick();
assert.ok(evaluate('Math.abs(mouse.x) <= 1 && Math.abs(mouse.y) <= 1'), 'combined displacement stays bounded');
const beforeLeave = evaluate('mouse.x');
context.window.stopParallax();
assert.equal(evaluate('mouse.x'), beforeLeave, 'leaving mouse tracking does not snap active drift');
tick();
const phaseBeforePause = evaluate('driftTime');
context.window.pause();
assert.equal(callbacks.size, 0, 'pause cancels auto drift');
tick(60000);
context.window.play(); tick();
assert.equal(evaluate('driftTime'), phaseBeforePause, 'resume excludes paused time');
context.document.hidden = true; events.visibilitychange();
assert.equal(callbacks.size, 0, 'hidden page cancels auto drift');
tick(60000);
context.document.hidden = false; events.visibilitychange(); tick();
assert.equal(evaluate('driftTime'), phaseBeforePause, 'hidden time does not advance drift');
evaluate("propertyListener('ParallaxAutoDrift', 'false')"); drain();
assert.equal(evaluate('mouse.x'), 0, 'disabling drift settles back to the original image');
const idleRenders = renderers.at(-1).renders; tick(1000);
assert.equal(renderers.at(-1).renders, idleRenders, 'disabled drift restores idle rendering');

// A missing depth image remains a static fallback, even after changing strength.
evaluate("propertyListener('ParallaxAutoDrift', true)");
context.window.resourceLoad('fallback', 'missing-depth', 'fallback');
loads.at(-2).done(loads.at(-2).tex);
loads.at(-1).fail(new Error('missing depth'));
drain();
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'fallback', success: true }, 'a rendered original image remains a usable depth fallback');
evaluate("propertyListener('ParallaxStrength', '2')"); drain();
assert.equal(evaluate('current.mesh.material.uniforms.uStrength.value'), 0);
assert.equal(evaluate('current.mesh.material.uniforms.uBlurStrength.value'), 0, 'missing depth must not blur the complete image');
evaluate("propertyListener('DepthOfFieldStrength', 85)"); drain();
assert.equal(evaluate('current.mesh.material.uniforms.uBlurStrength.value'), 0, 'editing a fallback cannot enable invalid depth blur');
assert.equal(callbacks.size, 0, 'fallback does not run an invisible drift loop');
context.window.resourceLoad('reloaded', 'depth');
loads.slice(-2).forEach(item => item.done(item.tex)); tick();
assert.equal(evaluate('current.mesh.material.uniforms.uStrength.value'), 0.036, 'new images retain chosen strength');
assert.equal(evaluate('current.mesh.material.uniforms.uBlurStrength.value'), 0.85, 'replacement retains blur settings and recovers from missing depth');
assert.equal(callbacks.size, 1, 'new images resume enabled auto drift');

context.window.setParallaxAutoDrift(false); drain();
context.window.pause();
context.document.hidden = true;
context.window.resourceLoad('paused', 'depth', 'paused');
finishLoad();
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'paused', success: true });
assert.equal(renderers.at(-1).renders, 1, 'draw the ready frame even when paused');
assert.equal(callbacks.size, 0, 'first-frame readiness must not resume the render loop');
context.document.hidden = false; events.visibilitychange();

context.window.resourceLoad('missing', 'depth', 'missing');
const failedTextures = loads.slice(-2);
failedTextures[0].fail(new Error('missing original'));
failedTextures[1].done(failedTextures[1].tex);
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'missing', success: false });
assert.equal(evaluate('current'), null);
assert.ok(renderers.at(-1).disposed); assert.equal(timers.size, 0);

context.window.resourceLoad('missing', 'depth', 'retry-same-path');
assert.equal(messages.filter(message => message.requestId === 'retry-same-path').length, 0, 'retrying identical paths still waits for readiness');
finishLoad();
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'retry-same-path', success: true });

context.window.resourceLoad('timeout', 'depth', 'timeout');
const timedOut = loads.slice(-2);
for (const handler of [...timers.values()]) handler();
timedOut.forEach(item => item.done(item.tex));
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'timeout', success: false });
assert.equal(messages.filter(message => message.requestId === 'timeout').length, 1);
assert.equal(timers.size, 0);

context.window.cancelResourceLoad();
context.window.resourceLoad('cancel', 'depth', 'cancel');
const cancelled = loads.slice(-2);
context.window.cancelResourceLoad('another-request');
assert.equal(evaluate('current.requestId'), 'cancel');
context.window.cancelResourceLoad('cancel');
cancelled.forEach(item => item.done(item.tex));
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'cancel', success: false });
assert.equal(messages.filter(message => message.requestId === 'cancel').length, 1);
assert.equal(timers.size, 0);

Renderer.failCreation = true;
context.window.resourceLoad('constructor-failure', 'depth', 'constructor-failure');
Renderer.failCreation = false;
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'constructor-failure', success: false });
assert.equal(evaluate('current'), null);

context.window.resourceLoad('render-failure', 'depth', 'render-failure');
renderers.at(-1).failRendering = true;
finishLoad();
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'render-failure', success: false });
assert.ok(renderers.at(-1).disposed); assert.equal(callbacks.size, 0); assert.equal(timers.size, 0);

for (let index = 0; index < 100; index++) {
    context.window.resourceLoad(`replace-${index}`, 'depth', `replace-${index}`);
    const superseded = loads.slice(-2);
    context.window.resourceLoad(`ready-${index}`, 'depth', `ready-${index}`);
    superseded.forEach(item => item.done(item.tex));
    finishLoad();
    assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: `ready-${index}`, success: true });
    assert.equal(renderers.filter(renderer => !renderer.disposed).length, 1);
    assert.equal(timers.size, 0); assert.equal(callbacks.size, 0);
}

context.window.cancelResourceLoad('ready-99');
assert.equal(renderers.at(-1).disposed, undefined, 'a late cancellation cannot remove already committed content');
context.window.resourceLoad('closed', 'depth', 'closed');
const closing = loads.slice(-2);
evaluate("propertyListener('DepthOfFieldGuideDragging', true)");
evaluate("propertyListener('DepthOfFieldGuide', true)");
events.pagehide();
assert.equal(evaluate('focusGuideDragging'), false, 'page close clears an active drag');
closing.forEach(item => item.done(item.tex));
assert.deepEqual(messages.at(-1), { type: 'wallpaperUpdate', requestId: 'closed', success: false });
assert.equal(callbacks.size, 0);
assert.equal(timers.size, 0);
assert.ok(renderers.every(r => r.disposed));
const rendererCount = renderers.length;
context.window.resourceLoad('after-close', 'depth', 'after-close');
assert.equal(renderers.length, rendererCount, 'closed pages cannot start another renderer');
console.log('Depth player: first-frame receipts, errors/timeouts/cancellation, lifecycle, layout, motion, pause and depth fallback passed.');
