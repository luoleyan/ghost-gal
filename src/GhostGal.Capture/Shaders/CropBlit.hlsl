Texture2D SourceTex : register(t0);
SamplerState LinearClamp : register(s0);

cbuffer CropParams : register(b0)
{
    float4 CropRect;      // (x, y, width, height) in [0..1]
    float4 QuadRect;      // (offsetX, offsetY, scaleX, scaleY) in [0..1]
    float4 FilterParams;  // x = Desaturation [0..1], y = Dimming [0..0.75], z = PrivacyBlur [0..1], w = TexelScaleY
    float4 SourceMetrics; // x = 1/srcW, y = 1/srcH, zw = reserved
};

struct VSOut
{
    float4 Pos : SV_Position;
    float2 UV  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.Pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    o.UV = uv;
    return o;
}

float4 PSMain(VSOut input) : SV_Target
{
    float2 local = (input.UV - QuadRect.xy) / max(QuadRect.zw, float2(1e-5, 1e-5));
    if (local.x < 0.0 || local.x > 1.0 || local.y < 0.0 || local.y > 1.0)
    {
        return float4(0.06, 0.07, 0.09, 1.0);
    }

    float2 sampleUv = CropRect.xy + local * CropRect.zw;
    float3 rgb;
    float blur = saturate(FilterParams.z);
    if (blur > 0.001)
    {
        float2 minUv = CropRect.xy;
        float2 maxUv = CropRect.xy + CropRect.zw;
        // Aspect-compensated 9-tap Gaussian privacy blur so blur kernel stays circular on 16:9 / ultrawide sources.
        float2 invSize = max(SourceMetrics.xy, float2(1e-5, 1e-5));
        float2 radiusPx = max(invSize * 7.5, float2(0.0032, 0.0032));
        float2 dx = float2(blur * radiusPx.x, 0.0);
        float2 dy = float2(0.0, blur * radiusPx.y);

        rgb  = SourceTex.Sample(LinearClamp, sampleUv).rgb * 0.25;
        rgb += SourceTex.Sample(LinearClamp, clamp(sampleUv + dx, minUv, maxUv)).rgb * 0.125;
        rgb += SourceTex.Sample(LinearClamp, clamp(sampleUv - dx, minUv, maxUv)).rgb * 0.125;
        rgb += SourceTex.Sample(LinearClamp, clamp(sampleUv + dy, minUv, maxUv)).rgb * 0.125;
        rgb += SourceTex.Sample(LinearClamp, clamp(sampleUv - dy, minUv, maxUv)).rgb * 0.125;
        rgb += SourceTex.Sample(LinearClamp, clamp(sampleUv + dx + dy, minUv, maxUv)).rgb * 0.0625;
        rgb += SourceTex.Sample(LinearClamp, clamp(sampleUv + dx - dy, minUv, maxUv)).rgb * 0.0625;
        rgb += SourceTex.Sample(LinearClamp, clamp(sampleUv - dx + dy, minUv, maxUv)).rgb * 0.0625;
        rgb += SourceTex.Sample(LinearClamp, clamp(sampleUv - dx - dy, minUv, maxUv)).rgb * 0.0625;
    }
    else
    {
        rgb = SourceTex.Sample(LinearClamp, sampleUv).rgb;
    }

    float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
    float3 finalRgb = lerp(rgb, float3(luma, luma, luma), saturate(FilterParams.x));
    float brightness = 1.0 - clamp(FilterParams.y, 0.0, 0.75);
    return float4(finalRgb * brightness, 1.0);
}
