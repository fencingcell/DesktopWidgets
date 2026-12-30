using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using DesktopWidgets.Core.Logging;
using DesktopWidgets.Win32.Graphics;
using WpfBrush = System.Windows.Media.Brush;

namespace DesktopWidgets.App.Effects;

/// <summary>
/// GPU HLSL ps_3_0 Liquid Glass optical lens ShaderEffect inspired by rdev/liquid-glass-react and bilalgursen/liquid-glass.
/// Implements:
///   - Super-rounded SDF capsule mask with hardware sub-pixel anti-aliasing
///   - Convex curved bezel height profile & Snell's Law rim refraction (crystal clear center, bent edges)
///   - Physical RGB chromatic aberration (prism dispersion along high-curvature edges + cursor ripple)
///   - Dynamic cursor-driven elastic liquid bulge & grazing Fresnel specular rim highlight
/// </summary>
public sealed class LiquidGlassLensEffect : ShaderEffect
{
    private const string HlslSource = """
        sampler2D implicitInput : register(s0);

        // c0: (width, height, cornerRadius, bezelWidth)
        float4 CardGeom : register(c0);
        // c1: (mouseNormX, mouseNormY, hoverStrength, pressStrength)
        float4 PointerState : register(c1);
        // c2: (refractionStrength, aberrationStrength, tintOpacity, isLightTheme)
        float4 OpticalParams : register(c2);
        // c3: (marginNormX, marginNormY, ambientR, ambientG)
        float4 MarginAndGlowA : register(c3);
        // c4: (ambientB, ambientStrength, isEditMode, unused)
        float4 GlowAndState : register(c4);
        // c5: (glowCenterX, glowCenterY, glowRadiusScale, glowStrengthScale)
        float4 GlowLayout : register(c5);

        float sdRoundedBox(float2 p, float2 b, float r)
        {
            float2 q = abs(p) - b + r;
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
        }

        float4 main(float2 uv : TEXCOORD) : COLOR
        {
            float2 size = max(CardGeom.xy, float2(16.0, 16.0));
            float radius = min(CardGeom.z, min(size.x, size.y) * 0.48);
            float bezel = max(CardGeom.w, 4.0);

            float2 p = (uv - 0.5) * size;
            float2 halfSize = size * 0.5 - 1.0;

            float d = sdRoundedBox(p, halfSize, radius);
            float mask = saturate(0.5 - d);
            if (mask <= 0.001) return float4(0.0, 0.0, 0.0, 0.0);

            // Analytical SDF outward normal
            float2 eps = float2(1.0, 0.0);
            float2 grad = float2(
                sdRoundedBox(p + eps.xy, halfSize, radius) - sdRoundedBox(p - eps.xy, halfSize, radius),
                sdRoundedBox(p + eps.yx, halfSize, radius) - sdRoundedBox(p - eps.yx, halfSize, radius));
            float2 n2d = normalize(grad + float2(1e-5, 1e-5));

            // Curved liquid glass dome: strong refraction near outer bevel, crystal flat in center
            float edgeDist = max(0.0, -d);
            float t = saturate(edgeDist / bezel);
            float dome = sqrt(max(0.03, 1.0 - (1.0 - t) * (1.0 - t)));
            float rimSlope = (1.0 - t) / dome;

            // Elastic cursor lens dent / ripple
            float2 mousePx = (PointerState.xy - 0.5) * size;
            float2 toMouse = p - mousePx;
            float mouseDist = length(toMouse);
            float cursorRadius = min(size.x, size.y) * 0.48;
            float cursorInfluence = exp(-(mouseDist * mouseDist) / max(1.0, cursorRadius * cursorRadius));
            float2 cursorNormal = toMouse / (mouseDist + 10.0);
            float hover = PointerState.z;
            float press = PointerState.w;

            float2 refractPx = -n2d * rimSlope * OpticalParams.x
                               - cursorNormal * cursorInfluence * (hover * 8.5 + press * 14.0);

            // Map card UV into padded backdrop texture so edge bending samples real outer pixels cleanly
            float2 margin = MarginAndGlowA.xy;
            float2 scaleUv = 1.0 - 2.0 * margin;
            float2 baseUV = margin + uv * scaleUv;
            float2 refractUV = (refractPx / size) * scaleUv;

            // Physical RGB Chromatic Aberration (prism split at curved rim & cursor ripple)
            float disp = OpticalParams.y * (pow(1.0 - t, 1.5) + cursorInfluence * hover * 0.55);
            float2 uvR = saturate(baseUV + refractUV * (1.0 + disp));
            float2 uvG = saturate(baseUV + refractUV);
            float2 uvB = saturate(baseUV + refractUV * (1.0 - disp));

            // Ultra-subtle optical softening (crystal clear center, gently refracted rim)
            float2 stepUv = (float2(1.1, 1.1) / size) * (0.35 + (1.0 - t) * 1.15);
            float rC = (tex2D(implicitInput, uvR).r * 2.0
                      + tex2D(implicitInput, uvR + float2(stepUv.x, 0.0)).r
                      + tex2D(implicitInput, uvR - float2(stepUv.x, 0.0)).r
                      + tex2D(implicitInput, uvR + float2(0.0, stepUv.y)).r
                      + tex2D(implicitInput, uvR - float2(0.0, stepUv.y)).r) / 6.0;

            float gC = (tex2D(implicitInput, uvG).g * 2.0
                      + tex2D(implicitInput, uvG + float2(stepUv.x, 0.0)).g
                      + tex2D(implicitInput, uvG - float2(stepUv.x, 0.0)).g
                      + tex2D(implicitInput, uvG + float2(0.0, stepUv.y)).g
                      + tex2D(implicitInput, uvG - float2(0.0, stepUv.y)).g) / 6.0;

            float bC = (tex2D(implicitInput, uvB).b * 2.0
                      + tex2D(implicitInput, uvB + float2(stepUv.x, 0.0)).b
                      + tex2D(implicitInput, uvB - float2(stepUv.x, 0.0)).b
                      + tex2D(implicitInput, uvB + float2(0.0, stepUv.y)).b
                      + tex2D(implicitInput, uvB - float2(0.0, stepUv.y)).b) / 6.0;

            float3 refracted = float3(rC, gC, bC);

            // Deep smoked Liquid Glass optical attenuation (keeps crisp refraction without bright glare)
            float isLight = OpticalParams.w;
            float luma = dot(refracted, float3(0.299, 0.587, 0.114));
            float brightnessScale = lerp(0.74, 0.98, isLight);
            refracted = saturate(lerp(float3(luma, luma, luma), refracted, 1.12) * brightnessScale);

            float3 tintColor = lerp(float3(0.03, 0.04, 0.07), float3(0.96, 0.98, 1.0), isLight);
            float effectiveTint = lerp(saturate(OpticalParams.z + 0.14), OpticalParams.z, isLight);
            float3 col = lerp(refracted, tintColor, effectiveTint);

            // Restrained ambient glow inside the lens (tracks media art or sun/moon celestial position)
            float3 ambColor = min(float3(MarginAndGlowA.z, MarginAndGlowA.w, GlowAndState.x), float3(0.84, 0.84, 0.84));
            float ambStrength = GlowAndState.y * saturate(GlowLayout.w);
            float2 glowCenter = GlowLayout.xy;
            float glowRadius = max(0.35, GlowLayout.z);
            float2 ambDelta = (uv - glowCenter) * float2(1.4, 1.8) / glowRadius;
            float ambFalloff = exp(-dot(ambDelta, ambDelta));
            col = lerp(col, saturate(col + ambColor * 0.24), ambStrength * ambFalloff * 0.34);

            // Refined dark-mode Fresnel specular rim + dynamic cursor edge gleam
            float fresnel = pow(1.0 - t, 3.8);
            float crispRim = saturate(1.0 - abs(edgeDist - 1.05) / 1.25);

            float2 skyDir = normalize(float2(-0.68, -0.74));
            float topLeftSpec = pow(saturate(dot(n2d, skyDir)), 2.2);
            float bottomBounce = pow(saturate(dot(n2d, float2(0.55, 0.84))), 2.6);

            float2 mouseLightDir = normalize(mousePx - p + float2(1e-4, 1e-4));
            float cursorRim = pow(saturate(dot(n2d, mouseLightDir)), 1.9) * cursorInfluence * hover;

            float3 rimColor = float3(0.78, 0.84, 0.96) * topLeftSpec
                            + float3(0.64, 0.72, 0.88) * bottomBounce * 0.55
                            + float3(0.92, 0.95, 1.0) * cursorRim * 0.95;

            float topGloss = saturate((0.22 - uv.y) * 2.6) * (1.0 - t * 0.65) * 0.045;
            float cursorCaustic = cursorInfluence * (hover * 0.11 + press * 0.10);

            col += rimColor * (fresnel * 0.20 + crispRim * 0.28);
            col += float3(0.88, 0.92, 1.0) * (topGloss + cursorCaustic);

            // Subtle cyan outline cue when in Edit Mode
            float isEdit = GlowAndState.z;
            col = lerp(col, float3(0.45, 0.76, 0.95), crispRim * isEdit * 0.55);

            col = saturate(col);
            return float4(col * mask, mask);
        }
        """;

    private static readonly Lazy<PixelShader?> CompiledShader = new(() =>
    {
        var bytecode = HlslShaderCompiler.CompilePixelShader(HlslSource, "main", "ps_3_0");
        if (bytecode is null)
        {
            return null;
        }

        try
        {
            var ps = new PixelShader();
            ps.SetStreamSource(new MemoryStream(bytecode));
            ps.Freeze();
            return ps;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to create WPF PixelShader from compiled bytecode", ex);
            return null;
        }
    });

    public static bool IsSupported => CompiledShader.Value is not null;

    public static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty(nameof(Input), typeof(LiquidGlassLensEffect), 0);

    public static readonly DependencyProperty CardGeomProperty =
        DependencyProperty.Register(nameof(CardGeom), typeof(Point4D), typeof(LiquidGlassLensEffect),
            new UIPropertyMetadata(new Point4D(280, 140, 24, 24), PixelShaderConstantCallback(0)));

    public static readonly DependencyProperty PointerStateProperty =
        DependencyProperty.Register(nameof(PointerState), typeof(Point4D), typeof(LiquidGlassLensEffect),
            new UIPropertyMetadata(new Point4D(0.5, 0.5, 0, 0), PixelShaderConstantCallback(1)));

    public static readonly DependencyProperty OpticalParamsProperty =
        DependencyProperty.Register(nameof(OpticalParams), typeof(Point4D), typeof(LiquidGlassLensEffect),
            new UIPropertyMetadata(new Point4D(18.0, 0.22, 0.10, 0.0), PixelShaderConstantCallback(2)));

    public static readonly DependencyProperty MarginAndGlowAProperty =
        DependencyProperty.Register(nameof(MarginAndGlowA), typeof(Point4D), typeof(LiquidGlassLensEffect),
            new UIPropertyMetadata(new Point4D(0.08, 0.12, 0, 0), PixelShaderConstantCallback(3)));

    public static readonly DependencyProperty GlowAndStateProperty =
        DependencyProperty.Register(nameof(GlowAndState), typeof(Point4D), typeof(LiquidGlassLensEffect),
            new UIPropertyMetadata(new Point4D(0, 0, 0, 0), PixelShaderConstantCallback(4)));

    public static readonly DependencyProperty GlowLayoutProperty =
        DependencyProperty.Register(nameof(GlowLayout), typeof(Point4D), typeof(LiquidGlassLensEffect),
            new UIPropertyMetadata(new Point4D(0.22, 0.50, 1.0, 1.0), PixelShaderConstantCallback(5)));

    public LiquidGlassLensEffect()
    {
        PixelShader = CompiledShader.Value;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(CardGeomProperty);
        UpdateShaderValue(PointerStateProperty);
        UpdateShaderValue(OpticalParamsProperty);
        UpdateShaderValue(MarginAndGlowAProperty);
        UpdateShaderValue(GlowAndStateProperty);
        UpdateShaderValue(GlowLayoutProperty);
    }

    public WpfBrush Input
    {
        get => (WpfBrush)GetValue(InputProperty);
        set => SetValue(InputProperty, value);
    }

    public Point4D CardGeom
    {
        get => (Point4D)GetValue(CardGeomProperty);
        set => SetValue(CardGeomProperty, value);
    }

    public Point4D PointerState
    {
        get => (Point4D)GetValue(PointerStateProperty);
        set => SetValue(PointerStateProperty, value);
    }

    public Point4D OpticalParams
    {
        get => (Point4D)GetValue(OpticalParamsProperty);
        set => SetValue(OpticalParamsProperty, value);
    }

    public Point4D MarginAndGlowA
    {
        get => (Point4D)GetValue(MarginAndGlowAProperty);
        set => SetValue(MarginAndGlowAProperty, value);
    }

    public Point4D GlowAndState
    {
        get => (Point4D)GetValue(GlowAndStateProperty);
        set => SetValue(GlowAndStateProperty, value);
    }

    public Point4D GlowLayout
    {
        get => (Point4D)GetValue(GlowLayoutProperty);
        set => SetValue(GlowLayoutProperty, value);
    }
}
