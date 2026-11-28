// Time of day and weather on a generated map, live (Built-in render pipeline, sprites).
// The same steps the generator uses for its cond_* shots (SaveConditions), per map pixel:
//   sun shadows only while the sun is the light -> cloud shadows (land) / cloud reflections (water) -> desaturate
//   -> time tint -> darken -> stepped mist -> window lights (from the light map) -> rain streaks.
// Globals come from DotMapAtmosphere. Per renderer: _Ground (0 object, 1 terrain, 2 road) and _SunlessTex for terrain/roads.
Shader "DotMap/Atmosphere"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite", 2D) = "white" {}
        [PerRendererData] _SunlessTex ("Sprite without sun shadows", 2D) = "white" {}
        [PerRendererData] _Ground ("0 object, 1 terrain, 2 road", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Cull Off ZWrite Off Lighting Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex, _SunlessTex; float _Ground;
            sampler2D _DM_Cloud, _DM_Water, _DM_Lights;
            float4 _DM_Map;      // map centre x, y (world), width, height (native px = units)
            float4 _DM_Clouds;   // shift x, shift y (px), shadow level (1: thin and thick, 2: thick only, 3: none), reflections (0/1)
            float4 _DM_Grade;    // desaturate, time tint amount, darken amount, mist strength
            float4 _DM_TintCol, _DM_DarkCol, _DM_MistCol;
            float4 _DM_Light;    // light strength, sun (1: keep daylight shadows), rain strength, time (s)
            float _DM_On;

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 wpos : TEXCOORD1; };
            v2f vert(appdata_full v)
            {
                v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy;
                o.wpos = mul(unity_ObjectToWorld, v.vertex).xy; return o;
            }
            float hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float level(float r) { return r > 0.75 ? 2 : (r > 0.25 ? 1 : 0); }   // cloud tile: 0 clear, 128 thin, 255 thick

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 day = tex2D(_MainTex, i.uv);
                if (day.a < 0.5) discard;
                if (_DM_On < 0.5) return day;
                // map pixel under this fragment (top-left origin, like the generator)
                float mx = floor(i.wpos.x - _DM_Map.x + _DM_Map.z * 0.5);
                float my = floor(_DM_Map.y - i.wpos.y + _DM_Map.w * 0.5);
                float2 muv = float2((mx + 0.5) / _DM_Map.z, 1 - (my + 0.5) / _DM_Map.w);

                float3 bare = _Ground > 0.5 ? tex2D(_SunlessTex, i.uv).rgb : day.rgb;
                float li = tex2D(_DM_Lights, muv).a;
                float v = li * _DM_Light.x;
                float3 c = (_DM_Light.y < 0.5 || v > 0) ? bare : day.rgb;   // daylight shadows only where the sun is the light

                bool water = _Ground > 0.5 && _Ground < 1.5 && tex2D(_DM_Water, muv).r > 0.5;
                if (water)
                {
                    float2 cuv = frac(float2((mx - _DM_Clouds.x + 97 + 0.5) / 256, 1 - (-my + _DM_Clouds.y + 41 + 0.5) / 256));
                    float lv = level(tex2D(_DM_Cloud, cuv).r);
                    if (lv > 0 && _DM_Clouds.w > 0.5) c = lerp(c, float3(0.541, 0.588, 0.659), lv > 1.5 ? 0.22 : 0.12);
                }
                else
                {
                    float2 cuv = frac(float2((mx - _DM_Clouds.x + 0.5) / 256, 1 - (my - _DM_Clouds.y + 0.5) / 256));
                    float lv = level(tex2D(_DM_Cloud, cuv).r);
                    if (lv >= _DM_Clouds.z) c *= (lv > 1.5 ? 0.8 : 0.88);
                }
                float l = dot(c, float3(0.30, 0.59, 0.11));
                c = lerp(c, float3(l, l, l), _DM_Grade.x);
                c = lerp(c, _DM_TintCol.rgb, _DM_Grade.y);
                c = lerp(c, _DM_DarkCol.rgb, _DM_Grade.z);
                if (_DM_Grade.w > 0)
                {
                    float band = min(3, floor((_DM_Map.w - my) / (_DM_Map.w / 4)));
                    c = lerp(c, _DM_MistCol.rgb, (0.12 + band * 0.08) * _DM_Grade.w);
                }
                if (v > 0)
                {
                    if (li >= 0.99 && _DM_Light.x > 0.3) c = float3(1.0, 0.890, 0.604);   // the lit window itself
                    else
                    {
                        float3 lit = saturate(float3(bare.r * 1.15 + 24.0 / 255, bare.g * 0.98 + 10.0 / 255, bare.b * 0.62));
                        c = lerp(c, lit, min(1, v * 1.25));
                    }
                }
                if (_DM_Light.z > 0 && hash(float2(mx, floor((my - floor(_DM_Light.w * 90)) / 3))) < 0.01 * _DM_Light.z)
                    c = lerp(c, float3(0.663, 0.718, 0.8), 0.45);   // 1px rain streaks, three rows long, falling
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
