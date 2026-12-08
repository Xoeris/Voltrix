using SkiaSharp;

namespace Voltrix.Showcaser;

/// <summary>The compositor's mode-switch black hole (gpu_blur.rs MODE_BLACKHOLE_FRAGMENT, pass 2).</summary>
internal static class Storm
{
    private const string Source = @"
uniform shader tex;
uniform float2 size;
uniform float2 center;
uniform float horizon_r;
uniform float mode2_fade;
uniform float twist;
uniform float4 tint_ring;
uniform float time;

float4 main(float2 p) {
    float2 d = p - center;
    float r = max(length(d), 0.001);
    float2 dir = d / r;
    float ang = atan(d.y, d.x);
    float diag = max(length(size), 1.0);
    float3 tint = tint_ring.rgb;
    float ring_alpha = tint_ring.a;

    float swirl_ang = ang - time * 5.2 + 2.6 * exp(-abs(r - horizon_r) / max(diag * 0.08, 12.0));
    float turb = 0.65 + 0.22 * sin(swirl_ang * 5.0 + time * 7.0) + 0.14 * sin(swirl_ang * 11.0 - time * 11.0)
               + 0.09 * sin(swirl_ang * 19.0 + time * 17.0);
    float3 white_hot = mix(tint, float3(1.0, 0.99, 0.96), 0.78);

    float dist_out = max(r - horizon_r, 0.0);
    float band = max(horizon_r * 0.65, diag * 0.12);
    float pull_env = exp(-dist_out / band);
    float bend = min(horizon_r * 0.52, diag * 0.16) * pull_env;
    float spin = twist * pull_env * (0.45 + 0.55 * exp(-dist_out / max(horizon_r * 0.32, 24.0)));
    float2x2 rot = float2x2(cos(spin), sin(spin), -sin(spin), cos(spin));
    float overscan = 1.0 - 0.12 * clamp(abs(twist) / 1.85, 0.0, 1.0);

    float2 pr = center + (rot * dir * max(r - bend * 1.12, 0.0)) * overscan;
    float2 pg = center + (rot * dir * max(r - bend * 1.00, 0.0)) * overscan;
    float2 pb = center + (rot * dir * max(r - bend * 0.88, 0.0)) * overscan;
    float3 old_scene = float3(tex.eval(pr).r, tex.eval(pg).g, tex.eval(pb).b);
    float boost = dist_out / max(horizon_r * 0.22, 16.0);
    old_scene *= 1.0 + 0.75 * exp(-boost * boost) * ring_alpha;

    float outside_mask = smoothstep(horizon_r - max(diag * 0.010, 5.0), horizon_r + max(diag * 0.008, 4.0), r);
    float radial_t = clamp(r / max(horizon_r, 1.0), 0.0, 1.0);
    // A solid black disc; it only dissolves (centre first) as the next mode arrives.
    float disk_fade = 1.0 - smoothstep(radial_t * 0.45, radial_t * 0.45 + 0.55, mode2_fade);

    float rim_w = max(diag * 0.014, 10.0);
    float core_w = max(diag * 0.0045, 3.5);
    float x_corona = (r - horizon_r * 1.01) / (rim_w * 2.6);
    float x_photon = (r - horizon_r) / rim_w;
    float x_hot = (r - horizon_r) / core_w;
    float corona = exp(-x_corona * x_corona) * turb;
    float photon = exp(-x_photon * x_photon) * (0.75 + 0.45 * turb);
    float hot_edge = exp(-x_hot * x_hot);
    float3 ring_glow = (tint * (corona * 0.85 + photon * 1.35) + white_hot * (hot_edge * 1.45)) * ring_alpha;

    float3 out_rgb = clamp(old_scene * outside_mask + ring_glow, 0.0, 1.0);
    float out_a = clamp(outside_mask + (1.0 - outside_mask) * disk_fade, 0.0, 1.0);
    return float4(out_rgb, out_a);
}";

    private static readonly SKRuntimeEffect Effect =
        SKRuntimeEffect.CreateShader(Source, out var error) ?? throw new InvalidOperationException("Black hole shader: " + error);

    /// <summary>Draws <paramref name="old"/> being swallowed, over whatever the canvas already shows.</summary>
    public static void BlackHole(SKCanvas c, SKImage old, SKPoint centre, float progress, float time, SKColor tint)
    {
        var half = MathF.Sqrt(Film.W * Film.W + Film.H * Film.H) / 2;
        var p = Fx.Clamp(progress);
        // Radius and twist follow Launcher/ModeTransitionVfx.cs (radius is in half-diagonals, 0.024 to 1.44).
        // The disc first opens and holds, so it reads as a black hole before it takes the screen.
        var open = .30f * Fx.InOut(Fx.Seg(p, 0, .3f));
        var grow = Fx.Seg(p, .4f, 1);
        var radius = .024f + open + (1.42f - .30f) * grow * grow * (3 - 2 * grow);
        var settle = 1 - Fx.InOut(Fx.Seg(p, .55f, 1));
        var uniforms = new SKRuntimeEffectUniforms(Effect)
        {
            ["size"] = new[] { Film.W, Film.H },
            ["center"] = new[] { centre.X, centre.Y },
            ["horizon_r"] = radius * half,
            ["mode2_fade"] = Fx.Seg(p, .55f, .9f),
            ["twist"] = (1.85f * MathF.Sin(Math.Min(1, p * 1.15f) * MathF.PI * .85f) + .45f * (1 - p)) * settle,
            ["tint_ring"] = new[] { tint.Red / 255f, tint.Green / 255f, tint.Blue / 255f, Fx.Seg(p, 0, .08f) * (1 - Fx.Seg(p, .85f, 1)) },
            ["time"] = time,
        };
        using var scene = old.ToShader(SKShaderTileMode.Decal, SKShaderTileMode.Decal, Fx.Smooth,
            SKMatrix.CreateScale(Film.W / old.Width, Film.H / old.Height));
        var children = new SKRuntimeEffectChildren(Effect) { ["tex"] = scene };
        using var shader = Effect.ToShader(uniforms, children);
        using var paint = new SKPaint { Shader = shader };
        c.DrawRect(0, 0, Film.W, Film.H, paint);
    }
}
