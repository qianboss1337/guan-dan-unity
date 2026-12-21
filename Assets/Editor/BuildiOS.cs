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
        PlayerSettings.iOS.applicationDisplayName = "一起来掼蛋"; // 主屏显示名（对齐 Godot config/name）
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.iOS, "com.qianboss1337.yiqilaiguandan.unity");
        PlayerSettings.bundleVersion = "1.9.2";
        // 服务器 IP 直连 http（延迟 ping/房间列表/更新下载）：
        // Unity 默认拦截明文请求且无按主机放行的选项，只能
        // AlwaysAllowed；实际收窄靠运行时 URL 白名单
        // （Main.Extras NormalizeUpdateUrl 只许服务器 IP 走
        // http）+ 安卓 networkSecurityConfig / iOS ATS 只
        // 放行 42.194.194.77，代码里禁止新增其他 http 地址
        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;

        PlayerSettings.iOS.buildNumber = "192";
        PlayerSettings.iOS.targetOSVersionString = "16.0";

        // 整包门禁：Builtin==HotfixCodeVersion、
        // AppVersion 与 bundleVersion 一致、
        // StreamingAssets 为 iOS 口径（见 BuildGate），
        // 不对停构建不许只警告
        if (!BuildGate.Check("iOS"))
        {
            EditorApplication.Exit(1);
            return;
        }

        // 横屏双向自由翻：AutoRotation + 只开左右横屏、关竖屏
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
        PlayerSettings.allowedAutorotateToPortrait = false;
        PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true;
        PlayerSettings.allowedAutorotateToLandscapeRight = true;

        // Unity 启动动画（Hayden 要求保留，如 Godot 版保留引擎标志）：开启并显示 Unity 标志
        PlayerSettings.SplashScreen.show = true;
        PlayerSettings.SplashScreen.showUnityLogo = true;
        PlayerSettings.SplashScreen.unityLogoStyle = PlayerSettings.SplashScreen.UnityLogoStyle.LightOnDark;
        // 启动背景深蓝（对齐 Godot boot_splash/bg_color=Color(0.05, 0.11, 0.23, 1)）
        PlayerSettings.SplashScreen.backgroundColor = new Color(0.05f, 0.11f, 0.23f, 1f);

        // 应用图标（素材照搬自 Godot 版）；加载失败直接构建失败，禁止无图标包流出
        var icon = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/icon_1024.png");
        if (icon == null)
        {
            Debug.LogError("BUILD_FAILED 应用图标加载失败：Assets/Resources/icon_1024.png 不存在或未导入");
            EditorApplication.Exit(1);
            return;
        }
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
