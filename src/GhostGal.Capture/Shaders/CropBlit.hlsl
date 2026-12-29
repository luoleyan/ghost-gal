Texture2D SourceTex : register(t0);
SamplerState LinearClamp : register(s0);

cbuffer CropParams : register(b0)
{
    float4 CropRect;     // (x, y, width, height) in [0..1]
    float4 QuadRect;     // (offsetX, offsetY, scaleX, scaleY) in [0..1]
    float4 FilterParams; // x = DesaturationAmount in [0..1], yzw reserved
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
    float4 color = SourceTex.Sample(LinearClamp, sampleUv);
    float luma = dot(color.rgb, float3(0.2126, 0.7152, 0.0722));
    float3 finalRgb = lerp(color.rgb, float3(luma, luma, luma), saturate(FilterParams.x));
    return float4(finalRgb, 1.0);
}
