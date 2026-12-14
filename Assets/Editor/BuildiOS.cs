using UnityEditor;
using UnityEngine;

// 一起来掼蛋 Unity 版 iOS 打包入口（CI 调用 BuildiOS.Build）
// 横屏双向自由翻、Bundle ID 与正式版/Godot 版并存、iOS 16+
public static class BuildiOS
{
    public static void Build()
    {
        PlayerSettings.colorSpace = ColorSpace.Gamma; // 与 Godot sRGB 直出一致，防 Linear 提亮发灰
        PlayerSettings.companyName = "qianboss1337";
        PlayerSettings.productName = "YiQiLaiGuanDan";
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.iOS, "com.qianboss1337.yiqilaiguandan.unity");
        PlayerSettings.bundleVersion = "1.1.4";
        PlayerSettings.iOS.buildNumber = "114";
        PlayerSettings.iOS.targetOSVersionString = "16.0";

        // 横屏双向自由翻：AutoRotation + 只开左右横屏、关竖屏
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
        PlayerSettings.allowedAutorotateToPortrait = false;
        PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true;
        PlayerSettings.allowedAutorotateToLandscapeRight = true;

        PlayerSettings.SplashScreen.show = false;

        // 应用图标（素材照搬自 Godot 版）
        var icon = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/icon_1024.png");
        if (icon != null)
            PlayerSettings.SetIconsForTargetGroup(BuildTargetGroup.iOS, new[] { icon });

        var options = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/Main.unity" },
            locationPathName = "build/iOS",
            target = BuildTarget.iOS,
            options = BuildOptions.None
        };
        var report = BuildPipeline.BuildPlayer(options);
        Debug.Log("BUILD_RESULT " + report.summary.result);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            EditorApplication.Exit(1);
    }
}
