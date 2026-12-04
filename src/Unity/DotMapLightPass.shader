// DotMapLightsGpu: the light map worked out on the GPU, the same as DotMapMaker.ComputeLightMap bit for bit.
// One quad per light source (a window, a hidden wall's window, a lamp's glass) over everything it can reach. Per pixel:
// the stamp (built on the CPU from the generator's own double arithmetic) tells whether the source lights it at all and,
// for each number of tree pixels in the way (0..7), which light band it gets; this shader only walks from the source to
// the pixel through the occluder map in whole numbers (the generator's NetRound steps), counting tree pixels, stopping
// at a building in the way and deciding how deep the light shows in the object it falls on (LightTrees), and writes the band. Brightest source wins: BlendOp Max. Pass 1 clears a rectangle (a local pass).
Shader "DotMap/LightPass"
{
    Properties { _Occ ("occluders", 2D) = "black" {} _Stamp ("stamps", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _Occ, _Stamp;
        float4 _Map;        // W, H, 1/W, 1/H
        float4 _StampSize;  // w, h, 1/w, 1/h
        float4 _Clip;       // x0, y0, x1, y1 (map px, top row first): only these pixels are written
        struct appdata { float3 pos : POSITION; float4 a : TEXCOORD0; float4 b : TEXCOORD1; float4 c : TEXCOORD2; };
        struct v2f { float4 pos : SV_POSITION; float2 mp : TEXCOORD0; float4 a : TEXCOORD1; float4 b : TEXCOORD2; float4 c : TEXCOORD3; };
        v2f vert(appdata v)
        {
            v2f o;
            o.pos = UnityObjectToClipPos(float4(v.pos.x, _Map.y - v.pos.y, 0, 1));   // (map rows top first; the texture's row 0 is the bottom)
            o.mp = v.pos.xy; o.a = v.a; o.b = v.b; o.c = v.c;
            return o;
        }
        static const float BandA[6] = { 0, 25, 56, 102, 158, 255 };   // the bands as bytes: (int)(v * 255) of 0, 0.1, 0.22, 0.4, 0.62, 1
        float4 Out(uint band) { return float4(1, 192.0 / 255.0, 112.0 / 255.0, BandA[band] / 255.0); }
        int2 OccAt(int x, int y)   // x: 0 ground, 1 tree, 2 building; y: the own-light object shown there (its slot, 0 none)
        {
            int v = (int)round(tex2Dlod(_Occ, float4((x + 0.5) * _Map.z, (y + 0.5) * _Map.w, 0, 0)).r * 255);   // (one byte: bits 0-1 the kind, 2-7 the slot)
            return int2(v & 3, v >> 2);
        }
        uint4 St(int tx, int ty) { return (uint4)round(tex2Dlod(_Stamp, float4((tx + 0.5) * _StampSize.z, (ty + 0.5) * _StampSize.w, 0, 0)) * 255); }
        // a / n rounded half to even, like NetRound(a / (double)n) (n > 0)
        int RoundDiv(int a, int n)
        {
            int q = a >= 0 ? a / n : -((-a + n - 1) / n);
            int r = a - q * n;
            if (2 * r > n || (2 * r == n && (q & 1) != 0)) q++;
            return q;
        }
        // FaceLit: light that came d pixels into an object along (dx, dy) still shows there (DotMapMaker.FaceLit)
        bool FaceLit(int d, int dx, int dy)
        {
            if (d <= 0) return true;
            if (dy >= 0) return false;
            int a = d - 1; return a * a * (dx * dx + dy * dy) < 49 * dy * dy;   // (FaceDepth 8: (8 - 1)^2)
        }
        // LightPassHigh: the tree pixels between (x0, y0) and (x1, y1), over every building
        int MarchHigh(int x0, int y0, int x1, int y1)
        {
            int dx = x1 - x0, dy = y1 - y0, n = max(abs(dx), abs(dy)); if (n <= 1) return 0;
            int W = (int)_Map.x, H = (int)_Map.y, trees = 0;
            [loop] for (int k = 1; k < n; k++)
            {
                int x = x0 + RoundDiv(dx * k, n), y = y0 + RoundDiv(dy * k, n);
                if (x < 0 || y < 0 || x >= W || y >= H) break;
                if (OccAt(x, y).x == 1) trees++;
            }
            return trees;
        }
        // LightTrees (LightPass): the tree pixels the light went through, -1 = nothing arrives. Runs of object pixels: one
        // followed by ground is in the way (a building stops it, leaves dim it); the run right before the target is the
        // object it lights (FaceLit decides how deep it shows)
        int March(int x0, int y0, int x1, int y1, int skip, int4 box)   // box: a hidden wall's building (inclusive; empty: x > z), no obstacle
        {
            int dx = x1 - x0, dy = y1 - y0, n = max(abs(dx), abs(dy)); if (n <= 1) return 0;
            int W = (int)_Map.x, H = (int)_Map.y, trees = 0, run = 0, runTrees = 0; bool runB = false;
            [loop] for (int k = skip; k < n; k++)
            {
                int x = x0 + RoundDiv(dx * k, n), y = y0 + RoundDiv(dy * k, n);
                if (x < 0 || y < 0 || x >= W || y >= H) break;
                if (x == x1 && y == y1) break;
                int o = OccAt(x, y).x;
                if (o == 2 && (k <= skip + 1 || (x >= box.x && x <= box.z && y >= box.y && y <= box.w))) o = 0;   // the source's own wall
                if (o == 0)
                {
                    if (run > 0) { if (runB || !FaceLit(run - 1, dx, dy)) return -1; trees += runTrees; }
                    run = 0; runTrees = 0; runB = false; continue;
                }
                run++; if (o == 1) runTrees++; else runB = true;
            }
            if (run > 0)
            {
                if (OccAt(x1, y1).x == 0) { if (runB || !FaceLit(run - 1, dx, dy)) return -1; trees += runTrees; }
                else if (!FaceLit(run, dx, dy)) return -1;
            }
            return trees;
        }
        ENDCG

        // 0: one light source per quad. a = (stamp texel of dx = dy = 0, mode, own slot); mode 0 window, 1 own-light
        // window (the castle's), 2 hidden wall's window, 3 lamp. b = (source x, y, where it leaves the facade x, y).
        // c = (its building's box x0, y0, x1, y1: a hidden wall's light never falls on it).
        Pass
        {
            BlendOp Max
            Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            float4 frag(v2f i) : SV_Target
            {
                int x = (int)floor(i.mp.x), y = (int)floor(i.mp.y);
                if (x < _Clip.x || y < _Clip.y || x >= _Clip.z || y >= _Clip.w) discard;
                int mode = (int)round(i.a.z), slot = (int)round(i.a.w);
                int x0 = (int)round(i.b.x), y0 = (int)round(i.b.y), ox = (int)round(i.b.z), oy = (int)round(i.b.w);
                int dx = x - x0, dy = y - y0;
                if (dx == 0 && dy == 0 && mode != 2) return Out(5);   // the window pixel or the lamp's glass itself
                int4 box = mode == 2 ? int4((int)round(i.c.x), (int)round(i.c.y), (int)round(i.c.z), (int)round(i.c.w)) : int4(1, 1, 0, 0);
                int2 oc = OccAt(x, y);
                if (mode == 2 && oc.x == 2 && x >= box.x && x <= box.z && y >= box.y && y <= box.w) discard;   // not on its own building (the ground in its box is lit)
                if (mode == 1 && oc.x == 2 && oc.y != slot) discard;   // another object's wall (the castle's other piece)
                int tx = (int)round(i.a.x) + dx * 2, ty = (int)round(i.a.y) + dy;
                uint4 t0 = St(tx, ty); if ((t0.a & 1u) == 0u) discard;
                bool p1 = (t0.a & 2u) != 0u, pk = (t0.a & 4u) != 0u, fe = (t0.a & 8u) != 0u;
                uint table = t0.r | (t0.g << 8) | (t0.b << 16);
                if (mode <= 1 && oc.x == 2) { uint4 t1 = St(tx + 1, ty); table = t1.r | (t1.g << 8) | (t1.b << 16); }   // its own wall below the window: x 0.3
                if (mode == 1 && pk && oc.x == 2) discard;   // own-light windows: no light on any other building's wall
                int cls = 0;
                if (mode >= 2) cls = March(x0, y0, x, y, 1, box);
                else if (p1) cls = fe ? (mode == 1 ? MarchHigh(ox, oy, x, y) : March(ox, oy, x, y, 1, box)) : (oc.x == 2 ? 0 : March(x0, y0, x, y, 3, box));
                if (cls < 0 || cls > 7) discard;   // a building in the way, or so many leaves that nothing is left
                return Out((table >> (3 * cls)) & 7u);
            }
            ENDCG
        }
        // 1: clear (no light) inside _Clip, before a local pass
        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            float4 frag(v2f i) : SV_Target
            {
                int x = (int)floor(i.mp.x), y = (int)floor(i.mp.y);
                if (x < _Clip.x || y < _Clip.y || x >= _Clip.z || y >= _Clip.w) discard;
                return Out(0);
            }
            ENDCG
        }
    }
}
