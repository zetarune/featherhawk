using System;
using System.Drawing;

// Body-relative displacement in fractions of the cockpit image, rotation in radians.
internal struct CockpitOffset
{
    internal float X, Y, Angle;
}

internal sealed class CockpitSpring
{
    // Closed-form underdamped spring. Integrate only at tick boundaries, then
    // evaluate the remainder without feeding frame timing back into the simulation.
    private struct Axis
    {
        private double position, velocity, goal;
        private const double Frequency = 23, Decay = Frequency * 0.85;
        private static readonly double W = Math.Sqrt(Frequency * Frequency - Decay * Decay);

        internal double At(double t, out double speed)
        {
            double x = position - goal;
            double e = Math.Exp(-Decay * t);
            double c = e * Math.Cos(W * t), s = e * Math.Sin(W * t) / W;
            speed = velocity * c - (velocity * Decay + x * Frequency * Frequency) * s;
            return goal + x * c + (velocity + x * Decay) * s;
        }

        internal void Tick(double target)
        {
            double next;
            position = At(1.0 / DirectFlight.TicksPerSecond, out next);
            velocity = next;
            goal = Math.Max(-1, Math.Min(1, target));
        }

        internal float Sample(double t, float limit)
        {
            double unused;
            double value = At(t, out unused);
            return Math.Abs(value) < 0.0005 ? 0 : limit * (float)Math.Max(-1, Math.Min(1, value));
        }
    }

    private Axis side, heave, bank;
    private int oldForward, oldSide, oldClimb;
    private bool started, wasHit;

    internal void Reset()
    {
        side = heave = bank = new Axis();
        started = wasHit = false;
    }

    internal void Tick(int forward, int lateral, int climb, int rollRate, int pitchRate, double yawRate, bool hit)
    {
        double ax = started ? (lateral - oldSide) / 900000.0 : 0;
        double ay = started ? (forward - oldForward) / 900000.0 : 0;
        double az = started ? (climb - oldClimb) / 4.0 : 0;
        double shock = hit && !wasHit ? 0.55 : 0;
        side.Tick(0.43 * ax + yawRate / 180.0 + rollRate / 105.0);
        heave.Tick(0.41 * ay + pitchRate / 32.0 - 0.52 * az + shock);
        bank.Tick(rollRate / 36.0 + 0.18 * ax);
        oldForward = forward; oldSide = lateral; oldClimb = climb;
        wasHit = hit; started = true;
    }

    internal CockpitOffset Sample(double seconds, CdCockpitView view, int percent = 100)
    {
        double t = Math.Max(0, Math.Min(1.0 / DirectFlight.TicksPerSecond, seconds));
        float x = side.Sample(t, 0.015f), angle = bank.Sample(t, 0.02094f);
        if (view == CdCockpitView.Rear) { x = -x; angle = -angle; }
        if (view == CdCockpitView.Left || view == CdCockpitView.Right) { x *= 0.5f; angle *= 0.35f; }
        // Scale displacement only, preserving the original response and settling time.
        float amount = percent / 100f;
        return new CockpitOffset { X = x * amount, Y = heave.Sample(t, 0.020f) * amount, Angle = angle * amount };
    }
}

internal sealed partial class D3d11Presenter
{
    private const string CockpitShader = @"
Texture2D instruments : register(t2);
Texture2D horizonLight : register(t3);

// The source textures store each CD pixel as a 2x2 block. Look up original
// edges on that grid, independently of display resolution and cockpit motion.
float4 Ink(int2 cell, bool key)
{
    int2 at = clamp(2*cell, int2(0,0), int2(texInfo.xy)-1);
    return key ? instruments.Load(int3(at,0)) : tex0.Load(int3(at,0));
}

float Tone(float4 ink)
{
    return dot(ink.rgb,float3(0.25,0.625,0.125));
}

float Contrast(int2 cell, bool key, float center)
{
    float4 neighbor = Ink(cell,key);
    // Ignore the cutout around the canopy. It is not a reflective edge.
    return neighbor.a < 0.5 ? 0 : center - Tone(neighbor);
}

float InkBrightness(int2 cell, bool key)
{
    float4 ink = Ink(cell,key);
    float tone = Tone(ink);
    // Black outlines, colored lamps and phosphor lettering retain their own ink.
    float chroma = max(ink.r,max(ink.g,ink.b)) - min(ink.r,min(ink.g,ink.b));
    if (ink.a < 0.5 || tone < 0.055 || chroma > 0.22) return 1;
    if (solar.z == 0) return key ? 0.5 : 0.4375;

    float2 forward = fogSunRay.zw;
    float right = dot(fogSunRay.xy,float2(-forward.y,forward.x));
    float up = solar.x + dot(fogSunRay.xy,forward)*pitch/focalY;
    float2 sun = float2(right-bankSlope*up,-up-bankSlope*right);
    float4 shadow = horizonLight.SampleLevel(sampLinearWrap,mistParams.zw,0);
    float softness = max(0.65,shadow.g*8);
    float direct = solar.z*smoothstep(-softness,softness,nativeEye-shadow.r*259+4.45);
    // Step the existing shades up or down, with extra contrast only on
    // neighboring pixels that already differ in the original artwork.
    float2 edge = float2(
        Contrast(cell+int2(1,0),key,tone)-Contrast(cell-int2(1,0),key,tone),
        Contrast(cell+int2(0,1),key,tone)-Contrast(cell-int2(0,1),key,tone));
    float facing = clamp(dot(edge,sun)*3.0,-1,1);
    float level = 0.75 + direct*(0.25-0.125*solar.y + 0.3125*facing);
    return round(level*16.0)/16.0;
}

float4 PSCockpit(VSOut input) : SV_TARGET
{
    float2 size = texInfo.xy;
    float2 q = (input.uv - 0.5 - cockpitPose.xy) * size;
    float sn = sin(cockpitPose.z), cs = cos(cockpitPose.z);
    float2 uv = float2(q.x*cs + q.y*sn, q.y*cs - q.x*sn) / size + 0.5;
    // Ease the last few pixels into the frame edge instead of exposing an empty strip.
    float2 edgeDist = min(input.uv,1-input.uv);
    float2 fade = smoothstep(0,0.055,edgeDist);
    uv = lerp(input.uv,uv,fade);
    float2 p = uv * size - 0.5;
    float2 sharp = saturate((frac(p)-0.5)*max(1.0,texInfo.zw/size)+0.5);
    float2 st = (floor(p)+sharp+0.5)/size;
    float4 art = tex0.SampleLevel(samp0,st,0);
    float4 live = cockpitPose.w >= 2 ? instruments.SampleLevel(samp0,st,0) : 0;
    if (art.a + live.a < 0.001) return 0;
    if (fmod(cockpitPose.w,2.0) > 0.5)
    {
        int2 cell = int2(floor(uv*size*0.5));
        int2 pos = cell - int2((int(size.x)/2-320)/2,0);
        // The only lit live sprites are the twelve selector keys. Leave
        // video, indicators, gauges and the separate projected HUD untouched.
        int x = pos.x - (pos.x < 160 ? 68 : 172);
        bool key = x>=0 && x<80 && x%28<24 &&
            ((pos.y>=163 && pos.y<171) || (pos.y>=223 && pos.y<231));
        if (live.a < 1) art.rgb = min(art.a,art.rgb * InkBrightness(cell,false));
        if (key && live.a > 0) live.rgb = min(live.a,live.rgb * InkBrightness(cell,true));
    }
    return live + art*(1-live.a);
}
";

    private IntPtr psCockpit;
    private readonly GpuTexture structureTex = new GpuTexture();
    private Bitmap structureSource;
    internal bool HasCockpitShader { get { return psCockpit != IntPtr.Zero; } }

    private void CreateCockpitShader(CreatePsFn createPs)
    {
        IntPtr blob = IntPtr.Zero;
        try
        {
            string code = PresentShaderSource + CsLightingParams.Replace("register(b0)", "register(b1)") + CockpitShader;
            blob = CompileShader(code, "Cockpit.hlsl", "PSCockpit", "ps_5_0");
            CheckHr(createPs(device, GetVtbl<GetBufferPointerFn>(blob, 3)(blob),
                GetVtbl<GetBufferSizeFn>(blob, 4)(blob), IntPtr.Zero, out psCockpit), "CreatePixelShader(Cockpit)");
        }
        catch (InvalidOperationException ex)
        {
            System.Diagnostics.Trace.WriteLine(ex.Message);
            SafeRelease(ref psCockpit);
        }
        finally { SafeRelease(ref blob); }
    }

    internal void DrawInterior(Bitmap art, Bitmap panel, Rectangle dst, Rectangle clip,
        CockpitOffset shift, bool lighting)
    {
        Rectangle visible = Rectangle.Intersect(dst,clip);
        if (visible.Width <= 0 || visible.Height <= 0) return;
        if (structureSource != art)
        {
            UploadBitmap(structureTex, art);
            structureSource = art;
        }
        if (panel != null) UploadBitmap(cockpitTex, panel);
        IntPtr none = IntPtr.Zero, cb = terrainCb, sampler = samplerLinearWrap;
        IntPtr live = panel == null ? none : cockpitTex.Srv;
        IntPtr light = sunMapTex.Srv;
        ctxPsSetCb(context, 1, 1, ref cb);
        ctxPsSetSampler(context, 1, 1, ref sampler);
        ctxPsSetSrv(context, 2, 1, ref live);
        ctxPsSetSrv(context, 3, 1, ref light);
        DrawQuad(structureTex, visible, psCockpit, samplerLinear, true,
            (visible.Left-dst.Left)/(float)dst.Width, (visible.Top-dst.Top)/(float)dst.Height,
            (visible.Right-dst.Left)/(float)dst.Width, (visible.Bottom-dst.Top)/(float)dst.Height,
            dst.Width, dst.Height, shift, (lighting ? 1 : 0) + (panel != null ? 2 : 0));
        ctxPsSetSrv(context, 2, 1, ref none);
        ctxPsSetSrv(context, 3, 1, ref none);
    }
}
