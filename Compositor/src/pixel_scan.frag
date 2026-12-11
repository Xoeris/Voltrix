#version 100
//_DEFINES_
// Mode-System "Pixel Scan" transition. A glowing scan front crosses the screen left to right, turning the frozen
// outgoing desktop into the live incoming one block by block. Blocks share one height and have random widths.
precision highp float;
uniform sampler2D tex;
uniform float alpha;
varying vec2 v_coords;
uniform vec2 size;   // physical output size in pixels
uniform float time;  // seconds since the scan started, 0..1.15
uniform vec3 tint;   // incoming mode colour

const float ROWS = 48.0;

float hash(vec2 p) {
    vec3 q = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yzx + 33.33);
    return fract((q.x + q.y) * q.z);
}

// Left edge of block k in a row, in pixels. Jittered edges give every block its own width.
float edgeOf(float k, float row, float cell) { return (k + 0.85 * hash(vec2(k, row))) * cell; }

float blockAt(float x, float row, float cell) {
    float k = floor(x / cell);
    return x < edgeOf(k, row, cell) ? k - 1.0 : k;
}

float frontAt(float t) {
    float p = clamp((t - 0.08) / 1.0, 0.0, 1.0);
    p = mix(p, 0.5 - 0.5 * cos(p * 3.14159265), 0.65);
    return mix(-0.24, 1.30, p);
}

// How far the scan has passed this block, as a fraction of the width (negative: not reached yet).
float passed(float k, float row, float cell, float front) {
    float mid = 0.5 * (edgeOf(k, row, cell) + edgeOf(k + 1.0, row, cell)) / size.x;
    float ragged = (hash(vec2(k + 17.0, row + 3.0)) - 0.5) * 0.085 + (hash(vec2(row, 9.0)) - 0.5) * 0.07;
    return front - mid + ragged;
}

// Brightness of a block: a few sparks ahead of the front, a hot edge, then a decaying trail.
float energy(float k, float row, float d) {
    float flick = hash(vec2(k * 3.0 + floor(time * 30.0), row + 41.0));
    if (d < 0.0) {
        float lit = step(0.80, hash(vec2(k + 5.0, row + 71.0)));
        return lit * smoothstep(-0.13, 0.0, d) * (0.35 + 0.5 * flick);
    }
    float hot = exp(-d / 0.022);
    float trail = step(0.62, hash(vec2(k + 29.0, row + 13.0))) * exp(-d / 0.075) * (0.35 + 0.45 * flick);
    return max(hot, trail);
}

void main() {
    vec2 px = v_coords * size;
    float rowH = size.y / ROWS;
    float cell = rowH * 2.4;
    float row = floor(px.y / rowH);
    float front = frontAt(time);

    float k = blockAt(px.x, row, cell);
    float d = passed(k, row, cell, front);

    // Outgoing desktop, breaking into its own blocks just before the front reaches them.
    float coarse = smoothstep(-0.09, -0.005, d);
    vec2 centre = vec2(0.5 * (edgeOf(k, row, cell) + edgeOf(k + 1.0, row, cell)), (row + 0.5) * rowH);
    vec3 old = texture2D(tex, mix(px, centre, step(0.35, coarse)) / size).rgb;
    old = mix(old, old * 0.55 + tint * 0.25, coarse * 0.6);
    float keep = 1.0 - step(0.0, d);
    vec4 col = vec4(old * keep, keep);

    // The block itself, with a hairline gap around it.
    float left = edgeOf(k, row, cell);
    float right = edgeOf(k + 1.0, row, cell);
    float inside = step(left + 1.0, px.x) * step(px.x, right - 1.0)
                 * step(row * rowH + 1.0, px.y) * step(px.y, (row + 1.0) * rowH - 1.0);
    float e = energy(k, row, d) * inside;
    vec3 face = mix(tint, vec3(1.0), smoothstep(0.55, 1.0, e) * 0.85);
    col = mix(col, vec4(face, 1.0), clamp(e, 0.0, 1.0));

    // Bloom: every lit block nearby spills light past its own rectangle.
    float tight = 0.0;
    float wide = 0.0;
    float frontPx = front * size.x;
    if (abs(px.x - frontPx) < size.x * 0.32) {
        for (int j = -2; j <= 2; j++) {
            float r = row + float(j);
            float k0 = blockAt(px.x, r, cell);
            for (int i = -2; i <= 2; i++) {
                float kk = k0 + float(i);
                float en = energy(kk, r, passed(kk, r, cell, front));
                if (en < 0.02) continue;
                vec2 lo = vec2(edgeOf(kk, r, cell), r * rowH);
                vec2 hi = vec2(edgeOf(kk + 1.0, r, cell), (r + 1.0) * rowH);
                float dist = length(max(max(lo - px, px - hi), 0.0));
                tight = max(tight, en * exp(-dist / (rowH * 0.22)));
                wide += en * exp(-dist / (rowH * 0.9));
            }
        }
    }
    float haze = exp(-abs(px.x - frontPx) / (size.x * 0.045));
    vec3 light = tint * (tight * 0.45 + min(wide * 0.16, 0.8) + haze * 0.28) + vec3(1.0) * tight * tight * 0.10;
    float fade = 1.0 - smoothstep(1.05, 1.15, time);
    col.rgb += light * (1.0 - e * 0.7) * fade;

    gl_FragColor = col * fade * alpha;
}
