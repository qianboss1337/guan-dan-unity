// 「一起来掼蛋」Unity 局域网联机 UI + 快照驱动（Main 的 partial 分部）。
//
// 对照 Godot 版 project/scripts/main.gd 的联机页与 _net_* 一组逻辑移植：
//  · 大厅：围桌椭圆桌 + 上下左右四座位卡（对家上/右家右/左家左/
//    房主下，主机坐标）、4 空座虚线卡、房主每座「+ AI」/「移除」、
//    真人准备、满 4 座才能开始、手动输 IP:端口加入、昵称输入、
//    联机自测按钮、状态/错误一行。等待中关大厅 = 离开房间（照正式版）。
//  · 房主权威：本文件实现 IGuandanNetGame 全部回调（NetHostStart /
//    NetRemotePlay / NetRemotePass / NetSetTrustee / 断线重连 /
//    NetMakeSnapshot / NetApplySnapshot / NetRoomEnded /
//    NetLobbyChanged / Broadcast / HandCounts / 自测三件套），
//    传输与房间状态走 Lan.cs 的 GuandanLan，协议字段与 Godot
//    _net_make_snapshot 逐项一致，可与正式版/Godot 版同房混打。
//  · 快照驱动牌桌：客人按 yourSeat 旋转座位镜像手牌/桌面/计数/
//    名字头像/级牌/倒计时/气泡；发牌动画本地播满 2.82 秒，期间
//    到达的 playing 快照先挂起（pendingGuestSnapshot），播完再套用；
//    错过 dealing 快照的新局（手牌与四家计数都 ≥21）合成一帧
//    dealing 快照补播发牌。事件（event seq）与语音（voices seq）
//    去重后播音效/特效大字/人物语音，气泡按 bubble 字典同步。
//  · 客人只发意图：出牌/不出经 Main.cs 现有校验后走
//    GuestSendPlay/GuestSendPass，托管走 GuestSendTrustee，
//    本地不改牌局，等房主快照回显。房主侧远程真人回合不调度 AI，
//    等意图或 15 秒倒计时超时由房主代打（LanUpdate 里判）。
//  · 语音/气泡：出牌/不出/接风/压牌/炸弹嘲讽/剩张/头游/进贡抗贡/
//    开局招呼/催促/结算台词照 main.gd 的 _speak 池子，房主把语音
//    记入 recentNetVoices 随快照下发，客人按 seq 去重播放；本地
//    播放走 Sound.cs 的 GuandanSound（BGM 仍用 Main.cs 的
//    bgmSource，本文件把 GuandanSound 的 BGM 关掉防双播，音效/
//    震动开关每次使用前与设置同步）。
//
// ---------------------------------------------------------------
// 需要 Main.cs 配合的钩子（本文件只新建，不改 Main.cs；假设另一
// 任务已把 Main 改为 partial）。逐项如下，缺一处对应功能不通：
//
// 1) 类声明：Main.cs 保持 public partial class Main : MonoBehaviour
//    即可，IGuandanNetGame 已在本文件 partial 声明里带上；Main.cs
//    那边重复写 , IGuandanNetGame 也不冲突（partial 接口取并集）。
// 2) Awake() 末尾（BuildHome() 之后）：LanInit();
// 3) BuildHome() 局域网按钮回调：ShowToast(...) 改为 LanOpenLobby
//    （方法组或 () => LanOpenLobby() 均可）。
// 4) BuildOverlay() 分支加：else if (overlay == "lan") BuildLanLobby();
//    （屏幕翻转重建浮层时大厅不丢；BuildLanLobby 自带遮罩重绘。）
// 5) CloseOverlay() 开头加：
//      if (overlay == "lan") { LanCloseLobby(); return; }
//    末尾（state=="table" 刷新之后）加：LanAfterCloseOverlay();
//    （设置/规则盖住结算时，关浮层后补弹结算面板。）
// 6) Update() 里 time += dt; 之后加：LanUpdate(dt);
//    （挂起快照套用、房主远程超时、催促语音、浮层打开时联机
//    计时继续走——单机浮层暂停不变，联机照 Godot 不停表。）
//    发牌分支 UpdateDealing(dt) 改为 UpdateDealing(dt * LanDealSpeedFactor());
//    （自测发牌加速 4.7 倍。）
// 7) StartGame(string m) 开头加：LanPrepareSingleGame();
//    RestartRound() 开头加：if (LanInterceptRestart()) return;
//    NextRound() 开头加：if (LanInterceptNextRound()) return;
//    GoHome() 开头加：if (LanInterceptGoHome()) return;
//    （客人不能重开/下一局；回首页时房主解散、客人离开房间。）
// 8) StartRound(bool first) 末尾（RefreshTable() 之后）加：
//      LanOnStartRound();
//    （dealSeq 递增、清结算信息、房主广播 dealing 快照。）
// 9) FinishDeal() 开头加：if (LanGuestFinishDeal()) return;
//    进贡分支 RefreshTable() 之后加：LanOnTributeShown();
//    （客人发牌播完等快照不本地开打；房主进贡语音 + 广播。）
// 10) BeginTurn(int seat) 里 seat != 0 分支改为：
//       else if (!LanHostWaitsRemote(seat)) ScheduleAi(seat);
//     RefreshTable() 之前加：LanOnBeginTurn(seat);
//     （远程真人等意图不调度 AI；首回合招呼语音；房主广播。）
// 11) ScheduleAi(int seat) 的 aiTimer 赋值改为：
//       aiTimer = LanAdjustAiTimer(Mathf.Clamp(...原表达式...));
//     （自测思考时间压到 0.05 秒。）
// 12) PlayMine() 里 DoPlay(0, cards); 改为：
//       if (!LanGuestSendPlay(cards)) DoPlay(0, cards);
//     PassMine() 里 DoPass(0); 改为：
//       if (!LanGuestSendPass()) DoPass(0);
//     （校验照旧在本地做，客人校验通过只发意图。）
// 13) DoPlay 里 SetBubble(seat, bubble); 之后加：
//       LanOnPlay(seat, cards, info);
//     DoPass 里 SetBubble(seat, ...); 之后加：LanOnPass(seat);
//     （照 Godot 气泡文案覆盖、人物语音、音效、剩 10 张警报、
//     房主记录 event 供客人去重播放；广播在随后的 BeginTurn/
//     Settle 里发，event/voices 已在快照里。注意 DoPlay 里原有
//     Handheld.Vibrate() 保留，LanOnPlay 不再震，客人侧事件
//     处理里震。）
// 14) SetTrustee(bool on) 开头加：
//       if (LanInterceptSetTrustee(on)) return;
//     末尾 RefreshTable() 之后加：LanAfterSetTrustee();
//     （客人发托管意图；房主/单机点击音 + 房主广播。）
// 15) Settle() 末尾 RefreshTable() 之后加：LanOnSettle();
//     （结算信息 settlementInfo、结算语音、房主广播结算快照；
//     自测结算延迟压缩。）
// 16) OnTimeout() 开头加：if (netRole == "guest") return;
//     （客人倒计时只显示，超时由房主权威处理后广播。）
// 17) Update() 进贡分支 tributeT 到期处：
//       Clear(fxLayer);
//       if (!LanGuestTributeDone()) BeginTurn(pendingLeader);
//     （客人进贡面板播完只切到等待回合，不本地调度 AI；
//     pendingLeader 是房主坐标，客人不能用。）
//
// 可选（不做不影响联机）：把 BGM 迁到 GuandanSound 并删 Main.cs
// 的 bgmSource/StartBgm，届时去掉 LanSyncSound 里关 BGM 的一行。

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public partial class Main : IGuandanNetGame
{
    // ------------------------------------------------------------ 联机状态
    private GuandanLan lan;
    private GuandanSound lanSound;
    private string netRole = "none"; // none / host / guest
    private readonly List<int> netHumanSeats = new List<int>();
    private readonly List<int> netTrusteeSeats = new List<int>();
    private int netMySeat;
    private int netEventSeq;
    private Dictionary<string, object> lastNetEvent;
    private int netVoiceSeq;
    private readonly List<Dictionary<string, object>> recentNetVoices =
        new List<Dictionary<string, object>>();
    private Dictionary<string, object> settlementInfo;
    private int guestLastEventSeq;
    private int guestLastVoiceSeq;
    private int guestDealSeq = -1;
    private int dealSeqCounter;
    private Dictionary<string, object> pendingGuestSnapshot;
    private float guestDealStartedAt; // Time.realtimeSinceStartup
    private bool lanGuestDealWait;    // 客人发牌播完、等 playing 快照
    private readonly HashSet<int> guestAlarmSeats = new HashSet<int>();
    private readonly HashSet<int> lanAlarmSeats = new HashSet<int>();
    private bool netSelftestFast;
    private bool lanSettlementShown;
    private bool lanSettlementPending; // 设置/规则盖住时先挂起结算面板
    private bool lanGreetPending;      // 本局首回合招呼语音未播
    private int lanTurnSeq;
    private int lanUrgeTurn = -1;
    private readonly Dictionary<int, string> lastPassKey =
        new Dictionary<int, string>();

    // 大厅输入框（重建大厅时保留已输入文本）
    private InputField lanNickInput;
    private InputField lanIpInput;
    private string lanNickText = "";
    private string lanIpText = "";
    private static Sprite lanCrownSprite;

    // ------------------------------------------------------------ 初始化/声音
    private void LanInit()
    {
        if (lanSound == null)
        {
            lanSound = gameObject.AddComponent<GuandanSound>();
            lanSound.SetVoiceSpeakers(new[] { 0, 1, 2, 3 });
        }
        LanSyncSound();
        if (lan == null)
        {
            lan = gameObject.AddComponent<GuandanLan>();
            lan.Setup(this);
            lanNickText = lan.Nickname;
        }
    }

    // 音效/震动开关与设置同步；BGM 用 Main.cs 的 bgmSource，
    // GuandanSound 的 BGM 恒关，防双播。
    private void LanSyncSound()
    {
        if (lanSound == null) return;
        lanSound.SetBgm(setBgm);
        lanSound.SfxOn = setSfx;
        lanSound.VibOn = setVib;
    }

    private void LanClick()
    {
        LanSyncSound();
        if (lanSound != null) lanSound.Click();
    }

    // 播一句人物语音；房主同时记入 recentNetVoices 随快照下发
    // （照 main.gd _speak：只语音不气泡的催促也走这里）。
    private void LanSpeak(int seat, string key)
    {
        if (netRole == "host")
        {
            netVoiceSeq++;
            recentNetVoices.Add(new Dictionary<string, object>
            {
                { "seq", netVoiceSeq }, { "seat", seat }, { "key", key },
            });
            while (recentNetVoices.Count > 24) recentNetVoices.RemoveAt(0);
        }
        LanSyncSound();
        if (lanSound != null) lanSound.Speak(seat, key);
    }

    private void LanResetNet()
    {
        netSelftestFast = false;
        pendingGuestSnapshot = null;
        lanGuestDealWait = false;
        netRole = "none";
        netHumanSeats.Clear();
        netTrusteeSeats.Clear();
        netMySeat = 0;
        lastNetEvent = null;
        recentNetVoices.Clear();
        guestLastEventSeq = 0;
        guestLastVoiceSeq = 0;
        guestDealSeq = -1;
        settlementInfo = null;
        lanSettlementShown = false;
        lanSettlementPending = false;
        lanGreetPending = false;
        guestAlarmSeats.Clear();
        lanAlarmSeats.Clear();
    }

    private void LanNetBroadcast()
    {
        if (netRole == "host" && lan != null) lan.BroadcastSnapshot();
    }

    private static string LanAvatarKeyFromNet(string name)
    {
        switch (name)
        {
            case "AvatarSelf": return "self";
            case "AvatarMale1": return "male1";
            case "AvatarMale2": return "male2";
            case "AvatarMale3": return "male3";
            case "AvatarMale4": return "male4";
            case "AvatarFemale1": return "female1";
            case "AvatarFemale2": return "female2";
            case "AvatarFemale3": return "female3";
            case "AvatarFemale4": return "female4";
            default: return "male1";
        }
    }

    private static string LanAvatarNetName(string key)
    {
        switch (key)
        {
            case "self": return "AvatarSelf";
            case "male1": return "AvatarMale1";
            case "male2": return "AvatarMale2";
            case "male3": return "AvatarMale3";
            case "male4": return "AvatarMale4";
            case "female1": return "AvatarFemale1";
            case "female2": return "AvatarFemale2";
            case "female3": return "AvatarFemale3";
            case "female4": return "AvatarFemale4";
            default: return "AvatarMale1";
        }
    }

    // ------------------------------------------------------------ 大厅 UI
    private void LanOpenLobby()
    {
        LanInit();
        LanClick();
        overlay = "lan";
        BuildLanLobby();
        if (state == "table") { RefreshAction(); RefreshClock(); }
    }

    // 关大厅：等待中关大厅 = 离开房间（照正式版/Godot _close_overlay）
    private void LanCloseLobby()
    {
        LanCaptureInputs();
        bool leave = lan != null && !lan.InGame && lan.State != "idle"
            && !lan.SelftestRunning;
        overlay = "";
        Clear(overlayLayer);
        lanNickInput = null;
        lanIpInput = null;
        if (leave)
        {
            if (lan.IsHost())
            {
                lan.LeaveRoom(); // 解散房间，留在首页
                LanResetNet();
            }
            else
            {
                lan.LeaveRoom(); // 客人离开 -> NetRoomEnded 回首页
                return;
            }
        }
        if (state == "table") { RefreshAction(); RefreshClock(); }
    }

    private void LanAfterCloseOverlay()
    {
        if (lanSettlementPending && phase == "settlement")
        {
            lanSettlementPending = false;
            ShowSettlement();
            lanSettlementShown = true;
        }
    }

    private void LanCaptureInputs()
    {
        if (lanNickInput != null) lanNickText = lanNickInput.text;
        if (lanIpInput != null) lanIpText = lanIpInput.text;
    }

    // 联机大厅（照 main.gd _draw_lan 6168 起：面板 836×412 上限、围桌布局）
    private void BuildLanLobby()
    {
        LanInit();
        LanCaptureInputs();
        Clear(overlayLayer);
        lanNickInput = null;
        lanIpInput = null;
        // 遮罩照 _draw_overlay：黑 0.45 全屏
        var dim = Panel(overlayLayer, W / 2f, H / 2f, W, H,
            new Color(0f, 0f, 0f, 0.45f), false, true);
        dim.raycastTarget = true;

        float pw = Mathf.Min(836f, W - 28f);
        float ph = Mathf.Min(412f, SafeH - 12f);
        float px = (W - pw) / 2f;          // 面板左
        float py = (SafeH - ph) / 2f;      // 面板顶
        float pcx = W / 2f;
        float pcy = py + ph / 2f;

        // 面板（_draw_lan）：三层阴影 _shadow(panel, 黑0.65, 24, 12) +
        // 牌桌背景图 alpha0.85 圆角24裁切 + 深蓝渐变罩
        // (NAVY_LIGHT 0.78 -> NAVY_DEEP 0.92) + 金边2 + 内线金0.35
        LanShadow(pcx, pcy, pw, ph, 0.65f, 24f, 12f);
        var maskGo = new GameObject("LanPanelMask", typeof(RectTransform),
            typeof(Image), typeof(Mask));
        maskGo.transform.SetParent(overlayLayer, false);
        Place(maskGo, pcx, pcy, pw, ph);
        var maskImg = maskGo.GetComponent<Image>();
        maskImg.sprite = RoundedSprite(24f);
        maskImg.type = Image.Type.Sliced;
        maskImg.raycastTarget = false;
        maskGo.GetComponent<Mask>().showMaskGraphic = false;
        var bgTex = Tex("TableBgOval" + (setBg + 1));
        if (bgTex != null)
        {
            var rawGo = new GameObject("LanPanelBg", typeof(RectTransform),
                typeof(RawImage));
            rawGo.transform.SetParent(maskGo.transform, false);
            PlaceIn(rawGo, 0, 0, pw, ph);
            var raw = rawGo.GetComponent<RawImage>();
            raw.texture = bgTex;
            raw.color = new Color(1f, 1f, 1f, 0.85f);
            raw.raycastTarget = false;
            float texAspect = (float)bgTex.width / Mathf.Max(1, bgTex.height);
            float dstAspect = pw / ph;
            if (texAspect > dstAspect)
            {
                float uw = dstAspect / texAspect;
                raw.uvRect = new Rect((1f - uw) / 2f, 0f, uw, 1f);
            }
            else
            {
                float uh = texAspect / dstAspect;
                raw.uvRect = new Rect(0f, (1f - uh) / 2f, 1f, uh);
            }
        }
        GradPanel(overlayLayer, pcx, pcy, pw, ph,
            WithA(NavyLight, 0.78f), WithA(NavyDeep, 0.92f), 24f);
        LanStrokeRRect(pcx, pcy, pw, ph, 24f, 2f, Gold);
        LanStrokeRRect(pcx, pcy, pw - 8f, ph - 8f, 20f, 0.9f,
            WithA(Gold, 0.35f));

        float x = px + 26f;
        // 标题/副标题不加粗（Godot 单字重），副标题 12.5
        Label(overlayLayer, "◆ 局域网联机 ◆", 27, GoldLight,
            x + 130f, py + 34f, 260, 34, TextAnchor.MiddleLeft)
            .horizontalOverflow = HorizontalWrapMode.Overflow;
        Label(overlayLayer, "同一 WiFi 建房 · 手动输 IP 加入 · 空座位可添加 AI，满 4 座开始",
            12.5f, WithA(Cream, 0.85f), x + 220f, py + 58f, 440, 18,
            TextAnchor.MiddleLeft)
            .horizontalOverflow = HorizontalWrapMode.Overflow;
        NavyBtn(overlayLayer, "×", px + pw - 35f, py + 35f, 38f, 38f,
            false, 17, LanCloseLobby);

        // 昵称行 + 房间地址/加入行（联机固定完整对局，无模式切换）
        Label(overlayLayer, "昵称", 15, GoldLight, x + 22f, py + 89f,
            44, 20, TextAnchor.MiddleLeft);
        lanNickInput = LanMakeInput(px + 86f + 107f, py + 89f, 214f, 38f,
            "输入昵称", lanNickText, 24, 16f, lan.State == "idle",
            v => lanNickText = v);
        if (lan.State == "hosting")
        {
            Label(overlayLayer, "房间 " + lan.HostAddress, 15, GoldLight,
                px + 330f + (pw - 356f) / 2f, py + 89f, pw - 356f, 20,
                TextAnchor.MiddleLeft)
                .horizontalOverflow = HorizontalWrapMode.Overflow;
        }
        else if (lan.State == "idle")
        {
            float ipW = pw - 356f - 150f;
            lanIpInput = LanMakeInput(px + 356f + ipW / 2f, py + 89f,
                ipW, 38f, "主机 IP:端口", lanIpText, 32, 15f, true,
                v => lanIpText = v);
            NavyBtn(overlayLayer, "加入房间", px + pw - 26f - 52f, py + 89f,
                104f, 38f, false, 16, () => LanActivate("lan_join"));
        }
        else
        {
            Label(overlayLayer,
                lan.State == "connecting"
                    ? "正在连接房间…"
                    : "已加入房间 · 等待房主开始",
                14, WithA(Cream, 0.9f),
                px + 330f + (pw - 356f) / 2f, py + 89f, pw - 356f, 20,
                TextAnchor.MiddleLeft)
                .horizontalOverflow = HorizontalWrapMode.Overflow;
        }

        // 围桌布局：椭圆牌桌 + 上下左右四座位
        float cx = pcx;
        float cy = py + 218f;
        // 桌影与椭圆桌三层（半径 262×92 / 255×88 / 248×84，中心 cy+4）
        LanEllipse(cx, cy + 4f, 524f, 184f, new Color(0f, 0f, 0f, 0.35f));
        LanEllipse(cx, cy + 4f, 510f, 176f, WithA(Gold, 0.5f));
        LanEllipse(cx, cy + 4f, 496f, 168f,
            new Color(0.03f, 0.14f, 0.20f, 0.92f));
        // 内圈金线：椭圆半径 238×80、线宽 1.4、金 0.45（64 段折线）
        LanEllipseRing(cx, cy + 4f, 238f, 80f, 1.4f, WithA(Gold, 0.45f), 64);
        Label(overlayLayer, "掼 蛋", 30, WithA(Gold, 0.55f),
            cx, cy - 12f, 200, 38, TextAnchor.MiddleCenter);
        string centerNote;
        if (lan.State == "hosting")
        {
            centerNote = lan.HostAddress;
            if (lan.HostCandidates.Count > 1)
            {
                var rest = new List<string>();
                for (int i = 1; i < lan.HostCandidates.Count; i++)
                    rest.Add(lan.HostCandidates[i]);
                centerNote += "（" + string.Join("、", rest.ToArray()) + "）";
            }
        }
        else if (lan.State == "idle") centerNote = "创建房间或输入 IP 加入";
        else if (lan.State == "connecting") centerNote = "正在连接…";
        else centerNote = "等待房主开始";
        Label(overlayLayer, centerNote, 13, WithA(Cream, 0.85f),
            cx, cy + 18f, 460, 18)
            .horizontalOverflow = HorizontalWrapMode.Overflow;

        float cardW = 196f, cardH = 74f;
        // 座位序照 Godot 绘制顺序 2/3/1/0（主机坐标）
        LanSeatCard(2, cx, py + 112f + cardH / 2f, cardW, cardH);
        LanSeatCard(3, px + 22f + cardW / 2f, cy, cardW, cardH);
        LanSeatCard(1, px + pw - 22f - cardW / 2f, cy, cardW, cardH);
        LanSeatCard(0, cx, py + 250f + cardH / 2f, cardW, cardH);

        // 底部操作行（全部 NavyBtn：普通深蓝渐变金边、主金渐变、
        // 禁用深灰；照 _lan_btn/_navy_gold_btn，固定深蓝金不跟风格）
        float by = py + ph - 72f + 22f;
        if (lan.State == "idle")
        {
            NavyBtn(overlayLayer, "创建房间", cx - 125f, by, 210f, 44f,
                true, 16, () => LanActivate("lan_create"));
            if (!lan.SelftestRunning)
                NavyBtn(overlayLayer, "联机自测", cx + 125f, by, 210f, 44f,
                    false, 16, () => LanActivate("lan_selftest"));
        }
        else if (lan.State == "hosting" && !lan.InGame)
        {
            int missing = lan.EmptyCount();
            // 未满座 disabled：深灰渐变 + 灰边 + 奶白 0.45 字，
            // 不是半透明金（_lan_btn prominent and not disabled, dimmed）
            NavyBtn(overlayLayer,
                missing == 0 ? "开始游戏" : "开始游戏（还差 " + missing + " 座）",
                cx - 130f, by, 240f, 44f, true, 16,
                () => LanActivate("lan_start"), missing == 0);
            NavyBtn(overlayLayer, "解散房间", cx + 95f, by, 170f, 44f,
                false, 16, () => LanActivate("lan_leave"));
            if (missing > 0)
                Label(overlayLayer, "座位满了才能开始", 13,
                    WithA(Cream, 0.8f), cx + 196f + 70f, by, 140, 18,
                    TextAnchor.MiddleLeft)
                    .horizontalOverflow = HorizontalWrapMode.Overflow;
        }
        else if (lan.State == "guest" && !lan.InGame)
        {
            NavyBtn(overlayLayer, lan.MyReady ? "取消准备" : "准备",
                cx - 130f, by, 240f, 44f, true, 16,
                () => LanActivate("lan_ready"));
            NavyBtn(overlayLayer, "离开房间", cx + 95f, by, 170f, 44f,
                false, 16, () => LanActivate("lan_leave"));
        }
        else if (lan.InGame)
        {
            Label(overlayLayer, "对局进行中，关闭大厅回牌桌", 14,
                GoldLight, cx, by, 400, 20);
        }

        // 状态/错误/自测日志（底部一行，不压按钮；自测行 12.5）
        float ty = py + ph - 16f;
        if (lan.ErrorText != "")
            Label(overlayLayer, lan.ErrorText, 13,
                new Color(1.0f, 0.6f, 0.5f), cx, ty, pw - 52f, 18)
                .horizontalOverflow = HorizontalWrapMode.Overflow;
        else if (lan.SelftestLines.Count > 0)
            Label(overlayLayer,
                lan.SelftestLines[lan.SelftestLines.Count - 1], 12.5f,
                WithA(Cream, 0.9f), cx, ty, pw - 52f, 18)
                .horizontalOverflow = HorizontalWrapMode.Overflow;
        else if (lan.StatusText != "")
            Label(overlayLayer, lan.StatusText, 13, WithA(Cream, 0.9f),
                cx, ty, pw - 52f, 18)
                .horizontalOverflow = HorizontalWrapMode.Overflow;
        else if (lan.State == "idle")
            Label(overlayLayer,
                "首次联机请允许「本地网络」权限；误拒后到系统设置开启再重进",
                12, WithA(Cream, 0.65f), cx, ty, pw - 52f, 18)
                .horizontalOverflow = HorizontalWrapMode.Overflow;
    }

    // 三层阴影（照 main.gd _shadow）：i=0..2，偏移 dy*(0.4+i*0.3)、
    // 外扩 i*3、alpha*(0.35-i*0.1)、半径 radius+i*3
    private void LanShadow(float cx, float cy, float w, float h,
        float alpha, float radius, float dy)
    {
        for (int i = 0; i < 3; i++)
            Panel(overlayLayer, cx, cy + dy * (0.4f + i * 0.3f),
                w + i * 6f, h + i * 6f,
                new Color(0f, 0f, 0f, alpha * (0.35f - i * 0.1f)),
                true, false, radius + i * 3f);
    }

    // 线段（坐标 y 向下为正，与 Godot 一致）
    private void LanSeg(float x1, float y1, float x2, float y2,
        float thickness, Color color)
    {
        float len = Mathf.Sqrt((x2 - x1) * (x2 - x1)
            + (y2 - y1) * (y2 - y1));
        if (len < 0.01f) return;
        var seg = Panel(overlayLayer, (x1 + x2) / 2f, (y1 + y2) / 2f,
            len, thickness, color, false);
        seg.transform.localRotation = Quaternion.Euler(0f, 0f,
            Mathf.Atan2(-(y2 - y1), x2 - x1) * Mathf.Rad2Deg);
    }

    // 圆角矩形描边（照 _rrect border：外缘贴矩形边、向内 thickness）
    private void LanStrokeRRect(float cx, float cy, float w, float h,
        float radius, float thickness, Color color)
    {
        float r = Mathf.Min(radius, Mathf.Min(w, h) / 2f);
        float hw = w / 2f, hh = h / 2f;
        if (w - 2f * r > 0f)
        {
            Panel(overlayLayer, cx, cy - hh + thickness / 2f,
                w - 2f * r, thickness, color, false);
            Panel(overlayLayer, cx, cy + hh - thickness / 2f,
                w - 2f * r, thickness, color, false);
        }
        if (h - 2f * r > 0f)
        {
            Panel(overlayLayer, cx - hw + thickness / 2f, cy,
                thickness, h - 2f * r, color, false);
            Panel(overlayLayer, cx + hw - thickness / 2f, cy,
                thickness, h - 2f * r, color, false);
        }
        float arcR = Mathf.Max(0f, r - thickness / 2f);
        int steps = Mathf.Max(3,
            Mathf.CeilToInt(arcR * Mathf.PI / 2f / 5f));
        float[] ccx = { cx + hw - r, cx + hw - r, cx - hw + r, cx - hw + r };
        float[] ccy = { cy - hh + r, cy + hh - r, cy + hh - r, cy - hh + r };
        for (int c = 0; c < 4; c++)
        {
            float start = -Mathf.PI / 2f + c * Mathf.PI / 2f;
            for (int i = 0; i < steps; i++)
            {
                float a1 = start + Mathf.PI / 2f * i / steps;
                float a2 = start + Mathf.PI / 2f * (i + 1) / steps;
                LanSeg(ccx[c] + Mathf.Cos(a1) * arcR,
                    ccy[c] + Mathf.Sin(a1) * arcR,
                    ccx[c] + Mathf.Cos(a2) * arcR,
                    ccy[c] + Mathf.Sin(a2) * arcR, thickness, color);
            }
        }
    }

    // 空座位圆角虚线框（照 _dashed_rrect：r.grow(-1) 轮廓、
    // 沿周长 7 实 7 虚、线宽 1.6、半径 16）
    private void LanDashedRRect(float cx, float cy, float w, float h,
        float radius, Color color)
    {
        float cw = w - 2f, ch = h - 2f;
        float r = Mathf.Min(radius, Mathf.Min(cw, ch) / 2f);
        int seg = Mathf.Clamp(Mathf.FloorToInt(r / 3f), 3, 8);
        var pts = new List<Vector2>();
        float[] ccx = { cx + cw / 2f - r, cx + cw / 2f - r,
            cx - cw / 2f + r, cx - cw / 2f + r };
        float[] ccy = { cy - ch / 2f + r, cy + ch / 2f - r,
            cy + ch / 2f - r, cy - ch / 2f + r };
        for (int c = 0; c < 4; c++)
        {
            float start = -Mathf.PI / 2f + c * Mathf.PI / 2f;
            for (int i = 0; i <= seg; i++)
            {
                float a = start + Mathf.PI / 2f * i / seg;
                pts.Add(new Vector2(ccx[c] + Mathf.Cos(a) * r,
                    ccy[c] + Mathf.Sin(a) * r));
            }
        }
        float acc = 0f;
        for (int i = 0; i < pts.Count; i++)
        {
            Vector2 a = pts[i];
            Vector2 b = pts[(i + 1) % pts.Count];
            float len = Vector2.Distance(a, b);
            float t = 0f;
            while (t < len)
            {
                float t2 = Mathf.Min(len, t + 7f);
                if ((int)((acc + t) / 7f) % 2 == 0)
                {
                    Vector2 p1 = Vector2.Lerp(a, b, t / Mathf.Max(len, 0.01f));
                    Vector2 p2 = Vector2.Lerp(a, b, t2 / Mathf.Max(len, 0.01f));
                    LanSeg(p1.x, p1.y, p2.x, p2.y, 1.6f, color);
                }
                t = t2;
            }
            acc += len;
        }
    }

    // 椭圆内圈折线（照 _draw_lan ring：64 段、线宽 1.4）
    private void LanEllipseRing(float cx, float cy, float rx, float ry,
        float thickness, Color color, int segments)
    {
        for (int i = 0; i < segments; i++)
        {
            float a1 = Mathf.PI * 2f * i / segments;
            float a2 = Mathf.PI * 2f * (i + 1) / segments;
            LanSeg(cx + Mathf.Cos(a1) * rx, cy + Mathf.Sin(a1) * ry,
                cx + Mathf.Cos(a2) * rx, cy + Mathf.Sin(a2) * ry,
                thickness, color);
        }
    }

    // 圆弧（角度 y 向下为正；头像金边/空座虚线圆用）
    private void LanArc(float cx, float cy, float r, float startDeg,
        float endDeg, float thickness, Color color, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            float a1 = (startDeg + (endDeg - startDeg) * i / steps)
                * Mathf.Deg2Rad;
            float a2 = (startDeg + (endDeg - startDeg) * (i + 1) / steps)
                * Mathf.Deg2Rad;
            LanSeg(cx + Mathf.Cos(a1) * r, cy + Mathf.Sin(a1) * r,
                cx + Mathf.Cos(a2) * r, cy + Mathf.Sin(a2) * r,
                thickness, color);
        }
    }

    // 座位头像（照 _draw_lan_seat_card 6122-6126：金圆 r23 +
    // 44×44 方图 + 金亮弧边 r23 线宽 2；不做圆裁）
    private void LanAvatar(string key, float cx, float cy)
    {
        LanEllipse(cx, cy, 46f, 46f, GoldLight);
        var tex = Tex("avatar_" + key);
        if (tex != null)
        {
            var rawGo = new GameObject("LanAvatar", typeof(RectTransform),
                typeof(RawImage));
            rawGo.transform.SetParent(overlayLayer, false);
            Place(rawGo, cx, cy, 44f, 44f);
            var raw = rawGo.GetComponent<RawImage>();
            raw.texture = tex;
            raw.raycastTarget = false;
        }
        LanArc(cx, cy, 23f, 0f, 360f, 2f, GoldLight, 48);
    }

    private void LanEllipse(float cx, float cy, float w, float h, Color color)
    {
        var go = new GameObject("LanEllipse", typeof(RectTransform),
            typeof(Image));
        go.transform.SetParent(overlayLayer, false);
        Place(go, cx, cy, w, h);
        var img = go.GetComponent<Image>();
        img.sprite = circleSprite;
        img.color = color;
        img.raycastTarget = false;
    }

    // 房主皇冠（照 _draw_crown：金色三尖多边形 + 红宝石点 r2.2，
    // 程序生成贴图缓存，多边形顶点逐个照 Godot）
    private void LanCrown(float cx, float cy)
    {
        if (lanCrownSprite == null)
        {
            var poly = new[]
            {
                new Vector2(-11f, 5f), new Vector2(-11f, -4f),
                new Vector2(-5f, 1f), new Vector2(0f, -8f),
                new Vector2(5f, 1f), new Vector2(11f, -4f),
                new Vector2(11f, 5f),
            };
            const int scale = 4;
            int tw = 22 * scale, th = 13 * scale;
            var tex = new Texture2D(tw, th, TextureFormat.RGBA32, false);
            var px = new Color[tw * th];
            for (int py = 0; py < th; py++)
            {
                float y = 5f - (py + 0.5f) / scale; // y 向下，底边 y=5
                for (int pxx = 0; pxx < tw; pxx++)
                {
                    float x = (pxx + 0.5f) / scale - 11f;
                    Color c = new Color(0f, 0f, 0f, 0f);
                    bool inside = false;
                    for (int i = 0, j = poly.Length - 1; i < poly.Length;
                        j = i++)
                    {
                        if ((poly[i].y > y) != (poly[j].y > y)
                            && x < (poly[j].x - poly[i].x)
                                * (y - poly[i].y) / (poly[j].y - poly[i].y)
                                + poly[i].x)
                            inside = !inside;
                    }
                    if (inside) c = GoldLight;
                    float dx = x, dy = y - 2f;
                    if (dx * dx + dy * dy <= 2.2f * 2.2f) c = CardRed;
                    px[py * tw + pxx] = c;
                }
            }
            tex.SetPixels(px);
            tex.Apply();
            lanCrownSprite = Sprite.Create(tex, new Rect(0, 0, tw, th),
                new Vector2(0.5f, 0.5f), 100f);
        }
        var go = new GameObject("LanCrown", typeof(RectTransform),
            typeof(Image));
        go.transform.SetParent(overlayLayer, false);
        // 多边形包围盒 y -8..5，中心在 cy-1.5
        Place(go, cx, cy - 1.5f, 22f, 13f);
        var img = go.GetComponent<Image>();
        img.sprite = lanCrownSprite;
        img.raycastTarget = false;
    }

    // 座位卡（照 main.gd _draw_lan_seat_card 6101 起，主机坐标）
    private void LanSeatCard(int seat, float cx, float cy,
        float cardW, float cardH)
    {
        NetSeatInfo info = seat < lan.Seats.Count
            ? lan.Seats[seat] : NetSeatInfo.Empty(seat);
        string kind = string.IsNullOrEmpty(info.Kind) ? "empty" : info.Kind;
        bool isMe = seat == lan.MySeat && lan.State != "idle";
        // 座位卡三层阴影 _shadow(cr, 黑0.55, 16, 5)
        LanShadow(cx, cy, cardW, cardH, 0.55f, 16f, 5f);
        if (kind == "empty")
        {
            Panel(overlayLayer, cx, cy, cardW, cardH,
                new Color(0.02f, 0.05f, 0.12f, 0.55f),
                true, false, 16f);
            LanDashedRRect(cx, cy, cardW, cardH, 16f, WithA(Gold, 0.55f));
        }
        else
        {
            // 深蓝渐变 (NAVY_LIGHT 0.96 -> NAVY_DEEP 0.97) 半径16 +
            // 边金亮/金 2.0/1.4 + 内实线金0.35（grow(-3.5)、宽0.8、半径13）
            GradPanel(overlayLayer, cx, cy, cardW, cardH,
                WithA(NavyLight, 0.96f), WithA(NavyDeep, 0.97f), 16f);
            LanStrokeRRect(cx, cy, cardW, cardH, 16f,
                isMe ? 2f : 1.4f, isMe ? GoldLight : Gold);
            LanStrokeRRect(cx, cy, cardW - 7f, cardH - 7f, 13f, 0.8f,
                WithA(Gold, 0.35f));
        }

        float acx = cx - cardW / 2f + 32f;
        float acy = cy - cardH / 2f + 36f;
        if (kind != "empty")
        {
            LanAvatar(LanAvatarKeyFromNet(info.Avatar), acx, acy);
            if (seat == 0) LanCrown(acx, acy - 27f);
        }
        else
        {
            // 虚线圆 r22（24 段隔段画）+ 大加号
            for (int i = 0; i < 24; i += 2)
                LanArc(acx, acy, 22f, i * 15f, (i + 1) * 15f, 1.6f,
                    WithA(Gold, 0.6f), 3);
            Label(overlayLayer, "+", 30, GoldLight, acx, acy - 1f,
                44, 36, TextAnchor.MiddleCenter);
        }

        // 昵称 16 不截断、不换行（Godot _text_left 直接画出）
        string nick = info.Nickname ?? "";
        Label(overlayLayer,
            kind != "empty" && nick != "" ? nick : "空座位", 16,
            kind != "empty" ? Cream : WithA(Cream, 0.7f),
            cx - cardW / 2f + 64f + 59f, cy - cardH / 2f + 25f,
            118, 20, TextAnchor.MiddleLeft)
            .horizontalOverflow = HorizontalWrapMode.Overflow;
        string sub = seat == 0 && kind == "human" ? "房主"
            : kind == "ai" ? "AI 电脑"
            : kind == "empty" ? "等待加入"
            : info.Ready ? "已准备" : "未准备";
        if (kind == "human" && !info.Online) sub = "掉线托管";
        Label(overlayLayer, sub, 12.5f,
            kind != "empty" ? GoldLight : WithA(Cream, 0.6f),
            cx - cardW / 2f + 64f + 59f, cy - cardH / 2f + 48f,
            118, 16, TextAnchor.MiddleLeft)
            .horizontalOverflow = HorizontalWrapMode.Overflow;

        // 已准备徽章：宽随文字 MeasureText+18、高20、绿底亮绿边1、
        // 半径10、圆点 r3.2、字11
        if (kind != "empty" && info.Ready)
        {
            float bw = MeasureText("已准备", 11f) + 18f;
            float bcx = cx + cardW / 2f - bw / 2f - 8f;
            float bcy = cy - cardH / 2f + 17f;
            Panel(overlayLayer, bcx, bcy, bw, 20f,
                new Color(0.13f, 0.55f, 0.28f, 0.95f),
                true, false, 10f);
            LanStrokeRRect(bcx, bcy, bw, 20f, 10f, 1f,
                new Color(0.45f, 0.95f, 0.55f));
            var dot = new GameObject("LanReadyDot", typeof(RectTransform),
                typeof(Image));
            dot.transform.SetParent(overlayLayer, false);
            Place(dot, bcx - bw / 2f + 10f, bcy, 6.4f, 6.4f);
            var dotImg = dot.GetComponent<Image>();
            dotImg.sprite = circleSprite;
            dotImg.color = new Color(0.65f, 1.0f, 0.72f);
            dotImg.raycastTarget = false;
            Label(overlayLayer, "已准备", 11, Color.white,
                bcx + 5f, bcy, bw - 14f, 16, TextAnchor.MiddleCenter)
                .horizontalOverflow = HorizontalWrapMode.Overflow;
        }

        // 房主添加/移除 AI 按钮（座位卡右下，NavyBtn）；客人只看状态
        if (lan.State == "hosting" && !lan.InGame && seat > 0)
        {
            float bcx = cx + cardW / 2f - 40f;
            float bcy = cy + cardH / 2f - 24f;
            int captured = seat;
            if (kind == "empty")
                NavyBtn(overlayLayer, "+ AI", bcx, bcy, 64f, 32f, true, 14,
                    () => LanActivate("lan_ai_add", captured));
            else if (kind == "ai")
                NavyBtn(overlayLayer, "移除", bcx, bcy, 64f, 32f, false, 13,
                    () => LanActivate("lan_ai_remove", captured));
        }
    }

    // 代码建 InputField（照 Godot LineEdit 覆盖层样式 _make_lan_inputs：
    // 底黑0.35、金边0.5宽1、半径10、左右边距12、奶白字、
    // 占位奶白0.45不斜体；昵称16/IP15 由调用方传 fontSize）
    private InputField LanMakeInput(float cx, float cy, float w, float h,
        string placeholder, string text, int maxLength, float fontSize,
        bool interactable, Action<string> onChanged)
    {
        var bg = Panel(overlayLayer, cx, cy, w, h,
            new Color(0f, 0f, 0f, 0.35f), true, true, 10f);
        LanStrokeRRect(cx, cy, w, h, 10f, 1f, WithA(Gold, 0.5f));

        var textGo = new GameObject("LanInputText", typeof(RectTransform),
            typeof(Text));
        textGo.transform.SetParent(bg.transform, false);
        PlaceIn(textGo, 0, 0, w - 24f, h - 8f);
        var textComp = StyleText(textGo.GetComponent<Text>(), text ?? "",
            fontSize, Cream, TextAnchor.MiddleLeft, false);
        textComp.horizontalOverflow = HorizontalWrapMode.Overflow;

        var phGo = new GameObject("LanInputPlaceholder",
            typeof(RectTransform), typeof(Text));
        phGo.transform.SetParent(bg.transform, false);
        PlaceIn(phGo, 0, 0, w - 24f, h - 8f);
        var phComp = StyleText(phGo.GetComponent<Text>(), placeholder,
            fontSize, WithA(Cream, 0.45f), TextAnchor.MiddleLeft, false);
        phComp.fontStyle = FontStyle.Normal;
        phComp.horizontalOverflow = HorizontalWrapMode.Overflow;

        var input = bg.gameObject.AddComponent<InputField>();
        input.targetGraphic = bg;
        // 禁用时不 tint 底色（Godot editable=false 样式不变）
        input.transition = Selectable.Transition.None;
        input.textComponent = textComp;
        input.placeholder = phComp;
        input.text = text ?? "";
        input.characterLimit = maxLength;
        input.lineType = InputField.LineType.SingleLine;
        input.contentType = InputField.ContentType.Standard;
        input.customCaretColor = true;
        input.caretColor = GoldLight;
        input.selectionColor = WithA(Gold, 0.45f);
        input.interactable = interactable;
        if (onChanged != null)
            input.onValueChanged.AddListener(v => onChanged(v));
        return input;
    }

    // 大厅按钮动作（照 main.gd _lan_activate）
    private void LanActivate(string id, int seat = -1)
    {
        LanCaptureInputs();
        lan.Nickname = (lanNickText ?? "").Trim();
        LanClick();
        switch (id)
        {
            case "lan_create":
                lan.CreateRoom();
                break;
            case "lan_join":
                lan.JoinManual(lanIpText ?? "");
                break;
            case "lan_ready":
                lan.ToggleReady();
                break;
            case "lan_start":
                if (lan.CanStart())
                {
                    overlay = "";
                    Clear(overlayLayer);
                    lanNickInput = null;
                    lanIpInput = null;
                }
                lan.HostStartGame(); // 座位未满只提示，不开局
                break;
            case "lan_leave":
                if (lan.IsHost())
                {
                    lan.LeaveRoom(); // 解散后留在大厅（idle 态）
                    LanResetNet();
                    if (overlay == "lan") BuildLanLobby();
                }
                else
                {
                    lan.LeaveRoom(); // 客人离开 -> NetRoomEnded 回首页
                }
                break;
            case "lan_selftest":
                lan.RunSelfTest();
                break;
            case "lan_ai_add":
                lan.HostAddAi(seat);
                break;
            case "lan_ai_remove":
                lan.HostRemoveAi(seat);
                break;
        }
    }

    // ------------------------------------------------------------ IGuandanNetGame
    public string Broadcast
    {
        get { return broadcast; }
        set
        {
            broadcast = value ?? "";
            if (state == "table") RefreshStatic();
            if (broadcast != "") ShowToast(broadcast);
        }
    }

    public List<int> HandCounts
    {
        get
        {
            var outList = new List<int>();
            for (int seat = 0; seat < 4; seat++)
                outList.Add(hands != null && seat < hands.Count
                    ? hands[seat].Count : 0);
            return outList;
        }
    }

    public bool NetSelftestFast
    {
        get { return netSelftestFast; }
        set { netSelftestFast = value; }
    }

    private bool LanSelftestFastActive()
    {
        return netSelftestFast && lan != null && lan.SelftestRunning;
    }

    public void NetLobbyChanged()
    {
        if (overlay == "lan") BuildLanLobby();
    }

    // 房主开局（照 main.gd _net_host_start）：真人座位用昵称/头像，
    // 手动添加的 AI 沿用大厅名字/头像，无则随机（兼容旧流程）。
    public void NetHostStart(string m, Dictionary<int, string> humanNames,
        Dictionary<int, string> humanAvatars, bool selftest,
        Dictionary<int, string> aiNames, Dictionary<int, string> aiAvatars)
    {
        netSelftestFast = selftest;
        pendingGuestSnapshot = null;
        lanGuestDealWait = false;
        netRole = "host";
        netHumanSeats.Clear();
        if (humanNames != null)
            foreach (var seat in humanNames.Keys) netHumanSeats.Add(seat);
        netHumanSeats.Sort();
        netTrusteeSeats.Clear();
        netMySeat = 0;
        mode = string.IsNullOrEmpty(m) ? "full" : m;
        teamLevelIdx[0] = 0;
        teamLevelIdx[1] = 0;
        roundLevel = 2;
        lastFinish = new List<int>();
        matchOver = false;
        trustee = false;
        settlementInfo = null;
        lanSettlementShown = false;
        lanSettlementPending = false;

        var malePool = new List<string> { "male1", "male2", "male3", "male4" };
        var femalePool = new List<string>
            { "female1", "female2", "female3", "female4" };
        LanShuffle(malePool);
        LanShuffle(femalePool);
        for (int seat = 0; seat < 4; seat++)
        {
            string name, avatar;
            if (humanNames != null && humanNames.TryGetValue(seat, out name))
            {
                names[seat] = name;
                string av = humanAvatars != null
                    && humanAvatars.TryGetValue(seat, out avatar)
                    ? avatar : (seat == 0 ? "AvatarSelf" : "AvatarMale1");
                avatarKeys[seat] = LanAvatarKeyFromNet(av);
            }
            else if (seat > 0)
            {
                if (aiNames != null && aiNames.TryGetValue(seat, out name)
                    && name != "")
                {
                    names[seat] = name;
                }
                else
                {
                    string[] pool = seat == 1 ? NamePoolMale1
                        : seat == 2 ? NamePoolMale2 : NamePoolFemale;
                    var choices = new List<string>();
                    foreach (var n in pool)
                        if (n != names[seat]) choices.Add(n);
                    names[seat] = choices.Count > 0
                        ? choices[rng.Next(0, choices.Count)] : pool[0];
                }
                if (aiAvatars != null
                    && aiAvatars.TryGetValue(seat, out avatar) && avatar != "")
                {
                    avatarKeys[seat] = LanAvatarKeyFromNet(avatar);
                    malePool.Remove(avatarKeys[seat]);
                    femalePool.Remove(avatarKeys[seat]);
                }
                else if (seat == 1 || seat == 2)
                {
                    avatarKeys[seat] = LanPop(malePool, "male1");
                }
                else
                {
                    avatarKeys[seat] = LanPop(femalePool, "female1");
                }
            }
        }
        LanSyncSound();
        if (lanSound != null) lanSound.SetVoiceSpeakers(new[] { 0, 1, 2, 3 });
        overlay = "";
        Clear(overlayLayer);
        lanNickInput = null;
        lanIpInput = null;
        ShowTable();
        StartRound(true); // LanOnStartRound 广播 dealing 快照
    }

    private void LanShuffle(List<string> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(0, i + 1);
            string tmp = list[i];
            list[i] = list[j];
            list[j] = tmp;
        }
    }

    private static string LanPop(List<string> list, string fallback)
    {
        if (list.Count == 0) return fallback;
        string v = list[list.Count - 1];
        list.RemoveAt(list.Count - 1);
        return v;
    }

    public void NetSelftestHostTrustee()
    {
        // 自测房主托管 AI 代打 seat0（发牌中先置位，开打后 BeginTurn 调度）
        trustee = true;
        if ((phase == "my" || phase == "ai") && currentSeat == 0)
        {
            phase = "ai";
            ScheduleAi(0);
        }
        if (state == "table") RefreshTable();
    }

    public void NetSelftestDone()
    {
        netSelftestFast = false;
        trustee = false;
        LanResetNet();
        GoHome();
        overlay = "lan";
        BuildLanLobby();
    }

    // 客人出牌意图（照 main.gd _net_remote_play），返回错误文案
    public string NetRemotePlay(int seat, List<int> cardIds)
    {
        if (netRole != "host" || (phase != "my" && phase != "ai"))
            return "现在不能出牌";
        if (currentSeat != seat) return "还没轮到你";
        if (seat < 0 || seat >= hands.Count) return "手牌数据不对";
        var handIds = new Dictionary<int, Card>();
        foreach (var c in hands[seat])
            if (c.Id.HasValue) handIds[c.Id.Value] = c;
        var seen = new HashSet<int>();
        var cards = new List<Card>();
        if (cardIds != null)
            foreach (int cid in cardIds)
            {
                Card card;
                if (!handIds.TryGetValue(cid, out card) || seen.Contains(cid))
                    return "手牌数据不对";
                seen.Add(cid);
                cards.Add(card);
            }
        if (cards.Count == 0) return "手牌数据不对";
        var info = GuandanEngine.Classify(cards, roundLevel);
        if (!info.Valid) return "这不是合法牌型";
        if (lastPlaySeat >= 0 && lastPlaySeat != seat
            && !GuandanEngine.CanBeat(cards, lastPlayInfo, roundLevel))
            return "管不住上家的" + (lastPlayInfo != null
                ? lastPlayInfo.Name : "");
        DoPlay(seat, cards);
        return "";
    }

    public string NetRemotePass(int seat)
    {
        if (netRole != "host" || (phase != "my" && phase != "ai"))
            return "现在不能不出";
        if (currentSeat != seat) return "还没轮到你";
        if (lastPlaySeat < 0 || lastPlaySeat == seat)
            return "这一轮由你先出，不能不出";
        DoPass(seat);
        return "";
    }

    public void NetSetTrustee(int seat, bool on)
    {
        if (netRole != "host") return;
        if (on)
        {
            if (!netTrusteeSeats.Contains(seat)) netTrusteeSeats.Add(seat);
            if ((phase == "my" || phase == "ai") && currentSeat == seat)
            {
                phase = "ai";
                ScheduleAi(seat);
            }
        }
        else
        {
            netTrusteeSeats.Remove(seat);
            if ((phase == "my" || phase == "ai") && currentSeat == seat)
            {
                aiThinkingSeat = -1;
                aiHasPending = false;
                countdown = TurnSeconds;
                lanTurnSeq++;
            }
        }
        if (state == "table") RefreshTable();
        LanNetBroadcast();
    }

    public void NetSeatDisconnected(int seat)
    {
        if (netRole != "host") return;
        if (!netTrusteeSeats.Contains(seat)) netTrusteeSeats.Add(seat);
        broadcast = names[seat] + " 掉线，AI 托管继续";
        if ((phase == "my" || phase == "ai") && currentSeat == seat)
        {
            phase = "ai";
            ScheduleAi(seat);
        }
        if (state == "table") RefreshTable();
        LanNetBroadcast();
    }

    public void NetSeatReconnected(int seat)
    {
        if (netRole != "host") return;
        netTrusteeSeats.Remove(seat);
        broadcast = names[seat] + " 已重连";
        if ((phase == "my" || phase == "ai") && currentSeat == seat)
        {
            aiThinkingSeat = -1;
            aiHasPending = false;
            countdown = TurnSeconds;
            lanTurnSeq++;
        }
        if (state == "table") RefreshTable();
        LanNetBroadcast();
    }

    public void NetRoomEnded(string text)
    {
        LanResetNet();
        GoHome();
        broadcast = text;
        if (!string.IsNullOrEmpty(text)) ShowToast(text);
    }

    // 按收件人生成快照（照 main.gd _net_make_snapshot，字段逐项一致）
    public Dictionary<string, object> NetMakeSnapshot(int seat,
        List<int> onlineSeats)
    {
        int partner = (seat + 2) % 4;
        var partnerIds = new List<object>();
        if (finished.Contains(seat) && !finished.Contains(partner)
            && partner < hands.Count)
            foreach (var c in hands[partner])
                partnerIds.Add(c.Id.HasValue ? c.Id.Value : -1);
        string phaseText;
        switch (phase)
        {
            case "dealing": phaseText = "dealing"; break;
            case "tribute": phaseText = "tribute"; break;
            case "settlement":
            case "settling": phaseText = "settlement"; break;
            default: phaseText = "playing"; break;
        }
        var bubbleDict = new Dictionary<string, object>();
        for (int s = 0; s < 4; s++)
            if (!string.IsNullOrEmpty(bubbleText[s]) && time <= bubbleUntil[s])
                bubbleDict[s.ToString()] = bubbleText[s];
        var tablePlays = new List<object>();
        for (int s = 0; s < 4; s++)
        {
            // 只发已出牌/已不出的座位：空 cardIds = 不出，缺席 = 还没轮到
            bool hasPlay = playedCards[s] != null && playedCards[s].Count > 0;
            if (!hasPlay && !passFlag[s]) continue;
            var ids = new List<object>();
            if (hasPlay)
                foreach (var c in playedCards[s])
                    ids.Add(c.Id.HasValue ? c.Id.Value : -1);
            tablePlays.Add(new Dictionary<string, object>
            {
                { "seat", s }, { "cardIds", ids },
            });
        }
        var handIds = new List<object>();
        if (seat >= 0 && seat < hands.Count)
            foreach (var c in hands[seat])
                handIds.Add(c.Id.HasValue ? c.Id.Value : -1);
        var countsArr = new List<object>();
        for (int s = 0; s < 4; s++)
            countsArr.Add(s < hands.Count ? hands[s].Count : 0);
        var avatars = new List<object>();
        for (int s = 0; s < 4; s++)
            avatars.Add(LanAvatarNetName(avatarKeys[s]));
        var namesList = new List<object>();
        for (int s = 0; s < 4; s++) namesList.Add(names[s]);
        var snap = new Dictionary<string, object>
        {
            { "phase", phaseText }, { "mode", mode }, { "yourSeat", seat },
            { "handIds", handIds }, { "partnerHandIds", partnerIds },
            { "counts", countsArr }, { "names", namesList },
            { "avatars", avatars },
            { "humanSeats", LanIntObjList(netHumanSeats) },
            { "trusteeSeats", LanIntObjList(netTrusteeSeats) },
            { "onlineSeats", LanIntObjList(onlineSeats) },
            { "currentSeat", currentSeat },
            { "firstMarkSeat", firstMarkSeat },
            { "aiThinkingSeat", aiThinkingSeat },
            { "lastPlaySeat", lastPlaySeat },
            { "lastPlayIds", new List<object>() },
            { "tablePlays", tablePlays },
            { "finished", LanIntObjList(finished) },
            { "roundLevel", roundLevel },
            { "teamLevelIdx", new List<object>
                { teamLevelIdx[0], teamLevelIdx[1] } },
            { "countdown", Mathf.CeilToInt(Mathf.Max(0f, countdown)) },
            { "message", broadcast }, { "tributeNote", tributeNote },
            { "bubble", bubbleDict },
            { "matchOver", matchOver },
            { "voices", new List<object>(recentNetVoices.ConvertAll(
                v => (object)v)) },
            { "dealSeq", dealSeqCounter },
        };
        if (lastPlaySeat >= 0 && playedCards[lastPlaySeat] != null
            && playedCards[lastPlaySeat].Count > 0)
        {
            // lastPlayIds 须是上家整手牌（桌面 playedCards 即该手，
            // 新一轮 Advance 已清空并把 lastPlaySeat 置 -1）
            var lids = new List<object>();
            foreach (var c in playedCards[lastPlaySeat])
                lids.Add(c.Id.HasValue ? c.Id.Value : -1);
            snap["lastPlayIds"] = lids;
        }
        if (settlementInfo != null) snap["settlement"] = settlementInfo;
        if (lastNetEvent != null) snap["event"] = lastNetEvent;
        return snap;
    }

    private static List<object> LanIntObjList(List<int> ints)
    {
        var outList = new List<object>();
        if (ints != null) foreach (int v in ints) outList.Add(v);
        return outList;
    }

    // ------------------------------------------------------------ Main.cs 流程钩子
    private void LanPrepareSingleGame()
    {
        netSelftestFast = false;
        if (lan != null && lan.State != "idle")
        {
            if (lan.IsHost())
            {
                lan.EndRoomAsHost();
                LanResetNet();
            }
            else
            {
                lan.LeaveRoom(); // NetRoomEnded 回首页，随后 StartGame 进牌桌
            }
        }
        else
        {
            LanResetNet();
        }
    }

    private bool LanInterceptRestart()
    {
        if (netRole == "guest")
        {
            broadcast = "只有房主可以重开本局";
            if (state == "table") RefreshStatic();
            return true;
        }
        return false;
    }

    private bool LanInterceptNextRound()
    {
        if (netRole == "guest")
        {
            broadcast = mode == "quick"
                ? "等待房主结束房间" : "等待房主开始下一局";
            if (state == "table") RefreshStatic();
            return true;
        }
        if (netRole == "host" && mode == "quick" && lan != null)
        {
            lan.EndRoomAsHost();
            LanResetNet();
        }
        return false;
    }

    private bool LanInterceptGoHome()
    {
        if (netRole == "host" && lan != null && lan.IsHost())
        {
            lan.EndRoomAsHost();
            LanResetNet();
            return false;
        }
        if (netRole == "guest" && lan != null
            && (lan.State == "guest" || lan.State == "connecting"))
        {
            lan.LeaveRoom(); // NetRoomEnded 里再 GoHome（netRole 已清）
            return true;
        }
        if (netRole != "none") LanResetNet();
        return false;
    }

    private void LanOnStartRound()
    {
        if (!LanSelftestFastActive()) netSelftestFast = false;
        dealSeqCounter++;
        settlementInfo = null;
        lanSettlementShown = false;
        lanSettlementPending = false;
        lanAlarmSeats.Clear();
        lanGreetPending = true;
        LanNetBroadcast();
    }

    // 客人发牌播完：不本地开打，等房主 playing 快照
    private bool LanGuestFinishDeal()
    {
        if (netRole != "guest") return false;
        for (int seat = 0; seat < 4; seat++)
            counts[seat] = seat < hands.Count ? hands[seat].Count : 0;
        Clear(dealLayer);
        dealBacks.Clear();
        firstMarkRoot = null;
        phase = "ai";
        lanGuestDealWait = true;
        broadcast = "等待房主开始…";
        RefreshTable();
        return true;
    }

    private void LanOnTributeShown()
    {
        if (LanSelftestFastActive()) tributeT = 0.3f;
        // 进贡/还贡/抗贡语音：从 tributeNote 按已知名字解析座位
        foreach (string part in tributeNote.Replace("。", "，").Split('，'))
        {
            string seg = part.Trim();
            if (seg == "") continue;
            for (int seat = 0; seat < 4; seat++)
            {
                if (!seg.StartsWith(names[seat])) continue;
                if (seg.Contains("抗贡"))
                {
                    LanSpeak(seat, "kang");
                }
                else if (seg.Contains("进贡"))
                {
                    LanSpeak(seat, "trib1");
                    for (int recv = 0; recv < 4; recv++)
                        if (recv != seat
                            && seg.EndsWith("给 " + names[recv]))
                            LanSpeak(recv, "trib2");
                }
                break;
            }
        }
        LanNetBroadcast();
    }

    // 客人进贡面板到期：切到快照决定的回合状态等房主广播
    private bool LanGuestTributeDone()
    {
        if (netRole != "guest") return false;
        phase = currentSeat == 0 && !trustee ? "my" : "ai";
        noBeat = false;
        if (currentSeat == 0 && !trustee) CheckNoBeat();
        RefreshTable();
        return true;
    }

    private bool LanHostWaitsRemote(int seat)
    {
        return netRole == "host" && netHumanSeats.Contains(seat)
            && !netTrusteeSeats.Contains(seat);
    }

    private void LanOnBeginTurn(int seat)
    {
        lanTurnSeq++;
        if (lanGreetPending && (phase == "my" || phase == "ai"))
        {
            // 开局招呼（照 main.gd _begin_playing，只在首回合）
            lanGreetPending = false;
            string[,] greets =
            {
                { "greet1", "来吧" }, { "greet2", "这把我赢定了" },
                { "greet3", "手下留情" }, { "greet4", "我牌不错哦" },
            };
            if (rng.NextDouble() < 0.85)
            {
                int g = rng.Next(0, 4);
                LanSpeak(seat, greets[g, 0]);
                SetBubble(seat, greets[g, 1]);
            }
            if (rng.NextDouble() < 0.5)
            {
                var others = new List<int>();
                for (int s = 0; s < 4; s++) if (s != seat) others.Add(s);
                int other = others[rng.Next(0, others.Count)];
                int g = rng.Next(0, 4);
                LanSpeak(other, greets[g, 0]);
                SetBubble(other, greets[g, 1]);
            }
        }
        LanNetBroadcast();
    }

    private float LanAdjustAiTimer(float normal)
    {
        return LanSelftestFastActive() ? 0.05f : normal;
    }

    private float LanDealSpeedFactor()
    {
        return LanSelftestFastActive() ? 4.7f : 1f;
    }

    // 客人出牌/不出：本地校验已过，只发意图等快照回显
    private bool LanGuestSendPlay(List<Card> cards)
    {
        if (netRole != "guest" || lan == null) return false;
        LanClick();
        var ids = new List<int>();
        foreach (var c in cards)
            if (c.Id.HasValue) ids.Add(c.Id.Value);
        lan.GuestSendPlay(ids);
        return true;
    }

    private bool LanGuestSendPass()
    {
        if (netRole != "guest" || lan == null) return false;
        LanClick();
        lan.GuestSendPass();
        return true;
    }

    private bool LanInterceptSetTrustee(bool on)
    {
        if (netRole != "guest" || lan == null) return false;
        trustee = on;
        LanClick();
        lan.GuestSendTrustee(on);
        broadcast = on ? "已开启托管，AI 替你出牌" : "已取消托管，恢复手动出牌";
        if (state == "table") RefreshTable();
        return true;
    }

    private void LanAfterSetTrustee()
    {
        LanClick();
        LanNetBroadcast();
    }

    // ------------------------------------------------------------ 事件/语音/气泡
    private void LanRecordEvent(string kind, int seat, List<Card> cards,
        string bubble)
    {
        if (netRole != "host") return;
        netEventSeq++;
        var ids = new List<object>();
        if (cards != null)
            foreach (var c in cards)
                ids.Add(c.Id.HasValue ? c.Id.Value : -1);
        lastNetEvent = new Dictionary<string, object>
        {
            { "seq", netEventSeq }, { "kind", kind }, { "seat", seat },
            { "cardIds", ids }, { "bubble", bubble },
        };
    }

    private static string LanFaceSpeak(int rank)
    {
        switch (rank)
        {
            case 2: return "二";
            case 3: return "三";
            case 4: return "四";
            case 5: return "五";
            case 6: return "六";
            case 7: return "七";
            case 8: return "八";
            case 9: return "九";
            case 10: return "十";
            case 11: return "勾";
            case 12: return "圈";
            case 13: return "凯";
            case 14: return "尖";
            default: return rank.ToString();
        }
    }

    private string LanMainFaceSpeak(ComboInfo info)
    {
        int m = info.MainRank;
        if (m == 100) return "大王";
        if (m == 99) return "小王";
        if (m == 90) return LanFaceSpeak(roundLevel);
        return LanFaceSpeak(m);
    }

    // 出牌播报词（照 main.gd _play_speech_text，点数读法与语音一致）
    private string LanPlaySpeechText(ComboInfo info, int count)
    {
        switch (info.Type)
        {
            case "single": return LanMainFaceSpeak(info);
            case "pair": return "对" + LanMainFaceSpeak(info);
            case "trio": return "三张" + LanMainFaceSpeak(info);
            case "full": return "三带二";
            case "straight": return "顺子";
            case "pairSeq": return "连对";
            case "trioSeq": return "钢板";
            case "bomb":
                string[] cn = { "", "", "", "", "四", "五", "六", "七",
                    "八", "九", "十" };
                return (count >= 4 && count < cn.Length
                    ? cn[count] : count.ToString()) + "张炸弹！";
            case "sflush": return "同花顺！";
            case "jokerBomb": return "天王炸！";
            default: return info.Name;
        }
    }

    private string LanVoiceKey(ComboInfo info, int count)
    {
        switch (info.Type)
        {
            case "single":
            case "pair":
            case "trio":
            {
                string prefix = info.Type == "single" ? "s"
                    : info.Type == "pair" ? "p" : "t";
                int m = info.MainRank;
                if (m == 100) return "sDW";
                if (m == 99) return "sXW";
                if (m == 90)
                    return prefix + GuandanEngine.RankText(roundLevel);
                return prefix + GuandanEngine.RankText(m);
            }
            case "full": return "sandaier";
            case "straight": return "shunzi";
            case "pairSeq": return "liandui";
            case "trioSeq": return "gangban";
            case "bomb":
                return count >= 4 && count <= 10
                    ? "zha" + count : "zhadan";
            case "sflush": return "tonghuashun";
            case "jokerBomb": return "tianwangzha";
            default: return "buchu";
        }
    }

    // 牌型音效（照 main.gd _show_fx 里的 sound 分支；特效大字由
    // DoPlay/客人事件处理另行 ShowFx）
    private void LanPlayComboSound(ComboInfo info, int count)
    {
        LanSyncSound();
        if (lanSound == null) return;
        lanSound.PlayCards();
        switch (info.Type)
        {
            case "bomb":
            case "jokerBomb":
                lanSound.Bomb(count);
                break;
            case "sflush": lanSound.Sflush(); break;
            case "straight": lanSound.Straight(); break;
            case "trioSeq": lanSound.Steel(); break;
            case "pairSeq": lanSound.PairSeq(); break;
        }
    }

    // DoPlay 钩子：此时牌还没从手牌移除、lastPlaySeat 还是上家。
    // 照 main.gd _do_play 的气泡/语音池子覆盖 Main.cs 的简版气泡。
    private void LanOnPlay(int seat, List<Card> cards, ComboInfo info)
    {
        if (info == null || cards == null) return;
        int before = seat < hands.Count ? hands[seat].Count : cards.Count;
        int remaining = before - cards.Count;
        bool wasBeat = lastPlaySeat >= 0 && lastPlaySeat != seat;
        int prevSeat = lastPlaySeat;
        bool isFirstFinish = remaining == 0 && finished.Count == 0;
        bool bombLike = info.IsBomb;
        LanPlayComboSound(info, cards.Count);

        string bubble = LanPlaySpeechText(info, cards.Count);
        bool wasJiefeng = bubbleText[seat] != null
            && bubbleText[seat].StartsWith("接风");
        if (wasJiefeng)
        {
            LanSpeak(seat, "jiefeng");
            bubble = "接风，" + bubble;
        }
        else if (wasBeat && !bombLike && rng.NextDouble() < 0.38)
        {
            string[,] presses =
            {
                { "dani", "大你" }, { "yashang", "压上" },
                { "guanshang", "管上" }, { "pressx1", "拿下" },
                { "pressx2", "跟上了" }, { "pressx3", "压死你" },
            };
            int p = rng.Next(0, 6);
            LanSpeak(seat, presses[p, 0]);
            bubble = presses[p, 1] + "，" + bubble;
        }
        LanSpeak(seat, LanVoiceKey(info, cards.Count));
        if (remaining == 0)
        {
            LanSpeak(seat, "wochuwanle");
            bubble += "，我出完了";
            if (isFirstFinish)
            {
                LanSpeak(seat, "touyou");
                bubble += "，头游！";
            }
        }
        else if (remaining >= 1 && remaining <= 3)
        {
            LanSpeak(seat, "sheng" + remaining);
            string[] cn = { "", "一张", "两张", "三张" };
            bubble += "，还剩" + cn[remaining];
        }
        SetBubble(seat, bubble);

        if (info.Type == "bomb" && rng.NextDouble() < 0.6)
        {
            string[,] taunts =
                { { "btaunt1", "炸你没商量" }, { "btaunt2", "吃我一炸" } };
            LanSpeak(seat, taunts[rng.Next(0, 2), 0]);
        }
        if (info.Type == "sflush" && rng.NextDouble() < 0.6)
            LanSpeak(seat, "sftaunt");
        if (info.Type == "jokerBomb")
            LanSpeak(seat, "twtaunt");
        if (bombLike && prevSeat >= 0 && prevSeat != seat
            && !finished.Contains(prevSeat) && rng.NextDouble() < 0.55)
        {
            string[] bombed = { "bombed1", "bombed2" };
            LanSpeak(prevSeat, bombed[rng.Next(0, 2)]);
        }
        if (remaining == 0)
        {
            int mate = (seat + 2) % 4;
            if (!finished.Contains(mate) && rng.NextDouble() < 0.6)
            {
                string[] mateLines = { "mate1", "mate2" };
                LanSpeak(mate, mateLines[rng.Next(0, 2)]);
            }
        }
        // 剩 10 张警报（跨过 10 张时响一次）
        if (before > 10 && remaining <= 10 && remaining > 0
            && !lanAlarmSeats.Contains(seat))
        {
            lanAlarmSeats.Add(seat);
            LanSyncSound();
            if (lanSound != null) lanSound.Alarm();
        }
        LanRecordEvent("play", seat, cards, bubble);
    }

    // DoPass 钩子：照 main.gd _do_pass 的不出台词池（同座位不连说同一句）
    private void LanOnPass(int seat)
    {
        LanSyncSound();
        if (lanSound != null) lanSound.PassSound();
        bool cannot = lastPlayInfo != null && seat < hands.Count
            && GuandanEngine.HintList(hands[seat], lastPlayInfo,
                roundLevel).Count == 0;
        string[,] pool = cannot
            ? new[,]
            {
                { "yaobuqi", "要不起" }, { "yaobuqi", "要不起" },
                { "yaobuqi", "要不起" }, { "guo", "过" },
                { "guanbushang", "管不上" }, { "buchu", "不出" },
                { "passx1", "让给你" }, { "passx2", "我不要" },
            }
            : new[,]
            {
                { "buchu", "不出" }, { "guo", "过" }, { "guole", "过了" },
                { "bugen", "不跟" }, { "guanbushang", "管不上" },
                { "yaobuqi", "要不起" }, { "passx1", "让给你" },
                { "passx2", "我不要" }, { "passx3", "你先走" },
            };
        int pick = rng.Next(0, pool.GetLength(0));
        string lastKey;
        if (lastPassKey.TryGetValue(seat, out lastKey)
            && pool[pick, 0] == lastKey)
        {
            var alt = new List<int>();
            for (int i = 0; i < pool.GetLength(0); i++)
                if (pool[i, 0] != lastKey) alt.Add(i);
            if (alt.Count > 0) pick = alt[rng.Next(0, alt.Count)];
        }
        lastPassKey[seat] = pool[pick, 0];
        LanSpeak(seat, pool[pick, 0]);
        SetBubble(seat, pool[pick, 1]);
        LanRecordEvent("pass", seat, null, pool[pick, 1]);
    }

    // Settle 钩子：结算信息 + 结算语音 + 房主广播（照 main.gd _settle）
    private void LanOnSettle()
    {
        if (finished.Count != 4) return;
        int winTeam = finished[0] % 2;
        int partnerRank = finished.IndexOf((finished[0] + 2) % 4) + 1;
        int up = partnerRank == 2 ? 3 : partnerRank == 3 ? 2 : 1;
        if (netRole == "host")
        {
            settlementInfo = new Dictionary<string, object>
            {
                { "finished", LanIntObjList(finished) },
                { "winTeam", winTeam },
                { "partnerRank", partnerRank },
                { "up", up },
                { "matchWin", matchOver },
                { "bombCount", bombCount },
                { "roundLevelAfter", roundLevel },
            };
        }
        LanSyncSound();
        if (lanSound != null)
        {
            if (winTeam == 0) lanSound.Win();
            else lanSound.Lose();
        }
        if (partnerRank == 2)
        {
            LanSpeak(finished[0], "winsk");
            SetBubble(finished[0], "双扣大胜");
        }
        else
        {
            string[,] lines =
            {
                { "yinglapiaoliang", "赢啦，漂亮" },
                { "womenyingla", "我们赢啦" },
                { "win2", "拿下这一局" },
            };
            int p = rng.Next(0, 3);
            LanSpeak(finished[0], lines[p, 0]);
            SetBubble(finished[0], lines[p, 1]);
        }
        var losers = new List<int>();
        foreach (int s in finished) if (s % 2 != winTeam) losers.Add(s);
        if (losers.Count > 0 && rng.NextDouble() < 0.85)
        {
            if (partnerRank == 2) LanSpeak(losers[0], "losesk");
            else if (partnerRank == 4) LanSpeak(losers[0], "baoji");
            else
            {
                string[] loseLines = { "lose1", "lose2" };
                LanSpeak(losers[0], loseLines[rng.Next(0, 2)]);
            }
        }
        if (LanSelftestFastActive()) settleDelay = 0.25f;
        LanNetBroadcast();
    }

    // ------------------------------------------------------------ 快照套用（客人）
    public void NetApplySnapshot(Dictionary<string, object> snap)
    {
        LanApplySnapshot(snap, false);
    }

    private static List<int> LanParseIntList(object obj)
    {
        var outList = new List<int>();
        var list = obj as List<object>;
        if (list != null)
            foreach (var item in list)
            {
                try { outList.Add((int)Convert.ToInt64(item)); }
                catch (Exception) { }
            }
        return outList;
    }

    private static List<string> LanParseStringList(object obj)
    {
        var outList = new List<string>();
        var list = obj as List<object>;
        if (list != null)
            foreach (var item in list)
                outList.Add(item as string ?? "");
        return outList;
    }

    private static object LanSnapGet(Dictionary<string, object> snap,
        string key)
    {
        object v;
        return snap != null && snap.TryGetValue(key, out v) ? v : null;
    }

    // 照 main.gd _net_apply_snapshot：发牌挂起、旋转座位、镜像牌桌、
    // 气泡/语音/事件去重、剩 10 张警报、无牌可管判定。
    private void LanApplySnapshot(Dictionary<string, object> snap,
        bool bypassDealHold)
    {
        if (snap == null) return;
        if (!bypassDealHold)
        {
            float elapsed = Time.realtimeSinceStartup - guestDealStartedAt;
            bool localDealRunning = phase == "dealing"
                && GuandanJson.GetInt(snap, "dealSeq", -1) == guestDealSeq
                && elapsed < DealTotal - 0.02f;
            if (localDealRunning
                && GuandanJson.GetString(snap, "phase", "") != "dealing")
            {
                pendingGuestSnapshot = snap;
                return;
            }
            if (GuandanJson.GetInt(snap, "dealSeq", -1) != guestDealSeq
                && GuandanJson.GetString(snap, "phase", "") != "dealing")
            {
                // 错过 dealing 快照的新局：合成 dealing 帧补播发牌
                bool fresh = LanParseIntList(
                    LanSnapGet(snap, "finished")).Count == 0
                    && LanParseIntList(
                        LanSnapGet(snap, "handIds")).Count >= 21;
                foreach (int c in LanParseIntList(
                    LanSnapGet(snap, "counts")))
                    if (c < 21) fresh = false;
                if (fresh)
                {
                    var dealingSnap = new Dictionary<string, object>(snap);
                    dealingSnap["phase"] = "dealing";
                    dealingSnap["tablePlays"] = new List<object>();
                    dealingSnap["lastPlaySeat"] = -1;
                    dealingSnap["lastPlayIds"] = new List<object>();
                    dealingSnap.Remove("event");
                    dealingSnap["voices"] = new List<object>();
                    dealingSnap.Remove("settlement");
                    dealingSnap["aiThinkingSeat"] = -1;
                    dealingSnap["countdown"] = 15;
                    dealingSnap["message"] = "发牌中…";
                    LanApplySnapshot(dealingSnap, true);
                    pendingGuestSnapshot = snap;
                    return;
                }
            }
            if (GuandanJson.GetString(snap, "phase", "") == "dealing")
                pendingGuestSnapshot = null;
        }

        string prevPhase = phase;
        netRole = "guest";
        int r = GuandanJson.GetInt(snap, "yourSeat", 0);
        netMySeat = r;
        Func<int, int> rot = seat => seat < 0 ? -1 : (seat - r + 4) % 4;
        var byId = new Dictionary<int, Card>();
        foreach (var c in GuandanEngine.MakeDeck())
            if (c.Id.HasValue) byId[c.Id.Value] = c;
        Func<List<int>, List<Card>> cardsOf = ids =>
        {
            var outCards = new List<Card>();
            foreach (int id in ids)
            {
                Card card;
                if (byId.TryGetValue(id, out card)) outCards.Add(card);
            }
            return outCards;
        };

        mode = GuandanJson.GetString(snap, "mode", "full");
        roundLevel = GuandanJson.GetInt(snap, "roundLevel", 2);
        var tli = LanParseIntList(LanSnapGet(snap, "teamLevelIdx"));
        if (tli.Count == 2)
        {
            teamLevelIdx[0] = tli[r % 2];
            teamLevelIdx[1] = tli[1 - r % 2];
        }
        var snapNames = LanParseStringList(LanSnapGet(snap, "names"));
        var snapAvatars = LanParseStringList(LanSnapGet(snap, "avatars"));
        for (int local = 0; local < 4; local++)
        {
            if (snapNames.Count == 4)
                names[local] = snapNames[(r + local) % 4];
            if (snapAvatars.Count == 4)
                avatarKeys[local] = LanAvatarKeyFromNet(
                    snapAvatars[(r + local) % 4]);
        }
        avatarKeys[0] = "self";
        netHumanSeats.Clear();
        foreach (int s in LanParseIntList(LanSnapGet(snap, "humanSeats")))
            netHumanSeats.Add(rot(s));
        netTrusteeSeats.Clear();
        foreach (int s in LanParseIntList(LanSnapGet(snap, "trusteeSeats")))
            netTrusteeSeats.Add(rot(s));
        matchOver = GuandanJson.GetBool(snap, "matchOver", false);
        broadcast = GuandanJson.GetString(snap, "message", "");
        tributeNote = GuandanJson.GetString(snap, "tributeNote", "");
        finished = new List<int>();
        foreach (int s in LanParseIntList(LanSnapGet(snap, "finished")))
            finished.Add(rot(s));
        currentSeat = rot(GuandanJson.GetInt(snap, "currentSeat", 0));
        firstMarkSeat = rot(GuandanJson.GetInt(snap, "firstMarkSeat", -1));
        aiThinkingSeat = rot(GuandanJson.GetInt(snap, "aiThinkingSeat", -1));
        countdown = GuandanJson.GetInt(snap, "countdown", 15);

        // 手牌镜像：自己真牌、对家出完后可见真牌、其余占位牌凑张数
        var myHand = cardsOf(LanParseIntList(LanSnapGet(snap, "handIds")));
        var oldIds = new HashSet<int>();
        if (hands.Count > 0)
            foreach (var c in hands[0])
                if (c.Id.HasValue) oldIds.Add(c.Id.Value);
        bool handChanged = oldIds.Count != myHand.Count;
        if (!handChanged)
            foreach (var c in myHand)
                if (!c.Id.HasValue || !oldIds.Contains(c.Id.Value))
                    handChanged = true;
        var snapCounts = LanParseIntList(LanSnapGet(snap, "counts"));
        var partnerIds = LanParseIntList(
            LanSnapGet(snap, "partnerHandIds"));
        var newHands = new List<List<Card>>
        {
            new List<Card>(), new List<Card>(),
            new List<Card>(), new List<Card>(),
        };
        for (int local = 0; local < 4; local++)
        {
            int hostSeat = (r + local) % 4;
            int count = snapCounts.Count == 4 ? snapCounts[hostSeat] : 0;
            if (local == 0)
            {
                newHands[0] = myHand;
            }
            else if (local == 2 && partnerIds.Count > 0)
            {
                newHands[2] = cardsOf(partnerIds);
            }
            else
            {
                for (int i = 0; i < count; i++)
                    newHands[local].Add(new Card("2", "♠",
                        -1000 - local * 100 - i));
            }
        }

        string snapPhase = GuandanJson.GetString(snap, "phase", "playing");
        int snapDealSeq = GuandanJson.GetInt(snap, "dealSeq", -1);
        bool newDeal = snapDealSeq != guestDealSeq;
        if (newDeal)
        {
            guestDealSeq = snapDealSeq;
            grouped = false;
            groupedGroups = new List<GroupColumn>();
            selectedIds.Clear();
            trustee = false;
            guestAlarmSeats.Clear();
            lanAlarmSeats.Clear();
            dealT = 0f;
            dealCountShown = -1;
            dealHandShown = false;
            guestDealStartedAt = Time.realtimeSinceStartup;
            hintStep = 0;
            fxT = -1f;
            Clear(fxLayer);
            lanSettlementShown = false;
            lanSettlementPending = false;
            lanGreetPending = false;
            handChanged = true;
        }
        hands = newHands;
        if (handChanged)
        {
            // 选中状态按牌 id 迁移（已打出的自动失效）
            var handIdSet = new HashSet<int>();
            foreach (var c in myHand)
                if (c.Id.HasValue) handIdSet.Add(c.Id.Value);
            selectedIds.RemoveWhere(id => !handIdSet.Contains(id));
            if (grouped) RefreshGrouped();
            else hands[0] = GuandanEngine.SortHand(myHand, roundLevel);
        }
        else if (prevPhase == "dealing" || hands[0].Count != myHand.Count)
        {
            hands[0] = grouped ? hands[0]
                : GuandanEngine.SortHand(myHand, roundLevel);
            if (grouped) RefreshGrouped();
        }
        for (int local = 0; local < 4; local++)
            counts[local] = snapCounts.Count == 4
                ? snapCounts[(r + local) % 4] : hands[local].Count;

        // 桌面出牌
        for (int s = 0; s < 4; s++)
        {
            playedCards[s] = new List<Card>();
            passFlag[s] = false;
            comboName[s] = "";
        }
        var tablePlays = LanSnapGet(snap, "tablePlays") as List<object>;
        if (tablePlays != null)
            foreach (var item in tablePlays)
            {
                var tp = item as Dictionary<string, object>;
                if (tp == null) continue;
                int local = rot(GuandanJson.GetInt(tp, "seat", 0));
                if (local < 0) continue;
                var cs = cardsOf(LanParseIntList(
                    LanSnapGet(tp, "cardIds")));
                playedCards[local] = cs;
                passFlag[local] = cs.Count == 0;
                comboName[local] = cs.Count > 0
                    ? GuandanEngine.Classify(cs, roundLevel).Name : "";
            }
        var lastIds = LanParseIntList(LanSnapGet(snap, "lastPlayIds"));
        int snapLastSeat = GuandanJson.GetInt(snap, "lastPlaySeat", -1);
        if (snapLastSeat >= 0 && lastIds.Count > 0)
        {
            var cs = cardsOf(lastIds);
            lastPlaySeat = rot(snapLastSeat);
            lastPlayInfo = GuandanEngine.Classify(cs, roundLevel);
        }
        else
        {
            lastPlaySeat = -1;
            lastPlayInfo = null;
        }

        // 阶段与发牌动画
        switch (snapPhase)
        {
            case "dealing":
                phase = "dealing";
                break;
            case "tribute":
                if (phase != "tribute") tributeT = 1.6f;
                phase = "tribute";
                break;
            case "settlement":
                phase = "settlement";
                break;
            default:
                phase = currentSeat == 0 && !trustee ? "my" : "ai";
                break;
        }
        trustee = LanParseIntList(
            LanSnapGet(snap, "trusteeSeats")).Contains(r);
        // 客人永不本地调度 AI，清掉旧对局残留的待出牌防误打
        aiHasPending = false;
        aiPendingCards = null;
        if (snapPhase == "playing")
            phase = currentSeat == 0 && !trustee ? "my" : "ai";
        lanGuestDealWait = false;
        bool wasTable = state == "table";
        state = "table";
        homeLayer.gameObject.SetActive(false);
        tableLayer.gameObject.SetActive(true);
        if (!wasTable) RefreshTableBg();
        if (overlay == "lan")
        {
            overlay = "";
            Clear(overlayLayer);
            lanNickInput = null;
            lanIpInput = null;
        }
        if (snapPhase != "settlement" && lanSettlementShown)
        {
            lanSettlementShown = false;
            Clear(overlayLayer);
        }
        if (snapPhase == "dealing" && (newDeal || dealBacks.Count == 0))
            BuildDealLayer();
        if (snapPhase != "dealing")
        {
            Clear(dealLayer);
            dealBacks.Clear();
            firstMarkRoot = null;
        }
        if (prevPhase == "tribute" && snapPhase == "playing")
            Clear(fxLayer);

        // 结算文案按客人视角
        var settleDict = LanSnapGet(snap, "settlement")
            as Dictionary<string, object>;
        if (settleDict != null)
        {
            settlementInfo = settleDict;
            LanGuestSettlementStrings(settleDict, r);
        }

        // 气泡
        var snapBubble = LanSnapGet(snap, "bubble")
            as Dictionary<string, object>;
        if (snapBubble != null)
            foreach (var kv in snapBubble)
            {
                int hostSeat;
                if (!int.TryParse(kv.Key, out hostSeat)) continue;
                int local = rot(hostSeat);
                string text = kv.Value as string ?? "";
                if (local >= 0 && bubbleText[local] != text && text != "")
                    SetBubble(local, text);
            }

        // 语音去重
        var voices = new List<Dictionary<string, object>>();
        var voicesObj = LanSnapGet(snap, "voices") as List<object>;
        if (voicesObj != null)
            foreach (var item in voicesObj)
            {
                var v = item as Dictionary<string, object>;
                if (v != null) voices.Add(v);
            }
        voices.Sort((a, b) => GuandanJson.GetInt(a, "seq", 0)
            .CompareTo(GuandanJson.GetInt(b, "seq", 0)));
        foreach (var v in voices)
        {
            int seq = GuandanJson.GetInt(v, "seq", 0);
            if (seq > guestLastVoiceSeq)
            {
                guestLastVoiceSeq = seq;
                int local = rot(GuandanJson.GetInt(v, "seat", 0));
                LanSyncSound();
                if (lanSound != null && local >= 0)
                    lanSound.Speak(local,
                        GuandanJson.GetString(v, "key", ""));
            }
        }

        // 出牌事件音效/特效去重
        var ev = LanSnapGet(snap, "event") as Dictionary<string, object>;
        if (ev != null
            && GuandanJson.GetInt(ev, "seq", 0) > guestLastEventSeq)
        {
            guestLastEventSeq = GuandanJson.GetInt(ev, "seq", 0);
            if (GuandanJson.GetString(ev, "kind", "") == "play")
            {
                var cs = cardsOf(LanParseIntList(
                    LanSnapGet(ev, "cardIds")));
                var info = GuandanEngine.Classify(cs, roundLevel);
                if (info.Valid)
                {
                    LanPlayComboSound(info, cs.Count);
                    if ((info.Type == "bomb" || info.Type == "jokerBomb")
                        && setVib)
                    {
                        LanSyncSound();
                        if (lanSound != null) lanSound.Haptic(60);
                    }
                    string fx = FxWord(info, cs.Count);
                    if (fx != "") ShowFx(fx);
                }
            }
            else
            {
                LanSyncSound();
                if (lanSound != null) lanSound.PassSound();
            }
        }

        // 剩 10 张警报
        if (snapPhase == "playing")
        {
            for (int local = 0; local < 4; local++)
                if (hands[local].Count == 10
                    && !guestAlarmSeats.Contains(local))
                {
                    guestAlarmSeats.Add(local);
                    LanSyncSound();
                    if (lanSound != null) lanSound.Alarm();
                }
            lanTurnSeq++;
            noBeat = false;
            if (currentSeat == 0 && !trustee) CheckNoBeat();
        }

        if (snapPhase == "settlement" && settleDict != null
            && !lanSettlementShown)
        {
            if (overlay == "settings" || overlay == "rules")
            {
                lanSettlementPending = true;
                RefreshTable();
            }
            else
            {
                ShowSettlement();
                lanSettlementShown = true;
            }
        }
        else
        {
            RefreshTable();
            if (snapPhase == "tribute" && tributeNote != "")
                ShowTributePanel();
        }
    }

    // 客人结算文案（照 main.gd _guest_settlement_strings）
    private void LanGuestSettlementStrings(
        Dictionary<string, object> info, int r)
    {
        bool win = GuandanJson.GetInt(info, "winTeam", 0) == r % 2;
        string[] rankNames = { "头游", "二游", "三游", "末游" };
        string rankLine = "";
        var fin = LanParseIntList(LanSnapGet(info, "finished"));
        for (int i = 0; i < fin.Count && i < 4; i++)
        {
            int local = (fin[i] - r + 4) % 4;
            rankLine += rankNames[i] + " " + names[local]
                + (local % 2 == 0 ? "（我方）" : "（对方）");
            if (i < 3) rankLine += " · ";
        }
        int bombN = GuandanJson.GetInt(info, "bombCount", 0);
        int mult = Mathf.Min(32, (int)Mathf.Pow(2f, bombN));
        if (GuandanJson.GetBool(info, "matchWin", false))
        {
            settlementTitle = "🏆 " + (win ? "我方" : "对方") + " 赢下整场！";
            settlementText = "打 A 成功，全场结束。点击下一局重新从打 2 开始。";
        }
        else
        {
            settlementTitle = win ? "我方获胜" : "对方获胜";
            settlementText = (win ? "我方" : "对方") + "头游，队友第 "
                + GuandanJson.GetInt(info, "partnerRank", 4) + " 名，升 "
                + GuandanJson.GetInt(info, "up", 0) + " 级。下一局打 "
                + GuandanEngine.RankText(
                    GuandanJson.GetInt(info, "roundLevelAfter", 2)) + "。";
        }
        settlementText += " 本局倍数 ×" + mult + "（炸弹 " + bombN
            + " 个）。\n" + rankLine;
        if (mode == "quick" && fin.Count > 0)
        {
            settlementText = "快速开始结果："
                + (win ? "我方获胜" : "对方获胜")
                + " · 头游 " + names[(fin[0] - r + 4) % 4]
                + " · " + (win ? "我方" : "对方") + "升 "
                + GuandanJson.GetInt(info, "up", 0)
                + " 级。快速开始到此结束，点下面按钮回首页看结果。\n"
                + rankLine;
        }
        broadcast = settlementTitle;
    }

    // ------------------------------------------------------------ 每帧驱动
    private void LanUpdate(float dt)
    {
        // 挂起的客人快照：发牌播满后套用
        if (pendingGuestSnapshot != null
            && (phase == "dealing" || lanGuestDealWait))
        {
            float remain = DealTotal
                - (Time.realtimeSinceStartup - guestDealStartedAt);
            if (remain <= 0.02f || lanGuestDealWait)
            {
                var snap = pendingGuestSnapshot;
                pendingGuestSnapshot = null;
                LanApplySnapshot(snap, true);
            }
        }
        if (state != "table") return;

        // 催促语音（倒计时 5 秒内，照 main.gd urge，只语音不气泡）
        if ((phase == "my" || phase == "ai")
            && countdown <= 5f && countdown > 4f
            && lanUrgeTurn != lanTurnSeq
            && (overlay == "" || netRole != "none"))
        {
            lanUrgeTurn = lanTurnSeq;
            if (rng.NextDouble() < 0.45)
            {
                string[] urges = { "urge1", "urge2", "urge3" };
                var others = new List<int>();
                for (int s = 0; s < 4; s++)
                    if (s != currentSeat) others.Add(s);
                LanSpeak(others[rng.Next(0, others.Count)],
                    urges[rng.Next(0, 3)]);
            }
        }

        // 房主远程真人超时：15 秒到由房主代打（照 main.gd _on_timeout）
        if (netRole == "host" && phase == "ai"
            && LanHostWaitsRemote(currentSeat) && countdown <= 0f)
        {
            LanHostRemoteTimeout(currentSeat);
            return;
        }

        // 浮层打开时联机计时继续走（Main.cs Update 对浮层暂停，
        // 这里补驱动；单机不受影响，结算面板等浮层关闭再弹）
        if (overlay != "" && netRole != "none")
            LanDriveNetTimers(dt);
    }

    private void LanHostRemoteTimeout(int seat)
    {
        if (lastPlaySeat >= 0 && lastPlaySeat != seat)
        {
            noBeat = false;
            DoPass(seat);
            broadcast = "考虑超时，自动不出";
            RefreshStatic();
        }
        else
        {
            var lead = GuandanEngine.TimeoutLead(hands[seat], roundLevel);
            if (lead.Count > 0)
            {
                DoPlay(seat, lead);
                broadcast = "考虑超时，系统帮你出了最小的牌";
                RefreshStatic();
            }
        }
    }

    // 浮层盖住牌桌时补驱动联机阶段计时（与 Main.cs Update 的
    // phase 分支同逻辑；overlay=="" 时由 Main.cs 自己驱动，不重入）
    private void LanDriveNetTimers(float dt)
    {
        switch (phase)
        {
            case "dealing":
                UpdateDealing(dt * LanDealSpeedFactor());
                break;
            case "tribute":
                tributeT -= dt;
                if (tributeT <= 0f)
                {
                    tributeT = -1f;
                    Clear(fxLayer);
                    if (netRole == "guest")
                    {
                        phase = currentSeat == 0 && !trustee ? "my" : "ai";
                        noBeat = false;
                        if (currentSeat == 0 && !trustee) CheckNoBeat();
                        RefreshTable();
                    }
                    else
                    {
                        BeginTurn(pendingLeader);
                    }
                }
                break;
            case "my":
                countdown -= dt;
                UpdateClockVisual();
                if (countdown <= 0f && netRole != "guest") OnTimeout();
                break;
            case "ai":
                countdown = Mathf.Max(0f, countdown - dt);
                UpdateClockVisual();
                if (netRole == "host" && LanHostWaitsRemote(currentSeat))
                {
                    if (countdown <= 0f) LanHostRemoteTimeout(currentSeat);
                    break;
                }
                aiTimer -= dt;
                if (aiTimer <= 0f && aiHasPending)
                {
                    int seat = currentSeat;
                    var cards = aiPendingCards;
                    aiHasPending = false;
                    if (cards == null || cards.Count == 0) DoPass(seat);
                    else DoPlay(seat, cards);
                }
                break;
            case "settling":
                // 结算面板不抢浮层：等 CloseOverlay 后 Main.cs 驱动
                break;
        }
    }
}
