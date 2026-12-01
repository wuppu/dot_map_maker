using System;
using System.Collections.Generic;
using UnityEngine;

// The app's three phases (Play mode):
//   Clock    the clock face over the map; the map doesn't move. A tap (or click) anywhere fades the clock out.
//   Explore  drag / wheel / two fingers move and zoom the camera (MapViewer.userCanMove); a gear button shows at the
//            top right. After `idleSeconds` with no input the clock fades back in.
//   Settings the gear's window, in the clock's own pixel style (the same letters, a dark plate, white text): map
//            generation, time and weather, people, screen. A row's value cycles when tapped; numbers have - and +.
// Two columns on a wide screen (PC, phone on its side), one on a phone held upright; whole-number scales.
public class DotMapAppUI : MonoBehaviour
{
    public enum Phase { Clock, Explore, Settings }
    [Tooltip("아무 입력이 없을 때 시계가 다시 나타나기까지 (초)")] [Range(5, 120)] public float idleSeconds = 15f;
    [Tooltip("시계가 사라지고 나타나는 시간 (초)")] [Range(0.05f, 2f)] public float fadeSeconds = 0.4f;
    public Phase phase = Phase.Clock;

    MapViewer viewer; DotMapClock clock; MapObjectsView view;
    float clockShown = 1f, lastInput; Vector3 lastMouse;
    Texture2D gear;
    Rect gearRect;

    DotMapAtmosphere Atm => view != null ? view.Atmosphere : null;

    void Start() { lastInput = Time.realtimeSinceStartup; lastMouse = Input.mousePosition; ApplyFps(); ApplyAwake(); }

    // the screen stays on while the app runs (a clock on the desk, like a game); off: the phone's own screen timeout
    [Tooltip("앱이 켜져 있는 동안 화면이 꺼지지 않게")] public bool keepAwake = true;
    void ApplyAwake() { Screen.sleepTimeout = keepAwake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting; }

    // frames per second: 30 (phones by default, saves battery) or 60 (PC by default); vsync off so the number holds
    [Tooltip("초당 프레임 (30: 배터리 절약, 60: 부드러움)")] public int fps = 0;   // 0: 30 on phones, 60 elsewhere
    void ApplyFps()
    {
        if (fps != 30 && fps != 60) fps = Application.isMobilePlatform ? 30 : 60;
        QualitySettings.vSyncCount = 0; Application.targetFrameRate = fps;
    }

    void Update()
    {
        if (!Application.isPlaying) return;
        if (viewer == null) viewer = GetComponent<MapViewer>();
        if (clock == null) clock = GetComponent<DotMapClock>();
        if (view == null) view = FindAnyObjectByType<MapObjectsView>(FindObjectsInactive.Include);
        float now = Time.realtimeSinceStartup;

        // any sign of the player in Explore keeps the clock away: mouse moved, a touch, a key
        if (phase == Phase.Explore && ((Input.mousePosition - lastMouse).sqrMagnitude > 1f || Input.touchCount > 0 || Input.anyKey)) lastInput = now;
        lastMouse = Input.mousePosition;
        if (phase == Phase.Explore && now - lastInput > idleSeconds) phase = Phase.Clock;

        // the clock fades toward its phase; the camera moves only while exploring
        float target = phase == Phase.Clock ? 1f : 0f;
        clockShown = Mathf.MoveTowards(clockShown, target, Time.unscaledDeltaTime / Mathf.Max(0.01f, fadeSeconds));
        if (clock != null) clock.alpha = clockShown * clockShown * (3f - 2f * clockShown);   // eased
        if (viewer != null) viewer.userCanMove = phase == Phase.Explore;

        ApplyWalkers();
        RandomWeather(now);
        if (Atm != null) Atm.snowSettles = snowSettles;   // kept across new maps
        // the background build finished: say how it went
        bool making = viewer != null && viewer.IsGenerating;
        if (wasMaking && !making && viewer != null)
            lastGen = viewer.GenerationStatus.Contains("실패") ? "FAILED" : "DONE IN " + Mathf.Max(1, Mathf.RoundToInt(viewer.GenerationSeconds)) + "S";
        wasMaking = making;
    }
    bool wasMaking;
    // the generator's steps in order (DotMapMaker.OnStage), for "MAKING 3/14"
    static readonly string[] Stages = { "reset", "layout", "kinds", "specks", "paint", "quantize", "downsample", "edges", "objects", "outline", "palette", "layers", "lights", "clouds", "saved", "textures" };
    string MakingText()
    {
        int i = Array.IndexOf(Stages, viewer.GenerationStage);
        return "MAKING " + Mathf.Max(0, i + 1) + "/" + Stages.Length;
    }

    // ---- game weather that changes by itself: every `randomWeatherSeconds` (+-30 %) another weather, sunny 36 % /
    // cloudy 27 % / rain 18 % / mist 9 % / snow 10 %, never the same twice in a row; the atmosphere blends the change. Rests
    // while the clock shows the real weather (that one wins). ----
    [Tooltip("게임 날씨가 저절로 바뀌어요")] public bool randomWeather = false;
    [Tooltip("눈이 땅과 지붕에 쌓여요 (기본: 꺼짐)")] public bool snowSettles = false;
    [Tooltip("날씨가 바뀌는 대략의 간격 (초)")] [Range(10, 300)] public float randomWeatherSeconds = 60f;
    float nextWeather = -1;
    void RandomWeather(float now)
    {
        var atm = Atm;
        bool active = randomWeather && atm != null && (clock == null || clock.weatherSource == DotMapClock.Source.Game);
        if (!active) { nextWeather = -1; return; }
        if (nextWeather < 0) { nextWeather = now + randomWeatherSeconds * UnityEngine.Random.Range(0.7f, 1.3f); return; }
        if (now < nextWeather) return;
        DotMapAtmosphere.Weather w;
        do
        {
            float u = UnityEngine.Random.value;
            w = u < 0.36f ? DotMapAtmosphere.Weather.Sunny : u < 0.63f ? DotMapAtmosphere.Weather.Cloudy : u < 0.81f ? DotMapAtmosphere.Weather.Rain : u < 0.9f ? DotMapAtmosphere.Weather.Mist : DotMapAtmosphere.Weather.Snow;
        } while (w == atm.weather);
        atm.weather = w;
        nextWeather = now + randomWeatherSeconds * UnityEngine.Random.Range(0.7f, 1.3f);
    }

    // people on/off survives a new map (its walkers component is new)
    bool walkersOn = true; DotMapWalkers appliedTo; bool appliedOn;
    void ApplyWalkers()
    {
        var atm = Atm; var wk = atm != null ? atm.GetComponent<DotMapWalkers>() : null;
        if (wk == null) return;
        wk.maxOutside = CapSteps[capIndex];
        if (wk == appliedTo && walkersOn == appliedOn) return;
        if (walkersOn) wk.everyHouse = true; else { wk.everyHouse = false; wk.count = 0; }
        appliedTo = wk; appliedOn = walkersOn;
    }
    // how many may be out at once (0 = all), also kept across new maps
    static readonly int[] CapSteps = { 30, 60, 120, 200, 400, 0 };
    int capIndex = 2;
    int WalkersCap() { return CapSteps[capIndex]; }
    void SetWalkersCap(int dir) { capIndex = Mathf.Clamp(capIndex + dir, 0, CapSteps.Length - 1); }

    void OnGUI()
    {
        if (!Application.isPlaying) return;
        GUI.depth = -10;   // above the clock and the viewer: taps reach this first
        var e = Event.current;
        int s = Mathf.Max(2, Mathf.Min(Screen.height / 270, Mathf.FloorToInt(Screen.safeArea.width * 0.92f / 120f)));

        if (phase == Phase.Clock)
        {
            // only a tap on the clock itself (with a little margin) hides it and lets the map be moved (user choice); a tap
            // anywhere else does nothing
            if (e.type == EventType.MouseDown)
            {
                var face = clock != null ? clock.FaceArea : new Rect(0, 0, Screen.width, Screen.height);
                float m = 6f * s;
                if (face.width <= 0 || new Rect(face.x - m, face.y - m, face.width + 2 * m, face.height + 2 * m).Contains(e.mousePosition)) { phase = Phase.Explore; lastInput = Time.realtimeSinceStartup; }
                e.Use();
            }
            return;
        }
        if (e.type == EventType.MouseDown || e.type == EventType.MouseDrag || e.type == EventType.ScrollWheel || e.type == EventType.KeyDown) lastInput = Time.realtimeSinceStartup;

        if (phase == Phase.Settings) Settings(e);
        DrawGear(s, e);
    }

    // ---- the gear button, top right of the safe area, fading in as the clock goes ----
    void DrawGear(int s, Event e)
    {
        if (phase == Phase.Settings) return;   // the window has its own X
        if (gear == null) gear = MakeGear();
        var safe = Screen.safeArea; float safeTop = Screen.height - (safe.y + safe.height);
        float size = (gear.width + 6) * s;
        gearRect = new Rect(safe.xMax - size - 4 * s, safeTop + 4 * s, size, size);
        if (e.type == EventType.MouseDown && gearRect.Contains(e.mousePosition)) { OpenSettings(); e.Use(); return; }
        if (e.type != EventType.Repaint) return;
        float a = 1f - (clock != null ? clock.alpha : 0f);
        var keep = GUI.color;
        GUI.color = new Color(0.04f, 0.05f, 0.07f, 0.62f * a); GUI.DrawTexture(gearRect, Texture2D.whiteTexture);
        GUI.color = new Color(1f, 1f, 1f, a);
        GUI.DrawTexture(new Rect(gearRect.x + 3 * s, gearRect.y + 3 * s, gear.width * s, gear.height * s), gear);
        GUI.color = keep;
    }

    static Texture2D MakeGear()
    {
        string[] rows =
        {
            "....XXX....",
            ".X.XXXXX.X.",
            "..XXXXXXX..",
            ".XXX...XXX.",
            "XXX.....XXX",
            "XXX.....XXX",
            "XXX.....XXX",
            ".XXX...XXX.",
            "..XXXXXXX..",
            ".X.XXXXX.X.",
            "....XXX....",
        };
        int n = rows.Length;
        var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave, name = "DotMap gear" };
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) px[(n - 1 - y) * n + x] = rows[y][x] == 'X' ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0);
        t.SetPixels32(px); t.Apply(false);
        return t;
    }
    void OnDestroy() { if (gear != null) { if (Application.isPlaying) Destroy(gear); else DestroyImmediate(gear); } }

    // =====================================================================================================
    // settings, in the clock's pixel style
    // =====================================================================================================
    int seedValue = 7; bool randomLayout = true, plaza = true; int villageIndex = 6, mapSizeIndex, amountIndex = 3; bool optionsRead;
    string lastGen = "";
    static readonly string[] VillageValues = { "small", "medium", "large", "xlarge", "xxlarge", "huge", "mixed" };
    static readonly float[] AmountValues = { 0.25f, 0.5f, 0.75f, 1f };   // how many villages (no more than the usual number)
    static readonly int[,] MapSizes = { { 880, 900 }, { 1320, 1350 }, { 1760, 1800 }, { 2640, 2700 }, { 3520, 3600 } };
    static readonly string[] MapSizeNames = { "1X", "3/2X", "2X", "3X", "4X" };
    static readonly string[] WeatherNames = { "SUNNY", "CLOUDY", "RAIN", "MIST", "SNOW" };
    static readonly float[] DaySteps = { 30, 60, 120, 300, 600, 1200 }, EverySteps = { 10, 20, 30, 60, 120, 180, 300 }, IdleSteps = { 5, 10, 15, 30, 60, 120 };

    void OpenSettings()
    {
        phase = Phase.Settings;
        if (optionsRead || viewer == null) return;
        var o = viewer.runtimeOptions;
        seedValue = o.seed; randomLayout = o.randomLayout; plaza = o.plaza;
        int vi = Array.IndexOf(VillageValues, o.villageSize); villageIndex = vi < 0 ? 6 : vi;   // a list of sizes shows as "mixed"
        amountIndex = 3; for (int i = 0; i < AmountValues.Length; i++) if (o.villageAmount >= AmountValues[i] - 0.01f) amountIndex = i;
        mapSizeIndex = 0; for (int i = 0; i < MapSizes.GetLength(0); i++) if (o.mapWidth >= MapSizes[i, 0]) mapSizeIndex = i;
        optionsRead = true;
    }
    void CloseSettings() { phase = Phase.Explore; lastInput = Time.realtimeSinceStartup; }

    void Generate()
    {
        if (viewer == null) return;
        var o = viewer.runtimeOptions;
        o.seed = seedValue; o.randomLayout = randomLayout; o.plaza = plaza; o.villageSize = VillageValues[villageIndex]; o.villageAmount = AmountValues[amountIndex];
        o.mapWidth = MapSizes[mapSizeIndex, 0]; o.mapHeight = MapSizes[mapSizeIndex, 1];
        lastGen = "";
        viewer.GenerateWith(o);   // in the background: the map, clock and people keep going; Update reports the end
        if (!viewer.IsGenerating) lastGen = viewer.GenerationStatus.Contains("실패") ? "FAILED" : "DONE";
    }

    // one line of the window: a label, a value (tap: tap()), and - / + for numbers; or an action line (a button)
    class Row
    {
        public string label; public Func<string> value; public Action tap, minus, plus; public Func<bool> on; public bool action;
        public string help;   // shown at the bottom when the label is tapped (Korean: the pixel letters have none)
        public Row H(string text) { help = text; return this; }
        public Func<string> helpNow;   // an explanation that changes (read when shown)
        public Row Hf(Func<string> text) { helpNow = text; help = text(); return this; }
        public string Help => helpNow != null ? helpNow() : help;
    }
    Row helpRow;   // the row whose explanation shows
    int tab;   // the settings tab that shows (MAP / TIME / SKY / MORE)
    static readonly string[] TabNames = { "MAP", "TIME", "SKY", "MORE" };
    List<KeyValuePair<string, List<Row>>> sections;
    static Row R(string label, Func<string> value, Action tap = null, Action minus = null, Action plus = null, Func<bool> on = null)
    { return new Row { label = label, value = value, tap = tap, minus = minus, plus = plus, on = on }; }
    static float Step(float[] steps, float v, int dir)
    {
        int i = 0; float best = float.MaxValue;
        for (int k = 0; k < steps.Length; k++) { float d = Mathf.Abs(steps[k] - v); if (d < best) { best = d; i = k; } }
        return steps[Mathf.Clamp(i + dir, 0, steps.Length - 1)];
    }
    static string OnOff(bool b) { return b ? "ON" : "OFF"; }

    void BuildRows()
    {
        bool GameTime() { return clock == null || clock.timeSource == DotMapClock.Source.Game; }
        bool GameWeather() { return clock == null || clock.weatherSource == DotMapClock.Source.Game; }
        var map = new List<Row>
        {
            R("SEED", () => seedValue.ToString(), null, () => seedValue = Mathf.Max(1, seedValue - 1), () => seedValue = Mathf.Min(99999, seedValue + 1))
                .H("MAP NUMBER: SAME SEED + SAME OPTIONS = SAME MAP"),
            new Row { label = "RANDOM SEED", value = () => "RANDOM SEED", tap = () => seedValue = UnityEngine.Random.Range(1, 100000), action = true },
            R("LAYOUT", () => randomLayout ? "RANDOM" : "FIXED", () => randomLayout = !randomLayout)
                .H("RANDOM: NEW LAKES ROADS VILLAGES   FIXED: THE HANDMADE MAP"),
            R("VILLAGE", () => VillageValues[villageIndex].ToUpperInvariant(), () => villageIndex = (villageIndex + 1) % VillageValues.Length, on: () => randomLayout)
                .H("HOUSES PER VILLAGE: SMALL 3-5 UP TO HUGE 65-100   MIXED: EACH VILLAGE RANDOM"),
            R("VILLAGES", () => Mathf.RoundToInt(AmountValues[amountIndex] * 100).ToString(), () => amountIndex = (amountIndex + 1) % AmountValues.Length, on: () => randomLayout)
                .H("HOW MANY VILLAGES (OUT OF 100)  100 IS THE USUAL NUMBER  BY THE WATER AND IN THE WOODS"),
            R("PLAZA", () => OnOff(plaza), () => plaza = !plaza, on: () => randomLayout)
                .H("STONE SQUARE IN THE MIDDLE (OFF: ROADS START AT THE MANOR)"),
            R("SIZE", () => MapSizeNames[mapSizeIndex], () => mapSizeIndex = (mapSizeIndex + 1) % MapSizeNames.Length)
                .H("MAP AREA (1X = 880X900)  BIGGER = SLOWER   PHONE: UP TO 2X"),
            new Row { label = "MAKE MAP", value = () => viewer != null && viewer.IsGenerating ? MakingText() : "MAKE MAP", tap = () => { if (viewer != null && !viewer.IsGenerating) Generate(); }, action = true },
        };
        var time = new List<Row>
        {
            R("TIME", () => clock != null && clock.timeSource == DotMapClock.Source.Game ? "GAME" : "REAL", () => { if (clock != null) clock.timeSource = clock.timeSource == DotMapClock.Source.Real ? DotMapClock.Source.Game : DotMapClock.Source.Real; })
                .H("REAL: YOUR CLOCK   GAME: MAP TIME (FLOW HOUR DAY)"),
            R("FLOW", () => Atm != null ? OnOff(Atm.timeFlows) : "-", () => { if (Atm != null) Atm.timeFlows = !Atm.timeFlows; }, on: GameTime)
                .H("GAME TIME RUNS OR STOPS"),
            R("HOUR", () => Atm != null ? Mathf.FloorToInt(Atm.timeOfDay).ToString("00") + ":" + Mathf.FloorToInt(Atm.timeOfDay % 1f * 60f).ToString("00") : "-", null,
              () => { if (Atm != null) Atm.timeOfDay = Mathf.Repeat(Mathf.Floor(Atm.timeOfDay) - 1f, 24f); }, () => { if (Atm != null) Atm.timeOfDay = Mathf.Repeat(Mathf.Floor(Atm.timeOfDay) + 1f, 24f); }, GameTime)
                .H("GAME HOUR (- + ONE HOUR)  EVENING: LIGHTS ON  NIGHT: PEOPLE GO HOME"),
            R("DAY", () => Atm != null ? Mathf.RoundToInt(Atm.dayLengthSeconds) + "S" : "-", null,
              () => { if (Atm != null) Atm.dayLengthSeconds = Step(DaySteps, Atm.dayLengthSeconds, -1); }, () => { if (Atm != null) Atm.dayLengthSeconds = Step(DaySteps, Atm.dayLengthSeconds, 1); }, GameTime)
                .H("SECONDS PER GAME DAY  SHORTER = FASTER (PEOPLE TOO)"),
            R("SUN", () => clock != null && clock.realSun ? "REAL" : "FIXED", () => { if (clock != null) clock.realSun = !clock.realSun; })
                .Hf(() => clock != null && clock.realSun
                    ? "SUNRISE " + DotMapClock.HourText(clock.Sunrise) + "  SUNSET " + DotMapClock.HourText(clock.Sunset) + " WHERE YOU ARE TODAY   FIXED: 6:00 AND 19:00"
                    : "REAL: LIGHT FOLLOWS SUNRISE AND SUNSET WHERE YOU ARE   FIXED: 6:00 AND 19:00"),
        };
        var weather = new List<Row>
        {
            R("WEATHER", () => clock != null && clock.weatherSource == DotMapClock.Source.Game ? "GAME" : "REAL", () => { if (clock != null) clock.weatherSource = clock.weatherSource == DotMapClock.Source.Real ? DotMapClock.Source.Game : DotMapClock.Source.Real; })
                .H("REAL: WEATHER WHERE YOU ARE (ONLINE)   GAME: SKY AND AUTO"),
            R("SKY", () => Atm != null ? WeatherNames[(int)Atm.weather] : "-", () => { if (Atm != null) Atm.weather = (DotMapAtmosphere.Weather)(((int)Atm.weather + 1) % 5); }, on: GameWeather)
                .H("GAME WEATHER: SUNNY CLOUDY RAIN MIST SNOW"),
            R("SETTLE", () => OnOff(snowSettles), () => snowSettles = !snowSettles)
                .H("SNOW SETTLES ON ROOFS AND GROUND  MELTS WHEN IT STOPS"),
            R("AUTO", () => OnOff(randomWeather), () => randomWeather = !randomWeather, on: GameWeather)
                .H("WEATHER CHANGES BY ITSELF"),
            R("EVERY", () => Mathf.RoundToInt(randomWeatherSeconds) + "S", null, () => randomWeatherSeconds = Step(EverySteps, randomWeatherSeconds, -1), () => randomWeatherSeconds = Step(EverySteps, randomWeatherSeconds, 1), () => GameWeather() && randomWeather)
                .H("ABOUT HOW OFTEN AUTO CHANGES THE WEATHER"),
            R("EFFECTS", () => Atm != null ? OnOff(Atm.effectsOn) : "-", () => { if (Atm != null) Atm.effectsOn = !Atm.effectsOn; })
                .H("CLOUDS RAIN MIST NIGHT AND LIGHTS (OFF: PLAIN DAY MAP)"),
        };
        var more = new List<Row>
        {
            R("PEOPLE", () => OnOff(walkersOn), () => walkersOn = !walkersOn)
                .H("ONE PERSON PER HOUSE WALKS THE ROADS"),
            R("OUTSIDE", () => WalkersCap() > 0 ? WalkersCap().ToString() : "ALL", null, () => SetWalkersCap(-1), () => SetWalkersCap(1), () => walkersOn)
                .H("MOST PEOPLE OUT AT ONCE  HOMEBODIES STAY IN FIRST"),
            R("CLOCK", () => Mathf.RoundToInt(idleSeconds) + "S", null, () => idleSeconds = Step(IdleSteps, idleSeconds, -1), () => idleSeconds = Step(IdleSteps, idleSeconds, 1))
                .H("CLOCK COMES BACK AFTER THIS LONG WITHOUT A TOUCH"),
            R("PIXELS", () => PixelCam() != null && PixelCam().texelsPerMapPixel >= 2 ? "SHARP" : "LIGHT", () => { var pc = PixelCam(); if (pc != null) pc.texelsPerMapPixel = pc.texelsPerMapPixel >= 2 ? 1 : 2; })
                .H("SHARP: FINE RAIN   LIGHT: FASTER"),
            R("MUSIC", () => Music() != null ? OnOff(Music().musicOn) : "-", () => { if (Music() != null) Music().musicOn = !Music().musicOn; })
                .H("MUSIC THAT FOLLOWS THE WEATHER AND THE HOUR"),
            R("VOLUME", () => Music() != null ? Mathf.RoundToInt(Music().volume * 100) + "" : "-", null,
              () => { if (Music() != null) Music().volume = Mathf.Max(0f, Mathf.Round(Music().volume * 10 - 1) / 10f); },
              () => { if (Music() != null) Music().volume = Mathf.Min(1f, Mathf.Round(Music().volume * 10 + 1) / 10f); }, () => Music() != null && Music().musicOn)
                .H("MUSIC VOLUME"),
            R("FPS", () => fps.ToString(), () => { fps = fps == 60 ? 30 : 60; ApplyFps(); })
                .H("FRAMES PER SECOND  30 SAVES BATTERY  60 IS SMOOTHER"),
            R("AWAKE", () => OnOff(keepAwake), () => { keepAwake = !keepAwake; ApplyAwake(); })
                .H("ON: THE SCREEN NEVER TURNS OFF  OFF: THE PHONE TIMEOUT"),
        };
        sections = new List<KeyValuePair<string, List<Row>>>
        {
            new KeyValuePair<string, List<Row>>("MAP", map), new KeyValuePair<string, List<Row>>("TIME", time),
            new KeyValuePair<string, List<Row>>("WEATHER", weather), new KeyValuePair<string, List<Row>>("MORE", more),
        };
    }
    DotMapMusic music;
    DotMapMusic Music() { if (music == null) music = GetComponent<DotMapMusic>(); return music; }
    static DotMapPixelCamera PixelCam() { return Camera.main != null ? Camera.main.GetComponent<DotMapPixelCamera>() : null; }

    // layout in sprite pixels (scaled by sc): rows 10 high with 4 between, one tab of rows at a time
    const int RowH = 10, RowGap = 4, Pad = 7, LabelW = 62, ValueW = 62, BtnW = 8;
    static int ColW => LabelW + 8 + ValueW + 6 + BtnW + 4 + BtnW;   // LABEL  VALUE  - +

    void Settings(Event e)
    {
        if (clock == null || !clock.HasLetters) return;
        if (sections == null) BuildRows();
        if (e.type != EventType.Repaint && e.type != EventType.MouseDown) return;
        var safe = Screen.safeArea; float safeTop = Screen.height - (safe.y + safe.height);
        int statusH = RowH + RowGap;   // the MAKE MAP result line always has its room, so the window keeps its size
        int headH = RowH + RowGap + 4, tabH = RowH + RowGap + 8;
        // one tab (MAP / TIME / SKY / MORE) at a time in one column: few rows, so the letters and buttons can be big.
        // The window is as tall as the longest tab, so it keeps its size when the tab changes.
        int bodyH = 0;
        for (int si = 0; si < sections.Count; si++) bodyH = Mathf.Max(bodyH, sections[si].Value.Count * (RowH + RowGap) + (si == 0 ? statusH : 0));
        int fullW = ColW + Pad * 2, fullH = headH + tabH + bodyH + 4 + HelpH + Pad * 2;
        int sc = Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(safe.width * 0.97f / fullW, safe.height * 0.94f / fullH)));
        int w = fullW * sc, h = fullH * sc;
        var panel = new Rect(Mathf.Round(safe.x + (safe.width - w) / 2f), Mathf.Round(safeTop + (safe.height - h) / 2f), w, h);
        bool click = e.type == EventType.MouseDown; Vector2 mp = e.mousePosition;
        var keep = GUI.color;

        if (!click) { GUI.color = new Color(0.04f, 0.05f, 0.07f, 0.84f); GUI.DrawTexture(panel, Texture2D.whiteTexture); }
        float x0 = panel.x + Pad * sc, y = panel.y + Pad * sc;
        // header: SETTINGS ... X
        var close = new Rect(panel.xMax - (Pad + 8) * sc - 3 * sc, y - 3 * sc, 14 * sc, 16 * sc);
        if (click && close.Contains(mp)) { CloseSettings(); e.Use(); return; }
        if (!click) { GUI.color = Color.white; clock.PixelText("SETTINGS", x0, y, sc); clock.PixelText("X", close.x + 3 * sc, y, sc); }
        y += headH * sc;

        // the tabs: the chosen one on a light plate, the others dim
        tab = Mathf.Clamp(tab, 0, sections.Count - 1);
        float tabW = ColW * sc / (float)sections.Count;
        for (int ti = 0; ti < sections.Count; ti++)
        {
            var tr = new Rect(x0 + ti * tabW, y - 3 * sc, tabW, (RowH + 6) * sc);
            if (click && tr.Contains(mp)) { if (tab != ti) { tab = ti; helpRow = null; } e.Use(); return; }
            if (!click)
            {
                string name = TabNames[ti];
                if (ti == tab) { GUI.color = new Color(1f, 1f, 1f, 0.16f); GUI.DrawTexture(new Rect(tr.x + sc, tr.y, tr.width - 2 * sc, tr.height), Texture2D.whiteTexture); }
                GUI.color = new Color(1f, 1f, 1f, ti == tab ? 1f : 0.4f);
                clock.PixelText(name, Mathf.Round(tr.x + (tabW - DotMapClock.PixelTextWidth(name, sc)) / 2f), y, sc);
            }
        }
        if (!click) { GUI.color = new Color(1f, 1f, 1f, 0.18f); GUI.DrawTexture(new Rect(x0, y + (RowH + 3) * sc, ColW * sc, sc), Texture2D.whiteTexture); }
        y += tabH * sc;

        float colX = x0;
        {
            int si = tab;
            var sec = sections[si];
            // every hit box spans its whole row, gap included: a tap between two lines still lands on one
            float half = RowGap * sc / 2f, rowHit = (RowH + RowGap) * sc;
            foreach (var row in sec.Value)
            {
                bool on = row.on == null || row.on();
                if (row.action)
                {
                    // a button line: a lighter bar with the word in the middle
                    var bar = new Rect(colX - 2 * sc, y - 2 * sc, (ColW + 4) * sc, (RowH + 4) * sc);
                    var barHit = new Rect(colX - 2 * sc, y - half, (ColW + 4) * sc, rowHit);
                    if (click && barHit.Contains(mp)) { if (on) row.tap(); e.Use(); return; }
                    if (!click)
                    {
                        GUI.color = new Color(1f, 1f, 1f, 0.12f); GUI.DrawTexture(bar, Texture2D.whiteTexture);
                        string v = row.value(); GUI.color = new Color(1f, 1f, 1f, on ? 1f : 0.35f);
                        clock.PixelText(v, colX + (ColW * sc - DotMapClock.PixelTextWidth(v, sc)) / 2f, y, sc);
                    }
                }
                else
                {
                    float valueRight = colX + (LabelW + 8) * sc + ValueW * sc;
                    var valueRect = new Rect(colX + (LabelW + 4) * sc, y - half, (ValueW + 6) * sc, rowHit);
                    // the - and + plates end exactly at the button bar's right edge (colX + ColW + 2), 2 apart
                    var minusPlate = new Rect(colX + (ColW + 2 - 2 * (BtnW + 3) - 2) * sc, y - 2 * sc, (BtnW + 3) * sc, (RowH + 4) * sc);
                    var plusPlate = new Rect(colX + (ColW + 2 - (BtnW + 3)) * sc, y - 2 * sc, (BtnW + 3) * sc, (RowH + 4) * sc);
                    var minusRect = new Rect(minusPlate.x - sc, y - half, minusPlate.width + 2 * sc, rowHit);
                    var plusRect = new Rect(plusPlate.x - sc, y - half, plusPlate.width + 3 * sc, rowHit);
                    var labelRect = new Rect(colX - 2 * sc, y - half, (LabelW + 6) * sc, rowHit);
                    // the name: its explanation (tap again to close); also for a row that is off right now
                    if (click && labelRect.Contains(mp)) { helpRow = helpRow == row ? null : row; e.Use(); return; }
                    if (click && on)
                    {
                        if (row.minus != null && minusRect.Contains(mp)) { row.minus(); e.Use(); return; }
                        if (row.plus != null && plusRect.Contains(mp)) { row.plus(); e.Use(); return; }
                        if (row.tap != null && valueRect.Contains(mp)) { row.tap(); e.Use(); return; }
                    }
                    if (!click)
                    {
                        string v = row.value();
                        if (helpRow == row) { GUI.color = new Color(1f, 1f, 1f, 0.1f); GUI.DrawTexture(new Rect(colX - 2 * sc, y - 2 * sc, (LabelW + 6) * sc, (RowH + 4) * sc), Texture2D.whiteTexture); }
                        GUI.color = new Color(1f, 1f, 1f, helpRow == row ? 1f : on ? 0.62f : 0.25f); clock.PixelText(row.label, colX, y, sc);
                        GUI.color = new Color(1f, 1f, 1f, on ? 1f : 0.3f); clock.PixelText(v, valueRight - DotMapClock.PixelTextWidth(v, sc), y, sc);
                        // - and + on small plates, so they read as buttons
                        GUI.color = new Color(1f, 1f, 1f, on ? 0.1f : 0.04f);
                        if (row.minus != null) GUI.DrawTexture(minusPlate, Texture2D.whiteTexture);
                        if (row.plus != null) GUI.DrawTexture(plusPlate, Texture2D.whiteTexture);
                        GUI.color = new Color(1f, 1f, 1f, on ? 1f : 0.3f);
                        if (row.minus != null) clock.PixelText("-", Mathf.Round(minusPlate.x + (minusPlate.width - DotMapClock.PixelTextWidth("-", sc)) / 2f), y, sc);
                        if (row.plus != null) clock.PixelText("+", Mathf.Round(plusPlate.x + (plusPlate.width - DotMapClock.PixelTextWidth("+", sc)) / 2f), y, sc);
                    }
                }
                y += (RowH + RowGap) * sc;
            }
            if (si == 0)   // the result line's row, empty until a map is made
            {
                if (!click && lastGen.Length > 0) { GUI.color = new Color(1f, 1f, 1f, 0.45f); clock.PixelText(lastGen, colX + (ColW * sc - DotMapClock.PixelTextWidth(lastGen, sc)) / 2f, y, sc); }
            }
        }
        // the explanation box: what the tapped option does, in short English in the same pixel letters at half size
        var help = new Rect(x0, panel.yMax - (Pad + HelpH - 4) * sc, panel.width - Pad * 2 * sc, (HelpH - 4) * sc);
        if (click && help.Contains(mp)) { helpRow = null; e.Use(); return; }
        if (!click)
        {
            GUI.color = new Color(1f, 1f, 1f, 0.18f); GUI.DrawTexture(new Rect(help.x, help.y - 3 * sc, help.width, sc), Texture2D.whiteTexture);
            bool any = helpRow != null && !string.IsNullOrEmpty(helpRow.Help);
            int ts = Mathf.Max(1, sc / 2);
            GUI.color = new Color(1f, 1f, 1f, any ? 0.9f : 0.4f);
            float ly = help.y;
            foreach (var line in Wrap(any ? helpRow.Help : "TAP A NAME TO SEE WHAT IT DOES", Mathf.Max(8, Mathf.FloorToInt((help.width + ts) / (9f * ts)))))
            {
                if (ly + 8 * ts > help.yMax + ts) break;
                clock.PixelText(line, help.x, ly, ts); ly += 11 * ts;
            }
        }
        GUI.color = keep;
        if (click && panel.Contains(mp)) e.Use();   // a tap on the plate itself does nothing (and moves no map)
        else if (click) { CloseSettings(); e.Use(); }   // a tap anywhere outside the window closes it
    }
    const int HelpH = 26;   // the explanation box, in sprite pixels

    // words onto lines of at most `max` letters
    static List<string> Wrap(string text, int max)
    {
        var lines = new List<string>(); var cur = "";
        foreach (var word in text.Split(' '))
        {
            if (word.Length == 0) { if (cur.Length > 0 && cur.Length < max) cur += " "; continue; }   // keep double spaces as gaps
            string next = cur.Length == 0 ? word : (cur.EndsWith(" ", StringComparison.Ordinal) ? cur + word : cur + " " + word);
            if (next.Length <= max) cur = next;
            else { if (cur.Length > 0) lines.Add(cur.TrimEnd()); cur = word; }
        }
        if (cur.Length > 0) lines.Add(cur.TrimEnd());
        return lines;
    }
}
