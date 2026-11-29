using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

// DotMap > 화면 미리보기: sets the Game view to a phone held upright, a phone on its side, or a PC screen, so the
// clock-and-weather layout can be checked for each (Ctrl+Alt+Shift+F1 / F2 / F3; Ctrl+Alt+1..3 belong to Unity's selection groups). The sizes are added to the Game view's list
// once. Unity keeps the Game view size API internal, so this goes through reflection; if a future Unity changes it,
// the menu just logs a warning.
static class DotMapScreenPreview
{
    [MenuItem("DotMap/화면 미리보기/세로 폰 1080×2400 %#&F1")] static void Portrait() { Use(1080, 2400, "DotMap 세로 폰"); }
    [MenuItem("DotMap/화면 미리보기/가로 폰 2400×1080 %#&F2")] static void Landscape() { Use(2400, 1080, "DotMap 가로 폰"); }
    [MenuItem("DotMap/화면 미리보기/PC 1920×1080 %#&F3")] static void Pc() { Use(1920, 1080, "DotMap PC"); }

    static void Use(int w, int h, string label)
    {
        try
        {
            var asm = typeof(Editor).Assembly;
            var sizesType = asm.GetType("UnityEditor.GameViewSizes");
            var instance = typeof(ScriptableSingleton<>).MakeGenericType(sizesType).GetProperty("instance").GetValue(null, null);
            var group = sizesType.GetProperty("currentGroup").GetValue(instance, null);
            var groupType = group.GetType();
            int total = (int)groupType.GetMethod("GetTotalCount").Invoke(group, null);
            int index = -1;
            for (int i = 0; i < total; i++)
            {
                var size = groupType.GetMethod("GetGameViewSize").Invoke(group, new object[] { i });
                var st = size.GetType();
                if ((int)st.GetProperty("width").GetValue(size, null) == w && (int)st.GetProperty("height").GetValue(size, null) == h) { index = i; break; }
            }
            if (index < 0)
            {
                var sizeType = asm.GetType("UnityEditor.GameViewSize");
                var kind = Enum.Parse(asm.GetType("UnityEditor.GameViewSizeType"), "FixedResolution");
                var size = Activator.CreateInstance(sizeType, kind, w, h, label);
                groupType.GetMethod("AddCustomSize").Invoke(group, new[] { size });
                index = total;
            }
            var gameViewType = asm.GetType("UnityEditor.GameView");
            var window = EditorWindow.GetWindow(gameViewType);
            var select = gameViewType.GetMethod("SizeSelectionCallback", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            select.Invoke(window, new object[] { index, null });
            window.Repaint();
        }
        catch (Exception ex) { Debug.LogWarning("[DotMap] couldn't set the Game view size: " + ex.Message); }
    }
}
