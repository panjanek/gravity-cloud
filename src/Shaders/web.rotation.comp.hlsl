// Reuse the FFT buffer between solves. The first 1025 words hold radial
// counts, then bulk velocity and net kick. Each group writes one partial
// above word 2048, in global order across all buffers (31,252,048 words at 1B).
RWStructuredBuffer<uint> field : register(u0, space1);
RWByteAddressBuffer particles : register(u1, space1);
RWByteAddressBuffer velocities : register(u2, space1);
cbuffer Uniforms : register(b0, space2) {
    uint count, phase;
    float box, strength;
    uint firstParticle, batchCount;
    uint stride, densityStart;
    float4 center; // xyz in cells, w = radius
    float4 pole;   // xyz unit axis, w = signed speed multiplier
    float4 law;    // gravity, softening, previous and next ramp values
};

groupshared float4 partial[128];
float4 load4(uint at) {
    return asfloat(uint4(field[at],field[at+1],field[at+2],field[at+3]));
}
void store4(uint at, float4 value) {
    field[at]=asuint(value.x);
    field[at+1]=asuint(value.y);
    field[at+2]=asuint(value.z);
    field[at+3]=asuint(value.w);
}
void reduce(uint lane, float4 value) {
    partial[lane]=value;
    GroupMemoryBarrierWithGroupSync();
    [unroll] for (uint stride=64; stride>0; stride>>=1) {
        if (lane<stride) partial[lane]+=partial[lane+stride];
        GroupMemoryBarrierWithGroupSync();
    }
}

[numthreads(128,1,1)]
void main(uint2 id:SV_DispatchThreadID, uint lane:SV_GroupIndex) {
    uint i=id.x+id.y*(32768*128);
    if (phase==5) {
        // Move only newly born tracers from the seed center to today's core.
        i+=uint(pole.x);
        if (i<count) {
            float3 x=asfloat(particles.Load3(i*stride))+center.xyz;
            particles.Store3(i*stride,asuint(frac(x/box)*box));
        }
        return;
    }
    float4 sum=0;
    if (phase==1 || phase==3) {
        // A fixed reduction order keeps replay independent of work scheduling.
        for (uint j=lane; j<(count+127)/128; j+=128) sum+=load4(2048+4*j);
        reduce(lane,sum);
        if (lane==0) {
            float4 total=partial[0];
            float3 mean=total.w>0 ? total.xyz/total.w : 0;
            store4(phase==1 ? 1028 : 1032, float4(mean,0));
            if (phase==1) {
                uint enclosed=0;
                for (uint bin=0; bin<=1024; bin++) {
                    enclosed+=field[bin];
                    field[bin]=enclosed;
                }
            }
        }
        return;
    }
    if (i<batchCount) {
        float3 d=asfloat(particles.Load3(i*stride))-center.xyz;
        d-=box*round(d/box);
        float r=length(d);
        if (phase==0) {
            if (r<=center.w) InterlockedAdd(field[uint(1024*r/center.w)],1);
            if (r<=0.75*(box/128)) sum=float4(asfloat(velocities.Load3(i*stride)),1);
        } else if (r<center.w) {
            // Compose incremental blends to give the original total strength
            // for a stationary target, including the radial taper.
            float full=strength*smoothstep(0,1,2*(1-r/center.w));
            float w=full*(law.w-law.z)/(1-full*law.z);
            float3 v=asfloat(velocities.Load3(i*stride));
            if (phase==2) {
                float v2=r*r+law.y*law.y;
                float omega=sqrt(law.x*field[uint(1024*r/center.w)]/(v2*sqrt(v2)));
                float3 target=load4(1028).xyz+pole.w*omega*cross(pole.xyz,d)
                    -0.28*omega*dot(pole.xyz,d)*pole.xyz;
                float3 delta=w*(target-v);
                velocities.Store3(i*stride,asuint(v+delta));
                sum=float4(delta,w);
            } else {
                // Remove the translational impulse before the next drift.
                velocities.Store3(i*stride,asuint(v-w*load4(1032).xyz));
            }
        }
    }
    if (phase!=4) {
        reduce(lane,sum);
        if (lane==0 && i<batchCount) store4(2048+4*((firstParticle+i)/128),partial[0]);
    }
}
