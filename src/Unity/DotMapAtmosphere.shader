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

            sampler2D _MainTex, _SunlessTex; float _Ground; float4 _MainTex_TexelSize;
            sampler2D _DM_Cloud, _DM_Water, _DM_Lights;
            sampler2D _DM_Burn; float _DM_BurnOn;   // the fire map (DotMapWalkers.UpdateBurnMap): r a burning building's box, g its light's reach, b its flicker phase
            sampler2D _DM_LightsSoft; float _DM_Smooth;   // soft lights (DotMapAtmosphere.smoothLights): the light map blurred, read at the fragment's own position
            float4 _DM_Map;      // map centre x, y (world), width, height (native px = units)
            float4 _DM_Clouds;   // shift x, shift y (px), shadow level (1: thin and thick, 2: thick only, 3: none), reflections (0/1)
            float4 _DM_Grade;    // desaturate, time tint amount, darken amount, mist strength
            float4 _DM_TintCol, _DM_DarkCol, _DM_MistCol;
            float4 _DM_ShadowTint;   // translucent shadows (DotMapAtmosphere.translucentShadows): the film's colour, alpha its strength (0: the made colours)
            float4 _DM_Light;    // light strength, sun (how strong daylight shadows show, 0..1 in quarters), rain strength, time (s)
            float4 _DM_Snow;     // snow strength, night (1: the cold cast is darker)
            float _DM_On;

            // the vertex colour carries an object's foot (r, g: its map position / the map size) and what it is (b: 0.8 building,
            // 0.4 tree, anything else: neither); DotMapLayers sets it, the rest of the shader never shows it
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 wpos : TEXCOORD1; float4 col : COLOR; };
            v2f vert(appdata_full v)
            {
                v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy;
                o.wpos = mul(unity_ObjectToWorld, v.vertex).xy; o.col = v.color; return o;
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

            // ---- a fallen village turning to ruin (DotMapRuins, user choice: exactly like the ruined village, spreading from
            // its houses over the days). _DM_RuinMask per map pixel: g = when the ruin reaches it (0..1, the houses first),
            // b = how far (1 dry through, 0.5 faded), a = the village's slot; _DM_RuinProg[slot] = how far it has spread.
            // The colours are the generator's own rules: DryGround / Faded, the withered trees' six browns, a ruin's boarded
            // windows, roof holes, moss and five grey-browns (DotMapMaker.cs). An object turns whole, by its foot.
            sampler2D _DM_RuinMask; float _DM_RuinOn; float _DM_RuinProg[32];
            float luma(float3 c) { return c.r * 0.3 + c.g * 0.59 + c.b * 0.11; }
            float3 dryOf(float3 c) { float l = luma(c); return min(1, float3(l * 1.08, l * 0.96, l * 0.78)); }
            float3 DryGround(float3 c) { float3 d = dryOf(c); return (d + (c - d) * 0.15) * 0.94; }
            float3 Faded(float3 c) { float3 d = dryOf(c); return (d + (c - d) * 0.6) * 0.94; }
            float3 Withered(float3 c)
            {
                float3 f = Faded(c); float l = luma(f);
                float3 t[6] = { float3(46,37,32), float3(70,55,43), float3(95,74,55), float3(121,95,71), float3(147,120,93), float3(172,147,119) };
                float3 best = t[0] / 255; float bd = 9;
                for (int k = 0; k < 6; k++) { float3 tc = t[k] / 255; float d = abs(luma(tc) - l); if (d < bd) { bd = d; best = tc; } }
                return best;
            }
            float3 RuinBuilding(float3 c, float2 uv, float mx, float my)
            {
                if (abs(c.r - 0.188) < 0.02 && abs(c.g - 0.180) < 0.02 && abs(c.b - 0.161) < 0.02) return float3(74, 59, 44) / 255;   // boarded up
                float ty = _MainTex_TexelSize.y;
                bool roofEdge = tex2D(_MainTex, uv + float2(0, ty)).a < 0.5;
                bool upper = tex2D(_MainTex, uv + float2(0, ty * 5)).a < 0.5;                    // near the roof's top
                bool low = tex2D(_MainTex, uv - float2(0, ty * 3)).a < 0.5;                      // the bottom rows
                if (upper && !roofEdge && hash(float2(mx, my) + 61.1) < 0.12) return float3(43, 39, 35) / 255;   // a hole in the roof
                if ((low || roofEdge) && hash(float2(mx, my) + 61.2) < 0.18) return float3(86, 101, 63) / 255;  // moss
                float l = luma(c) * 0.88;
                float3 t[5] = { float3(54,50,45), float3(77,71,64), float3(102,95,85), float3(128,120,107), float3(155,146,132) };
                float3 best = t[0] / 255; float bd = 9;
                for (int k = 0; k < 5; k++) { float3 tc = t[k] / 255; float d = abs(luma(tc) - l); if (d < bd) { bd = d; best = tc; } }
                return best;
            }
            // the ruin's look for this fragment, or the colour as it is
            float3 Ruined(float3 c, float2 uv, float mx, float my, float4 col, bool isWater)
            {
                bool bld = col.b > 0.7 && col.b < 0.9, tre = col.b > 0.3 && col.b < 0.5;
                float2 at = _Ground > 0.5 ? float2(mx, my) : ((bld || tre) ? floor(col.rg * _DM_Map.zw) : float2(-9, -9));
                if (at.x < 0) return c;
                float4 rm = tex2D(_DM_RuinMask, float2((at.x + 0.5) / _DM_Map.z, 1 - (at.y + 0.5) / _DM_Map.w));
                int slot = (int)round(rm.a * 255);
                if (slot <= 0 || slot >= 32 || rm.g > _DM_RuinProg[slot]) return c;
                if (_Ground > 0.5) return isWater ? c : (rm.b > 0.75 ? DryGround(c) : Faded(c));
                return tre ? Withered(c) : RuinBuilding(c, uv, mx, my);
            }
            // stepped mist like MistAmount in DotMapMaker.cs: six steps from 0.12 to 0.36, thicker toward the top, the step
            // edges wandering like fog banks (no straight rows across the map) and drifting slowly with the wind; on top,
            // patches of thick haze (user choice: stretches where it is all milky), big soft-edged blobs in two steps
            // (+0.11, +0.22), drifting with the wind a little faster than the banks
            float MistAmount(float mx, float my)
            {
                float t = (_DM_Map.w - my) / _DM_Map.w + (fbm3(float2((mx - _DM_Clouds.x * 0.5) * 0.012, my * 0.03)) - 0.5) * 0.35;
                float p = fbm3(float2((mx - _DM_Clouds.x * 0.8) * 0.006 + 31.7, (my + _DM_Clouds.x * 0.15) * 0.009 + 5.3));
                float patch = p > 0.6 ? 0.22 : (p > 0.52 ? 0.11 : 0);
                return 0.12 + clamp(floor(t * 6), 0, 5) * 0.048 + patch;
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
            // tone: the drop's own colour (0..3, from its cell, like RainTones in DotMapMaker.cs); seg: 0 head .. 2 tail;
            // size: the drop's streak length in half px (1 tiny 40 %, 2 small 35 %, 3 normal 25 %, from its cell). A tiny
            // drop makes no splash, a small one only the first step.
            float DropSize(float2 cell) { float u = hash(cell + 83.3); return u < 0.4 ? 1 : (u < 0.75 ? 2 : 3); }
            float RainAt(float mx, float my, float t, float density, out float tone, out float seg, out float size)
            {
                float lx, ly, ph; float cx = floor(mx / RCW), cy0 = floor(my / RCH); tone = 0; seg = 0; size = 3;
                [unroll] for (int k = 0; k < 8; k++)
                {
                    float cy = cy0 + k;
                    if (cy * RCH > my + RFALL) continue;
                    if (!Drop(float2(cx, cy), t, density, lx, ly, ph) || lx != mx || ph >= 0.4) continue;
                    float head = ly - floor((1 - ph / 0.4) * RFALL), len = DropSize(float2(cx, cy));
                    if (my <= head && my > head - len) { tone = floor(hash(float2(cx, cy) + 51.9) * 4); seg = head - my; size = len; return 1; }
                }
                float ax = floor((mx - 2) / RCW), bx = floor((mx + 2) / RCW), ay = floor((my - 1) / RCH), by = floor((my + 1) / RCH);
                [unroll] for (int a = 0; a < 2; a++)
                    [unroll] for (int b = 0; b < 2; b++)
                    {
                        float2 cell = float2(ax + a, ay + b);
                        if (cell.x > bx || cell.y > by) continue;
                        if (!Drop(cell, t, density, lx, ly, ph) || ph < 0.4 || ph >= 0.65) continue;
                        bool late = ph >= 0.525; float dx = abs(mx - lx), dy = my - ly; float dsz = DropSize(cell);
                        if (dsz < 1.5 || (dsz < 2.5 && late)) continue;   // tiny drops don't splash, small ones only briefly
                        float2 luv = float2((floor(lx / 2) + 0.5) / _DM_Map.z, 1 - (floor(ly / 2) + 0.5) / _DM_Map.w);
                        float4 surf = tex2Dlod(_DM_Water, float4(luv, 0, 0));
                        bool wet = surf.r > 0.5;
                        if (!wet && surf.g > 0.5) { if (!late && dx == 0 && dy == 0) return 3; continue; }   // leaves: a glint, no splash
                        bool hit = wet ? (!late ? (dx == 1 && dy == 0) : ((dx == 2 && dy == 0) || (dx == 1 && abs(dy) == 1)))
                                       : (!late ? (dx == 1 && dy == -1) : (dx == 2 && dy == 0));
                        if (hit) { tone = floor(hash(cell + 51.9) * 4); size = dsz; return wet ? 4 : 2; }
                    }
                return 0;
            }

            // Snow, like the rain on the half-pixel grid but slow (SnowAt in DotMapMaker.cs is the whole-pixel still version):
            // 8x16 half-px cells, one flake per cell (density 0.3 x snow), a 3 s cycle; for 80 % of it the flake drifts down
            // 48 half px swaying one half px left and right, then rests on its landing dot (dimmer) - not on open water,
            // where it melts. A third of the flakes are 2x2 half px. 0 nothing, 1 falling, 2 resting. tone 0..2.
            #define SCW 8.0
            #define SCH 16.0
            #define SFALL 48.0
            float SnowAt(float mx, float my, float t, float density, out float tone)
            {
                tone = 0;
                float cx0 = floor((mx - 2) / SCW), cy0 = floor(my / SCH);
                [unroll] for (int a = 0; a < 2; a++)
                    [unroll] for (int k = 0; k < 5; k++)
                    {
                        float2 cell = float2(cx0 + a, cy0 + k);
                        if (cell.y * SCH > my + SFALL + SCH) continue;
                        if (hash(cell + 3.3) >= density) continue;
                        float lx = cell.x * SCW + floor(hash(cell + 13.7) * SCW), ly = cell.y * SCH + floor(hash(cell + 29.1) * SCH);
                        float ph = frac(t / 3 + hash(cell + 41.9));
                        bool big = hash(cell + 57.3) < 0.33;
                        float fx, fy, kind2;
                        if (ph < 0.8)
                        {
                            float sw = fmod(floor(ph * 6 + hash(cell + 61.7) * 4), 4);   // sway: 0, +1, 0, -1
                            fx = lx + (sw == 1 ? 1 : (sw == 3 ? -1 : 0)); fy = ly - floor((1 - ph / 0.8) * SFALL); kind2 = 1;
                        }
                        else
                        {
                            float2 luv = float2((floor(lx / 2) + 0.5) / _DM_Map.z, 1 - (floor(ly / 2) + 0.5) / _DM_Map.w);
                            if (tex2Dlod(_DM_Water, float4(luv, 0, 0)).r > 0.5) continue;   // melts on the water
                            fx = lx; fy = ly; kind2 = 2;
                        }
                        bool hit = big ? (mx >= fx && mx <= fx + 1 && my >= fy - 1 && my <= fy) : (mx == fx && my == fy);
                        if (hit) { tone = floor(hash(cell + 71.1) * 3); return kind2; }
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
                if (_DM_RuinOn > 0.5)
                {
                    bool wtr = _Ground > 0.5 && _Ground < 1.5 && tex2D(_DM_Water, muv).r > 0.5;
                    day.rgb = Ruined(day.rgb, i.uv, mx, my, i.col, wtr); bare = Ruined(bare, i.uv, mx, my, i.col, wtr);
                }
                float li = tex2D(_DM_Lights, muv).a;   // as made: the window pixel itself is li 1
                float ls = li;
                if (_DM_Smooth > 0.5)
                {
                    float2 fuv = float2((i.wpos.x - _DM_Map.x + _DM_Map.z * 0.5) / _DM_Map.z, 1 - (_DM_Map.y - i.wpos.y + _DM_Map.w * 0.5) / _DM_Map.w);
                    ls = tex2D(_DM_LightsSoft, fuv).a; if (ls < 0.01) ls = 0;   // (the faint tail stays dark: no sun shadow lifted there)
                }
                float v = ls * _DM_Light.x;
                // a building on fire: its windows and doors shine in the fire's colours and its light on the ground turns
                // orange, both flickering (each building its own phase)
                float4 bm = _DM_BurnOn > 0.5 ? tex2D(_DM_Burn, muv) : float4(0, 0, 0, 0);
                float fl = 1;
                if (bm.g > 0.5)
                {
                    float t = _DM_Light.w, ph = bm.b * 61.0;
                    fl = saturate(0.5 + 0.5 * sin(t * 9.3 + ph) * cos(t * 5.1 + ph * 1.7) + 0.25 * sin(t * 23.0 + ph * 3.1));
                }
                // soft lights: a window's light breathes a little, like a small fire (user choice: faintly), the same over a
                // house's pool (a slow noise of about 11 px drifting with time)
                float wf = 1;
                if (_DM_Smooth > 0.5 && v > 0 && bm.g < 0.5) { wf = 1 - 0.2 * vnoise(float2(mx, my) * 0.09 + float2(_DM_Light.w * 1.7, _DM_Light.w * 1.1)); v *= wf; }
                // translucent shadows: where the made ground has a daylight shadow, a dark film over the ground without it
                float3 shaded = day.rgb;
                if (_DM_ShadowTint.a > 0 && _Ground > 0.5)
                {
                    float3 dd = abs(day.rgb - bare);
                    if (max(dd.r, max(dd.g, dd.b)) > 0.002) shaded = lerp(bare, _DM_ShadowTint.rgb, _DM_ShadowTint.a);
                }
                float3 c = v > 0 ? bare : lerp(bare, shaded, _DM_Light.y);   // daylight shadows only where the sun is the light, fainter as it grows dark

                // settled snow (SnowCover in DotMapMaker.cs is the same rule): a pixel turns white once the cover passes
                // its own threshold. Tops of objects (nothing of the sprite right above) go first, then the ground in
                // patches (low noise + grain), the roads later (trodden), the rest of an object only in deep snow; never
                // open water or a window. Two tones: lit and shade. The grade below darkens it at night like the rest.
                if (_DM_Snow.z > 0.001)
                {
                    bool openWater = _Ground > 0.5 && _Ground < 1.5 && tex2D(_DM_Water, muv).r > 0.5;
                    bool window = abs(day.r - 0.188) < 0.02 && abs(day.g - 0.180) < 0.02 && abs(day.b - 0.161) < 0.02;
                    if (!openWater && !window)
                    {
                        float n = vnoise(float2(mx, my) * 0.12) * 0.85 + hash(float2(mx, my) + 7.7) * 0.15;
                        float need;
                        if (_Ground > 0.5) need = _Ground > 1.5 ? 0.4 : 0.1;
                        else
                        {
                            bool top = tex2D(_MainTex, i.uv + float2(0, _MainTex_TexelSize.y)).a < 0.5;
                            bool tree = tex2D(_DM_Water, muv).g > 0.5;   // a tree top (green in the water mask)
                            need = top ? (tree ? 0.3 : -0.2) : 0.75;     // roofs first, tree crowns later, the rest only in deep snow
                        }
                        if (n * 0.85 + need < _DM_Snow.z)
                        {
                            float3 snow = n > 0.5 || need < 0 ? float3(0.933, 0.953, 0.973) : float3(0.827, 0.863, 0.902);
                            c = snow; bare = snow;
                        }
                    }
                }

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
                if (_DM_Snow.x > 0) c = lerp(c, _DM_Snow.y > 0.5 ? float3(0.227, 0.271, 0.345) : float3(0.875, 0.902, 0.933), 0.12 * _DM_Snow.x);   // a cold, pale cast
                if (v > 0)
                {
                    if (li >= 0.99 && _DM_Light.x > 0.3) c = bm.r > 0.5 ? lerp(float3(0.80, 0.24, 0.06), float3(1.0, 0.80, 0.32), fl) : float3(1.0, 0.890, 0.604);   // the lit window itself (on fire: the flames' colours)
                    else if (bm.g > 0.5)
                    {
                        float3 lit = saturate(float3(bare.r * 1.35 + 44.0 / 255, bare.g * 0.78 + 8.0 / 255, bare.b * 0.32));   // fire light: deep orange
                        c = lerp(c, lit, min(1, v * 1.25 * (0.65 + 0.35 * fl)));
                    }
                    else
                    {
                        float3 lit = saturate(float3(bare.r * 1.15 + 24.0 / 255, bare.g * 0.98 + 10.0 / 255, bare.b * 0.62));
                        c = lerp(c, lit, min(1, v * 1.25));
                    }
                    // and a faint glow added round it, strongest by the window (soft lights only; the window pixel keeps its colour)
                    if (_DM_Smooth > 0.5 && li < 0.99) c = saturate(c + (bm.g > 0.5 ? float3(0.12, 0.05, 0.01) * fl : float3(0.07, 0.045, 0.012) * wf) * ls * ls * _DM_Light.x);
                }
                if (_DM_Light.z > 0)
                {
                    float hx = floor((i.wpos.x - _DM_Map.x + _DM_Map.z * 0.5) * 2), hy = floor((_DM_Map.y - i.wpos.y + _DM_Map.w * 0.5) * 2);   // half pixels
                    float tone, seg, dsize;
                    float rd = RainAt(hx, hy, _DM_Light.w, 0.35 * _DM_Light.z, tone, seg, dsize);
                    if (rd == 1 || rd == 2 || rd == 4)
                    {
                        // each drop its own tone (pale blue-grey, steel blue, silver, teal-grey); a splash a lighter one, on
                        // water cooler; near a lamp or window it catches the warm light. Streak: bright head, fading tail.
                        float3 dc = tone < 0.5 ? float3(0.663, 0.718, 0.8) : tone < 1.5 ? float3(0.561, 0.651, 0.769) : tone < 2.5 ? float3(0.831, 0.867, 0.910) : float3(0.624, 0.737, 0.737);
                        if (rd == 2) dc = saturate(dc * 1.15);
                        if (rd == 4) dc = float3(0.788, 0.878, 0.910);
                        if (v > 0) dc = lerp(dc, float3(1.0, 0.812, 0.502), min(1, v * 1.2));
                        c = lerp(c, dc, (rd == 1 ? (seg < 0.5 ? 0.55 : seg < 1.5 ? 0.42 : 0.3) : rd == 4 ? 0.6 : 0.5) * (dsize < 1.5 ? 0.75 : dsize < 2.5 ? 0.88 : 1));   // smaller drops a little fainter
                    }
                    else if (rd == 3) c = saturate(c * 1.3);                           // a wet leaf glints
                }
                if (_DM_Snow.x > 0)
                {
                    float hx = floor((i.wpos.x - _DM_Map.x + _DM_Map.z * 0.5) * 2), hy = floor((_DM_Map.y - i.wpos.y + _DM_Map.w * 0.5) * 2);   // half pixels
                    float stone;
                    float sn = SnowAt(hx, hy, _DM_Light.w, 0.3 * _DM_Snow.x, stone);
                    if (sn > 0)
                    {
                        // white, pale blue or silver; warm by a lamp or window; a resting flake a little dimmer
                        float3 fc = stone < 0.5 ? float3(0.957, 0.969, 0.984) : stone < 1.5 ? float3(0.867, 0.910, 0.957) : float3(0.788, 0.831, 0.878);
                        if (v > 0) fc = lerp(fc, float3(1.0, 0.851, 0.627), min(1, v * 1.2));
                        c = lerp(c, fc, sn == 1 ? 0.85 : 0.6);
                    }
                }
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
