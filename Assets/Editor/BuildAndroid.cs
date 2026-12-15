using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

// 一起来掼蛋 Unity 版安卓打包入口（CI 调用 BuildAndroid.Build）
// 完全按 Unity iOS 版 V1.3：同一套代码/画面/功能，包名与 iOS
// Bundle ID 一致，不兼容旧原生安卓版。签名用新版专用钥匙，
// CI 环境变量提供 keystore 时用之（保证以后更新可覆盖升级）；
// 未提供时 debug 签名兜底（只能全新安装/卸载重装）。
// keystore 与密码只走 GitHub Secrets 环境变量，绝不进仓库。
public static class BuildAndroid
{
    public static void Build()
    {
        PlayerSettings.colorSpace = ColorSpace.Gamma; // 与 iOS/WebGL 一致
        PlayerSettings.companyName = "qianboss1337";
        // 安卓无独立显示名设置，桌面标签即 productName
        PlayerSettings.productName = "一起来掼蛋";
        PlayerSettings.SetApplicationIdentifier(
            BuildTargetGroup.Android, "com.qianboss1337.yiqilaiguandan.unity");
        PlayerSettings.bundleVersion = "1.3";
        PlayerSettings.Android.bundleVersionCode = 130; // 对齐 iOS buildNumber

        // minSdk 26（Android 8.0）：Unity 6.3 最低支持 API 25，
        // 取 26 覆盖绝大多数现役设备且自适应图标等 API 齐全；
        // targetSdk 自动取 CI 已装 SDK 的最高可用版本
        PlayerSettings.Android.minSdkVersion =
            AndroidSdkVersions.AndroidApiLevel26;
        PlayerSettings.Android.targetSdkVersion =
            AndroidSdkVersions.AndroidApiLevelAuto;

        // IL2CPP + ARM64/ARMv7。Unity 6.3 的 x86-64 仅限既有项目，
        // 系统要求只列 ARMv7/ARM64，模拟器靠 ARM 转译运行（待实测）
        PlayerSettings.SetScriptingBackend(
            NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        var arch = AndroidArchitecture.ARM64 | AndroidArchitecture.ARMv7;
        // 仅云端模拟器测试：GUANDAN_ANDROID_ARCH=x86_64 时加 x86_64
        // 原生架构（正式包不设此变量，仍为 ARM64+ARMv7）
        if (System.Environment.GetEnvironmentVariable(
                "GUANDAN_ANDROID_ARCH") == "x86_64")
            arch |= AndroidArchitecture.X86_64;
        PlayerSettings.Android.targetArchitectures = arch;
        // 输入模式必须旧版(0)：游戏全用旧版 Input（触摸/鼠标/返回键），工程未装新版输入包，Both(2)启动即被杀，
        // CI 桩 ProjectSettings 缺省为新版 Input System，旧 Input
        // 每帧抛异常导致 Update 中断、卡在首页背景（模拟器实测）
        var psAssets = AssetDatabase.LoadAllAssetsAtPath(
            "ProjectSettings/ProjectSettings.asset");
        if (psAssets.Length > 0)
        {
            var psObj = new SerializedObject(psAssets[0]);
            var inputProp = psObj.FindProperty("activeInputHandler");
            if (inputProp != null)
            {
                inputProp.intValue = 0; // 0 = Input Manager (Old)
                psObj.ApplyModifiedProperties();
            }
        }
        EditorUserBuildSettings.buildAppBundle = false; // 出 APK 非 AAB

        // 横屏双向自由翻：AutoRotation + 只开左右横屏、关竖屏（同 iOS）
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
        PlayerSettings.allowedAutorotateToPortrait = false;
        PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true;
        PlayerSettings.allowedAutorotateToLandscapeRight = true;

        PlayerSettings.Android.startInFullscreen = true;
        PlayerSettings.Android.androidIsGame = true;
        // 局域网联机 + 更新检测都要联网，清单强制带 INTERNET 权限；
        // 其余局域网/震动权限由 AndroidPostProcess 注入生成清单
        PlayerSettings.Android.forceInternetPermission = true;
        // 渲染进刘海/挖孔区（背景全屏铺满），内容边距由 Main.ComputeSafe
        // 按 Screen.safeArea 左右对称内缩，与 iPhone 灵动岛同一套逻辑
        PlayerSettings.Android.renderOutsideSafeArea = true;
        // 返回键走传统 KeyCode.Escape（Main.HandleAndroidBack），
        // 关预测性返回，避免 Android 13+ 手势绕过游戏内返回逻辑
        PlayerSettings.Android.predictiveBackSupport = false;

        // Unity 启动动画保留（与 iOS 版一致）
        PlayerSettings.SplashScreen.show = true;
        PlayerSettings.SplashScreen.showUnityLogo = true;
        PlayerSettings.SplashScreen.unityLogoStyle = PlayerSettings.SplashScreen.UnityLogoStyle.LightOnDark;
        PlayerSettings.SplashScreen.backgroundColor = new Color(0.05f, 0.11f, 0.23f, 1f);

        // 应用图标（素材照搬自 Godot 版）；加载失败直接构建失败。
        // 注：SetIconsForTargetGroup 写的是默认/旧式图标槽位；
        // 自适应图标 API（AndroidPlatformIconKind）在 Android 扩展
        // 程序集里，iOS/WebGL 的 CI 没装安卓模块时引用会编译失败，
        // 故不用；桌面图标实际呈现待真机确认
        var icon = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/icon_1024.png");
        if (icon == null)
        {
            Debug.LogError("BUILD_FAILED 应用图标加载失败：Assets/Resources/icon_1024.png 不存在或未导入");
            EditorApplication.Exit(1);
            return;
        }
        PlayerSettings.SetIconsForTargetGroup(BuildTargetGroup.Android, new[] { icon });

        if (!ConfigureSigning())
        {
            EditorApplication.Exit(1);
            return;
        }

        Directory.CreateDirectory("build/Android");
        var options = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/Main.unity" },
            locationPathName = "build/Android/YiQiLaiGuanDan.apk",
            target = BuildTarget.Android,
            options = BuildOptions.None
        };
        var report = BuildPipeline.BuildPlayer(options);
        Debug.Log("BUILD_RESULT " + report.summary.result);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            EditorApplication.Exit(1);
    }

    // 签名配置：环境变量四件齐全才用自定义 keystore；一件都没有
    // 走 debug 签名并打警告；只配了一部分视为 CI 配置错误，
    // 直接失败，禁止静默产出签名不对、无法覆盖升级的包
    private static bool ConfigureSigning()
    {
        string keystorePath = Environment.GetEnvironmentVariable(
            "ANDROID_KEYSTORE_PATH");
        string keystorePass = Environment.GetEnvironmentVariable(
            "ANDROID_KEYSTORE_PASSWORD");
        string keyAlias = Environment.GetEnvironmentVariable(
            "ANDROID_KEY_ALIAS");
        string keyPass = Environment.GetEnvironmentVariable(
            "ANDROID_KEY_PASSWORD");

        bool any = !string.IsNullOrEmpty(keystorePath)
            || !string.IsNullOrEmpty(keystorePass)
            || !string.IsNullOrEmpty(keyAlias)
            || !string.IsNullOrEmpty(keyPass);
        if (!any)
        {
            PlayerSettings.Android.useCustomKeystore = false;
            Debug.LogWarning("ANDROID_SIGNING 未提供 keystore 环境变量，"
                + "本次为 debug 签名：只能全新安装，覆盖旧版需先卸载");
            return true;
        }
        if (string.IsNullOrEmpty(keystorePath)
            || string.IsNullOrEmpty(keystorePass)
            || string.IsNullOrEmpty(keyAlias)
            || string.IsNullOrEmpty(keyPass)
            || !File.Exists(keystorePath))
        {
            Debug.LogError("BUILD_FAILED keystore 环境变量不完整或文件不存在"
                + "（ANDROID_KEYSTORE_PATH/PASSWORD、ANDROID_KEY_ALIAS、"
                + "ANDROID_KEY_PASSWORD 须四件齐全）");
            return false;
        }
        PlayerSettings.Android.useCustomKeystore = true;
        PlayerSettings.Android.keystoreName = keystorePath;
        PlayerSettings.Android.keystorePass = keystorePass;
        PlayerSettings.Android.keyaliasName = keyAlias;
        PlayerSettings.Android.keyaliasPass = keyPass;
        Debug.Log("ANDROID_SIGNING 使用 CI 提供的自定义 keystore 签名");
        return true;
    }
}
