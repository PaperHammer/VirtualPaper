(() => {
    'use strict';
    const effects = window.vpAtmosphereEffects;
    const auroraStyle = 5, orbitStyle = 6, terrainStyle = 7;
    const ribbonSegments = 72, orbitSegments = 96, historyRows = 16, bandCount = 32;
    const historyInterval = .1;
    const states = new WeakMap();
    const ribbonEnvelope = new Float32Array(ribbonSegments + 1);
    const orbitDirections = new Float32Array((orbitSegments + 1) * 2);
    for (let i = 0; i <= ribbonSegments; i++) ribbonEnvelope[i] = Math.pow(Math.sin(Math.PI * i / ribbonSegments), 1.2);
    for (let i = 0; i <= orbitSegments; i++) {
        const angle = i / orbitSegments * Math.PI * 2;
        orbitDirections[i * 2] = Math.cos(angle); orbitDirections[i * 2 + 1] = Math.sin(angle);
    }

    function reset(ctx) {
        const state = states.get(ctx);
        if (!state) return;
        // 只保存短时归一化特征；许可撤回、样式切换和释放时显式清空
        state.top?.fill(0); state.bottom?.fill(0); state.points?.fill(0); state.history?.fill(0);
        states.delete(ctx);
    }

    function getState(ctx, style) {
        let state = states.get(ctx);
        if (state?.style === style) return state;
        reset(ctx);
        state = { style, phase: 0, historyCount: 0, historyWrite: 0, historyTime: 0 };
        if (style === auroraStyle) {
            state.top = new Float32Array((ribbonSegments + 1) * 2 * 3);
            state.bottom = new Float32Array((ribbonSegments + 1) * 2 * 3);
        } else if (style === orbitStyle) state.points = new Float32Array((orbitSegments + 1) * 3);
        else {
            state.history = new Float32Array(historyRows * bandCount);
            state.points = new Float32Array(historyRows * bandCount * 2);
        }
        states.set(ctx, state);
        return state;
    }

    function sample(levels, position) {
        const index = Math.floor(position), amount = position - index;
        return levels[index % bandCount] * (1 - amount) + levels[(index + 1) % bandCount] * amount;
    }
    function average(levels, start, end) {
        let sum = 0;
        for (let i = start; i < end; i++) sum += levels[i];
        return sum / (end - start);
    }
    function path(ctx, points, count, offset = 0, stride = 2) {
        ctx.beginPath(); ctx.moveTo(points[offset], points[offset + 1]);
        for (let i = 1; i < count; i++) ctx.lineTo(points[offset + i * stride], points[offset + i * stride + 1]);
    }
    function glowStroke(ctx, width, opacity) {
        const color = ctx.strokeStyle;
        // 先为轮廓铺局部暗衬，再画彩色光晕；亮色壁纸也能看清，不压暗整张壁纸
        ctx.globalCompositeOperation = 'source-over';
        ctx.strokeStyle = '#020919'; ctx.lineWidth = width + 5; ctx.globalAlpha = opacity * .6; ctx.stroke();
        ctx.strokeStyle = color;
        ctx.lineWidth = width + 20; ctx.globalAlpha = opacity * .08; ctx.stroke();
        ctx.lineWidth = width + 9; ctx.globalAlpha = opacity * .22; ctx.stroke();
        ctx.lineWidth = width; ctx.globalAlpha = opacity; ctx.stroke();
    }

    function ribbonPath(ctx, top, bottom, offset) {
        path(ctx, top, ribbonSegments + 1, offset);
        for (let i = ribbonSegments; i >= 0; i--) ctx.lineTo(bottom[offset + i * 2], bottom[offset + i * 2 + 1]);
        ctx.closePath();
    }

    function verticalOffset(state, top, bottom) {
        // 按完整外轮廓定位，靠边时整组平移，不能逐点裁平波峰
        const margin = Math.max(12, state.height * .04);
        if (state.position === 2) return margin - top;
        if (state.position === 0) return state.height - margin - bottom;
        return (state.height - top - bottom) / 2;
    }

    function light(ctx, state, x, y, radius, opacity) {
        // 渐变在尺寸/配色变更时创建，逐帧只移动和缩放，不创建纹理或额外画布
        ctx.save(); ctx.translate(x, y); ctx.scale(radius, radius);
        ctx.globalCompositeOperation = 'source-over'; ctx.globalAlpha = opacity;
        ctx.fillStyle = state.light; ctx.fillRect(-1, -1, 2, 2); ctx.restore();
    }

    function preparePaint(ctx, state, view, palette) {
        const { width, height, spectrumSettings: settings } = view;
        if (state.width === width && state.height === height && state.size === settings.size
            && state.position === settings.position && state.color === settings.color
            && state.pixelWidth === ctx.canvas?.width && state.pixelHeight === ctx.canvas?.height) return;
        state.width = width; state.height = height; state.size = settings.size;
        state.position = settings.position; state.color = settings.color;
        state.pixelWidth = ctx.canvas?.width; state.pixelHeight = ctx.canvas?.height;
        state.cx = width / 2;
        state.cy = height / 2;
        state.unit = Math.min(width, height) * settings.size / 100;
        state.span = width * .88 * settings.size / 100;
        if (state.style === orbitStyle) {
            const extent = Math.max(1, Math.min(state.unit * .44, width / 2 - 10, height / 2 - 10));
            state.radius = extent / 2.25;
            // 外环和节点的实际投影小于原先预留范围，收紧留边以增加三个位置的区分度
            const edge = Math.min(height / 2, state.radius * 1.9 + 12);
            state.cy = settings.position === 2 ? edge : settings.position === 1 ? height / 2 : height - edge;
        }
        const tintSpan = state.style === orbitStyle ? state.radius * 3.6 : state.span;
        const tint = ctx.createLinearGradient(state.cx - tintSpan / 2, 0, state.cx + tintSpan / 2, 0);
        const solid = palette.colors[settings.color];
        if (solid) { tint.addColorStop(0, solid); tint.addColorStop(1, solid); }
        else {
            tint.addColorStop(0, '#00edff'); tint.addColorStop(.25, '#22ffc4');
            tint.addColorStop(.5, '#448aff'); tint.addColorStop(.75, '#bb4dff'); tint.addColorStop(1, '#ff4bac');
        }
        state.tint = tint;
        const color = solid ?? '#43dfff';
        state.light = ctx.createRadialGradient(0, 0, 0, 0, 0, 1);
        state.light.addColorStop(0, '#ffffff'); state.light.addColorStop(.08, '#f0ffff');
        state.light.addColorStop(.22, color); state.light.addColorStop(.5, color + '80'); state.light.addColorStop(1, color + '00');
        if (state.style === orbitStyle) {
            const r = state.radius;
            state.haze = ctx.createRadialGradient(state.cx, state.cy, 0, state.cx, state.cy, r * 1.8);
            state.haze.addColorStop(0, '#020617c0'); state.haze.addColorStop(.5, '#02091c80'); state.haze.addColorStop(1, '#02091c00');
        }
    }

    function drawAurora(ctx, state, levels, bass, mid, treble, pulse, opacity) {
        const h = state.unit * .52, phase = state.phase, top = state.top, bottom = state.bottom;
        const stride = (ribbonSegments + 1) * 2;
        let minY = Infinity, maxY = -Infinity;
        for (let layer = 0; layer < 3; layer++) {
            for (let i = 0; i <= ribbonSegments; i++) {
                const u = i / ribbonSegments, envelope = ribbonEnvelope[i], level = sample(levels, u * 31);
                const center = state.cy + envelope * (Math.sin(u * 9.2 - phase * .66 + layer * .7) * h * (.2 + bass * .1)
                    + Math.sin(u * 4.1 + phase * .28 + layer * .9) * h * (.12 + mid * .1));
                const half = envelope * h * (.025 + level * .075 + (1 + Math.sin(u * 8 + phase + layer * .8)) * .025);
                const index = layer * stride + i * 2;
                top[index] = bottom[index] = state.cx + (u - .5) * state.span;
                top[index + 1] = center - half; bottom[index + 1] = center + half;
                minY = Math.min(minY, center - half); maxY = Math.max(maxY, center + half);
            }
        }
        const offsetY = verticalOffset(state, minY, maxY);
        for (let i = 1; i < top.length; i += 2) { top[i] += offsetY; bottom[i] += offsetY; }
        for (let layer = 0; layer < 3; layer++) {
            const offset = layer * stride;
            ribbonPath(ctx, top, bottom, offset);
            ctx.globalCompositeOperation = 'source-over'; ctx.fillStyle = '#030b24'; ctx.globalAlpha = opacity * .52; ctx.fill();
            ctx.fillStyle = state.tint; ctx.globalAlpha = opacity * (.28 + mid * .22); ctx.fill();
            // 同一带面内插出明暗纤维，褶皱有厚度，不再只有几条极淡的轮廓
            for (let strand = 1; strand < 7; strand++) {
                ctx.beginPath();
                const fraction = strand / 7;
                for (let i = 0; i <= ribbonSegments; i++) {
                    const index = offset + i * 2;
                    const x = top[index], y = top[index + 1] * (1 - fraction) + bottom[index + 1] * fraction;
                    if (i === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
                }
                ctx.strokeStyle = state.tint; ctx.lineWidth = strand % 2 ? 1 : .65;
                ctx.globalAlpha = opacity * (.2 + treble * .25); ctx.stroke();
            }
            ctx.strokeStyle = state.tint;
            path(ctx, top, ribbonSegments + 1, offset); glowStroke(ctx, 2.2, opacity * (.8 + treble * .1));
            ctx.strokeStyle = '#efffff'; ctx.lineWidth = .65; ctx.globalAlpha = opacity * .85; ctx.stroke();
            ctx.strokeStyle = state.tint;
            path(ctx, bottom, ribbonSegments + 1, offset); glowStroke(ctx, 1.3, opacity * .65);
        }
        let strongest = 0;
        for (let i = 1; i < bandCount; i++) if (levels[i] > levels[strongest]) strongest = i;
        // 直接取带面上对应主频的位置，边缘收敛和视口限制后光结仍贴在丝带上
        const knot = stride * 2 + Math.round(strongest / (bandCount - 1) * ribbonSegments) * 2;
        const x = top[knot], y = (top[knot + 1] + bottom[knot + 1]) / 2;
        const halo = Math.max(1, Math.min(state.unit * .08 * (.7 + treble * .3 + pulse * .6), x - 2, state.width - x - 2, y - 2, state.height - y - 2));
        light(ctx, state, x, y, halo, opacity * .9);
    }

    function drawOrbit(ctx, state, levels, bass, mid, treble, pulse, opacity) {
        const { cx, cy, radius: r, points } = state;
        ctx.globalCompositeOperation = 'source-over';
        ctx.fillStyle = state.haze; ctx.globalAlpha = opacity; ctx.fillRect(cx - r * 1.8, cy - r * 1.8, r * 3.6, r * 3.6);
        // 分段仪表环与刻度构成稳定的科技轮廓；光轨、节点和中心能量分别响应不同频段
        const rim = r * (1.62 + pulse * .1);
        for (let part = 0; part < 3; part++) {
            const start = state.phase * .22 + part * Math.PI * 2 / 3;
            ctx.beginPath(); ctx.arc(cx, cy, rim, start, start + 1.15);
            ctx.strokeStyle = state.tint; glowStroke(ctx, 2, opacity * .85);
        }
        ctx.beginPath();
        for (let tick = 0; tick < 48; tick++) {
            const angle = tick / 48 * Math.PI * 2, outer = rim + r * (tick % 4 ? .025 : .065);
            ctx.moveTo(cx + Math.cos(angle) * rim, cy + Math.sin(angle) * rim);
            ctx.lineTo(cx + Math.cos(angle) * outer, cy + Math.sin(angle) * outer);
        }
        ctx.strokeStyle = state.tint; glowStroke(ctx, 1, opacity * .65);
        for (let ring = 0; ring < 4; ring++) {
            const tilt = .72 + ring * .42 + mid * .25, rotation = state.phase * .13 + ring * 1.11;
            const cosTilt = Math.cos(tilt), sinTilt = Math.sin(tilt), cosRotation = Math.cos(rotation), sinRotation = Math.sin(rotation);
            for (let i = 0; i <= orbitSegments; i++) {
                const level = sample(levels, i / orbitSegments * bandCount);
                const radius = r * (1 + ring * .11) * (1 + bass * .08 + pulse * .04) * (1 + level * .1);
                const x = orbitDirections[i * 2] * radius, y = orbitDirections[i * 2 + 1] * radius;
                const yy = y * cosTilt, z = y * sinTilt, perspective = 1 + z / (r * 4.8);
                points[i * 3] = cx + (x * cosRotation - yy * sinRotation) * perspective;
                points[i * 3 + 1] = cy + (x * sinRotation + yy * cosRotation) * perspective; points[i * 3 + 2] = z;
            }
            ctx.strokeStyle = state.tint;
            path(ctx, points, orbitSegments + 1, 0, 3); ctx.closePath();
            glowStroke(ctx, ring === 0 ? 2.4 : 1.5, opacity * (ring === 0 ? .95 : .7));
            // 前半轨道加亮，后半保留细线，区分前后遮挡而不是平面的几根椭圆
            ctx.beginPath();
            for (let i = 0; i <= orbitSegments; i++) {
                if (i === 0 || points[i * 3 + 2] < 0) ctx.moveTo(points[i * 3], points[i * 3 + 1]);
                else ctx.lineTo(points[i * 3], points[i * 3 + 1]);
            }
            ctx.strokeStyle = '#e5ffff'; ctx.lineWidth = .8; ctx.globalAlpha = opacity * .8; ctx.stroke();
            for (let node = 0; node < 6; node++) {
                const cursor = node * 13.7 + state.phase / (Math.PI * 2) * orbitSegments / 2 * (ring % 2 ? -1 : 1) + ring * 7;
                const position = (cursor % orbitSegments + orbitSegments) % orbitSegments;
                const index = Math.floor(position), amount = position - index;
                const x = points[index * 3] * (1 - amount) + points[(index + 1) * 3] * amount;
                const y = points[index * 3 + 1] * (1 - amount) + points[(index + 1) * 3 + 1] * amount;
                const size = Math.max(1, Math.min(3.6, state.unit * .006)) * (1 + treble * .6 + pulse * .5);
                light(ctx, state, x, y, size * 4, opacity * .8);
                ctx.fillStyle = '#f0ffff'; ctx.globalAlpha = opacity;
                ctx.beginPath(); ctx.arc(x, y, size * .65, 0, Math.PI * 2); ctx.fill();
            }
        }
        light(ctx, state, cx, cy, r * (.65 + bass * .15 + pulse * .15), opacity);
        ctx.beginPath();
        for (let i = 0; i <= orbitSegments; i++) {
            const level = sample(levels, i / orbitSegments * bandCount);
            const radius = r * (.28 + level * .13 + pulse * .07 + .025 * Math.sin(i * .8 - state.phase * 3));
            const x = cx + orbitDirections[i * 2] * radius, y = cy + orbitDirections[i * 2 + 1] * radius;
            if (i === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
        }
        ctx.closePath(); ctx.strokeStyle = state.tint; glowStroke(ctx, 2.5, opacity);
        ctx.strokeStyle = '#ffffff'; ctx.lineWidth = .8; ctx.globalAlpha = opacity; ctx.stroke();
        const flare = r * (.65 + bass * .2 + pulse * .35);
        ctx.beginPath(); ctx.moveTo(cx - flare, cy); ctx.lineTo(cx + flare, cy);
        ctx.strokeStyle = state.tint; glowStroke(ctx, 1.5, opacity * .85);
    }

    function pushHistory(state, levels) {
        state.history.set(levels, state.historyWrite * bandCount);
        state.historyWrite = (state.historyWrite + 1) % historyRows;
        state.historyCount = Math.min(historyRows, state.historyCount + 1);
    }
    function drawTerrain(ctx, state, levels, dt, opacity) {
        // 每 100ms 记录一行，不把显示器帧率当作音频历史时长；暂停和零 dt 重绘不推进
        state.historyTime += dt;
        if (state.historyCount === 0) { pushHistory(state, levels); state.historyTime = 0; }
        else if (dt > 0 && state.historyTime >= historyInterval) { pushHistory(state, levels); state.historyTime %= historyInterval; }
        const { points, historyCount: count } = state, h = state.unit * .7, top = state.cy - h / 2;
        let minY = Infinity, maxY = -Infinity;
        for (let row = 0; row < count; row++) {
            const age = count - row - 1, z = 1 - age / (historyRows - 1);
            const source = (state.historyWrite - 1 - age + historyRows) % historyRows;
            for (let i = 0; i < bandCount; i++) {
                const offset = (row * bandCount + i) * 2, level = state.history[source * bandCount + i];
                points[offset] = state.cx + (i / (bandCount - 1) - .5) * state.span * (.26 + .74 * z);
                points[offset + 1] = top + h * (.25 + .72 * z - level * (.18 + .5 * z));
                minY = Math.min(minY, points[offset + 1]); maxY = Math.max(maxY, points[offset + 1]);
            }
        }
        const offsetY = verticalOffset(state, minY, maxY);
        for (let i = 1; i < count * bandCount * 2; i += 2) points[i] += offsetY;
        ctx.globalCompositeOperation = 'source-over';
        for (let row = 0; row < count; row++) {
            const z = 1 - (count - row - 1) / (historyRows - 1), offset = row * bandCount * 2;
            if (row + 1 < count) {
                path(ctx, points, bandCount, offset);
                for (let i = bandCount - 1; i >= 0; i--) ctx.lineTo(points[offset + bandCount * 2 + i * 2], points[offset + bandCount * 2 + i * 2 + 1]);
                ctx.closePath();
                // 暗面提供局部对比，彩色带面随前后深度加亮，不使用整屏蒙层
                ctx.fillStyle = '#02091f'; ctx.globalAlpha = opacity * (.35 + z * .25); ctx.fill();
                ctx.fillStyle = state.tint; ctx.globalAlpha = opacity * (.08 + z * .18); ctx.fill();
            }
            path(ctx, points, bandCount, offset); ctx.strokeStyle = state.tint;
            glowStroke(ctx, .7 + z * 1.1, opacity * (.2 + z * .7));
        }
        for (let i = 0; i < bandCount; i++) {
            ctx.beginPath(); ctx.moveTo(points[i * 2], points[i * 2 + 1]);
            for (let row = 1; row < count; row++) ctx.lineTo(points[(row * bandCount + i) * 2], points[(row * bandCount + i) * 2 + 1]);
            ctx.strokeStyle = state.tint; ctx.lineWidth = .8; ctx.globalAlpha = opacity * .5; ctx.stroke();
        }
        const front = (count - 1) * bandCount * 2;
        path(ctx, points, bandCount, front); ctx.strokeStyle = state.tint; glowStroke(ctx, 2.5, opacity);
        ctx.strokeStyle = '#f0ffff'; ctx.lineWidth = .7; ctx.globalAlpha = opacity * .95; ctx.stroke();
        for (let i = 1; i < bandCount - 1; i++) {
            if (levels[i] <= levels[i - 1] || levels[i] <= levels[i + 1]) continue;
            const x = points[front + i * 2], y = points[front + i * 2 + 1];
            light(ctx, state, x, y, Math.max(2, state.unit * .027 * levels[i]), opacity * .9);
        }
    }

    effects.spectrumPremium = {
        reset,
        draw(ctx, levels, view, palette) {
            const style = view.spectrumSettings.style;
            if (style < auroraStyle || style > terrainStyle) return;
            const state = getState(ctx, style), dt = Math.max(0, Math.min(.1, view.dt || 0));
            const features = view.spectrumAudio, gain = view.spectrumSettings.sensitivity / 100;
            const bass = features ? Math.min(1, features.bass * gain) : average(levels, 0, 12);
            const mid = features ? Math.min(1, features.mid * gain) : average(levels, 12, 23);
            const treble = features ? Math.min(1, features.treble * gain) : average(levels, 23, bandCount);
            const pulse = Math.min(1, (features?.pulse ?? 0) * gain);
            state.phase = (state.phase + dt * (.7 + bass * .3)) % (Math.PI * 200);
            preparePaint(ctx, state, view, palette);
            let strongest = 0;
            for (let i = 0; i < bandCount; i++) strongest = Math.max(strongest, levels[i]);
            // 接近显示门限时整体淡出，不让极弱背景声撑起完整的光场
            const opacity = (.6 + view.spectrumSettings.intensity / 250) * Math.min(1, strongest * 3);
            ctx.globalCompositeOperation = 'source-over';
            if (style === auroraStyle) drawAurora(ctx, state, levels, bass, mid, treble, pulse, opacity);
            else if (style === orbitStyle) drawOrbit(ctx, state, levels, bass, mid, treble, pulse, opacity);
            else drawTerrain(ctx, state, levels, dt, opacity);
        },
    };
})();
