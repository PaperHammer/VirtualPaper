// A viewport overlay shared by image, video, depth-image and iframe wallpapers.
// Effect definitions live in effects/. This file owns the canvas and playback lifecycle.
(() => {
    'use strict';
    const effects = window.vpAtmosphereEffects.presets;
    let preset = 0, style = 0, intensity = 50, paused = false, disposed = false;
    let canvas = null, ctx = null, frame = null, lastTime = null;
    let width = 1, height = 1, elapsed = 0;
    let particles = [], sprite = null;
    let audioReactive = false, spectrumEnabled = false, audioPeak = 0, audioRms = 0, audioAverage = 0;
    let spectrumAvailable = false, bass = 0, mid = 0, treble = 0, pendingOnset = 0, lastOnsetSequence = null;
    let detailedSpectrum = false, pendingSpectrumOnset = 0;
    const audio = { level: 0, bass: 0, mid: 0, treble: 0, pulse: 0, trigger: false, sequence: 0 };
    // 频谱独立消费同一份特征，不要求同时启用氛围的“随音乐律动”
    const spectrumAudio = { bass: 0, mid: 0, treble: 0, pulse: 0 };
    // 固定长度缓冲在收包、绘制时复用；旧消息没有频谱时归零，不用总音量伪造频段
    const spectrumInput = new Float32Array(32), spectrumLevels = new Float32Array(32);
    audio.spectrum = spectrumLevels;
    const spectrumSettings = { position: 0, size: 60, color: 0, sensitivity: 100, style: 0, intensity: 50 };
    const audioEnvelopes = ['level', 'bass', 'mid', 'treble', 'pulse'];
    const unit = value => Number.isFinite(value) ? Math.max(0, Math.min(1, value)) : 0;
    const smooth = (value, target, dt, attack, release) => value + (target - value) * (1 - Math.exp(-dt / (target > value ? attack : release)));
    const frameInterval = 1000 / 30;
    const spectrumListening = () => spectrumEnabled && spectrumSettings.intensity > 0 && spectrumSettings.sensitivity > 0 && detailedSpectrum;
    const enabled = () => !disposed && ((preset !== 0 && intensity > 0) || (spectrumEnabled && spectrumSettings.intensity > 0));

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
        sprite = effects[preset]?.createSprite?.(style) ?? null;
        resize();
        return true;
    }

    function stop() {
        if (frame !== null) cancelAnimationFrame(frame);
        frame = null;
        lastTime = null;
    }

    function releaseCanvas() {
        window.vpAtmosphereEffects.spectrum.reset(ctx);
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
        const spectrumActive = spectrumListening();
        spectrumAudio.bass = smooth(spectrumAudio.bass, spectrumActive ? bass : 0, dt, .06, .3);
        spectrumAudio.mid = smooth(spectrumAudio.mid, spectrumActive ? mid : 0, dt, .08, .25);
        spectrumAudio.treble = smooth(spectrumAudio.treble, spectrumActive ? treble : 0, dt, .025, .16);
        spectrumAudio.pulse = spectrumActive ? Math.max(spectrumAudio.pulse * Math.exp(-dt / .22), pendingSpectrumOnset) : 0;
        if (!spectrumAvailable) audio.pulse = smooth(audio.pulse, fallback, dt, .025, .22);
        pendingOnset = pendingSpectrumOnset = 0;
        audio.bass = smooth(audio.bass, audioReactive ? (spectrumAvailable ? bass : target) : 0, dt, .08, .45);
        audio.mid = smooth(audio.mid, audioReactive ? (spectrumAvailable ? mid : target) : 0, dt, .12, .4);
        audio.treble = smooth(audio.treble, audioReactive ? (spectrumAvailable ? treble : target) : 0, dt, .025, .16);
        for (const key of audioEnvelopes) if (audio[key] < .0001) audio[key] = 0;
        const bandAttack = 1 - Math.exp(-dt / .035), bandRelease = 1 - Math.exp(-dt / .2);
        for (let i = 0; i < spectrumLevels.length; i++) {
            const target = spectrumEnabled ? spectrumInput[i] : 0;
            spectrumLevels[i] += (target - spectrumLevels[i]) * (target > spectrumLevels[i] ? bandAttack : bandRelease);
            if (spectrumLevels[i] < .0001) spectrumLevels[i] = 0;
        }
        elapsed += dt;
        ctx.clearRect(0, 0, width, height);
        const scale = Math.min(width, height) / 1080;
        const opacity = 0.45 + intensity / 200;
        const view = { dt, elapsed, width, height, scale, opacity, style, audio, spectrumSettings, spectrumAudio };
        if (preset !== 0 && intensity > 0) effects[preset].draw(ctx, particles, view, sprite);
        if (spectrumEnabled && spectrumSettings.intensity > 0) window.vpAtmosphereEffects.spectrum.draw(ctx, null, view);
        ctx.globalAlpha = 1;
    }

    function onVisibilityChanged() { if (document.hidden) { pendingOnset = pendingSpectrumOnset = audio.pulse = spectrumAudio.pulse = 0; } sync(); }
    function resetSpectrum(clearInput = false) {
        if (clearInput) { spectrumInput.fill(0); detailedSpectrum = false; }
        spectrumLevels.fill(0); pendingSpectrumOnset = 0;
        spectrumAudio.bass = spectrumAudio.mid = spectrumAudio.treble = spectrumAudio.pulse = 0;
        window.vpAtmosphereEffects.spectrum.reset(ctx);
    }
    function clearPausedSpectrum() {
        // 暂停期间没有绘制帧；撤回许可或关闭律动时也要清掉已显示的柱条，不等待恢复播放
        if (!canvas || (!paused && !document.hidden)) return;
        spectrumLevels.fill(0);
        // 两层共用画布，重新画静止的氛围层，不能在清频谱时连它一起擦掉
        draw(0);
    }
    function dispose() {
        disposed = true;
        stop();
        releaseCanvas();
        particles = [];
        audioPeak = audioRms = audioAverage = pendingOnset = 0;
        audio.level = audio.bass = audio.mid = audio.treble = audio.pulse = 0;
        resetSpectrum(true);
        window.removeEventListener('resize', resize);
        document.removeEventListener('visibilitychange', onVisibilityChanged);
        document.removeEventListener('DOMContentLoaded', sync);
        window.removeEventListener('pagehide', dispose);
    }

    window.vpAtmosphere = {
        setAudioReactive(value) {
            if (disposed) return;
            audioReactive = Boolean(value);
            if (!audioReactive) { pendingOnset = 0; if (!spectrumEnabled) lastOnsetSequence = null; }
        },
        setSpectrumEnabled(value) {
            if (disposed || spectrumEnabled === Boolean(value)) return;
            spectrumEnabled = Boolean(value);
            if (!spectrumEnabled) { resetSpectrum(true); clearPausedSpectrum(); }
            sync();
        },
        setAudioLevels(peak, rms, features) {
            if (disposed) return;
            audioPeak = unit(peak); audioRms = unit(rms);
            spectrumAvailable = features?.isAvailable === true;
            bass = unit(features?.bass); mid = unit(features?.mid); treble = unit(features?.treble);
            const bands = spectrumAvailable && Array.isArray(features.spectrum) && features.spectrum.length === spectrumInput.length
                ? features.spectrum : null;
            detailedSpectrum = bands !== null;
            for (let i = 0; i < spectrumInput.length; i++) spectrumInput[i] = unit(bands?.[i]);
            // 撤回许可、断连或旧消息没有频段时，立即清除显示包络和短时地形历史
            if (!bands) { resetSpectrum(); clearPausedSpectrum(); }
            if (spectrumAvailable && Number.isInteger(features.onsetSequence) && features.onsetSequence >= 0) {
                const sequence = features.onsetSequence;
                if (sequence !== lastOnsetSequence && (lastOnsetSequence !== null || sequence !== 0)
                    && enabled() && !paused && !document.hidden) {
                    if (audioReactive) pendingOnset = Math.max(pendingOnset, unit(features.onset));
                    if (spectrumListening()) pendingSpectrumOnset = Math.max(pendingSpectrumOnset, unit(features.onset));
                }
                lastOnsetSequence = sequence;
            } else { lastOnsetSequence = null; pendingOnset = pendingSpectrumOnset = 0; }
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
        setSpectrumOption(name, value) {
            if (disposed || !Number.isFinite(value)) return;
            switch (name) {
                case 'SpectrumPosition': spectrumSettings.position = Math.max(0, Math.min(2, Math.round(value))); break;
                case 'SpectrumSize': spectrumSettings.size = Math.max(20, Math.min(100, value)); break;
                case 'SpectrumColor': spectrumSettings.color = Math.max(0, Math.min(7, Math.round(value))); break;
                case 'SpectrumSensitivity':
                    spectrumSettings.sensitivity = Math.max(0, Math.min(200, value));
                    if (spectrumSettings.sensitivity === 0) resetSpectrum();
                    break;
                case 'SpectrumStyle': {
                    const next = Math.max(0, Math.min(7, Math.round(value)));
                    if (next !== spectrumSettings.style) window.vpAtmosphereEffects.spectrum.reset(ctx);
                    spectrumSettings.style = next;
                    break;
                }
                case 'SpectrumIntensity':
                    spectrumSettings.intensity = Math.max(0, Math.min(100, value));
                    if (spectrumSettings.intensity === 0) resetSpectrum();
                    sync(); break;
            }
            if (ctx && (paused || document.hidden)) draw(0);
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
            if (paused) pendingOnset = pendingSpectrumOnset = audio.pulse = spectrumAudio.pulse = 0;
            sync();
        },
        dispose,
    };
    window.addEventListener('resize', resize);
    window.addEventListener('pagehide', dispose);
    document.addEventListener('visibilitychange', onVisibilityChanged);
    document.addEventListener('DOMContentLoaded', sync);
})();
