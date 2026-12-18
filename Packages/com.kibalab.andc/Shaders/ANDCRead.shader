Shader "ANDC/Read Field"
{
    Properties
    {
        _ANDCPacket ("Packet", 2D) = "black" {}
        _ANDCSchema ("Schema", 2D) = "black" {}
        _Field ("Field", Integer) = 0
        _PacketBytes ("Compact Packet Bytes", Integer) = 0
    }
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "ANDCData.cginc"

            int _Field;
            int _PacketBytes;

            float4 frag(v2f_img input) : SV_Target
            {
                uint width, height;
                _ANDCPacket.GetDimensions(width, height);
                if (width < 4 || height != 1) return 0;
                uint length = _PacketBytes > 0 ? (uint)_PacketBytes : ANDCTextureWord(0, 3) & 65535u;
                ANDCView view;
                if (length > width * 4 || !ANDCTryOpen(0, length, view)) return 0;
                if (_Field < 0) return ANDCCheckCrc(view) ? 1 : 0;
                ANDCFieldView field;
                if (!ANDCTryField(view, _Field, field)) return 0;
                float4 value;
                if (!ANDCTryRead(field, (uint)input.pos.x, value)) return 0;
                return value;
            }
            ENDHLSL
        }
    }
}
