// Lantern light around a walker (DotMapWalkers): brightens and warms whatever is already drawn under it, in the stepped
// bands painted into the shape's red channel (pixel art: no smooth falloff). Strength follows the window lights:
// DotMapAtmosphere's _DM_Light.x (0 in clear daylight, about half at dusk, full at night and in rain).
Shader "DotMap/Glow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Bands (red)", 2D) = "white" {}
        _Warm ("Warm boost at full strength", Color) = (0.55, 0.38, 0.1, 1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off ZWrite Off Lighting Off
        Blend DstColor One   // result = under * (1 + boost): lighter and warmer, never a flat colour
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _Warm;
            float4 _DM_Light; float _DM_On;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata_full v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy; return o; }
            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 t = tex2D(_MainTex, i.uv);
                float k = (_DM_On > 0.5 ? _DM_Light.x : 0) * t.r;
                if (t.a < 0.5 || k <= 0.01) discard;
                return fixed4(_Warm.rgb * k, 1);
            }
            ENDCG
        }
    }
}
