Shader "TNMC/Read Field"
{
    Properties
    {
        _TNMCPacket ("Packet", 2D) = "black" {}
        _TNMCSchema ("Schema", 2D) = "black" {}
        _Field ("Field", Integer) = 0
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
            #include "TNMCData.cginc"

            int _Field;

            float4 frag(v2f_img input) : SV_Target
            {
                uint width, height;
                _TNMCPacket.GetDimensions(width, height);
                if (width < 5 || height != 1) return 0;
                uint length = TNMCTextureWord(0, 3) & 65535u;
                TNMCView view;
                if (length > width * 4 || !TNMCTryOpen(0, length, view)) return 0;
                if (_Field < 0) return TNMCCheckCrc(view) ? 1 : 0;
                TNMCFieldView field;
                if (!TNMCTryField(view, _Field, field)) return 0;
                float4 value;
                if (!TNMCTryRead(field, (uint)input.pos.x, value)) return 0;
                return value;
            }
            ENDHLSL
        }
    }
}
