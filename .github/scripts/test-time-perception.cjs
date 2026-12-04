// Exercise the shipped time filter without starting a browser or desktop app.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const root = path.resolve(__dirname, '../..');
const minute = 60000, midnight = new Date(2026, 5, 21).getTime();
let now = midnight, nextTimer = 0;
const timers = new Map(), media = { tagName: 'IMG', style: {} };
const content = { style: {}, querySelector: () => media };
const svgNodes = [], svgRoots = [];
function createSvgNode(name) {
    const node = { name, attributes: {}, style: {}, children: [], writes: 0,
        setAttribute(key, value) { this.attributes[key] = value; this.writes++; },
        appendChild(child) { this.children.push(child); },
    };
    svgNodes.push(node);
    return node;
}
class Clock extends Date { static now() { return now; } }
const context = vm.createContext({ Date: Clock, console: { log() {}, warn() {}, error() {} },
    document: { querySelector: () => null, getElementById: () => content,
        createElementNS: (_, name) => createSvgNode(name), body: { appendChild(node) { svgRoots.push(node); } } },
    setInterval(handler) { timers.set(++nextTimer, handler); return nextTimer; },
    clearInterval(id) { timers.delete(id); },
});
vm.runInContext(fs.readFileSync(path.join(root, 'src/VirtualPaper.PlayerWeb.Core/PLAYER_Web/js/base.js'), 'utf8'), context);
const phases = {
    night: { brightness: -0.4, hue: -8, saturate: -0.2, warmth: -0.5 },
    dawn: { brightness: 0.05, hue: 2, saturate: 0.1, warmth: 0.25 },
    day: { brightness: 0, hue: 0, saturate: 0, warmth: 0 },
    dusk: { brightness: -0.15, hue: 8, saturate: 0.2, warmth: 0.75 },
};
const at = minutes => midnight + minutes * minute;
function sample(minutes, transition = 30, sunrise = 360, sunset = 1080, values = phases) {
    return JSON.parse(vm.runInContext(`JSON.stringify(calcPhaseTarget(${at(minutes)},${at(sunrise)},${at(sunset)},${JSON.stringify(values)},${transition * minute}))`, context));
}
function near(actual, expected, message) {
    for (const key of ['brightness', 'hue', 'saturate', 'warmth'])
        assert.ok(Math.abs((actual[key] ?? 0) - (expected[key] ?? 0)) < 1e-6, `${message}: ${key} ${actual[key]} != ${expected[key]}`);
}

// The two transition centers must reach their own configured phase, not an
// interpolation of only day and night. These assertions fail against the old code.
near(sample(360), phases.dawn, 'sunrise uses dawn');
near(sample(1080), phases.dusk, 'sunset uses dusk');
near(sample(720), phases.day, 'noon uses day');
near(sample(1320), phases.night, 'late evening uses night');
for (const [time, left, right] of [
    [345, phases.night, phases.dawn], [375, phases.dawn, phases.day],
    [1065, phases.day, phases.dusk], [1095, phases.dusk, phases.night],
]) {
    const middle = Object.fromEntries(Object.keys(left).map(key => [key, (left[key] + right[key]) / 2]));
    near(sample(time), middle, `half transition at ${time}`);
}
for (const boundary of [330, 360, 390, 1050, 1080, 1110])
    near(sample(boundary - 1e-5), sample(boundary + 1e-5), `continuous at ${boundary}`);
near(sample(359, 0), phases.night, 'zero transition before sunrise');
near(sample(360, 0), phases.day, 'zero transition starts day');
near(sample(1080, 0), phases.night, 'zero transition starts night');
near(sample(360, 120, 360, 420), phases.dawn, 'short day sunrise');
near(sample(390, 120, 360, 420), phases.day, 'overlapping windows meet at day');
near(sample(420, 120, 360, 420), phases.dusk, 'short day sunset');
for (let time = 0; time < 1440; time++) {
    const result = sample(time);
    assert.ok(Object.values(result).every(Number.isFinite), `finite daily sample ${time}`);
}
const clipped = JSON.parse(vm.runInContext('JSON.stringify(lerpPhase({brightness:0,hue:220,saturate:0},{brightness:0,hue:0,saturate:0},0.5))', context));
assert.equal(clipped.hue, 15, 'clamp phase hue before interpolation so it does not stay pinned at the limit');
assert.equal(clipped.warmth, 0, 'legacy phase objects without warmth keep a neutral white balance');
const clippedWarmth = JSON.parse(vm.runInContext('JSON.stringify(lerpPhase({brightness:0,hue:0,saturate:0,warmth:10},{brightness:0,hue:0,saturate:0,warmth:0},0.5))', context));
assert.equal(clippedWarmth.warmth, 0.5, 'warmth is bounded before interpolation');

// Timing adds offsets to the user's settings and turning it off restores them.
const config = { enabled: true, sunrise: '06:00', sunset: '18:00', transitionMinutes: 30, phases };
now = at(360);
vm.runInContext("propertyListener('Saturation',1.2); propertyListener('Hue',42); propertyListener('Brightness',0.8); propertyListener('Contrast',1.1);", context);
assert.equal(svgNodes.length, 0, 'ordinary wallpaper allocates no time-tone filter');
vm.runInContext(`runTimePerception(${JSON.stringify(config)})`, context);
const dawnFilter = 'saturate(1.300) hue-rotate(44deg) brightness(0.850) contrast(1.1) url(#vp-time-tone)';
assert.equal(content.style.filter, dawnFilter);
assert.equal(svgRoots.length, 1);
const matrix = svgNodes.find(node => node.name === 'feColorMatrix');
function gains() {
    const values = matrix.attributes.values.split(/\s+/).map(Number);
    assert.equal(values.length, 20);
    assert.ok(values.every(Number.isFinite));
    assert.deepEqual(values.slice(15), [0, 0, 0, 1, 0], 'alpha is unchanged');
    const rgb = [values[0], values[6], values[12]];
    assert.ok(rgb.every(value => value > 0 && value <= 1), 'channel gains cannot clip highlights');
    return rgb;
}
assert.ok(gains()[0] > gains()[2], 'dawn warms the image rather than rotating all hues');
const writes = matrix.writes;
vm.runInContext('applyFilter(); applyFilter()', context);
assert.equal(matrix.writes, writes, 'unchanged warmth does not rewrite the matrix per input event');
assert.equal(timers.size, 1);
vm.runInContext(`runTimePerception(${JSON.stringify(config)})`, context);
assert.equal(timers.size, 1, 'restarting replaces its old interval');
now = at(1440 + 360);
vm.runInContext('tickTimePerception()', context);
assert.equal(content.style.filter, dawnFilter, 'next-day sunrise follows the new date');
now = at(1320);
vm.runInContext('tickTimePerception()', context);
assert.ok(gains()[2] > gains()[0], 'night uses a cool white balance');
for (const value of [-100, 100, Number.NaN]) {
    vm.runInContext(`tpWarmth = ${value}; applyFilter()`, context);
    gains();
}
assert.equal(svgRoots.length, 1, 'phase changes reuse a single SVG filter');
vm.runInContext('runTimePerception({enabled:false})', context);
assert.equal(timers.size, 0, 'disabled time perception releases its interval');
assert.equal(content.style.filter, 'saturate(1.200) hue-rotate(42deg) brightness(0.800) contrast(1.1)');
const legacy = JSON.parse(JSON.stringify(config));
for (const phase of Object.values(legacy.phases)) delete phase.warmth;
vm.runInContext(`runTimePerception(${JSON.stringify(legacy)})`, context);
assert.ok(!content.style.filter.includes('url('), 'legacy configurations use no warmth filter');
vm.runInContext('runTimePerception({enabled:false})', context);

// Both hosts must send the same bounded offsets; a value such as 220 degrees
// describes an absolute hue, not the small hue rotation this filter accepts.
const hostPaths = ['src/VirtualPaper.PlayerWeb/Form1.cs', 'src/VirtualPaper.PlayerWeb.Core/WebView/Pages/PageWithPlaying.xaml.cs'];
const configs = hostPaths.map(file => [...fs.readFileSync(path.join(root, file), 'utf8').matchAll(
    /(night|dawn|day|dusk)\s*=\s*new\s*\{\s*brightness\s*=\s*([-\d.]+),\s*hue\s*=\s*([-\d.]+),\s*saturate\s*=\s*([-\d.]+),\s*warmth\s*=\s*([-\d.]+)\s*\}/g
)].map(([, name, brightness, hue, saturate, warmth]) => [name, +brightness, +hue, +saturate, +warmth]));
assert.equal(configs[0].length, 4);
assert.deepEqual(configs[0], configs[1], 'hosts share the same phase defaults');
assert.ok(configs[0].every(([, , hue]) => Math.abs(hue) <= 30), 'default time hue stays within the supported offset range');
assert.ok(configs[0].every(([, , hue, , warmth]) => hue === 0 && Math.abs(warmth) <= 1));
const defaults = Object.fromEntries(configs[0].map(([name, , , , warmth]) => [name, warmth]));
assert.ok(defaults.night < 0 && defaults.day === 0 && defaults.dusk > defaults.dawn && defaults.dawn > 0);
console.log('Time perception: four phases, white balance, boundaries, legacy/user settings, SVG reuse and timer cleanup passed.');
