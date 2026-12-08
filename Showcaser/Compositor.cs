using SkiaSharp;

namespace Voltrix.Showcaser;

/// <summary>
/// The compositor's own motion, ported: the window spring with squeeze and the gravity funnel
/// (Compositor/src/shell/ssd.rs, WARP_FRAGMENT) and the Zenith distortion wave (WAVE_FRAGMENT).
/// </summary>
internal static class Compositor
{
    /// <summary>ssd.rs spring(): 0→1 over raw 0..1, with the remaining decay envelope.</summary>
    public static (float Value, float Decay) Spring(float raw, float damping = .76f)
    {
        if (raw >= 1) return (1, 0);
        var time = Math.Max(0, raw) * 1.45f;
        var root = MathF.Sqrt(1 - damping * damping);
        var decay = MathF.Exp(-damping * MathF.Tau * time);
        var phase = MathF.Tau * root * time;
        return (1 - decay * (MathF.Cos(phase) + damping / root * MathF.Sin(phase)), decay);
    }

    /// <summary>A rectangle travelling between two places, stretched along its path while it moves.</summary>
    public static SKRect Morph(SKRect from, SKRect to, float raw)
    {
        var (t, decay) = Spring(raw);
        var squeeze = .03f * decay * MathF.Sin(MathF.PI * Fx.Clamp(raw)) * 6;
        var w = Math.Max(1, Fx.Lerp(from.Width, to.Width, t));
        var h = Math.Max(1, Fx.Lerp(from.Height, to.Height, t));
        if (Math.Abs(to.MidX - from.MidX) >= Math.Abs(to.MidY - from.MidY)) { w *= 1 + squeeze; h *= 1 - squeeze; }
        else { h *= 1 + squeeze; w *= 1 - squeeze; }
        var x = Fx.Lerp(from.MidX, to.MidX, t);
        var y = Fx.Lerp(from.MidY, to.MidY, t);
        return SKRect.Create(x - w / 2, y - h / 2, w, h);
    }

    private static SKRuntimeEffect Compile(string source) =>
        SKRuntimeEffect.CreateShader(source, out var error) ?? throw new InvalidOperationException("Compositor shader: " + error);

    private static readonly SKRuntimeEffect Warp = Compile(@"
uniform shader tex;
uniform float2 image;
uniform float4 ends;
uniform float4 xs;
float4 main(float2 p) {
    float span = ends.y - ends.x;
    float along = abs(span) < 0.01 ? -1.0 : (p.y - ends.x) / span;
    if (along < 0.0 || along > 1.0) { return float4(0.0); }
    float k = 1.0 - along;
    float width = max(xs.w + (xs.z - xs.w) * pow(k, 2.2), 1.0);
    float left = mix(xs.x, xs.y, 1.0 - k * k) - width * 0.5;
    float cover = clamp(min(p.x - left, left + width - p.x) + 0.5, 0.0, 1.0)
                * clamp(min(along, k) * abs(span) + 0.5, 0.0, 1.0);
    float v = ends.z > 0.5 ? along : k;
    return tex.eval(float2(clamp((p.x - left) / width, 0.0, 1.0), v) * image) * cover;
}");

    /// <summary>Bends <paramref name="picture"/> (shown at <paramref name="window"/>) into <paramref name="hole"/>; t 0 = whole, 1 = swallowed.</summary>
    public static void Funnel(SKCanvas c, SKImage picture, SKRect window, SKPoint hole, float t)
    {
        if (t >= .999f) return;
        if (t <= .001f)
        {
            // Resting open: no warp, so draw it plainly with smooth edges. The shader's own edge
            // breaks into stray dashes when the camera tilts it.
            using var smooth = new SKPaint { IsAntialias = true };
            c.DrawImage(picture, window, Fx.Smooth, smooth);
            return;
        }
        static float Ease(float x) { x = Fx.Clamp(x); return x * x * (3 - 2 * x); }
        var below = hole.Y >= window.MidY;
        float nearEdge = below ? window.Bottom : window.Top, farEdge = below ? window.Top : window.Bottom;
        var near = Ease(t / .45f);
        var farY = Fx.Lerp(farEdge, hole.Y, Ease((t - .25f) / .75f));
        var nearY = Fx.Lerp(nearEdge, hole.Y, near);
        var uniforms = new SKRuntimeEffectUniforms(Warp)
        {
            ["image"] = new[] { (float)picture.Width, picture.Height },
            ["ends"] = new[] { farY, nearY, below ? 1f : 0f, 0f },
            ["xs"] = new[]
            {
                Fx.Lerp(window.MidX, hole.X, Ease((t - .3f) / .7f)), Fx.Lerp(window.MidX, hole.X, near),
                Fx.Lerp(window.Width, 1, Ease((t - .12f) / .88f)), Fx.Lerp(window.Width, 1, near),
            },
        };
        using var shader = picture.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, Fx.Smooth);
        var children = new SKRuntimeEffectChildren(Warp) { ["tex"] = shader };
        using var warped = Warp.ToShader(uniforms, children);
        using var paint = new SKPaint { Shader = warped };
        c.DrawRect(new SKRect(Math.Min(window.Left, hole.X) - 4, Math.Min(farY, nearY) - 2,
            Math.Max(window.Right, hole.X) + 4, Math.Max(farY, nearY) + 2), paint);
    }

    // The wave carries one scene into the next: behind the ring is the new one, ahead of it the old.
    private static readonly SKRuntimeEffect Wave = Compile(@"
uniform shader tex;
uniform shader next;
uniform float2 size;
uniform float2 old_scale;
uniform float wave_front;
uniform float wave_alpha;

float4 main(float2 p) {
    float2 centre = size * 0.5;
    float2 delta = p - centre;
    float r = length(delta);
    float2 dir = r > 0.001 ? delta / r : float2(0.0);
    float diagonal = length(size);
    float max_dim = max(size.x, size.y);
    float front = wave_front * diagonal * 0.62;
    float width = max_dim * (0.032 + 0.090 * sin(3.14159265 * wave_front));
    float x = (r - front) / max(width, 1.0);
    float ring = exp(-x * x);
    float field = ring * 0.78 + exp(-r / (diagonal * 0.72)) * 0.22;
    float edge = min(min(p.x, size.x - p.x), min(p.y, size.y - p.y));
    float2 source = clamp(p - dir * diagonal * 0.045 * field * wave_alpha * smoothstep(0.0, max_dim * 0.05, edge), float2(0.0), size);
    float blur = max_dim * 0.012 * field * wave_alpha;
    float ahead = smoothstep(front - width, front + width, r);
    float3 a = float3(0.0);
    float3 b = float3(0.0);
    for (int i = 0; i < 5; i++) {
        float2 o = i == 0 ? float2(0.0) : i == 1 ? float2(blur, 0.0) : i == 2 ? float2(-blur, 0.0) : i == 3 ? float2(0.0, blur) : float2(0.0, -blur);
        a += tex.eval((source + o) * old_scale).rgb * 0.2;
        b += next.eval(source + o).rgb * 0.2;
    }
    float3 colour = mix(b, a, ahead) + float3(1.0, 0.78, 0.16) * ring * wave_alpha * 0.32;
    return float4(colour, 1.0);
}");

    public static void Zenith(SKCanvas c, SKImage old, SKImage next, float progress)
    {
        var uniforms = new SKRuntimeEffectUniforms(Wave)
        {
            ["size"] = new[] { Film.W, Film.H },
            ["old_scale"] = new[] { old.Width / Film.W, old.Height / Film.H },
            ["wave_front"] = Fx.Clamp(progress),
            ["wave_alpha"] = MathF.Sin(MathF.PI * Fx.Clamp(progress)),
        };
        using var a = old.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, Fx.Smooth);
        using var b = next.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, Fx.Smooth,
            SKMatrix.CreateScale(Film.W / next.Width, Film.H / next.Height));
        var children = new SKRuntimeEffectChildren(Wave) { ["tex"] = a, ["next"] = b };
        using var shader = Wave.ToShader(uniforms, children);
        using var paint = new SKPaint { Shader = shader };
        c.DrawRect(0, 0, Film.W, Film.H, paint);
    }
}
