using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using HybridCLR.Commands;
using HybridCLR.Installer;
using HybridCLR.Settings;

// HybridCLR 接入（1.9，三端）：业务代码在 HotUpdate
// 程序集，AOT 只留 Boot 启动壳。打包流程：
//   1. HybridBuild.PrepareiOS / PrepareAndroid /
//      PrepareWebGL —— 设置+Installer+GenerateAll
//      + 热更 DLL 与 AOT 元数据 dll 拷进 StreamingAssets
//   2. 对应 Build 入口出包（BuildiOS/BuildAndroid/
//      BuildWebGL）
// 首次接入 AOT 元数据来自上一次构建的 strip 产物，
// 需跑两遍（第一遍生成 strip，第二遍带上元数据）；
// strip 产物缺失直接抛异常停构建，不许静默出空清单
// 包（空清单包热更代码碰未实例化泛型就崩，且难查）。
// 只发 DLL 修 bug：CompileHotDll（iOS）/
// CompileHotDllAndroid / CompileHotDllWebGL /
// CompileHotDllAll 分别编三端 DLL（同源码不同平台
// define，产物不可混用），配分平台清单上传服务器
// hotfix 目录。AOT 元数据口径：iOS/Android 全量拷
// strip 产物（已真机验证，不动）；WebGL 只拷
// PatchedAOTAssemblyList（全量约 8MB 进网页包太
// 大，Patched 是 GenerateAll 算出的必需集）。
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

        // WebGL 无 IL2CPP scripting backend 选项（wasm
        // 本身即 AOT），对它 SetScriptingBackend 会报错
        // 或写坏设置，跳过。
        if (namedTarget != NamedBuildTarget.WebGL)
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
            NamedBuildTarget.iOS, "iOS", false);
    }

    public static void PrepareAndroid()
    {
        Prepare(BuildTargetGroup.Android,
            BuildTarget.Android,
            NamedBuildTarget.Android, "Android", false);
    }

    // WebGL 真启用 HybridCLR（官方支持）：与 iOS/安卓
    // 同走 GenerateAll，内置 DLL + Patched AOT 元数据
    // 进 StreamingAssets 随网页包下发，Boot 异步加载。
    public static void PrepareWebGL()
    {
        Prepare(BuildTargetGroup.WebGL, BuildTarget.WebGL,
            NamedBuildTarget.WebGL, "WebGL", true);
    }

    private static void Prepare(
        BuildTargetGroup group, BuildTarget target,
        NamedBuildTarget namedTarget, string name,
        bool patchedAotOnly)
    {
        Setup(namedTarget, true);
        EditorUserBuildSettings.SwitchActiveBuildTarget(
            group, target);
        PrebuildCommand.GenerateAll();
        CopyHotDll(name);
        CopyAotMetadata(name, patchedAotOnly);
        AssetDatabase.Refresh();
        Debug.Log("HYBRID_PREPARE_" + name.ToUpperInvariant()
            + "_OK");
    }

    // 只编热更 DLL（发小包修 bug 用，不打整包）
    public static void CompileHotDll()
    {
        CompileHotDllFor(BuildTargetGroup.iOS,
            BuildTarget.iOS, NamedBuildTarget.iOS, "iOS");
    }

    public static void CompileHotDllAndroid()
    {
        CompileHotDllFor(BuildTargetGroup.Android,
            BuildTarget.Android,
            NamedBuildTarget.Android, "Android");
    }

    public static void CompileHotDllWebGL()
    {
        CompileHotDllFor(BuildTargetGroup.WebGL,
            BuildTarget.WebGL,
            NamedBuildTarget.WebGL, "WebGL");
    }

    // 三端连编（发一版三端热更用）：依次编 iOS/Android/
    // WebGL，最后恢复 iOS 口径（设置+活动目标），免得
    // 随后打 IPA 时 StreamingAssets/设置是别的平台的。
    public static void CompileHotDllAll()
    {
        CompileHotDll();
        CompileHotDllAndroid();
        CompileHotDllWebGL();
        Setup();
        EditorUserBuildSettings.SwitchActiveBuildTarget(
            BuildTargetGroup.iOS, BuildTarget.iOS);
        Debug.Log("HOT_DLL_COMPILED_ALL_OK");
    }

    private static void CompileHotDllFor(
        BuildTargetGroup group, BuildTarget target,
        NamedBuildTarget namedTarget, string name)
    {
        Setup(namedTarget, true);
        EditorUserBuildSettings.SwitchActiveBuildTarget(
            group, target);
        CompileDllCommand.CompileDll(target, false);
        string src = "Library/HybridCLR/HotUpdateDlls/"
            + name + "/HotUpdate.dll";
        if (!File.Exists(src))
            throw new System.Exception(
                "HotUpdate.dll not compiled: " + src);
        Debug.Log("HOT_DLL_COMPILED target=" + name
            + " size=" + new FileInfo(src).Length
            + " path=" + src);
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

    private static void CopyAotMetadata(
        string target, bool patchedOnly)
    {
        string stripDir =
            "Library/HybridCLR/AssembliesPostIl2CppStrip/"
            + target;
        string outDir = "Assets/StreamingAssets/aot";
        Directory.CreateDirectory(outDir);
        // 三端共用同一 StreamingAssets 目录：先清旧平台
        // 元数据，防 iOS 的 aot 清单混进安卓/网页包。
        foreach (string old in
            Directory.GetFiles(outDir, "*.dll.bytes"))
            File.Delete(old);
        if (!Directory.Exists(stripDir))
            throw new System.Exception(
                "AOT strip dir missing: " + stripDir
                + " (GenerateAll 未产出 strip，停构建，"
                + "不许出空元数据清单包)");
        var names = new System.Collections.Generic
            .List<string>();
        if (patchedOnly)
        {
            // 只拷 PatchedAOTAssemblyList（GenerateAll
            // 刚按本目标重算，读生成文件解析）。解析不
            // 到或清单里文件在 strip 里缺失都抛异常：
            // 缺元数据运行时才崩，构建期必须拦住。
            foreach (string dll in ReadPatchedAotList())
            {
                string src = Path.Combine(stripDir, dll);
                if (!File.Exists(src))
                    throw new System.Exception(
                        "Patched AOT dll missing in strip: "
                        + src);
                string name = dll + ".bytes";
                File.Copy(src,
                    Path.Combine(outDir, name), true);
                names.Add(name);
            }
        }
        else
        {
            foreach (string f in
                Directory.GetFiles(stripDir, "*.dll"))
            {
                string name = Path.GetFileName(f) + ".bytes";
                File.Copy(f, Path.Combine(outDir, name), true);
                names.Add(name);
            }
        }
        if (names.Count == 0)
            throw new System.Exception(
                "AOT metadata empty for " + target
                + " (strip=" + stripDir + " patchedOnly="
                + patchedOnly + ")，停构建");
        names.Sort();
        File.WriteAllText(Path.Combine(outDir, "list.txt"),
            string.Join("\n", names));
        Debug.Log("AOT_METADATA_COPIED target=" + target
            + " patchedOnly=" + patchedOnly
            + " count=" + names.Count);
    }

    // 解析 GenerateAll 生成的 AOTGenericReferences.cs
    // 里 PatchedAOTAssemblyList 的 dll 名单
    private static System.Collections.Generic.List<string>
        ReadPatchedAotList()
    {
        string path = "Assets/HybridCLR/Generate/"
            + "AOTGenericReferences.cs";
        if (!File.Exists(path))
            throw new System.Exception(
                "AOTGenericReferences.cs missing: " + path);
        string text = File.ReadAllText(path);
        int at = text.IndexOf("PatchedAOTAssemblyList",
            System.StringComparison.Ordinal);
        if (at < 0)
            throw new System.Exception(
                "PatchedAOTAssemblyList not found in "
                + path);
        int open = text.IndexOf('{', at);
        int close = open < 0 ? -1
            : text.IndexOf('}', open);
        if (open < 0 || close < 0)
            throw new System.Exception(
                "PatchedAOTAssemblyList block malformed in "
                + path);
        var list = new System.Collections.Generic
            .List<string>();
        foreach (Match m in Regex.Matches(
            text.Substring(open, close - open),
            "\"([^\"]+\\.dll)\""))
            list.Add(m.Groups[1].Value);
        if (list.Count == 0)
            throw new System.Exception(
                "PatchedAOTAssemblyList empty in " + path);
        return list;
    }
}
