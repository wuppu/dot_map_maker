using System.Collections.Generic;
using UnityEngine;

// Background music that follows the scene: 5 weathers x 4 times of day, three tracks each (Assets/Resources/Music, the
// user's OST "초월 : 정령의 숲", not in git; music_catalog.txt lists id | weather | time | variant | clip | approved).
//   key      the atmosphere's weather (sunny / cloudy / rain / mist / snow) and its hour: dawn 21-7, morning 7-11,
//            lunch 11-17, evening 17-21 (there is no night set: the quiet dawn tracks cover the night)
//   change   when the key has stayed new for `settleSeconds`, the old song fades out (`switchSeconds`) and the next
//            track of the new key starts only once it is silent, fading in (`switchSeconds`): two different songs never
//            sound together. Tracks of a key play in order 1 -> 2 -> 3 -> 1, each one handing over to the next with a
//            `fadeSeconds` crossfade before its end (no loop: AudioSource.loop stays off)
//   sources  two AudioSources take turns; a change in the middle of a fade reuses the quieter one, so no gain jumps
//   loading  Resources.LoadAsync (the clips are imported as streaming Vorbis); a load that a newer request overtook
//            is dropped; a clip that faded out is unloaded
// Volume and on/off are the user's (settings MUSIC / VOLUME); a clip that fails to load is skipped once per request.
public class DotMapMusic : MonoBehaviour
{
    [Tooltip("배경음악 켜기")] public bool musicOn = true;
    [Tooltip("배경음악 크기")] [Range(0, 1)] public float volume = 0.6f;
    [Tooltip("곡이 바뀔 때 겹쳐 넘어가는 시간 (초)")] [Range(1, 6)] public float fadeSeconds = 3f;
    [Tooltip("날씨·시간이 이만큼 그대로일 때 곡을 바꿔요 (초)")] [Range(0, 10)] public float settleSeconds = 2f;

    class Track { public string id, weather, time, clip; public int variant; }
    readonly Dictionary<string, List<Track>> byKey = new Dictionary<string, List<Track>>();
    readonly Dictionary<string, int> nextIndex = new Dictionary<string, int>();   // the playlist position per key

    class Voice { public AudioSource src; public float gain, target, seconds = 3f; public Track track; public bool fadingOut, waiting; }
    [Tooltip("날씨·시간이 바뀔 때: 지금 곡이 꺼지는 시간, 새 곡이 켜지는 시간 (초)")] [Range(0.3f, 4)] public float switchSeconds = 1.5f;
    Voice a, b; Voice current;
    string playingKey = "", pendingKey = ""; float pendingSince;
    int request; ResourceRequest loading; Track loadingTrack; string loadingKey;
    readonly HashSet<string> failed = new HashSet<string>();
    MapObjectsView view;

    public string NowPlaying => current != null && current.track != null ? current.track.id + " " + current.track.clip : "";
    public string Key => playingKey;

    static DotMapMusic instance;   // one player only: a second one (a scene with two viewers) would play over it
    void OnDestroy() { if (instance == this) instance = null; }

    void Awake()
    {
        if (instance != null && instance != this) { Debug.LogWarning("[DotMap] a second music player was removed"); Destroy(this); return; }
        instance = this;
        a = new Voice { src = MakeSource() }; b = new Voice { src = MakeSource() };
        if (FindAnyObjectByType<AudioListener>() == null) gameObject.AddComponent<AudioListener>();   // the viewer's camera may have none
        var cat = Resources.Load<TextAsset>("Music/music_catalog");
        if (cat == null) { Debug.Log("[DotMap] no music (Assets/Resources/Music/music_catalog.txt missing)"); return; }
        foreach (var raw in cat.text.Split('\n'))
        {
            var line = raw.Trim(); if (line.Length == 0 || line.StartsWith("#")) continue;
            var f = line.Split('|'); if (f.Length < 5) continue;
            var t = new Track { id = f[0], weather = f[1], time = f[2], variant = int.TryParse(f[3], out var v) ? v : 0, clip = f[4] };
            string key = t.weather + "/" + t.time;
            if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = new List<Track>();
            list.Add(t);
        }
        foreach (var l in byKey.Values) l.Sort((x, y) => x.variant.CompareTo(y.variant));
    }

    AudioSource MakeSource()
    {
        var s = gameObject.AddComponent<AudioSource>();
        s.playOnAwake = false; s.loop = false; s.spatialBlend = 0; s.volume = 0; s.priority = 0;
        return s;
    }

    static string TimeKey(float h)
    {
        if (h >= 7 && h < 11) return "morning";
        if (h >= 11 && h < 17) return "lunch";
        if (h >= 17 && h < 21) return "evening";
        return "dawn";
    }
    static string WeatherKey(DotMapAtmosphere.Weather w)
    {
        switch (w)
        {
            case DotMapAtmosphere.Weather.Cloudy: return "cloudy";
            case DotMapAtmosphere.Weather.Rain: return "rain";
            case DotMapAtmosphere.Weather.Mist: return "mist";
            case DotMapAtmosphere.Weather.Snow: return "snow";
            default: return "sunny";
        }
    }

    void Update()
    {
        if (!Application.isPlaying || byKey.Count == 0) return;
        if (view == null) view = FindAnyObjectByType<MapObjectsView>(FindObjectsInactive.Include);
        var atm = view != null ? view.Atmosphere : null;
        float now = Time.unscaledTime;

        // which key the scene asks for; a new one has to settle before the music follows
        string want = atm != null ? WeatherKey(atm.weather) + "/" + TimeKey(atm.timeOfDay) : "sunny/" + TimeKey(System.DateTime.Now.Hour + System.DateTime.Now.Minute / 60f);
        if (want != pendingKey) { pendingKey = want; pendingSince = now; }
        if (musicOn && loading == null && want != playingKey && now - pendingSince >= settleSeconds) Request(want);

        // the current track nears its end: the next of the same key takes over
        if (musicOn && current != null && current.src.clip != null && current.src.isPlaying && loading == null && !current.fadingOut)
        {
            float left = current.src.clip.length - current.src.time;
            if (left <= fadeSeconds + 0.05f) Request(playingKey);
        }
        if (!musicOn && current != null && !current.fadingOut) { FadeOut(current); current = null; playingKey = ""; }

        // safety net: only the current voice may play without fading out
        foreach (var v in new[] { a, b }) if (v != current && v.src.isPlaying && !v.fadingOut) FadeOut(v);

        PollLoad();
        Step(a); Step(b);

        // what is sounding, every 10 s (logcat "[DotMap] music voices"): to see an overlap when one is heard
        if (now >= nextReport)
        {
            nextReport = now + 10f;
            Debug.Log("[DotMap] music voices: A " + Describe(a) + " | B " + Describe(b) + " | key " + playingKey + (loading != null ? " | loading " + loadingTrack?.id : ""));
        }
    }
    float nextReport;
    string Describe(Voice v)
    {
        if (v.src.clip == null) return "-";
        return (v.track != null ? v.track.id : v.src.clip.name) + (v.src.isPlaying ? " playing" : " stopped") + " gain " + v.gain.ToString("0.00")
            + (v.fadingOut ? " (fading out)" : "") + (v.waiting ? " (waiting)" : "") + (v == current ? " (current)" : "") + " at " + v.src.time.ToString("0") + "/" + v.src.clip.length.ToString("0") + " s";
    }

    // start loading the next track of `key` (its playlist position moves on)
    void Request(string key)
    {
        if (!byKey.TryGetValue(key, out var list) || list.Count == 0) return;
        int idx = nextIndex.TryGetValue(key, out var i) ? i : 0;
        Track pick = null;
        for (int n = 0; n < list.Count && pick == null; n++)
        {
            var t = list[(idx + n) % list.Count];
            if (!failed.Contains(t.clip)) { pick = t; nextIndex[key] = (idx + n + 1) % list.Count; }
        }
        if (pick == null) return;   // every track of this key failed: keep what plays (or stay quiet)
        request++;
        loading = Resources.LoadAsync<AudioClip>("Music/" + pick.clip); loadingTrack = pick; loadingKey = key;
    }

    void PollLoad()
    {
        if (loading == null || !loading.isDone) return;
        var clip = loading.asset as AudioClip; var t = loadingTrack; string key = loadingKey;
        loading = null; loadingTrack = null; loadingKey = null;
        if (clip == null) { failed.Add(t.clip); Debug.LogWarning("[DotMap] music clip missing: " + t.clip); return; }
        if (!musicOn) { Resources.UnloadAsset(clip); return; }
        // the scene moved on while it loaded (a newer key that isn't the one playing): drop it, the next Update asks again
        if (key != pendingKey && key != playingKey) { Resources.UnloadAsset(clip); return; }
        // A new weather or hour: the song that plays fades out first (switchSeconds), and the new one starts only when it
        // is silent, then fades in (switchSeconds) - two different songs never sound together. The next song of the same
        // key at the end of one keeps the gentle crossfade (fadeSeconds).
        bool keyChange = key != playingKey;
        // the free voice: the one not playing, else the quieter one (stopped at once: it is nearly silent)
        Voice v = current == a ? b : a;
        if (v.src.isPlaying && v.gain > 0.001f) { var other = v == a ? b : a; if (other.gain < v.gain && other != current) v = other; }
        foreach (var o in new[] { a, b }) if (o != v && (o.src.isPlaying || o.waiting)) FadeOut(o, keyChange ? switchSeconds : fadeSeconds);
        if (v.src.clip != null) { v.src.Stop(); var old = v.src.clip; v.src.clip = null; if (old != clip) Resources.UnloadAsset(old); }
        v.src.clip = clip; v.track = t; v.gain = 0; v.target = 1; v.fadingOut = false; v.seconds = keyChange ? switchSeconds : fadeSeconds;
        v.src.time = 0; v.src.volume = 0;
        v.waiting = keyChange;   // waits for the old song to fall silent (Update starts it)
        if (!v.waiting) v.src.Play();
        current = v; playingKey = key;
        Debug.Log("[DotMap] music: " + key + " -> " + t.id + " " + t.clip + " (" + clip.length.ToString("0") + " s)");
    }

    void FadeOut(Voice v) { FadeOut(v, fadeSeconds); }
    void FadeOut(Voice v, float seconds)
    {
        if (v.waiting) { v.waiting = false; v.gain = 0; }   // never started: nothing to hear
        v.target = 0; v.fadingOut = true; v.seconds = seconds;
    }

    // move a voice's gain toward its target at a steady rate (a full fade takes the voice's seconds); a faded-out voice
    // stops and lets its clip go
    void Step(Voice v)
    {
        // a song waiting for the old one: it starts once nothing else is heard
        if (v.waiting)
        {
            var o = v == a ? b : a;
            if (o.src.isPlaying && o.gain > 0.001f) return;
            v.waiting = false; v.src.time = 0; v.src.Play();
        }
        float rate = Time.unscaledDeltaTime / Mathf.Max(0.1f, v.seconds);
        v.gain = Mathf.MoveTowards(v.gain, v.target, rate);
        v.src.volume = v.gain * volume;
        if (v.fadingOut && v.gain <= 0.0001f && v.src.clip != null)
        {
            v.src.Stop(); var old = v.src.clip; v.src.clip = null; v.track = null; v.fadingOut = false;
            if (old != null && (a.src.clip != old) && (b.src.clip != old)) Resources.UnloadAsset(old);
        }
    }
}
