using UnityEngine;

// Live time of day and weather for a map built by DotMapLayers (renderers use the "DotMap/Atmosphere" material).
// Put it on the map root. Time can flow; weather changes blend over a few seconds. The numbers are the generator's
// own (SaveConditions), so the four time stops x four weathers look like the cond_* shots, with everything in between.
[ExecuteAlways]
public class DotMapAtmosphere : MonoBehaviour
{
    public enum Weather { Sunny, Cloudy, Rain, Mist, Snow }   // new ones go at the end (scenes save the number)

    [Range(0, 24)] public float timeOfDay = 12f;   // hours
    public bool timeFlows = false;
    [Tooltip("하루가 지나는 데 걸리는 실제 시간(초)")] public float dayLengthSeconds = 120f;
    public Weather weather = Weather.Sunny;
    [Tooltip("날씨가 바뀔 때 섞이는 시간(초)")] public float weatherChangeSeconds = 3f;
    public float windSpeed = 1f;
    public bool effectsOn = true;
    [Tooltip("시간을 15분 단위로 끊어서 색이 계단처럼 바뀌게 해요 (픽셀아트 규칙: 단계적인 밝기)")] public bool steppedTime = true;

    // The real sun: with realSun the light follows today's sunrise and sunset (clock hours, set by the host, e.g. the
    // viewer's clock from the place and the date) instead of the fixed day below. The clock time stays as it is; only the
    // light's hour (SunHour) is stretched so the real sunrise lands on ModelSunrise and the real sunset on ModelSunset,
    // day and night each evenly. Everything that means "how light is it" (lamps, people going home, music) reads SunHour.
    [Tooltip("실제 해 뜨고 지는 시각에 맞춰 빛이 바뀌어요 (sunrise / sunset은 앱이 위치와 날짜로 정해요)")] public bool realSun = false;
    [Tooltip("오늘 해 뜨는 시각 (시)")] [Range(0, 24)] public float sunrise = ModelSunrise;
    [Tooltip("오늘 해 지는 시각 (시)")] [Range(0, 24)] public float sunset = ModelSunset;
    public const float ModelSunrise = 6f, ModelSunset = 19f;   // where the fixed day (Stops) has them: first light, the orange dusk just before
    public float SunHour => realSun ? ToModelHour(timeOfDay, sunrise, sunset) : timeOfDay;
    public static float ToModelHour(float h, float rise, float set)
    {
        float day = Mathf.Repeat(set - rise, 24f);
        if (day < 1f || day > 23f) { float mid = rise + day / 2f; day = Mathf.Clamp(day, 1f, 23f); rise = mid - day / 2f; }   // near the poles
        float t = Mathf.Repeat(h - rise, 24f), mDay = ModelSunset - ModelSunrise;
        float m = t < day ? ModelSunrise + t / day * mDay : ModelSunset + (t - day) / (24f - day) * (24f - mDay);
        return Mathf.Repeat(m, 24f);
    }

    public Texture2D cloudTile, waterMask;   // cloud_tile_512, lake_map_water_mask_1x
    public Texture lightMap;                 // lake_map_lights_1x, or DotMapLights' live light map (a render texture on the GPU)
    public Vector2 mapSize = new Vector2(440, 450);

    // weather presets (generator: desat, wDark, light boost, shadow cover, reflections, mist, rain)
    struct W { public float desat, dark, light, shadowLevel, reflect, mist, rain, snow; }
    static readonly W[] Presets =
    {
        new W { desat = 0f,    dark = 0f,    light = 0f,    shadowLevel = 2, reflect = 1, mist = 0, rain = 0 },   // sunny: thick clouds cast shadows
        new W { desat = 0.3f,  dark = 0.2f,  light = 0.15f, shadowLevel = 1, reflect = 1, mist = 0, rain = 0 },   // cloudy: thin ones too
        new W { desat = 0.4f,  dark = 0.3f,  light = 0.45f, shadowLevel = 3, reflect = 0, mist = 0, rain = 1 },   // rain: diffuse light
        new W { desat = 0.35f, dark = 0.08f, light = 0.25f, shadowLevel = 3, reflect = 1, mist = 1, rain = 0 },   // mist
        new W { desat = 0.3f,  dark = 0.06f, light = 0.3f,  shadowLevel = 3, reflect = 0, mist = 0, rain = 0, snow = 1 },   // snow: overcast, a cold pale cast, flakes
    };
    W cur; bool curSet; float windTime;

    // time stops: hour, tint, tint amount, dark colour, darken, light, lights allowed (no lamps in clear daylight)
    struct T { public float h; public Color tint; public float amt; public Color darkCol; public float dark, light, lamps; }
    static Color Hex(string s) { ColorUtility.TryParseHtmlString(s, out var c); return c; }
    static readonly T[] Stops =
    {
        new T { h = 0,  tint = Hex("#0d1222"), amt = 0,    darkCol = Hex("#0d1222"), dark = 0.74f, light = 1f,    lamps = 1 },
        new T { h = 4.5f, tint = Hex("#0d1222"), amt = 0,  darkCol = Hex("#0d1222"), dark = 0.74f, light = 1f,    lamps = 1 },
        new T { h = 7,  tint = Hex("#ffd2a0"), amt = 0.1f, darkCol = Hex("#1e2836"), dark = 0f,    light = 0f,    lamps = 1 },   // morning
        new T { h = 10, tint = Hex("#ffffff"), amt = 0,    darkCol = Hex("#1e2836"), dark = 0f,    light = 0f,    lamps = 0 },   // day
        new T { h = 16, tint = Hex("#ffffff"), amt = 0,    darkCol = Hex("#1e2836"), dark = 0f,    light = 0f,    lamps = 0 },
        new T { h = 18.5f, tint = Hex("#ff8048"), amt = 0.2f, darkCol = Hex("#1e2836"), dark = 0.18f, light = 0.55f, lamps = 1 },   // dusk
        new T { h = 21, tint = Hex("#0d1222"), amt = 0,    darkCol = Hex("#0d1222"), dark = 0.74f, light = 1f,    lamps = 1 },   // night
        new T { h = 24, tint = Hex("#0d1222"), amt = 0,    darkCol = Hex("#0d1222"), dark = 0.74f, light = 1f,    lamps = 1 },
    };

    static T Sample(float h)
    {
        for (int k = 0; k + 1 < Stops.Length; k++)
        {
            var a = Stops[k]; var b = Stops[k + 1];
            if (h < a.h || h > b.h) continue;
            float t = b.h > a.h ? (h - a.h) / (b.h - a.h) : 0;
            return new T
            {
                h = h, tint = Color.Lerp(a.tint, b.tint, t), amt = Mathf.Lerp(a.amt, b.amt, t), darkCol = Color.Lerp(a.darkCol, b.darkCol, t),
                dark = Mathf.Lerp(a.dark, b.dark, t), light = Mathf.Lerp(a.light, b.light, t), lamps = Mathf.Lerp(a.lamps, b.lamps, t),
            };
        }
        return Stops[0];
    }

    public static string TimeName(float h)
    {
        if (h < 5 || h >= 20.5f) return "밤";
        if (h < 9) return "아침";
        if (h < 17) return "낮";
        return "저녁";
    }
    public static string WeatherName(Weather w) { return w == Weather.Sunny ? "맑음" : w == Weather.Cloudy ? "흐림" : w == Weather.Rain ? "비" : w == Weather.Snow ? "눈" : "안개"; }

    void Update() { Advance(Application.isPlaying ? Time.deltaTime : 0f, !Application.isPlaying); }

    // A weather change runs from the weather as it looked at that moment to the new one, evenly, and ends exactly on
    // the new one after weatherChangeSeconds (no lingering drizzle after switching rain off).
    W from; float blend = 1f; Weather blendTo; bool blendSet;
    public float WeatherBlend => blend;   // 0..1 progress of the current weather change
    public float RainNow => cur.rain;     // 0..1 rain strength right now
    public float SnowNow => cur.snow;     // 0..1 snow strength right now
    public bool SunShadows { get; private set; }   // the sun casts shadows right now (_DM_Light.y > 0: how strong, ShadowShare)
    public float LampLight { get; private set; }   // 0..1 how strongly windows and lamps shine right now (0: plain daylight)

    // Snow that settles: while it snows the cover grows to full in snowAccumSeconds, after it melts away in
    // snowMeltSeconds (real seconds). The shader turns pixels white in steps: tops of roofs and trees first, then the
    // ground in patches, the roads last, never the water.
    [Tooltip("눈이 땅과 지붕에 쌓여요 (기본: 꺼짐)")] public bool snowSettles = false;
    [Tooltip("눈이 다 쌓이는 데 걸리는 시간 (초)")] public float snowAccumSeconds = 45f;
    [Tooltip("눈이 다 녹는 데 걸리는 시간 (초)")] public float snowMeltSeconds = 90f;
    [Range(0, 1)] public float snowCover = 0f;

    public void Advance(float dt, bool snap = false)
    {
        if (timeFlows && dayLengthSeconds > 0) timeOfDay = Mathf.Repeat(timeOfDay + dt * 24f / dayLengthSeconds, 24f);
        windTime += dt * windSpeed;
        if (curSet) snowCover = snowSettles && cur.snow > 0.5f ? Mathf.MoveTowards(snowCover, 1f, dt / Mathf.Max(1f, snowAccumSeconds))
                                                                : Mathf.MoveTowards(snowCover, 0f, dt / Mathf.Max(1f, snowMeltSeconds));   // off: what lies melts away

        var target = Presets[(int)weather];
        if (!curSet || snap || weatherChangeSeconds <= 0) { cur = target; from = target; blend = 1f; blendTo = weather; curSet = true; blendSet = true; }
        else
        {
            if (!blendSet || weather != blendTo) { from = cur; blend = 0f; blendTo = weather; blendSet = true; }   // start from what is on screen now
            blend = Mathf.MoveTowards(blend, 1f, dt / weatherChangeSeconds);
            float k = blend;
            cur.desat = Mathf.Lerp(from.desat, target.desat, k); cur.dark = Mathf.Lerp(from.dark, target.dark, k);
            cur.light = Mathf.Lerp(from.light, target.light, k); cur.mist = Mathf.Lerp(from.mist, target.mist, k);
            cur.rain = Mathf.Lerp(from.rain, target.rain, k); cur.snow = Mathf.Lerp(from.snow, target.snow, k);
            cur.reflect = k < 0.5f ? from.reflect : target.reflect;                  // on/off settings switch halfway
            cur.shadowLevel = k < 0.5f ? from.shadowLevel : target.shadowLevel;
        }
        Apply();
    }

    void OnValidate() { if (!Application.isPlaying) curSet = false; }   // in Play, an Inspector change blends like any other
    void OnDisable() { Shader.SetGlobalFloat("_DM_On", 0); if (weatherQuad != null) weatherQuad.enabled = false; }
    void OnDestroy() { FreeSoft(); FreeWeather(); }

    // The rain and the falling snow are drawn once over the whole map (DotMap/Weather on a quad above every object and
    // walker, sortingOrder WeatherOrder) instead of in each layer's fragment (DotMap/Atmosphere keeps only a wet leaf's
    // glint): a map pixel under a tree paid for them in the terrain, the roads, the outline and each tree over it.
    // The quad is on only while it rains or snows. Measured in batch (seed 404, 1600x1000, the whole map in view):
    // see CLAUDE.md (pixel camera).
    public const int WeatherOrder = 32767;
    MeshRenderer weatherQuad; Material weatherMat; Mesh weatherMesh; Vector2 weatherFor;
    void FreeWeather()
    {
        if (weatherQuad != null) { var go = weatherQuad.gameObject; weatherQuad = null; if (Application.isPlaying) Destroy(go); else DestroyImmediate(go); }
        if (weatherMat != null) { DestroyImmediate(weatherMat); weatherMat = null; }
        if (weatherMesh != null) { DestroyImmediate(weatherMesh); weatherMesh = null; }
    }
    void UpdateWeather(bool on)
    {
        if (on && weatherMat == null)
        {
            var sh = Shader.Find("DotMap/Weather");
            if (sh != null) weatherMat = new Material(sh) { hideFlags = HideFlags.DontSave, name = "DotMap weather" }; else on = false;
        }
        if (!on) { if (weatherQuad != null) weatherQuad.enabled = false; return; }
        if (weatherQuad == null)
        {
            var go = new GameObject("Weather") { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(transform, false);
            weatherMesh = new Mesh { name = "DotMap weather", hideFlags = HideFlags.DontSave };
            go.AddComponent<MeshFilter>().sharedMesh = weatherMesh;
            weatherQuad = go.AddComponent<MeshRenderer>();
            weatherQuad.sharedMaterial = weatherMat; weatherQuad.sortingOrder = WeatherOrder;
            weatherQuad.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; weatherQuad.receiveShadows = false;
            weatherQuad.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off; weatherQuad.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            weatherFor = Vector2.zero;
        }
        if (weatherFor != mapSize)
        {
            float hw = mapSize.x * 0.5f, hh = mapSize.y * 0.5f;   // the map's own rectangle round its centre (the root)
            weatherMesh.Clear();
            weatherMesh.vertices = new[] { new Vector3(-hw, -hh, 0), new Vector3(hw, -hh, 0), new Vector3(hw, hh, 0), new Vector3(-hw, hh, 0) };
            weatherMesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            weatherMesh.bounds = new Bounds(Vector3.zero, new Vector3(mapSize.x, mapSize.y, 1));
            weatherFor = mapSize;
        }
        weatherQuad.enabled = true;
    }

    // Soft lights (user choice, a test: light and shadow may break the pixel rules): the light map stays as it is made
    // (stepped, the same as the generator's), and DotMap/LightSoft blurs it into softLights whenever it changes
    // (LightsChanged, or another lightMap); DotMap/Atmosphere reads that one bilinearly at the fragment's own position,
    // so window pools are smooth glows. A burning house's light is a wide smooth pool too (DotMapWalkers.FireGlowShape).
    [Tooltip("창문 불빛과 불난 집 빛을 부드럽게 (시험: 픽셀 규칙 없이)")] public bool smoothLights = true;
    public static bool SoftLightsOn { get; private set; }   // the walkers' fire glow follows it (read when a fire starts)
    RenderTexture softLights, softTmp; Material softMat; Texture softFrom; bool softDirty = true;
    public void LightsChanged() { softDirty = true; }
    void FreeSoft()
    {
        if (softLights != null) { softLights.Release(); DestroyImmediate(softLights); softLights = null; }
        if (softTmp != null) { softTmp.Release(); DestroyImmediate(softTmp); softTmp = null; }
        if (softMat != null) { DestroyImmediate(softMat); softMat = null; }
        softFrom = null; softDirty = true;
    }
    void UpdateSoft()
    {
        bool on = smoothLights && lightMap != null;
        if (on && softMat == null) { var sh = Shader.Find("DotMap/LightSoft"); if (sh != null) softMat = new Material(sh) { hideFlags = HideFlags.DontSave }; else on = false; }
        SoftLightsOn = smoothLights;
        if (!on) { Shader.SetGlobalFloat("_DM_Smooth", 0); return; }
        int w = Mathf.Max(1, (int)mapSize.x), h = Mathf.Max(1, (int)mapSize.y);
        if (softLights == null || softLights.width != w || softLights.height != h || !softLights.IsCreated())
        {
            FreeSoft(); softMat = new Material(Shader.Find("DotMap/LightSoft")) { hideFlags = HideFlags.DontSave };
            softLights = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "DotMap soft lights", hideFlags = HideFlags.DontSave, useMipMap = false };
            softTmp = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "DotMap soft lights (across)", hideFlags = HideFlags.DontSave, useMipMap = false };
            softLights.Create(); softTmp.Create();
        }
        if (softFrom != lightMap) { softFrom = lightMap; softDirty = true; }
        if (softDirty)
        {
            softMat.SetVector("_Size", new Vector4(w, h, 0, 0));
            Graphics.Blit(lightMap, softTmp, softMat, 0); Graphics.Blit(softTmp, softLights, softMat, 1);
            softDirty = false;
        }
        Shader.SetGlobalTexture("_DM_LightsSoft", softLights); Shader.SetGlobalFloat("_DM_Smooth", 1);
    }

    // Translucent shadows (user choice): the buildings' and trees' daylight drop shadows keep their pixels (where the ground
    // differs from the ground without sun shadows), but show as a translucent dark film over the ground under them
    // (shadowColor, its alpha the film's strength) in place of the made palette colour, so the ground's own colours show
    // through; the walkers' shadows are the same film (DotMap/Shadow). Off: the made colours (the generator's Darker).
    [Tooltip("해 그림자를 반투명한 어두운 막으로 그려요 (끄면 만든 그대로: 팔레트의 어두운 색)")] public bool translucentShadows = true;
    [Tooltip("반투명 그림자의 색 (알파 = 진하기)")] public Color shadowColor = new Color(0.06f, 0.08f, 0.13f, 0.38f);

    // how strong the daylight drop shadows show at a darkness (time + weather): full in bright daylight, 0.5 cloudy,
    // 0.5 at a clear dusk, gone before night; four steps. The same as DotMapMaker.SunShadowShare (the condition shots)
    public static float ShadowShare(float dark)
    {
        float s = Mathf.Clamp01(1f - (dark - 0.04f) / 0.3f);
        return Mathf.Floor(s * 4f + 0.5f) / 4f;
    }
    public void Apply()
    {
        float h = steppedTime ? Mathf.Floor(SunHour * 4f) / 4f : SunHour;
        var t = Sample(h);
        bool night = t.dark > 0.4f;
        float dark = Mathf.Min(0.88f, t.dark + cur.dark);
        float lamps = Mathf.Max(t.lamps, Mathf.Max(cur.rain, cur.snow));    // rain and snow turn the lamps on even at noon
        float light = Mathf.Min(1f, t.light + cur.light) * lamps;
        LampLight = light;
        bool sun = !night && cur.rain < 0.5f && cur.snow < 0.5f;              // daylight shadows only under the sun
        float shadowShare = sun ? ShadowShare(dark) : 0;                    // fainter as it grows dark (dusk, clouds)
        SunShadows = shadowShare > 0;
        Color darkCol = t.darkCol;
        Color mistCol = night ? Hex("#2a3242") : Hex("#a3abb5");

        Shader.SetGlobalFloat("_DM_On", effectsOn ? 1 : 0);
        if (cloudTile != null) Shader.SetGlobalTexture("_DM_Cloud", cloudTile);
        if (waterMask != null) Shader.SetGlobalTexture("_DM_Water", waterMask);
        if (lightMap != null) Shader.SetGlobalTexture("_DM_Lights", lightMap);
        UpdateSoft();
        UpdateWeather(effectsOn && isActiveAndEnabled && (cur.rain > 0 || cur.snow > 0));
        var p = transform.position;
        Shader.SetGlobalVector("_DM_Map", new Vector4(p.x, p.y, mapSize.x, mapSize.y));
        Shader.SetGlobalVector("_DM_Clouds", new Vector4(Mathf.Floor(windTime * 7f), Mathf.Floor(windTime * 2.5f), cur.shadowLevel, cur.reflect));
        Shader.SetGlobalVector("_DM_Grade", new Vector4(cur.desat, t.amt, dark, cur.mist));
        Shader.SetGlobalColor("_DM_TintCol", t.tint);
        Shader.SetGlobalColor("_DM_DarkCol", darkCol);
        Shader.SetGlobalColor("_DM_MistCol", mistCol);
        Shader.SetGlobalVector("_DM_Light", new Vector4(light, shadowShare, cur.rain, Application.isPlaying ? Time.time : 0));
        Shader.SetGlobalVector("_DM_ShadowTint", translucentShadows ? new Vector4(shadowColor.r, shadowColor.g, shadowColor.b, shadowColor.a) : Vector4.zero);
        Shader.SetGlobalVector("_DM_Snow", new Vector4(cur.snow, night ? 1 : 0, Mathf.Floor(snowCover * 12f) / 12f, 0));   // strength, night, cover (12 steps)
    }
}
