(() => {
    'use strict';
    const effects = window.vpAtmosphereEffects;
    effects.presets[9] = {
        createParticles(intensity) {
            const layers = effects.createParticles(3 + Math.round(intensity * 0.02));
            // 各束共享画外光源，分散角度和宽度，避免等距的平行光条
            for (let i = 0; i < layers.length; i++) layers[i].x = (i + 0.25 + Math.random() * 0.5) / layers.length;
            return layers;
        },
        createSprite: style => effects.createSprite(ctx => {
            const color = style === 1 ? '224,236,255' : '255,245,224';
            // 只在创建纹理时生成柔边锥形，向远端逐渐变宽、变淡；绘制时复用纹理
            for (let row = 0; row < 64; row++) {
                const distance = row / 63, halfWidth = 1.5 + distance * 30.5;
                const alpha = Math.pow(1 - distance, 1.5) * 0.6;
                const glow = ctx.createLinearGradient(32 - halfWidth, 0, 32 + halfWidth, 0);
                glow.addColorStop(0, `rgba(${color},0)`);
                glow.addColorStop(0.25, `rgba(${color},${alpha * 0.4})`);
                glow.addColorStop(0.5, `rgba(${color},${alpha})`);
                glow.addColorStop(0.75, `rgba(${color},${alpha * 0.4})`);
                glow.addColorStop(1, `rgba(${color},0)`);
                ctx.fillStyle = glow;
                ctx.fillRect(32 - halfWidth, row, halfWidth * 2, 1);
            }
        }),
        draw(ctx, layers, { elapsed, width, height, opacity, audio = effects.quietAudio }, sprite) {
            const originX = width * (0.78 + Math.sin(elapsed * 0.025) * 0.012);
            ctx.save();
            ctx.globalCompositeOperation = 'screen';
            for (const layer of layers) {
                const beamWidth = width * (0.2 + layer.depth * 0.12) * (1 + audio.bass * .16);
                const pulse = 0.9 + Math.sin(elapsed * 0.12 + layer.phase) * 0.1;
                ctx.globalAlpha = Math.min(1, opacity * pulse * (0.28 + layer.depth * 0.12) * (1 + audio.level * .5));
                ctx.save();
                ctx.translate(originX, -height * 0.24);
                ctx.rotate(-0.08 + layer.x * 0.58 + Math.sin(elapsed * 0.04 + layer.phase) * 0.008);
                ctx.drawImage(sprite, -beamWidth / 2, 0, beamWidth, height * 1.55);
                ctx.restore();
            }
            ctx.restore();
        },
    };
})();
