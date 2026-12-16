// Mesh spacing = 1. Periodic matter-only universe, time = log(a).
// RW buffers retained on the GPU between compute passes.
#ifdef REDUCED
#define M REDUCED
#define LOGM REDUCED_LOG
#elif defined(FINE_MESH)
#define M 256
#define LOGM 8
#else
#define M 128
#define LOGM 7
#endif
#ifndef shade
// Explicit byte strides keep XYZ tightly packed on every backend. Tracer
// disks and smaller presets retain their fourth float for luminosity/density.
RWByteAddressBuffer particles : register(u1, space1);
RWByteAddressBuffer velocities : register(u2, space1);
RWStructuredBuffer<uint> field : register(u0, space1);
#else
StructuredBuffer<uint> field : register(t0, space0);
#endif
cbuffer Uniforms : register(b0, space2) {
    uint count, axis;
    float dt, decay;
    // count is global. Particle indices are local to the bound buffer pair.
    uint firstParticle, batchCount;
    uint stride, densityStart;
#if defined(project) || defined(shade)
    float4 center; // xyz in box units, w = sphere radius or half slice thickness
    float4 right;  // xy basis scaled to pixels per unit
    float4 down;
    float4 normal; // fixed or camera-aligned plane, w = signed offset from pivot
    float4 extent; // half bounds, w < 0 for sphere, 0 for follow, > 0 for fixed disk
    uint width, height;
    float densityScale, exposure;
    float4 shell; // radius, 2 / thickness, filament emphasis, peak weight (zero outside Shell)
#ifdef project
    float4 layer; // xyz from projection pivot to visibility center, w = histogram gain
#else
    float4 sampling; // x = transition to disk filter, y = radius, z = highlight roll-off, w = tracers visible
#endif
    float4 style; // WebPalette, sharpness, glow, previous-frame weight
    float4 forward; // viewing direction, w = inverse spin radius in mesh cells
#ifdef project
    float4 spin; // halo center in mesh cells and velocity tint suppression
#endif
#else
    float4 meshOffset; // xyz in cells, w = +1 for gravity or -1 for glass
#endif
};
// Preserve the original scales through 128M. At 256M use the full ten
// fractional bits for both CIC and projected light, including faint tints.
bool wideSums() { return count > 128000000; }
uint massUnits() {
    if (wideSums()) return 1024;
    if (count > 64000000) return 32;
    if (count > 32000000) return 64;
    if (count > 16000000) return 128;
    if (count > 8000000) return 256;
    return count >= 4194304 ? 512 : 1024;
}
// Each low-word addition returns its unique predecessor. Only a wrap
// needs another atomic, and readers run in a separate pass after all carries.
#ifndef shade
void addSum(uint at, uint amount) {
    if (!wideSums()) {
        InterlockedAdd(field[at],amount);
        return;
    }
    uint prior;
    InterlockedAdd(field[at],amount,prior);
    if (prior + amount < prior) InterlockedAdd(field[at+1],1);
}
#endif
float readSum(uint at) {
    float value = float(field[at]);
    if (wideSums()) value += 4294967296.0 * float(field[at+1]);
    return value;
}
uint particleIndex(uint2 id) { return id.x + id.y * (32768 * 128); }
#if defined(project) || defined(shade)
// Interleaved low/high pairs when wide. The optional disk starts at the
// plane supplied in axis and uses its own (small) tracer count.
uint lightIndex(uint index) { return wideSums() ? 2*index : index; }
// Keep one particle's contribution within the existing fixed-point budget
// even at the peak of a thin shell. Restore the units before filtering.
float histogramDivisor() { return max(1.0, 1.9*(shell.w+0.13)); }
#endif
#ifndef shade
#define S (M*M*M)
uint gridCell(uint3 p, uint size) {
    p &= size-1;
    return p.x + size*(p.y + size*p.z);
}
uint cell(uint3 p) { return gridCell(p,M); }
uint3 corner(uint i) { return uint3(i, i>>1, i>>2) & 1; }
float weight(uint3 b, float3 t) {
    float3 w = lerp(1-t, t, float3(b));
    return w.x*w.y*w.z;
}
float densityAt(float3 x, uint size, float side, uint start) {
    uint3 base=(uint3)floor(x);
    float3 t=frac(x);
    float mass=0;
    [unroll] for(uint j=0;j<8;j++){
        uint3 b=corner(j);
        uint at=gridCell(base+b,size);
        float sampleMass=stride==12 ? asfloat(field[start+at]) : readSum(2*at);
        mass+=weight(b,t)*sampleMass;
    }
    return mass*(side*side*side/(float(count)*massUnits()));
}
#endif
#if !defined(project) && !defined(shade)
[numthreads(256,1,1)]
void clearGrid(uint2 id : SV_DispatchThreadID) {
    // Large grids use multiple rows of 32768 groups (see WebMesh.Dispatch).
    field[id.x + id.y * (32768 * 256)] = 0;
}
// A small, spatially distributed sample for the CPU halo tracker. This
// reuses the temporary mesh storage between solves.
[numthreads(128,1,1)]
void gather(uint i:SV_DispatchThreadID) {
    uint j=i*axis;
    // Preserve the global sampling stride across buffer boundaries.
    if(j<firstParticle || j-firstParticle>=batchCount)return;
    uint3 p=particles.Load3((j-firstParticle)*stride);
    field[4*i]=p.x;
    field[4*i+1]=p.y;
    field[4*i+2]=p.z;
    field[4*i+3]=asuint(1.0);
}
[numthreads(128,1,1)]
void deposit(uint2 id : SV_DispatchThreadID) {
    uint i = particleIndex(id);
    if(i>=batchCount) return;
    float3 pos=asfloat(particles.Load3(i*stride));
    float3 x=pos+meshOffset.xyz;
#ifdef LOCAL
    // Both patches use the same parent-space window. Dt holds the local
    // scale, Decay the parent period and meshOffset.w the signed kick.
    float3 d=pos-meshOffset.xyz;
    d-=decay*round(d/decay);
    float mask=1-smoothstep(9.0,13.8,length(d));
    if(mask==0) return;
    x=pos*dt;
#endif
    uint3 base=(uint3)floor(x);
    float3 t=frac(x);
    [unroll] for(uint j=0;j<8;j++){
        uint3 b=corner(j);
        uint mass=uint(round(massUnits()*weight(b,t)));
#ifdef LOCAL
        mass=uint(round(massUnits()*weight(b,t)*mask));
#endif
        // The second word is free until the first forward FFT.
        addSum(2*cell(base+b),mass);
    }
}
// Cache the deposited mass before the FFT overwrites it. With 12-byte
// vectors the dispatch is per cell, once across all particle batches.
[numthreads(128,1,1)]
void sampleDensity(uint2 id : SV_DispatchThreadID) {
    uint i = particleIndex(id);
    if (stride==12) {
        if (i<S) field[densityStart+i]=asuint(readSum(2*i));
        return;
    }
    if(i>=batchCount) return;
    float3 x=asfloat(particles.Load3(i*stride));
#ifdef LOCAL
    // Keep parent density for the surrounding shell and the color channels.
    // Never sample a periodic copy of the small refinement patch.
    float3 d=x-meshOffset.xyz;
    d-=decay*round(d/decay);
    if (dot(d,d)>=14*14) {
        velocities.Store(i*stride+12,0);
        return;
    }
    velocities.Store(i*stride+12,asuint(densityAt(x*dt,M,decay*dt,0)));
#else
    particles.Store(i*stride+12,asuint(densityAt(x,M,M,0)));
#endif
}
groupshared float2 sharedData[M];
// Each X transform packs two real rows into one complex row. Each real
// spectrum is conjugate symmetric, so Y/Z only need columns 0 through M/2.
// Keep the original row stride so the in-place writes cannot overlap.
uint offset(uint row, uint k) {
    if (axis == 0) return 2 * row * M + k;
    uint x = row % (M/2+1), other = row / (M/2+1);
    return axis == 1 ? cell(uint3(x,k,other)) : cell(uint3(x,other,k));
}
float2 readComplex(uint i) {
    return asfloat(uint2(field[2*i],field[2*i+1]));
}
float2 readFFT(uint i, bool inverse) {
    if (axis != 0) return readComplex(i);
    if (!inverse) {
        float2 mass = float2(readSum(2*i), readSum(2*(i+M)));
        return mass * (float(S) / (float(count)*massUnits())) - 1;
    }

    // After inverse Z and Y, restore the negative X frequencies by
    // conjugation. Recombine the two spectra as A + iB.
    uint x = i % M;
    uint j = x > M/2 ? i - x + (M - x) : i;
    float signY = x > M/2 ? -1 : 1;
    float2 a = readComplex(j), b = readComplex(j+M);
    return float2(a.x - signY*b.y, signY*a.y + b.x);
}
void storeComplex(uint i,float2 a,bool solve){
    if(solve){
        // Discrete periodic Poisson operator. The zero mode has no peculiar force.
        uint3 p=uint3(i%M,(i/M)%M,i/(M*M));
        float3 v=sin((3.14159265359/M)*float3(p));
        a=i==0 ? float2(0,0) : a*(-0.25/dot(v,v));
    }
    field[2*i]=asuint(a.x);
    field[2*i+1]=asuint(a.y);
}
void splitRows(uint base, uint k) {
    // A(k) = [Z(k) + conj(Z(-k))]/2, B(k) = [Z(k) - conj(Z(-k))]/(2i).
    float2 z = sharedData[k], mirror = sharedData[(M-k) % M];
    storeComplex(base+k,   0.5 * float2(z.x+mirror.x, z.y-mirror.y), false);
    storeComplex(base+k+M, 0.5 * float2(z.y+mirror.y, mirror.x-z.x), false);
}
void storeRows(uint i, float2 pair) {
    field[2*i] = asuint(pair.x / M);
    field[2*(i+M)] = asuint(pair.y / M);
}
void transform(uint row,uint t,bool inv){
    uint a=offset(row,t), b=offset(row,t+M/2);
    uint k=reversebits(t) >> (32-LOGM);
    sharedData[k]=readFFT(a,inv);
    sharedData[k+1]=readFFT(b,inv);
    GroupMemoryBarrierWithGroupSync();
    [unroll] for(uint halfLen=1;halfLen<M;halfLen*=2){
        uint r=t % halfLen;
        uint index=t*2-r;
        float angle=(inv ? 3.14159265359 : -3.14159265359)*r/halfLen;
        float sn,cs;
        sincos(angle,sn,cs);
        float2 x=sharedData[index], y=sharedData[index+halfLen];
        float2 z=float2(cs*y.x-sn*y.y,sn*y.x+cs*y.y);
        sharedData[index]=x+z;
        sharedData[index+halfLen]=x-z;
        GroupMemoryBarrierWithGroupSync();
    }
    if (axis == 0) {
        if (inv) {
            storeRows(a, sharedData[t]);
            storeRows(b, sharedData[t+M/2]);
        } else {
            splitRows(2*row*M, t);
            if (t == 0) splitRows(2*row*M, M/2);
        }
        return;
    }
    float sc=inv ? (1.0/M) : 1;
    storeComplex(a,sharedData[t]*sc,!inv && axis==2);
    storeComplex(b,sharedData[t+M/2]*sc,!inv && axis==2);
}
[numthreads(M/2,1,1)]
void forwardFFT(uint row:SV_GroupID,uint t:SV_GroupIndex) {transform(row,t,false);}
[numthreads(M/2,1,1)]
void inverseFFT(uint row:SV_GroupID,uint t:SV_GroupIndex) {transform(row,t,true);}
float phi(uint3 p){ return asfloat(field[2*cell(p)]); }
[numthreads(128,1,1)]
void gradient(uint2 id:SV_DispatchThreadID){
    uint i = id.x + id.y * (32768 * 128);
    if(i>=S)return;
    uint3 p=uint3(i%M,(i/M)%M,i/(M*M));
    uint3 dx=uint3(1,0,0),dy=dx.zxy,dz=dx.yzx;
    // -3/2 grad of the inverse Laplacian of density contrast.
    float3 g=0.75*float3(phi(p-dx)-phi(p+dx),phi(p-dy)-phi(p+dy),phi(p-dz)-phi(p+dz));
    field[2*S+i]=asuint(g.x);
    field[3*S+i]=asuint(g.y);
    field[4*S+i]=asuint(g.z);
}
[numthreads(128,1,1)]
void advance(uint2 id:SV_DispatchThreadID){
    uint i = particleIndex(id);
    // axis is zero for matter, or the active prefix for a tracer disk.
    if(i>=batchCount || (axis!=0 && i>=axis))return;
    uint address=i*stride;
    float3 x=asfloat(particles.Load3(address));
#ifdef LOCAL
    float3 d=x-meshOffset.xyz;
    d-=decay*round(d/decay);
    float mask=1-smoothstep(9.0,13.8,length(d));
    if(mask==0)return;
    uint3 base=(uint3)floor(x*dt);
    float3 t=frac(x*dt), g=0;
#else
    uint3 base=(uint3)floor(x+meshOffset.xyz);
    float3 t=frac(x+meshOffset.xyz), g=0;
#endif
    [unroll] for(uint j=0;j<8;j++){
        uint3 b=corner(j);
        uint a=cell(base+b);
        g+=weight(b,t)*asfloat(uint3(field[2*S+a],field[3*S+a],field[4*S+a]));
    }
#ifdef LOCAL
    float3 v=asfloat(velocities.Load3(address))+mask*meshOffset.w*g;
#else
    // Glass relaxation reverses the force before the displacement field is applied.
    float3 v=asfloat(velocities.Load3(address))*decay+meshOffset.w*2*(1-decay)*g;
    x+=dt*v;
    x-=floor(x/M)*M;
    // A sub-ulp negative crossing can round to exactly M on wrap.
    x-=step(M,x)*M;
    particles.Store3(address,asuint(x));
#endif
    velocities.Store3(address,asuint(v));
    if (stride==16) velocities.Store(address+12,0);
}

#elif defined(project)
// Project all periodic copies in the view volume. The axis-aligned bounds
// avoid testing 27 copies per particle and keep the slice seamless on orbit.
[numthreads(128,1,1)]
void project(uint2 id : SV_DispatchThreadID) {
    uint i = particleIndex(id);
    if (i >= batchCount || (axis != 0 && i >= uint(decay))) return;
    uint address=i*stride;
    float3 position=asfloat(particles.Load3(address));
    float rho=0;
    if (stride==16) rho=asfloat(particles.Load(address+12));
    else if (shell.w>0 || style.x>0) rho=densityAt(position,M,M,densityStart);
    float glow = 1;
    if (shell.w > 0) {
        // Favor moderately overdense material and retain some light from knots.
        float filament = 1.9*smoothstep(0.85,5.0,rho)*(0.18+0.82/(1+rho/24));
        glow = lerp(1,filament,shell.z)/histogramDivisor();
        if (right.w > 0 && shell.x == 0) {
            // Only the close layer uses the fine mesh. Retain faint streams
            // while giving compact concentrations more of the light budget.
            float fine=0;
            if (stride==16) fine=asfloat(velocities.Load(address+12));
            else {
                float3 d=position-spin.xyz;
                d-=M*round(d/M);
                if (dot(d,d)<14*14) fine=densityAt(position*4,128,M*4,densityStart+S);
            }
            float compact = .025 + .91*sqrt(fine/(fine+4100));
            glow = lerp(glow, .12*glow + compact/histogramDivisor(), right.w);
        }
    }
#ifdef OFFLINE
    // At step k the stored staggered velocity is the one used for the last
    // drift. Undo a fraction of that drift before enumerating periodic images.
    float3 xk = position;
    if (dt != 0) xk -= dt * asfloat(velocities.Load3(address));
    float3 pos = xk / M - center.xyz;
#else
    float3 pos = position / M - center.xyz;
#endif
    int3 lo = (int3)ceil(-extent.xyz - pos);
    int3 hi = (int3)floor(extent.xyz - pos);
    for (int z = lo.z; z <= hi.z; z++)
    for (int y = lo.y; y <= hi.y; y++)
    for (int x = lo.x; x <= hi.x; x++) {
        float3 delta = pos + float3(x,y,z);
        float depth = extent.w < 0 ? length(delta) : abs(dot(delta, normal.xyz));
        if (depth >= center.w) continue;
        float weightZ = 1 - smoothstep(0.7 * center.w, center.w, depth);
        if (shell.w > 0 && shell.x == 0) {
            // At the tracked halo, brightness falls off monotonically with
            // distance to the core and is independent of the viewing angle.
            float d = depth*shell.y;
            weightZ *= glow*exp2(-d*d);
        } else if (shell.w > 0) {
            float d = (depth-shell.x)*shell.y;
            float band = exp2(-d*d)*(1-smoothstep(shell.x+0.7*(center.w-shell.x),center.w,depth));
            // Reduce limb brightening where the ray grazes the shell.
            float facing = abs(dot(delta,normal.xyz))/max(0.001,depth);
            weightZ = glow*(0.13*weightZ + shell.w*band*lerp(0.25,1,facing));
        }
        if (extent.w > 0) {
            float radius2 = dot(delta, delta) - depth * depth;
            float inner2 = extent.w * extent.w;
            if (radius2 >= 1.5625 * inner2) continue;
            weightZ *= 1 - smoothstep(inner2, 1.5625 * inner2, radius2);
            delta += normal.w * normal.xyz;
        }
        delta += layer.xyz;
        weightZ *= layer.w;
        if (axis != 0) weightZ *= rho;
        float2 xy = float2(dot(delta, right.xyz), dot(delta, down.xyz))
                  + 0.5 * float2(width, height) - 0.5;
        if (any(xy <= -1) || any(xy >= float2(width, height))) continue;
        int2 base = (int2)floor(xy);
        float2 f = frac(xy);
        [unroll] for (uint j = 0; j < 4; j++) {
            int2 c = int2(j & 1, j >> 1);
            uint2 p = (uint2)(base + c);
            if (p.x < width && p.y < height) {
                float2 w = lerp(1-f, f, c);
                // Reassociation before the integer conversion can shift a bin
                // by one between the first draw and a later replay on D3D12.
                precise float contribution = massUnits()*w.x*w.y*weightZ;
                uint amount = uint(round(contribution));
                if (amount == 0) continue;
                uint at = p.x + width*(p.y + axis*height);
                addSum(lightIndex(at), amount);
                if (style.x > 0 && axis == 0) {
                    // Store bounded light-weighted velocity and log density.
                    float speed = dot(asfloat(velocities.Load3(address)), forward.xyz);
                    float shift = speed/(abs(speed)+6.0);
                    if (spin.w > 0) {
                        float3 d = position - spin.xyz;
                        d -= M * round(d / M);
                        shift *= 1 - spin.w * (1-smoothstep(.8,1.1,length(d)*forward.w));
                    }
                    float logDensity = log2(1+max(0,rho));
                    addSum(lightIndex(at+width*height), uint(round(amount*(.5+.5*shift))));
                    addSum(lightIndex(at+2*width*height), uint(round(amount*saturate(logDensity/12))));
                }
            }
        }
    }
}
#else
RWTexture2D<float4> screen : register(u0, space1);
RWStructuredBuffer<uint> history : register(u1, space1);
void writePixel(uint2 xy, float3 rgb) {
    rgb = saturate(rgb);
    if (style.w != 0) {
        uint at = xy.x + width*xy.y;
        uint3 c = uint3(round(rgb*255));
        if (style.w > 0) {
            uint prev = history[at];
            float3 past = float3(prev & 255,(prev >> 8) & 255,prev >> 16)/255;
            rgb = lerp(rgb,past,style.w);
        }
        history[at] = c.x | (c.y << 8) | (c.z << 16);
    }
    screen[xy] = float4(rgb,1);
}
#ifdef ADAPTIVE
// Separable 3x3 fine layer, 13x13 triangular diffuse layer and its
// 21x21 box-filtered glow. The composed glow has radius 16. Keep all
// intermediates in the workgroup, including the two tint channels.
groupshared float light[48][48];
groupshared float2 tint[28][28];
groupshared float4 diffuseRows[28][16];
groupshared float glowRows[48][16];

float glowWeight(int x) {
    // Convolution of two seven-wide boxes and a 21-wide box.
    static const float weights[17] = {49,49,49,49,49,48,46,43,39,34,28,21,15,10,6,3,1};
    return weights[abs(x)] / 1029.0;
}
float3 ramp(float x, float a, float b, uint lo, uint hi) {
    uint3 shift = uint3(16, 8, 0);
    return lerp(float3((lo >> shift) & 255), float3((hi >> shift) & 255), saturate((x-a)/(b-a))) / 255.0;
}
float3 ice(float x) {
    if (x < .27) return ramp(x,0,.27,0x01040c,0x061536);
    if (x < .8) return ramp(x,.27,.8,0x061536,0x183f84);
    if (x < 1.6) return ramp(x,.8,1.6,0x183f84,0x2a88c3);
    if (x < 2.6) return ramp(x,1.6,2.6,0x2a88c3,0x49cde4);
    if (x < 4.1) return ramp(x,2.6,4.1,0x49cde4,0x8be4ee);
    if (x < 6.2) return ramp(x,4.1,6.2,0x8be4ee,0xc3faf8);
    return ramp(x,6.2,8.8,0xc3faf8,0xfcffff);
}
float3 fire(float x) {
    if (x < .28) return ramp(x,0,.28,0x030312,0x211336);
    if (x < .8) return ramp(x,.28,.8,0x211336,0x5c2f66);
    if (x < 1.6) return ramp(x,.8,1.6,0x5c2f66,0xb05276);
    if (x < 2.6) return ramp(x,1.6,2.6,0xb05276,0xf9825e);
    if (x < 4.1) return ramp(x,2.6,4.1,0xf9825e,0xffb16b);
    if (x < 6.2) return ramp(x,4.1,6.2,0xffb16b,0xffd999);
    return ramp(x,6.2,8.8,0xffd999,0xfff6df);
}
float3 violet(float x) {
    if (x < .3) return ramp(x,0,.3,0x00020a,0x0b1638);
    if (x < .95) return ramp(x,.3,.95,0x0b1638,0x304791);
    if (x < 1.7) return ramp(x,.95,1.7,0x304791,0x6259ac);
    if (x < 2.6) return ramp(x,1.7,2.6,0x6259ac,0xbc75bd);
    if (x < 3.8) return ramp(x,2.6,3.8,0xbc75bd,0xfba193);
    if (x < 5.5) return ramp(x,3.8,5.5,0xfba193,0xffce84);
    if (x < 7.5) return ramp(x,5.5,7.5,0xffce84,0xffe6be);
    return ramp(x,7.5,10,0xffe6be,0xffffff);
}
uint pixel(int2 p) {
    int2 q = clamp(p, 0, int2(width,height)-1);
    return q.x + width*q.y;
}
[numthreads(16,16,1)]
void shade(uint2 group : SV_GroupID, uint2 t : SV_GroupThreadID) {
    int2 origin = int2(group*16);
    uint plane = width*height;
    for (int j=t.y; j<48; j+=16)
        for (int i=t.x; i<48; i+=16)
            light[j][i] = readSum(lightIndex(pixel(origin + int2(i,j) - 16)));
    for (int j=t.y; j<28; j+=16)
        for (int i=t.x; i<28; i+=16) {
            uint at = pixel(origin + int2(i,j) - 6);
            tint[j][i] = float2(readSum(lightIndex(at+plane)),readSum(lightIndex(at+2*plane)));
        }
    GroupMemoryBarrierWithGroupSync();
    for (int row=t.y; row<48; row+=16) {
        float glow = 0;
        [unroll] for (int x=0; x<33; x++)
            glow += glowWeight(x-16)*light[row][t.x+x];
        glowRows[row][t.x] = glow;
    }
    for (int row=t.y; row<28; row+=16) {
        float4 sum = 0;
        [unroll] for (int x=0; x<13; x++) {
            float disk = 0;
            if (sampling.w > 0) disk = field[pixel(origin + int2(t.x+x,row) - 6) + axis*plane];
            sum += (7-abs(x-6))*float4(light[row+10][t.x+x+10], tint[row][t.x+x], disk);
        }
        diffuseRows[row][t.x] = sum/49;
    }
    GroupMemoryBarrierWithGroupSync();
    uint2 xy = group*16 + t;
    if (xy.x >= width || xy.y >= height) return;
    float4 broad = 0;
    [unroll] for (int y=0; y<13; y++) broad += (7-abs(y-6))*diffuseRows[t.y+y][t.x];
    broad /= 49;
    float glow = 0;
    [unroll] for (int y=0; y<33; y++) glow += glowWeight(y-16)*glowRows[t.y+y][t.x];
    float fine = 0;
    [unroll] for (int j=0; j<3; j++)
        [unroll] for (int i=0; i<3; i++) fine += light[t.y+j+15][t.x+i+15];

    float4 layers = float4(light[t.y+16][t.x+16],fine/9,broad.x,glow);
    layers *= densityScale * histogramDivisor() * (1024.0/massUnits());
    if (shell.w > 0) layers = pow(layers,1.24);
    float4 l = log2(1 + exposure*layers);
    float bright = smoothstep(.38,2.1,l.z);
    float diffuse = lerp(l.z,l.y,.53);
    // Midpoint matches the study. At maximum sharpness use direct points.
    float direct = .125+.25*bright;
    direct = style.y <= .5 ? 2*style.y*direct : lerp(direct,1,2*style.y-1);
    float intensity = lerp(diffuse,l.x,direct)*(.84+.18*bright) + .16*style.z*l.w;
    float grain = (max(0,l.x-l.y)-.25)*smoothstep(.65,2.7,l.x)*2*style.y;
    float motion = saturate((broad.y/max(.00001,broad.x)-.5)*3.3+.5);
    float rho = smoothstep(.25,.76,broad.z/max(.00001,broad.x));
    float warm = saturate(.06+.56*rho+(.25+.57*rho)*(motion-.5));
    if (style.x == 2) warm = rho;
    if (style.x == 3) warm = motion;
    float x = intensity*(354.0/384.0);
    // A soft knee above the blue/amber stops preserves the contrast of
    // faint streams. Zero restores the original ramp exactly.
    if (sampling.z > 0 && x > 4.1) {
        float excess = x-4.1;
        x = 4.1 + excess/(1 + sampling.z*excess/4.7);
    }
    float3 rgb = style.x == 4 ? violet(x) : lerp(ice(x),fire(x),warm);
    rgb += float3(.067,.061,.081)*grain + float3(.013,.016,.032)*min(2,l.w)*2*style.z;
    if (sampling.w > 0) {
        // Raw log light can be many times display white. Tone-map the
        // tracer layer on the same scale as the web and screen it over
        // the halo, with zero contribution wherever the disk is empty.
        float3 stars = fire(log2(1+broad.w*normal.w)) - fire(0);
        rgb += max(0,stars)*(1-saturate(rgb));
    }
    writePixel(xy,rgb);
}
#else
// The offline variant keeps the angular smoothing width and sample-count
// threshold close to the 800p reference. The live path retains its small tile.
#ifdef GALAXY
#define HALO 15
#elif defined(OFFLINE)
#define HALO 23
#else
#define HALO 7
#endif
#define TILE (16+2*HALO)
#ifdef GALAXY
groupshared float2 tile[TILE][TILE];
#else
groupshared float tile[TILE][TILE];
#endif
groupshared float2 horizontal[TILE][16];
[numthreads(16,16,1)]
void shade(uint2 group : SV_GroupID, uint2 t : SV_GroupThreadID) {
#ifdef GALAXY
    int radius = clamp(int(sampling.y), 2, HALO+1);
    float2 radii = float2(radius, radius);
#elif defined(OFFLINE)
    int radius = clamp(int(round(height / 100.0)), 2, HALO+1);
    float2 radii = float2(radius, max(1, (radius+1)/2));
#else
    const int radius = 8;
    const float2 radii = float2(8,4);
#endif
#if defined(OFFLINE) && !defined(GALAXY)
    // At 4K the two-channel shader has a smaller shared-memory tile.
    // Narrow the filter continuously before switching to that tile.
    radii.x = lerp(radii.x, sampling.y, sampling.x);
#endif
    int halo = radius - 1;
    for (uint j = t.y; j < 16 + 2*halo; j += 16) {
        for (uint i = t.x; i < 16 + 2*halo; i += 16) {
            int2 p = clamp(int2(group * 16) + int2(i,j) - halo, 0, int2(width,height)-1);
#ifdef GALAXY
            uint at = p.x + width*p.y;
            tile[j][i] = float2(readSum(lightIndex(at)), field[at + axis*width*height]);
#else
            tile[j][i] = readSum(lightIndex(p.x + width*p.y));
#endif
        }
    }
    GroupMemoryBarrierWithGroupSync();
    for (uint row = t.y; row < 16 + 2*halo; row += 16) {
        float2 sum = 0;
#ifndef OFFLINE
        [unroll]
#endif
        for (int x = 0; x <= 2*halo; x++)
            sum += tile[row][t.x + x] * max(0, radii - abs(x-halo));
        horizontal[row][t.x] = sum;
    }
    GroupMemoryBarrierWithGroupSync();
    uint2 xy = group * 16 + t;
    if (xy.x >= width || xy.y >= height) return;
    float2 total = 0;
#ifndef OFFLINE
    [unroll]
#endif
    for (int y = 0; y <= 2*halo; y++)
        total += horizontal[t.y + y][t.x] * max(0, radii - abs(y-halo));
    // Restore the display's reference units before selecting the filter width.
    float2 density = total * (1024.0 / massUnits()) / (radii*radii*radii*radii);
#ifdef GALAXY
    // The disk has its own particle count, light gain and histogram. It
    // contributes no mass to any gravity solve.
    float disk = total.y * normal.w / pow(radii.y,4);
    float web = density.x * histogramDivisor() * densityScale;
    float brightness = log2(1 + exposure * (shell.w > 0 ? pow(web,1.24) : web) + disk);
#else
    if (shell.w > 0) density *= histogramDivisor();
    // Keep fine detail only in overdense regions with enough samples to
    // resolve it. Thin slices and deep zoom otherwise amplify single particles.
    float detail = smoothstep(0.8, 3.0, density.x * densityScale)
                 * smoothstep(20, 180, density.x * (radius*radius/64.0)) * (1-sampling.x);
    float brightness = log2(1 + exposure * densityScale * lerp(density.x, density.y, detail));
    if (shell.w > 0)
        brightness = log2(1 + exposure * pow(densityScale * lerp(density.x, density.y, detail), 1.24));
#endif
    float3 rgb = float3(0.009,0.017,0.043)
        + float3(0.067,0.162,0.315)*min(brightness,2.1)
        + float3(0.207,0.25,0.14)*saturate((brightness-1.6)/1.3)
        + float3(0.67,0.28,-0.23)*smoothstep(2.7,5.4,brightness)
        + float3(0.15,0.16,0.51)*smoothstep(5.3,8.5,brightness);
    writePixel(xy,rgb);
}
#endif
#endif
