#version 100
//_DEFINES_
// Mode-System "Slicer" transition. Draws the frozen outgoing desktop over the live incoming one:
// two slashes, the four pieces fly apart with sparks, then a third cut opens onto the new mode.
// All timings are frames at 60 fps, measured from the reference video.
precision highp float;
uniform sampler2D tex;
uniform float alpha;
varying vec2 v_coords;
uniform vec2 size;    // physical output size in pixels
uniform float frame;  // elapsed time in 60 fps frames, 0..64

// Piecewise-linear keyframe segment.
#define K(f0, v0, f1, v1) if (frame >= f0) v = mix(v0, v1, clamp((frame - f0) / (f1 - f0), 0.0, 1.0));

float zoomKey() { float v = 1.0;
    K(4.0,1.0,5.5,1.07) K(12.0,1.07,15.0,1.095) K(15.0,1.095,18.0,1.07) K(18.0,1.07,21.0,1.03)
    K(21.0,1.03,26.0,1.0) K(38.0,1.0,39.0,1.035) K(39.0,1.035,46.0,1.08) K(46.0,1.08,55.0,1.14) return v; }
float tiltKey() { float v = 0.0;
    K(4.0,0.0,5.0,0.012) K(9.0,0.012,15.0,0.021) K(15.0,0.021,21.0,0.004) K(21.0,0.004,26.0,0.0) return v; }
float splitKey() { float v = 0.0;
    K(13.0,0.0,15.0,0.05) K(15.0,0.05,18.0,0.2) K(18.0,0.2,21.0,0.48) K(21.0,0.48,23.0,0.62)
    K(23.0,0.62,26.0,0.75) K(26.0,0.75,29.0,0.87) K(29.0,0.87,32.0,1.0) K(32.0,1.0,38.0,1.1)
    K(38.0,1.1,46.0,1.3) K(46.0,1.3,53.0,1.85) K(53.0,1.85,61.0,2.8) return v; }
float bandKey() { float v = 0.0;
    K(43.0,0.0,46.0,0.04) K(46.0,0.04,48.0,0.08) K(48.0,0.08,50.0,0.13) K(50.0,0.13,51.0,0.19)
    K(51.0,0.19,53.0,0.28) K(53.0,0.28,55.0,0.38) K(55.0,0.38,57.0,0.48) K(57.0,0.48,59.0,0.65)
    K(59.0,0.65,61.0,0.8) K(61.0,0.8,64.0,1.25) return v; }
float smearKey() { float v = 0.0;
    K(4.0,0.0,5.0,0.01) K(5.0,0.01,7.0,0.0) K(11.0,0.0,15.0,0.018) K(15.0,0.018,19.0,0.005)
    K(26.0,0.005,32.0,0.012) K(32.0,0.012,35.0,0.003) K(38.0,0.003,41.0,0.022) K(41.0,0.022,46.0,0.05)
    K(46.0,0.05,53.0,0.11) K(53.0,0.11,59.0,0.09) K(59.0,0.09,64.0,0.0) return v; }

float gauss(float x, float w) { float t = x / w; return exp(-t * t); }
float hash(float n) { return fract(sin(n * 127.1 + 311.7) * 43758.5453); }

const vec2 DA = vec2(0.9085, 0.4179);   // slash A, 24.7 degrees down
const vec2 NA = vec2(0.4179, -0.9085);
const vec2 DB = vec2(0.8434, -0.5373);  // slash B, 32.5 degrees up
const vec2 NB = vec2(-0.5373, -0.8434);
const vec3 GLOW = vec3(1.0, 0.34, 0.26);
const vec3 HOT = vec3(1.0, 0.78, 0.64);

vec3 screenAt(vec2 q, float asp) { return texture2D(tex, q / vec2(asp, 1.0)).rgb; }

// One rigid piece: inverse-transform q, keep it only if it lands in that piece's wedge.
void piece(inout vec4 acc, vec2 q, float asp, vec2 c, float s, vec2 off, float deg, float sa, float sb) {
    float a = -radians(deg) * min(s, 1.7);
    vec2 d = q - c - off * s;
    vec2 src = c + vec2(cos(a) * d.x - sin(a) * d.y, sin(a) * d.x + cos(a) * d.y);
    float da = dot(src - c, NA);
    float db = dot(src - c, NB);
    if (da * sa < 0.0 || db * sb < 0.0) return;
    if (src.x < 0.0 || src.y < 0.0 || src.x > asp || src.y > 1.0) return;
    vec3 col = screenAt(src, asp);
    float edge = min(abs(da), abs(db));
    float rim = smoothstep(13.0, 19.0, frame);
    col = mix(col, vec3(1.0, 0.30, 0.20), clamp(gauss(edge, 0.032) * rim * 0.9, 0.0, 1.0));
    col += HOT * gauss(edge, 0.008) * rim * 0.35;
    acc = vec4(col, 1.0);
}

// The sliced outgoing desktop, premultiplied; gaps are black until the new mode may show through.
vec4 sliced(vec2 q, float asp) {
    vec2 c = vec2(0.41 * asp, 0.673);
    float s = splitKey();
    vec4 acc = vec4(0.0, 0.0, 0.0, 1.0 - smoothstep(52.0, 61.0, frame));
    if (s <= 0.0) {
        if (q.x >= 0.0 && q.y >= 0.0 && q.x <= asp && q.y <= 1.0) acc = vec4(screenAt(q, asp), 1.0);
        return acc;
    }
    piece(acc, q, asp, c, s, vec2(0.030, -0.071), -11.0,  1.0,  1.0); // top
    piece(acc, q, asp, c, s, vec2(0.152, -0.028),   9.0,  1.0, -1.0); // right
    piece(acc, q, asp, c, s, vec2(-0.134, 0.048),  -8.0, -1.0,  1.0); // left
    piece(acc, q, asp, c, s, vec2(0.076, 0.183),    6.0, -1.0, -1.0); // bottom
    return acc;
}

void main() {
    float asp = size.x / size.y;
    vec2 p = v_coords * vec2(asp, 1.0);
    vec2 mid = vec2(asp, 1.0) * 0.5;
    float tilt = -tiltKey();
    vec2 d = (p - mid) / zoomKey();
    vec2 q = mid + vec2(cos(tilt) * d.x - sin(tilt) * d.y, sin(tilt) * d.x + cos(tilt) * d.y);

    // Third cut: the halves slide apart, leaving a widening window onto the new mode.
    vec2 p0 = vec2(0.23 * asp, 1.0);
    vec2 d3 = normalize(vec2(0.55 * asp, -1.0));
    vec2 n3 = vec2(-d3.y, d3.x);
    float e = dot(p - p0, n3);
    float band = bandKey();
    vec2 pushed = q - sign(e) * n3 * band;

    float smear = smearKey();
    vec4 col = vec4(0.0);
    float jitter = fract(sin(dot(v_coords * size, vec2(12.9898, 78.233))) * 43758.5453) - 0.5;
    for (int i = 0; i < 15; i++) {
        float t = (float(i) + jitter) / 14.0 - 0.5;
        col += sliced(pushed + d3 * smear * t * 2.0, asp);
    }
    col /= 15.0;
    // Inside the third cut nothing of the old mode is left.
    if (band > 0.0) col *= smoothstep(band - 0.012 - smear * 0.5, band + 0.012 + smear * 0.5, abs(e));

    // Ghost double image on the first hit.
    float ghost = (frame >= 4.5 && frame < 8.0) ? 0.42 * (1.0 - smoothstep(6.0, 8.0, frame)) : 0.0;
    if (ghost > 0.0) col = mix(col, sliced(pushed + vec2(0.022, 0.014), asp), ghost);

    // Red haze lifting the blacks.
    float haze = smoothstep(3.0, 5.0, frame) * (1.0 - smoothstep(8.0, 12.0, frame));
    float lum = dot(col.rgb, vec3(0.299, 0.587, 0.114));
    col.rgb += vec3(0.15, 0.075, 0.06) * haze * (1.0 - lum) * col.a;

    vec2 c = vec2(0.41 * asp, 0.673);
    vec2 r = q - c;
    float u = q.x / asp;

    // Slash A sweeps left to right, slash B right to left.
    float thin = 1.0 - 0.7 * smoothstep(15.0, 28.0, frame);
    float fadeBeam = 1.0 - smoothstep(25.0, 31.0, frame);
    float ia = 0.0;
    { float v = 0.0; K(2.5,0.0,3.0,0.22) K(3.0,0.22,4.0,0.32) K(4.0,0.32,5.5,0.78) K(5.5,0.78,7.0,1.15)
      float k = 0.0; if (frame >= 2.5) k = mix(0.6, 1.0, smoothstep(5.0, 9.0, frame));
      ia = k * fadeBeam * (1.0 - smoothstep(v - 0.05, v, u)); }
    float ib = 0.0;
    { float v = 1.15; K(10.0,1.05,11.0,0.7) K(11.0,0.7,12.0,0.38) K(12.0,0.38,13.0,-0.15)
      float k = 0.0; if (frame >= 10.0) k = mix(0.5, 1.0, smoothstep(11.0, 14.0, frame));
      ib = k * fadeBeam * smoothstep(v, v + 0.05, u); }
    float ea = dot(r, NA);
    float eb = dot(r, NB);
    float glow = max(gauss(ea, 0.017 * thin) * ia, gauss(eb, 0.014 * thin) * ib);
    float core = max(gauss(ea, 0.0042 * thin) * ia, gauss(eb, 0.0036 * thin) * ib);
    // Dark scorch riding next to slash A before the pieces part.
    float scorch = gauss(ea - 0.008, 0.0022) * ia * smoothstep(8.0, 10.0, frame) * (1.0 - smoothstep(18.0, 22.0, frame));
    col.rgb *= 1.0 - 0.65 * scorch;
    col = mix(col, vec4(GLOW, 1.0), clamp(glow * 0.78, 0.0, 1.0));
    col = mix(col, vec4(HOT, 1.0), clamp(core * 0.85, 0.0, 1.0));

    // Flare where the slashes cross.
    float flare = 0.0;
    { float v = 0.0; K(6.0,0.0,7.0,0.55) K(7.0,0.55,10.0,0.3) K(10.0,0.3,14.0,0.9) K(14.0,0.9,21.0,1.0)
      K(21.0,1.0,25.0,0.55) K(25.0,0.55,28.0,0.0) flare = v; }
    float star = exp(-length(r) / 0.018) + 0.7 * gauss(r.y, 0.0018) * exp(-abs(r.x) / 0.09);
    col.rgb += vec3(1.0, 0.78, 0.40) * star * flare;

    // Sparks shaken out of the cuts, falling.
    if (frame > 16.0 && frame < 48.0 && min(abs(ea), abs(eb)) < 0.3) {
        float lit = 0.0;
        for (int i = 0; i < 110; i++) {
            float n = float(i);
            float age = frame - (16.0 + hash(n) * 22.0);
            float life = 8.0 + hash(n + 1.0) * 10.0;
            if (age < 0.0 || age > life) continue;
            vec2 dir = hash(n + 2.0) < 0.5 ? DA : DB;
            vec2 nrm = vec2(-dir.y, dir.x);
            vec2 born = c + dir * (hash(n + 3.0) * 0.85 - 0.4) + nrm * (hash(n + 4.0) - 0.5) * 0.09;
            vec2 vel = vec2((hash(n + 5.0) - 0.5) * 0.007, 0.001 + hash(n + 6.0) * 0.006);
            vec2 head = born + vel * age + vec2(0.0, 0.00022) * age * age;
            vec2 along = normalize(vel + vec2(0.0, 0.00044) * age) * (0.012 + hash(n + 7.0) * 0.024);
            vec2 w = q - head;
            float h = clamp(dot(-w, along) / dot(along, along), 0.0, 1.0);
            lit = max(lit, gauss(length(w + along * h), 0.0017) * (1.0 - 0.7 * age / life) * (1.0 - 0.5 * h));
        }
        col = mix(col, vec4(1.0, 0.88, 0.76, 1.0), clamp(lit * 1.3, 0.0, 1.0));
    }

    // The bright third blade: drawn top-down, then retreating toward the bottom-left.
    if (frame > 35.0 && frame < 63.0) {
        float bottom = 0.0;
        { float v = 0.0; K(35.0,0.0,37.0,0.5) K(37.0,0.5,39.0,1.15) bottom = v; }
        float top = 0.0;
        { float v = -0.1; K(46.0,-0.1,48.0,0.05) K(48.0,0.05,50.0,0.22) K(50.0,0.22,55.0,0.58)
          K(55.0,0.58,59.0,0.72) K(59.0,0.72,62.0,0.95) top = v; }
        float vis = (1.0 - smoothstep(bottom - 0.06, bottom, p.y)) * smoothstep(top, top + 0.14, p.y);
        float k = vis * (1.0 - 0.85 * smoothstep(47.0, 60.0, frame));
        col = mix(col, vec4(GLOW * 0.95, 1.0), clamp(gauss(e, 0.011) * k * 0.9, 0.0, 1.0));
        col = mix(col, vec4(HOT, 1.0), clamp(gauss(e, 0.0022) * k, 0.0, 1.0));
        col = mix(col, vec4(0.55, 0.04, 0.03, 1.0), clamp(gauss(e - 0.006, 0.0018) * k, 0.0, 1.0));
    }

    col *= 1.0 - smoothstep(62.0, 64.0, frame);
    gl_FragColor = col * alpha;
}
