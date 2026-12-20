// 热更新（资源/配置层）：启动后空闲查服务器清单，下载
// 校验后原子落盘，下次启动生效。覆盖范围：
//   texture  —— Tex(name) 同名贴图（牌面/背景/头像等）
//   config   —— config.json 配置字典（公告条目等）
//   voicedata—— VoiceData.json 语音表整表替换
// 代码逻辑不在热更新范围：iOS IL2CPP/AOT 不能下载执行
// 新代码，逻辑修复仍走整包更新（见更新弹窗）。
//
// 清单 https://qian.baqian.space/download/hotfix/manifest.json
// { "version": 1, "appVersion": "V1.8", "files": [
//   {"name":"card_s_A","file":"card_s_A.jpg","kind":"texture",
//    "sha256":"<hex>","size":12345}, ... ] }
// 发布：tools/publish_hotfix.py 生成清单并上传服务器
// data/packages/hotfix/（走现有 /download 路由，不改后端）。
// 安全：只认 https 域名源、逐文件 sha256 强校验、大小上限、
// 文件名白名单、appVersion 不符不下、任何失败保留旧版/内置
// 资源，绝不因热更新起不来游戏。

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
    // Hayden 2026-12-20 定：先交修复版，热更新后面再开。
    // 本包热更新框架保留但不激活：不查清单、不加载本地
    // 热更文件；后续开热更新时改 true 并按 1.9 口径发布。
    #if UNITY_WEBGL
    public const bool HotfixEnabled = false; // 网页整包更新，不下 DLL
#else
    public const bool HotfixEnabled = true;
#endif
    // 本 DLL 的热更版本号（每次发热更 +1，与清单 version
    // 一致；整包时 Boot.BuiltinHotfixVersion 同步改）。
    // 日志里与清单版本分开记，防「清单 v4 但实际跑包内
    // v2」看不出来（21:36 日志就是这样误判的）。
    public const int HotfixCodeVersion = 11;
    private const string HotfixBaseUrl =
        "https://qian.baqian.space/download/hotfix/";
    private const int HotfixMaxFileBytes = 8 * 1024 * 1024;
    private const int HotfixMaxFiles = 64;

    private static string hotfixDirCache;
    private static int hotfixAppliedVersion; // 本次启动生效版
    private static readonly Dictionary<string, Texture2D>
        hotfixTextures = new Dictionary<string, Texture2D>();
    private static Dictionary<string, object> hotfixConfig;

    private static string HotfixDir()
    {
        if (hotfixDirCache == null)
            hotfixDirCache = Path.Combine(
                Application.persistentDataPath, "hotfix");
        return hotfixDirCache;
    }

    // 已落盘热更文件路径（不存在返回 null），Sound 等外部用
    public static string HotfixFilePath(string fileName)
    {
        if (!HotfixEnabled) return null;
        try
        {
            if (!HotfixSafeName(fileName)) return null;
            string p = Path.Combine(HotfixDir(), fileName);
            return File.Exists(p) ? p : null;
        }
        catch (Exception) { return null; }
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

    // Awake 里 BuildHome 前调用：加载已落盘的热更资源。
    // 贴图逐张解码（热更文件通常个位数），config 解析一次。
    // 任何异常都吞掉回退内置资源，不挡启动。
    private void HotfixLoadLocal()
    {
        if (!HotfixEnabled) return;
        try
        {
            string dir = HotfixDir();
            string manifestPath = Path.Combine(dir,
                "manifest.json");
            if (!File.Exists(manifestPath))
            {
                // 首次安装包内代码即当前版：生效版记代码版，
                // 检查时不再把同版清单当新版重复下载。
                hotfixAppliedVersion = HotfixCodeVersion;
                RunLog(LOG_UPDATE, "热更代码 v"
                    + HotfixCodeVersion + " 无本地清单");
                return;
            }
            var root = GuandanJson.Parse(
                File.ReadAllText(manifestPath))
                as Dictionary<string, object>;
            if (root == null) return;
            if (GuandanJson.GetString(root, "appVersion", "")
                != AppVersion)
            {
                RunLog(LOG_UPDATE,
                    "热更新本地清单版本不符，忽略");
                return;
            }
            hotfixAppliedVersion = Math.Max(
                HotfixCodeVersion,
                GuandanJson.GetInt(root, "version", 0));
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
                    !HotfixSafeName(file)) continue;
                string path = Path.Combine(dir, file);
                if (!File.Exists(path)) continue;
                if (kind == "texture")
                {
                    byte[] bytes = File.ReadAllBytes(path);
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
                        File.ReadAllText(path))
                        as Dictionary<string, object>;
                    if (hotfixConfig != null) loaded++;
                }
                else if (kind == "voicedata")
                {
                    loaded++; // Sound 启动时按路径读取
                }
                else if (kind == "dll")
                {
                    loaded++; // Boot 启动时已加载（或回退内置）
                }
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
            hotfixAppliedVersion = 0;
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

    // Start 里启动：延迟到首页空闲再查，不抢启动/发牌帧。
    // 只查一次；下载完提示重启生效，不中途换资源。
    private IEnumerator HotfixCheckRemote()
    {
        if (!HotfixEnabled) yield break;
        yield return new WaitForSeconds(6f);
        while (state != "home" || overlay != "")
            yield return new WaitForSeconds(2f);

        string manifestText = null;
        using (var req = UnityWebRequest.Get(
            HotfixBaseUrl + "manifest.json?t="
            + DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
        {
            req.timeout = 15;
            yield return req.SendWebRequest();
            if (req.result == UnityWebRequest.Result.Success)
                manifestText = req.downloadHandler.text;
            else
                RunLog(LOG_UPDATE, "热更新清单获取失败 "
                    + req.error);
        }
        if (string.IsNullOrEmpty(manifestText))
        {
            // 没反应最难判断：清单拉不到明确提示一次
            ShowToast("热更新检查失败，请检查网络");
            yield break;
        }

        var root = GuandanJson.Parse(manifestText)
            as Dictionary<string, object>;
        if (root == null) yield break;
        if (GuandanJson.GetString(root, "appVersion", "")
            != AppVersion)
        {
            RunLog(LOG_UPDATE, "热更新清单 appVersion 不符，跳过");
            yield break;
        }
        int version = GuandanJson.GetInt(root, "version", 0);
        if (version <= hotfixAppliedVersion)
        {
            RunLog(LOG_UPDATE, "热更新已是最新 v"
                + hotfixAppliedVersion);
            // Hayden 2026-12-20 要求：已是最新也要有提示条，
            // 不然查没查、是不是最新看不出来；但最新提示
            // 不要进度条，只显示文字胶囊，停留 3 秒收起。
            HotfixBarFinish(1f, "当前已是最新版本", false);
            yield break;
        }
        var files = root.TryGetValue("files", out var fv)
            ? fv as List<object> : null;
        if (files == null || files.Count == 0 ||
            files.Count > HotfixMaxFiles)
            yield break;

        string dir = HotfixDir();
        string tmpDir = Path.Combine(dir, "tmp");
        try
        {
            Directory.CreateDirectory(tmpDir);
        }
        catch (Exception) { yield break; }

        // 进度条：按全部文件总字节算百分比
        long totalBytes = 0;
        foreach (var item in files)
        {
            var f0 = item as Dictionary<string, object>;
            if (f0 != null)
                totalBytes += GuandanJson.GetInt(f0, "size", 0);
        }
        long doneBytes = 0;
        HotfixBarShow(0f, "热更新下载中 0%");

        // 全部下载校验成功才落盘，任一失败整批放弃保旧版
        var staged = new List<string>();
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

            byte[] data = null;
            using (var req = UnityWebRequest.Get(
                HotfixBaseUrl + file))
            {
                req.timeout = 60;
                var op = req.SendWebRequest();
                while (!op.isDone)
                {
                    if (totalBytes > 0)
                    {
                        float frac = (doneBytes
                            + (long)req.downloadedBytes)
                            / (float)totalBytes;
                        HotfixBarSet(frac, "热更新下载中 "
                            + Mathf.RoundToInt(
                                Mathf.Clamp01(frac) * 100f)
                            + "%");
                    }
                    yield return null;
                }
                if (req.result ==
                    UnityWebRequest.Result.Success)
                    data = req.downloadHandler.data;
            }
            doneBytes += size;
            if (totalBytes > 0)
            {
                float frac = doneBytes / (float)totalBytes;
                HotfixBarSet(frac, "热更新下载中 "
                    + Mathf.RoundToInt(
                        Mathf.Clamp01(frac) * 100f) + "%");
            }
            if (data == null || data.Length != size ||
                HotfixSha256(data) != sha)
            {
                RunLog(LOG_UPDATE, "热更新文件校验失败 "
                    + file);
                ok = false;
                break;
            }
            try
            {
                File.WriteAllBytes(
                    Path.Combine(tmpDir, file), data);
                staged.Add(file);
            }
            catch (Exception) { ok = false; break; }
        }
        if (!ok)
        {
            try { Directory.Delete(tmpDir, true); }
            catch (Exception) { }
            HotfixBarFinish(totalBytes > 0
                ? doneBytes / (float)totalBytes : 0f,
                "热更新下载失败，下次启动重试");
            yield break;
        }

        try
        {
            foreach (string file in staged)
            {
                string dst = Path.Combine(dir, file);
                string src = Path.Combine(tmpDir, file);
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(src, dst);
            }
            // 清单最后落盘：中途断电也不会指向半套文件
            string mTmp = Path.Combine(tmpDir, "manifest.json");
            File.WriteAllText(mTmp, manifestText);
            string mDst = Path.Combine(dir, "manifest.json");
            if (File.Exists(mDst)) File.Delete(mDst);
            File.Move(mTmp, mDst);
            Directory.Delete(tmpDir, true);
        }
        catch (Exception e)
        {
            RunLog(LOG_UPDATE, "热更新落盘失败 "
                + e.GetType().Name);
            HotfixBarFinish(1f, "热更新下载失败，下次启动重试");
            yield break;
        }
        RunLog(LOG_UPDATE, "热更新下载完成 v" + version
            + " 文件=" + staged.Count + " 重启生效");
        HotfixBarFinish(1f, "热更新已下载 100%，重启游戏生效");
    }

    // ---- 热更新下载进度条（Hayden 2026-12-20 要求）----
    // 底部居中胶囊：标题百分比 + 轨道填充，双风格跟随设置。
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

    private void HotfixBarShow(float frac, string text,
        bool showTrack = true)
    {
        if (toastLayer == null) return;
        bool esport = btnStyle == "esport";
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

// AOT 原生桥反射调用：iOS __Internal P/Invoke 在热更
// 解释代码里抛 DllNotFoundException 且 catch 拦不住、
// 打断调用方（震动异常让设置页关不掉）。原生调用全
// 挪到启动壳 NativeBridge（AOT），这里反射调；旧包
// 无桥（21:18 包）找不到方法就静默降级，绝不抛错，
// 按钮逻辑不受影响。装带桥的新包后震动恢复。
public static class AotNative
{
    private static bool lookedUp;
    private static System.Reflection.MethodInfo hapticM;
    private static System.Reflection.MethodInfo radioM;
    private static System.Reflection.MethodInfo shareM;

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
                break;
            }
        }
        catch (Exception) { }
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
}
