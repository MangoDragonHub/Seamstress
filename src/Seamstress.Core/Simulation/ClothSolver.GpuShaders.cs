namespace Seamstress.Core.Simulation;

// Compute shaders for the optional OpenGL solver. The buffers and bindings are described in ClothSolver.Gpu.cs.
public sealed partial class ClothSolver
{
    private const string GpuConstraintShader = """
        #version 430
        layout(local_size_x = 1024) in;

        layout(std430, binding = 0) buffer Pos { vec4 pos[]; };
        layout(std430, binding = 1) buffer Prev { vec4 prev[]; };
        layout(std430, binding = 2) buffer Vel { vec4 vel[]; };
        layout(std430, binding = 3) readonly buffer StaticA { vec4 sa[]; };
        layout(std430, binding = 4) readonly buffer StaticB { vec4 sb[]; };
        layout(std430, binding = 5) readonly buffer Sewing { float sewing[]; };
        layout(std430, binding = 6) readonly buffer Pinch { vec4 pinch[]; };
        layout(std430, binding = 7) readonly buffer DistCon { vec4 conD[]; };
        layout(std430, binding = 8) readonly buffer DistStart { uint startD[]; };
        layout(std430, binding = 9) readonly buffer SeamCon { vec4 conS[]; };
        layout(std430, binding = 10) readonly buffer SeamStart { uint startS[]; };
        layout(std430, binding = 11) readonly buffer HingeCon { vec4 conH[]; };
        layout(std430, binding = 12) readonly buffer HingeStart { uint startH[]; };
        layout(std430, binding = 13) readonly buffer Hands { vec4 hands[]; };

        uniform float uH;
        uniform float uInvH2;
        uniform float uClosing;
        uniform vec3 uGravity;
        uniform int uHandCount;
        uniform int uPinchStride;
        uniform int uColorsD;
        uniform int uColorsS;
        uniform int uColorsH;
        void solveDistance(int colors)
        {
            for (int color = 0; color < colors; color++)
            {
                uint first = startD[color], last = startD[color + 1];
                for (uint k = first + gl_GlobalInvocationID.x; k < last; k += gl_WorkGroupSize.x)
                {
                    vec4 c = conD[k];
                    uint a = uint(c.x), b = uint(c.y);
                    vec3 d = pos[b].xyz - pos[a].xyz;
                    float len = length(d);
                    if (len < 1e-9)
                        continue;
                    float wa = sa[a].x, wb = sa[b].x;
                    float w = wa + wb;
                    if (w == 0.0)
                        continue;
                    float lambda = (len - c.z) / (w + c.w * uInvH2);
                    vec3 correction = d * (lambda / len);
                    pos[a].xyz += correction * wa;
                    pos[b].xyz -= correction * wb;
                }
                memoryBarrier();
                barrier();
            }
        }

        void solveSeam(int colors)
        {
            for (int color = 0; color < colors; color++)
            {
                uint first = startS[color], last = startS[color + 1];
                for (uint k = first + gl_GlobalInvocationID.x; k < last; k += gl_WorkGroupSize.x)
                {
                    vec4 c = conS[k];
                    uint a = uint(c.x), b = uint(c.y);
                    vec3 d = pos[b].xyz - pos[a].xyz;
                    float len = length(d);
                    if (len < 1e-9)
                        continue;
                    float wa = sa[a].x, wb = sa[b].x;
                    float w = wa + wb;
                    if (w == 0.0)
                        continue;
                    float previous = distance(prev[a].xyz, prev[b].xyz);
                    float target = max(0.0, previous - uClosing);
                    if (len <= target)
                        continue;
                    vec3 correction = d * ((len - target) / (len * w));
                    pos[a].xyz += correction * wa;
                    pos[b].xyz -= correction * wb;
                }
                memoryBarrier();
                barrier();
            }
        }

        void solveHinge(int colors)
        {
            for (int color = 0; color < colors; color++)
            {
                uint first = startH[color], last = startH[color + 1];
                for (uint k = first + gl_GlobalInvocationID.x; k < last; k += gl_WorkGroupSize.x)
                {
                    vec4 c = conH[k];
                    uint a = uint(c.x), b = uint(c.y);
                    vec3 d = pos[b].xyz - pos[a].xyz;
                    float len = length(d);
                    if (len < 1e-9 || len > c.z * 1.5)
                        continue;
                    float wa = sa[a].x, wb = sa[b].x;
                    float w = wa + wb;
                    if (w == 0.0)
                        continue;
                    float lambda = (len - c.z) / (w + c.w * uInvH2);
                    vec3 correction = d * (lambda / len);
                    pos[a].xyz += correction * wa;
                    pos[b].xyz -= correction * wb;
                }
                memoryBarrier();
                barrier();
            }
        }

        void main()
        {
            for (uint i = gl_GlobalInvocationID.x; i < pos.length(); i += gl_WorkGroupSize.x)
            {
                if (sa[i].x == 0.0)
                    continue;
                float s = sewing[uint(sb[i].w)];
                vec3 v = (vel[i].xyz + uGravity * ((1.0 - s) * uH)) * max(0.0, 1.0 - (sa[i].w + 6.0 * s) * uH);
                float speedSquared = dot(v, v);
                if (speedSquared > 64.0)
                    v *= 8.0 / sqrt(speedSquared);
                prev[i].xyz = pos[i].xyz;
                pos[i].xyz += v * uH;
                for (int hand = 0; hand < uHandCount; hand++)
                {
                    vec4 p = pinch[hand * uPinchStride + int(i)];
                    if (p.x > 0.0)
                        pos[i].xyz += (hands[hand].xyz + p.yzw - pos[i].xyz) * p.x;
                }
            }
            memoryBarrier();
            barrier();

            solveSeam(uColorsS);
            solveDistance(uColorsD);
            solveHinge(uColorsH);
            solveSeam(uColorsS);
        }
        """;

    private const string GpuVelocityShader = """
        #version 430
        layout(local_size_x = 128) in;

        layout(std430, binding = 0) readonly buffer Pos { vec4 pos[]; };
        layout(std430, binding = 1) readonly buffer Prev { vec4 prev[]; };
        layout(std430, binding = 2) buffer Vel { vec4 vel[]; };
        layout(std430, binding = 3) readonly buffer StaticA { vec4 sa[]; };
        layout(std430, binding = 13) buffer Peak { uint peak[]; };

        uniform float uInvH;
        uniform int uLast;

        void main()
        {
            uint i = gl_GlobalInvocationID.x;
            if (i >= pos.length() || sa[i].x == 0.0)
                return;
            vel[i].xyz = (pos[i].xyz - prev[i].xyz) * uInvH;
            if (uLast != 0)
                atomicMax(peak[0], floatBitsToUint(dot(vel[i].xyz, vel[i].xyz)));
        }
        """;

    private const string GpuContactShader = """
        #version 430
        layout(local_size_x = 128) in;

        layout(std430, binding = 0) buffer Pos { vec4 pos[]; };
        layout(std430, binding = 1) readonly buffer Prev { vec4 prev[]; };
        layout(std430, binding = 3) readonly buffer StaticA { vec4 sa[]; };
        layout(std430, binding = 13) readonly buffer ContactStart { uint contactStart[]; };
        layout(std430, binding = 14) readonly buffer ContactData { vec4 contacts[]; };
        layout(std430, binding = 15) readonly buffer Triangles { uvec4 triangles[]; };

        uniform float uPushScale;

        vec3 closestOnTriangle(vec3 p, vec3 a, vec3 b, vec3 c, out float wa, out float wb, out float wc)
        {
            vec3 ab = b - a;
            vec3 ac = c - a;
            vec3 ap = p - a;
            float d1 = dot(ab, ap), d2 = dot(ac, ap);
            if (d1 <= 0.0 && d2 <= 0.0) { wa = 1.0; wb = 0.0; wc = 0.0; return a; }

            vec3 bp = p - b;
            float d3 = dot(ab, bp), d4 = dot(ac, bp);
            if (d3 >= 0.0 && d4 <= d3) { wa = 0.0; wb = 1.0; wc = 0.0; return b; }

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0.0 && d1 >= 0.0 && d3 <= 0.0)
            {
                float v = d1 / (d1 - d3);
                wa = 1.0 - v; wb = v; wc = 0.0;
                return a + ab * v;
            }

            vec3 cp = p - c;
            float d5 = dot(ab, cp), d6 = dot(ac, cp);
            if (d6 >= 0.0 && d5 <= d6) { wa = 0.0; wb = 0.0; wc = 1.0; return c; }

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0.0 && d2 >= 0.0 && d6 <= 0.0)
            {
                float w = d2 / (d2 - d6);
                wa = 1.0 - w; wb = 0.0; wc = w;
                return a + ac * w;
            }

            float va = d3 * d6 - d5 * d4;
            if (va <= 0.0 && (d4 - d3) >= 0.0 && (d5 - d6) >= 0.0)
            {
                float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                wa = 0.0; wb = 1.0 - w; wc = w;
                return b + (c - b) * w;
            }

            float denom = 1.0 / (va + vb + vc);
            float bv = vb * denom, bw = vc * denom;
            wa = 1.0 - bv - bw; wb = bv; wc = bw;
            return a + ab * bv + ac * bw;
        }

        void main()
        {
            uint p = gl_GlobalInvocationID.x;
            if (p >= pos.length() || sa[p].x == 0.0)
                return;
            uint first = contactStart[p], last = contactStart[p + 1];
            for (uint q = first; q < last; q++)
            {
                vec4 cd = contacts[q];
                uint t = uint(cd.x);
                float side = cd.y;
                float separation = cd.z;
                uvec4 tri = triangles[t];
                vec3 a = pos[tri.x].xyz, b = pos[tri.y].xyz, c = pos[tri.z].xyz;
                vec3 normal = cross(b - a, c - a);
                float area = length(normal);
                if (area < 1e-12)
                    continue;
                normal *= side / area;
                float wa, wb, wc;
                vec3 closest = closestOnTriangle(pos[p].xyz, a, b, c, wa, wb, wc);
                vec3 r = pos[p].xyz - closest;
                float height = dot(r, normal);
                if (length(r - normal * height) > separation)
                    continue;
                float depth = min(separation - height, separation);
                if (depth <= 0.0)
                    continue;
                pos[p].xyz += normal * (depth * uPushScale);

                vec3 slide = (pos[p].xyz - prev[p].xyz)
                    - ((pos[tri.x].xyz - prev[tri.x].xyz) * wa
                     + (pos[tri.y].xyz - prev[tri.y].xyz) * wb
                     + (pos[tri.z].xyz - prev[tri.z].xyz) * wc);
                slide -= normal * dot(slide, normal);
                float sliding = length(slide);
                if (sliding < 1e-9)
                    continue;
                float grip = 0.5 * (sa[p].z + (sa[tri.x].z + sa[tri.y].z + sa[tri.z].z) / 3.0) * depth;
                vec3 cancel = slide * (sliding <= grip ? 1.0 : grip / sliding);
                pos[p].xyz -= cancel * uPushScale;
            }
        }
        """;

    private const string GpuBodyShader = """
        #version 430
        layout(local_size_x = 128) in;

        layout(std430, binding = 0) buffer Pos { vec4 pos[]; };
        layout(std430, binding = 1) readonly buffer Prev { vec4 prev[]; };
        layout(std430, binding = 3) readonly buffer StaticA { vec4 sa[]; };
        layout(std430, binding = 4) readonly buffer StaticB { vec4 sb[]; };

        uniform sampler3D uSdf;
        uniform vec3 uOrigin;
        uniform float uCell;
        uniform ivec3 uDim;
        uniform int uHasSdf;
        uniform int uGround;

        void applyFriction(uint i, vec3 normal, float depth)
        {
            if (sb[i].y > 0.5)
                return;
            vec3 tangent = (pos[i].xyz - prev[i].xyz);
            tangent -= normal * dot(tangent, normal);
            float slide = length(tangent);
            if (slide < 1e-9)
                return;
            float grip = sa[i].z * depth;
            pos[i].xyz -= slide <= grip ? tangent : tangent * (grip / slide);
        }

        void main()
        {
            uint i = gl_GlobalInvocationID.x;
            if (i >= pos.length() || sa[i].x == 0.0)
                return;
            if (uHasSdf != 0)
            {
                vec3 g = (pos[i].xyz - uOrigin) / uCell;
                if (g.x >= 0.0 && g.y >= 0.0 && g.z >= 0.0
                    && g.x < float(uDim.x - 1) && g.y < float(uDim.y - 1) && g.z < float(uDim.z - 1))
                {
                    ivec3 c = ivec3(floor(g));
                    vec3 f = g - vec3(c);
                    int ix = c.x, iy = c.y, iz = c.z;
                    float c000 = texelFetch(uSdf, ivec3(ix, iy, iz), 0).r;
                    float c100 = texelFetch(uSdf, ivec3(ix + 1, iy, iz), 0).r;
                    float c010 = texelFetch(uSdf, ivec3(ix, iy + 1, iz), 0).r;
                    float c110 = texelFetch(uSdf, ivec3(ix + 1, iy + 1, iz), 0).r;
                    float c001 = texelFetch(uSdf, ivec3(ix, iy, iz + 1), 0).r;
                    float c101 = texelFetch(uSdf, ivec3(ix + 1, iy, iz + 1), 0).r;
                    float c011 = texelFetch(uSdf, ivec3(ix, iy + 1, iz + 1), 0).r;
                    float c111 = texelFetch(uSdf, ivec3(ix + 1, iy + 1, iz + 1), 0).r;
                    float x00 = c000 + (c100 - c000) * f.x, x10 = c010 + (c110 - c010) * f.x;
                    float x01 = c001 + (c101 - c001) * f.x, x11 = c011 + (c111 - c011) * f.x;
                    float y0 = x00 + (x10 - x00) * f.y, y1 = x01 + (x11 - x01) * f.y;
                    float value = y0 + (y1 - y0) * f.z;
                    float depth = sa[i].y - value;
                    if (depth > 0.0)
                    {
                        float gx = ((c100 - c000) * (1.0 - f.y) + (c110 - c010) * f.y) * (1.0 - f.z)
                                 + ((c101 - c001) * (1.0 - f.y) + (c111 - c011) * f.y) * f.z;
                        float gy = (x10 - x00) * (1.0 - f.z) + (x11 - x01) * f.z;
                        float gz = y1 - y0;
                        vec3 grad = vec3(gx, gy, gz);
                        float len = length(grad);
                        vec3 normal = len > 1e-9 ? grad / len : vec3(0.0, 1.0, 0.0);
                        pos[i].xyz += normal * depth;
                        applyFriction(i, normal, depth);
                    }
                }
            }
            if (uGround != 0 && pos[i].xyz.y < sa[i].y)
            {
                float depth = sa[i].y - pos[i].xyz.y;
                pos[i].xyz.y = sa[i].y;
                applyFriction(i, vec3(0.0, 1.0, 0.0), depth);
            }
        }
        """;
}
