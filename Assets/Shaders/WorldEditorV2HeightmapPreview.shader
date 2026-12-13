Shader "Hidden/NinthAge/WorldEditorV2/HeightmapPreview"
{
    Properties { _MainTex ("Elevation", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _UVScaleOffset;
            float4 _SampleStep;
            float _MinHeight, _HeightRange, _SeaLevel, _ContourInterval, _Hillshade;
            float4 frag(v2f_img i) : SV_Target
            {
                float2 uv = i.uv * _UVScaleOffset.xy + _UVScaleOffset.zw;
                float h = tex2D(_MainTex, uv).r;
                float y = _MinHeight + h * _HeightRange;
                float3 low = float3(0.24, 0.40, 0.23);
                float3 high = float3(0.84, 0.82, 0.72);
                float3 col = lerp(low, high, saturate(h));
                bool isWater = y <= _SeaLevel;
                if (isWater) col = float3(0.13, 0.29, 0.40);
                float dx = (tex2D(_MainTex, uv + float2(_SampleStep.x,0)).r
                    - tex2D(_MainTex, uv - float2(_SampleStep.x,0)).r)
                    * _HeightRange / max(0.001, 2 * _SampleStep.z);
                float dz = (tex2D(_MainTex, uv + float2(0,_SampleStep.y)).r
                    - tex2D(_MainTex, uv - float2(0,_SampleStep.y)).r)
                    * _HeightRange / max(0.001, 2 * _SampleStep.w);
                float3 n = normalize(float3(-dx, 1, -dz));
                float shade = 0.55 + 0.45 * saturate(dot(n, normalize(float3(-0.5,1,0.5))));
                col *= lerp(1.0, shade, _Hillshade);
                if (_ContourInterval > 0 && !isWater)
                {
                    float q = y / _ContourInterval;
                    float dist = abs(frac(q + 0.5) - 0.5);
                    float aa = max(fwidth(q), 0.0001);
                    col *= 1 - 0.45 * (1 - smoothstep(0, aa, dist)) * (1-saturate(aa));
                }
                return float4(col,1);
            }
            ENDCG
        }
    }
}
