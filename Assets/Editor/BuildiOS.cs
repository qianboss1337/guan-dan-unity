using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

// 一起来掼蛋 Unity 版 iOS 打包入口（CI 调用 BuildiOS.Build）
// 横屏双向自由翻、Bundle ID 与正式版/Godot 版并存、iOS 16+
public static class BuildiOS
{
    public static void Build()
    {
        PlayerSettings.gcIncremental = true; // 增量 GC 摊多帧（WebGL 不支持自动忽略）
        PlayerSettings.colorSpace = ColorSpace.Gamma; // 与 Godot sRGB 直出一致，防 Linear 提亮发灰
        PlayerSettings.companyName = "qianboss1337";
        PlayerSettings.productName = "YiQiLaiGuanDan";
        PlayerSettings.iOS.applicationDisplayName = "一起来掼蛋"; // 主屏显示名（对齐 Godot config/name）
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.iOS, "com.qianboss1337.yiqilaiguandan.unity");
        PlayerSettings.bundleVersion = "1.9";
        // 服务器 IP 直连 http（延迟 ping/房间列表/更新下载）：
        // Unity 默认拦截明文请求且无按主机放行的选项，只能
        // AlwaysAllowed；实际收窄靠运行时 URL 白名单
        // （Main.Extras NormalizeUpdateUrl 只许服务器 IP 走
        // http）+ 安卓 networkSecurityConfig / iOS ATS 只
        // 放行 42.194.194.77，代码里禁止新增其他 http 地址
        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;

        // 裁剪：显式锁定当前默认（ProjectSettings.asset 不进仓库，
        // 靠 CI 新工程默认值不可靠）。引擎代码裁剪开（默认开）；
        // 托管裁剪保持 Minimal（IL2CPP 默认），不升 Medium/High：
        // 本项目有 JsonUtility 反射解析、jslib/插件 SendMessage
        // 按名回调、ClientWebSocket/Tcp/Udp 等反射敏感路径，
        // 升档须先加 link.xml/[Preserve] 并真机回归在线/局域网/
        // 更新检测，收益不值得盲升
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SetManagedStrippingLevel(
            NamedBuildTarget.iOS, ManagedStrippingLevel.Minimal);

        PlayerSettings.iOS.buildNumber = "190";
        PlayerSettings.iOS.targetOSVersionString = "16.0";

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

        // 应用图标（素材照搬自 Godot 版）；加载失败直接构建失败，禁止无图标包流出。
        // 图标不在 Resources：Resources 全部进包，运行时从不加载
        // icon（只在打包时 SetIcons），放 Resources 会在包里多
        // 一份 1024 纹理
        var icon = LoadAppIcon();
        if (icon == null)
        {
            Debug.LogError("BUILD_FAILED 应用图标加载失败：Assets/AppIcon/icon_1024.png 不存在或未导入");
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

    // 仓库里二进制以 .b64 存，CI 只解 Assets/Resources/*.b64，
    // AppIcon 不在其中：png 不存在时自己解同目录 .b64 再导入，
    // 不依赖改 workflow（.b64 不在 Resources，不进包）
    private static Texture2D LoadAppIcon()
    {
        const string path = "Assets/AppIcon/icon_1024.png";
        if (!File.Exists(path) && File.Exists(path + ".b64"))
        {
            File.WriteAllBytes(path, Convert.FromBase64String(
                File.ReadAllText(path + ".b64")));
            AssetDatabase.ImportAsset(path,
                ImportAssetOptions.ForceUpdate);
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }
}
