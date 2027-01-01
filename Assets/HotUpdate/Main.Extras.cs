// 「一起来掼蛋」Unity 版 Main 的扩展部分（partial）：
//   1) CG 启动门（V1.9.3 Hayden 定版）：全屏国风 CG 推镜+
//      金色标题，启动先查更新、查完无新版才显开始游戏
//      （状态机见 BuildLaunch 节）；预建在门期间分帧跑完
//      + 首页入场静态层 alpha/下移 13pt 0.45s easeOutCubic
//   2) 左上状态栏：时间 / WiFi / 真实电量+充电（照 _draw_status_bar，
//      电量走 SystemInfo.batteryLevel / batteryStatus，不造假；
//      层级在 overlay 之下，浮层/结算打开时被遮罩压暗不隐藏）
//   3) 首页右上角「开源许可」「更新日志」风格按钮（照
//      _draw_changelog_btn，挂 homeLayer 最上层、回首页重建后补挂）
//      + 更新日志页（_draw_changelog）+ 开源许可页（_draw_licenses）
//      + 版本公告弹窗（_draw_announce，seen_version 只弹一次）
//   4) 更新检测：version.json 三源依次尝试 + 递增间隔重试 + 两风格弹窗
//      + 设置页手动检查（照 main.gd 4985-5152；绝不用 api.github.com，
//      未认证请求按出口 IP 限流，Hayden 实测会 rate limit 没弹窗）
//   5) 首页漂浮牌物理 + 金色粒子拖尾（随机飘 + 可拖动，
//      按住金色光晕描边 + 放大微弹）

using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

public partial class Main
{
    // ------------------------------------------------------------ 通用
    private bool extrasInited;
    private Transform extrasStatusLayer;
    private Transform extrasParticleLayer;
    private Transform extrasSnowLayer;
    private Transform extrasAnnounceLayer;
    private Transform extrasUpdateLayer;
    private Transform extrasLaunchLayer;
    private float extrasLastSafeM = -1f;
    private float extrasLastSafeH = -1f;
    private bool extrasWasFocused = true;
    private bool extrasLastSetFps;
    // 更新 device_id/型号缓存：启动期算好（InitExtras/
    // LaunchWarm），发更新请求时只读缓存，不在网络帧现算
    // （PlayerPrefs/Guid/Android JNI 读 Build 都挪出请求路径）
    private static string updateDeviceIdCache;
    private static string updateDeviceModelCache;

    // rng 是 Main 的 System.Random；统一走它，避免每帧 new Random
    private float ExtrasRand(float a, float b)
    {
        return a + (float)rng.NextDouble() * (b - a);
    }

    private static bool IsWebExtras()
    {
        return Application.platform == RuntimePlatform.WebGLPlayer;
    }

// iOS 蜂窝制式走 AOT 桥 AotNative.RadioTech（__Internal
// P/Invoke 在热更解释代码里抛错打断调用方，同震动）

    private static bool phonePermAsked;

    // 蜂窝制式 5G/4G/3G/2G，读不到返回「流量」
    private static string CarrierTechText()
    {
        try
        {
#if UNITY_IOS && !UNITY_EDITOR
            string tech = AotNative.RadioTech();
            // 原生层未知制式返回空串；这里再白名单兜底，
            // 未知一律「流量」，不误报 2G
            if (tech == "5G" || tech == "4G" || tech == "3G"
                || tech == "2G")
                return tech;
#elif UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(
                    "android.permission.READ_PHONE_STATE"))
            {
                // 状态栏每 2 秒轮询到这里：电话权限只请求一次
                // （落盘标记，重启也不再弹）；用户拒绝后显示
                // 「流量」，之后在系统设置里授权会自动读到制式
                if (!phonePermAsked)
                {
                    phonePermAsked = PlayerPrefs.GetInt(
                        "phone_perm_asked", 0) == 1;
                    if (!phonePermAsked)
                    {
                        phonePermAsked = true;
                        PlayerPrefs.SetInt("phone_perm_asked", 1);
                        PlayerPrefs.Save();
                        UnityEngine.Android.Permission
                            .RequestUserPermission(
                                "android.permission.READ_PHONE_STATE");
                    }
                }
                return "流量";
            }
            using (var player = new AndroidJavaClass(
                       "com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>(
                       "currentActivity"))
            using (var tm = activity.Call<AndroidJavaObject>(
                       "getSystemService", "phone"))
            {
                // 5G NSA 时 getDataNetworkType 常报 LTE，真实制式看
                // TelephonyDisplayInfo override（3/4/5 都是 5G），
                // GuandanRadioTech.java 注册监听缓存，读不到退回原判定
                int type = -1;
                try
                {
                    using (var radio = new AndroidJavaClass(
                               "com.qianboss1337.yiqilaiguandan.unity"
                               + ".GuandanRadioTech"))
                    {
                        int ov = radio.CallStatic<int>(
                            "getOverrideType", activity);
                        // override: 3/4/5 = NR 系 5G；
                        // 1=LTE_CA、2=LTE_ADVANCED_PRO 是 4G
                        if (ov == 3 || ov == 4 || ov == 5)
                            return "5G";
                        if (ov == 1 || ov == 2) return "4G";
                        // 按默认数据卡读制式（双卡不取错卡）
                        type = radio.CallStatic<int>(
                            "getDataNetworkType", activity);
                    }
                }
                catch (System.Exception) { }
                if (type < 0) type = tm.Call<int>("getDataNetworkType");
                // TelephonyManager NETWORK_TYPE_* 全映射：
                // 20 NR=5G；13 LTE/19 LTE_CA=4G；
                // 3 UMTS/5,6,12 EVDO/8 HSDPA/9 HSUPA/10 HSPA/
                // 14 EHRPD/15 HSPAP/17 TD_SCDMA=3G；
                // 1 GPRS/2 EDGE/4 CDMA/7 1xRTT/11 IDEN/16 GSM=2G；
                // 0 UNKNOWN/18 IWLAN/其余未知 = 流量，不兜底 2G
                if (type == 20) return "5G";
                if (type == 13 || type == 19) return "4G";
                if (type == 3 || type == 5 || type == 6 || type == 8
                    || type == 9 || type == 10 || type == 12
                    || type == 14 || type == 15 || type == 17)
                    return "3G";
                if (type == 1 || type == 2 || type == 4 || type == 7
                    || type == 11 || type == 16)
                    return "2G";
            }
#endif
        }
        catch (System.Exception) { }
        return "流量";
    }

    // Assets/Plugins/WebGL/OpenUrl.jslib（经 AOT 桥
    // AotNative.OpenUrl）：先试新标签，被弹窗拦截就同页
    // 跳转。Application.OpenURL 在 WebGL 里会被 Safari
    // 等按弹窗拦截（点击不在浏览器手势调用栈内），点了
    // 没反应。热更代码里不许 DllImport，extern 在 Boot。

    // 打开外链统一入口：网页版走 JS 插件防弹窗拦截，其余平台
    // 照旧 Application.OpenURL。下载 App、更新下载、许可链接共用。
    private static void OpenExternalUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return;
        // 只开 https（唯一例外当前服务器 IP:端口的 http，
        // 地址走 ServerConfig 远程配置）：防下发数据混入
        // javascript:/file: 等 scheme 被系统/浏览器执行
        Uri uri;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || (uri.Scheme != "https"
                && !(uri.Scheme == "http"
                    && uri.Host == ServerConfig.Host
                    && uri.Port == ServerConfig.Port)))
            return;
        url = uri.AbsoluteUri;
#if UNITY_WEBGL && !UNITY_EDITOR
        AotNative.OpenUrl(url);
#else
        Application.OpenURL(url);
#endif
    }

    // 两风格按钮直接走核心 Btn（照 Godot _game_btn_preview：圆角 10、
    // 渐变芯、边内缩 2、国风内细金线+云纹角 / 电竞斜切霓虹，
    // 无白高光带）；primary=朱红/蓝紫主按钮
    private Button ExtrasBtn(Transform parent, string label, float cx,
        float cy, float w, float h, bool primary, float fontSize,
        Action onClick)
    {
        return Btn(parent, label, cx, cy, w, h, primary, fontSize,
            onClick);
    }

    // 表情用彩色 PNG 显示：emoji.ttf 是 CBDT 彩色位图字体，
    // Unity 旧版 Font 渲染不了彩色字形（会空白），故预先提取
    // Resources/emoji_<码点>.png；缺图退回金菱形，不出豆腐块
    // EmojiTex 结果缓存（含缺图 null）：聊天/表情每帧判定
    // 是否 emoji 都会调，Resources.Load 反复查表没必要
    private static readonly Dictionary<int, Texture2D> emojiTexCache =
        new Dictionary<int, Texture2D>();

    private static Texture2D EmojiTex(string emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return null;
        // 异常 emote（孤立代理字符等）不能崩：ConvertToUtf32
        // 对孤立高代理会抛异常，先校验代理对再转换
        int code;
        if (char.IsHighSurrogate(emoji[0]))
        {
            if (emoji.Length < 2 || !char.IsLowSurrogate(emoji[1]))
                return null;
            code = char.ConvertToUtf32(emoji[0], emoji[1]);
        }
        else if (char.IsLowSurrogate(emoji[0]))
        {
            return null;
        }
        else
        {
            code = emoji[0];
        }
        Texture2D cached;
        if (emojiTexCache.TryGetValue(code, out cached))
            return cached;
        var tex = Resources.Load<Texture2D>(
            "emoji_" + code.ToString("x"));
        emojiTexCache[code] = tex;
        return tex;
    }

    private Text EmojiLabel(Transform parent, string emoji, float cx,
        float cy, float size)
    {
        var tex = EmojiTex(emoji);
        if (tex == null)
            return Label(parent, "◆", 11, GoldLight, cx, cy, 24, 18);
        TexImage(parent, tex, cx, cy, size, size);
        return null;
    }

    // 照 Godot _shadow：3 层扩散阴影，dy 为最外层下移
    private void ExtrasShadow(Transform parent, float cx, float cy,
        float w, float h, float radius, float dy, float alpha)
    {
        for (int i = 0; i < 3; i++)
            Panel(parent, cx, cy + dy * (0.4f + i * 0.3f),
                w + i * 6f, h + i * 6f,
                new Color(0f, 0f, 0f, alpha * (0.35f - i * 0.1f)),
                true, false, radius + i * 3f);
    }

    // 圆角框的四边细线（内框用，cornerInset 让出圆角弧段）
    private void FrameLines(Transform parent, float cx, float cy,
        float w, float h, Color color, float thickness,
        float cornerInset)
    {
        float lw = Mathf.Max(0f, w - cornerInset * 2f);
        float lh = Mathf.Max(0f, h - cornerInset * 2f);
        Panel(parent, cx, cy - h / 2f + thickness / 2f, lw, thickness,
            color, false);
        Panel(parent, cx, cy + h / 2f - thickness / 2f, lw, thickness,
            color, false);
        Panel(parent, cx - w / 2f + thickness / 2f, cy, thickness, lh,
            color, false);
        Panel(parent, cx + w / 2f - thickness / 2f, cy, thickness, lh,
            color, false);
    }

    // ------------------------------------------------------------ 透明玻璃框
    // V1.8 更新弹窗 + 更新日志页共用（定版图
    // update-changelog-transparent-2x2-v3-20261218）：半透明玻璃
    // 透出首页，四框（两页 × 双主题）透明度一致，只用下面两个
    // 常量，不许各页各调。边框/形状照设置双主题真实参数
    // （Main.InfoPanelIn）：国风金边圆角 14 + 内细金线（内缩 5）
    // + 四角内侧空心金环 9×9（距边 9、环比 5.8/9）；电竞霓虹
    // 斜切 14 + Neon 发光 0.22。芯色同 InfoPanelIn（国风玉绿
    // 渐变 / 电竞 EsportCore），只把芯 alpha 从 0.96~0.97 降到
    // GlassCoreAlpha；边框走描边环（中心透明），不能垫实心边框
    // 图，否则边色透过半透明芯把整框染成边色。
    private const float GlassDimAlpha = 0.43f;  // 框外遮罩（原 0.62）
    private const float GlassCoreAlpha = 0.78f; // 玻璃芯
    // 四页弹窗统一过渡（设置/规则/日志/许可）：开 0.34s、
    // 关 0.18s 只淡出不缩放+低 alpha 截尾（Hayden 2026-
    // 12-21 拍板 B+C：日志证实残影主因是透明玻璃全屏
    // alpha 混合+缩放重绘掉档+淡出尾巴低 alpha 久留，
    // 缩短并截尾、关时不缩放），t 全程 0..1 连续，
    // 开/关中途反向不跳变。
    // 原开从 t=0.35 起跳、关把 t 压到 0.22，alpha 当帧
    // 0.56/0.35 跳变是过渡生硬主因。
    private const float OverlayOpenDur = 0.22f;
    private const float OverlayCloseDur = 0.16f;
    // 截尾点：t 降到此值（alpha≈0.086）直接收尾隐藏，
    // 不再呈现低 alpha 淡轮廓尾巴
    private const float OverlayCloseCutT = 0.18f;
    private const float OverlayOpenFrom = 0.06f; // 首帧微可见
    private const float OverlayScaleFrom = 0.94f;
    // 动画 dt 钳制：卡帧时不跳过整段过渡。原钳 1/60：
    // 关闭期逐帧写 34 块 alpha 本就 20ms+ 掉档，dt 再
    // 被钳掉 1/3，0.24s 关闭被拉长到 0.30-0.36s、只剩
    // 约 15 个呈现帧，smoothstep 尾巴拖长成残影
    // （2026-12-21 Hayden 实测四页关闭残影）。钳 1/30
    // 后掉帧下仍走名义时长，曲线/时长/终态不变；真
    // 卡死帧（>33ms）仍不跳过整段。
    private static float OverlayAnimDt(float dt)
    {
        return Mathf.Min(dt, 1f / 30f);
    }
    // 面板 alpha：smoothstep，前后都柔和；遮罩同曲线
    private static float OverlayFade(float t)
    {
        float v = Mathf.Clamp01(t);
        return v * v * (3f - 2f * v);
    }
    // 缩放 easeOutQuint：起步快、落位柔，不回弹
    private static float OverlayScaleEase(float t)
    {
        float v = 1f - Mathf.Clamp01(t);
        float v2 = v * v;
        return 1f - v2 * v2 * v;
    }
    // 关闭只淡出不缩放（B+C）：closing 时返回关闭开始
    // 那帧冻结的缩放（全开关闭即 1；开一半关闭冻结当
    // 前值不跳变），整个关闭过程缩放恒定不重绘
    private static float OverlayScaleNow(float t, bool closing,
        float closeScale = 1f)
    {
        if (closing) return closeScale;
        return Mathf.Lerp(OverlayScaleFrom, 1f,
            OverlayScaleEase(t));
    }

    private void GlassPanel(Transform parent, float cx, float cy,
        float w, float h)
    {
        if (btnStyle == "esport")
        {
            var glow = Panel(parent, cx, cy, w + 7f, h + 7f,
                WithA(Neon, 0.22f), true, false, 14f);
            glow.sprite = cutSprite;
            glow.type = Image.Type.Sliced;
            var core = Panel(parent, cx, cy, w - 3.6f, h - 3.6f,
                Color.white, true, false, 12f);
            core.sprite = CutGradSprite(
                WithA(EsportCore, GlassCoreAlpha),
                WithA(EsportCore, GlassCoreAlpha), 12.2f);
            core.type = Image.Type.Sliced;
            var edge = Panel(parent, cx, cy, w, h, Neon, false);
            edge.sprite = CutRingSprite(14f, 1.8f);
            edge.type = Image.Type.Sliced;
            // 定版图紫色短段：顶边靠左、底边靠右（主按钮紫
            // 0.72,0.30,1.0 同 Btn 电竞 prominent 边色）
            var purple = new Color(0.72f, 0.30f, 1.0f);
            Panel(parent, cx - w / 2f + 72f, cy - h / 2f + 0.9f,
                96f, 1.8f, purple, false);
            Panel(parent, cx + w / 2f - 72f, cy + h / 2f - 0.9f,
                96f, 1.8f, purple, false);
        }
        else
        {
            GradPanel(parent, cx, cy, w - 4f, h - 4f,
                new Color(0.07f, 0.38f, 0.28f, GlassCoreAlpha),
                new Color(0.02f, 0.20f, 0.15f, GlassCoreAlpha),
                12f);
            var edge = Panel(parent, cx, cy, w, h,
                Color.Lerp(GoldLight, GoldDark, 0.35f), false);
            edge.sprite = RoundedRingSprite(14f, 2f);
            edge.type = Image.Type.Sliced;
            var lineCol = new Color(0.98f, 0.82f, 0.45f, 0.55f);
            float lw = w - 10f, lh = h - 10f;
            Panel(parent, cx, cy - lh / 2f, lw, 1f, lineCol, false);
            Panel(parent, cx, cy + lh / 2f, lw, 1f, lineCol, false);
            Panel(parent, cx - lw / 2f, cy, 1f, lh, lineCol, false);
            Panel(parent, cx + lw / 2f, cy, 1f, lh, lineCol, false);
            var cc = new Color(0.98f, 0.82f, 0.45f, 0.9f);
            foreach (var cpos in new[]
            {
                new Vector2(cx - w / 2f + 9f, cy - h / 2f + 9f),
                new Vector2(cx + w / 2f - 9f, cy - h / 2f + 9f),
                new Vector2(cx - w / 2f + 9f, cy + h / 2f - 9f),
                new Vector2(cx + w / 2f - 9f, cy + h / 2f - 9f),
            })
            {
                var ring = Panel(parent, cpos.x, cpos.y, 9f, 9f, cc,
                    false);
                ring.sprite = RingSprite(5.8f / 9f);
                ring.type = Image.Type.Simple;
            }
        }
    }

    // 玻璃框内文字阴影：透出首页后保清晰。描边黑 0.62 四向
    // + 落影黑 0.85 右下；文字 GO 有 0.5 缩放（StyleText），
    // effectDistance 视觉值约为一半（0.75 / 1.2pt）。
    private static Text GlassText(Text t)
    {
        if (t == null) return null;
        var outline = t.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.62f);
        outline.effectDistance = new Vector2(1.5f, -1.5f);
        var shadow = t.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
        shadow.effectDistance = new Vector2(2.4f, -2.4f);
        return t;
    }

    // 面板标题头（照 Godot _panel_header：饰线 + ◆ + 24 标题 + ◆）
    private void PanelHeaderExtras(Transform parent, float px,
        float py, float pw, string title)
    {
        // parent 可为分块子画布（与根同矩形，坐标不变）
        float hy = py + 31f;
        float tw = MeasureText(title, 24f);
        float cx = px + pw / 2f;
        float segL = cx - tw / 2f - 34f - (px + 28f);
        float segR = px + pw - 28f - (cx + tw / 2f + 34f);
        if (segL > 20f)
            Ornament(parent, px + 28f + segL / 2f, hy, segL, true);
        if (segR > 20f)
            Ornament(parent, cx + tw / 2f + 34f + segR / 2f, hy,
                segR, false);
        Color diaC = btnStyle == "esport" ? Neon : Gold;
        GlassText(Label(parent, "◆", 10, diaC, cx - tw / 2f - 18f,
            hy, 18, 16));
        GlassText(Label(parent, title, 24, AccentText(), cx, hy,
            tw + 40f, 34));
        GlassText(Label(parent, "◆", 10, diaC, cx + tw / 2f + 18f,
            hy, 18, 16));
    }

    private static float EaseOutCubic(float v)
    {
        float t = Mathf.Clamp01(v);
        return 1f - Mathf.Pow(1f - t, 3f);
    }

    // ------------------------------------------------------------ 初始化
    public void InitExtras()
    {
        var canvas = FindObjectOfType<Canvas>();
        if (canvas != null) InitExtras(canvas.transform);
    }

    public void InitExtras(Transform canvasRoot)
    {
        if (extrasInited || canvasRoot == null) return;
        extrasInited = true;
        // 纯 UI 游戏：相机 HDR/MSAA 只多吃显存带宽（场景里已关，
        // 这里运行时再兜底，防场景被改回默认）
        var mainCam = Camera.main;
        if (mainCam != null)
        {
            mainCam.allowHDR = false;
            mainCam.allowMSAA = false;
        }

        // 层序：状态栏移到 overlay 之下（浮层/结算打开时被遮罩
        // 压暗、不隐藏，照 Godot dyn 层在 overlay 层之下）；
        // 下雪/金粒子挂 homeLayer 内（雪在背景之上、UI 之下；
        // 金粒子在漂浮牌之下，拖尾不盖牌面），见 EnsureHomeFxLayers；
        // 版本公告 < 更新弹窗 < 启动动画在最上
        extrasStatusLayer = MakeLayer(canvasRoot, "ExtrasStatus");
        // 状态栏独立子画布：时间/电量/信号 2 秒刷新、FPS 0.5 秒
        // 刷新原在根 Canvas 上连带整表重排（Hayden 开 FPS 实测
        // 时每 0.5 秒一次）；纯装饰无射线器不吃点击，层序不变
        extrasStatusLayer.gameObject.AddComponent<Canvas>();
        EnsureHomeFxLayers();
        extrasAnnounceLayer = MakeLayer(canvasRoot, "ExtrasAnnounce");
        extrasUpdateLayer = MakeLayer(canvasRoot, "ExtrasUpdate");
        extrasLaunchLayer = MakeLayer(canvasRoot, "ExtrasLaunch");
        // 浮层缓存层已强制排序 40（见 Main Awake），公告/
        // 更新/启动必须在其之上，逐层强制排序+守卫射线器
        // （子画布无射线器则层内按钮收不到点击）
        var announceCanvas =
            extrasAnnounceLayer.gameObject.AddComponent<Canvas>();
        announceCanvas.overrideSorting = true;
        announceCanvas.sortingOrder = 60;
        extrasAnnounceLayer.gameObject
            .AddComponent<GuandanGuardRaycaster>();
        var updateCanvas =
            extrasUpdateLayer.gameObject.AddComponent<Canvas>();
        updateCanvas.overrideSorting = true;
        updateCanvas.sortingOrder = 70;
        extrasUpdateLayer.gameObject
            .AddComponent<GuandanGuardRaycaster>();
        var launchCanvas =
            extrasLaunchLayer.gameObject.AddComponent<Canvas>();
        launchCanvas.overrideSorting = true;
        launchCanvas.sortingOrder = 80;
        extrasLaunchLayer.gameObject
            .AddComponent<GuandanGuardRaycaster>();
        if (overlayLayer != null)
            extrasStatusLayer.SetSiblingIndex(
                overlayLayer.GetSiblingIndex());

        // 启动期先算更新设备标识/型号（只计算+缓存，
        // 不发网络；更新检测时序不变，仍进首页 1.5 秒后）
        WarmUpdateDeviceIdentity();
        seenVersion = PlayerPrefs.GetString("seen_version", "");
        extrasWasFocused = Application.isFocused;
        extrasLastSetFps = setFps;
        extrasLastSafeM = safeM;
        extrasLastSafeH = SafeH;

        BuildStatusBar();
        RefreshStatusBar();

        // 首页先藏在启动动画后，播完静态层 0.45s 淡入上浮
        // （Godot home_enter_t：alpha + 下移 13pt easeOutCubic）
        if (homeLayer != null)
        {
            homeCanvasGroup = homeLayer.GetComponent<CanvasGroup>();
            if (homeCanvasGroup == null)
                homeCanvasGroup = homeLayer.gameObject
                    .AddComponent<CanvasGroup>();
            homeCanvasGroup.alpha = 0f;
            homeLayer.GetComponent<RectTransform>().anchoredPosition =
                new Vector2(0f, -13f);
        }
        EnsureHomeTopButtons();
        BuildLaunch();
        UpdateLaunchVisual();
        // CG 启动门：启动立即查更新（kind 3），查完无
        // 新版才显示开始游戏（见门状态机注释）
        StartGateCheck();
    }

    // 每帧调用；返回 true = 启动动画进行中，Main.Update 应直接 return
    public bool UpdateExtras(float dt)
    {
        if (!extrasInited) return false;

        // 回前台重查更新（照 _notification 的节流规则）
        bool focused = Application.isFocused;
        if (focused && !extrasWasFocused) OnExtrasAppFocus();
        extrasWasFocused = focused;

        // 安全区变化（左右横屏翻转）→ 状态栏/启动动画按新边距重排
        if (!Mathf.Approximately(safeM, extrasLastSafeM) ||
            !Mathf.Approximately(SafeH, extrasLastSafeH))
        {
            extrasLastSafeM = safeM;
            extrasLastSafeH = SafeH;
            RefreshStatusBar();
            if (!launchDone) { BuildLaunch(); UpdateLaunchVisual(); }
        }

        if (!launchDone)
        {
            // 门内任意点击恢复 CG 播放（网页自动播放
            // 策略拦带声首播时，手势内 Play 才放行）
            if (Input.GetMouseButtonDown(0))
                AotNative.ResumeLaunchVideo();
            launchT += dt;
            // 核心资源优先，非核心页面可在首页续建。
            LaunchPrebuildTick();
            if (gateEntered && GatePrebuildReady())
            {
                launchDone = true;
                // 健康确认（H1）：已进首页证明本版代码真
                // 能跑，清 Boot 未确认尝试计数（原冷启动
                // 到首页空闲打，CG 门后改在此处打）
                AotNative.MarkHotfixHealthy(
                    hotfixAppliedVersion);
                RunLog(LOG_BOOT, "CG启动门进入首页 t="
                    + Time.realtimeSinceStartup.ToString("0.0")
                    + " 启动全建(四页/牌桌发牌/局域+在线入口/房间设置/房间结算观战表情)"
                    + (LaunchPrebuildAllDone()
                        ? "全齐" : "未齐转首页续建")
                    + " 启动总长=" + launchT.ToString("0.00")
                    + "s");
                homeEnterT = 0f;
                // 进首页瞬间三帧 29/25/23ms（20:31 日志）：
                // 启动层整层销毁+首页 alpha 逐帧动画+语音
                // 预解码同帧叠加。启动层只停用不销毁（隐藏
                // 对象不绘制，留着无成本），首页 alpha 一次
                // 置 1，入场只剩上浮位移（变换不重建画布）
                AotNative.StopLaunchVideo();
                // CG 配乐停了才放行游戏 BGM，门期间不叠播；
                // 组件为空也先解持有，防 BGM 永久锁死
                GuandanSound.BgmGateHold = false;
                if (lanSound != null) lanSound.ReleaseBgmGate();
                extrasLaunchLayer.gameObject.SetActive(false);
                if (homeCanvasGroup != null
                    && homeCanvasGroup.alpha != 1f)
                    homeCanvasGroup.alpha = 1f;
                for (int i = 0; i < homeEnterGroups.Count; i++)
                    if (homeEnterGroups[i] != null
                        && homeEnterGroups[i].alpha != 1f)
                        homeEnterGroups[i].alpha = 1f;
                extrasStatusLayer.gameObject.SetActive(true);
                // 进首页才自动回座原联机房间，CG 期间不连
                // 不播对局语音；回座后局内可回大厅/退出。
                LanResumeAfterLaunch();
            }
            else
            {
                // 门内（检查/等下载/下载中/等点开始游戏）：
                // 推镜+标题渐显+状态显隐，首页不露出
                UpdateLaunchVisual();
                extrasStatusLayer.gameObject.SetActive(false);
                return true; // 门未放行：期间不跑漂浮牌/对局计时
            }
        }
        if (homeEnterT < 1f)
        {
            homeEnterSettled = false;
            homeEnterT = Mathf.Min(1f, homeEnterT + dt / 0.45f);
            float e = EaseOutCubic(homeEnterT);
            // 不再逐帧写 alpha：首页分块子画布每写一次
            // alpha 整块重建，0.45 秒淡入=54 帧全树重排，
            // 是进首页帧率一瞬间不稳的主源。alpha 已在
            // 启动结束帧一次置 1，这里只做上浮位移
            if (homeLayer != null)
            {
                if (homeRtCache == null)
                    homeRtCache =
                        homeLayer.GetComponent<RectTransform>();
                homeRtCache.anchoredPosition =
                    new Vector2(0f, -(1f - e) * 13f);
            }
        }
        else if (!homeEnterSettled)
        {
            // 入场终态只套一次，不再每帧 GetComponent+读位置
            homeEnterSettled = true;
            if (homeCanvasGroup != null &&
                homeCanvasGroup.alpha < 1f)
                homeCanvasGroup.alpha = 1f;
            for (int i = 0; i < homeEnterGroups.Count; i++)
                if (homeEnterGroups[i] != null &&
                    homeEnterGroups[i].alpha < 1f)
                    homeEnterGroups[i].alpha = 1f;
            if (homeLayer != null)
            {
                if (homeRtCache == null)
                    homeRtCache =
                        homeLayer.GetComponent<RectTransform>();
                if (!Mathf.Approximately(
                        homeRtCache.anchoredPosition.y, 0f))
                    homeRtCache.anchoredPosition = Vector2.zero;
            }
        }


        // 首页右上角按钮：BuildHome 重建后补挂、保持 homeLayer
        // 最上层（浮层打开时在 overlay 之下被压暗）
        EnsureHomeTopButtons();
        // 更新日志/开源许可浮层（重建补挂 + 开关动画）
        UpdateExtrasPage(dt);
        // 版本公告（seen_version 只弹一次）
        UpdateAnnounce(dt);

        // 状态栏：2 秒轮询一次（Godot status_poll_t）；层级在
        // overlay 之下，浮层/结算打开时被遮罩压暗，不隐藏
        statusPollT -= dt;
        if (statusPollT <= 0f)
        {
            statusPollT = 2f;
            RefreshStatusBar();
        }
        if (!extrasStatusLayer.gameObject.activeSelf)
            extrasStatusLayer.gameObject.SetActive(true);
        // FPS 开关立即刷新状态栏：设置里切换时 Main 会同步改
        // fpsText 的 activeSelf，靠 activeSelf 与 setFps 对比发现
        // 不了变化（胶囊要等 2 秒轮询），故盯 setFps 本身翻转。
        if (setFps != extrasLastSetFps)
        {
            extrasLastSetFps = setFps;
            RefreshStatusBar();
        }
        else if (fpsText != null && fpsText.gameObject.activeSelf != setFps)
            RefreshStatusBar();
        // 滚轮步长 46 建时已逐处设好（Main/Extras 三处
        // ScrollRect 创建点），原 0.5 秒全表扫描
        // GetComponentsInChildren 分配+遍历八页上千对象，
        // 浮层打开期间周期尖峰，删。

        EnsureHomeFxLayers();
        // 点按边沿帧（落下/抬起）环境动画让路：雪半层重排+
        // 9 张漂浮牌子画布重排不与按压缩放/浮层首帧抢同一
        // 帧，回首页立刻点钮当帧出反馈。累积 dt 保留、下一
        // 帧补步进，雪/漂浮速度不变（冻一帧肉眼无差）。
        bool pointerEdge = state == "home" && HomePointerEdge();
        // 让路只许连冻 3 帧：触摸边沿异常常驻时不许把
        // 雪/漂浮整组停死
        if (pointerEdge)
        {
            if (++pointerEdgeFrames > 3) pointerEdge = false;
        }
        else pointerEdgeFrames = 0;
        // 浮层过渡期（开/关动画、切主题交叉）雪+粒子让路：
        // 34 块子画布逐帧改 alpha 重排已吃满帧预算，雪半层
        // +粒子层同帧重排叠加成持续 20-24ms（20:19 日志
        // 设置打开后 18 帧）。遮罩下冻 0.34 秒肉眼无差；
        // 漂浮牌照常飘（Hayden 要求不冻）。累积 dt 保留，
        // 过渡完补步进速度不变。
        // 联机页（overlay=lan）整屏页盖住首页：雪+粒子在
        // 遮罩下继续步进只白吃渲染（22:27 日志局域/在线
        // 入口页闲置持续 22ms 帧串+292ms 大卡，脚本段全
        // 0、全渲染余），整页打开期间一并让路；漂浮牌
        // 照常飘。累积 dt 保留，关页补步进速度不变。
        bool overlayAnim = styleFadeT >= 0f
            || overlay == "lan"
            || (overlay != "" && (overlayClosing
                || overlayT < 1f))
            || (extrasPageKind != ""
                && (extrasOverlayClosing
                    || extrasOverlayT < 1f));
        // 120Hz 错帧：雪偶数帧 tick、漂浮+粒子奇数帧，
        // 原两者同为 60Hz 累积常同帧到期，尖峰帧/空帧
        // 交替（首页帧率一瞬间不稳）。60Hz 设备不分。
        bool hiHz = Application.targetFrameRate > 60;
        bool snowFrame = !hiHz
            || (Time.frameCount & 1) == 0;
        // 粒子帧: 120Hz奇数帧与雪错开; 60Hz每帧都跑
        // (旧版用 !snowFrame, 60Hz 时 snowFrame 恒 true,
        // 粒子永不更新只生不死, 网页拖尾椭圆满屏堆积)
        bool goldFrame = !hiHz
            || (Time.frameCount & 1) == 1;
        if (pointerEdge || overlayAnim || !snowFrame)
        {
            snowAccum += dt;
            if (pointerEdge) floatAccum += dt;
        }
        // 粒子奇数帧 tick（内部累积），其余帧先累积不丢 dt
        if (pointerEdge || overlayAnim || !goldFrame)
            goldAccum += dt;
        if (!pointerEdge && !overlayAnim && snowFrame)
        {
            long snowT = FrameLogEnabled ? NowTick() : 0;
            UpdateSnow(dt);
            HomeSegEnd(0, snowT);
        }
        if (!pointerEdge && !overlayAnim && goldFrame)
        {
            long goldT = FrameLogEnabled ? NowTick() : 0;
            UpdateGoldParticles(dt);
            HomeSegEnd(2, goldT);
        }
        UpdateUpdateCheck(dt);

        // 漂浮牌在浮层下继续飘（遮罩压暗即可）：原先
        // overlay 非空整组停住，浮层状态残留时看起来
        // 全部卡死，也掩盖了点不开的真因
        if (state == "home" && !pointerEdge)
        {
            long floatT = FrameLogEnabled ? NowTick() : 0;
            SyncFloatPhysics();
            // 漂浮牌 60Hz 节流：120Hz 屏原每帧写 9 张牌位置/
            // 旋转、9 个子画布逐帧重排；累积 dt 一次步进速度
            // 不变（同雪/徽章呼吸先例）。按住/拖动中不节流，
            // 高亮弹簧与粒子拖尾保持逐帧跟手。
            floatAccum += dt;
            bool held = false;
            for (int i = 0; i < floatDragRefs.Count; i++)
                if (floatDragRefs[i] != null &&
                    (floatDragRefs[i].Dragging ||
                     floatDragRefs[i].Pressed))
                { held = true; break; }
            // 漂浮奇数帧 tick 与雪错开（见上错帧注释）
            bool floatFrame = !hiHz
                || (Time.frameCount & 1) == 1;
            if (held || (floatFrame
                && floatAccum >= 1f / 60f))
            {
                float step = Mathf.Min(floatAccum, 0.05f);
                floatAccum = 0f;
                PollFloatDrag(step);
                StepFloatCardsExtras(step);
            }
            HomeSegEnd(1, floatT);
        }
        return false;
    }

    // ------------------------------------------------------------ CG 启动门
    // V1.9.3（Hayden 定版，预览 v3）：全屏国风 CG 背景
    // 缓慢推镜 + 金色标题；启动先查更新，检查中只显
    // 「正在检查更新…」、完全不显示开始游戏；有新版弹
    // 国风金边透明弹窗「发现新资源/约 X MB/立即下载」
    // 手动点才下，全程无开始游戏；下载中「正在更新资
    // 源…」+金色进度条百分比；完成只显「更新完成」+
    // 「退出游戏」，点退出重启生效（网页刷新页面）；
    // 查完无新版（含已下载待重启/坏版隔离）才显示开始
    // 游戏红金按钮，点进首页。无底部白字、无扇形牌。
    // 检查失败（断网）：先自动重试 2 轮（见
    // Main.Hotfix.cs gateAutoRetryCount），仍失败弹窗
    // 「检查失败/无法确认更新，请检查网络后重试」+
    // 重试，强制更新：不显示开始游戏、查不到不让进，
    // 只能重试到查清。更新完成（状态 3）弹窗副标题
    // 说明「请退出游戏后重新打开生效」+退出游戏。
    // 无新版（状态 4）开始按钮等预建完成（或超时上限
    // LaunchSeconds+6，同原启动动画口径）。
    // 状态机 gateState：0 检查中 1 发现新版等点下载
    // 2 下载中 3 更新完成等退出 4 无新版等点开始
    // 5 检查失败（只重试）。检查/验签/下载落盘全
    // 走 Main.Hotfix.cs kind 3 同一套逻辑，本节只管
    // 界面与回调。安全区翻转 BuildLaunch 重建界面，
    // 状态全在字段里不丢。
    private const float LaunchSeconds = 2.3f;
    private float launchT;
    private bool launchDone;
    private float homeEnterT = 1f;
    private bool homeEnterSettled;
    private RectTransform homeRtCache;
    private CanvasGroup homeCanvasGroup;
    private int gateState;
    private bool gateStarted;
    private bool gateEntered;
    private bool gateDownloadApproved;
    private long gateSizeBytes;
    private float gateFrac;
    private int gateVisualSig = -1;
    private RectTransform gateBgRt;
    private RectTransform gateVideoRt;
    private Text gateTitleShadow;
    private Text gateTitle;
    private Text gateStatusLabel;
    private readonly List<GameObject> gateDialogObjs =
        new List<GameObject>();
    private Text gateDialogTitle;
    private Text gateDialogSub;
    private readonly List<GameObject> gateBarObjs =
        new List<GameObject>();
    private Image gateBarFill;
    private Text gatePctLabel;
    private GameObject gateDownloadBtn;
    private GameObject gateExitBtn;
    private GameObject gateRetryBtn;
    private GameObject gateStartBtn;

    public bool LaunchDone { get { return launchDone; } }
    public bool LaunchActive { get { return extrasInited && !launchDone; } }

    private int readyTextures;
    private Image localTrack, localFill;
    private bool CoreReady()
    {
        return prewarmStep > PrewarmLastStep && LaunchWarmPrebuildDone()
            && readyTextures == preloadNames.Length && readyEffects == launchEffects.Length
            && lanSound != null && (!lanSound.SfxOn || lanSound.CoreSoundsReady >= GuandanSound.CoreSoundCount);
    }

    private int CorePercent()
    {
        int total = PrewarmLastStep + 1 + preloadNames.Length + launchEffects.Length
            + GuandanSound.CoreSoundCount + 1;
        int done = Mathf.Min(prewarmStep, PrewarmLastStep + 1) + readyTextures
            + readyEffects + (lanSound == null ? 0 : !lanSound.SfxOn ? GuandanSound.CoreSoundCount : lanSound.CoreSoundsReady)
            + (launchWarmDone ? 1 : 0);
        int pct = Mathf.Clamp(done * 100 / total, 0, 100);
        return LaunchPrebuildAllDone() ? pct : Mathf.Min(pct, 99);
    }

    private bool GatePrebuildReady()
    {
        // Hayden 口径：进入游戏之前全部初始化好才放行，
        // 核心资源+四页/入口页预建全齐才显开始游戏；
        // 超时上限仍保留，防异常无限卡启动
        return (CoreReady() && LaunchPrebuildAllDone())
            || launchT >= LaunchSeconds + 6f;
    }

    private void StartGateCheck()
    {
        gateStarted = true;
        gateEntered = false;
        gateAutoRetryCount = 0;
        gateDownloadApproved = false;
        gateFrac = 0f;
        if (!HotfixEnabled)
        {
            gateState = 4;
            ApplyGateVisual();
            return;
        }
        gateState = 0;
        ApplyGateVisual();
        RunLog(LOG_BOOT, "CG启动门开始检查更新");
        HotfixCheckTrigger(3);
    }

    // ---- Hotfix kind 3 回调（清单/验签/下载在 Hotfix）----
    private void GateOnFound(long totalBytes)
    {
        if (launchDone) return;
        gateSizeBytes = totalBytes;
        gateState = 1;
        RunLog(LOG_BOOT, "CG启动门发现新资源 "
            + GateSizeText());
        ApplyGateVisual();
    }

    private void GateOnProgress(float frac)
    {
        if (launchDone) return;
        gateFrac = Mathf.Clamp01(frac);
        if (gateState == 1) gateState = 2;
        ApplyGateVisual();
    }

    private void GateOnDone()
    {
        if (launchDone) return;
        gateFrac = 1f;
        gateState = 3;
        RunLog(LOG_BOOT, "CG启动门更新完成，等退出游戏");
        ApplyGateVisual();
    }

    private void GateOnReady()
    {
        if (launchDone || gateState == 3) return;
        gateState = 4;
        RunLog(LOG_BOOT, "CG启动门无新版，放行开始游戏");
        ApplyGateVisual();
    }

    private void GateOnFailed()
    {
        if (launchDone || gateState == 3) return;
        gateState = 5;
        RunLog(LOG_BOOT, "CG启动门检查失败，强制更新只重试");
        ApplyGateVisual();
    }

    private string GateSizeText()
    {
        double mb = gateSizeBytes / 1048576.0;
        if (mb >= 0.01)
            return "约 " + mb.ToString("0.00") + " MB";
        return "约 " + Mathf.Max(1,
            Mathf.RoundToInt(gateSizeBytes / 1024f)) + " KB";
    }

    private void GateDownloadClicked()
    {
        if (gateState != 1) return;
        gateFrac = 0f;
        gateState = 2;
        gateDownloadApproved = true;
        ApplyGateVisual();
    }

    private void GateRetryClicked()
    {
        if (gateState != 5) return;
        gateDownloadApproved = false;
        gateAutoRetryCount = 0; // 手动重试重新给满自动轮次
        gateFrac = 0f;
        gateState = 0;
        ApplyGateVisual();
        HotfixCheckTrigger(3);
    }

    private void GateStartClicked()
    {
        // 只有查完无新版（状态 4）能开始；检查失败
        // 强制更新不放行
        if (gateState != 4) return;
        if (!GatePrebuildReady()) return;
        // 开始点击即手势：先解锁声音（网页），进首页
        // 放行 BGM 时能直接开播，不等下一次点击
        if (lanSound != null) lanSound.StartBgm();
        gateEntered = true;
    }

    private void GateExitClicked()
    {
        if (gateState != 3) return;
        RunLog(LOG_BOOT, "CG启动门点退出游戏，重启生效");
#if UNITY_WEBGL && !UNITY_EDITOR
        // 网页版刷新页面即新版生效：同址重开（新标签或
        // 被拦截时同页跳转，见 OpenUrl.jslib）；地址读
        // 不到退回 Quit，不停在完成页
        string page = Application.absoluteURL ?? "";
        // 先停本页 CG 再开新页，防两页配乐叠播
        AotNative.StopLaunchVideo();
        if (page != "") AotNative.OpenUrl(page);
        else Application.Quit();
#else
        Application.Quit();
#endif
    }

    private void BuildLaunch()
    {
        Clear(extrasLaunchLayer);
        extrasLaunchLayer.gameObject.SetActive(true);
        gateDialogObjs.Clear();
        gateBarObjs.Clear();
        gateVisualSig = -1;

        // 全屏 CG 背景（LaunchBg，CI 由 .b64 解出 jpg）；
        // 放大一圈给缓慢推镜留边，缺图退回首页背景/藏蓝
        var bgTex = Tex("LaunchBg");
        if (bgTex == null)
        {
            string[] homeBgs = { "HomeBg1", "HomeBg2", "HomeBg4" };
            bgTex = Tex(homeBgs[Mathf.Clamp(homeBgIdx, 0, 2)]);
        }
        if (bgTex != null)
        {
            var bg = TexImage(extrasLaunchLayer, bgTex,
                W / 2f, H / 2f, W * 1.10f, H * 1.10f, true);
            gateBgRt = bg.GetComponent<RectTransform>();
        }
        else
        {
            var bgPanel = Panel(extrasLaunchLayer, W / 2f,
                H / 2f, W, H, Navy, false);
            gateBgRt = bgPanel.rectTransform;
        }
        // CG 视频层（V1.9.3 修订）：盖在图片上全屏循环
        // 播放，准备好前透明露图片兜底；与图片同尺寸
        // 同推镜。播放走 AOT 桥（VideoPlayer 不进热更
        // DLL 的 TypeRef）。安全区翻转重建时重新挂。
        var videoGo = new GameObject("LaunchCgVideo",
            typeof(RectTransform), typeof(RawImage));
        videoGo.transform.SetParent(extrasLaunchLayer, false);
        Place(videoGo, W / 2f, H / 2f, W * 1.10f, H * 1.10f);
        var videoRaw = videoGo.GetComponent<RawImage>();
        videoRaw.color = new Color(1f, 1f, 1f, 0f);
        videoRaw.raycastTarget = false;
        gateVideoRt = videoGo.GetComponent<RectTransform>();
        AotNative.PlayLaunchVideo(videoGo);

        // 全屏透明遮罩吃掉空白处点击，按钮在其上层
        var blocker = Panel(extrasLaunchLayer, W / 2f, H / 2f,
            W, H, new Color(0f, 0f, 0f, 0f), false, true);
        blocker.raycastTarget = true;

        // 金色标题（预览：顶部居中，阴影下移 3）
        gateTitleShadow = Label(extrasLaunchLayer, "一起来掼蛋",
            42, new Color(0f, 0f, 0f, 0f), W / 2f, 59f,
            460, 54);
        gateTitle = Label(extrasLaunchLayer, "一起来掼蛋", 42,
            WithA(GoldLight, 0f), W / 2f, 56f, 460, 54);

        // 检查中/加载中状态字（金奶油色带阴影，非底部白字）
        gateStatusLabel = GlassText(Label(extrasLaunchLayer,
            "正在检查更新…", 19, Cream, W / 2f,
            SafeH - 96f, 460, 26));

        localTrack = Panel(extrasLaunchLayer,W/2f,SafeH-66f,300f,10f,
            new Color(0f,0f,0f,.55f),true,false,5f);
        localFill = Panel(extrasLaunchLayer,W/2f-148f,SafeH-66f,4f,6f,Gold,true,false,3f);

        // 国风金边透明弹窗（预览居中偏下）：半透明深芯+
        // 金描边环+内细线+四角金点，内容按状态切换
        float dlgCy = SafeH * 0.55f;
        float dlgW = 436f, dlgH = 192f;
        var core = GradPanel(extrasLaunchLayer, W / 2f, dlgCy,
            dlgW - 4f, dlgH - 4f,
            new Color(0.02f, 0.10f, 0.14f, 0.38f),
            new Color(0.01f, 0.05f, 0.08f, 0.48f), 12f);
        gateDialogObjs.Add(core.gameObject);
        var edge = Panel(extrasLaunchLayer, W / 2f, dlgCy,
            dlgW, dlgH, Color.Lerp(GoldLight, GoldDark, 0.3f),
            false);
        edge.sprite = RoundedRingSprite(14f, 1.6f);
        edge.type = Image.Type.Sliced;
        gateDialogObjs.Add(edge.gameObject);
        var inner = Panel(extrasLaunchLayer, W / 2f, dlgCy,
            dlgW - 14f, dlgH - 14f,
            new Color(0.98f, 0.82f, 0.45f, 0.45f), false);
        inner.sprite = RoundedRingSprite(10f, 1f);
        inner.type = Image.Type.Sliced;
        gateDialogObjs.Add(inner.gameObject);
        foreach (var cpos in new[]
        {
            new Vector2(W / 2f - dlgW / 2f + 15f,
                dlgCy - dlgH / 2f + 15f),
            new Vector2(W / 2f + dlgW / 2f - 15f,
                dlgCy - dlgH / 2f + 15f),
            new Vector2(W / 2f - dlgW / 2f + 15f,
                dlgCy + dlgH / 2f - 15f),
            new Vector2(W / 2f + dlgW / 2f - 15f,
                dlgCy + dlgH / 2f - 15f),
        })
        {
            var dot = Panel(extrasLaunchLayer, cpos.x, cpos.y,
                5f, 5f, new Color(0.98f, 0.82f, 0.45f, 0.9f),
                true, false, 2.5f);
            gateDialogObjs.Add(dot.gameObject);
        }
        gateDialogTitle = GlassText(Label(extrasLaunchLayer, "",
            26, GoldLight, W / 2f, dlgCy - 52f, 400, 36));
        gateDialogSub = GlassText(Label(extrasLaunchLayer, "",
            17, Cream, W / 2f, dlgCy - 16f, 400, 24));
        gateDialogObjs.Add(gateDialogTitle.gameObject);
        gateDialogObjs.Add(gateDialogSub.gameObject);

        // 下载进度：金边轨道+金色填充+百分比（预览同位）
        float barCy = dlgCy + 14f;
        var track = Panel(extrasLaunchLayer, W / 2f, barCy,
            300f, 14f, new Color(0f, 0f, 0f, 0.35f),
            true, false, 7f);
        gateBarObjs.Add(track.gameObject);
        var trackEdge = Panel(extrasLaunchLayer, W / 2f, barCy,
            300f, 14f, new Color(0.98f, 0.82f, 0.45f, 0.8f),
            false);
        trackEdge.sprite = RoundedRingSprite(7f, 1.2f);
        trackEdge.type = Image.Type.Sliced;
        gateBarObjs.Add(trackEdge.gameObject);
        gateBarFill = Panel(extrasLaunchLayer, W / 2f - 148f,
            barCy, 4f, 10f, Gold, true, false, 5f);
        gateBarObjs.Add(gateBarFill.gameObject);
        gatePctLabel = GlassText(Label(extrasLaunchLayer, "0%",
            19, Cream, W / 2f, dlgCy + 46f, 200, 26));
        gateBarObjs.Add(gatePctLabel.gameObject);

        // 弹窗按钮与开始游戏：红金主按钮，固定国风不跟
        // 随设置风格（CG 门定版国风）。三弹窗钮同位按
        // 状态显一，开始游戏在底部（预览同位）。
        float btnCy = dlgCy + 42f;
        gateDownloadBtn = Btn(extrasLaunchLayer, "立即下载",
            W / 2f, btnCy, 208f, 44f, true, 20f,
            GateDownloadClicked, forceStyle: "guofeng")
            .gameObject;
        gateExitBtn = Btn(extrasLaunchLayer, "退出游戏",
            W / 2f, btnCy, 208f, 44f, true, 20f,
            GateExitClicked, forceStyle: "guofeng")
            .gameObject;
        gateRetryBtn = Btn(extrasLaunchLayer, "重试",
            W / 2f, btnCy, 208f, 44f, true, 20f,
            GateRetryClicked, forceStyle: "guofeng")
            .gameObject;
        gateStartBtn = Btn(extrasLaunchLayer, "开始游戏",
            W / 2f, SafeH - 54f, 228f, 46f, true, 21f,
            GateStartClicked, forceStyle: "guofeng")
            .gameObject;
        ApplyGateVisual();
        UpdateLaunchVisual();
    }

    // 按状态机显隐（签名不变不重写，逐帧调用无成本）；
    // 开始游戏只在无新版且预建就绪时出现；检查中/
    // 发现新版/下载中/完成/检查失败全程不显示（强制
    // 更新，查不到不让进）
    private void ApplyGateVisual()
    {
        if (gateStatusLabel == null) return;
        bool prebuildReady = GatePrebuildReady();
        int pct = gateState == 4 ? CorePercent() : Mathf.RoundToInt(gateFrac * 100f);
        int sig = gateState * 1000 + pct * 2
            + (prebuildReady ? 1 : 0);
        if (sig == gateVisualSig) return;
        gateVisualSig = sig;

        bool dialog = gateState == 1 || gateState == 2
            || gateState == 3 || gateState == 5;
        for (int i = 0; i < gateDialogObjs.Count; i++)
            SetActiveIfChanged(gateDialogObjs[i], dialog);
        for (int i = 0; i < gateBarObjs.Count; i++)
            SetActiveIfChanged(gateBarObjs[i], gateState == 2);

        string title = "", sub = "";
        if (gateState == 1)
        {
            title = "发现新资源";
            sub = GateSizeText();
        }
        else if (gateState == 2)
            title = "正在更新资源…";
        else if (gateState == 3)
        {
            title = "更新完成";
            sub = "请退出游戏后重新打开生效";
        }
        else if (gateState == 5)
        {
            title = "检查失败";
            sub = "无法确认更新，请检查网络后重试";
        }
        if (gateDialogTitle.text != title)
            gateDialogTitle.text = title;
        if (gateDialogSub.text != sub)
            gateDialogSub.text = sub;
        // 下载中标题下移贴进度条（预览：标题/条/百分比
        // 三行居中），其余状态标题+副标题+按钮三行。
        // 只改 anchoredPosition：SetRectAbs 会把 StyleText
        // 超采样缩放重置为 1、字号翻倍（胶囊同坑）
        float dlgCy = SafeH * 0.55f;
        var titlePos = new Vector2(0f, H / 2f
            - (gateState == 2
                ? dlgCy - 40f : dlgCy - 52f));
        if (gateDialogTitle.rectTransform.anchoredPosition
            != titlePos)
            gateDialogTitle.rectTransform.anchoredPosition
                = titlePos;

        if (gateState == 2)
        {
            float fw = Mathf.Max(4f, 296f * gateFrac);
            SetRectAbs(gateBarFill.rectTransform,
                W / 2f - 148f + fw / 2f, dlgCy + 14f, fw, 10f);
            string pctText = pct + "%";
            if (gatePctLabel.text != pctText)
                gatePctLabel.text = pctText;
        }

        SetActiveIfChanged(gateDownloadBtn, gateState == 1);
        SetActiveIfChanged(gateExitBtn, gateState == 3);
        SetActiveIfChanged(gateRetryBtn, gateState == 5);
        SetActiveIfChanged(gateStartBtn,
            gateState == 4 && prebuildReady);

        bool local = gateState == 4 && !prebuildReady;
        SetActiveIfChanged(localTrack.gameObject, local);
        SetActiveIfChanged(localFill.gameObject, local && pct > 0);
        if (local)
        {
            float width = 2.96f * pct;
            SetRectAbs(localFill.rectTransform,W/2f-148f+width/2f,SafeH-66f,width,6f);
        }
        bool status = gateState == 0
            || (gateState == 4 && !prebuildReady);
        SetActiveIfChanged(gateStatusLabel.gameObject, status);
        if (status)
        {
            string text = gateState == 0
                ? "正在检查更新…" : "正在加载… " + pct + "%";
            if (gateStatusLabel.text != text)
                gateStatusLabel.text = text;
        }
    }

    private void UpdateLaunchVisual()
    {
        // 缓慢推镜：16 秒 easeOut 推近约 4.5% 后停住，
        // 背景已放大 10% 不露边；标题 0.7 秒渐显
        if (gateBgRt != null)
        {
            float zoom = 1f + 0.045f * EaseOutCubic(
                Mathf.Clamp01(launchT / 16f));
            var sc = new Vector3(zoom, zoom, 1f);
            if (gateBgRt.localScale != sc)
                gateBgRt.localScale = sc;
            if (gateVideoRt != null
                && gateVideoRt.localScale != sc)
                gateVideoRt.localScale = sc;
        }
        if (gateTitle != null)
        {
            float ta = Mathf.Clamp01(launchT / 0.7f);
            var tc = WithA(GoldLight, ta);
            if (gateTitle.color != tc)
            {
                gateTitle.color = tc;
                gateTitleShadow.color =
                    new Color(0f, 0f, 0f, 0.6f * ta);
            }
        }
        // 预建就绪/进度变化时刷新显隐（签名守卫）
        ApplyGateVisual();
    }
    // ------------------------------------------------------------ 状态栏
    // 照 _draw_status_bar：左上胶囊（黑 0.45 金边 0.35 圆角 12，
    // 内边距横 10 竖 4，位置 safe_m+12 / top 6，高 24），
    // 时间 13 不加粗 + WiFi 图标/文字 11.5 + 电量百分比 11.5/
    // 电池图标 24×12（圆角 3.5 透明底奶油描边、填充圆角 2、
    // 闪电 5×9），间距 7；帧率胶囊排在它右侧。
    // 网页版不显示电量段（胶囊宽度自适应），与 Godot 一致。
    private float statusPollT;
    private string statusBarSig;
    private Image statusCapsuleBorder;
    private Image statusCapsuleCore;
    private Text statusTimeText;
    private Image statusWifiIcon;
    private Image statusWifiSlash;
    private Text statusNetText;
    private Text statusBattText;
    private Image statusBattBorder;
    private Image statusBattCore;
    private Image statusBattFill;
    private Image statusBattCap;
    private Image statusBattBolt;
    private Image statusFpsPill;
    private Image statusLatencyPill;
    private Image statusLatencyDot;
    private Text statusLatencyText;
    private Sprite wifiSprite;
    private Sprite boltSprite;

    private Image StatusImage(float radius)
    {
        var go = new GameObject("StatusImg", typeof(RectTransform),
            typeof(Image));
        go.transform.SetParent(extrasStatusLayer, false);
        var img = go.GetComponent<Image>();
        img.sprite = RoundedSprite(radius);
        img.type = Image.Type.Sliced;
        img.raycastTarget = false;
        return img;
    }

    private Image StatusSpriteImage(Sprite sprite)
    {
        var go = new GameObject("StatusImg", typeof(RectTransform),
            typeof(Image));
        go.transform.SetParent(extrasStatusLayer, false);
        var img = go.GetComponent<Image>();
        img.sprite = sprite;
        img.type = Image.Type.Simple;
        img.raycastTarget = false;
        return img;
    }

    // 状态栏文字重排：Label 是 2 倍字号 + 0.5 缩放，Place 后
    // sizeDelta 须乘 2 才是目标视觉尺寸
    private static void PlaceStatusText(Text t, float cx, float cy,
        float w, float h)
    {
        Place(t.gameObject, cx, cy, w, h);
        float inv = 1f / Mathf.Max(0.01f,
            t.transform.localScale.x);
        t.GetComponent<RectTransform>().sizeDelta =
            new Vector2(w * inv, h * inv);
    }

    private void BuildStatusBar()
    {
        Clear(extrasStatusLayer);
        wifiSprite = MakeWifiSprite();
        boltSprite = MakeBoltSprite();
        statusCapsuleBorder = StatusImage(12f);
        statusCapsuleCore = StatusImage(12f);
        statusTimeText = Label(extrasStatusLayer, "", 13, Cream, 0, 0,
            60, 20);
        statusWifiIcon = StatusSpriteImage(wifiSprite);
        statusWifiSlash = StatusSpriteImage(null);
        statusNetText = Label(extrasStatusLayer, "", 11.5f, Cream,
            0, 0, 60, 18);
        statusBattText = Label(extrasStatusLayer, "", 11.5f, Cream,
            0, 0, 50, 18);
        statusBattBorder = StatusImage(3.5f);
        statusBattCore = StatusImage(2.5f);
        statusBattFill = StatusImage(2f);
        statusBattCap = StatusImage(1f);
        statusBattBolt = StatusSpriteImage(boltSprite);
        statusFpsPill = StatusImage(11f);
        statusLatencyPill = StatusImage(11f);
        statusLatencyDot = StatusSpriteImage(null);
        statusLatencyDot.sprite = circleSprite;
        statusLatencyText = Label(extrasStatusLayer, "", 12,
            Color.white, 0, 0, 60, 20);
        statusLatencyText.alignment = TextAnchor.MiddleLeft;
        // FPS 文字原本在 toastLayer 左上角会与胶囊重叠，挪进状态栏层，
        // 由 RefreshStatusBar 排到胶囊右侧（Main.Update 只改它的 text）
        if (fpsText != null)
        {
            fpsText.transform.SetParent(extrasStatusLayer, false);
            fpsText.fontSize = TextFontSize(12f);
            fpsText.transform.localScale = new Vector3(
                TextBaseScale(12f), TextBaseScale(12f), 1f);
            fpsText.color = GoldLight;
            fpsText.alignment = TextAnchor.MiddleCenter;
        }
    }

    private void RefreshStatusBar()
    {
        if (extrasStatusLayer == null || statusCapsuleBorder == null)
            return;
        var now = DateTime.Now;
        string timeTxt = string.Format("{0:D2}:{1:D2}", now.Hour, now.Minute);
        var reach = Application.internetReachability;
        bool online = reach != NetworkReachability.NotReachable;
        string netTxt = reach == NetworkReachability.ReachableViaLocalAreaNetwork
            ? ""
            : reach == NetworkReachability.ReachableViaCarrierDataNetwork
                ? CarrierTechText() : "无网络";
        // 真实电量：batteryLevel 0..1，-1 = 未知（只画外框不造假）
        float level = SystemInfo.batteryLevel;
        int battPercent = level < 0f ? -1
            : Mathf.Clamp(Mathf.RoundToInt(level * 100f), 0, 100);
        bool charging = SystemInfo.batteryStatus == BatteryStatus.Charging ||
                        SystemInfo.batteryStatus == BatteryStatus.Full;
        bool showBatt = !IsWebExtras();
        string battTxt = battPercent >= 0 ? battPercent + "%" : "";
        var cream = WithA(Cream, 0.95f);

        float timeW = MeasureText(timeTxt, 13f);
        float netW = MeasureText(netTxt, 11.5f);
        float battW = battTxt == "" ? 0f
            : MeasureText(battTxt, 11.5f);
        bool showWifiIcon =
            reach == NetworkReachability.ReachableViaLocalAreaNetwork;
        float w = 20f + timeW + 7f
            + (showWifiIcon ? 13f + 3f : 0f) + netW;
        if (showBatt)
            w += 7f + (battTxt == "" ? 0f : battW + 3f) + 24f + 1f + 2f;
        // 延迟显示（V1.7 心跳 pong 往返）：在线房间（含
        // 只有自己+AI，客人连接在）与已连接的局域网对局
        // 显示；本地单机 State=idle 不显示；局域网房主
        // 独自+AI 无客人连接、LatencyMs=-1 也不显示
        bool showLatency = lan != null && lan.State != "idle"
            && lan.LatencyMs >= 0;
        string latencyTxt = showLatency ? lan.LatencyMs + "ms" : "";
        float latencyW = showLatency
            ? MeasureText(latencyTxt, 11.5f) : 0f;
        if (showLatency)
            w += 8f + 8f + 4f + latencyW;
        // 签名跳过：2 秒轮询内容没变时不整排 Place/上色/写
        // 文字标脏状态栏子画布（时间分钟、电量、网络、延迟、
        // 安全区、FPS 胶囊任一变化才重排，画面不变）
        string sig = timeTxt + "|" + netTxt + "|" + battPercent +
            "|" + charging + "|" + showWifiIcon + "|" +
            latencyTxt + "|" + Mathf.RoundToInt(safeM * 2f) +
            "|" + setFps + "|" +
            (setFps && fpsText != null ? fpsText.text : "");
        if (sig == statusBarSig) return;
        statusBarSig = sig;
        float rx = safeM + 12f;
        float cy = 6f + 12f;

        Place(statusCapsuleBorder.gameObject, rx + w / 2f, cy, w, 24f);
        statusCapsuleBorder.color = WithA(Gold, 0.35f);
        Place(statusCapsuleCore.gameObject, rx + w / 2f, cy, w - 2f, 22f);
        statusCapsuleCore.color = new Color(0f, 0f, 0f, 0.45f);

        float x = rx + 10f;
        statusTimeText.text = timeTxt;
        statusTimeText.color = cream;
        PlaceStatusText(statusTimeText, x + timeW / 2f, cy,
            timeW + 4f, 20f);
        x += timeW + 7f;

        statusWifiIcon.gameObject.SetActive(showWifiIcon);
        Place(statusWifiIcon.gameObject, x + 6.5f, cy, 13f, 13f);
        statusWifiIcon.color = cream;
        // 无网络斜杠：(x, cy+5) → (x+13, cy-5)
        Place(statusWifiSlash.gameObject, x + 6.5f, cy, 16.4f, 1.4f);
        statusWifiSlash.color = cream;
        statusWifiSlash.transform.localRotation =
            Quaternion.Euler(0f, 0f, 37.6f);
        statusWifiSlash.gameObject.SetActive(false);
        if (showWifiIcon) x += 13f + 3f;

        statusNetText.text = netTxt;
        statusNetText.color = cream;
        PlaceStatusText(statusNetText, x + netW / 2f, cy,
            netW + 4f, 18f);
        x += netW;

        bool battVisible = showBatt;
        statusBattText.gameObject.SetActive(battVisible && battTxt != "");
        statusBattBorder.gameObject.SetActive(battVisible);
        statusBattCore.gameObject.SetActive(battVisible);
        statusBattFill.gameObject.SetActive(battVisible && battPercent > 0);
        statusBattCap.gameObject.SetActive(battVisible);
        statusBattBolt.gameObject.SetActive(battVisible && charging);
        if (showBatt)
        {
            x += 7f;
            if (battTxt != "")
            {
                statusBattText.text = battTxt;
                statusBattText.color = cream;
                PlaceStatusText(statusBattText, x + battW / 2f, cy,
                    battW + 4f, 18f);
                x += battW + 3f;
            }
            // 电池图标照 iOS：外框 24×12，填充宽 20×电量高 8 左内边 2，
            // 低电量（≤20 且未充电）红、正常绿，充电叠白色闪电，
            // 正极小凸起 2×5
            Place(statusBattBorder.gameObject, x + 12f, cy, 24f, 12f);
            statusBattBorder.color = WithA(Cream, 0.8f);
            // 透明底：芯全透明，只露奶油描边（照 Godot 空心外框）
            Place(statusBattCore.gameObject, x + 12f, cy, 22f, 10f);
            statusBattCore.color = new Color(0f, 0f, 0f, 0f);
            if (battPercent > 0)
            {
                float fillW = 20f * battPercent / 100f;
                Place(statusBattFill.gameObject, x + 2f + fillW / 2f, cy,
                    fillW, 8f);
                bool low = battPercent <= 20 && !charging;
                statusBattFill.color = low
                    ? Color.red : new Color(0.35f, 0.85f, 0.45f);
            }
            // 闪电多边形占纹理 5/10 宽、9/10 高，贴 10×10 得 5×9
            Place(statusBattBolt.gameObject, x + 12f, cy, 10f, 10f);
            statusBattBolt.color = Color.white;
            Place(statusBattCap.gameObject, x + 26f, cy, 2f, 5f);
            statusBattCap.color = WithA(Cream, 0.8f);
            x += 24f + 1f + 2f;
        }

        // 联机延迟放状态胶囊里面（电量右侧）：圆点+毫秒
        statusLatencyPill.gameObject.SetActive(false);
        statusLatencyDot.gameObject.SetActive(showLatency);
        statusLatencyText.gameObject.SetActive(showLatency);
        if (showLatency)
        {
            int ms = lan.LatencyMs;
            x += 8f;
            Place(statusLatencyDot.gameObject, x + 4f, cy, 8f, 8f);
            statusLatencyDot.color = ms < 80
                ? new Color(0.45f, 0.95f, 0.55f)
                : ms < 200 ? GoldLight
                : new Color(1f, 0.45f, 0.4f);
            x += 8f + 4f;
            statusLatencyText.text = latencyTxt;
            statusLatencyText.fontSize = TextFontSize(11.5f);
            statusLatencyText.transform.localScale = new Vector3(
                TextBaseScale(11.5f), TextBaseScale(11.5f), 1f);
            PlaceStatusText(statusLatencyText, x + latencyW / 2f, cy,
                latencyW + 4f, 18f);
        }

        // 帧率胶囊排状态栏右侧（照 _draw_status_bar 末段）
        bool showFps = setFps && fpsText != null;
        statusFpsPill.gameObject.SetActive(showFps);
        if (fpsText != null)
            fpsText.gameObject.SetActive(showFps);
        if (showFps)
        {
            string ft = string.IsNullOrEmpty(fpsText.text)
                ? "60 FPS" : fpsText.text;
            float fw = MeasureText(ft, 12f) + 16f;
            float fx = rx + w + 8f;
            Place(statusFpsPill.gameObject, fx + fw / 2f, 6f + 11f, fw, 22f);
            statusFpsPill.color = new Color(0f, 0f, 0f, 0.45f);
            PlaceStatusText(fpsText, fx + fw / 2f, 6f + 11f, fw,
                20f);
        }

    }

    // WiFi 图标照 _icon("wifi")：三段弧（半径 3.5/6.7/9.9，线宽 1.7，
    // 圆心在图标下部）+ 圆点，4 倍尺寸生成白色纹理后染色
    private static Sprite MakeWifiSprite()
    {
        const int size = 52;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        float u = size / 16f;
        float cxp = size / 2f;
        float cyp = size / 2f - 4.5f * u; // 纹理 y 向上，圆心偏下
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = x + 0.5f - cxp;
            float dy = y + 0.5f - cyp;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float a = 0f;
            if (d <= 1.6f * u + 0.5f)
                a = Mathf.Clamp01(1.6f * u - d + 0.5f);
            // 弧在圆心上方 ±约 50°（Godot PI*1.22..PI*1.78，y 向下）
            if (dy > 0f && Mathf.Abs(dx) <= dy * 1.25f)
            {
                for (int i = 0; i < 3; i++)
                {
                    float rr = (3.5f + i * 3.2f) * u;
                    float half = 0.85f * u;
                    a = Mathf.Max(a,
                        Mathf.Clamp01(half - Mathf.Abs(d - rr) + 0.5f));
                }
            }
            px[y * size + x] = new Color(1f, 1f, 1f, a);
        }
        tex.SetPixels(px);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f);
    }

    // 充电闪电照 _draw_status_bar 的多边形（相对中心坐标，y 向下）
    private static Sprite MakeBoltSprite()
    {
        const int size = 36;
        float[][] poly =
        {
            new[] { 1.5f, -4.5f }, new[] { -2.5f, 0.5f },
            new[] { -0.2f, 0.5f }, new[] { -1.5f, 4.5f },
            new[] { 2.5f, -0.5f }, new[] { 0.2f, -0.5f },
        };
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        float scale = size / 10f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float pxp = (x + 0.5f - size / 2f) / scale;
            float pyp = (size / 2f - y - 0.5f) / scale; // 转 y 向下
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                float xi = poly[i][0], yi = poly[i][1];
                float xj = poly[j][0], yj = poly[j][1];
                if ((yi > pyp) != (yj > pyp) &&
                    pxp < (xj - xi) * (pyp - yi) / (yj - yi) + xi)
                    inside = !inside;
            }
            px[y * size + x] = new Color(1f, 1f, 1f, inside ? 1f : 0f);
        }
        tex.SetPixels(px);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f);
    }

    // ------------------------------------------------------------ 更新检测
    // 多源并行查 version-unity.json，取最高版本判定。
    // 2026-12-14 实测 jsDelivr 分支缓存会返回旧版本号（V1.0 检
    // 测不到 V1.1），故不能先到先得：必须等全部源回来（或
    // 各自 6 秒硬超时）、取最高版本再判定，先回的源报 V1.6、
    // 后回的源报 V1.7 时以 V1.7 为准。同版本取源序靠前者
    // （服务器优先）。代价是手动检查最坏等满 6 秒。
    // 2026-12-15 朋友 V1.1 手动检查一直「检查中」：旧版两源串
    // 行、各 15 秒超时、全失败再重试 3 轮，最坏要等近 3 分钟，
    // 且 raw.githubusercontent 国内常连不上。现改为多源并行
    // （服务器 + jsDelivr 三个 CDN 节点 + statically + gh-proxy 国内镜像
    // + raw 兜底，均已实测返回当前 version-unity.json）、每源
    // 6 秒硬超时（到点主动 Abort，不只靠 req.timeout，防 DNS
    // 挂死）。V1.6 提速：IP 源排第一（域名国内直连被拦时不
    // 干等域名）、自动与手动都只查一轮就出结果（删掉自动
    // 5/15 秒重试等待，旧最坏约 38 秒），单轮硬上限 6 秒；
    // 不提前判定：等全部源回来取最高版（服务器先回旧版、
    // 镜像迟到新版不丢弃），或 6 秒硬上限。手动检查可立即打断
    // 正在跑的自动轮次。最坏手动/自动均约 6 秒出结果（不含
    // 进首页后 1.5 秒的自动触发延迟），不再长时间「检查中」；
    // 自动一轮全失败静默报 failed，回前台 60 秒节流会再查。
    // 自动检测进首页 1.5 秒后后台查、有新版每次冷启动都弹
    // （本次启动内只弹一次，回前台重查不重复弹），手动检查
    // 照样弹；回前台 60 秒节流重查。只跳转下载页，不热更新。
    // Unity 版自己的版本文件 version-unity.json（与 Godot 版
    // version.json 分开，版本号线独立：Unity 从 V1.0 起）。
    // V1.5 起并行加 Hayden 服务器 /api/version：响应字段与
    // version-unity.json 一致（version/notes/url/apk/ipa，
    // 另带 updated_at 解析忽略），维护页发布新版后 App 直接
    // 收到，不再只靠 GitHub 版本文件。服务器 /api/ 带跨站
    // 允许头（Access-Control-Allow-Origin: *）。网页版仍不
    // 检测/不弹窗（刷新即最新），只静默上报一次版本+型号
    // 到后台（UpdateWebPingRoutine）。
    // 源序即优先级：服务器两源（IP/域名，同一后端，地址走
    // ServerConfig 远程配置）在前，其后 GitHub 镜像源。
    // IP 仍在打包明文例外名单内时 IP 源第一（域名国内直连
    // 被拦、开代理才通，IP 直连不依赖 DNS/备案拦截）；
    // 远程换新 IP 后域名源第一、IP 源第二（新 IP http 会被
    // 系统明文例外拦，排前面只会白等）。同版本取源序靠前者。
    private static readonly string[] UpdateMirrorSources =
    {
        "https://cdn.jsdelivr.net/gh/qianboss1337/guan-dan-unity@main/version-unity.json",
        "https://fastly.jsdelivr.net/gh/qianboss1337/guan-dan-unity@main/version-unity.json",
        "https://gcore.jsdelivr.net/gh/qianboss1337/guan-dan-unity@main/version-unity.json",
        "https://cdn.statically.io/gh/qianboss1337/guan-dan-unity/main/version-unity.json",
        "https://gh-proxy.com/https://raw.githubusercontent.com/qianboss1337/guan-dan-unity/main/version-unity.json",
        "https://raw.githubusercontent.com/qianboss1337/guan-dan-unity/main/version-unity.json",
    };
    private static string[] BuildUpdateSources()
    {
        string ip = ServerConfig.HttpIpBase() + "/api/version";
        string dom = ServerConfig.HttpsDomainBase()
            + "/api/version";
        var list = new List<string>();
        if (ServerConfig.IpCleartextAllowed)
        {
            list.Add(ip);
            list.Add(dom);
        }
        else
        {
            list.Add(dom);
            list.Add(ip);
        }
        list.AddRange(UpdateMirrorSources);
        return list.ToArray();
    }
    // 源组（服务器地址多源确认用）：服务器两源同一后端算
    // 一组，jsDelivr 三节点算一组，其余镜像各一组。同一
    // 地址拿到 ≥2 组才算确认，单个镜像被篡改改不动地址。
    private static string UpdateSourceGroup(int sourceIdx)
    {
        if (sourceIdx < UpdateServerSourceCount) return "server";
        if (sourceIdx <= 4) return "jsdelivr";
        if (sourceIdx == 5) return "statically";
        if (sourceIdx == 6) return "gh-proxy";
        return "raw";
    }
    // 下载/手动下载域名白名单（更新源下发的 apk/ipa/url 字段
    // 逐个校验，不在名单内一律丢弃退回拼装地址，防版本文件
    // 被篡改后把用户引到任意站点下包）：
    //   当前服务器域名/IP  ServerConfig 远程配置动态扩展
    //     （换机后新地址自动进白名单，旧地址自动退出；
    //     地址本身须多源确认才生效，见 ServerConfig）
    //   github.com / raw.githubusercontent.com /
    //   objects.githubusercontent.com /
    //   release-assets.githubusercontent.com  GitHub 系
    //   cdn/fastly/gcore.jsdelivr.net、cdn.statically.io、
    //   gh-proxy.com  现有镜像源域名
    // 协议只认 https；唯一例外当前服务器 IP 可 http（IP 直连
    // 无证书，安卓安装有签名校验兜底）。白名单动态扩展不
    // 放松包校验：apk/ipa 的 sha256 仍强制，缺失/不符拒下。
    private static readonly string[] UpdateHostWhitelist =
    {
        "github.com",
        "raw.githubusercontent.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "cdn.jsdelivr.net",
        "fastly.jsdelivr.net",
        "gcore.jsdelivr.net",
        "cdn.statically.io",
        "gh-proxy.com",
    };
    private const long UpdatePkgMinBytes = 10L * 1024 * 1024;
    private const long UpdatePkgMaxBytes = 512L * 1024 * 1024;
    // 检查更新等小响应上限：版本 JSON 正常几 KB，超限即
    // 中止丢弃，防异常源塞大响应吃内存
    private const long UpdateJsonMaxBytes = 256L * 1024;
    private const float UpdateTimeout = 6f; // 单轮硬上限（秒）
    // 不做提前判定（原 V1.6 宽限逻辑已删）：服务器先回
    // 旧版、镜像迟到新版会被丢弃，违多源取最高；等全部
    // 源回来或 6 秒硬上限判定（见 UpdateRoundWatchdog）。
    private const int UpdateServerSourceCount = 2; // IP + 域名
    private const string UpdateFallbackUrl =
        "https://github.com/qianboss1337/guan-dan-unity/releases/latest";

    private bool updatePromptedThisLaunch; // 本次冷启动已弹/待弹更新弹窗
    private bool updateChecked;
    private float updateWait;
    private bool updatePending;
    private bool updateShow;
    private float updateT;
    private string updateTag = "";
    private string updateNotes = "";
    private string updateUrl = "";
    private string updateApkUrl = "";
    private string updateIpaUrl = "";
    private string updateApkSha256 = ""; // 必填强校验，缺失不下包
    private string updateIpaSha256 = "";
    private bool updateDownloading;
    private bool updateDlCancel; // 用户点取消下载（保留 .part 可续）
    private float updateDlProgress; // 0..1，-1 表示未知总量
    private string updateDlStatus = "";
    private Text updateDlLabel;
    private Image updateDlBarFill;
    private float updateDlBarX, updateDlBarY, updateDlBarW;
    private bool updateInflight;
    private bool updateManual;
    private bool updateWebPingSent; // 网页版静默上报只发一次
    private int updateGen;      // 轮次号：新一轮/已判定后旧回调作废
    private int updatePendingSources;  // 本轮还没回来的源数
    private int updateRespondedSources; // 本轮已回应的源数
    private float updateRoundStart;   // 本轮开始时刻
    private readonly List<UnityWebRequest> updateActiveReqs =
        new List<UnityWebRequest>();
    private UpdateVersionData updateBestData; // 本轮各源中版本最高的一份
    // 本轮各源下发的服务器地址候选（host|port|domain ->
    // 源组集合 + 最高版本 tag），判定后多源确认再应用
    private readonly Dictionary<string, HashSet<string>>
        updateServerGroups =
            new Dictionary<string, HashSet<string>>();
    private readonly Dictionary<string, string> updateServerTags =
        new Dictionary<string, string>();
    private int updateBestSourceIdx = int.MaxValue; // 同版本取源序靠前
    private string updateStatus = ""; // checking / latest / failed / newer
    private double updateLastStart;   // Time.realtimeSinceStartup
    private string extrasSettingsStatusSeen = "";
    private GameObject updatePromptRoot;
    private float updateNotesScroll; // 弹窗日志滚动位置（重建保留）
    private Image updateDim;
    private CanvasGroup updatePromptGroup;
    // 更新弹窗骨架常驻：容器/遮罩/内容段启动建好，下载
    // 状态变化只原地刷新状态行/进度/按钮文案（原 13 处
    // 状态变化整窗重建）；内容段仅风格/尺寸/版本/日志变重建
    private Transform updateSeg;
    private string updateSegSig;
    private Image updateDlTrack;
    private Text updateDlBtnLabel;

    public string UpdateCheckStatus { get { return updateStatus; } }
    public string UpdateCheckTag { get { return updateTag; } }

    [Serializable]
    public class UpdateVersionData
    {
        public string version;
        public string notes;
        public string url;
        public string apk; // 安卓包直链（应用内下载，可相对路径）
        public string ipa; // iOS 包直链（应用内下载存文件，可相对路径）
        public string apk_sha256; // 必填：缺失拒绝应用内下载（只许手动下载）
        public string ipa_sha256;
        public string tag_name; // 兼容 GitHub API 格式字段（仅解析，不请求）
        public string body;
        public string html_url;
        // 服务器地址远程下发（V1.7，可选）：旧文件无此字段
        // 时为 null，用 ServerConfig 默认/上次生效值
        public UpdateServerField server;
    }

    [Serializable]
    public class UpdateServerField
    {
        public string host;   // 公网 IPv4 字面量
        public int port;      // 80/443/1024-65535
        public string domain; // https/wss 域名
    }

    private static int[] VersionParts(string v)
    {
        if (v == null) v = "";
        v = v.Trim();
        if (v.StartsWith("V") || v.StartsWith("v")) v = v.Substring(1);
        string[] parts = v.Split('.');
        var outParts = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            // 照 GDScript int()：取前导整数，无数字为 0
            string s = parts[i].Trim();
            int j = 0;
            if (j < s.Length && (s[j] == '-' || s[j] == '+')) j++;
            int start = j;
            while (j < s.Length && char.IsDigit(s[j])) j++;
            int val = 0;
            if (j > start)
                int.TryParse(s.Substring(0, j), out val);
            outParts[i] = val;
        }
        return outParts;
    }

    // tag 高于 other 返回正数，相等 0，低于负数
    private static int CompareVersions(string tag, string other)
    {
        int[] a = VersionParts(tag);
        int[] b = VersionParts(other);
        for (int i = 0; i < Mathf.Max(a.Length, b.Length); i++)
        {
            int x = i < a.Length ? a[i] : 0;
            int y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y ? 1 : -1;
        }
        return 0;
    }

    public static bool IsNewerVersion(string tag)
    {
        return CompareVersions(tag, AppVersion) > 0;
    }

    private void OnExtrasAppFocus()
    {
        // 本会话还没查过时不抢跑，交给进首页 1.5 秒自动检测
        if (IsWebExtras() || !updateChecked || updateInflight ||
            updateShow || updatePending)
            return;
        if (Time.realtimeSinceStartup - updateLastStart < 60.0)
            return;
        CheckForUpdateExtras(false);
    }

    private void UpdateUpdateCheck(float dt)
    {
        // 网页版：不查更新、不弹窗（刷新即最新），只在进首页后
        // 静默上报一次版本+型号到后台（见 UpdateWebPingRoutine）
        if (IsWebExtras() && !updateWebPingSent && launchDone &&
            state == "home")
        {
            updateWebPingSent = true;
            StartCoroutine(UpdateWebPingRoutine());
        }
        // 自动检测：只 App 版，进首页（启动动画播完）1.5 秒后查
        if (!IsWebExtras() && !updateChecked && launchDone &&
            state == "home" && Screen.width > Screen.height)
        {
            updateWait += dt;
            if (updateWait >= 1.5f)
            {
                updateChecked = true;
                CheckForUpdateExtras(false);
            }
        }
        // 有新版待提示：等回到首页且无浮层再弹（手动检查在设置页
        // 查到新版时，关掉设置后弹出，与 Godot 一致）
        if (updatePending && !updateShow && !announceShow &&
            overlay == "" && state == "home" &&
            Screen.width > Screen.height)
        {
            updatePending = false;
            updateShow = true;
            updateT = 0f;
            long openT = FrameLogEnabled ? NowTick() : 0;
            BuildUpdatePrompt();
            if (FrameLogEnabled)
            {
                LogOverlayVisual("更新弹窗", "同步建成",
                    updatePromptRoot, updatePromptGroup, updateDim,
                    null, GlassDimAlpha, GlassCoreAlpha,
                    TickMs(openT, NowTick()));
                ArmOverlayVisible("更新弹窗", updatePromptRoot,
                    updatePromptGroup, updateDim);
            }
        }
        if (updateShow)
        {
            updateT = Mathf.Min(1f, updateT + dt / 0.45f);
            ApplyUpdatePromptAnim();
        }
        // 设置页打开期间状态变化 → 检查更新行原地同步
        // 文案（签名已不含状态，不再整页重建）
        if (overlay == "settings")
        {
            if (updateStatus != extrasSettingsStatusSeen)
            {
                extrasSettingsStatusSeen = updateStatus;
                OverlayCache setCache;
                SyncSettingsControls(
                    overlayCaches.TryGetValue("settings",
                        out setCache) ? setCache : null);
            }
        }
        else
        {
            extrasSettingsStatusSeen = updateStatus;
        }
    }

    private void CheckForUpdateExtras(bool manual)
    {
        if (IsWebExtras()) return; // 网页版不检测（只静默上报）
        if (!manual && updateInflight) return;
        if (manual && updateInflight && updateManual)
            return; // 手动轮次已在跑，重复点按不重启计时
        // 手动检查立即接管：作废正在跑的自动轮次并中止其
        // 请求，马上新开手动轮次，不等自动轮次跑完。V1.6 起
        // 自动也不再有重试等待，一轮（≤6 秒）必出结果。
        if (manual) AbortUpdateRound();
        updateManual = manual;
        updateStatus = "checking";
        updateLastStart = Time.realtimeSinceStartup;
        StartUpdateRound();
    }

    // 作废当前轮次并中止在途请求；旧协程靠 gen 不符自行
    // 退出且不触碰新轮次的 pending 计数
    private void AbortUpdateRound()
    {
        updateGen++;
        updateInflight = false;
        updatePendingSources = 0;
        updateBestData = null;
        var reqs = new List<UnityWebRequest>(updateActiveReqs);
        foreach (var r in reqs)
        {
            try { r.Abort(); } catch (Exception) { }
        }
    }

    // 一轮并行查询：各源同时发，等全部回来（或各自超时）取
    // 最高版本判定，不先到先得；同版本取源序靠前者
    private void StartUpdateRound()
    {
        updateGen++;
        int gen = updateGen;
        updateBestData = null;
        updateBestSourceIdx = int.MaxValue;
        updateServerGroups.Clear();
        updateServerTags.Clear();
        string[] sources = BuildUpdateSources();
        updatePendingSources = sources.Length;
        updateRespondedSources = 0;
        updateRoundStart = Time.realtimeSinceStartup;
        updateInflight = true;
        StartCoroutine(UpdateRoundWatchdog(gen));
        string stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            .ToString();
        for (int i = 0; i < sources.Length; i++)
        {
            // 加时间戳防 CDN/中间缓存返回旧版本（jsDelivr 分支
            // 缓存忽略参数，靠多源取最高兜底）
            StartCoroutine(UpdateRequestRoutine(gen, i,
                sources[i] + "?t=" + stamp));
        }
    }

    // 轮次看门狗：单轮硬上限 6 秒必出结果。不做提前
    // 判定：服务器先回的可能是旧版（仍高于当前版时
    // 旧逻辑宽限 0.8 秒就定案），镜像迟到的更高版会被
    // gen 作废丢弃，违多源取最高。等全部源回来（
    // UpdateRequestRoutine 计数归零判定）或 6 秒硬上限，
    // 慢源最坏只拖满一轮上限。
    private IEnumerator UpdateRoundWatchdog(int gen)
    {
        while (gen == updateGen && updateInflight)
        {
            float now = Time.realtimeSinceStartup;
            float elapsed = now - updateRoundStart;
            if (elapsed >= UpdateTimeout)
            {
                FinishUpdateRound(gen);
                yield break;
            }
            yield return null;
        }
    }

    // 本轮判定（全部回来 / 硬超时共用，幂等）：
    // 先作废 gen 并中止在途请求，再按已有最高版判定；
    // 无合法结果直接报失败（一轮定案，不重试等待）
    private void FinishUpdateRound(int gen)
    {
        if (gen != updateGen || !updateInflight) return;
        RunLog(LOG_BACKEND, "更新检查完成 耗时="
            + ((Time.realtimeSinceStartup - updateRoundStart) * 1000f)
                .ToString("0") + "ms 回应源=" + updateRespondedSources
            + " 结果=" + (updateBestData != null
                ? ParseUpdateTag(updateBestData) : "无合法结果")
            + " 服务器=" + ServerConfig.Host + ":"
            + ServerConfig.Port);
        UpdateVersionData best = updateBestData;
        AbortUpdateRound();
        ApplyServerCandidates();
        if (best != null) HandleUpdateData(best);
        else UpdateRoundFailed();
    }

    // 服务器地址候选定案：取源组数最多的地址（同组数取
    // 版本 tag 高者，再同则优先与当前生效一致者，避免
    // 镜像缓存新旧混杂时来回横跳）；≥2 组算确认，单组
    // 交 ServerConfig 两轮确认。校验在记录时已做。
    private void ApplyServerCandidates()
    {
        if (updateServerGroups.Count == 0) return;
        string bestKey = null;
        int bestGroups = -1;
        string bestTag = "";
        string currentKey = ServerConfig.Host + "|"
            + ServerConfig.Port + "|" + ServerConfig.Domain;
        foreach (var kv in updateServerGroups)
        {
            string tag;
            updateServerTags.TryGetValue(kv.Key, out tag);
            tag = tag ?? "";
            bool better = kv.Value.Count > bestGroups
                || (kv.Value.Count == bestGroups
                    && (CompareVersions(tag, bestTag) > 0
                        || (CompareVersions(tag, bestTag) == 0
                            && kv.Key == currentKey
                            && bestKey != currentKey)));
            if (better)
            {
                bestKey = kv.Key;
                bestGroups = kv.Value.Count;
                bestTag = tag;
            }
        }
        updateServerGroups.Clear();
        updateServerTags.Clear();
        if (bestKey == null) return;
        string[] parts = bestKey.Split('|');
        int port;
        if (parts.Length != 3
            || !int.TryParse(parts[1], out port)) return;
        ServerConfig.ApplyCandidate(parts[0], port, parts[2],
            bestGroups >= 2);
    }

    // 记录一个源下发的服务器地址候选（格式校验不过整份
    // 丢弃，不影响该源的版本判定）
    private void NoteServerCandidate(UpdateVersionData data,
        int sourceIdx)
    {
        if (data == null || data.server == null) return;
        string host = (data.server.host ?? "").Trim();
        string domain = (data.server.domain ?? "").Trim()
            .ToLowerInvariant();
        int port = data.server.port;
        if (!ServerConfig.IsValid(host, port, domain)) return;
        string key = host + "|" + port + "|" + domain;
        HashSet<string> groups;
        if (!updateServerGroups.TryGetValue(key, out groups))
        {
            groups = new HashSet<string>();
            updateServerGroups[key] = groups;
        }
        groups.Add(UpdateSourceGroup(sourceIdx));
        string tag = ParseUpdateTag(data);
        string oldTag;
        if (!updateServerTags.TryGetValue(key, out oldTag)
            || CompareVersions(tag, oldTag ?? "") > 0)
            updateServerTags[key] = tag;
    }

    // 更新检测匿名设备标识：独立生成并存 PlayerPrefs，
    // 不复用联机 lan_token（那是联机身份凭据，不外发给
    // 更新源）。存量值不是合法 Guid 时重新生成。
    // 启动预热：算好并缓存 device_id/型号（幂等）
    private static void WarmUpdateDeviceIdentity()
    {
        UpdateDeviceId();
        UpdateDeviceModel();
    }

    private static string UpdateDeviceId()
    {
        if (updateDeviceIdCache != null)
            return updateDeviceIdCache;
        string id = PlayerPrefs.GetString("update_device_id", "");
        Guid parsed;
        if (!Guid.TryParse(id, out parsed) || parsed == Guid.Empty)
        {
            id = Guid.NewGuid().ToString();
            PlayerPrefs.SetString("update_device_id", id);
            PlayerPrefs.Save();
        }
        updateDeviceIdCache = id;
        return id;
    }

    // 更新检测设备型号头（后台 X-Device-Model，限长 64）：
    // iOS 的 SystemInfo.deviceModel 是标识符（如 iPhone17,2
    // = iPhone 16 Pro Max；iPhone16,2 是 iPhone 15 Pro Max，
    // 别映射错），映射成常见机型名便于后台辨认；未收录的
    // 标识（新机/iPad 等）原样发作回退，不编造机型名。安卓
    // 读 android.os.Build 的 MANUFACTURER + MODEL（如
    // samsung SM-S9280），读不到退回 SystemInfo.deviceModel。
    // 网页版发 WebGL + 操作系统/浏览器标识。只带型号与匿名
    // 设备标识，不带任何可识别个人信息。最后统一清洗：只留
    // 可打印 ASCII、空白折叠、限长 64，防请求头注入与异常
    // 长值；清洗后为空回退 unknown。
    private static string UpdateDeviceModel()
    {
        if (updateDeviceModelCache != null)
            return updateDeviceModelCache;
        string raw = (SystemInfo.deviceModel ?? "").Trim();
        string model = null;
        if (IsWebExtras())
        {
            model = "WebGL " +
                (SystemInfo.operatingSystem ?? "").Trim();
        }
#if UNITY_ANDROID && !UNITY_EDITOR
        if (model == null)
        {
            try
            {
                using (var build = new AndroidJavaClass(
                           "android.os.Build"))
                {
                    string maker =
                        (build.GetStatic<string>("MANUFACTURER")
                            ?? "").Trim();
                    string mdl =
                        (build.GetStatic<string>("MODEL")
                            ?? "").Trim();
                    if (mdl.Length > 0)
                        model = maker.Length > 0
                            && !mdl.StartsWith(maker,
                                StringComparison
                                    .OrdinalIgnoreCase)
                            ? maker + " " + mdl : mdl;
                }
            }
            catch (Exception) { model = null; }
        }
#endif
        if (model == null) switch (raw)
        {
            case "iPhone7,2": model = "iPhone 6"; break;
            case "iPhone7,1": model = "iPhone 6 Plus"; break;
            case "iPhone8,1": model = "iPhone 6s"; break;
            case "iPhone8,2": model = "iPhone 6s Plus"; break;
            case "iPhone8,4":
                model = "iPhone SE (1st generation)"; break;
            case "iPhone9,1":
            case "iPhone9,3": model = "iPhone 7"; break;
            case "iPhone9,2":
            case "iPhone9,4": model = "iPhone 7 Plus"; break;
            case "iPhone10,1":
            case "iPhone10,4": model = "iPhone 8"; break;
            case "iPhone10,2":
            case "iPhone10,5": model = "iPhone 8 Plus"; break;
            case "iPhone10,3":
            case "iPhone10,6": model = "iPhone X"; break;
            case "iPhone11,2": model = "iPhone XS"; break;
            case "iPhone11,4":
            case "iPhone11,6": model = "iPhone XS Max"; break;
            case "iPhone11,8": model = "iPhone XR"; break;
            case "iPhone12,1": model = "iPhone 11"; break;
            case "iPhone12,3": model = "iPhone 11 Pro"; break;
            case "iPhone12,5": model = "iPhone 11 Pro Max"; break;
            case "iPhone12,8":
                model = "iPhone SE (2nd generation)"; break;
            case "iPhone13,1": model = "iPhone 12 mini"; break;
            case "iPhone13,2": model = "iPhone 12"; break;
            case "iPhone13,3": model = "iPhone 12 Pro"; break;
            case "iPhone13,4": model = "iPhone 12 Pro Max"; break;
            case "iPhone14,4": model = "iPhone 13 mini"; break;
            case "iPhone14,5": model = "iPhone 13"; break;
            case "iPhone14,2": model = "iPhone 13 Pro"; break;
            case "iPhone14,3": model = "iPhone 13 Pro Max"; break;
            case "iPhone14,6":
                model = "iPhone SE (3rd generation)"; break;
            case "iPhone14,7": model = "iPhone 14"; break;
            case "iPhone14,8": model = "iPhone 14 Plus"; break;
            case "iPhone15,2": model = "iPhone 14 Pro"; break;
            case "iPhone15,3": model = "iPhone 14 Pro Max"; break;
            case "iPhone15,4": model = "iPhone 15"; break;
            case "iPhone15,5": model = "iPhone 15 Plus"; break;
            case "iPhone16,1": model = "iPhone 15 Pro"; break;
            case "iPhone16,2": model = "iPhone 15 Pro Max"; break;
            case "iPhone17,1": model = "iPhone 16 Pro"; break;
            case "iPhone17,2": model = "iPhone 16 Pro Max"; break;
            case "iPhone17,3": model = "iPhone 16"; break;
            case "iPhone17,4": model = "iPhone 16 Plus"; break;
            case "iPhone17,5": model = "iPhone 16e"; break;
            case "iPhone18,1": model = "iPhone 17 Pro"; break;
            case "iPhone18,2": model = "iPhone 17 Pro Max"; break;
            case "iPhone18,3": model = "iPhone 17"; break;
            case "iPhone18,4": model = "iPhone Air"; break;
            case "iPhone18,5": model = "iPhone 17e"; break;
            case "iPhone19,2": model = "iPhone 18 Pro"; break;
            case "iPhone19,3":
            case "iPhone19,7": model = "iPhone 18 Pro Max"; break;
            case "iPhone19,4": model = "iPhone Duo"; break;
            default: model = raw; break;
        }
        if (model == null) model = raw;
        var sb = new System.Text.StringBuilder(model.Length);
        bool lastSpace = true; // 顺带去掉首部空白
        foreach (char c in model)
        {
            if (c == ' ' || c == '\t')
            {
                if (!lastSpace) sb.Append(' ');
                lastSpace = true;
                continue;
            }
            if (c < 0x21 || c > 0x7E) continue; // 控制/非 ASCII 丢弃
            sb.Append(c);
            lastSpace = false;
            if (sb.Length >= 64) break;
        }
        string cleaned = sb.ToString().TrimEnd();
        updateDeviceModelCache =
            cleaned.Length > 0 ? cleaned : "unknown";
        return updateDeviceModelCache;
    }

    // 更新请求头：与后端 /api/version 记录字段一一对应
    // （X-App-Version/X-Device-Id/X-Device-Model/User-Agent，
    // 后端 _clean_field 限长 64/128/64/256，客户端清洗后均
    // 不超限）。匿名设备标识与型号只发给 Hayden 服务器源，
    // 不发给 jsDelivr/GitHub 等第三方镜像，避免无谓外泄；
    // 镜像只带版本号与 UA。
    private static void ApplyUpdateRequestHeaders(
        UnityWebRequest req, bool includeDevice)
    {
        req.SetRequestHeader("User-Agent", "YiQiLaiGuanDan");
        req.SetRequestHeader("X-App-Version", AppVersion);
        if (!includeDevice) return;
        req.SetRequestHeader("X-Device-Id", UpdateDeviceId());
        req.SetRequestHeader("X-Device-Model", UpdateDeviceModel());
    }

    private static bool IsHaydenServerUrl(string url)
    {
        // 必须解析主机名精确比对：前缀匹配会被
        // <服务器IP>.evil.com 这类域名冒充，把设备标识
        // 头发给第三方。只认 ServerConfig 当前生效地址，
        // 换机后旧 IP（可能被回收转给别人）不再收到设备头
        Uri uri;
        if (string.IsNullOrEmpty(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out uri))
            return false;
        string host = uri.Host.ToLowerInvariant();
        return host == ServerConfig.Host
            || host == ServerConfig.Domain;
    }

    // 网页版静默上报：进首页后向服务器 /api/version 发一次
    // 带版本+型号(WebGL)+匿名标识的请求，后台能看到网页版
    // 在用哪个版本；不弹窗、不判定更新（刷新即最新），失败
    // 静默。按页面协议选源避免混合内容拦截：https 页面走
    // 域名源，http IP 页面走 IP 源。同源（服务器 /play/）
    // 可达；GitHub Pages 跨站带自定义头需后端补
    // Access-Control-Allow-Headers 才能过预检，后端未补前
    // 那边会静默失败，不影响游戏。
    private IEnumerator UpdateWebPingRoutine()
    {
        string page = Application.absoluteURL ?? "";
        Uri pageUri;
        // IP 页面（http 直连）走 IP 源，域名/Pages 页面走
        // 域名源；地址走 ServerConfig 远程配置
        bool ipPage = Uri.TryCreate(page, UriKind.Absolute,
                out pageUri)
            && ServerConfig.IsPublicIpv4(pageUri.Host);
        string url = (ipPage ? ServerConfig.HttpIpBase()
            : ServerConfig.HttpsDomainBase()) + "/api/version";
        url += "?t=" + DateTimeOffset.UtcNow
            .ToUnixTimeSeconds().ToString();
        var req = UnityWebRequest.Get(url);
        req.timeout = Mathf.RoundToInt(UpdateTimeout);
        req.SetRequestHeader("Accept", "application/json");
        ApplyUpdateRequestHeaders(req, true);
        var op = req.SendWebRequest();
        float deadline = Time.realtimeSinceStartup + UpdateTimeout;
        while (!op.isDone
            && Time.realtimeSinceStartup < deadline)
        {
            if (req.downloadedBytes > (ulong)UpdateJsonMaxBytes)
                break; // 响应超上限，中止丢弃
            yield return null;
        }
        if (!op.isDone) req.Abort();
        float wait = Time.realtimeSinceStartup + 1f;
        while (!op.isDone && Time.realtimeSinceStartup < wait)
            yield return null;
        // 网页版不查更新，但顺带读服务器地址下发：响应来自
        // 服务器本身（域名源有 TLS；IP 页面本身就是 http
        // 明文页，配置可信度不低于页面），校验通过直接
        // 生效，邀请链接/房间列表下次用新地址
        if (op.isDone
            && req.result == UnityWebRequest.Result.Success
            && req.responseCode == 200
            && req.downloadedBytes <= (ulong)UpdateJsonMaxBytes)
        {
            try
            {
                var data = JsonUtility.FromJson<UpdateVersionData>(
                    req.downloadHandler.text);
                if (data != null && data.server != null)
                    ServerConfig.ApplyCandidate(data.server.host,
                        data.server.port, data.server.domain, true);
            }
            catch (Exception) { }
        }
        req.Dispose();
    }

    private IEnumerator UpdateRequestRoutine(int gen, int sourceIdx,
        string url)
    {
#if UNITY_EDITOR
        // Editor previews keep Unity's default HTTP policy. Retain source indices for HTTPS.
        if (url.StartsWith("http:",StringComparison.OrdinalIgnoreCase))
        {
            if (gen==updateGen && --updatePendingSources==0) FinishUpdateRound(gen);
            yield break;
        }
#endif
        string text = null;
        var req = UnityWebRequest.Get(url);
        updateActiveReqs.Add(req);
        req.timeout = Mathf.RoundToInt(UpdateTimeout);
        req.SetRequestHeader("Accept", "application/json");
        // 设备标识/型号只给服务器源（源序 0/1），镜像不带
        ApplyUpdateRequestHeaders(req,
            sourceIdx < UpdateServerSourceCount);
        var op = req.SendWebRequest();
        float deadline = Time.realtimeSinceStartup + UpdateTimeout;
        while (!op.isDone)
        {
            if (req.downloadedBytes > (ulong)UpdateJsonMaxBytes)
            {
                req.Abort(); // 响应超上限，整份丢弃
                break;
            }
            if (gen != updateGen || Time.realtimeSinceStartup >= deadline)
            {
                // 已判定/新一轮，或硬超时：主动中止，不干等
                req.Abort();
                break;
            }
            yield return null;
        }
        // 等中止真正落定再释放，避免 Dispose 时请求还在跑
        float abortDeadline = Time.realtimeSinceStartup + 1f;
        while (!op.isDone && Time.realtimeSinceStartup < abortDeadline)
            yield return null;
        if (op.isDone && gen == updateGen &&
            req.result == UnityWebRequest.Result.Success &&
            req.responseCode == 200
            && req.downloadedBytes <= (ulong)UpdateJsonMaxBytes)
            text = req.downloadHandler.text;
        updateActiveReqs.Remove(req);
        req.Dispose();
        if (gen != updateGen) yield break; // 旧轮回调，作废

        UpdateVersionData data = null;
        if (!string.IsNullOrEmpty(text))
        {
            try { data = JsonUtility.FromJson<UpdateVersionData>(text); }
            catch (Exception) { data = null; }
        }
        // 只认格式合法的 tag（非法 tag 的源数据整份丢弃，
        // 不计入判定）；不先到先得，全部源回来后取最高版
        if (data != null && IsValidUpdateTag(ParseUpdateTag(data)))
        {
            NoteServerCandidate(data, sourceIdx);
            string tag = ParseUpdateTag(data);
            int cmp = updateBestData == null ? 1
                : CompareVersions(tag, ParseUpdateTag(updateBestData));
            // 同版本先比 sha256 齐全度（带哈希的镜像源优先于
            // 无哈希的服务器旧版源，应用内下载才不被拒），
            // 再比源序
            bool better = cmp > 0 || (cmp == 0
                && (UpdateHashScore(data)
                        > UpdateHashScore(updateBestData)
                    || (UpdateHashScore(data)
                            == UpdateHashScore(updateBestData)
                        && sourceIdx < updateBestSourceIdx)));
            if (better)
            {
                updateBestData = data;
                updateBestSourceIdx = sourceIdx;
            }
        }
        updateRespondedSources++;
        updatePendingSources--;
        if (updatePendingSources > 0) yield break;
        // 本轮全部回来
        FinishUpdateRound(gen);
    }

    private void UpdateRoundFailed()
    {
        // 自动与手动都不重试等待：一轮（≤6 秒）没结果就报
        // 失败。自动静默（设置页可见 failed），手动可立即点
        // 重新检查；回前台 60 秒节流会自动再查一轮。
        updateStatus = "failed";
        updateManual = false;
    }

    private static string ParseUpdateTag(UpdateVersionData data)
    {
        string tag = !string.IsNullOrEmpty(data.version)
            ? data.version : (data.tag_name ?? "");
        return tag.Trim();
    }

    // tag 格式：V<数字>(.<数字>){1,3}，如 V1.5 / V1.5.1。
    // tag 会拼进下载 URL 与本地文件名，不合格式一律拒绝，
    // 防 ../ 路径穿越与任意字符串注入。
    private static bool IsValidUpdateTag(string tag)
    {
        if (string.IsNullOrEmpty(tag) || tag.Length > 16) return false;
        if (tag[0] != 'V' && tag[0] != 'v') return false;
        string[] parts = tag.Substring(1).Split('.');
        if (parts.Length < 2 || parts.Length > 4) return false;
        foreach (string part in parts)
        {
            if (part.Length == 0 || part.Length > 4) return false;
            foreach (char c in part)
                if (!char.IsDigit(c)) return false;
        }
        return true;
    }

    // 更新源下发的链接规范化 + 白名单校验。相对直链
    // （/download/V1.6/YiQiLaiGuanDan-V1.6.apk 或 download/...）
    // 按 Hayden 服务器域名补全为绝对 URL；协议相对
    // （//host/...）补 https。校验不过返回 ""，调用方退回
    // 拼装地址/兜底地址。
    private static string NormalizeUpdateUrl(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        string url = raw.Trim();
        // 反斜杠/空白/控制字符是 URL 解析差异的常用绕过手法
        // （https:\\evil、https://github.com%09@evil 等），直接拒
        foreach (char c in url)
            if (c <= ' ' || c == '\\' || c == 0x7f) return "";
        // scheme 式注入（javascript: 等冒号在首个斜杠前）直接拒绝
        int colon = url.IndexOf(':');
        int slash = url.IndexOf('/');
        if (colon >= 0 && (slash < 0 || colon < slash)
            && !url.Contains("://"))
            return "";
        if (url.StartsWith("//")) url = "https:" + url;
        else if (url.StartsWith("/"))
            url = ServerConfig.HttpsDomainBase() + url;
        else if (!url.Contains("://"))
            url = ServerConfig.HttpsDomainBase() + "/"
                + url.TrimStart('/');
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return "";
        // userinfo（https://github.com@evil.com）/尾点域名
        // （github.com.）/非默认端口一律拒，防白名单边角绕过
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "";
        string host = uri.Host.ToLowerInvariant();
        if (host.EndsWith(".")) return "";
        bool hostOk = host == ServerConfig.Host
            || host == ServerConfig.Domain;
        if (!hostOk)
            foreach (string h in UpdateHostWhitelist)
                if (host == h) { hostOk = true; break; }
        if (!hostOk) return "";
        bool portOk = uri.IsDefaultPort
            || (host == ServerConfig.Host
                && uri.Port == ServerConfig.Port);
        if (!portOk) return "";
        // 路径也收窄到各源的合法前缀：下发字段被篡改时不能
        // 把用户引到同域名下的任意路径（如后台/其他文件）
        string path = uri.AbsolutePath;
        bool pathOk;
        if (host == ServerConfig.Domain
            || host == ServerConfig.Host)
            pathOk = path.StartsWith("/download/");
        else if (host == "github.com")
            pathOk = path.StartsWith(
                "/qianboss1337/guan-dan-unity/releases/");
        else if (host == "raw.githubusercontent.com")
            pathOk = path.StartsWith("/qianboss1337/");
        else if (host == "cdn.jsdelivr.net"
            || host == "fastly.jsdelivr.net"
            || host == "gcore.jsdelivr.net"
            || host == "cdn.statically.io")
            pathOk = path.StartsWith("/gh/qianboss1337/");
        else if (host == "gh-proxy.com")
            pathOk = path.StartsWith(
                    "/https://github.com/qianboss1337/")
                || path.StartsWith(
                    "/https://raw.githubusercontent.com/qianboss1337/");
        else // objects/release-assets：GitHub 签名资产域名，路径不可预知
            pathOk = true;
        if (!pathOk) return "";
        if (uri.Scheme == "https") return uri.AbsoluteUri;
        // 唯一 http 例外：当前服务器 IP 直连（无证书）
        if (uri.Scheme == "http" && host == ServerConfig.Host)
            return uri.AbsoluteUri;
        return "";
    }

    // 更新数据 sha256 齐全度 0/1/2（apk/ipa 各一）：同版本
    // 多源取舍用，带哈希者优先
    private static int UpdateHashScore(UpdateVersionData data)
    {
        if (data == null) return 0;
        int score = 0;
        if (NormalizeSha256(data.apk_sha256) != "") score++;
        if (NormalizeSha256(data.ipa_sha256) != "") score++;
        return score;
    }

    private static string NormalizeSha256(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        string v = raw.Trim().ToLowerInvariant();
        if (v.Length != 64) return "";
        foreach (char c in v)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return "";
        return v;
    }

    private void HandleUpdateData(UpdateVersionData data)
    {
        string tag = ParseUpdateTag(data);
        updateChecked = true;
        if (IsNewerVersion(tag))
        {
            updateTag = tag;
            updateNotes = (!string.IsNullOrEmpty(data.notes)
                ? data.notes : (data.body ?? "")).Trim();
            if (updateNotes.Length > 8000)
                updateNotes = updateNotes.Substring(0, 8000);
            updateNotesScroll = 0f; // 新弹窗日志从顶部看起
            // 下发链接逐个规范化+白名单校验，相对直链补全为
            // 绝对 URL；校验不过退回拼装/兜底地址
            updateUrl = NormalizeUpdateUrl(
                !string.IsNullOrEmpty(data.url)
                    ? data.url : (data.html_url ?? ""));
            if (updateUrl == "") updateUrl = UpdateFallbackUrl;
            string dlBase = "https://github.com/qianboss1337/" +
                "guan-dan-unity/releases/download/" + tag + "/";
            updateApkUrl = NormalizeUpdateUrl(data.apk);
            // 备用拼法带版本号：后台/GitHub 包名已统一
            // YiQiLaiGuanDan-V<版本>.apk/.ipa，无版本号
            // 旧名已不存在，拼了必 404
            if (updateApkUrl == "")
                updateApkUrl = dlBase + "YiQiLaiGuanDan-"
                    + tag + ".apk";
            updateIpaUrl = NormalizeUpdateUrl(data.ipa);
            if (updateIpaUrl == "")
                updateIpaUrl = dlBase + "YiQiLaiGuanDan-"
                    + tag + ".ipa";
            updateApkSha256 = NormalizeSha256(data.apk_sha256);
            updateIpaSha256 = NormalizeSha256(data.ipa_sha256);
            updateStatus = "newer";
            // 有新版每次冷启动都弹；本次启动内已弹过则回前台
            // 重查不重复弹，手动检查照样弹
            if (updateManual || !updatePromptedThisLaunch)
            {
                updatePending = true;
                updatePromptedThisLaunch = true;
            }
        }
        else
        {
            updateStatus = "latest";
        }
        updateManual = false;
    }

    private void CloseUpdatePrompt()
    {
        updateShow = false;
        if (updatePromptRoot != null)
        {
            SetCacheCanvases(updatePromptRoot, false);
            if (updatePromptGroup != null)
            {
                updatePromptGroup.alpha = 0f;
                updatePromptGroup.blocksRaycasts = false;
            }
            if (updateDim != null)
            {
                updateDim.raycastTarget = false;
                updateDim.color = new Color(0f, 0f, 0f, 0f);
                updateDim.gameObject.SetActive(false);
            }
        }
    }

    // ------------------------------------------------ 应用内下载更新
    // 安卓：多源测速选最快下载 APK（断点续传），下完拉起
    // 系统安装器覆盖升级（同签名，存档保留；首次需用户在系统
    // 设置允许「安装未知应用」）。iOS：下载 IPA 存到应用文档
    // 目录（「文件」App 可见），用户用侧载工具安装——苹果不
    // 允许应用内直接安装。网页版明确降级不下载。
    private string UpdatePackagePath()
    {
        string ext = Application.platform ==
            RuntimePlatform.Android ? ".apk" : ".ipa";
        // tag 已过格式校验；这里再兜底，非法 tag 不拼进文件名
        // （防 ../ 路径穿越写到持久目录外）
        string safeTag = IsValidUpdateTag(updateTag) ? updateTag : "update";
        string name = "YiQiLaiGuanDan-" + safeTag + ext;
        string path = System.IO.Path.Combine(
            Application.persistentDataPath, name);
        // 双保险：最终文件名必须与预期一致、目录必须是持久目录
        if (System.IO.Path.GetFileName(path) != name)
            path = System.IO.Path.Combine(
                Application.persistentDataPath,
                "YiQiLaiGuanDan-update" + ext);
        return path;
    }

    private string UpdateExpectedSha256()
    {
        return Application.platform == RuntimePlatform.Android
            ? updateApkSha256 : updateIpaSha256;
    }

    // 更新包完整性校验：大小区间 + ZIP 魔数（APK/IPA 都是
    // ZIP，PK\x03\x04）+ sha256 必填强校验。无校验码的源
    // 不下包（信任链：包可走 IP 明文/镜像，完整性只靠
    // sha256；version-unity.json 与 /api/version 发布时都
    // 必须带 apk_sha256/ipa_sha256，缺失时只许手动下载）。
    // 校验不过的包一律删除，不复用坏缓存。
    // 同步校验本体只许在后台线程跑（见下方协程包装）：
    // 50-64MB 包 sha256 主线程同步算会冻帧数百毫秒。
    // expected 在主线程先取好传入，线程内不碰 Unity API
    // 与可变字段。
    private static bool ValidateUpdatePackageSync(string path,
        string expected)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return false;
            long len = new System.IO.FileInfo(path).Length;
            if (len < UpdatePkgMinBytes || len > UpdatePkgMaxBytes)
                return false;
            using (var fs = System.IO.File.OpenRead(path))
            {
                byte[] magic = new byte[4];
                if (fs.Read(magic, 0, 4) != 4) return false;
                if (magic[0] != (byte)'P' || magic[1] != (byte)'K'
                    || magic[2] != 3 || magic[3] != 4)
                    return false;
            }
            if (string.IsNullOrEmpty(expected)) return false;
            {
                using (var fs = System.IO.File.OpenRead(path))
                using (var sha = System.Security.Cryptography
                           .SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(fs);
                    var sb = new System.Text.StringBuilder();
                    foreach (byte b in hash) sb.Append(b.ToString("x2"));
                    if (sb.ToString() != expected) return false;
                }
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    // 校验协程包装：后台线程算 sha256，主线程逐帧轮询，
    // 结果经回调带回。Task.Run 本文件已有同款用法（运行
    // 日志 gzip），不引入新 AOT 类型；网页版无线程且不走
    // 应用内下载，同步兜底防轮询永等。
    private IEnumerator ValidateUpdatePackageRoutine(
        string path, Action<bool> done)
    {
        string expected = UpdateExpectedSha256();
#if UNITY_WEBGL && !UNITY_EDITOR
        done(ValidateUpdatePackageSync(path, expected));
        yield break;
#else
        bool result = false;
        var task = System.Threading.Tasks.Task.Run(
            () => { result = ValidateUpdatePackageSync(
                path, expected); });
        while (!task.IsCompleted) yield return null;
        done(!task.IsFaulted && result);
#endif
    }

    private static void DeleteUpdatePackage(string path)
    {
        try
        {
            if (System.IO.File.Exists(path))
                System.IO.File.Delete(path);
        }
        catch (Exception) { }
    }

    // ---- V1.6 断点续传 + 自动选最快源 ----
    // 部分文件存 <包名>.part，元数据（目标版本/总大小/
    // ETag/来源主机/已下字节）存 PlayerPrefs；断网、切后台
    // 被杀、重启后点下载更新接着下。下载前对各源并行发
    // 32KB 小范围 Range 请求测速（限时 3 秒，不下大文件），
    // 按耗时排序选最快；测速全失败按 IP>域名>下发直链>
    // gh-proxy 原序兜底。源失败/卡死换源保留 .part 续传；
    // 换源校验总大小一致（不一致的源排除）、同主机 ETag
    // 一致（跨主机 ETag 格式不同不比，靠总大小+最终
    // sha256/魔数校验），校验失败删包整包重下一次。不做
    // 多线程（服务器 6Mbps 带宽已跑满，分段并行无收益）。
    // 网页版不支持应用内下载/续传，明确降级提示不崩。
    private const float UpdateProbeTimeout = 3f;
    private const long UpdateProbeBytes = 32768;
    private const float UpdateStallTimeout = 25f;
    private const string UpdateDlMetaTag = "update_dl_tag";
    private const string UpdateDlMetaTotal = "update_dl_total";
    private const string UpdateDlMetaEtag = "update_dl_etag";
    private const string UpdateDlMetaHost = "update_dl_host";
    private const string UpdateDlMetaBytes = "update_dl_bytes";
    private const string UpdateDlMetaSha = "update_dl_sha";

    private class UpdateSourceProbe
    {
        public string Url;
        public int Order;
        public bool Done;
        public bool Ok;       // 测速请求成功（206 或 200）
        public bool RangeOk;  // 支持 Range 续传（206）
        public long Total = -1;
        public string Etag = "";
        public float Elapsed = 999f;
    }

    // 追加写 .part 的下载处理器：数据边下边落盘并定期
    // Flush，进程被杀时已下部分不丢；可截断回续传起点
    // （源忽略 Range 返回 200 时回滚已追加的错位数据）。
    private sealed class UpdateDownloadHandler
        : DownloadHandlerScript
    {
        private System.IO.FileStream stream;
        public long Received;
        private long sinceFlush;
        // 落盘硬上限（本次请求最多再写多少字节）：源塞超量
        // 数据时 ReceiveData 返回 false 中止，防写满磁盘；
        // 协程侧的超量检查只是第二道
        public long LimitBytes = long.MaxValue;

        public UpdateDownloadHandler(string partPath, long offset)
            : base(new byte[65536])
        {
            stream = new System.IO.FileStream(partPath,
                System.IO.FileMode.OpenOrCreate,
                System.IO.FileAccess.Write,
                System.IO.FileShare.Read);
            if (stream.Length > offset) stream.SetLength(offset);
            stream.Seek(offset, System.IO.SeekOrigin.Begin);
        }

        protected override bool ReceiveData(byte[] data,
            int dataLength)
        {
            if (data == null || dataLength <= 0) return true;
            if (Received + dataLength > LimitBytes) return false;
            try
            {
                stream.Write(data, 0, dataLength);
                Received += dataLength;
                sinceFlush += dataLength;
                if (sinceFlush >= 262144)
                {
                    stream.Flush();
                    sinceFlush = 0;
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        protected override void CompleteContent() { FlushPart(); }

        public void FlushPart()
        {
            try
            {
                if (stream != null)
                {
                    stream.Flush();
                    sinceFlush = 0;
                }
            }
            catch (Exception) { }
        }

        public void TruncateTo(long len)
        {
            try
            {
                FlushPart();
                if (stream != null && stream.Length > len)
                {
                    stream.SetLength(len);
                    stream.Seek(len, System.IO.SeekOrigin.Begin);
                }
                Received = 0;
            }
            catch (Exception) { }
        }

        public void ClosePart()
        {
            try
            {
                FlushPart();
                if (stream != null)
                {
                    stream.Dispose();
                    stream = null;
                }
            }
            catch (Exception) { }
        }
    }

    private static string UpdatePartPath(string path)
    {
        return path + ".part";
    }

    private static long UpdateFileLength(string path)
    {
        try
        {
            return System.IO.File.Exists(path)
                ? new System.IO.FileInfo(path).Length : 0;
        }
        catch (Exception) { return 0; }
    }

    private void SaveUpdateDownloadMeta(long total, string etag,
        string host, long bytes)
    {
        PlayerPrefs.SetString(UpdateDlMetaTag, updateTag);
        PlayerPrefs.SetString(UpdateDlMetaTotal,
            total.ToString());
        PlayerPrefs.SetString(UpdateDlMetaEtag, etag ?? "");
        PlayerPrefs.SetString(UpdateDlMetaHost, host ?? "");
        PlayerPrefs.SetString(UpdateDlMetaBytes,
            bytes.ToString());
        PlayerPrefs.SetString(UpdateDlMetaSha,
            UpdateExpectedSha256());
        PlayerPrefs.Save();
    }

    private static void ClearUpdateDownloadMeta()
    {
        PlayerPrefs.DeleteKey(UpdateDlMetaTag);
        PlayerPrefs.DeleteKey(UpdateDlMetaTotal);
        PlayerPrefs.DeleteKey(UpdateDlMetaEtag);
        PlayerPrefs.DeleteKey(UpdateDlMetaHost);
        PlayerPrefs.DeleteKey(UpdateDlMetaBytes);
        PlayerPrefs.DeleteKey(UpdateDlMetaSha);
        PlayerPrefs.Save();
    }

    private static void DiscardUpdatePart(string path)
    {
        DeleteUpdatePackage(UpdatePartPath(path));
        ClearUpdateDownloadMeta();
    }

    // ETag 规范化：去弱校验前缀 W/ 与首尾空白，同一文件在
    // 不同源/代理下弱/强形式不一致时不误判「包被替换」
    private static string NormalizeEtag(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        string v = raw.Trim();
        if (v.StartsWith("W/")) v = v.Substring(2).Trim();
        return v;
    }

    private static string UpdateUrlHost(string url)
    {
        Uri uri;
        return Uri.TryCreate(url, UriKind.Absolute, out uri)
            ? uri.Host.ToLowerInvariant() : "";
    }

    // 读续传状态：元数据版本与当前目标一致、.part 存在且
    // 长度不超过总大小才可续；来历不明/版本不符/超长一律
    // 丢弃重下。已下字节以 .part 实际长度为准（元数据只作
    // 参考，进程被杀时两者可能差最后一块）。
    private long UpdateResumeOffset(string path, out long total,
        out string etag, out string host)
    {
        total = -1;
        etag = "";
        host = "";
        string part = UpdatePartPath(path);
        if (!System.IO.File.Exists(part)) return 0;
        string metaTag = PlayerPrefs.GetString(
            UpdateDlMetaTag, "");
        long metaTotal;
        string metaSha = PlayerPrefs.GetString(
            UpdateDlMetaSha, "");
        if ((metaSha.Length > 0
                && metaSha != UpdateExpectedSha256())
            || metaTag != updateTag
            || !long.TryParse(PlayerPrefs.GetString(
                   UpdateDlMetaTotal, "-1"), out metaTotal)
            || (metaTotal > 0
                && (metaTotal < UpdatePkgMinBytes
                    || metaTotal > UpdatePkgMaxBytes)))
        {
            DiscardUpdatePart(path);
            return 0;
        }
        long len = UpdateFileLength(part);
        if (metaTotal > 0 && len > metaTotal)
        {
            DiscardUpdatePart(path);
            return 0;
        }
        total = metaTotal;
        etag = NormalizeEtag(PlayerPrefs.GetString(
            UpdateDlMetaEtag, ""));
        host = PlayerPrefs.GetString(UpdateDlMetaHost, "");
        return len;
    }

    // 解析 Content-Range: bytes <start>-<end>/<total>
    // （416 时为 bytes */<total>，start 返回 -1）
    private static bool ParseContentRange(string header,
        out long start, out long total)
    {
        start = -1;
        total = -1;
        if (string.IsNullOrEmpty(header)) return false;
        string v = header.Trim();
        int slash = v.LastIndexOf('/');
        if (slash < 0) return false;
        long parsedTotal;
        if (!long.TryParse(v.Substring(slash + 1).Trim(),
                out parsedTotal))
            return false;
        total = parsedTotal;
        string range = v.Substring(0, slash).Trim();
        if (range.StartsWith("bytes "))
            range = range.Substring(6).Trim();
        int dash = range.IndexOf('-');
        long parsedStart;
        if (dash > 0 && long.TryParse(
                range.Substring(0, dash).Trim(), out parsedStart))
            start = parsedStart;
        return true;
    }

    private bool updateValidating; // 缓存包校验中防重复点

    private void StartUpdateDownload()
    {
        if (updateDownloading || updateValidating) return;
        if (IsWebExtras())
        {
            // 网页版降级：无文件续传，刷新页面即最新版
            updateDlStatus = "网页版刷新页面即是最新版，" +
                "不支持应用内下载";
            BuildUpdatePrompt();
            return;
        }
        if (string.IsNullOrEmpty(UpdateExpectedSha256()))
        {
            // 无 sha256 校验码拒绝应用内下载（含复用缓存包），
            // 引导手动下载（浏览器/GitHub 发布页自带校验）
            updateDlStatus = "该版本未提供校验码，" +
                "为安全请用手动下载";
            BuildUpdatePrompt();
            return;
        }
        updateDlCancel = false;
        string path = UpdatePackagePath();
        // 缓存包校验走后台线程协程（sha256 不冻主线程），
        // 校验完再决定复用/转正/重新下载
        updateValidating = true;
        StartCoroutine(StartUpdateDownloadRoutine(path));
    }

    private IEnumerator StartUpdateDownloadRoutine(string path)
    {
        try
        {
            // 已下好的包校验通过才复用；坏包删掉重新下
            if (System.IO.File.Exists(path))
            {
                bool cachedOk = false;
                yield return ValidateUpdatePackageRoutine(path,
                    ok => cachedOk = ok);
                if (cachedOk)
                {
                    FinishUpdateDownload(path);
                    yield break;
                }
                DeleteUpdatePackage(path);
            }
            // 上次已下完但没来得及转正的 .part：元数据版本
            // 一致且长度等于总大小、校验通过，直接转正
            long metaTotal;
            string metaEtag, metaHost;
            long partLen = UpdateResumeOffset(path,
                out metaTotal, out metaEtag, out metaHost);
            if (partLen > 0 && metaTotal > 0
                && partLen == metaTotal)
            {
                bool partOk = false;
                yield return ValidateUpdatePackageRoutine(
                    UpdatePartPath(path), ok => partOk = ok);
                if (partOk)
                {
                    if (MoveUpdatePartToFinal(path))
                    {
                        FinishUpdateDownload(path);
                        yield break;
                    }
                }
                else DiscardUpdatePart(path); // 校验失败重下
            }
            string primary = Application.platform ==
                RuntimePlatform.Android
                ? updateApkUrl : updateIpaUrl;
            if (string.IsNullOrEmpty(primary))
            {
                updateDlStatus = "没有直达下载地址，请用手动下载";
                BuildUpdatePrompt();
                yield break;
            }
            StartCoroutine(UpdateDownloadRoutine(primary, path));
        }
        finally { updateValidating = false; }
    }

    private bool MoveUpdatePartToFinal(string path)
    {
        try
        {
            DeleteUpdatePackage(path);
            System.IO.File.Move(UpdatePartPath(path), path);
            ClearUpdateDownloadMeta();
            return true;
        }
        catch (Exception) { return false; }
    }

    // 单源测速：32KB 小范围 Range 请求，限时 3 秒。源忽略
    // Range 返回 200（整包）时一发现就中止，只记总大小与
    // 不支持续传，不把整包下下来测速。
    private IEnumerator UpdateProbeRoutine(UpdateSourceProbe probe)
    {
        // finally 置 Done：探针抛异常也不能让下载协程
        // 干等测速超时
        try
        {
            float startAt = Time.realtimeSinceStartup;
            var req = UnityWebRequest.Get(probe.Url);
            req.timeout = Mathf.CeilToInt(UpdateProbeTimeout);
            req.SetRequestHeader("Range",
                "bytes=0-" + (UpdateProbeBytes - 1));
            ApplyUpdateRequestHeaders(req,
                IsHaydenServerUrl(probe.Url));
            var op = req.SendWebRequest();
            bool earlyAbort = false;
            float scoreAt = -1f;
            while (!op.isDone)
            {
                float elapsed = Time.realtimeSinceStartup - startAt;
                // 计分时刻 = 收到满 32KB 的时刻（206/200 同口径）；
                // 不能用中止落定后的时刻，Abort 等待会把 200 源
                // 的耗时虚高、测速排序失真
                if (req.downloadedBytes >= (ulong)UpdateProbeBytes)
                {
                    scoreAt = Time.realtimeSinceStartup;
                    earlyAbort = req.responseCode == 200;
                    req.Abort();
                    break;
                }
                if (elapsed >= UpdateProbeTimeout
                    || req.downloadedBytes
                        > (ulong)(UpdateProbeBytes * 8))
                {
                    scoreAt = Time.realtimeSinceStartup;
                    earlyAbort = req.responseCode == 200;
                    req.Abort();
                    break;
                }
                yield return null;
            }
            if (scoreAt < 0f) scoreAt = Time.realtimeSinceStartup;
            float wait = Time.realtimeSinceStartup + 0.5f;
            while (!op.isDone && Time.realtimeSinceStartup < wait)
                yield return null;
            probe.Elapsed = scoreAt - startAt;
            long code = req.responseCode;
            if (code == 206)
            {
                long rangeStart, rangeTotal;
                if (ParseContentRange(
                        req.GetResponseHeader("Content-Range"),
                        out rangeStart, out rangeTotal)
                    && rangeStart == 0
                    && rangeTotal >= UpdatePkgMinBytes
                    && rangeTotal <= UpdatePkgMaxBytes)
                {
                    probe.Ok = true;
                    probe.RangeOk = true;
                    probe.Total = rangeTotal;
                }
            }
            else if (code == 200)
            {
                long contentLength;
                if (long.TryParse(
                        req.GetResponseHeader("Content-Length"),
                        out contentLength)
                    && contentLength >= UpdatePkgMinBytes
                    && contentLength <= UpdatePkgMaxBytes)
                    probe.Total = contentLength;
                // 200 且确实中止了整包传输也算测通，但不支持续传；
                // 总大小不在包大小区间内的源不算测通（错文件/错误页）
                probe.Ok = (op.isDone || earlyAbort)
                    && probe.Total > 0;
                probe.RangeOk = false;
            }
            probe.Etag = NormalizeEtag(req.GetResponseHeader("ETag"));
            req.Dispose();
            probe.Done = true;
        }
        finally { probe.Done = true; }
    }

    private IEnumerator UpdateDownloadRoutine(string primary,
        string path)
    {
        // try/finally 防卡死：协程中途抛异常也不能让
        // updateDownloading 永远为 true（按钮变取消、再也
        // 下不了）；异常时给出可重试状态，.part 保留续传
        bool dlFinished = false;
        try
        {
            updateDownloading = true;
            RunLog(LOG_UPDATE, "开始下载 " + updateTag);
            // 源序（测速失败时兜底序）：IP > 域名 > 下发直链 >
            // gh-proxy 镜像。所有源都带目标版本号，绝不用无版本号
            // 路径（服务器无版本号路径是旧版包，下到会装回旧版）。
            string ext = Application.platform ==
                RuntimePlatform.Android ? ".apk" : ".ipa";
            var sourceList = new List<string>();
            string ipUrl = ServerConfig.HttpIpBase() + "/download/"
                + updateTag + "/YiQiLaiGuanDan" + ext;
            string serverUrl = ServerConfig.HttpsDomainBase()
                + "/download/" + updateTag
                + "/YiQiLaiGuanDan" + ext;
            // IP 在明文例外名单内时 IP 第一；远程换新 IP 后
            // 域名第一（新 IP http 原生端会被系统拦，探针
            // 并行测速虽不阻塞，兜底序也别把死源排前面）
            if (ServerConfig.IpCleartextAllowed)
            {
                sourceList.Add(ipUrl);
                if (!sourceList.Contains(serverUrl))
                    sourceList.Add(serverUrl);
            }
            else
            {
                sourceList.Add(serverUrl);
                if (!sourceList.Contains(ipUrl))
                    sourceList.Add(ipUrl);
            }
            if (!string.IsNullOrEmpty(primary)
                && !sourceList.Contains(primary))
                sourceList.Add(primary);
            if (!string.IsNullOrEmpty(primary)
                && primary.StartsWith("https://github.com/"))
                sourceList.Add("https://gh-proxy.com/" + primary);

            long metaTotal;
            string metaEtag, metaHost;
            long resumeOffset = UpdateResumeOffset(path,
                out metaTotal, out metaEtag, out metaHost);
            updateDlProgress = metaTotal > 0
                ? Mathf.Clamp01((float)resumeOffset / metaTotal) : 0f;
            updateDlStatus = resumeOffset > 0
                ? "正在测速选源，稍后继续下载…"
                : "正在测速选源…";
            BuildUpdatePrompt();

            // 并行测速，整体限时（单源 3 秒 + 0.5 秒收尾）
            var probes = new List<UpdateSourceProbe>();
            for (int i = 0; i < sourceList.Count; i++)
            {
                var probe = new UpdateSourceProbe
                {
                    Url = sourceList[i],
                    Order = i,
                };
                probes.Add(probe);
                StartCoroutine(UpdateProbeRoutine(probe));
            }
            float probeStart = Time.realtimeSinceStartup;
            while (!updateDlCancel
                && Time.realtimeSinceStartup - probeStart
                    < UpdateProbeTimeout + 0.5f)
            {
                bool allDone = true;
                foreach (var probe in probes)
                    if (!probe.Done) { allDone = false; break; }
                if (allDone) break;
                yield return null;
            }

            // 定预期总大小：续传时以元数据为准，否则取原序最靠
            // 前的测通源（IP 优先）。与预期不一致的源排除（文件
            // 不一致，续上会拼坏）；续传时若没有任何测通源与元
            // 数据总大小一致，说明包已换版，丢弃 .part 整包重下。
            long expectedTotal = metaTotal;
            if (expectedTotal <= 0)
            {
                foreach (var probe in probes)
                {
                    if (probe.Ok && probe.Total > 0)
                    {
                        expectedTotal = probe.Total;
                        break;
                    }
                }
            }
            if (resumeOffset > 0 && expectedTotal > 0)
            {
                bool anyMatch = false;
                bool anyOk = false;
                foreach (var probe in probes)
                {
                    if (!probe.Ok || probe.Total <= 0) continue;
                    anyOk = true;
                    if (probe.Total == expectedTotal) anyMatch = true;
                }
                if (anyOk && !anyMatch)
                {
                    DiscardUpdatePart(path);
                    resumeOffset = 0;
                    metaTotal = -1;
                    metaEtag = "";
                    metaHost = "";
                    expectedTotal = -1;
                    foreach (var probe in probes)
                    {
                        if (probe.Ok && probe.Total > 0)
                        {
                            expectedTotal = probe.Total;
                            break;
                        }
                    }
                }
            }
            // 同主机 ETag 变了 = 同版本包被替换，丢弃 .part 重下
            // （跨主机 ETag 格式不同，不拿来比）
            if (resumeOffset > 0 && metaEtag.Length > 0
                && metaHost.Length > 0)
            {
                foreach (var probe in probes)
                {
                    if (probe.Ok && probe.Etag.Length > 0
                        && UpdateUrlHost(probe.Url) == metaHost
                        && probe.Etag != metaEtag)
                    {
                        DiscardUpdatePart(path);
                        resumeOffset = 0;
                        metaEtag = "";
                        metaHost = "";
                        break;
                    }
                }
            }
            foreach (var probe in probes)
            {
                if (probe.Ok && expectedTotal > 0
                    && probe.Total > 0 && probe.Total != expectedTotal)
                    probe.Ok = false; // 大小不一致源不参与下载
            }

            // 排序：测通优先；续传时支持 Range 优先（不支持的
            // 源续不上）；其后按测速耗时，耗时接近按原序。
            bool resuming = resumeOffset > 0;
            probes.Sort((a, b) =>
            {
                if (a.Ok != b.Ok) return a.Ok ? -1 : 1;
                if (resuming && a.RangeOk != b.RangeOk)
                    return a.RangeOk ? -1 : 1;
                if (a.Ok && Mathf.Abs(a.Elapsed - b.Elapsed) > 0.15f)
                    return a.Elapsed < b.Elapsed ? -1 : 1;
                return a.Order.CompareTo(b.Order);
            });

            bool ok = false;
            bool freshRetried = false;
            string partPath = UpdatePartPath(path);
            for (int i = 0; i < probes.Count && !ok
                    && !updateDlCancel; i++)
            {
                var probe = probes[i];
                long offset = UpdateFileLength(partPath);
                if (expectedTotal > 0 && offset > expectedTotal)
                {
                    DiscardUpdatePart(path);
                    offset = 0;
                }
                // 续传时跳过不支持 Range 的源（保留 .part 等能
                // 续的源/下次重试，不为它整包重下）
                if (offset > 0 && probe.Ok && !probe.RangeOk)
                    continue;
                // 预期总大小只在未知时采纳本源的（大小不一致源
                // 已排除，兜底尝试它也不能改预期拼坏 .part）
                if (expectedTotal <= 0 && probe.Total > 0)
                    expectedTotal = probe.Total;
                string host = UpdateUrlHost(probe.Url);
                // 元数据不在请求发出前覆盖：本源若连不上/回错，
                // 旧元数据（ETag 守卫）必须原样保留给 .part；
                // 等响应头校验通过后再落盘（见 headerChecked）
                updateDlProgress = expectedTotal > 0
                    ? Mathf.Clamp01((float)offset / expectedTotal)
                    : -1f;
                updateDlStatus = offset > 0
                    ? "继续下载… " + (offset / 1048576f)
                        .ToString("0.0") + " MB 起"
                    : (i == 0 ? "正在下载…" : "换个源继续下载…");
                BuildUpdatePrompt();

                var handler = new UpdateDownloadHandler(partPath,
                    offset);
                handler.LimitBytes = (expectedTotal > 0
                    ? expectedTotal : UpdatePkgMaxBytes) - offset;
                var req = UnityWebRequest.Get(probe.Url);
                req.downloadHandler = handler;
                if (offset > 0)
                    req.SetRequestHeader("Range",
                        "bytes=" + offset + "-");
                ApplyUpdateRequestHeaders(req,
                    IsHaydenServerUrl(probe.Url));
                var op = req.SendWebRequest();
                long lastReceived = 0;
                float lastChange = Time.realtimeSinceStartup;
                float lastUi = 0f;
                float lastMetaSave = Time.realtimeSinceStartup;
                bool headerChecked = false;
                bool headerVerified = false; // 响应头校验通过才存元数据
                string responseEtag = "";
                bool badResponse = false; // 忽略 Range/范围不符
                float dripStart = Time.realtimeSinceStartup;
                long dripBytes = 0;
                while (!op.isDone)
                {
                    if (updateDlCancel)
                    {
                        req.Abort(); // 用户取消：保留 .part 可续
                        break;
                    }
                    long received = handler.Received;
                    // 慢速滴流判死：15 秒窗口收到不足 48KB
                    // （约 3.2KB/s，正常源再慢也不至于）判定
                    // 半死连接，换源续传，不无限等
                    if (Time.realtimeSinceStartup - dripStart >= 15f)
                    {
                        if (received - dripBytes < 49152
                            && !(expectedTotal > 0
                                && offset + received >= expectedTotal))
                        {
                            req.Abort();
                            break;
                        }
                        dripStart = Time.realtimeSinceStartup;
                        dripBytes = received;
                    }
                    if (offset + received
                        > UpdatePkgMaxBytes
                        || (expectedTotal > 0
                            && offset + received > expectedTotal))
                    {
                        req.Abort(); // 超总大小，防塞满磁盘/拼坏
                        break;
                    }
                    if (!headerChecked && req.responseCode > 0)
                    {
                        headerChecked = true;
                        long code = req.responseCode;
                        if (offset > 0 && code != 206)
                        {
                            // 源忽略 Range 回整包：中止并回滚，
                            // .part 保持续传起点不被错位数据污染
                            badResponse = true;
                            req.Abort();
                            break;
                        }
                        if (code == 206)
                        {
                            long rangeStart, rangeTotal;
                            if (ParseContentRange(
                                    req.GetResponseHeader(
                                        "Content-Range"),
                                    out rangeStart, out rangeTotal)
                                && (rangeStart != offset
                                    || (expectedTotal > 0
                                        && rangeTotal
                                            != expectedTotal)))
                            {
                                badResponse = true;
                                req.Abort();
                                break;
                            }
                            if (expectedTotal <= 0
                                && rangeTotal >= UpdatePkgMinBytes
                                && rangeTotal <= UpdatePkgMaxBytes)
                            {
                                expectedTotal = rangeTotal;
                                handler.LimitBytes =
                                    expectedTotal - offset;
                            }
                        }
                        if (!badResponse
                            && (code == 200 || code == 206))
                        {
                            // 响应头可信后才覆盖续传元数据，ETag
                            // 以实际响应为准（测速探针的作兜底）
                            headerVerified = true;
                            responseEtag = NormalizeEtag(
                                req.GetResponseHeader("ETag"));
                            if (responseEtag.Length == 0)
                                responseEtag = probe.Etag;
                            SaveUpdateDownloadMeta(expectedTotal,
                                responseEtag, host,
                                offset + handler.Received);
                        }
                    }
                    if (received != lastReceived)
                    {
                        lastReceived = received;
                        lastChange = Time.realtimeSinceStartup;
                    }
                    else if (Time.realtimeSinceStartup - lastChange
                        > UpdateStallTimeout)
                    {
                        req.Abort(); // 25 秒没数据，判定卡死换源
                        break;
                    }
                    long have = offset + received;
                    updateDlProgress = expectedTotal > 0
                        ? Mathf.Clamp01((float)have / expectedTotal)
                        : -1f;
                    if (Time.realtimeSinceStartup - lastUi > 0.25f)
                    {
                        lastUi = Time.realtimeSinceStartup;
                        if (expectedTotal > 0)
                        {
                            int pct = Mathf.RoundToInt(
                                Mathf.Clamp01(updateDlProgress)
                                    * 100f);
                            updateDlStatus = "正在下载… " + pct
                                + "%（" + (have / 1048576f)
                                    .ToString("0.0") + " / "
                                + (expectedTotal / 1048576f)
                                    .ToString("0.0") + " MB）";
                        }
                        else
                        {
                            updateDlStatus = "正在下载… "
                                + (have / 1048576f).ToString("0.0")
                                + " MB";
                        }
                        RefreshUpdateDownloadUi();
                    }
                    if (headerVerified
                        && Time.realtimeSinceStartup - lastMetaSave
                            > 2f)
                    {
                        lastMetaSave = Time.realtimeSinceStartup;
                        handler.FlushPart();
                        SaveUpdateDownloadMeta(expectedTotal,
                            responseEtag, host, have);
                    }
                    yield return null;
                }
                float wait = Time.realtimeSinceStartup + 1f;
                while (!op.isDone
                    && Time.realtimeSinceStartup < wait)
                    yield return null;
                long responseCode = req.responseCode;
                bool reqOk = op.isDone
                    && req.result == UnityWebRequest.Result.Success;
                if (badResponse) handler.TruncateTo(offset);
                handler.ClosePart();
                req.Dispose();

                long partLen = UpdateFileLength(partPath);
                // 只有真正下到数据（或响应头已验）才更新元数据；
                // 本源一字节没下就失败时保留旧 ETag 守卫
                if (headerVerified || partLen > offset)
                    SaveUpdateDownloadMeta(expectedTotal,
                        responseEtag.Length > 0
                            ? responseEtag : probe.Etag,
                        host, partLen);
                bool complete = expectedTotal > 0
                    && partLen == expectedTotal
                    && (reqOk || responseCode == 416);
                if (!complete && reqOk && expectedTotal <= 0)
                    complete = true; // 无总大小信息，以请求成功为准
                if (complete)
                {
                    // sha256 后台线程算，主线程不冻帧
                    updateDlStatus = "正在校验更新包…";
                    RefreshUpdateDownloadUi();
                    bool partOk = false;
                    yield return ValidateUpdatePackageRoutine(
                        partPath, ok2 => partOk = ok2);
                    if (partOk
                        && MoveUpdatePartToFinal(path))
                    {
                        ok = true;
                        break;
                    }
                    // 下完整但校验失败（拼坏/包被换）：删包整包
                    // 重下一次，再失败就报错，不无限循环
                    DiscardUpdatePart(path);
                    expectedTotal = probe.Total > 0
                        ? probe.Total : -1;
                    if (!freshRetried)
                    {
                        freshRetried = true;
                        i = -1;
                        continue;
                    }
                    break;
                }
                // 失败/中断/提前断开：保留 .part，换源续传
            }
            updateDownloading = false;
            if (ok)
            {
                updateDlProgress = 1f;
                FinishUpdateDownload(path);
            }
            else
            {
                long partLen = UpdateFileLength(partPath);
                updateDlProgress = expectedTotal > 0
                    ? Mathf.Clamp01((float)partLen / expectedTotal)
                    : 0f;
                updateDlStatus = updateDlCancel
                    ? "已取消下载" + (partLen > 0
                        ? "，已保存 " + (partLen / 1048576f)
                            .ToString("0.0")
                            + " MB，点下载更新可继续" : "")
                    : partLen > 0
                    ? "下载中断，已保存 " + (partLen / 1048576f)
                        .ToString("0.0")
                        + " MB，点下载更新可继续"
                    : "下载失败，检查网络后重试，或用手动下载";
                BuildUpdatePrompt();
            }
            dlFinished = true;
        }
        finally
        {
            updateDownloading = false;
            if (!dlFinished)
            {
                updateDlStatus = "下载出错，检查网络后重试，" +
                    "或用手动下载";
                if (updateShow) BuildUpdatePrompt();
            }
        }
    }

    private void RefreshUpdateDownloadUi()
    {
        if (updateDlLabel != null)
            updateDlLabel.text = updateDlStatus;
        if (updateDlBarFill != null)
        {
            float frac = Mathf.Clamp01(updateDlProgress);
            updateDlBarFill.gameObject.SetActive(frac > 0.01f);
            Place(updateDlBarFill.gameObject,
                updateDlBarX + updateDlBarW * frac / 2f,
                updateDlBarY,
                Mathf.Max(1f, updateDlBarW * frac), 8f);
        }
    }

    private void FinishUpdateDownload(string path)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!AndroidCanInstall())
        {
            updateDlStatus =
                "请在系统设置里允许「一起来掼蛋」安装应用，回来再点下载更新";
            BuildUpdatePrompt();
            AndroidOpenInstallSettings();
            return;
        }
        updateDlStatus = "下载完成，正在打开安装…";
        BuildUpdatePrompt();
        if (!AndroidInstallApk(path))
        {
            // 安装拉起失败：删缓存包，下次重新下载，
            // 不复用可能已损坏的包反复失败
            DeleteUpdatePackage(path);
            updateDlStatus = "打开安装失败，请重试下载或用手动下载";
            BuildUpdatePrompt();
        }
#elif UNITY_IOS && !UNITY_EDITOR
        // Hayden 2026-12-22：下载完安装包自动弹出系统
        // 分享页，方便直接导入签名工具；文件同时已在
        // 「文件」> 我的 iPhone > 一起来掼蛋
        updateDlStatus = "已保存到「文件」> 我的 iPhone > 一起来掼蛋";
        BuildUpdatePrompt();
        if (AotNative.ShareFile(path) == 0)
            ShowToast("更新包已下载，在「文件」App 里用侧载工具安装");
#else
        updateDlStatus = "下载完成";
        BuildUpdatePrompt();
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private static AndroidJavaObject AndroidActivity()
    {
        using (var player = new AndroidJavaClass(
                   "com.unity3d.player.UnityPlayer"))
            return player.GetStatic<AndroidJavaObject>(
                "currentActivity");
    }

    private static bool AndroidCanInstall()
    {
        try
        {
            using (var activity = AndroidActivity())
            using (var pm = activity.Call<AndroidJavaObject>(
                       "getPackageManager"))
                return pm.Call<bool>("canRequestPackageInstalls");
        }
        catch (Exception) { return true; }
    }

    private static void AndroidOpenInstallSettings()
    {
        try
        {
            using (var activity = AndroidActivity())
            using (var intent = new AndroidJavaObject(
                       "android.content.Intent",
                       "android.settings.MANAGE_UNKNOWN_APP_SOURCES"))
            using (var uriClass = new AndroidJavaClass(
                       "android.net.Uri"))
            using (var uri = uriClass.CallStatic<AndroidJavaObject>(
                       "parse", "package:" + Application.identifier))
            {
                intent.Call<AndroidJavaObject>("setData", uri);
                activity.Call("startActivity", intent);
            }
        }
        catch (Exception) { }
    }

    private static bool AndroidInstallApk(string path)
    {
        try
        {
            using (var activity = AndroidActivity())
            using (var file = new AndroidJavaObject(
                       "java.io.File", path))
            using (var provider = new AndroidJavaClass(
                       "com.qianboss1337.yiqilaiguandan.unity.GuandanFileProvider"))
            using (var uri = provider.CallStatic<AndroidJavaObject>(
                       "getUriForFile", activity,
                       // 与 AndroidPostProcess 写死的 authority
                       // 逐字一致，不靠 Application.identifier 拼
                       "com.qianboss1337.yiqilaiguandan.unity"
                           + ".fileprovider", file))
            using (var intent = new AndroidJavaObject(
                       "android.content.Intent",
                       "android.intent.action.VIEW"))
            {
                intent.Call<AndroidJavaObject>("setDataAndType", uri,
                    "application/vnd.android.package-archive");
                // FLAG_GRANT_READ_URI_PERMISSION | FLAG_ACTIVITY_NEW_TASK
                intent.Call<AndroidJavaObject>("addFlags", 1 | 0x10000000);
                activity.Call("startActivity", intent);
                return true;
            }
        }
        catch (Exception) { return false; }
    }
#endif

    // ------------------------------------------------ 运行日志导出/发送
    // 设置页日志行三钮（复制在 Main.cs CopyRunLog）：导出 txt
    // 落应用文档目录（与更新包同一 persistentDataPath，iOS
    // 已开 UIFileSharingEnabled，「文件」> 我的 iPhone >
    // 一起来掼蛋 可见）并拉起系统分享面板（可存到文件/发
    // 微信等）；发送把日志 gzip 后 POST 到服务器
    // /api/runlog，后台「运行日志」卡存档可下载。日志本身
    // 不含密码/卡密/房间密码/订阅/昵称（见 Main.cs 日志头
    // 注）；发送只带与查更新相同的版本/匿名设备标识/型号
    // 头，只发 Hayden 服务器双源（源序同查更新：IP 明文
    // 例外在名单内时 IP 第一、域名兜底，反之域名第一）。
    // FrameLogEnabled 关（正式版）时设置行隐藏、这里短路。
// iOS 分享文件走 AOT 桥 AotNative.ShareFile（同震动）；
// 网页导出走 AotNative.DownloadText（extern 在 Boot）

    private static string RunLogFileName()
    {
        return "YiQiLaiGuanDan-log-"
            + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt";
    }

    private void ExportRunLog()
    {
        if (!FrameLogEnabled) return;
        string name = RunLogFileName();
        RunLog(LOG_SAVE, "导出运行日志 " + name);
        string text = BuildRunLogText();
#if UNITY_WEBGL && !UNITY_EDITOR
        AotNative.DownloadText(name, text);
        ShowToast("运行日志已导出 " + name
            + "，在浏览器下载里找");
#else
        string path = System.IO.Path.Combine(
            Application.persistentDataPath, name);
        try
        {
            // 带 BOM 的 UTF-8：Windows 记事本打开中文不乱码
            System.IO.File.WriteAllText(path, text,
                new System.Text.UTF8Encoding(true));
        }
        catch (Exception)
        {
            ShowToast("导出失败，改用复制或发送日志");
            return;
        }
#if UNITY_IOS && !UNITY_EDITOR
        bool shared = AotNative.ShareFile(path) != 0;
        ShowToast(shared
            ? "已保存到「文件」> 我的 iPhone > 一起来掼蛋，也可直接分享"
            : "已保存到「文件」> 我的 iPhone > 一起来掼蛋：" + name);
#elif UNITY_ANDROID && !UNITY_EDITOR
        bool shared = AndroidShareFile(path);
        ShowToast(shared
            ? "运行日志已导出，可直接分享：" + name
            : "运行日志已导出到应用文件目录：" + name);
#else
        ShowToast("运行日志已导出：" + path);
#endif
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    // 安卓分享 txt：走与装 APK 同一个 GuandanFileProvider
    // content URI（provider 按扩展名给 text/plain），
    // ACTION_SEND 拉起系统分享面板
    private static bool AndroidShareFile(string path)
    {
        try
        {
            using (var activity = AndroidActivity())
            using (var file = new AndroidJavaObject(
                       "java.io.File", path))
            using (var provider = new AndroidJavaClass(
                       "com.qianboss1337.yiqilaiguandan.unity"
                           + ".GuandanFileProvider"))
            using (var uri = provider.CallStatic<AndroidJavaObject>(
                       "getUriForFile", activity,
                       "com.qianboss1337.yiqilaiguandan.unity"
                           + ".fileprovider", file))
            using (var intent = new AndroidJavaObject(
                       "android.content.Intent",
                       "android.intent.action.SEND"))
            {
                intent.Call<AndroidJavaObject>(
                    "setType", "text/plain");
                intent.Call<AndroidJavaObject>("putExtra",
                    "android.intent.extra.STREAM", uri);
                // FLAG_GRANT_READ_URI_PERMISSION
                intent.Call<AndroidJavaObject>("addFlags", 1);
                using (var intentClass = new AndroidJavaClass(
                           "android.content.Intent"))
                using (var chooser = intentClass
                           .CallStatic<AndroidJavaObject>(
                               "createChooser", intent,
                               "发送运行日志"))
                    activity.Call("startActivity", chooser);
                return true;
            }
        }
        catch (Exception) { return false; }
    }
#endif

    [Serializable]
    private class RunLogUploadResult
    {
        public bool ok;
        public string name;
        public string error;
    }

    private bool runLogSending;

    private void SendRunLog()
    {
        if (!FrameLogEnabled) return;
        if (runLogSending)
        {
            ShowToast("日志正在发送，等一下");
            return;
        }
        runLogSending = true;
        RunLog(LOG_BACKEND, "发送运行日志开始 事件="
            + logCount + " 尖峰=" + spikeCount);
        ShowToast("正在发送运行日志…");
        StartCoroutine(SendRunLogRoutine());
    }

    private static byte[] GzipBytes(byte[] raw)
    {
        using (var ms = new System.IO.MemoryStream())
        {
            using (var gz = new System.IO.Compression.GZipStream(
                       ms, System.IO.Compression
                           .CompressionLevel.Optimal))
                gz.Write(raw, 0, raw.Length);
            return ms.ToArray();
        }
    }

    private IEnumerator SendRunLogRoutine()
    {
        string text = BuildRunLogText();
        byte[] raw = System.Text.Encoding.UTF8.GetBytes(text);
        byte[] body = null;
#if UNITY_WEBGL && !UNITY_EDITOR
        try { body = GzipBytes(raw); } catch (Exception) { }
        yield return null;
#else
        // 压缩放后台线程：超长日志几 MB，主线程压会冻帧；
        // 文本已在主线程拼好（BuildRunLogText 用 Unity API）
        var task = System.Threading.Tasks.Task.Run(
            () => GzipBytes(raw));
        while (!task.IsCompleted) yield return null;
        if (!task.IsFaulted) body = task.Result;
#endif
        if (body == null || body.Length == 0) body = raw;
        bool gzipped = body != raw;
        // 双源顺序同查更新（BuildUpdateSources 的服务器两源）
        string ip = ServerConfig.HttpIpBase() + "/api/runlog";
        string dom = ServerConfig.HttpsDomainBase()
            + "/api/runlog";
        string[] urls = ServerConfig.IpCleartextAllowed
            ? new[] { ip, dom } : new[] { dom, ip };
        // 网页版按页面协议选源防混合内容（同 UpdateWebPing）
        if (IsWebExtras())
        {
            Uri pageUri;
            bool ipPage = Uri.TryCreate(
                    Application.absoluteURL ?? "",
                    UriKind.Absolute, out pageUri)
                && ServerConfig.IsPublicIpv4(pageUri.Host);
            urls = new[] { ipPage ? ip : dom };
        }
        string savedName = "";
        string lastError = "";
        foreach (string url in urls)
        {
            var req = new UnityWebRequest(url, "POST");
            req.uploadHandler = new UploadHandlerRaw(body);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.timeout = 60;
            req.SetRequestHeader("Content-Type",
                gzipped ? "application/gzip"
                    : "text/plain; charset=utf-8");
            if (gzipped)
                req.SetRequestHeader("Content-Encoding", "gzip");
            ApplyUpdateRequestHeaders(req, true);
            var op = req.SendWebRequest();
            while (!op.isDone) yield return null;
            if (req.result == UnityWebRequest.Result.Success
                && req.responseCode == 200)
            {
                try
                {
                    var data = JsonUtility
                        .FromJson<RunLogUploadResult>(
                            req.downloadHandler.text);
                    if (data != null && data.ok)
                        savedName = data.name ?? "";
                    else if (data != null)
                        lastError = data.error ?? "";
                }
                catch (Exception) { }
            }
            else
            {
                // 服务器明确拒绝（限速/过大）时换源也没用，
                // 把服务端一句话带出来；网络类失败才试下一源
                try
                {
                    var data = JsonUtility
                        .FromJson<RunLogUploadResult>(
                            req.downloadHandler.text);
                    if (data != null
                        && !string.IsNullOrEmpty(data.error))
                        lastError = data.error;
                }
                catch (Exception) { }
                if (req.responseCode == 429
                    || req.responseCode == 413
                    || req.responseCode == 400)
                {
                    req.Dispose();
                    break;
                }
            }
            req.Dispose();
            if (savedName != "") break;
        }
        runLogSending = false;
        if (savedName != "")
        {
            RunLog(LOG_BACKEND, "发送运行日志成功 " + savedName
                + " " + (body.Length / 1024) + "KB");
            ShowToast("运行日志已发送到服务器后台："
                + savedName);
        }
        else
        {
            RunLog(LOG_BACKEND, "发送运行日志失败 "
                + lastError);
            ShowToast(string.IsNullOrEmpty(lastError)
                ? "发送失败，检查网络后重试，或用导出txt"
                : "发送失败：" + lastError);
        }
    }

    // 设置页手动检查入口（照 check_update 激活逻辑）：已知有新版时
    // 直接去下载；其余立即手动开查（接管正在跑的自动轮次）
    public void CheckUpdateManual()
    {
        // 手动检查整包时顺带查热更（绕过节流，防重入
        // 在 HotfixCheckTrigger 内；下载完胶囊提示重启）
        HotfixCheckTrigger(2);
        if (updateStatus == "newer" && IsNewerVersion(updateTag))
        {
            // 弹更新弹窗选下载方式（应用内下载/手动下载），
            // 设置浮层先关掉，弹窗在首页层显示
            if (overlay == "settings") CloseOverlay();
            updatePending = true;
        }
        else
        {
            // 自动轮次中点按也立即手动开查（接管逻辑
            // 在 CheckForUpdateExtras）；状态文案立刻刷新，不等
            // 下一帧状态变化检测（status 可能本就是 checking）
            CheckForUpdateExtras(true);
            if (overlay == "settings")
            {
                extrasSettingsStatusSeen = updateStatus;
                BuildOverlay();
            }
        }
    }

    // 设置页检查更新行副标题（照 Godot 设置页文案）
    public string UpdateSettingsSubtitle()
    {
        string sub = "当前版本 " + AppVersion;
        switch (updateStatus)
        {
            case "checking": return sub + " · 正在检查";
            case "latest": return sub + " · 已是最新版本";
            case "failed": return sub + " · 检查失败，请确认网络后重试";
            case "newer": return sub + " · 发现新版本 " + updateTag;
            default: return sub;
        }
    }

    public string UpdateSettingsButtonText()
    {
        switch (updateStatus)
        {
            case "checking": return "检查中";
            case "latest": return "重新检查";
            case "failed": return "重新检查";
            case "newer": return "去下载";
            default: return "检查更新";
        }
    }

    // 设置页检查更新行（高 52，照 Godot 设置页该行：玻璃行圆角 26、
    // 左侧图标圈 + 标题 16/副标题 11、右侧风格按钮 118×34）；
    // 网页版不显示。返回行高，调用方据此下移后续内容
    private Button AboutRowButton(Transform parent, string title, float cx, float cy,
        float rowWidth, bool prominent, Action click)
    {
        const float width = 144f, height = 38f, rightInset = 14f;
        return ExtrasBtn(parent, title, cx + (rowWidth - width) / 2f - rightInset,
            cy, width, height, prominent, 16, click);
    }

    public float BuildUpdateSettingsRow(Transform parent, float cx,
        float cy, float w, out Action sync)
    {
        sync = null;
        if (IsWebExtras()) return 0f;
        GlassRow(parent, cx, cy, w, 52f);
        // 整行可点（照 Godot _add_btn 整行 rect），命中层在按钮下，
        // 点按钮本体走 Btn 按压反馈、点行内其余处走这里
        HitButton(parent, cx, cy, w, 52f,
            () => { ClickHaptic(); CheckUpdateManual(); });
        float left = cx - w / 2f;
        SettingsIcon(parent, left + 30f, cy, "restart");
        LabelLeft(parent, "检查更新", 16, Cream, left + 56f, cy - 7f);
        var subLabel = LabelLeft(parent,
            UpdateSettingsSubtitle(), 11,
            WithA(Cream, 0.6f), left + 56f, cy + 12f);
        var updBtn = AboutRowButton(parent, UpdateSettingsButtonText(),
            cx, cy, w, updateStatus == "newer",
            () => { ClickHaptic(); CheckUpdateManual(); });
        var btnLabel = updBtn != null
            ? updBtn.GetComponentInChildren<Text>() : null;
        // 状态变化原地同步副标题/按钮文案（签名不含状态，
        // 缓存命中与打开期间状态变化都走这里）
        sync = () =>
        {
            if (subLabel != null)
                subLabel.text = UpdateSettingsSubtitle();
            if (btnLabel != null)
                btnLabel.text = UpdateSettingsButtonText();
        };
        return 52f;
    }

    private static string StripEmoji(string txt)
    {
        // 更新说明里的表情不可控、子集字体未必有，过滤掉防方块
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < txt.Length; i++)
        {
            int c = txt[i];
            if (char.IsHighSurrogate(txt[i]) && i + 1 < txt.Length &&
                char.IsLowSurrogate(txt[i + 1]))
            {
                c = char.ConvertToUtf32(txt[i], txt[i + 1]);
                if (c >= 0x1F000) { i++; continue; }
                sb.Append(txt[i]);
                sb.Append(txt[i + 1]);
                i++;
                continue;
            }
            if (c == 0xFE0F || (c >= 0x2600 && c <= 0x27BF))
                continue;
            // 孤立代理字符直接丢弃，不带进 UI 文本
            if (char.IsSurrogate(txt[i])) continue;
            sb.Append(txt[i]);
        }
        return sb.ToString();
    }

    private List<string> WrapTextExtras(string txt, float size,
        float maxW)
    {
        var lines = new List<string>();
        string cur = "";
        // 按码点单元走，代理对不拆到两行（孤立代理跳过）
        for (int i = 0; i < txt.Length; i++)
        {
            string unit;
            if (char.IsHighSurrogate(txt[i]) && i + 1 < txt.Length
                && char.IsLowSurrogate(txt[i + 1]))
            {
                unit = txt.Substring(i, 2);
                i++;
            }
            else if (char.IsSurrogate(txt[i]))
            {
                continue;
            }
            else unit = txt[i].ToString();
            if (cur != "" && MeasureText(cur + unit, size) > maxW)
            {
                lines.Add(cur);
                cur = unit;
            }
            else
            {
                cur += unit;
            }
        }
        if (cur != "") lines.Add(cur);
        return lines;
    }

    private static float EaseOutBack(float v)
    {
        float t = Mathf.Clamp01(v);
        const float c = 1.70158f;
        return 1f + (c + 1f) * Mathf.Pow(t - 1f, 3f) +
               c * Mathf.Pow(t - 1f, 2f);
    }

    // 新版本弹窗（照 _draw_update_prompt 5100-5155）：V1.8 改
    // 透明玻璃双主题（GlassPanel，遮罩 GlassDimAlpha、芯
    // GlassCoreAlpha，与更新日志页四框一致），标题 25、副标题
    // 13.5、条目 15 行距 25，easeOutBack 缩放 0.82→1 + 淡入 0.45s
    private void BuildUpdatePrompt()
    {
        if (updatePromptRoot == null)
        {
            updateDim = MakePopupDim(extrasUpdateLayer);
            updateDim.raycastTarget = false;
            // 同公告遮罩：根外黑罩建时透明停用，显隐同步
            // 启用/清零停用，防启动预建后常驻变暗全屏
            updateDim.color = new Color(0f, 0f, 0f, 0f);
            updateDim.gameObject.SetActive(false);
            updatePromptRoot = new GameObject("UpdatePrompt",
                typeof(RectTransform), typeof(Canvas),
                typeof(GuandanGuardRaycaster),
                typeof(CanvasGroup));
            updatePromptRoot.transform.SetParent(
                extrasUpdateLayer, false);
            Full(updatePromptRoot);
            var updCanvas = updatePromptRoot.GetComponent<Canvas>();
            updCanvas.overrideSorting = true;
            updCanvas.sortingOrder = 70;
            updatePromptGroup = updatePromptRoot
                .GetComponent<CanvasGroup>();
            updateSeg = MakeSegment(updatePromptRoot.transform,
                "UpdateSeg");
            updateSegSig = null;
        }
        string segSig = btnStyle + "|" + W + "|" + SafeH
            + "|" + updateTag + "|" + updateNotes;
        if (updateSegSig != segSig)
        {
            updateSegSig = segSig;
            Clear(updateSeg);
            BuildUpdatePromptSeg();
        }
        RefreshUpdatePromptDynamic();
        bool visible = updateShow;
        SetCacheCanvases(updatePromptRoot, visible);
        if (updatePromptGroup != null)
        {
            updatePromptGroup.blocksRaycasts = visible;
            updatePromptGroup.interactable = visible;
        }
        var ray = updatePromptRoot
            .GetComponent<GraphicRaycaster>();
        if (ray != null) ray.enabled = visible;
        if (updateDim != null)
        {
            updateDim.gameObject.SetActive(visible);
            // 同公告：外层遮罩不吃点击，防全屏遮罩赢过按钮
            updateDim.raycastTarget = false;
            if (!visible)
                updateDim.color = new Color(0f, 0f, 0f, 0f);
        }
        ApplyUpdatePromptAnim();
    }

    // 下载动态段原地刷新：状态行/进度轨道填充/第三钮文案
    private void RefreshUpdatePromptDynamic()
    {
        if (updateDlLabel != null
            && updateDlLabel.text != updateDlStatus)
            updateDlLabel.text = updateDlStatus;
        if (updateDlTrack != null)
            SetActiveIfChanged(updateDlTrack.gameObject,
                updateDownloading);
        if (updateDlBarFill != null)
        {
            float frac = Mathf.Clamp01(updateDlProgress);
            SetActiveIfChanged(updateDlBarFill.gameObject,
                updateDownloading && frac > 0.01f);
            if (updateDownloading && frac > 0.01f)
                Place(updateDlBarFill.gameObject,
                    updateDlBarX + updateDlBarW * frac / 2f,
                    updateDlBarY,
                    Mathf.Max(1f, updateDlBarW * frac), 8f);
        }
        if (updateDlBtnLabel != null)
        {
            string label = updateDownloading
                ? (updateDlCancel ? "取消中…" : "取消下载")
                : "下载更新";
            if (updateDlBtnLabel.text != label)
                updateDlBtnLabel.text = label;
        }
    }

    private void BuildUpdatePromptSeg()
    {
        var root = updateSeg;
        float pw = Mathf.Min(640f, W - 48f);
        float ph = Mathf.Min(384f, SafeH - 24f);
        float px = (W - pw) / 2f;
        float py = (SafeH - ph) / 2f;
        float pcx = W / 2f;
        float pcy = SafeH / 2f;
        bool esport = btnStyle == "esport";

        // 全屏拦截层垫底（同公告）：挡首页、按钮同画布优先
        Panel(root, W / 2f, H / 2f, W + 320f, H + 320f,
            new Color(0f, 0f, 0f, 0f), false, true);
        // 阴影降到 0.30：太重会把玻璃芯后的首页压黑
        ExtrasShadow(root, pcx, pcy, pw, ph, 14f, 8f, 0.30f);
        GlassPanel(root, pcx, pcy, pw, ph);

        Color titleC = esport ? new Color(0.55f, 0.95f, 1.0f) : GoldLight;
        Color bodyC = esport ? new Color(0.88f, 0.97f, 1.0f) : Cream;
        GlassText(Label(root, "发现新版本 " + updateTag, 25, titleC,
            pcx, py + 40f, pw - 40f, 34));
        GlassText(Label(root, "当前版本 " + AppVersion, 13.5f,
            WithA(bodyC, 0.95f), pcx, py + 66f, pw - 40f, 20));

        // 日志滚动区：标题与下载区之间独立视口，触摸拖动/滚轮
        // 上下滚动看全全部条目；状态/进度/按钮固定在视口外。
        // 视口 Image 吃射线，滚动不穿透下层、不误触按钮。
        float viewTop = py + 86f;
        // 底部区（相对 py+ph）：滚动提示 -124、下载状态 -104、
        // 进度条 -84（高 8，下沿 -80）、按钮顶 -70，逐层不重叠
        float viewBot = py + ph - 132f;
        float viewH = Mathf.Max(60f, viewBot - viewTop);
        float viewW = pw - 36f;
        float lineH = 25f;
        var noteLines = new List<string[]>();
        foreach (string raw in updateNotes.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("- ") || line.StartsWith("* ")
                || line.StartsWith("• ") || line.StartsWith("● "))
                line = line.Substring(2);
            line = StripEmoji(line.Trim()).Trim();
            if (line == "") continue;
            bool first = true;
            foreach (string ln in WrapTextExtras(line, 15f,
                         viewW - 64f))
            {
                noteLines.Add(new[] { ln, first ? "1" : "" });
                first = false;
            }
        }
        if (noteLines.Count == 0)
            noteLines.Add(new[] { "新版本已发布", "1" });
        float contentH = noteLines.Count * lineH + 14f;
        float maxScroll = Mathf.Max(0f, contentH - viewH);
        updateNotesScroll = Mathf.Clamp(updateNotesScroll, 0f,
            maxScroll);

        var viewGo = new GameObject("UpdateNotesScroll",
            typeof(RectTransform), typeof(Image), typeof(Mask),
            typeof(ScrollRect));
        viewGo.transform.SetParent(root, false);
        Place(viewGo, pcx, viewTop + viewH / 2f, viewW, viewH);
        var viewImg = viewGo.GetComponent<Image>();
        viewImg.color = Color.white;
        viewImg.raycastTarget = true;
        viewGo.GetComponent<Mask>().showMaskGraphic = false;
        var contentGo = new GameObject("Content",
            typeof(RectTransform));
        contentGo.transform.SetParent(viewGo.transform, false);
        var contentRt = contentGo.GetComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0f, 1f);
        contentRt.anchorMax = new Vector2(1f, 1f);
        contentRt.pivot = new Vector2(0.5f, 1f);
        contentRt.sizeDelta = new Vector2(0f, contentH);
        contentRt.anchoredPosition =
            new Vector2(0f, updateNotesScroll);
        var scroll = viewGo.GetComponent<ScrollRect>();
        scroll.content = contentRt;
        scroll.viewport = viewGo.GetComponent<RectTransform>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.inertia = true;
        scroll.decelerationRate = 0.12f;
        scroll.scrollSensitivity = 46f;

        for (int i = 0; i < noteLines.Count; i++)
        {
            float dy = -contentH / 2f + 12f + i * lineH + lineH / 2f;
            if (noteLines[i][1] == "1")
                GlassText(LabelIn(contentGo.transform, "◆", 10,
                    titleC, -viewW / 2f + 26f, dy, 20, 18));
            GlassText(LabelInLeft(contentGo.transform,
                noteLines[i][0], 15f, bodyC, -viewW / 2f + 42f, dy));
        }

        // 滚动条（可滚时显示）：轨道+滑块随滚动位置移动
        if (maxScroll > 1f)
        {
            float trackX = pcx + viewW / 2f - 7f;
            float trackH = viewH - 10f;
            Panel(root, trackX, viewTop + viewH / 2f, 5f, trackH,
                WithA(bodyC, 0.18f), true, false, 2.5f);
            float thumbH = Mathf.Max(34f,
                trackH * viewH / contentH);
            var thumb = Panel(root, trackX, viewTop + 5f + thumbH / 2f,
                5f, thumbH, WithA(titleC, 0.85f), true, false, 2.5f);
            System.Action placeThumb = () =>
            {
                float f = maxScroll > 0f
                    ? Mathf.Clamp01(contentRt.anchoredPosition.y
                        / maxScroll) : 0f;
                Place(thumb.gameObject, trackX,
                    viewTop + 5f + thumbH / 2f
                        + f * (trackH - thumbH), 5f, thumbH);
            };
            placeThumb();
            scroll.onValueChanged.AddListener(v =>
            {
                updateNotesScroll = Mathf.Clamp(
                    contentRt.anchoredPosition.y, 0f, maxScroll);
                placeThumb();
            });
            GlassText(Label(root, "上下滑动查看全部", 11f,
                WithA(bodyC, 0.85f), pcx, viewBot + 8f,
                pw - 60f, 16));
        }

        float bw = 150f;
        float bh = 46f;
        float by = py + ph - 24f - bh / 2f; // 按钮顶 py+ph-70

        // 下载状态行（进度/结果），平时为空；进度更新只改
        // 文字与填充条，不重建弹窗防闪烁。V1.8 上移：旧进度条
        // 中心 py+ph-72、下沿 -68，压按钮顶 -70 共 2pt；新中心
        // -84、下沿 -80，与按钮顶留 10pt，状态行同步上移到
        // -104（下沿 -94，与条上沿 -88 留 6pt）。
        updateDlLabel = GlassText(Label(root, updateDlStatus, 14,
            bodyC, pcx, py + ph - 104f, pw - 60f, 20));
        // 条宽与三按钮行同宽（定版图条两端对齐按钮行）
        updateDlBarW = Mathf.Min(pw - 72f, bw * 3f + 28f);
        updateDlBarX = pcx - updateDlBarW / 2f;
        updateDlBarY = py + ph - 84f;
        updateDlTrack = Panel(root, pcx, updateDlBarY,
            updateDlBarW, 8f,
            new Color(1f, 1f, 1f, 0.75f), true, false, 4f);
        updateDlTrack.gameObject.SetActive(updateDownloading);
        float frac = Mathf.Clamp01(updateDlProgress);
        updateDlBarFill = Panel(root,
            updateDlBarX + updateDlBarW * frac / 2f, updateDlBarY,
            Mathf.Max(1f, updateDlBarW * frac), 8f, titleC,
            true, false, 4f);
        updateDlBarFill.gameObject.SetActive(
            updateDownloading && frac > 0.01f);

        ExtrasBtn(root, "稍后", pcx - bw - 14f, by, bw, bh,
            false, 17, () =>
            {
                ClickHaptic();
                if (!updateDownloading) CloseUpdatePrompt();
            });
        ExtrasBtn(root, "手动下载", pcx, by, bw, bh,
            false, 17, () =>
            {
                ClickHaptic();
                string url = updateUrl != "" ? updateUrl
                                             : UpdateFallbackUrl;
                if (!updateDownloading) CloseUpdatePrompt();
                OpenExternalUrl(url);
            });
        var dlBtn = ExtrasBtn(root,
            updateDownloading
                ? (updateDlCancel ? "取消中…" : "取消下载")
                : "下载更新",
            pcx + bw + 14f, by, bw, bh,
            true, 17, () =>
            {
                ClickHaptic();
                if (updateDownloading)
                {
                    // 取消只置标志，协程中止请求后保留 .part
                    updateDlCancel = true;
                    updateDlStatus = "正在取消…";
                    BuildUpdatePrompt();
                }
                else StartUpdateDownload();
            });
        updateDlBtnLabel =
            dlBtn.GetComponentInChildren<Text>(true);
    }

    private void ApplyUpdatePromptAnim()
    {
        if (updateDim != null)
            updateDim.color = new Color(0f, 0f, 0f,
                GlassDimAlpha * EaseOutCubic(updateT));
        if (updatePromptRoot == null) return;
        float e = EaseOutBack(updateT);
        float sc = Mathf.Lerp(0.82f, 1f, e);
        updatePromptRoot.transform.localScale = new Vector3(sc, sc, 1f);
        if (updatePromptGroup != null)
            updatePromptGroup.alpha = Mathf.Clamp01(updateT * 1.8f);
    }

    // 启动预热：更新弹窗真建一遍再同帧拆掉（字形/玻璃/
    // 滚动区/按钮进缓存），真弹窗状态全部保存恢复，
    // 不改 updateShow/待弹/下载状态，不发网络。
    private void WarmUpdatePromptBuild()
    {
        if (!extrasInited || extrasUpdateLayer == null
            || updateShow || updateDownloading)
            return;
        string keepTag = updateTag, keepNotes = updateNotes;
        string keepStatus = updateDlStatus;
        float keepScroll = updateNotesScroll;
        float keepProgress = updateDlProgress;
        float keepT = updateT;
        string keepPendingName = pendingVisibleName;
        var keepPendingRoot = pendingVisibleRoot;
        var keepPendingGroup = pendingVisibleGroup;
        var keepPendingDim = pendingVisibleDim;
        try
        {
            updateTag = AppVersion;
            updateNotes = "启动预热条目一\n启动预热条目二\n"
                + "启动预热条目三\n启动预热条目四\n"
                + "启动预热条目五\n启动预热条目六\n"
                + "启动预热条目七\n启动预热条目八\n"
                + "启动预热条目九\n启动预热条目十\n"
                + "启动预热条目十一\n启动预热条目十二";
            updateDlStatus = "";
            updateNotesScroll = 0f;
            updateDlProgress = 0f;
            updateT = 1f;
            BuildUpdatePrompt();
        }
        finally
        {
            CloseUpdatePrompt();
            updateTag = keepTag;
            updateNotes = keepNotes;
            updateDlStatus = keepStatus;
            updateNotesScroll = keepScroll;
            updateDlProgress = keepProgress;
            updateT = keepT;
            pendingVisibleName = keepPendingName;
            pendingVisibleRoot = keepPendingRoot;
            pendingVisibleGroup = keepPendingGroup;
            pendingVisibleDim = keepPendingDim;
        }
    }

    // ------------------------------------------------------------ 首页右上角
    // 照 Godot _draw_changelog_btn（3632-3649）：开源许可（左）+
    // 更新日志（右），高 33、y=6、右距 safeM+14、间距 10，
    // 宽 = 16*2+16+6+实测文字宽（约 110），doc 图标 14 + 文字 14，
    // 风格跟随设置按钮风格。挂 homeLayer 最上层（漂浮牌之上、
    // overlay 之下），BuildHome 重建后由 UpdateExtras 轮询补挂。
    private GameObject homeTopRoot;
    private string homeTopSig = "";
    private string homeTopSigStyle;
    private int homeTopSigSafe = int.MinValue;

    private void EnsureHomeTopButtons()
    {
        if (homeLayer == null || state != "home") return;
        // 每帧调用：字段比对代替拼签名串（原每帧分配字符串）
        int safeKey = Mathf.RoundToInt(safeM * 2f);
        if (homeTopRoot != null &&
            homeTopSigStyle == btnStyle &&
            homeTopSigSafe == safeKey &&
            homeTopRoot.transform.parent == homeLayer)
        {
            KeepHomeTopVisible();
            return;
        }
        if (homeTopRoot != null)
        {
            homeTopRoot.SetActive(false);
            Destroy(homeTopRoot);
            homeTopRoot = null;
        }
        homeTopSigStyle = btnStyle;
        homeTopSigSafe = safeKey;
        homeTopSig = btnStyle + "|" + safeKey;
        homeTopRoot = new GameObject("HomeTopBtns",
            typeof(RectTransform), typeof(Canvas),
            typeof(GuandanGuardRaycaster));
        homeTopRoot.transform.SetParent(homeLayer, false);
        Full(homeTopRoot);
        // 独立子画布：换风格补挂两钮只重排本层，不连带
        // 首页根画布；层序仍由 SetAsLastSibling 保最上
        var root = homeTopRoot.transform;
        float logW = 54f + MeasureText("更新日志", 14f);
        float logCx = W - safeM - 14f - logW / 2f;
        float cy = 6f + 33f / 2f;
        MakeHomeTopBtn(root, "更新日志", logCx, cy, logW,
            () => OpenExtrasPage("changelog"));
        KeepHomeTopVisible();
    }

    private void KeepHomeTopVisible()
    {
        if(homeTopRoot==null || homeTopRoot.transform.parent!=homeLayer)return;
        if(homeTopRoot.transform.GetSiblingIndex()!=homeLayer.childCount-1)
            homeTopRoot.transform.SetAsLastSibling();
    }

    private void MakeHomeTopBtn(Transform root, string label, float cx,
        float cy, float w, Action open)
    {
        Btn(root, "", cx, cy, w, 33f, false, 14f, () =>
        {
            if (overlay != "" || !launchDone || announceShow ||
                updateShow)
                return;
            ClickHaptic();
            open();
        }, isolatePress: true);
        var vis = RegisterHomeBtnVisual();
        Color fg = StyleFg();
        IconIn(vis, "doc", -w / 2f + 24f, 0f, 14f, fg);
        float tw = MeasureText(label, 14f);
        LabelIn(vis, label, 14f, fg,
            -w / 2f + 38f + tw / 2f, 0f, tw + 4f, 20f,
            TextAnchor.MiddleLeft);
    }

    // ------------------------------------------------------------ 日志/许可浮层
    // 与其他弹窗统一：单层变暗遮罩在缩放根之外（黑 0.62），
    // 开 0.30s easeOutCubic 缩放 0.92→1、关照
    // _close_overlay 公式；点面板外关闭。页面建在 overlayLayer，
    // Main.BuildOverlay 不认识这两页，尺寸变化重建后由
    // UpdateExtrasPage 轮询补挂（滚动位置保留）。
    private GameObject extrasPageRoot;
    private Image extrasPageDim;
    private CanvasGroup extrasPageGroup;
    private string extrasPageKind = "";
    private float extrasOverlayT;
    private float extrasAppliedAlpha = 1f; // 上帧已写 alpha
    private bool extrasOverlayClosing;
    private float extrasCloseScale = 1f; // 关闭冻结缩放
    private float changelogScroll;
    private float licensesScroll;
    private RectTransform extrasPageContentRt;
    private GameObject extrasPageContainer;
    // 日志/许可内容分帧构建迭代器（同设置/规则）：点按当帧
    // 只出骨架，每帧一区块，单帧目标 <12ms。原先首次打开
    // 日志页处理 35.7ms+下一帧 107ms（第五份日志）。
    private System.Collections.IEnumerator extrasPageSteps;
    private string extrasPendingKind = "";
    private int extrasChunkIdx; // 日志:分帧构建块号/累计耗时
    private float extrasChunkTotalMs;
    // 分块子画布登记（同设置/规则）：正在建的/当前可见的
    private List<CanvasGroup> extrasChunkGroups;
    private List<CanvasGroup> activeExtrasChunkGroups;
    // 更新日志离屏建完再整页显示（同规则，见 Main 字段
    // 注释）：内容块 alpha 0+关射线分帧建、动画暂停，
    // 建完恢复射线整页淡入。许可已达标不走此路。
    private bool extrasPendingOffscreen;
    private int extrasSkeletonChunks;

    private float ExtrasAlphaNow()
    {
        return OverlayFade(extrasOverlayT);
    }

    private void OpenExtrasPage(string kind)
    {
        // 设置/规则关闭中被程序打开本页：先收尾藏净，
        // 不让它停在半透明残影（其 Update 只在 overlay
        // 为设置/规则时推进，改名后永不收尾）
        if (overlayClosing)
            FinishCloseOverlay();
        // 关一半再开同页：t 连续反向，不重置 alpha
        bool reopenSame = overlay == kind
            && extrasOverlayClosing;
        overlay = kind;
        if (!reopenSame)
            extrasOverlayT = OverlayOpenFrom;
        else
            // 同帧关闭又重开：关闭已藏文字而 t/applied
            // 仍为 1，Apply 早退永不写回（同 Main 处）；
            // 清标记强制全量写回 alpha+射线
            extrasAppliedAlpha = -1f;
        extrasOverlayClosing = false;
        LogOverlayAnimEdge(kind, "打开开始", extrasOverlayT,
            activeExtrasChunkGroups != null
                ? activeExtrasChunkGroups.Count : 0);
        if (kind == "changelog") changelogScroll = 0f;
        else licensesScroll = 0f;
        long openT = FrameLogEnabled ? NowTick() : 0;
        OverlayCache preCache;
        bool cacheHit = overlayCaches.TryGetValue(kind, out preCache)
            && preCache.Sig == ExtrasPageSig(kind)
            && preCache.Container != null;
        // 预建半成品接管续建；已预建完成则 cacheHit 为真、
        // BuildExtrasPage 走缓存命中整页淡入秒出
        if (!AdoptExtrasPrebuild(kind))
            BuildExtrasPage(true);
        if (reopenSame) ApplyExtrasPageAnim();
        if (FrameLogEnabled)
        {
            LogOverlayVisual(kind,
                extrasPageSteps != null
                    ? (extrasPendingOffscreen
                        ? "离屏建完再显示" : "骨架分帧")
                    : cacheHit ? "缓存命中" : "同步建成",
                extrasPageRoot, extrasPageGroup, extrasPageDim,
                extrasPageContainer,
                GlassDimAlpha, GlassCoreAlpha,
                TickMs(openT, NowTick()));
            ArmOverlayVisible(kind, extrasPageRoot,
                extrasPageGroup, extrasPageDim);
        }
    }

    private string ExtrasPageSig(string kind)
    {
        return ExtrasPageSigFor(kind, btnStyle);
    }

    private string ExtrasPageSigFor(string kind, string style)
    {
        return kind + "|" + SafeH + "|" + safeM + "|" + style;
    }

    // 日志/许可页缓存（同设置/规则）：首次构建 46-51ms，
    // 缓存后打开只显隐；容器自带子画布+守卫射线器
    private void BuildExtrasPage(bool defer = false)
    {
        string kind = overlay;
        OverlayCache cache;
        bool extrasHit = overlayCaches.TryGetValue(kind,
                out cache)
            && cache.Sig == ExtrasPageSig(kind)
            && cache.Container != null;
        if (!extrasHit)
        {
            // 另一风格缓存命中（双风格启动预建）：与当前
            // 缓存互换直接显，不分帧重建
            OverlayCache alt;
            if (overlayAltCaches.TryGetValue(kind, out alt)
                && alt != null
                && alt.Sig == ExtrasPageSig(kind)
                && alt.Container != null)
            {
                OverlayCache cur;
                overlayCaches.TryGetValue(kind, out cur);
                overlayCaches[kind] = alt;
                if (cur != null && cur.Container != null)
                    overlayAltCaches[kind] = cur;
                else
                    overlayAltCaches.Remove(kind);
                cache = alt;
                extrasHit = true;
            }
        }
        if (extrasHit)
        {
            HideOverlayCaches();
            cache.Container.transform.SetAsLastSibling();
            SetOverlayCacheVisible(cache, true);
            activeExtrasChunkGroups = cache.ChunkGroups;
            extrasPageContainer = cache.Container;
            extrasPageRoot = cache.Root;
            extrasPageGroup = cache.Group;
            extrasPageDim = cache.Dim;
            extrasPageKind = kind;
            extrasPageContentRt = cache.ScrollRt;
            if (extrasPageContentRt != null)
                extrasPageContentRt.anchoredPosition =
                    new Vector2(0f,
                        kind == "changelog" ? changelogScroll
                            : licensesScroll);
            ApplyExtrasPageAnim();
            return;
        }
        if (cache != null && cache.Container != null)
        {
            SetOverlayCacheVisible(cache, false);
            Destroy(cache.Container);
            overlayCaches.Remove(kind);
        }
        if (kind != "changelog" && kind != "licenses") return;
        var root = BeginExtrasPage(kind);
        extrasChunkGroups = new List<CanvasGroup>();
        activeExtrasChunkGroups = extrasChunkGroups;
        if (defer)
        {
            // 点按当帧只出骨架，内容每小块一块渐进补齐，
            // 遮罩已可点外关闭。日志页骨架必须是真玻璃框
            // 本身（阴影+GlassPanel，芯 GlassCoreAlpha）：
            // 原实心深蓝板 alpha 0.97 建后从不移除、垫在
            // 玻璃芯下，整页变不透明（Hayden 反馈）；现骨架
            // 即最终面板，内容步骤不再重复建框，透明度与
            // 更新弹窗/公告弹窗三处一致
            float pw = kind == "changelog"
                ? Mathf.Min(680f, W - 56f)
                : Mathf.Min(720f, W - 48f);
            float ph = kind == "changelog"
                ? Mathf.Min(458f, SafeH - 32f) : SafeH - 36f;
            extrasPendingOffscreen = kind == "changelog";
            var skel = OverlayChunk(root, extrasChunkGroups,
                false, ExtrasAlphaNow());
            // 日志/许可骨架同为真玻璃框（双风格预览定版）
            ExtrasShadow(skel, W / 2f, SafeH / 2f, pw, ph,
                14f, 8f, 0.30f);
            GlassPanel(skel, W / 2f, SafeH / 2f, pw, ph);
            extrasSkeletonChunks = extrasChunkGroups.Count;
            extrasPendingKind = kind;
            extrasChunkIdx = 0;
            extrasChunkTotalMs = 0f;
            extrasPageSteps = kind == "changelog"
                ? BuildChangelogSteps(root, true)
                : BuildLicensesSteps(root, true);
            ApplyExtrasPageAnim();
            return;
        }
        extrasPendingOffscreen = false;
        var steps = kind == "changelog"
            ? BuildChangelogSteps(root, false)
            : BuildLicensesSteps(root, false);
        int chunkIdx = 0;
        float chunkTotal = 0f;
        while (true)
        {
            long chunkT = FrameLogEnabled ? NowTick() : 0;
            bool more = steps.MoveNext();
            if (FrameLogEnabled)
            {
                float chunkMs = TickMs(chunkT, NowTick());
                chunkIdx++;
                chunkTotal += chunkMs;
                LogOverlayChunk(kind, chunkIdx, chunkMs,
                    chunkTotal, !more, "同步");
            }
            if (!more) break;
        }
        RegisterExtrasPageCache(kind);
    }

    private void RegisterExtrasPageCache(string kind)
    {
        OverlayCache staleReg;
        if (overlayCaches.TryGetValue(kind, out staleReg)
            && staleReg.Container != null
            && staleReg.Container != extrasPageContainer)
            Destroy(staleReg.Container);
        overlayCaches[kind] = new OverlayCache
        {
            Sig = ExtrasPageSig(kind),
            Container = extrasPageContainer,
            ContainerCanvas = extrasPageContainer != null
                ? extrasPageContainer.GetComponent<Canvas>() : null,
            ContainerRaycaster = extrasPageContainer != null
                ? extrasPageContainer
                    .GetComponent<GraphicRaycaster>() : null,
            Root = extrasPageRoot,
            Group = extrasPageGroup,
            Dim = extrasPageDim,
            ScrollRt = extrasPageContentRt,
            ChunkGroups = extrasChunkGroups,
        };
        extrasChunkGroups = null;
    }

    // 每帧推进一块日志/许可内容；关闭/切页取消不留半成品
    private void StepExtrasPageBuild()
    {
        if (extrasPageSteps == null) return;
        if (overlay != extrasPendingKind || extrasOverlayClosing)
        {
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, extrasPendingKind
                    + " 构建取消 已建块=" + extrasChunkIdx
                    + " 累计=" + F1(extrasChunkTotalMs) + "ms");
            if (extrasPageContainer != null
                && !overlayCaches.ContainsKey(extrasPendingKind))
                Destroy(extrasPageContainer);
            extrasPageSteps = null;
            extrasPendingKind = "";
            extrasPendingOffscreen = false;
            extrasChunkGroups = null;
            activeExtrasChunkGroups = null;
            return;
        }
        long chunkT = FrameLogEnabled ? NowTick() : 0;
        bool more = extrasPageSteps.MoveNext();
        if (FrameLogEnabled)
        {
            float chunkMs = TickMs(chunkT, NowTick());
            extrasChunkIdx++;
            extrasChunkTotalMs += chunkMs;
            LogOverlayChunk(extrasPendingKind, extrasChunkIdx,
                chunkMs, extrasChunkTotalMs, !more, "分帧");
        }
        if (more) return;
        string kind = extrasPendingKind;
        extrasPageSteps = null;
        extrasPendingKind = "";
        if (extrasPendingOffscreen)
        {
            extrasPendingOffscreen = false;
            RestoreOffscreenChunks(extrasChunkGroups,
                extrasSkeletonChunks);
            extrasOverlayT = OverlayOpenFrom;
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, kind
                    + " 离屏建完整页显示 块=" + extrasChunkIdx);
            ApplyExtrasPageAnim();
        }
        RegisterExtrasPageCache(kind);
    }

    // 回首页/开局清日志许可待建状态（同 ResetOverlayState）：
    // 待建容器带全屏遮罩，不清会挡首页按钮
    private void ResetExtrasPageState()
    {
        extrasPageSteps = null;
        extrasPendingKind = "";
        extrasPendingOffscreen = false;
        extrasChunkGroups = null;
        activeExtrasChunkGroups = null;
        extrasOverlayClosing = false;
        if (extrasPageContainer != null
            && !overlayCaches.ContainsValue(
                FindCacheByContainer(extrasPageContainer)))
            Destroy(extrasPageContainer);
        extrasPageContainer = null;
        extrasPageRoot = null;
        extrasPageGroup = null;
        extrasPageDim = null;
        extrasPageContentRt = null;
        extrasPageKind = "";
    }

    private OverlayCache FindCacheByContainer(GameObject c)
    {
        foreach (var kv in overlayCaches)
            if (kv.Value != null && kv.Value.Container == c)
                return kv.Value;
        return null;
    }

    private void CloseExtrasPage()
    {
        if (extrasPageSteps != null)
        {
            // 内容未补齐就关：取消待建销毁骨架，不留半成品
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, extrasPendingKind
                    + " 构建取消(关闭) 已建块=" + extrasChunkIdx
                    + " 累计=" + F1(extrasChunkTotalMs) + "ms");
            extrasPageSteps = null;
            extrasPendingKind = "";
            extrasPendingOffscreen = false;
            extrasChunkGroups = null;
            activeExtrasChunkGroups = null;
            if (extrasPageContainer != null)
                Destroy(extrasPageContainer);
            extrasPageContainer = null;
            extrasPageRoot = null;
            extrasPageGroup = null;
            extrasPageDim = null;
            extrasPageContentRt = null;
            overlay = "";
            extrasPageKind = "";
            HideOverlayCaches();
            return;
        }
        if (extrasPageRoot == null)
        {
            overlay = "";
            extrasPageKind = "";
            extrasPageDim = null;
            HideOverlayCaches();
            return;
        }
        if (extrasOverlayClosing) return;
        extrasOverlayClosing = true; // t 连续递减，不跳变
        extrasCloseScale = extrasPageRoot != null
            ? extrasPageRoot.transform.localScale.x : 1f;
        // 四页关闭先藏文字只淡面板（Hayden 拍板 v16
        // 更新日志、v17 推广四页）：同帧写文字块
        // alpha 0，不等下一帧 Update
        ApplyExtrasPageAnim();
        LogOverlayAnimEdge(extrasPageKind, "关闭开始",
            extrasOverlayT,
            activeExtrasChunkGroups != null
                ? activeExtrasChunkGroups.Count : 0);
    }

    private Transform BeginExtrasPage(string kind)
    {
        HideOverlayCaches();
        extrasPageContainer = new GameObject(
            "OverlayCache_" + kind, typeof(RectTransform),
            typeof(Canvas), typeof(GuandanGuardRaycaster));
        extrasPageContainer.transform.SetParent(
            overlayCacheLayer, false);
        Full(extrasPageContainer);
        extrasPageDim = MakePopupDim(
            extrasPageContainer.transform, CloseExtrasPage);
        extrasPageRoot = new GameObject("ExtrasPage",
            typeof(RectTransform), typeof(CanvasGroup));
        extrasPageRoot.transform.SetParent(
            extrasPageContainer.transform, false);
        Full(extrasPageRoot);
        extrasPageGroup = extrasPageRoot.GetComponent<CanvasGroup>();
        extrasPageKind = kind;
        var root = extrasPageRoot.transform;
        ApplyExtrasPageAnim();
        return root;
    }

    private void ApplyExtrasPageAnim()
    {
        if (!extrasOverlayClosing && extrasOverlayT >= 1f
            && extrasAppliedAlpha >= 1f
            && extrasPageRoot != null
            && extrasPageRoot.transform.localScale.x == 1f)
            return; // 终态同值不写，免标脏（alpha 未写满
                    // 1 时先补最后一笔，见 Main 同处注释）
        if (extrasPageDim != null)
        {
            float f = OverlayFade(extrasOverlayT);
            // 日志/许可透明玻璃：遮罩与更新弹窗同 GlassDimAlpha
            float dimA = GlassDimAlpha;
            var dimColor = new Color(0f, 0f, 0f, dimA * f);
            if (extrasPageDim.color != dimColor)
                extrasPageDim.color = dimColor;
        }
        if (extrasPageRoot == null) return;
        float sc = OverlayScaleNow(extrasOverlayT,
            extrasOverlayClosing, extrasCloseScale);
        extrasAppliedAlpha = ExtrasAlphaNow();
        if (extrasPageRoot.transform.localScale.x != sc)
            extrasPageRoot.transform.localScale =
                new Vector3(sc, sc, 1f);
        if (extrasPageGroup != null
            && extrasPageGroup.alpha != ExtrasAlphaNow())
            extrasPageGroup.alpha = ExtrasAlphaNow();
        // 分块子画布不继承父级 alpha，逐块同步；
        // 离屏构建期内容块保持 alpha 0
        if (extrasPendingOffscreen && extrasPageSteps != null)
            ApplyOffscreenChunks(activeExtrasChunkGroups,
                extrasSkeletonChunks, ExtrasAlphaNow());
        else if (extrasOverlayClosing)
            // 四页关闭先藏文字只淡面板（Hayden 拍板
            // v16 更新日志、v17 推广四页）：第 0 块是
            // 玻璃面板骨架照常淡出，其余文字/标题/
            // 按钮块 alpha 直接 0，字体拖影不再呈现。
            // 只写 alpha 不关画布，不触发重排/图集；
            // 关一半再开 closing 置 false 后逐块写回
            // 全 alpha，文字自动恢复；隐藏终态
            // SetOverlayCacheVisible 全块 alpha 归零。
            SetClosingChunkAlpha(activeExtrasChunkGroups,
                ExtrasAlphaNow());
        else
        {
            SetChunkGroupsAlpha(activeExtrasChunkGroups,
                ExtrasAlphaNow());
            // 关闭时关掉的文字块射线重开/打开时恢复
            SetChunkGroupsRaycast(activeExtrasChunkGroups,
                true);
        }
    }

    private void UpdateExtrasPage(float dt)
    {
        if (overlay != "changelog" && overlay != "licenses")
        {
            if (extrasPageRoot == null)
            {
                extrasPageKind = "";
                extrasPageContentRt = null;
            }
            return;
        }
        // 动画期长帧让路：上一帧已超 12ms 就跳过本帧
        // 内容构建，保过渡帧率；骨架已可见，内容晚一帧
        if (extrasPendingOffscreen
            || !(extrasOverlayT < 1f && dt > 0.012f))
        try { StepExtrasPageBuild(); }
        catch (System.Exception ex)
        {
            RunLog(LOG_OVERLAY_BUILD, extrasPendingKind
                + " 构建异常取消 " + ex.GetType().Name);
            ResetExtrasPageState();
            overlay = "";
            HideOverlayCaches();
            return;
        }
        if ((extrasPageRoot == null || extrasPageKind != overlay)
            && extrasPageSteps == null)
            BuildExtrasPage();
        if (extrasPageContentRt != null)
        {
            float y = extrasPageContentRt.anchoredPosition.y;
            if (overlay == "changelog") changelogScroll = y;
            else licensesScroll = y;
        }
        float adt = OverlayAnimDt(dt);
        if (extrasOverlayClosing)
        {
            extrasOverlayT -= adt / OverlayCloseDur;
            if (extrasOverlayT <= OverlayCloseCutT) // 截尾
            {
                LogOverlayAnimEdge(extrasPageKind, "关闭结束",
                    extrasOverlayT,
                    activeExtrasChunkGroups != null
                        ? activeExtrasChunkGroups.Count : 0);
                overlay = "";
                extrasPageKind = "";
                extrasPageRoot = null;
                extrasPageGroup = null;
                extrasPageDim = null;
                extrasPageContentRt = null;
                extrasOverlayClosing = false;
                extrasPageContainer = null;
                HideOverlayCaches();
                return;
            }
        }
        else if (!(extrasPendingOffscreen
            && extrasPageSteps != null))
        {
            extrasOverlayT = Mathf.Min(1f,
                extrasOverlayT + adt / OverlayOpenDur);
        }
        ApplyExtrasPageAnim();
        if (extrasOverlayClosing || extrasOverlayT < 1f)
            LogOverlayAnimFrame(extrasPageKind, dt,
                extrasOverlayT, extrasOverlayClosing,
                extrasPageGroup, activeExtrasChunkGroups,
                extrasPageDim, extrasPageRoot);
    }

    // 滚动区：默认视口铺满面板内侧（面板内任意处可拖，照 Godot
    // press_kind=scroll），上下靠遮罩带裁切；内容高按 Godot
    // content_h 补视口差，保证最大滚动量一致。无惯性（Godot 1:1 跟手）
    // clipToView=true（透明玻璃页）：视口只占 viewTop..viewBot
    // 并直接裁切，标题/按钮区不再靠不透明遮罩带藏滚动内容，
    // 内容高不再补视口差。
    private class ExtrasScrollCtx
    {
        public Transform Content;
        // 当前分块子画布（Content* 落点）；null 时落 Content
        public Transform Chunk;
        public float ViewX;
        public float ViewTop;
        public float ViewW;
        public float ContentH;
    }

    private ExtrasScrollCtx MakeExtrasScroll(Transform root, float px,
        float py, float pw, float ph, float viewTop, float viewBot,
        float contentH, float savedScroll, bool clipToView = false)
    {
        float viewH = clipToView ? viewBot - viewTop : ph - 6f;
        float totalH = clipToView
            ? contentH
            : contentH + (viewH - (viewBot - viewTop));
        var viewGo = new GameObject("ExtrasScrollView",
            typeof(RectTransform), typeof(Image), typeof(Mask),
            typeof(ScrollRect));
        viewGo.transform.SetParent(root, false);
        Place(viewGo, px + pw / 2f,
            clipToView ? (viewTop + viewBot) / 2f : py + ph / 2f,
            pw - 6f, viewH);
        var viewImg = viewGo.GetComponent<Image>();
        viewImg.color = Color.white;
        viewImg.raycastTarget = true;
        viewGo.GetComponent<Mask>().showMaskGraphic = false;

        var contentGo = new GameObject("Content",
            typeof(RectTransform));
        contentGo.transform.SetParent(viewGo.transform, false);
        var contentRt = contentGo.GetComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0f, 1f);
        contentRt.anchorMax = new Vector2(1f, 1f);
        contentRt.pivot = new Vector2(0.5f, 1f);
        contentRt.sizeDelta = new Vector2(0f, totalH);
        contentRt.anchoredPosition = new Vector2(0f,
            Mathf.Clamp(savedScroll, 0f,
                Mathf.Max(0f, totalH - viewH)));
        extrasPageContentRt = contentRt;

        var scroll = viewGo.GetComponent<ScrollRect>();
        scroll.content = contentRt;
        scroll.viewport = viewGo.GetComponent<RectTransform>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.inertia = false;
        scroll.scrollSensitivity = 46f;

        return new ExtrasScrollCtx
        {
            Content = contentGo.transform,
            ViewX = px + 3f,
            ViewTop = clipToView ? viewTop : py + 3f,
            ViewW = pw - 6f,
            ContentH = totalH,
        };
    }

    private static float ContentDx(ExtrasScrollCtx ctx, float cx)
    {
        return cx - (ctx.ViewX + ctx.ViewW / 2f);
    }

    private static float ContentDy(ExtrasScrollCtx ctx, float cy)
    {
        return (cy - ctx.ViewTop) - ctx.ContentH / 2f;
    }

    private Text ContentLabel(ExtrasScrollCtx ctx, string text,
        float size, Color color, float cx, float cy, float w, float h,
        TextAnchor align = TextAnchor.MiddleCenter)
    {
        return LabelIn(ctx.Chunk != null ? ctx.Chunk : ctx.Content,
            text, size, color,
            ContentDx(ctx, cx), ContentDy(ctx, cy), w, h, align);
    }

    private Text ContentLabelLeft(ExtrasScrollCtx ctx, string text,
        float size, Color color, float leftX, float cy)
    {
        float w = MeasureText(text, size) + 6f;
        var t = ContentLabel(ctx, text, size, color,
            leftX + w / 2f, cy, w, size * 1.45f,
            TextAnchor.MiddleLeft);
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        return t;
    }

    private Image ContentPanel(ExtrasScrollCtx ctx, float cx, float cy,
        float w, float h, Color color, bool rounded = true,
        float radius = 14f)
    {
        return PanelIn(ctx.Chunk != null ? ctx.Chunk : ctx.Content,
            ContentDx(ctx, cx),
            ContentDy(ctx, cy), w, h, color, rounded, radius);
    }

    private Image ContentGradPanel(ExtrasScrollCtx ctx, float cx,
        float cy, float w, float h, Color top, Color bottom,
        float radius)
    {
        return GradPanelIn(ctx.Chunk != null ? ctx.Chunk : ctx.Content,
            ContentDx(ctx, cx),
            ContentDy(ctx, cy), w, h, top, bottom, radius);
    }

    private void ContentCircle(ExtrasScrollCtx ctx, float cx, float cy,
        float diameter, Color color)
    {
        var img = ContentPanel(ctx, cx, cy, diameter, diameter, color,
            true, diameter / 2f);
        img.sprite = circleSprite;
    }

    private void ContentIcon(ExtrasScrollCtx ctx, string kind, float cx,
        float cy, float size, Color color)
    {
        IconIn(ctx.Chunk != null ? ctx.Chunk : ctx.Content,
            kind, ContentDx(ctx, cx),
            ContentDy(ctx, cy), size, color);
    }


    // 英文按词换行（照 Godot _wrap_words），无空格长串逐字
    private List<string> WrapWordsExtras(string txt, float size,
        float maxW)
    {
        var lines = new List<string>();
        string cur = "";
        foreach (string word in txt.Split(
                     new[] { ' ' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            string trial = cur == "" ? word : cur + " " + word;
            if (MeasureText(trial, size) <= maxW || cur == "")
                cur = trial;
            else
            {
                lines.Add(cur);
                cur = word;
            }
        }
        if (cur != "") lines.Add(cur);
        var outLines = new List<string>();
        foreach (string ln in lines)
        {
            if (MeasureText(ln, size) <= maxW)
                outLines.Add(ln);
            else
                outLines.AddRange(WrapTextExtras(ln, size, maxW));
        }
        return outLines;
    }

    // ------------------------------------------------------------ 更新日志页
    // 照 Godot _changelog_sections / _draw_changelog（5804-5919）：
    // 面板 min(680,wp-56) × min(458,SafeH-32)（SafeH 419 时 680×387）。
    // V1.8 改透明玻璃双主题，框与更新弹窗同款 GlassPanel（国风
    // 金边圆角 14 + 内细金线 + 四角空心金环 9×9 同尺寸 / 电竞
    // 霓虹斜切 14，芯 GlassCoreAlpha、遮罩 GlassDimAlpha 四框
    // 一致），去掉大小王牌角与四角 ◆；标题 26/副标题 13.5，
    // 版本胶囊 14 + 条目 16 行高 34 滚动，关闭按钮宽 116+实测(18)
    // （国风金 NavyBtn / 电竞蓝紫 ExtrasBtn 主按钮）
    private class ChangelogSection
    {
        public string Version;
        public bool Current;
        public string[][] Items;
    }

    private static readonly ChangelogSection[] ChangelogSections =
    {
        new ChangelogSection
        {
            // 条目渲染为小圆点 + 文字（首元素不显示，见
            // BuildChangelogPage），文案不带图标
            Version = "V1.9.4", Current = true,
            Items = new[]
            {
                new[] { "•", "修复多项已知问题" },
                new[] { "•", "流畅度大幅优化" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.9.3", Current = false,
            Items = new[]
            {
                new[] { "•", "新增国风启动画面" },
                new[] { "•", "优化 AI 出牌逻辑" },
                new[] { "•", "流畅度优化，修复已知问题" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.9.2", Current = false,
            Items = new[]
            {
                new[] { "•", "修复热更新验证问题" },
                new[] { "•", "苹果版下载完安装包自动弹出分享页" },
                new[] { "•", "修复已知问题" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.9.1", Current = false,
            Items = new[]
            {
                new[] { "•", "修复已知问题和多项性能改进" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.9", Current = false,
            Items = new[]
            {
                new[] { "•", "新增热更新" },
                new[] { "•", "重新设计并更换了经典牌面，选牌更顺手" },
                new[] { "•", "流畅度优化，修复已知问题" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.8", Current = false,
            Items = new[]
            {
                new[] { "•", "界面焕新，更新与日志透明玻璃风" },
                new[] { "•", "AI 更聪明，托管更可靠" },
                new[] { "•", "真人感语音全新上线" },
                new[] { "•", "流畅度优化，修复已知问题" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.7", Current = false,
            Items = new[]
            {
                new[] { "•", "优化联机大厅界面布局，局域网支持房间号及邀请链接快速加入" },
                new[] { "•", "升级服务器连接机制，保障在线服务稳定" },
                new[] { "•", "优化网络延迟显示，数据更真实准确" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.6", Current = false,
            Items = new[]
            {
                new[] { "•", "在线房间内新增一键邀请，复制链接朋友点开直接进房" },
                new[] { "•", "网页切屏或重载后自动回原房间" },
                new[] { "•", "更新下载支持断点续传，自动选最快源" },
                new[] { "•", "检查更新提速，国内直连更稳" },
                new[] { "•", "在线联机页面改版，房间状态一目了然" },
                new[] { "•", "修复延迟图标、结算弹窗、表情面板遮挡问题" },
                new[] { "•", "优化帧率，牌桌和首页更流畅" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.5", Current = false,
            Items = new[]
            {
                new[] { "•", "修复在线和局域网房间内「房间设置」点不开，房主改完同步全房" },
                new[] { "•", "不洗牌改为真不洗牌：第一局就是收牌堆切牌发牌，后续用上局收牌顺序，炸弹顺子更多" },
                new[] { "•", "牌力均衡更准，同花顺也算进牌力，四家手牌更接近" },
                new[] { "•", "服务器版出牌语音和气泡台词补丰富，压牌、炸弹、过牌、接风、结算都有台词" },
                new[] { "•", "修复表情气泡位置、组合选牌错位、多指触控卡死" },
                new[] { "•", "在线联机更稳：断线可重连、全员掉线房间保留、慢网络不冻全房" },
                new[] { "•", "在线房间列表显示全部房间，手动输带密码房号会弹密码框" },
                new[] { "•", "观战没邀请只看桌面，看不到真人和 AI 的手牌" },
                new[] { "•", "AI 不拆炸弹，送队友会看下家剩几张" },
                new[] { "•", "两张逢人配能管钢板时按钢板算" },
                new[] { "•", "修复状态栏 5G 显示成 4G" },
                new[] { "•", "更新检测加入服务器源，以后维护页发布 App 直接收到" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.4", Current = false,
            Items = new[]
            {
                new[] { "📥", "更新弹窗新增「下载更新 / 手动下载」" },
                new[] { "🤖", "安卓下载完自动安装，iOS 存到「文件」" },
                new[] { "🌐", "新增在线联机，输房间号跨网络对战" },
                new[] { "📶", "状态栏新增联机延迟显示" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.3", Current = false,
            Items = new[]
            {
                new[] { "🔊", "新增音量自定义调节" },
                new[] { "🚪", "联机对局内现在可返回房间" },
                new[] { "♠️", "优化花色选牌逻辑" },
            },
        },
        new ChangelogSection
        {
            Version = "V1.2", Current = false,
            Items = new[] { new[] { "📶", "局域网新增附近房间与房间设置，支持观战" } },
        },
        new ChangelogSection
        {
            Version = "V1.1", Current = false,
            Items = new[] { new[] { "🛠️", "修正了一些错误并改善了一些交互体验" } },
        },
        new ChangelogSection
        {
            Version = "V1.0", Current = false,
            Items = new[] { new[] { "🎉", "一起来掼蛋 V1.0 首发" } },
        },
    };

    private System.Collections.IEnumerator BuildChangelogSteps(
        Transform root, bool panelBuilt)
    {
        // 字形预热一块（见 Main.PrewarmGlyphs）：全部条目
        // 先进图集，内容块不再触发整容器重排（原块#17 后
        // 85ms）。长条目缩字号口径与建字处一致逐条预热
        float prePw = Mathf.Min(680f, W - 56f);
        var preItems = new System.Text.StringBuilder();
        var preVers = new System.Text.StringBuilder();
        foreach (var sec in ChangelogSections)
        {
            preVers.Append(sec.Version);
            foreach (var item in sec.Items)
            {
                float f = 16f;
                float iw2 = MeasureText(item[1], f);
                if (iw2 > prePw - 95f) f *= (prePw - 95f) / iw2;
                if (f < 15.9f) PrewarmGlyphs(item[1], f, fontOverlay);
                else preItems.Append(item[1]);
            }
        }
        foreach (var _ in PrewarmGlyphsSteps(
            preItems.ToString(), 16f, fontOverlay))
            yield return null;
        PrewarmGlyphs(preVers.ToString(), 14f, fontOverlay);
        PrewarmGlyphs("当前版本", 12f, fontOverlay); // 原错预热 14 号
        PrewarmGlyphs("更新日志", 26f, fontOverlay);
        PrewarmGlyphs("一起来掼蛋 · " + AppVersion, 13.5f, fontOverlay);
        PrewarmGlyphs("关闭", 18f, fontOverlay);
        PrewarmGlyphs("◆", 10f, fontOverlay);
        yield return null; // 字形预热一块
        float pw = Mathf.Min(680f, W - 56f);
        float ph = Mathf.Min(458f, SafeH - 32f);
        float px = (W - pw) / 2f;
        float py = (SafeH - ph) / 2f;
        float pcx = W / 2f;
        bool esport = btnStyle == "esport";
        Color titleC = esport ? new Color(0.55f, 0.95f, 1.0f)
                              : GoldLight;
        Color bodyC = esport ? new Color(0.88f, 0.97f, 1.0f) : Cream;
        var groups = extrasChunkGroups;
        Transform chunk;
        if (!panelBuilt)
        {
            // 同步路径在此建玻璃框；分帧路径骨架已是真玻璃
            // 框（BuildExtrasPage），不再叠一层
            chunk = OverlayChunk(root, groups, false,
                ExtrasAlphaNow());
            ExtrasShadow(chunk, pcx, SafeH / 2f, pw, ph, 14f, 8f,
                0.30f);
            GlassPanel(chunk, pcx, SafeH / 2f, pw, ph);
            yield return null; // 玻璃框一块
        }
        // 透明挡板吃面板内点击，防点标题/空白穿到遮罩误关页
        chunk = OverlayChunk(root, groups, true, ExtrasAlphaNow());
        Panel(chunk, pcx, SafeH / 2f, pw, ph,
            new Color(0f, 0f, 0f, 0f), true, true, 14f);

        float hy = py + 48f;
        float viewTop = hy + 40f;
        float viewBot = py + ph - 72f;
        float contentH = 12f;
        foreach (var sec in ChangelogSections)
            contentH += 50f + sec.Items.Length * 34f;
        var ctx = MakeExtrasScroll(root, px, py, pw, ph, viewTop,
            viewBot, contentH, changelogScroll, true);
        yield return null; // 挡板+滚动视口一块

        float secY = viewTop + 12f;
        foreach (var sec in ChangelogSections)
        {
            ctx.Chunk = OverlayChunk(ctx.Content, groups, false,
                ExtrasAlphaNow());
            float capW = MeasureText(sec.Version, 14f) + 24f;
            float capCx = px + 30f + capW / 2f;
            if (esport)
            {
                // 电竞蓝斜切胶囊（定版图），白字带阴影
                var cap = ContentPanel(ctx, capCx, secY, capW, 22f,
                    Color.white, true, 6f);
                cap.sprite = CutGradSprite(
                    new Color(0.05f, 0.45f, 0.95f),
                    new Color(0.10f, 0.30f, 0.90f), 6f);
                cap.type = Image.Type.Sliced;
                GlassText(ContentLabel(ctx, sec.Version, 14f,
                    Color.white, capCx, secY, capW, 20f));
            }
            else
            {
                ContentPanel(ctx, capCx, secY, capW, 22f, GoldLight,
                    true, 11f);
                ContentGradPanel(ctx, capCx, secY, capW - 2f, 20f,
                    GoldLight, Gold, 10f);
                ContentLabel(ctx, sec.Version, 14f,
                    new Color(0.35f, 0.20f, 0f), capCx, secY,
                    capW, 20f);
            }
            float curX = px + 30f + capW + 8f;
            if (sec.Current)
            {
                GlassText(ContentLabelLeft(ctx, "当前版本", 12f,
                    bodyC, curX, secY));
                curX += MeasureText("当前版本", 12f) + 8f;
            }
            float lineEnd = px + pw - 30f;
            if (lineEnd > curX)
                ContentPanel(ctx, (curX + lineEnd) / 2f, secY,
                    lineEnd - curX, 1.2f,
                    WithA(esport ? Neon : Gold, 0.55f), false);
            float itemY = secY + 38f;
            yield return null; // 版本胶囊一块
            // 条目每 2 条一块子画布（描边+阴影文字顶点多）：
            // 整节一块时末节连带已建内容整层重排 64+83ms
            int itemInChunk = 0;
            ctx.Chunk = null;
            foreach (var item in sec.Items)
            {
                if (ctx.Chunk == null)
                    ctx.Chunk = OverlayChunk(ctx.Content, groups,
                        false, ExtrasAlphaNow());
                if (esport)
                {
                    // 电竞青菱形（定版图，与更新弹窗条目同款）
                    GlassText(ContentLabel(ctx, "◆", 10f, titleC,
                        px + 40.5f, itemY, 20f, 18f));
                }
                else
                {
                    var dotPanel = ContentPanel(ctx, px + 40.5f,
                        itemY, 9f, 9f, GoldLight, true, 4.5f);
                    dotPanel.sprite = circleSprite;
                }
                // 长条目（V1.5）超宽时缩字号，避免顶出面板
                float itemFont = 16f;
                float itemW = MeasureText(item[1], itemFont);
                if (itemW > pw - 95f)
                    itemFont *= (pw - 95f) / itemW;
                // 正文裸文字与规则/设置/许可统一（Hayden 拍板
                // 去描边阴影，淡入时描边先显显得更粗更黑）
                ContentLabelLeft(ctx, item[1], itemFont,
                    bodyC, px + 57f, itemY);
                itemY += 34f;
                if (++itemInChunk >= 2)
                {
                    itemInChunk = 0;
                    ctx.Chunk = null;
                    yield return null; // 条目 2 条一块
                }
            }
            secY = itemY + 12f;
            if (ctx.Chunk != null)
            {
                ctx.Chunk = null;
                yield return null; // 节尾余条一块
            }
        }

        // 滚动内容已由视口 clipToView 裁在 viewTop..viewBot，
        // 不再画不透明上下遮罩带（会挡住玻璃透明），也不再有
        // 大小王牌角/四角 ◆（框饰在 GlassPanel 内）
        chunk = OverlayChunk(root, groups, false, ExtrasAlphaNow());
        GlassText(Label(chunk, "更新日志", 26, titleC, pcx, hy - 12f,
            pw - 80f, 34));
        GlassText(Label(chunk, "一起来掼蛋 · " + AppVersion, 13.5f,
            WithA(bodyC, 0.95f), pcx, hy + 14f, pw - 80f, 20));
        yield return null; // 标题一块

        float btnW = 116f + MeasureText("关闭", 18f);
        chunk = OverlayChunk(root, groups, true, ExtrasAlphaNow());
        if (esport)
            ExtrasBtn(chunk, "关闭", pcx, py + ph - 41f, btnW, 46f,
                true, 18f,
                () => { ClickHaptic(); CloseExtrasPage(); });
        else
            NavyBtn(chunk, "关闭", pcx, py + ph - 41f, btnW, 46f,
                true, 18f,
                () => { ClickHaptic(); CloseExtrasPage(); });
    }

    // ------------------------------------------------------------ 开源许可页
    // 照 Godot _licenses_sections / _draw_licenses（5693-5801）：
    // 面板 min(720,wp-48) × SafeH-36，透明玻璃双风格框，
    // 每节一卡，标题 24 两侧饰线 ◆，正文 13.5 行高 19
    private class LicenseSection
    {
        public string Title;
        public string Sub;
        public string[] Paras;
    }

    private static readonly LicenseSection[] LicenseSections =
    {
        new LicenseSection
        {
            Title = "Unity Engine", Sub = "Unity Terms of Service",
            Paras = new[]
            {
                "This game is made with Unity.",
                "Unity is a trademark or registered trademark of Unity Technologies or its affiliates in the U.S. and elsewhere.",
                "本游戏使用 Unity 引擎开发，引擎的使用遵循 Unity 服务条款与最终用户许可协议（EULA）。",
                "完整条款见 https://unity.com/legal。",
            },
        },
        new LicenseSection
        {
            Title = "Noto Sans CJK SC",
            Sub = "SIL Open Font License 1.1",
            Paras = new[]
            {
                "Copyright (c) 2014-2021 Adobe (http://www.adobe.com/).",
                "This Font Software is licensed under the SIL Open Font License, Version 1.1.",
                "可免费使用、研究、复制、合并、嵌入、修改、再分发及销售字体软件的修改或未修改副本；字体软件及其组成部分不得单独出售，随软件再分发或销售时，每份副本须包含版权声明与本许可。",
                "修改版不得在未经版权持有人书面许可时使用保留字体名称（如有），也不得使用作者或版权持有人名称推广修改版。字体软件按原样提供，不附带任何明示或默示担保。",
                "游戏内为字体子集版本，仍遵循上述许可。完整文本：https://openfontlicense.org",
            },
        },
        new LicenseSection
        {
            Title = "Noto Color Emoji",
            Sub = "SIL Open Font License 1.1",
            Paras = new[]
            {
                "Copyright 2022 Google Inc.",
                "This Font Software is licensed under the SIL Open Font License, Version 1.1.",
                "可免费使用、研究、复制、合并、嵌入、修改、再分发及销售字体软件的修改或未修改副本；字体软件及其组成部分不得单独出售，随软件再分发或销售时，每份副本须包含版权声明与本许可。",
                "修改版不得在未经版权持有人书面许可时使用保留字体名称（如有），也不得使用作者或版权持有人名称推广修改版。字体软件按原样提供，不附带任何明示或默示担保。",
                "游戏内为由该字体提取的表情图片，仍遵循上述许可。完整文本：https://openfontlicense.org",
            },
        },
        new LicenseSection
        {
            Title = "一起来掼蛋", Sub = "GPL-3.0",
            Paras = new[]
            {
                "Copyright (c) qian",
                "本游戏源代码以 GNU General Public License v3.0 发布，可自由使用、修改与再分发，修改版须同样以 GPL-3.0 开源。",
                "完整文本见仓库 LICENSE 文件：https://www.gnu.org/licenses/gpl-3.0.html",
            },
        },
    };

    private System.Collections.IEnumerator BuildLicensesSteps(
        Transform root, bool panelBuilt)
    {
        // 字形预热一块（见 Main.PrewarmGlyphs）
        var preBody = new System.Text.StringBuilder();
        var preTitle = new System.Text.StringBuilder();
        var preSub = new System.Text.StringBuilder();
        foreach (var sec in LicenseSections)
        {
            preTitle.Append(sec.Title);
            preSub.Append(sec.Sub);
            foreach (string p in sec.Paras) preBody.Append(p);
        }
        foreach (var _ in PrewarmGlyphsSteps(
            preBody.ToString()
            + "本游戏使用的引擎与字体声明如下，感谢开源社区。",
            13.5f, fontOverlay))
            yield return null;
        PrewarmGlyphs(preTitle.ToString(), 18f, fontOverlay);
        PrewarmGlyphs(preSub.ToString(), 12f, fontOverlay);
        PrewarmGlyphs("开源许可◆", 24f, fontOverlay);
        PrewarmGlyphs("◆", 10f, fontOverlay);
        PrewarmGlyphs("关闭", 17f, fontOverlay);
        yield return null; // 字形预热一块
        // 双风格预览定版：透明玻璃框（同更新三处透明度）+
        // 每节一卡（国风玉绿/电竞深蓝斜切），标题双风格，
        // 副标题居中，返回钮同日志页关闭钮口径
        float pw = Mathf.Min(720f, W - 48f);
        float ph = SafeH - 36f;
        float px = (W - pw) / 2f;
        float py = (SafeH - ph) / 2f;
        float pcx = W / 2f;
        bool esport = btnStyle == "esport";
        Color bodyC = esport ? new Color(0.88f, 0.97f, 1.0f)
            : Cream;
        var groups = extrasChunkGroups;
        Transform chunk;
        if (!panelBuilt)
        {
            chunk = OverlayChunk(root, groups, false,
                ExtrasAlphaNow());
            ExtrasShadow(chunk, pcx, SafeH / 2f, pw, ph, 14f,
                8f, 0.30f);
            GlassPanel(chunk, pcx, SafeH / 2f, pw, ph);
            yield return null; // 玻璃框一块
        }
        // 透明挡板吃面板内点击，防点标题/空白穿到遮罩误关
        chunk = OverlayChunk(root, groups, true, ExtrasAlphaNow());
        Panel(chunk, pcx, SafeH / 2f, pw, ph,
            new Color(0f, 0f, 0f, 0f), true, true, 14f);

        float viewTop = py + 74f;
        float viewBot = py + ph - 72f;
        // 卡内排版：卡顶 pad24 节头、正文首行卡顶+52、
        // 行高19、段距8、卡底 pad14；卡宽 pw-48，
        // 正文左 px+44、折行宽 pw-88（卡内左右各留20）
        var wrapped = new List<List<List<string>>>();
        var secHeights = new List<float>();
        float contentH = 8f;
        for (int wi = 0; wi < LicenseSections.Length; wi++)
        {
            var sec = LicenseSections[wi];
            var secLines = new List<List<string>>();
            float secH = 52f;
            foreach (string para in sec.Paras)
            {
                var wl = WrapWordsExtras(para, 13.5f, pw - 88f);
                secLines.Add(wl);
                secH += wl.Count * 19f + 8f;
            }
            secH -= 3f; // 末行底到卡底留14
            wrapped.Add(secLines);
            secHeights.Add(secH);
            contentH += secH + 12f;
            if (wi % 2 == 1) yield return null; // 折行 2 节一帧
        }
        var ctx = MakeExtrasScroll(root, px, py, pw, ph, viewTop,
            viewBot, contentH, licensesScroll, true);
        yield return null; // 挡板+滚动视口一块

        float y = viewTop + 8f;
        for (int si = 0; si < LicenseSections.Length; si++)
        {
            var sec = LicenseSections[si];
            float secH = secHeights[si];
            ctx.Chunk = OverlayChunk(ctx.Content, groups, false,
                ExtrasAlphaNow());
            // 每节一卡
            StyleCardIn(ctx.Chunk, ContentDx(ctx, pcx),
                ContentDy(ctx, y + secH / 2f), pw - 48f, secH);
            ContentCircle(ctx, px + 52f, y + 24f, 30f,
                WithA(esport ? Neon : Gold, 0.5f));
            ContentCircle(ctx, px + 52f, y + 24f, 28f,
                esport ? EsportCore
                    : new Color(0.03f, 0.20f, 0.15f));
            ContentIcon(ctx, "doc", px + 52f, y + 24f, 15f,
                AccentText());
            GlassText(ContentLabelLeft(ctx, sec.Title, 18f,
                AccentText(), px + 76f, y + 24f));
            ContentLabelLeft(ctx, sec.Sub, 12f,
                WithA(bodyC, 0.65f),
                px + 76f + MeasureText(sec.Title, 18f) + 12f,
                y + 24f);
            float lineY = y + 52f;
            yield return null; // 节卡+节头一块
            int lineInChunk = 0;
            ctx.Chunk = null;
            foreach (var wl in wrapped[si])
            {
                foreach (string ln in wl)
                {
                    if (ctx.Chunk == null)
                        ctx.Chunk = OverlayChunk(ctx.Content,
                            groups, false, ExtrasAlphaNow());
                    ContentLabelLeft(ctx, ln, 13.5f,
                        WithA(bodyC, 0.92f), px + 44f, lineY);
                    lineY += 19f;
                    if (++lineInChunk >= 3)
                    {
                        lineInChunk = 0;
                        ctx.Chunk = null;
                        yield return null; // 正文 3 行一块
                    }
                }
                lineY += 8f;
            }
            y += secH + 12f;
            if (ctx.Chunk != null)
            {
                ctx.Chunk = null;
                yield return null; // 节尾余行一块
            }
        }

        // 标题+副标题（滚动内容由视口 clipToView 裁切，
        // 不再画不透明上下遮罩带挡玻璃）
        chunk = OverlayChunk(root, groups, false, ExtrasAlphaNow());
        PanelHeaderExtras(chunk, px, py, pw, "开源许可");
        GlassText(Label(chunk,
            "本游戏使用的引擎与字体声明如下，感谢开源社区。",
            13.5f, WithA(bodyC, 0.85f), pcx, py + 58f,
            pw - 80f, 20));
        yield return null; // 标题一块

        float btnW = 108f + MeasureText("关闭", 17f);
        chunk = OverlayChunk(root, groups, true, ExtrasAlphaNow());
        if (esport)
            ExtrasBtn(chunk, "关闭", pcx, py + ph - 39f,
                btnW, 46f, true, 17f,
                () => { ClickHaptic(); CloseExtrasPage(); });
        else
            NavyBtn(chunk, "关闭", pcx, py + ph - 39f,
                btnW, 46f, true, 17f,
                () => { ClickHaptic(); CloseExtrasPage(); });
    }

    // ------------------------------------------------------------ 版本公告
    // 照 Godot _maybe_announce / _draw_announce（1082-1088、
    // 5157-5233）：启动完+横屏+首页+无浮层+未看过本版本，延迟
    // 0.45s 复核后弹，seen_version（PlayerPrefs）只弹一次；
    // 面板 min(660,wp-56) × min(344,SafeH-32)，大小王、金粒子、
    // 顶部光晕与按钮呼吸，遮罩不可点关
    private string seenVersion = "";
    private bool announceShow;
    private float announceT;
    private float announceWait = -1f;
    private GameObject announceRoot;
    private Image announceDim;
    private CanvasGroup announceGroup;
    private RectTransform announceBtnRt;
    private Image announceGlow;
    // 公告骨架常驻：条目编译期已知，启动建好隐藏，
    // 显示只显隐；签名=风格/尺寸/版本
    private Transform announceSeg;
    private string announceSegSig;
    private readonly List<Image> announceParticles =
        new List<Image>();

    private bool AnnounceConditions()
    {
        return launchDone && Screen.width > Screen.height &&
               state == "home" && overlay == "" && !updateShow &&
               seenVersion != AppVersion;
    }

    private void UpdateAnnounce(float dt)
    {
        if (announceShow)
        {
            announceT = Mathf.Min(1f, announceT + dt / 0.45f);
            ApplyAnnounceAnim();
            return;
        }
        if (announceWait >= 0f)
        {
            announceWait -= dt;
            if (announceWait < 0f)
            {
                if (AnnounceConditions()) BuildAnnounce();
                else announceWait = -1f;
            }
            return;
        }
        if (AnnounceConditions()) announceWait = 0.45f;
    }

    private void BuildAnnounce()
    {
        announceShow = true;
        announceT = 0f;
        EnsureAnnounceSkeleton();
        announceRoot.transform.SetAsLastSibling();
        SetCacheCanvases(announceRoot, true);
        if (announceGroup != null)
        {
            announceGroup.blocksRaycasts = true;
            announceGroup.interactable = true;
        }
        var ray = announceRoot.GetComponent<GraphicRaycaster>();
        if (ray != null) ray.enabled = true;
        if (announceDim != null)
        {
            announceDim.gameObject.SetActive(true);
            // 遮罩只压暗不吃点击：它在骨架根之外、与按钮
            // 不在同一画布，raycast 时全屏遮罩会赢过按钮，
            // 「知道了」点不动（V1.9 实机）。挡首页点击靠
            // 段内首个全屏拦截层（同画布、按钮在其后）。
            announceDim.raycastTarget = false;
        }
        ApplyAnnounceAnim();
        if (FrameLogEnabled)
        {
            LogOverlayVisual("公告弹窗", "骨架命中",
                announceRoot, announceGroup, announceDim,
                null, GlassDimAlpha, GlassCoreAlpha, -1f);
            ArmOverlayVisible("公告弹窗", announceRoot,
                announceGroup, announceDim);
        }
    }

    private void HideAnnounceSkeleton()
    {
        announceShow = false;
        if (announceRoot == null) return;
        SetCacheCanvases(announceRoot, false);
        if (announceGroup != null)
        {
            announceGroup.alpha = 0f;
            announceGroup.blocksRaycasts = false;
        }
        var ray = announceRoot.GetComponent<GraphicRaycaster>();
        if (ray != null) ray.enabled = false;
        if (announceDim != null)
        {
            announceDim.raycastTarget = false;
            announceDim.color = new Color(0f, 0f, 0f, 0f);
            announceDim.gameObject.SetActive(false);
        }
    }

    private void EnsureAnnounceSkeleton()
    {
        string sig = btnStyle + "|" + W + "|" + SafeH
            + "|" + AppVersion + "|hotfix"
            + hotfixAppliedVersion;
        if (announceRoot != null && announceSegSig == sig)
            return;
        if (announceRoot == null)
        {
            announceDim = MakePopupDim(extrasAnnounceLayer);
            announceDim.raycastTarget = false;
            // 遮罩在骨架根之外（不随根缩放），关骨架画布
            // 藏不住它：建时透明+停用，显示才启用、隐藏
            // 清零停用。原先启动预建后 0.62 黑罩常驻排序
            // 60 层，全部画面变暗（Hayden 18:50 实机）
            announceDim.color = new Color(0f, 0f, 0f, 0f);
            announceDim.gameObject.SetActive(false);
            announceRoot = new GameObject("Announce",
                typeof(RectTransform), typeof(Canvas),
                typeof(GuandanGuardRaycaster),
                typeof(CanvasGroup));
            announceRoot.transform.SetParent(
                extrasAnnounceLayer, false);
            Full(announceRoot);
            // 根画布强制排序 60 与层一致：嵌套画布不强制时
            // 绘制/射线序可被首页漂浮牌等子画布盖住
            var rootCanvas = announceRoot.GetComponent<Canvas>();
            rootCanvas.overrideSorting = true;
            rootCanvas.sortingOrder = 60;
            announceGroup = announceRoot
                .GetComponent<CanvasGroup>();
            announceSeg = MakeSegment(announceRoot.transform,
                "AnnounceSeg");
        }
        announceSegSig = sig;
        Clear(announceSeg);
        announceParticles.Clear();
        BuildAnnounceSeg();
        if (!announceShow) HideAnnounceSkeleton();
    }

    private void BuildAnnounceSeg()
    {
        var root = announceSeg;
        // 公告条目取更新日志当前版本，避免升版漏改公告
        string[][] items = ChangelogSections[0].Items;
        foreach (var sec in ChangelogSections)
            if (sec.Version == AppVersion) { items = sec.Items; break; }
        // 热更新 config 可覆盖公告条目（announceItems 字符串数组）
        string[] hotItems = HotfixConfigStrings("announceItems");
        if (hotItems != null)
        {
            items = new string[hotItems.Length][];
            for (int i = 0; i < hotItems.Length; i++)
                items[i] = new[] { "•", hotItems[i] };
        }
        // 条目多时（V1.5 起 12 条）压缩行高/字号并加高加宽面板，
        // 否则条目会溢出面板盖住按钮；少条目保持原版式
        bool compact = items.Length > 6;
        // 非 compact 排版（预览定版）：标题 hy、条目固定靠左
        // 行距 38、祝福语在末行下方拉开、◆◆◆、按钮，互不重叠。
        // 条目 5~6 条时行距自动收紧，祝福语位置不变。
        float firstItemY = compact ? 96f : 118f;
        float pw = compact ? Mathf.Min(720f, W - 40f)
            : Mathf.Min(660f, W - 56f);
        float ph = compact
            ? Mathf.Min(SafeH - 16f,
                firstItemY + (items.Length - 1) * 21f + 72f)
            : Mathf.Min(368f, SafeH - 32f);
        float rowH = compact && items.Length > 1
            ? Mathf.Min(21f,
                (ph - 72f - firstItemY) / (items.Length - 1))
            : items.Length > 1
                ? Mathf.Min(38f,
                    (ph - 94f - 34f - firstItemY)
                        / (items.Length - 1))
                : 38f;
        float itemFont = compact
            ? Mathf.Min(13f, rowH - 3.5f) : 15.5f;
        if (compact)
            foreach (var it in items)
            {
                float tw = MeasureText(it[1], itemFont);
                // 条目起始写死 pcx-149，文字可用宽到面板右内边距
                float availW = pw / 2f + 149f - 19f - 36f;
                if (tw > availW)
                    itemFont *= availW / tw;
            }
        float px = (W - pw) / 2f;
        float py = (SafeH - ph) / 2f;
        float pcx = W / 2f;
        bool esport = btnStyle == "esport";
        Color titleC = esport ? new Color(0.55f, 0.95f, 1.0f)
            : GoldLight;
        Color bodyC = esport ? new Color(0.88f, 0.97f, 1.0f)
            : Cream;
        // 全屏拦截层垫底（同画布首个子件）：挡住首页按钮，
        // 段内后续的「知道了」按钮同画布后建、射线优先。
        // 外层遮罩已改不吃点击（见 BuildAnnounce）。
        Panel(root, W / 2f, H / 2f, W + 320f, H + 320f,
            new Color(0f, 0f, 0f, 0f), false, true);
        // 透明玻璃双主题，与更新弹窗/日志页同 GlassPanel
        // （遮罩 GlassDimAlpha、芯 GlassCoreAlpha 一致）；
        // 阴影 0.30 同更新弹窗，太重会压黑玻璃后的首页
        ExtrasShadow(root, pcx, SafeH / 2f, pw, ph, 14f, 8f, 0.30f);
        GlassPanel(root, pcx, SafeH / 2f, pw, ph);

        // 顶部金色光晕（呼吸，ApplyAnnounceAnim 里调 alpha）
        announceGlow = Panel(root, pcx, py + 10f, 300f, 300f,
            WithA(titleC, 0.04f), true, false, 150f);
        announceGlow.sprite = circleSprite;
        // 30 颗确定性金粒子（闪烁在 ApplyAnnounceAnim）
        for (int i = 0; i < 30; i++)
        {
            float gx = px + 24f + (i * 173.31f) % (pw - 48f);
            float gy = py + 20f + (i * 97.77f) % (ph - 40f);
            float r = 1.4f + (i * 0.9f) % 1.8f;
            var p = Panel(root, gx, gy, r * 2f, r * 2f,
                WithA(titleC, 0.3f), true, false, r);
            p.sprite = circleSprite;
            announceParticles.Add(p);
        }
        // 无大小王牌角/四角 ◆（框饰在 GlassPanel 内，同日志页）
        float hy = py + (compact ? 38f : 44f);
        GlassText(Label(root,
            "一起来掼蛋 " + AppVersion + " 更新公告",
            compact ? 22 : 25,
            esport ? Color.white : titleC, pcx, hy - 8f,
            pw - 80f, 34));
        float capW = MeasureText(AppVersion, 13f) + 24f;
        float capCx = pcx - 8f - capW / 2f;
        if (esport)
            GradPanel(root, capCx, hy + 25f, capW, 22f,
                new Color(0.05f, 0.45f, 0.95f),
                new Color(0.45f, 0.16f, 0.85f), 6f);
        else
            GradPanel(root, capCx, hy + 25f, capW, 22f,
                GoldLight, Gold, 11f);
        GlassText(Label(root, AppVersion, 13,
            esport ? Color.white : new Color(0.35f, 0.20f, 0f),
            capCx, hy + 25f, capW, 20));
        GlassText(LabelLeft(root, "新版本来啦", 13.5f, bodyC,
            pcx, hy + 25f));

        // 条目位置固定死、以后都不要变（Hayden 2026-12-22 定规矩）：
        // 起始与 V1.9 公告对齐——V1.9 最长条目「重新设计并更换了
        // 经典牌面，选牌更顺手」18 字 ×15.5pt≈279，块宽≈298，
        // 整块居中时起始=pcx-149。现写死此起始，不随条目长短/
        // 条数漂移，compact 同样固定（长条目靠缩字号防溢出右边）。
        // 祝福语、标题、按钮、背景位置同样不动。
        float blockX = pcx - 149f;
        for (int idx = 0; idx < items.Length; idx++)
        {
            float iy = py + firstItemY + idx * rowH;
            // 日志条目前用圆点，不带图标（Hayden 2026-12-16 定）
            var dot = Panel(root, blockX + 4.5f, iy,
                compact ? 7f : 9f, compact ? 7f : 9f,
                titleC, true, false, compact ? 3.5f : 4.5f);
            dot.sprite = circleSprite;
            GlassText(LabelLeft(root, items[idx][1], itemFont,
                bodyC, blockX + 19f, iy));
        }
        if (!compact)
        {
            GlassText(Label(root, "祝打牌愉快，头游常伴！", 15,
                titleC, pcx, py + ph - 94f, pw - 80f, 22));
            GlassText(Label(root, "◆  ◆  ◆", 12, bodyC, pcx,
                py + ph - 74f, 160, 18));
        }

        float btnW = 128f + MeasureText("知道了", 19f);
        System.Action onKnow = () =>
            {
                // 先关再存：存档/音效任一抛错也不能把弹窗
                // 卡在屏幕上关不掉
                seenVersion = AppVersion;
                HideAnnounceSkeleton();
                ClickHaptic();
                PlayerPrefs.SetString("seen_version", seenVersion);
                PlayerPrefs.Save();
            };
        var btn = esport
            ? ExtrasBtn(root, "知道了", pcx, py + ph - 35f, btnW,
                46f, true, 19f, onKnow)
            : NavyBtn(root, "知道了", pcx, py + ph - 35f, btnW,
                46f, true, 19f, onKnow);
        announceBtnRt = btn.GetComponent<RectTransform>();
    }

    private void ApplyAnnounceAnim()
    {
        if (announceDim != null)
            announceDim.color = new Color(0f, 0f, 0f,
                GlassDimAlpha * EaseOutCubic(announceT));
        if (announceRoot == null) return;
        float e = EaseOutBack(announceT);
        float sc = Mathf.Lerp(0.82f, 1f, e);
        announceRoot.transform.localScale = new Vector3(sc, sc, 1f);
        announceRoot.GetComponent<RectTransform>().anchoredPosition =
            new Vector2(0f, -(1f - e) * 28f);
        if (announceGroup != null)
            announceGroup.alpha = Mathf.Clamp01(announceT * 1.8f);
        float breathePhase =
            0.5f + 0.5f * Mathf.Sin(time * Mathf.PI * 2f / 3.2f);
        if (announceGlow != null)
        {
            float glowA = 0.22f + 0.12f * breathePhase;
            announceGlow.color = WithA(
                btnStyle == "esport"
                    ? new Color(0.55f, 0.95f, 1.0f) : Gold,
                glowA * 0.16f);
        }
        for (int i = 0; i < announceParticles.Count; i++)
        {
            var p = announceParticles[i];
            if (p == null) continue;
            float tw = 0.35f + 0.65f *
                (0.5f + 0.5f * Mathf.Sin(time * 2.2f + i * 1.7f));
            p.color = WithA(btnStyle == "esport"
                ? new Color(0.55f, 0.95f, 1.0f) : GoldLight,
                0.55f * tw);
        }
        if (announceBtnRt != null)
        {
            float breathe = 1f + 0.03f * breathePhase;
            announceBtnRt.localScale =
                new Vector3(breathe, 1f, 1f);
        }
    }

    // 启动预热：公告弹窗真建一遍再同帧拆掉（字形/玻璃/
    // 金粒子/按钮进缓存），不写 seen_version、不改
    // announceShow/等待状态，真公告照常只弹一次。
    private void WarmAnnounceBuild()
    {
        if (!extrasInited || extrasAnnounceLayer == null
            || announceShow)
            return;
        float keepT = announceT, keepWait = announceWait;
        EnsureAnnounceSkeleton();
        HideAnnounceSkeleton();
        announceT = keepT;
        announceWait = keepWait;
    }

    // ------------------------------------------------------------ 漂浮牌
    // 照 _step_float_cards / _spawn_particles：9 张牌全屏随机飘、
    // 可拖（最上层、按住金色光晕描边呼吸 + 弹簧放大微弹、沿轨迹
    // 在牌尾留金色粒子）、松手回弹恢复原大小、按甩出速度继续飘
    // 不回原位，倾斜手机不影响漂浮牌。坐标一律 pt
    // （x 向右、y 向下，与 Godot 一致），floatVel 也按 pt 解释，
    // 写回 anchoredPosition 时换算。
    private readonly List<float> floatTarget = new List<float>();
    private readonly List<float> floatVr = new List<float>(); // rad/s
    private readonly List<RectTransform> floatKnown =
        new List<RectTransform>();
    private readonly List<bool> floatWasDragging = new List<bool>();
    private readonly List<Vector2> floatDragVel = new List<Vector2>();
    private readonly List<Vector2> floatLastDragPos = new List<Vector2>();
    private readonly List<float> floatLastDragTime = new List<float>();
    private readonly List<Vector2> floatLastSpawnPos = new List<Vector2>();
    // 按住高亮：光晕强度 0..1 平滑进出；缩放走欠阻尼弹簧，
    // 按下冲过目标再回落、松手略 undershoot 再稳住（微弹）
    private readonly List<float> floatHi = new List<float>();
    private readonly List<float> floatHiScale = new List<float>();
    private readonly List<float> floatHiVel = new List<float>();
    private readonly List<Shadow[]> floatHiFx = new List<Shadow[]>();
    private readonly List<bool> floatFxOn = new List<bool>();
    private readonly List<FloatCardDrag> floatDragRefs =
        new List<FloatCardDrag>();
    private readonly List<Image> floatBorderRefs =
        new List<Image>();
    private readonly Vector2[] floatPosBuf = new Vector2[16];
    // 漂浮牌 60Hz 节流累积；初值错相半帧，与雪 60Hz tick
    // 交替落在不同帧，120Hz 下不叠加重排尖峰
    private float floatAccum = 1f / 120f;
    private int pointerEdgeFrames;
    // 漂浮牌视觉顶层、射线按钮优先：与首页按钮矩形重叠的
    // 漂浮牌关 raycastTarget 点按穿透到按钮，飘离自动恢复拖动
    private readonly List<Button> homeBtns =
        new List<Button>();
    private int homeBtnRectsSig = -1;

    private float FloatCardWExtras()
    {
        return Mathf.Clamp(SafeW*.05f,38f,48f);
    }

    private static Vector2 AnchoredToPt(Vector2 ap)
    {
        return new Vector2(ap.x + W / 2f, H / 2f - ap.y);
    }

    private static Vector2 PtToAnchored(Vector2 pt)
    {
        return new Vector2(pt.x - W / 2f, H / 2f - pt.y);
    }

    // BuildHome 重建漂浮牌后同步物理状态：目标速度 30–52（正式版
    // targetSpeeds），初速不足目标的提到目标速度（飘得较快不聚堆），
    // 角速度 ±9°/s 随机
    private void SyncFloatPhysics()
    {
        bool same = floatKnown.Count == floatCards.Count;
        if (same)
        {
            for (int i = 0; i < floatCards.Count; i++)
                if (floatKnown[i] != floatCards[i]) { same = false; break; }
        }
        if (same) return;
        floatKnown.Clear();
        floatTarget.Clear();
        floatVr.Clear();
        floatWasDragging.Clear();
        floatDragVel.Clear();
        floatLastDragPos.Clear();
        floatLastDragTime.Clear();
        floatLastSpawnPos.Clear();
        floatHi.Clear();
        floatHiScale.Clear();
        floatHiVel.Clear();
        floatHiFx.Clear();
        floatFxOn.Clear();
        floatDragRefs.Clear();
        floatBorderRefs.Clear();
        for (int i = 0; i < floatCards.Count; i++)
        {
            floatKnown.Add(floatCards[i]);
            float target = ExtrasRand(18f, 32f);
            floatTarget.Add(target);
            floatVr.Add(ExtrasRand(-9f, 9f) * Mathf.Deg2Rad);
            floatWasDragging.Add(false);
            floatDragVel.Add(Vector2.zero);
            floatLastDragPos.Add(Vector2.zero);
            floatLastDragTime.Add(0f);
            floatLastSpawnPos.Add(new Vector2(-9999f, -9999f));
            floatHi.Add(0f);
            floatHiScale.Add(1f);
            floatHiVel.Add(0f);
            floatHiFx.Add(null);
            floatFxOn.Add(false);
            floatDragRefs.Add(floatCards[i] != null
                ? floatCards[i].GetComponent<FloatCardDrag>()
                : null);
            floatBorderRefs.Add(floatCards[i] != null
                ? floatCards[i].GetComponent<Image>() : null);
            if (i < floatVel.Count)
            {
                Vector2 vel = floatVel[i];
                if (vel.magnitude < target)
                {
                    float ang = vel.magnitude > 0.01f
                        ? Mathf.Atan2(vel.y, vel.x)
                        : ExtrasRand(0f, Mathf.PI * 2f);
                    floatVel[i] = new Vector2(Mathf.Cos(ang),
                        Mathf.Sin(ang)) * target;
                }
            }
        }
    }

    // 轮询 FloatCardDrag 状态实现拖动高亮/粒子/甩出（不改 Main.cs
    // 里的 FloatCardDrag）：拖动中每移动 6pt 在牌尾（移动反方向
    // 的牌边外）撒 3 颗极光粒子拖尾，不撒在牌面上，
    // 速度按 0.55/0.45 平滑，松手封顶 240、太慢给随机 32–50。
    // 高亮每帧走 UpdateFloatHighlight：金色描边 + 四向光晕呼吸，
    // 缩放弹簧微弹，松开平滑恢复。
    private void RefreshHomeBtnRects()
    {
        int sig = (homeStaticLayer != null
            ? homeStaticLayer.GetInstanceID() * 31
                + homeStaticLayer.childCount : 0)
            ^ (homeTopRoot != null
            ? homeTopRoot.GetInstanceID() * 17
                + homeTopRoot.transform.childCount : 0);
        if (sig == homeBtnRectsSig && homeBtns.Count > 0)
            return;
        homeBtnRectsSig = sig;
        homeBtns.Clear();
        if (homeStaticLayer != null)
            foreach (var b in homeStaticLayer
                .GetComponentsInChildren<Button>(true))
                homeBtns.Add(b);
        if (homeTopRoot != null)
            foreach (var b in homeTopRoot
                .GetComponentsInChildren<Button>(true))
                homeBtns.Add(b);
    }

    // 落点下的首页按钮（后登记的在上层，取最后一个命中）：
    // 漂浮牌点按未拖动时转发其点击
    public Button HomeBtnAt(Vector2 screenPos)
    {
        if (overlay != "" || state != "home") return null;
        RefreshHomeBtnRects();
        Button hit = null;
        foreach (var b in homeBtns)
        {
            if (b == null || !b.isActiveAndEnabled
                || !b.interactable) continue;
            var br = b.GetComponent<RectTransform>();
            if (br != null && RectTransformUtility
                .RectangleContainsScreenPoint(br, screenPos, null))
                hit = b;
        }
        return hit;
    }

    private void PollFloatDrag(float dt)
    {
        RefreshHomeBtnRects();
        for (int i = 0; i < floatCards.Count; i++)
        {
            var rt = floatCards[i];
            if (rt == null) continue;
            var drag = i < floatDragRefs.Count
                ? floatDragRefs[i] : null;
            bool dragging = drag != null && drag.Dragging;
            Vector2 pos = AnchoredToPt(rt.anchoredPosition);
            if (dragging && !floatWasDragging[i])
            {
                floatDragVel[i] = Vector2.zero;
                floatLastDragPos[i] = pos;
                floatLastDragTime[i] = Time.time;
                floatLastSpawnPos[i] = pos;
            }
            else if (dragging)
            {
                float dragDt = Time.time - floatLastDragTime[i];
                if (dragDt > 0.008f)
                {
                    Vector2 v = (pos - floatLastDragPos[i]) / dragDt;
                    floatDragVel[i] = floatDragVel[i] * 0.55f + v * 0.45f;
                    floatLastDragPos[i] = pos;
                    floatLastDragTime[i] = Time.time;
                }
                if (Vector2.Distance(pos, floatLastSpawnPos[i]) >= 6f)
                {
                    Vector2 dir = floatDragVel[i];
                    if (dir.magnitude < 1f)
                        dir = pos - floatLastSpawnPos[i];
                    floatLastSpawnPos[i] = pos;
                    SpawnGoldParticles(pos, dir, 3);
                }
            }
            else if (!dragging && floatWasDragging[i])
            {
                Vector2 v = floatDragVel[i];
                if (v.magnitude > 240f)
                    v = v.normalized * 240f;
                else if (v.magnitude < 26f)
                {
                    float ang = ExtrasRand(0f, Mathf.PI * 2f);
                    v = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) *
                        ExtrasRand(32f, 50f);
                }
                if (i < floatVel.Count) floatVel[i] = v;
                floatTarget[i] = ExtrasRand(18f, 32f);
            }
            // 射线常开：按钮优先改由 FloatCardDrag 的
            // ICanvasRaycastFilter 按点按落点穿透，不再整牌关射线
            var img = i < floatBorderRefs.Count
                ? floatBorderRefs[i] : null;
            if (img != null && !img.raycastTarget)
                img.raycastTarget = true;
            floatWasDragging[i] = dragging;
            bool held = dragging || (drag != null && drag.Pressed);
            UpdateFloatHighlight(i, rt, held, dt);
        }
    }

    // 按住高亮：描边由淡金褐渐亮到亮金，Outline + 四向 Shadow
    // 在牌根图下叠出金色光晕并呼吸脉动；缩放欠阻尼弹簧
    // （目标按下 1.16 / 松开 1.0），冲过头再回落即微弹。
    // 光晕只在按住及松开淡出期间启用，平时关掉不增绘制。
    private void UpdateFloatHighlight(int i, RectTransform rt,
        bool dragging, float dt)
    {
        // 稳态早退：未按住且高亮/缩放/弹簧速度全归位时
        // 不算 Exp/弹簧、不遍历光晕（首页 idle 9 张全走此路）
        if (!dragging && floatHi[i] <= 0f &&
            floatHiScale[i] == 1f && floatHiVel[i] == 0f)
        {
            if (i < floatFxOn.Count && floatFxOn[i])
            {
                floatFxOn[i] = false;
                var fxOff = floatHiFx[i];
                if (fxOff != null)
                    foreach (var e in fxOff)
                        if (e != null && e.enabled)
                            e.enabled = false;
            }
            return;
        }
        float hi = floatHi[i];
        float target = dragging ? 1f : 0f;
        hi += (target - hi) * (1f - Mathf.Exp(-11f * dt));
        if (!dragging && hi < 0.01f) hi = 0f;
        floatHi[i] = hi;

        // 弹簧缩放：k=190、阻尼比约 0.5，子步防大 dt 发散
        float scale = floatHiScale[i];
        float vel = floatHiVel[i];
        float goal = dragging ? 1.16f : 1f;
        int steps = 2;
        float h = dt / steps;
        for (int k = 0; k < steps; k++)
        {
            float acc = (goal - scale) * 190f - vel * 14f;
            vel += acc * h;
            scale += vel * h;
        }
        if (!dragging && Mathf.Abs(scale - 1f) < 0.001f &&
            Mathf.Abs(vel) < 0.01f)
        {
            scale = 1f;
            vel = 0f;
        }
        floatHiScale[i] = scale;
        floatHiVel[i] = vel;
        // 稳态同值跳过：未按住且高亮/缩放已归位时不写
        // scale/边色，不标脏子画布
        if (!dragging && hi <= 0f && scale == 1f)
        {
            if (i < floatFxOn.Count && floatFxOn[i])
            {
                floatFxOn[i] = false;
                var fx0 = floatHiFx[i];
                if (fx0 != null)
                    foreach (var e in fx0)
                        if (e != null && e.enabled)
                            e.enabled = false;
            }
            return;
        }
        rt.localScale = new Vector3(scale, scale, 1f);

        var border = i < floatBorderRefs.Count
            ? floatBorderRefs[i] : null;
        if (border != null)
            border.color = Color.Lerp(WithA(GoldDark, 0.38f),
                GoldLight, hi);

        var fx = floatHiFx[i];
        if (hi <= 0f)
        {
            if (i < floatFxOn.Count) floatFxOn[i] = false;
            if (fx != null)
                foreach (var e in fx)
                    if (e != null) e.enabled = false;
            return;
        }
        if (i < floatFxOn.Count) floatFxOn[i] = true;
        if (fx == null)
        {
            // [0] 描边，[1..4] 四向光晕；useGraphicAlpha 关，
            // 强度只由 effectColor 的 alpha 控制
            fx = new Shadow[5];
            var outline = rt.gameObject.AddComponent<Outline>();
            outline.useGraphicAlpha = false;
            fx[0] = outline;
            for (int k = 1; k < 5; k++)
            {
                var sh = rt.gameObject.AddComponent<Shadow>();
                sh.useGraphicAlpha = false;
                fx[k] = sh;
            }
            floatHiFx[i] = fx;
        }
        float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 6.5f);
        float glowA = hi * (0.42f + 0.20f * pulse);
        float glowD = (2.6f + 1.1f * pulse) * (0.55f + 0.45f * hi);
        for (int k = 0; k < fx.Length; k++)
        {
            var e = fx[k];
            if (e == null) continue;
            e.enabled = true;
            e.effectDistance = k == 0
                ? new Vector2(1.7f, -1.7f)
                : k == 1 ? new Vector2(glowD, 0f)
                : k == 2 ? new Vector2(-glowD, 0f)
                : k == 3 ? new Vector2(0f, glowD)
                : new Vector2(0f, -glowD);
            e.effectColor = k == 0
                ? WithA(GoldLight, hi * 0.95f)
                : WithA(Gold, glowA);
        }
    }

    // 照 _step_float_cards：随机转向、目标速度、中央区排斥、牌间
    // 分离、边界柔和转向+硬反弹 0.85、旋转弹簧回正。纯随机飘，
    // 倾斜手机不影响。
    private void StepFloatCardsExtras(float dt)
    {
        if (dt <= 0f || floatCards.Count == 0) return;
        // 正式版中央区：safe 内 x 20%..80%、y 24%..80%
        var zone = new Rect(safeM + SafeW * 0.20f, SafeH * 0.24f,
            SafeW * 0.60f, SafeH * 0.56f);
        Vector2 zoneC = zone.center;
        float cw = FloatCardWExtras();
        float margin = cw * 0.72f;

        var posList = floatPosBuf;
        for (int i = 0; i < floatCards.Count; i++)
            posList[i] = floatCards[i] != null
                ? AnchoredToPt(floatCards[i].anchoredPosition)
                : Vector2.zero;

        for (int i = 0; i < floatCards.Count; i++)
        {
            var rt = floatCards[i];
            if (rt == null || i >= floatVel.Count) continue;
            var drag = i < floatDragRefs.Count
                ? floatDragRefs[i] : null;
            if (drag != null && (drag.Dragging || drag.Pressed))
                continue; // 按住抓住：暂停漂移，松开继续飘
            Vector2 pos = posList[i];
            Vector2 vel = floatVel[i];
            // Wider portrait protection when the tablet crop magnifies the left illustration.
            float crop=artworkSize.y>H ? Mathf.Clamp01((artworkSize.y-H)/275f) : 0f;
            var face=new Vector2((pos.x-150f-98f*crop)/(190f+68f*crop),(pos.y-132f)/(151f+36f*crop));
            // Steer around the title instead of changing individual card opacity.
            var titleDelta=pos-new Vector2(Mathf.Min(W*.735f,W-safeM-195f),87f);
            if(Mathf.Abs(titleDelta.x)<182f && Mathf.Abs(titleDelta.y)<75f)
                vel+=new Vector2(Mathf.Sign(titleDelta.x)*120f,155f)*dt;
            if(face.sqrMagnitude<1f)
                vel+=face.normalized*(1f-face.magnitude)*410f*dt;

            float turn = ExtrasRand(-1f, 1f) * 1.9f * dt;
            float cos = Mathf.Cos(turn);
            float sin = Mathf.Sin(turn);
            vel = new Vector2(vel.x * cos - vel.y * sin,
                              vel.x * sin + vel.y * cos);
            if (rng.NextDouble() < dt * 0.22f)
                floatTarget[i] = ExtrasRand(18f, 32f);
            float speed = vel.magnitude;
            if (speed > 0.01f)
            {
                float ns = speed + (floatTarget[i] - speed) *
                    Mathf.Min(1f, dt * 0.8f);
                vel = vel / speed * ns;
            }
            // 中央区柔和排斥 95
            if (zone.Contains(pos))
            {
                Vector2 away = pos - zoneC;
                if (away.magnitude > 1f)
                    vel += away.normalized * 95f * dt;
            }
            // 牌间分离（平方距离先筛，够远不开方）
            float desired = cw * 2f;
            float desiredSq = desired * desired;
            for (int j = 0; j < floatCards.Count; j++)
            {
                if (j == i) continue;
                Vector2 d = pos - posList[j];
                float distSq = d.sqrMagnitude;
                if (distSq < desiredSq && distSq > 0.25f)
                {
                    float dist = Mathf.Sqrt(distSq);
                    float overlap = 1f - dist / desired;
                    vel += d / dist *
                        (620f * overlap * overlap + 90f * overlap) * dt;
                }
            }
            // 边界柔和转向（soft 56，系数 2.6）
            float soft = 56f;
            if (pos.x < safeM + margin + soft)
                vel.x += (safeM + margin + soft - pos.x) * 2.6f * dt;
            if (pos.x > W - safeM - margin - soft)
                vel.x -= (pos.x - (W - safeM - margin - soft)) * 2.6f * dt;
            if (pos.y < margin + soft)
                vel.y += (margin + soft - pos.y) * 2.6f * dt;
            if (pos.y > SafeH - margin - soft)
                vel.y -= (pos.y - (SafeH - margin - soft)) * 2.6f * dt;

            pos += vel * dt;
            if (pos.x < safeM + margin)
            {
                pos.x = safeM + margin;
                vel.x = Mathf.Abs(vel.x) * 0.85f;
            }
            if (pos.x > W - safeM - margin)
            {
                pos.x = W - safeM - margin;
                vel.x = -Mathf.Abs(vel.x) * 0.85f;
            }
            if (pos.y < margin)
            {
                pos.y = margin;
                vel.y = Mathf.Abs(vel.y) * 0.85f;
            }
            if (pos.y > SafeH - margin)
            {
                pos.y = SafeH - margin;
                vel.y = -Mathf.Abs(vel.y) * 0.85f;
            }
            posList[i] = pos;
            floatVel[i] = vel;
            rt.anchoredPosition = PtToAnchored(pos);

            // 旋转：随机角加速度 ±26°/s² + 弹簧回正 0.55，
            // 角速度封顶 ±16°/s，角度封顶 ±26°
            float rot = -Mathf.DeltaAngle(0f, rt.localEulerAngles.z) *
                        Mathf.Deg2Rad;
            float vr = floatVr[i] +
                ExtrasRand(-1f, 1f) * 26f * Mathf.Deg2Rad * dt;
            vr += -rot * 0.55f * dt;
            vr = Mathf.Clamp(vr, -16f * Mathf.Deg2Rad,
                16f * Mathf.Deg2Rad);
            floatVr[i] = vr;
            rot = Mathf.Clamp(rot + vr * dt, -26f * Mathf.Deg2Rad,
                26f * Mathf.Deg2Rad);
            rt.localRotation = Quaternion.Euler(0f, 0f,
                -rot * Mathf.Rad2Deg);
        }
    }

    // 首页特效层：下雪在背景图之上、标题/按钮/漂浮牌之下；
    // 极光粒子拖尾在漂浮牌之下（牌面遮住粒子，不盖在牌上）。
    // BuildHome 的 Clear(homeLayer) 会销毁这两层，引用变假 null，
    // 这里每帧自检重建并清掉已销毁的粒子引用。
    private float fxCheckT;
    private void EnsureHomeFxLayers()
    {
        if (homeLayer == null) return;
        // 对局中不自检/不重建雪花（homeLayer 被 Clear 后
        // 引用为假 null，回首页再重建）；首页也节流到
        // 0.25 秒查一次层级，不必每帧遍历漂浮牌算 sibling。
        // 层引用已失效时不等节流，立即重建防闪烁
        if (state != "home") return;
        fxCheckT -= Time.deltaTime;
        if (fxCheckT > 0f && extrasSnowLayer != null
            && extrasParticleLayer != null)
            return;
        fxCheckT = 0.25f;
        if (extrasSnowLayer == null)
        {
            snowflakes.Clear();
            extrasSnowLayer = MakeLayer(homeLayer, "ExtrasSnow");
            // 独立子画布：雪花每帧动只重建雪层，不连带首页
            extrasSnowLayer.gameObject.AddComponent<Canvas>();
            BuildSnow();
        }
        else if (extrasSnowLayer.parent != homeLayer)
            extrasSnowLayer.SetParent(homeLayer, false);
        if (extrasParticleLayer == null)
        {
            goldParticles.Clear();
            goldParticlePool.Clear();
            extrasParticleLayer = MakeLayer(homeLayer, "ExtrasParticles");
            extrasParticleLayer.gameObject.AddComponent<Canvas>();
        }
        else if (extrasParticleLayer.parent != homeLayer)
            extrasParticleLayer.SetParent(homeLayer, false);

        // 雪层紧贴背景（homeLayer 第 0 个子节点）之上
        int snowIdx = homeLayer.childCount > 1 ? 1 : 0;
        if (extrasSnowLayer.GetSiblingIndex() != snowIdx)
            extrasSnowLayer.SetSiblingIndex(snowIdx);

        // 极光粒子层移到第一张漂浮牌之前
        int want = homeLayer.childCount;
        for (int i = 0; i < floatCards.Count; i++)
        {
            var rt = floatCards[i];
            if (rt != null && rt.parent == homeLayer)
                want = Mathf.Min(want, rt.GetSiblingIndex());
        }
        int cur = extrasParticleLayer.GetSiblingIndex();
        if (cur > want)
            extrasParticleLayer.SetSiblingIndex(want);
        else if (cur < want - 1)
            extrasParticleLayer.SetSiblingIndex(want - 1);
    }

    // ------------------------------------------------------------ 下雪
    // 首页背景下雪（Hayden 方案）：90% 柔和圆点（128×128 透明
    // PNG，中心纯白边缘渐透明）+ 10% 六角冰晶（透明 PNG，只在
    // 近景层、稍大、下落较慢、随机旋转）。三层：远景小圆点慢
    // 透明度约 30% / 中景中等圆点主雪层约 60% / 近景大圆点+
    // 少量冰晶快约 80%。素材 Sprite (2D and UI)、关 MipMaps
    // （见 .meta），Alpha Blend，raycastTarget 关不挡按钮。
    // 全局阵风缓慢起伏，每片双频摆动 + 顶部淡入底部融化淡出。
    private class Snowflake
    {
        public Image Img;
        public RectTransform Rt;
        public Vector2 Pos;
        public float Depth;      // 0 远 .. 1 近
        public float Speed;
        public float Drift;
        public float SwayAmp;
        public float SwayFreq;
        public float Phase;
        public float Phase2;
        public float Diam;
        public float Alpha;
        public float Rot;
        public float RotSpeed;
        public Color Tint;
        public Vector2 WrittenPos;
        public float WrittenAlpha = -1f;
        public float WrittenFlip = -1f;
        public float WrittenRot = float.NaN;
    }

    private readonly List<Snowflake> snowflakes =
        new List<Snowflake>();
    private Sprite snowSoftSprite;
    private Sprite snowCrystalSprite;
    private float snowWindTime;

    // 柔边雪点 / 六角雪晶贴图（程序生成，无外部素材）：
    // 径向 smoothstep 衰减避免硬边圆点感；雪晶另加六条臂纹。
    private Sprite MakeSnowSprite(bool crystal)
    {
        const int size = 96;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        var px = Px96; // 共用缓冲，免首次建雪分配
        float r = size / 2f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x - r + 0.5f) / r;
            float dy = (y - r + 0.5f) / r;
            float dn = Mathf.Sqrt(dx * dx + dy * dy);
            float t = Mathf.Clamp01(1f - dn);
            float a = Mathf.Pow(t, 1.35f) *
                (0.75f + 0.25f * t);
            if (crystal)
            {
                float ang = Mathf.Atan2(dy, dx);
                float sector = Mathf.PI / 3f;
                float frac = ang / sector -
                    Mathf.Floor(ang / sector);
                float angDist = Mathf.Min(frac, 1f - frac) * sector;
                float armW = 0.24f * (1f - dn * 0.45f);
                float arm = Mathf.Clamp01(1f - angDist / armW);
                arm = arm * arm * Mathf.Pow(t, 0.65f) * 0.98f;
                // 臂上两道分叉刻痕，让雪晶不只是六根直线
                float notch = 0.75f + 0.25f *
                    Mathf.Sin(dn * 22f);
                a = Mathf.Max(a * 0.85f, arm * notch);
                a = Mathf.Max(a,
                    Mathf.Clamp01(1f - dn * 4f) * 0.9f);
            }
            px[y * size + x] = new Color(1f, 1f, 1f, a);
        }
        tex.SetPixels(px);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f);
    }

    private void BuildSnow()
    {
        if (snowSoftSprite == null)
            snowSoftSprite = Resources.Load<Sprite>("snow_dot") ??
                MakeSnowSprite(false);
        if (snowCrystalSprite == null)
            snowCrystalSprite =
                Resources.Load<Sprite>("snow_crystal") ??
                MakeSnowSprite(true);
        // 先建远层后建近层，近层在雪层内靠上。
        // 总数 300：圆点 270（90%）+ 冰晶 30（10%，只在近景）。
        // 网页版降到 100（冰晶 10）：300 个 Image 每帧改位置
        // 触发画布重建，手机浏览器首页掉到 18FPS。
        int[] counts = IsWebExtras()
            ? new int[] { 44, 34, 22 }
            : new int[] { 132, 104, 64 };
        // 雪分两半各带子画布：更新哪半只重排哪半（150 片），
        // 不再一片动整层 300 片重排（首页 16.7ms 持续帧）
        var halfLayers = new Transform[2];
        for (int h = 0; h < 2; h++)
        {
            halfLayers[h] = MakeLayer(extrasSnowLayer,
                "SnowHalf" + h);
            halfLayers[h].gameObject.AddComponent<Canvas>();
        }
        int snowSeq = 0;
        float[] layerAlpha = { 0.30f, 0.60f, 0.80f };
        float[] diamLo = { 6f, 11f, 19f };
        float[] diamHi = { 11f, 19f, 30f };
        float[] speedLo = { 12f, 24f, 40f };
        float[] speedHi = { 20f, 36f, 58f };
        for (int layer = 0; layer < 3; layer++)
        for (int i = 0; i < counts[layer]; i++)
        {
            bool crystal = layer == 2 && i < (IsWebExtras() ? 10 : 30);
            float depth = layer / 2f;
            var go = new GameObject("Snowflake",
                typeof(RectTransform), typeof(Image));
            go.transform.SetParent(halfLayers[snowSeq++ % 2],
                false);
            var img = go.GetComponent<Image>();
            img.sprite = crystal
                ? snowCrystalSprite : snowSoftSprite;
            img.raycastTarget = false;
            var f = new Snowflake
            {
                Img = img,
                Rt = go.GetComponent<RectTransform>(),
                Depth = depth,
                Pos = new Vector2(ExtrasRand(-20f, W + 20f),
                    ExtrasRand(-20f, H)),
                // 冰晶下落较慢：近景速度打七折
                Speed = ExtrasRand(speedLo[layer], speedHi[layer]) *
                    (crystal ? 0.7f : 1f),
                Drift = ExtrasRand(-4f, 4f) * (0.3f + depth),
                SwayAmp = Mathf.Lerp(5f, 24f, depth),
                SwayFreq = Mathf.Lerp(1.5f, 0.65f, depth) *
                    ExtrasRand(0.75f, 1.3f),
                Phase = ExtrasRand(0f, Mathf.PI * 2f),
                Phase2 = ExtrasRand(0f, Mathf.PI * 2f),
                // 冰晶尺寸稍大：26–38pt；圆点按层 6–30pt
                Diam = crystal
                    ? ExtrasRand(26f, 38f)
                    : ExtrasRand(diamLo[layer], diamHi[layer]),
                Alpha = layerAlpha[layer] *
                    ExtrasRand(0.85f, 1f),
                Rot = ExtrasRand(0f, 360f),
                RotSpeed = crystal
                    ? ExtrasRand(-24f, 24f) : 0f,
                Tint = Color.white,
            };
            // 先定位上色再显示，避免默认居中白圆闪一帧
            Place(go, f.Pos.x, f.Pos.y, f.Diam, f.Diam);
            img.color = new Color(f.Tint.r, f.Tint.g, f.Tint.b,
                f.Alpha);
            snowflakes.Add(f);
        }
    }

    private float snowAccum;
    private bool snowHalfFlip;
    private void UpdateSnow(float dt)
    {
        if (state != "home" || extrasSnowLayer == null) return;
        // 雪花降频更新：网页版约 30Hz（100 个 Image 改位置
        // 触发 Canvas 重建，手机浏览器帧时被量化）；原生版
        // 上限 60Hz（120Hz 屏上 300 片雪花每帧改位置/颜色
        // 纯浪费，雪下落慢 60Hz 肉眼无差）。dt 累积后一次
        // 步进，速度不变。
        {
            float interval = IsWebExtras() ? 1f / 30f : 1f / 60f;
            snowAccum += dt;
            if (snowAccum < interval) return;
            // 固定步长+余数保留：原清零丢余数，120Hz 下步长
            // 在 33/50ms 间跳、雪速被拖慢；卡顿后余数封顶
            // 一步，不连补多步雪崩
            dt = interval;
            snowAccum -= interval;
            if (snowAccum > interval) snowAccum = interval;
        }
        // 原生版两半轮流更新：每 tick 只动一半（150 片），
        // 每片步长翻倍速度不变；雪速慢，每片 30Hz 与 60Hz
        // 肉眼无差。网页版 100 片保持全量 30Hz。
        bool split = !IsWebExtras();
        snowHalfFlip = !snowHalfFlip;
        float stepDt = split ? dt * 2f : dt;
        snowWindTime += dt;
        // 全局阵风：三段慢正弦叠加，约 -14..14 pt/s 缓慢起伏
        float wind = (Mathf.Sin(snowWindTime * 0.13f) +
            0.6f * Mathf.Sin(snowWindTime * 0.047f + 1.7f) +
            0.35f * Mathf.Sin(snowWindTime * 0.31f + 0.6f)) *
            7.2f;
        for (int i = 0; i < snowflakes.Count; i++)
        {
            if (split && (i % 2 == 0) != snowHalfFlip) continue;
            var f = snowflakes[i];
            if (f.Img == null) continue;
            float dtF = stepDt;
            f.Phase += f.SwayFreq * dtF;
            float flutter = Mathf.Sin(f.Phase * 1.7f + f.Phase2);
            f.Pos.y += f.Speed * (0.88f + 0.18f * flutter) * dtF;
            f.Pos.x += (f.Drift +
                wind * (0.25f + 0.75f * f.Depth) +
                Mathf.Cos(f.Phase) * f.SwayAmp *
                f.SwayFreq * 0.55f) * dtF;
            if (f.Pos.x < -30f) f.Pos.x += W + 60f;
            else if (f.Pos.x > W + 30f) f.Pos.x -= W + 60f;
            if (f.Pos.y > H + 16f)
            {
                f.Pos.y = -16f - ExtrasRand(0f, 40f);
                f.Pos.x = ExtrasRand(-20f, W + 20f);
                f.Phase = ExtrasRand(0f, Mathf.PI * 2f);
            }
            f.Rot += f.RotSpeed * dtF;
            // 近层翻转：宽度随摆动压扁/展开，像雪片翻面
            float flip = f.Depth > 0.7f
                ? 0.72f + 0.28f *
                    Mathf.Sin(f.Phase * 0.9f + f.Phase2)
                : 1f;
            // 只改 anchoredPosition/scale，不每帧 Place 改
            // sizeDelta/anchor 触发布局重算
            if (f.Rt == null)
                f.Rt = f.Img.rectTransform;
            // 位置/翻转/透明度量化后同值不写：远层雪移动
            // <0.5pt/帧，逐帧写 300 个图形标脏整层重排
            var qPos = new Vector2(
                Mathf.Round(f.Pos.x * 2f) / 2f,
                Mathf.Round(f.Pos.y * 2f) / 2f);
            if (qPos != f.WrittenPos)
            {
                f.WrittenPos = qPos;
                f.Rt.anchoredPosition = new Vector2(
                    qPos.x - W / 2f, H / 2f - qPos.y);
            }
            float qFlip = Mathf.Round(flip * 32f) / 32f;
            if (qFlip != f.WrittenFlip)
            {
                f.WrittenFlip = qFlip;
                f.Rt.localScale = new Vector3(qFlip, 1f, 1f);
            }
            if (f.RotSpeed != 0f)
            {
                // 冰晶旋转量化 0.5° 同值跳过（慢转冰晶隔步
                // 才写，26-38pt 上半度亚像素级无差）
                float qRot = Mathf.Round(f.Rot * 2f) / 2f;
                if (qRot != f.WrittenRot)
                {
                    f.WrittenRot = qRot;
                    f.Rt.localRotation =
                        Quaternion.Euler(0f, 0f, qRot);
                }
            }
            // 透明度微闪 + 顶部淡入 + 底部融化淡出
            float twinkle = 0.88f + 0.12f *
                Mathf.Sin(f.Phase * 2.3f + f.Phase2);
            float fade = Mathf.Clamp01((f.Pos.y + 18f) / 36f) *
                Mathf.Clamp01((H + 10f - f.Pos.y) / 40f);
            float qAlpha = Mathf.Round(
                f.Alpha * twinkle * fade * 64f) / 64f;
            if (qAlpha != f.WrittenAlpha)
            {
                f.WrittenAlpha = qAlpha;
                f.Img.color = new Color(f.Tint.r, f.Tint.g,
                    f.Tint.b, qAlpha);
            }
        }
    }

    // ------------------------------------------------------------ 极光粒子
    // 极光幻彩拖尾：每次 3 颗、沿牌尾横向散布 ±0.36×牌宽，
    // 青→紫→粉→金四色交织（每颗相位错开、随寿命流动变色），
    // 光晕拉长成光带、核心亮芯，层级在漂浮牌之下不盖牌面。
    // 初速 x ±14 / y -26..2、半径 1.8–4.2、寿命 0.65–1.1，
    // 上限 240 颗（网页 90）丢最旧，对象池复用零分配；
    // a=(1-prog)²，半径随寿命缩 55%，绘制 y 另加 18×life² 下落
    private class GoldParticle
    {
        public Vector2 Pos;
        public Vector2 Vel;
        public float Life;
        public float Max;
        public float R;
        public float Hue; // 极光相位 0..1
        public Image Halo;
        public Image Core;
        public RectTransform HaloRt;
        public RectTransform CoreRt;
        // 量化后已写入值，同值不重写标脏粒子层
        public Vector2 WrittenPos;
        public float WrittenScale = -1f;
        public Color WrittenHalo;
        public Color WrittenCore;
    }

    private static Color QuantColor(Color c)
    {
        return new Color(
            Mathf.Round(c.r * 32f) / 32f,
            Mathf.Round(c.g * 32f) / 32f,
            Mathf.Round(c.b * 32f) / 32f,
            Mathf.Round(c.a * 32f) / 32f);
    }

    // 极光四色循环：青→紫→粉→金→青，t 任意实数取小数
    private static Color AuroraColor(float t)
    {
        t -= Mathf.Floor(t);
        Color c0 = new Color(0.20f, 0.95f, 0.85f); // 青
        Color c1 = new Color(0.55f, 0.35f, 1.00f); // 紫
        Color c2 = new Color(1.00f, 0.35f, 0.75f); // 粉
        Color c3 = new Color(1.00f, 0.80f, 0.30f); // 金
        float seg = t * 4f;
        int i = (int)seg;
        float f = seg - i;
        f = f * f * (3f - 2f * f); // smoothstep 柔和过渡
        if (i == 0) return Color.Lerp(c0, c1, f);
        if (i == 1) return Color.Lerp(c1, c2, f);
        if (i == 2) return Color.Lerp(c2, c3, f);
        return Color.Lerp(c3, c0, f);
    }

    private readonly List<GoldParticle> goldParticles =
        new List<GoldParticle>();
    private readonly List<GoldParticle> goldParticlePool =
        new List<GoldParticle>();
    private float goldAccum; // 粒子 60Hz 节流累积

    // posPt 为牌中心，dirPt 为拖动方向：粒子生在牌尾（反方向
    // 牌边外）形成拖尾，不生在牌面上；层级也在漂浮牌之下。
    public void SpawnGoldParticles(Vector2 posPt, Vector2 dirPt, int n)
    {
        if (!extrasInited) return;
        EnsureHomeFxLayers();
        float cw = FloatCardWExtras();
        float ch = cw * 1.42f;
        Vector2 dir = dirPt.magnitude > 0.01f
            ? dirPt.normalized : Vector2.up;
        Vector2 perp = new Vector2(-dir.y, dir.x);
        // 牌中心到尾边沿拖动方向的距离（按住放大 1.16）
        float tail = (Mathf.Abs(dir.x) * cw / 2f +
            Mathf.Abs(dir.y) * ch / 2f) * 1.16f;
        Vector2 tailPos = posPt - dir * (tail + 4f);
        for (int i = 0; i < n; i++)
        {
            GoldParticle p;
            if (goldParticlePool.Count > 0)
            {
                p = goldParticlePool[goldParticlePool.Count - 1];
                goldParticlePool.RemoveAt(goldParticlePool.Count - 1);
            }
            else
            {
                p = new GoldParticle();
                p.Halo = MakeParticleImage();
                p.Core = MakeParticleImage();
                p.HaloRt = p.Halo.rectTransform;
                p.CoreRt = p.Core.rectTransform;
            }
            p.Pos = tailPos +
                perp * ExtrasRand(-0.36f, 0.36f) * cw -
                dir * ExtrasRand(0f, 10f);
            p.Vel = new Vector2(ExtrasRand(-14f, 14f),
                ExtrasRand(-26f, 2f)) - dir * 18f;
            p.Life = 0f;
            p.Max = ExtrasRand(0.65f, 1.1f);
            p.R = ExtrasRand(1.8f, 4.2f);
            // 相位随时间流动 + 每颗错开，四色交织成光带
            p.Hue = Time.time * 0.13f + i * 0.27f +
                ExtrasRand(0f, 0.15f);
            p.WrittenScale = -1f; // 池复用首帧必写
            Color aurora = AuroraColor(p.Hue);
            // 先定位上色再激活：新 Image 默认居中白色大圆，
            // 若等下一帧 Update 才 Place 会在屏幕中间闪白圈
            Place(p.Halo.gameObject, p.Pos.x, p.Pos.y,
                p.R * 5.6f, p.R * 5.6f);
            p.Halo.color = WithA(aurora, 0.34f);
            Place(p.Core.gameObject, p.Pos.x, p.Pos.y,
                p.R * 2.2f, p.R * 2.2f);
            p.Core.color = WithA(
                Color.Lerp(aurora, Color.white, 0.55f), 1f);
            if (p.HaloRt == null) p.HaloRt = p.Halo.rectTransform;
            if (p.CoreRt == null) p.CoreRt = p.Core.rectTransform;
            // 光晕沿运动方向拉长成光带（pt y 向下，旋转取负）
            float ang = Mathf.Atan2(-p.Vel.y, p.Vel.x) *
                Mathf.Rad2Deg;
            var rot = Quaternion.Euler(0f, 0f, ang);
            p.HaloRt.localRotation = rot;
            p.CoreRt.localRotation = rot;
            p.HaloRt.localScale = new Vector3(1.8f, 0.75f, 1f);
            p.CoreRt.localScale = new Vector3(1.5f, 0.85f, 1f);
            p.Halo.gameObject.SetActive(true);
            p.Core.gameObject.SetActive(true);
            goldParticles.Add(p);
        }
        while (goldParticles.Count > (IsWebExtras() ? 90 : 240))
        {
            var old = goldParticles[0];
            goldParticles.RemoveAt(0);
            RecycleGoldParticle(old);
        }
    }

    private Image MakeParticleImage()
    {
        var go = new GameObject("GoldParticle", typeof(RectTransform),
            typeof(Image));
        go.transform.SetParent(extrasParticleLayer, false);
        var img = go.GetComponent<Image>();
        img.sprite = circleSprite;
        img.raycastTarget = false;
        go.SetActive(false);
        return img;
    }

    private void RecycleGoldParticle(GoldParticle p)
    {
        p.Halo.gameObject.SetActive(false);
        p.Core.gameObject.SetActive(false);
        goldParticlePool.Add(p);
    }

    // 金粒子池启动预建：建满 target 颗藏起（MakeParticleImage
    // 建时已 SetActive(false)），首页首次拖漂浮牌喷粒子
    // 不再现建 120 个 Image。已在飞的算进总数，不超建。
    private void PrewarmGoldParticlePool(int target)
    {
        if (!extrasInited) return;
        EnsureHomeFxLayers();
        if (extrasParticleLayer == null) return;
        while (goldParticlePool.Count + goldParticles.Count
            < target)
        {
            var p = new GoldParticle();
            p.Halo = MakeParticleImage();
            p.Core = MakeParticleImage();
            p.HaloRt = p.Halo.rectTransform;
            p.CoreRt = p.Core.rectTransform;
            goldParticlePool.Add(p);
        }
    }

    private void UpdateGoldParticles(float dt)
    {
        // idle 无粒子零成本；拖动中 60Hz 节流（120Hz 屏原
        // 每帧 240 颗×2 图形全写、粒子层逐帧重排），累积
        // dt 一次步进，寿命/速度/淡出曲线不变
        if (goldParticles.Count == 0)
        {
            goldAccum = 0f;
            return;
        }
        goldAccum += dt;
        if (goldAccum < 1f / 60f) return;
        dt = Mathf.Min(goldAccum, 0.05f);
        goldAccum = 0f;
        for (int i = goldParticles.Count - 1; i >= 0; i--)
        {
            var p = goldParticles[i];
            p.Life += dt;
            p.Pos += p.Vel * dt;
            if (p.Life >= p.Max)
            {
                goldParticles.RemoveAt(i);
                RecycleGoldParticle(p);
                continue;
            }
            float prog = p.Life / p.Max;
            float a = (1f - prog) * (1f - prog);
            // 只改 anchoredPosition/localScale，不每帧 Place
            // 改 sizeDelta/anchor 触发布局重算（尺寸 spawn 时定）
            // 位置 0.5pt / 缩放 1/64 / 颜色 1/32 量化同值跳过
            float sc = Mathf.Round(
                (1f - prog * 0.55f) * 64f) / 64f;
            var anchored = new Vector2(
                Mathf.Round((p.Pos.x - W / 2f) * 2f) / 2f,
                Mathf.Round((H / 2f -
                    (p.Pos.y + 18f * p.Life * p.Life)) * 2f) / 2f);
            if (p.HaloRt == null) p.HaloRt = p.Halo.rectTransform;
            if (p.CoreRt == null) p.CoreRt = p.Core.rectTransform;
            // 颜色随寿命流动，拖尾呈极光渐变
            Color aurora = AuroraColor(p.Hue + prog * 0.35f);
            Color haloC = QuantColor(WithA(aurora, a * 0.34f));
            Color coreC = QuantColor(WithA(
                Color.Lerp(aurora, Color.white, 0.55f), a));
            if (anchored != p.WrittenPos ||
                p.WrittenScale < 0f)
            {
                p.WrittenPos = anchored;
                p.HaloRt.anchoredPosition = anchored;
                p.CoreRt.anchoredPosition = anchored;
            }
            if (sc != p.WrittenScale)
            {
                p.WrittenScale = sc;
                p.HaloRt.localScale =
                    new Vector3(sc * 1.8f, sc * 0.75f, 1f);
                p.CoreRt.localScale =
                    new Vector3(sc * 1.5f, sc * 0.85f, 1f);
            }
            if (haloC != p.WrittenHalo)
            {
                p.WrittenHalo = haloC;
                p.Halo.color = haloC;
            }
            if (coreC != p.WrittenCore)
            {
                p.WrittenCore = coreC;
                p.Core.color = coreC;
            }
        }
    }
}
