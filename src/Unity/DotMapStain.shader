// A fire's dark stain on a building (DotMapWalkers.Raid): the building's own shape, darkened in blotches (a stepped
// multiply, no soft edges: pixel art). _Amount 1 = the whole stain, shrinking to 0 as the house is mended; _Seed moves
// the blotches per building.
Shader "DotMap/Stain"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite", 2D) = "white" {}
        [PerRendererData] _Amount ("How much of the stain is left (0..1)", Float) = 1
        [PerRendererData] _Seed ("Blotch offset", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off ZWrite Off Lighting Off
        Blend DstColor Zero   // result = under * colour: darker, the building's own colours kept
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float _Amount, _Seed;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 wpos : TEXCOORD1; };
            v2f vert(appdata_full v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy; o.wpos = mul(unity_ObjectToWorld, v.vertex).xy; return o; }
            float hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float vnoise(float2 p)
            {
                float2 i = floor(p), f = p - i; f = f * f * (3 - 2 * f);
                return lerp(lerp(hash(i), hash(i + float2(1, 0)), f.x), lerp(hash(i + float2(0, 1)), hash(i + float2(1, 1)), f.x), f.y);
            }
            fixed4 frag(v2f i) : SV_Target
            {
                if (tex2D(_MainTex, i.uv).a < 0.5 || _Amount <= 0.001) discard;
                float2 p = floor(i.wpos) + _Seed;
                float n = vnoise(p * 0.22) * 0.75 + hash(p) * 0.25;
                if (n < 1 - 0.5 * _Amount) discard;                        // about half the building at the start
                return n > 1 - 0.22 * _Amount ? fixed4(0.42, 0.38, 0.34, 1) : fixed4(0.62, 0.58, 0.54, 1);   // two steps: soot and smoke
            }
            ENDCG
        }
    }
}
