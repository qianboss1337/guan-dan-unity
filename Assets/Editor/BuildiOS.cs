using UnityEditor;
using UnityEngine;

public static class BuildiOS
{
    public static void Build()
    {
        PlayerSettings.companyName = "qianboss1337";
        PlayerSettings.productName = "YiQiLaiGuanDan";
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.iOS, "com.qianboss1337.yiqilaiguandan.unity");
        PlayerSettings.bundleVersion = "1.1.4";
        PlayerSettings.iOS.buildNumber = "114";
        PlayerSettings.iOS.targetOSVersionString = "16.0";
        // 横屏双向自由翻：默认横屏 + 自动旋转只开左右横屏
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
        PlayerSettings.allowedAutorotateToPortrait = false;
        PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true;
        PlayerSettings.allowedAutorotateToLandscapeRight = true;
        PlayerSettings.SplashScreen.show = false;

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
