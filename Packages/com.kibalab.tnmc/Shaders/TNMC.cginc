#ifndef K13A_TNMC_INCLUDED
#define K13A_TNMC_INCLUDED

Texture2D<float4> _TNMCWeights;

#ifndef TNMC_LOAD4
Texture2D<float4> _MainTex;
#define TNMC_LOAD4(i) round(_MainTex.Load(int3(i, 0, 0)) * 255.0)
#endif

bool TNMCMatches(uint bytes)
{
    uint width, height;
    _TNMCWeights.GetDimensions(width, height);
    if (width < 3 || bytes != 32 + 2 * (width - 1)) return false;
    [unroll]
    for (uint i = 0; i < 3; i++)
        if (any(TNMC_LOAD4(i) != _TNMCWeights.Load(int3(i, 0, 0)))) return false;
    return true;
}

float TNMCFloat(uint4 b)
{
    return asfloat(b.x | (b.y << 8) | (b.z << 16) | (b.w << 24));
}

float2 TNMCShort2(float4 b)
{
    float2 v = b.xz + 256 * b.yw;
    return (v - 65536 * step(32768.0, v)) / 32767.0;
}

bool TNMCReadRoot(out float3 position, out float4 rotation)
{
    position = float3(TNMCFloat(TNMC_LOAD4(3)), TNMCFloat(TNMC_LOAD4(4)), TNMCFloat(TNMC_LOAD4(5)));
    float4 q = float4(TNMCShort2(TNMC_LOAD4(6)), TNMCShort2(TNMC_LOAD4(7)));
    float norm = dot(q, q);
    rotation = q * rsqrt(max(norm, 1e-10));
    return all(isfinite(position)) && abs(norm - 1) <= 0.001;
}

bool TNMCReadJoint(uint index, out uint boneId, out float4 rotation)
{
    uint width, height;
    _TNMCWeights.GetDimensions(width, height);
    boneId = 0;
    rotation = float4(0, 0, 0, 1);
    if (height < 4 || index >= (height - 1) / 3) return false;
    uint row = 1 + index * 3;
    float4 x = _TNMCWeights.Load(int3(0, row, 0));
    float4 y = _TNMCWeights.Load(int3(0, row + 1, 0));
    float4 z0 = _TNMCWeights.Load(int3(0, row + 2, 0));
    boneId = (uint)x.y;
    float4 rest = float4(x.z, y.z, z0.z, x.w);
    float3 a = float3(x.x, y.x, z0.x);
    uint groups = (width - 1) / 2;
    [loop]
    for (uint g = 0; g < groups; g++)
    {
        float4 b = TNMC_LOAD4(8 + g);
        if (any(b == 0)) return false;
        float4 z = (b - 128.0) / 127.0;
        [unroll]
        for (uint c = 0; c < 3; c++)
        {
            a[c] += dot(_TNMCWeights.Load(int3(1 + g, row + c, 0)), z);
            a[c] += dot(_TNMCWeights.Load(int3(1 + groups + g, row + c, 0)), z*z);
        }
    }
    float3 v = a * 0.25;
    float s = dot(v, v);
    float4 delta = float4(2 * v, 1 - s) / (1 + s);
    rotation = float4(rest.w * delta.xyz + delta.w * rest.xyz + cross(rest.xyz, delta.xyz),
                      rest.w * delta.w - dot(rest.xyz, delta.xyz));
    return true;
}

#endif
