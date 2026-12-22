using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

// 一起来掼蛋 Unity 版网页版（WebGL）打包入口（CI 调用 BuildWebGL.Build）
// 托管 GitHub Pages：Gzip 压缩 + 解压兜底（Pages 不发压缩头，
// 靠 loader 在浏览器内解压）；自定义模板带加载页与竖屏旋转提示
public static class BuildWebGL
{
    public static void Build()
    {
        PlayerSettings.colorSpace = ColorSpace.Gamma; // 与 iOS 版一致
        PlayerSettings.companyName = "qianboss1337";
        PlayerSettings.productName = "一起来掼蛋";
        PlayerSettings.bundleVersion = "1.9.2";
        // 服务器 IP 直连 http（延迟 ping/房间列表/更新下载）：
        // Unity 默认拦截明文请求且无按主机放行的选项，只能
        // AlwaysAllowed；实际收窄靠运行时 URL 白名单
        // （Main.Extras NormalizeUpdateUrl 只许服务器 IP 走
        // http）+ 安卓 networkSecurityConfig / iOS ATS 只
        // 放行 42.194.194.77，代码里禁止新增其他 http 地址
        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
        // 热更 DLL 运行时才加载，AOT 侧只被热更代码引用
        // 的类型裁剪会剪掉，网页版必须关裁剪（与
        // HybridCLR WebGL 口径一致）。
        PlayerSettings.SetManagedStrippingLevel(
            NamedBuildTarget.WebGL,
            ManagedStrippingLevel.Disabled);


        PlayerSettings.WebGL.template = "PROJECT:YiQiLaiGuanDan";
        PlayerSettings.WebGL.compressionFormat =
            WebGLCompressionFormat.Gzip;
        PlayerSettings.WebGL.decompressionFallback = true;
        PlayerSettings.WebGL.dataCaching = true;
        // 异常信息只留必要提示，减小包体
        PlayerSettings.WebGL.exceptionSupport =
            WebGLExceptionSupport.ExplicitlyThrownExceptionsOnly;

        // Unity 启动动画保留（与 iOS 版一致）
        PlayerSettings.SplashScreen.show = true;
        PlayerSettings.SplashScreen.showUnityLogo = true;
        PlayerSettings.SplashScreen.unityLogoStyle = PlayerSettings.SplashScreen.UnityLogoStyle.LightOnDark;
        PlayerSettings.SplashScreen.backgroundColor = new Color(0.05f, 0.11f, 0.23f, 1f);

        // 网页版走 HybridCLR 真热更：StreamingAssets 里
        // 的内置 HotUpdate.dll.bytes + aot 元数据随网页
        // 包下发，Boot 启动异步加载（不再挪出）。
        // 前置条件：构建前必须先跑 HybridBuild.
        // PrepareWebGL 把 StreamingAssets 换成 WebGL
        // 口径（WebGL 编的 DLL + Patched 元数据清单）；
        // 仓库里现存的可能是别平台口径，直接构建会把
        // 错平台 DLL 发进网页包、平台分支全错。
        // 整包门禁（见 BuildGate）：Builtin==
        // HotfixCodeVersion、AppVersion 与
        // bundleVersion 一致、StreamingAssets 为
        // WebGL 口径（Patched 清单、无 AndroidJNI、
        // 内置 DLL 哈希与 WebGL 平台 DLL 一致），
        // 不对停构建——原先此处只警告不拦，2026-12-21
        // 起改为硬门禁，不许只警告。
        if (!BuildGate.Check("WebGL"))
        {
            EditorApplication.Exit(1);
            return;
        }
        AssetDatabase.Refresh();
        var options = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/Main.unity" },
            locationPathName = "build/WebGL",
            target = BuildTarget.WebGL,
            options = BuildOptions.None
        };
        UnityEditor.Build.Reporting.BuildReport report =
            BuildPipeline.BuildPlayer(options);
        Debug.Log("BUILD_RESULT " + report.summary.result);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            EditorApplication.Exit(1);
    }
}
