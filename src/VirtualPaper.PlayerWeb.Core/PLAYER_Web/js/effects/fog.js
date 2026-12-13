(() => {
    'use strict';
    const effects = window.vpAtmosphereEffects;
    effects.presets[8] = {
        createParticles: intensity => effects.createParticles(4 + Math.round(intensity * 0.04)),
        createSprite: style => effects.createSprite(ctx => {
            const color = style === 1 ? '182,207,231' : '235,239,235';
            const gradient = ctx.createRadialGradient(32, 32, 0, 32, 32, 32);
            gradient.addColorStop(0, `rgba(${color},0.65)`);
            gradient.addColorStop(0.45, `rgba(${color},0.27)`);
            gradient.addColorStop(1, `rgba(${color},0)`);
            ctx.fillStyle = gradient;
            ctx.fillRect(0, 0, 64, 64);
        }),
        draw(ctx, layers, { dt, elapsed, width, height, opacity, style, audio = effects.quietAudio }, sprite) {
            for (const layer of layers) {
                effects.drift(layer, dt, style === 1 ? -0.0035 : 0.005, 0);
                const x = layer.x - 0.05;
                const y = 0.18 + layer.y * 0.64 + Math.sin(elapsed * 0.08 + layer.phase) * 0.025;
                const layerWidth = width * (0.85 + layer.depth * 0.55) * (1 + audio.bass * .16);
                const layerHeight = height * (0.3 + layer.depth * 0.35) * (1 + audio.bass * .1);
                // 少量宽雾层叠加，柔边纹理只在样式切换时生成
                ctx.globalAlpha = opacity * effects.edgeFade(x, y) * (0.25 + layer.depth * 0.18) * (1 + audio.mid * .35);
                ctx.drawImage(sprite, x * width - layerWidth / 2, y * height - layerHeight / 2, layerWidth, layerHeight);
            }
        },
    };
})();
