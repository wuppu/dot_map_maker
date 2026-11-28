// The lantern a walker carries (DotMapWalkers): one bright pixel, lit like a window when the lamps are on
// (DotMapAtmosphere's _DM_Light.x above 0.3, the same rule that turns windows bright yellow), gone otherwise.
Shader "DotMap/Lantern"
{
    Properties
    {
        [PerRendererData] _MainTex ("Shape", 2D) = "white" {}
        _Lit ("Lit colour", Color) = (1, 0.890, 0.604, 1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off ZWrite Off Lighting Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _Lit;
            float4 _DM_Light; float _DM_On;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata_full v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy; return o; }
            fixed4 frag(v2f i) : SV_Target
            {
                if (tex2D(_MainTex, i.uv).a < 0.5) discard;
                if (_DM_On < 0.5 || _DM_Light.x <= 0.3) discard;
                return fixed4(_Lit.rgb, 1);
            }
            ENDCG
        }
    }
}
