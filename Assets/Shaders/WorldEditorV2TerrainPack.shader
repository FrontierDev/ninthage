Shader "Hidden/NinthAge/WorldEditorV2/PackHeightmap"
{
    Properties { _MainTex ("Heightmap", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 frag(v2f_img i) : SV_Target
            {
                return PackHeightmap(saturate(tex2D(_MainTex, i.uv).r) * 0.5);
            }
            ENDCG
        }
    }
}
