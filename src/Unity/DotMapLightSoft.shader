// Soft window lights (user choice: lights and shadows may break the pixel rules): DotMapAtmosphere blurs the light map
// (its alpha, one value per map pixel) into a render texture of the map's size, read bilinearly by DotMap/Atmosphere at
// the fragment's own position, so the stepped pools become smooth glows. A gaussian (sigma 1.3 map px, 9 taps) in two
// passes: 0 across (source: the light map, one sample per map pixel centre), 1 down (source: pass 0's result).
// _Size: the map's width, height (native px).
Shader "DotMap/LightSoft"
{
    Properties { _MainTex ("Light map", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #include "UnityCG.cginc"
        #pragma target 3.0
        sampler2D _MainTex; float4 _Size;
        static const float Wt[5] = { 0.30722, 0.22845, 0.09392, 0.02135, 0.00267 };   // exp(-k^2 / (2 * 1.3^2)), summing to 1 over -4..4
        struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        v2f vert(appdata_img v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord; return o; }
        float Blur(float2 uv, float2 step)
        {
            // the map pixel this texel is the centre of, then its neighbours' centres along `step`
            float2 p = (floor(uv * _Size.xy) + 0.5) / _Size.xy;
            float a = tex2Dlod(_MainTex, float4(p, 0, 0)).a * Wt[0];
            [unroll] for (int k = 1; k <= 4; k++)
                a += (tex2Dlod(_MainTex, float4(p + step * k, 0, 0)).a + tex2Dlod(_MainTex, float4(p - step * k, 0, 0)).a) * Wt[k];
            return a;
        }
        ENDCG
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            fixed4 frag(v2f i) : SV_Target { float a = Blur(i.uv, float2(1.0 / _Size.x, 0)); return fixed4(a, a, a, a); }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            fixed4 frag(v2f i) : SV_Target { float a = Blur(i.uv, float2(0, 1.0 / _Size.y)); return fixed4(a, a, a, a); }
            ENDCG
        }
    }
}
