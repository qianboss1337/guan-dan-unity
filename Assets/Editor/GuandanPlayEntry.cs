using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
internal static class GuandanPlayEntry
{
    static GuandanPlayEntry()
    {
        EditorApplication.delayCall += Configure;
    }

    [MenuItem("Guandan/Use Main for Play")]
    static void Configure()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isUpdating)
        {
            if (!EditorApplication.isPlaying) EditorApplication.delayCall += Configure;
            return;
        }
        var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/Scenes/Main.unity");
        if (scene == null || EditorSceneManager.playModeStartScene != null) return;
        EditorSceneManager.playModeStartScene = scene;
        Debug.Log("[Guandan] Play Mode entry: Assets/Scenes/Main.unity");
    }
}
