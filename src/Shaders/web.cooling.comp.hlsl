// Two passes over matter only. Reuse FFT storage between kicks for 64^3
// cells, each holding three signed fixed-point sums and a population count.
RWStructuredBuffer<uint> field : register(u0, space1);
RWByteAddressBuffer particles : register(u1, space1);
RWByteAddressBuffer velocities : register(u2, space1);
cbuffer Uniforms : register(b0, space2) {
    uint count, applyLoss;
    float box, strength;
    uint firstParticle, batchCount;
    uint stride, densityStart;
    float4 center;
    float4 offset; // xyz in bucket widths, w = optional density normalization
};

// With millions of particles in one cell a signed 32-bit sum can overflow.
// Account for sign extension and unsigned carry in the high word. The next
// pass reads only completed sums, so this needs no native 64-bit atomics.
void addVelocity(uint at, int value) {
    uint prior;
    InterlockedAdd(field[at], asuint(value), prior);
    int high = (value < 0 ? -1 : 0) + (prior + asuint(value) < prior ? 1 : 0);
    if (high != 0) InterlockedAdd(field[at+4], asuint(high));
}
float sumVelocity(uint at) {
    uint low = field[at];
    int high = asint(field[at+4]) + int(low >> 31);
    return float(asint(low)) + 4294967296.0 * high;
}

[numthreads(128,1,1)]
void main(uint2 id:SV_DispatchThreadID) {
    uint i = id.x + id.y * (32768*128);
    if (i >= batchCount) return;
    float3 d = asfloat(particles.Load3(i*stride)) - center.xyz;
    d = (d - box*round(d/box)) * (128.0/box);
    if (dot(d,d) > 100) return;
    // Half a reference cell per bucket. Shift every substep to avoid
    // persistent boundaries. The selected sphere fits within this grid.
    uint3 c = uint3(floor(d*2 + 32 + offset.xyz));
    uint b = 8*(c.x + 64*(c.y + 64*c.z));
    float3 v = asfloat(velocities.Load3(i*stride));
    if (applyLoss == 0) {
        int3 u = int3(round(v*32));
        addVelocity(b, u.x);
        addVelocity(b+1, u.y);
        addVelocity(b+2, u.z);
        InterlockedAdd(field[b+3], 1);
    } else {
        uint n = field[b+3];
        if (n <= 1) return;
        float3 mean = float3(sumVelocity(b),sumVelocity(b+1),sumVelocity(b+2))/(32.0*float(n));
        float weight = strength;
        if (offset.w > 0) weight *= 1-smoothstep(1024.0,8192.0,n*offset.w);
        velocities.Store3(i*stride,asuint(lerp(v,mean,weight)));
    }
}
