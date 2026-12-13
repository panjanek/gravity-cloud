// Preorder tree and target indices use the same spatial ordering as the CPU walk.
struct Node { float4 centerAndSide2; uint start, end, next, pad; };
StructuredBuffer<Node> nodes : register(t0, space0);
StructuredBuffer<float4> positions : register(t1, space0);
RWStructuredBuffer<float4> results : register(u0, space1);
cbuffer Config : register(b0, space2) { uint n, used; float theta2, eps2; };

float4 force(float3 d, float mass) {
    float inv = rsqrt(dot(d, d) + eps2);
    return float4(d * (inv * inv), -1) * (mass * inv);
}

[numthreads(128, 1, 1)]
void main(uint i : SV_DispatchThreadID) {
    if (i >= n) return;
    float3 x = positions[i].xyz;
#ifndef WAVE_WALK
    // Conservative fallback where subgroup voting is unavailable. Each set of
    // adjacent targets shares its bounding box. The last set may be incomplete.
    uint start = (i / 16) * 16;
    float3 lo = positions[start].xyz, hi = lo;
    [unroll] for (uint z=1; z<16; ++z) {
        float3 p = positions[min(start+z,n-1)].xyz;
        lo = min(lo, p); hi = max(hi, p);
    }
#endif
    float4 sum = 0;
    uint cursor = 0;
    uint k = 0;
    [loop] while (k <= used) {
        Node node = nodes[k];
        // Only internal nodes are uploaded. Visit the direct range before
        // this node in groups of four, with a scalar tail and no self-force.
        uint j = cursor;
        [loop] for (; j + 3 < node.start; j += 4) {
            [unroll] for (uint t=0; t<4; t++) {
                sum += force(positions[j + t].xyz - x, j + t != i ? 1 : 0);
            }
        }
        [loop] for (; j < node.start; ++j) sum += force(positions[j].xyz - x, j != i ? 1 : 0);
        float3 delta = node.centerAndSide2.xyz - x;
#ifdef WAVE_WALK
        // Accept an aggregate only if every active target could accept it
        // independently. Taking the union of opened subtrees preserves theta.
        bool openNode = WaveActiveAnyTrue((node.start <= i && i < node.end) ||
            node.centerAndSide2.w >= theta2 * dot(delta, delta));
#else
        float3 gap = max(0, max(lo - node.centerAndSide2.xyz, node.centerAndSide2.xyz - hi));
        bool openNode = (node.start < start + 16 && start < node.end) || node.centerAndSide2.w >= theta2 * dot(gap, gap);
#endif
        if (!openNode) sum += force(delta, node.end - node.start);
        cursor = openNode ? node.start : node.end;
        k = openNode ? k + 1 : node.next;
    }
    results[i] = sum / n;
}
