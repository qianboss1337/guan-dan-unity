using UnityEditor;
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
        PlayerSettings.bundleVersion = "1.8";
        // 服务器 IP 直连 http（延迟 ping/房间列表/更新下载）：
        // Unity 默认拦截明文请求且无按主机放行的选项，只能
        // AlwaysAllowed；实际收窄靠运行时 URL 白名单
        // （Main.Extras NormalizeUpdateUrl 只许服务器 IP 走
        // http）+ 安卓 networkSecurityConfig / iOS ATS 只
        // 放行 42.194.194.77，代码里禁止新增其他 http 地址
        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;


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

        var options = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/Main.unity" },
            locationPathName = "build/WebGL",
            target = BuildTarget.WebGL,
            options = BuildOptions.None
        };
        var report = BuildPipeline.BuildPlayer(options);
        Debug.Log("BUILD_RESULT " + report.summary.result);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            EditorApplication.Exit(1);
    }
}
