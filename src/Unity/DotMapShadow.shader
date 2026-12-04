// Drop shadow for things moving on a generated map (DotMapWalkers): darkens whatever is already drawn under it, like
// the generator's own object shadows (ground x 0.7). It only shows while the sun is the light: DotMapAtmosphere's
// _DM_Light.y (sun: 0 at night and in rain, less as it grows dark) fades it; with the effects off (_DM_On = 0) it always shows.
Shader "DotMap/Shadow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Shape", 2D) = "white" {}
        _Mul ("Darken to", Range(0, 1)) = 0.7
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off ZWrite Off Lighting Off
        Blend DstColor Zero   // multiply the colour underneath
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float _Mul;
            float4 _DM_Light; float _DM_On;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata_full v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy; return o; }
            fixed4 frag(v2f i) : SV_Target
            {
                if (tex2D(_MainTex, i.uv).a < 0.5) discard;
                if (_DM_On > 0.5 && _DM_Light.y < 0.01) discard;   // no sun, no shadow
                float m = _DM_On > 0.5 ? lerp(1, _Mul, _DM_Light.y) : _Mul;   // fainter as it grows dark, like the objects' shadows
                return fixed4(m, m, m, 1);
            }
            ENDCG
        }
    }
}
