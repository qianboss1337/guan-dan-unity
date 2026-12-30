// 启动壳（AOT，不热更）：加载补充 AOT 元数据 + 热更
// DLL（优先已下载校验过的，失败回退内置），反射挂上
// Main。业务代码全在 HotUpdate 程序集，修 bug 只发 DLL：
// 服务器 hotfix 清单 kind=dll，游戏内后台下载校验落盘，
// 下次冷启动本壳加载生效。三端（iOS/Android/WebGL）
// 都走 HybridCLR 加载 DLL；只有 Editor 直接用已加载的
// HotUpdate 程序集。清单分平台（manifest.json iOS /
// manifest-android.json / manifest-webgl.json），但下载
// 落盘统一为 hotfix/manifest.json + HotUpdate.dll.bytes，
// 本壳三端共用同一套字符串解析，不认平台后缀文件名。
//
// 坏 DLL 隔离自愈（H1，v13 红屏事故后）：下载 DLL 加载/
// 挂载失败立即隔离——删 DLL+本地清单、写失败标记
// （failed-version.txt，Main.Hotfix 见同版不再下载）、
// 回退内置；同名程序集占位已被污染时本启动内置也可能
// 加载失败红屏，但坏缓存已删，杀掉重开必进内置版，
// 不再循环。加载/挂载阶段先记 stage=loading，挂载
// 成功后才记一次未确认尝试（stage=attached），Main
// 启动后约 3 秒经桥 MarkHotfixHealthy 确认健康清零；
// 连续 3 次启动挂载成功却未确认健康（崩在挂载后/
// 原生崩溃 catch 拦不住）下次启动直接隔离该版不
// 加载，连续 2 次死在加载/挂载阶段同样隔离。CG 门
// 内手快杀进程两次不再误隔离好版本（V1.9.4 修订）。
//
// 清单签名（H2）：version>=19 的清单必须带 ECDSA
// P-256 签名（sig/keyId/platform 字段在 files 之后，
// 老包忽略未知字段、老 Boot 字符串解析不受影响），
// 验签在本壳 AOT 做（ManifestSig，纯托管 BigInteger，
// 不给热更 DLL 新增 TypeRef），Main.Hotfix 经
// NativeBridge.VerifyManifest 桥调用。明文 http 源
// 因此投不了毒：改清单任何字段签名即失效。私钥只在
// 发布机本地保管（不进仓库/服务器），公钥嵌在下方。
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;
#if !UNITY_EDITOR
using UnityEngine.Networking;
#endif
#if !UNITY_EDITOR
using HybridCLR;
#endif

public class Boot : MonoBehaviour
{
    // 包内 HotUpdate.dll 的热更版本号：下载的 DLL 版本
    // 必须大于它才加载，防装新包后旧下载 DLL 盖回旧代码
    // （每次整包发布时与 Main.HotfixCodeVersion 一起改，
    // BuildGate 构建期断言两者相等，不等停构建）。
    // V1.9.1 过渡设计（2026-12-21）：整包内置 v23
    // （死代码删除后的新代码），三端清单同批 v23、
    // appVersion=V1.9.1。旧 V1.9 包写死 appVersion
    // V1.9，拉到 v23 清单因 appVersion 不符整批拒收
    // ——即冻结旧版热更、只能靠整包升级到 V1.9.1；
    // 旧安卓包误拉 iOS 清单同理因 appVersion 不符
    // 拒收，不再下错平台 DLL 中毒。V1.9.1 包内置
    // 已是 v23，清单 v23 不大于内置、Boot 忽略下载
    // DLL 用内置同号代码，后续热更从 v24 起。
    private const int BuiltinHotfixVersion = 47;
    // 首个必须带签名的清单版本：发布工具从此版起每份
    // 清单都签名，低于此版的旧清单（老包时代）不验签
    // 照常接受，兼容已落盘的旧缓存。整包发布时本值
    // 不随版本号改，它是签名纪元起点不是当前版本。
    internal const int SigRequiredFromVersion = 19;
    // 连续未确认健康的启动次数上限：达到即隔离该版
    // 下载 DLL。健康确认约在启动后 3 秒打，CG 门内
    // 手快杀进程两次不该误隔离好版本，给两次余量；
    // 真坏版崩在挂载后最多多崩一次仍自愈（V1.9.4
    // 由 2 升 3，配合 attempt 改到挂载成功后才记）。
    private const int MaxUnconfirmedAttempts = 3;
    // 连续死在加载/挂载阶段的上限：该阶段只有亚秒级
    // 窗口，连续两次没走到挂载成功基本是原生崩溃
    // （catch 拦不住），达到即隔离，防崩溃循环。
    private const int MaxLoadingDeaths = 2;
    private string fail;
    // AOT 元数据是否完整加载：list/条目拉取失败（弱网/
    // CDN，WebGL 常见）或加载报错时置 false，本启动
    // 跳过下载 DLL（不记 attempt、不隔离，网络失败
    // 不是坏 DLL），走内置，下次启动重试。
    private bool aotMetadataOk = true;
    // 本次启动选中的下载 DLL 身份（DownloadedDllPath
    // 校验通过时填，隔离/尝试计数/健康确认都认它）
    private int downloadedVersion;
    private string downloadedSha;
    private bool quarantinedThisBoot;
    // 本启动是否真挂载了下载 DLL：MarkHealthy 清计数
    // 的前提。元数据不完整跳过下载 DLL 时内置 Main
    // 的健康确认不许误清下载版的未确认计数（没证明
    // 下载版能跑，清了会推迟真坏版的隔离）。
    private static bool downloadedAttachedThisBoot;

    private void Awake()
    {
#if (UNITY_ANDROID || UNITY_WEBGL) && !UNITY_EDITOR
        // 安卓 StreamingAssets 在 APK 内、WebGL 在服务器
        // 上，File.ReadAllBytes 都读不到，必须
        // UnityWebRequest 异步取内置 DLL 与 AOT 元数据；
        // 已下载 DLL 在 persistentDataPath（WebGL 为
        // IndexedDB 挂载），仍可同步读。iOS/Editor 走
        // 同步路径不变。
        StartCoroutine(BootAsync());
#else
        try
        {
            LoadAndAttachSync();
        }
        catch (Exception e)
        {
            fail = FailText(e);
            Debug.LogError("BOOT_FAIL " + e);
        }
#endif
    }

    // 红屏文案：本启动已隔离坏热更时明确告诉用户重开
    // 即可（坏缓存已删，下次启动走内置），不再是
    // v13 那样每次冷启动都红屏只能删 App。
    private string FailText(Exception e)
    {
        // 元数据不完整时内置也可能因缺泛型元数据失败：
        // 这是网络/部署问题不是坏热更，文案分开说，
        // 不误导用户以为版本损坏（也不写隔离标记）。
        if (!aotMetadataOk)
            return "启动资源未加载完整（网络不稳定），"
                + "请检查网络后重新打开\n" + e;
        return quarantinedThisBoot
            ? "已隔离损坏的热更新，请杀掉游戏重新打开\n"
                + e
            : e.ToString();
    }

    private void AttachMain(Type main)
    {
        if (main == null)
            throw new Exception("Main type not found");
        try
        {
            gameObject.AddComponent(main);
        }
        catch (Exception)
        {
            // Main.Awake 抛错时组件可能已挂上：摘掉半成品
            // 再抛给上层回退内置，避免两个 Main 并存。
            // Awake 已产生的副作用（建的 UI 等）摘不干净，
            // 属残余风险，隔离标记保证下次启动干净。
            var c = gameObject.GetComponent(main);
            if (c != null) DestroyImmediate(c);
            throw;
        }
        Debug.Log("BOOT_OK hotupdate loaded");
    }

#if !UNITY_EDITOR && !UNITY_ANDROID && !UNITY_WEBGL
    // iOS 同步启动：下载 DLL 优先，加载/挂载任一步失败
    // 隔离坏缓存后回退内置；内置也失败（同名占位程序集
    // 已被坏 DLL 污染，v13 实测）抛给 Awake 红屏，但
    // 隔离已落盘，重开必进内置。
    private void LoadAndAttachSync()
    {
        LoadAotMetadata();
        // 元数据不完整不碰下载 DLL：不评估隔离/尝试，
        // 免得弱网/部署问题把好版本记成坏版；走内置。
        string downloaded = aotMetadataOk
            ? DownloadedDllPath() : null;
        if (!aotMetadataOk)
            Debug.LogError("BOOT_AOT incomplete, skip "
                + "downloaded dll this boot "
                + "(no attempt/quarantine), use builtin");
        if (downloaded != null)
        {
            BeginDownloadedLoad();
            try
            {
                byte[] bytes = File.ReadAllBytes(downloaded);
                var ass = Assembly.Load(bytes);
                RegisterNativeBridge(ass);
                var t = ass.GetType("Main");
                if (t == null)
                    throw new Exception(
                        "downloaded Main type not found");
                Debug.Log("BOOT_DLL downloaded sha="
                    + ShaPrefix(bytes));
                AttachMain(t);
                ConfirmDownloadedAttached();
                return;
            }
            catch (Exception e)
            {
                Debug.LogError("BOOT_DLL downloaded failed, "
                    + "quarantine + fallback builtin: "
                    + e.Message);
                QuarantineDownloaded("load/attach: "
                    + e.GetType().Name);
            }
        }
        string builtin = Path.Combine(
            Application.streamingAssetsPath,
            "HotUpdate.dll.bytes");
        byte[] builtinBytes = File.ReadAllBytes(builtin);
        var builtinAss = Assembly.Load(builtinBytes);
        RegisterNativeBridge(builtinAss);
        Debug.Log("BOOT_DLL builtin v" + BuiltinHotfixVersion
            + " sha=" + ShaPrefix(builtinBytes));
        AttachMain(builtinAss.GetType("Main"));
    }
#endif

#if UNITY_EDITOR
    private Type LoadMainType()
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "HotUpdate");
        if (loaded != null) RegisterNativeBridge(loaded);
        return loaded != null ? loaded.GetType("Main") : null;
    }

    private void LoadAndAttachSync()
    {
        AttachMain(LoadMainType());
    }
#endif

#if (UNITY_ANDROID || UNITY_WEBGL) && !UNITY_EDITOR
    private IEnumerator BootAsync()
    {
        yield return LoadAotMetadataAsync();
        // 元数据不完整（list/条目拉取失败多为弱网/CDN）
        // 不碰下载 DLL：不记 attempt、不隔离，网络失败
        // 不是坏 DLL；本启动走内置，下次启动重试拉取。
        string downloaded = aotMetadataOk
            ? DownloadedDllPath() : null;
        if (!aotMetadataOk)
            Debug.LogError("BOOT_AOT incomplete, skip "
                + "downloaded dll this boot "
                + "(no attempt/quarantine), use builtin");
        if (downloaded != null)
        {
            BeginDownloadedLoad();
            try
            {
                byte[] bytes = File.ReadAllBytes(downloaded);
                var ass = Assembly.Load(bytes);
                RegisterNativeBridge(ass);
                var main = ass.GetType("Main");
                if (main == null)
                    throw new Exception(
                        "downloaded Main type not found");
                Debug.Log("BOOT_DLL downloaded sha="
                    + ShaPrefix(bytes));
                AttachMain(main);
                ConfirmDownloadedAttached();
                yield break;
            }
            catch (Exception e)
            {
                // 加载/挂载失败隔离坏缓存再回退内置；
                // 占位污染致内置也失败时红屏提示重开
                // （隔离已落盘，重开走内置）。
                Debug.LogError("BOOT_DLL downloaded failed, "
                    + "quarantine + fallback builtin: "
                    + e.Message);
                QuarantineDownloaded("load/attach: "
                    + e.GetType().Name);
            }
        }
        byte[] builtinBytes = null;
        yield return LoadStreamingBytesWithRetry(
            "HotUpdate.dll.bytes", b => builtinBytes = b);
        try
        {
            if (builtinBytes == null
                || builtinBytes.Length == 0)
                throw new Exception(
                    "builtin HotUpdate.dll.bytes missing");
            var ass = Assembly.Load(builtinBytes);
            RegisterNativeBridge(ass);
            Debug.Log("BOOT_DLL builtin v"
                + BuiltinHotfixVersion
                + " sha=" + ShaPrefix(builtinBytes));
            AttachMain(ass.GetType("Main"));
        }
        catch (Exception e)
        {
            fail = FailText(e);
            Debug.LogError("BOOT_FAIL " + e);
        }
    }

    private IEnumerator LoadStreamingBytes(
        string relativePath, Action<byte[]> done)
    {
        string path = Path.Combine(
            Application.streamingAssetsPath, relativePath);
#if UNITY_WEBGL
        // 浏览器/CDN 缓存防错位：新整包的 index 配旧缓存
        // 的内置 DLL/aot 会版本错位，拼内置热更版本号
        // 做查询串（整包升版必改此号，缓存随之失效）。
        // 安卓是 jar:file 路径，拼 query 会坏，不拼。
        path += "?v=" + BuiltinHotfixVersion;
#endif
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

    // 流式资源拉取重试一次：WebGL 走网络，偶发失败
    // （弱网/CDN）不该误判成坏 DLL 或直接红屏；安卓
    // jar 内文件失败重试无害。两次都失败才 done(null)
    // （空字节是服务器的明确应答，不重试，交上层判）。
    private IEnumerator LoadStreamingBytesWithRetry(
        string relativePath, Action<byte[]> done)
    {
        byte[] result = null;
        yield return LoadStreamingBytes(
            relativePath, b => result = b);
        if (result == null)
        {
            yield return new WaitForSecondsRealtime(0.5f);
            yield return LoadStreamingBytes(
                relativePath, b => result = b);
        }
        done(result);
    }

    // WebGL 的 list.txt 由 HybridBuild 生成时只写
    // PatchedAOTAssemblyList（全量元数据进网页包太
    // 大），这里照单加载即可，三端逻辑一致。
    private IEnumerator LoadAotMetadataAsync()
    {
        byte[] listBytes = null;
        yield return LoadStreamingBytesWithRetry(
            "aot/list.txt", b => listBytes = b);
        if (listBytes == null)
        {
            // list 两次都拉不到是网络/部署问题，不是
            // 下载 DLL 坏：标记不完整，上层跳过下载
            // DLL 走内置（不记 attempt、不隔离）。
            aotMetadataOk = false;
            Debug.LogError("BOOT_AOT list fetch failed, "
                + "metadata incomplete");
            yield break;
        }
        string list = System.Text.Encoding.UTF8.GetString(
            listBytes);
        foreach (string raw in list.Split('\n'))
        {
            string name = raw.Trim();
            if (name.Length == 0) continue;
            byte[] bytes = null;
            yield return LoadStreamingBytesWithRetry(
                "aot/" + name, b => bytes = b);
            if (bytes == null)
            {
                aotMetadataOk = false;
                Debug.LogError("BOOT_AOT " + name
                    + " fetch failed, metadata incomplete");
                continue;
            }
            var err = RuntimeApi.LoadMetadataForAOTAssembly(
                bytes, HomologousImageMode.SuperSet);
            if (err != LoadImageErrorCode.OK)
            {
                aotMetadataOk = false;
                Debug.LogError("BOOT_AOT " + name + " " + err
                    + ", metadata incomplete");
            }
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
            // 字段名（热更侧 AotNative）→ NativeBridge
            // 方法名，逐对注册；任一字段在旧 DLL 里不
            // 存在就跳过，不挡其余注册。
            string[,] pairs =
            {
                { "hapticM", "Haptic" },
                { "radioM", "RadioTech" },
                { "shareM", "ShareFile" },
                // WebGL jslib 桥（__Internal extern 只能
                // 在 AOT 声明，热更侧改调 AotNative）
                { "wsConnectM", "WsConnect" },
                { "wsSendM", "WsSend" },
                { "wsCloseM", "WsClose" },
                { "openUrlM", "OpenUrl" },
                { "downloadTextM", "DownloadText" },
                { "copyTextM", "CopyText" },
                { "readClipboardM", "ReadClipboard" },
                { "resumeAudioM", "ResumeAudio" },
                { "isHiddenM", "IsHidden" },
                { "syncPersistentM", "SyncPersistentData" },
                // 清单验签/健康确认（H1/H2）：验签实现只
                // 在 AOT，热更 DLL 不新增密码学 TypeRef
                { "verifyManifestM", "VerifyManifest" },
                { "markHealthyM", "MarkHotfixHealthy" },
                // CG 启动视频桥：漏注册则 lookedUp 已置
                // true、热更侧 Lookup 直接返回，字段永远
                // 为 null 报 bridge missing，新壳也播不了
                // （2026-12-26 Hayden 删旧装新仍图片根因）
                { "playLaunchVideoM", "PlayLaunchVideo" },
                { "stopLaunchVideoM", "StopLaunchVideo" },
                { "resumeLaunchVideoM", "ResumeLaunchVideo" },
                { "showHtmlInputM", "ShowHtmlInput" },
            };
            for (int i = 0; i < pairs.GetLength(0); i++)
            {
                var f = t.GetField(pairs[i, 0], flags);
                if (f != null) f.SetValue(null,
                    typeof(NativeBridge).GetMethod(
                        pairs[i, 1]));
            }
            var done = t.GetField("lookedUp", flags);
            if (done != null) done.SetValue(null, true);
            Debug.Log("BOOT_BRIDGE registered");
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_BRIDGE failed: " + e.Message);
        }
    }

#if !UNITY_EDITOR
    // 补充 AOT 元数据：泛型实例化靠它，缺了会在热更
    // 代码用到未实例化泛型时抛异常。清单 list.txt 由
    // 打包时 HybridBuild.Prepare 生成（iOS 同步读文件，
    // 安卓/WebGL 走 LoadAotMetadataAsync 异步版）。
    private void LoadAotMetadata()
    {
        try
        {
            string dir = Path.Combine(
                Application.streamingAssetsPath, "aot");
            string listPath = Path.Combine(dir, "list.txt");
            if (!File.Exists(listPath))
            {
                // 清单缺失是整包/部署问题，不是下载 DLL
                // 坏：标记不完整，上层跳过下载 DLL 走
                // 内置（不记 attempt、不隔离）。
                aotMetadataOk = false;
                Debug.LogError("BOOT_AOT list.txt missing, "
                    + "metadata incomplete");
                return;
            }
            foreach (string name in
                File.ReadAllLines(listPath))
            {
                string n = name.Trim();
                if (n.Length == 0) continue;
                string p = Path.Combine(dir, n);
                if (!File.Exists(p))
                {
                    aotMetadataOk = false;
                    Debug.LogError("BOOT_AOT " + n
                        + " missing, metadata incomplete");
                    continue;
                }
                var err = RuntimeApi.LoadMetadataForAOTAssembly(
                    File.ReadAllBytes(p),
                    HomologousImageMode.SuperSet);
                if (err != LoadImageErrorCode.OK)
                {
                    aotMetadataOk = false;
                    Debug.LogError("BOOT_AOT " + n + " " + err
                        + ", metadata incomplete");
                }
            }
        }
        catch (Exception e)
        {
            aotMetadataOk = false;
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
            if (!text.Contains("\"V1.9.4\"")) return null;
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
            if (expect.Length != 64)
            {
                // 清单 sha 字段损坏同缓存损坏处置：删
                // DLL+清单重下，不写失败标记（见下）。
                Debug.LogError("BOOT_DLL sha field invalid, "
                    + "delete cache for re-download");
                DeleteDownloadedCache();
                return null;
            }
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(
                    File.ReadAllBytes(dll));
                string actual = BitConverter.ToString(hash)
                    .Replace("-", "").ToLowerInvariant();
                if (actual != expect.ToLowerInvariant())
                {
                    // sha 不符=缓存损坏/半截落盘，不是坏
                    // 版本：删 DLL+清单、不写失败标记，
                    // Main 见无清单按内置版查更新，同版
                    // 可重下自愈。只忽略不删则每启动复检
                    // 不符、Main 又以为同版已生效永不重
                    // 下，热更冻结在内置版（V1.9.4 修）。
                    Debug.LogError(
                        "BOOT_DLL sha mismatch, "
                        + "delete cache for re-download");
                    DeleteDownloadedCache();
                    return null;
                }
            }
            string dllSha = expect.ToLowerInvariant();
            // H1 失败标记：这一版已被隔离过（加载失败/
            // 未确认健康），不再加载，删缓存走内置。
            // 标记保留，Main.Hotfix 见同版也不再下载，
            // 等更高版本发布才恢复热更。
            int failedVersion;
            string failedSha;
            ReadFailedMarker(out failedVersion, out failedSha);
            if (manifestVersion == failedVersion
                || (failedSha != null
                    && dllSha == failedSha))
            {
                Debug.LogError("BOOT_DLL v" + manifestVersion
                    + " quarantined before, ignore");
                DeleteDownloadedCache();
                return null;
            }
            // H2 清单签名：>=19 必须有有效签名且平台
            // 对本机；<19 的旧清单带签名也验（验不过
            // 说明被改过）。验签失败只删缓存不写失败
            // 标记——标记是给真坏版的，投毒者不能靠
            // 伪造清单把未来真版本提前拉黑。
            string sig = ManifestSig.ExtractStringField(
                text, "sig");
            if (manifestVersion >= SigRequiredFromVersion
                || sig != null)
            {
                string platform =
                    ManifestSig.ExtractStringField(
                        text, "platform");
                string keyId =
                    ManifestSig.ExtractStringField(
                        text, "keyId");
                string canonical = platform == null ? null
                    : ManifestSig.CanonicalFromText(
                        text, manifestVersion, "V1.9.4",
                        platform);
                if (sig == null
                    || platform != ManifestSig.OwnPlatform
                    || canonical == null
                    || !ManifestSig.Verify(
                        canonical, sig, keyId))
                {
                    Debug.LogError("BOOT_DLL manifest sig "
                        + "invalid v" + manifestVersion
                        + ", ignore");
                    DeleteDownloadedCache();
                    return null;
                }
            }
            // H1 尝试计数：同一 DLL 已连续
            // MaxUnconfirmedAttempts 次挂载成功却未
            // 确认健康（崩在挂载后或原生崩溃），或连续
            // MaxLoadingDeaths 次死在加载/挂载阶段，
            // 这次直接隔离不加载，防崩溃循环。
            if (UnconfirmedAttempts(manifestVersion, dllSha)
                    >= MaxUnconfirmedAttempts
                || LoadingDeaths(manifestVersion, dllSha)
                    >= MaxLoadingDeaths)
            {
                downloadedVersion = manifestVersion;
                downloadedSha = dllSha;
                Debug.LogError("BOOT_DLL v" + manifestVersion
                    + " unconfirmed/loading deaths too "
                    + "many times, quarantine");
                QuarantineDownloaded("unconfirmed attempts");
                return null;
            }
            downloadedVersion = manifestVersion;
            downloadedSha = dllSha;
            Debug.Log("BOOT_DLL downloaded manifest v"
                + manifestVersion + " sha="
                + expect.Substring(0, 8));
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

    // ---- H1 隔离/健康状态（hotfix/boot-state.txt）----
    // key=value 一行一条：attemptVersion/attemptSha/
    // attemptCount（挂载成功后记，健康确认清零）、
    // attemptStage（loading/attached/healthy/
    // quarantined）/loadingCount（连续死在加载/挂载
    // 阶段次数）、healthyVersion、failedVersion/
    // failedSha。
    // failed-version.txt 是给 Main.Hotfix 读的简版标记
    // （"版本 sha"），两处由 QuarantineDownloaded 同步
    // 写。所有读写吞异常：状态文件坏了最差退回旧行为
    // （回退内置），绝不挡启动。
    internal static string HotfixDirPath()
    {
        return Path.Combine(
            Application.persistentDataPath, "hotfix");
    }

    private static string StatePath()
    {
        return Path.Combine(HotfixDirPath(),
            "boot-state.txt");
    }

    private static string GetState(string key)
    {
        try
        {
            string p = StatePath();
            if (!File.Exists(p)) return null;
            foreach (string line in File.ReadAllLines(p))
            {
                int eq = line.IndexOf('=');
                if (eq > 0 && line.Substring(0, eq) == key)
                    return line.Substring(eq + 1).Trim();
            }
        }
        catch (Exception) { }
        return null;
    }

    private static void SetState(
        params string[] keyValues)
    {
        try
        {
            Directory.CreateDirectory(HotfixDirPath());
            var map = new System.Collections.Generic
                .Dictionary<string, string>();
            string p = StatePath();
            if (File.Exists(p))
                foreach (string line
                    in File.ReadAllLines(p))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0)
                        map[line.Substring(0, eq)] =
                            line.Substring(eq + 1).Trim();
                }
            for (int i = 0; i + 1 < keyValues.Length;
                i += 2)
                map[keyValues[i]] = keyValues[i + 1];
            var sb = new StringBuilder();
            foreach (var kv in map)
                sb.Append(kv.Key).Append('=')
                    .Append(kv.Value).Append('\n');
            AtomicWriteAllText(p, sb.ToString());
            SyncPersistentIfWebGL();
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_STATE write failed: "
                + e.Message);
        }
    }

    // 真原子写（状态/失败标记共用）：同目录 tmp 写满
    // 刷盘后 rename 替换，断电/被杀只留旧文件或新
    // 文件，不留半截、也不留「删了旧的新的还没移」
    // 的缺失窗口（旧写法删旧移新之间崩了状态全丢）。
    // File.Replace 在个别平台文件系统（WebGL）可能
    // 不支持，失败回退删旧移新，最差不比旧写法差。
    private static void AtomicWriteAllText(
        string path, string content)
    {
        string tmp = path + ".tmp";
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        using (var fs = new FileStream(tmp,
            FileMode.Create, FileAccess.Write,
            FileShare.None))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush();
            // 落盘刷盘：不支持的平台抛错吞掉，rename
            // 原子性不受影响
            try { fs.Flush(true); }
            catch (Exception) { }
        }
        if (!File.Exists(path))
        {
            File.Move(tmp, path);
            return;
        }
        try
        {
            File.Replace(tmp, path, null);
        }
        catch (Exception)
        {
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
    }

    private static void SyncPersistentIfWebGL()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        // IndexedDB 不 sync，删缓存/写标记关页面就丢，
        // 坏版下次刷新又回来循环
        try { NativeBridge.SyncPersistentData(); }
        catch (Exception) { }
#endif
    }

    internal static void ReadFailedMarker(
        out int version, out string sha)
    {
        version = 0;
        sha = null;
        try
        {
            string p = Path.Combine(HotfixDirPath(),
                "failed-version.txt");
            if (!File.Exists(p)) return;
            string[] parts = File.ReadAllText(p).Trim()
                .Split(' ');
            if (parts.Length >= 1)
                int.TryParse(parts[0], out version);
            if (parts.Length >= 2 && parts[1].Length == 64)
                sha = parts[1].ToLowerInvariant();
        }
        catch (Exception) { }
    }

    // 删下载 DLL+本地清单（保留失败标记与状态），
    // 下次启动走内置；Main 见无本地清单按内置版
    // 检查更新，失败标记拦同版重下。
    private static void DeleteDownloadedCache()
    {
        try
        {
            string dir = HotfixDirPath();
            string dll = Path.Combine(dir,
                "HotUpdate.dll.bytes");
            string manifest = Path.Combine(dir,
                "manifest.json");
            if (File.Exists(dll)) File.Delete(dll);
            if (File.Exists(manifest)) File.Delete(manifest);
            SyncPersistentIfWebGL();
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_QUARANTINE delete failed: "
                + e.Message);
        }
    }

    // 隔离本启动选中的下载版：写失败标记（同版不再
    // 加载/下载）+ 删缓存。调用前 downloadedVersion/
    // downloadedSha 必须已填（DownloadedDllPath 填）。
    private void QuarantineDownloaded(string reason)
    {
        quarantinedThisBoot = true;
        try
        {
            Directory.CreateDirectory(HotfixDirPath());
            AtomicWriteAllText(
                Path.Combine(HotfixDirPath(),
                    "failed-version.txt"),
                downloadedVersion + " "
                    + (downloadedSha ?? "") + "\n");
            SetState(
                "failedVersion",
                downloadedVersion.ToString(),
                "failedSha", downloadedSha ?? "",
                "attemptCount", "0",
                "loadingCount", "0",
                "attemptStage", "quarantined");
            DeleteDownloadedCache();
            Debug.LogError("BOOT_QUARANTINE v"
                + downloadedVersion + " sha="
                + (downloadedSha != null
                    && downloadedSha.Length >= 8
                    ? downloadedSha.Substring(0, 8) : "?")
                + " reason=" + reason);
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_QUARANTINE failed: "
                + e.Message);
        }
    }

    private static int UnconfirmedAttempts(
        int version, string sha)
    {
        try
        {
            if (GetState("attemptSha") != sha) return 0;
            int v;
            if (!int.TryParse(GetState("attemptVersion"),
                    out v) || v != version)
                return 0;
            int count;
            return int.TryParse(GetState("attemptCount"),
                out count) ? count : 0;
        }
        catch (Exception) { return 0; }
    }

    // 连续死在加载/挂载阶段的次数：上次启动 stage 停
    // 在 loading（没走到挂载成功）才算一次死亡记录，
    // stage=attached/healthy 说明上次挂载成功过，不算。
    private static int LoadingDeaths(int version, string sha)
    {
        try
        {
            if (GetState("attemptStage") != "loading")
                return 0;
            if (GetState("attemptSha") != sha) return 0;
            int v;
            if (!int.TryParse(GetState("attemptVersion"),
                    out v) || v != version)
                return 0;
            int count;
            return int.TryParse(GetState("loadingCount"),
                out count) ? count : 0;
        }
        catch (Exception) { return 0; }
    }

    // 加载下载 DLL 前只记阶段、不记尝试：stage=loading
    // 落盘，进程若原生崩在加载/挂载（catch 拦不住），
    // 下次启动 LoadingDeaths 能数出来，连续
    // MaxLoadingDeaths 次隔离；挂载成功后
    // ConfirmDownloadedAttached 才记 attempt。上次也
    // 死在 loading 阶段才累加 loadingCount，正常挂载
    // 过（stage=attached/healthy）重新从 1 数。保留
    // 既有 attemptCount 不动（SetState 合并写）。
    private void BeginDownloadedLoad()
    {
        try
        {
            int deaths = LoadingDeaths(
                downloadedVersion, downloadedSha);
            SetState(
                "attemptVersion",
                downloadedVersion.ToString(),
                "attemptSha", downloadedSha ?? "",
                "attemptStage", "loading",
                "loadingCount", (deaths + 1).ToString());
            Debug.Log("BOOT_DLL loading v"
                + downloadedVersion
                + " priorLoadingDeaths=" + deaths);
        }
        catch (Exception) { }
    }

    // 下载 DLL 真正加载且 Main 挂载成功（Awake 已跑完）
    // 才记一次未确认尝试：加载/挂载失败走 catch 立即
    // 隔离不经这里；CG 门内手快杀进程、健康确认（约
    // 3 秒）还没打到，靠阈值 3 给两次余量，不再杀两
    // 次就误隔离好版本。健康确认清零。
    private void ConfirmDownloadedAttached()
    {
        downloadedAttachedThisBoot = true;
        try
        {
            int count = UnconfirmedAttempts(
                downloadedVersion, downloadedSha) + 1;
            SetState(
                "attemptVersion",
                downloadedVersion.ToString(),
                "attemptSha", downloadedSha ?? "",
                "attemptStage", "attached",
                "loadingCount", "0",
                "attemptCount", count.ToString());
            Debug.Log("BOOT_DLL attempt " + count + " v"
                + downloadedVersion);
        }
        catch (Exception) { }
    }

    // Main 启动后约 3 秒（及到首页空闲）经桥确认：这
    // 一版真能跑，清尝试与 loading 计数。version 传
    // 生效版（清单版，含回滚清单指向旧代码的情形），
    // 与 attemptVersion 对上、且本启动真挂载了下载
    // DLL 才清（内置版的健康确认不替下载版背书）。
    internal static void MarkHealthy(int version)
    {
        try
        {
            int attemptVersion;
            bool match = downloadedAttachedThisBoot
                && int.TryParse(
                    GetState("attemptVersion"),
                    out attemptVersion)
                && attemptVersion == version;
            if (match)
                SetState(
                    "healthyVersion", version.ToString(),
                    "attemptCount", "0",
                    "loadingCount", "0",
                    "attemptStage", "healthy");
            else
                SetState(
                    "healthyVersion", version.ToString());
            Debug.Log("BOOT_HEALTHY v" + version);
        }
        catch (Exception) { }
    }

    // DLL 哈希前缀（日志定位用：确认实际加载的是哪
    // 一版 DLL，与清单 sha256 对照）
    private static string ShaPrefix(byte[] bytes)
    {
        try
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                return BitConverter.ToString(hash, 0, 4)
                    .Replace("-", "").ToLowerInvariant();
            }
        }
        catch (Exception) { return "?"; }
    }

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

// 清单签名校验（H2，AOT）：ECDSA P-256 + SHA256，
// 签名是 raw r||s 64 字节 base64，放在清单顶层
// sig/keyId/platform 字段（files 之后，老包忽略）。
// 规范串三方（发布工具/Main.Hotfix/本类）必须逐字
// 一致，改格式必须三处一起改并升第一行版本号：
//   guandan-hotfix-manifest-v1
//   version=<清单 version>
//   appVersion=<appVersion>
//   platform=<ios|android|webgl>
//   file=<name>|<file>|<kind>|<sha256小写>|<size>
//   （files 顺序逐条；kind=dll 的 file 一律规范化为
//   HotUpdate.dll.bytes——安卓/网页清单里是带平台
//   后缀名，落盘本地清单已被 Main 改成统一名，规范化
//   后服务器清单与本地清单规范串相同，Boot 验本地
//   文本才对得上）
// 纯托管 BigInteger 实现：不依赖平台 ECDsa（IL2CPP
// 裁剪/各平台实现不一致），热更 DLL 经桥调用、零
// 新增 TypeRef。公钥嵌在此，私钥只在发布机本地
// （hotfix-signing/private/，600，不进仓库/服务器）；
// 轮换密钥 = 新 keyId + 新公钥随整包发，旧 keyId
// 保留到老包绝迹再删。
public static class ManifestSig
{
#if UNITY_ANDROID
    public const string OwnPlatform = "android";
#elif UNITY_WEBGL
    public const string OwnPlatform = "webgl";
#else
    public const string OwnPlatform = "ios";
#endif

    // keyId -> 公钥点 (x, y) 十六进制
    private static bool PublicKey(
        string keyId, out string xHex, out string yHex)
    {
        if (keyId == "hotfix-2026-1")
        {
            xHex = "0a1c0c608c15fdc7f0d8211fdb10633"
                + "2e585522b364410eab0f4cb6afef98aa0";
            yHex = "8bee8965e22ef422520899683b28d278"
                + "6e36949afe7f497f13585221117cb645";
            return true;
        }
        xHex = null;
        yHex = null;
        return false;
    }

    // 从清单文本取顶层字符串字段（生成格式受控，
    // 取第一次出现；取不到返回 null）。只用于
    // sig/keyId/platform，这三个键名在 files 条目里
    // 不会出现，不会串位。
    public static string ExtractStringField(
        string text, string key)
    {
        try
        {
            string needle = "\"" + key + "\"";
            int at = text.IndexOf(needle,
                StringComparison.Ordinal);
            if (at < 0) return null;
            int colon = text.IndexOf(':', at);
            if (colon < 0) return null;
            int q1 = text.IndexOf('"', colon);
            if (q1 < 0) return null;
            int q2 = text.IndexOf('"', q1 + 1);
            if (q2 < 0) return null;
            return text.Substring(q1 + 1, q2 - q1 - 1);
        }
        catch (Exception) { return null; }
    }

    // 从本地清单文本构造规范串：按生成顺序逐条抽
    // name/file/kind/sha256/size。任一条抽不全返回
    // null（验签失败处理，fail-closed）。抽取只认
    // 受控生成格式；被改过的清单抽错只会让签名对
    // 不上，不会误放行。
    public static string CanonicalFromText(
        string text, int version, string appVersion,
        string platform)
    {
        try
        {
            int filesAt = text.IndexOf("\"files\"",
                StringComparison.Ordinal);
            if (filesAt < 0) return null;
            var sb = new StringBuilder();
            sb.Append("guandan-hotfix-manifest-v1");
            sb.Append("\nversion=").Append(version);
            sb.Append("\nappVersion=").Append(appVersion);
            sb.Append("\nplatform=").Append(platform);
            int pos = filesAt;
            int count = 0;
            while (true)
            {
                string name = ExtractEntryField(
                    text, "name", ref pos);
                if (name == null) break;
                string file = ExtractEntryField(
                    text, "file", ref pos);
                string kind = ExtractEntryField(
                    text, "kind", ref pos);
                string sha = ExtractEntryField(
                    text, "sha256", ref pos);
                int size = ExtractEntryInt(
                    text, "size", ref pos);
                if (file == null || kind == null
                    || sha == null || sha.Length != 64
                    || size <= 0)
                    return null;
                if (kind == "dll")
                    file = "HotUpdate.dll.bytes";
                sb.Append("\nfile=").Append(name)
                    .Append('|').Append(file)
                    .Append('|').Append(kind)
                    .Append('|')
                    .Append(sha.ToLowerInvariant())
                    .Append('|').Append(size);
                count++;
                if (count > 64) return null;
            }
            return count > 0 ? sb.ToString() : null;
        }
        catch (Exception) { return null; }
    }

    private static string ExtractEntryField(
        string text, string key, ref int pos)
    {
        string needle = "\"" + key + "\"";
        int at = text.IndexOf(needle, pos,
            StringComparison.Ordinal);
        if (at < 0) return null;
        int colon = text.IndexOf(':', at);
        if (colon < 0) return null;
        int q1 = text.IndexOf('"', colon);
        if (q1 < 0) return null;
        int q2 = text.IndexOf('"', q1 + 1);
        if (q2 < 0) return null;
        pos = q2 + 1;
        return text.Substring(q1 + 1, q2 - q1 - 1);
    }

    private static int ExtractEntryInt(
        string text, string key, ref int pos)
    {
        string needle = "\"" + key + "\"";
        int at = text.IndexOf(needle, pos,
            StringComparison.Ordinal);
        if (at < 0) return -1;
        int colon = text.IndexOf(':', at);
        if (colon < 0) return -1;
        int i = colon + 1;
        while (i < text.Length
            && (text[i] == ' ' || text[i] == '\t'
                || text[i] == '\n' || text[i] == '\r'))
            i++;
        int j = i;
        while (j < text.Length && char.IsDigit(text[j]))
            j++;
        if (j == i) return -1;
        pos = j;
        int v;
        return int.TryParse(
            text.Substring(i, j - i), out v) ? v : -1;
    }

    // P-256 参数
    private static readonly BigInteger P = FromHex(
        "ffffffff00000001000000000000000000000000"
        + "ffffffffffffffffffffffff");
    private static readonly BigInteger B = FromHex(
        "5ac635d8aa3a93e7b3ebbd55769886bc651d06b0"
        + "cc53b0f63bce3c3e27d2604b");
    private static readonly BigInteger Gx = FromHex(
        "6b17d1f2e12c4247f8bce6e563a440f277037d81"
        + "2deb33a0f4a13945d898c296");
    private static readonly BigInteger Gy = FromHex(
        "4fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce3357"
        + "6b315ececbb6406837bf51f5");
    private static readonly BigInteger N = FromHex(
        "ffffffff00000000ffffffffffffffffbce6faada"
        + "7179e84f3b9cac2fc632551");

    private static BigInteger FromHex(string hex)
    {
        // 大端十六进制 -> 正 BigInteger。BigInteger
        // 字节数组是小端补码：bytes[0] 是最低字节，
        // 最高字节留 0 防符号位。旧写法把字节对反序
        // 填到数组尾部且符号字节错位，P-256 参数与
        // 公钥全解析错，公钥不在曲线上、验签全拒
        // （V1.9.1 实机 BOOT_SIG pubkey not on curve，
        // V1.9.2 整包修复；已知向量自测见发布记录）。
        var bytes = new byte[hex.Length / 2 + 1];
        for (int i = 0; i < hex.Length / 2; i++)
            bytes[i] = Convert.ToByte(
                hex.Substring(hex.Length - 2 - i * 2, 2),
                16);
        return new BigInteger(bytes);
    }

    private static BigInteger Mod(BigInteger x)
    {
        BigInteger r = x % P;
        return r.Sign < 0 ? r + P : r;
    }

    private static BigInteger ModN(BigInteger x)
    {
        BigInteger r = x % N;
        return r.Sign < 0 ? r + N : r;
    }

    // Jacobian 点 (X, Y, Z)，Z=0 为无穷远点；
    // 仿射 x=X/Z^2, y=Y/Z^3。标量乘全程 Jacobian
    // 只在最后求一次逆元，避免仿射每步 ModPow。
    private struct JPoint
    {
        public BigInteger X, Y, Z;
    }

    private static JPoint JDouble(JPoint a)
    {
        if (a.Z.IsZero || a.Y.IsZero)
            return new JPoint { X = 0, Y = 1, Z = 0 };
        BigInteger delta = Mod(a.Z * a.Z);
        BigInteger gamma = Mod(a.Y * a.Y);
        BigInteger beta = Mod(a.X * gamma);
        BigInteger alpha = Mod(3 * (a.X - delta)
            * (a.X + delta));
        BigInteger x3 = Mod(alpha * alpha - 8 * beta);
        BigInteger z3 = Mod((a.Y + a.Z) * (a.Y + a.Z)
            - gamma - delta);
        BigInteger y3 = Mod(alpha * (4 * beta - x3)
            - 8 * gamma * gamma);
        return new JPoint { X = x3, Y = y3, Z = z3 };
    }

    // Jacobian + 仿射点混合加
    private static JPoint JAddAffine(
        JPoint a, BigInteger qx, BigInteger qy)
    {
        if (a.Z.IsZero)
            return new JPoint { X = qx, Y = qy, Z = 1 };
        BigInteger z1z1 = Mod(a.Z * a.Z);
        BigInteger u2 = Mod(qx * z1z1);
        BigInteger s2 = Mod(qy * a.Z * z1z1);
        BigInteger h = Mod(u2 - a.X);
        if (h.IsZero)
        {
            // 同点走倍点，互为负点得无穷远
            if (Mod(s2 - a.Y).IsZero) return JDouble(a);
            return new JPoint { X = 0, Y = 1, Z = 0 };
        }
        BigInteger hh = Mod(h * h);
        BigInteger i4 = Mod(4 * hh);
        BigInteger j = Mod(h * i4);
        BigInteger r = Mod(2 * (s2 - a.Y));
        BigInteger v = Mod(a.X * i4);
        BigInteger x3 = Mod(r * r - j - 2 * v);
        BigInteger y3 = Mod(r * (v - x3) - 2 * a.Y * j);
        // Z3 = 2*Z1*H（写成平方差形式省一次乘法；
        // 注意不要再乘 Z1，本地镜像测试抓过这个错）
        BigInteger z3 = Mod((a.Z + h) * (a.Z + h)
            - z1z1 - hh);
        return new JPoint { X = x3, Y = y3, Z = z3 };
    }

    private static JPoint ScalarMul(
        BigInteger k, BigInteger qx, BigInteger qy)
    {
        var result = new JPoint { X = 0, Y = 1, Z = 0 };
        // 从最高位往下 double-and-add
        int bits = 0;
        BigInteger t = k;
        while (t > 0) { bits++; t >>= 1; }
        for (int i = bits - 1; i >= 0; i--)
        {
            result = JDouble(result);
            if (((k >> i) & 1) == 1)
                result = JAddAffine(result, qx, qy);
        }
        return result;
    }

    // 验签：canonical 规范串，sigB64 为 raw r||s
    // 64 字节 base64。任何异常/格式不对返回 false。
    public static bool Verify(
        string canonical, string sigB64, string keyId)
    {
        try
        {
            if (string.IsNullOrEmpty(canonical)
                || string.IsNullOrEmpty(sigB64))
                return false;
            string xHex, yHex;
            if (!PublicKey(keyId, out xHex, out yHex))
                return false;
            byte[] sig = Convert.FromBase64String(sigB64);
            if (sig.Length != 64) return false;
            BigInteger r = FromBytesBE(sig, 0, 32);
            BigInteger s = FromBytesBE(sig, 32, 32);
            if (r.Sign <= 0 || r >= N
                || s.Sign <= 0 || s >= N)
                return false;
            BigInteger qx = FromHex(xHex);
            BigInteger qy = FromHex(yHex);
            // 公钥点在曲线上（防嵌错公钥整包验签全挂
            // 还查不出：这里挂了日志能定位）
            if (Mod(qy * qy) != Mod(qx * qx * qx
                    - 3 * qx + B))
            {
                Debug.LogError(
                    "BOOT_SIG pubkey not on curve");
                return false;
            }
            byte[] hash;
            using (var sha = SHA256.Create())
                hash = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(canonical));
            BigInteger e = FromBytesBE(hash, 0, 32);
            BigInteger w = BigInteger.ModPow(s, N - 2, N);
            BigInteger u1 = ModN(e * w);
            BigInteger u2 = ModN(r * w);
            JPoint p1 = ScalarMul(u1, Gx, Gy);
            JPoint p2 = ScalarMul(u2, qx, qy);
            // p2 转仿射再与 p1 混合加
            if (p2.Z.IsZero) return false;
            BigInteger zInv = BigInteger.ModPow(
                p2.Z, P - 2, P);
            BigInteger zInv2 = Mod(zInv * zInv);
            BigInteger ax = Mod(p2.X * zInv2);
            BigInteger ay = Mod(p2.Y * zInv2 * zInv);
            JPoint sum = JAddAffine(p1, ax, ay);
            if (sum.Z.IsZero) return false;
            BigInteger sInv = BigInteger.ModPow(
                sum.Z, P - 2, P);
            BigInteger x = Mod(sum.X * sInv * sInv);
            return ModN(x) == r;
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_SIG verify error: "
                + e.Message);
            return false;
        }
    }

    private static BigInteger FromBytesBE(
        byte[] bytes, int offset, int length)
    {
        var le = new byte[length + 1];
        for (int i = 0; i < length; i++)
            le[i] = bytes[offset + length - 1 - i];
        return new BigInteger(le);
    }
}

// 原生插件桥（AOT）：iOS/WebGL __Internal P/Invoke
// 只能在 AOT 代码里解析，热更解释代码里调用会抛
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

    // 清单验签桥（H2）：Main.Hotfix 下载前调用，
    // 1=签名有效 0=无效。实现在 ManifestSig（AOT），
    // 热更侧只传规范串/签名/keyId，不新增 TypeRef。
    public static int VerifyManifest(
        string canonical, string sig, string keyId)
    {
        try
        {
            return ManifestSig.Verify(canonical, sig, keyId)
                ? 1 : 0;
        }
        catch (Exception) { return 0; }
    }

    // CG 启动视频桥（V1.9.3 修订，Hayden 实机指出
    // CG 是图片不是视频）：VideoPlayer 只在 AOT 引用，
    // 热更侧经反射传 RawImage 的 GameObject，不给热
    // 更 DLL 新增 TypeRef（防裁剪红屏，v13 教训）。
    // 素材 StreamingAssets/LaunchCg.mp4（H.264+AAC，
    // CG 专属国风配乐、不用游戏 BGM，16 秒无缝循环，
    // 三端同格式）；首帧真渲染出来才把纹理挂上并显形，
    // 失败保持下层 LaunchBg 图片兜底，门流程不受影响。
    // 进首页 StopLaunchVideo 释放。注意：本桥与 mp4 都
    // 在整包里，旧包靠热更新拿不到（反射找不到方法时
    // 热更侧静默退回图片），必须装新整包才有视频 CG。
    private static VideoPlayer launchVideo;
    private static RenderTexture launchVideoRt;
    private static RawImage launchRaw;
    private static GameObject launchHost;
    private static bool launchVideoFailed;

    // CG 配乐音量跟设置走：关 BGM 或音量拉低时 CG
    // 不许自己满音量（审计 2026-12-26）
    private static float LaunchCgVolume()
    {
        if (PlayerPrefs.GetInt("set_bgm", 1) == 0) return 0f;
        return Mathf.Clamp01(
            PlayerPrefs.GetFloat("set_vol_bgm", 100f) / 100f);
    }

    public static int PlayLaunchVideo(GameObject target)
    {
        try
        {
            if (target == null)
            {
                Debug.LogError("BOOT_CG no target");
                return 0;
            }
            var raw = target.GetComponent<RawImage>();
            if (raw == null)
            {
                Debug.LogError("BOOT_CG no RawImage");
                return 0;
            }
            // 界面重建（安全区翻转）只换贴图目标，不重启
            // 视频/配乐：播放器挂常驻宿主，不随界面销毁
            if (launchVideo != null && !launchVideoFailed
                && launchVideoRt != null)
            {
                launchRaw = raw;
                if (launchVideo.isPrepared)
                {
                    raw.texture = launchVideoRt;
                    raw.color = Color.white;
                }
                if (!launchVideo.isPlaying
                    && launchVideo.isPrepared)
                    launchVideo.Play();
                Debug.Log("BOOT_CG reattach playing="
                    + launchVideo.isPlaying);
                return 1;
            }
            StopLaunchVideo();
            launchVideoFailed = false;
            launchRaw = raw;
            var rt = new RenderTexture(1280, 720, 0);
            rt.Create();
            launchVideoRt = rt;
            launchHost = new GameObject("LaunchCgHost");
            UnityEngine.Object.DontDestroyOnLoad(launchHost);
            var vp = launchHost.AddComponent<VideoPlayer>();
            launchVideo = vp;
            vp.playOnAwake = false;
            vp.isLooping = true;
            vp.waitForFirstFrame = true;
            vp.skipOnDrop = true;
            // frameReady 默认不发事件，必须显式打开，
            // 否则首帧回调永不触发、视频层一直透明只露
            // 图片兜底（2026-12-26 Hayden 删旧装新仍是
            // 图片的根因）；首帧显形后关掉省 CPU
            vp.sendFrameReadyEvents = true;
            // 源显式切 URL（默认 VideoClip），不靠 url
            // setter 自动切换，消除一处不确定因素
            vp.source = VideoSource.Url;
            vp.renderMode = VideoRenderMode.RenderTexture;
            vp.targetTexture = rt;
            vp.audioOutputMode = VideoAudioOutputMode.Direct;
            vp.controlledAudioTrackCount = 1;
            vp.EnableAudioTrack(0, true);
            vp.SetDirectAudioVolume(0, LaunchCgVolume());
            vp.url = Application.streamingAssetsPath
                + "/LaunchCg.mp4";
            vp.prepareCompleted += p =>
            {
                if (launchVideo != p) return;
                Debug.Log("BOOT_CG prepared "
                    + p.width + "x" + p.height
                    + " audioTracks=" + p.audioTrackCount);
                p.Play();
                Debug.Log("BOOT_CG play called isPlaying="
                    + p.isPlaying);
            };
            // 首帧真出来才显形：prepare 完成不等于画面
            // 已进 RT，提前显形会闪黑/停在图片看不出区别
            vp.frameReady += (p, frame) =>
            {
                if (launchVideo != p || launchRaw == null)
                    return;
                if (launchRaw.texture != rt)
                {
                    launchRaw.texture = rt;
                    launchRaw.color = Color.white;
                    p.sendFrameReadyEvents = false;
                    Debug.Log("BOOT_CG first frame "
                        + frame + " shown");
                }
            };
            vp.errorReceived += (p, msg) =>
            {
                launchVideoFailed = true;
                Debug.LogError("BOOT_CG error " + msg
                    + " url=" + p.url);
                if (launchRaw != null)
                    launchRaw.color =
                        new Color(1f, 1f, 1f, 0f);
            };
            Debug.Log("BOOT_CG prepare " + vp.url);
            vp.Prepare();
            return 1;
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_CG failed " + e);
            return 0;
        }
    }

    // 门内任意点击恢复播放：网页自动播放策略可能拦下
    // 带声视频首播，点击手势内再 Play 才放行；切后台
    // 回来同理。已在播只刷新音量设置。
    public static void ResumeLaunchVideo()
    {
        try
        {
            if (launchVideo == null) return;
            launchVideo.SetDirectAudioVolume(
                0, LaunchCgVolume());
            if (launchVideo.isPlaying) return;
            launchVideoFailed = false;
            if (launchVideo.isPrepared) launchVideo.Play();
            else launchVideo.Prepare();
            Debug.Log("BOOT_CG resume isPlaying="
                + launchVideo.isPlaying);
        }
        catch (Exception) { }
    }

    public static void StopLaunchVideo()
    {
        try
        {
            if (launchVideo != null)
            {
                launchVideo.Stop();
                UnityEngine.Object.Destroy(launchVideo);
                launchVideo = null;
            }
            if (launchHost != null)
            {
                UnityEngine.Object.Destroy(launchHost);
                launchHost = null;
            }
            if (launchVideoRt != null)
            {
                launchVideoRt.Release();
                UnityEngine.Object.Destroy(launchVideoRt);
                launchVideoRt = null;
            }
            launchRaw = null;
        }
        catch (Exception) { }
    }

    // 健康确认桥（H1）：Main 到首页空闲后调用，
    // 清 Boot 的未确认尝试计数。
    public static void MarkHotfixHealthy(int version)
    {
        Boot.MarkHealthy(version);
    }

    // WebGL jslib 桥：__Internal extern 同样只能在 AOT
    // 声明（热更解释代码里 P/Invoke 解析不了，网页版
    // 改走 HybridCLR 后原热更侧 10 个 extern 全部挪到
    // 这里）。jslib 实现在 Assets/Plugins/WebGL/，
    // 回调 SendMessage('GuandanMain',...) 不变。非
    // WebGL 平台保留同名空实现，热更侧 AotNative 反射
    // 注册三端一致、调用静默降级。
#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern int YiQiLaiGuanDanWsConnect(
        string url);
    [DllImport("__Internal")]
    private static extern void YiQiLaiGuanDanWsSend(
        string text);
    [DllImport("__Internal")]
    private static extern void YiQiLaiGuanDanWsClose();
    [DllImport("__Internal")]
    private static extern void YiQiLaiGuanDanOpenUrl(
        string url);
    [DllImport("__Internal")]
    private static extern void YiQiLaiGuanDanDownloadText(
        string filename, string text);
    [DllImport("__Internal")]
    private static extern void YiQiLaiGuanDanCopyText(
        string text);
    [DllImport("__Internal")]
    private static extern void YiQiLaiGuanDanReadClipboard();
    [DllImport("__Internal")]
    private static extern void YiQiLaiGuanDanResumeAudio();
    [DllImport("__Internal")]
    private static extern int YiQiLaiGuanDanIsHidden();
    [DllImport("__Internal")]
    private static extern int
        YiQiLaiGuanDanSyncPersistentData();
    [DllImport("__Internal")]
    private static extern void YiQiLaiGuanDanShowHtmlInput(
        string id, string title, string value,
        int maxLength, int isPassword);
#endif

    public static int WsConnect(string url)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { return YiQiLaiGuanDanWsConnect(url); }
        catch (Exception) { return 0; }
#else
        return 0;
#endif
    }

    public static void WsSend(string text)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { YiQiLaiGuanDanWsSend(text); }
        catch (Exception) { }
#endif
    }

    public static void WsClose()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { YiQiLaiGuanDanWsClose(); }
        catch (Exception) { }
#endif
    }

    public static void OpenUrl(string url)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { YiQiLaiGuanDanOpenUrl(url); }
        catch (Exception) { }
#endif
    }

    public static void DownloadText(string filename,
        string text)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { YiQiLaiGuanDanDownloadText(filename, text); }
        catch (Exception) { }
#endif
    }

    public static void CopyText(string text)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { YiQiLaiGuanDanCopyText(text); }
        catch (Exception) { }
#endif
    }

    public static void ReadClipboard()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { YiQiLaiGuanDanReadClipboard(); }
        catch (Exception) { }
#endif
    }

    public static void ResumeAudio()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { YiQiLaiGuanDanResumeAudio(); }
        catch (Exception) { }
#endif
    }

    // document.hidden（1=页面在后台），非 WebGL 恒 0
    public static int IsHidden()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { return YiQiLaiGuanDanIsHidden(); }
        catch (Exception) { return 0; }
#else
        return 0;
#endif
    }

    // WebGL 落盘同步 IndexedDB：1=已发起 syncfs，
    // 结果经 SendMessage('GuandanMain',
    // 'WebSyncPersistentDone', '1'/'0') 回调；0=发起
    // 失败。非 WebGL 无此概念，返回 0（调用方只在
    // WebGL 分支用）。
    // WebGL 原生 HTML 输入框（IME 中文组字走浏览器，
    // Unity 画布收不到组字）：结果经 SendMessage
    // ('GuandanMain','WebHtmlInputResult', id+"\n"+text)
    // 回调，取消 text 为 "\u0001"。非 WebGL 空实现，
    // 热更侧查桥存在才启用，旧壳降级普通输入框。
    public static void ShowHtmlInput(string id, string title,
        string value, int maxLength, int isPassword)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try
        {
            YiQiLaiGuanDanShowHtmlInput(id, title, value,
                maxLength, isPassword);
        }
        catch (Exception) { }
#endif
    }

    public static int SyncPersistentData()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try { return YiQiLaiGuanDanSyncPersistentData(); }
        catch (Exception) { return 0; }
#else
        return 0;
#endif
    }
}
