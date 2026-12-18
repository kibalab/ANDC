#ifndef K13A_TNMC_DATA
#define K13A_TNMC_DATA

Texture2D<float4> _TNMCSchema;

#ifndef TNMC3_WORD
Texture2D<float4> _TNMCPacket;
uint TNMCTextureWord(uint2 origin, uint word)
{
    uint4 v = (uint4)round(_TNMCPacket.Load(int3(origin + uint2(word, 0), 0)) * 255.0);
    return v.x | (v.y << 8) | (v.z << 16) | (v.w << 24);
}
#define TNMC3_WORD(o, w) TNMCTextureWord(o, w)
#endif

struct TNMCView
{
    uint2 origin;
    uint length, count, cap, flags, fixedStart, directory, columns, target;
};

struct TNMCFieldView
{
    uint2 origin;
    uint type, scalar, stride, count, mode, bit, width, size, network, tail, corrections;
    float lower, stepSize;
};

uint TNMCBits(uint2 origin, uint bit, uint bits)
{
    uint shift = bit & 31u;
    uint word = bit >> 5;
    uint v = TNMC3_WORD(origin, word) >> shift;
    if (shift + bits > 32) v |= TNMC3_WORD(origin, word + 1u) << (32u - shift);
    return bits == 32 ? v : v & ((1u << bits) - 1u);
}

bool TNMCTryOpen(uint2 origin, uint bytes, out TNMCView v)
{
    v = (TNMCView)0;
    if (bytes < 20 || bytes > 65535 || TNMC3_WORD(origin, 0u) != 0x334d4e54u) return false;
    uint4 id = (uint4)_TNMCSchema.Load(int3(0,0,0));
    uint4 shape = (uint4)_TNMCSchema.Load(int3(1,0,0));
    if (TNMC3_WORD(origin, 1u) != (id.x | (id.y << 16)) ||
        TNMC3_WORD(origin, 2u) != (id.z | (id.w << 16))) return false;
    uint meta = TNMC3_WORD(origin, 3u);
    v.origin = origin;
    v.length = (meta & 65535u);
    v.count = (meta >> 24) + 1;
    v.columns = shape.y;
    v.target = shape.w;
    v.flags = (meta >> 16) & 255u;
    v.cap = v.flags & 63u;
    if (v.cap < 2 || v.cap > 24 || v.count != shape.x || bytes != v.length || bytes > shape.z) return false;
    uint col = (v.flags & 64u) != 0 ? 25 : v.cap;
    v.fixedStart = 16 + (((v.flags & 128u) != 0) ? (v.count + 7) / 8 : 0);
    v.directory = v.fixedStart + (uint)_TNMCSchema.Load(int3(col,0,0)).x;
    return v.directory + v.columns * 2 <= v.length - 4;
}

bool TNMCCheckCrc(TNMCView v)
{
    uint crc = 0xffffffffu;
    [loop] for (uint i = 0; i < v.length - 4; i++)
    {
        crc ^= TNMCBits(v.origin, i * 8, 8);
        [unroll] for (uint j = 0; j < 8; j++) crc = (crc >> 1) ^ ((0u - (crc & 1u)) & 0xedb88320u);
    }
    return ~crc == TNMCBits(v.origin, (v.length - 4) * 8, 32);
}

bool TNMCTryField(TNMCView v, uint field, out TNMCFieldView f)
{
    f = (TNMCFieldView)0;
    if (field >= v.count) return false;
    if ((v.flags & 128u) != 0 && TNMCBits(v.origin, 128 + field, 1) == 0) return false;
    uint row = field + 1;
    uint4 info = (uint4)_TNMCSchema.Load(int3(0,row,0));
    float4 layout = _TNMCSchema.Load(int3(1,row,0));
    uint col = (uint)layout.x;
    uint cap = (col == 0 && (v.flags & 64u) != 0) ? 25 : v.cap;
    float4 bits = _TNMCSchema.Load(int3(cap,row,0));
    f.origin = v.origin;
    f.type = info.x;
    f.scalar = info.y;
    f.stride = info.z;
    f.lower = layout.y;
    f.stepSize = bits.w;
    f.width = (uint)bits.y;
    f.size = (uint)bits.z;
    if (f.stride == 0) return false;
    if (col == 0)
    {
        f.mode = 2;
        f.count = 1;
        f.bit = v.fixedStart * 8 + (uint)bits.x;
        return f.bit + f.size <= v.directory * 8;
    }
    uint first = v.directory + v.columns * 2;
    uint dir = v.directory + (col - 1) * 2;
    uint start = col == 1 ? first : TNMCBits(v.origin, (dir - 2) * 8, 16);
    uint end = TNMCBits(v.origin, dir * 8, 16);
    if (start < first || end < start + 3 || end > v.length - 4) return false;
    uint bytes = TNMCBits(v.origin, (start + 1) * 8, 16);
    if (bytes > info.w || bytes % f.stride != 0) return false;
    f.count = bytes / f.stride;
    f.mode = TNMCBits(v.origin, start * 8, 8);
    f.bit = (start + 3) * 8;
    uint length = end - start - 3;
    if (length > bytes) return false;
    if (f.mode == 0) return length == bytes;
    if (f.mode == 1) return length == f.stride;
    if (f.mode == 2) return f.width != 32 && (f.count * f.size + 7) / 8 == length;
    if (f.mode == 3 && f.scalar == 2 && length >= 5)
    {
        f.width = TNMCBits(v.origin, f.bit, 8);
        return f.width > 0 && f.width <= 32 && 5 + (f.width * f.count + 7) / 8 == length;
    }
    if (f.mode == 4 && length > 0)
    {
        f.size = TNMCBits(v.origin, f.bit, 8);
        if (f.size < 2 || f.size > 16) return false;
        f.width = firstbithigh(f.size - 1) + 1;
        return 1 + f.size * f.stride + (f.width * f.count + 7) / 8 == length;
    }
    if (f.mode == 5 && v.target == 1)
    {
        f.size = length / (f.stride + 2);
        return f.size * (f.stride + 2) == length;
    }
    if (f.mode == 9 && layout.w > 0)
    {
        f.network = (uint)layout.w;
        uint4 model = (uint4)_TNMCSchema.Load(int3(0,f.network,0));
        if (model.w != bytes || length < model.y) return false;
        f.tail = f.bit + 8 * model.y;
        uint record = model.z == 0 ? 6 : 2 + (f.size + 7) / 8;
        f.corrections = (length - model.y) / record;
        return f.corrections * record == length - model.y &&
               f.corrections <= (model.z == 0 ? bytes / 4 : f.count);
    }
    return false;
}

bool TNMCReadRotation(TNMCFieldView f, uint bit, out uint4 result)
{
    result = 0;
    uint largest = TNMCBits(f.origin, bit, 2);
    float4 q = 0;
    float stepSize = 1.41421356237 / ((1u << f.width) - 1u);
    [unroll] for (uint k = 0; k < 4; k++)
    {
        if (k != largest)
        {
            uint offset = k < largest ? k : k - 1;
            q[k] = TNMCBits(f.origin, bit + 2 + offset * f.width, f.width) * stepSize - 0.70710678118;
        }
    }
    float sum = dot(q, q);
    if (sum > 1.000001) return false;
    q += float4(largest == 0, largest == 1, largest == 2, largest == 3) * sqrt(saturate(1 - sum));
    result = asuint(q);
    return true;
}

bool TNMCNeural(TNMCFieldView f, uint element, out uint4 result)
{
    result = 0;
    bool rot = f.scalar == 6;
    uint axes = rot ? 3 : f.stride / 4;
    uint baseIndex = axes * element;
    uint row = f.network + 1 + baseIndex;
    uint groups = (uint)_TNMCSchema.Load(int3(0, f.network, 0)).x;
    float4 x = _TNMCSchema.Load(int3(0, row, 0));
    float4 y = axes >= 2 ? _TNMCSchema.Load(int3(0, row + 1, 0)) : 0;
    float4 z0 = axes == 3 ? _TNMCSchema.Load(int3(0, row + 2, 0)) : 0;
    float3 values = float3(x.x, y.x, z0.x);
    float4 rest = float4(x.y, y.y, z0.y, x.z);
    [loop] for (uint g = 0; g < groups; g++)
    {
        uint2 layout = (uint2)_TNMCSchema.Load(int3(1 + g, f.network, 0)).xy;
        float4 z;
        [unroll] for (uint k = 0; k < 4; k++)
            z[k] = TNMCBits(f.origin, f.bit + layout.x + k * layout.y, layout.y);
        float scale = TNMCBits(f.origin, f.bit + 8 * (g / 4), 8);
        if (scale == 0) return false;
        z = (z - 0.5 * ((1u << layout.y) - 1u)) * exp2((scale - 192) * 0.125);
        [unroll] for (uint a = 0; a < 3; a++)
        {
            if (a < axes)
            {
                values[a] += dot(z, _TNMCSchema.Load(int3(1 + g, row + a, 0)));
                values[a] += dot(z * z, _TNMCSchema.Load(int3(1 + groups + g, row + a, 0)));
            }
        }
    }
    float4 decoded = float4(values, 0);
    if (rot)
    {
        float3 v = values * 0.25;
        float s = dot(v, v);
        float4 q = float4(2 * v, 1 - s) / (1 + s);
        decoded = float4(rest.w * q.xyz + q.w * rest.xyz + cross(rest.xyz, q.xyz), rest.w * q.w - dot(rest.xyz, q.xyz));
    }
    result = asuint(decoded);
    if (!all(isfinite(decoded))) return false;
    [loop] for (uint axis = 0; axis < (rot ? 1 : axes); axis++)
    {
        uint index = rot ? element : baseIndex + axis;
        uint record = rot ? 16 + 8 * ((f.size + 7) / 8) : 48;
        uint low = 0, high = f.corrections;
        [loop] while (low < high)
        {
            uint mid = (low + high) >> 1;
            if (TNMCBits(f.origin, f.tail + mid * record, 16) < index) low = mid + 1;
            else high = mid;
        }
        uint at = f.tail + low * record;
        if (low >= f.corrections || TNMCBits(f.origin, at, 16) != index) continue;
        if (rot)
        {
            if (f.width != 32) return TNMCReadRotation(f, at + 16, result);
            [unroll] for (uint j = 0; j < 4; j++)
                result[j] = TNMCBits(f.origin, at + 16 + 32 * j, 32);
        }
        else
        {
            uint v = TNMCBits(f.origin, at + 16, 32);
            if (axis == 0) result.x = v;
            if (axis == 1) result.y = v;
            if (axis == 2) result.z = v;
        }
    }
    return true;
}

bool TNMCTryReadBits(TNMCFieldView f, uint element, out uint4 result)
{
    result = 0;
    if (element >= f.count) return false;
    [branch] if (f.mode == 9) return TNMCNeural(f, element, result);
    uint bit = f.bit;
    if (f.mode == 0) bit += element * f.stride * 8;
    if (f.mode == 2)
    {
        bit += element * f.size;
        if (f.scalar == 1)
        {
            result.x = TNMCBits(f.origin, bit, 1);
            return true;
        }
        if (f.width != 32)
        {
            if (f.scalar == 6) return TNMCReadRotation(f, bit, result);
            [unroll] for (uint axis = 0; axis < 3; axis++)
                if (axis * 4 < f.stride)
                    result[axis] = asuint(f.lower + TNMCBits(f.origin, bit + axis * f.width, f.width) * f.stepSize);
            return true;
        }
    }
    if (f.mode == 3)
    {
        result.x = TNMCBits(f.origin, bit + 8, 32) + TNMCBits(f.origin, bit + 40 + element * f.width, f.width);
        return true;
    }
    if (f.mode == 4)
    {
        bit += 8;
        uint slot = TNMCBits(f.origin, bit + f.size * f.stride * 8 + element * f.width, f.width);
        if (slot >= f.size) return false;
        bit += slot * f.stride * 8;
    }
    if (f.mode == 5)
    {
        uint low = 0, high = f.size;
        uint stepBits = (f.stride + 2) * 8;
        [loop] while (low < high)
        {
            uint mid = (low + high) / 2;
            if (TNMCBits(f.origin, bit + mid * stepBits, 16) < element) low = mid + 1;
            else high = mid;
        }
        if (low >= f.size || TNMCBits(f.origin, bit + low * stepBits, 16) != element) return true;
        bit += low * stepBits + 16;
    }
    if (f.stride == 1) result.x = TNMCBits(f.origin, bit, 8);
    else
    {
        [unroll] for (uint i = 0; i < 4; i++)
            if (4 * i < f.stride) result[i] = TNMCBits(f.origin, bit + i * 32, 32);
    }
    return true;
}

bool TNMCTryRead(TNMCFieldView f, uint element, out float4 value)
{
    uint4 data;
    bool ok = TNMCTryReadBits(f, element, data);
    value = f.scalar >= 3 && f.scalar <= 6 ? asfloat(data) : float4(asint(data.x), 0, 0, 0);
    return ok;
}

#endif
