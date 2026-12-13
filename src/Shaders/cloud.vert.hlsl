struct Body { float4 position; float4 velocity; };
StructuredBuffer<Body> bodies : register(t0, space0);
cbuffer Camera : register(b0, space1) {
    float4 eye, right, up, forward;
    float4 view; // width, height, focal length in pixels, color mode
};
struct Output {
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float3 light : TEXCOORD1;
};

Output main(uint vertex : SV_VertexID, uint id : SV_InstanceID) {
    Body b = bodies[id];
    float3 offset = b.position.xyz - eye.xyz;
    float depth = dot(offset, forward.xyz);
    float2 plane = float2(dot(offset,right.xyz), dot(offset,up.xyz));
    float2 corner = float2((vertex == 1 || vertex >= 4) ? 1 : -1,
                           (vertex == 2 || vertex == 3 || vertex == 5) ? 1 : -1);
    float seed = b.position.w;
    float hot = seed*seed*seed*seed;
    float zoom = clamp(eye.w / max(0.01, depth), 0.35, 3.0);
    float radius = (5.0 + 5.0 * hot) * pow(zoom, 0.8) * clamp(view.y/850, 0.8, 2.0) * right.w;
    float2 clip = (plane * view.z + corner * radius * depth) * 2.0 / view.xy;
    Output o;
    o.position = float4(clip, depth - 0.005, depth);
    o.uv = corner;
    float speed = length(b.velocity.xyz);
    float3 cool = float3(0.07, 0.46, 1);
    float3 warm = float3(1, 0.38, 0.075);
    float3 color = lerp(cool, float3(0.40, 0.94, 1), seed);
    if (view.w == 1) color = lerp(cool, warm, smoothstep(0.23, 1.27, speed));
    if (view.w == 2) color = lerp(cool, warm, smoothstep(-0.2, 0.2, dot(b.position.xyz,b.velocity.xyz)));
    o.light = color * (0.36 + 1.9 * hot) * pow(zoom, 1.8);
    return o;
}
