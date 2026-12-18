#if UNITY_IOS
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.iOS.Xcode;
using UnityEngine;

// iOS 构建后处理：把 Godot 版 export_presets.cfg 的 additional_plist_content
// 逐项写入 Unity 生成的 Xcode 工程 Info.plist（局域网权限说明、120Hz、游戏模式、分类）。
// 平台守卫：UnityEditor.iOS.Xcode 只在装了 iOS 模块时存在，
// 安卓/WebGL 的 CI 没装 iOS 模块，不加守卫会编译失败
// （2026-12-15 build-android #4 实测 CS0234）。各 CI 都以
// -buildTarget 指定目标启动，UNITY_IOS 在 iOS 构建时已定义，
// 回调不会消失；下次 iOS 打包后核对日志有本文件输出行。
public class iOSPostProcess : IPostprocessBuildWithReport
{
    public int callbackOrder => 0;

    public void OnPostprocessBuild(BuildReport report)
    {
        if (report.summary.platform != BuildTarget.iOS)
            return;

        string plistPath = Path.Combine(report.summary.outputPath, "Info.plist");
        var plist = new PlistDocument();
        plist.ReadFromFile(plistPath);
        PlistElementDict root = plist.root;

        // 局域网联机权限说明（与 Godot 版逐字一致）
        root.SetString("NSLocalNetworkUsageDescription",
            "局域网联机需要访问本地网络，才能发现同一 WiFi 下朋友创建的房间并加入对局。");
        // 解锁 iPhone 高刷新率（ProMotion 120Hz 的 plist 前提，对齐 Godot 版）
        root.SetBoolean("CADisableMinimumFrameDurationOnPhone", true);
        // iOS 游戏模式（对齐 Godot 版）
        root.SetBoolean("LSSupportsGameMode", true);
        root.SetBoolean("GCSupportsGameMode", true);
        // App 分类：游戏（对齐 Godot 版）
        root.SetString("LSApplicationCategoryType", "public.app-category.games");
        // 应用内下载的更新包存文档目录，「文件」App 里可见
        root.SetBoolean("UIFileSharingEnabled", true);
        root.SetBoolean("LSSupportsOpeningDocumentsInPlace", true);
        // 服务器 IP 直连 http 下载/联机，ATS 只放行该 IP 明文
        // （不设 NSAllowsArbitraryLoads；IP 无子域名概念，
        // NSIncludesSubdomains 明确关）
        var ats = root.CreateDict("NSAppTransportSecurity");
        var exceptions = ats.CreateDict("NSExceptionDomains");
        var serverIp = exceptions.CreateDict("42.194.194.77");
        serverIp.SetBoolean("NSExceptionAllowsInsecureHTTPLoads", true);
        serverIp.SetBoolean("NSIncludesSubdomains", false);

        // 方向单源明确写死双横屏（不依赖 PlayerSettings 生成结果）：
        // 启动岛在左 = LandscapeRight，左右横屏都允许、自由翻
        var orientations = root.CreateArray("UISupportedInterfaceOrientations");
        orientations.AddString("UIInterfaceOrientationLandscapeLeft");
        orientations.AddString("UIInterfaceOrientationLandscapeRight");
        var orientationsIpad = root.CreateArray("UISupportedInterfaceOrientations~ipad");
        orientationsIpad.AddString("UIInterfaceOrientationLandscapeLeft");
        orientationsIpad.AddString("UIInterfaceOrientationLandscapeRight");
        root.SetString("UIInterfaceOrientation",
            "UIInterfaceOrientationLandscapeRight");

        plist.WriteToFile(plistPath);
        Debug.Log("iOSPostProcess Info.plist 已写入局域网/120Hz/游戏模式/分类键：" + plistPath);
    }
}
#endif
