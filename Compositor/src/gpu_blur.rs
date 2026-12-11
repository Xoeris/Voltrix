//! Real-time backdrop blur on the GPU (dual-Kawase), the way a system compositor does it.
//!
//! The desktop behind the shell panels is already rendered into a small offscreen texture by `render::capture_backdrop`.
//! Here that texture is shrunk and blurred in a few cheap fragment-shader passes, scaled back up, and composed into one
//! output-sized texture that contains the blurred picture only inside the panel shapes (rounded rectangles). Nothing is
//! read back to the CPU and no file is written: the compositor draws the result directly under the shell's panels.

use smithay::{
    backend::{
        allocator::Fourcc,
        renderer::{
            gles::{GlesRenderer, GlesTexProgram, GlesTexture, Uniform, UniformName, UniformType},
            Bind, Color32F, ExportMem, Frame, Offscreen, Renderer, Texture,
        },
    },
    utils::{Buffer, Physical, Rectangle, Size, Transform},
};

const DOWN_FRAGMENT: &str = r#"#version 100
//_DEFINES_
precision highp float;
uniform sampler2D tex;
uniform float alpha;
varying vec2 v_coords;
uniform vec2 halfpixel;
void main() {
    vec2 uv = v_coords;
    vec4 sum = texture2D(tex, uv) * 4.0;
    sum += texture2D(tex, uv - halfpixel);
    sum += texture2D(tex, uv + halfpixel);
    sum += texture2D(tex, uv + vec2(halfpixel.x, -halfpixel.y));
    sum += texture2D(tex, uv - vec2(halfpixel.x, -halfpixel.y));
    gl_FragColor = vec4((sum / 8.0).rgb, 1.0);
}
"#;

const UP_FRAGMENT: &str = r#"#version 100
//_DEFINES_
precision highp float;
uniform sampler2D tex;
uniform float alpha;
varying vec2 v_coords;
uniform vec2 halfpixel;
void main() {
    vec2 uv = v_coords;
    vec4 sum = texture2D(tex, uv + vec2(-halfpixel.x * 2.0, 0.0));
    sum += texture2D(tex, uv + vec2(-halfpixel.x, halfpixel.y)) * 2.0;
    sum += texture2D(tex, uv + vec2(0.0, halfpixel.y * 2.0));
    sum += texture2D(tex, uv + vec2(halfpixel.x, halfpixel.y)) * 2.0;
    sum += texture2D(tex, uv + vec2(halfpixel.x * 2.0, 0.0));
    sum += texture2D(tex, uv + vec2(halfpixel.x, -halfpixel.y)) * 2.0;
    sum += texture2D(tex, uv + vec2(0.0, -halfpixel.y * 2.0));
    sum += texture2D(tex, uv + vec2(-halfpixel.x, -halfpixel.y)) * 2.0;
    gl_FragColor = vec4((sum / 12.0).rgb, 1.0);
}
"#;

/// Draws the blurred picture inside a rounded rectangle: premultiplied colour, alpha from a signed-distance mask.
/// - `crystal == 0.0`: classic matte frosted `Glass`.
/// - `crystal >= 0.5`: iOS 26 Liquid Glass (blurred backdrop with convex optical meniscus refraction,
///   crown-glass RGB chromatic dispersion, UIVibrancy, and razor-thin grazing Fresnel specular rim).
const MASK_FRAGMENT: &str = r#"#version 100
//_DEFINES_
precision highp float;
uniform sampler2D tex;
uniform float alpha;
varying vec2 v_coords;
uniform vec2 size;          // destination clipped rectangle in physical pixels
uniform vec2 sub_offset;    // exact panel origin relative to dest.loc in physical pixels (supports sub-pixel & off-screen slides)
uniform vec2 exact_size;    // exact unclipped panel size in physical pixels
uniform vec4 radii;         // per-corner radii in pixels: top-left, top-right, bottom-right, bottom-left
uniform vec4 cuts;          // chamfer cut lengths in the same pixels: top-left, top-right, bottom-right, bottom-left
uniform vec4 src_box;       // the sampled part of the texture (x, y, w, h in texture coordinates 0..1)
uniform float crystal;      // 0 = Glass, 1 = Liquid Glass (blurred + meniscus refraction + specular rim)
uniform vec4 screen_edges;  // 1.0 on edges flush with screen border (left, top, right, bottom); all 1.0 = flat body
uniform float panel_alpha;  // cumulative panel opacity (0..1) for fade-in/out sync
uniform float inv_r;        // > 0: right-edge sidebar with top & bottom inverted rounded corners of radius inv_r
void main() {
    // v_coords address the source texture, not the panel: map them to 0..1 across `dest`, then to exact panel-local pixels.
    vec2 local = (v_coords - src_box.xy) / src_box.zw;
    vec2 p = local * size - sub_offset;
    vec2 half_size = exact_size * 0.5;
    float dist;
    vec2 normal;
    float d_edge;
    if (inv_r > 0.5) {
        float W = exact_size.x - inv_r;
        float d_right = p.x - W;
        normal = vec2(1.0, 0.0);
        if (p.y < inv_r) {
            vec2 to_c = vec2(W + inv_r, inv_r) - p;
            float len_c = max(length(to_c), 0.0001);
            d_right = inv_r - len_c;
            normal = to_c / len_c;
        } else if (p.y > exact_size.y - inv_r) {
            vec2 to_c = vec2(W + inv_r, exact_size.y - inv_r) - p;
            float len_c = max(length(to_c), 0.0001);
            d_right = inv_r - len_c;
            normal = to_c / len_c;
        }
        dist = max(max(-p.x, max(-p.y, p.y - exact_size.y)), max(d_right, p.x - exact_size.x));
        d_edge = max(-d_right, 0.0);
    } else {
        vec2 delta = p - half_size;
        float corner_r = delta.x < 0.0
            ? (delta.y < 0.0 ? radii.x : radii.w)
            : (delta.y < 0.0 ? radii.y : radii.z);
        corner_r = min(corner_r, min(half_size.x, half_size.y));
        vec2 q = abs(delta) - (half_size - vec2(corner_r));
        dist = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - corner_r;
        // Chamfered corners: a point is outside when it lies on the corner side of the diagonal cut line.
        const float diag = 0.70710678;
        dist = max(dist, (cuts.x - (p.x + p.y)) * diag);
        dist = max(dist, (cuts.y - ((exact_size.x - p.x) + p.y)) * diag);
        dist = max(dist, (cuts.z - ((exact_size.x - p.x) + (exact_size.y - p.y))) * diag);
        dist = max(dist, (cuts.w - (p.x + (exact_size.y - p.y))) * diag);
        normal = q.x > q.y ? vec2(sign(delta.x), 0.0) : vec2(0.0, sign(delta.y));
        if (max(q.x, q.y) > 0.0) normal = normalize(max(q, 0.0) * sign(delta));
        d_edge = max(-dist, 0.0);
    }
    float coverage = clamp(0.5 - dist, 0.0, 1.0) * panel_alpha;
    if (crystal < 0.5) {
        vec3 color = texture2D(tex, src_box.xy + clamp(local, vec2(0.0), vec2(1.0)) * src_box.zw).rgb;
        float luma = dot(color, vec3(0.299, 0.587, 0.114));
        color = mix(vec3(luma), color, 1.18);
        color = mix(color, vec3(18.0, 17.0, 24.0) / 255.0, 0.35);
        gl_FragColor = vec4(color * coverage, coverage);
        return;
    }
    float bezel = clamp(min(exact_size.x, exact_size.y) * 0.20, 14.0, 26.0);
    float flush = 0.0;
    flush = max(flush, screen_edges.x * (1.0 - smoothstep(0.0, bezel, p.x)));
    flush = max(flush, screen_edges.y * (1.0 - smoothstep(0.0, bezel, p.y)));
    flush = max(flush, screen_edges.z * (1.0 - smoothstep(0.0, bezel, exact_size.x - p.x)));
    flush = max(flush, screen_edges.w * (1.0 - smoothstep(0.0, bezel, exact_size.y - p.y)));
    if (screen_edges.x > 0.5 && screen_edges.y > 0.5 && screen_edges.z > 0.5 && screen_edges.w > 0.5) {
        flush = 1.0;
    }
    float live = 1.0 - flush;
    float d = d_edge;
    float u = 1.0 - clamp(d / bezel, 0.0, 1.0);
    // Strong curved convex glass meniscus on the blurred backdrop (100% blurred, unmistakable 3D bevel).
    float u2 = u * u;
    float lens = (u2 / (1.0 - 0.62 * u2)) * 0.62;
    vec2 disp_px = normal * (lens * bezel * 1.85 * live);
    vec2 base_uv = src_box.xy + local * src_box.zw;
    vec2 uv_per_px = src_box.zw / max(size, vec2(1.0));
    vec2 disp_uv = disp_px * uv_per_px;
    // Crown-glass RGB chromatic dispersion along the blurred meniscus refraction vector.
    float r = texture2D(tex, clamp(base_uv + disp_uv * 0.84, vec2(0.001), vec2(0.999))).r;
    float g = texture2D(tex, clamp(base_uv + disp_uv * 1.00, vec2(0.001), vec2(0.999))).g;
    float b = texture2D(tex, clamp(base_uv + disp_uv * 1.18, vec2(0.001), vec2(0.999))).b;
    vec3 c = vec3(r, g, b);
    // Apple UIVibrancy: crisp saturation boost + clean subtle sky reflection across the glass body.
    float luma = dot(c, vec3(0.299, 0.587, 0.114));
    c = mix(vec3(luma), c, 1.32);
    float sky_sheen = mix(0.032, 0.006, clamp(p.y / max(exact_size.y, 1.0), 0.0, 1.0));
    c = mix(c, vec3(0.94, 0.97, 1.0), 0.045) + vec3(sky_sheen);
    // Auto-darken: over a near-white backdrop the light text on the panel is unreadable. The brightness is averaged over a
    // wide neighbourhood (so text lines under the glass do not mottle it) and ramps in continuously, so nothing flickers
    // or switches; at or below 0.55 the glass is unchanged. Only the blurred backdrop is dimmed, the rim stays bright.
    vec2 reach = uv_per_px * 28.0;
    float around = 0.0;
    for (int i = -1; i <= 1; i++) {
        for (int j = -1; j <= 1; j++) {
            vec2 at = clamp(base_uv + vec2(float(i), float(j)) * reach, vec2(0.001), vec2(0.999));
            around += dot(texture2D(tex, at).rgb, vec3(0.299, 0.587, 0.114));
        }
    }
    c *= 1.0 - 0.62 * smoothstep(0.55, 0.95, around / 9.0);
    // 3D Liquid Glass outer bevel: luminous curved meniscus band + subtle inner transition depth + glossy Fresnel rim.
    float key_l = max(dot(normal, normalize(vec2(-0.58, -0.81))), 0.0);
    float rim_l = max(dot(normal, normalize(vec2(0.58, 0.81))), 0.0);
    float key_p = key_l * key_l;
    float rim_p = rim_l * rim_l;
    float bevel_curve = (u2 * sqrt(max(u, 0.0))) * live;
    float inner_dip = exp(-((d - bezel * 0.52) * (d - bezel * 0.52)) / (bezel * bezel * 0.09)) * live;
    c *= 1.0 - inner_dip * 0.030;
    float spec_lip = exp(-((d - 1.0) * (d - 1.0)) / 0.85) * live;
    float caustic = exp(-((d - 3.2) * (d - 3.2)) / 3.5) * live;
    vec3 spec = (vec3(0.96, 0.99, 1.0) * spec_lip * (0.18 + 0.68 * key_p + 0.44 * rim_p)
              + vec3(0.90, 0.95, 1.0) * caustic * (0.06 + 0.14 * key_l + 0.08 * rim_l)
              + vec3(0.92, 0.96, 1.0) * bevel_curve * (0.08 + 0.14 * key_l + 0.09 * rim_l)) * 0.35;
    gl_FragColor = vec4((c + spec) * coverage, coverage);
}
"#;

/// Fullscreen Mode-System growing blackhole shader (2-pass composite into `mode_result`):
/// - Pass 1 (`phase < -0.5`, where `inner_ratio = -phase - 1.0`): renders the incoming Next Mode desktop
///   INSIDE the growing blackhole (`r <= inner_r = horizon_r * inner_ratio`) with a spherical gravitational
///   lens warp near the inner event-horizon boundary.
/// - Pass 2 (`phase >= 0.0`, where `inner_ratio = phase`): renders the frozen outgoing Old Mode desktop
///   OUTSIDE the growing blackhole (`r > horizon_r`) with gravitational lensing and vortex frame-dragging swirl,
///   a pitch-black relativistic event-horizon ring between `inner_r` and `horizon_r` rimmed by the turbulent
///   mode-colored photon/accretion ring, and premultiplied alpha `0.0` inside `r < inner_r` so Pass 1
///   (the Next Mode) transitions smoothly from inside the center of the growing blackhole across the screen.
const MODE_BLACKHOLE_FRAGMENT: &str = r#"#version 100
//_DEFINES_
precision highp float;
uniform sampler2D tex;
uniform float alpha;
varying vec2 v_coords;
uniform vec2 size;       // physical output size in pixels
uniform vec2 center;     // singularity center in physical pixels
uniform float horizon_r; // outer event horizon radius in physical pixels
uniform float phase;     // < -0.5: Pass 1 (Next Mode inside), >= 0.0: Pass 2 (Old Mode outside + event horizon ring)
uniform float twist;     // swirl strength in radians
uniform vec4 tint_ring;  // rgb = mode icon tint (0..1), a = photon ring intensity (0..1)
uniform float time;      // elapsed seconds for turbulent plasma motion
void main() {
    vec2 p = v_coords * size;
    vec2 d = p - center;
    float r = max(length(d), 0.001);
    vec2 dir = d / r;
    float ang = atan(d.y, d.x);
    float diag = max(length(size), 1.0);
    vec3 tint = tint_ring.rgb;
    float ring_alpha = tint_ring.a;

    if (phase < -0.5) {
        float mode2_fade = clamp(-phase - 1.0, 0.0, 1.0);
        float inner_r = max(horizon_r, 1.0);
        float dist_rim = max(inner_r - r, 0.0);
        float band = max(inner_r * 0.42, 28.0);
        float rim_env = exp(-dist_rim / band) * ring_alpha * (1.0 - 0.35 * mode2_fade);
        float spin = -twist * 0.38 * rim_env;
        float bend = min(inner_r * 0.22, diag * 0.055) * rim_env;
        mat2 rot = mat2(cos(spin), sin(spin), -sin(spin), cos(spin));

        vec2 rawR = (center + rot * dir * (r + bend * 1.08)) / size;
        vec2 rawG = (center + rot * dir * (r + bend * 1.00)) / size;
        vec2 rawB = (center + rot * dir * (r + bend * 0.92)) / size;
        // Overscan: while the swirl is strong, sample a slightly smaller part of the screen so the tilted picture covers more of the display
        // and less black shows around it (the black wedge on the left edge in the recording).
        float overscan = 1.0 - 0.12 * clamp(abs(twist) / 1.85, 0.0, 1.0);
        vec2 mid = center / size;
        rawR = mid + (rawR - mid) * overscan;
        rawG = mid + (rawG - mid) * overscan;
        rawB = mid + (rawB - mid) * overscan;
        vec2 uvR = clamp(rawR, 0.0, 1.0);
        vec2 uvG = clamp(rawG, 0.0, 1.0);
        vec2 uvB = clamp(rawB, 0.0, 1.0);
        // Black fade lives OUTSIDE the screen (UV < 0 or > 1): full image up to the real edge, then smooth to black over grad_w beyond it.
        float grad_w1 = mix(0.0023, 0.0175, clamp(ring_alpha, 0.0, 1.0));
        float edgeR1 = smoothstep(-grad_w1, 0.0, min(min(rawR.x, 1.0 - rawR.x), min(rawR.y, 1.0 - rawR.y)));
        float edgeG1 = smoothstep(-grad_w1, 0.0, min(min(rawG.x, 1.0 - rawG.x), min(rawG.y, 1.0 - rawG.y)));
        float edgeB1 = smoothstep(-grad_w1, 0.0, min(min(rawB.x, 1.0 - rawB.x), min(rawB.y, 1.0 - rawB.y)));
        float edge1 = min(edgeR1, min(edgeG1, edgeB1));   // one shared fade: per-channel fades left red/green/blue fringes at the border instead of black
        vec3 new_scene = vec3(
            texture2D(tex, uvR).r,
            texture2D(tex, uvG).g,
            texture2D(tex, uvB).b
        ) * edge1;
        gl_FragColor = vec4(clamp(new_scene, 0.0, 1.0), 1.0);
    } else {
        float mode2_fade = clamp(phase, 0.0, 1.0);

        float swirl_ang = ang - time * 5.2 + 2.6 * exp(-abs(r - horizon_r) / max(diag * 0.08, 12.0));
        float turb = 0.65
            + 0.22 * sin(swirl_ang * 5.0 + time * 7.0)
            + 0.14 * sin(swirl_ang * 11.0 - time * 11.0)
            + 0.09 * sin(swirl_ang * 19.0 + time * 17.0);
        vec3 white_hot = mix(tint, vec3(1.0, 0.99, 0.96), 0.78);

        float dist_out = max(r - horizon_r, 0.0);
        float band = max(horizon_r * 0.65, diag * 0.12);
        float pull_env = exp(-dist_out / band);
        float bend = min(horizon_r * 0.52, diag * 0.16) * pull_env;
        float spin = twist * pull_env * (0.45 + 0.55 * exp(-dist_out / max(horizon_r * 0.32, 24.0)));
        mat2 rot = mat2(cos(spin), sin(spin), -sin(spin), cos(spin));

        vec2 rawR = (center + rot * dir * max(r - bend * 1.12, 0.0)) / size;
        vec2 rawG = (center + rot * dir * max(r - bend * 1.00, 0.0)) / size;
        vec2 rawB = (center + rot * dir * max(r - bend * 0.88, 0.0)) / size;
        float overscan = 1.0 - 0.12 * clamp(abs(twist) / 1.85, 0.0, 1.0);   // same overscan as pass 1
        vec2 mid = center / size;
        rawR = mid + (rawR - mid) * overscan;
        rawG = mid + (rawG - mid) * overscan;
        rawB = mid + (rawB - mid) * overscan;
        vec2 uvR = clamp(rawR, 0.0, 1.0);
        vec2 uvG = clamp(rawG, 0.0, 1.0);
        vec2 uvB = clamp(rawB, 0.0, 1.0);
        float grad_w2 = mix(0.0023, 0.0175, clamp(ring_alpha, 0.0, 1.0));
        float edgeR2 = smoothstep(-grad_w2, 0.0, min(min(rawR.x, 1.0 - rawR.x), min(rawR.y, 1.0 - rawR.y)));
        float edgeG2 = smoothstep(-grad_w2, 0.0, min(min(rawG.x, 1.0 - rawG.x), min(rawG.y, 1.0 - rawG.y)));
        float edgeB2 = smoothstep(-grad_w2, 0.0, min(min(rawB.x, 1.0 - rawB.x), min(rawB.y, 1.0 - rawB.y)));
        float edge2 = min(edgeR2, min(edgeG2, edgeB2));
        vec3 old_scene = vec3(
            texture2D(tex, uvR).r,
            texture2D(tex, uvG).g,
            texture2D(tex, uvB).b
        ) * edge2;
        old_scene *= 1.0 + 0.75 * exp(-pow(dist_out / max(horizon_r * 0.22, 16.0), 2.0)) * ring_alpha;

        // 0.0 inside the growing blackhole (r < horizon_r), 1.0 outside (r > horizon_r).
        float outside_mask = smoothstep(horizon_r - max(diag * 0.010, 5.0), horizon_r + max(diag * 0.008, 4.0), r);

        // Fade out the black disk inside horizon_r as Mode 2 fades in (center dissolves first, rim follows):
        float radial_t = clamp(r / max(horizon_r, 1.0), 0.0, 1.0);
        float disk_fade = pow(1.0 - mode2_fade, 2.2) * mix(0.25, 0.82, radial_t);

        float rim_w = max(diag * 0.014, 10.0);
        float core_w = max(diag * 0.0045, 3.5);
        float corona = exp(-pow((r - horizon_r * 1.01) / (rim_w * 2.6), 2.0)) * turb;
        float photon = exp(-pow((r - horizon_r) / rim_w, 2.0)) * (0.75 + 0.45 * turb);
        float hot_edge = exp(-pow((r - horizon_r) / core_w, 2.0));
        vec3 ring_glow = (tint * (corona * 0.85 + photon * 1.35) + white_hot * (hot_edge * 1.45)) * ring_alpha;

        // Premultiplied composite over Pass 1 (Mode 2):
        // final = old_scene * outside_mask + ring_glow + new_scene * (1.0 - out_a)
        vec3 out_rgb = clamp(old_scene * outside_mask + ring_glow, 0.0, 1.0);
        float out_a = clamp(outside_mask + (1.0 - outside_mask) * disk_fade, 0.0, 1.0);
        gl_FragColor = vec4(out_rgb, out_a);   // premultiplied
    }
}
"#;

/// Bends a window picture into the gravity funnel of `ssd::Funnel`, one smooth pass with anti-aliased edges (no strips).
/// Zenith on/off distortion wave: bends and softens the whole screen along a ring that leaves (or returns to) its source.
const SLICER_FRAGMENT: &str = include_str!("slicer.frag");

const PIXEL_SCAN_FRAGMENT: &str = include_str!("pixel_scan.frag");

const WAVE_FRAGMENT: &str = r#"#version 100
//_DEFINES_
precision highp float;
uniform sampler2D tex;
uniform float alpha;
varying vec2 v_coords;
uniform vec2 size;        // output size in pixels
uniform float wave_front;  // wave radius as a fraction of the output diagonal
uniform vec2 wave_center;  // wave source in output pixels
uniform float wave_signed; // fade envelope; negative = push outward, positive = pull inward
void main() {
    float wave_alpha = abs(wave_signed);
    float wave_sign = wave_signed < 0.0 ? -1.0 : 1.0;
    vec2 p = v_coords * size;
    vec2 wave_delta = p - wave_center;
    float wave_r = length(wave_delta);
    vec2 wave_dir = wave_r > 0.001 ? wave_delta / wave_r : vec2(0.0);
    float diagonal = length(size);
    float max_dim = max(size.x, size.y);
    float front = wave_front * diagonal;
    float width = max_dim * (0.032 + 0.090 * sin(3.14159265 * wave_front));
    float ring = exp(-pow((wave_r - front) / max(width, 1.0), 2.0));
    float well = exp(-wave_r / (diagonal * 0.72));
    float edge = min(min(p.x, size.x - p.x), min(p.y, size.y - p.y));
    float edge_lock = smoothstep(0.0, max_dim * 0.05, edge);
    float field = ring * 0.78 + well * 0.22;
    float magnetic_field = field * wave_alpha * edge_lock;
    // Pull the captured compositor toward the wave source. Clamping keeps the warp inside the output frame.
    float pull = diagonal * 0.045 * magnetic_field;
    vec2 source = clamp(p + wave_dir * pull * wave_sign, vec2(0.0), size);
    vec2 uv = source / size;
    // A small Gaussian-like blur follows the ripple and remains active at the screen edge, while the displacement itself is edge-locked.
    float blur_radius = max_dim * 0.012 * field * wave_alpha;
    vec2 blur_uv = vec2(blur_radius) / size;
    vec3 softened = texture2D(tex, uv).rgb * 0.25;
    softened += texture2D(tex, clamp(uv + vec2( blur_uv.x, 0.0), 0.0, 1.0)).rgb * 0.125;
    softened += texture2D(tex, clamp(uv + vec2(-blur_uv.x, 0.0), 0.0, 1.0)).rgb * 0.125;
    softened += texture2D(tex, clamp(uv + vec2(0.0,  blur_uv.y), 0.0, 1.0)).rgb * 0.125;
    softened += texture2D(tex, clamp(uv + vec2(0.0, -blur_uv.y), 0.0, 1.0)).rgb * 0.125;
    softened += texture2D(tex, clamp(uv + blur_uv, 0.0, 1.0)).rgb * 0.0625;
    softened += texture2D(tex, clamp(uv - blur_uv, 0.0, 1.0)).rgb * 0.0625;
    softened += texture2D(tex, clamp(uv + vec2(blur_uv.x, -blur_uv.y), 0.0, 1.0)).rgb * 0.0625;
    softened += texture2D(tex, clamp(uv + vec2(-blur_uv.x, blur_uv.y), 0.0, 1.0)).rgb * 0.0625;
    gl_FragColor = vec4(softened, 1.0);
}
"#;

const WARP_FRAGMENT: &str = r#"#version 100
//_DEFINES_
precision highp float;
uniform sampler2D tex;
uniform float alpha;
varying vec2 v_coords;
uniform vec4 box;   // where this texture lies on the output: x, y, w, h in output pixels
uniform vec4 ends;  // far_y, near_y, 1.0 when the icon is below the window, unused (output pixels)
uniform vec4 xs;    // far_cx, near_cx, far_w, near_w (output pixels)
void main() {
    vec2 p = box.xy + v_coords * box.zw;
    float span = ends.y - ends.x;
    float along = abs(span) < 0.01 ? -1.0 : (p.y - ends.x) / span;
    if (along < 0.0 || along > 1.0) { gl_FragColor = vec4(0.0); return; }
    float k = 1.0 - along;
    float width = max(xs.w + (xs.z - xs.w) * pow(k, 2.2), 1.0);
    float left = mix(xs.x, xs.y, 1.0 - k * k) - width * 0.5;
    float cover = clamp(min(p.x - left, left + width - p.x) + 0.5, 0.0, 1.0)
                * clamp(min(along, k) * abs(span) + 0.5, 0.0, 1.0);
    float v = ends.z > 0.5 ? along : k;
    gl_FragColor = texture2D(tex, vec2(clamp((p.x - left) / width, 0.0, 1.0), v)) * (cover * alpha);
}
"#;

pub(crate) fn compile_warp(renderer: &mut GlesRenderer) -> Option<GlesTexProgram> {
    renderer.compile_custom_texture_shader(WARP_FRAGMENT, &[
        UniformName::new("box", UniformType::_4f),
        UniformName::new("ends", UniformType::_4f),
        UniformName::new("xs", UniformType::_4f),
    ]).ok()
}

/// Draws `source` through `program` into a new transparent texture of `size`.
pub(crate) fn warp_pass(renderer: &mut GlesRenderer, program: &GlesTexProgram, source: &GlesTexture, size: Size<i32, Buffer>, alpha: f32, uniforms: &[Uniform<'_>]) -> Option<GlesTexture> {
    let mut target = Offscreen::<GlesTexture>::create_buffer(renderer, Fourcc::Abgr8888, size).ok()?;
    {
        let physical: Size<i32, Physical> = (size.w, size.h).into();
        let full = Rectangle::<i32, Physical>::from_size(physical);
        let mut framebuffer = renderer.bind(&mut target).ok()?;
        let mut frame = renderer.render(&mut framebuffer, physical, Transform::Normal).ok()?;
        frame.clear(Color32F::new(0.0, 0.0, 0.0, 0.0), &[full]).ok()?;
        let source_size = source.size();
        let src = Rectangle::<f64, Buffer>::from_size((f64::from(source_size.w), f64::from(source_size.h)).into());
        frame.render_texture_from_to(source, src, full, &[full], &[], Transform::Normal, alpha, Some(program), uniforms).ok()?;
        frame.finish().ok()?;
    }
    Some(target)
}

pub(crate) struct GpuBlur {
    down: GlesTexProgram,
    up: GlesTexProgram,
    mask: GlesTexProgram,
    /// Mode-System growing blackhole transition shader.
    mode_bh: Option<GlesTexProgram>,
    slicer: Option<GlesTexProgram>,
    pixel_scan: Option<GlesTexProgram>,
    wave: Option<GlesTexProgram>,
    wave_result: Option<GlesTexture>,
    wave_size: Size<i32, Buffer>,
    mode_old_scene: Option<GlesTexture>,
    mode_old_size: Size<i32, Buffer>,
    mode_old_captured: bool,
    mode_result: Option<GlesTexture>,
    mode_result_size: Size<i32, Buffer>,
    /// Mip-like chain: [0] = scene size / 2, [1] = / 4, [2] = / 8.
    chain: Vec<GlesTexture>,
    /// Scene size the chain was built for.
    scene_size: Size<i32, Buffer>,
    /// Output-sized texture (the monitor's real pixels) with the blurred picture inside the panel shapes. It used to be
    /// logical / 4, which made every panel edge a soft, 6 px wide ramp that spilled outside the panel as a dark halo.
    pub(crate) result: Option<GlesTexture>,
    result_size: Size<i32, Buffer>,
    /// Tiny picture of what is behind the sidebar rail, whose brightness the shell is told about.
    rail_sample: Option<GlesTexture>,
    rail_read: Option<std::time::Instant>,
    rail_pending: bool,
    rail_report: String,
}

pub(crate) fn crystal_style() -> bool {
    use std::sync::{Mutex, OnceLock};
    use std::time::{Duration, Instant};
    static CACHE: OnceLock<Mutex<(Instant, bool)>> = OnceLock::new();
    let cache = CACHE.get_or_init(|| Mutex::new((Instant::now() - Duration::from_secs(10), true)));
    let Ok(mut cached) = cache.lock() else { return true; };
    if cached.0.elapsed() >= Duration::from_secs(1) {
        let root = std::env::var_os("XDG_CONFIG_HOME").map(std::path::PathBuf::from)
            .or_else(|| std::env::var_os("HOME").map(|home| std::path::PathBuf::from(home).join(".config")));
        let text = root.and_then(|root| std::fs::read_to_string(root.join("voltrix").join("blur-style.json")).ok()).unwrap_or_default();
        cached.1 = !text.contains("\"glass\"");
        cached.0 = Instant::now();
    }
    cached.1
}

fn half(size: Size<i32, Buffer>) -> Size<i32, Buffer> {
    ((size.w / 2).max(1), (size.h / 2).max(1)).into()
}

/// Read a texture back: its size and RGBA bytes in readback row order.
pub(crate) fn read_back(renderer: &mut GlesRenderer, texture: &GlesTexture) -> Option<(Size<i32, Buffer>, Vec<u8>)> {
    let size = texture.size();
    let mapping = ExportMem::copy_texture(renderer, texture, Rectangle::<i32, Buffer>::from_size(size), Fourcc::Abgr8888).ok()?;
    let bytes = ExportMem::map_texture(renderer, &mapping).ok()?.to_vec();
    (bytes.len() >= (size.w as usize) * (size.h as usize) * 4).then_some((size, bytes))
}

/// Average RGBA of the pixel rectangle (x, y, w, h) of an RGBA image of `size`.
fn average(bytes: &[u8], size: Size<i32, Buffer>, x: i32, y: i32, w: i32, h: i32) -> [u32; 4] {
    let (mut sum, mut count) = ([0u64; 4], 0u64);
    for row in y.max(0)..(y + h).min(size.h) {
        for column in x.max(0)..(x + w).min(size.w) {
            let at = ((row * size.w + column) * 4) as usize;
            for channel in 0..4 { sum[channel] += u64::from(bytes[at + channel]); }
            count += 1;
        }
    }
    if count == 0 { return [0; 4]; }
    [(sum[0] / count) as u32, (sum[1] / count) as u32, (sum[2] / count) as u32, (sum[3] / count) as u32]
}

impl GpuBlur {
    /// One line describing what the blur actually produced, for session.log: the scene that was captured, the blurred
    /// picture, and for each panel the alpha/colour of the composed result at the panel's place, read both as stored
    /// and with the rows mirrored (a mirrored layout would show full alpha only in the second reading).
    pub(crate) fn probe(
        &self,
        renderer: &mut GlesRenderer,
        scene: &GlesTexture,
        regions: &[crate::render::BlurRegion],
        logical: Size<i32, smithay::utils::Logical>,
    ) -> Option<String> {
        let (scene_size, scene_bytes) = read_back(renderer, scene)?;
        let scene_avg = average(&scene_bytes, scene_size, 0, 0, scene_size.w, scene_size.h);
        let (mut lo, mut hi) = (255u32, 0u32);
        for pixel in scene_bytes.chunks_exact(4) {
            let luma = (u32::from(pixel[0]) * 3 + u32::from(pixel[1]) * 6 + u32::from(pixel[2])) / 10;
            lo = lo.min(luma); hi = hi.max(luma);
        }
        let blurred = self.chain.first()?;
        let (blurred_size, blurred_bytes) = read_back(renderer, blurred)?;
        let blurred_avg = average(&blurred_bytes, blurred_size, 0, 0, blurred_size.w, blurred_size.h);
        let result = self.result.as_ref()?;
        let (result_size, result_bytes) = read_back(renderer, result)?;
        let mut line = format!(
            "scene {}x{} avg rgb({},{},{}) luma {}..{}; blurred {}x{} avg rgb({},{},{}); result {}x{}",
            scene_size.w, scene_size.h, scene_avg[0], scene_avg[1], scene_avg[2], lo, hi,
            blurred_size.w, blurred_size.h, blurred_avg[0], blurred_avg[1], blurred_avg[2], result_size.w, result_size.h,
        );
        let (scale_x, scale_y) = (f64::from(result_size.w) / f64::from(logical.w.max(1)), f64::from(result_size.h) / f64::from(logical.h.max(1)));
        for (index, (rect, _, _, _, _)) in regions.iter().enumerate().take(6) {
            let x = (f64::from(rect[0]) * scale_x).floor() as i32;
            let y = (f64::from(rect[1]) * scale_y).floor() as i32;
            let w = ((f64::from(rect[2]) * scale_x).ceil() as i32).max(1);
            let h = ((f64::from(rect[3]) * scale_y).ceil() as i32).max(1);
            let stored = average(&result_bytes, result_size, x, y, w, h);
            let mirrored = average(&result_bytes, result_size, x, result_size.h - y - h, w, h);
            line.push_str(&format!(
                "; panel{index} {:.1}x{:.1}+{:.1}+{:.1} alpha {} (mirrored {}) rgb({},{},{})",
                rect[2], rect[3], rect[0], rect[1], stored[3], mirrored[3], stored[0], stored[1], stored[2],
            ));
        }
        Some(line)
    }

    /// Compile the shaders. Returns None (and the caller falls back to the CPU path) if the GL driver refuses them.
    pub(crate) fn new(renderer: &mut GlesRenderer) -> Option<Self> {
        let uniforms = [UniformName::new("halfpixel", UniformType::_2f)];
        let down = renderer.compile_custom_texture_shader(DOWN_FRAGMENT, &uniforms).ok()?;
        let up = renderer.compile_custom_texture_shader(UP_FRAGMENT, &uniforms).ok()?;
        let mask = renderer
            .compile_custom_texture_shader(MASK_FRAGMENT, &[
                UniformName::new("size", UniformType::_2f),
                UniformName::new("sub_offset", UniformType::_2f),
                UniformName::new("exact_size", UniformType::_2f),
                UniformName::new("radii", UniformType::_4f),
                UniformName::new("cuts", UniformType::_4f),
                UniformName::new("src_box", UniformType::_4f),
                UniformName::new("crystal", UniformType::_1f),
                UniformName::new("screen_edges", UniformType::_4f),
                UniformName::new("panel_alpha", UniformType::_1f),
                UniformName::new("inv_r", UniformType::_1f),
            ])
            .ok()?;
        let mode_bh = renderer.compile_custom_texture_shader(MODE_BLACKHOLE_FRAGMENT, &[
            UniformName::new("size", UniformType::_2f),
            UniformName::new("center", UniformType::_2f),
            UniformName::new("horizon_r", UniformType::_1f),
            UniformName::new("phase", UniformType::_1f),
            UniformName::new("twist", UniformType::_1f),
            UniformName::new("tint_ring", UniformType::_4f),
            UniformName::new("time", UniformType::_1f),
        ]).ok();
        let slicer = renderer.compile_custom_texture_shader(SLICER_FRAGMENT, &[
            UniformName::new("size", UniformType::_2f),
            UniformName::new("frame", UniformType::_1f),
        ]).ok();
        let pixel_scan = renderer.compile_custom_texture_shader(PIXEL_SCAN_FRAGMENT, &[
            UniformName::new("size", UniformType::_2f),
            UniformName::new("time", UniformType::_1f),
            UniformName::new("tint", UniformType::_3f),
        ]).ok();
        let wave = renderer.compile_custom_texture_shader(WAVE_FRAGMENT, &[
            UniformName::new("size", UniformType::_2f),
            UniformName::new("wave_front", UniformType::_1f),
            UniformName::new("wave_center", UniformType::_2f),
            UniformName::new("wave_signed", UniformType::_1f),
        ]).ok();
        Some(Self {
            down, up, mask, mode_bh, slicer, pixel_scan, wave,
            wave_result: None,
            wave_size: (0, 0).into(),
            mode_old_scene: None,
            mode_old_size: (0, 0).into(),
            mode_old_captured: false,
            mode_result: None,
            mode_result_size: (0, 0).into(),
            chain: Vec::new(),
            scene_size: (0, 0).into(),
            result: None,
            result_size: (0, 0).into(),
            rail_sample: None,
            rail_read: None,
            rail_pending: false,
            rail_report: String::new(),
        })
    }

    /// Writes `$XDG_RUNTIME_DIR/voltrix-rail-brightness` ("top height v0..v31", logical pixels and 0..255 from the top)
    /// when what is behind the left sidebar changes, windows included, so the shell can keep its icons readable.
    fn report_rail_brightness(&mut self, renderer: &mut GlesRenderer, regions: &[crate::render::BlurRegion], logical: Size<i32, smithay::utils::Logical>) -> Option<()> {
        const COLUMNS: i32 = 4;
        const ROWS: i32 = 32;
        // A read-back stalls the GPU, so at most about fifteen a second.
        if !self.rail_pending || self.rail_read.is_some_and(|at| at.elapsed() < std::time::Duration::from_millis(66)) {
            return None;
        }
        let rail = regions
            .iter()
            .map(|region| region.0)
            .find(|rect| rect[0] <= 1.0 && rect[2] < 120.0 && f64::from(rect[3]) > f64::from(logical.h) * 0.6)?;
        self.rail_pending = false;
        self.rail_read = Some(std::time::Instant::now());

        let blurred = self.chain.first()?.clone();
        let size = blurred.size();
        let scale_x = f64::from(size.w) / f64::from(logical.w.max(1));
        let scale_y = f64::from(size.h) / f64::from(logical.h.max(1));
        let source = Rectangle::<f64, Buffer>::new(
            (0.0, f64::from(rail[1]).max(0.0) * scale_y).into(),
            (f64::from(rail[2]).min(52.0) * scale_x, f64::from(rail[3]) * scale_y).into(),
        );
        if self.rail_sample.is_none() {
            self.rail_sample = Some(Self::texture(renderer, (COLUMNS, ROWS).into())?);
        }
        let mut sample = self.rail_sample.clone()?;
        {
            let physical: Size<i32, Physical> = (COLUMNS, ROWS).into();
            let full = Rectangle::<i32, Physical>::from_size(physical);
            let mut framebuffer = renderer.bind(&mut sample).ok()?;
            let mut frame = renderer.render(&mut framebuffer, physical, Transform::Normal).ok()?;
            frame.render_texture_from_to(&blurred, source, full, &[full], &[], Transform::Normal, 1.0, None, &[]).ok()?;
            let _ = frame.finish().ok()?;
        }

        let (read_size, bytes) = read_back(renderer, &sample)?;
        let mut report = format!("{:.0} {:.0}", rail[1], rail[3]);
        for row in 0..ROWS {
            let [r, g, b, _] = average(&bytes, read_size, 0, row, COLUMNS, 1);
            // Steps of 8, so noise in a playing video does not rewrite the file.
            report.push_str(&format!(" {}", ((r * 299 + g * 587 + b * 114) / 1000) & !7));
        }
        if report != self.rail_report {
            let path = std::path::Path::new(&std::env::var_os("XDG_RUNTIME_DIR")?).join("voltrix-rail-brightness");
            std::fs::write(path, &report).ok()?;
            self.rail_report = report;
        }
        Some(())
    }

    fn texture(renderer: &mut GlesRenderer, size: Size<i32, Buffer>) -> Option<GlesTexture> {
        Offscreen::<GlesTexture>::create_buffer(renderer, Fourcc::Abgr8888, size).ok()
    }

    fn ensure_chain(&mut self, renderer: &mut GlesRenderer, scene: Size<i32, Buffer>) -> Option<()> {
        if self.scene_size != scene || self.chain.len() != 3 {
            self.chain.clear();
            let mut size = scene;
            for _ in 0..3 {
                size = half(size);
                self.chain.push(Self::texture(renderer, size)?);
            }
            self.scene_size = scene;
        }
        Some(())
    }

    fn ensure(&mut self, renderer: &mut GlesRenderer, scene: Size<i32, Buffer>, out: Size<i32, Buffer>) -> Option<()> {
        self.ensure_chain(renderer, scene)?;
        if self.result.is_none() || self.result_size != out {
            self.result = Some(Self::texture(renderer, out)?);
            self.result_size = out;
        }
        Some(())
    }

    /// Dual-Kawase blur of a whole wallpaper texture (live video wallpaper under maximized windows).
    /// Returns the pure full-output blurred picture with no panel mask, dark tint, or crystal rim.
    pub(crate) fn run_wallpaper(
        &mut self,
        renderer: &mut GlesRenderer,
        scene: &GlesTexture,
        scene_changed: bool,
    ) -> Option<GlesTexture> {
        let scene_size = scene.size();
        let rebuilt = self.scene_size != scene_size || self.chain.len() != 3;
        self.ensure_chain(renderer, scene_size)?;
        if scene_changed || rebuilt {
            let mut source = scene.clone();
            for index in 0..3 {
                let source_size = source.size();
                let uniform = [Uniform::new("halfpixel", (0.5 / source_size.w as f32, 0.5 / source_size.h as f32))];
                let mut target = self.chain[index].clone();
                Self::pass(renderer, &source, &mut target, &self.down, &uniform)?;
                source = target;
            }
            for index in (0..2).rev() {
                let source_size = source.size();
                let uniform = [Uniform::new("halfpixel", (0.5 / source_size.w as f32, 0.5 / source_size.h as f32))];
                let mut target = self.chain[index].clone();
                Self::pass(renderer, &source, &mut target, &self.up, &uniform)?;
                source = target;
            }
        }
        self.chain.first().cloned()
    }

    /// One fullscreen pass: draw `source` into `target` with `program`.
    fn pass(
        renderer: &mut GlesRenderer,
        source: &GlesTexture,
        target: &mut GlesTexture,
        program: &GlesTexProgram,
        uniforms: &[Uniform<'_>],
    ) -> Option<()> {
        let size = target.size();
        let source_size = source.size();
        let mut framebuffer = renderer.bind(target).ok()?;
        let physical: Size<i32, Physical> = (size.w, size.h).into();
        let mut frame = renderer.render(&mut framebuffer, physical, Transform::Normal).ok()?;
        let dest = Rectangle::<i32, Physical>::from_size(physical);
        let src = Rectangle::<f64, Buffer>::from_size((f64::from(source_size.w), f64::from(source_size.h)).into());
        frame.render_texture_from_to(source, src, dest, &[dest], &[], Transform::Normal, 1.0, Some(program), uniforms).ok()?;
        frame.finish().ok()?;
        Some(())
    }

    /// Render `scene` bent by the Zenith wave into a texture of `out` size.
    pub(crate) fn wave(&mut self, renderer: &mut GlesRenderer, scene: &GlesTexture, out: Size<i32, Buffer>, front: f32, center: (f32, f32), signed_alpha: f32) -> Option<GlesTexture> {
        let program = self.wave.clone()?;
        let out: Size<i32, Buffer> = (out.w.max(1), out.h.max(1)).into();
        if self.wave_result.is_none() || self.wave_size != out {
            self.wave_result = Some(Self::texture(renderer, out)?);
            self.wave_size = out;
        }
        let mut target = self.wave_result.clone()?;
        let physical: Size<i32, Physical> = (out.w, out.h).into();
        let full = Rectangle::<i32, Physical>::from_size(physical);
        {
            let mut framebuffer = renderer.bind(&mut target).ok()?;
            let mut frame = renderer.render(&mut framebuffer, physical, Transform::Normal).ok()?;
            let source = scene.size();
            let src = Rectangle::<f64, Buffer>::from_size((f64::from(source.w), f64::from(source.h)).into());
            let uniforms = [
                Uniform::new("size", (out.w as f32, out.h as f32)),
                Uniform::new("wave_front", front),
                Uniform::new("wave_center", center),
                Uniform::new("wave_signed", signed_alpha),
            ];
            frame.render_texture_from_to(scene, src, full, &[full], &[], Transform::Normal, 1.0, Some(&program), &uniforms).ok()?;
            let _ = frame.finish().ok()?;
        }
        Some(target)
    }

    pub(crate) fn clear_mode_old_scene(&mut self) {
        self.mode_old_captured = false;
    }

    fn capture_mode_old_scene(&mut self, renderer: &mut GlesRenderer, scene: &GlesTexture) -> Option<()> {
        let size = scene.size();
        if self.mode_old_scene.is_none() || self.mode_old_size != size {
            self.mode_old_scene = Some(Self::texture(renderer, size)?);
            self.mode_old_size = size;
        }
        let mut dst = self.mode_old_scene.clone()?;
        let mut framebuffer = renderer.bind(&mut dst).ok()?;
        let physical: Size<i32, Physical> = (size.w, size.h).into();
        let mut frame = renderer.render(&mut framebuffer, physical, Transform::Normal).ok()?;
        let full = Rectangle::<i32, Physical>::from_size(physical);
        let src = Rectangle::<f64, Buffer>::from_size((f64::from(size.w), f64::from(size.h)).into());
        frame.render_texture_from_to(scene, src, full, &[full], &[full], Transform::Normal, 1.0, None, &[]).ok()?;
        let _ = frame.finish().ok()?;
        self.mode_old_captured = true;
        Some(())
    }

    /// The Mode-System "Slicer" and "Pixel Scan": the live incoming desktop (`scene`) with the frozen outgoing one
    /// drawn over it by the style's shader. A negative `phase` still captures the outgoing desktop; `time` is seconds
    /// since the effect started.
    pub(crate) fn mode_overlay(
        &mut self,
        renderer: &mut GlesRenderer,
        scene: &GlesTexture,
        out: Size<i32, Buffer>,
        phase: f32,
        time: f32,
        style: crate::mode_transition::TransitionStyle,
        tint: (f32, f32, f32),
    ) -> Option<GlesTexture> {
        use crate::mode_transition::TransitionStyle;
        let pixel_scan = style == TransitionStyle::PixelScan;
        let program = if pixel_scan { self.pixel_scan.clone() } else { self.slicer.clone() }?;
        if phase < -0.5 || !self.mode_old_captured {
            let _ = self.capture_mode_old_scene(renderer, scene);
        }
        if phase < 0.0 {
            return None;
        }
        let old_scene = self.mode_old_scene.clone()?;

        let out: Size<i32, Buffer> = (out.w.max(1), out.h.max(1)).into();
        if self.mode_result.is_none() || self.mode_result_size != out {
            self.mode_result = Some(Self::texture(renderer, out)?);
            self.mode_result_size = out;
        }
        let mut target = self.mode_result.clone()?;
        let physical: Size<i32, Physical> = (out.w, out.h).into();
        let full = Rectangle::<i32, Physical>::from_size(physical);
        {
            let mut framebuffer = renderer.bind(&mut target).ok()?;
            let mut frame = renderer.render(&mut framebuffer, physical, Transform::Normal).ok()?;
            frame.clear(Color32F::new(0.0, 0.0, 0.0, 1.0), &[full]).ok()?;
            let new_size = scene.size();
            let new_src = Rectangle::<f64, Buffer>::from_size((f64::from(new_size.w), f64::from(new_size.h)).into());
            frame.render_texture_from_to(scene, new_src, full, &[full], &[], Transform::Normal, 1.0, None, &[]).ok()?;
            let old_size = old_scene.size();
            let old_src = Rectangle::<f64, Buffer>::from_size((f64::from(old_size.w), f64::from(old_size.h)).into());
            let size = Uniform::new("size", (out.w as f32, out.h as f32));
            let uniforms = if pixel_scan {
                vec![size, Uniform::new("time", time.clamp(0.0, 1.15)), Uniform::new("tint", tint)]
            } else {
                vec![size, Uniform::new("frame", (time * 60.0).clamp(0.0, 64.0))]
            };
            frame.render_texture_from_to(&old_scene, old_src, full, &[full], &[], Transform::Normal, 1.0, Some(&program), &uniforms).ok()?;
            let _ = frame.finish().ok()?;
        }
        Some(target)
    }

    /// Render the fullscreen Mode-System growing blackhole shader:
    /// - Outside `horizon_r`: warps the frozen outgoing mode desktop (`mode_old_scene`).
    /// - Inside `horizon_r * inner_ratio`: reveals the live incoming Next Mode desktop (`scene`).
    #[allow(clippy::too_many_arguments)]
    pub(crate) fn mode_blackhole(
        &mut self,
        renderer: &mut GlesRenderer,
        scene: &GlesTexture,
        out: Size<i32, Buffer>,
        center: (f32, f32),
        horizon_r: f32,
        phase: f32,
        twist: f32,
        tint_ring: (f32, f32, f32, f32),
        time: f32,
    ) -> Option<GlesTexture> {
        let program = self.mode_bh.clone()?;
        if phase < -0.5 || !self.mode_old_captured {
            let _ = self.capture_mode_old_scene(renderer, scene);
        }
        if phase < 0.0 {
            return None;
        }
        let old_scene = self.mode_old_scene.clone().unwrap_or_else(|| scene.clone());
        let inner_ratio = phase.max(0.0).clamp(0.0, 1.0);

        let out: Size<i32, Buffer> = (out.w.max(1), out.h.max(1)).into();
        if self.mode_result.is_none() || self.mode_result_size != out {
            self.mode_result = Some(Self::texture(renderer, out)?);
            self.mode_result_size = out;
        }
        let mut target = self.mode_result.clone()?;
        let physical: Size<i32, Physical> = (out.w, out.h).into();
        let full = Rectangle::<i32, Physical>::from_size(physical);
        {
            let mut framebuffer = renderer.bind(&mut target).ok()?;
            let mut frame = renderer.render(&mut framebuffer, physical, Transform::Normal).ok()?;
            frame.clear(Color32F::new(0.0, 0.0, 0.0, 1.0), &[full]).ok()?;

            // Pass 1: Draw the incoming Next Mode (`scene`) inside the blackhole.
            {
                let new_size = scene.size();
                let new_src = Rectangle::<f64, Buffer>::from_size((f64::from(new_size.w), f64::from(new_size.h)).into());
                let pass1_uniforms = [
                    Uniform::new("size", (out.w as f32, out.h as f32)),
                    Uniform::new("center", center),
                    Uniform::new("horizon_r", horizon_r),
                    Uniform::new("phase", -(inner_ratio + 1.0)),
                    Uniform::new("twist", twist),
                    Uniform::new("tint_ring", tint_ring),
                    Uniform::new("time", time),
                ];
                frame.render_texture_from_to(scene, new_src, full, &[full], &[], Transform::Normal, 1.0, Some(&program), &pass1_uniforms).ok()?;
            }

            // Pass 2: Draw the frozen outgoing mode (`old_scene`) outside the blackhole + event-horizon ring
            // + photon ring, with premultiplied alpha 0.0 inside `inner_r` so Pass 1 shows through the blackhole core.
            let old_size = old_scene.size();
            let old_src = Rectangle::<f64, Buffer>::from_size((f64::from(old_size.w), f64::from(old_size.h)).into());
            let pass2_uniforms = [
                Uniform::new("size", (out.w as f32, out.h as f32)),
                Uniform::new("center", center),
                Uniform::new("horizon_r", horizon_r),
                Uniform::new("phase", inner_ratio),
                Uniform::new("twist", twist),
                Uniform::new("tint_ring", tint_ring),
                Uniform::new("time", time),
            ];
            frame.render_texture_from_to(&old_scene, old_src, full, &[full], &[], Transform::Normal, 1.0, Some(&program), &pass2_uniforms).ok()?;
            let _ = frame.finish().ok()?;
        }
        Some(target)
    }

    /// Blur `scene` (the desktop behind the panels) and compose the result for the given panel `regions`
    /// (x, y, w, h, radius in logical pixels of an output of `logical` size). Returns false if any GL step failed.
    pub(crate) fn run(
        &mut self,
        renderer: &mut GlesRenderer,
        scene: &GlesTexture,
        scene_changed: bool,
        regions: &[crate::render::BlurRegion],
        logical: Size<i32, smithay::utils::Logical>,
        out: Size<i32, Buffer>,
    ) -> bool {
        let out: Size<i32, Buffer> = (out.w.max(1), out.h.max(1)).into();
        let scene_size = scene.size();
        if self.ensure(renderer, scene_size, out).is_none() { return false; }
        if scene_changed {
            // Down: scene -> /2 -> /4, then up: /4 -> /2 (lighter, crisper realtime frosted blur).
            let mut source = scene.clone();
            for index in 0..2 {
                let source_size = source.size();
                let uniform = [Uniform::new("halfpixel", (0.5 / source_size.w as f32, 0.5 / source_size.h as f32))];
                let mut target = self.chain[index].clone();
                if Self::pass(renderer, &source, &mut target, &self.down, &uniform).is_none() { return false; }
                source = target;
            }
            {
                let source_size = source.size();
                let uniform = [Uniform::new("halfpixel", (0.5 / source_size.w as f32, 0.5 / source_size.h as f32))];
                let mut target = self.chain[0].clone();
                if Self::pass(renderer, &source, &mut target, &self.up, &uniform).is_none() { return false; }
            }
        }
        self.rail_pending |= scene_changed;
        self.report_rail_brightness(renderer, regions, logical);

        // Compose: transparent texture, then one masked draw per panel rectangle.
        let blurred = self.chain[0].clone();
        let Some(mut result) = self.result.clone() else { return false; };
        let physical: Size<i32, Physical> = (out.w, out.h).into();
        let Ok(mut framebuffer) = renderer.bind(&mut result) else { return false; };
        let Ok(mut frame) = renderer.render(&mut framebuffer, physical, Transform::Normal) else { return false; };
        let full = Rectangle::<i32, Physical>::from_size(physical);
        if frame.clear(Color32F::new(0.0, 0.0, 0.0, 0.0), &[full]).is_err() { return false; }
        let blurred_size = blurred.size();
        let is_crystal = crystal_style();
        for (rect, radius, cuts, radii, panel_alpha) in regions {
            let scale_x = out.w as f64 / f64::from(logical.w.max(1));
            let scale_y = out.h as f64 / f64::from(logical.h.max(1));
            let px_x = f64::from(rect[0]) * scale_x;
            let px_y = f64::from(rect[1]) * scale_y;
            let px_w = f64::from(rect[2]) * scale_x;
            let px_h = f64::from(rect[3]) * scale_y;
            let x0 = px_x.floor() as i32;
            let y0 = px_y.floor() as i32;
            let x1 = (px_x + px_w).ceil() as i32;
            let y1 = (px_y + px_h).ceil() as i32;
            let dest = Rectangle::<i32, Physical>::new((x0, y0).into(), ((x1 - x0).max(1), (y1 - y0).max(1)).into()).intersection(full);
            let Some(dest) = dest else { continue; };
            let sub_offset = ((px_x - f64::from(dest.loc.x)) as f32, (px_y - f64::from(dest.loc.y)) as f32);
            let exact_size = (px_w.max(1.0) as f32, px_h.max(1.0) as f32);
            let (screen_edges, inv_r) = if *radius < -1.5 {
                // Sidebar with analytical top & bottom inverted rounded corners of radius (-*radius) on right edge.
                ((if px_x <= 1.0 { 1.0f32 } else { 0.0f32 }, 0.0f32, 0.0f32, 0.0f32), (-*radius) * scale_x as f32)
            } else if *radius < 0.0 {
                ((1.0f32, 1.0f32, 1.0f32, 1.0f32), 0.0f32)
            } else {
                (
                    (
                        if px_x <= 1.0 { 1.0f32 } else { 0.0f32 },
                        if px_y <= 1.0 { 1.0f32 } else { 0.0f32 },
                        if px_x + px_w >= f64::from(out.w) - 1.0 { 1.0f32 } else { 0.0f32 },
                        if px_y + px_h >= f64::from(out.h) - 1.0 { 1.0f32 } else { 0.0f32 },
                    ),
                    0.0f32,
                )
            };
            let eff_radii = (
                radii[0] * scale_x as f32,
                radii[1] * scale_x as f32,
                radii[2] * scale_x as f32,
                radii[3] * scale_x as f32,
            );
            let eff_cuts = (cuts[0] * scale_x as f32, cuts[1] * scale_x as f32, cuts[2] * scale_x as f32, cuts[3] * scale_x as f32);
            // Single pass on blurred backdrop: keeps the outer bevel smoothly blurred while refracting optically.
            let src = Rectangle::<f64, Buffer>::new(
                (f64::from(dest.loc.x) / f64::from(out.w) * f64::from(blurred_size.w), f64::from(dest.loc.y) / f64::from(out.h) * f64::from(blurred_size.h)).into(),
                (f64::from(dest.size.w) / f64::from(out.w) * f64::from(blurred_size.w), f64::from(dest.size.h) / f64::from(out.h) * f64::from(blurred_size.h)).into(),
            );
            let uniforms = [
                Uniform::new("size", (dest.size.w as f32, dest.size.h as f32)),
                Uniform::new("sub_offset", sub_offset),
                Uniform::new("exact_size", exact_size),
                Uniform::new("radii", eff_radii),
                Uniform::new("cuts", eff_cuts),
                Uniform::new("src_box", (
                    (src.loc.x / f64::from(blurred_size.w)) as f32, (src.loc.y / f64::from(blurred_size.h)) as f32,
                    (src.size.w / f64::from(blurred_size.w)) as f32, (src.size.h / f64::from(blurred_size.h)) as f32,
                )),
                Uniform::new("crystal", if is_crystal { 1.0f32 } else { 0.0f32 }),
                Uniform::new("screen_edges", screen_edges),
                Uniform::new("panel_alpha", *panel_alpha),
                Uniform::new("inv_r", inv_r),
            ];
            if frame.render_texture_from_to(&blurred, src, dest, &[Rectangle::from_size(dest.size)], &[], Transform::Normal, 1.0, Some(&self.mask), &uniforms).is_err() {
                return false;
            }
        }
        frame.finish().is_ok()
    }
}
