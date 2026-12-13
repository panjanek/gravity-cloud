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
    float4 sum = 0;
    uint k = 0;
    [loop] while (k < used) {
        Node node = nodes[k];
        float3 delta = node.centerAndSide2.xyz - x;
        if (node.next == k + 1) {
            [loop] for (uint j = node.start; j < node.end; ++j) {
                if (i != j) sum += force(positions[j].xyz - x, 1);
            }
            k++;
        } else if ((node.start <= i && i < node.end) || node.centerAndSide2.w >= theta2 * dot(delta, delta)) {
            // Always open the target's ancestors to exclude self-gravity.
            k++;
        } else {
            sum += force(delta, node.end - node.start);
            k = node.next;
        }
    }
    results[i] = sum / n;
}
