// Lantern light around a walker (DotMapWalkers): brightens and warms whatever is already drawn under it, in the stepped
// bands painted into the shape's red channel (pixel art: no smooth falloff). Strength follows the window lights:
// DotMapAtmosphere's _DM_Light.x (0 in clear daylight, about half at dusk, full at night and in rain).
// _Leak 1: the same pool drawn again on top of every object, but only on pixels whose top is a tree (green in the water
// mask, _DM_Water) and at _LeakK of the strength: a lantern behind a tree glows faintly through its leaves, the way the
// window lights do (DotMapMaker.LightPass); buildings are never lit through.
Shader "DotMap/Glow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Bands (red)", 2D) = "white" {}
        _Warm ("Warm boost at full strength", Color) = (0.55, 0.38, 0.1, 1)
        _Leak ("Through leaves only (0/1)", Float) = 0
        _LeakK ("Share that gets through leaves", Float) = 0.35
        _Flicker ("Flicker (0: steady)", Float) = 0   // soft lights: the light breathes by this share, each renderer in its own phase (colour red)
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Blend source", Float) = 2   // DstColor One: under * (1 + boost)
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Blend target", Float) = 1   // One One: a glow added on top (the flames' own light)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off ZWrite Off Lighting Off
        Blend [_SrcBlend] [_DstBlend]   // DstColor One by default: under * (1 + boost), lighter and warmer, never a flat colour
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _Warm; float _Leak, _LeakK, _Flicker;
            sampler2D _DM_Water; float4 _DM_Map;
            float4 _DM_Light; float _DM_On;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 wpos : TEXCOORD1; fixed4 col : COLOR; };   // col.a: the renderer's own strength (a fire's flicker), 1 by default
            v2f vert(appdata_full v)
            {
                v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy; o.col = v.color;
                o.wpos = mul(unity_ObjectToWorld, v.vertex).xy; return o;
            }
            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 t = tex2D(_MainTex, i.uv);
                float k = (_DM_On > 0.5 ? _DM_Light.x : 0) * t.r * i.col.a;
                if (_Flicker > 0) { float tt = _Time.y, ph = i.col.r * 40.0; k *= 1 - _Flicker * saturate(0.5 + 0.5 * sin(tt * 8.3 + ph) * sin(tt * 13.1 + ph * 2.3)); }
                if (t.a < 0.5 || k <= 0.01) discard;
                if (_Leak > 0.5)
                {
                    // map pixel under this fragment (same rule as DotMap/Atmosphere)
                    float mx = floor(i.wpos.x - _DM_Map.x + _DM_Map.z * 0.5), my = floor(_DM_Map.y - i.wpos.y + _DM_Map.w * 0.5);
                    fixed4 m = tex2D(_DM_Water, float2((mx + 0.5) / _DM_Map.z, 1 - (my + 0.5) / _DM_Map.w));
                    if (m.r > 0.5 || m.g < 0.5) discard;   // only leaves let it through
                    k *= _LeakK;
                    if (k <= 0.01) discard;
                }
                return fixed4(_Warm.rgb * k, 1);
            }
            ENDCG
        }
    }
}
