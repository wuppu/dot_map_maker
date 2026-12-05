// Shared by DotMap/Atmosphere (every layer of the map) and DotMap/Weather (the rain and falling snow, drawn once over the
// whole map by DotMapAtmosphere's quad above everything): the globals both read, the hash, the light on a map pixel and
// the rain and snow cells. One copy, so both shaders work them out with the very same code.
#ifndef DOTMAP_WEATHER_INCLUDED
#define DOTMAP_WEATHER_INCLUDED

sampler2D _DM_Water, _DM_Lights;
sampler2D _DM_Burn; float _DM_BurnOn;   // the fire map (DotMapWalkers.UpdateBurnMap): r a burning building's box, g its light's reach, b its flicker phase
sampler2D _DM_LightsSoft; float _DM_Smooth;   // soft lights (DotMapAtmosphere.smoothLights): the light map blurred, read at the fragment's own position
float4 _DM_Map;      // map centre x, y (world), width, height (native px = units)
float4 _DM_Light;    // light strength, sun (how strong daylight shadows show, 0..1 in quarters), rain strength, time (s)
float4 _DM_Snow;     // snow strength, night (1: the cold cast is darker), settled cover
float _DM_On;

float hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
// smooth value noise
float vnoise(float2 p)
{
    float2 i = floor(p), f = p - i; f = f * f * (3 - 2 * f);
    float a = hash(i), b = hash(i + float2(1, 0)), c = hash(i + float2(0, 1)), d = hash(i + float2(1, 1));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// The light on map pixel (mx, my), wpos the fragment's world position: li the light map as made (the window pixel itself
// is 1), ls the one shown (soft lights: blurred, read at the fragment's own place), bm the fire map there, fl the fire's
// flicker, wf a window light's breathing; returns the light's strength now.
float LightAt(float mx, float my, float2 wpos, out float li, out float ls, out float4 bm, out float fl, out float wf)
{
    float2 muv = float2((mx + 0.5) / _DM_Map.z, 1 - (my + 0.5) / _DM_Map.w);
    li = tex2D(_DM_Lights, muv).a;   // as made: the window pixel itself is li 1
    ls = li;
    if (_DM_Smooth > 0.5)
    {
        float2 fuv = float2((wpos.x - _DM_Map.x + _DM_Map.z * 0.5) / _DM_Map.z, 1 - (_DM_Map.y - wpos.y + _DM_Map.w * 0.5) / _DM_Map.w);
        ls = tex2D(_DM_LightsSoft, fuv).a; if (ls < 0.01) ls = 0;   // (the faint tail stays dark: no sun shadow lifted there)
    }
    float v = ls * _DM_Light.x;
    // a building on fire: its windows and doors shine in the fire's colours and its light on the ground turns
    // orange, both flickering (each building its own phase)
    bm = _DM_BurnOn > 0.5 ? tex2D(_DM_Burn, muv) : float4(0, 0, 0, 0);
    fl = 1;
    if (bm.g > 0.5)
    {
        float t = _DM_Light.w, ph = bm.b * 61.0;
        fl = saturate(0.5 + 0.5 * sin(t * 9.3 + ph) * cos(t * 5.1 + ph * 1.7) + 0.25 * sin(t * 23.0 + ph * 3.1));
    }
    // soft lights: a window's light breathes a little, like a small fire (user choice: faintly), the same over a
    // house's pool (a slow noise of about 11 px drifting with time)
    wf = 1;
    if (_DM_Smooth > 0.5 && v > 0 && bm.g < 0.5) { wf = 1 - 0.2 * vnoise(float2(mx, my) * 0.09 + float2(_DM_Light.w * 1.7, _DM_Light.w * 1.1)); v *= wf; }
    return v;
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

// a wet leaf's glint: a drop landing on this very half-pixel dot, on a tree top (green in the water mask, not water),
// in the first step of its splash (RainAt's 3, the one part of the rain DotMap/Atmosphere draws itself, in each layer:
// it brightens what is under it, which DotMap/Weather's blend can't). The only cell whose drop can land here is the
// dot's own.
bool Glint(float mx, float my, float t, float density)
{
    float2 cell = float2(floor(mx / RCW), floor(my / RCH)); float lx, ly, ph;
    if (!Drop(cell, t, density, lx, ly, ph) || lx != mx || ly != my || ph < 0.4 || ph >= 0.525 || DropSize(cell) < 1.5) return false;
    float2 luv = float2((floor(lx / 2) + 0.5) / _DM_Map.z, 1 - (floor(ly / 2) + 0.5) / _DM_Map.w);
    float4 surf = tex2Dlod(_DM_Water, float4(luv, 0, 0));
    return surf.r <= 0.5 && surf.g > 0.5;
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

#endif
