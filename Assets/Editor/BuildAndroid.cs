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
        PlayerSettings.gcIncremental = true; // 增量 GC 摊多帧（WebGL 不支持自动忽略）
        PlayerSettings.colorSpace = ColorSpace.Gamma; // 与 iOS/WebGL 一致
        // 服务器 IP 直连 http（延迟 ping/房间列表/更新下载）：
        // Unity 默认拦截明文请求且无按主机放行的选项，只能
        // AlwaysAllowed；实际收窄靠运行时 URL 白名单
        // （Main.Extras NormalizeUpdateUrl 只许服务器 IP 走
        // http）+ 安卓 networkSecurityConfig / iOS ATS 只
        // 放行 42.194.194.77，代码里禁止新增其他 http 地址
        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
        PlayerSettings.companyName = "qianboss1337";
        // 安卓无独立显示名设置，桌面标签即 productName
        PlayerSettings.productName = "一起来掼蛋";
        PlayerSettings.SetApplicationIdentifier(
            BuildTargetGroup.Android, "com.qianboss1337.yiqilaiguandan.unity");
        // 默认当前版本；给旧版本（V1.0-V1.2）补安卓包时 CI 用
        // 环境变量覆盖。当前版不认环境变量：workflow 文件改动
        // 受 GitHub App 权限限制可能滞后于代码（曾传 1.5/150），
        // 以代码内当前版本为准，避免打出旧版本号的包
        string envVer = System.Environment.GetEnvironmentVariable(
            "GUANDAN_VERSION");
        bool backport = envVer == "1.0" || envVer == "1.1"
            || envVer == "1.2";
        PlayerSettings.bundleVersion = backport ? envVer : "1.9";
        PlayerSettings.Android.bundleVersionCode = backport
            && int.TryParse(System.Environment.GetEnvironmentVariable(
                "GUANDAN_VERSION_CODE"), out var vc) ? vc : 190;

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
        // 裁剪：显式锁定当前默认（ProjectSettings.asset 不进仓库，
        // 靠 CI 新工程/桩文件默认值不可靠）。引擎代码裁剪开
        // （默认开）；托管裁剪保持 Minimal（IL2CPP 默认），不升
        // Medium/High：本项目有 JsonUtility 反射解析、插件
        // SendMessage 按名回调、ClientWebSocket/Tcp/Udp 等反射
        // 敏感路径，升档须先加 link.xml/[Preserve] 并真机回归
        // 在线/局域网/更新检测，收益不值得盲升
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SetManagedStrippingLevel(
            NamedBuildTarget.Android, ManagedStrippingLevel.Minimal);
        var arch = AndroidArchitecture.ARM64 | AndroidArchitecture.ARMv7;
        // 仅云端模拟器测试：GUANDAN_ANDROID_ARCH=x86_64 时加 x86_64
        // 原生架构（正式包不设此变量，仍为 ARM64+ARMv7）
        if (System.Environment.GetEnvironmentVariable(
                "GUANDAN_ANDROID_ARCH") == "x86_64")
            arch |= AndroidArchitecture.X86_64;
        PlayerSettings.Android.targetArchitectures = arch;
        // 输入模式旧版(0)：游戏全用旧版 Input，由 CI 桩文件
        // ProjectSettings.asset 的 activeInputHandler: 0 决定。
        // 不要在此用 SerializedObject 改桩文件（实测改坏启动）。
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
        // 图标不在 Resources：Resources 全部进包，运行时从不
        // 加载 icon（只在打包时 SetIcons），放 Resources 会在
        // 包里多一份 1024 纹理。旧版补包（backport）时 workflow
        // 把本文件覆盖到旧 tag，旧 tag 图标还在 Resources，
        // 故仅 backport 允许回退旧路径，当前版找不到直接失败
        var icon = LoadAppIcon(backport);
        if (icon == null)
        {
            Debug.LogError("BUILD_FAILED 应用图标加载失败：Assets/AppIcon/icon_1024.png 不存在或未导入");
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

    // 仓库里二进制以 .b64 存，CI 只解 Assets/Resources/*.b64，
    // AppIcon 不在其中：png 不存在时自己解同目录 .b64 再导入，
    // 不依赖改 workflow（.b64 不在 Resources，不进包）
    private static Texture2D LoadAppIcon(bool allowLegacyResources)
    {
        var icon = LoadIconAt("Assets/AppIcon/icon_1024.png");
        if (icon == null && allowLegacyResources)
            icon = LoadIconAt("Assets/Resources/icon_1024.png");
        return icon;
    }

    private static Texture2D LoadIconAt(string path)
    {
        if (!File.Exists(path) && File.Exists(path + ".b64"))
        {
            File.WriteAllBytes(path, Convert.FromBase64String(
                File.ReadAllText(path + ".b64")));
            AssetDatabase.ImportAsset(path,
                ImportAssetOptions.ForceUpdate);
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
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
