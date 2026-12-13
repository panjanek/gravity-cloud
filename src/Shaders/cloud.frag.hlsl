float4 main(float2 uv : TEXCOORD0, float3 light : TEXCOORD1) : SV_Target {
    float r2 = dot(uv, uv);
    float core = 2.8 * exp2(-88 * r2);
    float glow = 0.095 * exp2(-13 * r2) + 0.014 * exp2(-4 * r2);
    return float4(light * (core + glow) * (1 - smoothstep(0.32, 1, r2)), 1);
}
