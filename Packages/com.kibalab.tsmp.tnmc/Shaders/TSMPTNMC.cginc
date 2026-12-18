#ifndef K13A_TSMP_TNMC
#define K13A_TSMP_TNMC
#include "Packages/com.kibalab.tsmp.core/Shaders/TSMP.cginc"

uint TSMPTNMCWord(uint2 origin, uint index)
{
    uint p = origin.y + 4u * index;
    uint lane = (p & 3u) * 8u;
    uint v = TSMPAtlasWord(origin.x, p >> 2u) >> lane;
    if (lane != 0) v |= TSMPAtlasWord(origin.x, (p >> 2u) + 1u) << (32u - lane);
    return v;
}

#define TNMC3_WORD(o, w) TSMPTNMCWord(o, w)
#include "Packages/com.kibalab.tnmc/Shaders/TNMCData.cginc"

bool TSMPTryOpenTNMC(uint channel, uint networkId, uint hash, out TNMCView data)
{
    TSMPByteView field;
    data = (TNMCView)0;
    if (!TSMPTryGetField(channel, networkId, hash, field) || field.valueType != 8u) return false;
    return TNMCTryOpen(uint2(channel, field.offset), field.length, data);
}
#endif
