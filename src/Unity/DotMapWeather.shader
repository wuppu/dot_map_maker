// The rain and the falling snow, drawn once over the whole map (DotMapAtmosphere's quad, above every object and walker)
// instead of in every layer's fragment: DotMap/Atmosphere worked them out for the terrain, the roads, the outline and
// each building and tree over one another, so a map pixel under a tree paid for them two or three times. The same cells,
// drops, splashes, flakes and colours (DotMapWeather.cginc, shared with DotMap/Atmosphere), blended over what is drawn:
// colour = lerp(under, drop, strength) as before, then the flake the same way. A wet leaf's glint brightens what is
// under it, which a blend can't do, so DotMap/Atmosphere still draws that one (Glint) and this pass leaves it out.
// Differences from drawing them in the layers: drops and flakes now fall in front of the people, monsters and fires too,
// a lantern's pool no longer lights the drops in it, and the blend works on the 8-bit colour (1/255 now and then).
Shader "DotMap/Weather"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off ZWrite Off ZTest Always Lighting Off
        Blend One OneMinusSrcAlpha   // premultiplied: result = colour + under x (1 - alpha)
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            #include "DotMapWeather.cginc"

            struct v2f { float4 pos : SV_POSITION; float2 wpos : TEXCOORD1; };
            v2f vert(appdata_base v)
            {
                v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.wpos = mul(unity_ObjectToWorld, v.vertex).xy; return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                if (_DM_On < 0.5) discard;
                float hx = floor((i.wpos.x - _DM_Map.x + _DM_Map.z * 0.5) * 2), hy = floor((_DM_Map.y - i.wpos.y + _DM_Map.w * 0.5) * 2);   // half pixels
                float rd = 0, tone = 0, seg = 0, dsize = 3, sn = 0, stone = 0;
                if (_DM_Light.z > 0) rd = RainAt(hx, hy, _DM_Light.w, 0.35 * _DM_Light.z, tone, seg, dsize);
                if (_DM_Snow.x > 0) sn = SnowAt(hx, hy, _DM_Light.w, 0.3 * _DM_Snow.x, stone);
                bool drop = rd == 1 || rd == 2 || rd == 4;   // (3, a leaf's glint, is DotMap/Atmosphere's)
                if (!drop && sn <= 0) discard;
                float mx = floor(i.wpos.x - _DM_Map.x + _DM_Map.z * 0.5), my = floor(_DM_Map.y - i.wpos.y + _DM_Map.w * 0.5);
                float li, ls, fl, wf; float4 bm;
                float v = LightAt(mx, my, i.wpos, li, ls, bm, fl, wf);
                float3 col = float3(0, 0, 0); float keep = 1;   // what is added, and how much of what is under stays
                if (drop)
                {
                    // each drop its own tone (pale blue-grey, steel blue, silver, teal-grey); a splash a lighter one, on
                    // water cooler; near a lamp or window it catches the warm light. Streak: bright head, fading tail.
                    float3 dc = tone < 0.5 ? float3(0.663, 0.718, 0.8) : tone < 1.5 ? float3(0.561, 0.651, 0.769) : tone < 2.5 ? float3(0.831, 0.867, 0.910) : float3(0.624, 0.737, 0.737);
                    if (rd == 2) dc = saturate(dc * 1.15);
                    if (rd == 4) dc = float3(0.788, 0.878, 0.910);
                    if (v > 0) dc = lerp(dc, float3(1.0, 0.812, 0.502), min(1, v * 1.2));
                    float a = (rd == 1 ? (seg < 0.5 ? 0.55 : seg < 1.5 ? 0.42 : 0.3) : rd == 4 ? 0.6 : 0.5) * (dsize < 1.5 ? 0.75 : dsize < 2.5 ? 0.88 : 1);   // smaller drops a little fainter
                    col = dc * a; keep = 1 - a;
                }
                if (sn > 0)
                {
                    // white, pale blue or silver; warm by a lamp or window; a resting flake a little dimmer
                    float3 fc = stone < 0.5 ? float3(0.957, 0.969, 0.984) : stone < 1.5 ? float3(0.867, 0.910, 0.957) : float3(0.788, 0.831, 0.878);
                    if (v > 0) fc = lerp(fc, float3(1.0, 0.851, 0.627), min(1, v * 1.2));
                    float a = sn == 1 ? 0.85 : 0.6;
                    col = col * (1 - a) + fc * a; keep *= 1 - a;
                }
                return fixed4(col, 1 - keep);
            }
            ENDCG
        }
    }
}
