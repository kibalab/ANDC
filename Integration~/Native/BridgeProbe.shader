Shader "Hidden/ANDC/Integration"
{
    Properties
    {
        _Hash ("Hash", Integer) = 0
        _ANDCSchema ("Schema", 2D) = "black" {}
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
            #include "Packages/com.kibalab.tsmp.andc/Shaders/TSMPANDC.cginc"
            uint _Hash;
            float4 frag(v2f_img input) : SV_Target
            {
                ANDCView v;
                ANDCFieldView f;
                float4 result;
                if (!TSMPTryOpenANDC(0, 17, _Hash, v) || !ANDCCheckCrc(v)) return 0;
                if (!ANDCTryField(v, 2, f) || !ANDCTryRead(f, (uint)input.pos.x, result)) return 0;
                return float4(result.x, 0, 0, 1);
            }
            ENDHLSL
        }
    }
}
