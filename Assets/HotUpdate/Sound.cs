// 「一起来掼蛋」声音系统（Unity 版），逐项移植 Godot 版 sound.gd
// （688 行，本身对照 iOS SoundManager.swift 合成参数与安卓 Sound.kt
// 队列上限/震动）。画面、参数、时序与现版一致，只换引擎 API：
//  · BGM：只用热更 BGM.mp3（编钟古琴 3 分钟，旧曲已移除、无包内兜底），音量 0.40，循环；原生端进首页自动播，
//    WebGL 等首次手势 StartBgm()（浏览器自动播放策略）；切后台暂停、
//    回前台按开关恢复。
//  · 合成音效：采样率 22050 单声道，attack/衰减/低通噪声参数与
//    sound.gd 的 _tone/_noise 逐项一致（噪声同为固定种子 xorshift32，
//    波形与 Godot 版一致）；每种 3 个 AudioSource 池轮换；Setup 后
//    每帧预合成一种并同帧建好该种 3 源池（发牌/点击等关键音先行，
//    之后与语音分帧解析交替推进，互不全堵），未预热先触发则
//    当场合成并缓存（兜底）。
//  · 人物语音：Resources/VoiceData.json（4 组说话人：0=男声1（己方）、1=男声2、
//    2=女声1、3=女声2；每条 [base64 MP3, 时长ms]，共 448 条，含快捷短语
//    emote6..emote11）。
//    懒加载：LoadAsync 异步读表（首帧不同步读 3.1MB），读完隔一帧
//    再取文本/切块，之后切 16 小块每帧解析一块（失败回退整表解析，
//    同 sound.gd）；单条按需解码：base64 落临时文件后用
//    UnityWebRequestMultimedia 解 MP3（Unity 无内存 MP3 解码 API），
//    高频键按开局频率空闲预解码并钉住防淘汰，缓存上限 384 条
//    （360 条预解码 + 24 条按需 FIFO 淘汰）；串行队列上限 24 条
//    超限丢最旧，一条播完才播下一条，另有 ms+1.5s 看门狗防卡死。
//    音效关时语音加载/解析/预解码与音效预热全部暂停，重新打开续跑。
//  · 震动：安卓走 Vibrator 按毫秒震；iOS 走原生插件 Haptic.mm 的
//    UIImpactFeedbackGenerator 按时长分档轻震（25ms light、60ms
//    medium，对齐 Godot vibrate_handheld；不用 Handheld.Vibrate()
//    的系统固定长震）。
// 所有资源缺失/解析失败时静默降级，绝不崩溃（同 iOS/Godot 版）。
//
// 用法（主逻辑集成时）：
//   var sound = gameObject.AddComponent<GuandanSound>();
//   sound.SetBgm(on); sound.SetSfx(on); sound.SetVib(on);
//   sound.SetVoiceSpeakers(new[]{0,1,2,3}); // 开新对局分配头像后
//   sound.PlayCards(); sound.Bomb(6); sound.Speak(seat, "zha6");
//   // WebGL 首次手势：sound.StartBgm();

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

public class GuandanSound : MonoBehaviour
{
    public const int SampleRate = 22050;
    public const int VoiceQueueMax = 24;   // 与安卓版一致，超限丢最旧
    // 预解码 90 键×4 说话人=360 条钉住不淘汰（见 QueueVoicePredecode），
    // 另留 24 条给按需解码 FIFO 轮换。360 条总时长约 316 秒，
    // 22050Hz 单声道 PCM 约 14MB（16-bit）~28MB（float）；
    // 旧上限 256 小于预解码量，后解的会把先解的高频条挤掉。
    public const int VoiceCacheMax = 384;
    public const int PoolSize = 3;         // 每种音效播放器池大小，同 iOS playPooled

    public bool SfxOn = true;
    public bool BgmOn = true;
    // CG 启动门持有：启动即 true，门期间只播 CG 配乐，
    // 游戏 BGM 不开播（组件在门前创建、原生端 Awake 会
    // 自动开播，必须先持有）；进首页 ReleaseBgmGate 放行。
    public static bool BgmGateHold = true;
    public bool VibOn = true;
    // 三项音量（0–1，设置页滑杆，PlayerPrefs 保存于 Main）：
    // BGM 以原 0.40 为满格基准，音效/人物语音以 1.0 为满格。
    public float BgmVol = 1f;
    public float SfxVol = 1f;
    public float VoiceVol = 1f;

    int[] _speakers = { 0, 1, 2, 3 };      // 座位→说话人组下标
    bool _gestureUnlocked;                 // 仅 WebGL 自动播放策略
    AudioSource _bgmPlayer;
    AudioClip _bgmClip;
    bool _bgmLoadRequested;
    int _bgmLoadAttempts;      // LoadBgm 重试计数（上限 5）
    int _bgmHotfixRound;       // BGM 兜底轮次，URL 防 304
    float _bgmRetryAt;         // 加载放弃后看门狗重拉时刻
    float _bgmStateLogAt;      // 看门狗 BGM 状态日志节流
    bool _bgmWasPlayingBeforeFocusLoss;
    bool _appInBackground; // 后台状态机，Focus/Pause 重复回调幂等
    // WebGL 专用：切后台后置位，回前台/下一次点击强制重播 BGM。
    // iOS Safari 切后台会把 AudioContext 置 interrupted，此时
    // AudioSource.isPlaying 可能仍为 true 却无声，靠 isPlaying
    // 判断「要不要恢复」不可靠，必须无条件 Stop+Play 一次。
    bool _webglBgmNeedsResume;
    float _webglWatchdogAt; // Update 看门狗节流（realtime）

    // 网页音频恢复/前后台经 AOT 桥 AotNative.ResumeAudio/
    // IsHidden（extern 在 Boot，热更代码里不许
    // DllImport）。ResumeAudio：resume AudioContext 并挂
    // visibilitychange/pageshow/focus/手势监听
    // （CopyText.jslib）。IsHidden=document.hidden
    // （1=页面在后台）。不要用 Application.isFocused 判
    // 前后台：iOS Safari 网页版 canvas 没拿到焦点时它
    // 长期为 false，第三版拿它当硬门槛导致恢复路径全
    // 被挡死、直接无声。

    readonly Dictionary<string, AudioClip> _clipCache = new Dictionary<string, AudioClip>();
    readonly Dictionary<string, AudioSource[]> _pools = new Dictionary<string, AudioSource[]>();
    readonly Dictionary<string, int> _poolIdx = new Dictionary<string, int>();
    readonly Queue<string> _prewarmQueue = new Queue<string>();
    int _prewarmCritical;    // 队列前几项关键音效先于语音解析（deal/click 等）
    bool _voiceParseTurn;    // 关键音效后：语音解析与音效预热逐帧交替
    float _lastAlarmTime = -1000f;

    AudioSource _voicePlayer;
    readonly Queue<KeyValuePair<int, string>> _voiceQueue =
        new Queue<KeyValuePair<int, string>>(); // (speaker, key)
    bool _voicePlaying;
    int _voiceCurSpeaker = -1;              // 正在播/解码的一条（算剩余时长用）
    string _voiceCurKey = "";
    int _voiceGen;                          // 看门狗代次，防旧定时器误杀新一条
    int _voiceState;                        // 0未加载 1加载中(分帧) 2已加载 3失败
    List<Dictionary<string, object>> _voiceData; // 4 组: key→[base64, ms]
    readonly Queue<KeyValuePair<int, string>> _voiceChunks =
        new Queue<KeyValuePair<int, string>>();  // 待解析小块 (组下标, JSON文本)
    string _voiceText = "";                 // 解析完成前保留原文，供失败时整表回退
    bool _voiceFallbackPending;             // 切块/小块解析失败，下一帧再整表回退
    readonly Dictionary<string, AudioClip> _voiceClipCache =
        new Dictionary<string, AudioClip>();
    // 入缓存顺序（FIFO 淘汰用）；链表便于跳过钉住的预解码条目
    readonly LinkedList<string> _voiceCacheOrder = new LinkedList<string>();
    readonly HashSet<string> _voicePinned = new HashSet<string>(); // 预解码条目不淘汰
    bool _voicePredecodeQueued;             // 预解码清单只入队一次
    // 常用语音预解码队列：解析完后空闲逐条解码入缓存，
    // 出牌帧不再现解 MP3（18:09 日志 150ms 帧与 p6 首次
    // 触发同帧、脚本段为 0，疑原生解码/呈现阻塞）
    readonly Queue<KeyValuePair<int, string>> _voicePredecode =
        new Queue<KeyValuePair<int, string>>();
    bool _voicePredecoding;
    // 预解码门控（Main 每帧写）：只在首页无浮层时跑，
    // 对局/发牌期暂停——360条无节流连续解码与渲染抢
    // CPU，是19:21日志持续21-24ms段的放大器。条间隔
    // 80ms，首页停留约40秒解完高频全表
    public bool PredecodeAllowed = true;
    float _predecodeNextAt;
    int _predecodedCount;
#if UNITY_ANDROID && !UNITY_EDITOR
    AndroidJavaObject _vibrator; // 系统 Vibrator 服务缓存，避免每次震动走 JNI 取服务
    bool _vibratorTried;         // 取不到/调用失败只试一次，之后静默降级
#endif

    void Awake()
    {
        EnsurePlayers();
        // BGM 异步加载，不阻塞首帧
        if (_bgmClip == null && !_bgmLoadRequested)
        {
            _bgmLoadRequested = true;
            StartCoroutine(LoadBgm());
        }
        // 音效分帧预热：发牌音最先（同 iOS prepareDealSounds 的用意）
        if (_prewarmQueue.Count == 0 && _clipCache.Count == 0)
        {
            foreach (var n in new[]
            {
                "deal_whoosh", "deal_land", "click", "play_cards",
                "play_cards_tone", "pass", "error", "fx_blast", "fx_rocket",
                "sflush", "sflush_noise", "straight", "fx_plate",
                "pair_seq", "win", "lose", "alarm",
                "emote0", "emote1", "emote2", "emote3",
                "emote4", "emote5",
            }) _prewarmQueue.Enqueue(n);
            // 前 6 项（deal_whoosh/deal_land/click/play_cards/
            // play_cards_tone/pass）先于语音解析逐帧建好，
            // 首页点击与开局发牌不等语音表；其余与语音解析交替。
            _prewarmCritical = 6;
        }
        if (Application.platform != RuntimePlatform.WebGLPlayer)
        {
            // 原生端无手势解锁限制：进首页自动播放 BGM 并预加载语音。
            _gestureUnlocked = true;
            MaybeStartBgm();
            PreloadVoice();
        }
    }

    void EnsurePlayers()
    {
        if (_bgmPlayer == null)
        {
            var go = new GameObject("BGMPlayer");
            go.transform.SetParent(transform, false);
            _bgmPlayer = go.AddComponent<AudioSource>();
            _bgmPlayer.volume = 0.40f * BgmVol;
            _bgmPlayer.loop = true;    // 无缝循环，同 iOS numberOfLoops=-1
            _bgmPlayer.playOnAwake = false;
        }
        if (_voicePlayer == null)
        {
            var go = new GameObject("VoicePlayer");
            go.transform.SetParent(transform, false);
            _voicePlayer = go.AddComponent<AudioSource>();
            _voicePlayer.volume = VoiceVol;
            _voicePlayer.playOnAwake = false;
        }
    }

    IEnumerator LoadBgm()
    {
        // BGM 只用热更 BGM.mp3（编钟古琴 3 分钟版随热更
        // 下发，旧曲与包内 Resources BGM 已移除，不再
        // 双份、不回退旧曲）：原生读已校验落盘文件、网页
        // 拉同源 URL。失败限次重试，放弃后看门狗 30 秒
        // 再拉一轮（原生/网页都有看门狗，不永久无声）。
        while (_bgmClip == null && _bgmLoadAttempts < 5)
        {
            _bgmLoadAttempts++;
            yield return LoadBgmFromHotfix();
            if (_bgmClip == null)
            {
                Main.RunLog(Main.LOG_AUDIO, "BGM 加载失败 第"
                    + _bgmLoadAttempts + "次");
                if (_bgmLoadAttempts < 5)
                    yield return new WaitForSeconds(2f);
            }
        }
        if (_bgmClip != null)
        {
            // 已 Loaded 的 clip 绝不再调 LoadAudioData：
            // 压缩态 clip 会被打回 Loading 重新解码，此时
            // Play 可能 isPlaying=true 却无声且不再自愈
            // （v48 新 BGM 不播放的嫌疑点）。只有 Unloaded
            // 才显式加载并等到 Loaded 再开播。
            if (_bgmClip.loadState
                == AudioDataLoadState.Unloaded)
            {
                _bgmClip.LoadAudioData();
                float loadDeadline =
                    Time.realtimeSinceStartup + 20f;
                while (_bgmClip.loadState
                        != AudioDataLoadState.Loaded
                    && _bgmClip.loadState
                        != AudioDataLoadState.Failed
                    && Time.realtimeSinceStartup
                        < loadDeadline)
                    yield return null;
            }
            Main.RunLog(Main.LOG_AUDIO, "BGM 加载成功 时长="
                + _bgmClip.length.ToString("0.0") + "s 声道="
                + _bgmClip.channels + " 采样率=" + _bgmClip.frequency
                + " 尝试=" + _bgmLoadAttempts);
            EnsurePlayers();
            _bgmPlayer.clip = _bgmClip;
            MaybeStartBgm();
        }
        else
        {
            Main.RunLog(Main.LOG_AUDIO, "BGM 加载放弃 已重试"
                + _bgmLoadAttempts + "次");
            // 不永久放弃: 看门狗 30 秒后重新拉一轮
            _bgmLoadRequested = false;
            _bgmRetryAt = Time.realtimeSinceStartup + 30f;
        }
    }

    // 热更 BGM.mp3 加载: 网页走同源/域名 URL 直拉
    // (4.3MB 转 data URI 解码在 Chrome 实测卡死无
    // 回调, 协程永久挂起不再重试, 2026-12-27 日志
    // 坐实; 语音小文件 data URI 没事), 原生走
    // 已校验落盘 file://。每源 20 秒超时+失败日志,
    // 不再静默挂死。
    IEnumerator LoadBgmFromHotfix()
    {
        _bgmHotfixRound++;
        var urls = new List<string>();
        if (Application.platform == RuntimePlatform.WebGLPlayer)
        {
            // 每轮唯一参数防浏览器/CDN 304 回空响应体。
            string q = "BGM.mp3?v=" + Main.HotfixCodeVersion
                + "&r=" + _bgmHotfixRound + "-"
                + _bgmLoadAttempts;
            urls.Add("/download/hotfix/" + q + "-a");
            urls.Add(ServerConfig.HttpsDomainBase()
                + "/download/hotfix/" + q + "-b");
        }
        else
        {
#if UNITY_EDITOR
            // Preview the supplied track without bundling a duplicate in Resources.
            string path = Path.GetFullPath(Path.Combine(Application.dataPath,
                "..", "..", "hotfix-v" + Main.HotfixCodeVersion, "BGM.mp3"));
            if (!File.Exists(path)) yield break;
            urls.Add(new Uri(path).AbsoluteUri);
#else
            string path = Main.HotfixFilePath("BGM.mp3");
            if (path == null) yield break;
            urls.Add("file://" + path);
#endif
        }
        foreach (string url in urls)
        {
            using (var req = UnityWebRequestMultimedia
                .GetAudioClip(url, AudioType.MPEG))
            {
                var handler = req.downloadHandler
                    as DownloadHandlerAudioClip;
                // WebGL compressed=true 时 clip 可能停在
                // 未加载态、length=0；网页必须解码落 PCM。
                if (handler != null)
                    handler.compressed =
                        Application.platform
                        != RuntimePlatform.WebGLPlayer;
                req.timeout = 20;
                var op = req.SendWebRequest();
                float deadline =
                    Time.realtimeSinceStartup + 20f;
                while (!op.isDone
                    && Time.realtimeSinceStartup < deadline)
                {
                    // 实际大小上限与热更单文件口径一致
                    // (8MB,BGM 约 1.3MB):超限掐断防超大
                    // 响应撑内存;本地 file:// 路径已由
                    // Main.HotfixFilePath 校验集门禁
                    if (req.downloadedBytes
                        > 8UL * 1024 * 1024)
                    {
                        req.Abort();
                        break;
                    }
                    yield return null;
                }
                if (!op.isDone)
                {
                    ulong bytes = req.downloadedBytes;
                    req.Abort();
                    Main.RunLog(Main.LOG_AUDIO,
                        "BGM 加载超时 clip=null length=0"
                        + " loadState=Unloaded"
                        + " downloadedBytes=" + bytes
                        + " " + url);
                    continue;
                }
                AudioClip clip = null;
                if (req.result
                    == UnityWebRequest.Result.Success)
                {
                    clip = DownloadHandlerAudioClip
                        .GetContent(req);
                    if (clip != null)
                    {
                        if (clip.loadState
                            == AudioDataLoadState.Unloaded)
                            clip.LoadAudioData();
                        float loadDeadline =
                            Time.realtimeSinceStartup + 20f;
                        while (clip.loadState
                                != AudioDataLoadState.Loaded
                            && clip.loadState
                                != AudioDataLoadState.Failed
                            && Time.realtimeSinceStartup
                                < loadDeadline)
                            yield return null;
                    }
                    if (clip != null
                        && clip.loadState
                            == AudioDataLoadState.Loaded
                        && clip.length > 0)
                    {
                        _bgmClip = clip;
                        Main.RunLog(Main.LOG_AUDIO,
                            "BGM 走热更新文件");
                        yield break;
                    }
                }
                Main.RunLog(Main.LOG_AUDIO,
                    "BGM 热更加载失败 " + req.result + " "
                    + req.error
                    + " clip=" + (clip == null
                        ? "null" : "nonnull")
                    + " length=" + (clip == null
                        ? "0" : clip.length.ToString("0.0"))
                    + " loadState=" + (clip == null
                        ? "Unloaded"
                        : clip.loadState.ToString())
                    + " downloadedBytes="
                    + req.downloadedBytes
                    + " " + url);
            }
        }
    }

    void Update()
    {
        // 每帧最多做一件重活。音效关时预热/语音解析/预解码全暂停
        // （Awake 时开关还没同步进来，靠这里逐帧按当前 SfxOn 把门，
        // 重新打开后自动续跑）。顺序：关键音效先行 → 语音分帧解析
        // 与其余音效预热逐帧交替（语音表 LoadAsync 在后台读，不占帧）
        // → 两者都完后空闲逐条预解码高频语音。
        if (SfxOn)
        {
            if (_prewarmQueue.Count > 0 && _prewarmCritical > 0)
            {
                _prewarmCritical--;
                PrewarmStep();
            }
            else if (_voiceState == 1 && _prewarmQueue.Count > 0)
            {
                if (_voiceParseTurn)
                {
                    // 语音表还在 LoadAsync 时本帧没活，转去预热音效
                    if (VoiceParseStep()) _voiceParseTurn = false;
                    else PrewarmStep();
                }
                else
                {
                    PrewarmStep();
                    _voiceParseTurn = true;
                }
            }
            else if (_voiceState == 1)
            {
                if (!VoiceParseStep() && _prewarmQueue.Count > 0)
                    PrewarmStep();
            }
            else if (_prewarmQueue.Count > 0) PrewarmStep();
            else if (_voiceState == 2 && !_voicePredecoding
                && PredecodeAllowed
                && Time.realtimeSinceStartup >= _predecodeNextAt
                && !_voicePlaying && _voiceQueue.Count == 0
                && _voicePredecode.Count > 0)
            {
                // 跳过已缓存的（按需解码抢先解过），本帧直接找下一条
                while (_voicePredecode.Count > 0)
                {
                    var item = _voicePredecode.Dequeue();
                    if (_voiceClipCache.ContainsKey(
                            item.Key + ":" + item.Value))
                        continue;
                    StartCoroutine(PredecodeVoice(item.Key, item.Value));
                    break;
                }
            }
        }
#if UNITY_WEBGL && !UNITY_EDITOR
        WebglAudioWatchdog();
#else
        NativeBgmWatchdog();
#endif
    }

#if !UNITY_WEBGL || UNITY_EDITOR
    // 原生 BGM 看门狗（1 秒一次）：加载放弃 30 秒后重拉；
    // clip 已好、开关开、CG 门已放行、前台却没在播时补播。
    // 旧版只有网页有看门狗，原生一旦加载/开播环节卡住
    // 就永久无声。用户关 BGM（BgmOn=false）/后台/CG 门
    // 期间不补播，MaybeStartBgm 内已有全部门禁。
    void NativeBgmWatchdog()
    {
        if (Time.realtimeSinceStartup < _webglWatchdogAt) return;
        _webglWatchdogAt = Time.realtimeSinceStartup + 1f;
        if (_bgmClip == null && !_bgmLoadRequested
            && Time.realtimeSinceStartup >= _bgmRetryAt)
        {
            _bgmLoadRequested = true;
            _bgmLoadAttempts = 0;
            StartCoroutine(LoadBgm());
            return;
        }
        if (_bgmClip != null && _bgmPlayer != null
            && !_bgmPlayer.isPlaying)
            MaybeStartBgm();
    }
#endif

    // 预热一种音效：合成波形并同帧建好 3 源池，首次 Play 不再
    // 现建 GameObject/AudioSource（旧版池在首次 Play 时才建）。
    public int CoreSoundsReady { get; private set; }
    public const int CoreSoundCount = 17; // deal_whoosh through alarm, excluding emotes
    void PrewarmStep()
    {
        string name = _prewarmQueue.Dequeue();
        // 合成失败也计数，CoreSoundsReady 必须能满，
        // 不能让启动门卡到超时
        try
        {
            var clip = ClipFor(name);
            if (clip != null) EnsurePool(name, clip);
        }
        catch (System.Exception) { }
        finally
        {
            if (!name.StartsWith("emote")) CoreSoundsReady++;
        }
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    // WebGL 声音看门狗（1 秒一次）：不依赖 Focus/Pause 回调是否
    // 触发、顺序是否正常。只要在前台、BGM 开、已手势解锁，就保证
    // AudioListener 没被暂停、BGM 在播；切后台回来后第一次巡检
    // 强制 Stop+Play（isPlaying=true 但上下文 interrupted 时也救）。
    void WebglAudioWatchdog()
    {
        if (Time.realtimeSinceStartup < _webglWatchdogAt) return;
        _webglWatchdogAt = Time.realtimeSinceStartup + 1f;
        if (AotNative.IsHidden() != 0) return; // 还在后台，别偷播
        // 回前台回调若丢了，_appInBackground 会卡 true 挡住一切
        // 恢复路径；页面没 hidden 就是已回前台，纠正它。
        if (_appInBackground)
        {
            _appInBackground = false;
            _webglBgmNeedsResume = true;
        }
        if (AudioListener.pause) AudioListener.pause = false;
        // BGM 关着也要救音效/语音：上下文 interrupted 时顺手 resume
        // （JS 侧 state=running 直接跳过，每秒调用无副作用）。
        AotNative.ResumeAudio();
        // BGM 状态日志（30 秒节流）：无声时一眼定位是开关/
        // 未解锁/clip 没加载/isPlaying 假播哪一环，不再静默。
        if (Time.realtimeSinceStartup >= _bgmStateLogAt)
        {
            _bgmStateLogAt = Time.realtimeSinceStartup + 30f;
            Main.RunLog(Main.LOG_AUDIO, "BGM 状态 开=" + BgmOn
                + " 解锁=" + _gestureUnlocked
                + " clip=" + (_bgmClip == null ? "空"
                    : _bgmClip.length.ToString("0.0") + "s")
                + " 尝试=" + _bgmLoadAttempts
                + " 在播=" + (_bgmPlayer != null
                    && _bgmPlayer.isPlaying)
                + " 音量=" + BgmVol.ToString("0.00"));
        }
        if (_bgmClip == null && !_bgmLoadRequested
            && Time.realtimeSinceStartup >= _bgmRetryAt)
        {
            _bgmLoadRequested = true;
            _bgmLoadAttempts = 0;
            StartCoroutine(LoadBgm());
        }
        if (BgmGateHold) return; // CG 门期间不播游戏 BGM
        if (!BgmOn || !_gestureUnlocked || _bgmClip == null) return;
        EnsurePlayers();
        if (_bgmPlayer.clip == null) _bgmPlayer.clip = _bgmClip;
        if (_webglBgmNeedsResume)
        {
            _webglBgmNeedsResume = false;
            AotNative.ResumeAudio();
            _bgmPlayer.Stop();
            _bgmPlayer.Play();
        }
        else if (!_bgmPlayer.isPlaying)
        {
            AotNative.ResumeAudio();
            _bgmPlayer.Play();
        }
    }

    // WebGL 强制恢复：回前台/任意点击（手势内 resume 成功率最高）
    // 调用。BgmOn 且已解锁就无条件重播，不看 wasPlaying/isPlaying。
    void WebglForceResumeBgm()
    {
        // 只认 document.hidden，不认 Application.isFocused（见上）。
        // 本方法由点击/Focus 回调触发时页面必然在前台，旧版在
        // isFocused=false 时直接 return 且不 resume 上下文，之后
        // 每次点击都走同一条死路，BGM+音效全哑。
        if (AotNative.IsHidden() != 0)
        { _webglBgmNeedsResume = true; return; }
        _appInBackground = false;
        if (AudioListener.pause) AudioListener.pause = false;
        AotNative.ResumeAudio();
        if (BgmGateHold) return; // CG 门期间不播游戏 BGM
        if (!BgmOn || !_gestureUnlocked || _bgmClip == null)
        {
            _webglBgmNeedsResume = BgmOn; // clip 还没加载完，看门狗补
            return;
        }
        EnsurePlayers();
        if (_bgmPlayer.clip == null) _bgmPlayer.clip = _bgmClip;
        _webglBgmNeedsResume = false;
        _bgmPlayer.Stop();
        _bgmPlayer.Play();
    }
#endif

    void OnApplicationFocus(bool hasFocus)
    {
        // 切后台暂停 BGM、回前台按开关恢复（同 iOS）。Focus 与
        // Pause 两个回调都会报同一状态，只认状态翻转，重复回调
        // 直接返回——否则第二次失焦会把「切后台前在播」覆盖成
        // false（此时已 Pause），回前台就再也恢复不了。
        if (!hasFocus)
        {
            if (_appInBackground) return;
            _appInBackground = true;
            _bgmWasPlayingBeforeFocusLoss = _bgmPlayer != null && _bgmPlayer.isPlaying;
            if (_bgmWasPlayingBeforeFocusLoss) _bgmPlayer.Pause();
#if UNITY_WEBGL && !UNITY_EDITOR
            // 不管切后台前 isPlaying 是真是假（浏览器可能先把
            // 上下文 interrupted 再回调，此时 isPlaying 已 false），
            // 回前台都强制重播。
            _webglBgmNeedsResume = true;
#endif
        }
        else
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            // WebGL 不要求状态翻转：失焦回调可能没来（页面直接被
            // 冻结），此时 _appInBackground=false，旧逻辑直接 return
            // 永不恢复。只要收到回前台且 BGM 开+已解锁就强制重播；
            // Focus/Pause 双回调重复重播只是从头播，无害。
            if (_webglBgmNeedsResume || _appInBackground)
                WebglForceResumeBgm();
            _bgmWasPlayingBeforeFocusLoss = false;
#else
            if (!_appInBackground) return;
            _appInBackground = false;
            if (BgmOn && !BgmGateHold && _bgmPlayer != null)
            {
                if (_bgmWasPlayingBeforeFocusLoss) _bgmPlayer.UnPause();
                // 后台期间才加载完/才打开开关的，回到前台补开播
                else MaybeStartBgm();
            }
            _bgmWasPlayingBeforeFocusLoss = false;
#endif
        }
    }

    void OnApplicationPause(bool paused) { OnApplicationFocus(!paused); }

    // ---------- 开关与 BGM ----------

    /// <summary>背景音乐开关。关=暂停（保留进度）；开=立即播（WebGL
    /// 未过手势解锁时等 StartBgm() 首次手势再播）。</summary>
    public void SetBgm(bool on)
    {
        BgmOn = on;
        EnsurePlayers();
        if (on) MaybeStartBgm(); // 后台时 MaybeStartBgm 拦住，回前台补播
        else
        {
            _bgmWasPlayingBeforeFocusLoss = false;
            _webglBgmNeedsResume = false; // 用户关了，看门狗别再补播
            if (_bgmPlayer.isPlaying) _bgmPlayer.Pause();
        }
    }

    /// <summary>WebGL 首次手势后调用：解锁自动播放并开 BGM，同时趁还
    /// 在首页启动语音分帧预加载。原生端 Awake 已自动解锁，重复调用无害。</summary>
    public void StartBgm()
    {
        _gestureUnlocked = true;
        EnsurePlayers();
#if UNITY_WEBGL && !UNITY_EDITOR
        // 本方法由任意点击/联机按钮调用（手势内）。切后台回来后
        // 第一次点击：上下文 resume 在手势内成功率最高，且此时
        // isPlaying 可能为 true 却无声，必须强制 Stop+Play，
        // 不能只走 MaybeStartBgm 的「没在播才播」。
        if (_webglBgmNeedsResume || _appInBackground)
        {
            WebglForceResumeBgm();
            PreloadVoice();
            return;
        }
        if (AudioListener.pause) AudioListener.pause = false;
        AotNative.ResumeAudio(); // 首次手势解锁上下文
#endif
        MaybeStartBgm();
        PreloadVoice();
    }

    /// <summary>进首页放行游戏 BGM（CG 门期间持有）。
    /// 停 CG 视频后调用，按开关/解锁状态开播。</summary>
    public void ReleaseBgmGate()
    {
        bool wasHeld = BgmGateHold;
        BgmGateHold = false;
        if (wasHeld)
            Main.RunLog(Main.LOG_AUDIO, "CG门放行游戏BGM 开=" + BgmOn);
        MaybeStartBgm();
    }

    void MaybeStartBgm()
    {
        if (BgmGateHold) return; // CG 门期间只播 CG 配乐
        if (!BgmOn || !_gestureUnlocked || _bgmPlayer == null) return;
        if (_appInBackground) return; // 后台不偷播，回前台由 Focus 恢复
        if (_bgmClip == null) return; // 等 LoadBgm 完成再开播
        if (_bgmPlayer.clip == null) _bgmPlayer.clip = _bgmClip;
        if (!_bgmPlayer.isPlaying) _bgmPlayer.Play();
    }

    public void SetSfx(bool on)
    {
        // 同值跳过：LanSyncSound 每次点按都同步，关时清队列
        // 只在真切换时需要（已关状态队列本就空）
        if (SfxOn == on) return;
        SfxOn = on;
        if (!on)
        {
            // 关音效：清排队语音，并停掉正在播/正在解码的一条
            // （代次作废，解码回来也不会再播，见 PlayVoiceItem 复查）。
            // 预热/语音解析/预解码队列保留，Update 按 SfxOn 暂停推进。
            _voiceQueue.Clear();
            if (_voicePlaying || (_voicePlayer != null && _voicePlayer.isPlaying))
            {
                _voiceGen++;
                _voicePlaying = false;
                if (_voicePlayer != null) _voicePlayer.Stop();
            }
        }
        else if (_gestureUnlocked)
        {
            // 重新打开：补启动此前被 SfxOn 门挡下的语音加载，
            // 或补入队预解码清单（解析/预热队列靠 Update 自动续跑）。
            // WebGL 未过手势解锁时不抢跑，仍等 StartBgm。
            if (_voiceState == 0) PreloadVoice();
            else if (_voiceState == 2) QueueVoicePredecode();
        }
    }

    public void SetVib(bool on) { VibOn = on; }

    /// <summary>三项音量：
    /// 立即作用于正在播的 BGM/人物语音与已建音效池，之后新建的
    /// 播放器在 EnsurePlayers/Play 时按当前值设。</summary>
    public void SetVolumes(float bgm, float sfx, float voice)
    {
        // 同值跳过：LanSyncSound 每次点按/出牌都同步，原每次
        // 遍历全部音效池逐个写音量；新池在 Play 时按 SfxVol 建
        if (Mathf.Approximately(BgmVol, Mathf.Clamp01(bgm)) &&
            Mathf.Approximately(SfxVol, Mathf.Clamp01(sfx)) &&
            Mathf.Approximately(VoiceVol, Mathf.Clamp01(voice)))
            return;
        BgmVol = Mathf.Clamp01(bgm);
        SfxVol = Mathf.Clamp01(sfx);
        VoiceVol = Mathf.Clamp01(voice);
        EnsurePlayers();
        _bgmPlayer.volume = 0.40f * BgmVol;
        _voicePlayer.volume = VoiceVol;
        foreach (var pool in _pools.Values)
            foreach (var src in pool) src.volume = SfxVol;
    }

    /// <summary>座位→说话人映射，speakers 为 4 个说话人组下标
    /// （0己方/1男1/2男2/3女）。非法长度整体忽略，单个越界值回退为
    /// 该座位默认组。</summary>
    public void SetVoiceSpeakers(int[] speakers)
    {
        if (speakers == null || speakers.Length != 4)
        {
            Debug.LogWarning("GuandanSound.SetVoiceSpeakers: 需要 4 个下标，忽略");
            return;
        }
        for (int seat = 0; seat < 4; seat++)
        {
            int v = speakers[seat];
            _speakers[seat] = (v >= 0 && v <= 3) ? v : seat;
        }
    }

    // ---------- 合成音效（参数逐项照 iOS SoundManager / sound.gd） ----------

    public void Click() { Play("click"); }
    public void Error() { Play("error"); }

    /// <summary>纸牌落桌：噪声摩擦 + 轻拍（两层同播，同 iOS）。</summary>
    public void PlayCards() { Play("play_cards"); Play("play_cards_tone"); }

    /// <summary>敲桌声：低频短促衰减。</summary>
    public void PassSound() { Play("pass"); }

    /// <summary>炸弹：低频轰鸣 + 噪声 + 震动。按张数轻微加长/加重
    /// （4 张与 iOS 完全一致，10 张封顶），张数播报仍走 Speak。</summary>
    public void Bomb(int count = 4, bool rocket = false)
    {
        Play(rocket ? "fx_rocket" : "fx_blast");
        Haptic(60);
    }

    // One cached clip per effect. Timings are relative to the first card drop.
    static AudioClip ImpactSound(string key)
    {
        bool rocket = key == "fx_rocket", steel = key == "fx_plate";
        float[] samples = new float[(int)(SampleRate*(steel ? 1.02 : rocket ? 3.62 : 1.16))];
        var random = new System.Random(147);
        if (steel)
        {
            int[] partials = {196,523,847,1244};
            for(int j=0;j<partials.Length;j++)
            {
                double amp=.15/(1+j), decay=Math.Pow(.001/amp,1/((.45-.05*j)*SampleRate));
                for(int i=0;i<SampleRate/2;i++)
                {
                    double x=i*(double)partials[j]/SampleRate;
                    samples[(int)(.49*SampleRate)+i]+=(float)(amp*(1-4*Math.Abs(x-Math.Floor(x+.5))));
                    amp*=decay;
                }
            }
        }
        else
        {
            for(int hit=0;hit<(rocket?2:1);hit++)
            {
                int first=(int)((rocket?(hit==0?.16:2.02):.15)*SampleRate);
                double low=0,phase=0,hz=rocket?110:95,cut=rocket?900:700;
                double noise=rocket?.95:.72,bass=rocket?.9:.65;
                double df=Math.Pow(32/hz,1/(.8*SampleRate)),dc=Math.Pow(45/cut,1/((rocket?1.4:.85)*SampleRate));
                double dn=Math.Pow(.001/noise,1/((rocket?1.5:.95)*SampleRate)),db=Math.Pow(.001/bass,1/(.9*SampleRate));
                for(int i=first;i<samples.Length && i-first<1.6*SampleRate;i++)
                {
                    double white=random.NextDouble()*2-1;
                    low+=(white-low)*(6.283185*cut/SampleRate);
                    phase+=6.283185*hz/SampleRate;
                    samples[i]+=(float)(.73*(noise*low+bass*Math.Sin(phase))+(hit==1?.16*white*noise*noise:0));
                    hz=Math.Max(32,hz*df);cut=Math.Max(45,cut*dc);noise*=dn;bass*=db;
                }
            }
            if (rocket)
            {
                double lp=0,cut=320,g=.0001;
                double dc=Math.Pow(2600.0/320,1/(1.3*SampleRate)),rise=Math.Pow(4000,1/(.6*SampleRate)),fade=Math.Pow(.0025,1.0/SampleRate);
                for(int i=0;i<1.65*SampleRate;i++)
                {
                    lp+=(random.NextDouble()*2-1-lp)*(6.283185*cut/SampleRate);
                    samples[(int)(.96*SampleRate)+i]+=(float)(lp*g);
                    g*=i<.6*SampleRate?rise:fade;
                    cut=Math.Min(2600,cut*dc);
                }
            }
        }
        for(int i=0;i<samples.Length;i++) samples[i]=Mathf.Clamp(samples[i],-.95f,.95f);
        return MakeClip(key,samples);
    }

    /// <summary>同花顺：金色琶音上行 + 轻噪声。</summary>
    public void Sflush() { Play("sflush"); Play("sflush_noise"); }

    /// <summary>顺子：清风上行五音。</summary>
    public void Straight() { Play("straight"); }

    /// <summary>钢板：金属铿锵 + 敲击低音。</summary>
    public void Steel() { Play("fx_plate"); }

    /// <summary>三连对：三声节奏点亮。</summary>
    public void PairSeq() { Play("pair_seq"); }

    /// <summary>快捷 emoji 音效（只音效不配语音）：0👍点赞双音、
    /// 1😂大笑四连跳、2😡低鸣、3🎉庆祝琶音+噪声、4😭下滑、
    /// 5🤔两声轻敲。音量跟音效设置（Play 内 SfxVol/SfxOn）。</summary>
    public void EmoteSfx(int emoteId)
    {
        if (emoteId < 0 || emoteId > 5) return;
        Play("emote" + emoteId);
        if (emoteId == 3) Play("sflush_noise");
    }

    public void Win() { Play("win"); }
    public void Lose() { Play("lose"); }

    /// <summary>剩余 10 张警报：三连嘀，全局 1.2s 节流防多家叠音（同 iOS）。</summary>
    public void Alarm()
    {
        float now = Time.realtimeSinceStartup;
        if (now - _lastAlarmTime <= 1.2f) return;
        _lastAlarmTime = now;
        Play("alarm");
    }

    /// <summary>发牌：牌飞出嗖声（预合成池化，连发不卡帧）。</summary>
    public void DealWhoosh() { Play("deal_whoosh"); }

    /// <summary>发牌：落桌轻响。</summary>
    public void DealLand() { Play("deal_land"); }

// iOS 震动走 AOT 桥 NativeBridge（Haptic.mm 的
// UIImpactFeedbackGenerator，25ms light / 60ms medium）：
// __Internal P/Invoke 在热更解释代码里抛
// DllNotFoundException 且 catch 拦不住、打断调用方
// （设置页关闭钮先震动后关闭，异常让关闭永不执行）。

    /// <summary>轻震动。安卓按毫秒震；iOS 走原生插件按时长分档轻震
    /// （25ms light、60ms medium）；桌面/WebGL 无效。</summary>
    public void Haptic(int durationMs = 25)
    {
        if (!VibOn) return;
#if UNITY_ANDROID && !UNITY_EDITOR
        // Vibrator 系统服务只取一次并缓存（应用生命周期内有效），
        // 旧版每次震动都走 UnityPlayer→currentActivity→
        // getSystemService 三段 JNI。取不到/调用抛错只试一次，
        // 之后静默降级，不在每次出牌帧反复抛 JNI 异常。
        if (!_vibratorTried)
        {
            _vibratorTried = true;
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    if (activity != null)
                        _vibrator = activity.Call<AndroidJavaObject>(
                            "getSystemService", "vibrator");
                }
            }
            catch (Exception) { _vibrator = null; }
        }
        if (_vibrator != null)
        {
            try { _vibrator.Call("vibrate", (long)durationMs); }
            catch (Exception)
            {
                try { _vibrator.Dispose(); } catch (Exception) { }
                _vibrator = null; // _vibratorTried 保持 true，不重试
            }
        }
#elif UNITY_IOS && !UNITY_EDITOR
        AotNative.Haptic(durationMs); // 无桥旧包静默降级
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    void OnDestroy()
    {
        if (_vibrator != null)
        {
            try { _vibrator.Dispose(); } catch (Exception) { }
            _vibrator = null;
        }
    }
#endif

    void Play(string clipName)
    {
        if (!SfxOn) return;
        EnsurePlayers();
#if UNITY_WEBGL && !UNITY_EDITOR
        // 首页等按钮只播点击音、不走 StartBgm：任意音效触发（多在
        // 点击手势内）都当手势解锁，resume 上下文并补开 BGM；
        // 切后台回来后第一次触发强制 Stop+Play 恢复。
        _gestureUnlocked = true;
        if (_webglBgmNeedsResume || _appInBackground)
            WebglForceResumeBgm();
        else
        {
            if (AudioListener.pause) AudioListener.pause = false;
            AotNative.ResumeAudio();
            MaybeStartBgm();
        }
#endif
        var clip = ClipFor(clipName);
        if (clip == null) return;
        // 正常路径池已随预合成建好；未预热就触发时这里兜底现建
        var pool = EnsurePool(clipName, clip);
        int idx = _poolIdx[clipName] % pool.Length;
        _poolIdx[clipName] = idx + 1;
        pool[idx].volume = SfxVol;
        pool[idx].Stop();
        pool[idx].Play();
    }

    /// <summary>取（或首次建）某种音效的 3 源池。预热时随预合成
    /// 同帧建好，首次 Play 只轮换取源不再现建对象。</summary>
    AudioSource[] EnsurePool(string clipName, AudioClip clip)
    {
        AudioSource[] pool;
        if (_pools.TryGetValue(clipName, out pool)) return pool;
        pool = new AudioSource[PoolSize];
        for (int i = 0; i < PoolSize; i++)
        {
            var go = new GameObject("Sfx_" + clipName + "_" + i);
            go.transform.SetParent(transform, false);
            pool[i] = go.AddComponent<AudioSource>();
            pool[i].clip = clip;
            pool[i].volume = SfxVol;
            pool[i].playOnAwake = false;
        }
        _pools[clipName] = pool;
        _poolIdx[clipName] = 0;
        return pool;
    }

    /// <summary>取（或首次合成并缓存）某种音效的波形。合成参数与
    /// sound.gd _stream_for 逐项一致。</summary>
    AudioClip ClipFor(string clipName)
    {
        AudioClip cached;
        if (_clipCache.TryGetValue(clipName, out cached)) return cached;
        AudioClip clip = null;
        switch (clipName)
        {
            case "fx_plate": case "fx_blast": case "fx_rocket":
                clip = ImpactSound(clipName); break;
            case "click":
                clip = Tone(clipName, new[] { new[] { 880.0, 0.05 } }, 0.25, "sine"); break;
            case "error":
                clip = Tone(clipName, new[] { new[] { 220.0, 0.10 }, new[] { 185.0, 0.14 } }, 0.30, "square_soft"); break;
            case "play_cards":
                clip = Noise(clipName, 0.12, 0.35, 0.35); break;
            case "play_cards_tone":
                clip = Tone(clipName, new[] { new[] { 520.0, 0.06 } }, 0.15, "sine"); break;
            case "pass":
                clip = Tone(clipName, new[] { new[] { 120.0, 0.16 } }, 0.55, "knock"); break;
            case "sflush":
                clip = Tone(clipName, new[] { new[] { 659.25, 0.10 }, new[] { 783.99, 0.10 },
                    new[] { 987.77, 0.10 }, new[] { 1318.5, 0.28 } }, 0.30, "sine"); break;
            case "sflush_noise":
                clip = Noise(clipName, 0.35, 0.10, 0.6); break;
            case "straight":
                clip = Tone(clipName, new[] { new[] { 523.25, 0.07 }, new[] { 587.33, 0.07 },
                    new[] { 659.25, 0.07 }, new[] { 783.99, 0.07 }, new[] { 880.0, 0.16 } }, 0.22, "sine"); break;
            case "steel":
                clip = Tone(clipName, new[] { new[] { 1567.98, 0.16 }, new[] { 1174.66, 0.22 } }, 0.26, "square_soft"); break;
            case "steel_knock":
                clip = Tone(clipName, new[] { new[] { 140.0, 0.18 } }, 0.40, "knock"); break;
            case "pair_seq":
                clip = Tone(clipName, new[] { new[] { 587.33, 0.10 }, new[] { 0.0, 0.05 },
                    new[] { 739.99, 0.10 }, new[] { 0.0, 0.05 }, new[] { 880.0, 0.20 } }, 0.26, "sine"); break;
            case "win":
                clip = Tone(clipName, new[] { new[] { 523.25, 0.14 }, new[] { 659.25, 0.14 },
                    new[] { 783.99, 0.14 }, new[] { 1046.5, 0.30 } }, 0.32, "sine"); break;
            case "lose":
                clip = Tone(clipName, new[] { new[] { 392.0, 0.18 }, new[] { 329.63, 0.18 },
                    new[] { 261.63, 0.34 } }, 0.30, "sine"); break;
            case "alarm":
                clip = Tone(clipName, new[] { new[] { 988.0, 0.10 }, new[] { 0.0, 0.07 },
                    new[] { 988.0, 0.10 }, new[] { 0.0, 0.07 }, new[] { 988.0, 0.13 } }, 0.26, "sine"); break;
            case "emote0": // 👍 点赞：上行双音
                clip = Tone(clipName, new[] { new[] { 880.0, 0.09 }, new[] { 1318.5, 0.20 } }, 0.28, "sine"); break;
            case "emote1": // 😂 大笑：四连短跳
                clip = Tone(clipName, new[] { new[] { 659.25, 0.07 }, new[] { 880.0, 0.07 }, new[] { 659.25, 0.07 }, new[] { 1046.5, 0.16 } }, 0.28, "sine"); break;
            case "emote2": // 😡 生气：低频方波鸣
                clip = Tone(clipName, new[] { new[] { 164.8, 0.16 }, new[] { 130.8, 0.24 } }, 0.30, "square_soft"); break;
            case "emote3": // 🎉 庆祝：琶音上行（另叠 sflush_noise）
                clip = Tone(clipName, new[] { new[] { 523.25, 0.08 }, new[] { 659.25, 0.08 }, new[] { 783.99, 0.08 }, new[] { 1046.5, 0.08 }, new[] { 1318.5, 0.24 } }, 0.30, "sine"); break;
            case "emote4": // 😭 大哭：下滑三音
                clip = Tone(clipName, new[] { new[] { 587.33, 0.16 }, new[] { 466.16, 0.16 }, new[] { 349.23, 0.30 } }, 0.26, "sine"); break;
            case "emote5": // 🤔 思考：两声轻敲带停顿
                clip = Tone(clipName, new[] { new[] { 440.0, 0.10 }, new[] { 0.0, 0.09 }, new[] { 440.0, 0.16 } }, 0.24, "sine"); break;
            case "deal_whoosh":
                clip = Noise(clipName, 0.11, 0.13, 0.16); break;
            case "deal_land":
                clip = Noise(clipName, 0.045, 0.12, 0.55); break;
            default:
                if (clipName.StartsWith("bomb_noise"))
                {
                    int n = Mathf.Clamp(ParseSuffix(clipName, "bomb_noise"), 4, 10);
                    clip = Noise(clipName, 0.5 + (n - 4) * 0.03, 0.45, 0.08);
                }
                else if (clipName.StartsWith("bomb"))
                {
                    int n = Mathf.Clamp(ParseSuffix(clipName, "bomb"), 4, 10);
                    clip = Tone(clipName, new[] { new[] { 70.0, 0.55 + (n - 4) * 0.03 } }, 0.65, "rumble");
                }
                break;
        }
        if (clip != null) _clipCache[clipName] = clip;
        return clip;
    }

    static int ParseSuffix(string s, string prefix)
    {
        int v;
        return int.TryParse(s.Substring(prefix.Length), out v) ? v : 4;
    }

    /// <summary>freqs: [[频率Hz, 时长秒], ...]，频率 0 为休止。
    /// wave 同 iOS 四种：sine/knock/square_soft/rumble。公式与
    /// sound.gd _tone 一致（attack 8ms、衰减迭代乘法等），输出
    /// float 采样（Godot 版 16-bit，听感等价）。</summary>
    static AudioClip Tone(string clipName, double[][] freqs, double volume, string wave)
    {
        int total = 0;
        foreach (var pair in freqs) total += (int)(pair[1] * SampleRate);
        var data = new float[total];
        int offset = 0;
        double attackSamples = 0.008 * SampleRate; // attack 8ms，同 iOS
        int waveCode = wave == "square_soft" ? 1 : (wave == "rumble" ? 2 : 0);
        foreach (var pair in freqs)
        {
            double freq = pair[0], dur = pair[1];
            int count = (int)(dur * SampleRate);
            if (freq <= 0.0) { offset += count; continue; } // 休止段保持全零
            double decayStep;
            if (wave == "knock") decayStep = Math.Exp(-28.0 / SampleRate);
            else if (waveCode == 2) decayStep = Math.Exp(-4.5 / SampleRate);
            else decayStep = Math.Exp(-2.2 / (dur * SampleRate));
            double decay = 1.0;
            double phaseStep = 2.0 * Math.PI * freq / SampleRate;
            for (int n = 0; n < count; n++)
            {
                double attack = n >= attackSamples ? 1.0 : n / attackSamples;
                double v;
                if (waveCode == 0)
                {
                    v = Math.Sin(phaseStep * n);
                }
                else if (waveCode == 1)
                {
                    double s = Math.Sin(phaseStep * n);
                    v = 1.9 * s - 1.2 * s * s * s; // = sin + 0.3*sin(3x)
                }
                else
                {
                    double t = (double)n / SampleRate;
                    double sweep = freq * (1.0 - 0.45 * t / dur);
                    v = Math.Sin(2.0 * Math.PI * sweep * t)
                        + 0.5 * Math.Sin(Math.PI * sweep * t);
                }
                data[offset++] = (float)Clamp(v * attack * decay * volume, -1.0, 1.0);
                decay *= decayStep;
            }
        }
        return MakeClip(clipName, data);
    }

    /// <summary>低通白噪声，包络与增益同 iOS makeNoiseData。随机源用
    /// 固定种子 xorshift32（与 sound.gd 一致，每次启动波形相同）。</summary>
    static AudioClip Noise(string clipName, double duration, double volume, double lowpass)
    {
        int count = (int)(duration * SampleRate);
        var data = new float[count];
        double ampScale = volume * 2.2;
        double attackSamples = 0.012 * SampleRate;
        double envStep = Math.Exp(-3.2 / (duration * SampleRate));
        double env = 1.0, last = 0.0;
        uint seed = 0x2545F491;
        for (int n = 0; n < count; n++)
        {
            seed ^= seed << 13;
            seed ^= seed >> 17;
            seed ^= seed << 5;
            double white = ((int)(seed % 20001) - 10000) / 10000.0;
            last += lowpass * (white - last);
            double attack = n >= attackSamples ? 1.0 : n / attackSamples;
            data[n] = (float)Clamp(last * attack * env * ampScale, -1.0, 1.0);
            env *= envStep;
        }
        return MakeClip(clipName, data);
    }

    static double Clamp(double v, double lo, double hi)
    {
        return v < lo ? lo : (v > hi ? hi : v);
    }

    static AudioClip MakeClip(string clipName, float[] data)
    {
        var clip = AudioClip.Create(clipName, Math.Max(data.Length, 1), 1, SampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    // ---------- 人物语音（排队串行） ----------

    /// <summary>提前启动语音分帧加载（StartBgm 已自动调用；也可在进
    /// 首页/开局动画等空闲时机手动调用）。重复调用无副作用。</summary>
    public void PreloadVoice()
    {
        // 音效关时不启动（SetSfx(true) 时补启动）；已启动后关音效
        // 则由 LoadVoiceText/Update 的 SfxOn 门暂停推进。
        if (_voiceState != 0 || !SfxOn) return;
        _voiceState = 1;
        StartCoroutine(LoadVoiceText());
    }

    // 语音表异步加载：LoadAsync 后台读 3.1MB，首帧不再同步
    // Resources.Load + 取文本 + 切块叠在一帧。读完再隔一帧才
    // 取 .text（UTF-8 解码整表）并切 16 小块，之后 Update
    // 每帧解析一块。切块失败只置标志，整表回退放到下一帧。
    IEnumerator LoadVoiceText()
    {
        // 先让出一帧：Awake 里启动时 Main 还没把音效开关同步进来，
        // 等一帧后按真实 SfxOn 决定是否连异步读表都先不做。
        yield return null;
        while (!SfxOn) yield return null;
        // 热更新语音表优先（已校验落盘），失败回退内置
        string hotVoice = Main.HotfixFilePath("VoiceData.json");
        if (hotVoice != null)
        {
            try
            {
                _voiceText = System.IO.File.ReadAllText(hotVoice);
                Main.RunLog(Main.LOG_VOICE, "语音表走热更新版");
            }
            catch (System.Exception) { _voiceText = ""; }
        }
        if (string.IsNullOrEmpty(_voiceText))
        {
            var req = Resources.LoadAsync<TextAsset>("VoiceData");
            yield return req;
            yield return null; // 与加载完成帧错开
            while (!SfxOn) yield return null; // 关音效期间不做重活
            var asset = req.asset as TextAsset;
            _voiceText = asset != null ? asset.text : "";
            if (asset != null) Resources.UnloadAsset(asset); // 原文已拷出，释放资产副本
        }
        if (string.IsNullOrEmpty(_voiceText))
        {
            _voiceState = 3;
            _voiceQueue.Clear();
            Debug.LogWarning("GuandanSound: VoiceData.json 缺失或为空，语音静默降级");
            yield break;
        }
        var chunks = SplitVoiceChunks(_voiceText);
        if (chunks.Count == 0)
        {
            _voiceFallbackPending = true; // Update 下一帧整表解析
            yield break;
        }
        _voiceData = new List<Dictionary<string, object>>();
        for (int i = 0; i < 4; i++)
            _voiceData.Add(new Dictionary<string, object>());
        foreach (var c in chunks) _voiceChunks.Enqueue(c);
    }

    /// <summary>播一句人物语音。seat 为座位 0..3，key 为 VoiceData 键
    /// （如 "buchu"、"zha6"、"tonghuashun"）。说话人在入队时按当前
    /// 映射定格，排队期间换映射不影响已入队句。</summary>
    public void Speak(int seat, string key)
    {
        if (seat < 0 || seat > 3) return;
        SpeakSpeaker(_speakers[seat], key);
    }

    /// <summary>按说话人组直接播（观战短语无座位时用）。</summary>
    public void SpeakSpeaker(int speaker, string key)
    {
        if (!SfxOn || speaker < 0 || speaker > 3
            || string.IsNullOrEmpty(key)) return;
        // CG 启动门期间只播 CG 配乐：对局语音直接丢弃
        // 不排队（热更新重启自动回座时原房间还在打，
        // 门内听见报牌即此因），进首页后新语音照常。
        if (BgmGateHold) return;
        EnsurePlayers();
        Main.RunLog(Main.LOG_VOICE, "触发 speaker=" + speaker
            + " key=" + key + " 队列=" + _voiceQueue.Count);
        _voiceQueue.Enqueue(new KeyValuePair<int, string>(speaker, key));
        while (_voiceQueue.Count > VoiceQueueMax) _voiceQueue.Dequeue();
        if (_voiceState == 0) PreloadVoice(); // 只启动分帧加载，本帧不解析
        else if (_voiceState == 2) PumpVoice();
        // 加载中：解析完成后 VoiceParseStep 会续播；失败则静默丢弃
    }

    /// <summary>人物语音队列还剩多少秒播完（正在播的一条剩余 +
    /// 排队各条标注时长 + 未缓存条的解码间隔估算）。AI 出牌
    /// 自适应节奏用：上一家台词没报完，下一家先等。音效关/
    /// 语音音量 0/语音加载失败时返回 0，不拖慢对局；语音表
    /// 还在分帧解析时按每条约 0.95 秒估（448 条中位数）。</summary>
    public float VoiceRemainingSeconds()
    {
        if (!SfxOn || VoiceVol <= 0.001f || _voiceState == 3)
            return 0f;
        float total = 0f;
        if (_voicePlaying)
        {
            if (_voicePlayer != null && _voicePlayer.isPlaying
                && _voicePlayer.clip != null)
                total += Mathf.Max(0f,
                    _voicePlayer.clip.length - _voicePlayer.time);
            else
                // 还在解码未开播：整条时长都算剩余（略高估，
                // 到期时 Main 还会按实际队列复查放行）
                total += VoiceSeconds(_voiceCurSpeaker, _voiceCurKey);
        }
        foreach (var item in _voiceQueue)
        {
            total += VoiceSeconds(item.Key, item.Value);
            if (!_voiceClipCache.ContainsKey(item.Key + ":" + item.Value))
                total += 0.35f; // 未缓存条解码间隔（日志实测约0.3-0.5s）
        }
        return total;
    }

    float VoiceSeconds(int speaker, string key)
    {
        if (_voiceState != 2) return 0.95f; // 表未解析完，按中位数估
        return VoiceMs(speaker, key) / 1000f * 1.15f + 0.10f;
    }

    void PumpVoice()
    {
        if (_voicePlaying || _voiceQueue.Count == 0 || _voiceState != 2) return;
        var item = _voiceQueue.Dequeue();
        if (!SfxOn) { _voiceQueue.Clear(); return; }
        _voicePlaying = true;
        _voiceCurSpeaker = item.Key;
        _voiceCurKey = item.Value;
        int gen = ++_voiceGen;
        StartCoroutine(PlayVoiceItem(item.Key, item.Value, gen));
    }

    IEnumerator PlayVoiceItem(int speaker, string key, int gen)
    {
        AudioClip clip = null;
        yield return LoadVoiceClip(speaker, key, c => clip = c);
        if (gen != _voiceGen) yield break; // 已被看门狗/关音效作废
        if (!SfxOn)
        {
            // 播放前复查：解码期间关了音效，这条不播、队列清掉
            _voiceQueue.Clear();
            _voicePlaying = false;
            yield break;
        }
        if (clip == null)
        {
            Main.RunLog(Main.LOG_VOICE, "播放失败 speaker=" + speaker
                + " key=" + key);
            // 缺失/解码失败：跳过，继续下一条
            _voicePlaying = false;
            PumpVoice();
            yield break;
        }
        _voicePlayer.clip = clip;
        _voicePlayer.Play();
        Main.RunLog(Main.LOG_VOICE, "播放 speaker=" + speaker
            + " key=" + key + " 队列=" + _voiceQueue.Count);
        // 看门狗：按标注时长+1.5s 跳过续播（解码异常/信号丢失时）
        float deadline = Time.realtimeSinceStartup + VoiceMs(speaker, key) / 1000f + 1.5f;
        while (_voicePlayer.isPlaying && Time.realtimeSinceStartup < deadline)
            yield return null;
        if (gen == _voiceGen && _voicePlaying)
        {
            _voicePlaying = false;
            _voiceGen++; // 作废本条看门狗
            PumpVoice();
        }
    }

    int VoiceMs(int speaker, string key)
    {
        if (_voiceData != null && speaker >= 0 && speaker < _voiceData.Count)
        {
            object entryObj;
            if (_voiceData[speaker].TryGetValue(key, out entryObj))
            {
                var entry = entryObj as List<object>;
                if (entry != null && entry.Count >= 2)
                    return (int)Convert.ToDouble(entry[1]);
            }
        }
        return 600;
    }

    /// <summary>取一条语音 clip：缓存命中直接用；未命中 base64 落临时
    /// 文件后 UnityWebRequest 解 MP3，入缓存（FIFO 上限 VoiceCacheMax）。
    /// 失败回调 null，调用方跳过。</summary>
    IEnumerator LoadVoiceClip(int speaker, string key, Action<AudioClip> done)
    {
        string cacheKey = speaker + ":" + key;
        AudioClip cached;
        if (_voiceClipCache.TryGetValue(cacheKey, out cached)) { done(cached); yield break; }
        float decodeT0 = Time.realtimeSinceStartup;
        string b64 = null;
        if (_voiceData != null && speaker >= 0 && speaker < _voiceData.Count)
        {
            object entryObj;
            if (_voiceData[speaker].TryGetValue(key, out entryObj))
            {
                var entry = entryObj as List<object>;
                if (entry != null && entry.Count >= 1) b64 = entry[0] as string;
            }
        }
        if (string.IsNullOrEmpty(b64)) { done(null); yield break; }

        // 网页版虚拟文件系统 file:// 解不了 MP3：改 data URI 内存解码
        string url;
        if (Application.platform == RuntimePlatform.WebGLPlayer)
        {
            url = "data:audio/mpeg;base64," + b64;
        }
        else
        {
            // base64 解码+落盘走后台线程：原在主线程同步做，
            // 预解码每条在首页帧上叠加（20:19 日志解码
            // 26-46ms 与首页尖峰串同时段）。协程只轮询完成。
            string dir = Path.Combine(
                Application.temporaryCachePath, "voice");
            string path = Path.Combine(dir,
                speaker + "_" + key + ".mp3");
            bool writeOk = false;
            var writeTask = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    byte[] raw = Convert.FromBase64String(b64);
                    if (raw.Length == 0) return;
                    Directory.CreateDirectory(dir);
                    if (!File.Exists(path)
                        || new FileInfo(path).Length != raw.Length)
                        File.WriteAllBytes(path, raw);
                    writeOk = true;
                }
                catch (Exception) { writeOk = false; }
            });
            while (!writeTask.IsCompleted) yield return null;
            if (!writeOk) { done(null); yield break; }
            url = "file://" + path;
        }

        using (var req = UnityWebRequestMultimedia.GetAudioClip(
                   url, AudioType.MPEG))
        {
            // 压缩态缓存：不整条解成 PCM 占主线程/内存，
            // 播放时音频线程边播边解。预解码 360 条只剩
            // 读文件+建 clip，首页不再被解码尖峰打。
            var handler = req.downloadHandler
                as DownloadHandlerAudioClip;
            if (handler != null) handler.compressed = true;
            // 解码看门狗：本地文件解 MP3 正常远小于 1 秒，5 秒未
            // 完成视为卡死，Abort 后跳过本条，免得语音队列永久堵住
            req.timeout = 5;
            var op = req.SendWebRequest();
            float decodeDeadline = Time.realtimeSinceStartup + 5f;
            while (!op.isDone && Time.realtimeSinceStartup < decodeDeadline)
                yield return null;
            if (!op.isDone)
            {
                req.Abort();
                done(null);
                yield break;
            }
            if (req.result != UnityWebRequest.Result.Success)
            {
                done(null);
                yield break;
            }
            var clip = DownloadHandlerAudioClip.GetContent(req);
            if (clip == null) { done(null); yield break; }
            // 预解码与按需播放可能同时解同一条：后到者丢弃自己
            // 这份、用已入缓存的，避免缓存顺序表出现重复条目
            // （钉住条目重复入表会白占上限且永不淘汰）。
            AudioClip existing;
            if (_voiceClipCache.TryGetValue(cacheKey, out existing))
            {
                Destroy(clip);
                done(existing);
                yield break;
            }
            clip.name = cacheKey;
            _voiceClipCache[cacheKey] = clip;
            _voiceCacheOrder.AddLast(cacheKey);
            // FIFO 淘汰最旧的非钉住条目：预解码高频条钉住不淘汰，
            // 否则 360 条预解码会把先解的（最高频）挤出 384 上限
            // 之外的轮换区。全部钉住时停（上限已按 360+24 定，
            // 正常不会走到）。
            while (_voiceCacheOrder.Count > VoiceCacheMax)
            {
                var node = _voiceCacheOrder.First;
                while (node != null && _voicePinned.Contains(node.Value))
                    node = node.Next;
                if (node == null) break;
                string old = node.Value;
                _voiceCacheOrder.Remove(node);
                AudioClip oldClip;
                if (_voiceClipCache.TryGetValue(old, out oldClip))
                {
                    _voiceClipCache.Remove(old);
                    if (oldClip != null && oldClip != clip) Destroy(oldClip);
                }
            }
            float decodeMs = (Time.realtimeSinceStartup
                - decodeT0) * 1000f;
            if (decodeMs > 20f)
                Main.RunLog(Main.LOG_VOICE, "解码耗时 speaker="
                    + speaker + " key=" + key + " "
                    + decodeMs.ToString("0") + "ms");
            done(clip);
        }
    }

    // 高频键四说话人全预解码，按开局出现频率排序（越靠前越先解）：
    // 开局招呼/进贡 → 不出台词 → 单张 → 对子 → 压牌台词 → 三张/
    // 三带二 → 牌型名 → 炸弹张数 → 剩几张/出完/头游 → 快捷短语
    // → 接风。低频台词（催促/嘲讽/结算等）仍按需解码+缓存。
    // 共 90 键×4=360 条，全部钉住防 FIFO 淘汰（缓存上限 384，
    // 余 24 条给按需条轮换）。键已逐一核对 VoiceData 四组都存在；
    // 对子/三张的大小王走 sDW/sXW（无 pDW/tDW 等键），已含在单张段。
    // 音效关时不入队，SetSfx(true) 时补入队；只入队一次。
    void QueueVoicePredecode()
    {
        if (_voicePredecodeQueued || !SfxOn) return;
        _voicePredecodeQueued = true;
        string[] keys =
        {
            // 开局：招呼（首回合）+ 进贡/抗贡（出牌前）
            "greet1", "greet2", "greet3", "greet4",
            "trib1", "trib2", "kang",
            // 不出：每轮必现
            "buchu", "guo", "yaobuqi", "guanbushang",
            "guole", "bugen", "passx1", "passx2", "passx3",
            // 单张 s2-sA + 小王/大王
            "s2", "s3", "s4", "s5", "s6", "s7", "s8",
            "s9", "s10", "sJ", "sQ", "sK", "sA", "sXW", "sDW",
            // 对子 p2-pA
            "p2", "p3", "p4", "p5", "p6", "p7", "p8",
            "p9", "p10", "pJ", "pQ", "pK", "pA",
            // 压牌台词
            "dani", "yashang", "guanshang",
            "pressx1", "pressx2", "pressx3",
            // 三张 t2-tA + 三带二
            "t2", "t3", "t4", "t5", "t6", "t7", "t8",
            "t9", "t10", "tJ", "tQ", "tK", "tA", "sandaier",
            // 牌型名 + 炸弹张数（4 张最常见，往上递减）
            "shunzi", "liandui", "gangban", "tonghuashun", "zhadan",
            "zha4", "zha5", "zha6", "zha7", "zha8", "zha9", "zha10",
            // 残局：剩 3/2/1 张（先触发剩 3）+ 出完/头游
            "sheng3", "sheng2", "sheng1", "wochuwanle", "touyou",
            // 快捷短语（手动触发，时机不定，排在牌局必现之后）
            "emote6", "emote7", "emote8",
            "emote9", "emote10", "emote11",
            // 接风（中后期）
            "jiefeng", "jf1", "jf2",
        };
        foreach (string k in keys)
            for (int sp = 0; sp < 4; sp++)
            {
                _voicePinned.Add(sp + ":" + k);
                _voicePredecode.Enqueue(
                    new KeyValuePair<int, string>(sp, k));
            }
    }

    IEnumerator PredecodeVoice(int speaker, string key)
    {
        _voicePredecoding = true;
        yield return LoadVoiceClip(speaker, key, c => { });
        _voicePredecoding = false;
        _predecodeNextAt =
            Time.realtimeSinceStartup + 0.2f;
        _predecodedCount++;
        if (_predecodedCount % 60 == 0
            || _voicePredecode.Count == 0)
            Main.RunLog(Main.LOG_VOICE, "预解码进度 "
                + _predecodedCount + " 剩余="
                + _voicePredecode.Count);
    }

    // 分帧解析一步：每帧 parse 一小块并合并（同 sound.gd
    // _voice_parse_step）。返回本帧是否做了重活；语音表还在
    // LoadAsync 时返回 false，Update 转去预热音效不空转。
    bool VoiceParseStep()
    {
        if (_voiceFallbackPending)
        {
            _voiceFallbackPending = false;
            VoiceFallbackParse(); // 整表解析独占本帧，不与切块叠加
            return true;
        }
        if (_voiceChunks.Count == 0) return false; // 还在异步加载
        var item = _voiceChunks.Dequeue();
        var parsed = GuandanJson.Parse(item.Value) as Dictionary<string, object>;
        if (parsed != null)
        {
            foreach (var kv in parsed) _voiceData[item.Key][kv.Key] = kv.Value;
        }
        else
        {
            _voiceChunks.Clear();
            _voiceData = null;
            _voiceFallbackPending = true; // 下一帧整表回退
            return true;
        }
        if (_voiceChunks.Count == 0)
        {
            _voiceText = "";
            _voiceState = 2;
            QueueVoicePredecode();
            PumpVoice(); // 加载期间排队的语音现在开始播
        }
        return true;
    }

    /// <summary>切分/小块解析失败时的兜底：整表一次性解析（仅格式变化时走）。</summary>
    void VoiceFallbackParse()
    {
        var parsed = GuandanJson.Parse(_voiceText) as List<object>;
        _voiceText = "";
        if (parsed != null && parsed.Count == 4)
        {
            _voiceData = new List<Dictionary<string, object>>();
            foreach (var g in parsed)
                _voiceData.Add(g as Dictionary<string, object>
                               ?? new Dictionary<string, object>());
            _voiceState = 2;
            QueueVoicePredecode();
            PumpVoice();
        }
        else
        {
            _voiceState = 3;
            _voiceQueue.Clear();
            Debug.LogWarning("GuandanSound: VoiceData.json 解析失败，语音静默降级");
        }
    }

    /// <summary>把 [{...},{...},{...},{...}] 切成 16 个小块 (组下标,
    /// "{...}")，每组 4 块。依赖文件格式：紧凑 JSON、base64 值只含
    /// A-Za-z0-9+/=、键为字母数字，故 "},{" 只出现在组边界、
    /// "],\"" 只出现在条目边界。切分不合预期返回空，调用方回退整表
    /// 解析。（同 sound.gd _split_voice_chunks）</summary>
    static List<KeyValuePair<int, string>> SplitVoiceChunks(string text)
    {
        // 只记下标、不先把 4 组整段 Substring 拷出来（旧版组拷贝
        // + 小块拷贝等于整表多拷一遍），最后只拷 16 个小块本身。
        var result = new List<KeyValuePair<int, string>>();
        var groupStart = new List<int>(); // 每组 '{' 下标
        var groupEnd = new List<int>();   // 每组 '}' 下标（含）
        int start = text.IndexOf('{');
        if (start < 0) return result;
        while (true)
        {
            int boundary = text.IndexOf("},{", start, StringComparison.Ordinal);
            if (boundary < 0)
            {
                int last = text.LastIndexOf('}');
                if (last <= start) return new List<KeyValuePair<int, string>>();
                groupStart.Add(start);
                groupEnd.Add(last);
                break;
            }
            groupStart.Add(start);
            groupEnd.Add(boundary); // boundary 即 "},{" 中第一个 '}' 的下标
            start = boundary + 2;
        }
        if (groupStart.Count != 4) return new List<KeyValuePair<int, string>>();
        for (int speaker = 0; speaker < 4; speaker++)
        {
            int g0 = groupStart[speaker];
            int gLen = groupEnd[speaker] - g0 + 1;
            var cuts = new List<int>(); // 相对组首的切点（条目边界后）
            int pos = text.IndexOf("],\"", g0, gLen, StringComparison.Ordinal);
            while (pos >= 0)
            {
                cuts.Add(pos - g0 + 2);
                int next = pos + 3;
                if (next >= g0 + gLen) break;
                pos = text.IndexOf("],\"", next,
                    g0 + gLen - next, StringComparison.Ordinal);
            }
            if (cuts.Count < 3) return new List<KeyValuePair<int, string>>();
            var chosen = new List<int>();
            foreach (double q in new[] { 0.25, 0.5, 0.75 })
            {
                int target = (int)(gLen * q);
                int best = cuts[0];
                foreach (int c in cuts)
                    if (Math.Abs(c - target) < Math.Abs(best - target)) best = c;
                if (chosen.Count > 0 && best <= chosen[chosen.Count - 1])
                    return new List<KeyValuePair<int, string>>();
                chosen.Add(best);
            }
            int[] bounds = { 1, chosen[0], chosen[1], chosen[2], gLen - 1 };
            for (int i = 0; i < 4; i++)
            {
                string seg = text.Substring(
                    g0 + bounds[i], bounds[i + 1] - bounds[i]);
                if (seg.EndsWith(",")) seg = seg.Substring(0, seg.Length - 1);
                result.Add(new KeyValuePair<int, string>(speaker, "{" + seg + "}"));
            }
        }
        return result;
    }
}
