Shader "TNMC/Decode Pose"
{
    Properties
    {
        _MainTex ("Packet", 2D) = "black" {}
        _TNMCWeights ("Decoder", 2D) = "black" {}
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
            #include "TNMC.cginc"

            float4 frag(v2f_img input) : SV_Target
            {
                uint w, h;
                _MainTex.GetDimensions(w, h);
                if (h != 1 || !TNMCMatches(w * 4)) return 0;
                float3 position;
                float4 rotation;
                if (!TNMCReadRoot(position, rotation)) return 0;
                uint pixel = (uint)input.pos.x;
                if (pixel == 0) return float4(position, 1);
                if (pixel == 1) return rotation;
                uint id;
                if (!TNMCReadJoint(pixel - 2, id, rotation)) return 0;
                return rotation;
            }
            ENDHLSL
        }
    }
}
