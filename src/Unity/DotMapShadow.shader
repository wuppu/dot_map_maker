// Drop shadow for things moving on a generated map (DotMapWalkers): darkens whatever is already drawn under it, like
// the generator's own object shadows (ground x 0.7). It only shows while the sun is the light: DotMapAtmosphere's
// _DM_Light.y (sun: 0 at night and in rain, less as it grows dark) fades it; with the effects off (_DM_On = 0) it always shows.
// It is a translucent film (alpha blended): DotMapAtmosphere's shadow colour with translucentShadows (_DM_ShadowTint), else
// black at 1 - _Mul, which is the same as multiplying by _Mul.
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
        Blend SrcAlpha OneMinusSrcAlpha   // a translucent film over the colour underneath
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float _Mul;
            float4 _DM_Light; float _DM_On; float4 _DM_ShadowTint;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata_full v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy; return o; }
            fixed4 frag(v2f i) : SV_Target
            {
                if (tex2D(_MainTex, i.uv).a < 0.5) discard;
                if (_DM_On > 0.5 && _DM_Light.y < 0.01) discard;   // no sun, no shadow
                float4 film = _DM_ShadowTint.a > 0 ? _DM_ShadowTint : float4(0, 0, 0, 1 - _Mul);
                float k = _DM_On > 0.5 ? _DM_Light.y : 1;   // fainter as it grows dark, like the objects' shadows
                return fixed4(film.rgb, film.a * k);
            }
            ENDCG
        }
    }
}
