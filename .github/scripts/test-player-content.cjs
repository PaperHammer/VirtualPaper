// Lifecycle assertions for the shipped default player; no browser, GPU or third-party DOM package.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const root = path.resolve(__dirname, '../../src/VirtualPaper.PlayerWeb.Core/PLAYER_Web');

function player() {
    const elements = [], timers = new Map(), windowEvents = new Map(), errors = [], messages = [];
    let now = 0, timerId = 0;
    class Element {
        constructor(tag) {
            this.tagName = tag.toUpperCase(); this.children = []; this.style = {};
            this.listeners = new Map(); this.className = ''; this.id = ''; this.src = '';
            this.playCalls = 0; this.pauseCalls = 0; this.loadCalls = 0;
            this.readyState = 0; this.complete = false; this.naturalWidth = 0;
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
        createElement: tag => new Element(tag),
        getElementById: id => [...container.descendants()].find(item => item.id === id) ?? null,
        querySelector: selector => selector === '.root' ? container : container.querySelector(selector),
        addEventListener() {},
    };
    const sandbox = vm.createContext({ document,
        window: { addEventListener: (name, handler) => windowEvents.set(name, handler), chrome: { webview: { postMessage: message => messages.push(JSON.parse(JSON.stringify(message))) } } },
        console: { log() {}, warn() {}, error: message => errors.push(message) },
        setTimeout(handler, delay) { timers.set(++timerId, { handler, due: now + delay }); return timerId; },
        clearTimeout: id => timers.delete(id),
    });
    for (const script of ['js/base.js', 'js/default/run.js']) vm.runInContext(fs.readFileSync(path.join(root, script), 'utf8'), sandbox);
    return { document, container, elements, timers, errors, messages,
        run: script => vm.runInContext(script, sandbox),
        load(type, url, requestId = null) {
            vm.runInContext(`resourceLoad(${JSON.stringify(type)}, ${JSON.stringify(url)}, ${JSON.stringify(requestId)});`, sandbox);
            return container.children.at(-1);
        },
        current: () => document.getElementById('content'),
        tick(ms) { now += ms; for (const [id, timer] of [...timers]) if (timer.due <= now && timers.delete(id)) timer.handler(); },
        close: () => windowEvents.get('pagehide')(),
    };
}

async function ready(content) {
    const media = content.children[0];
    if (media.tagName === 'VIDEO') { media.readyState = 2; media.emit('loadeddata'); }
    else { media.naturalWidth = 100; media.emit('load'); }
    await Promise.resolve(); await Promise.resolve();
}

async function run() {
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

module.exports = run;
if (require.main === module) run().catch(error => { console.error(error); process.exitCode = 1; });
