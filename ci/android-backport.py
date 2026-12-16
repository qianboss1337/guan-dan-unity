#!/usr/bin/env python3
# 把安卓适配移植到旧版本代码（V1.0/V1.1/V1.2 的 tag 上运行）：
# 返回键、多播锁（有附近房间发现的版本）、联机文案安卓说法。
# 由 build-android 工作流在旧 tag 检出后调用；锚点找不到直接报错，
# 不静默跳过。当前 main 代码已含适配，不要在 main 上运行。
import pathlib, sys
root = pathlib.Path.cwd()
def load(p):
    f = root / p
    return f, f.read_text(encoding="utf-8")
def save(f, s): f.write_text(s, encoding="utf-8")
def must(s, old, new, what):
    if old not in s:
        sys.exit(f"backport anchor missing: {what}")
    return s.replace(old, new, 1)

# ---- Lan.cs：Guidance 文案 + 多播锁 ----
f, s = load("Assets/Scripts/Lan.cs")
s = must(s,
    '    public const string Guidance =\n'
    '        "没有本地网络权限：请打开 设置 → 隐私与安全性 → 本地网络 → 打开「一起来掼蛋」，再回来重试。确认与朋友连同一 WiFi（访客网络/AP 隔离会导致连不上）。";',
    '#if UNITY_ANDROID\n'
    '    public const string Guidance =\n'
    '        "连不上：确认与朋友连同一 WiFi（访客网络/AP 隔离会导致连不上），并关掉 VPN 再重试。";\n'
    '#else\n'
    '    public const string Guidance =\n'
    '        "没有本地网络权限：请打开 设置 → 隐私与安全性 → 本地网络 → 打开「一起来掼蛋」，再回来重试。确认与朋友连同一 WiFi（访客网络/AP 隔离会导致连不上）。";\n'
    '#endif',
    "Lan.Guidance")
if "DiscoveryActive" in s:  # V1.2 起有附近房间发现，需要多播锁
    s = must(s,
        "    UdpClient _advertiseUdp;  // 房主应答查询 + 广播房间\n",
        "    UdpClient _advertiseUdp;  // 房主应答查询 + 广播房间\n"
        "#if UNITY_ANDROID && !UNITY_EDITOR\n"
        "    AndroidJavaObject _multicastLock; // 安卓广播接收多播锁\n"
        "#endif\n",
        "Lan multicast field")
    s = must(s,
        "    void Update()\n    {\n        long now = Conn.NowMs();",
        "    void Update()\n    {\n        UpdateAndroidMulticastLock();\n        long now = Conn.NowMs();",
        "Lan.Update call")
    method = """    // 安卓默认过滤广播/组播包，接收附近房间广播须持有
    // WifiManager.MulticastLock（需 CHANGE_WIFI_MULTICAST_STATE
    // 权限，清单由 AndroidPostProcess 注入）。发现扫描或房主
    // 广播任一活跃时持有，两者都停才释放；获取失败静默降级
    void UpdateAndroidMulticastLock()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        bool want = DiscoveryActive || _advertiseUdp != null;
        try
        {
            if (want && _multicastLock == null)
            {
                using (var unityPlayer = new AndroidJavaClass(
                           "com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer
                           .GetStatic<AndroidJavaObject>("currentActivity"))
                using (var wifi = activity.Call<AndroidJavaObject>(
                           "getSystemService", "wifi"))
                {
                    if (wifi == null) return;
                    _multicastLock = wifi.Call<AndroidJavaObject>(
                        "createMulticastLock", "YiQiLaiGuanDanLan");
                    _multicastLock.Call("setReferenceCounted", false);
                    _multicastLock.Call("acquire");
                }
            }
            else if (!want && _multicastLock != null)
            {
                if (_multicastLock.Call<bool>("isHeld"))
                    _multicastLock.Call("release");
                _multicastLock.Dispose();
                _multicastLock = null;
            }
        }
        catch (Exception)
        {
            if (_multicastLock != null)
            {
                try { _multicastLock.Dispose(); } catch (Exception) { }
                _multicastLock = null;
            }
        }
#endif
    }

"""
    s = must(s, "    Dictionary<string, object> RoomPayload()",
             method + "    Dictionary<string, object> RoomPayload()",
             "Lan multicast method")
save(f, s)

# ---- Main.cs：返回键 + 规则页文案 ----
f, s = load("Assets/Scripts/Main.cs")
s = must(s, '    private string overlay',
         '    private float lastBackAt = -10f; // 安卓首页双击返回退出计时\n    private string overlay',
         "Main lastBackAt field") if '    private string overlay' in s else s
handler = """    // 安卓返回键（KeyCode.Escape）：逐层关闭，不直接退出。
    // 公告须点「知道了」确认已读，返回键忽略；更新弹窗/浮层
    // 走各自关闭逻辑；对局中回首页；首页双击才退出
    private void HandleAndroidBack()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!Input.GetKeyDown(KeyCode.Escape)) return;
        if (!launchDone || announceShow) return;
        if (updateShow) { CloseUpdatePrompt(); return; }
        if (overlay == "changelog" || overlay == "licenses")
        {
            CloseExtrasPage();
            return;
        }
        if (overlay != "") { CloseOverlay(); return; }
        if (state == "table") { GoHome(); return; }
        if (time - lastBackAt < 2f)
            Application.Quit();
        else
        {
            lastBackAt = time;
            ShowToast("再按一次返回键退出游戏");
        }
#endif
    }

"""
s = must(s, "    private void Update()\n    {\n        float dt = Time.deltaTime;\n        time += dt;",
         handler + "    private void Update()\n    {\n        float dt = Time.deltaTime;\n        time += dt;\n        HandleAndroidBack();",
         "Main.Update back handler")
for ios_tail, and_tail in [
    ("第一次联机时记得允许「本地网络」权限。", "第一次联机时确保与朋友连同一 WiFi。")]:
    if ios_tail in s:
        # 规则页整行字符串：按行替换为条件编译两版
        lines = s.split("\n")
        for i, ln in enumerate(lines):
            if ios_tail in ln and '"' in ln:
                indent = ln[:len(ln) - len(ln.lstrip())]
                and_ln = ln.replace(ios_tail, and_tail)
                lines[i] = ("#if UNITY_ANDROID\n" + and_ln +
                            "\n#else\n" + ln + "\n#endif")
                break
        s = "\n".join(lines)
save(f, s)

# ---- Main.LanUi.cs：联机提示文案 ----
f, s = load("Assets/Scripts/Main.LanUi.cs")
pairs = [
    ('"首次联机请允许「本地网络」权限；误拒后到系统设置开启再重进",',
     '"首次联机确保与朋友连同一 WiFi；连不上时关掉 VPN 再重进",'),
    ('"让朋友先创建房间；第一次联机记得允许「本地网络」权限",',
     '"让朋友先创建房间；确保与朋友连同一 WiFi",'),
]
for ios_ln, and_ln in pairs:
    if ios_ln in s:
        lines = s.split("\n")
        for i, ln in enumerate(lines):
            if ios_ln in ln:
                lines[i] = ("#if UNITY_ANDROID\n" +
                            ln.replace(ios_ln, and_ln) +
                            "\n#else\n" + ln + "\n#endif")
                break
        s = "\n".join(lines)
save(f, s)
print("android backport ok")
