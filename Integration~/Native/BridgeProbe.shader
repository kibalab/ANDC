Shader "Hidden/TNMC/Integration"
{
    Properties
    {
        _Hash ("Hash", Integer) = 0
        _TNMCSchema ("Schema", 2D) = "black" {}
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
            #include "Packages/com.kibalab.tsmp.tnmc/Shaders/TSMPTNMC.cginc"
            uint _Hash;
            float4 frag(v2f_img input) : SV_Target
            {
                TNMCView v;
                TNMCFieldView f;
                float4 result;
                if (!TSMPTryOpenTNMC(0, 17, _Hash, v) || !TNMCCheckCrc(v)) return 0;
                if (!TNMCTryField(v, 2, f) || !TNMCTryRead(f, (uint)input.pos.x, result)) return 0;
                return float4(result.x, 0, 0, 1);
            }
            ENDHLSL
        }
    }
}
