// 热更新（代码+资源层）：启动后空闲查服务器清单，下载
// 校验后原子落盘，下次冷启动生效。覆盖范围：
//   dll      —— HotUpdate.dll（HybridCLR，Boot 加载）
//   texture  —— Tex(name) 同名贴图（牌面/背景/头像等）
//   config   —— config.json 配置字典（公告条目等）
//   voicedata—— VoiceData.json 语音表整表替换
//
// 清单分平台（同目录平铺，老 iOS 包只认 manifest.json，
// 格式逐字不变）：iOS manifest.json / 安卓
// manifest-android.json / 网页 manifest-webgl.json；
// DLL payload 同理带平台后缀（HotUpdate.dll.bytes /
// HotUpdate-android.dll.bytes / HotUpdate-webgl.dll.bytes）。
// 下载落盘统一改名 HotUpdate.dll.bytes、本地清单统一
// 存 manifest.json，三端 Boot 共用同一套字符串解析。
// { "version": 23, "appVersion": "V1.9.1", "files": [
//   {"name":"HotUpdate","file":"HotUpdate.dll.bytes",
//    "kind":"dll","sha256":"<hex>","size":673280}, ... ] }
// 发布：tools/publish_hotfix.py 生成三份清单并上传服务器
// data/packages/hotfix/（走现有 /download 路由，不改后端）。
// 多源：IP 明文与 https 域名双源（照更新检测源序，域名
// 国内直连疑被拦、IP 直连兜底；网页 https 页面拉 http
// 属混合内容，只用域名+同源）。清单并行拉取 version
// 最高且 appVersion 对的一份，文件逐个按源序试下。
// 安全：逐文件 sha256 强校验、大小上限、文件名白名单、
// appVersion 不符不下、任何失败保留旧版/内置，绝不因
// 热更新起不来游戏。清单签名（H2）：version>=19 的
// 清单必须带 ECDSA P-256 签名（sig/keyId/platform
// 字段，发布工具私钥签、Boot 内置公钥验），下载前经
// AotNative.VerifyManifest 桥验签，Boot 加载本地
// 清单时再验一次；明文 http 源改不了清单任何字段，
// 投毒只能重放旧签名清单（版本不高于已生效版会被
// 忽略）。老包不验签照常拉旧格式（未知字段忽略），
// 签名字段在 files 之后不干扰老 Boot 字符串解析。
// 坏版隔离（H1）：Boot 隔离过的版本写
// failed-version.txt，本文件见同版不再下载，等更高
// 版本；到首页空闲经桥 MarkHotfixHealthy 确认健康，
// Boot 据此清未确认尝试计数。

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

public partial class Main
{
    // 三端全开（2026-12-21 Hayden 定安卓/网页也接热
    // 更新）：WebGL 走 HybridCLR 真 DLL 热更，落盘后
    // syncfs 同步 IndexedDB，刷新页面下次启动生效。
#if UNITY_EDITOR
    // Play Mode runs the local source. Do not mix it with remote hotfix assets.
    public static readonly bool HotfixEnabled = false;
#else
    public const bool HotfixEnabled = true;
#endif
    // 本 DLL 的热更版本号（每次发热更 +1，与清单 version
    // 一致；整包时 Boot.BuiltinHotfixVersion 同步改，
    // BuildGate 构建期断言两者相等，不等停构建）。
    // 日志里与清单版本分开记，防「清单 v4 但实际跑包内
    // v2」看不出来（21:36 日志就是这样误判的）。
    // V1.9.1 过渡：整包内置 v23、三端清单同批 v23
    // appVersion=V1.9.1；旧 V1.9 包 appVersion 不符
    // 拒收=冻结旧版热更靠整包升级，旧安卓误拉 iOS
    // 清单也因 appVersion 不符拒收不再中毒（详见
    // Boot.BuiltinHotfixVersion 注释）。
    public const int HotfixCodeVersion = 53;
    // 本平台清单文件名（服务器侧分平台，本地落盘统一
    // manifest.json）
#if UNITY_ANDROID
    private const string HotfixManifestFile =
        "manifest-android.json";
#elif UNITY_WEBGL
    private const string HotfixManifestFile =
        "manifest-webgl.json";
#else
    private const string HotfixManifestFile = "manifest.json";
#endif
    private const int HotfixMaxFileBytes = 8 * 1024 * 1024;
    // 清单与整批下载的实际字节上限:声明 size 只在下完
    // 后核对,下载过程不设防会被超大响应撑爆内存。
    // 清单 64 文件条目远小于 256KB;整批 DLL+语音表+
    // BGM+贴图远小于 32MB。
    private const int HotfixMaxManifestBytes = 256 * 1024;
    private const long HotfixMaxTotalBytes = 32L * 1024 * 1024;
    private const int HotfixMaxFiles = 64;
    // 首个必须带签名的清单版本（与 Boot 同值，签名
    // 纪元起点）：低于此版旧清单不验签兼容老缓存，
    // 达到此版无签名/验不过/平台不对一律不下。
    // 发布工具必须从此版起每份清单都签名，否则新
    // 客户端热更冻结在当前版（等带签名的更高版）。
    private const int HotfixSigRequiredFromVersion = 19;
    // 本平台标识（清单 platform 字段核对 + 规范串）
#if UNITY_ANDROID
    private const string HotfixPlatform = "android";
#elif UNITY_WEBGL
    private const string HotfixPlatform = "webgl";
#else
    private const string HotfixPlatform = "ios";
#endif

    // 热更源基址（源序即优先级，照更新检测：IP 仍在
    // 打包明文例外名单内时 IP 第一、域名兜底，远程换
    // 新 IP 后域名第一；地址走 ServerConfig 远程配置，
    // 换机自动跟随）。网页端 https 页面拉 http IP 是
    // 混合内容被浏览器拦：域名 https 第一，同源绝对
    // 路径兜底（服务器 /play/ 页面同源可达免 CORS，
    // Pages 页面该路径 404 自动落到域名源结果）。
    private static string[] HotfixBaseUrls()
    {
#if UNITY_WEBGL
        // 同源排第一: 服务器网页版同源清单秒回; 域名源
        // 国内常被拦/超时, 排后面只作兜底不拖判定
        return new[]
        {
            "/download/hotfix/",
            ServerConfig.HttpsDomainBase()
                + "/download/hotfix/",
        };
#else
        string ip = ServerConfig.HttpIpBase()
            + "/download/hotfix/";
        string dom = ServerConfig.HttpsDomainBase()
            + "/download/hotfix/";
        return ServerConfig.IpCleartextAllowed
            ? new[] { ip, dom }
            : new[] { dom, ip };
#endif
    }

    private static string hotfixDirCache;
    private static int hotfixAppliedVersion; // 本次启动生效版
    private static readonly Dictionary<string, Texture2D>
        hotfixTextures = new Dictionary<string, Texture2D>();
    private static Dictionary<string, object> hotfixConfig;
    // 本次启动经本地清单(appVersion对+验签过+版本不旧于
    // 代码版)+逐文件 size/sha256 校验通过的落盘文件名集。
    // HotfixFilePath 只放行集内文件:整包升级后旧清单
    // appVersion不符/版本旧于内置代码、Boot隔离删清单
    // 删DLL时,残留的 BGM.mp3/VoiceData.json 等资源
    // 不能再绕过清单直接被 Sound 读到生效。
    private static readonly HashSet<string>
        hotfixValidatedFiles = new HashSet<string>();

    private static string HotfixDir()
    {
        if (hotfixDirCache == null)
            hotfixDirCache = Path.Combine(
                Application.persistentDataPath, "hotfix");
        return hotfixDirCache;
    }

    // 已校验落盘热更文件路径（Sound 等外部用）。只认
    // HotfixLoadLocal 本次启动校验通过的文件:清单不符/
    // 签名无效/已被隔离删清单时残留文件一律不放行,
    // 回退内置资源。LoadLocal 在 Awake 先于 Sound 读取。
    public static string HotfixFilePath(string fileName)
    {
        if (!HotfixEnabled) return null;
        try
        {
            if (!HotfixSafeName(fileName)) return null;
            if (!hotfixValidatedFiles.Contains(fileName))
                return null;
            string p = Path.Combine(HotfixDir(), fileName);
            return File.Exists(p) ? p : null;
        }
        catch (Exception) { return null; }
    }

    // 清理失效热更资源残留:清单缺失/解析失败/appVersion
    // 不符/版本旧于代码版/签名无效时调用。删清单列出的
    // 资源文件+已知资源名,不动 manifest.json/DLL(Boot
    // 处置)与 failed-version/boot-state(隔离标记)。
    // 删不掉也不怕:HotfixFilePath 已按校验集门禁。
    private static void HotfixCleanupStaleResources(
        Dictionary<string, object> root)
    {
        try
        {
            string dir = HotfixDir();
            var names = new HashSet<string>
            {
                "BGM.mp3", "VoiceData.json", "config.json",
            };
            var files = root != null
                && root.TryGetValue("files", out var fv)
                ? fv as List<object> : null;
            if (files != null)
                foreach (var item in files)
                {
                    var f = item
                        as Dictionary<string, object>;
                    if (f == null) continue;
                    if (GuandanJson.GetString(f, "kind", "")
                        == "dll") continue;
                    string file = GuandanJson.GetString(
                        f, "file", "");
                    if (HotfixSafeName(file)) names.Add(file);
                }
            int removed = 0;
            foreach (string name in names)
            {
                if (name == "manifest.json"
                    || name == "HotUpdate.dll.bytes"
                    || name == "failed-version.txt"
                    || name == "boot-state.txt") continue;
                string path = Path.Combine(dir, name);
                if (File.Exists(path))
                {
                    File.Delete(path);
                    removed++;
                }
            }
            if (removed > 0)
                RunLog(LOG_UPDATE,
                    "热更新清理失效资源残留 " + removed + " 个");
        }
        catch (Exception) { }
    }

    private static bool HotfixSafeName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 80)
            return false;
        foreach (char c in name)
            if (!(char.IsLetterOrDigit(c) || c == '.' ||
                  c == '_' || c == '-'))
                return false;
        return !name.StartsWith(".") && !name.Contains("..");
    }

    // 清单规范串（签名对象）：与发布工具、Boot
    // ManifestSig.CanonicalFromText 三方逐字一致，
    // 改格式三处一起改并升第一行版本号。kind=dll
    // 的 file 规范化为 HotUpdate.dll.bytes（服务器
    // 名带平台后缀、本地落盘名统一，规范化后两边
    // 规范串相同）。字段不全/不合规返回 null。
    private static string HotfixCanonical(
        Dictionary<string, object> root, int version,
        string platform)
    {
        try
        {
            var files = root.TryGetValue("files", out var fv)
                ? fv as List<object> : null;
            if (files == null || files.Count == 0
                || files.Count > HotfixMaxFiles)
                return null;
            var sb = new System.Text.StringBuilder();
            sb.Append("guandan-hotfix-manifest-v1");
            sb.Append("\nversion=").Append(version);
            sb.Append("\nappVersion=").Append(AppVersion);
            sb.Append("\nplatform=").Append(platform);
            foreach (var item in files)
            {
                var f = item as Dictionary<string, object>;
                if (f == null) return null;
                string name = GuandanJson.GetString(f,
                    "name", "");
                string file = GuandanJson.GetString(f,
                    "file", "");
                string kind = GuandanJson.GetString(f,
                    "kind", "");
                string sha = GuandanJson.GetString(f,
                    "sha256", "").ToLowerInvariant();
                int size = GuandanJson.GetInt(f, "size", 0);
                if (!HotfixSafeName(name)
                    || !HotfixSafeName(file)
                    || (kind != "texture" && kind != "config"
                        && kind != "voicedata"
                        && kind != "dll")
                    || sha.Length != 64 || size <= 0)
                    return null;
                if (kind == "dll")
                    file = "HotUpdate.dll.bytes";
                sb.Append("\nfile=").Append(name)
                    .Append('|').Append(file)
                    .Append('|').Append(kind)
                    .Append('|').Append(sha)
                    .Append('|').Append(size);
            }
            return sb.ToString();
        }
        catch (Exception) { return null; }
    }

    // 清单验签判定：1=可接受 0=拒绝 -1=验签桥不可用
    // （老壳 Boot 无 VerifyManifest：新 DLL 跑在老整包
    // 上）。规则：platform 字段有则必须对本机；
    // version>=19 必须有 platform+sig，桥可用必须验
    // 过；桥不可用（老壳）放行只记日志——v19 实测
    // 桥不可用拒绝会把已升入签名纪元的设备热更锁
    // 死（拉不到任何清单、只能重装/整包），可用性
    // 优先于老壳防投毒，整包带新壳后自动恢复强验；
    // <19 旧清单无签名放行兼容，带签名则必须验过
    // （桥不可用时带签名的旧版同样放行）。
    private static int HotfixVerifyManifest(
        Dictionary<string, object> root, int version)
    {
        string platform = GuandanJson.GetString(root,
            "platform", null);
        if (platform != null && platform != HotfixPlatform)
            return 0;
        string sig = GuandanJson.GetString(root, "sig", null);
        string keyId = GuandanJson.GetString(root,
            "keyId", null);
        if (version >= HotfixSigRequiredFromVersion)
        {
            if (platform != HotfixPlatform
                || string.IsNullOrEmpty(sig))
                return 0;
            string canonical = HotfixCanonical(
                root, version, platform);
            if (canonical == null) return 0;
            int r = AotNative.VerifyManifest(
                canonical, sig, keyId);
            if (r == -1)
            {
                RunLog(LOG_UPDATE,
                    "热更新清单验签桥不可用(老壳)，放行 v"
                    + version);
                return 1;
            }
            return r;
        }
        if (!string.IsNullOrEmpty(sig))
        {
            string canonical = HotfixCanonical(root,
                version, platform ?? HotfixPlatform);
            if (canonical == null) return 0;
            int r = AotNative.VerifyManifest(
                canonical, sig, keyId);
            return r == -1 ? 1 : r;
        }
        return 1;
    }

    // Boot 隔离过的坏版本（failed-version.txt 首个
    // 数字），无标记返回 0。同版不再下载。
    private static int HotfixFailedVersion()
    {
        try
        {
            string p = Path.Combine(HotfixDir(),
                "failed-version.txt");
            if (!File.Exists(p)) return 0;
            string text = File.ReadAllText(p).Trim();
            int sp = text.IndexOf(' ');
            if (sp > 0) text = text.Substring(0, sp);
            int v;
            return int.TryParse(text, out v) ? v : 0;
        }
        catch (Exception) { return 0; }
    }

    // Awake 里 BuildHome 前调用：加载已落盘的热更资源。
    // 贴图逐张解码（热更文件通常个位数），config 解析一次。
    // 任何异常都吞掉回退内置资源，不挡启动。
    private void HotfixLoadLocal()
    {
        if (!HotfixEnabled) return;
        // 降级防护下限：已加载代码版就是生效版下限。本地
        // 清单解析失败/appVersion 不符/异常时 applied 绝不
        // 停在 0，否则远端一份旧清单会被当新版下载、重启
        // 后 Boot 加载旧 DLL 降级。先垫下限，各早退路径
        // 都安全；远端判定另再与代码版取 max 兜底。
        hotfixAppliedVersion = Math.Max(hotfixAppliedVersion,
            HotfixCodeVersion);
        hotfixValidatedFiles.Clear();
        try
        {
            string dir = HotfixDir();
            string manifestPath = Path.Combine(dir,
                "manifest.json");
            if (!File.Exists(manifestPath))
            {
                // 无清单:首次安装,或 Boot 隔离/验签失败删了
                // 清单+DLL。残留资源(BGM/语音表等)无清单
                // 背书一律清理不生效,回退内置。
                HotfixCleanupStaleResources(null);
                hotfixAppliedVersion = HotfixCodeVersion;
                RunLog(LOG_UPDATE, "热更代码 v"
                    + HotfixCodeVersion + " 无本地清单");
                return;
            }
            var root = GuandanJson.Parse(
                File.ReadAllText(manifestPath))
                as Dictionary<string, object>;
            if (root == null)
            {
                HotfixCleanupStaleResources(null);
                return;
            }
            if (GuandanJson.GetString(root, "appVersion", "")
                != AppVersion)
            {
                // 整包升级跨版本:旧清单资源与新包不配套,
                // 清理残留防 Sound 绕过清单继续读旧资源
                RunLog(LOG_UPDATE,
                    "热更新本地清单版本不符，清理旧资源");
                HotfixCleanupStaleResources(root);
                return;
            }
            int localVersion = GuandanJson.GetInt(root,
                "version", 0);
            if (localVersion < HotfixCodeVersion)
            {
                // 清单旧于已加载代码(整包内置更新):旧资源
                // 不能覆盖新包内置资源,清理残留。等于代码
                // 版是同批资源照常应用;高于代码版是回滚
                // 清单/新资源,靠验签+逐文件哈希把关。
                RunLog(LOG_UPDATE, "热更新本地清单 v"
                    + localVersion + " 旧于代码 v"
                    + HotfixCodeVersion + "，清理旧资源");
                HotfixCleanupStaleResources(root);
                hotfixAppliedVersion = HotfixCodeVersion;
                return;
            }
            // 本地清单验签（H2）：Boot 已验 DLL，这里
            // 挡资源层（贴图/config/语音表）被本地篡改
            // 或投毒缓存应用。验不过整份本地热更忽略、
            // 回退内置资源并清理资源残留;manifest/DLL
            // 不动（Boot 下次启动对 DLL 另有处置）。
            if (HotfixVerifyManifest(root, localVersion)
                != 1)
            {
                RunLog(LOG_UPDATE,
                    "热更新本地清单签名无效，忽略本地热更 v"
                    + localVersion);
                HotfixCleanupStaleResources(root);
                hotfixAppliedVersion = HotfixCodeVersion;
                return;
            }
            hotfixAppliedVersion = Math.Max(
                HotfixCodeVersion, localVersion);
            var files = root.TryGetValue("files", out var fv)
                ? fv as List<object> : null;
            if (files == null) return;
            int loaded = 0;
            foreach (var item in files)
            {
                var f = item as Dictionary<string, object>;
                if (f == null) continue;
                string name = GuandanJson.GetString(f,
                    "name", "");
                string file = GuandanJson.GetString(f,
                    "file", "");
                string kind = GuandanJson.GetString(f,
                    "kind", "");
                if (!HotfixSafeName(name) ||
                    !HotfixSafeName(file) ||
                    (kind != "texture" && kind != "config"
                     && kind != "voicedata"
                     && kind != "dll")) continue;
                string path = Path.Combine(dir, file);
                if (!File.Exists(path)) continue;
                // 逐文件 size+sha256 强校验（与下载时同
                // 口径）:本地文件被篡改/半截落盘/新旧混
                // 套时单文件跳过并删除,不应用不放行。
                // DLL 由 Boot 另验,这里只登记不读内容。
                if (kind != "dll")
                {
                    string sha = GuandanJson.GetString(f,
                        "sha256", "").ToLowerInvariant();
                    int size = GuandanJson.GetInt(f,
                        "size", 0);
                    byte[] bytes = null;
                    try { bytes = File.ReadAllBytes(path); }
                    catch (Exception) { }
                    if (bytes == null || size <= 0
                        || size > HotfixMaxFileBytes
                        || bytes.Length != size
                        || sha.Length != 64
                        || HotfixSha256(bytes) != sha)
                    {
                        RunLog(LOG_UPDATE,
                            "热更新本地文件校验失败跳过 "
                            + file);
                        try { File.Delete(path); }
                        catch (Exception) { }
                        continue;
                    }
                    hotfixValidatedFiles.Add(file);
                    if (kind == "texture"
                        && !file.EndsWith(".mp3",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        var tex = new Texture2D(2, 2,
                            TextureFormat.RGBA32, false);
                        if (tex.LoadImage(bytes))
                        {
                            tex.name = name;
                            hotfixTextures[name] = tex;
                            loaded++;
                        }
                        else Destroy(tex);
                    }
                    else if (kind == "config")
                    {
                        hotfixConfig = GuandanJson.Parse(
                            System.Text.Encoding.UTF8
                                .GetString(bytes))
                            as Dictionary<string, object>;
                        if (hotfixConfig != null) loaded++;
                    }
                    else loaded++; // voicedata/BGM:Sound 按校验集读取
                }
                else loaded++; // Boot 启动时已加载（或回退内置）
            }
            RunLog(LOG_UPDATE, "热更代码 v"
                + HotfixCodeVersion + " 本地清单 v"
                + hotfixAppliedVersion + " 文件=" + loaded);
        }
        catch (Exception e)
        {
            RunLog(LOG_UPDATE, "热更新本地加载失败回退内置 "
                + e.GetType().Name);
            hotfixTextures.Clear();
            hotfixConfig = null;
            hotfixValidatedFiles.Clear();
            // 异常回退内置资源，但生效版下限不降（见上）
            hotfixAppliedVersion = Math.Max(
                hotfixAppliedVersion, HotfixCodeVersion);
        }
    }

    // 配置读取：热更 config.json 覆盖，缺失用默认值
    private static string HotfixConfigString(string key,
        string fallback)
    {
        if (hotfixConfig == null) return fallback;
        string v = GuandanJson.GetString(hotfixConfig, key,
            null);
        return string.IsNullOrEmpty(v) ? fallback : v;
    }

    private static string[] HotfixConfigStrings(string key)
    {
        if (hotfixConfig == null ||
            !hotfixConfig.TryGetValue(key, out var v))
            return null;
        var list = v as List<object>;
        if (list == null || list.Count == 0) return null;
        var arr = new string[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            arr[i] = list[i] as string;
            if (string.IsNullOrEmpty(arr[i])) return null;
        }
        return arr;
    }

    // 热更检查触发（Hayden 2026-12-21 追加：冷启动之外，
    // 切回前台和设置页手动检查也要查）。kind: 0 冷启动
    // 1 切回前台 2 手动 3 CG 启动门（V1.9.3：启动立即
    // 查、发现新版等用户点「立即下载」、进度/完成回调
    // CG 界面，见 Main.Extras.cs 状态机）。防重入：查/
    // 下载中不重复开；节流：非手动非门两次触发至少
    // 间隔 5 分钟（冷启动刚查过切后台再回来不重复刷
    // 清单），手动与门绕过节流。CG 门期间冷启动/切前
    // 台触发一律让位给门（门即冷启动检查，不双开）。
    private bool hotfixCheckRunning;
    private int hotfixRunningKind = -1; // 在跑的触发类型
    private bool hotfixManualPending; // 手动检查排队等让位
    // CG 门清单拉不到的自动重试计数（v48）：域名源国内
    // 常被拦、IP 源偶发抖动，一轮两源全灭就报检查失败
    // 太脆。自动重试 2 轮（间隔 1.5 秒，期间保持检查
    // 中界面），仍失败才显示检查失败+重试。只限清单拉
    // 不到：下载/落盘失败不自动重试，防发现新版循环弹
    // 下载。手动点重试与 StartGateCheck 重置计数。
    private int gateAutoRetryCount;
    private float hotfixLastCheckAt = -9999f;
    private int hotfixDownloadedVersion; // 已下待重启版
    private const float HotfixRecheckInterval = 300f;

    private bool hotfixHealthyScheduled;

    // 健康确认提前打:原口径等进首页空闲(kind0 还要等
    // 回首页最长 10 分钟/CG 门等点开始),用户连着两次
    // 启动后快速杀进程或停在对局没回首页,Boot 尝试
    // 计数到 2 就把好版本误隔离。首次触发检查即证明
    // 本版代码已跑到 Start/启动门,3 秒后无条件确认
    // (崩溃循环版活不到这里);首页空闲的原确认保留。
    private System.Collections.IEnumerator
        HotfixHealthySoon()
    {
        yield return new WaitForSeconds(3f);
        AotNative.MarkHotfixHealthy(hotfixAppliedVersion);
        RunLog(LOG_UPDATE, "热更新健康确认 v"
            + hotfixAppliedVersion);
    }

    private void HotfixCheckTrigger(int kind)
    {
        if (!HotfixEnabled) return;
        if (!hotfixHealthyScheduled)
        {
            hotfixHealthyScheduled = true;
            StartCoroutine(HotfixHealthySoon());
        }
        // CG 启动门未进首页前，冷启动(Start 里 kind 0)与
        // 切回前台(kind 1)不另开检查：门已在查/等下载/
        // 下载中，另开会双拉清单甚至双下载同版
        if ((kind == 0 || kind == 1)
            && gateStarted && !launchDone)
            return;
        if (hotfixCheckRunning)
        {
            // 手动检查不被非手动轮次的防重入挡死：排队，
            // 非手动轮次在等首页/拉清单前主动让位（见
            // HotfixCheckRemoteInner），手动轮次随后立即开
            if (kind == 2 && hotfixRunningKind != 2)
                hotfixManualPending = true;
            return;
        }
        float now = Time.realtimeSinceStartup;
        if (kind != 2 && kind != 3
            && now - hotfixLastCheckAt < HotfixRecheckInterval)
            return;
        hotfixLastCheckAt = now;
        hotfixCheckRunning = true;
        hotfixRunningKind = kind;
        StartCoroutine(HotfixCheckRemote(kind));
    }

    private IEnumerator HotfixCheckRemote(int kind)
    {
        try { yield return HotfixCheckRemoteInner(kind); }
        finally
        {
            hotfixCheckRunning = false;
            hotfixRunningKind = -1;
            if (hotfixManualPending)
            {
                hotfixManualPending = false;
                HotfixCheckTrigger(2);
            }
        }
    }

    // CG 门自动重试延时触发：等 1.5 秒且本轮检查的
    // hotfixCheckRunning 已清（HotfixCheckRemote 的
    // finally）再开下一轮 kind 3；已进首页/门已不在
    // 检查态（用户点了开始/退出、或别的路径已放行）
    // 就不再重试。等待上限 5 秒防 running 异常常驻
    // 时协程永挂（到时直接触发，防重入会挡掉也无
    // 害，界面仍在检查中可等手动路径兜底）。
    private IEnumerator GateAutoRetryLater()
    {
        yield return new WaitForSeconds(1.5f);
        float deadline = Time.realtimeSinceStartup + 5f;
        while (hotfixCheckRunning
            && Time.realtimeSinceStartup < deadline)
            yield return null;
        if (launchDone || gateState != 0) yield break;
        HotfixCheckTrigger(3);
    }

    // 「已是最新」胶囊：V1.9.3 起首页胶囊去掉（Hayden
    // 定版 CG 启动门后冷启动在门内查、切前台静默查，
    // 都不再弹胶囊/进度条，只记日志）；只有设置页手
    // 动检查(kind 2)保留原胶囊提示。CG 门(kind 3)的
    // 结果走 GateOnReady 等回调，不经胶囊。
    private void ShowLatestCapsule(int triggerKind,
        string text)
    {
        if (triggerKind != 2 || updateShow || updatePending)
            return;
        HotfixBarFinish(1f, text, false);
    }

    // 下载进度分发：CG 门回调门内金色进度条，手动检
    // 查走首页胶囊，冷启动/切前台静默下载不显示
    private void HotfixProgress(int triggerKind, float frac)
    {
        if (triggerKind == 3)
            GateOnProgress(frac);
        else if (triggerKind == 2)
            HotfixBarSet(frac, "热更新下载中 "
                + Mathf.RoundToInt(
                    Mathf.Clamp01(frac) * 100f) + "%");
    }

    // 下载/落盘失败分发：CG 门显示检查失败+重试（强制
    // 更新不放行开始），手动检查胶囊提示，自动检
    // 查只记日志（调用方已记）
    private void HotfixDownloadFailed(int triggerKind,
        float frac)
    {
        if (triggerKind == 3)
            GateOnFailed();
        else if (triggerKind == 2)
            HotfixBarFinish(frac,
                "热更新下载失败，下次启动重试");
    }

    // 冷启动延迟到首页空闲再查，不抢启动/发牌帧；切回
    // 前台等回首页再查（对局中不下载抢帧）；手动与 CG
    // 启动门立即查（门不等首页，查完才放行开始游戏）。
    // 下载完提示重启生效，不中途换资源。清单选择/验
    // 签/下载落盘四种触发共用本函数同一套逻辑，门只
    // 在发现新版处等用户点下载、结果回调门界面。
    private IEnumerator HotfixCheckRemoteInner(int triggerKind)
    {
        if (!HotfixEnabled) yield break;
        if (triggerKind == 0)
            yield return new WaitForSeconds(6f);
        if (triggerKind != 2 && triggerKind != 3)
        {
            // 等回首页有上限：对局久留不无限占防重入挡
            // 手动检查。手动排队立即让位；等满 10 分钟
            // 放弃本轮并清节流，下次切前台/手动再查。
            float waitDeadline =
                Time.realtimeSinceStartup + 600f;
            while (state != "home" || overlay != "")
            {
                if (hotfixManualPending) yield break;
                if (Time.realtimeSinceStartup >= waitDeadline)
                {
                    hotfixLastCheckAt = -9999f;
                    RunLog(LOG_UPDATE,
                        "热更新等待回首页超时，放弃本轮");
                    yield break;
                }
                yield return new WaitForSeconds(0.5f);
            }
            // 已回首页但手动已排队：让位给手动轮次，
            // 不抢先拉清单/弹提示造成双提示
            if (hotfixManualPending) yield break;
        }

        // 健康确认（H1）：冷启动已到首页空闲，证明本版
        // 代码真能跑，经桥清 Boot 未确认尝试计数。CG 门
        // 的健康确认在点开始游戏进首页时打（UpdateExtras
        // 放行处），不在门内提前打。传生效版（清单版，
        // 含回滚清单指向旧代码时生效版=清单版，与 Boot
        // attemptVersion 对齐）。
        if (triggerKind == 0)
            AotNative.MarkHotfixHealthy(
                hotfixAppliedVersion);

        // 多源并行拉清单：取 version 最高且 appVersion
        // 对、平台对、签名有效的一份（H2）；同版本
        // 优先可信源（https/同源），再取源序靠前。
        // 未签名旧清单（<19）若只来自明文 http 且
        // https 源已给出有效清单，不许 http 靠更高
        // 版本号出价（中间人投毒）；https 拉不到时
        // http 未签名仍放行（域名被拦兜底，风险同
        // 今天）。带有效签名的清单任何源都可信。
        // 每源 6 秒硬超时，全部回来或超时后判定。
        string[] bases = HotfixBaseUrls();
        var manifestReqs = new List<UnityWebRequest>();
        foreach (string b in bases)
        {
            var req = UnityWebRequest.Get(b
                + HotfixManifestFile + "?t="
                + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            req.timeout = 6;
            req.SendWebRequest();
            manifestReqs.Add(req);
        }
        float manifestDeadline =
            Time.realtimeSinceStartup + 7f;
        float firstValidAt = -1f;
        int currentVersion = Math.Max(HotfixCodeVersion,
            Math.Max(hotfixAppliedVersion,
                hotfixDownloadedVersion));
        // 每源只在完成那帧解析+验签一次并缓存结论:
        // 原实现竞速等待期每帧对已完成源重复 Parse+
        // ECDSA 验签,慢源等满 2.5 秒就是上百次无谓
        // 重算占帧。
        var manifestEvaluated =
            new bool[manifestReqs.Count];
        var manifestValid = new bool[manifestReqs.Count];
        var manifestNewer = new bool[manifestReqs.Count];
        while (Time.realtimeSinceStartup < manifestDeadline)
        {
            bool allDone = true;
            bool newerValid = false;
            for (int i = 0; i < manifestReqs.Count; i++)
            {
                var req = manifestReqs[i];
                if (!req.isDone)
                {
                    allDone = false;
                    // 清单实际大小上限:超限立即掐断,
                    // 不等它下完撑内存
                    if (req.downloadedBytes
                        > (ulong)HotfixMaxManifestBytes)
                        req.Abort();
                    continue;
                }
                if (!manifestEvaluated[i])
                {
                    manifestEvaluated[i] = true;
                    if (req.result
                            == UnityWebRequest.Result.Success
                        && req.downloadedBytes
                            <= (ulong)HotfixMaxManifestBytes)
                    {
                        var parsed = GuandanJson.Parse(
                            req.downloadHandler.text)
                            as Dictionary<string, object>;
                        if (parsed != null
                            && GuandanJson.GetString(parsed,
                                "appVersion", "")
                                == AppVersion
                            && HotfixVerifyManifest(parsed,
                                GuandanJson.GetInt(parsed,
                                    "version", 0)) == 1)
                        {
                            manifestValid[i] = true;
                            // 只有先到的是新版才竞速判定；
                            // 先到旧版不等慢源会漏掉另一源
                            // 的新版（v37 没更新上嫌疑），
                            // 给慢源最多 2.5 秒宽限。
                            manifestNewer[i] =
                                GuandanJson.GetInt(parsed,
                                    "version", 0)
                                > currentVersion;
                        }
                    }
                }
                if (manifestValid[i])
                {
                    if (firstValidAt < 0f)
                        firstValidAt =
                            Time.realtimeSinceStartup;
                    if (manifestNewer[i]) newerValid = true;
                }
            }
            if (allDone || newerValid) break;
            if (firstValidAt >= 0f
                && Time.realtimeSinceStartup - firstValidAt
                    >= 2.5f)
                break;
            yield return null;
        }
        // 竞速提前判定后掐掉未回的慢源, 不留悬挂请求
        foreach (var req in manifestReqs)
            if (!req.isDone) req.Abort();
        string manifestText = null;
        Dictionary<string, object> root = null;
        int version = 0;
        bool rootTrusted = false; // https/同源或带有效签名
        bool rootSigned = false;
        // 最佳可信候选（明文未签名出价时回落到它）
        Dictionary<string, object> trustedRoot = null;
        string trustedText = null;
        int trustedVersion = 0;
        // 有源给出了不高于当前版的清单（同版/已是最新
        // 被验签等原因挡下）：不弹检查失败提示
        bool sawCurrentOrOlder = false;
        for (int i = 0; i < manifestReqs.Count; i++)
        {
            var req = manifestReqs[i];
            if (req.result == UnityWebRequest.Result.Success
                && req.downloadedBytes
                    <= (ulong)HotfixMaxManifestBytes)
            {
                string text = req.downloadHandler.text;
                var parsed = GuandanJson.Parse(text)
                    as Dictionary<string, object>;
                if (parsed != null
                    && GuandanJson.GetString(parsed,
                        "appVersion", "") == AppVersion)
                {
                    int v = GuandanJson.GetInt(parsed,
                        "version", 0);
                    int verify = HotfixVerifyManifest(
                        parsed, v);
                    if (verify != 1)
                    {
                        if (v <= Math.Max(HotfixCodeVersion,
                                Math.Max(hotfixAppliedVersion,
                                    hotfixDownloadedVersion)))
                            sawCurrentOrOlder = true;
                        RunLog(LOG_UPDATE,
                            "热更新清单签名/平台无效源" + i
                            + " v" + v
                            + (verify == -1
                                ? " 验签桥不可用(老壳)"
                                : ""));
                    }
                    else
                    {
                        bool signed = !string.IsNullOrEmpty(
                            GuandanJson.GetString(parsed,
                                "sig", null));
                        bool trusted = signed
                            || bases[i].StartsWith("https:")
                            || bases[i].StartsWith("/");
                        if (trusted && (trustedRoot == null
                                || v > trustedVersion))
                        {
                            trustedRoot = parsed;
                            trustedText = text;
                            trustedVersion = v;
                        }
                        bool better = root == null
                            || v > version
                            || (v == version && trusted
                                && !rootTrusted);
                        if (better)
                        {
                            root = parsed;
                            version = v;
                            manifestText = text;
                            rootTrusted = trusted;
                            rootSigned = signed;
                        }
                    }
                }
                else
                    RunLog(LOG_UPDATE,
                        "热更新清单无效源" + i
                        + " appVersion 不符或解析失败");
            }
            else
                RunLog(LOG_UPDATE, "热更新清单获取失败源" + i
                    + " " + req.error);
            req.Dispose();
        }
        // 未签名 http 出价防护：https/同源已给出有效
        // 清单时，明文源更高的未签名版本不接受
        // （中间人可任意编版本号+哈希）。带签名清单
        // 不受此限（签名即权威）。此情形按已是最新
        // 处理只记日志，不弹失败提示吓用户。
        if (root != null && !rootSigned && !rootTrusted
            && trustedRoot != null)
        {
            RunLog(LOG_UPDATE,
                "热更新忽略明文源未签名高版本 v" + version
                + "，改用可信源 v" + trustedVersion);
            root = trustedRoot;
            manifestText = trustedText;
            version = trustedVersion;
        }
        if (root == null)
        {
            // 清单拉不到：CG 门先自动重试、仍失败显示
            // 检查失败+重试（强制更新不放行）；手动检查明确
            // 提示一次；冷启动/切前台自动检查只记日志
            // 不打扰。整包更新弹窗已待弹/在屏时手动也
            // 不再叠提示，双提示同屏只留整包弹窗。
            if (sawCurrentOrOlder)
            {
                // 同版/已是最新只是被挡下，不算检查失败
                if (triggerKind == 3) GateOnReady();
                else ShowLatestCapsule(triggerKind,
                    "当前已是最新版本");
            }
            else if (triggerKind == 3
                && gateAutoRetryCount < 2)
            {
                // CG 门清单拉不到先自动重试 2 轮：界面保
                // 持「正在检查更新…」（gateState 仍 0），
                // 不闪失败弹窗。延时协程等本轮 running
                // 清掉后再触发，防防重入挡掉重试轮次。
                gateAutoRetryCount++;
                RunLog(LOG_UPDATE, "CG启动门清单拉不到，自动重试 "
                    + gateAutoRetryCount + "/2");
                StartCoroutine(GateAutoRetryLater());
            }
            else if (triggerKind == 3)
                GateOnFailed();
            else if (triggerKind == 2 && !updateShow
                && !updatePending)
                ShowToast("热更新检查失败，请检查网络");
            yield break;
        }
        // 绝不接受低于当前运行代码版的清单（降级防护，
        // 与 HotfixLoadLocal 下限双保险）
        if (version <= Math.Max(HotfixCodeVersion,
                Math.Max(hotfixAppliedVersion,
                    hotfixDownloadedVersion)))
        {
            RunLog(LOG_UPDATE, "热更新已是最新 v"
                + hotfixAppliedVersion
                + (hotfixDownloadedVersion
                    > hotfixAppliedVersion
                    ? " 已下待重启 v"
                        + hotfixDownloadedVersion : ""));
            // 已是最新（含已下载待重启版）：CG 门直接
            // 放行开始游戏，不再提示下载；手动检查文字
            // 胶囊提示（不要进度条，停留 3 秒收起，已下
            // 待重启时提醒重启）；自动检查静默只记日志。
            if (triggerKind == 3)
                GateOnReady();
            else
                ShowLatestCapsule(triggerKind,
                    hotfixDownloadedVersion
                        > hotfixAppliedVersion
                        ? "热更新已下载，重启游戏生效"
                        : "当前已是最新版本");
            yield break;
        }
        // 坏版隔离标记（H1）：Boot 隔离过的版本不再
        // 下载（下了也会被 Boot 拒载，纯循环），等
        // 更高版本发布。手动检查给一句明确提示。
        if (version == HotfixFailedVersion())
        {
            RunLog(LOG_UPDATE, "热更新 v" + version
                + " 已被隔离，等待更高版本");
            // 坏版隔离版不提示下载：CG 门按无新版放行
            if (triggerKind == 3)
                GateOnReady();
            else if (triggerKind == 2)
                ShowToast("该热更新版本已被隔离，等待新版本");
            yield break;
        }
        var files = root.TryGetValue("files", out var fv)
            ? fv as List<object> : null;
        if (files == null || files.Count == 0 ||
            files.Count > HotfixMaxFiles)
        {
            RunLog(LOG_UPDATE, "热更新清单文件表无效 v"
                + version);
            if (triggerKind == 3) GateOnFailed();
            yield break;
        }

        string dir = HotfixDir();
        string tmpDir = Path.Combine(dir, "tmp");
        try
        {
            // 上轮崩溃/断电残留的 tmp 先清,防旧文件混入本批
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, true);
            Directory.CreateDirectory(tmpDir);
        }
        catch (Exception)
        {
            if (triggerKind == 3) GateOnFailed();
            yield break;
        }

        // 进度条：按全部文件总字节算百分比
        long totalBytes = 0;
        foreach (var item in files)
        {
            var f0 = item as Dictionary<string, object>;
            if (f0 != null)
                totalBytes += GuandanJson.GetInt(f0, "size", 0);
        }
        if (totalBytes <= 0
            || totalBytes > HotfixMaxTotalBytes)
        {
            RunLog(LOG_UPDATE, "热更新清单总大小异常 "
                + totalBytes);
            try { Directory.Delete(tmpDir, true); }
            catch (Exception) { }
            HotfixDownloadFailed(triggerKind, 0f);
            yield break;
        }
        long doneBytes = 0;
        if (triggerKind == 3)
        {
            // CG 门：先弹「发现新资源/约 X MB/立即下载」
            // 等用户手动点，全程不显示开始游戏；点下后
            // 才进入下载（校验/落盘与其它触发完全一致）
            gateDownloadApproved = false;
            GateOnFound(totalBytes);
            while (!gateDownloadApproved)
                yield return null;
            GateOnProgress(0f);
        }
        else if (triggerKind == 2)
            HotfixBarShow(0f, "热更新下载中 0%");
        // 冷启动/切前台：静默下载，只记日志不弹胶囊

        // 全部下载校验成功才落盘，任一失败整批放弃保旧版。
        // staged 存落盘名：kind=dll 统一改名
        // HotUpdate.dll.bytes（服务器文件名带平台后缀，
        // Boot 只认统一名），其余文件同名落盘。落盘名
        // 重复（清单畸形/两条 dll）整批放弃，防覆盖串台。
        var staged = new List<string>();
        string dllServerFile = null; // 清单里 dll 的服务器名
        bool ok = true;
        foreach (var item in files)
        {
            var f = item as Dictionary<string, object>;
            if (f == null) { ok = false; break; }
            string name = GuandanJson.GetString(f, "name", "");
            string file = GuandanJson.GetString(f, "file", "");
            string kind = GuandanJson.GetString(f, "kind", "");
            string sha = GuandanJson.GetString(f,
                "sha256", "").ToLowerInvariant();
            int size = GuandanJson.GetInt(f, "size", 0);
            if (!HotfixSafeName(name) ||
                !HotfixSafeName(file) ||
                (kind != "texture" && kind != "config" &&
                 kind != "voicedata" && kind != "dll") ||
                sha.Length != 64 || size <= 0 ||
                size > HotfixMaxFileBytes)
            { ok = false; break; }
            string localFile = kind == "dll"
                ? "HotUpdate.dll.bytes" : file;
            if (staged.Contains(localFile))
            { ok = false; break; }
            if (kind == "dll") dllServerFile = file;

            // 逐源试下：哪个源给的文件 sha256 对上用哪个
            // （清单已定版，哈希兜底），全不对整批放弃。
            // URL 带 ?v=清单版防浏览器/CDN 缓存旧文件
            // （DLL 服务器名每版相同，不带串会下到旧版
            // 校验失败）。
            byte[] data = null;
            foreach (string b in bases)
            {
                byte[] got = null;
                using (var req = UnityWebRequest.Get(
                    b + file + "?v=" + version))
                {
                    req.timeout = 60;
                    var op = req.SendWebRequest();
                    while (!op.isDone)
                    {
                        // 实际大小上限:响应超过清单声明
                        // size 立即掐断,不等下完再核对
                        // (声明上限只挡清单本身,挡不住
                        // 服务器/中间人发超大响应撑内存)
                        if (req.downloadedBytes
                            > (ulong)size)
                        {
                            req.Abort();
                            break;
                        }
                        if (totalBytes > 0)
                        {
                            float frac = (doneBytes
                                + (long)req.downloadedBytes)
                                / (float)totalBytes;
                            HotfixProgress(triggerKind, frac);
                        }
                        yield return null;
                    }
                    if (req.result ==
                        UnityWebRequest.Result.Success)
                        got = req.downloadHandler.data;
                }
                if (got != null && got.Length == size
                    && HotfixSha256(got) == sha)
                {
                    data = got;
                    break;
                }
                RunLog(LOG_UPDATE, "热更新文件源失败 "
                    + file + " " + b);
            }
            doneBytes += size;
            if (totalBytes > 0)
                HotfixProgress(triggerKind,
                    doneBytes / (float)totalBytes);
            if (data == null)
            {
                RunLog(LOG_UPDATE, "热更新文件校验失败 "
                    + file);
                ok = false;
                break;
            }
            try
            {
                File.WriteAllBytes(
                    Path.Combine(tmpDir, localFile), data);
                staged.Add(localFile);
            }
            catch (Exception) { ok = false; break; }
        }
        if (!ok)
        {
            try { Directory.Delete(tmpDir, true); }
            catch (Exception) { }
            HotfixDownloadFailed(triggerKind, totalBytes > 0
                ? doneBytes / (float)totalBytes : 0f);
            yield break;
        }

        // 落盘非原子防护:逐个删旧移新中途失败/断电会
        // 留下新旧混套。进程内失败靠备份回滚整套旧版;
        // 断电/崩溃无法回滚时靠 Boot DLL sha 与
        // HotfixLoadLocal 逐文件 sha 门禁兜底(混套文件
        // 对不上旧清单哈希会被跳过/拒载,下轮重新下载
        // 自愈),清单仍最后落盘不指向半套新文件。
        string backupDir = Path.Combine(tmpDir, "backup");
        var movedFiles = new List<string>();
        bool manifestMoved = false;
        try
        {
            Directory.CreateDirectory(backupDir);
            foreach (string file in staged)
            {
                string dst = Path.Combine(dir, file);
                if (File.Exists(dst))
                    File.Copy(dst,
                        Path.Combine(backupDir, file), true);
            }
            string mDst0 = Path.Combine(dir, "manifest.json");
            if (File.Exists(mDst0))
                File.Copy(mDst0,
                    Path.Combine(backupDir, "manifest.json"),
                    true);
            foreach (string file in staged)
            {
                string dst = Path.Combine(dir, file);
                string src = Path.Combine(tmpDir, file);
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(src, dst);
                movedFiles.Add(file);
            }
            // 本地清单文本把 dll 服务器文件名替换成统一
            // 落盘名再存：Boot 字符串解析找
            // HotUpdate.dll.bytes 字样后取 sha256，安卓/
            // 网页清单里是 HotUpdate-android.dll.bytes
            // 等带后缀名，不替换 Boot 找不到、下载 DLL
            // 永不加载。iOS 清单文件名本就是统一名，
            // 不触发替换、文本与服务器逐字一致，老包
            // 行为不变。选改文本不改 Boot 解析：老 iOS
            // 包 Boot 改不了，新包 Boot 与老包同口径
            // 最稳。
            string localManifestText = manifestText;
            if (dllServerFile != null
                && dllServerFile != "HotUpdate.dll.bytes")
                localManifestText = manifestText.Replace(
                    dllServerFile, "HotUpdate.dll.bytes");
            // 清单最后落盘：中途断电也不会指向半套文件
            string mTmp = Path.Combine(tmpDir, "manifest.json");
            File.WriteAllText(mTmp, localManifestText);
            string mDst = Path.Combine(dir, "manifest.json");
            if (File.Exists(mDst)) File.Delete(mDst);
            File.Move(mTmp, mDst);
            manifestMoved = true;
            Directory.Delete(tmpDir, true);
        }
        catch (Exception e)
        {
            RunLog(LOG_UPDATE, "热更新落盘失败回滚 "
                + e.GetType().Name);
            // 回滚已移动文件与清单到落盘前整套旧版
            try
            {
                foreach (string file in movedFiles)
                {
                    string dst = Path.Combine(dir, file);
                    string bak = Path.Combine(backupDir, file);
                    if (File.Exists(dst)) File.Delete(dst);
                    if (File.Exists(bak))
                        File.Copy(bak, dst, true);
                }
                if (manifestMoved)
                {
                    string mDst = Path.Combine(dir,
                        "manifest.json");
                    string mBak = Path.Combine(backupDir,
                        "manifest.json");
                    if (File.Exists(mDst)) File.Delete(mDst);
                    if (File.Exists(mBak))
                        File.Copy(mBak, mDst, true);
                }
                if (Directory.Exists(tmpDir))
                    Directory.Delete(tmpDir, true);
            }
            catch (Exception) { }
            HotfixDownloadFailed(triggerKind, 1f);
            yield break;
        }
#if UNITY_WEBGL && !UNITY_EDITOR
        // 网页落盘在 IndexedDB：syncfs 同步确认前不报
        // 「重启生效」（没同步就关页面，文件可能丢）。
        // 模板 autoSyncPersistentDataPath 已开做兜底，
        // 这里显式同步拿确认；失败按下载失败提示，
        // 下次启动本地清单版本对不上会重新下载。
        if (triggerKind == 3)
            GateOnProgress(1f);
        else if (triggerKind == 2)
            HotfixBarSet(1f, "热更新同步中…");
        hotfixSyncDone = false;
        hotfixSyncOk = false;
        bool syncStarted = AotNative.SyncPersistentData();
        float syncDeadline = Time.realtimeSinceStartup + 10f;
        while (syncStarted && !hotfixSyncDone
            && Time.realtimeSinceStartup < syncDeadline)
            yield return null;
        if (!syncStarted || !hotfixSyncDone || !hotfixSyncOk)
        {
            RunLog(LOG_UPDATE, "热更新同步 IndexedDB 失败");
            HotfixDownloadFailed(triggerKind, 1f);
            yield break;
        }
#endif
        hotfixDownloadedVersion = version;
        RunLog(LOG_UPDATE, "热更新下载完成 v" + version
            + " 文件=" + staged.Count + " 重启生效");
        // CG 门：只显「更新完成」+「退出游戏」，重启
        // 后新版生效；手动检查胶囊提示；自动静默记日志
        if (triggerKind == 3)
            GateOnDone();
        else if (triggerKind == 2)
            HotfixBarFinish(1f,
                "热更新已下载 100%，重启游戏生效");
    }

    // WebGL syncfs 回调（jslib SendMessage 到
    // GuandanMain）：'1' 同步成功 / '0' 失败
    private bool hotfixSyncDone;
    private bool hotfixSyncOk;
    public void WebSyncPersistentDone(string ok)
    {
        hotfixSyncOk = ok == "1";
        hotfixSyncDone = true;
    }

    // ---- 热更新下载进度条（Hayden 2026-12-20 要求）----
    // V1.9.3 起只供设置页手动检查（首页胶囊去掉，冷
    // 启动走 CG 门、切前台静默）。底部居中胶囊：标题
    // 百分比 + 轨道填充，双风格跟随设置。
    // 确认有新版开始下载时出现进度；已是最新只显示文字
    // 胶囊「当前已是最新版本」、不带进度条（Hayden
    // 2026-12-20 明确）；下完显示 100% 与重启提示停留
    // 3 秒收起，失败显示失败停留 3 秒收起。
    // 三种状态统一胶囊 208x32、同一字体同一字号 11
    // （Hayden 2026-12-20 看预览图定稿，原 340x52 太大）；
    // 已是最新无进度条但胶囊同宽同高、文字居中。
    // 百分比整数变化才改文字、填充变化超 0.2% 才改矩形，
    // 不逐帧标脏画布。
    private GameObject hotfixBarRoot;
    private Image hotfixBarTrack;
    private Image hotfixBarFill;
    private Text hotfixBarLabel;
    private int hotfixBarPct = -1;
    private float hotfixBarFrac = -1f;
    private int hotfixBarToken;
    private string hotfixBarStyle; // 胶囊建成时的风格

    private void HotfixBarShow(float frac, string text,
        bool showTrack = true)
    {
        if (toastLayer == null) return;
        // 风格口径与页面/按钮一致：全游戏只有一个
        // btnStyle。胶囊首次创建后缓存，切风格后
        // 旧胶囊还是旧配色（Hayden 2026-12-21 截图：
        // 设置页电竞青框、胶囊国风绿金），风格变了
        // 就销毁重建，下一次显示即新风格；四态
        // （下载/完成/失败/已是最新）都走这里。
        bool esport = btnStyle == "esport";
        if (hotfixBarRoot != null
            && hotfixBarStyle != btnStyle)
        {
            Destroy(hotfixBarRoot);
            hotfixBarRoot = null;
            hotfixBarTrack = null;
            hotfixBarFill = null;
            hotfixBarLabel = null;
        }
        if (hotfixBarRoot == null)
        {
            hotfixBarRoot = new GameObject("HotfixBar",
                typeof(RectTransform));
            hotfixBarRoot.transform.SetParent(toastLayer, false);
            float bw = 208f, bh = 32f;
            // 底边距屏幕底 12，与原 340x52 版一致
            Place(hotfixBarRoot, W / 2f, H - 28f, bw, bh);
            PanelIn(hotfixBarRoot.transform, 0, 2f, bw, bh,
                new Color(0f, 0f, 0f, 0.50f), true, 16f);
            if (esport)
            {
                PanelIn(hotfixBarRoot.transform, 0, 0, bw, bh,
                    Neon, true, 16f);
                PanelIn(hotfixBarRoot.transform, 0, 0,
                    bw - 3f, bh - 3f,
                    WithA(EsportCore, 0.95f), true, 15f);
            }
            else
            {
                GradPanelIn(hotfixBarRoot.transform, 0, 0, bw, bh,
                    GoldLight, GoldDark, 16f);
                GradPanelIn(hotfixBarRoot.transform, 0, 0,
                    bw - 3f, bh - 3f,
                    new Color(0.07f, 0.38f, 0.28f, 0.95f),
                    new Color(0.02f, 0.20f, 0.15f, 0.96f), 15f);
            }
            // 轨道 + 填充（填充左对齐长大，轨宽 180 两侧各留 14）
            hotfixBarTrack = PanelIn(hotfixBarRoot.transform,
                0, 9f, 180f, 4f,
                new Color(0f, 0f, 0f, 0.45f), true, 2f);
            hotfixBarFill = PanelIn(hotfixBarRoot.transform,
                -90f, 9f, 1f, 4f,
                esport ? Neon : Gold, true, 2f);
            hotfixBarLabel = LabelIn(hotfixBarRoot.transform,
                "", 11f,
                esport ? new Color(0.87f, 0.96f, 1.0f)
                    : GoldLight,
                0, -6f, bw - 12f, 18f);
            hotfixBarLabel.raycastTarget = false;
            hotfixBarPct = -1;
            hotfixBarFrac = -1f;
            hotfixBarStyle = btnStyle;
        }
        hotfixBarToken++;
        if (toastLayer != null)
            toastLayer.SetAsLastSibling();
        hotfixBarRoot.SetActive(true);
        // 三种状态胶囊同尺寸 208x32 不缩放；已是最新提示
        // 不带进度条：藏轨道/填充，文字居中；下载/完成/
        // 失败显示轨道，文字回到上方。
        // 标签只改 anchoredPosition：SetRectIn 会把
        // StyleText 的超采样缩放重置为 1，字号翻倍溢出
        // 胶囊（截图里文字巨大就是这个原因）。
        hotfixBarRoot.transform.localScale = Vector3.one;
        SetActiveIfChanged(hotfixBarTrack.gameObject,
            showTrack);
        if (!showTrack)
            SetActiveIfChanged(hotfixBarFill.gameObject, false);
        var labelPos = new Vector2(0f, showTrack ? 6f : 0f);
        if (hotfixBarLabel.rectTransform.anchoredPosition
            != labelPos)
            hotfixBarLabel.rectTransform.anchoredPosition
                = labelPos;
        HotfixBarSet(frac, text, showTrack);
    }

    private void HotfixBarSet(float frac, string text,
        bool showTrack = true)
    {
        if (hotfixBarRoot == null) return;
        frac = Mathf.Clamp01(frac);
        if (showTrack &&
            (Mathf.Abs(frac - hotfixBarFrac) > 0.002f
            || frac >= 1f))
        {
            hotfixBarFrac = frac;
            float fw = Mathf.Max(1f, 180f * frac);
            SetRectIn(hotfixBarFill.rectTransform,
                -90f + fw / 2f, 9f, fw, 4f);
            SetActiveIfChanged(hotfixBarFill.gameObject,
                frac > 0.003f);
        }
        int pct = Mathf.RoundToInt(frac * 100f);
        if (pct != hotfixBarPct
            || hotfixBarLabel.text != text)
        {
            hotfixBarPct = pct;
            hotfixBarLabel.text = text;
        }
    }

    private void HotfixBarFinish(float frac, string text,
        bool showTrack = true)
    {
        HotfixBarShow(frac, text, showTrack);
        StartCoroutine(HotfixBarAutoHide(++hotfixBarToken));
    }

    private IEnumerator HotfixBarAutoHide(int token)
    {
        yield return new WaitForSeconds(3f);
        if (token == hotfixBarToken && hotfixBarRoot != null)
            hotfixBarRoot.SetActive(false);
    }

    private static string HotfixSha256(byte[] data)
    {
        using (var sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(data);
            var sb = new System.Text.StringBuilder(64);
            foreach (byte b in hash)
                sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}

// AOT 原生桥反射调用：iOS/WebGL __Internal P/Invoke
// 在热更解释代码里抛 DllNotFoundException 且 catch
// 拦不住、打断调用方（震动异常让设置页关不掉）。
// 原生调用全挪到启动壳 NativeBridge（AOT），这里
// 反射调；旧包无桥找不到方法就静默降级，绝不抛错，
// 按钮逻辑不受影响。WebGL 的 jslib 调用（WebSocket/
// 剪贴板/音频恢复等）同样经此桥，热更代码里不许再
// 出现 DllImport。Boot 启动时直接把方法塞进下面
// 字段（RegisterNativeBridge），Lookup 枚举程序集
// 只是兜底。
public static class AotNative
{
    private static bool lookedUp;
    private static System.Reflection.MethodInfo hapticM;
    private static System.Reflection.MethodInfo radioM;
    private static System.Reflection.MethodInfo shareM;
    private static System.Reflection.MethodInfo wsConnectM;
    private static System.Reflection.MethodInfo wsSendM;
    private static System.Reflection.MethodInfo wsCloseM;
    private static System.Reflection.MethodInfo openUrlM;
    private static System.Reflection.MethodInfo downloadTextM;
    private static System.Reflection.MethodInfo copyTextM;
    private static System.Reflection.MethodInfo readClipboardM;
    private static System.Reflection.MethodInfo resumeAudioM;
    private static System.Reflection.MethodInfo isHiddenM;
    private static System.Reflection.MethodInfo syncPersistentM;
    private static System.Reflection.MethodInfo verifyManifestM;
    private static System.Reflection.MethodInfo markHealthyM;
    private static System.Reflection.MethodInfo playLaunchVideoM;
    private static System.Reflection.MethodInfo stopLaunchVideoM;
    private static System.Reflection.MethodInfo resumeLaunchVideoM;
    private static System.Reflection.MethodInfo showHtmlInputM;

    private static void Lookup()
    {
        if (lookedUp) return;
        lookedUp = true;
        try
        {
            foreach (var asm in
                AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType("NativeBridge");
                if (t == null) continue;
                hapticM = t.GetMethod("Haptic");
                radioM = t.GetMethod("RadioTech");
                shareM = t.GetMethod("ShareFile");
                wsConnectM = t.GetMethod("WsConnect");
                wsSendM = t.GetMethod("WsSend");
                wsCloseM = t.GetMethod("WsClose");
                openUrlM = t.GetMethod("OpenUrl");
                downloadTextM = t.GetMethod("DownloadText");
                copyTextM = t.GetMethod("CopyText");
                readClipboardM = t.GetMethod("ReadClipboard");
                resumeAudioM = t.GetMethod("ResumeAudio");
                isHiddenM = t.GetMethod("IsHidden");
                syncPersistentM =
                    t.GetMethod("SyncPersistentData");
                verifyManifestM =
                    t.GetMethod("VerifyManifest");
                markHealthyM =
                    t.GetMethod("MarkHotfixHealthy");
                playLaunchVideoM =
                    t.GetMethod("PlayLaunchVideo");
                stopLaunchVideoM =
                    t.GetMethod("StopLaunchVideo");
                resumeLaunchVideoM =
                    t.GetMethod("ResumeLaunchVideo");
                showHtmlInputM = t.GetMethod("ShowHtmlInput");
                break;
            }
        }
        catch (Exception) { }
    }

    // CG 启动视频（AOT 桥；旧壳无此法退回图片，但要
    // 记日志——2026-12-26 Hayden 实机仍是图片，就是
    // 旧包+热更新拿不到桥和 mp4，静默回退查无证据）
    public static void PlayLaunchVideo(GameObject target)
    {
        Lookup();
        if (playLaunchVideoM == null)
        {
            Debug.LogError("BOOT_CG bridge missing "
                + "(old shell, image fallback)");
            return;
        }
        try
        {
            object r = playLaunchVideoM.Invoke(null,
                new object[] { target });
            Debug.Log("BOOT_CG bridge result=" + r);
        }
        catch (Exception e)
        {
            Debug.LogError("BOOT_CG bridge invoke failed "
                + e.GetType().Name);
            playLaunchVideoM = null;
        }
    }

    public static void StopLaunchVideo()
    {
        Lookup();
        if (stopLaunchVideoM == null) return;
        try { stopLaunchVideoM.Invoke(null, null); }
        catch (Exception) { stopLaunchVideoM = null; }
    }

    // 门内点击恢复 CG 播放（网页自动播放拦截兜底）
    public static void ResumeLaunchVideo()
    {
        Lookup();
        if (resumeLaunchVideoM == null) return;
        try { resumeLaunchVideoM.Invoke(null, null); }
        catch (Exception) { resumeLaunchVideoM = null; }
    }

    public static void Haptic(int durationMs)
    {
        Lookup();
        if (hapticM == null) return;
        try { hapticM.Invoke(null, new object[] { durationMs }); }
        catch (Exception) { hapticM = null; }
    }

    public static string RadioTech()
    {
        Lookup();
        if (radioM == null) return "";
        try
        {
            return radioM.Invoke(null, null) as string ?? "";
        }
        catch (Exception) { radioM = null; return ""; }
    }

    public static int ShareFile(string path)
    {
        Lookup();
        if (shareM == null) return 0;
        try
        {
            object r = shareM.Invoke(null,
                new object[] { path });
            return r is int ? (int)r : 0;
        }
        catch (Exception) { shareM = null; return 0; }
    }

    // ---- WebGL jslib 桥（非 WebGL 壳里是空实现）----
    // 返回连接代次，0=桥不可用（旧壳/Editor）
    public static int WsConnect(string url)
    {
        Lookup();
        if (wsConnectM == null) return 0;
        try
        {
            object r = wsConnectM.Invoke(null,
                new object[] { url });
            return r is int ? (int)r : 0;
        }
        catch (Exception) { wsConnectM = null; return 0; }
    }

    public static void WsSend(string text)
    {
        Lookup();
        if (wsSendM == null) return;
        try { wsSendM.Invoke(null, new object[] { text }); }
        catch (Exception) { wsSendM = null; }
    }

    public static void WsClose()
    {
        Lookup();
        if (wsCloseM == null) return;
        try { wsCloseM.Invoke(null, null); }
        catch (Exception) { wsCloseM = null; }
    }

    public static void OpenUrl(string url)
    {
        Lookup();
        if (openUrlM == null) return;
        try { openUrlM.Invoke(null, new object[] { url }); }
        catch (Exception) { openUrlM = null; }
    }

    public static void DownloadText(string filename,
        string text)
    {
        Lookup();
        if (downloadTextM == null) return;
        try
        {
            downloadTextM.Invoke(null,
                new object[] { filename, text });
        }
        catch (Exception) { downloadTextM = null; }
    }

    public static void CopyText(string text)
    {
        Lookup();
        if (copyTextM == null) return;
        try { copyTextM.Invoke(null, new object[] { text }); }
        catch (Exception) { copyTextM = null; }
    }

    public static void ReadClipboard()
    {
        Lookup();
        if (readClipboardM == null) return;
        try { readClipboardM.Invoke(null, null); }
        catch (Exception) { readClipboardM = null; }
    }

    // WebGL HTML 输入框桥是否可用（旧壳没有，降级
    // 普通 InputField，英文数字照常、中文组字进不来）
    public static bool HasHtmlInput()
    {
        Lookup();
        return showHtmlInputM != null;
    }

    public static void ShowHtmlInput(string id, string title,
        string value, int maxLength, bool isPassword)
    {
        Lookup();
        if (showHtmlInputM == null) return;
        try
        {
            showHtmlInputM.Invoke(null, new object[]
                { id, title, value, maxLength,
                  isPassword ? 1 : 0 });
        }
        catch (Exception) { showHtmlInputM = null; }
    }

    public static void ResumeAudio()
    {
        Lookup();
        if (resumeAudioM == null) return;
        try { resumeAudioM.Invoke(null, null); }
        catch (Exception) { resumeAudioM = null; }
    }

    // document.hidden（1=后台），桥不可用按前台 0 处理
    public static int IsHidden()
    {
        Lookup();
        if (isHiddenM == null) return 0;
        try
        {
            object r = isHiddenM.Invoke(null, null);
            return r is int ? (int)r : 0;
        }
        catch (Exception) { isHiddenM = null; return 0; }
    }

    // 发起 IndexedDB 同步，true=已发起（结果走
    // Main.WebSyncPersistentDone 回调）
    public static bool SyncPersistentData()
    {
        Lookup();
        if (syncPersistentM == null) return false;
        try
        {
            object r = syncPersistentM.Invoke(null, null);
            return r is int && (int)r != 0;
        }
        catch (Exception) { syncPersistentM = null; return false; }
    }

    // 清单验签（H2）：1=有效 0=无效 -1=桥不可用
    // （老壳 Boot 无 VerifyManifest，调用方按签名
    // 纪元规则决定放行还是冻结）。验签实现只在
    // AOT，本文件不新增密码学 TypeRef（v13 教训）。
    // 验签桥曾抛异常:与老壳无桥(-1 放行)严格区分。
    // 原实现异常后把方法置 null,下次调用返回 -1 被
    // 当老壳放行,一次异常就永久降级关掉验签。
    private static bool verifyManifestBroken;

    public static int VerifyManifest(
        string canonical, string sig, string keyId)
    {
        if (verifyManifestBroken) return 0;
        Lookup();
        if (verifyManifestM == null) return -1;
        try
        {
            object r = verifyManifestM.Invoke(null,
                new object[] { canonical, sig, keyId });
            return r is int ? (int)r : 0;
        }
        catch (Exception)
        {
            verifyManifestBroken = true;
            verifyManifestM = null;
            return 0;
        }
    }

    // 健康确认（H1）：老壳无此桥静默跳过（老 Boot
    // 本来就没有尝试计数，不影响）。
    public static void MarkHotfixHealthy(int version)
    {
        Lookup();
        if (markHealthyM == null) return;
        try
        {
            markHealthyM.Invoke(null,
                new object[] { version });
        }
        catch (Exception) { markHealthyM = null; }
    }
}
