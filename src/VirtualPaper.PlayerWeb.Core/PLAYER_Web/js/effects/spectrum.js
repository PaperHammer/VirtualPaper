(() => {
    'use strict';
    const effects = window.vpAtmosphereEffects;
    const colors = ['#80e7ff', '#cf9cff', '#ffd18c', '#f4f7ff', '#78b6ff', '#ff9ed1', '#ff6b6b'];
    // 固定频段按色相环着色；线形形成彩色排列，环形首尾自然衔接，不逐帧创建颜色
    const rainbow = Array.from({ length: 32 }, (_, index) => `hsl(${index * 360 / 32},85%,70%)`);
    // 状态随画布上下文回收，固定缓冲和当前渐变复用，不额外持有窗口或动画循环
    const states = new WeakMap();
    // 原显示下限约为 0.00025，保留相近门限，避免较弱高频被新增门限滤掉
    const minimumDecibels = -72;

    // 保留当前细柱条、曲线和棱角环的编号；中等柱条追加到末尾
    const thinBars = 0, smoothRing = 1, wave = 2, mediumBars = 4;

    const palette = { colors, rainbow };
    function getState(ctx, count) {
        let state = states.get(ctx);
        if (!state) {
            state = { points: new Float32Array((count + 2) * 2), levels: new Float32Array(count) };
            states.set(ctx, state);
        }
        return state;
    }

    function reset(ctx) {
        const state = states.get(ctx);
        if (state) { state.points.fill(0); state.levels.fill(0); states.delete(ctx); }
        effects.spectrumPremium.reset(ctx);
    }

    function response(level, sensitivity) {
        // 只压缩显示动态范围，不改变真实频段或单独放大高频；低于底噪门限仍为零
        const amplitude = level * sensitivity / 100;
        if (!(amplitude > 0)) return 0;
        return Math.max(0, Math.min(1, (20 * Math.log10(amplitude) - minimumDecibels) / -minimumDecibels));
    }

    // 曲线经过每个真实频段的峰值；控制点夹在相邻端点内，保留尖峰且不越界
    function trace(ctx, points, count, circular) {
        ctx.beginPath();
        ctx.moveTo(points[0], points[1]);
        for (let i = 0; i < count - (circular ? 0 : 1); i++) {
            const next = (i + 1) % count;
            const previous = circular ? (i + count - 1) % count : Math.max(0, i - 1);
            const after = circular ? (i + 2) % count : Math.min(count - 1, i + 2);
            const x = points[i * 2], y = points[i * 2 + 1], nx = points[next * 2], ny = points[next * 2 + 1];
            const minX = Math.min(x, nx), maxX = Math.max(x, nx), minY = Math.min(y, ny), maxY = Math.max(y, ny);
            ctx.bezierCurveTo(
                Math.max(minX, Math.min(maxX, x + (nx - points[previous * 2]) * .16)),
                Math.max(minY, Math.min(maxY, y + (ny - points[previous * 2 + 1]) * .16)),
                Math.max(minX, Math.min(maxX, nx - (points[after * 2] - x) * .16)),
                Math.max(minY, Math.min(maxY, ny - (points[after * 2 + 1] - y) * .16)), nx, ny);
        }
        if (circular) ctx.closePath();
    }

    function traceSmoothRing(ctx, points, count) {
        ctx.beginPath();
        ctx.moveTo((points[0] + points[(count - 1) * 2]) / 2, (points[1] + points[(count - 1) * 2 + 1]) / 2);
        for (let i = 0; i < count; i++) {
            const next = (i + 1) % count;
            ctx.quadraticCurveTo(points[i * 2], points[i * 2 + 1],
                (points[i * 2] + points[next * 2]) / 2, (points[i * 2 + 1] + points[next * 2 + 1]) / 2);
        }
        ctx.closePath();
    }

    function drawCurve(ctx, levels, settings, width, height, radius, centerY, span, baseY) {
        const state = getState(ctx, levels.length);
        const circular = settings.style !== wave, smooth = settings.style === smoothRing, points = state.points;
        const count = levels.length + (circular ? 0 : 2);
        const padding = Math.max(10, Math.min(width, height) * .008);
        span = Math.min(span, Math.max(1, width - padding * 2));
        const left = (width - span) / 2, right = left + span;
        const room = circular ? Math.min(width / 2, centerY, height - centerY) - radius - padding : baseY - padding;
        const amplitude = Math.max(0, Math.min(room, Math.min(width, height) * (smooth ? .1 : circular ? .14 : .28) * settings.size / 100));
        if (!circular) {
            points[0] = left; points[1] = baseY;
            points[(count - 1) * 2] = right; points[(count - 1) * 2 + 1] = baseY;
        }
        let peak = 0;
        for (let i = 0; i < levels.length; i++) {
            const level = state.levels[i] = response(levels[i], settings.sensitivity);
            peak = Math.max(peak, level);
            if (circular) {
                const angle = -Math.PI / 2 + i / levels.length * Math.PI * 2;
                const distance = radius + amplitude * level;
                points[i * 2] = width / 2 + Math.cos(angle) * distance;
                points[i * 2 + 1] = centerY + Math.sin(angle) * distance;
            } else {
                points[(i + 1) * 2] = left + (i + 1) * span / (levels.length + 1);
                points[(i + 1) * 2 + 1] = baseY - amplitude * level;
            }
        }
        let color = colors[settings.color];
        if (settings.color === 7) {
            // 渐变只在几何位置变化时重建，每个上下文最多保留当前一份
            if (!state.gradient || state.circular !== circular || state.width !== width || state.centerY !== centerY
                || state.left !== left || state.right !== right
                || state.pixelWidth !== ctx.canvas?.width || state.pixelHeight !== ctx.canvas?.height) {
                const conic = circular && typeof ctx.createConicGradient === 'function';
                state.gradient = conic ? ctx.createConicGradient(-Math.PI / 2, width / 2, centerY)
                    : ctx.createLinearGradient(left, 0, right, 0);
                // 环形首尾回到相同颜色，避免接缝
                for (let i = 0; i <= rainbow.length; i++)
                    state.gradient.addColorStop(i / rainbow.length, i === rainbow.length && conic ? rainbow[0] : rainbow[Math.min(i, rainbow.length - 1)]);
                state.circular = circular; state.width = width; state.centerY = centerY;
                state.left = left; state.right = right;
                state.pixelWidth = ctx.canvas?.width; state.pixelHeight = ctx.canvas?.height;
            }
            color = state.gradient;
        }
        const opacity = .45 + settings.intensity / 200;
        ctx.strokeStyle = ctx.fillStyle = color;
        if (smooth) {
            traceSmoothRing(ctx, points, count);
            ctx.moveTo(width / 2 + radius, centerY);
            ctx.arc(width / 2, centerY, radius, 0, Math.PI * 2, true);
            ctx.globalAlpha = opacity * .12; ctx.fill('evenodd');
            traceSmoothRing(ctx, points, count);
            ctx.lineWidth = 8; ctx.globalAlpha = opacity * .1; ctx.stroke();
            ctx.lineWidth = 4; ctx.globalAlpha = opacity * .22; ctx.stroke();
            ctx.lineWidth = 1.6; ctx.globalAlpha = opacity; ctx.stroke();
            return;
        }
        trace(ctx, points, count, circular);
        if (circular) {
            ctx.moveTo(width / 2 + radius, centerY);
            ctx.arc(width / 2, centerY, radius, 0, Math.PI * 2, true);
        } else {
            ctx.lineTo(right, baseY); ctx.lineTo(left, baseY); ctx.closePath();
        }
        ctx.globalAlpha = opacity * (.1 + peak * .1);
        ctx.fill('evenodd');

        // 细能量线与峰顶亮点都取自本帧频段，不生成随机粒子或假波形
        ctx.lineWidth = .8;
        for (let i = 0; i < levels.length; i++) {
            const level = state.levels[i];
            if (level <= 0) continue;
            const offset = (i + (circular ? 0 : 1)) * 2, x = points[offset], y = points[offset + 1];
            ctx.globalAlpha = opacity * (.08 + level * .2);
            ctx.beginPath();
            if (circular) {
                const scale = radius / Math.max(radius + amplitude * level, 1);
                ctx.moveTo(width / 2 + (x - width / 2) * scale, centerY + (y - centerY) * scale);
            } else ctx.moveTo(x, baseY);
            ctx.lineTo(x, y); ctx.stroke();
            const previous = i > 0 ? state.levels[i - 1] : circular ? state.levels[levels.length - 1] : 0;
            const next = i + 1 < levels.length ? state.levels[i + 1] : circular ? state.levels[0] : 0;
            if (level > .25 && level > previous && level > next) {
                ctx.globalAlpha = opacity * .8;
                ctx.beginPath(); ctx.arc(x, y, 1 + level, 0, Math.PI * 2); ctx.fill();
            }
        }

        // 同一频谱形成较低的伴随曲线与倒影，增强层次，不保存历史帧
        ctx.save();
        if (circular) {
            ctx.translate(width / 2, centerY); ctx.scale(.88, .88); ctx.translate(-width / 2, -centerY);
        } else { ctx.translate(0, baseY * .45); ctx.scale(1, .55); }
        trace(ctx, points, count, circular);
        ctx.lineWidth = 1.2; ctx.globalAlpha = opacity * .4; ctx.stroke();
        ctx.restore();
        if (!circular) {
            ctx.save();
            ctx.translate(0, baseY * 1.42); ctx.scale(1, -.42);
            trace(ctx, points, count, false);
            ctx.lineWidth = 2; ctx.globalAlpha = opacity * .28; ctx.stroke();
            ctx.restore();
        }
        trace(ctx, points, count, circular);
        // 分层描边形成霓虹光晕与亮芯，避免整幅画布模糊或累计拖影
        ctx.lineWidth = 16; ctx.globalAlpha = opacity * .035; ctx.stroke();
        ctx.lineWidth = 8; ctx.globalAlpha = opacity * .1; ctx.stroke();
        ctx.lineWidth = 3; ctx.globalAlpha = opacity * .45; ctx.stroke();
        ctx.lineWidth = 1.4; ctx.globalAlpha = opacity; ctx.stroke();
        ctx.strokeStyle = '#f4fbff'; ctx.lineWidth = .6; ctx.globalAlpha = opacity * .7; ctx.stroke();
    }

    effects.spectrum = {
        reset,
        // 各样式直接复用音频频段，不建立粒子、纹理或独立动画循环
        draw(ctx, _, view) {
            const { width, height, audio, spectrumSettings: settings } = view;
            const bands = audio?.spectrum;
            if (!bands || !settings || settings.sensitivity <= 0) { reset(ctx); return; }
            let hasSignal = false;
            for (let i = 0; i < bands.length; i++) {
                if (response(bands[i], settings.sensitivity) > 0) { hasSignal = true; break; }
            }
            if (!hasSignal) { reset(ctx); return; }
            const style = settings.style;
            const size = settings.size / 100;
            const radius = Math.min(width, height) * .18 * size;
            const padding = Math.max(10, Math.min(width, height) * .008);
            // 上下档拉开；环形按完整外轮廓留边，不因靠近边缘而压缩频谱振幅
            const ringExtent = Math.min(height / 2, radius + Math.min(width, height) * (style === smoothRing ? .1 : .14) * size + padding);
            const centerY = Math.max(ringExtent, Math.min(height - ringExtent,
                height * (settings.position === 2 ? .2 : settings.position === 1 ? .5 : .8)));
            const span = width * size;
            const amplitude = Math.min(width, height) * (style === wave ? .28 : .24) * size;
            // 曲线还包含向下的倒影，上下移动时一起留在视口内
            const baseY = Math.max(amplitude + padding, Math.min(height - padding - (style === wave ? amplitude * .42 : 0),
                height * (settings.position === 2 ? .25 : settings.position === 1 ? .57 : .94)));
            ctx.save();
            if (settings.color !== 7) ctx.strokeStyle = colors[settings.color];
            ctx.globalAlpha = .45 + settings.intensity / 200;
            ctx.lineCap = 'round';
            ctx.lineJoin = 'round';
            if (style >= 5) {
                const state = getState(ctx, bands.length);
                for (let i = 0; i < bands.length; i++) state.levels[i] = response(bands[i], settings.sensitivity);
                effects.spectrumPremium.draw(ctx, state.levels, view, palette);
                ctx.restore();
                return;
            }
            if (style !== mediumBars && style !== thinBars) {
                drawCurve(ctx, bands, settings, width, height, radius, centerY, span, baseY);
                ctx.restore();
                return;
            }
            const isThin = style === thinBars;
            const opacity = .45 + settings.intensity / 200;
            ctx.lineWidth = Math.max(1, Math.min(isThin ? 5 : 12, span / bands.length * (isThin ? .2 : .4)));
            for (let i = 0; i < bands.length; i++) {
                const level = response(bands[i], settings.sensitivity);
                if (settings.color === 7) ctx.strokeStyle = rainbow[i];
                // 有声音时保留全部频段的短刻度，避免无高频的右侧看起来被截断
                // 刻度不是音量：只有实际有能量的频段才向上生长，全静音仍由上方直接返回
                const length = Math.max(4, Math.min(width, height) * .24 * size * level);
                ctx.globalAlpha = opacity * (level > 0 ? 1 : .65);
                ctx.beginPath();
                const x = (width - span) / 2 + (i + .5) * span / bands.length;
                ctx.moveTo(x, baseY); ctx.lineTo(x, baseY - length);
                ctx.stroke();
            }
            ctx.restore();
        },
    };
})();
