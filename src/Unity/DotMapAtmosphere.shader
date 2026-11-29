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
            #pragma target 3.0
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
            // smooth value noise (3 octaves) for the mist banks
            float vnoise(float2 p)
            {
                float2 i = floor(p), f = p - i; f = f * f * (3 - 2 * f);
                float a = hash(i), b = hash(i + float2(1, 0)), c = hash(i + float2(0, 1)), d = hash(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }
            float fbm3(float2 p) { return (vnoise(p) * 0.5 + vnoise(p * 2 + 17.1) * 0.25 + vnoise(p * 4 + 41.7) * 0.125) / 0.875; }
            // stepped mist like MistAmount in DotMapMaker.cs: six steps from 0.12 to 0.36, thicker toward the top, the step
            // edges wandering like fog banks (no straight rows across the map) and drifting slowly with the wind
            float MistAmount(float mx, float my)
            {
                float t = (_DM_Map.w - my) / _DM_Map.w + (fbm3(float2((mx - _DM_Clouds.x * 0.5) * 0.012, my * 0.03)) - 0.5) * 0.35;
                return 0.12 + clamp(floor(t * 6), 0, 5) * 0.048;
            }

            // Rain that lands, drawn on a HALF-pixel grid (2x2 rain dots per map pixel: the one place that breaks the
            // one-pixel-size rule, on purpose, so the rain reads finer than the map). Coordinates below are half pixels.
            // 5x12 cells, one drop per cell (density 0.35 x rain); each second a drop falls 72 half px (36 map px) onto its
            // landing dot as a 1x3 streak (0.4 s), then splashes for 0.25 s in two steps: on water a flat ring (+-1, then
            // +-2 and the four diagonals), on a tree no splash but the leaf dot it hits glints (first step only), elsewhere two
            // droplets (+-1 a row up, then +-2 beside). Water (red) and tree tops (green) are looked up in the water mask at
            // the map pixel under the landing dot. The generator's still rain shots (RainAt in DotMapMaker.cs) use the same
            // timing on whole map pixels with smaller shapes (they can't hold half pixels). 0 nothing, 1 falling, 2 splash.
            #define RCW 5.0
            #define RCH 12.0
            #define RFALL 72.0
            bool Drop(float2 cell, float t, float density, out float lx, out float ly, out float ph)
            {
                lx = cell.x * RCW + floor(hash(cell + 11.13) * RCW); ly = cell.y * RCH + floor(hash(cell + 23.71) * RCH);
                ph = frac(t + hash(cell + 37.37));
                return hash(cell + 0.5) < density;
            }
            float RainAt(float mx, float my, float t, float density)
            {
                float lx, ly, ph; float cx = floor(mx / RCW), cy0 = floor(my / RCH);
                [unroll] for (int k = 0; k < 8; k++)
                {
                    float cy = cy0 + k;
                    if (cy * RCH > my + RFALL) continue;
                    if (!Drop(float2(cx, cy), t, density, lx, ly, ph) || lx != mx || ph >= 0.4) continue;
                    float head = ly - floor((1 - ph / 0.4) * RFALL);
                    if (my <= head && my > head - 3) return 1;
                }
                float ax = floor((mx - 2) / RCW), bx = floor((mx + 2) / RCW), ay = floor((my - 1) / RCH), by = floor((my + 1) / RCH);
                [unroll] for (int a = 0; a < 2; a++)
                    [unroll] for (int b = 0; b < 2; b++)
                    {
                        float2 cell = float2(ax + a, ay + b);
                        if (cell.x > bx || cell.y > by) continue;
                        if (!Drop(cell, t, density, lx, ly, ph) || ph < 0.4 || ph >= 0.65) continue;
                        bool late = ph >= 0.525; float dx = abs(mx - lx), dy = my - ly;
                        float2 luv = float2((floor(lx / 2) + 0.5) / _DM_Map.z, 1 - (floor(ly / 2) + 0.5) / _DM_Map.w);
                        float4 surf = tex2Dlod(_DM_Water, float4(luv, 0, 0));
                        bool wet = surf.r > 0.5;
                        if (!wet && surf.g > 0.5) { if (!late && dx == 0 && dy == 0) return 3; continue; }   // leaves: a glint, no splash
                        bool hit = wet ? (!late ? (dx == 1 && dy == 0) : ((dx == 2 && dy == 0) || (dx == 1 && abs(dy) == 1)))
                                       : (!late ? (dx == 1 && dy == -1) : (dx == 2 && dy == 0));
                        if (hit) return 2;
                    }
                return 0;
            }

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
                    c = lerp(c, _DM_MistCol.rgb, MistAmount(mx, my) * _DM_Grade.w);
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
                if (_DM_Light.z > 0)
                {
                    float hx = floor((i.wpos.x - _DM_Map.x + _DM_Map.z * 0.5) * 2), hy = floor((_DM_Map.y - i.wpos.y + _DM_Map.w * 0.5) * 2);   // half pixels
                    float rd = RainAt(hx, hy, _DM_Light.w, 0.35 * _DM_Light.z);
                    if (rd == 1) c = lerp(c, float3(0.663, 0.718, 0.8), 0.45);        // falling drop
                    else if (rd == 2) c = lerp(c, float3(0.765, 0.812, 0.875), 0.55); // splash where it landed
                    else if (rd == 3) c = saturate(c * 1.3);                           // a wet leaf glints
                }
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
