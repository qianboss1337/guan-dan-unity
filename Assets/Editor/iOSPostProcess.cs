using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.iOS.Xcode;
using UnityEngine;

// iOS 构建后处理：把 Godot 版 export_presets.cfg 的 additional_plist_content
// 逐项写入 Unity 生成的 Xcode 工程 Info.plist（局域网权限说明、120Hz、游戏模式、分类）。
// 注意：不加 #if UNITY_IOS 守卫——CI 若在切换到 iOS 目标前编译 Editor 程序集，
// 守卫会让本回调整体消失、plist 键静默缺失；CI 已装 iOS 模块，UnityEditor.iOS.Xcode 可直接引用。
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
        root.SetString("NSMicrophoneUsageDescription",
            "局域网联机实时语音需要使用麦克风，才能和同桌朋友说话。");
        root.SetString("NSLocalNetworkUsageDescription",
            "局域网联机需要访问本地网络，才能发现同一 WiFi 下朋友创建的房间并加入对局。");
        // 解锁 iPhone 高刷新率（ProMotion 120Hz 的 plist 前提，对齐 Godot 版）
        root.SetBoolean("CADisableMinimumFrameDurationOnPhone", true);
        // iOS 游戏模式（对齐 Godot 版）
        root.SetBoolean("LSSupportsGameMode", true);
        root.SetBoolean("GCSupportsGameMode", true);
        // App 分类：游戏（对齐 Godot 版）
        root.SetString("LSApplicationCategoryType", "public.app-category.games");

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
