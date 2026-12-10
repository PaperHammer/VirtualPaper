(() => {
    'use strict';
    const effects = window.vpAtmosphereEffects;
    effects.presets[5] = {
        createParticles: (intensity, style) => effects.createParticles(Math.round(48 + intensity * (style === 1 ? 2.5 : 1.9))),
        draw(ctx, particles, { dt, elapsed, width, height, scale, opacity, style, audio = effects.quietAudio }) {
            const slant = (style === 1 ? 0.32 : 0.12) + Math.sin(elapsed * 0.35) * 0.05;
            ctx.strokeStyle = '#d5e8ff'; ctx.lineCap = 'round';
            for (const p of particles) {
                const velocity = (0.45 + p.depth * 0.7) * (style === 1 ? 1.5 : 1);
                effects.drift(p, dt, velocity * slant * height / width, velocity);
                const x = (p.x - 0.05) * width, y = (p.y - 0.05) * height;
                const highlight = effects.accent(p, audio) + (p.depth > .8 ? audio.treble * .35 : 0);
                const length = Math.max(6, ((style === 1 ? 25 : 8) + p.depth * 25) * scale) * (1 + highlight * .65);
                ctx.globalAlpha = Math.min(1, opacity * (0.3 + p.depth * 0.6 + highlight * .6));
                ctx.lineWidth = Math.max(0.9, (0.8 + p.depth * 1.4) * scale) * (1 + highlight * .4);
                ctx.beginPath(); ctx.moveTo(x - slant * length, y - length); ctx.lineTo(x, y); ctx.stroke();
            }
        },
    };
})();
