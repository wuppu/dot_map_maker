using System;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

// DotMap > Generator: runs the generator inside Unity (package com.dotmapmaker.core, the same DotMapMaker.cs the
// PowerShell build uses), writes the PNGs to <dot_map_maker>/out/unity and shows them in the viewer.
public class DotMapGeneratorWindow : EditorWindow
{
    static readonly string[] SizeLabels = { "small (3~5채)", "medium (6~11채)", "large (12~19채)", "xlarge (20~29채)", "xxlarge (30~44채)", "mixed (마을마다 무작위)", "목록 (마을마다 지정)" };
    static readonly string[] SizeValues = { "small", "medium", "large", "xlarge", "xxlarge", "mixed" };
    const string ListPattern = "^(small|medium|large|xlarge|xxlarge|mixed)(,(small|medium|large|xlarge|xxlarge|mixed))*$";

    [Serializable] class Options
    {
        public string makerDir = "";   // empty: the repo this project sits in (DotMapPaths.RepoRoot)
        public int seed = 7;
        public bool randomLayout = true;
        public bool noPlaza;
        public int sizeMode = 1;
        public string sizeList = "xxlarge,small,small";
        public bool paletteRule = true;
        public bool tone;
        public bool staticClouds;
        public int maxClump = 10;
    }

    Options o = new Options();
    string status = "";
    MessageType statusType = MessageType.Info;
    const string PrefKey = "DotMapGenerator.Options";

    [MenuItem("DotMap/Generator", priority = 0)]
    static void Open() { GetWindow<DotMapGeneratorWindow>("DotMap 생성").minSize = new Vector2(360, 380); }

    void OnEnable()
    {
        string json = EditorPrefs.GetString(PrefKey, "");
        if (!string.IsNullOrEmpty(json)) { try { JsonUtility.FromJsonOverwrite(json, o); } catch { } }
        if (!string.IsNullOrEmpty(o.makerDir) && !Directory.Exists(o.makerDir)) o.makerDir = "";   // a saved folder that moved: back to this repo
    }

    void OnDisable() { Save(); }
    void Save() { EditorPrefs.SetString(PrefKey, JsonUtility.ToJson(o)); }

    string Root => string.IsNullOrEmpty(o.makerDir) ? DotMapPaths.RepoRoot : o.makerDir;
    string PackDir => Path.Combine(Root, "packs", "lakeside_village_8dir");
    string ToneRef => Path.Combine(Root, "reference", "game_background.png");
    string OutDir => Path.Combine(Root, "out", "unity");

    // first open of a fresh clone: make the default map so the viewer is not empty
    public static bool GenerateDefault()
    {
        var w = CreateInstance<DotMapGeneratorWindow>();
        try
        {
            w.OnEnable();
            if (!Directory.Exists(w.PackDir)) { Debug.LogWarning("[DotMap] sprite pack not found: " + w.PackDir + " (see packs/README.md)"); return false; }
            w.Generate();
            return true;
        }
        finally { DestroyImmediate(w); }
    }

    void OnGUI()
    {
        EditorGUI.BeginChangeCheck();
        using (new EditorGUILayout.HorizontalScope())
        {
            o.makerDir = EditorGUILayout.TextField("dot_map_maker 폴더", o.makerDir);
            if (GUILayout.Button("…", GUILayout.Width(26)))
            {
                string d = EditorUtility.OpenFolderPanel("dot_map_maker 폴더", o.makerDir, "");
                if (!string.IsNullOrEmpty(d)) o.makerDir = d.Replace('/', '\\');
            }
        }
        if (!Directory.Exists(PackDir)) EditorGUILayout.HelpBox("스프라이트 팩이 없어요: " + PackDir, MessageType.Error);

        EditorGUILayout.Space();
        using (new EditorGUILayout.HorizontalScope())
        {
            o.seed = EditorGUILayout.IntField("Seed", o.seed);
            if (GUILayout.Button("무작위", GUILayout.Width(60))) { o.seed = UnityEngine.Random.Range(1, 100000); GUI.FocusControl(null); }
        }
        o.randomLayout = EditorGUILayout.Toggle(new GUIContent("무작위 구성", "끄면 손으로 만든 기본 구성을 써요"), o.randomLayout);
        using (new EditorGUI.DisabledScope(!o.randomLayout))
        {
            o.sizeMode = EditorGUILayout.Popup("마을 규모", o.sizeMode, SizeLabels);
            if (o.sizeMode == SizeLabels.Length - 1)
            {
                o.sizeList = EditorGUILayout.TextField(new GUIContent("목록", "마을 하나씩 차례로, 쉼표로 구분 (목록 길이 = 마을 수)"), o.sizeList);
                if (!ListOk()) EditorGUILayout.HelpBox("small, medium, large, xlarge, xxlarge, mixed 를 쉼표로 이어 써 주세요. 예: xxlarge,small,small", MessageType.Warning);
            }
        }
        o.noPlaza = EditorGUILayout.Toggle(new GUIContent("광장 없음", "가운데 돌 광장(게임 보드 자리)을 빼요"), o.noPlaza);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("고급", EditorStyles.boldLabel);
        o.paletteRule = EditorGUILayout.Toggle(new GUIContent("고정 팔레트", "지형 14색, 나무 28색, 건물 8색"), o.paletteRule);
        using (new EditorGUI.DisabledScope(!File.Exists(ToneRef)))
            o.tone = EditorGUILayout.Toggle(new GUIContent("색감 맞추기 (Tone)", "reference\\game_background.png 의 색감으로 옮겨요"), o.tone && File.Exists(ToneRef));
        o.staticClouds = EditorGUILayout.Toggle(new GUIContent("구름 반사 고정", "물에 구름 반사를 그려 넣어요 (끄면 움직이는 구름으로 대신)"), o.staticClouds);
        o.maxClump = EditorGUILayout.IntSlider("나무 뭉치 최대", o.maxClump, 1, 30);
        if (EditorGUI.EndChangeCheck()) Save();

        EditorGUILayout.Space();
        using (new EditorGUI.DisabledScope(!Directory.Exists(PackDir) || (o.randomLayout && o.sizeMode == SizeLabels.Length - 1 && !ListOk())))
        {
            if (GUILayout.Button("맵 만들기", GUILayout.Height(32))) Generate();
            if (GUILayout.Button("무작위 seed로 만들기")) { o.seed = UnityEngine.Random.Range(1, 100000); Save(); Generate(); }
        }
        if (!string.IsNullOrEmpty(status)) EditorGUILayout.HelpBox(status, statusType);
        using (new EditorGUI.DisabledScope(!Directory.Exists(OutDir)))
            if (GUILayout.Button("결과 폴더 열기")) EditorUtility.RevealInFinder(OutDir);
    }

    bool ListOk() { return Regex.IsMatch(o.sizeList.Trim().ToLower().Replace(" ", ""), ListPattern); }

    public DotMapUnity.Options ToGeneratorOptions()
    {
        return new DotMapUnity.Options
        {
            seed = o.seed,
            randomLayout = o.randomLayout,
            villageSize = o.sizeMode < SizeValues.Length ? SizeValues[o.sizeMode] : o.sizeList,
            plaza = !o.noPlaza,
            paletteRule = o.paletteRule,
            staticClouds = o.staticClouds,
            maxClump = o.maxClump,
            toneRef = o.tone && File.Exists(ToneRef) ? ToneRef : null,
            packDir = PackDir,
        };
    }

    void Generate()
    {
        try
        {
            EditorUtility.DisplayProgressBar("DotMap", "seed " + o.seed + " 만드는 중…", 0.5f);
            var r = DotMapUnity.Generate(ToGeneratorOptions(), OutDir, null);
            EditorUtility.ClearProgressBar();
            int n = DotMapSetup.ImportFrom(OutDir);
            status = "seed " + o.seed + " 완료 (" + r.seconds.ToString("0.0") + "초, Unity 안에서 생성): " + r.summary + ", " + n + "장 가져옴";
            statusType = MessageType.Info;
        }
        catch (Exception ex)
        {
            EditorUtility.ClearProgressBar();
            status = "실패했어요: " + ex.Message; statusType = MessageType.Error;
            Debug.LogException(ex);
        }
        Repaint();
    }
}
