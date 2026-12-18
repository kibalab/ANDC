#ifndef K13A_TSMP_ANDC
#define K13A_TSMP_ANDC
#include "Packages/com.kibalab.tsmp.core/Shaders/TSMP.cginc"

uint TSMPANDCWord(uint2 origin, uint index)
{
    uint p = origin.y + 4u * index;
    uint lane = (p & 3u) * 8u;
    uint v = TSMPAtlasWord(origin.x, p >> 2u) >> lane;
    if (lane != 0) v |= TSMPAtlasWord(origin.x, (p >> 2u) + 1u) << (32u - lane);
    return v;
}

#define ANDC_WORD(o, w) TSMPANDCWord(o, w)
#include "Packages/com.kibalab.andc/Shaders/ANDCData.cginc"

bool TSMPTryOpenANDC(uint channel, uint networkId, uint hash, out ANDCView data)
{
    TSMPByteView field;
    data = (ANDCView)0;
    if (!TSMPTryGetField(channel, networkId, hash, field) || field.valueType != 8u) return false;
    return ANDCTryOpen(uint2(channel, field.offset), field.length, data);
}
#endif
