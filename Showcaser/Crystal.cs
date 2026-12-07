using SkiaSharp;

namespace Voltrix.Showcaser;

/// <summary>The compositor's Crystal (Liquid Glass) material, ported from Compositor/src/gpu_blur.rs MASK_FRAGMENT.</summary>
internal sealed class Crystal : IDisposable
{
    private const string Source = @"
uniform shader tex;          // blurred backdrop, in stage coordinates
uniform float2 origin;       // stage position of the panel
uniform float2 size;
uniform float radius;
uniform float unit;           // screen units per drawn unit (above 1 inside a scaled tilt)

float4 main(float2 at) {
    float2 p = at * unit;
    float2 box = size * unit;
    float2 half_size = box * 0.5;
    float2 delta = p - half_size;
    float corner_r = min(radius * unit, min(half_size.x, half_size.y));
    float2 q = abs(delta) - (half_size - float2(corner_r));
    float dist = length(max(q, float2(0.0))) + min(max(q.x, q.y), 0.0) - corner_r;
    float2 normal = q.x > q.y ? float2(sign(delta.x), 0.0) : float2(0.0, sign(delta.y));
    if (max(q.x, q.y) > 0.0) normal = normalize(max(q, float2(0.0)) * sign(delta));
    float d = max(-dist, 0.0);
    float coverage = clamp(0.5 - dist, 0.0, 1.0);

    float bezel = clamp(min(box.x, box.y) * 0.20, 14.0, 34.0);
    float u = 1.0 - clamp(d / bezel, 0.0, 1.0);
    float u2 = u * u;
    float lens = (u2 / (1.0 - 0.62 * u2)) * 0.62;
    float2 disp = normal * (lens * bezel * 1.85);
    float2 base_p = origin + at;
    disp /= unit;
    float3 c = float3(tex.eval(base_p + disp * 0.84).r, tex.eval(base_p + disp).g, tex.eval(base_p + disp * 1.18).b);

    float luma = dot(c, float3(0.299, 0.587, 0.114));
    c = mix(float3(luma), c, 1.32);
    c = mix(c, float3(0.94, 0.97, 1.0), 0.045) + float3(mix(0.032, 0.006, clamp(p.y / max(box.y, 1.0), 0.0, 1.0)));

    float key_l = max(dot(normal, normalize(float2(-0.58, -0.81))), 0.0);
    float rim_l = max(dot(normal, normalize(float2(0.58, 0.81))), 0.0);
    float key_p = key_l * key_l;
    float rim_p = rim_l * rim_l;
    float bevel = u2 * sqrt(max(u, 0.0));
    c *= 1.0 - exp(-((d - bezel * 0.52) * (d - bezel * 0.52)) / (bezel * bezel * 0.09)) * 0.030;
    float lip = exp(-((d - 1.4) * (d - 1.4)) / 1.7);
    float caustic = exp(-((d - 4.5) * (d - 4.5)) / 7.0);
    float3 spec = (float3(0.96, 0.99, 1.0) * lip * (0.18 + 0.68 * key_p + 0.44 * rim_p)
                 + float3(0.90, 0.95, 1.0) * caustic * (0.06 + 0.14 * key_l + 0.08 * rim_l)
                 + float3(0.92, 0.96, 1.0) * bevel * (0.08 + 0.14 * key_l + 0.09 * rim_l)) * 0.55;
    return float4((c + spec) * coverage, coverage);
}";

    private readonly SKRuntimeEffect _effect;
    private SKShader? _backdrop;
    private SKImage? _image;
    private SKMatrix _toLocal;
    private float _unit = 1;

    public Crystal()
    {
        _effect = SKRuntimeEffect.CreateShader(Source, out var error)
                  ?? throw new InvalidOperationException("Crystal shader: " + error);
    }

    /// <summary>What the glass refracts this frame; the matrix maps its pixels into the space being drawn.</summary>
    public void Backdrop(SKImage image, SKMatrix toLocal)
    {
        _backdrop?.Dispose();
        (_image, _toLocal) = (image, toLocal);
        _backdrop = image.ToShader(SKShaderTileMode.Mirror, SKShaderTileMode.Mirror, Fx.Smooth, toLocal);
    }

    /// <summary>Refract something else for a while (the film's desktop has its own wallpaper).</summary>
    public IDisposable Over(SKImage image, SKMatrix toLocal)
    {
        var restore = new Restore(this, _backdrop, _image, _toLocal, _unit);
        (_image, _toLocal) = (image, toLocal);
        _backdrop = image.ToShader(SKShaderTileMode.Mirror, SKShaderTileMode.Mirror, Fx.Smooth, toLocal);
        return restore;
    }

    /// <summary>
    /// For glass drawn under its own transform <paramref name="m"/>: keeps refracting what is really
    /// behind it, and keeps the bevel the same thickness on screen.
    /// </summary>
    public IDisposable Under(SKMatrix m)
    {
        var restore = new Restore(this, _backdrop, _image, _toLocal, _unit);
        if (_image is null || !m.TryInvert(out var inverse)) return restore;
        _toLocal = inverse.PreConcat(_toLocal);
        _backdrop = _image.ToShader(SKShaderTileMode.Mirror, SKShaderTileMode.Mirror, Fx.Smooth, _toLocal);
        var a = m.MapPoint(0, 0);
        _unit *= Math.Max(.1f, SKPoint.Distance(a, m.MapPoint(100, 0)) / 100);
        return restore;
    }

    private sealed class Restore(Crystal owner, SKShader? previous, SKImage? image, SKMatrix toLocal, float unit) : IDisposable
    {
        public void Dispose()
        {
            if (owner._backdrop != previous) owner._backdrop?.Dispose();
            owner._backdrop = previous;
            (owner._image, owner._toLocal, owner._unit) = (image, toLocal, unit);
        }
    }

    public void Draw(SKCanvas c, SKRect r, float radius, float alpha = 1)
    {
        if (_backdrop is null || alpha <= 0 || r.Width < 1 || r.Height < 1) return;
        var uniforms = new SKRuntimeEffectUniforms(_effect)
        {
            ["origin"] = new[] { r.Left, r.Top },
            ["size"] = new[] { r.Width, r.Height },
            ["radius"] = radius,
            ["unit"] = _unit,
        };
        var children = new SKRuntimeEffectChildren(_effect) { ["tex"] = _backdrop };
        using var shader = _effect.ToShader(uniforms, children);
        using var paint = new SKPaint { Shader = shader, Color = SKColors.White.WithAlpha((byte)(255 * Fx.Clamp(alpha))), IsDither = true };
        c.Save();
        c.Translate(r.Left, r.Top);
        c.DrawRect(-1, -1, r.Width + 2, r.Height + 2, paint);
        c.Restore();
    }

    public void Dispose()
    {
        _backdrop?.Dispose();
        _effect.Dispose();
    }
}
