using System.Collections;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

// The weather where the player is, for the clock's NOW mode (DotMapClock). Play mode only.
//   location: on a phone the device's GPS (asks for the location permission); anywhere else, or when that fails, a rough
//             position from the internet address (ipwho.is, no key) - found once per run;
//   weather:  Open-Meteo's current weather code for that position (no key), asked again every `refreshMinutes`.
// Word is "" until the first answer arrives and whenever there is no network: the clock then leaves the weather line out.
public class DotMapRealWeather : MonoBehaviour
{
    [Tooltip("현재 날씨를 다시 물어보는 간격 (분)")] [Range(5, 120)] public float refreshMinutes = 20f;
    [Tooltip("모바일에서 GPS를 써요 (위치 권한을 물어봐요). 끄거나 실패하면 인터넷 주소로 대략적인 위치를 찾아요")] public bool useGps = true;

    /// <summary>The weather as one word in A..Z (SUNNY, CLEAR, CLOUDY, FOG, RAIN, SNOW, STORM), or "" if unknown.</summary>
    public string Word { get; private set; } = "";
    /// <summary>Where the weather is for (city name from the address lookup, or "GPS"), for display or logs.</summary>
    public string Place { get; private set; } = "";
    public bool HasLocation { get; private set; }
    double lat, lon;
    /// <summary>The position found this run (degrees), for the sun times (DotMapClock); only valid with HasLocation.</summary>
    public double Lat => lat;
    public double Lon => lon;
    Coroutine loop;

    void OnEnable() { if (Application.isPlaying) loop = StartCoroutine(Run()); }
    void OnDisable() { if (loop != null) StopCoroutine(loop); loop = null; }

    IEnumerator Run()
    {
        if (useGps && Application.isMobilePlatform) yield return FromGps();
        if (!HasLocation) yield return FromAddress();
        if (!HasLocation) { Debug.Log("[DotMap] real weather: no location (offline?)"); yield break; }
        while (true)
        {
            yield return AskWeather();
            yield return new WaitForSecondsRealtime(refreshMinutes * 60f);
        }
    }

    IEnumerator FromGps()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!Permission.HasUserAuthorizedPermission(Permission.FineLocation))
        {
            Permission.RequestUserPermission(Permission.FineLocation);
            float until = Time.realtimeSinceStartup + 20f;   // the player answers the system dialog
            while (!Permission.HasUserAuthorizedPermission(Permission.FineLocation) && Time.realtimeSinceStartup < until) yield return new WaitForSecondsRealtime(0.5f);
            if (!Permission.HasUserAuthorizedPermission(Permission.FineLocation)) yield break;
        }
#endif
        if (!Input.location.isEnabledByUser) yield break;
        Input.location.Start(1000f, 1000f);   // a city-sized fix is plenty for the weather
        float wait = Time.realtimeSinceStartup + 20f;
        while (Input.location.status == LocationServiceStatus.Initializing && Time.realtimeSinceStartup < wait) yield return new WaitForSecondsRealtime(0.5f);
        if (Input.location.status == LocationServiceStatus.Running)
        {
            var d = Input.location.lastData; lat = d.latitude; lon = d.longitude; HasLocation = true; Place = "GPS";
        }
        Input.location.Stop();   // one fix is enough: no battery spent on tracking
    }

    [System.Serializable] class IpAnswer { public bool success; public double latitude, longitude; public string city; }
    IEnumerator FromAddress()
    {
        using (var req = UnityWebRequest.Get("https://ipwho.is/"))
        {
            req.timeout = 10;
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) yield break;
            IpAnswer a = null; try { a = JsonUtility.FromJson<IpAnswer>(req.downloadHandler.text); } catch { }
            if (a == null || !a.success) yield break;
            lat = a.latitude; lon = a.longitude; HasLocation = true; Place = a.city ?? "";
        }
    }

    /// <summary>Temperature in whole degrees Celsius, valid while HasTemperature.</summary>
    public int Temperature { get; private set; }
    public bool HasTemperature { get; private set; }
    [System.Serializable] class MeteoCurrent { public int weather_code; public int is_day; public float temperature_2m; }
    [System.Serializable] class MeteoAnswer { public MeteoCurrent current; }
    IEnumerator AskWeather()
    {
        string url = "https://api.open-meteo.com/v1/forecast?latitude=" + lat.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                   + "&longitude=" + lon.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "&current=weather_code,is_day,temperature_2m";
        using (var req = UnityWebRequest.Get(url))
        {
            req.timeout = 10;
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) { Word = ""; HasTemperature = false; yield break; }
            MeteoAnswer a = null; try { a = JsonUtility.FromJson<MeteoAnswer>(req.downloadHandler.text); } catch { }
            Word = a != null && a.current != null ? FromCode(a.current.weather_code, a.current.is_day == 1) : "";
            HasTemperature = a != null && a.current != null && req.downloadHandler.text.Contains("temperature_2m");
            if (HasTemperature) Temperature = Mathf.RoundToInt(a.current.temperature_2m);
        }
    }

    // WMO weather codes (Open-Meteo) -> one word the clock can spell
    public static string FromCode(int code, bool day)
    {
        if (code <= 1) return day ? "SUNNY" : "CLEAR";
        if (code <= 3) return "CLOUDY";
        if (code == 45 || code == 48) return "FOG";
        if ((code >= 51 && code <= 67) || (code >= 80 && code <= 82)) return "RAIN";
        if ((code >= 71 && code <= 77) || code == 85 || code == 86) return "SNOW";
        if (code >= 95) return "STORM";
        return "CLOUDY";
    }
}
