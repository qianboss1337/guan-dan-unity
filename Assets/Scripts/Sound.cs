// 「一起来掼蛋」声音系统（Unity 版），逐项移植 Godot 版 sound.gd
// （688 行，本身对照 iOS SoundManager.swift 合成参数与安卓 Sound.kt
// 队列上限/震动）。画面、参数、时序与现版一致，只换引擎 API：
//  · BGM：Resources/BGM.mp3，音量 0.40，循环；原生端进首页自动播，
//    WebGL 等首次手势 StartBgm()（浏览器自动播放策略）；切后台暂停、
//    回前台按开关恢复。
//  · 合成音效：采样率 22050 单声道，attack/衰减/低通噪声参数与
//    sound.gd 的 _tone/_noise 逐项一致（噪声同为固定种子 xorshift32，
//    波形与 Godot 版一致）；每种 3 个 AudioSource 池轮换；Setup 后
//    每帧预合成一种（发牌音优先），未预热先触发则当场合成并缓存。
//  · 人物语音：Resources/VoiceData.json（4 组说话人：0=男声1（己方）、1=男声2、
//    2=女声1、3=女声2；每条 [base64 MP3, 时长ms]，共 448 条，含快捷短语
//    emote6..emote11）。
//    懒加载 + 分帧解析（切 16 小块每帧一块，失败回退整表解析，
//    同 sound.gd）；单条按需解码：base64 落临时文件后用
//    UnityWebRequestMultimedia 解 MP3（Unity 无内存 MP3 解码 API），
//    缓存上限 256 条 LRU 淘汰；解析完空闲时按优先级预解码
//    常用句（不出/单张/对子/三张/常见牌型，4 组共 224 条）
//    入缓存，首播不再现解码；串行队列上限 24 条超限丢最旧，
//    一条播完才播下一条，另有 ms+1.5s 看门狗防卡死。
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
#if (UNITY_IOS || UNITY_WEBGL) && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif
using UnityEngine;
using UnityEngine.Networking;

public class GuandanSound : MonoBehaviour
{
    public const int SampleRate = 22050;
    public const int VoiceQueueMax = 24;   // 与安卓版一致，超限丢最旧
    public const int VoiceCacheMax = 256;
    public const int PoolSize = 3;         // 每种音效播放器池大小，同 iOS playPooled

    public bool SfxOn = true;
    public bool BgmOn = true;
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
    bool _bgmWasPlayingBeforeFocusLoss;
    bool _appInBackground; // 后台状态机，Focus/Pause 重复回调幂等
    // WebGL 专用：切后台后置位，回前台/下一次点击强制重播 BGM。
    // iOS Safari 切后台会把 AudioContext 置 interrupted，此时
    // AudioSource.isPlaying 可能仍为 true 却无声，靠 isPlaying
    // 判断「要不要恢复」不可靠，必须无条件 Stop+Play 一次。
    bool _webglBgmNeedsResume;
    float _webglWatchdogAt; // Update 看门狗节流（realtime）

#if UNITY_WEBGL && !UNITY_EDITOR
    // Assets/Plugins/WebGL/CopyText.jslib：resume AudioContext
    // 并挂 visibilitychange/pageshow/focus/手势监听。
    [DllImport("__Internal")]
    static extern void YiQiLaiGuanDanResumeAudio();
    // document.hidden（1=页面在后台）。不要用 Application.isFocused
    // 判前后台：iOS Safari 网页版 canvas 没拿到焦点时它长期为
    // false，第三版拿它当硬门槛导致恢复路径全被挡死、直接无声。
    [DllImport("__Internal")]
    static extern int YiQiLaiGuanDanIsHidden();
    // AudioContext 状态：1=running，0=suspended/interrupted，
    // -1=拿不到上下文（未知，不拦截旧路径）。
    [DllImport("__Internal")]
    static extern int YiQiLaiGuanDanAudioRunning();

    // 上下文没 running 时绝不能对 AudioSource 做 Stop/Play/Pause：
    // Unity WebGL 会把这些操作排进 soundsPendingContextResume，
    // 恢复时旧的 stop 条目会把刚恢复的 BGM 杀掉，C# 侧却以为
    // 还在播（isPlaying=true），看门狗永不再救——切主屏幕回来
    // 彻底无声就是这么来的。未知状态（-1）不拦截，避免误杀。
    static bool WebglAudioRunning()
    {
        return YiQiLaiGuanDanAudioRunning() != 0;
    }
    int _webglSfxPending; // 等上下文恢复的音效协程数，防堆积爆发
#endif

    readonly Dictionary<string, AudioClip> _clipCache = new Dictionary<string, AudioClip>();
    readonly Dictionary<string, AudioSource[]> _pools = new Dictionary<string, AudioSource[]>();
    readonly Dictionary<string, int> _poolIdx = new Dictionary<string, int>();
    readonly Queue<string> _prewarmQueue = new Queue<string>();
    float _lastAlarmTime = -1000f;

    AudioSource _voicePlayer;
    readonly Queue<KeyValuePair<int, string>> _voiceQueue =
        new Queue<KeyValuePair<int, string>>(); // (speaker, key)
    bool _voicePlaying;
    int _voiceGen;                          // 看门狗代次，防旧定时器误杀新一条
    int _voiceState;                        // 0未加载 1加载中(分帧) 2已加载 3失败
    List<Dictionary<string, object>> _voiceData; // 4 组: key→[base64, ms]
    readonly Queue<KeyValuePair<int, string>> _voiceChunks =
        new Queue<KeyValuePair<int, string>>();  // 待解析小块 (组下标, JSON文本)
    string _voiceText = "";                 // 解析完成前保留原文，供失败时整表回退
    readonly Dictionary<string, AudioClip> _voiceClipCache =
        new Dictionary<string, AudioClip>();
    // LRU 顺序（旧→新）：命中移到尾，预解的常用句不会被
    // 后续生僻句挤掉；上限 VoiceCacheMax。
    readonly List<string> _voiceCacheOrder = new List<string>();
    // 在途解码去重：预解与首播撞同一句时等同一份，不重复解
    readonly HashSet<string> _voiceDecoding = new HashSet<string>();
    bool _voicePredecodeStarted;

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
                "play_cards_tone", "pass", "error", "bomb4", "bomb_noise4",
                "sflush", "sflush_noise", "straight", "steel", "steel_knock",
                "pair_seq", "win", "lose", "alarm",
                "emote0", "emote1", "emote2", "emote3",
                "emote4", "emote5",
                // 炸弹各张数也提前合成，避免首个大炸弹在出牌帧现合成
                "bomb5", "bomb_noise5", "bomb6", "bomb_noise6",
                "bomb7", "bomb_noise7", "bomb8", "bomb_noise8",
                "bomb9", "bomb_noise9", "bomb10", "bomb_noise10",
            }) _prewarmQueue.Enqueue(n);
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
        var req = Resources.LoadAsync<AudioClip>("BGM");
        yield return req;
        _bgmClip = req.asset as AudioClip;
        if (_bgmClip != null)
        {
            _bgmPlayer.clip = _bgmClip;
            MaybeStartBgm();
        }
        // 缺失则静默降级
    }

    void Update()
    {
        // 每帧最多做一件重活：先推进语音分帧解析，其次预热一种音效
        if (_voiceState == 1) VoiceParseStep();
        else if (_prewarmQueue.Count > 0) ClipFor(_prewarmQueue.Dequeue());
#if UNITY_WEBGL && !UNITY_EDITOR
        WebglAudioWatchdog();
#endif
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
        if (YiQiLaiGuanDanIsHidden() != 0) return; // 还在后台，别偷播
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
        YiQiLaiGuanDanResumeAudio();
        if (!WebglAudioRunning())
        {
            // 上下文还没恢复（iOS interrupted 常要等下一次手势）：
            // 只 resume、保留待恢复标记，绝不在此时 Stop/Play，
            // 否则毒化 Unity 待恢复队列（见 WebglAudioRunning）。
            if (BgmOn && _gestureUnlocked) _webglBgmNeedsResume = true;
            return;
        }
        // 用户关了 BGM/音效时，Unity 待恢复队列可能在上下文恢复
        // 瞬间把后台前在播的 BGM/语音自动续上，这里当场停掉。
        if (!BgmOn && _bgmPlayer != null && _bgmPlayer.isPlaying)
            _bgmPlayer.Stop();
        if (!SfxOn && _voicePlayer != null && _voicePlayer.isPlaying)
            _voicePlayer.Stop();
        if (!BgmOn || !_gestureUnlocked || _bgmClip == null) return;
        EnsurePlayers();
        if (_bgmPlayer.clip == null) _bgmPlayer.clip = _bgmClip;
        if (_webglBgmNeedsResume)
        {
            _webglBgmNeedsResume = false;
            YiQiLaiGuanDanResumeAudio();
            _bgmPlayer.Stop();
            _bgmPlayer.Play();
        }
        else if (!_bgmPlayer.isPlaying)
        {
            YiQiLaiGuanDanResumeAudio();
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
        if (YiQiLaiGuanDanIsHidden() != 0)
        { _webglBgmNeedsResume = true; return; }
        _appInBackground = false;
        if (AudioListener.pause) AudioListener.pause = false;
        YiQiLaiGuanDanResumeAudio();
        if (!WebglAudioRunning())
        {
            // resume 是异步的，手势内也可能还没 running：保留标记
            // 等看门狗在 running 后重播，此时 Stop/Play 会毒化队列。
            _webglBgmNeedsResume = BgmOn;
            return;
        }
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
#if UNITY_WEBGL && !UNITY_EDITOR
            // 上下文已 interrupted 时 Unity 已自动暂停各通道，
            // 再 Pause 只会污染待恢复队列，跳过。
            if (_bgmWasPlayingBeforeFocusLoss && WebglAudioRunning())
                _bgmPlayer.Pause();
#else
            if (_bgmWasPlayingBeforeFocusLoss) _bgmPlayer.Pause();
#endif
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
            if (BgmOn && _bgmPlayer != null)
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
#if UNITY_WEBGL && !UNITY_EDITOR
            // 上下文未 running 时不 Pause（防毒化队列）；若恢复时
            // 被 Unity 自动续播，看门狗会因 BgmOn=false 当场 Stop。
            if (_bgmPlayer.isPlaying && WebglAudioRunning())
                _bgmPlayer.Pause();
#else
            if (_bgmPlayer.isPlaying) _bgmPlayer.Pause();
#endif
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
        YiQiLaiGuanDanResumeAudio(); // 首次手势解锁上下文
#endif
        MaybeStartBgm();
        PreloadVoice();
    }

    void MaybeStartBgm()
    {
        if (!BgmOn || !_gestureUnlocked || _bgmPlayer == null) return;
#if UNITY_WEBGL && !UNITY_EDITOR
        if (!WebglAudioRunning())
        {
            // 首次手势/回前台时上下文常还没 running，此时 Play
            // 会进待恢复队列并被旧 stop 杀掉；等看门狗补播。
            YiQiLaiGuanDanResumeAudio();
            _webglBgmNeedsResume = true;
            return;
        }
#endif
        if (_appInBackground) return; // 后台不偷播，回前台由 Focus 恢复
        if (_bgmClip == null) return; // 等 LoadBgm 完成再开播
        if (_bgmPlayer.clip == null) _bgmPlayer.clip = _bgmClip;
        if (!_bgmPlayer.isPlaying) _bgmPlayer.Play();
    }

    public void SetSfx(bool on)
    {
        SfxOn = on;
        if (!on)
        {
            // 关音效：清排队语音，并停掉正在播/正在解码的一条
            // （代次作废，解码回来也不会再播，见 PlayVoiceItem 复查）
            _voiceQueue.Clear();
            if (_voicePlaying || (_voicePlayer != null && _voicePlayer.isPlaying))
            {
                _voiceGen++;
                _voicePlaying = false;
                if (_voicePlayer != null) _voicePlayer.Stop();
            }
        }
    }

    public void SetVib(bool on) { VibOn = on; }

    /// <summary>三项音量：
    /// 立即作用于正在播的 BGM/人物语音与已建音效池，之后新建的
    /// 播放器在 EnsurePlayers/Play 时按当前值设。</summary>
    public void SetVolumes(float bgm, float sfx, float voice)
    {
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
    public void Bomb(int count = 4)
    {
        int bucket = Mathf.Clamp(count, 4, 10);
        Play("bomb" + bucket);
        Play("bomb_noise" + bucket);
        Haptic(60);
    }

    /// <summary>同花顺：金色琶音上行 + 轻噪声。</summary>
    public void Sflush() { Play("sflush"); Play("sflush_noise"); }

    /// <summary>顺子：清风上行五音。</summary>
    public void Straight() { Play("straight"); }

    /// <summary>钢板：金属铿锵 + 敲击低音。</summary>
    public void Steel() { Play("steel"); Play("steel_knock"); }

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

#if UNITY_IOS && !UNITY_EDITOR
    // Assets/Plugins/iOS/Haptic.mm：UIImpactFeedbackGenerator 轻震，
    // 25ms light / 60ms medium（对齐 Godot vibrate_handheld）。
    [DllImport("__Internal")]
    static extern void YiQiLaiGuanDanHaptic(int durationMs);
#endif

    /// <summary>轻震动。安卓按毫秒震；iOS 走原生插件按时长分档轻震
    /// （25ms light、60ms medium）；桌面/WebGL 无效。</summary>
    public void Haptic(int durationMs = 25)
    {
        if (!VibOn) return;
#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var vibrator = activity.Call<AndroidJavaObject>(
                       "getSystemService", "vibrator"))
            {
                if (vibrator != null)
                    vibrator.Call("vibrate", (long)durationMs);
            }
        }
        catch (Exception) { /* 静默降级 */ }
#elif UNITY_IOS && !UNITY_EDITOR
        try { YiQiLaiGuanDanHaptic(durationMs); }
        catch (Exception) { /* 静默降级 */ }
#endif
    }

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
            YiQiLaiGuanDanResumeAudio();
            MaybeStartBgm();
        }
        if (!WebglAudioRunning())
        {
            // 上下文未恢复时直接 Play 会进待恢复队列，恢复时按
            // 错误时钟算偏移、短音效直接被跳过。等 running 后
            // 再播（最多等 1.5 秒、最多排 4 个，防恢复瞬间爆发）。
            if (_webglSfxPending < 4)
            {
                _webglSfxPending++;
                StartCoroutine(PlaySfxWhenRunning(clipName));
            }
            return;
        }
#endif
        PlayNow(clipName);
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    System.Collections.IEnumerator PlaySfxWhenRunning(string clipName)
    {
        float deadline = Time.realtimeSinceStartup + 1.5f;
        while (!WebglAudioRunning()
               && Time.realtimeSinceStartup < deadline)
            yield return null;
        _webglSfxPending--;
        if (SfxOn && WebglAudioRunning()
            && YiQiLaiGuanDanIsHidden() == 0)
            PlayNow(clipName);
    }
#endif

    void PlayNow(string clipName)
    {
        var clip = ClipFor(clipName);
        if (clip == null) return;
        AudioSource[] pool;
        if (!_pools.TryGetValue(clipName, out pool))
        {
            pool = new AudioSource[PoolSize];
            for (int i = 0; i < PoolSize; i++)
            {
                var go = new GameObject("Sfx_" + clipName + "_" + i);
                go.transform.SetParent(transform, false);
                pool[i] = go.AddComponent<AudioSource>();
                pool[i].clip = clip;
                pool[i].playOnAwake = false;
            }
            _pools[clipName] = pool;
            _poolIdx[clipName] = 0;
        }
        int idx = _poolIdx[clipName] % pool.Length;
        _poolIdx[clipName] = idx + 1;
        pool[idx].volume = SfxVol;
        pool[idx].Stop();
        pool[idx].Play();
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
        if (_voiceState != 0) return;
        _voiceState = 1; // 下一帧起分帧解析，不占当前帧（Update 推进）
    }

    public bool VoiceReady() { return _voiceState == 2; }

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
        EnsurePlayers();
        _voiceQueue.Enqueue(new KeyValuePair<int, string>(speaker, key));
        while (_voiceQueue.Count > VoiceQueueMax) _voiceQueue.Dequeue();
        if (_voiceState == 0) PreloadVoice(); // 只启动分帧加载，本帧不解析
        else if (_voiceState == 2) PumpVoice();
        // 加载中：解析完成后 VoiceParseStep 会续播；失败则静默丢弃
    }

    void PumpVoice()
    {
        if (_voicePlaying || _voiceQueue.Count == 0 || _voiceState != 2) return;
        var item = _voiceQueue.Dequeue();
        if (!SfxOn) { _voiceQueue.Clear(); return; }
        _voicePlaying = true;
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
            // 缺失/解码失败：跳过，继续下一条
            _voicePlaying = false;
            PumpVoice();
            yield break;
        }
#if UNITY_WEBGL && !UNITY_EDITOR
        // 上下文未恢复时 Play 会毒化待恢复队列且这句被跳过：
        // 等 running 再播，最多等 3 秒，超时跳过本句续下一条。
        if (!WebglAudioRunning())
        {
            YiQiLaiGuanDanResumeAudio();
            float waitDeadline = Time.realtimeSinceStartup + 3f;
            while (!WebglAudioRunning()
                   && Time.realtimeSinceStartup < waitDeadline)
            {
                if (gen != _voiceGen) yield break;
                yield return null;
            }
            if (gen != _voiceGen) yield break;
            if (!WebglAudioRunning() || !SfxOn)
            {
                _voicePlaying = false;
                PumpVoice();
                yield break;
            }
        }
#endif
        _voicePlayer.clip = clip;
        _voicePlayer.Play();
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
        if (_voiceClipCache.TryGetValue(cacheKey, out cached))
        {
            TouchVoiceCache(cacheKey);
            done(cached);
            yield break;
        }
        // 同一句正在解（预解/首播撞车）：等它入缓存后直接用
        while (_voiceDecoding.Contains(cacheKey))
        {
            yield return null;
            if (_voiceClipCache.TryGetValue(cacheKey, out cached))
            {
                TouchVoiceCache(cacheKey);
                done(cached);
                yield break;
            }
        }
        _voiceDecoding.Add(cacheKey);
        try
        {
            yield return LoadVoiceClipInner(speaker, key, done);
        }
        finally
        {
            _voiceDecoding.Remove(cacheKey);
        }
    }

    void TouchVoiceCache(string cacheKey)
    {
        _voiceCacheOrder.Remove(cacheKey);
        _voiceCacheOrder.Add(cacheKey);
    }

    IEnumerator LoadVoiceClipInner(int speaker, string key, Action<AudioClip> done)
    {
        string cacheKey = speaker + ":" + key;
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
        byte[] raw;
        try { raw = Convert.FromBase64String(b64); }
        catch (Exception) { done(null); yield break; }
        if (raw.Length == 0) { done(null); yield break; }

        // 网页版虚拟文件系统 file:// 解不了 MP3：改 data URI 内存解码
        string url;
        if (Application.platform == RuntimePlatform.WebGLPlayer)
        {
            url = "data:audio/mpeg;base64," + b64;
        }
        else
        {
            string path;
            try
            {
                string dir = Path.Combine(Application.temporaryCachePath, "voice");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, speaker + "_" + key + ".mp3");
                if (!File.Exists(path) || new FileInfo(path).Length != raw.Length)
                    File.WriteAllBytes(path, raw);
            }
            catch (Exception) { done(null); yield break; }
            url = "file://" + path;
        }

        using (var req = UnityWebRequestMultimedia.GetAudioClip(
                   url, AudioType.MPEG))
        {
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
            clip.name = cacheKey;
            _voiceClipCache[cacheKey] = clip;
            TouchVoiceCache(cacheKey);
            while (_voiceCacheOrder.Count > VoiceCacheMax)
            {
                // 淘汰最久未用；正在播的那条跳过（Destroy 会掐声）
                int victim = -1;
                for (int i = 0; i < _voiceCacheOrder.Count; i++)
                {
                    string cand = _voiceCacheOrder[i];
                    AudioClip candClip;
                    if (!_voiceClipCache.TryGetValue(cand, out candClip)
                        || candClip == null)
                    { victim = i; break; } // 失效条目直接清
                    if (candClip == clip) continue; // 刚入缓存这条不淘汰
                    if (_voicePlayer != null && _voicePlayer.isPlaying
                        && _voicePlayer.clip == candClip)
                        continue;
                    victim = i;
                    break;
                }
                if (victim < 0) break;
                string old = _voiceCacheOrder[victim];
                _voiceCacheOrder.RemoveAt(victim);
                AudioClip oldClip;
                if (_voiceClipCache.TryGetValue(old, out oldClip))
                {
                    _voiceClipCache.Remove(old);
                    if (oldClip != null && oldClip != clip) Destroy(oldClip);
                }
            }
            done(clip);
        }
    }

    // 语音预解缓存：数据解析完后空闲时逐条预解码常用句入
    // 缓存（每帧最多一条、语音播放/排队/后台/关音效时让路），
    // 首播直接命中，不再 base64+落文件+MP3 解码现等。
    // 优先级：不出类 > 单张/对子/三张点数 > 常见牌型播报；
    // 56 条×4 组=224 条 < 缓存上限 256，解码后约 19MB
    // （22050 单声道）。生僻台词仍按需解码、LRU 淘汰。
    void StartVoicePredecode()
    {
        if (_voicePredecodeStarted || _voiceState != 2) return;
        _voicePredecodeStarted = true;
        StartCoroutine(PredecodeVoiceCache());
    }

    IEnumerator PredecodeVoiceCache()
    {
        var keys = new List<string>
        {
            "buchu", "yaobuqi", "guanbushang", "guanshang",
        };
        string[] ranks =
            { "3", "4", "5", "6", "7", "8", "9", "10",
              "J", "Q", "K", "A", "2" };
        foreach (string r in ranks) keys.Add("s" + r);
        keys.Add("sXW");
        keys.Add("sDW");
        foreach (string r in ranks) keys.Add("p" + r);
        foreach (string r in ranks) keys.Add("t" + r);
        keys.AddRange(new[]
        {
            "shunzi", "liandui", "gangban", "sandaier",
            "tonghuashun", "tianwangzha",
            "zha4", "zha5", "zha6", "zha7", "zha8",
        });
        foreach (string key in keys)
        {
            for (int speaker = 0; speaker < 4; speaker++)
            {
                if (_voiceClipCache.ContainsKey(speaker + ":" + key))
                    continue;
                // 让路：有语音在播/排队、切后台、关音效时暂停预解
                while (_voicePlaying || _voiceQueue.Count > 0
                    || _appInBackground || !SfxOn)
                    yield return null;
                yield return LoadVoiceClip(speaker, key, c => { });
                yield return null; // 每帧最多解一条，不抢帧
            }
        }
    }

    /// <summary>分帧解析一步：首帧读文件并切块，之后每帧 parse 一小块
    /// 并合并（同 sound.gd _voice_parse_step）。</summary>
    void VoiceParseStep()
    {
        if (_voiceChunks.Count == 0 && _voiceData == null)
        {
            var asset = Resources.Load<TextAsset>("VoiceData");
            _voiceText = asset != null ? asset.text : "";
            if (string.IsNullOrEmpty(_voiceText))
            {
                _voiceState = 3;
                _voiceQueue.Clear();
                Debug.LogWarning("GuandanSound: VoiceData.json 缺失或为空，语音静默降级");
                return;
            }
            var chunks = SplitVoiceChunks(_voiceText);
            if (chunks.Count == 0)
            {
                VoiceFallbackParse();
            }
            else
            {
                _voiceData = new List<Dictionary<string, object>>();
                for (int i = 0; i < 4; i++)
                    _voiceData.Add(new Dictionary<string, object>());
                foreach (var c in chunks) _voiceChunks.Enqueue(c);
            }
            return;
        }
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
            VoiceFallbackParse();
            return;
        }
        if (_voiceChunks.Count == 0)
        {
            _voiceText = "";
            _voiceState = 2;
            PumpVoice(); // 加载期间排队的语音现在开始播
            StartVoicePredecode();
        }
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
            PumpVoice();
            StartVoicePredecode();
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
        var result = new List<KeyValuePair<int, string>>();
        var groups = new List<string>();
        int start = text.IndexOf('{');
        if (start < 0) return result;
        while (true)
        {
            int boundary = text.IndexOf("},{", start, StringComparison.Ordinal);
            if (boundary < 0)
            {
                int last = text.LastIndexOf('}');
                if (last <= start) return new List<KeyValuePair<int, string>>();
                groups.Add(text.Substring(start, last - start + 1));
                break;
            }
            groups.Add(text.Substring(start, boundary - start + 1));
            start = boundary + 2;
        }
        if (groups.Count != 4) return new List<KeyValuePair<int, string>>();
        for (int speaker = 0; speaker < 4; speaker++)
        {
            string group = groups[speaker];
            var cuts = new List<int>();
            int pos = group.IndexOf("],\"", StringComparison.Ordinal);
            while (pos >= 0)
            {
                cuts.Add(pos + 2);
                pos = group.IndexOf("],\"", pos + 3, StringComparison.Ordinal);
            }
            if (cuts.Count < 3) return new List<KeyValuePair<int, string>>();
            var chosen = new List<int>();
            foreach (double q in new[] { 0.25, 0.5, 0.75 })
            {
                int target = (int)(group.Length * q);
                int best = cuts[0];
                foreach (int c in cuts)
                    if (Math.Abs(c - target) < Math.Abs(best - target)) best = c;
                if (chosen.Count > 0 && best <= chosen[chosen.Count - 1])
                    return new List<KeyValuePair<int, string>>();
                chosen.Add(best);
            }
            int[] bounds = { 1, chosen[0], chosen[1], chosen[2], group.Length - 1 };
            for (int i = 0; i < 4; i++)
            {
                string seg = group.Substring(bounds[i], bounds[i + 1] - bounds[i]);
                if (seg.EndsWith(",")) seg = seg.Substring(0, seg.Length - 1);
                result.Add(new KeyValuePair<int, string>(speaker, "{" + seg + "}"));
            }
        }
        return result;
    }
}
