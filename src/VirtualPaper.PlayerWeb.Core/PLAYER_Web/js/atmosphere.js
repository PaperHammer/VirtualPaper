// A viewport overlay shared by image, video, depth-image and iframe wallpapers.
// Effect definitions live in effects/. This file owns the canvas and playback lifecycle.
(() => {
    'use strict';
    const effects = window.vpAtmosphereEffects.presets;
    let preset = 0, style = 0, intensity = 50, paused = false, disposed = false;
    let canvas = null, ctx = null, frame = null, lastTime = null;
    let width = 1, height = 1, elapsed = 0;
    let particles = [], sprite = null;
    let audioReactive = false, audioPeak = 0, audioRms = 0, audioAverage = 0;
    let spectrumAvailable = false, bass = 0, mid = 0, treble = 0, pendingOnset = 0, lastOnsetSequence = null;
    const audio = { level: 0, bass: 0, mid: 0, treble: 0, pulse: 0, trigger: false, sequence: 0 };
    const audioEnvelopes = ['level', 'bass', 'mid', 'treble', 'pulse'];
    const unit = value => Number.isFinite(value) ? Math.max(0, Math.min(1, value)) : 0;
    const smooth = (value, target, dt, attack, release) => value + (target - value) * (1 - Math.exp(-dt / (target > value ? attack : release)));
    const frameInterval = 1000 / 30;
    const enabled = () => !disposed && preset !== 0 && intensity > 0;

    function createParticles() {
        particles = effects[preset]?.createParticles(intensity, style) ?? [];
    }

    function resize() {
        if (!canvas) return;
        width = Math.max(1, window.innerWidth);
        height = Math.max(1, window.innerHeight);
        // Bound fill cost on high-DPI / 4K screens while keeping source rendering intact.
        const pixelRatio = Math.min(window.devicePixelRatio || 1, 1.5, 2560 / width, 1440 / height);
        canvas.width = Math.max(1, Math.round(width * pixelRatio));
        canvas.height = Math.max(1, Math.round(height * pixelRatio));
        ctx.setTransform(pixelRatio, 0, 0, pixelRatio, 0, 0);
        draw(0);
    }

    function ensureCanvas() {
        if (canvas) return true;
        if (!document.body) return false;
        const overlay = document.createElement('canvas');
        const context = overlay.getContext('2d');
        if (!context) return false;
        overlay.id = 'vp-atmosphere';
        overlay.setAttribute('aria-hidden', 'true');
        overlay.style.cssText = 'position:fixed;inset:0;width:100%;height:100%;pointer-events:none;z-index:2147483647;';
        canvas = overlay;
        ctx = context;
        document.body.appendChild(canvas);
        sprite = effects[preset].createSprite?.(style) ?? null;
        resize();
        return true;
    }

    function stop() {
        if (frame !== null) cancelAnimationFrame(frame);
        frame = null;
        lastTime = null;
    }

    function releaseCanvas() {
        canvas?.remove();
        canvas = ctx = sprite = null;
    }

    function sync() {
        stop();
        if (!enabled()) {
            releaseCanvas();
            particles = [];
            return;
        }
        if (!ensureCanvas() || paused || document.hidden) return;
        frame = requestAnimationFrame(tick);
    }

    function tick(now) {
        frame = null;
        if (!enabled() || paused || document.hidden) return;
        if (lastTime === null) lastTime = now;
        const delta = now - lastTime;
        if (delta >= frameInterval) {
            // Resuming or a slow renderer must not advance particles across the screen.
            draw(Math.min(delta / 1000, 0.1));
            lastTime = now - delta % frameInterval;
        }
        frame = requestAnimationFrame(tick);
    }

    function draw(dt) {
        // 公共层只平滑特征，具体视觉行为由各效果处理，不统一改变速度、大小或透明度
        const target = audioReactive ? Math.min(1, audioRms * 2.2 + audioPeak * 0.2) : 0;
        audio.level = smooth(audio.level, target, dt, .08, .3);
        audioAverage += (target - audioAverage) * (1 - Math.exp(-dt / 0.8));
        // 旧后端只有音量时保留柔和回退；新后端用频谱瞬态序号，避免同一事件每帧重复触发
        const fallback = audioReactive && !spectrumAvailable ? Math.min(1, Math.max(0, target - audioAverage - .025) / Math.max(.12, audioAverage * .65)) : 0;
        audio.trigger = audioReactive && pendingOnset > .15;
        if (audio.trigger) audio.sequence++;
        audio.pulse = Math.max(audio.pulse * Math.exp(-dt / .25), audioReactive ? pendingOnset : 0);
        if (!spectrumAvailable) audio.pulse = smooth(audio.pulse, fallback, dt, .025, .22);
        pendingOnset = 0;
        audio.bass = smooth(audio.bass, audioReactive ? (spectrumAvailable ? bass : target) : 0, dt, .08, .45);
        audio.mid = smooth(audio.mid, audioReactive ? (spectrumAvailable ? mid : target) : 0, dt, .12, .4);
        audio.treble = smooth(audio.treble, audioReactive ? (spectrumAvailable ? treble : target) : 0, dt, .025, .16);
        for (const key of audioEnvelopes) if (audio[key] < .0001) audio[key] = 0;
        elapsed += dt;
        ctx.clearRect(0, 0, width, height);
        const scale = Math.min(width, height) / 1080;
        const opacity = 0.45 + intensity / 200;
        effects[preset].draw(ctx, particles, { dt, elapsed, width, height, scale, opacity, style, audio }, sprite);
        ctx.globalAlpha = 1;
    }

    function onVisibilityChanged() { if (document.hidden) { pendingOnset = audio.pulse = 0; } sync(); }
    function dispose() {
        disposed = true;
        stop();
        releaseCanvas();
        particles = [];
        audioPeak = audioRms = audioAverage = pendingOnset = 0;
        audio.level = audio.bass = audio.mid = audio.treble = audio.pulse = 0;
        window.removeEventListener('resize', resize);
        document.removeEventListener('visibilitychange', onVisibilityChanged);
        document.removeEventListener('DOMContentLoaded', sync);
        window.removeEventListener('pagehide', dispose);
    }

    window.vpAtmosphere = {
        setAudioReactive(value) {
            if (disposed) return;
            audioReactive = Boolean(value);
            if (!audioReactive) { pendingOnset = 0; lastOnsetSequence = null; }
        },
        setAudioLevels(peak, rms, features) {
            if (disposed) return;
            audioPeak = unit(peak); audioRms = unit(rms);
            spectrumAvailable = features?.isAvailable === true;
            bass = unit(features?.bass); mid = unit(features?.mid); treble = unit(features?.treble);
            if (spectrumAvailable && Number.isInteger(features.onsetSequence) && features.onsetSequence >= 0) {
                const sequence = features.onsetSequence;
                if (sequence !== lastOnsetSequence && (lastOnsetSequence !== null || sequence !== 0)
                    && audioReactive && enabled() && !paused && !document.hidden)
                    pendingOnset = Math.max(pendingOnset, unit(features.onset));
                lastOnsetSequence = sequence;
            } else { lastOnsetSequence = null; pendingOnset = 0; }
        },
        setPreset(value) {
            if (disposed) return;
            const next = Number.isInteger(value) && effects[value] ? value : 0;
            if (preset === next) return;
            pendingOnset = audio.pulse = 0;
            preset = next;
            releaseCanvas();
            createParticles();
            sync();
        },
        setStyle(value) {
            if (disposed) return;
            const next = Number.isInteger(value) && value >= 0 && value <= 1 ? value : 0;
            if (style === next) return;
            style = next;
            releaseCanvas();
            createParticles();
            sync();
        },
        setIntensity(value) {
            if (disposed || !Number.isFinite(value)) return;
            const next = Math.max(0, Math.min(100, value));
            if (intensity === next) return;
            intensity = next;
            createParticles();
            sync();
        },
        setPaused(value) {
            const next = Boolean(value);
            if (paused === next) return;
            paused = next;
            if (paused) pendingOnset = audio.pulse = 0;
            sync();
        },
        dispose,
    };
    window.addEventListener('resize', resize);
    window.addEventListener('pagehide', dispose);
    document.addEventListener('visibilitychange', onVisibilityChanged);
    document.addEventListener('DOMContentLoaded', sync);
})();
