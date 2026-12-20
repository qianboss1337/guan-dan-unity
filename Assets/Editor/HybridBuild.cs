using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using HybridCLR.Commands;
using HybridCLR.Installer;
using HybridCLR.Settings;

// HybridCLR 接入（1.9）：业务代码在 HotUpdate 程序集，
// AOT 只留 Boot 启动壳。打包流程（租 Mac build-ipa.sh）：
//   1. HybridBuild.PrepareiOS —— 设置+Installer+GenerateAll
//      + 热更 DLL 与 AOT 元数据 dll 拷进 StreamingAssets
//   2. BuildiOS.Build —— 出 Xcode 工程
// 首次接入 AOT 元数据来自上一次构建的 strip 产物，
// 需跑两遍（第一遍生成 strip，第二遍带上元数据）。
// 只发 DLL 修 bug：HybridBuild.CompileHotDll 编出新
// HotUpdate.dll，配清单上传服务器 hotfix 目录。
public static class HybridBuild
{
    public static void Setup()
    {
        Setup(NamedBuildTarget.iOS, true);
    }

    private static void Setup(
        NamedBuildTarget namedTarget, bool enable)
    {
        var s = HybridCLRSettings.instance;
        s.enable = enable;
        s.useGlobalIl2cpp = false;
        s.hotUpdateAssemblies = new[] { "HotUpdate" };
        HybridCLRSettings.Save();

        PlayerSettings.SetScriptingBackend(
            namedTarget,
            ScriptingImplementation.IL2CPP);
        PlayerSettings.SetApiCompatibilityLevel(
            namedTarget,
            ApiCompatibilityLevel.NET_Standard);

        // StripAOTDll 的 scripts-only 构建读 EditorBuildSettings
        EditorBuildSettings.scenes = new[]
        {
            new EditorBuildSettingsScene(
                "Assets/Scenes/Main.unity", true)
        };

        if (enable)
        {
            var controller = new InstallerController();
            if (!controller.HasInstalledHybridCLR())
                controller.InstallDefaultHybridCLR();
            Debug.Log("HYBRIDCLR_INSTALLED="
                + controller.HasInstalledHybridCLR());
        }
        AssetDatabase.SaveAssets();
    }

    public static void PrepareiOS()
    {
        Prepare(BuildTargetGroup.iOS, BuildTarget.iOS,
            NamedBuildTarget.iOS, "iOS");
    }

    public static void PrepareAndroid()
    {
        Prepare(BuildTargetGroup.Android,
            BuildTarget.Android,
            NamedBuildTarget.Android, "Android");
    }

    // WebGL 无 HybridCLR 运行时：关热更过滤，业务程序集
    // 整包编入，Boot 反射取已加载的 HotUpdate。
    public static void PrepareWebGL()
    {
        Setup(NamedBuildTarget.WebGL, false);
        EditorUserBuildSettings.SwitchActiveBuildTarget(
            BuildTargetGroup.WebGL, BuildTarget.WebGL);
        AssetDatabase.Refresh();
        Debug.Log("HYBRID_PREPARE_WEBGL_OK");
    }

    private static void Prepare(
        BuildTargetGroup group, BuildTarget target,
        NamedBuildTarget namedTarget, string name)
    {
        Setup(namedTarget, true);
        EditorUserBuildSettings.SwitchActiveBuildTarget(
            group, target);
        PrebuildCommand.GenerateAll();
        CopyHotDll(name);
        CopyAotMetadata(name);
        AssetDatabase.Refresh();
        Debug.Log("HYBRID_PREPARE_" + name.ToUpperInvariant()
            + "_OK");
    }

    // 只编热更 DLL（发小包修 bug 用，不打整包）
    public static void CompileHotDll()
    {
        Setup();
        CompileDllCommand.CompileDll(BuildTarget.iOS, false);
        string src = "Library/HybridCLR/HotUpdateDlls/iOS/"
            + "HotUpdate.dll";
        Debug.Log("HOT_DLL_COMPILED exists="
            + File.Exists(src) + " path=" + src);
    }

    private static void CopyHotDll(string target)
    {
        string src = "Library/HybridCLR/HotUpdateDlls/"
            + target + "/HotUpdate.dll";
        if (!File.Exists(src))
            throw new System.Exception(
                "HotUpdate.dll not found: " + src);
        Directory.CreateDirectory("Assets/StreamingAssets");
        File.Copy(src,
            "Assets/StreamingAssets/HotUpdate.dll.bytes", true);
        Debug.Log("HOT_DLL_COPIED size="
            + new FileInfo(src).Length);
    }

    private static void CopyAotMetadata(string target)
    {
        string stripDir =
            "Library/HybridCLR/AssembliesPostIl2CppStrip/"
            + target;
        string outDir = "Assets/StreamingAssets/aot";
        Directory.CreateDirectory(outDir);
        // 三端共用同一 StreamingAssets 目录：先清旧平台
        // 元数据，防 iOS 的 aot 清单混进安卓包（反之亦然）。
        foreach (string old in
            Directory.GetFiles(outDir, "*.dll.bytes"))
            File.Delete(old);
        if (!Directory.Exists(stripDir))
        {
            Debug.LogWarning("AOT strip dir missing (first "
                + "build?): " + stripDir);
            File.WriteAllText(
                Path.Combine(outDir, "list.txt"), "");
            return;
        }
        var names = new System.Collections.Generic
            .List<string>();
        foreach (string f in
            Directory.GetFiles(stripDir, "*.dll"))
        {
            string name = Path.GetFileName(f) + ".bytes";
            File.Copy(f, Path.Combine(outDir, name), true);
            names.Add(name);
        }
        names.Sort();
        File.WriteAllText(Path.Combine(outDir, "list.txt"),
            string.Join("\n", names));
        Debug.Log("AOT_METADATA_COPIED count=" + names.Count);
    }
}
