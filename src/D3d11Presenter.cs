using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

internal sealed partial class D3d11Presenter : IDisposable
{
    private const uint DXGI_FORMAT_R32G32B32A32_FLOAT = 2;
    private const uint DXGI_FORMAT_R8G8B8A8_UNORM = 28;
    private const uint DXGI_FORMAT_R32_FLOAT = 41;
    private const uint DXGI_FORMAT_R8_UNORM = 61;
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;

    private const uint DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
    private const uint DXGI_SWAP_EFFECT_DISCARD = 0;
    private const uint DXGI_SWAP_EFFECT_FLIP_DISCARD = 4;
    private const uint D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint D3D11_USAGE_DEFAULT = 0;
    private const uint D3D11_USAGE_DYNAMIC = 2;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_BIND_CONSTANT_BUFFER = 0x4;
    private const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    private const uint D3D11_BIND_UNORDERED_ACCESS = 0x80;
    private const uint D3D11_CPU_ACCESS_WRITE = 0x10000;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const uint D3D11_MAP_READ = 1;
    private const uint D3D11_MAP_WRITE_DISCARD = 4;
    private const uint D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP = 5;
    private const uint D3D11_FILTER_MIN_MAG_MIP_POINT = 0x0;
    private const uint D3D11_FILTER_MIN_MAG_MIP_LINEAR = 0x15;
    private const uint D3D11_TEXTURE_ADDRESS_WRAP = 1;
    private const uint D3D11_TEXTURE_ADDRESS_CLAMP = 3;
    private const uint D3D11_COMPARISON_NEVER = 1;
    private const uint D3D11_FILL_SOLID = 3;
    private const uint D3D11_CULL_NONE = 1;
    private const uint D3D11_BLEND_ONE = 2;
    private const uint D3D11_BLEND_INV_SRC_ALPHA = 6;
    private const uint D3D11_BLEND_OP_ADD = 1;
    private const byte D3D11_COLOR_WRITE_ENABLE_ALL = 0x0F;

    private static readonly Guid IID_ID3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private const string PresentShaderSource = @"
cbuffer QuadParams : register(b0)
{
    float4 rectNdc;   // left, top, right, bottom in NDC
    float4 uvRect;    // u0, v0, u1, v1
    float4 texInfo;   // srcW, srcH, dstW, dstH
    float4 cockpitPose; // xy translation, roll, flags (1 lighting, 2 instruments)
};

struct VSOut
{
    float4 pos : SV_POSITION;
    float2 uv  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float x = (id & 1) ? rectNdc.z : rectNdc.x;
    float y = (id & 2) ? rectNdc.w : rectNdc.y;
    float u = (id & 1) ? uvRect.z  : uvRect.x;
    float v = (id & 2) ? uvRect.w  : uvRect.y;
    o.pos = float4(x, y, 0.0, 1.0);
    o.uv = float2(u, v);
    return o;
}

Texture2D tex0 : register(t0);
SamplerState samp0 : register(s0);

float4 PSLinear(VSOut i) : SV_TARGET
{
    return tex0.Sample(samp0, i.uv);
}

float4 PSSharpBilinear(VSOut i) : SV_TARGET
{
    float2 texel = i.uv * texInfo.xy;
    float2 scale = max(1.0, texInfo.zw / texInfo.xy);
    float2 f = frac(texel - 0.5);
    float2 sharpF = saturate((f - 0.5) * scale + 0.5);
    float2 sampleUv = (floor(texel - 0.5) + sharpF + 0.5) / texInfo.xy;
    return tex0.Sample(samp0, sampleUv);
}
";

    private const string CsLightingParams = @"
cbuffer TerrainParams : register(b0)
{
    uint   dstW;
    uint   dstH;
    uint   sliceCount;
    uint   flags;        // bit 0: haze, bit 1: clouds, bit 2: smooth, bit 3: classicWater, bit 4: modernWater, bit 5: clearWaterOnSprite, bit 7: enhancedFog, bit 8: volumetric, bit 9: solar lighting, bit 10: cinematic
    float  nativeEye;
    float  pitch;
    float  skyBias;
    float  skyPhase;     // in [0..512) units (phase / 256.0)
    float4 fogColor;     // rgb, unused
    float4 cloudlessSky; // rgb, unused
    float  bankSlope;    // bankRaw / 256.0 for smooth continuous roll
    uint   waterPhase;
    uint   spriteW;
    uint   spriteH;
    float4 fogAtmoParams;  // x = valleyBaseH, y = valleyFalloff, z = valleyStrength, w = maxDist
    float4 valleyFogColor; // rgb = biome valley mist color, w = sunScatterStrength
    float4 fogSunRay;      // xy = map sunDir2D, zw = camFwd2D
    float4 mistParams;     // xy = wind offset in UV, zw = camera UV
    float4 solar;          // tangent of elevation, warmth, direct strength, night exposure
    float4 weather;        // xy = cloud drift, z = precipitation, w = extra extinction
};

// The calibrated projection has 100 horizontal focal columns and 75 rows
// per height unit at one cell. Vertical focal length accounts for tall logical pixels.
static const float focalY = 180.0;
static const float heightScale = 75.0 / focalY;

float3 SunColor()
{
    return lerp(float3(1.04, 1.01, 0.96), float3(1.28, 0.81, 0.46), solar.y);
}

Texture2D<float4> mistTex      : register(t6); // shadow ceiling, ground, periodic noise
SamplerState sampLinearWrap : register(s1);

// Trace toward a moving cloud layer in map coordinates. The noise repeats
// over the map seam and uses the same wind as the low-lying mist.
float CloudShade(float2 uv, float altitude)
{
    if ((flags & 1026u) != 1026u) return 0;
    float2 cloud = uv + fogSunRay.xy * ((150.0 - altitude)*heightScale/(1024.0*solar.x)) - weather.xy;
    float broad = mistTex.SampleLevel(sampLinearWrap, cloud, 0).b;
    float detail = mistTex.SampleLevel(sampLinearWrap, cloud*3.0 + float2(0.12,0.54), 0).b;
    return smoothstep(0.41, 0.71, broad*0.82 + detail*0.18 + weather.z*0.18);
}

float3 SkySun(float3 sky, float lateral, float row, float shade)
{
    if (solar.z == 0.0) return sky * solar.w * lerp(float3(0.56,0.73,1.0), 1.0, solar.w);
    float2 fwd = fogSunRay.zw;
    float2 horizontal = fwd + float2(-fwd.y, fwd.x) * (lateral * 0.01);
    float3 ray = normalize(float3(horizontal, (77.0 - row) / focalY));
    float3 light = normalize(float3(fogSunRay.xy, solar.x));
    float angle = length(ray - light);
    float horizon = exp(-abs(ray.z) * 3.2);
    float3 dusk = sky * float3(0.96,0.66,0.68) + float3(0.32,0.105,0.02)*horizon;
    sky = lerp(sky, dusk, solar.y * solar.z);
    float aa = max(0.00045, 0.60 * 214.0 / (focalY * dstH));
    float disc = 1.0 - smoothstep(0.00465 - aa, 0.00465 + aa, angle);
    float halo = 0.46 * exp(-angle * 32.0) + 0.22 * exp(-angle * 5.0);
    // Roll off bright clouds so the disc remains distinct from the aureole.
    float beam = solar.z * (1.0 - 0.78 * shade);
    float3 glow = sky + beam * SunColor() * halo * (1.0 - 0.52 * sky);
    return saturate(lerp(glow, float3(1.0,1.0,0.94), beam * disc));
}
";

    // Cache light-space obstruction height, softness, local incidence and ground visibility.
    // Follow the sun across the toroidal heightfield. Keep near samples one cell apart.
    private const string CsSunMapSource = CsLightingParams + @"
Texture2D<float> heights : register(t0);
RWTexture2D<float4> sunMap : register(u0);
float HeightAt(int2 p) { return heights.Load(int3(p & 1023, 0)) * 255.0; }

[numthreads(16,16,1)]
void CSSunMap(uint3 tid : SV_DispatchThreadID)
{
    int2 p = int2(tid.xy);
    float ground = HeightAt(p);
    float2 gradient = float2(HeightAt(p + int2(1,0)) - HeightAt(p - int2(1,0)),
                             HeightAt(p + int2(0,1)) - HeightAt(p - int2(0,1))) * (0.5 * heightScale);
    float3 n = normalize(float3(-gradient, 1));
    float3 sun = normalize(float3(fogSunRay.xy, solar.x));
    float rise = solar.x / heightScale;
    float ceiling = -4.0, blocker = 0.0;
    [loop]
    for (int i = 1; i <= 192; ++i)
    {
        float d = i <= 64 ? i : (i <= 128 ? 64 + 2*(i-64) : 192 + 5*(i-128));
        if (255.0 - d * rise < ceiling) break;
        float obstacle = HeightAt(p + int2(round(fogSunRay.xy * d))) - d * rise;
        if (obstacle > ceiling) { ceiling = obstacle; blocker = d; }
    }
    float softness = 0.65 + blocker * 0.00465 / heightScale;
    float visible = smoothstep(-softness, softness, ground - ceiling + 0.45);
    sunMap[p] = float4((ceiling + 4.0) / 259.0, softness / 8.0, saturate(dot(n, sun)), visible);
}
";

    private const string CsAtmosphereSource = CsLightingParams + @"
Texture2D<float4> lightTex : register(t7);
Texture2D<float> objectShadowTex : register(t8);

Texture2D<float4> skyTex       : register(t2);
Texture2D<float4> sliceTex     : register(t3); // row 0 = (uC, vC, du, dv), row 1 = (slopeRow, biasRow, fogAmt, distanceCells)
Texture2D<float>  rollTex      : register(t4); // 192x1 signed roll rows
Texture2D<float>  waterMaskTex : register(t5); // 1024x1024: 0=land, ~0.5=modernWater, 1.0=classicWater

SamplerState sampSkyLinear  : register(s2); // wrap-U, clamp-V

RWTexture2D<float4> outScene : register(u0);
RWTexture2D<float>  outWater : register(u1);

float SampleRoll(float logicalX, bool smooth)
{
    if (smooth)
        return (logicalX - 96.0) * bankSlope;
    int col = clamp((int)floor(logicalX), 0, 191);
    return rollTex.Load(int3(col, 0, 0));
}

float4 SampleSkyAt(float skyColF, float skyRowF, bool clouds)
{
    if (!clouds || skyRowF >= 150.0) return float4(cloudlessSky.rgb, 1.0);
    float u = frac((skyColF + 0.5) / 512.0);
    float v = saturate((skyRowF + 0.5) / 150.0);
    return float4(skyTex.SampleLevel(sampSkyLinear, float2(u, v), 0).rgb, 1.0);
}

// Average the panorama over a broad arc once per ray. Sampling just the two
// sky texels above each column projected sharp cloud edges down entire hills.
float3 HorizonLight(float skyCol, bool clouds)
{
    if (!clouds) return cloudlessSky.rgb;
    float3 sum = 0.0;
    float weight = 0.0;
    [loop]
    for (int i = -16; i <= 16; ++i)
    {
        float w = 1.0 - (i * i) / 289.0;
        w *= w;
        float u = (skyCol + 0.5 + 2.0 * i) / 512.0;
        // The sky sampler wraps horizontally, including across north.
        sum += w * (0.65 * skyTex.SampleLevel(sampSkyLinear, float2(u, 145.0 / 150.0), 0).rgb
                  + 0.35 * skyTex.SampleLevel(sampSkyLinear, float2(u, 133.0 / 150.0), 0).rgb);
        weight += w;
    }
    return sum / weight;
}

float SunVisibility(float4 light, float altitude)
{
    float radius = max(0.65, light.g * 8.0);
    return smoothstep(-radius, radius, altitude - (light.r * 259.0 - 4.0) + 0.45);
}

float3 LightSurface(float3 color, float2 uv, float altitude, bool sprite)
{
    if (solar.z == 0.0) return color * solar.w * lerp(float3(0.66,0.79,1.0), 1.0, solar.w);
    float4 light = lightTex.SampleLevel(sampLinearWrap, uv, 0);
    float visibility = sprite ? SunVisibility(light, altitude) : light.a;
    if ((flags & 1024u) != 0)
    {
        visibility *= 1.0 - 0.58 * CloudShade(uv, altitude);
        if (!sprite) visibility *= 1.0 - objectShadowTex.SampleLevel(sampLinearWrap, uv, 0);
    }
    // Limit local contrast to preserve the directional shading baked into the CD colours.
    float diffuse = sprite ? 1.0 : 1.0 + (light.b - solar.x * rsqrt(1.0 + solar.x * solar.x)) * 0.28;
    float3 ambient = lerp(float3(0.66,0.74,0.85), float3(0.51,0.56,0.73), solar.y);
    float3 gain = lerp(ambient, SunColor() * diffuse, visibility);
    return saturate(color * lerp(1.0, gain, solar.z));
}

float MistWisp(float2 uv, float drift)
{
    // Integer wave counts keep the mist continuous across both map seams.
    float2 p = uv * 6.2831853;
    float broad = sin(4.0*p.x + 3.0*p.y + drift + cos(5.0*p.y - drift*0.4))
                * cos(2.0*p.x - 5.0*p.y + drift*0.45);
    float fine = sin(13.0*p.x + 9.0*p.y - drift*0.7) * cos(13.0*p.y - 8.0*p.x + drift*0.55);
    return 0.78 + 0.15*broad + 0.07*fine;
}

// Integrate extinction and in-scattering from the eye to a visible terrain span.
// Reconstruct the unwrapped ray from the lateral step, even beyond one map tile.
float3 VolumeFog(float3 surface, float3 horizon, float3 mist, float sun, float2 across,
                 float lateral, float distanceZ, float groundH)
{
    float2 delta = fogSunRay.zw * (distanceZ / 1024.0) + lateral * across;
    float len = length(delta) * 1024.0;
    float reach = min(len, 540.0);
    float fraction = reach / max(len, 0.001);
    float2 wind = mistParams.xy + float2(0.000024, -0.000009) * waterPhase;
    // Interpolate broad cloud lighting along the ray instead of two extra
    // texture reads at every integration step.
    float cloudNear = CloudShade(mistParams.zw, nativeEye);
    float cloudMid = CloudShade(mistParams.zw + delta*(0.5*fraction), lerp(nativeEye, groundH, 0.5*fraction));
    float cloudFar = CloudShade(mistParams.zw + delta*fraction, lerp(nativeEye, groundH, fraction));
    float trans = 1.0;
    float3 scatter = 0.0;
    float depthScale = fogAtmoParams.y;
    float base = fogAtmoParams.x;
    float strength = fogAtmoParams.z * (1.0 + weather.z * 0.42);
    float3 cool = mist * float3(0.61, 0.70, 0.84);
    float3 lit = saturate(mist * (1.01 + float3(0.27, 0.18, 0.07) * sun));
    if ((flags & 1024u) != 0)
    {
        lit *= SunColor();
        cool *= lerp(1.0, float3(0.83,0.81,0.95), solar.y);
    }
    const int steps = 12;
    [loop]
    for (int j = 0; j < steps; j++)
    {
        float t = (j + 0.5) * fraction / steps;
        float2 pos = mistParams.zw + delta * t;
        float altitude = lerp(nativeEye, groundH, t);
        float2 terrain = mistTex.SampleLevel(sampLinearWrap, pos, 0).rg * 255.0;
        float noise = mistTex.SampleLevel(sampLinearWrap, pos - wind, 0).b;
        float level = (altitude - base) * depthScale;
        float clearance = (altitude - terrain.y) * depthScale;
        float light = smoothstep(-0.65, 0.25, (altitude - terrain.x) * depthScale);
        if ((flags & 1024u) != 0)
        {
            float4 shadow = lightTex.SampleLevel(sampLinearWrap, pos, 0);
            float f = (j + 0.5) * (2.0 / steps);
            float shade = f < 1.0 ? lerp(cloudNear, cloudMid, f) : lerp(cloudMid, cloudFar, f - 1.0);
            float direct = SunVisibility(shadow, altitude) * (1.0 - 0.65 * shade);
            light = lerp(0.45, direct, solar.z);
        }
        float bank = exp(-max(0.0, level * 0.85 + (0.50 - noise) * 3.0));
        float pool = exp(-max(0.0, clearance) * 0.72) * exp(-max(0.0, level) * 0.32);
        float density = (bank + 0.36 * pool) * (0.12 + 1.6 * noise);
        float opacity = 1.0 - exp(-density * strength * (reach * 0.012 / steps));
        scatter += trans * opacity * lerp(cool, lit, light);
        trans *= 1.0 - opacity;
    }

    // Wavelength-dependent aerial perspective beyond the local mist volume.
    float air = max(0.0, len - 18.0) * (0.00165 + 0.0009 * sun);
    float3 transmission = exp(-air * float3(0.88, 1.00, 1.18));
    transmission *= 1.0 - smoothstep(0.68, 1.0, distanceZ / max(fogAtmoParams.w, 1.0));
    return scatter + trans * lerp(horizon, surface, transmission);
}

void FogLighting(float lateral, float skyColF, out float3 farFogCol, out float3 valleyCol, out float sunPhase)
{
    bool clouds = (flags & 2u) != 0;
    bool volumetric = (flags & 256u) != 0;
    farFogCol = fogColor.rgb;
    valleyCol = valleyFogColor.rgb;
    sunPhase = 0.0;
    if ((flags & 129u) == 129u)
    {
        farFogCol = lerp(fogColor.rgb, HorizonLight(skyColF, clouds), 0.76);

        // Scattered light brightens the horizon, but leave dark skies dark.
        float horizonLight = dot(farFogCol, float3(0.299, 0.587, 0.114));
        farFogCol = lerp(farFogCol, horizonLight.xxx * 1.35, 0.32);

        // Directional ray vector in 2D map space for warm Mie sun in-scattering
        float2 fwd = fogSunRay.zw;
        float2 right = float2(-fwd.y, fwd.x);
        float2 ray2 = normalize(fwd + right * (lateral * ((flags & 512u) != 0 ? 0.01 : 0.0095)));
        float sunDot = saturate(dot(ray2, fogSunRay.xy));
        if ((flags & 512u) != 0) sunDot *= rsqrt(1.0 + solar.x * solar.x);
        float sunMie = pow(sunDot, 4.0) * valleyFogColor.w;
        float3 warmGlow = float3(1.0, 0.90, 0.74) * saturate(horizonLight * 1.45);
        if (volumetric)
        {
            // Forward scattering with a broad aureole around the inferred sun direction.
            sunPhase = valleyFogColor.w * pow(0.21 / (1.45 - 1.24 * sunDot), 1.5);
            farFogCol = lerp(farFogCol, horizonLight.xxx * 1.5, 0.16);
            sunMie += sunPhase;
        }
        farFogCol = saturate(farFogCol + warmGlow * sunMie * 0.24);
        valleyCol = saturate(lerp(valleyFogColor.rgb, farFogCol, 0.32) + warmGlow * sunMie * 0.16);
    }
    if ((flags & 512u) != 0)
    {
        farFogCol *= lerp(1.0, float3(1.21,0.81,0.66), solar.y * solar.z) * solar.w;
        valleyCol *= lerp(1.0, float3(1.02,0.86,0.87), solar.y * solar.z) * solar.w;
    }
}

float3 ApplyFog(float3 col, float3 farFogCol, float3 valleyCol, float sunPhase,
                float lateral, float4 s0, float4 s1, float h)
{
    bool enhancedFog = (flags & 128u) != 0;
    bool volumetric = (flags & 256u) != 0;
    float2 uv = s0.xy + lateral * s0.zw;
    float mistDrift = (float)waterPhase * 0.0022;
    float maxDist = max(1.0, fogAtmoParams.w);
    float valleyBaseH = fogAtmoParams.x;
    float valleyFalloff = fogAtmoParams.y;
    float valleyStrength = fogAtmoParams.z;
    float eyeValleyArg = max(0.0, (nativeEye - valleyBaseH) * valleyFalloff);
    float expEyeValley = exp(-eyeValleyArg);

    if (volumetric && s1.w > 0.0)
    {
        col = VolumeFog(col, farFogCol, valleyCol, sunPhase, s0.zw, lateral, s1.w, h);
    }
    else if (enhancedFog && s1.w > 0.0)
    {
        float d = s1.w;
        float t = saturate(d / maxDist);

        // 1. Volumetric Low-Lying Valley & Mountain Mist (analytical exponential height-fog integral)
        // Delicate, translucent low-lying mist pooling in valleys & passes while peaks rise crisp above.
        if (valleyStrength > 0.001)
        {
            float hArg = max(0.0, (h - valleyBaseH) * valleyFalloff);
            float dhArg = hArg - eyeValleyArg;
            float avgDensity = abs(dhArg) < 0.02
                ? expEyeValley * (1.0 - 0.5 * dhArg)
                : (expEyeValley - exp(-hArg)) / dhArg;
            float basinPool = exp(-hArg * 1.35);
            float effDensity = avgDensity * 0.45 + basinPool * 0.55;
            float wisp = MistWisp(uv, mistDrift);
            float distRamp = smoothstep(18.0, 88.0, d);
            float opticalValley = effDensity * wisp * distRamp * valleyStrength * (1.0 - exp(-d * 0.010));
            float valleyFog = 1.0 - exp(-opticalValley * 1.35);
            col = lerp(col, valleyCol, valleyFog);
        }

        // 2. Physically-Based Beer-Lambert Aerial Perspective + Seamless Horizon Melt
        // Keeps foreground & midground hills rich and vivid while layering distant ranges smoothly into the sky.
        float dAir = max(0.0, d - 32.0);
        float expDepth = 1.0 - exp(-dAir * 0.00185);
        float horizonMelt = smoothstep(0.66, 1.0, t);
        horizonMelt = horizonMelt * horizonMelt * (3.0 - 2.0 * horizonMelt);
        float airFog = saturate(1.0 - (1.0 - expDepth * 0.84) * (1.0 - horizonMelt * 0.88));
        float luma = dot(col, float3(0.299, 0.587, 0.114));
        col = lerp(col, float3(luma, luma, luma) * 0.96 + farFogCol * 0.05, airFog * 0.22);
        col = lerp(col, farFogCol, airFog);
    }
    else if (s1.z > 0.0)
    {
        col = lerp(col, farFogCol, s1.z);
    }
    if (weather.w > 0.0)
    {
        float veil = 1.0 - exp(-weather.w * max(0, s1.w - 12.0));
        col = lerp(col, farFogCol, veil);
    }
    return col;
}
";

    private const string CsTerrainSource = CsAtmosphereSource + @"
Texture2D<float>  heightTex    : register(t0);
Texture2D<float4> colorTex     : register(t1);
SamplerState sampPointWrap  : register(s0);

[numthreads(64, 1, 1)]
void CSTerrain(uint3 tid : SV_DispatchThreadID)
{
    uint x = tid.x;
    if (x >= dstW) return;

    bool haze         = (flags & 1u) != 0;
    bool clouds       = (flags & 2u) != 0;
    bool smooth       = (flags & 4u) != 0;
    bool classicWater = (flags & 8u) != 0;
    bool modernWater  = (flags & 16u) != 0;
    bool enhancedFog  = (flags & 128u) != 0;
    bool volumetric   = (flags & 256u) != 0;
    float sunPhase = 0.0;
    bool trackWater   = classicWater || modernWater;

    float logicalX = ((float)x + 0.5) * 192.0 / (float)dstW;
    float lateral  = logicalX - 95.5;
    float roll     = SampleRoll(logicalX, smooth);

    float skyColF = skyPhase + 191.5 - logicalX;
    float3 farFogCol, valleyCol;
    FogLighting(lateral, skyColF, farFogCol, valleyCol, sunPhase);

    int covered = (int)dstH;
    // Pitch and bank can expose rows below the original projection. Keep
    // near samples there instead of stretching the first positive slice.
    float highest = min(0.0, -roll - pitch);
    float invH = 214.0 / (float)dstH;
    float scaleY = (float)dstH / 214.0;
    float maxDist = max(1.0, fogAtmoParams.w);
    [loop]
    for (uint layer = 0; layer < sliceCount; layer++)
    {
        float4 s0 = sliceTex.Load(int3((int)layer, 0, 0));
        float4 s1 = sliceTex.Load(int3((int)layer, 1, 0));

        float2 uv = s0.xy + lateral * s0.zw;
        float h;
        float3 col;
        if (smooth)
        {
            h = heightTex.SampleLevel(sampLinearWrap, uv, 0) * 255.0;
            col = colorTex.SampleLevel(sampLinearWrap, uv, 0).rgb;
        }
        else
        {
            h = heightTex.SampleLevel(sampPointWrap, uv, 0) * 255.0;
            col = colorTex.SampleLevel(sampPointWrap, uv, 0).rgb;
        }

        float proj = min(s1.y + (h - nativeEye) * s1.x, 255.0);
        if (!smooth) proj = floor(proj);
        if (proj <= highest) continue;
        highest = proj;

        float topF = (214.0 - proj - roll - pitch) * scaleY;
        int top = max(0, (int)ceil(topF - 0.0001));
        if (top >= covered) continue;

        if ((flags & 512u) != 0)
            col = LightSurface(col, uv, h, false);
        if (haze)
            col = ApplyFog(col, farFogCol, valleyCol, sunPhase, lateral, s0, s1, h);

        float waterVal = 0.0;
        if (trackWater)
        {
            if (smooth)
            {
                float wm = waterMaskTex.SampleLevel(sampLinearWrap, uv, 0);
                float wNorm = classicWater ? wm : (wm * 2.0);
                waterVal = saturate((wNorm - 0.35) * 3.5);
            }
            else
            {
                float wm = waterMaskTex.SampleLevel(sampPointWrap, uv, 0);
                if ((classicWater && wm > 0.75) || (modernWater && wm > 0.25 && wm < 0.75))
                    waterVal = 1.0;
            }
        }

        float4 outCol = float4(col, 1.0);
        for (int row = top; row < covered; row++)
        {
            outScene[uint2(x, (uint)row)] = outCol;
            outWater[uint2(x, (uint)row)] = waterVal;
        }
        covered = top;
        if (covered <= 0) break;
    }

    if (covered > 0)
    {
        float skyShift = roll + skyBias;
        float sunShade = CloudShade(mistParams.zw, nativeEye);
        float3 skyMist = farFogCol, upperMist = farFogCol;
        if (volumetric)
        {
            // A level ray samples the same banks as the terrain just below the horizon.
            float4 endSlice = sliceTex.Load(int3((int)sliceCount - 1, 0, 0));
            skyMist = VolumeFog(farFogCol, farFogCol, valleyCol, sunPhase, endSlice.zw,
                                lateral, maxDist, nativeEye);
            // Above the horizon, rising rays leave the shadowed mist much sooner.
            if ((flags & 1024u) != 0)
                upperMist = VolumeFog(farFogCol, farFogCol, valleyCol, sunPhase, endSlice.zw,
                                      lateral, maxDist, nativeEye + maxDist * 0.25);
        }
        for (int row = 0; row < covered; row++)
        {
            float skyRowF = ((float)row + 0.5) * invH + 42.0 + skyShift;
            float4 sc = SampleSkyAt(skyColF, skyRowF, clouds);
            if ((flags & 512u) != 0)
                sc.rgb = SkySun(sc.rgb, lateral, ((float)row + 0.5) * invH + pitch + roll, sunShade);
            if (haze && enhancedFog && skyRowF > 86.0)
            {
                // Terrain converges at row 214 - 137, plus the 42-row sky offset.
                float hVeil = smoothstep(86.0, 132.0, skyRowF);
                // Leave the disc visible through the horizon haze.
                if ((flags & 512u) != 0 && solar.z > 0.0)
                    hVeil *= 1.0 - 0.64 * smoothstep(0.72, 1.0, sc.r);
                float3 veil = skyMist;
                if ((flags & 1024u) != 0)
                    veil = lerp(skyMist, upperMist, smoothstep(0.0, 19.0, 77.0 - ((float)row + 0.5)*invH - pitch - roll));
                sc.rgb = lerp(sc.rgb, veil, hVeil);
            }
            outScene[uint2(x, (uint)row)] = sc;
            outWater[uint2(x, (uint)row)] = 0.0;
        }
    }
}
";

    private const string CsCompositeSpritesSource = CsAtmosphereSource + @"
Texture2D<float4> spriteTex : register(t0);
Texture2D<float> spriteDistanceTex : register(t1);
SamplerState sampSpritePoint : register(s0);

// Native and extended terrain use different, nonuniform distance tables.
float3 FogSprite(float3 color, float distanceZ, float2 uv)
{
    uint lo = 0, hi = sliceCount - 1;
    [loop]
    while (lo < hi)
    {
        uint mid = (lo + hi) >> 1;
        if (sliceTex.Load(int3(mid, 1, 0)).w < distanceZ) lo = mid + 1;
        else hi = mid;
    }
    float4 s0 = sliceTex.Load(int3(lo, 0, 0));
    float4 s1 = sliceTex.Load(int3(lo, 1, 0));
    float logicalX = uv.x * 192.0;
    float lateral = logicalX - 95.5;
    float3 farCol, valleyCol;
    float sun;
    FogLighting(lateral, skyPhase + 191.5 - logicalX, farCol, valleyCol, sun);
    // Invert the terrain projection at each row so tall sprites can rise above valley fog.
    float proj = 214.0 * (1.0 - uv.y) - pitch - SampleRoll(logicalX, (flags & 4u) != 0);
    float h = nativeEye + (proj - s1.y) / max(0.0001, s1.x);
    if ((flags & 512u) != 0)
        color = LightSurface(color, s0.xy + lateral * s0.zw, h, true);
    if ((flags & 1u) == 0) return color;
    return ApplyFog(color, farCol, valleyCol, sun, lateral, s0, s1, clamp(h, 0.0, 255.0));
}

[numthreads(16, 16, 1)]
void CSCompositeSprites(uint3 tid : SV_DispatchThreadID)
{
    if (tid.x >= dstW || tid.y >= dstH) return;
    float2 uv = float2(((float)tid.x + 0.5) / (float)dstW, ((float)tid.y + 0.5) / (float)dstH);
    float4 spr = spriteTex.SampleLevel(sampSpritePoint, uv, 0);
    if (spr.a <= 0.001) return;
    if ((flags & 513u) != 0 && sliceCount > 0)
    {
        float depth = spriteDistanceTex.SampleLevel(sampSpritePoint, uv, 0) / spr.a;
        if (depth > 0.0)
            spr.rgb = FogSprite(spr.rgb / spr.a, depth, uv) * spr.a;
    }
    float4 bg = outScene[tid.xy];
    // spriteTex is premultiplied alpha (Format32bppPArgb)
    outScene[tid.xy] = float4(spr.rgb + bg.rgb * (1.0 - spr.a), 1.0);
    if ((flags & 32u) != 0)
        outWater[tid.xy] *= (1.0 - spr.a);
}
";

    private const string CsWaterReflectionsSource = CsLightingParams + @"
Texture2D<float4> inSceneTex : register(t0);
Texture2D<float>  inWaterTex : register(t1);
Texture2D<float4> skyTex     : register(t2);
Texture2D<float>  rollTex    : register(t3);

SamplerState sampPointWrap  : register(s0);
SamplerState sampSkyLinear  : register(s2);

RWTexture2D<float4> outFinal : register(u0);

float SampleRoll(float logicalX, bool smooth)
{
    if (smooth)
        return (logicalX - 96.0) * bankSlope;
    int col = clamp((int)floor(logicalX), 0, 191);
    return rollTex.Load(int3(col, 0, 0));
}

float4 SampleSkyAt(float skyColF, float skyRowF, bool clouds)
{
    if (!clouds || skyRowF >= 150.0) return float4(cloudlessSky.rgb, 1.0);
    float u = frac((skyColF + 0.5) / 512.0);
    float v = saturate((skyRowF + 0.5) / 150.0);
    return float4(skyTex.SampleLevel(sampSkyLinear, float2(u, v), 0).rgb, 1.0);
}

uint HashWater(uint x)
{
    x ^= x >> 16;
    x *= 0x7feb352du;
    x ^= x >> 15;
    x *= 0x846ca68bu;
    x ^= x >> 16;
    return x;
}

[numthreads(16, 16, 1)]
void CSWaterReflections(uint3 tid : SV_DispatchThreadID)
{
    if (tid.x >= dstW || tid.y >= dstH) return;
    float4 baseCol = inSceneTex.Load(int3(tid.xy, 0));
    float wm = inWaterTex.Load(int3(tid.xy, 0));
    if (wm <= 0.01)
    {
        outFinal[tid.xy] = baseCol;
        return;
    }

    bool clouds = (flags & 2u) != 0;
    bool smooth = (flags & 4u) != 0;
    float logicalX = ((float)tid.x + 0.5) * 192.0 / (float)dstW;
    float roll = SampleRoll(logicalX, smooth);
    float lineLogical = 78.0 - pitch - roll;
    float rowLogical = ((float)tid.y + 0.5) * 214.0 / (float)dstH;
    if (rowLogical < lineLogical)
    {
        outFinal[tid.xy] = baseCol;
        return;
    }

    uint lCol = (uint)clamp((int)floor(logicalX), 0, 191);
    uint lRow = (uint)clamp((int)floor(rowLogical), 0, 213);
    uint h = HashWater(waterPhase * 1664525u ^ (lCol * 374761393u) ^ (lRow * 668265263u));
    float jitter = (float)(h & 3u);
    float sourceRow = 2.0 * lineLogical - rowLogical - jitter;

    float sunShade = CloudShade(mistParams.zw, nativeEye);
    float3 refl;
    if (sourceRow < 0.0)
    {
        float skyColF = skyPhase + 191.5 - logicalX;
        float skyRowF = max(0.0, sourceRow + 42.0 + skyBias + roll);
        refl = SampleSkyAt(skyColF, skyRowF, clouds).rgb;
        if ((flags & 512u) != 0)
            refl = SkySun(refl, logicalX - 95.5, sourceRow + pitch + roll, sunShade);
    }
    else
    {
        int sampleY = clamp((int)floor(sourceRow * (float)dstH / 214.0), 0, (int)dstH - 1);
        refl = inSceneTex.Load(int3((int)tid.x, sampleY, 0)).rgb;
    }

    if ((flags & 1024u) != 0)
    {
        // Modulate the reflected highlight by the actual scene, so a ridge can hide the sun.
        float2 fwd = fogSunRay.zw;
        float2 horizontal = fwd + float2(-fwd.y, fwd.x) * ((logicalX - 95.5) * 0.01);
        float3 ray = normalize(float3(horizontal, (77.0 - sourceRow - pitch - roll) / focalY));
        float3 light = normalize(float3(fogSunRay.xy, solar.x));
        float2 offset = float2(length(ray.xy - light.xy), ray.z - light.z);
        float glitter = exp(-dot(offset * offset, float2(460.0, 48.0)));
        float sparkle = (float)((h >> 4) & 255u) / 255.0;
        refl += SunColor() * solar.z * (1.0 - 0.78 * sunShade) * glitter * smoothstep(0.52, 0.96, refl.r) * sparkle;
    }
    outFinal[tid.xy] = float4(lerp(baseCol.rgb, refl, 0.5 * wm), 1.0);
}
";

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_RATIONAL { public uint Numerator, Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_MODE_DESC
    {
        public uint Width, Height;
        public DXGI_RATIONAL RefreshRate;
        public uint Format, ScanlineOrdering, Scaling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SAMPLE_DESC { public uint Count, Quality; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SWAP_CHAIN_DESC
    {
        public DXGI_MODE_DESC BufferDesc;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint BufferUsage;
        public uint BufferCount;
        public IntPtr OutputWindow;
        public int Windowed;
        public uint SwapEffect;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_SUBRESOURCE_DATA
    {
        public IntPtr pSysMem;
        public uint SysMemPitch, SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_BUFFER_DESC
    {
        public uint ByteWidth, Usage, BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch, DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_VIEWPORT
    {
        public float TopLeftX, TopLeftY, Width, Height, MinDepth, MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_SAMPLER_DESC
    {
        public uint Filter, AddressU, AddressV, AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy, ComparisonFunc;
        public float Border0, Border1, Border2, Border3;
        public float MinLOD, MaxLOD;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_RASTERIZER_DESC
    {
        public uint FillMode, CullMode;
        public int FrontCounterClockwise;
        public int DepthBias;
        public float DepthBiasClamp, SlopeScaledDepthBias;
        public int DepthClipEnable, ScissorEnable, MultisampleEnable, AntialiasedLineEnable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_RENDER_TARGET_BLEND_DESC
    {
        public int BlendEnable;
        public uint SrcBlend, DestBlend, BlendOp;
        public uint SrcBlendAlpha, DestBlendAlpha, BlendOpAlpha;
        public byte RenderTargetWriteMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_BLEND_DESC
    {
        public int AlphaToCoverageEnable, IndependentBlendEnable;
        public D3D11_RENDER_TARGET_BLEND_DESC RT0, RT1, RT2, RT3, RT4, RT5, RT6, RT7;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QuadConstants
    {
        public float Left, Top, Right, Bottom;
        public float U0, V0, U1, V1;
        public float SrcW, SrcH, DstW, DstH;
        public float OffsetX, OffsetY, Rotation, CockpitFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TerrainConstants
    {
        public uint DstW, DstH, SliceCount, Flags;
        public float NativeEye, Pitch, SkyBias, SkyPhase;
        public float FogR, FogG, FogB, FogA;
        public float SkyR, SkyG, SkyB, SkyA;
        public float BankSlope;
        public uint WaterPhase, SpriteW, SpriteH;
        public float ValleyBaseH, ValleyFalloff, ValleyStrength, MaxDist;
        public float ValleyFogR, ValleyFogG, ValleyFogB, SunScatter;
        public float SunDirX, SunDirY, CamDirX, CamDirY;
        public float MistX, MistY, EyeU, EyeV;
        public float SunSlope, Warmth, DirectLight, NightExposure;
        public float DriftU, DriftV, Storm, Extinction;
    }

    // COM delegates
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate IntPtr GetBufferPointerFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate UIntPtr GetBufferSizeFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SwapChainPresentFn(IntPtr self, uint syncInterval, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SwapChainGetBufferFn(IntPtr self, uint buffer, ref Guid riid, out IntPtr surface);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SwapChainResizeBuffersFn(IntPtr self, uint bufferCount, uint width, uint height, uint newFormat, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateBufferFn(IntPtr self, ref D3D11_BUFFER_DESC desc, IntPtr initData, out IntPtr buffer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture2DFn(IntPtr self, ref D3D11_TEXTURE2D_DESC desc, IntPtr initData, out IntPtr tex);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateSrvFn(IntPtr self, IntPtr resource, IntPtr desc, out IntPtr srv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateUavFn(IntPtr self, IntPtr resource, IntPtr desc, out IntPtr uav);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateRtvFn(IntPtr self, IntPtr resource, IntPtr desc, out IntPtr rtv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateVsFn(IntPtr self, IntPtr bytecode, UIntPtr length, IntPtr linkage, out IntPtr vs);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreatePsFn(IntPtr self, IntPtr bytecode, UIntPtr length, IntPtr linkage, out IntPtr ps);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateCsFn(IntPtr self, IntPtr bytecode, UIntPtr length, IntPtr linkage, out IntPtr cs);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateBlendStateFn(IntPtr self, ref D3D11_BLEND_DESC desc, out IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateRasterizerStateFn(IntPtr self, ref D3D11_RASTERIZER_DESC desc, out IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateSamplerStateFn(IntPtr self, ref D3D11_SAMPLER_DESC desc, out IntPtr state);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetConstantBuffersFn(IntPtr self, uint startSlot, uint numBuffers, ref IntPtr buffer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetShaderResourcesFn(IntPtr self, uint startSlot, uint numViews, IntPtr[] srvs);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetSingleSrvFn(IntPtr self, uint startSlot, uint numViews, ref IntPtr srv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetUavsFn(IntPtr self, uint startSlot, uint numViews, IntPtr[] uavs, IntPtr initialCounts);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetPsFn(IntPtr self, IntPtr ps, IntPtr classInstances, uint num);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetCsFn(IntPtr self, IntPtr cs, IntPtr classInstances, uint num);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetSamplersFn(IntPtr self, uint startSlot, uint numSamplers, IntPtr[] samplers);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetSingleSamplerFn(IntPtr self, uint startSlot, uint numSamplers, ref IntPtr sampler);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetVsFn(IntPtr self, IntPtr vs, IntPtr classInstances, uint num);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void DrawFn(IntPtr self, uint vertexCount, uint startVertex);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void DispatchFn(IntPtr self, uint x, uint y, uint z);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MapFn(IntPtr self, IntPtr resource, uint subresource, uint mapType, uint mapFlags, out D3D11_MAPPED_SUBRESOURCE mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void UnmapFn(IntPtr self, IntPtr resource, uint subresource);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetTopologyFn(IntPtr self, uint topology);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetRenderTargetsFn(IntPtr self, uint numViews, ref IntPtr rtv, IntPtr dsv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetBlendStateFn(IntPtr self, IntPtr blendState, float[] factor, uint sampleMask);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetRasterizerStateFn(IntPtr self, IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetViewportsFn(IntPtr self, uint numViewports, ref D3D11_VIEWPORT viewport);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyResourceFn(IntPtr self, IntPtr dst, IntPtr src);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void ClearRtvFn(IntPtr self, IntPtr rtv, float[] colorRgba);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDeviceAndSwapChain(
        IntPtr adapter, uint driverType, IntPtr software, uint flags,
        uint[] featureLevels, uint featureLevelCount, uint sdkVersion,
        ref DXGI_SWAP_CHAIN_DESC swapChainDesc,
        out IntPtr swapChain, out IntPtr device, out uint featureLevel, out IntPtr immediateContext);

    [DllImport("d3dcompiler_47.dll")]
    private static extern int D3DCompile(
        byte[] srcData, UIntPtr srcDataSize, string sourceName,
        IntPtr defines, IntPtr include, string entryPoint, string target,
        uint flags1, uint flags2, out IntPtr code, out IntPtr errorMsgs);

    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
    private static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr count);

    private sealed class GpuTexture : IDisposable
    {
        public IntPtr Texture, Srv, Uav;
        public int Width, Height;
        public void Dispose()
        {
            SafeRelease(ref Uav);
            SafeRelease(ref Srv);
            SafeRelease(ref Texture);
            Width = Height = 0;
        }
    }

    private IntPtr device, context, swapChain, backBufferRtv;
    private IntPtr vertexShader, psLinear, psSharpBilinear;
    private readonly GpuTexture objectShadowTex = new GpuTexture();
    private readonly GpuTexture sunMapTex = new GpuTexture();
    private SunPosition cachedSun;
    private IntPtr csSunMap, csTerrain, csCompositeSprites, csWaterReflections;
    private IntPtr samplerLinear, samplerPoint, samplerPointWrap, samplerLinearWrap, samplerSkyLinear;
    private IntPtr rasterizerState, blendPremul, quadCb, terrainCb;

    private readonly GpuTexture sceneTex = new GpuTexture();
    private readonly GpuTexture cockpitTex = new GpuTexture();
    private readonly GpuTexture markerTex = new GpuTexture();
    private Bitmap markerSource;
    private readonly GpuTexture overlayTex = new GpuTexture();
    private readonly GpuTexture spriteDistanceTex = new GpuTexture();
    private readonly GpuTexture spriteLayerTex = new GpuTexture();

    // Tier 2 GPU terrain textures & UAVs
    private readonly GpuTexture heightTex = new GpuTexture();
    private readonly GpuTexture colorTex = new GpuTexture();
    private readonly GpuTexture waterMaskTex = new GpuTexture();
    private readonly GpuTexture mistTex = new GpuTexture();
    private byte[] mistHeights;
    private readonly GpuTexture skyTex = new GpuTexture();
    private readonly GpuTexture sliceTex = new GpuTexture();
    private readonly GpuTexture rollTex = new GpuTexture();
    private readonly GpuTexture gpuSceneUav = new GpuTexture();
    private readonly GpuTexture gpuWaterUav = new GpuTexture();
    private readonly GpuTexture gpuFinalUav = new GpuTexture();

    private Color gpuFogColor, gpuCloudlessSky;
    private float gpuSunX = -0.996f, gpuSunY = -0.07f;
    private float gpuValleyBaseH, gpuValleyFalloff = 0.08f, gpuValleyStrength;
    private float gpuValleyR = 0.65f, gpuValleyG = 0.72f, gpuValleyB = 0.78f, gpuSunScatter = 0.5f;
    private bool gpuTerrainReady;
    private bool gpuTerrainAssetsUploaded;
    private GpuTexture lastGpuRenderedTarget;

    private int backWidth, backHeight;
    private uint swapBufferCount;
    private bool disposed;

    // Cached vtable delegates
    private SwapChainPresentFn scPresent;
    private SwapChainGetBufferFn scGetBuffer;
    private SwapChainResizeBuffersFn scResizeBuffers;
    private CreateTexture2DFn devCreateTex2D;
    private CreateSrvFn devCreateSrv;
    private CreateUavFn devCreateUav;
    private CreateRtvFn devCreateRtv;
    private SetConstantBuffersFn ctxVsSetCb, ctxPsSetCb, ctxCsSetCb;
    private SetSingleSrvFn ctxPsSetSrv;
    private SetShaderResourcesFn ctxCsSetSrvs;
    private SetUavsFn ctxCsSetUavs;
    private SetPsFn ctxPsSetShader;
    private SetCsFn ctxCsSetShader;
    private SetSingleSamplerFn ctxPsSetSampler;
    private SetSamplersFn ctxCsSetSamplers;
    private SetVsFn ctxVsSetShader;
    private DrawFn ctxDraw;
    private DispatchFn ctxDispatch;
    private MapFn ctxMap;
    private UnmapFn ctxUnmap;
    private SetTopologyFn ctxIaSetTopology;
    private SetRenderTargetsFn ctxOmSetRtv;
    private SetBlendStateFn ctxOmSetBlend;
    private SetRasterizerStateFn ctxRsSetState;
    private SetViewportsFn ctxRsSetViewports;
    private CopyResourceFn ctxCopyResource;
    private ClearRtvFn ctxClearRtv;

    private static readonly float[] ClearBlack = { 0f, 0f, 0f, 1f };
    private static readonly IntPtr[] NullTerrainSrvs = new IntPtr[9];
    private static readonly IntPtr[] NullUavs2 = new IntPtr[2];

    internal IntPtr DevicePtr { get { return device; } }
    internal IntPtr ContextPtr { get { return context; } }
    internal int BackBufferWidth { get { return backWidth; } }
    internal int BackBufferHeight { get { return backHeight; } }
    internal bool IsValid { get { return !disposed && device != IntPtr.Zero && swapChain != IntPtr.Zero; } }
    internal bool SupportsGpuTerrain { get { return IsValid && gpuTerrainReady; } }
    internal bool HasUploadedTerrain { get { return SupportsGpuTerrain && gpuTerrainAssetsUploaded; } }
    internal string GpuTerrainError { get; private set; }

    internal static D3d11Presenter TryCreate(IntPtr hwnd, int width, int height, out string error)
    {
        error = null;
        try
        {
            return new D3d11Presenter(hwnd, Math.Max(1, width), Math.Max(1, height));
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private D3d11Presenter(IntPtr hwnd, int width, int height)
    {
        backWidth = width;
        backHeight = height;
        uint[] levels = { 0xb100, 0xb000, 0xa100, 0xa000 };
        uint chosenLevel;
        int hr = CreateSwapChain(hwnd, width, height, levels, DXGI_SWAP_EFFECT_FLIP_DISCARD, 2, out chosenLevel);
        if (hr < 0)
        {
            hr = CreateSwapChain(hwnd, width, height, levels, DXGI_SWAP_EFFECT_DISCARD, 1, out chosenLevel);
            CheckHr(hr, "D3D11CreateDeviceAndSwapChain");
        }
        CacheDelegates();
        CreateBackBufferRtv();
        CreatePipeline(chosenLevel >= 0xb000);
    }

    private int CreateSwapChain(IntPtr hwnd, int width, int height, uint[] levels, uint swapEffect, uint bufferCount, out uint level)
    {
        swapBufferCount = bufferCount;
        var desc = new DXGI_SWAP_CHAIN_DESC
        {
            BufferDesc = new DXGI_MODE_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = DXGI_FORMAT_B8G8R8A8_UNORM
            },
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
            BufferCount = bufferCount,
            OutputWindow = hwnd,
            Windowed = 1,
            SwapEffect = swapEffect,
            Flags = 0
        };
        return D3D11CreateDeviceAndSwapChain(
            IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero, 0,
            levels, (uint)levels.Length, D3D11_SDK_VERSION,
            ref desc, out swapChain, out device, out level, out context);
    }

    private static T GetVtbl<T>(IntPtr comPtr, int index) where T : class
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comPtr);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer(fnPtr, typeof(T)) as T;
    }

    private static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        try { GetVtbl<ReleaseFn>(ptr, 2)(ptr); } catch { }
        ptr = IntPtr.Zero;
    }

    private static void CheckHr(int hr, string op)
    {
        if (hr < 0) throw new InvalidOperationException(string.Format("{0} failed (HRESULT 0x{1:X8})", op, hr));
    }

    private void CacheDelegates()
    {
        scPresent = GetVtbl<SwapChainPresentFn>(swapChain, 8);
        scGetBuffer = GetVtbl<SwapChainGetBufferFn>(swapChain, 9);
        scResizeBuffers = GetVtbl<SwapChainResizeBuffersFn>(swapChain, 13);

        devCreateTex2D = GetVtbl<CreateTexture2DFn>(device, 5);
        devCreateSrv = GetVtbl<CreateSrvFn>(device, 7);
        devCreateUav = GetVtbl<CreateUavFn>(device, 8);
        devCreateRtv = GetVtbl<CreateRtvFn>(device, 9);

        ctxVsSetCb = GetVtbl<SetConstantBuffersFn>(context, 7);
        ctxPsSetSrv = GetVtbl<SetSingleSrvFn>(context, 8);
        ctxPsSetShader = GetVtbl<SetPsFn>(context, 9);
        ctxPsSetSampler = GetVtbl<SetSingleSamplerFn>(context, 10);
        ctxVsSetShader = GetVtbl<SetVsFn>(context, 11);
        ctxDraw = GetVtbl<DrawFn>(context, 13);
        ctxMap = GetVtbl<MapFn>(context, 14);
        ctxUnmap = GetVtbl<UnmapFn>(context, 15);
        ctxPsSetCb = GetVtbl<SetConstantBuffersFn>(context, 16);
        ctxIaSetTopology = GetVtbl<SetTopologyFn>(context, 24);
        ctxOmSetRtv = GetVtbl<SetRenderTargetsFn>(context, 33);
        ctxOmSetBlend = GetVtbl<SetBlendStateFn>(context, 35);
        ctxDispatch = GetVtbl<DispatchFn>(context, 41);
        ctxRsSetState = GetVtbl<SetRasterizerStateFn>(context, 43);
        ctxRsSetViewports = GetVtbl<SetViewportsFn>(context, 44);
        ctxCopyResource = GetVtbl<CopyResourceFn>(context, 47);
        ctxClearRtv = GetVtbl<ClearRtvFn>(context, 50);
        ctxCsSetSrvs = GetVtbl<SetShaderResourcesFn>(context, 67);
        ctxCsSetUavs = GetVtbl<SetUavsFn>(context, 68);
        ctxCsSetShader = GetVtbl<SetCsFn>(context, 69);
        ctxCsSetSamplers = GetVtbl<SetSamplersFn>(context, 70);
        ctxCsSetCb = GetVtbl<SetConstantBuffersFn>(context, 71);
    }

    private void CreateBackBufferRtv()
    {
        SafeRelease(ref backBufferRtv);
        Guid iid = IID_ID3D11Texture2D;
        IntPtr backBuffer;
        CheckHr(scGetBuffer(swapChain, 0, ref iid, out backBuffer), "SwapChain.GetBuffer");
        try { CheckHr(devCreateRtv(device, backBuffer, IntPtr.Zero, out backBufferRtv), "CreateRenderTargetView"); }
        finally { SafeRelease(ref backBuffer); }
    }

    private IntPtr CompileShader(string source, string name, string entry, string target)
    {
        byte[] src = Encoding.ASCII.GetBytes(source);
        IntPtr blob, errs;
        int hr = D3DCompile(src, (UIntPtr)src.Length, name,
            IntPtr.Zero, IntPtr.Zero, entry, target, 1 << 15, 0, out blob, out errs);
        if (hr < 0)
        {
            string msg = "";
            if (errs != IntPtr.Zero)
            {
                IntPtr p = GetVtbl<GetBufferPointerFn>(errs, 3)(errs);
                int len = (int)(ulong)GetVtbl<GetBufferSizeFn>(errs, 4)(errs);
                msg = Marshal.PtrToStringAnsi(p, len);
                SafeRelease(ref errs);
            }
            throw new InvalidOperationException("HLSL compile " + entry + " failed: " + msg);
        }
        SafeRelease(ref errs);
        return blob;
    }

    private void CreatePipeline(bool supportsCs5)
    {
        var createVs = GetVtbl<CreateVsFn>(device, 12);
        var createPs = GetVtbl<CreatePsFn>(device, 15);
        var createCs = GetVtbl<CreateCsFn>(device, 18);
        var createBuf = GetVtbl<CreateBufferFn>(device, 3);
        var createBlend = GetVtbl<CreateBlendStateFn>(device, 20);
        var createRast = GetVtbl<CreateRasterizerStateFn>(device, 22);
        var createSamp = GetVtbl<CreateSamplerStateFn>(device, 23);

        IntPtr vsBlob = CompileShader(PresentShaderSource, "ComanchePresent.hlsl", "VSMain", "vs_4_0");
        try
        {
            CheckHr(createVs(device, GetVtbl<GetBufferPointerFn>(vsBlob, 3)(vsBlob),
                GetVtbl<GetBufferSizeFn>(vsBlob, 4)(vsBlob), IntPtr.Zero, out vertexShader), "CreateVertexShader");
        }
        finally { SafeRelease(ref vsBlob); }

        IntPtr psLinBlob = CompileShader(PresentShaderSource, "ComanchePresent.hlsl", "PSLinear", "ps_4_0");
        try
        {
            CheckHr(createPs(device, GetVtbl<GetBufferPointerFn>(psLinBlob, 3)(psLinBlob),
                GetVtbl<GetBufferSizeFn>(psLinBlob, 4)(psLinBlob), IntPtr.Zero, out psLinear), "CreatePixelShader(Linear)");
        }
        finally { SafeRelease(ref psLinBlob); }

        IntPtr psSharpBlob = CompileShader(PresentShaderSource, "ComanchePresent.hlsl", "PSSharpBilinear", "ps_4_0");
        try
        {
            CheckHr(createPs(device, GetVtbl<GetBufferPointerFn>(psSharpBlob, 3)(psSharpBlob),
                GetVtbl<GetBufferSizeFn>(psSharpBlob, 4)(psSharpBlob), IntPtr.Zero, out psSharpBilinear), "CreatePixelShader(Sharp)");
        }
        finally { SafeRelease(ref psSharpBlob); }

        var qcbDesc = new D3D11_BUFFER_DESC
        {
            ByteWidth = (uint)Marshal.SizeOf(typeof(QuadConstants)),
            Usage = D3D11_USAGE_DYNAMIC,
            BindFlags = D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = D3D11_CPU_ACCESS_WRITE
        };
        CheckHr(createBuf(device, ref qcbDesc, IntPtr.Zero, out quadCb), "CreateConstantBuffer(Quad)");

        var linDesc = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW = D3D11_TEXTURE_ADDRESS_CLAMP,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D11_COMPARISON_NEVER,
            MaxLOD = float.MaxValue
        };
        CheckHr(createSamp(device, ref linDesc, out samplerLinear), "CreateSamplerState(Linear)");

        var ptDesc = linDesc;
        ptDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
        CheckHr(createSamp(device, ref ptDesc, out samplerPoint), "CreateSamplerState(Point)");

        var ptWrap = ptDesc;
        ptWrap.AddressU = ptWrap.AddressV = D3D11_TEXTURE_ADDRESS_WRAP;
        CheckHr(createSamp(device, ref ptWrap, out samplerPointWrap), "CreateSamplerState(PointWrap)");

        var linWrap = linDesc;
        linWrap.AddressU = linWrap.AddressV = D3D11_TEXTURE_ADDRESS_WRAP;
        CheckHr(createSamp(device, ref linWrap, out samplerLinearWrap), "CreateSamplerState(LinearWrap)");

        var skySamp = linDesc;
        skySamp.AddressU = D3D11_TEXTURE_ADDRESS_WRAP;
        skySamp.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
        CheckHr(createSamp(device, ref skySamp, out samplerSkyLinear), "CreateSamplerState(SkyLinear)");

        var rastDesc = new D3D11_RASTERIZER_DESC
        {
            FillMode = D3D11_FILL_SOLID,
            CullMode = D3D11_CULL_NONE,
            DepthClipEnable = 1
        };
        CheckHr(createRast(device, ref rastDesc, out rasterizerState), "CreateRasterizerState");

        var blendDesc = new D3D11_BLEND_DESC
        {
            RT0 = new D3D11_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = 1,
                SrcBlend = D3D11_BLEND_ONE,
                DestBlend = D3D11_BLEND_INV_SRC_ALPHA,
                BlendOp = D3D11_BLEND_OP_ADD,
                SrcBlendAlpha = D3D11_BLEND_ONE,
                DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA,
                BlendOpAlpha = D3D11_BLEND_OP_ADD,
                RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL
            }
        };
        CheckHr(createBlend(device, ref blendDesc, out blendPremul), "CreateBlendState");

        if (supportsCs5)
        {
            CreateCockpitShader(createPs);
            try
            {
                IntPtr b1 = CompileShader(CsTerrainSource, "ComancheTerrain.hlsl", "CSTerrain", "cs_5_0");
                try { CheckHr(createCs(device, GetVtbl<GetBufferPointerFn>(b1, 3)(b1), GetVtbl<GetBufferSizeFn>(b1, 4)(b1), IntPtr.Zero, out csTerrain), "CreateCS(Terrain)"); }
                finally { SafeRelease(ref b1); }

                IntPtr b4 = CompileShader(CsSunMapSource, "ComancheSunMap.hlsl", "CSSunMap", "cs_5_0");
                try { CheckHr(createCs(device, GetVtbl<GetBufferPointerFn>(b4, 3)(b4), GetVtbl<GetBufferSizeFn>(b4, 4)(b4), IntPtr.Zero, out csSunMap), "CreateCS(SunMap)"); }
                finally { SafeRelease(ref b4); }

                IntPtr b2 = CompileShader(CsCompositeSpritesSource, "ComancheSprites.hlsl", "CSCompositeSprites", "cs_5_0");
                try { CheckHr(createCs(device, GetVtbl<GetBufferPointerFn>(b2, 3)(b2), GetVtbl<GetBufferSizeFn>(b2, 4)(b2), IntPtr.Zero, out csCompositeSprites), "CreateCS(Sprites)"); }
                finally { SafeRelease(ref b2); }

                IntPtr b3 = CompileShader(CsWaterReflectionsSource, "ComancheWater.hlsl", "CSWaterReflections", "cs_5_0");
                try { CheckHr(createCs(device, GetVtbl<GetBufferPointerFn>(b3, 3)(b3), GetVtbl<GetBufferSizeFn>(b3, 4)(b3), IntPtr.Zero, out csWaterReflections), "CreateCS(Water)"); }
                finally { SafeRelease(ref b3); }

                var tcbDesc = new D3D11_BUFFER_DESC
                {
                    ByteWidth = (uint)Marshal.SizeOf(typeof(TerrainConstants)),
                    Usage = D3D11_USAGE_DYNAMIC,
                    BindFlags = D3D11_BIND_CONSTANT_BUFFER,
                    CPUAccessFlags = D3D11_CPU_ACCESS_WRITE
                };
                CheckHr(createBuf(device, ref tcbDesc, IntPtr.Zero, out terrainCb), "CreateConstantBuffer(Terrain)");
                EnsureDynamicTexture(sliceTex, 2048, 2, DXGI_FORMAT_R32G32B32A32_FLOAT);
                EnsureDynamicTexture(rollTex, 192, 1, DXGI_FORMAT_R32_FLOAT);
                gpuTerrainReady = true;
            }
            catch (Exception ex)
            {
                gpuTerrainReady = false;
                GpuTerrainError = ex.Message;
            }
        }
    }

    internal void Resize(int width, int height)
    {
        if (!IsValid || width <= 0 || height <= 0) return;
        if (width == backWidth && height == backHeight) return;
        IntPtr nullRtv = IntPtr.Zero;
        ctxOmSetRtv(context, 0, ref nullRtv, IntPtr.Zero);
        SafeRelease(ref backBufferRtv);
        CheckHr(scResizeBuffers(swapChain, swapBufferCount, (uint)width, (uint)height, DXGI_FORMAT_B8G8R8A8_UNORM, 0), "ResizeBuffers");
        backWidth = width;
        backHeight = height;
        CreateBackBufferRtv();
    }

    private void EnsureDynamicTexture(GpuTexture slot, int width, int height, uint format = DXGI_FORMAT_B8G8R8A8_UNORM)
    {
        if (slot.Texture != IntPtr.Zero && slot.Width == width && slot.Height == height) return;
        slot.Dispose();
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE_DYNAMIC,
            BindFlags = D3D11_BIND_SHADER_RESOURCE,
            CPUAccessFlags = D3D11_CPU_ACCESS_WRITE
        };
        CheckHr(devCreateTex2D(device, ref desc, IntPtr.Zero, out slot.Texture), "CreateDynamicTexture2D");
        CheckHr(devCreateSrv(device, slot.Texture, IntPtr.Zero, out slot.Srv), "CreateDynamicSRV");
        slot.Width = width;
        slot.Height = height;
    }

    private void EnsureUavTexture(GpuTexture slot, int width, int height, uint format)
    {
        if (slot.Texture != IntPtr.Zero && slot.Width == width && slot.Height == height) return;
        slot.Dispose();
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE_DEFAULT,
            BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS
        };
        CheckHr(devCreateTex2D(device, ref desc, IntPtr.Zero, out slot.Texture), "CreateUavTexture2D");
        CheckHr(devCreateSrv(device, slot.Texture, IntPtr.Zero, out slot.Srv), "CreateUavSRV");
        CheckHr(devCreateUav(device, slot.Texture, IntPtr.Zero, out slot.Uav), "CreateUAV");
        slot.Width = width;
        slot.Height = height;
    }

    private void CreateStaticTexture(GpuTexture slot, int width, int height, uint format, Array data, int rowBytes)
    {
        slot.Dispose();
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = format,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                Usage = D3D11_USAGE_DEFAULT,
                BindFlags = D3D11_BIND_SHADER_RESOURCE
            };
            var init = new D3D11_SUBRESOURCE_DATA
            {
                pSysMem = handle.AddrOfPinnedObject(),
                SysMemPitch = (uint)rowBytes
            };
            IntPtr initPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(D3D11_SUBRESOURCE_DATA)));
            try
            {
                Marshal.StructureToPtr(init, initPtr, false);
                CheckHr(devCreateTex2D(device, ref desc, initPtr, out slot.Texture), "CreateStaticTexture2D");
            }
            finally { Marshal.FreeHGlobal(initPtr); }
            CheckHr(devCreateSrv(device, slot.Texture, IntPtr.Zero, out slot.Srv), "CreateStaticSRV");
            slot.Width = width;
            slot.Height = height;
        }
        finally { handle.Free(); }
    }

    internal void UploadTerrainAssets(byte[] heights, int[] resolvedColors, byte[] waterMask, int[] resolvedSkyRowMajor,
        Color fogColor, Color cloudlessSky)
    {
        if (!SupportsGpuTerrain) return;
        CreateStaticTexture(heightTex, 1024, 1024, DXGI_FORMAT_R8_UNORM, heights, 1024);
        CreateStaticTexture(colorTex, 1024, 1024, DXGI_FORMAT_B8G8R8A8_UNORM, resolvedColors, 1024 * 4);
        CreateStaticTexture(waterMaskTex, 1024, 1024, DXGI_FORMAT_R8_UNORM, waterMask, 1024);
        CreateStaticTexture(skyTex, 512, 150, DXGI_FORMAT_B8G8R8A8_UNORM, resolvedSkyRowMajor, 512 * 4);
        gpuFogColor = fogColor;
        gpuCloudlessSky = cloudlessSky;
        gpuTerrainAssetsUploaded = true;
        MeasureMapSunDirection(heights, resolvedColors, waterMask, out gpuSunX, out gpuSunY);
        CalibrateBiomeAtmosphere(heights, resolvedColors, waterMask, resolvedSkyRowMajor, fogColor);
        mistTex.Dispose();
        cachedSun = SunPosition.Mission;
        mistHeights = heights;
    }

    // One texel per 4x4 map cells. Build only when the mission first uses volumetric fog.
    private void CreateMistTexture()
    {
        const int size = 256;
        var data = new byte[size * size * 4];
        var random = new Random(731);
        var lattice = new byte[64 * 64];
        random.NextBytes(lattice);
        int[] offsetsX = new int[32], offsetsY = new int[32];
        for (int i = 0; i < offsetsX.Length; i++)
        {
            offsetsX[i] = (int)Math.Round((i + 1) * 4 * gpuSunX);
            offsetsY[i] = (int)Math.Round((i + 1) * 4 * gpuSunY);
        }
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int mx = x * 4 + 2, my = y * 4 + 2, index = (y * size + x) * 4;
            int ground = mistHeights[my * 1024 + mx];
            // Highest upstream obstruction projected onto this cell along the sun slope.
            int ceiling = ground;
            for (int i = 0; i < offsetsX.Length; i++)
            {
                int cell = ((my + offsetsY[i]) & 1023) * 1024 + ((mx + offsetsX[i]) & 1023);
                ceiling = Math.Max(ceiling, mistHeights[cell] - (i + 1) * 2);
            }
            data[index] = (byte)ceiling;
            data[index + 1] = (byte)ground;
            data[index + 2] = (byte)((4 * PeriodicNoise(lattice, x, y, 32)
                + 2 * PeriodicNoise(lattice, x, y, 8) + PeriodicNoise(lattice, x, y, 4)) / 7);
            data[index + 3] = 255;
        }
        CreateStaticTexture(mistTex, size, size, DXGI_FORMAT_R8G8B8A8_UNORM, data, size * 4);
    }

    private static float PeriodicNoise(byte[] lattice, int x, int y, int period)
    {
        int mask = 256 / period - 1;
        int x0 = x / period, y0 = y / period;
        int x1 = (x0 + 1) & mask, y1 = (y0 + 1) & mask;
        float u = (x % period) / (float)period, v = (y % period) / (float)period;
        u *= u * (3 - 2 * u);
        v *= v * (3 - 2 * v);
        float a = lattice[y0 * 64 + x0] * (1 - u) + lattice[y0 * 64 + x1] * u;
        float b = lattice[y1 * 64 + x0] * (1 - u) + lattice[y1 * 64 + x1] * u;
        return a * (1 - v) + b * v;
    }

    private void CalibrateBiomeAtmosphere(byte[] heights, int[] colors, byte[] waterMask, int[] skyRowMajor, Color fogColor)
    {
        // Build height histogram on non-water terrain + sample horizon sky & biome palette to auto-calibrate valley mist!
        var hist = new int[256];
        int landCount = 0, waterCount = 0, snowCount = 0, greenCount = 0, lavaCount = 0;
        for (int i = 0; i < heights.Length; i += 4)
        {
            if (waterMask[i] != 0) { waterCount++; continue; }
            landCount++;
            hist[heights[i]]++;
            int c = colors[i];
            int r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
            int maxC = Math.Max(r, Math.Max(g, b)), minC = Math.Min(r, Math.Min(g, b));
            if (minC > 130 && (maxC - minC) < 46) snowCount++;
            else if (g > r + 6 && g > b + 6 && g > 28) greenCount++;
            if (r > g + 44 && r > 120) lavaCount++;
        }

        int h12 = 0, h88 = 32;
        if (landCount > 0)
        {
            int acc = 0, t12 = (int)(landCount * 0.12), t88 = (int)(landCount * 0.88);
            bool got12 = false;
            for (int h = 0; h < 256; h++)
            {
                acc += hist[h];
                if (!got12 && acc >= t12) { h12 = h; got12 = true; }
                if (acc >= t88) { h88 = h; break; }
            }
        }
        float relief = Math.Max(1f, h88 - h12);

        // Average lower horizon sky band (rows 134..148)
        double sr = 0, sg = 0, sb = 0;
        int sc = 0;
        for (int row = 134; row < 149; row++)
        {
            int off = row * 512;
            for (int col = 0; col < 512; col += 4)
            {
                int p = skyRowMajor[off + col];
                sr += (p >> 16) & 255;
                sg += (p >> 8) & 255;
                sb += p & 255;
                sc++;
            }
        }
        float skyR = sc > 0 ? (float)(sr / (sc * 255.0)) : fogColor.R / 255f;
        float skyG = sc > 0 ? (float)(sg / (sc * 255.0)) : fogColor.G / 255f;
        float skyB = sc > 0 ? (float)(sb / (sc * 255.0)) : fogColor.B / 255f;
        float skyLuma = skyR * 0.299f + skyG * 0.587f + skyB * 0.114f;

        float total = Math.Max(1f, landCount + waterCount);
        float snowRatio = landCount > 0 ? snowCount / (float)landCount : 0f;
        float greenRatio = landCount > 0 ? greenCount / (float)landCount : 0f;
        float lavaRatio = landCount > 0 ? lavaCount / (float)landCount : 0f;
        float waterRatio = waterCount / total;
        bool isNight = skyLuma < 0.26f;

        // Place valley fog base naturally in the lower basins while mountain peaks rise crisp above!
        gpuValleyBaseH = h12 + relief * 0.16f;
        gpuValleyFalloff = 1.0f / Math.Max(6.0f, relief * 0.20f);

        // Mountainous / water / snow / green-valley biomes get delicate low-lying mist between peaks;
        // flat arid plains get subtle low atmospheric haze.
        float reliefFactor = Math.Max(0.18f, Math.Min(1.0f, (relief - 8f) / 28f));
        if (snowRatio > 0.20f)
        {
            gpuValleyR = Math.Min(1f, skyR * 0.52f + 0.42f);
            gpuValleyG = Math.Min(1f, skyG * 0.52f + 0.44f);
            gpuValleyB = Math.Min(1f, skyB * 0.52f + 0.47f);
            gpuValleyStrength = (0.42f + 0.16f * reliefFactor);
            gpuSunScatter = 0.50f;
        }
        else if (lavaRatio > 0.025f)
        {
            gpuValleyR = Math.Min(1f, skyR * 0.65f + 0.18f);
            gpuValleyG = Math.Min(1f, skyG * 0.60f + 0.13f);
            gpuValleyB = Math.Min(1f, skyB * 0.55f + 0.10f);
            gpuValleyStrength = (0.34f + 0.18f * reliefFactor);
            gpuSunScatter = 0.35f;
        }
        else if (greenRatio > 0.07f || waterRatio > 0.06f)
        {
            float lift = isNight ? 0.03f : 0.22f;
            gpuValleyR = Math.Min(1f, skyR * 0.72f + lift * 0.94f);
            gpuValleyG = Math.Min(1f, skyG * 0.72f + lift * 0.98f);
            gpuValleyB = Math.Min(1f, skyB * 0.72f + lift * 1.02f);
            gpuValleyStrength = (0.26f + 0.20f * reliefFactor + Math.Min(0.10f, waterRatio * 0.6f));
            gpuSunScatter = isNight ? 0.08f : 0.55f;
        }
        else
        {
            float lift = isNight ? 0.03f : 0.18f;
            gpuValleyR = Math.Min(1f, skyR * 0.68f + lift * 1.10f);
            gpuValleyG = Math.Min(1f, skyG * 0.68f + lift * 0.96f);
            gpuValleyB = Math.Min(1f, skyB * 0.68f + lift * 0.78f);
            gpuValleyStrength = (0.18f + 0.16f * reliefFactor);
            gpuSunScatter = isNight ? 0.06f : 0.60f;
        }

        if (isNight)
        {
            // Keep nocturnal mist strictly moody & dark so night missions stay genuinely nocturnal
            gpuValleyR = Math.Min(gpuValleyR, skyR * 1.25f + 0.03f);
            gpuValleyG = Math.Min(gpuValleyG, skyG * 1.25f + 0.04f);
            gpuValleyB = Math.Min(gpuValleyB, skyB * 1.30f + 0.05f);
            gpuValleyStrength *= 0.70f;
            gpuSunScatter = 0.08f;
        }
    }

    private static void MeasureMapSunDirection(byte[] heights, int[] colors, byte[] waterMask, out float sunX, out float sunY)
    {
        // Estimate the baked light bearing by correlating slopes and local brightness.
        double sumGxL = 0, sumGyL = 0, weight = 0;
        for (int y = 2; y < 1022; y += 2)
        {
            int row = y * 1024;
            for (int x = 2; x < 1022; x += 2)
            {
                int idx = row + x;
                if (waterMask[idx] != 0) continue;
                double gx = (heights[idx + 1] - heights[idx - 1]) * 0.5;
                double gy = (heights[idx + 1024] - heights[idx - 1024]) * 0.5;
                if (gx * gx + gy * gy < 1.5) continue;
                int c = colors[idx];
                double lC = (((c >> 16) & 255) * 0.299 + ((c >> 8) & 255) * 0.587 + (c & 255) * 0.114) / 255.0;
                int c0 = colors[idx - 2], c1 = colors[idx + 2];
                double l0 = (((c0 >> 16) & 255) * 0.299 + ((c0 >> 8) & 255) * 0.587 + (c0 & 255) * 0.114) / 255.0;
                double l1 = (((c1 >> 16) & 255) * 0.299 + ((c1 >> 8) & 255) * 0.587 + (c1 & 255) * 0.114) / 255.0;
                double dL = lC - 0.5 * (l0 + l1);
                sumGxL += gx * (lC - 0.35 + dL * 0.5);
                sumGyL += gy * (lC - 0.35 + dL * 0.5);
                weight += 1.0;
            }
        }
        double mag = Math.Sqrt(sumGxL * sumGxL + sumGyL * sumGyL);
        if (weight > 100 && mag > 1.0)
        {
            // Surface normal is (-gx, -gy, 1); bright when dot(normal, sun) > 0 => sun aligns with (-sumGxL, -sumGyL)
            sunX = (float)(-sumGxL / mag);
            sunY = (float)(-sumGyL / mag);
        }
        else
        {
            sunX = -0.996f;
            sunY = -0.07f;
        }
    }

    private void UploadPixels(GpuTexture slot, int[] pixels, int width, int height)
    {
        EnsureDynamicTexture(slot, width, height);
        D3D11_MAPPED_SUBRESOURCE mapped;
        CheckHr(ctxMap(context, slot.Texture, 0, D3D11_MAP_WRITE_DISCARD, 0, out mapped), "Map(Texture)");
        try
        {
            int rowBytes = width * 4;
            if ((int)mapped.RowPitch == rowBytes)
                Marshal.Copy(pixels, 0, mapped.pData, pixels.Length);
            else
            {
                long dst = mapped.pData.ToInt64();
                int pitch = (int)mapped.RowPitch;
                for (int y = 0; y < height; y++)
                    Marshal.Copy(pixels, y * width, new IntPtr(dst + (long)y * pitch), width);
            }
        }
        finally { ctxUnmap(context, slot.Texture, 0); }
    }

    private void UploadFloatRows(GpuTexture slot, float[] row0, float[] row1, int floatCount, int rows = 1)
    {
        D3D11_MAPPED_SUBRESOURCE mapped;
        CheckHr(ctxMap(context, slot.Texture, 0, D3D11_MAP_WRITE_DISCARD, 0, out mapped), "Map(FloatTex)");
        try
        {
            if (rows == 1 || mapped.RowPitch == floatCount * 4)
                Marshal.Copy(row0, 0, mapped.pData, floatCount * rows);
            else
                for (int y = 0; y < rows; y++)
                    Marshal.Copy(row0, y * floatCount, new IntPtr(mapped.pData.ToInt64() + y * mapped.RowPitch), floatCount);
            if (row1 != null)
                Marshal.Copy(row1, 0, new IntPtr(mapped.pData.ToInt64() + mapped.RowPitch), floatCount);
        }
        finally { ctxUnmap(context, slot.Texture, 0); }
    }

    private void UploadBitmap(GpuTexture slot, Bitmap bitmap)
    {
        int width = bitmap.Width, height = bitmap.Height;
        EnsureDynamicTexture(slot, width, height);
        var bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            D3D11_MAPPED_SUBRESOURCE mapped;
            CheckHr(ctxMap(context, slot.Texture, 0, D3D11_MAP_WRITE_DISCARD, 0, out mapped), "Map(BitmapTexture)");
            try
            {
                int rowBytes = width * 4;
                if (bits.Stride == rowBytes && (int)mapped.RowPitch == rowBytes)
                    CopyMemory(mapped.pData, bits.Scan0, (UIntPtr)(rowBytes * (long)height));
                else
                {
                    long src = bits.Scan0.ToInt64();
                    long dst = mapped.pData.ToInt64();
                    int dstPitch = (int)mapped.RowPitch;
                    UIntPtr copyLen = (UIntPtr)rowBytes;
                    for (int y = 0; y < height; y++)
                        CopyMemory(new IntPtr(dst + (long)y * dstPitch), new IntPtr(src + (long)y * bits.Stride), copyLen);
                }
            }
            finally { ctxUnmap(context, slot.Texture, 0); }
        }
        finally { bitmap.UnlockBits(bits); }
    }

    private void CompositeSprites(bool smoothSprites, uint tgX, uint tgY)
    {
        ctxCsSetSrvs(context, 0, 9, new[] { spriteLayerTex.Srv, spriteDistanceTex.Srv, skyTex.Srv,
            sliceTex.Srv, rollTex.Srv, IntPtr.Zero, mistTex.Srv, sunMapTex.Srv, objectShadowTex.Srv });
        ctxCsSetSamplers(context, 0, 1, new[] { smoothSprites ? samplerLinear : samplerPoint });
        ctxCsSetShader(context, csCompositeSprites, IntPtr.Zero, 0);
        ctxDispatch(context, tgX, tgY, 1);
    }

    internal PointF SunDirection { get { return new PointF(gpuSunX, gpuSunY); } }

    internal static float SunSlope(SunPosition sun)
    {
        float degrees = sun == SunPosition.Sunrise ? 6f : sun == SunPosition.Sunset ? 9f :
            sun == SunPosition.Morning ? 17f : 38f;
        return (float)Math.Tan(degrees * Math.PI / 180.0);
    }

    private void UploadShadowMask(byte[] mask)
    {
        EnsureDynamicTexture(objectShadowTex, 1024, 1024, DXGI_FORMAT_R8_UNORM);
        D3D11_MAPPED_SUBRESOURCE mapped;
        CheckHr(ctxMap(context, objectShadowTex.Texture, 0, D3D11_MAP_WRITE_DISCARD, 0, out mapped), "Map(Shadows)");
        try
        {
            if (mapped.RowPitch == 1024) Marshal.Copy(mask, 0, mapped.pData, mask.Length);
            else for (int y = 0; y < 1024; y++)
                Marshal.Copy(mask, y * 1024, IntPtr.Add(mapped.pData, y * (int)mapped.RowPitch), 1024);
        }
        finally { ctxUnmap(context, objectShadowTex.Texture, 0); }
    }

    internal void RenderGpuTerrain(
        int renderW, int renderH, Rectangle viewRect, int shake,
        float[] sliceRow0, float[] sliceRow1, int sliceCount,
        float[] rollsFloat, float nativeEye, float pitch, float skyBias, float skyPhase, float bankSlope,
        bool haze, bool clouds, bool smooth, bool classicWater, bool modernWater,
        bool waterReflections, bool waterBeforeObjects, int waterPhase,
        int[] spritePixels, float[] spriteDistance, int spriteW, int spriteH,
        bool enhancedFog = false, float camDirX = 0f, float camDirY = -1f, bool smoothSprites = true,
        bool volumetric = false, PointF mistOffset = default(PointF), uint cameraX = 0, uint cameraY = 0,
        LightingMode lighting = LightingMode.Original, SunPosition sun = SunPosition.Midday,
        byte[] objectShadows = null, float storm = 0f, bool snow = false, bool nightPalette = false, bool cockpitLighting = false)
    {
        if (!HasUploadedTerrain || renderW <= 0 || renderH <= 0) return;

        EnsureUavTexture(gpuSceneUav, renderW, renderH, DXGI_FORMAT_R8G8B8A8_UNORM);
        EnsureUavTexture(gpuWaterUav, renderW, renderH, DXGI_FORMAT_R8_UNORM);
        if (waterReflections)
            EnsureUavTexture(gpuFinalUav, renderW, renderH, DXGI_FORMAT_R8G8B8A8_UNORM);

        UploadFloatRows(sliceTex, sliceRow0, sliceRow1, sliceCount * 4);
        UploadFloatRows(rollTex, rollsFloat, null, 192);

        bool hasSprites = spritePixels != null && spriteW > 0 && spriteH > 0;
        if (hasSprites) UploadPixels(spriteLayerTex, spritePixels, spriteW, spriteH);
        bool lit = lighting != LightingMode.Original;
        bool night = sun == SunPosition.Night;
        if (hasSprites && (haze || lit))
        {
            EnsureDynamicTexture(spriteDistanceTex, spriteW, spriteH, DXGI_FORMAT_R32_FLOAT);
            UploadFloatRows(spriteDistanceTex, spriteDistance, null, spriteW, spriteH);
        }

        volumetric = volumetric && haze;
        bool cinematic = lighting == LightingMode.Cinematic;
        if ((volumetric || (cinematic && clouds && !night)) && mistTex.Srv == IntPtr.Zero) CreateMistTexture();
        if (cinematic && !night && objectShadows != null) UploadShadowMask(objectShadows);
        uint flags = (haze ? 1u : 0u) | (clouds ? 2u : 0u) | (smooth ? 4u : 0u) |
            (classicWater ? 8u : 0u) | (modernWater ? 16u : 0u) | (waterBeforeObjects ? 0u : 32u) |
            (enhancedFog || volumetric ? 128u : 0u) | (volumetric ? 256u : 0u);

        float maxDist = sliceCount > 0 ? Math.Max(1f, sliceRow1[(sliceCount - 1) * 4 + 3]) : 255f;

        // Only the selected elevation and terrain affect the cached shadow field.
        float warmth = sun == SunPosition.Sunrise ? 0.72f : sun == SunPosition.Sunset ? 1f :
            sun == SunPosition.Morning ? 0.42f : 0f;
        float strength = night ? 0f : 1f - 0.68f * storm;
        if (lit) flags |= 512u;
        if (lighting == LightingMode.Cinematic && !night) flags |= 1024u;
        var cb = new TerrainConstants
        {
            DstW = (uint)renderW,
            DstH = (uint)renderH,
            SliceCount = (uint)sliceCount,
            Flags = flags,
            NativeEye = nativeEye,
            Pitch = pitch,
            SkyBias = skyBias,
            SkyPhase = skyPhase,
            FogR = gpuFogColor.R / 255f,
            FogG = gpuFogColor.G / 255f,
            FogB = gpuFogColor.B / 255f,
            FogA = 1f,
            SkyR = gpuCloudlessSky.R / 255f,
            SkyG = gpuCloudlessSky.G / 255f,
            SkyB = gpuCloudlessSky.B / 255f,
            SkyA = 1f,
            BankSlope = bankSlope,
            WaterPhase = (uint)waterPhase,
            SpriteW = (uint)spriteW,
            SpriteH = (uint)spriteH,
            ValleyBaseH = gpuValleyBaseH,
            ValleyFalloff = gpuValleyFalloff,
            ValleyStrength = gpuValleyStrength,
            MaxDist = maxDist,
            ValleyFogR = gpuValleyR,
            ValleyFogG = gpuValleyG,
            ValleyFogB = gpuValleyB,
            SunSlope = SunSlope(sun),
            DriftU = mistOffset.X + waterPhase * 0.00012f,
            DriftV = mistOffset.Y - waterPhase * 0.000045f,
            Storm = cinematic ? storm : 0f,
            Extinction = cinematic ? storm * (snow ? 0.0022f : 0.0015f) : 0f,
            Warmth = warmth,
            DirectLight = strength,
            NightExposure = lit && night && !nightPalette ? 0.32f : 1f,
            SunScatter = gpuSunScatter * (lit ? strength : 1f),
            SunDirX = gpuSunX,
            SunDirY = gpuSunY,
            CamDirX = camDirX,
            CamDirY = camDirY,
            MistX = mistOffset.X,
            MistY = mistOffset.Y,
            EyeU = cameraX / 4294967296f,
            EyeV = cameraY / 4294967296f
        };
        D3D11_MAPPED_SUBRESOURCE mapped;
        CheckHr(ctxMap(context, terrainCb, 0, D3D11_MAP_WRITE_DISCARD, 0, out mapped), "Map(TerrainCB)");
        try { Marshal.StructureToPtr(cb, mapped.pData, false); }
        finally { ctxUnmap(context, terrainCb, 0); }

        // Unbind PS SRV before binding UAVs
        IntPtr nullSrv = IntPtr.Zero;
        ctxPsSetSrv(context, 0, 1, ref nullSrv);

        // Pass 1: CSTerrain
        IntPtr cbPtr = terrainCb;
        ctxCsSetCb(context, 0, 1, ref cbPtr);
        if ((lit || cockpitLighting) && !night && cachedSun != sun)
        {
            EnsureUavTexture(sunMapTex, 1024, 1024, DXGI_FORMAT_R8G8B8A8_UNORM);
            ctxCsSetSrvs(context, 0, 1, new[] { heightTex.Srv });
            ctxCsSetUavs(context, 0, 1, new[] { sunMapTex.Uav }, IntPtr.Zero);
            ctxCsSetShader(context, csSunMap, IntPtr.Zero, 0);
            ctxDispatch(context, 64, 64, 1);
            ctxCsSetUavs(context, 0, 2, NullUavs2, IntPtr.Zero);
            cachedSun = sun;
        }
        ctxCsSetSamplers(context, 0, 3, new[] { samplerPointWrap, samplerLinearWrap, samplerSkyLinear });
        ctxCsSetSrvs(context, 0, 9, new[] { heightTex.Srv, colorTex.Srv, skyTex.Srv, sliceTex.Srv, rollTex.Srv, waterMaskTex.Srv, mistTex.Srv, sunMapTex.Srv, objectShadowTex.Srv });
        ctxCsSetUavs(context, 0, 2, new[] { gpuSceneUav.Uav, gpuWaterUav.Uav }, IntPtr.Zero);
        ctxCsSetShader(context, csTerrain, IntPtr.Zero, 0);
        ctxDispatch(context, (uint)((renderW + 63) / 64), 1, 1);

        GpuTexture outputTex = gpuSceneUav;
        uint tgX = (uint)((renderW + 15) / 16);
        uint tgY = (uint)((renderH + 15) / 16);

        if (!waterBeforeObjects)
        {
            if (hasSprites)
            {
                CompositeSprites(smoothSprites, tgX, tgY);
            }
            if (waterReflections && (classicWater || modernWater))
            {
                ctxCsSetUavs(context, 0, 2, NullUavs2, IntPtr.Zero);
                ctxCsSetSrvs(context, 0, 4, new[] { gpuSceneUav.Srv, gpuWaterUav.Srv, skyTex.Srv, rollTex.Srv });
                ctxCsSetSamplers(context, 0, 3, new[] { samplerPointWrap, samplerLinearWrap, samplerSkyLinear });
                ctxCsSetUavs(context, 0, 1, new[] { gpuFinalUav.Uav }, IntPtr.Zero);
                ctxCsSetShader(context, csWaterReflections, IntPtr.Zero, 0);
                ctxDispatch(context, tgX, tgY, 1);
                outputTex = gpuFinalUav;
            }
        }
        else
        {
            if (waterReflections && (classicWater || modernWater))
            {
                ctxCsSetUavs(context, 0, 2, NullUavs2, IntPtr.Zero);
                ctxCsSetSrvs(context, 0, 4, new[] { gpuSceneUav.Srv, gpuWaterUav.Srv, skyTex.Srv, rollTex.Srv });
                ctxCsSetSamplers(context, 0, 3, new[] { samplerPointWrap, samplerLinearWrap, samplerSkyLinear });
                ctxCsSetUavs(context, 0, 1, new[] { gpuFinalUav.Uav }, IntPtr.Zero);
                ctxCsSetShader(context, csWaterReflections, IntPtr.Zero, 0);
                ctxDispatch(context, tgX, tgY, 1);
                outputTex = gpuFinalUav;
            }
            if (hasSprites)
            {
                ctxCsSetSrvs(context, 0, 9, NullTerrainSrvs);
                ctxCsSetUavs(context, 0, 2, new[] { outputTex.Uav, gpuWaterUav.Uav }, IntPtr.Zero);
                CompositeSprites(smoothSprites, tgX, tgY);
            }
        }

        // Unbind CS UAVs/SRVs so outputTex.Srv can be sampled by PS
        ctxCsSetUavs(context, 0, 2, NullUavs2, IntPtr.Zero);
        ctxCsSetSrvs(context, 0, 9, NullTerrainSrvs);
        lastGpuRenderedTarget = outputTex;

        // Draw outputTex to backbuffer
        bool exactInteger = viewRect.Width % outputTex.Width == 0 && viewRect.Height % outputTex.Height == 0;
        IntPtr samp = exactInteger ? samplerPoint : samplerLinear;
        DrawQuad(outputTex, viewRect, psLinear, samp, false);
        if (shake != 0)
        {
            int pan = shake - ((shake & 1) != 0 ? 4 : 0);
            var shifted = new Rectangle(
                viewRect.Left - (int)Math.Round(pan * viewRect.Width / 320.0),
                viewRect.Top - (int)Math.Round(shake * viewRect.Height / 240.0),
                viewRect.Width, viewRect.Height);
            DrawQuad(outputTex, shifted, psLinear, samp, false);
        }
    }

    internal Bitmap ReadbackLastGpuTerrain()
    {
        if (lastGpuRenderedTarget == null || lastGpuRenderedTarget.Texture == IntPtr.Zero) return null;
        int w = lastGpuRenderedTarget.Width, h = lastGpuRenderedTarget.Height;
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT_R8G8B8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE_STAGING,
            CPUAccessFlags = D3D11_CPU_ACCESS_READ
        };
        IntPtr staging;
        CheckHr(devCreateTex2D(device, ref desc, IntPtr.Zero, out staging), "CreateStagingTex");
        try
        {
            ctxCopyResource(context, staging, lastGpuRenderedTarget.Texture);
            D3D11_MAPPED_SUBRESOURCE mapped;
            CheckHr(ctxMap(context, staging, 0, D3D11_MAP_READ, 0, out mapped), "Map(Staging)");
            try
            {
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                var bits = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    var rowSrc = new byte[w * 4];
                    var rowDst = new byte[w * 4];
                    long srcBase = mapped.pData.ToInt64();
                    long dstBase = bits.Scan0.ToInt64();
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(new IntPtr(srcBase + (long)y * mapped.RowPitch), rowSrc, 0, rowSrc.Length);
                        // RGBA -> BGRA for System.Drawing Format32bppRgb
                        for (int i = 0; i < rowSrc.Length; i += 4)
                        {
                            rowDst[i] = rowSrc[i + 2];
                            rowDst[i + 1] = rowSrc[i + 1];
                            rowDst[i + 2] = rowSrc[i];
                            rowDst[i + 3] = 255;
                        }
                        Marshal.Copy(rowDst, 0, new IntPtr(dstBase + (long)y * bits.Stride), rowDst.Length);
                    }
                }
                finally { bmp.UnlockBits(bits); }
                return bmp;
            }
            finally { ctxUnmap(context, staging, 0); }
        }
        finally { SafeRelease(ref staging); }
    }

    private void DrawQuad(GpuTexture tex, RectangleF dstRect, IntPtr pixelShader, IntPtr sampler, bool alphaBlend,
        float u0 = 0f, float v0 = 0f, float u1 = 1f, float v1 = 1f, float unclippedDstW = 0f, float unclippedDstH = 0f,
        CockpitOffset shift = default(CockpitOffset), int cockpitFlags = 0)
    {
        float invW = 2f / backWidth;
        float invH = 2f / backHeight;
        var cb = new QuadConstants
        {
            Left = dstRect.Left * invW - 1f,
            Top = 1f - dstRect.Top * invH,
            Right = dstRect.Right * invW - 1f,
            Bottom = 1f - dstRect.Bottom * invH,
            U0 = u0,
            V0 = v0,
            U1 = u1,
            V1 = v1,
            SrcW = tex.Width,
            SrcH = tex.Height,
            DstW = unclippedDstW > 0f ? unclippedDstW : dstRect.Width,
            DstH = unclippedDstH > 0f ? unclippedDstH : dstRect.Height,
            OffsetX = shift.X, OffsetY = shift.Y, Rotation = shift.Angle, CockpitFlags = cockpitFlags
        };
        D3D11_MAPPED_SUBRESOURCE mapped;
        CheckHr(ctxMap(context, quadCb, 0, D3D11_MAP_WRITE_DISCARD, 0, out mapped), "Map(QuadCB)");
        try { Marshal.StructureToPtr(cb, mapped.pData, false); }
        finally { ctxUnmap(context, quadCb, 0); }

        IntPtr cbPtr = quadCb, srvPtr = tex.Srv, sampPtr = sampler;
        ctxVsSetCb(context, 0, 1, ref cbPtr);
        ctxPsSetCb(context, 0, 1, ref cbPtr);
        ctxPsSetShader(context, pixelShader, IntPtr.Zero, 0);
        ctxPsSetSampler(context, 0, 1, ref sampPtr);
        ctxPsSetSrv(context, 0, 1, ref srvPtr);
        ctxOmSetBlend(context, alphaBlend ? blendPremul : IntPtr.Zero, null, 0xffffffffu);
        ctxDraw(context, 4, 0);
    }

    internal void BeginFrame(int clientWidth, int clientHeight)
    {
        Resize(clientWidth, clientHeight);
        IntPtr rtv = backBufferRtv;
        ctxOmSetRtv(context, 1, ref rtv, IntPtr.Zero);
        ctxClearRtv(context, rtv, ClearBlack);
        var vp = new D3D11_VIEWPORT { Width = backWidth, Height = backHeight, MinDepth = 0f, MaxDepth = 1f };
        ctxRsSetViewports(context, 1, ref vp);
        ctxRsSetState(context, rasterizerState);
        ctxIaSetTopology(context, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        ctxVsSetShader(context, vertexShader, IntPtr.Zero, 0);
    }

    internal void DrawScene(int[] pixels, int srcW, int srcH, Rectangle viewRect, int shake)
    {
        if (pixels == null || pixels.Length != srcW * srcH || viewRect.Width <= 0 || viewRect.Height <= 0) return;
        UploadPixels(sceneTex, pixels, srcW, srcH);
        bool exactInteger = viewRect.Width % srcW == 0 && viewRect.Height % srcH == 0;
        IntPtr samp = exactInteger ? samplerPoint : samplerLinear;
        DrawQuad(sceneTex, viewRect, psLinear, samp, false);
        if (shake != 0)
        {
            int pan = shake - ((shake & 1) != 0 ? 4 : 0);
            var shifted = new Rectangle(
                viewRect.Left - (int)Math.Round(pan * viewRect.Width / 320.0),
                viewRect.Top - (int)Math.Round(shake * viewRect.Height / 240.0),
                viewRect.Width, viewRect.Height);
            DrawQuad(sceneTex, shifted, psLinear, samp, false);
        }
    }

    internal void DrawCockpit(Bitmap cockpitPArgb, Rectangle cockpitRect, Rectangle? clipRect = null)
    {
        if (cockpitPArgb == null || cockpitRect.Width <= 0 || cockpitRect.Height <= 0) return;
        UploadBitmap(cockpitTex, cockpitPArgb);
        bool exactInteger = cockpitRect.Width % cockpitPArgb.Width == 0 && cockpitRect.Height % cockpitPArgb.Height == 0;
        Rectangle drawRect = cockpitRect;
        float u0 = 0f, v0 = 0f, u1 = 1f, v1 = 1f;
        if (clipRect.HasValue)
        {
            Rectangle clipped = Rectangle.Intersect(cockpitRect, clipRect.Value);
            if (clipped.Width <= 0 || clipped.Height <= 0) return;
            if (clipped != cockpitRect)
            {
                u0 = (clipped.Left - cockpitRect.Left) / (float)cockpitRect.Width;
                v0 = (clipped.Top - cockpitRect.Top) / (float)cockpitRect.Height;
                u1 = (clipped.Right - cockpitRect.Left) / (float)cockpitRect.Width;
                v1 = (clipped.Bottom - cockpitRect.Top) / (float)cockpitRect.Height;
                drawRect = clipped;
            }
        }
        if (exactInteger)
            DrawQuad(cockpitTex, drawRect, psLinear, samplerPoint, true, u0, v0, u1, v1, cockpitRect.Width, cockpitRect.Height);
        else
            DrawQuad(cockpitTex, drawRect, psSharpBilinear, samplerLinear, true, u0, v0, u1, v1, cockpitRect.Width, cockpitRect.Height);
    }

    internal void DrawMarker(Bitmap source, RectangleF rect)
    {
        if (markerSource != source)
        {
            UploadBitmap(markerTex, source);
            markerSource = source;
        }
        DrawQuad(markerTex, rect, psSharpBilinear, samplerLinear, true);
    }

    internal void DrawOverlay(Bitmap overlayPArgb, Rectangle overlayRect, bool opaque = false)
    {
        if (overlayPArgb == null || overlayRect.Width <= 0 || overlayRect.Height <= 0) return;
        UploadBitmap(overlayTex, overlayPArgb);
        DrawQuad(overlayTex, overlayRect, psLinear, samplerLinear, !opaque);
    }

    internal void EndFrame(bool vsync)
    {
        scPresent(swapChain, vsync ? 1u : 0u, 0u);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        sceneTex.Dispose();
        structureTex.Dispose();
        SafeRelease(ref psCockpit);
        cockpitTex.Dispose();
        markerTex.Dispose();
        overlayTex.Dispose();
        spriteDistanceTex.Dispose();
        spriteLayerTex.Dispose();
        heightTex.Dispose();
        colorTex.Dispose();
        waterMaskTex.Dispose();
        skyTex.Dispose();
        mistTex.Dispose();
        mistHeights = null;
        sliceTex.Dispose();
        rollTex.Dispose();
        gpuSceneUav.Dispose();
        gpuWaterUav.Dispose();
        gpuFinalUav.Dispose();
        SafeRelease(ref quadCb);
        SafeRelease(ref terrainCb);
        SafeRelease(ref blendPremul);
        SafeRelease(ref rasterizerState);
        SafeRelease(ref samplerLinear);
        SafeRelease(ref samplerPoint);
        SafeRelease(ref samplerPointWrap);
        SafeRelease(ref samplerLinearWrap);
        SafeRelease(ref samplerSkyLinear);
        SafeRelease(ref psSharpBilinear);
        SafeRelease(ref psLinear);
        SafeRelease(ref vertexShader);
        objectShadowTex.Dispose();
        sunMapTex.Dispose();
        SafeRelease(ref csSunMap);
        SafeRelease(ref csTerrain);
        SafeRelease(ref csCompositeSprites);
        SafeRelease(ref csWaterReflections);
        SafeRelease(ref backBufferRtv);
        SafeRelease(ref swapChain);
        SafeRelease(ref context);
        SafeRelease(ref device);
    }
}
