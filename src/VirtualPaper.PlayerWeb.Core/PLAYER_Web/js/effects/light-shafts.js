(() => {
    'use strict';
    const effects = window.vpAtmosphereEffects;
    effects.presets[9] = {
        createParticles(intensity) {
            const layers = effects.createParticles(3 + Math.round(intensity * 0.02));
            // 均匀铺开光束，随机相位负责缓慢摇曳，避免集中成一块亮斑
            for (let i = 0; i < layers.length; i++) layers[i].x = (i + 0.5) / layers.length;
            return layers;
        },
        createSprite: style => effects.createSprite(ctx => {
            const color = style === 1 ? '181,205,255' : '255,227,175';
            const glow = ctx.createLinearGradient(0, 0, 64, 0);
            glow.addColorStop(0, `rgba(${color},0)`);
            glow.addColorStop(0.35, `rgba(${color},0.18)`);
            glow.addColorStop(0.5, `rgba(${color},0.65)`);
            glow.addColorStop(0.65, `rgba(${color},0.18)`);
            glow.addColorStop(1, `rgba(${color},0)`);
            ctx.fillStyle = glow;
            ctx.fillRect(0, 0, 64, 64);
            const fade = ctx.createLinearGradient(0, 0, 0, 64);
            fade.addColorStop(0, 'rgba(0,0,0,0.4)');
            fade.addColorStop(0.12, 'rgba(0,0,0,1)');
            fade.addColorStop(1, 'rgba(0,0,0,0)');
            ctx.globalCompositeOperation = 'destination-in';
            ctx.fillStyle = fade;
            ctx.fillRect(0, 0, 64, 64);
            ctx.globalCompositeOperation = 'source-over';
        }),
        draw(ctx, layers, { elapsed, width, height, opacity }, sprite) {
            for (const layer of layers) {
                const x = (layer.x - 0.18 + Math.sin(elapsed * 0.06 + layer.phase) * 0.025) * width;
                const beamWidth = width * (0.05 + layer.depth * 0.08);
                const pulse = 0.75 + Math.sin(elapsed * 0.12 + layer.phase) * 0.25;
                ctx.globalAlpha = opacity * pulse * (0.28 + layer.depth * 0.16);
                ctx.save();
                ctx.translate(x, -height * 0.15);
                ctx.rotate(-0.28 + Math.sin(elapsed * 0.05 + layer.phase) * 0.025);
                ctx.drawImage(sprite, -beamWidth / 2, 0, beamWidth, height * 1.55);
                ctx.restore();
            }
        },
    };
})();
