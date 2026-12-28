cbuffer CropParams : register(b0)
{
    float4 CropRect; // (u0, v0, uWidth, vHeight) in [0..1]
    float4 QuadRect; // (normOffsetX, normOffsetY, normWidth, normHeight) in [0..1]
};

Texture2D SourceTex : register(t0);
SamplerState LinearSampler : register(s0);

struct VSOut
{
    float4 Pos : SV_Position;
    float2 UV  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.Pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    o.UV = uv;
    return o;
}

float4 PSMain(VSOut i) : SV_Target
{
    float2 rel = (i.UV - QuadRect.xy) / max(QuadRect.zw, float2(1e-5, 1e-5));
    if (rel.x < 0.0 || rel.x > 1.0 || rel.y < 0.0 || rel.y > 1.0)
    {
        return float4(0.05, 0.06, 0.09, 1.0);
    }

    float2 sampleUv = CropRect.xy + rel * CropRect.zw;
    float4 col = SourceTex.Sample(LinearSampler, sampleUv);
    return float4(col.rgb, 1.0);
}
