// 启动壳（AOT，不热更）：加载补充 AOT 元数据 + 热更
// DLL（优先已下载校验过的，失败回退内置），反射挂上
// Main。业务代码全在 HotUpdate 程序集，修 bug 只发 DLL：
// 服务器 hotfix 清单 kind=dll，游戏内后台下载校验落盘，
// 下次冷启动本壳加载生效。Editor/WebGL 无 HybridCLR
// 运行时，直接用已加载的 HotUpdate 程序集。
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UnityEngine;
#if !UNITY_EDITOR && !UNITY_WEBGL
using UnityEngine.Networking;
#endif
#if !UNITY_EDITOR && !UNITY_WEBGL
using HybridCLR;
#endif

public class Boot : MonoBehaviour
{
    // 包内 HotUpdate.dll 的热更版本号：下载的 DLL 版本
    // 必须大于它才加载，防装新包后旧下载 DLL 盖回旧代码
    // （每次整包发布时与 Main.HotfixCodeVersion 一起改）。
    private const int BuiltinHotfixVersion = 11;
    private string fail;

    private void Awake()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        // 安卓 StreamingAssets 在 APK 内，File.ReadAllBytes
        // 读不到，必须 UnityWebRequest 异步取内置 DLL 与
        // AOT 元数据；已下载 DLL 在 persistentDataPath，
        // 仍可同步读。iOS/Editor/WebGL 走同步路径不变。
        StartCoroutine(BootAndroid());
#else
        try
        {
            AttachMain(LoadMainType());
        }
        catch (Exception e)
        {
            fail = e.ToString();
            Debug.LogError("BOOT_FAIL " + e);
        }
#endif
    }

    private void AttachMain(Type main)
    {
        if (main == null)
            throw new Exception("Main type not found");
        gameObject.AddComponent(main);
        Debug.Log("BOOT_OK hotupdate loaded");
    }

    private Type LoadMainType()
    {
#if UNITY_EDITOR || UNITY_WEBGL
        var loaded = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "HotUpdate");
        if (loaded != null) RegisterNativeBridge(loaded);
        return loaded != null ? loaded.GetType("Main") : null;
#else
        LoadAotMetadata();
        // 已下载的热更 DLL 优先，任何失败回退内置
        string downloaded = DownloadedDllPath();
        if (downloaded != null)
        {
            try
            {
                var ass = Assembly.Load(
                    File.ReadAllBytes(downloaded));
                RegisterNativeBridge(ass);
                var t = ass.GetType("Main");
                if (t != null)
                {
                    Debug.Log("BOOT_DLL downloaded");
                    return t;
                }
            }
            catch (Exception e)
            {
                Debug.LogError("BOOT_DLL downloaded failed, "
                    + "fallback builtin: " + e.Message);
            }
        }
        string builtin = Path.Combine(
            Application.streamingAssetsPath,
            "HotUpdate.dll.bytes");
        var builtinAss = Assembly.Load(
            File.ReadAllBytes(builtin));
        RegisterNativeBridge(builtinAss);
        Debug.Log("BOOT_DLL builtin");
        return builtinAss.GetType("Main");
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private IEnumerator BootAndroid()
    {
        yield return LoadAotMetadataAndroid();
        Type main = null;
        string downloaded = DownloadedDllPath();
        if (downloaded != null)
        {
            try
            {
                var ass = Assembly.Load(
                    File.ReadAllBytes(downloaded));
                RegisterNativeBridge(ass);
                main = ass.GetType("Main");
                if (main != null)
                    Debug.Log("BOOT_DLL downloaded");
            }
            catch (Exception e)
            {
                Debug.LogError("BOOT_DLL downloaded failed, "
                    + "fallback builtin: " + e.Message);
                main = null;
            }
        }
        if (main == null)
        {
            byte[] bytes = null;
            yield return LoadStreamingBytes(
                "HotUpdate.dll.bytes", b => bytes = b);
            try
            {
                if (bytes == null || bytes.Length == 0)
                    throw new Exception(
                        "builtin HotUpdate.dll.bytes missing");
                var ass = Assembly.Load(bytes);
                RegisterNativeBridge(ass);
                main = ass.GetType("Main");
                Debug.Log("BOOT_DLL builtin");
            }
            catch (Exception e)
            {
                fail = e.ToString();
                Debug.LogError("BOOT_FAIL " + e);
                yield break;
            }
        }
        try { AttachMain(main); }
        catch (Exception e)
        {
            fail = e.ToString();
            Debug.LogError("BOOT_FAIL " + e);
        }
    }

    private IEnumerator LoadStreamingBytes(
        string relativePath, Action<byte[]> done)
    {
        string path = Path.Combine(
            Application.streamingAssetsPath, relativePath);
        using (var req = UnityWebRequest.Get(path))
        {
            yield return req.SendWebRequest();
            if (req.result == UnityWebRequest.Result.Success)
                done(req.downloadHandler.data);
            else
            {
                Debug.LogError("BOOT_STREAMING " + relativePath
                    + " " + req.error);
                done(null);
            }
        }
    }

    private IEnumerator LoadAotMetadataAndroid()
    {
        byte[] listBytes = null;
        yield return LoadStreamingBytes(
            "aot/list.txt", b => listBytes = b);
        if (listBytes == null) yield break;
        string list = System.Text.Encoding.UTF8.GetString(
            listBytes);
        foreach (string raw in list.Split('\n'))
        {
            string name = raw.Trim();
            if (name.Length == 0) continue;
            byte[] bytes = null;
            yield return LoadStreamingBytes(
                "aot/" + name, b => bytes = b);
            if (bytes == null) continue;
            var err = RuntimeApi.LoadMetadataForAOTAssembly(
                bytes, HomologousImageMode.SuperSet);
            if (err != LoadImageErrorCode.OK)
                Debug.LogError("BOOT_AOT " + name + " " + err);
        }
    }
#endif

    // 把 AOT 原生桥方法直接塞给热更侧 AotNative，不靠
    // 它枚举 AppDomain 程序集找 NativeBridge（IL2CPP 下
    // 枚举结果不可靠，找不到就震动静默失效）。
    private void RegisterNativeBridge(Assembly hotAss)
    {
        try
        {
            var t = hotAss.GetType("AotNative");
            if (t == null) return;
            var flags = BindingFlags.Static |
                BindingFlags.NonPublic;
            var h = t.GetField("hapticM", flags);
            var r = t.GetField("radioM", flags);
            var sh = t.GetField("shareM", flags);
            var done = t.GetField("lookedUp", flags);
            if (h != null) h.SetValue(null,
                typeof(NativeBridge).GetMethod("Haptic"));
            if (r != null) r.SetValue(null,
                typeof(NativeBridge).GetMethod("RadioTech"));
            if (sh != null) sh.SetValue(null,
                typeof(NativeBridge).GetMethod("ShareFile"));
            if (done != null) done.SetValue(null, true);
            Debug.Log("BOOT_BRIDGE registered");
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_BRIDGE failed: " + e.Message);
        }
    }

#if !UNITY_EDITOR && !UNITY_WEBGL
    // 补充 AOT 元数据：泛型实例化靠它，缺了会在热更
    // 代码用到未实例化泛型时抛异常。清单 list.txt 由
    // 打包时 HybridBuild.PrepareiOS 生成。
    private void LoadAotMetadata()
    {
        try
        {
            string dir = Path.Combine(
                Application.streamingAssetsPath, "aot");
            string listPath = Path.Combine(dir, "list.txt");
            if (!File.Exists(listPath)) return;
            foreach (string name in
                File.ReadAllLines(listPath))
            {
                string n = name.Trim();
                if (n.Length == 0) continue;
                string p = Path.Combine(dir, n);
                if (!File.Exists(p)) continue;
                var err = RuntimeApi.LoadMetadataForAOTAssembly(
                    File.ReadAllBytes(p),
                    HomologousImageMode.SuperSet);
                if (err != LoadImageErrorCode.OK)
                    Debug.LogError("BOOT_AOT " + n + " " + err);
            }
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_AOT failed: " + e.Message);
        }
    }

    // 已下载 DLL 路径：必须与本地清单 sha256 对上才用，
    // 防半截文件/被篡改。清单由 Main.Hotfix 下载落盘。
    private string DownloadedDllPath()
    {
        try
        {
            string dir = Path.Combine(
                Application.persistentDataPath, "hotfix");
            string dll = Path.Combine(dir,
                "HotUpdate.dll.bytes");
            string manifest = Path.Combine(dir,
                "manifest.json");
            if (!File.Exists(dll) ||
                !File.Exists(manifest)) return null;
            string text = File.ReadAllText(manifest);
            if (!text.Contains("\"V1.9\"")) return null;
            int at = text.IndexOf("HotUpdate.dll.bytes",
                StringComparison.Ordinal);
            if (at < 0) return null;
            // 清单 version 必须大于包内版本才用下载 DLL
            int verAt = text.IndexOf("\"version\"",
                StringComparison.Ordinal);
            if (verAt < 0) return null;
            int colon = text.IndexOf(':', verAt);
            if (colon < 0) return null;
            int vi = colon + 1;
            while (vi < text.Length &&
                (text[vi] == ' ' || text[vi] == '\t')) vi++;
            int vj = vi;
            while (vj < text.Length &&
                char.IsDigit(text[vj])) vj++;
            int manifestVersion;
            if (vj == vi || !int.TryParse(
                text.Substring(vi, vj - vi),
                out manifestVersion)) return null;
            if (manifestVersion <= BuiltinHotfixVersion)
            {
                Debug.Log("BOOT_DLL downloaded v"
                    + manifestVersion + " <= builtin v"
                    + BuiltinHotfixVersion + ", ignore");
                return null;
            }
            // sha256 值：键后冒号后第一个引号串。旧写法从
            // sha256 字样中间开始逐段找引号串，配对错位，
            // 永远取不到 64 位哈希，下载 DLL 从未被加载过
            // （21:36 日志：清单 v4 但跑的仍是包内 v2，
            // 震动 P/Invoke 异常原样、设置页关不掉）。
            int keyAt = text.IndexOf("\"sha256\"", at,
                StringComparison.Ordinal);
            if (keyAt < 0) return null;
            int shaColon = text.IndexOf(':', keyAt);
            if (shaColon < 0) return null;
            int q1 = text.IndexOf('"', shaColon);
            if (q1 < 0) return null;
            int q2 = text.IndexOf('"', q1 + 1);
            if (q2 < 0) return null;
            string expect = text.Substring(q1 + 1, q2 - q1 - 1);
            if (expect.Length != 64) return null;
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(
                    File.ReadAllBytes(dll));
                string actual = BitConverter.ToString(hash)
                    .Replace("-", "").ToLowerInvariant();
                if (actual != expect.ToLowerInvariant())
                {
                    Debug.LogError(
                        "BOOT_DLL sha mismatch, ignore");
                    return null;
                }
            }
            return dll;
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_DLL check failed: "
                + e.Message);
            return null;
        }
    }
#endif

    private void OnGUI()
    {
        if (fail == null) return;
        float w = Screen.width, h = Screen.height;
        GUI.color = new Color(0.16f, 0.03f, 0.03f, 1f);
        GUI.DrawTexture(new Rect(0, 0, w, h),
            Texture2D.whiteTexture);
        GUI.color = Color.white;
        var style = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = Mathf.RoundToInt(
                Mathf.Min(w, h) * 0.04f),
            wordWrap = true,
        };
        GUI.Label(new Rect(w * 0.05f, h * 0.1f,
            w * 0.9f, h * 0.8f),
            "启动失败，请截图发回\n" + fail, style);
    }
}

// 原生插件桥（AOT）：iOS __Internal P/Invoke 只能在
// AOT 代码里解析，热更解释代码里调用会抛
// DllNotFoundException 且打断调用方（21:21 日志震动
// 异常 16 次、设置页关闭钮 ClickHaptic 先抛错导致
// CloseOverlay 永不执行）。热更侧经反射调这里，
// 旧包无此桥时反射找不到、静默降级不抛错。
public static class NativeBridge
{
#if UNITY_IOS && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern void YiQiLaiGuanDanHaptic(int durationMs);
    [DllImport("__Internal")]
    private static extern IntPtr YiQiLaiGuanDanRadioTech();
    [DllImport("__Internal")]
    private static extern int YiQiLaiGuanDanShareFile(string path);
#endif

    public static void Haptic(int durationMs)
    {
#if UNITY_IOS && !UNITY_EDITOR
        try { YiQiLaiGuanDanHaptic(durationMs); }
        catch (Exception) { }
#endif
    }

    public static string RadioTech()
    {
#if UNITY_IOS && !UNITY_EDITOR
        try
        {
            IntPtr ptr = YiQiLaiGuanDanRadioTech();
            if (ptr != IntPtr.Zero)
                return Marshal.PtrToStringAnsi(ptr) ?? "";
        }
        catch (Exception) { }
#endif
        return "";
    }

    public static int ShareFile(string path)
    {
#if UNITY_IOS && !UNITY_EDITOR
        try { return YiQiLaiGuanDanShareFile(path); }
        catch (Exception) { return 0; }
#else
        return 0;
#endif
    }
}
