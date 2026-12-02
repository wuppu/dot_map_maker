// A building's shape in one flat colour (DotMapHighlight): drawn four times, one map pixel left, right, up and down,
// just behind the building itself, it makes a one-pixel ring around it. No blending (pixel art): a pixel is the colour
// or nothing; the highlight blinks by switching on and off.
Shader "DotMap/Highlight"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite", 2D) = "white" {}
        _Color ("Colour", Color) = (1, 0.86, 0.4, 1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off ZWrite Off Lighting Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _Color;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata_full v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy; return o; }
            fixed4 frag(v2f i) : SV_Target
            {
                if (tex2D(_MainTex, i.uv).a < 0.5) discard;
                return fixed4(_Color.rgb, 1);
            }
            ENDCG
        }
    }
}
