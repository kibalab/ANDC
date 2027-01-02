Shader "Hidden/ANDC/Pose Replay"
{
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
            #include "Packages/com.kibalab.andc/Shaders/ANDCData.cginc"

            float4 frag(v2f_img input) : SV_Target
            {
                uint2 row = uint2(0, input.pos.y);
                ANDCView view;
                ANDCFieldView field;
                float4 value;
                if (!ANDCTryOpen(row + uint2(1, 0), ANDCTextureWord(row, 0), view)) return 0;
                if (!ANDCTryField(view, 2, field)) return 0;
                if (!ANDCTryRead(field, (uint)input.pos.x, value)) return 0;
                return value;
            }
            ENDHLSL
        }
    }
}
