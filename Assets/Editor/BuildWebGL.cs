using System.IO;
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
        PlayerSettings.bundleVersion = "1.9";
        // 服务器 IP 直连 http（延迟 ping/房间列表/更新下载）：
        // Unity 默认拦截明文请求且无按主机放行的选项，只能
        // AlwaysAllowed；实际收窄靠运行时 URL 白名单
        // （Main.Extras NormalizeUpdateUrl 只许服务器 IP 走
        // http）+ 安卓 networkSecurityConfig / iOS ATS 只
        // 放行 42.194.194.77，代码里禁止新增其他 http 地址
        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
        // Boot 靠反射取 HotUpdate 程序集，裁剪会把无静态
        // 引用的业务程序集整段剪掉，网页版必须关裁剪。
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

        // 网页版业务代码整包编入，StreamingAssets 里的
        // 热更 DLL/AOT 元数据（约 8MB）不进网页包：
        // 构建前挪到 Temp，构建后原样挪回。
        string dll = "Assets/StreamingAssets/HotUpdate.dll.bytes";
        string aot = "Assets/StreamingAssets/aot";
        string dllBak = "Temp/HotUpdate.dll.bytes.bak";
        string aotBak = "Temp/aot.bak";
        Directory.CreateDirectory("Temp");
        if (File.Exists(dllBak) && !File.Exists(dll))
            File.Move(dllBak, dll);
        if (Directory.Exists(aotBak) &&
            !Directory.Exists(aot))
            Directory.Move(aotBak, aot);
        bool movedDll = File.Exists(dll);
        bool movedAot = Directory.Exists(aot);
        if (movedDll) File.Move(dll, dllBak);
        if (movedAot) Directory.Move(aot, aotBak);
        AssetDatabase.Refresh();
        UnityEditor.Build.Reporting.BuildReport report;
        try
        {
            var options = new BuildPlayerOptions
            {
                scenes = new[] { "Assets/Scenes/Main.unity" },
                locationPathName = "build/WebGL",
                target = BuildTarget.WebGL,
                options = BuildOptions.None
            };
            report = BuildPipeline.BuildPlayer(options);
        }
        finally
        {
            if (movedDll && File.Exists(dllBak))
                File.Move(dllBak, dll);
            if (movedAot && Directory.Exists(aotBak))
                Directory.Move(aotBak, aot);
            AssetDatabase.Refresh();
        }
        Debug.Log("BUILD_RESULT " + report.summary.result);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            EditorApplication.Exit(1);
    }
}
