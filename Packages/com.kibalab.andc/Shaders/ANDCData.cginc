#ifndef K13A_ANDC_DATA
#define K13A_ANDC_DATA

static const uint ANDCBlockRaw = 0u;
static const uint ANDCBlockConstant = 1u;
static const uint ANDCBlockPacked = 2u;
static const uint ANDCBlockIntegerRange = 3u;
static const uint ANDCBlockPalette = 4u;
static const uint ANDCBlockSparse = 5u;
static const uint ANDCBlockNeural = 9u;
static const uint ANDCBlockCompact = 10u;
static const uint ANDCBlockBounded = 11u;
static const uint ANDCAbsoluteJoints = 128u;

static const uint ANDCTypeBool = 1u;
static const uint ANDCTypeInt32 = 2u;
static const uint ANDCTypeFloat32 = 3u;
static const uint ANDCTypeQuaternion = 6u;
static const uint ANDCTargetGpu = 1u;

static const uint ANDCMinPrecision = 2u;
static const uint ANDCMaxPrecision = 24u;
static const uint ANDCRawColumn = ANDCMaxPrecision + 1u;
static const uint ANDCPrecisionMask = 63u;
static const uint ANDCRawFlag = 64u;
static const uint ANDCPresenceFlag = 128u;

static const uint ANDCPackedBlock = 16u;
static const uint ANDCRawBlock = 20u;
static const uint ANDCRawFrame = 24u;
static const uint ANDCQuantizedCorrections = 28u;
static const float4 ANDCCorrectionRanges = float4(1.0 / 64, 1.0 / 8, 0.5, 4);

Texture2D<float4> _ANDCSchema;

#ifndef ANDC_WORD
Texture2D<float4> _ANDCPacket;
uint ANDCTextureWord(uint2 origin, uint word)
{
    uint4 v = (uint4)round(_ANDCPacket.Load(int3(origin + uint2(word, 0), 0)) * 255.0);
    return v.x | (v.y << 8) | (v.z << 16) | (v.w << 24);
}
#define ANDC_WORD(o, w) ANDCTextureWord(o, w)
#endif

struct ANDCView
{
    uint2 origin;
    uint length, count, cap, flags, fixedStart, directory, columns, target, compact, control, schemaRow;
};

struct ANDCFieldView
{
    uint2 origin;
    uint type, scalar, stride, count, mode, bit, width, size, network, tail, corrections, saved;
    float lower, stepSize;
    uint profile, residual;
    uint correctionIndexBits;
    uint2 jointMask, absoluteMask;
    uint absoluteStart;
};

uint ANDCBits(uint2 origin, uint bit, uint bits)
{
    uint shift = bit & 31u;
    uint word = bit >> 5;
    uint v = ANDC_WORD(origin, word) >> shift;
    if (shift + bits > 32) v |= ANDC_WORD(origin, word + 1u) << (32u - shift);
    return bits == 32 ? v : v & ((1u << bits) - 1u);
}

bool ANDCTryOpen(uint2 origin, uint bytes, out ANDCView v)
{
    v = (ANDCView)0;
    if (bytes < 13 || bytes > 65535) return false;
    uint4 id = (uint4)_ANDCSchema.Load(int3(0,0,0));
    uint4 shape = (uint4)_ANDCSchema.Load(int3(1,0,0));
    if (shape.x == 0)
    {
        if (shape.y < 2 || shape.y > 4) return false;
        uint2 key = uint2(ANDC_WORD(origin, 0u), ANDC_WORD(origin, 1u));
        [loop] for (uint i = 0; i < shape.y; i++)
        {
            uint at = (uint)_ANDCSchema.Load(int3(2 + i, 0, 0)).x;
            id = (uint4)_ANDCSchema.Load(int3(0, at, 0));
            if (all(key == (id.xz | (id.yw << 16))))
            {
                v.schemaRow = at;
                break;
            }
        }
        if (v.schemaRow == 0) return false;
        shape = (uint4)_ANDCSchema.Load(int3(1, v.schemaRow, 0));
    }
    uint4 fixedLayout = (uint4)_ANDCSchema.Load(int3(ANDCMaxPrecision, v.schemaRow, 0));
    if (fixedLayout.y != 0)
    {
        if (bytes > shape.z || ANDC_WORD(origin, 0u) != (id.x | (id.y << 16)) ||
            ANDC_WORD(origin, 1u) != (id.z | (id.w << 16))) return false;
        v.origin = origin;
        v.length = bytes;
        v.count = shape.x;
        v.columns = shape.y;
        v.target = shape.w;
        v.cap = ANDCMaxPrecision;
        v.compact = fixedLayout.y;
        if (v.compact == 2)
        {
            if (bytes < fixedLayout.w) return false;
            v.control = ANDCBits(origin, 64, 8);
            if (v.control == ANDCRawFrame)
            {
                if (bytes != shape.z) return false;
                v.flags = ANDCRawFlag;
                fixedLayout.x = (uint)_ANDCSchema.Load(int3(ANDCRawColumn, v.schemaRow, 0)).x;
            }
            else if (v.control != ANDCPackedBlock && v.control != ANDCRawBlock && v.control != ANDCQuantizedCorrections &&
                     ((v.control & 0x10u) != 0 || (v.control & 0x84u) == 0x84u)) return false;
            v.fixedStart = 9;
            v.directory = 9 + fixedLayout.x;
            return bytes >= v.directory + 4;
        }
        v.fixedStart = 8;
        v.directory = 8 + fixedLayout.x;
        return bytes >= v.directory + 4 && shape.z - bytes <= 4 * fixedLayout.z + 3 * shape.y;
    }
    if (bytes < 20 || ANDC_WORD(origin, 0u) != 0x43444e41u) return false;
    if (ANDC_WORD(origin, 1u) != (id.x | (id.y << 16)) ||
        ANDC_WORD(origin, 2u) != (id.z | (id.w << 16))) return false;
    uint meta = ANDC_WORD(origin, 3u);
    v.origin = origin;
    v.length = (meta & 65535u);
    v.count = (meta >> 24) + 1;
    v.columns = shape.y;
    v.target = shape.w;
    v.flags = (meta >> 16) & 255u;
    v.cap = v.flags & ANDCPrecisionMask;
    if (v.cap < max(ANDCMinPrecision, fixedLayout.w) || v.cap > ANDCMaxPrecision ||
        v.count != shape.x || bytes != v.length || bytes > shape.z) return false;
    uint col = (v.flags & ANDCRawFlag) != 0 ? ANDCRawColumn : v.cap;
    v.fixedStart = 16 + (((v.flags & ANDCPresenceFlag) != 0) ? (v.count + 7) / 8 : 0);
    v.directory = v.fixedStart + (uint)_ANDCSchema.Load(int3(col,0,0)).x;
    return v.directory + v.columns * 2 <= v.length - 4;
}

bool ANDCCheckCrc(ANDCView v)
{
    uint crc = 0xffffffffu;
    [loop] for (uint i = 0; i < v.length - 4; i++)
    {
        crc ^= ANDCBits(v.origin, i * 8, 8);
        [unroll] for (uint j = 0; j < 8; j++) crc = (crc >> 1) ^ ((0u - (crc & 1u)) & 0xedb88320u);
    }
    return ~crc == ANDCBits(v.origin, (v.length - 4) * 8, 32);
}

bool ANDCReadJointMask(uint2 origin, uint bit, uint count, out uint2 mask)
{
    mask = 0;
    if (count == 0 || count > 64) return false;
    uint bits = (count + 7u) & ~7u;
    mask.x = ANDCBits(origin, bit, min(32u, bits));
    if (bits > 32) mask.y = ANDCBits(origin, bit + 32, bits - 32);
    uint last = count <= 32 ? mask.x : mask.y;
    return any(mask != 0) && ((count & 31u) == 0 || (last >> (count & 31u)) == 0);
}

bool ANDCTryField(ANDCView v, uint field, out ANDCFieldView f)
{
    f = (ANDCFieldView)0;
    if (field >= v.count) return false;
    if ((v.flags & ANDCPresenceFlag) != 0 && ANDCBits(v.origin, 128 + field, 1) == 0) return false;
    uint row = v.schemaRow + field + 1;
    uint4 info = (uint4)_ANDCSchema.Load(int3(0,row,0));
    float4 layout = _ANDCSchema.Load(int3(1,row,0));
    uint col = (uint)layout.x;
    uint cap = (col == 0 && (v.flags & ANDCRawFlag) != 0) ? ANDCRawColumn : v.cap;
    float4 bits = _ANDCSchema.Load(int3(cap,row,0));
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
        f.mode = ANDCBlockPacked;
        f.count = 1;
        f.bit = v.fixedStart * 8 + (uint)bits.x;
        return f.bit + f.size <= v.directory * 8;
    }
    if (v.compact != 0)
    {
        f.network = (uint)layout.w;
        uint4 net = (uint4)_ANDCSchema.Load(int3(0,f.network,0));
        uint payload = v.length - 4 - v.directory;
        if (v.compact == 2)
        {
            f.bit = v.directory * 8;
            f.count = info.w / f.stride;
            if (v.control == ANDCRawBlock || v.control == ANDCRawFrame) return payload == info.w;
            if (v.control == ANDCPackedBlock)
            {
                f.mode = ANDCBlockPacked;
                return f.width != 32 && (f.count * f.size + 7) / 8 == payload;
            }
            if (net.w != info.w) return false;
            if (net.z == 0)
            {
                if (payload < net.y) return false;
                f.mode = ANDCBlockNeural;
                f.tail = f.bit + net.y * 8;
                if (v.control == ANDCQuantizedCorrections)
                {
                    if (f.width > 8 || payload == net.y || payload > (f.count * f.size + 7) / 8) return false;
                    f.correctionIndexBits = info.w <= 1024 ? 8 : 16;
                    uint stride = f.correctionIndexBits / 8 + 1;
                    if ((payload - net.y) % stride != 0) return false;
                    f.corrections = (payload - net.y) / stride;
                    f.stepSize = (layout.z - f.lower) / 255.0;
                    uint next = 0;
                    [loop] for (uint k = 0; k < f.corrections; k++)
                    {
                        uint index = ANDCBits(f.origin, f.tail + k * stride * 8, f.correctionIndexBits);
                        if (index < next || index >= info.w / 4) return false;
                        next = index + 1;
                    }
                    return true;
                }
                if (v.control != 0 || (payload - net.y) % 6 != 0) return false;
                f.corrections = (payload - net.y) / 6;
                return f.corrections <= info.w / 4;
            }
            if (v.control == ANDCQuantizedCorrections) return false;
            f.mode = ANDCBlockBounded;
            f.saved = v.control & 3u;
            f.profile = (v.control >> 5) & 3u;
            f.residual = v.control & 12u;
            uint4 sizes = (uint4)_ANDCSchema.Load(int3(1 + 4 * net.x,f.network,0));
            uint latent = sizes[f.profile];
            if (latent <= f.saved || payload + f.saved < latent ||
                (f.saved > 0 && (net.x + 3) / 4 < f.saved + 2)) return false;
            f.tail = f.bit + 8 * (latent - f.saved);
            uint tailBytes = payload + f.saved - latent;
            uint maskSize = (f.count + 7) / 8;
            if ((v.control & ANDCAbsoluteJoints) != 0)
            {
                if (maskSize >= tailBytes || !ANDCReadJointMask(v.origin, f.tail, f.count, f.absoluteMask))
                    return false;
                uint rotationBits = (countbits(f.absoluteMask.x) + countbits(f.absoluteMask.y)) * f.size;
                uint prefix = maskSize + (rotationBits + 7) / 8;
                if (prefix > tailBytes) return false;
                f.absoluteStart = f.tail + 8 * maskSize;
                f.tail += 8 * prefix;
                tailBytes -= prefix;
                uint padding = (8 - (rotationBits & 7u)) & 7u;
                if (padding != 0 && ANDCBits(v.origin, f.tail - padding, padding) != 0) return false;
            }
            uint stride = (f.residual & 4u) != 0 ? 2 : 4;
            if (tailBytes == 0) return f.residual == 0;
            if (f.residual < 8)
            {
                f.corrections = tailBytes / stride;
                if (tailBytes % stride != 0 || f.corrections > f.count) return false;
                if (f.absoluteStart != 0)
                {
                    uint next = 0;
                    [loop] for (uint k = 0; k < f.corrections; k++)
                    {
                        uint joint = ANDCBits(v.origin, f.tail + 32 * k, 6);
                        if (joint < next || joint >= f.count ||
                            (f.absoluteMask[joint >> 5] & (1u << (joint & 31u))) != 0) return false;
                        next = joint + 1;
                    }
                }
                return true;
            }
            if (maskSize >= tailBytes || !ANDCReadJointMask(v.origin, f.tail, f.count, f.jointMask) ||
                any((f.jointMask & f.absoluteMask) != 0)) return false;
            f.corrections = countbits(f.jointMask.x) + countbits(f.jointMask.y);
            f.tail += 8 * maskSize;
            return maskSize + (f.corrections * (8 * stride - 6) + 7) / 8 == tailBytes;
        }
        f.saved = (net.y - payload) & 3u;
        if (net.w != info.w || net.y < f.saved || payload + f.saved < net.y ||
            (f.saved > 0 && (net.x + 3) / 4 < f.saved + 2)) return false;
        f.mode = ANDCBlockCompact;
        f.bit = v.directory * 8;
        f.tail = f.bit + 8 * (net.y - f.saved);
        f.count = info.w / f.stride;
        f.corrections = (payload + f.saved - net.y) / 4;
        return f.corrections <= f.count && (net.z != 0 || f.corrections == 0);
    }
    uint first = v.directory + v.columns * 2;
    uint dir = v.directory + (col - 1) * 2;
    uint start = col == 1 ? first : ANDCBits(v.origin, (dir - 2) * 8, 16);
    uint end = ANDCBits(v.origin, dir * 8, 16);
    if (start < first || end < start + 3 || end > v.length - 4) return false;
    uint bytes = ANDCBits(v.origin, (start + 1) * 8, 16);
    if (bytes > info.w || bytes % f.stride != 0) return false;
    f.count = bytes / f.stride;
    f.mode = ANDCBits(v.origin, start * 8, 8);
    f.bit = (start + 3) * 8;
    uint length = end - start - 3;
    if (length > bytes) return false;
    if (f.mode == ANDCBlockRaw) return length == bytes;
    if (f.mode == ANDCBlockConstant) return length == f.stride;
    if (f.mode == ANDCBlockPacked) return f.width != 32 && (f.count * f.size + 7) / 8 == length;
    if (f.mode == ANDCBlockIntegerRange && f.scalar == ANDCTypeInt32 && length >= 5)
    {
        f.width = ANDCBits(v.origin, f.bit, 8);
        return f.width > 0 && f.width <= 32 && 5 + (f.width * f.count + 7) / 8 == length;
    }
    if (f.mode == ANDCBlockPalette && length > 0)
    {
        f.size = ANDCBits(v.origin, f.bit, 8);
        if (f.size < 2 || f.size > 16) return false;
        f.width = firstbithigh(f.size - 1) + 1;
        return 1 + f.size * f.stride + (f.width * f.count + 7) / 8 == length;
    }
    if (f.mode == ANDCBlockSparse && v.target == ANDCTargetGpu)
    {
        f.size = length / (f.stride + 2);
        return f.size * (f.stride + 2) == length;
    }
    if (f.mode == ANDCBlockNeural && layout.w > 0)
    {
        f.network = (uint)layout.w;
        uint4 model = (uint4)_ANDCSchema.Load(int3(0,f.network,0));
        if (model.w != bytes || length < model.y) return false;
        f.tail = f.bit + 8 * model.y;
        uint record = model.z == 0 ? 6 : 2 + (f.size + 7) / 8;
        f.corrections = (length - model.y) / record;
        return f.corrections * record == length - model.y &&
               f.corrections <= (model.z == 0 ? bytes / 4 : f.count);
    }
    return false;
}

bool ANDCReadRotation(ANDCFieldView f, uint bit, out uint4 result)
{
    result = 0;
    uint largest = ANDCBits(f.origin, bit, 2);
    float4 q = 0;
    float stepSize = 1.41421356237 / ((1u << f.width) - 1u);
    [unroll] for (uint k = 0; k < 4; k++)
    {
        if (k != largest)
        {
            uint offset = k < largest ? k : k - 1;
            q[k] = ANDCBits(f.origin, bit + 2 + offset * f.width, f.width) * stepSize - 0.70710678118;
        }
    }
    float sum = dot(q, q);
    if (sum > 1.000001) return false;
    q += float4(largest == 0, largest == 1, largest == 2, largest == 3) * sqrt(saturate(1 - sum));
    result = asuint(q);
    return true;
}

bool ANDCNeural(ANDCFieldView f, uint element, out uint4 result)
{
    result = 0;
    bool rot = f.scalar == ANDCTypeQuaternion;
    uint axes = rot ? 3 : f.stride / 4;
    uint baseIndex = axes * element;
    uint row = f.network + 1 + baseIndex;
    uint groups = (uint)_ANDCSchema.Load(int3(0, f.network, 0)).x;
    float4 x = _ANDCSchema.Load(int3(0, row, 0));
    float4 y = axes >= 2 ? _ANDCSchema.Load(int3(0, row + 1, 0)) : 0;
    float4 z0 = axes == 3 ? _ANDCSchema.Load(int3(0, row + 2, 0)) : 0;
    float3 values = float3(x.x, y.x, z0.x);
    float4 rest = float4(x.y, y.y, z0.y, x.z);
    uint scales = (groups + 3) / 4;
    uint scaleBits = f.saved == 0 ? 8 : 8 * (scales - f.saved - 1) / scales;
    uint scaleBase = f.saved == 0 ? 0 : ANDCBits(f.origin, f.bit, 8);
    uint scaleStart = f.bit + (f.saved == 0 ? 0 : 8);
    float step = 0;
    [loop] for (uint g = 0; g < groups; g++)
    {
        uint2 layout = (uint2)_ANDCSchema.Load(int3(1 + g + f.profile * groups, f.network, 0)).xy;
        if ((g & 3u) == 0)
        {
            uint scale = scaleBase + ANDCBits(f.origin, scaleStart + (g / 4) * scaleBits, scaleBits);
            if (scale == 0 || scale > 255) return false;
            step = exp2(((float)scale - 192) * 0.125);
        }
        uint bit = f.bit + layout.x - 8 * f.saved;
        uint mask = (1u << layout.y) - 1;
        uint low = ANDCBits(f.origin, bit, min(32u, layout.y * 4));
        uint high = low >> (layout.y * 2);
        [branch] if (layout.y > 8)
            high = ANDCBits(f.origin, bit + layout.y * 2, layout.y * 2);
        uint4 codes = uint4(low, low >> layout.y, high, high >> layout.y) & mask;
        float4 z = ((float4)codes - 0.5 * mask) * step;
        [unroll] for (uint a = 0; a < 3; a++)
        {
            if (a < axes)
            {
                values[a] += dot(z, _ANDCSchema.Load(int3(1 + g, row + a, 0)));
                [branch] if (x.w == 0)
                    values[a] += dot(z * z, _ANDCSchema.Load(int3(1 + groups + g, row + a, 0)));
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
    if (f.mode == ANDCBlockBounded)
    {
        if (f.corrections == 0) return true;
        bool narrow = (f.residual & 4u) != 0;
        uint width = narrow ? 10 : 26;
        uint at = f.tail;
        if (f.residual >= 8)
        {
            uint word = f.jointMask[element >> 5];
            uint flag = 1u << (element & 31u);
            if ((word & flag) == 0) return true;
            uint rank = countbits(word & (flag - 1)) + (element < 32 ? 0 : countbits(f.jointMask.x));
            at += rank * width;
        }
        else
        {
            uint lo = 0, hi = f.corrections;
            [loop] while (lo < hi)
            {
                uint mid = (lo + hi) >> 1;
                if (ANDCBits(f.origin, at + mid * (width + 6), 6) < element) lo = mid + 1;
                else hi = mid;
            }
            if (lo == f.corrections) return true;
            at += lo * (width + 6);
            if (ANDCBits(f.origin, at, 6) != element) return true;
            at += 6;
        }
        uint token = ANDCBits(f.origin, at, width);
        float3 v = 0;
        if (narrow)
        {
            uint3 code = (token >> uint3(0,3,6)) & 7u;
            if (any(code == 7)) return false;
            float unit = _ANDCSchema.Load(int3(2 + 4 * groups,f.network,0)).x;
            v = ((float3)code - 3) * (unit * (token >= 512 ? .5 : .25));
        }
        else
        {
            uint3 code = (token >> uint3(2,10,18)) & 255u;
            if (any(code == 0)) return false;
            uint band = token & 3u;
            float range = ANDCCorrectionRanges[band];
            v = ((float3)code - 128) * (range / 508);
        }
        float s = dot(v, v);
        float4 q = float4(2 * v, 1 - s) / (1 + s);
        result = asuint(float4(decoded.w * q.xyz + q.w * decoded.xyz + cross(decoded.xyz, q.xyz),
                               decoded.w * q.w - dot(decoded.xyz, q.xyz)));
        return true;
    }
    if (f.mode == ANDCBlockCompact)
    {
        bool found = false;
        [loop] for (uint c = 0; c < f.corrections; c++)
        {
            uint code = ANDCBits(f.origin, f.tail + 32 * c, 32);
            uint joint = code & 63u;
            uint3 residual = (code >> uint3(8, 16, 24)) & 255u;
            if (joint >= f.count || any(residual == 0)) return false;
            if (joint != element) continue;
            if (found) return false;
            found = true;
            uint band = (code >> 6) & 3u;
            float range = ANDCCorrectionRanges[band];
            float3 v = ((float3)residual - 128) * (range / 508);
            float s = dot(v, v);
            float4 q = float4(2 * v, 1 - s) / (1 + s);
            result = asuint(float4(decoded.w * q.xyz + q.w * decoded.xyz + cross(decoded.xyz, q.xyz),
                                   decoded.w * q.w - dot(decoded.xyz, q.xyz)));
        }
        return true;
    }
    [loop] for (uint axis = 0; axis < (rot ? 1 : axes); axis++)
    {
        uint index = rot ? element : baseIndex + axis;
        uint indexBits = f.correctionIndexBits != 0 ? f.correctionIndexBits : 16;
        uint record = f.correctionIndexBits != 0 ? indexBits + 8 : (rot ? 16 + 8 * ((f.size + 7) / 8) : 48);
        uint low = 0, high = f.corrections;
        [loop] while (low < high)
        {
            uint mid = (low + high) >> 1;
            if (ANDCBits(f.origin, f.tail + mid * record, indexBits) < index) low = mid + 1;
            else high = mid;
        }
        uint at = f.tail + low * record;
        if (low >= f.corrections || ANDCBits(f.origin, at, indexBits) != index) continue;
        if (rot)
        {
            if (f.width != 32) return ANDCReadRotation(f, at + 16, result);
            [unroll] for (uint j = 0; j < 4; j++)
                result[j] = ANDCBits(f.origin, at + 16 + 32 * j, 32);
        }
        else
        {
            uint v = f.correctionIndexBits != 0
                ? asuint(f.lower + ANDCBits(f.origin, at + indexBits, 8) * f.stepSize)
                : ANDCBits(f.origin, at + 16, 32);
            if (axis == 0) result.x = v;
            if (axis == 1) result.y = v;
            if (axis == 2) result.z = v;
        }
    }
    return true;
}

bool ANDCTryReadBits(ANDCFieldView f, uint element, out uint4 result)
{
    result = 0;
    if (element >= f.count) return false;
    if (f.absoluteStart != 0)
    {
        uint word = f.absoluteMask[element >> 5];
        uint flag = 1u << (element & 31u);
        if ((word & flag) != 0)
        {
            element = countbits(word & (flag - 1)) + (element < 32 ? 0 : countbits(f.absoluteMask.x));
            f.mode = ANDCBlockPacked;
            f.bit = f.absoluteStart;
        }
    }
    [branch] if (f.mode >= ANDCBlockNeural && f.mode <= ANDCBlockBounded) return ANDCNeural(f, element, result);
    uint bit = f.bit;
    if (f.mode == ANDCBlockRaw) bit += element * f.stride * 8;
    if (f.mode == ANDCBlockPacked)
    {
        bit += element * f.size;
        if (f.scalar == ANDCTypeBool)
        {
            result.x = ANDCBits(f.origin, bit, 1);
            return true;
        }
        if (f.width != 32)
        {
            if (f.scalar == ANDCTypeQuaternion) return ANDCReadRotation(f, bit, result);
            [unroll] for (uint axis = 0; axis < 3; axis++)
                if (axis * 4 < f.stride)
                    result[axis] = asuint(f.lower + ANDCBits(f.origin, bit + axis * f.width, f.width) * f.stepSize);
            return true;
        }
    }
    if (f.mode == ANDCBlockIntegerRange)
    {
        result.x = ANDCBits(f.origin, bit + 8, 32) + ANDCBits(f.origin, bit + 40 + element * f.width, f.width);
        return true;
    }
    if (f.mode == ANDCBlockPalette)
    {
        bit += 8;
        uint slot = ANDCBits(f.origin, bit + f.size * f.stride * 8 + element * f.width, f.width);
        if (slot >= f.size) return false;
        bit += slot * f.stride * 8;
    }
    if (f.mode == ANDCBlockSparse)
    {
        uint low = 0, high = f.size;
        uint stepBits = (f.stride + 2) * 8;
        [loop] while (low < high)
        {
            uint mid = (low + high) / 2;
            if (ANDCBits(f.origin, bit + mid * stepBits, 16) < element) low = mid + 1;
            else high = mid;
        }
        if (low >= f.size || ANDCBits(f.origin, bit + low * stepBits, 16) != element) return true;
        bit += low * stepBits + 16;
    }
    if (f.stride == 1) result.x = ANDCBits(f.origin, bit, 8);
    else
    {
        [unroll] for (uint i = 0; i < 4; i++)
            if (4 * i < f.stride) result[i] = ANDCBits(f.origin, bit + i * 32, 32);
    }
    return true;
}

bool ANDCTryRead(ANDCFieldView f, uint element, out float4 value)
{
    uint4 data;
    bool ok = ANDCTryReadBits(f, element, data);
    value = f.scalar >= ANDCTypeFloat32 && f.scalar <= ANDCTypeQuaternion
        ? asfloat(data) : float4(asint(data.x), 0, 0, 0);
    return ok;
}

#endif
