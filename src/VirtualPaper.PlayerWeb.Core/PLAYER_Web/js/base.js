const templateFilter = "saturate(s#) hue-rotate(d#deg) brightness(b#) contrast(c#)";

let saturate = 0.0;
let hueRotate = 0;
let brightness = 0.0;
let contrast = 0.0
let newFit = "";
let curVideoElementId = null; // 存储当前视频元素的ID

// TimePerception 叠加的偏移量（不覆盖用户设置）
let tpBrightnessOffset = 0.0;
let tpHueOffset = 0;
let tpSaturateOffset = 0.0;
let tpWarmth = 0.0;
let tpToneMatrix = null;
let tpAppliedWarmth = null;

let tpIntervalId = null;
let tpConfig = null; // 存储 C# 下发的参数

function propertyListener(propertyType, val) {
    console.log('propertyType: ', propertyType, ', val: ', val)
    switch (propertyType) {
        case "ParallaxStrength":
            window.setParallaxStrength?.(Number(val));
            return;
        case "ParallaxAutoDrift":
            window.setParallaxAutoDrift?.(val === true || val === 'true');
            return;
        case "DepthOfField":
        case "DepthOfFieldStrength":
        case "DepthOfFieldFocus":
        case "DepthOfFieldRange":
            window.setDepthOfField?.(propertyType, val);
            return;
        case "DepthOfFieldGuide":
            window.setDepthOfFieldGuide?.(val === true || val === 'true');
            return;
        case "DepthOfFieldGuideDragging":
            window.setDepthOfFieldGuideDragging?.(val === true || val === 'true');
            return;
        case "Atmosphere":
            window.vpAtmosphere?.setPreset(Number(val));
            return;
        case "AtmosphereIntensity":
            window.vpAtmosphere?.setIntensity(Number(val));
            return;
        case "AtmosphereStyle":
            window.vpAtmosphere?.setStyle(Number(val));
            return;
        case "AtmosphereMusicReactive":
            window.vpAtmosphere?.setAudioReactive(val === true || val === 'true');
            return;
        case "SpectrumPosition":
        case "SpectrumSize":
        case "SpectrumColor":
        case "SpectrumSensitivity":
        case "SpectrumStyle":
        case "SpectrumIntensity":
            window.vpAtmosphere?.setSpectrumOption(propertyType, Number(val));
            return;
        case "SpectrumEnabled":
            window.vpAtmosphere?.setSpectrumEnabled(val === true || val === 'true');
            return;
        case "Volume":
            volume = parseFloat(val);
            break;
        case "Speed":
            speed = parseFloat(val);
            break;
        case "Saturation":
            saturate = parseFloat(val);
            break;
        case "Hue":
            hueRotate = parseInt(val);
            break;
        case "Brightness":
            brightness = parseFloat(val);
            break;
        case "Contrast":
            contrast = parseFloat(val);
            break;
        case "Scaling":
            objectFitChanged(parseInt(val));
            break;
    }

    return applyFilter();
}

// Only normalized volume/features reach this page; authorization remains owned by Core.
function systemAudioChanged(peak, rms, features) {
    window.vpAtmosphere?.setAudioLevels(Number(peak), Number(rms), features);
}

function applyFilter() {
    const contentDiv = document.querySelector('.content-pending') || document.getElementById('content');
    const element = contentDiv?.querySelector('.source');

    if (contentDiv && element) {
        const finalSaturate = clamp(saturate + tpSaturateOffset, 0.0, 3.0);
        const finalBrightness = clamp(brightness + tpBrightnessOffset, 0.1, 2.0);
        const finalHueRotate = ((hueRotate + clamp(tpHueOffset, -30, 30)) % 360 + 360) % 360;
        const finalContrast = contrast;

        let filter = templateFilter;
        filter = filter.replace(/s#/g, finalSaturate.toFixed(3));
        filter = filter.replace(/d#/g, Math.round(finalHueRotate));
        filter = filter.replace(/b#/g, finalBrightness.toFixed(3));
        filter = filter.replace(/c#/g, finalContrast);

        contentDiv.style.filter = filter.trim() + timeToneFilter();
        element.style.objectFit = newFit;
        console.log('applied filter successed');
    } else {
        console.warn('applyFilter: .source or #content not found');
    }

    if (element?.tagName === 'VIDEO') {
        element.volume = volume;
        element.playbackRate = speed;
        element.muted = muted;
        console.log('applied filter for video successed');
    } else {
        console.warn('applyFilter: .source or #content not found for video');
    }

    return "applyFilter success";
}

function clamp(val, min, max) {
    return Math.min(Math.max(val, min), max);
}

// 冷暖白平衡只调整 RGB 通道比例，不旋转用户原有的色相
function timeToneFilter() {
    const warmth = Number.isFinite(tpWarmth) ? clamp(tpWarmth, -1, 1) : 0;
    if (warmth === 0) return '';
    if (!tpToneMatrix) {
        const ns = 'http://www.w3.org/2000/svg';
        const svg = document.createElementNS(ns, 'svg');
        svg.setAttribute('width', '0');
        svg.setAttribute('height', '0');
        svg.setAttribute('aria-hidden', 'true');
        svg.setAttribute('focusable', 'false');
        svg.style.position = 'absolute';
        svg.style.pointerEvents = 'none';
        const filter = document.createElementNS(ns, 'filter');
        filter.setAttribute('id', 'vp-time-tone');
        filter.setAttribute('color-interpolation-filters', 'sRGB');
        tpToneMatrix = document.createElementNS(ns, 'feColorMatrix');
        tpToneMatrix.setAttribute('type', 'matrix');
        filter.appendChild(tpToneMatrix);
        svg.appendChild(filter);
        document.body.appendChild(svg);
    }
    if (tpAppliedWarmth !== warmth) {
        const gains = warmth > 0
            ? [1 + 0.28 * warmth, 1, 1 - 0.22 * warmth]
            : [1 + 0.18 * warmth, 1 + 0.03 * warmth, 1 - 0.10 * warmth];
        // 归一化后各通道均不超过 1，避免冷暖调整额外截断高光
        const max = Math.max(...gains);
        const [r, g, b] = gains.map(value => (value / max).toFixed(6));
        tpToneMatrix.setAttribute('values', `${r} 0 0 0 0 0 ${g} 0 0 0 0 0 ${b} 0 0 0 0 0 1 0`);
        tpAppliedWarmth = warmth;
    }
    return ' url(#vp-time-tone)';
}

function objectFitChanged(value) {
    switch (value) {
        case 0:
            newFit = 'fill';
            break;
        case 1:
            newFit = 'contain';
            break;
        case 2:
            newFit = 'cover';
            break;
        case 3:
            newFit = 'none'
            break;
        case 4:
            newFit = 'scale-down';
            break;
        default:
            newFit = 'fill';
            break;
    }

    if (window.updateFit3D) {
        window.updateFit3D(newFit);
    }
}

/**
 * 由 C# 调用，传入 JSON 字符串
 * 示例：
 * {
 *   "enabled": true,
 *   "sunrise": "06:00",   // local HH:mm
 *   "sunset":  "18:00",
 *   "phases": {
 *     "night":  { "brightness": -0.30, "hue": 0, "saturate": -0.15, "warmth": -0.55 },
 *     "dawn":   { "brightness": -0.01, "hue": 0, "saturate":  0.02, "warmth":  0.40 },
 *     "day":    { "brightness":  0.0,  "hue": 0, "saturate":  0.0,  "warmth":  0.0 },
 *     "dusk":   { "brightness": -0.06, "hue": 0, "saturate":  0.05, "warmth":  0.85 }
 *   },
 *   "transitionMinutes": 30
 * }
 */
function runTimePerception(val) {
    // 停止旧循环
    if (tpIntervalId !== null) {
        clearInterval(tpIntervalId);
        tpIntervalId = null;
    }

    // 解析参数
    try {
        tpConfig = typeof val === 'string' ? JSON.parse(val) : val;
    } catch (e) {
        console.error('TimePerception: invalid config', e);
        return;
    }

    if (!tpConfig || !tpConfig.enabled) {
        // 关闭：清零偏移量并重新渲染
        tpBrightnessOffset = 0;
        tpHueOffset = 0;
        tpSaturateOffset = 0;
        tpWarmth = 0;
        applyFilter();
        return;
    }

    // 立即执行一次，然后每分钟更新
    tickTimePerception();
    tpIntervalId = setInterval(tickTimePerception, 60 * 1000);
}

/**
 * 把 "HH:mm" 解析成指定时间戳当天对应的本地时间戳（ms）
 * @param {string} hhmm  - "HH:mm" 格式
 * @param {number} baseMs - 基准时间戳（默认 Date.now()，模拟时自动跟随）
 */
function todayTimeFromHHMM(hhmm, baseMs = Date.now()) {
    const [h, m] = hhmm.split(':').map(Number);
    const d = new Date(baseMs);   // ← 用 baseMs 构造，而不是 new Date()
    d.setHours(h, m, 0, 0);
    return d.getTime();
}

function tickTimePerception() {
    if (!tpConfig) return;

    const now = Date.now(); // 本地时间戳，和下面构造的时间戳单位一致
    const { sunrise, sunset, phases, transitionMinutes } = tpConfig;
    const transitionMs = (transitionMinutes ?? 30) * 60 * 1000;

    // 每次 tick 都重新构造今天的日出日落时间戳
    const sunriseMs = todayTimeFromHHMM(sunrise, now);
    const sunsetMs = todayTimeFromHHMM(sunset, now);

    const target = calcPhaseTarget(now, sunriseMs, sunsetMs, phases, transitionMs);

    tpBrightnessOffset = target.brightness;
    tpHueOffset = target.hue;
    tpSaturateOffset = target.saturate;
    tpWarmth = target.warmth ?? 0;

    applyFilter();
}

/**
 * 根据当前时间计算目标偏移量（含过渡插值）
 */
function calcPhaseTarget(now, sunrise, sunset, phases, transitionMs) {
    // 定义四个关键时刻
    const dawnStart = sunrise - transitionMs;
    const dawnEnd = sunrise + transitionMs;
    const duskStart = sunset - transitionMs;
    const duskEnd = sunset + transitionMs;

    // 防止过渡区域重叠（transitionMinutes 设置过大时）
    const safeDawnEnd = Math.min(dawnEnd, (dawnStart + duskEnd) / 2);
    const safeDuskStart = Math.max(duskStart, (dawnStart + duskEnd) / 2);

    // 纯夜晚
    if (now < dawnStart || now >= duskEnd) {
        return phases.night;
    }
    // 日出前后分别过渡：night → dawn → day，日出时达到清晨参数
    if (now >= dawnStart && now < safeDawnEnd) {
        if (now < sunrise) {
            const t = (now - dawnStart) / (sunrise - dawnStart);
            return lerpPhase(phases.night, phases.dawn, easeInOut(t));
        }
        const t = (now - sunrise) / (safeDawnEnd - sunrise);
        return lerpPhase(phases.dawn, phases.day, easeInOut(t));
    }
    // 纯白天
    if (now >= safeDawnEnd && now < safeDuskStart) {
        return phases.day;
    }
    // 日落前后分别过渡：day → dusk → night，日落时达到黄昏参数
    if (now >= safeDuskStart && now < duskEnd) {
        if (now < sunset) {
            const t = (now - safeDuskStart) / (sunset - safeDuskStart);
            return lerpPhase(phases.day, phases.dusk, easeInOut(t));
        }
        const t = (now - sunset) / (duskEnd - sunset);
        return lerpPhase(phases.dusk, phases.night, easeInOut(t));
    }

    return phases.night; // 兜底改为 night 更安全（走到这里说明时间异常）
}

function lerpPhase(a, b, t) {
    return {
        brightness: lerp(a.brightness, b.brightness, t),
        // 先限制各阶段偏移再插值，避免大角度在过渡期间一直卡在限值
        hue: lerp(clamp(a.hue, -30, 30), clamp(b.hue, -30, 30), t),
        saturate: lerp(a.saturate, b.saturate, t),
        warmth: lerp(clamp(a.warmth ?? 0, -1, 1), clamp(b.warmth ?? 0, -1, 1), t)
    };
}

function lerp(a, b, t) {
    return a + (b - a) * t;
}

function easeInOut(t) {
    return t < 0.5 ? 2 * t * t : -1 + (4 - 2 * t) * t;
}

function mouseOut() {
    document.dispatchEvent(new MouseEvent('mouseleave', {
        bubbles: false,
        cancelable: true,
    }));
}
