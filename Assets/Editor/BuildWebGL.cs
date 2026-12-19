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
        PlayerSettings.gcIncremental = true; // 增量 GC 摊多帧（WebGL 不支持自动忽略）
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


        // 裁剪：显式锁定当前默认（ProjectSettings.asset 不进
        // 仓库，靠 CI 新工程默认值不可靠）。引擎代码裁剪开
        // （默认开）；托管裁剪保持 Minimal（IL2CPP 默认），
        // 不升 Medium/High：本项目有 JsonUtility 反射解析、
        // jslib SendMessage 按名回调（WebRelay*/WebClipboard*）
        // 等反射敏感路径，升档须先加 link.xml/[Preserve] 并
        // 回归在线/剪贴板/更新检测，收益不值得盲升
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SetManagedStrippingLevel(
            NamedBuildTarget.WebGL, ManagedStrippingLevel.Minimal);

        PlayerSettings.WebGL.template = "PROJECT:YiQiLaiGuanDan";
        // 压缩保持 Gzip + 解压兜底，暂不切 Brotli（评估结论）：
        // 切 Brotli+兜底文件名仍 .unityweb、模板不用改，Pages
        // 与 IP http 入口靠 JS 解压也能跑（原生 br 只认 https，
        // IP http 入口不能靠服务器 Content-Encoding: br）；
        // 收益预计 wasm/framework/data 再小约一成上下（本机
        // 代理实测 brotli 比 gzip：VoiceData 小 5.6%、font
        // 小 12.6%、BGM 仅 0.8%，wasm 未实测），代价是
        // loader 变大、JS 解压更慢、CI 压缩更久。切换前
        // 须 A/B 打一包比总
        // 大小，并在 iPhone Safari + IP http 入口实测首载
        // 再决定，不盲切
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
