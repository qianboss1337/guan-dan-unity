using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

// 整包构建门禁（2026-12-21 V1.9.1 整包前对齐）：
// 三个 Build 入口（BuildiOS/BuildAndroid/BuildWebGL）
// 在设完 bundleVersion 后、BuildPlayer 前调用
// BuildGate.Check(平台)，任一不对 LogError
// BUILD_FAILED 并返回 false，调用方 Exit(1) 停构建。
// 不许降级为只警告：版本/平台口径错位的包一旦流出，
// 运行时表现为热更静默失效或跨平台 DLL 红屏，事后
// 极难查（v13 红屏、旧安卓拉 iOS 清单中毒同类）。
//
// 断言清单：
//  1. Boot.BuiltinHotfixVersion ==
//     Main.HotfixCodeVersion（整包内置版与代码版同号；
//     HotUpdate 程序集 autoReferenced=false，Editor
//     不能直引 Main，故与 publish_hotfix.py 同口径
//     解析源码常量，读不到即停构建）。
//  2. Main.AppVersion（"V1.9.1"）与 Boot 写死的
//     appVersion 字面量（DownloadedDllPath 的
//     Contains 与验签规范串两处）全部一致，且
//     PlayerSettings.bundleVersion == AppVersion
//     去掉 V 前缀（"1.9.1"）。安卓补旧版包
//     （GUANDAN_VERSION=1.0/1.1/1.2）须用对应旧
//     代码检出构建，当前代码打旧版本号会被本门禁
//     拦下，属预期行为。
//  3. StreamingAssets 平台口径（三端共用同一目录，
//     靠 HybridBuild.Prepare<平台> 切换，最易串台）：
//     - 内置 HotUpdate.dll.bytes 与 aot/list.txt
//       必须存在且清单非空；
//     - list.txt 条目与 aot 目录实际 *.dll.bytes
//       文件集合逐一相等（防旧平台元数据残留混入）；
//     - 安卓 list.txt 必须含
//       UnityEngine.AndroidJNIModule.dll.bytes，
//       网页 Patched 清单绝不许含；iOS 全量 strip
//       本就含此程序集（V1.9 正式 IPA 的 aot 清单
//       36 条含它，2026-12-21 Mac PrepareiOS 实测
//       strip 同样 36 个），iOS 含它不是串台，
//       不许拿它拦 iOS（原断言误拦，任务 G 实测
//       BUILD_FAILED 后修正）；iOS 串台靠条数、
//       内置 DLL 与 Library/iOS 产物哈希、DLL 本体
//       标记三项拦。
//     - 内置 DLL 本体同理做 AndroidJNIModule 引用
//       标记检查（源码无此字面量，DLL 元数据里出现
//       即引用了该程序集；安卓必含、iOS/网页必不含）；
//     - 网页 aot 清单须为 Patched 口径（条数 <=12，
//       全量 36 是 iOS/安卓口径）；iOS/安卓须为全量
//       口径（条数 >=20，现全量 36，留余量防 strip
//       正常增减误拦，Patched 个位数混入必拦）；
//     - 内置 DLL 的 sha256 必须与目标平台
//       Library/HybridCLR/HotUpdateDlls/<平台>/
//       HotUpdate.dll 一致（Prepare 拷贝源），
//       Library 产物缺失说明没先跑 Prepare<平台>，
//       停构建。注意：本项只证「内置 DLL 是该平台
//       上次 Prepare 的产物」，源码在 Prepare 后又
//       改过则 Library 与内置同旧、哈希仍对上——
//       整包流水线必须 Prepare 与 Build 同批连跑，
//       不许跨批复用 StreamingAssets。
public static class BuildGate
{
    private const string BootPath =
        "Assets/Scripts/Boot.cs";
    private const string MainPath =
        "Assets/HotUpdate/Main.cs";
    private const string MainHotfixPath =
        "Assets/HotUpdate/Main.Hotfix.cs";
    private const string BuiltinDllPath =
        "Assets/StreamingAssets/HotUpdate.dll.bytes";
    private const string AotDir =
        "Assets/StreamingAssets/aot";
    private const string AndroidMarker =
        "UnityEngine.AndroidJNIModule";

    // platform 取 HybridBuild 的目标名：iOS/Android/WebGL
    public static bool Check(string platform)
    {
        try
        {
            CheckVersions(platform);
            CheckStreamingAssets(platform);
        }
        catch (Exception e)
        {
            Debug.LogError("BUILD_FAILED BuildGate["
                + platform + "] " + e.Message);
            return false;
        }
        Debug.Log("BUILD_GATE_OK platform=" + platform
            + " bundleVersion="
            + PlayerSettings.bundleVersion);
        return true;
    }

    private static void Fail(string msg)
    {
        throw new Exception(msg);
    }

    private static string ReadSource(string path)
    {
        if (!File.Exists(path))
            Fail("源码文件不存在: " + path);
        return File.ReadAllText(path);
    }

    private static int ParseIntConst(
        string text, string name, string path)
    {
        Match m = Regex.Match(text,
            name + @"\s*=\s*(\d+)\s*;");
        if (!m.Success)
            Fail(path + " 里找不到 " + name + " 常量");
        return int.Parse(m.Groups[1].Value);
    }

    private static void CheckVersions(string platform)
    {
        string boot = ReadSource(BootPath);
        string main = ReadSource(MainPath);
        string mainHotfix = ReadSource(MainHotfixPath);

        int builtin = ParseIntConst(boot,
            "BuiltinHotfixVersion", BootPath);
        int code = ParseIntConst(mainHotfix,
            "HotfixCodeVersion", MainHotfixPath);
        if (builtin != code)
            Fail("BuiltinHotfixVersion=" + builtin
                + " != HotfixCodeVersion=" + code
                + "（整包内置版与代码版必须同号，"
                + "两处一起改）");

        Match am = Regex.Match(main,
            @"AppVersion\s*=\s*""(V[0-9]+(?:\.[0-9]+)*)""");
        if (!am.Success)
            Fail(MainPath + " 里找不到 AppVersion 常量");
        string appVersion = am.Groups[1].Value;

        // Boot 写死的 appVersion 字面量（Contains 与
        // 验签规范串）必须全部等于 AppVersion，任一
        // 漏改都会让下载 DLL 被 Boot 整批拒收。
        // 两处写法不同：Contains 里是转义引号
        // \"V1.9.1\"、规范串是普通 "V1.9.1"，正则
        // 容忍可选反斜杠，两处都必须查到
        MatchCollection bootVers = Regex.Matches(boot,
            @"\\?""(V[0-9]+(?:\.[0-9]+)*)\\?""");
        if (bootVers.Count < 2)
            Fail(BootPath + " 写死 appVersion 只找到 "
                + bootVers.Count + " 处（应为 Contains"
                + " 与验签规范串两处，漏改/误删停构建）");
        if (bootVers.Count == 0)
            Fail(BootPath + " 里找不到写死的 appVersion");
        foreach (Match bm in bootVers)
            if (bm.Groups[1].Value != appVersion)
                Fail(BootPath + " 写死 appVersion="
                    + bm.Groups[1].Value
                    + " != Main.AppVersion=" + appVersion);

        string wantBundle = appVersion.Substring(1);
        if (PlayerSettings.bundleVersion != wantBundle)
            Fail("PlayerSettings.bundleVersion="
                + PlayerSettings.bundleVersion
                + " != AppVersion 去 V 前缀 " + wantBundle
                + "（Build 入口版本号与代码 AppVersion"
                + " 必须一致）");

        Debug.Log("BUILD_GATE_VERSIONS platform="
            + platform + " builtin=code=v" + builtin
            + " appVersion=" + appVersion
            + " bundleVersion=" + wantBundle);
    }

    private static void CheckStreamingAssets(
        string platform)
    {
        bool isAndroid = platform == "Android";
        bool isWebGL = platform == "WebGL";
        string listPath = AotDir + "/list.txt";
        if (!File.Exists(BuiltinDllPath))
            Fail("内置 DLL 缺失: " + BuiltinDllPath
                + "（先跑 HybridBuild.Prepare"
                + platform + "）");
        if (!File.Exists(listPath))
            Fail("aot 清单缺失: " + listPath
                + "（先跑 HybridBuild.Prepare"
                + platform + "）");

        var listed = new HashSet<string>();
        foreach (string line in File.ReadAllLines(listPath))
        {
            string name = line.Trim();
            if (name.Length == 0) continue;
            if (!listed.Add(name))
                Fail("aot/list.txt 条目重复: " + name);
        }
        if (listed.Count == 0)
            Fail("aot/list.txt 为空（空元数据清单包"
                + "运行时碰未实例化泛型就崩）");

        var onDisk = new HashSet<string>();
        foreach (string f in
            Directory.GetFiles(AotDir, "*.dll.bytes"))
            onDisk.Add(Path.GetFileName(f));
        if (!listed.SetEquals(onDisk))
            Fail("aot/list.txt 与目录实际文件不一致"
                + "（清单 " + listed.Count + " 条、目录 "
                + onDisk.Count + " 个，疑旧平台元数据"
                + "残留；重跑 HybridBuild.Prepare"
                + platform + "）");

        string markerEntry = AndroidMarker + ".dll.bytes";
        if (isAndroid && !listed.Contains(markerEntry))
            Fail("安卓 aot/list.txt 不含 " + markerEntry
                + "（StreamingAssets 不是安卓口径，"
                + "先跑 HybridBuild.PrepareAndroid）");
        // iOS 全量 strip 含 AndroidJNIModule（见文件头
        // 说明），只拦网页 Patched 清单含它。
        if (isWebGL && listed.Contains(markerEntry))
            Fail(platform + " aot/list.txt 含 "
                + markerEntry + "（这是安卓口径元数据"
                + "串台，先跑 HybridBuild.Prepare"
                + platform + "）");

        if (isWebGL && listed.Count > 12)
            Fail("网页 aot 清单 " + listed.Count
                + " 条，不是 Patched 口径（应 <=12；"
                + "全量约 36 是 iOS/安卓口径，说明没先跑"
                + " HybridBuild.PrepareWebGL）");
        if (!isWebGL && listed.Count < 20)
            Fail(platform + " aot 清单仅 " + listed.Count
                + " 条，不是全量口径（应 >=20，现全量"
                + " 36；个位数是网页 Patched 口径串台，"
                + "先跑 HybridBuild.Prepare" + platform
                + "）");

        byte[] builtinDll = File.ReadAllBytes(BuiltinDllPath);
        bool dllHasMarker = ContainsBytes(builtinDll,
            Encoding.ASCII.GetBytes(AndroidMarker));
        if (isAndroid && !dllHasMarker)
            Fail("内置 DLL 不引用 " + AndroidMarker
                + "，不是安卓编的 DLL（StreamingAssets"
                + " 串台，先跑 HybridBuild.PrepareAndroid）");
        if (!isAndroid && dllHasMarker)
            Fail("内置 DLL 引用了 " + AndroidMarker
                + "，是安卓编的 DLL 串进 " + platform
                + " 包（其 AOT 无此程序集必红屏，先跑"
                + " HybridBuild.Prepare" + platform + "）");

        string libDll = "Library/HybridCLR/HotUpdateDlls/"
            + platform + "/HotUpdate.dll";
        if (!File.Exists(libDll))
            Fail("目标平台 DLL 产物缺失: " + libDll
                + "（没先跑 HybridBuild.Prepare"
                + platform + "，不许拿现存 StreamingAssets"
                + " 直接出包）");
        string builtinHash = Sha256Hex(builtinDll);
        string libHash = Sha256Hex(File.ReadAllBytes(libDll));
        if (builtinHash != libHash)
            Fail("内置 DLL sha256=" + builtinHash
                + " != " + platform + " 平台 DLL sha256="
                + libHash + "（" + libDll
                + "；StreamingAssets 不是本平台 Prepare"
                + " 的产物，重跑 Prepare" + platform
                + " 后再构建）");

        Debug.Log("BUILD_GATE_STREAMINGASSETS platform="
            + platform + " aotCount=" + listed.Count
            + " builtinDllSha256=" + builtinHash);
    }

    private static bool ContainsBytes(
        byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length;
            i++)
        {
            int j = 0;
            while (j < needle.Length
                && haystack[i + j] == needle[j]) j++;
            if (j == needle.Length) return true;
        }
        return false;
    }

    private static string Sha256Hex(byte[] data)
    {
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(data);
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
                sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
