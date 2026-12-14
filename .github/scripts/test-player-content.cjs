// Lifecycle assertions for the shipped default player; no browser, GPU or third-party DOM package.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const root = path.resolve(__dirname, '../../src/VirtualPaper.PlayerWeb.Core/PLAYER_Web');

function player() {
    const elements = [], timers = new Map(), windowEvents = new Map(), documentEvents = new Map(), errors = [], messages = [];
    let now = 0, timerId = 0;
    class Element {
        constructor(tag) {
            this.tagName = tag.toUpperCase(); this.children = []; this.style = {};
            this.listeners = new Map(); this.className = ''; this.id = ''; this.src = '';
            this.playCalls = 0; this.pauseCalls = 0; this.loadCalls = 0;
            this.readyState = 0; this.complete = false; this.naturalWidth = 0;
            this.frameMessages = [];
            if (this.tagName === 'IFRAME') this.contentWindow = { postMessage: (message, origin) => this.frameMessages.push({ message: JSON.parse(JSON.stringify(message)), origin }) };
            elements.push(this);
        }
        get classList() { return { remove: value => { this.className = this.className.split(' ').filter(item => item !== value).join(' '); } }; }
        appendChild(node) { node.parent = this; this.children.push(node); }
        remove() { if (this.parent) this.parent.children = this.parent.children.filter(item => item !== this); this.parent = null; }
        setAttribute(key, value) { this[key] = value; }
        removeAttribute(key) { this[key] = ''; }
        addEventListener(key, handler) { if (!this.listeners.has(key)) this.listeners.set(key, new Set()); this.listeners.get(key).add(handler); }
        removeEventListener(key, handler) { this.listeners.get(key)?.delete(handler); }
        emit(key, event = {}) { for (const handler of [...(this.listeners.get(key) ?? [])]) handler({ target: this, ...event }); }
        querySelector(selector) { return [...this.descendants()].find(item => selector[0] === '#' ? item.id === selector.slice(1) : item.className.split(' ').includes(selector.slice(1))) ?? null; }
        *descendants() { for (const child of this.children) { yield child; yield* child.descendants(); } }
        play() { this.playCalls++; return this.rejectPlayback ? Promise.reject(Error('Playback denied')) : Promise.resolve(); }
        pause() { this.pauseCalls++; }
        load() { this.loadCalls++; }
        decode() { return this.decoding ?? Promise.resolve(); }
    }
    const container = new Element('div'); container.className = 'root';
    const document = {
        baseURI: 'https://player.localhost/default.html',
        createElement: tag => new Element(tag),
        getElementById: id => [...container.descendants()].find(item => item.id === id) ?? null,
        querySelector: selector => selector === '.root' ? container : container.querySelector(selector),
        addEventListener: (name, handler) => documentEvents.set(name, handler),
    };
    const sandbox = vm.createContext({ document, URL,
        window: { addEventListener: (name, handler) => windowEvents.set(name, handler), chrome: { webview: { postMessage: message => messages.push(JSON.parse(JSON.stringify(message))) } } },
        console: { log() {}, warn() {}, error: message => errors.push(message) },
        setTimeout(handler, delay) { timers.set(++timerId, { handler, due: now + delay }); return timerId; },
        clearTimeout: id => timers.delete(id),
    });
    for (const script of ['js/base.js', 'js/default/run.js']) vm.runInContext(fs.readFileSync(path.join(root, script), 'utf8'), sandbox);
    return { document, container, elements, timers, errors, messages,
        run: script => vm.runInContext(script, sandbox),
        load(type, url, requestId = null, transition = null) {
            vm.runInContext(`resourceLoad(${JSON.stringify(type)}, ${JSON.stringify(url)}, ${JSON.stringify(requestId)}, ${JSON.stringify(transition)});`, sandbox);
            return container.children.at(-1);
        },
        current: () => document.getElementById('content'),
        tick(ms) { now += ms; for (const [id, timer] of [...timers]) if (timer.due <= now && timers.delete(id)) timer.handler(); },
        close: () => windowEvents.get('pagehide')(),
        move: event => documentEvents.get('mousemove')(event),
    };
}

async function ready(content) {
    const media = content.children[0];
    if (media.tagName === 'VIDEO') { media.readyState = 2; media.emit('loadeddata'); }
    else { media.naturalWidth = 100; media.emit('load'); }
    await Promise.resolve(); await Promise.resolve();
}

async function run() {
    luminousFlow();
    await webPlayback();
    await transitions();
    const starting = player();
    starting.run('audioMuteChanged(true); playbackChanged(true)');
    const firstVideo = starting.load('RVideo', 'https://wallpaper-a.localhost/start.webm');
    await ready(firstVideo);
    assert.equal(firstVideo.children[0].playCalls, 0, 'wait for the Core playback policy before starting the first video');
    assert.equal(firstVideo.children[0].muted, true);
    assert.equal(starting.messages[0].success, true, 'a paused first frame is still ready for registration');
    starting.run('audioMuteChanged(false); playbackChanged(false)');
    assert.equal(firstVideo.children[0].playCalls, 1);
    assert.equal(firstVideo.children[0].muted, false);
    starting.close();

    const host = player();
    const image = host.load('RImage', 'https://wallpaper-a.localhost/first.png');
    assert.equal(host.current(), null, 'first content must wait for decoding');
    await ready(image);
    assert.equal(host.current(), image);
    assert.deepEqual(host.messages, [{ type: 'wallpaperUpdate', requestId: null, success: true }], 'startup reports content readiness separately from its HWND');
    host.messages.length = 0;
    const oldFilter = image.style.filter;
    const video = host.load('RVideo', 'https://wallpaper-b.localhost/video.webm', 'video');
    assert.equal(host.messages.length, 0, 'sending a load command is not a successful content update');
    assert.equal(host.current(), image, 'keep the image visible while video is loading');
    host.run("audioMuteChanged(true); playbackChanged(true); propertyListener('Volume', 0.2); propertyListener('Speed', 1.5); propertyListener('Saturation', 0.4);");
    assert.equal(image.style.filter, oldFilter, 'new content settings must not restyle the visible old content while loading');
    await ready(video);
    assert.equal(host.current(), video);
    assert.match(video.style.filter, /saturate\(0\.400\)/);
    assert.deepEqual(host.messages, [{ type: 'wallpaperUpdate', requestId: 'video', success: true }]);
    const movie = video.children[0];
    assert.equal(movie.playCalls, 0, 'paused content must not autoplay after a type change');
    assert.equal(movie.muted, true); assert.equal(movie.volume, 0.2); assert.equal(movie.playbackRate, 1.5);
    host.tick(300);
    assert.ok(image.parent, 'old content must survive beyond the previous 300ms removal');
    image.emit('animationend', { target: image.children[0], animationName: 'fadeOut' });
    assert.ok(image.parent, 'a child animation must not end the container transition');
    image.emit('animationend', { animationName: 'fadeOut' });
    assert.equal(image.parent, null); assert.equal(host.timers.size, 0);
    host.run('audioMuteChanged(false); playbackChanged(false)');
    assert.equal(movie.muted, false); assert.equal(movie.playCalls, 1);

    const failed = host.load('RImage', 'https://wallpaper-a.localhost/broken.png', 'failed');
    failed.children[0].emit('error');
    assert.equal(host.current(), video); assert.equal(movie.pauseCalls, 0, 'failed replacement must not stop the old video');
    assert.equal(host.container.children.length, 1); assert.equal(host.errors.length, 1); assert.equal(host.timers.size, 0);
    assert.deepEqual(host.messages.at(-1), { type: 'wallpaperUpdate', requestId: 'failed', success: false });
    host.load('RWeb', 'https://wallpaper-a.localhost/slow/index.html');
    host.tick(30000);
    assert.equal(host.current(), video); assert.equal(host.container.children.length, 1); assert.equal(host.errors.length, 2);

    const web = host.load('RWeb', 'https://wallpaper-b.localhost/site/index.html');
    await ready(web);
    assert.equal(host.current(), web); assert.equal(movie.muted, true, 'only the new content may keep playing audio');
    host.tick(600);
    assert.equal(movie.pauseCalls, 1); assert.equal(movie.src, ''); assert.equal(movie.loadCalls, 1);
    const replacement = host.load('RImage', 'https://wallpaper-a.localhost/new.png');
    await ready(replacement); host.tick(600);
    assert.equal(web.children[0].src, 'about:blank', 'retired iframes must unload scripts');
    assert.equal(web.parent, null);

    const pending = host.load('RImage', 'https://wallpaper-a.localhost/decode.png', 'stale');
    let completeDecode;
    pending.children[0].decoding = new Promise(resolve => { completeDecode = resolve; });
    pending.children[0].emit('load');
    const latest = host.load('RImage', 'https://wallpaper-a.localhost/latest.png');
    completeDecode(); await Promise.resolve(); await Promise.resolve();
    assert.equal(host.current(), replacement, 'late decode must not replace the visible wallpaper');
    assert.equal(pending.parent, null);
    assert.equal(host.messages.filter(message => message.requestId === 'stale').length, 1);
    assert.equal(host.messages.find(message => message.requestId === 'stale').success, false);
    await ready(latest);
    assert.equal(host.current(), latest);

    const cancelled = host.load('RImage', 'https://wallpaper-a.localhost/cancel.png', 'cancel');
    host.run("cancelResourceLoad('another-request')");
    assert.ok(cancelled.parent);
    host.run("cancelResourceLoad('cancel')");
    assert.equal(cancelled.parent, null); assert.equal(host.current(), latest);
    assert.deepEqual(host.messages.at(-1), { type: 'wallpaperUpdate', requestId: 'cancel', success: false });

    for (let index = 0; index < 200; index++) {
        const type = ['RImage', 'RVideo', 'RWeb'][index % 3];
        host.load(type, `https://wallpaper-a.localhost/cancel-${index}`);
        const content = host.load(type, `https://wallpaper-b.localhost/current-${index}`);
        await ready(content);
        assert.equal(host.current(), content);
        assert.ok(host.container.children.length <= 2, 'rapid switches retain at most active and retiring content');
        assert.ok(host.timers.size <= 1, 'completed loads leave only the transition fallback timer');
    }
    host.load('RImage', 'https://wallpaper-a.localhost/pending-on-close.png');
    host.close();
    assert.equal(host.container.children.length, 0); assert.equal(host.timers.size, 0);
    for (const element of host.elements) for (const handlers of element.listeners.values()) assert.equal(handlers.size, 0, 'remove media/animation handlers on release');
    host.load('RImage', 'https://wallpaper-a.localhost/after-close.png');
    assert.equal(host.container.children.length, 0, 'closed pages cannot restart loading');

    const decodeFailure = player();
    const preservedImage = decodeFailure.load('RImage', 'https://wallpaper-a.localhost/previous.png');
    await ready(preservedImage);
    const badImage = decodeFailure.load('RImage', 'https://wallpaper-a.localhost/decode-error.png', 'decode-error');
    badImage.children[0].decoding = Promise.reject(Error('Image decode failed'));
    await ready(badImage);
    assert.equal(decodeFailure.current(), preservedImage, 'decode failure retains the previous visible content');
    assert.deepEqual(decodeFailure.messages.at(-1), { type: 'wallpaperUpdate', requestId: 'decode-error', success: false });
    assert.equal(decodeFailure.timers.size, 0);
    decodeFailure.close();

    const rejecting = player();
    const rejectedVideo = rejecting.load('RVideo', 'https://wallpaper-a.localhost/blocked.mp4');
    rejectedVideo.children[0].rejectPlayback = true;
    await ready(rejectedVideo); await Promise.resolve();
    assert.equal(rejecting.current(), rejectedVideo, 'play rejection is observed without discarding the ready frame');
    rejecting.close();
    console.log('Player content: readiness, cross-type transitions, failure/timeout retention, playback state, superseded loads and disposal passed.');
}

async function webPlayback() {
    const host = player();
    host.run('playbackChanged(true)');
    const web = host.load('RWeb', 'https://wallpaper-a.localhost/flow/index.html');
    await ready(web);
    const frame = web.children[0];
    assert.deepEqual(frame.frameMessages, [{ message: { type: 'virtualpaper-playback', paused: true }, origin: 'https://wallpaper-a.localhost' }], 'a new Web document receives the current pause state');
    host.run('playbackChanged(false)');
    assert.equal(frame.frameMessages.at(-1).message.paused, false);
    host.run('playbackChanged(true); play()');
    assert.equal(frame.frameMessages.at(-1).message.paused, false, 'the direct play entry also resumes an iframe');
    const next = host.load('RWeb', 'https://wallpaper-b.localhost/next/index.html');
    host.run('playbackChanged(true)');
    assert.equal(next.children[0].frameMessages.length, 0, 'do not send state before the pending document has loaded its listener');
    await ready(next);
    assert.deepEqual(next.children[0].frameMessages.at(-1), { message: { type: 'virtualpaper-playback', paused: true }, origin: 'https://wallpaper-b.localhost' });
    const previousCount = frame.frameMessages.length;
    host.run('playbackChanged(false)');
    assert.equal(frame.frameMessages.length, previousCount, 'retiring documents must not receive new playback commands');
    host.close();
}

function luminousFlow() {
    const source = fs.readFileSync(path.resolve(__dirname, '../../resources/tools/BuiltInWallpapers/luminous-flow.html'), 'utf8');
    const packaged = fs.readFileSync(path.resolve(__dirname, '../../resources/BuiltInWallpapers/vp-luminous-flow/index.html'), 'utf8');
    assert.equal(source.replace(/\r\n/g, '\n'), packaged.replace(/\r\n/g, '\n'), 'the authored and shipped Web wallpaper must stay synchronized');
    function wallpaper(embedded) {
        const events = new Map(), frames = new Map();
        let id = 0, clock = 0;
        const gradient = { addColorStop() {} };
        const context = new Proxy({ createRadialGradient: () => gradient, createLinearGradient: () => gradient }, { get: (object, key) => object[key] ?? (() => {}) });
        const canvas = { getContext: () => context }, document = { hidden: false, querySelector: () => canvas, addEventListener: (name, callback) => events.set(name, callback) };
        const window = {}, parent = embedded ? {} : window;
        const reduced = { matches: true, addEventListener: (name, callback) => events.set('reduced', callback) };
        const sandbox = vm.createContext({ window, parent, document, innerWidth: 960, innerHeight: 540, devicePixelRatio: 1,
            matchMedia: () => reduced, addEventListener: (name, callback) => events.set(name, callback),
            requestAnimationFrame: callback => { frames.set(++id, callback); return id; }, cancelAnimationFrame: key => frames.delete(key) });
        vm.runInContext(source.match(/<script>([\s\S]*?)<\/script>/)[1], sandbox);
        return { frames, events, document, parent, run: script => vm.runInContext(script, sandbox),
            step() { clock += 20; const callbacks = [...frames.values()]; frames.clear(); callbacks.forEach(callback => callback(clock)); },
            message(data, sender = parent) { events.get('message')({ source: sender, data }); } };
    }
    const standalone = wallpaper(false);
    assert.equal(standalone.frames.size, 0, 'standalone pages still honor system reduced-motion');
    standalone.events.get('pointerdown')({ clientX: 200, clientY: 200 });
    assert.equal(standalone.run('particles.length'), 0);
    standalone.run('window.play()'); standalone.step(); standalone.step();
    assert.ok(standalone.run('time') > 0, 'an explicit play command takes precedence over the system UI animation setting');

    const hosted = wallpaper(true);
    hosted.step(); hosted.step();
    assert.ok(hosted.run('time') > 0, 'the embedded wallpaper animates even when system UI animations are disabled');
    hosted.message({ type: 'virtualpaper-playback', paused: true }, {});
    hosted.message({ type: 'other', paused: true });
    hosted.message({ type: 'virtualpaper-playback', paused: 'true' });
    assert.equal(hosted.run('paused'), false, 'ignore unrelated senders and malformed commands');
    hosted.message({ type: 'virtualpaper-playback', paused: true });
    const pausedAt = hosted.run('time'); hosted.step();
    assert.equal(hosted.run('time'), pausedAt); assert.equal(hosted.frames.size, 0);
    hosted.message({ type: 'virtualpaper-playback', paused: false }); hosted.step(); hosted.step();
    assert.ok(hosted.run('time') > pausedAt);
    hosted.events.get('pointerdown')({ clientX: 200, clientY: 200 });
    assert.ok(hosted.run('particles.length') > 0, 'pointer effects work during active embedded playback');
    hosted.document.hidden = true; hosted.events.get('visibilitychange')();
    assert.equal(hosted.frames.size, 0, 'hidden documents still stop scheduling animation frames');
}

async function transitions() {
    for (const [effect, animationName] of [[1, 'fadeOut'], [2, 'slideOut'], [3, 'zoomOut']]) {
        const host = player();
        const old = host.load('RVideo', 'old.mp4'); await ready(old);
        const middle = host.load('RImage', 'middle.png', 'middle', { effect, durationMs: 800 }); await ready(middle);
        const oldVideo = old.children[0];
        assert.equal(oldVideo.muted, true, 'the retiring video must lose audio immediately');
        assert.equal(oldVideo.pauseCalls, 0, 'keep the retiring frame alive until transition completion');
        old.emit('animationend', { target: oldVideo, animationName });
        assert.ok(old.parent, 'media animations must not complete the container transition');

        // A third request interrupts the animation, releases the oldest media and settles the visible content.
        const latest = host.load('RWeb', 'latest.html', 'latest', { effect, durationMs: 900 });
        assert.equal(old.parent, null);
        assert.equal(oldVideo.pauseCalls, 1); assert.equal(oldVideo.loadCalls, 1); assert.equal(oldVideo.src, '');
        assert.equal(old.listeners.get('animationend').size, 0);
        assert.equal(host.current(), middle); assert.equal(middle.className, 'content');
        await ready(latest);
        old.emit('animationend', { animationName });
        assert.ok(middle.parent, 'a stale event cannot remove the next retiring wallpaper');
        middle.emit('animationend', { animationName });
        assert.equal(middle.parent, null); assert.equal(host.timers.size, 0);
        assert.deepEqual(host.messages.filter(message => message.requestId !== null).map(message => message.requestId), ['middle', 'latest']);
        host.close();
        assert.equal(host.container.children.length, 0); assert.equal(host.timers.size, 0);
        for (const element of host.elements) for (const handlers of element.listeners.values())
            assert.equal(handlers.size, 0, 'interruptions and close must release every media/animation listener');
    }

    const snapshot = player();
    const original = snapshot.load('RImage', 'original.png'); await ready(original);
    snapshot.run(`const options = { effect: 2, durationMs: 700, easing: 3 };
        resourceLoad('RImage', 'pending.png', 'snapshot', options);
        options.effect = 0; options.durationMs = 0; options.easing = 1;`);
    const pending = snapshot.container.children.at(-1);
    assert.equal(snapshot.current(), original, 'loading must retain the original wallpaper');
    await ready(pending);
    assert.equal(pending.className, 'content slide-in');
    assert.equal(pending.style.animationDuration, '700ms');
    assert.equal(pending.style.animationTimingFunction, 'ease-out', 'one load keeps its own transition snapshot');
    snapshot.close();
    assert.equal(snapshot.timers.size, 0);

    for (const [effect, name] of [[1, 'fade'], [2, 'slide'], [3, 'zoom']]) {
        for (const [easing, css] of ['ease-in-out', 'linear', 'ease-in', 'ease-out'].entries()) {
            const host = player();
            const first = host.load('RImage', 'first.png', null, { effect: 0, durationMs: 0 });
            await ready(first);
            assert.equal(first.className, 'content fade-in', 'startup keeps the existing default even when transitions are off');
            assert.equal(first.style.animationDuration, undefined);
            const next = host.load('RVideo', 'next.mp4', 'configured', { effect, durationMs: 1200, easing });
            await ready(next);
            assert.equal(next.className, `content ${name}-in`);
            assert.equal(first.className, `content ${name}-out`);
            assert.equal(next.style.animationDuration, '1200ms');
            assert.equal(first.style.animationTimingFunction, css);
            assert.equal(host.messages.at(-1).success, true, 'content readiness does not wait for the animation');
            host.run('updateDimensions(100, 100); startParallax()');
            host.move({ clientX: 70, clientY: 80 });
            assert.match(next.children[0].style.transform, /rotateX/);
            assert.equal(next.style.transform, undefined, 'parallax cannot replace the transition transform');
            first.emit('animationend', { animationName: 'unrelated' });
            assert.ok(first.parent);
            host.tick(1299);
            assert.ok(first.parent, 'cleanup timeout follows the selected duration');
            host.tick(1);
            assert.equal(first.parent, null);
            const pending = host.load('RWeb', 'pending.html', 'pending', { effect: 2, durationMs: 300 });
            assert.equal(next.className, 'content', 'rapid switching settles the previous entering animation');
            assert.equal(next.style.animationDuration, '');
            pending.children[0].emit('error');
            assert.equal(host.current(), next, 'failed replacements preserve the current content');
            host.close();
            assert.equal(host.timers.size, 0);
        }
    }
    for (const options of [{ effect: 0, durationMs: 500 }, { effect: 3, durationMs: 0 }, { effect: 2, durationMs: -20 }]) {
        const host = player();
        const old = host.load('RWeb', 'old.html'); await ready(old);
        const next = host.load('RImage', 'next.png', 'immediate', options); await ready(next);
        assert.equal(next.className, 'content');
        assert.equal(old.parent, null); assert.equal(old.children[0].src, 'about:blank');
        assert.equal(host.timers.size, 0, 'disabled transitions do not retain content or timers');
        host.close();
    }
    const invalid = player();
    const first = invalid.load('RImage', 'first.png'); await ready(first);
    const next = invalid.load('RImage', 'second.png', 'invalid', { effect: 'slide', durationMs: 100000, easing: 'injected-css' });
    await ready(next);
    assert.equal(next.className, 'content fade-in');
    assert.equal(next.style.animationDuration, '5000ms');
    assert.equal(next.style.animationTimingFunction, 'ease-in-out');
    first.emit('animationend', { animationName: 'fadeOut' });
    assert.equal(first.parent, null); assert.equal(invalid.timers.size, 0);
    assert.deepEqual(JSON.parse(invalid.run('JSON.stringify(normalizeTransition({ effect: -1, durationMs: NaN, easing: 99 }))')),
        { effect: 1, durationMs: 500, easing: 0 });
    invalid.close();
    const html = fs.readFileSync(path.join(root, 'default.html'), 'utf8');
    for (const name of ['fade', 'slide', 'zoom']) {
        assert.match(html, new RegExp(`\\.${name}-in\\s*\\{`));
        assert.match(html, new RegExp(`@keyframes ${name}Out\\s*\\{`));
    }
}

module.exports = run;
if (require.main === module) run().catch(error => { console.error(error); process.exitCode = 1; });
