Texture2D<float4> hdr : register(t0, space2);
SamplerState hdrSampler : register(s0, space2);
cbuffer Settings : register(b0, space3) { float4 settings; };

float4 main(float4 position : SV_Position, float2 uv : TEXCOORD0) : SV_Target {
    float2 r = (uv - 0.5) * float2(settings.y, 1);
    float3 sky = float3(0.010,0.017,0.039) + float3(0.013,0.037,0.065) * exp2(-4 * dot(r,r));
    float3 light = hdr.Sample(hdrSampler, uv).rgb * settings.x;
    float3 cloud = pow(light / (1 + light), 0.61);
    float dither = frac(52.982 * frac(dot(position.xy, float2(0.06711056, 0.00583715)))) - 0.5;
    return float4(sky + cloud + dither/255, 1);
}
