using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The clock-and-weather face of the viewer: a big pixel clock at the top middle of the screen over the living map,
// drawn from the letter and digit sprites in Assets/Resources/Clock (alpha1..26 = A..Z, alpha27..34 = ? ! = + - ( ) /,
// alpha35..44 = 1..9,0, alpha45 = colon, day1..7 = MON..SUN, am_pm1/2 = AM/PM).
//   HH:MM  (big)  am             the time; AM/PM small beside it (no seconds, user choice)
//   SUN NOV 29                   weekday and date
//   SUNNY 12C                    the weather and, for the real weather, the temperature
//   TIME REAL  WEATHER GAME      where each comes from (small)
// Time and weather each come from the real world or from the game, chosen apart: C switches the time (a click on the
// clock too), V the weather. Real time is the computer's clock; real weather is DotMapRealWeather (GPS or IP, Open-Meteo).
// Game time is DotMapAtmosphere's own clock (its date counts from the day the app started); game weather is the map's.
// With syncScene the scene follows the chosen sources: the light follows the real clock, the sky the real weather;
// switching eases the scene's time over transitionSeconds (the short way round the clock) and the digits roll along.
// Whole-number scales keep the pixels crisp; nothing is drawn if the sprites are missing.
// In Play mode the face is Unity UI (user choice: less work each frame): one screen-space canvas whose images are set only
// when something on the face changes (a minute, the date, the weather, a roll, the screen); the fade is the canvas group's
// alpha. The face is laid out once as a list of draws (`BuildFace`), the same list the Editor's IMGUI preview draws.
[ExecuteAlways]
public class DotMapClock : MonoBehaviour
{
    public enum Source { Real, Game }
    [Tooltip("시간: Real = 컴퓨터의 현재 시각, Game = 게임 시간 (C 키 / 시계 클릭)")] public Source timeSource = Source.Real;
    [Tooltip("날씨: Real = 지금 있는 곳의 실제 날씨, Game = 게임 날씨 (V 키)")] public Source weatherSource = Source.Real;
    [Tooltip("게임 화면의 시간·날씨도 고른 쪽을 따라요")] public bool syncScene = true;
    [Tooltip("시간 출처를 바꿀 때 화면 시간이 흘러가듯 바뀌는 시간 (초). 0이면 바로 바뀌어요")] [Range(0, 6)] public float transitionSeconds = 2f;
    [Tooltip("숫자가 바뀔 때 굴러 넘어가는 시간 (초). 0이면 바로 바뀌어요")] [Range(0, 1)] public float rollSeconds = 0.2f;
    [Tooltip("화면 위에서 시계까지의 거리 (화면 높이의 비율)")] [Range(0f, 0.4f)] public float topMargin = 0.05f;
    public bool show = true;
    /// <summary>0..1: how much of the face shows (DotMapAppUI fades it out and in, in place).</summary>
    [System.NonSerialized] public float alpha = 1f;

    static readonly string[] Months = { "JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC" };
    readonly Dictionary<string, Texture2D> tex = new Dictionary<string, Texture2D>();
    DotMapAtmosphere atm; MapObjectsView view; DotMapRealWeather real;
    DateTime gameStart; int gameDays; float lastHour = -1;
    Rect area;
    /// <summary>Where the face was drawn last (GUI coordinates): DotMapAppUI leaves the clock phase only on a tap there.</summary>
    public Rect FaceArea => area;

    void OnEnable() { LoadSprites(); gameStart = DateTime.Today; gameDays = 0; lastHour = -1; }
    float nextLoad;
    void LoadSprites()
    {
        tex.Clear();
        foreach (var t in Resources.LoadAll<Texture2D>("Clock")) tex[t.name] = t;
        nextLoad = Time.realtimeSinceStartup + 2f;   // none yet (e.g. still importing): look again in a moment
    }
    Texture2D T(string n) { tex.TryGetValue(n, out var t); return t; }
    /// <summary>The pixel letters' height in sprite pixels (from the letter A; 8 before they load), for lining text of two sizes up on one bottom.</summary>
    public int LetterHeight { get { var t = Letter('A'); return t != null ? t.height : 8; } }
    Texture2D Letter(char c)
    {
        c = char.ToUpperInvariant(c);
        if (c >= 'A' && c <= 'Z') return T("alpha" + (c - 'A' + 1));
        if (c >= '1' && c <= '9') return T("alpha" + (c - '1' + 35));
        if (c == '0') return T("alpha44");
        switch (c) { case '?': return T("alpha27"); case '!': return T("alpha28"); case '=': return T("alpha29"); case '+': return T("alpha30");
                     case '-': return T("alpha31"); case '(': return T("alpha32"); case ')': return T("alpha33"); case '/': return T("alpha34"); case ':': return T("alpha45"); }
        return null;   // a space or anything else: a gap
    }
    Texture2D Digit(int d) { return Letter((char)('0' + d)); }

    void Update()
    {
        if (Application.isPlaying && Input.GetKeyDown(KeyCode.C)) timeSource = timeSource == Source.Real ? Source.Game : Source.Real;
        if (Application.isPlaying && Input.GetKeyDown(KeyCode.V)) weatherSource = weatherSource == Source.Real ? Source.Game : Source.Real;
        if (tex.Count == 0 && Time.realtimeSinceStartup >= nextLoad) LoadSprites();
        if (real == null) { real = GetComponent<DotMapRealWeather>(); if (real == null && Application.isPlaying) real = gameObject.AddComponent<DotMapRealWeather>(); }
        // the atmosphere lives under the objects view, which may sit on an inactive object: ask the view, like MapViewer
        if (view == null) view = FindAnyObjectByType<MapObjectsView>(FindObjectsInactive.Include);
        atm = view != null ? view.Atmosphere : null;
        if (atm == null) atm = FindAnyObjectByType<DotMapAtmosphere>(FindObjectsInactive.Include);
        if (atm == null) return;
        if (holding || catching) CatchStep();
        else if (Application.isPlaying && syncScene) SyncTime();
        if (Application.isPlaying && syncScene) SyncWeather();
        UpdateSun();
        // the game's own calendar: a day on when its clock wraps past midnight (and back when stepped back)
        if (timeSource != Source.Game || timeReturning) { lastHour = -1; return; }
        float h = atm.timeOfDay;
        if (lastHour >= 0) { if (h < lastHour - 12f) gameDays++; else if (h > lastHour + 12f) gameDays--; }
        lastHour = h;
    }

    // ---- the real sun: today's sunrise and sunset where the player is ----
    // The place is the real weather's (GPS, else the internet address), kept for the next start; before one is found the
    // last one, else Seoul. The date is the clock's: today for real time, the game's own date for game time, so the days
    // grow and shrink with the seasons either way. Computed here (no network), once per date and place.
    [Tooltip("빛이 지금 있는 곳의 실제 해 뜨고 지는 시각을 따라요 (끄면 고정: 6시 해돋이, 19시 노을)")] public bool realSun = true;
    public float Sunrise { get; private set; } = DotMapAtmosphere.ModelSunrise;
    public float Sunset { get; private set; } = DotMapAtmosphere.ModelSunset;
    DateTime sunDate; double sunLat = double.NaN, sunLon = double.NaN; bool placeLoaded, placeSaved;
    void UpdateSun()
    {
        if (!Application.isPlaying) return;   // the scene keeps its saved light in the Editor
        double lat = 37.5665, lon = 126.978;   // Seoul until a place is known
        if (real != null && real.HasLocation)
        {
            lat = real.Lat; lon = real.Lon;
            if (!placeSaved && Application.isPlaying) { PlayerPrefs.SetFloat("dm_lat", (float)lat); PlayerPrefs.SetFloat("dm_lon", (float)lon); PlayerPrefs.Save(); placeSaved = true; }
        }
        else if (PlayerPrefs.HasKey("dm_lat")) { lat = PlayerPrefs.GetFloat("dm_lat"); lon = PlayerPrefs.GetFloat("dm_lon"); }
        DateTime date = timeSource == Source.Real ? DateTime.Now.Date : gameStart.AddDays(gameDays);
        if (date != sunDate || lat != sunLat || lon != sunLon)
        {
            sunDate = date; sunLat = lat; sunLon = lon;
            SunTimes(date, lat, lon, out float rise, out float set);
            Sunrise = rise; Sunset = set;
            Debug.Log("[DotMap] sun " + date.ToString("yyyy-MM-dd") + " at " + lat.ToString("0.00") + "," + lon.ToString("0.00") + ": rise " + HourText(rise) + " set " + HourText(set));
        }
        atm.realSun = realSun; atm.sunrise = Sunrise; atm.sunset = Sunset;
    }
    public static string HourText(float h) { int m = Mathf.RoundToInt(Mathf.Repeat(h, 24f) * 60f) % 1440; return (m / 60).ToString("00") + ":" + (m % 60).ToString("00"); }

    // NOAA's sunrise equation (about a minute off at most): sunrise and sunset in this device's clock hours on that date.
    // In a polar night or day there is none: a 1 hour or 23 hour day around solar noon instead.
    public static void SunTimes(DateTime date, double lat, double lon, out float rise, out float set)
    {
        double g = 2 * Math.PI / 365.0 * (date.DayOfYear - 1);
        double eq = 229.18 * (0.000075 + 0.001868 * Math.Cos(g) - 0.032077 * Math.Sin(g) - 0.014615 * Math.Cos(2 * g) - 0.040849 * Math.Sin(2 * g));
        double decl = 0.006918 - 0.399912 * Math.Cos(g) + 0.070257 * Math.Sin(g) - 0.006758 * Math.Cos(2 * g) + 0.000907 * Math.Sin(2 * g)
                    - 0.002697 * Math.Cos(3 * g) + 0.00148 * Math.Sin(3 * g);
        double la = lat * Math.PI / 180.0;
        double cosH = Math.Cos(90.833 * Math.PI / 180.0) / (Math.Cos(la) * Math.Cos(decl)) - Math.Tan(la) * Math.Tan(decl);
        double ha = cosH >= 1 ? 7.5 : cosH <= -1 ? 172.5 : Math.Acos(cosH) * 180.0 / Math.PI;   // degrees; 15 = one hour
        double noonUtc = 720 - 4 * lon - eq;   // minutes
        double offset = TimeZoneInfo.Local.GetUtcOffset(date.AddHours(12)).TotalMinutes;
        rise = (float)(((noonUtc - 4 * ha + offset) / 60.0 % 24 + 24) % 24);
        set = (float)(((noonUtc + 4 * ha + offset) / 60.0 % 24 + 24) % 24);
    }

    // ---- the scene follows the chosen sources; the game's own state comes back when switched back ----
    bool timeSynced, timeReturning, weatherSynced; float savedTime; bool savedFlow; DotMapAtmosphere.Weather savedWeather;
    float tweenFrom, tweenStart = -10;
    static float RealHours() { var n = DateTime.Now; return n.Hour + n.Minute / 60f + n.Second / 3600f; }
    void SyncTime()
    {
        float now = Time.realtimeSinceStartup;
        if (timeSource == Source.Real)
        {
            if (!timeSynced)
            {
                if (!timeReturning) { savedTime = atm.timeOfDay; savedFlow = atm.timeFlows; }   // the game's clock, kept once
                timeSynced = true; timeReturning = false; tweenFrom = atm.timeOfDay; tweenStart = now;
            }
            atm.timeFlows = false;   // the real clock moves it
            atm.timeOfDay = Tween(RealHours(), now);
        }
        else if (timeSynced || timeReturning)
        {
            if (timeSynced) { timeSynced = false; timeReturning = true; tweenFrom = atm.timeOfDay; tweenStart = now; }
            atm.timeOfDay = Tween(savedTime, now);
            if (now - tweenStart >= transitionSeconds) { atm.timeOfDay = savedTime; atm.timeFlows = savedFlow; timeReturning = false; }
        }
    }
    void SyncWeather()
    {
        if (weatherSource == Source.Real)
        {
            if (!weatherSynced) { savedWeather = atm.weather; weatherSynced = true; }
            if (real != null && real.Word.Length > 0) atm.weather = SceneWeather(real.Word);   // the atmosphere blends weathers by itself
        }
        else if (weatherSynced) { atm.weather = savedWeather; weatherSynced = false; }
    }
    // ---- after the app was closed or in the background (DotMapAppUI): the scene waits at the hour it was left
    // (Hold, while the map is made again), then runs forward to now (CatchUp), the face and the people with it: it speeds
    // up over `catchRamp` seconds to the game day's own speed (the DAY setting, user choice: never faster), keeps it, and
    // slows down again to land on now; game time then flows on as before ----
    [Tooltip("따라잡기에서 빨라지고 느려지는 데 걸리는 시간 (초)")] [Range(0.1f, 3f)] public float catchRamp = 1f;
    bool holding, catching; float holdHour, catchFrom, catchHours, catchStart, catchDur, catchPeak, catchUp; bool flowAfter;
    public bool CatchingUp => holding || catching;
    /// <summary>Game hours per second the scene runs at right now in a catch-up (0 otherwise).</summary>
    public float CatchRate
    {
        get
        {
            if (!catching || catchDur <= 0) return 0;
            float t = Time.realtimeSinceStartup - catchStart;
            return catchPeak * Mathf.Clamp01(Mathf.Min(t, catchDur - t) / catchUp);
        }
    }
    public void Hold(float hour, bool flowLater) { holding = true; catching = false; holdHour = Mathf.Repeat(hour, 24f); flowAfter = flowLater; }
    /// <summary>Run from `from` forward by `hours`, at most `maxRate` game hours per second.</summary>
    public void CatchUp(float from, float hours, float maxRate, bool flowLater)
    {
        holding = false; flowAfter = flowLater;
        catchFrom = Mathf.Repeat(from, 24f); catchHours = Mathf.Max(0, hours); catchStart = Time.realtimeSinceStartup;
        // the speed profile: up in catchUp s to catchPeak, on, down in catchUp s (too short for the full speed: a triangle)
        float R = Mathf.Max(1e-4f, maxRate), a = Mathf.Max(0.05f, catchRamp);
        if (catchHours <= 0) catchDur = 0;
        else if (catchHours >= R * a) { catchPeak = R; catchUp = a; catchDur = 2f * a + (catchHours - R * a) / R; }
        else { catchUp = Mathf.Sqrt(catchHours * a / R); catchPeak = R * catchUp / a; catchDur = 2f * catchUp; }
        catching = true;
        if (atm != null) CatchStep();
    }
    void CatchStep()
    {
        if (atm == null) return;
        atm.timeFlows = false;
        if (holding) { atm.timeOfDay = holdHour; return; }
        float t = Time.realtimeSinceStartup - catchStart;
        if (t < catchDur)
        {
            // hours covered by time t under the profile (the ramps' area grows with the square of the time in them)
            float k = catchPeak / catchUp, done;
            if (t <= catchUp) done = 0.5f * k * t * t;
            else if (t <= catchDur - catchUp) done = 0.5f * catchPeak * catchUp + catchPeak * (t - catchUp);
            else { float r = catchDur - t; done = catchHours - 0.5f * k * r * r; }
            atm.timeOfDay = Mathf.Repeat(catchFrom + Mathf.Clamp(done, 0, catchHours), 24f);
            return;
        }
        atm.timeOfDay = Mathf.Repeat(catchFrom + catchHours, 24f);
        catching = false;
        if (timeSource == Source.Game) { atm.timeFlows = flowAfter; timeSynced = false; timeReturning = false; }
        else { timeSynced = true; timeReturning = false; tweenStart = -10; savedFlow = flowAfter; }   // the real clock takes over without a tween
    }
    /// <summary>The game's own clock (its hour and flow), also while the scene shows the real time.</summary>
    public float GameHour => atm == null ? 12f : timeSource == Source.Real && (timeSynced || timeReturning) ? savedTime : atm.timeOfDay;
    public bool GameFlow => atm == null ? false : CatchingUp ? flowAfter : timeSource == Source.Real && (timeSynced || timeReturning) ? savedFlow : atm.timeFlows;
    /// <summary>Start or stop the game's own time, whatever holds it right now: a catch-up (it flows or not once it lands),
    /// the real clock (it shows when switched to game time), or the scene itself.</summary>
    public void SetGameFlow(bool flow)
    {
        if (atm == null) return;
        if (CatchingUp) flowAfter = flow;
        else if (timeSource == Source.Real && (timeSynced || timeReturning)) savedFlow = flow;
        else atm.timeFlows = flow;
    }
    /// <summary>Set the game's clock while the scene follows the real time (it shows when switched to game time).</summary>
    public void SetGameClock(float hour, bool flow) { savedTime = Mathf.Repeat(hour, 24f); savedFlow = flow; timeSynced = timeSource == Source.Real; timeReturning = false; }
    public DateTime GameDate { get { return gameStart.AddDays(gameDays); } set { gameStart = value.Date; gameDays = 0; lastHour = -1; } }
    public void AddGameDays(int days) { gameDays += days; }
    public static float RealHoursNow => RealHours();

    bool Travelling => (timeSynced || timeReturning) && Time.realtimeSinceStartup - tweenStart < transitionSeconds;
    // from tweenFrom toward `target` the short way round the clock (never more than 12 hours), slow-fast-slow
    float Tween(float target, float now)
    {
        float p = transitionSeconds > 0 ? Mathf.Clamp01((now - tweenStart) / transitionSeconds) : 1f;
        if (p >= 1f) return target;
        float e = p * p * (3f - 2f * p);
        float diff = Mathf.Repeat(target - tweenFrom + 12f, 24f) - 12f;
        return Mathf.Repeat(tweenFrom + diff * e, 24f);
    }
    // the real weather word -> the map's weathers
    static DotMapAtmosphere.Weather SceneWeather(string word)
    {
        switch (word)
        {
            case "RAIN": case "STORM": return DotMapAtmosphere.Weather.Rain;
            case "FOG": return DotMapAtmosphere.Weather.Mist;
            case "SNOW": return DotMapAtmosphere.Weather.Snow;
            default: return DotMapAtmosphere.Weather.Sunny;
        }
    }
    static string GameWeatherWord(DotMapAtmosphere.Weather w)
    {
        switch (w) { case DotMapAtmosphere.Weather.Cloudy: return "CLOUDY"; case DotMapAtmosphere.Weather.Rain: return "RAIN"; case DotMapAtmosphere.Weather.Mist: return "MIST"; case DotMapAtmosphere.Weather.Snow: return "SNOW"; default: return "SUNNY"; }
    }

    // what the face shows right now
    void Reading(out int hour, out int minute, out int second, out DateTime date)
    {
        bool sceneTime = atm != null && (timeSource == Source.Game || CatchingUp || (Application.isPlaying && syncScene && Travelling));
        if (!sceneTime)
        {
            var n = DateTime.Now; hour = n.Hour; minute = n.Minute; second = n.Second; date = n.Date;
            return;
        }
        int total = Mathf.Clamp(Mathf.FloorToInt(Mathf.Repeat(atm.timeOfDay, 24f) * 3600f), 0, 86399);   // the scene's seconds of the day
        hour = total / 3600; minute = total / 60 % 60; second = total % 60;
        date = timeSource == Source.Real ? DateTime.Now.Date : gameStart.AddDays(gameDays);
    }

    void OnGUI()
    {
        if (Application.isPlaying) return;   // (Play mode: Unity UI draws the face, Update takes the keys)
        if (!show || tex.Count == 0) return;
        if (Event.current.type != EventType.Repaint || alpha <= 0.005f) return;
        if (!BuildFace()) return;
        // the Editor's preview: the same draws in IMGUI
        var keep = GUI.color;
        foreach (var c in cmds)
        {
            GUI.color = new Color(c.col.r, c.col.g, c.col.b, c.col.a * alpha);
            if (c.clip < 0) { GUI.DrawTexture(c.r, c.tex); continue; }
            var g = clips[c.clip];
            GUI.BeginGroup(g); GUI.DrawTexture(new Rect(c.r.x - g.x, c.r.y - g.y, c.r.width, c.r.height), c.tex); GUI.EndGroup();
        }
        GUI.color = keep;
    }

    // ---- the face as a list of draws: a picture, where (GUI coordinates, top-left origin), its colour (before the
    // face's fade), and the slot it is clipped to (a rolling digit) ----
    struct Draw { public Texture tex; public Rect r; public Color col; public int clip; }
    readonly List<Draw> cmds = new List<Draw>(); readonly List<Rect> clips = new List<Rect>();
    Color cur = Color.white; int curClip = -1;
    void Add(Texture t, Rect r) { if (t != null) cmds.Add(new Draw { tex = t, r = r, col = cur, clip = curClip }); }
    void FaceText(string text, float x, float y, int scale)
    {
        foreach (char ch in text) { var t = Letter(ch); if (t != null) Add(t, new Rect(x, y, t.width * scale, t.height * scale)); x += (8 + 1) * scale; }
    }
    bool BuildFace()
    {
        cmds.Clear(); clips.Clear(); cur = Color.white; curClip = -1;
        Reading(out int hour, out int minute, out int second, out DateTime date);
        bool pm = hour >= 12; int h12 = hour % 12; if (h12 == 0) h12 = 12;
        int weekday = ((int)date.DayOfWeek + 6) % 7;   // Monday = 0
        string weather = weatherSource == Source.Real ? (real != null ? real.Word : "") : (atm != null ? GameWeatherWord(atm.weather) : "");
        string temp = weatherSource == Source.Real && real != null && real.HasTemperature && weather.Length > 0 ? real.Temperature.ToString() : "";   // the unit is drawn apart, small and raised
        string tags = "TIME " + (timeSource == Source.Real ? "REAL" : "GAME") + "  WEATHER " + (weatherSource == Source.Real ? "REAL" : "GAME");

        // The safe area (no notch, no rounded corners; in GUI coordinates, top-left origin) and the scales: s for the small
        // rows, B (twice s) for the big time, hs (half s) for AM/PM and the source tags. s grows with the screen but the
        // face (about 120 sprite pixels wide) always fits the safe width: big on a phone held upright like a lock screen,
        // smaller on a phone on its side and on PC.
        var safe = Screen.safeArea;
        float safeTop = Screen.height - (safe.y + safe.height), safeLeft = safe.x;
        int s = Mathf.Max(2, Mathf.Min(Screen.height / 270, Mathf.FloorToInt(safe.width * 0.92f / 120f))), B = s * 2, hs = Mathf.Max(1, s / 2);
        const int gap = 1, pad = 6;
        var ampm = T(pm ? "am_pm2" : "am_pm1");
        int bigW = (8 * 5 + gap * 4) * B;                                            // H H : M M
        int sideW = ampm != null ? ampm.width * hs : 0;   // am (no seconds, user choice)
        int row1 = bigW + 3 * s + sideW;
        int row2 = (26 + 5 + 26 + 5 + 17) * s;                                        // SUN NOV 29
        int unitW = (2 + 1 + 8) * hs;                                                  // ".C": a 2x2 dot and a half-size C, raised
        int row3 = TextW(weather, s) + (temp.Length > 0 ? (weather.Length > 0 ? 7 * s : 0) + TextW(temp, s) + 1 * s + unitW : 0);
        int ts = Mathf.Max(1, s / 3);                                                   // the source tags: a third of s, like a footnote
        int row4 = TextW(tags, ts);
        int innerW = Mathf.Max(Mathf.Max(row1, row2), Mathf.Max(row3, row4));
        int h = pad * s + 10 * B + 5 * s + 10 * s + (row3 > 0 ? 4 * s + 10 * s : 0) + 4 * s + 10 * ts + pad * s;
        float x0 = Mathf.Round(safeLeft + (safe.width - innerW) / 2f - pad * s), y0 = Mathf.Round(safeTop + Screen.height * topMargin);   // it stays put: only fades in and out
        area = new Rect(x0, y0, innerW + pad * 2 * s, h);
        float cx = x0 + pad * s + innerW / 2f;

        cur = new Color(0.04f, 0.05f, 0.07f, 0.62f); Add(Texture2D.whiteTexture, area);
        cur = Color.white;   // every letter white (the face's fade comes on top)
        float y = y0 + pad * s;

        // 1: HH:MM big, AM/PM beside it
        float x = Mathf.Round(cx - row1 / 2f);
        x += Roll(slots[0], h12 / 10, Digit, x, y, B) + gap * B;
        x += Roll(slots[1], h12 % 10, Digit, x, y, B) + gap * B;
        var colon = Letter(':'); if (colon != null) Add(colon, new Rect(x, y, colon.width * B, colon.height * B));
        x += 8 * B + gap * B;
        x += Roll(slots[2], minute / 10, Digit, x, y, B) + gap * B;
        x += Roll(slots[3], minute % 10, Digit, x, y, B) + 3 * s;
        if (ampm != null) Roll(slots[6], pm ? 1 : 0, v => T(v == 1 ? "am_pm2" : "am_pm1"), x, y + 10 * B - ampm.height * hs, hs);   // on the digits' baseline
        y += 10 * B + 5 * s;

        // 2: SUN NOV 29
        x = Mathf.Round(cx - row2 / 2f);
        x += Roll(slots[7], weekday, v => T("day" + (v + 1)), x, y, s) + 5 * s;
        FaceText(Months[date.Month - 1], x, y, s); x += (26 + 5) * s;
        x += Roll(slots[8], date.Day / 10, Digit, x, y, s) + gap * s;
        Roll(slots[9], date.Day % 10, Digit, x, y, s);
        y += 10 * s;

        // 3: SUNNY 12C
        if (row3 > 0)
        {
            y += 4 * s;
            x = Mathf.Round(cx - row3 / 2f);
            if (weather.Length > 0) { FaceText(weather, x, y, s); x += TextW(weather, s) + 7 * s; }
            if (temp.Length > 0)
            {
                FaceText(temp, x, y, s); x += TextW(temp, s) + 1 * s;
                Add(Texture2D.whiteTexture, new Rect(x, y, 2 * hs, 2 * hs)); x += 3 * hs;   // the degree dot, at the top
                var cel = Letter('C'); if (cel != null) Add(cel, new Rect(x, y, cel.width * hs, cel.height * hs));
            }
            y += 10 * s;
        }

        // 4: where time and weather come from: small and faint, a footnote
        y += 4 * s;
        cur = new Color(0.86f, 0.89f, 0.93f, 0.45f);
        FaceText(tags, Mathf.Round(cx - row4 / 2f), y, ts);
        return true;
    }


    // ---- Play mode: the face in Unity UI ----
    Canvas uiCanvas; CanvasGroup uiGroup; RectTransform uiRoot;
    readonly List<RectTransform> uiNodes = new List<RectTransform>(); readonly List<RawImage> uiImages = new List<RawImage>(); readonly List<RectMask2D> uiMasks = new List<RectMask2D>();
    int uiHash; int uiScreen;
    void LateUpdate() { if (Application.isPlaying) UpdateUI(); }
    void UpdateUI()
    {
        bool on = show && tex.Count > 0 && alpha > 0.005f && BuildFace();
        if (uiCanvas != null && uiNodes.Count == 0 && uiRoot != null && uiRoot.childCount > 0) { DropCanvas(); }   // (its draws forgotten: made anew)
        if (uiCanvas == null) { if (!on) return; MakeCanvas(); }
        if (uiCanvas.enabled != on) uiCanvas.enabled = on;
        if (!on) return;
        uiGroup.alpha = alpha;
        int h = cmds.Count;
        unchecked
        {
            foreach (var c in cmds) h = h * 31 + c.tex.GetHashCode() * 7 + c.r.GetHashCode() * 3 + c.col.GetHashCode() + c.clip;
            foreach (var g in clips) h = h * 17 + g.GetHashCode();
        }
        int scr = Screen.width * 65536 + Screen.height;
        if (h == uiHash && scr == uiScreen) return;   // (nothing changed on the face: nothing to do)
        uiHash = h; uiScreen = scr;
        for (int k = 0; k < cmds.Count; k++)
        {
            if (k >= uiNodes.Count) AddNode();
            var c = cmds[k]; var node = uiNodes[k]; var img = uiImages[k];
            if (!node.gameObject.activeSelf) node.gameObject.SetActive(true);
            Rect box = c.clip >= 0 ? clips[c.clip] : c.r;
            Place(node, box.x, box.y, box.width, box.height);
            uiMasks[k].enabled = c.clip >= 0;
            Place(img.rectTransform, c.r.x - box.x, c.r.y - box.y, c.r.width, c.r.height);
            if (img.texture != c.tex) img.texture = c.tex;
            img.color = c.col;
        }
        for (int k = cmds.Count; k < uiNodes.Count; k++) if (uiNodes[k].gameObject.activeSelf) uiNodes[k].gameObject.SetActive(false);
    }
    static void Place(RectTransform t, float x, float y, float w, float h)
    {
        t.anchoredPosition = new Vector2(x, -y); t.sizeDelta = new Vector2(w, h);   // (GUI coordinates: y down from the top)
    }
    const string UIName = "DotMapClock UI";
    void MakeCanvas()
    {
        // a face left from before (a script reload in Play mode forgets the canvas but keeps it on screen, frozen: two
        // clocks over each other) goes first
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            var c = transform.GetChild(i);
            if (c.name == UIName) { c.gameObject.SetActive(false); Destroy(c.gameObject); }
        }
        uiNodes.Clear(); uiImages.Clear(); uiMasks.Clear(); uiHash = 0;
        var go = new GameObject(UIName) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(transform, false);
        uiCanvas = go.AddComponent<Canvas>(); uiCanvas.renderMode = RenderMode.ScreenSpaceOverlay; uiCanvas.pixelPerfect = true; uiCanvas.sortingOrder = 0;   // (the settings' IMGUI draws over it)
        var scaler = go.AddComponent<CanvasScaler>(); scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize; scaler.scaleFactor = 1;   // one canvas unit = one screen pixel
        uiGroup = go.AddComponent<CanvasGroup>(); uiGroup.interactable = false; uiGroup.blocksRaycasts = false;   // (taps are DotMapAppUI's)
        uiRoot = go.GetComponent<RectTransform>();
    }
    void AddNode()
    {
        var n = new GameObject("draw " + uiNodes.Count, typeof(RectTransform)) { hideFlags = HideFlags.DontSave };
        var rt = n.GetComponent<RectTransform>(); rt.SetParent(uiRoot, false); TopLeft(rt);
        var mask = n.AddComponent<RectMask2D>(); mask.enabled = false;
        var im = new GameObject("image", typeof(RectTransform)) { hideFlags = HideFlags.DontSave };
        var irt = im.GetComponent<RectTransform>(); irt.SetParent(rt, false); TopLeft(irt);
        var raw = im.AddComponent<RawImage>(); raw.raycastTarget = false;
        uiNodes.Add(rt); uiImages.Add(raw); uiMasks.Add(mask);
    }
    static void TopLeft(RectTransform t) { t.anchorMin = t.anchorMax = new Vector2(0, 1); t.pivot = new Vector2(0, 1); }
    void DropCanvas()
    {
        uiCanvas.gameObject.SetActive(false); Destroy(uiCanvas.gameObject); uiCanvas = null; uiGroup = null; uiRoot = null;
        uiNodes.Clear(); uiImages.Clear(); uiMasks.Clear(); uiHash = 0;
    }
    void OnDisable() { if (uiCanvas != null) uiCanvas.enabled = false; }
    void OnDestroy()
    {
        if (uiCanvas != null) { if (Application.isPlaying) Destroy(uiCanvas.gameObject); else DestroyImmediate(uiCanvas.gameObject); }
        uiNodes.Clear(); uiImages.Clear(); uiMasks.Clear(); uiHash = 0;
    }

    static int TextW(string text, int scale) { return text.Length == 0 ? 0 : (text.Length * (8 + 1) - 1) * scale; }
    // the same pixel letters for other screens (DotMapAppUI's settings): A..Z, 0..9, ? ! = + - ( ) / : and spaces
    public bool HasLetters => tex.Count > 0;
    public static int PixelTextWidth(string text, int scale) { return TextW(text, scale); }
    public void PixelText(string text, float x, float y, int scale) { Text(text, x, y, scale); }
    void Text(string text, float x, float y, int scale)
    {
        foreach (char c in text) { var t = Letter(c); if (t != null) GUI.DrawTexture(new Rect(x, y, t.width * scale, t.height * scale), t); x += (8 + 1) * scale; }
    }

    // ---- rolling: when a slot's value changes, the old sprite slides up and out while the new one slides in from below,
    // whole sprite pixels at a time over `rollSeconds` (stepped, no smooth tween), clipped to the slot ----
    class Slot { public int shown = int.MinValue, prev; public float t0 = -10; }
    readonly Slot[] slots = { new Slot(), new Slot(), new Slot(), new Slot(), new Slot(), new Slot(), new Slot(), new Slot(), new Slot(), new Slot() };   // hh mm ss am day dd
    float Roll(Slot slot, int value, Func<int, Texture2D> sprite, float x, float y, int scale)
    {
        float now = Time.realtimeSinceStartup;
        if (slot.shown == int.MinValue) slot.shown = value;                     // first frame: just show it
        else if (value != slot.shown) { slot.prev = slot.shown; slot.shown = value; slot.t0 = now; }
        var now0 = sprite(slot.shown); if (now0 == null) return 0;
        float w = now0.width * scale, h = now0.height * scale;
        float p = rollSeconds > 0 ? Mathf.Clamp01((now - slot.t0) / rollSeconds) : 1f;
        if (p >= 1f) { Add(now0, new Rect(x, y, w, h)); return w; }
        int step = Mathf.FloorToInt(p * now0.height);                           // sprite pixels risen so far
        var old = sprite(slot.prev);
        clips.Add(new Rect(x, y, w, h)); curClip = clips.Count - 1;              // clip to the slot
        if (old != null) Add(old, new Rect(x, y - step * scale, old.width * scale, old.height * scale));
        Add(now0, new Rect(x, y + (now0.height - step) * scale, w, h));
        curClip = -1;
        return w;
    }
}
