using System;
using System.Collections.Generic;
using UnityEngine;

// The app's three phases (Play mode):
//   Clock    the clock face over the map; the map doesn't move. A tap (or click) anywhere fades the clock out.
//   Explore  drag / wheel / two fingers move and zoom the camera (MapViewer.userCanMove); a gear button shows at the
//            top right. After `idleSeconds` with no input the clock fades back in.
//   Settings the gear's window, in the clock's own pixel style (the same letters, a dark plate, white text): map
//            generation, time and weather, people, screen. A row's value cycles when tapped; numbers have - and +.
// One tab of the settings at a time, as big as the screen allows; whole-number scales. Everything here (the windows, the
// place's plate, the raid notice, the buttons) is drawn in Unity UI (DotMapUILayer), the taps read from Input.
public class DotMapAppUI : MonoBehaviour
{
    public enum Phase { Clock, Explore, Settings, Places }
    [Tooltip("아무 입력이 없을 때 시계가 다시 나타나기까지 (초)")] [Range(5, 120)] public float idleSeconds = 15f;
    [Tooltip("시계가 사라지고 나타나는 시간 (초)")] [Range(0.05f, 2f)] public float fadeSeconds = 0.4f;
    public Phase phase = Phase.Clock;

    MapViewer viewer; DotMapClock clock; MapObjectsView view;
    float clockShown = 1f, lastInput; Vector3 lastMouse;
    Texture2D gear;
    Rect gearRect;

    DotMapAtmosphere Atm => view != null ? view.Atmosphere : null;

    void Start() { lastInput = Time.realtimeSinceStartup; lastMouse = Input.mousePosition; LoadSettings(); ApplyFps(); ApplyAwake(); }

    // ---- the settings are kept on the device (PlayerPrefs "dm_*"): saved when the window closes and when the app goes
    // to the background or quits, read at start. The parts that live on other components (clock, music, pixel camera,
    // atmosphere) are handed over once those exist; a map made with MAKE MAP is made again from its options at start. ----
    const int PrefsVersion = 1;
    bool hasPrefs, clockLoaded, musicLoaded, camLoaded, atmLoaded, mapLoaded;
    DotMapAtmosphere lastAtm; float dayLen = 120f; bool effects = true;   // kept across new maps (a new map resets them)
    int pTimeSrc, pWeatherSrc, pSun, pSky, pMusic, pTexels, pH24; float pHour, pVolume; bool pFlow;
    // the moment the app was left (UTC) and the game clock then: on the way back the scene runs quickly up to now
    long pAt; float pGameHour; bool pGameFlow; long pGameDate;
    bool coldPending, walkersLoaded; DotMapWalkers triedWalkers; string walkersText;
    long pausedAt;
    static string WalkersFile => System.IO.Path.Combine(Application.persistentDataPath, "dotmap_walkers.txt");

    void LoadSettings()
    {
        hasPrefs = PlayerPrefs.GetInt("dm_prefs", 0) == PrefsVersion;
        if (!hasPrefs) return;
        int I(string k, int d) { return PlayerPrefs.GetInt("dm_" + k, d); }
        float F(string k, float d) { return PlayerPrefs.GetFloat("dm_" + k, d); }
        seedValue = Mathf.Clamp(I("seed", seedValue), 1, 99999); villageSeed = I("vseed", 0); randomLayout = I("layout", 1) == 1; plaza = I("plaza", 1) == 1;
        villageIndex = Mathf.Clamp(I("village", villageIndex), 0, VillageValues.Length - 1);
        amountIndex = Mathf.Clamp(I("amount", amountIndex), 0, AmountValues.Length - 1);
        mapSizeIndex = Mathf.Clamp(I("size", mapSizeIndex), 0, MapSizes.GetLength(0) - 1);
        pTimeSrc = I("timeSrc", 0); pFlow = I("flow", 0) == 1; pHour = Mathf.Repeat(F("hour", 12f), 24f); dayLen = F("dayLen", 120f); pSun = I("sun", 1); pH24 = I("h24", 0);
        pWeatherSrc = I("weatherSrc", 0); pSky = Mathf.Clamp(I("sky", 0), 0, 4); snowSettles = I("settle", 0) == 1;
        randomWeather = I("auto", 0) == 1; randomWeatherSeconds = F("every", randomWeatherSeconds); effects = I("effects", 1) == 1;
        walkersOn = I("people", 1) == 1; monstersOn = I("monsters", 1) == 1; attackOn = I("attack", 0) == 1; capIndex = Mathf.Clamp(I("outside", capIndex), 0, CapSteps.Length - 1);
        idleSeconds = F("idle", idleSeconds); pTexels = I("texels", 2); pMusic = I("music", 1); pVolume = Mathf.Clamp01(F("volume", 0.6f));
        fps = I("fps", 0); keepAwake = I("awake", 1) == 1;
        long.TryParse(PlayerPrefs.GetString("dm_at", "0"), out pAt); long.TryParse(PlayerPrefs.GetString("dm_gameDate", "0"), out pGameDate);
        pGameHour = Mathf.Repeat(F("gameHour", pHour), 24f); pGameFlow = I("gameFlow", pFlow ? 1 : 0) == 1;
        coldPending = pAt > 0;
        try { if (System.IO.File.Exists(WalkersFile)) walkersText = System.IO.File.ReadAllText(WalkersFile); } catch (Exception) { walkersText = null; }
        optionsRead = true;   // the MAP rows show the saved values, not the scene's
    }

    // hand the saved values to the components as they appear (MapViewer adds clock, music and pixel camera in LateUpdate)
    void ApplyLoaded()
    {
        if (hasPrefs && !clockLoaded && clock != null)
        {
            clock.timeSource = pTimeSrc == 1 ? DotMapClock.Source.Game : DotMapClock.Source.Real;
            clock.weatherSource = pWeatherSrc == 1 ? DotMapClock.Source.Game : DotMapClock.Source.Real;
            clock.realSun = pSun == 1; clock.hours24 = pH24 == 1; clockLoaded = true;
            if (pGameDate > 0) clock.GameDate = new DateTime(pGameDate);
            if (clock.timeSource == DotMapClock.Source.Real) clock.SetGameClock(pGameHour, pGameFlow);
        }
        if (hasPrefs && !musicLoaded && Music() != null) { Music().musicOn = pMusic == 1; Music().volume = pVolume; musicLoaded = true; }
        if (hasPrefs && !camLoaded && PixelCam() != null) { PixelCam().texelsPerMapPixel = pTexels >= 2 ? 2 : 1; camLoaded = true; }
        var atm = Atm;
        if (atm != null && atm != lastAtm)
        {
            // a new atmosphere (start or a new map): the day length and effects come back; the first one also the saved hour,
            // flow and weather (a new map keeps those itself)
            if (hasPrefs && !atmLoaded)
            {
                atm.timeOfDay = pHour; atm.timeFlows = pFlow; atm.weather = (DotMapAtmosphere.Weather)pSky; atm.snowCover = PlayerPrefs.GetFloat("dm_snowCover", 0f); atmLoaded = true;
                float wl = PlayerPrefs.GetFloat("dm_wxLeft", -1f); if (wl >= 0) nextWeather = Time.realtimeSinceStartup + wl;
                if (coldPending && clock != null) clock.Hold(pHour, clock.timeSource == DotMapClock.Source.Game ? pFlow : pGameFlow);   // waits at the hour it was left
            }
            if (hasPrefs || lastAtm != null) { atm.dayLengthSeconds = dayLen; atm.effectsOn = effects; }
            lastAtm = atm;
        }
        else if (atm != null) { dayLen = atm.dayLengthSeconds; effects = atm.effectsOn; }
        // a map made with MAKE MAP last time is made again (in the background; the built-in map shows meanwhile)
        if (!mapLoaded && viewer != null && view != null)
        {
            mapLoaded = true;
            // the map made last: read back from its saved files (MapViewer.Start); made anew only when there are none (older installs)
            if (hasPrefs && PlayerPrefs.GetInt("dm_made", 0) == 1 && !viewer.IsGenerating && !viewer.HasSavedMap && !viewer.LoadSavedMap()) Generate(false);   // (the same villages: the saved village seed)
        }
        // the people come back where they were, on the map they were on (each new map's walkers are tried once)
        var wk = atm != null ? atm.GetComponent<DotMapWalkers>() : null;
        if (!walkersLoaded && wk != null && wk != triedWalkers && !string.IsNullOrEmpty(walkersText))   // (people and monsters; with the people off theirs go again)
        {
            triedWalkers = wk;
            if (wk.HouseCount > 0 && wk.LoadState(walkersText)) { walkersLoaded = true; walkersText = null; }
        }
        // once the map is the one that was left (made again, if it was a MAKE MAP map), time runs on from then to now
        if (coldPending && atmLoaded && clock != null && viewer != null && mapLoaded && !viewer.IsGenerating)
        {
            coldPending = false; walkersText = null;
            StartCatchUp((DateTime.UtcNow.Ticks - pAt) / (double)TimeSpan.TicksPerSecond, pHour, clock.timeSource == DotMapClock.Source.Game ? pFlow : pGameFlow);
        }
        // during a catch-up the people live as fast as the clock runs (their day is naturalDayLength seconds long), at most
        // maxPace, as when game time flows
        if (wk != null) wk.catchUp = clock != null && clock.CatchingUp ? Mathf.Clamp(clock.CatchRate * wk.naturalDayLength / 24f, 1f, wk.maxPace) : 1f;
    }

    // from `from` (the hour when the app was left) up to now: real time goes the forward way round to the clock's hour;
    // flowing game time moves on as far as it would have (whole days go to the calendar); stopped game time stays
    void StartCatchUp(double awaySeconds, float from, bool flow)
    {
        if (clock == null) return;
        float hours = 0;
        if (clock.timeSource == DotMapClock.Source.Real) hours = Mathf.Repeat(DotMapClock.RealHoursNow - from, 24f);
        else if (flow && awaySeconds > 0)
        {
            double h = awaySeconds / Mathf.Max(1f, dayLen) * 24.0; int days = (int)Math.Min(36500, Math.Floor(h / 24.0));
            clock.AddGameDays(days); hours = (float)(h - days * 24.0);
        }
        if (hours < 1f / 120f) hours = 0;
        clock.CatchUp(from, hours, 24f / Mathf.Max(1f, dayLen), flow);   // at most the game day's speed (DAY)
    }

    void SaveSettings()
    {
        if (!Application.isPlaying) return;
        void I(string k, int v) { PlayerPrefs.SetInt("dm_" + k, v); }
        void F(string k, float v) { PlayerPrefs.SetFloat("dm_" + k, v); }
        I("prefs", PrefsVersion);
        I("seed", seedValue); I("vseed", villageSeed); I("layout", randomLayout ? 1 : 0); I("plaza", plaza ? 1 : 0); I("village", villageIndex); I("amount", amountIndex); I("size", mapSizeIndex);
        var atm = Atm;
        if (atm != null)
        {
            dayLen = atm.dayLengthSeconds; effects = atm.effectsOn; I("sky", (int)atm.weather); F("snowCover", atm.snowCover);   // (the snow lying, too)
            // (while it waits to catch up the scene's hour and flow are held: the saved ones stay)
            if (!coldPending) { F("hour", atm.timeOfDay); I("flow", (clock != null && clock.timeSource == DotMapClock.Source.Game ? clock.GameFlow : atm.timeFlows) ? 1 : 0); }
        }
        F("dayLen", dayLen); I("effects", effects ? 1 : 0);
        if (clock != null) { I("timeSrc", clock.timeSource == DotMapClock.Source.Game ? 1 : 0); I("weatherSrc", clock.weatherSource == DotMapClock.Source.Game ? 1 : 0); I("sun", clock.realSun ? 1 : 0); I("h24", clock.hours24 ? 1 : 0); }
        I("settle", snowSettles ? 1 : 0); I("auto", randomWeather ? 1 : 0); F("every", randomWeatherSeconds); F("wxLeft", nextWeather > 0 ? Mathf.Max(0f, nextWeather - Time.realtimeSinceStartup) : -1f);   // (how long till the weather changes)
        I("people", walkersOn ? 1 : 0); I("monsters", monstersOn ? 1 : 0); I("attack", attackOn ? 1 : 0); I("outside", capIndex); F("idle", idleSeconds);
        if (PixelCam() != null) I("texels", PixelCam().texelsPerMapPixel);
        if (Music() != null) { I("music", Music().musicOn ? 1 : 0); F("volume", Music().volume); }
        I("fps", fps); I("awake", keepAwake ? 1 : 0);
        // the moment and the game clock, for the catch-up at the next start (not while still waiting to restore one)
        if (clock != null && atm != null && !coldPending)
        {
            PlayerPrefs.SetString("dm_at", DateTime.UtcNow.Ticks.ToString()); F("gameHour", clock.GameHour); I("gameFlow", clock.GameFlow ? 1 : 0);
            PlayerPrefs.SetString("dm_gameDate", clock.GameDate.Ticks.ToString());
            var wk = atm.GetComponent<DotMapWalkers>();
            try
            {
                string state = wk != null ? wk.SaveState() : "";   // the people (if on) and the ruin's monsters
                if (state.Length > 0) System.IO.File.WriteAllText(WalkersFile, state); else if (System.IO.File.Exists(WalkersFile)) System.IO.File.Delete(WalkersFile);
            }
            catch (Exception ex) { Debug.LogWarning("DotMap: people not saved: " + ex.Message); }
        }
        PlayerPrefs.Save();
    }
    // to the background: everything is saved; back again: the scene runs quickly up to now (the people too)
    void OnApplicationPause(bool paused)
    {
        if (!Application.isPlaying) return;
        if (paused) { SaveSettings(); pausedAt = DateTime.UtcNow.Ticks; return; }
        if (pausedAt == 0 || coldPending || clock == null || Atm == null) return;
        double away = (DateTime.UtcNow.Ticks - pausedAt) / (double)TimeSpan.TicksPerSecond; pausedAt = 0;
        if (away < 2) return;
        if (clock.CatchingUp) return;
        StartCatchUp(away, Atm.timeOfDay, clock.GameFlow);
    }
    void OnApplicationQuit() { SaveSettings(); }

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
        ReadInput();   // (before the camera's turn: a tap on a window or button never moves the map)
        if (viewer != null) viewer.userCanMove = phase == Phase.Explore;

        ApplyLoaded();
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
    static readonly string[] Stages = { "reset", "layout", "kinds", "specks", "paint", "quantize", "downsample", "edges", "objects", "outline", "palette", "layers", "lights", "clouds", "saved", "textures", "scene" };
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
    bool monstersOn = true;   // the ruin's ghosts and skeletons (settings MORE > MONSTERS), kept across new maps
    bool attackOn = false;    // raids (user choice): on, each ruin's band every night; off, one night in ten (settings MORE > ATTACK)
    void ApplyWalkers()
    {
        var atm = Atm; var wk = atm != null ? atm.GetComponent<DotMapWalkers>() : null;
        if (wk == null) return;
        wk.maxOutside = CapSteps[capIndex];
        wk.monsters = monstersOn;   // off: they go at once; on again: they come back to their ruins
        wk.raidChance = attackOn ? 1f : 0.1f;
        if (wk == appliedTo && walkersOn == appliedOn) return;
        if (walkersOn) wk.everyHouse = true; else { wk.everyHouse = false; wk.count = 0; }
        appliedTo = wk; appliedOn = walkersOn;
    }
    // how many may be out at once (0 = all), also kept across new maps
    static readonly int[] CapSteps = { 30, 60, 120, 200, 400, 0 };
    int capIndex = 2;
    int WalkersCap() { return CapSteps[capIndex]; }
    void SetWalkersCap(int dir) { capIndex = Mathf.Clamp(capIndex + dir, 0, CapSteps.Length - 1); }

    // one pass over the windows for one event: a tap (MouseDown), a key (KeyDown, the seed pad) or the drawing (Repaint)
    void Dispatch(Ev e)
    {
        int s = Mathf.Max(2, Mathf.Min(Screen.height / 270, Mathf.FloorToInt(Screen.safeArea.width * 0.92f / 120f)));

        if (phase == Phase.Clock)
        {
            // only a tap on the clock itself (with a little margin) hides it and lets the map be moved (user choice); a tap
            // anywhere else does nothing
            if (e.type == EventType.MouseDown)
            {
                ClearPlace();
                var face = clock != null ? clock.FaceArea : new Rect(0, 0, Screen.width, Screen.height);
                float m = 6f * s;
                if (face.width <= 0 || new Rect(face.x - m, face.y - m, face.width + 2 * m, face.height + 2 * m).Contains(e.mousePosition)) { phase = Phase.Explore; lastInput = Time.realtimeSinceStartup; }
                e.Use();
            }
            return;
        }
        if (e.type == EventType.MouseDown || e.type == EventType.KeyDown) lastInput = Time.realtimeSinceStartup;
        // a chosen place stays marked until a tap anywhere but its plate (user choice); that tap still does its own job
        if (phase == Phase.Explore && infoPlace != null && e.type == EventType.MouseDown)
        {
            if (infoRect.Contains(e.mousePosition)) { e.Use(); return; }
            ClearPlace();
        }

        if (phase == Phase.Settings) Settings(e);
        else if (phase == Phase.Places) Places(e);
        DrawInfo(s, e);
        DrawRaid(s, e);
        DrawGear(s, e);
        DrawMenu(s, e);
    }

    // ---- Unity UI (user choice): the windows, the place's plate, the raid notice and the buttons are one list of textured
    // boxes (DotMapUILayer, over the clock's), laid out by the same code that reads the taps. Input comes from Input in
    // Update (a press of the first button or a touch, and the seed pad's keys), each a pass of Dispatch; LateUpdate makes
    // the drawing pass and the layer touches the UI only when the list changed. ----
    class Ev   // what Dispatch is handed: like an IMGUI event, for the same layout code
    {
        public EventType type; public Vector2 mousePosition; public KeyCode keyCode; public bool used;
        public void Use() { type = EventType.Used; used = true; }
    }
    DotMapUILayer layer;
    DotMapUILayer Layer => layer ?? (layer = new DotMapUILayer("DotMapAppUI UI", 10));
    Color col = Color.white;   // the colour of what is added next
    static readonly KeyCode[] PadKeys =
    {
        KeyCode.Alpha0, KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3, KeyCode.Alpha4, KeyCode.Alpha5, KeyCode.Alpha6, KeyCode.Alpha7, KeyCode.Alpha8, KeyCode.Alpha9,
        KeyCode.Keypad0, KeyCode.Keypad1, KeyCode.Keypad2, KeyCode.Keypad3, KeyCode.Keypad4, KeyCode.Keypad5, KeyCode.Keypad6, KeyCode.Keypad7, KeyCode.Keypad8, KeyCode.Keypad9,
        KeyCode.Backspace, KeyCode.Return, KeyCode.KeypadEnter, KeyCode.Escape,
    };
    static Vector2 MouseGui() { var m = Input.mousePosition; return new Vector2(m.x, Screen.height - m.y); }   // (GUI coordinates: y down)
    void ReadInput()
    {
        if (Input.mouseScrollDelta.y != 0 && phase != Phase.Clock) lastInput = Time.realtimeSinceStartup;
        if (Input.GetMouseButtonDown(0))
        {
            var e = new Ev { type = EventType.MouseDown, mousePosition = MouseGui() };
            Dispatch(e);
            if (e.used && viewer != null) viewer.uiPressFrame = Time.frameCount;   // the viewer leaves that press alone (no double tap)
        }
        if (phase == Phase.Settings && seedPad)
            foreach (var k in PadKeys) if (Input.GetKeyDown(k)) Dispatch(new Ev { type = EventType.KeyDown, keyCode = k, mousePosition = MouseGui() });
    }
    void LateUpdate()
    {
        if (!Application.isPlaying) return;
        var L = Layer; L.Clear(); col = Color.white;
        Dispatch(new Ev { type = EventType.Repaint, mousePosition = MouseGui() });
        L.Show(transform, L.cmds.Count > 0);
    }
    void OnDisable() { if (layer != null) layer.Hide(); }
    void Fill(Rect r) { Layer.Add(Texture2D.whiteTexture, r, col); }
    void Img(Rect r, Texture t) { Layer.Add(t, r, col); }
    void Txt(string text, float x, float y, int scale)   // the clock's pixel letters, 9 sprite pixels apart
    {
        foreach (char c in text) { var t = clock.LetterTexture(c); if (t != null) Layer.Add(t, new Rect(x, y, t.width * scale, t.height * scale), col); x += (8 + 1) * scale; }
    }

    // ---- the gear button, top right of the safe area, fading in as the clock goes ----
    void DrawGear(int s, Ev e)
    {
        if (phase == Phase.Settings || phase == Phase.Places) return;   // the windows have their own X
        if (gear == null) gear = MakeGear();
        var safe = Screen.safeArea; float safeTop = Screen.height - (safe.y + safe.height);
        float size = (gear.width + 6) * s;
        gearRect = new Rect(safe.xMax - size - 4 * s, safeTop + 4 * s, size, size);
        if (e.type == EventType.MouseDown && gearRect.Contains(e.mousePosition)) { OpenSettings(); e.Use(); return; }
        if (e.type != EventType.Repaint) return;
        float a = 1f - (clock != null ? clock.alpha : 0f);
        col = new Color(0.04f, 0.05f, 0.07f, 0.62f * a); Fill(gearRect);
        col = new Color(1f, 1f, 1f, a);
        Img(new Rect(gearRect.x + 3 * s, gearRect.y + 3 * s, gear.width * s, gear.height * s), gear);
    }

    // =====================================================================================================
    // the places (user choice): a menu button top left opens a list of the castle, every village and every mine, by
    // name (random per map, layer_villages.csv). A tap on one closes the list, glides the camera there and rings its
    // buildings (DotMapHighlight, steady); a plate at the bottom names it and counts its buildings by kind and its people
    // by job. Both stay until a tap anywhere but the plate (user choice).
    // =====================================================================================================
    Texture2D menuIcon; Rect menuRect;
    int placesPage; DotMapVillage infoPlace; Rect infoRect;
    readonly List<DotMapVillage> places = new List<DotMapVillage>();

    void DrawMenu(int s, Ev e)
    {
        if (phase != Phase.Explore) return;
        if (menuIcon == null) menuIcon = MakeIcon(new[]
        {
            "...........", "XXXXXXXXXXX", "XXXXXXXXXXX", "...........", "...........", "XXXXXXXXXXX", "XXXXXXXXXXX", "...........", "...........", "XXXXXXXXXXX", "XXXXXXXXXXX",
        }, "DotMap menu");
        var safe = Screen.safeArea; float safeTop = Screen.height - (safe.y + safe.height);
        float size = (menuIcon.width + 6) * s;
        menuRect = new Rect(safe.x + 4 * s, safeTop + 4 * s, size, size);
        if (e.type == EventType.MouseDown && menuRect.Contains(e.mousePosition)) { OpenPlaces(); e.Use(); return; }
        if (e.type != EventType.Repaint) return;
        float a = 1f - (clock != null ? clock.alpha : 0f);
        col = new Color(0.04f, 0.05f, 0.07f, 0.62f * a); Fill(menuRect);
        col = new Color(1f, 1f, 1f, a);
        Img(new Rect(menuRect.x + 3 * s, menuRect.y + 3 * s, menuIcon.width * s, menuIcon.height * s), menuIcon);
    }

    void OpenPlaces()
    {
        places.Clear();
        var root = view != null ? view.transform : null;
        if (root != null) places.AddRange(root.GetComponentsInChildren<DotMapVillage>(true));
        // the castle first, then the villages by number, then the mines
        places.Sort((a, b) => a.kind != b.kind ? ((int)a.kind).CompareTo((int)b.kind) : a.number.CompareTo(b.number));
        placesPage = 0; phase = Phase.Places;
    }
    void ClosePlaces() { phase = Phase.Explore; lastInput = Time.realtimeSinceStartup; }

    static string PlaceTitle(DotMapVillage p)
    {
        if (!string.IsNullOrEmpty(p.placeName)) return p.placeName;
        return p.kind == DotMapVillage.Kind.Castle ? "CASTLE" : p.kind == DotMapVillage.Kind.Mine ? "MINE " + p.number : "VILLAGE " + p.number;
    }
    static string PlaceValue(DotMapVillage p)
    {
        return p.BuildingCount.ToString();   // every building it has (user choice: the column is BUILDINGS; the castle is one)
    }

    void SelectPlace(DotMapVillage p)
    {
        ClosePlaces();
        if (p == null) return;
        if (viewer != null) viewer.MoveTo(p.WorldCentre);
        DotMapHighlight.Show(p);
        infoPlace = p;
    }
    void ClearPlace() { if (infoPlace == null) return; infoPlace = null; infoRect = Rect.zero; DotMapHighlight.Clear(); }

    const int PlacesW = 176, PlacesRows = 10;
    void Places(Ev e)
    {
        if (clock == null || !clock.HasLetters) return;
        if (e.type != EventType.Repaint && e.type != EventType.MouseDown) return;
        var safe = Screen.safeArea; float safeTop = Screen.height - (safe.y + safe.height);
        int headH = RowH + RowGap + 4, colH = RowH + RowGap, footH = RowH + RowGap + 4;
        int fullW = PlacesW + Pad * 2, fullH = headH + colH + PlacesRows * (RowH + RowGap) + footH + Pad * 2;
        int sc = Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(safe.width * 0.97f / fullW, safe.height * 0.94f / fullH)));
        int w = fullW * sc, h = fullH * sc;
        var panel = new Rect(Mathf.Round(safe.x + (safe.width - w) / 2f), Mathf.Round(safeTop + (safe.height - h) / 2f), w, h);
        bool click = e.type == EventType.MouseDown; Vector2 mp = e.mousePosition;
        if (!click) { col = new Color(0.04f, 0.05f, 0.07f, 0.84f); Fill(panel); }
        float x0 = panel.x + Pad * sc, y = panel.y + Pad * sc, right = x0 + PlacesW * sc;
        // header: PLACES ... X
        var close = new Rect(panel.xMax - (Pad + 8) * sc - 3 * sc, y - 3 * sc, 14 * sc, 16 * sc);
        if (click && close.Contains(mp)) { ClosePlaces(); e.Use(); return; }
        if (!click) { col = Color.white; Txt("PLACES", x0, y, sc); Txt("X", close.x + 3 * sc, y, sc); }
        y += headH * sc;
        // the column names, dim
        if (!click)
        {
            col = new Color(1f, 1f, 1f, 0.4f); Txt("NAME", x0, y, sc); Txt("BUILDINGS", right - DotMapClock.PixelTextWidth("BUILDINGS", sc), y, sc);
            col = new Color(1f, 1f, 1f, 0.18f); Fill(new Rect(x0, y + (RowH + 2) * sc, PlacesW * sc, sc));
        }
        y += colH * sc;
        int pages = Mathf.Max(1, (places.Count + PlacesRows - 1) / PlacesRows); placesPage = Mathf.Clamp(placesPage, 0, pages - 1);
        float half = RowGap * sc / 2f, rowHit = (RowH + RowGap) * sc;
        for (int i = placesPage * PlacesRows; i < places.Count && i < (placesPage + 1) * PlacesRows; i++)
        {
            var p = places[i]; if (p == null) continue;
            var hit = new Rect(x0 - 2 * sc, y - half, (PlacesW + 4) * sc, rowHit);
            if (click && hit.Contains(mp)) { SelectPlace(p); e.Use(); return; }
            if (!click)
            {
                if (hit.Contains(mp)) { col = new Color(1f, 1f, 1f, 0.08f); Fill(new Rect(hit.x, y - 2 * sc, hit.width, (RowH + 4) * sc)); }
                bool dim = p.kind == DotMapVillage.Kind.Village && p.ruined;
                col = new Color(1f, 1f, 1f, dim ? 0.55f : 1f); Txt(PlaceTitle(p), x0, y, sc);
                // what it is, small and grey one space after the name (user choice), standing on the same line
                int ts = Mathf.Max(1, sc / 2);
                string kindWord = p.kind == DotMapVillage.Kind.Castle ? "CASTLE" : p.kind == DotMapVillage.Kind.Mine ? "MINE" : p.ruined ? "RUIN" : "VILLAGE";
                col = new Color(1f, 1f, 1f, 0.5f); Txt(kindWord, x0 + DotMapClock.PixelTextWidth(PlaceTitle(p), sc) + sc + 8 * ts, y + clock.LetterHeight * (sc - ts), ts);
                string v = PlaceValue(p); col = new Color(1f, 1f, 1f, 0.62f); Txt(v, right - DotMapClock.PixelTextWidth(v, sc), y, sc);
            }
            y += (RowH + RowGap) * sc;
        }
        if (places.Count == 0 && !click) { col = new Color(1f, 1f, 1f, 0.45f); Txt("NO PLACES", x0, y, sc); }
        // pages: PREV  1/3  NEXT
        float fy = panel.yMax - (Pad + RowH + 2) * sc;
        if (pages > 1)
        {
            // each word in the middle of its plate: the same room on both sides
            float pw = DotMapClock.PixelTextWidth("PREV", sc) + 8 * sc, nw = DotMapClock.PixelTextWidth("NEXT", sc) + 8 * sc;
            var prev = new Rect(x0 - 2 * sc, fy - half, pw, rowHit); var next = new Rect(right + 2 * sc - nw, fy - half, nw, rowHit);
            if (click && prev.Contains(mp)) { placesPage = (placesPage + pages - 1) % pages; e.Use(); return; }
            if (click && next.Contains(mp)) { placesPage = (placesPage + 1) % pages; e.Use(); return; }
            if (!click)
            {
                col = new Color(1f, 1f, 1f, 0.1f); Fill(new Rect(prev.x, fy - 2 * sc, prev.width, (RowH + 4) * sc)); Fill(new Rect(next.x, fy - 2 * sc, next.width, (RowH + 4) * sc));
                col = Color.white; Txt("PREV", prev.x + 4 * sc, fy, sc); Txt("NEXT", next.x + 4 * sc, fy, sc);
                string pg = (placesPage + 1) + "/" + pages; col = new Color(1f, 1f, 1f, 0.62f); Txt(pg, x0 + (PlacesW * sc - DotMapClock.PixelTextWidth(pg, sc)) / 2f, fy, sc);
            }
        }
        if (click && panel.Contains(mp)) e.Use();
        else if (click) { ClosePlaces(); e.Use(); }   // a tap outside closes it
    }

    DotMapWalkers RaidWalkers() { return Atm != null ? Atm.GetComponent<DotMapWalkers>() : null; }
    // while the monsters are on a raid: a small line at the top (MARCH ON / FIGHT AT / RETREAT FROM and the village)
    void DrawRaid(int s, Ev e)
    {
        if (e.type != EventType.Repaint || phase != Phase.Explore || clock == null || !clock.HasLetters) return;
        var w = RaidWalkers(); if (w == null || !w.RaidActive) return;
        string t = w.RaidStatus; if (t.Length == 0) return;
        var safe = Screen.safeArea; float safeTop = Screen.height - (safe.y + safe.height);
        int sc = Mathf.Max(1, s / 2) + 1;
        float tw = DotMapClock.PixelTextWidth(t, sc);
        var plate = new Rect(Mathf.Round(safe.x + (safe.width - tw) / 2f - 5 * sc), safeTop + 6 * s, Mathf.Round(tw + 10 * sc), 16 * sc);
        col = new Color(0.04f, 0.05f, 0.07f, 0.8f); Fill(plate);
        col = new Color(1f, 0.72f, 0.6f, 1f); Txt(t, plate.x + 5 * sc, plate.y + 3 * sc, sc);
    }

    // the chosen place's plate at the bottom: its name, what it is, its buildings by kind and its people by job
    void DrawInfo(int s, Ev e)
    {
        if (infoPlace == null) { infoRect = Rect.zero; return; }
        if (phase != Phase.Explore || clock == null || !clock.HasLetters) return;
        if (e.type != EventType.Repaint) return;
        var safe = Screen.safeArea; float safeTop = Screen.height - (safe.y + safe.height);
        var p = infoPlace;
        string kind = p.kind == DotMapVillage.Kind.Castle ? "CASTLE" : p.kind == DotMapVillage.Kind.Mine ? "MINE" : p.ruined ? "RUINED VILLAGE" : "VILLAGE";
        // buildings: the total, then each kind
        var kinds = p.BuildingKinds(); int total = 0; foreach (var k in kinds) total += k.Value;
        string bl = ""; foreach (var k in kinds) bl += (bl.Length > 0 ? "  " : "") + k.Key + " " + k.Value;
        // people: the total, then each job they have
        var wk = Atm != null ? Atm.GetComponent<DotMapWalkers>() : null;
        int people = -1; string pl = "";
        if (wk != null && p.kind != DotMapVillage.Kind.Mine)
        {
            var jobs = wk.JobsIn(p.buildings); people = 0; foreach (int c in jobs) people += c;
            for (int j = 0; j < jobs.Length; j++) if (jobs[j] > 0) pl += (pl.Length > 0 ? "  " : "") + DotMapWalkers.JobNames[j] + " " + jobs[j];
            if (people == 0) pl = "NOBODY LIVES HERE";
            if (people == 0 && p.kind == DotMapVillage.Kind.Castle) people = -1;   // a castle with no houses at its gate: no people line
        }
        // the ruin's monsters by kind (user choice: purple ghosts, white skeletons)
        int monsters = -1; string ml = "";
        if (wk != null && wk.monsters && p.kind == DotMapVillage.Kind.Village && p.ruined)
        {
            var mk = wk.MonsterKindsIn(p); monsters = 0; foreach (int c in mk) monsters += c;
            for (int j = 0; j < mk.Length; j++) if (mk[j] > 0) ml += (ml.Length > 0 ? "  " : "") + DotMapWalkers.MonsterNames[j] + " " + mk[j];
        }
        int sc = Mathf.Max(1, Mathf.Min(s, Mathf.FloorToInt(safe.width * 0.94f / 200f))), ts = Mathf.Max(1, sc / 2);
        float w = Mathf.Min(safe.width * 0.94f, 220 * sc);
        int perLine = Mathf.Max(8, Mathf.FloorToInt((w - 12 * sc + ts) / (9f * ts)));
        // under the name, all in the small letters: what it is (grey), the totals (white), the details under each (grey)
        // the totals white, their details grey under them; buildings, people and monsters a little apart (user choice)
        var lines = new List<(string text, bool white, bool gap)>();
        void Add(string text, bool white, bool gap = false) { bool first = true; foreach (var l in Wrap(text, perLine)) { lines.Add((l, white, gap && first)); first = false; } }
        int blockGap = 5 * ts;
        Add("BUILDINGS " + total, true); if (bl.Length > 0) Add(bl, false);
        if (people >= 0) { Add("PEOPLE " + people, true, true); if (pl.Length > 0) Add(pl, false); }
        if (monsters >= 0) { Add("MONSTERS " + monsters, true, true); if (ml.Length > 0) Add(ml, false); }
        int gaps = 0; foreach (var l in lines) if (l.gap) gaps++;
        float h = (6 + RowH + 3) * sc + lines.Count * 11 * ts + gaps * blockGap + 6 * sc;
        infoRect = new Rect(Mathf.Round(safe.x + (safe.width - w) / 2f), Mathf.Round(safeTop + safe.height - h - 6 * sc), Mathf.Round(w), Mathf.Round(h));
        col = new Color(0.04f, 0.05f, 0.07f, 0.8f); Fill(infoRect);
        float x = infoRect.x + 6 * sc, y = infoRect.y + 6 * sc;
        // the name, and one space after it what it is, small and grey, standing on the same line (user choice)
        string title = PlaceTitle(p);
        col = Color.white; Txt(title, x, y, sc);
        col = new Color(1f, 1f, 1f, 0.6f); Txt(kind, x + DotMapClock.PixelTextWidth(title, sc) + sc + 8 * ts, y + clock.LetterHeight * (sc - ts), ts);
        y += (RowH + 3) * sc;
        foreach (var l in lines) { if (l.gap) y += blockGap; col = l.white ? Color.white : new Color(1f, 1f, 1f, 0.6f); Txt(l.text, x, y, ts); y += 11 * ts; }
    }

    static Texture2D MakeIcon(string[] rows, string name)
    {
        int n = rows.Length, wd = rows[0].Length;
        var t = new Texture2D(wd, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave, name = name };
        var px = new Color32[wd * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < wd; x++) px[(n - 1 - y) * wd + x] = rows[y][x] == 'X' ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0);
        t.SetPixels32(px); t.Apply(false);
        return t;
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
    void OnDestroy()
    {
        foreach (var t in new[] { gear, menuIcon }) if (t != null) { if (Application.isPlaying) Destroy(t); else DestroyImmediate(t); }
        if (layer != null) layer.Destroy();
        DotMapHighlight.Clear();
    }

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
    void CloseSettings() { phase = Phase.Explore; lastInput = Time.realtimeSinceStartup; seedPad = false; SaveSettings(); }

    // the villages' own seed (user choice: nobody sets it; every MAKE MAP draws a new one, so a seed keeps its land, lakes,
    // river and castle while its villages change); kept so the same map can be made again
    int villageSeed;
    void Generate(bool newVillages = true)
    {
        if (viewer == null) return;
        var o = viewer.runtimeOptions;
        if (newVillages) villageSeed = UnityEngine.Random.Range(1, 1000000);   // (not new: the saved one, 0 for a map made before it existed)
        o.villageSeed = villageSeed;
        o.seed = seedValue; o.randomLayout = randomLayout; o.plaza = plaza; o.villageSize = VillageValues[villageIndex]; o.villageAmount = AmountValues[amountIndex];
        o.mapWidth = MapSizes[mapSizeIndex, 0]; o.mapHeight = MapSizes[mapSizeIndex, 1];
        lastGen = "";
        if (Application.isPlaying) { PlayerPrefs.SetInt("dm_made", 1); SaveSettings(); }   // this map comes back at the next start
        viewer.GenerateWith(o);  // in the background: the map, clock and people keep going; Update reports the end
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
            R("SEED", () => seedValue.ToString(), () => { seedPad = true; seedText = ""; }, () => seedValue = Mathf.Max(1, seedValue - 1), () => seedValue = Mathf.Min(99999, seedValue + 1))
                .H("MAP NUMBER: SAME SEED + SAME OPTIONS = SAME MAP  TAP THE NUMBER TO TYPE ONE"),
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
            R("FORMAT", () => clock != null && clock.hours24 ? "24H" : "12H", () => { if (clock != null) clock.hours24 = !clock.hours24; })
                .H("12H: 1 TO 12 WITH AM AND PM   24H: 00 TO 23"),
            // (the game clock's own flow: a catch-up or the real clock holds the scene's, so it goes through the clock; user: it would not toggle)
            R("FLOW", () => Atm == null ? "-" : OnOff(clock != null ? clock.GameFlow : Atm.timeFlows),
              () => { if (Atm == null) return; if (clock != null) clock.SetGameFlow(!clock.GameFlow); else Atm.timeFlows = !Atm.timeFlows; })
                .H("GAME TIME RUNS OR STOPS (WITH TIME REAL IT SHOWS IN GAME TIME)"),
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
            R("MONSTERS", () => OnOff(monstersOn), () => monstersOn = !monstersOn)
                .H("GHOSTS AND SKELETONS THAT HAUNT THE RUIN AT NIGHT"),
            R("ATTACK", () => OnOff(attackOn), () => attackOn = !attackOn, on: () => monstersOn)
                .H("ON: EVERY RUIN RAIDS EVERY NIGHT  OFF: EACH RUIN ONE NIGHT IN TEN"),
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

    // ---- typing a seed (user choice): a tap on the SEED number opens a number pad in the same pixel style (1-9, DEL, 0,
    // OK; on a PC the number keys, Backspace, Enter and Escape work too); 1..99999 ----
    bool seedPad; string seedText = "";
    void SeedPad(Ev e)
    {
        void Done(bool keep)
        {
            if (keep && int.TryParse(seedText, out int v) && v > 0) seedValue = Mathf.Clamp(v, 1, 99999);
            seedPad = false; seedText = "";
        }
        void Press(string k)
        {
            if (k == "OK") { Done(true); return; }
            if (k == "DEL") { if (seedText.Length > 0) seedText = seedText.Substring(0, seedText.Length - 1); return; }
            if (seedText.Length < 5 && !(seedText.Length == 0 && k == "0")) seedText += k;
        }
        if (e.type == EventType.KeyDown)
        {
            var kc = e.keyCode;
            if (kc >= KeyCode.Alpha0 && kc <= KeyCode.Alpha9) Press(((int)(kc - KeyCode.Alpha0)).ToString());
            else if (kc >= KeyCode.Keypad0 && kc <= KeyCode.Keypad9) Press(((int)(kc - KeyCode.Keypad0)).ToString());
            else if (kc == KeyCode.Backspace) Press("DEL");
            else if (kc == KeyCode.Return || kc == KeyCode.KeypadEnter) Press("OK");
            else if (kc == KeyCode.Escape) Done(false);
            else return;
            e.Use(); return;
        }
        if (e.type != EventType.Repaint && e.type != EventType.MouseDown) return;
        var safe = Screen.safeArea; float safeTop = Screen.height - (safe.y + safe.height);
        const int KeyH = RowH + 8, KeyGap = 4;
        int headH = RowH + RowGap + 4, showH = RowH + RowGap + 8;
        int fullW = ColW + Pad * 2, fullH = headH + showH + 4 * (KeyH + KeyGap) + Pad * 2;
        int sc = Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(safe.width * 0.97f / fullW, safe.height * 0.94f / fullH)));
        int w = fullW * sc, h = fullH * sc;
        var panel = new Rect(Mathf.Round(safe.x + (safe.width - w) / 2f), Mathf.Round(safeTop + (safe.height - h) / 2f), w, h);
        bool click = e.type == EventType.MouseDown; Vector2 mp = e.mousePosition;
        if (!click) { col = new Color(0.04f, 0.05f, 0.07f, 0.9f); Fill(panel); }
        float x0 = panel.x + Pad * sc, y = panel.y + Pad * sc;
        // header: SEED ... X (closes without changing it)
        var close = new Rect(panel.xMax - (Pad + 8) * sc - 3 * sc, y - 3 * sc, 14 * sc, 16 * sc);
        if (click && close.Contains(mp)) { Done(false); e.Use(); return; }
        if (!click) { col = Color.white; Txt("SEED", x0, y, sc); Txt("X", close.x + 3 * sc, y, sc); }
        y += headH * sc;
        // what has been typed, on a light bar (the current seed, dim, before the first key)
        if (!click)
        {
            col = new Color(1f, 1f, 1f, 0.12f); Fill(new Rect(x0 - 2 * sc, y - 3 * sc, (ColW + 4) * sc, (RowH + 6) * sc));
            string shown = seedText.Length > 0 ? seedText : seedValue.ToString();
            col = new Color(1f, 1f, 1f, seedText.Length > 0 ? 1f : 0.4f);
            Txt(shown, x0 + (ColW * sc - DotMapClock.PixelTextWidth(shown, sc)) / 2f, y, sc);
        }
        y += showH * sc;
        // the keys, three to a row
        string[] keys = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "DEL", "0", "OK" };
        float kw = (ColW + 4 - 2 * KeyGap) * sc / 3f;
        for (int i = 0; i < keys.Length; i++)
        {
            var r = new Rect(Mathf.Round(x0 - 2 * sc + (i % 3) * (kw + KeyGap * sc)), Mathf.Round(y + (i / 3) * (KeyH + KeyGap) * sc), Mathf.Round(kw), KeyH * sc);
            if (click && r.Contains(mp)) { Press(keys[i]); e.Use(); return; }
            if (!click)
            {
                col = new Color(1f, 1f, 1f, keys[i] == "OK" ? 0.2f : 0.1f); Fill(r);
                col = Color.white; Txt(keys[i], Mathf.Round(r.x + (r.width - DotMapClock.PixelTextWidth(keys[i], sc)) / 2f), r.y + 4 * sc, sc);
            }
        }
        if (click && panel.Contains(mp)) e.Use();
        else if (click) { Done(false); e.Use(); }   // a tap outside: closed, the seed unchanged
    }

    void Settings(Ev e)
    {
        if (clock == null || !clock.HasLetters) return;
        if (seedPad) { SeedPad(e); return; }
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

        if (!click) { col = new Color(0.04f, 0.05f, 0.07f, 0.84f); Fill(panel); }
        float x0 = panel.x + Pad * sc, y = panel.y + Pad * sc;
        // header: SETTINGS ... X
        var close = new Rect(panel.xMax - (Pad + 8) * sc - 3 * sc, y - 3 * sc, 14 * sc, 16 * sc);
        if (click && close.Contains(mp)) { CloseSettings(); e.Use(); return; }
        if (!click) { col = Color.white; Txt("SETTINGS", x0, y, sc); Txt("X", close.x + 3 * sc, y, sc); }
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
                if (ti == tab) { col = new Color(1f, 1f, 1f, 0.16f); Fill(new Rect(tr.x + sc, tr.y, tr.width - 2 * sc, tr.height)); }
                col = new Color(1f, 1f, 1f, ti == tab ? 1f : 0.4f);
                Txt(name, Mathf.Round(tr.x + (tabW - DotMapClock.PixelTextWidth(name, sc)) / 2f), y, sc);
            }
        }
        if (!click) { col = new Color(1f, 1f, 1f, 0.18f); Fill(new Rect(x0, y + (RowH + 3) * sc, ColW * sc, sc)); }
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
                        col = new Color(1f, 1f, 1f, 0.12f); Fill(bar);
                        string v = row.value(); col = new Color(1f, 1f, 1f, on ? 1f : 0.35f);
                        Txt(v, colX + (ColW * sc - DotMapClock.PixelTextWidth(v, sc)) / 2f, y, sc);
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
                        // the chosen name on a plate just around its letters (user choice: as wide as the name, the same room each side)
                        if (helpRow == row) { col = new Color(1f, 1f, 1f, 0.1f); Fill(new Rect(colX - 2 * sc, y - 2 * sc, DotMapClock.PixelTextWidth(row.label, sc) + 4 * sc, (RowH + 4) * sc)); }
                        col = new Color(1f, 1f, 1f, helpRow == row ? 1f : on ? 0.62f : 0.25f); Txt(row.label, colX, y, sc);
                        col = new Color(1f, 1f, 1f, on ? 1f : 0.3f); Txt(v, valueRight - DotMapClock.PixelTextWidth(v, sc), y, sc);
                        // - and + on small plates, so they read as buttons
                        col = new Color(1f, 1f, 1f, on ? 0.1f : 0.04f);
                        if (row.minus != null) Fill(minusPlate);
                        if (row.plus != null) Fill(plusPlate);
                        col = new Color(1f, 1f, 1f, on ? 1f : 0.3f);
                        if (row.minus != null) Txt("-", Mathf.Round(minusPlate.x + (minusPlate.width - DotMapClock.PixelTextWidth("-", sc)) / 2f), y, sc);
                        if (row.plus != null) Txt("+", Mathf.Round(plusPlate.x + (plusPlate.width - DotMapClock.PixelTextWidth("+", sc)) / 2f), y, sc);
                    }
                }
                y += (RowH + RowGap) * sc;
            }
            if (si == 0)   // the result line's row, empty until a map is made
            {
                if (!click && lastGen.Length > 0) { col = new Color(1f, 1f, 1f, 0.45f); Txt(lastGen, colX + (ColW * sc - DotMapClock.PixelTextWidth(lastGen, sc)) / 2f, y, sc); }
            }
        }
        // the explanation box: what the tapped option does, in short English in the same pixel letters at half size
        var help = new Rect(x0, panel.yMax - (Pad + HelpH - 4) * sc, panel.width - Pad * 2 * sc, (HelpH - 4) * sc);
        if (click && help.Contains(mp)) { helpRow = null; e.Use(); return; }
        if (!click)
        {
            col = new Color(1f, 1f, 1f, 0.18f); Fill(new Rect(help.x, help.y - 3 * sc, help.width, sc));
            bool any = helpRow != null && !string.IsNullOrEmpty(helpRow.Help);
            int ts = Mathf.Max(1, sc / 2);
            col = new Color(1f, 1f, 1f, any ? 0.9f : 0.4f);
            float ly = help.y;
            foreach (var line in Wrap(any ? helpRow.Help : "TAP A NAME TO SEE WHAT IT DOES", Mathf.Max(8, Mathf.FloorToInt((help.width + ts) / (9f * ts)))))
            {
                if (ly + 8 * ts > help.yMax + ts) break;
                Txt(line, help.x, ly, ts); ly += 11 * ts;
            }
        }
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
