#ifndef K13A_ANDC_INCLUDED
#define K13A_ANDC_INCLUDED

Texture2D<float4> _ANDCWeights;

#ifndef ANDC_LOAD4
Texture2D<float4> _MainTex;
#define ANDC_LOAD4(i) round(_MainTex.Load(int3(i, 0, 0)) * 255.0)
#endif

uint ANDCByte(uint offset)
{
    uint4 b = (uint4)ANDC_LOAD4(offset >> 2);
    return b[offset & 3u];
}

uint ANDCWord(uint index)
{
    uint4 b = (uint4)ANDC_LOAD4(index);
    return b.x | (b.y << 8) | (b.z << 16) | (b.w << 24);
}

bool ANDCMatches(uint bytes)
{
    uint width, height;
    _ANDCWeights.GetDimensions(width, height);
    if (width < 3 || height < 4 || bytes < 32) return false;
    uint4 header = (uint4)_ANDCWeights.Load(int3(0, 0, 0));
    uint4 packet = (uint4)ANDC_LOAD4(0);
    if (any(header.xyz != packet.xyz)) return false;
    [unroll]
    for (uint i = 1; i < 3; i++)
        if (any(ANDC_LOAD4(i) != _ANDCWeights.Load(int3(i, 0, 0)))) return false;
    if (header.z == 1) return bytes == 32 + header.w && packet.w == header.w;
    if (header.z != 2) return false;
    uint2 sizes = (uint2)_ANDCWeights.Load(int3(3, 0, 0)).xy;
    uint actual = sizes.x + 4 * packet.w;
    if (packet.w > sizes.y || (bytes != actual && bytes != sizes.x + 4 * sizes.y)) return false;
    [loop]
    for (uint block = 0; block < (header.w + 15) / 16; block++)
        if (ANDCByte(32 + block) == 0) return false;
    uint2 seen = 0;
    [loop]
    for (uint offset = sizes.x; offset < bytes; offset += 4)
    {
        uint4 entry = (uint4)ANDC_LOAD4(offset / 4);
        if (offset >= actual)
        {
            if (any(entry != 0)) return false;
            continue;
        }
        uint joint = entry.x & 63u;
        uint bit = 1u << (joint & 31u);
        uint2 flag = joint < 32 ? uint2(bit, 0) : uint2(0, bit);
        if (joint >= (height - 1) / 3 || any(entry.yzw == 0) || any((seen & flag) != 0)) return false;
        seen |= flag;
    }
    return true;
}

float4 ANDCUnproject(float3 a)
{
    float3 v = a * 0.25;
    float s = dot(v, v);
    return float4(2 * v, 1 - s) / (1 + s);
}

float4 ANDCProduct(float4 a, float4 b)
{
    return float4(a.w * b.xyz + b.w * a.xyz + cross(a.xyz, b.xyz), a.w * b.w - dot(a.xyz, b.xyz));
}

float4 ANDCAdaptiveGroup(uint group)
{
    uint2 layout = (uint2)_ANDCWeights.Load(int3(4 + group, 0, 0)).xy;
    uint mask = (1u << layout.y) - 1u;
    float4 codes;
    [unroll]
    for (uint i = 0; i < 4; i++)
    {
        uint bit = layout.x + layout.y * i;
        uint word = bit >> 5;
        uint shift = bit & 31u;
        uint code = ANDCWord(word) >> shift;
        if (shift + layout.y > 32) code |= ANDCWord(word + 1) << (32 - shift);
        codes[i] = code & mask;
    }
    float exponent = ANDCByte(32 + group / 4);
    return (codes - 0.5 * mask) * exp2((exponent - 192.0) * 0.125);
}

float ANDCFloat(uint4 b)
{
    return asfloat(b.x | (b.y << 8) | (b.z << 16) | (b.w << 24));
}

float2 ANDCShort2(float4 b)
{
    float2 v = b.xz + 256 * b.yw;
    return (v - 65536 * step(32768.0, v)) / 32767.0;
}

bool ANDCReadRoot(out float3 position, out float4 rotation)
{
    position = float3(ANDCFloat(ANDC_LOAD4(3)), ANDCFloat(ANDC_LOAD4(4)), ANDCFloat(ANDC_LOAD4(5)));
    float4 q = float4(ANDCShort2(ANDC_LOAD4(6)), ANDCShort2(ANDC_LOAD4(7)));
    float norm = dot(q, q);
    rotation = q * rsqrt(max(norm, 1e-10));
    return all(isfinite(position)) && abs(norm - 1) <= 0.001;
}

bool ANDCReadJoint(uint index, out uint boneId, out float4 rotation)
{
    uint width, height;
    _ANDCWeights.GetDimensions(width, height);
    boneId = 0;
    rotation = float4(0, 0, 0, 1);
    if (height < 4 || index >= (height - 1) / 3) return false;
    uint row = 1 + index * 3;
    float4 x = _ANDCWeights.Load(int3(0, row, 0));
    float4 y = _ANDCWeights.Load(int3(0, row + 1, 0));
    float4 z0 = _ANDCWeights.Load(int3(0, row + 2, 0));
    boneId = (uint)x.y;
    float4 rest = float4(x.z, y.z, z0.z, x.w);
    float3 a = float3(x.x, y.x, z0.x);
    uint4 header = (uint4)_ANDCWeights.Load(int3(0, 0, 0));
    uint groups = header.w / 4;
    [loop]
    for (uint g = 0; g < groups; g++)
    {
        float4 z;
        [branch]
        if (header.z == 2)
        {
            z = ANDCAdaptiveGroup(g);
        }
        else
        {
            float4 b = ANDC_LOAD4(8 + g);
            if (any(b == 0)) return false;
            z = (b - 128.0) / 127.0;
        }
        [unroll]
        for (uint c = 0; c < 3; c++)
        {
            a[c] += dot(_ANDCWeights.Load(int3(1 + g, row + c, 0)), z);
            a[c] += dot(_ANDCWeights.Load(int3(1 + groups + g, row + c, 0)), z*z);
        }
    }
    rotation = ANDCProduct(rest, ANDCUnproject(a));
    if (header.z == 2)
    {
        uint start = (uint)_ANDCWeights.Load(int3(3, 0, 0)).x / 4;
        uint count = ANDCByte(3);
        [loop]
        for (uint r = 0; r < count; r++)
        {
            float4 entry = ANDC_LOAD4(start + r);
            uint tag = (uint)entry.x;
            if ((tag & 63u) != index) continue;
            float4 ranges = float4(1.0/64, 1.0/8, 0.5, 4);
            float3 delta = (entry.yzw - 128.0) * (ranges[tag >> 6] / 127.0);
            rotation = ANDCProduct(rotation, ANDCUnproject(delta));
            break;
        }
    }
    return true;
}

#endif
