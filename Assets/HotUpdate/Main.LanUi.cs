// 「一起来掼蛋」Unity 局域网联机 UI + 快照驱动（Main 的 partial 分部）。
//
// 对照 Godot 版 project/scripts/main.gd 的联机页与 _net_* 一组逻辑移植：
//  · 大厅：未进房时是在线/局域网统一骨架入口页（V1.7 定版：
//    左昵称胶囊+创建区，右可滚动房间列表，6 位房间号+
//    加入+粘贴邀请，双主题按钮；局域网开房生成 6 位房间号，
//    输号按号匹配发现房间，邀请链接带房主地址粘贴加入）；
//    建房/加入后是围桌椭圆桌 + 上下左右四
//    座位卡（对家上/右家右/左家左/房主下，主机坐标）、4 空座
//    虚线卡、房主每座「+ AI」/「移除」、真人准备、满 4 座才能
//    开始、状态/错误一行。等待中关大厅 = 离开房间。
//  · 局域网房主权威 / 在线服务器权威（所有人 guest 快照驱动）：
//    本文件实现 IGuandanNetGame 全部回调（NetHostStart /
//    NetRemotePlay / NetRemotePass / NetSetTrustee / 断线重连 /
//    NetMakeSnapshot / NetApplySnapshot / NetRoomEnded / NetReturnToRoom /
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
//    等意图或倒计时超时由房主代打（LanUpdate 里判）。
//  · 语音/气泡：出牌/不出/接风/压牌/炸弹嘲讽/剩张/头游/进贡抗贡/
//    开局招呼（只语音不气泡）/催促/结算台词照 main.gd 的 _speak
//    池子，房主把语音记入 recentNetVoices 随快照下发，客人按 seq
//    去重播放；本地播放走 Sound.cs 的 GuandanSound，BGM/音效/震动
//    开关每次使用前经 LanSyncSound 与设置同步。
//
// Main.cs 侧钩子已接好（LanInit / LanOpenLobby / BuildLanLobby /
// LanCloseLobby / LanUpdate / LanPrepareSingleGame /
// LanInterceptRestart / LanInterceptNextRound / LanInterceptGoHome /
// LanOnStartRound / LanGuestFinishDeal / LanOnTributeShown /
// LanHostWaitsRemote / LanOnBeginTurn / LanAdjustAiTimer /
// LanDealSpeedFactor / LanGuestSendPlay / LanGuestSendPass /
// LanOnPlay / LanOnPass / LanInterceptSetTrustee /
// LanAfterSetTrustee / LanOnSettle / LanGuestTributeDone 等），
// 改钩子签名时两边一起改。

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public partial class Main : IGuandanNetGame
{
    // 网页剪贴板/音频恢复经 AOT 桥 AotNative.CopyText/
    // ReadClipboard/ResumeAudio（extern 在 Boot，热更
    // 代码里不许 DllImport）
    // ------------------------------------------------------------ 联机状态
    private GuandanLan lan;
    private GuandanSound lanSound;
    private string netRole = "none"; // none / host / guest
    private readonly List<int> netHumanSeats = new List<int>();
    private readonly List<int> netTrusteeSeats = new List<int>();
    // 本地坐标：手动托管 / 断线托管（标志区分，Hayden 定）
    private readonly List<int> netManualTrusteeSeats = new List<int>();
    private readonly List<int> netDisconnectedSeats = new List<int>();
    private bool lanEmoteOpen;        // 快捷表情面板展开
    private bool lanSpectatorOpen;    // 观战名单面板展开
    private string lanEmoteToast = ""; // 观战表情提示行
    private string lanEmoteToastText = ""; // 观战表情原文（emoji 渲染用）
    private float lanEmoteToastUntil;
    // 大厅座位气泡（绝对座位号）：座位卡旁白气泡，同牌桌 bubble
    private readonly string[] lanLobbyBubbleText = new string[4];
    private readonly float[] lanLobbyBubbleUntil = new float[4];
    private readonly List<GameObject>[] lanLobbyBubbleObjs =
        { new List<GameObject>(), new List<GameObject>(),
          new List<GameObject>(), new List<GameObject>() };
    private readonly List<GameObject> lanEmoteToastObjs =
        new List<GameObject>();
    private int netMySeat;
    private int netEventSeq;
    private Dictionary<string, object> lastNetEvent;
    private int netVoiceSeq;
    private readonly List<Dictionary<string, object>> recentNetVoices =
        new List<Dictionary<string, object>>();
    private Dictionary<string, object> settlementInfo;
    private int guestLastEventSeq;
    private int guestLastVoiceSeq;
    // 已处理的语音序号跌落边界（旧纪元最大序号）：服务器
    // 本应跨局单调不清零（局域网房主 netEventSeq/netVoiceSeq
    // 同样从不清零）；万一对端序号回退（旧服务器新局清零/
    // 房间重建），靠它区分首次回退与重复快照，不吞不重复。
    private int guestVoiceBoundaryMark = -1;
    private int guestDealSeq = -1;
    private int dealSeqCounter;
    private Dictionary<string, object> pendingGuestSnapshot;
    private float guestDealStartedAt; // Time.realtimeSinceStartup
    private bool lanGuestDealWait;    // 客人发牌播完、等 playing 快照
    private readonly HashSet<int> guestAlarmSeats = new HashSet<int>();
    private readonly HashSet<int> lanAlarmSeats = new HashSet<int>();
    private bool netSelftestFast;
    private bool lanSettlementShown;
    private bool? guestResultWin; // null=结果未到，不播胜负音
    private bool lanSettlementPending; // 设置/规则盖住时先挂起结算面板
    private bool lanGreetPending;      // 本局首回合招呼语音未播
    private int lanTurnSeq;
    private int lanUrgeTurn = -1;
    private readonly Dictionary<int, string> lastPassKey =
        new Dictionary<int, string>();

    // 大厅输入框（重建大厅时保留已输入文本）
    private InputField lanNickInput;
    private string lanNickText = "";
    // WebGL HTML 输入框注册表：Unity 画布收不到 IME 组字，
    // 网页端点输入框弹浏览器原生输入（中文可组字选词）
    private readonly Dictionary<string, InputField> webInputs =
        new Dictionary<string, InputField>();
    private readonly Dictionary<string, string> webInputTitles =
        new Dictionary<string, string>();
    private int webInputSeq;
    private string webInputOpenId = "";
    private bool lanOnlineMode; // 大厅走在线入口（房间页与局域网共用）
    private float lanOnlineRoomsT; // 在线入口页房间列表自动刷新计时
    private bool lanLobbyRebuildPending; // 输入中暂缓的大厅重建
    private InputField lanCodeInput;
    private string lanCodeText = "";
    // 手机横屏键盘会遮住底部。顶行右侧给返回键保留 112 + 12。
    private bool topRoomInput;
    private void UsePlatformRoomLayout()
    {
        topRoomInput = Application.platform == RuntimePlatform.Android
            || Application.platform == RuntimePlatform.IPhonePlayer;
    }

    // 只规范纯房间号。邀请链接和文字仍由原有解析器识别，不拼接不同字段的数字。
    private static string NormalizeRoomEntry(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var digits = new System.Text.StringBuilder(6);
        foreach (char c in raw)
        {
            if (char.IsWhiteSpace(c)) continue;
            if (c >= '0' && c <= '9') digits.Append(c);
            else if (c >= '０' && c <= '９') digits.Append((char)('0' + (c - '０')));
            else return raw;
        }
        return digits.ToString();
    }

    // 规范化仅移除空白、等长替换全角数字。分别映射选区两端，保留反向选择。
    private static int RoomEntryOffset(string raw, int position)
    {
        int offset = 0;
        for (int i = 0; i < position && i < raw.Length; i++)
            if (!char.IsWhiteSpace(raw[i])) offset++;
        return offset;
    }

    private static bool CompleteRoomEntry(string code)
    {
        if (code == null || code.Length != 6) return false;
        foreach (char c in code) if (c < '0' || c > '9') return false;
        return true;
    }
    private InputField lanRoomPwdInput;
    private string lanRoomPwdText = "";
    private InputField lanPwdInput;
    private string lanPwdText = "";
    private string lanPwdPromptCode = "";
    // 密码弹窗独立层（入口缓存之上 45 层）：弹密码不再
    // 绕开在线入口缓存整页重建，入口页照常缓存秒出，
    // 弹窗单独建/藏；缓存未就绪时走原入口页内嵌弹窗兜底
    private GameObject lanPwdLayer;
    private InputField lanPwdLayerInput;
    private string lanPwdLayerSig = "";
    private bool lanPwdLayerShown;
    private float lanOnlineScrollY; // 在线房间列表滚动位置（重建保留）
    private float lanNearbyScrollY; // 附近房间列表滚动位置（重建保留）
    private bool lanCopyInvitePending; // 入口复制邀请：开房后自动复制
    private string lanLastErrorShown = ""; // 入口错误已弹 Toast 去重
    private RectTransform lanListContentRt; // 入口列表滚动内容
    private Transform lanScrollThumb;       // 入口列表滚动条滑块
    private float lanListViewTop, lanListViewH, lanListContentH;
    private float lanListThumbX, lanListThumbH;
    private int lanBadPwdSeenSeq;   // 已处理的 bad_password 序号
    private string lanInviteCode = ""; // 邀请链接/粘贴预填的房间号
    private bool lanPastePending; // 已点粘贴邀请、等剪贴板回调
    private int lanResumeFailedSeenSeq; // 已处理的回座失败序号
    private readonly string[] lanTableComboType =
        new string[4]; // 房主侧各座桌面牌型（含钢板意图）
    private static Sprite lanCrownSprite;
    // 入口页状态
    private Transform lanRefreshIcon;    // 刷新图标（搜索时旋转）
    private Transform lanSearchDot;      // 正在搜索绿点（呼吸）
    private float lanRefreshAngle;
    private float lanRefreshBoost;       // 点刷新后加速旋转衰减
    // 房间设置页状态
    private bool lanSettingsOpen;
    // 局域入口页预建缓存（启动/首页空闲分块建好藏着，点开
    // 直接显示）：原首次打开同步整页构建处理 37.5ms、尖峰
    // 61.9ms（13:08 日志）。签名只含风格/安全区/尺寸（稳定
    // 项）；错误/状态/附近房间是动态段，显示时原地刷新
    // 小字行/状态字/房间列表，不再因动态变化整页作废
    // （16:22 日志签名总变、预建白建、点开卡 80ms）。
    private GameObject lanEntryCache;
    private CanvasGroup lanEntryCacheGroup;
    private GraphicRaycaster lanEntryCacheRay;
    private Image lanEntryCacheDim;
    private string lanEntryCacheSig = "";
    private bool lanEntryCacheReady;
    private bool lanEntryCacheShown;
    private bool lanEntryPrebuildOff;
    private System.Collections.IEnumerator lanEntrySteps;
    private int lanEntryChunk;
    private float lanEntryTimer;
    private InputField lanEntryNickInput, lanEntryCodeInput;
    private Transform lanEntryRefreshIcon, lanEntrySearchDot;
    private Transform lanEntryScrollThumb;
    private RectTransform lanEntryListRt;
    private float lanEntryListViewTop, lanEntryListViewH;
    private float lanEntryListContentH;
    private float lanEntryListThumbX, lanEntryListThumbH;
    // 动态段登记（构建时写入全局、预建步后寄存缓存字段）
    private Text lanEntryNoteLabel, lanEntryStatusLabel;
    private GameObject lanEntryNoteBtn;
    private Image lanEntryDotImg;
    private Transform lanEntryListContent;
    private float lanEntryListCx, lanEntryListW;
    private float lanEntryBotCy;
    private string lanEntryDynSig = "";
    private Text lanDynNoteLabel, lanDynStatusLabel;
    private GameObject lanDynNoteBtn;
    private Image lanDynDotImg;
    private Transform lanDynListContent;
    private float lanDynListCx, lanDynListW, lanDynBotCy;
    private GameObject onlineEntryCache;
    private CanvasGroup onlineEntryCacheGroup;
    private GraphicRaycaster onlineEntryCacheRay;
    private Image onlineEntryCacheDim;
    private string onlineEntryCacheSig = "";
    private bool onlineEntryCacheReady;
    private bool onlineEntryCacheShown;
    private bool onlineEntryPrebuildOff;
    private System.Collections.IEnumerator onlineEntrySteps;
    private int onlineEntryChunk;
    private float onlineEntryTimer;
    private InputField onlineEntryNickInput, onlineEntryCodeInput;
    private Transform onlineEntryRefreshIcon, onlineEntrySearchDot;
    private Transform onlineEntryScrollThumb;
    private RectTransform onlineEntryListRt;
    private float onlineEntryListViewTop, onlineEntryListViewH;
    private float onlineEntryListContentH;
    private float onlineEntryListThumbX, onlineEntryListThumbH;
    // 动态段登记（构建时写入全局、预建步后寄存缓存字段）
    private Text onlineEntryNoteLabel, onlineEntryStatusLabel;
    private GameObject onlineEntryNoteBtn;
    private Image onlineEntryDotImg;
    private Transform onlineEntryListContent;
    private float onlineEntryListCx, onlineEntryListW;
    private float onlineEntryBotCy;
    private string onlineEntryDynSig = "";
    // 房间设置页预建缓存（立即开房点开秒出）：原同步整页
    // 构建处理 41-45ms（16:22 日志）。签名含风格/安全区/
    // 签名只含风格/安全区/尺寸/在线态，草稿/错误/自定义
    // 与密码文本不进签名，显示时原地刷新动态段（见
    // RefreshLanSettingsView）；预建只建新建页。
    private GameObject lanSetCache;
    private CanvasGroup lanSetCacheGroup;
    private GraphicRaycaster lanSetCacheRay;
    private Image lanSetCacheDim;
    private string lanSetCacheSig = "";
    private bool lanSetCacheReady;
    private bool lanSetCacheShown;
    private bool lanSetPrebuildOff;
    private System.Collections.IEnumerator lanSetSteps;
    private int lanSetChunk;
    private float lanSetTimer;
    private InputField lanSetCustomInput, lanSetRoomPwdInput;
    private GameObject onlineSetCache;
    private CanvasGroup onlineSetCacheGroup;
    private GraphicRaycaster onlineSetCacheRay;
    private Image onlineSetCacheDim;
    private string onlineSetCacheSig = "";
    private bool onlineSetCacheReady;
    private bool onlineSetCacheShown;
    private bool onlineSetPrebuildOff;
    private System.Collections.IEnumerator onlineSetSteps;
    private int onlineSetChunk;
    private float onlineSetTimer;
    private InputField onlineSetCustomInput, onlineSetRoomPwdInput;
    // 设置页动态段登记：草稿不进缓存签名，点选项只原地
    // 刷选中药丸/子行显隐/自定义行/摘要，不 Discard 整页。
    // 每份缓存一份登记，预建步间换入换出（同入口动态段）
    private class LanSetPill
    {
        public string Key;
        public int Index;
        public Image Bg;
        public Image Stroke;
        public Text Label;
    }
    private class LanSetView
    {
        public readonly List<LanSetPill> Pills =
            new List<LanSetPill>();
        public GameObject PassRow, RoundsRow, TimeRow;
        public GameObject CustomRow, PwdRow;
        public Text Title, Error, CustomLabel, CustomHint;
        public Text Summary, CreateLabel;
        public InputField CustomInput, PwdInput;
    }
    private LanSetView lanSetBuildingView;
    private LanSetView lanSetCacheView;
    private LanSetView onlineSetCacheView;

    // ------------------------------------------------------------ 骨架常驻（Hayden 18:36 拍板，复刻王者荣耀式）
    // 房间页/结算/进贡/表情/观战/确认/更新/公告：骨架
    // 启动期建好常驻隐藏，打开只显隐+原地填数据；动态段
    // （座位/底栏/名单行）按各自签名只重建本段，不再整页
    // Clear 销毁重建。签名只含结构输入（尺寸/安全区/风格/
    // 背景），状态变化不作废骨架。
    private class NavyView
    {
        public Button Btn;
        public Image Border;
        public Image Core;
        public Text Label;
        public float H;
    }
    private NavyView CaptureNavy(Button btn, float h)
    {
        var view = new NavyView { Btn = btn, H = h };
        if (btn == null) return view;
        var imgs = btn.GetComponentsInChildren<Image>(true);
        if (imgs.Length > 0) view.Border = imgs[0];
        if (imgs.Length > 2) view.Core = imgs[2];
        view.Label = btn.GetComponentInChildren<Text>(true);
        return view;
    }
    // NavyBtn 启用/禁用/主次原地换装（与 NavyBtn 同口径）
    private void RestyleNavy(NavyView view, bool prominent,
        bool enabled, string label)
    {
        if (view == null || view.Btn == null) return;
        if (view.Border != null)
            view.Border.color = enabled ? Gold
                : new Color(0.35f, 0.38f, 0.43f, 0.7f);
        if (view.Core != null)
        {
            Color top = !enabled ? new Color(0.13f, 0.15f, 0.19f)
                : prominent ? GoldLight : NavyLight;
            Color bot = !enabled ? new Color(0.08f, 0.09f, 0.12f)
                : prominent ? GoldDark : Navy;
            view.Core.sprite = GradRoundedSprite(top, bot,
                Mathf.Min(9f, (view.H - 2.4f) / 2f));
        }
        if (view.Label != null)
        {
            if (view.Label.text != label) view.Label.text = label;
            Color fg = prominent
                ? new Color(0.25f, 0.15f, 0f) : GoldLight;
            if (!enabled) fg = WithA(Cream, 0.45f);
            if (view.Label.color != fg) view.Label.color = fg;
        }
        if (view.Btn.interactable != enabled)
            view.Btn.interactable = enabled;
    }
    // 骨架容器：独立子画布+守卫射线器+CanvasGroup，建好
    // alpha 0 关射线藏着；显隐走 SetSkeletonVisible 关/
    // 开全部子画布（隐藏期不参与图集重排，同入口缓存）
    private GameObject MakeSkeleton(Transform parent, string name,
        out CanvasGroup group, out GraphicRaycaster ray,
        out Image dim, System.Action dimClick = null,
        bool withDim = true)
    {
        var go = new GameObject(name, typeof(RectTransform),
            typeof(Canvas), typeof(GuandanGuardRaycaster),
            typeof(CanvasGroup));
        go.transform.SetParent(parent, false);
        Full(go);
        ray = go.GetComponent<GraphicRaycaster>();
        ray.enabled = false;
        group = go.GetComponent<CanvasGroup>();
        group.alpha = 0f;
        group.blocksRaycasts = false;
        dim = !withDim ? null
            : dimClick != null
            ? MakePopupDim(go.transform, dimClick)
            : MakePopupDim(go.transform);
        if (dim != null) dim.raycastTarget = false;
        return go;
    }
    private void SetSkeletonVisible(GameObject go,
        CanvasGroup group, GraphicRaycaster ray, Image dim,
        bool visible)
    {
        if (go == null) return;
        SetCacheCanvases(go, visible);
        if (group != null)
        {
            group.alpha = visible ? 1f : 0f;
            group.blocksRaycasts = visible;
        }
        if (ray != null) ray.enabled = visible;
        if (dim != null) dim.raycastTarget = visible;
    }
    // 动态段容器：全屏透明段，段内绝对坐标与整页一致，
    // 段签名变才 Clear 本段重建，其余段不动
    private Transform MakeSegment(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        Full(go);
        return go.transform;
    }

    // 房间页骨架：面板/桌/标题/昵称框常驻，座位四段+底栏
    // 段+气泡段+提示段按签名原地更新（+AI 只动一座+底栏）
    private GameObject roomCache;
    private CanvasGroup roomGroup;
    private GraphicRaycaster roomRay;
    private Image roomDim;
    private string roomSig = "";
    private bool roomShown;
    private Text roomTitle, roomSub, roomCodeLabel;
    private Text roomCenterNote, roomStatus;
    private InputField roomNickInput;
    private NavyView roomSettingsView, roomInviteView;
    private readonly Transform[] roomSeatSeg = new Transform[4];
    private readonly string[] roomSeatSig = new string[4];
    private Transform roomBottomSeg, roomBubbleSeg, roomToastSeg;
    private string roomBottomSig, roomBubbleSig, roomToastSig;
    private string RoomSkeletonSig()
    {
        return W + "|" + SafeH + "|" + safeM + "|" + setBg;
    }

    // 表情/观战面板骨架：常驻容器在房间页与牌桌间换父层
    // 复用，打开只显隐+移位；观战名单段按名单签名重建本段
    private GameObject emoteCache, spectatorCache;
    private CanvasGroup emoteGroup, spectatorGroup;
    private GraphicRaycaster emoteRay, spectatorRay;
    private string emoteSig = "", spectatorSig = "";
    private bool emoteShown, spectatorShown;
    private System.Action emoteOnSent, spectatorOnChanged;
    private Transform spectatorSeg;
    private void EnsureEmoteSkeleton()
    {
        string sig = W + "|" + SafeH;
        if (emoteCache != null && emoteSig == sig) return;
        if (emoteCache != null) Destroy(emoteCache);
        Image dim;
        emoteCache = MakeSkeleton(overlayCacheLayer,
            "EmoteSkeleton", out emoteGroup, out emoteRay,
            out dim, null, false);
        emoteSig = sig;
        emoteShown = false;
        LanEmotePanel(emoteCache.transform, W / 2f, SafeH / 2f,
            null);
        SetSkeletonVisible(emoteCache, emoteGroup, emoteRay,
            null, false);
    }
    private void ShowEmotePanel(Transform layer, float cx,
        float cy, System.Action onSent)
    {
        EnsureEmoteSkeleton();
        emoteOnSent = onSent;
        if (emoteCache.transform.parent != layer)
            emoteCache.transform.SetParent(layer, false);
        Full(emoteCache);
        emoteCache.GetComponent<RectTransform>()
            .anchoredPosition = new Vector2(cx - W / 2f,
                -(cy - SafeH / 2f));
        emoteCache.transform.SetAsLastSibling();
        SetSkeletonVisible(emoteCache, emoteGroup, emoteRay,
            null, true);
        emoteShown = true;
    }
    private void HideEmotePanel()
    {
        if (emoteCache == null || !emoteShown) return;
        emoteShown = false;
        SetSkeletonVisible(emoteCache, emoteGroup, emoteRay,
            null, false);
    }
    private string SpectatorListSig()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(W).Append('|').Append(SafeH).Append('|')
            .Append(LanIsRoomHost() ? 1 : 0);
        if (lan != null)
            foreach (var sp in lan.Spectators)
                sb.Append('|').Append(sp.Id).Append(',')
                    .Append(sp.Nickname).Append(',')
                    .Append(sp.View);
        return sb.ToString();
    }
    private void EnsureSpectatorSkeleton()
    {
        if (spectatorCache != null) return;
        Image dim;
        spectatorCache = MakeSkeleton(overlayCacheLayer,
            "SpectatorSkeleton", out spectatorGroup,
            out spectatorRay, out dim, null, false);
        spectatorSeg = MakeSegment(spectatorCache.transform,
            "SpectatorSeg");
        spectatorSig = null;
        spectatorShown = false;
        SetSkeletonVisible(spectatorCache, spectatorGroup,
            spectatorRay, null, false);
    }
    private void ShowSpectatorPanel(Transform layer, float cx,
        float cy, System.Action onChanged)
    {
        EnsureSpectatorSkeleton();
        spectatorOnChanged = onChanged;
        string sig = SpectatorListSig();
        if (spectatorSig != sig)
        {
            spectatorSig = sig;
            Clear(spectatorSeg);
            LanSpectatorPanel(spectatorSeg, W / 2f, SafeH / 2f,
                null);
        }
        if (spectatorCache.transform.parent != layer)
            spectatorCache.transform.SetParent(layer, false);
        Full(spectatorCache);
        spectatorCache.GetComponent<RectTransform>()
            .anchoredPosition = new Vector2(cx - W / 2f,
                -(cy - SafeH / 2f));
        spectatorCache.transform.SetAsLastSibling();
        SetSkeletonVisible(spectatorCache, spectatorGroup,
            spectatorRay, null, true);
        spectatorShown = true;
    }
    private void HideSpectatorPanel()
    {
        if (spectatorCache == null || !spectatorShown) return;
        spectatorShown = false;
        SetSkeletonVisible(spectatorCache, spectatorGroup,
            spectatorRay, null, false);
    }

    // 返回房间确认窗骨架：全静态，签名=尺寸/安全区/风格
    private GameObject confirmCache;
    private CanvasGroup confirmGroup;
    private GraphicRaycaster confirmRay;
    private Image confirmDim;
    private string confirmSig = "";
    private bool confirmShown;
    private void EnsureReturnConfirmSkeleton()
    {
        string sig = W + "|" + SafeH + "|" + btnStyle;
        if (confirmCache != null && confirmSig == sig) return;
        if (confirmCache != null) Destroy(confirmCache);
        confirmCache = MakeSkeleton(overlayCacheLayer,
            "ReturnConfirmSkeleton", out confirmGroup,
            out confirmRay, out confirmDim,
            LanCancelReturnToRoom);
        confirmDim.color =
            new Color(0.01f, 0.03f, 0.08f, 0.55f);
        confirmSig = sig;
        confirmShown = false;
        bool esport = btnStyle == "esport";
        float pw = Mathf.Min(500f, W - 48f);
        float ph = 250f;
        float cx = W / 2f;
        float cy = SafeH / 2f;
        var root = confirmCache.transform;
        InfoPanelAt(root, cx, cy, pw, ph);
        Label(root, "当前正在对局中", 32,
            esport ? Color.white
                : new Color(1.0f, 0.93f, 0.78f),
            cx, cy - 62f, pw - 48f, 44);
        Label(root, "回大厅继续等，或直接退出房间？",
            25, StyleFg(), cx, cy - 8f, pw - 48f, 36);
        Btn(root, "取消", cx - 152f, cy + 72f, 140f, 54f,
            false, 20, LanCancelReturnToRoom);
        Btn(root, "回大厅", cx, cy + 72f, 140f, 54f,
            true, 20, LanConfirmReturnToRoom);
        Btn(root, "退出房间", cx + 152f, cy + 72f, 140f,
            54f, false, 20, LanExitRoomFromConfirm);
        SetSkeletonVisible(confirmCache, confirmGroup,
            confirmRay, confirmDim, false);
    }
    private void HideReturnConfirm()
    {
        if (confirmCache == null || !confirmShown) return;
        confirmShown = false;
        SetSkeletonVisible(confirmCache, confirmGroup,
            confirmRay, confirmDim, false);
    }
    private RoomSettings lanDraft = new RoomSettings();
    private InputField lanCustomInput;
    private string lanCustomText = "";
    private bool lanInviteOn;
    private bool lanLobbyPinnedInGame; // 客人/观战局内打开大厅时保持，不被快照关掉
    // 不洗牌收牌堆：本局已打出的牌按出牌顺序记录（LanOnPlay），
    // 结算时拼上各家剩余手牌凑满 108 张存为上一局收牌顺序
    // （LanOnSettle），下一局不洗牌只切牌不洗直接轮发。
    // 第一局（无上一局记录）模拟一局打完的收牌堆，见
    // LanSimulateCollectPile。只在本地权威路径记录（单机/局域网
    // 房主走 DoPlay；客人/在线走快照不本地出牌，不记录）。
    private readonly List<Card> lanCollectPile = new List<Card>();
    private readonly HashSet<int> lanCollectIds = new HashSet<int>();
    private List<Card> lanLastCollect; // 上一局完整收牌顺序（108 张）
    // 对局规则运行态（房主权威，客人随快照同步显示）
    private int lanRoundsPlayed;
    private float lanMatchStartAt = -1f;
    private readonly int[] lanFlipFails = { 0, 0 };
    private string lanMatchEndNote = "";
    private RoomSettings RoomCfg
    {
        get
        {
            return netRole != "none" && lan != null
                ? lan.Settings : new RoomSettings();
        }
    }

    // 当前是不是房主（局域网 hosting / 在线 hostSeat==自己）
    private bool LanIsRoomHost()
    {
        return lan != null && lan.IsRoomHost();
    }

    // 进房后改房间设置（在线房主走服务器同步、局域网房主走
    // 大厅广播）：已进房、是房主、未开局
    private bool LanEditingRoomSettings()
    {
        return lan != null && lan.State != "idle" && !lan.InGame
            && LanIsRoomHost();
    }

    private bool IsSpectatorView
    {
        get { return lan != null && lan.IsSpectator && netRole == "guest"; }
    }

    private float EffectiveTurnSeconds
    {
        get
        {
            int v = RoomCfg.TurnSeconds;
            return v == 0 ? 0f : v;
        }
    }

    private void LanResetMatchRules()
    {
        // 新整场第一局没有上一局收牌堆，不洗牌走模拟收牌堆
        lanCollectPile.Clear();
        lanCollectIds.Clear();
        lanLastCollect = null;
        lanRoundsPlayed = 0;
        lanMatchStartAt = Time.realtimeSinceStartup;
        lanFlipFails[0] = 0;
        lanFlipFails[1] = 0;
        lanMatchEndNote = "";
    }

    // ------------------------------------------------------------ 初始化/声音
    private void LanInit()
    {
        UsePlatformRoomLayout();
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
            // CG 启动门未放行不自动回座：门内连上原房间
            // 会听见对局报牌/BGM（热更新重启实测）。
            // 进首页后由 LanResumeAfterLaunch 补跑。
            if (launchDone) LanStartupResumeOrInvite();
        }
    }

    private bool lanResumeAfterLaunchDone;
    // CG 门放行进首页后补跑启动分流（自动回座/邀请预填），
    // 只跑一次；门期间不连原房间、不播对局声音。
    private void LanResumeAfterLaunch()
    {
        if (lanResumeAfterLaunchDone || lan == null) return;
        lanResumeAfterLaunchDone = true;
        LanStartupResumeOrInvite();
    }

    // 启动分流（V1.6）：网页邀请链接带 room 参数且不是自己
    // 上次的房间 -> 打开在线页预填房间号（不自动加入，等填
    // 昵称/密码点加入）；有回座记录 -> 自动回原房间原座位；
    // 邀请号就是回座房（重载邀请页）走回座，不重复预填
    private void LanStartupResumeOrInvite()
    {
        string invite = "";
#if UNITY_WEBGL && !UNITY_EDITOR
        invite = GuandanLan.ExtractRoomCode(
            Application.absoluteURL ?? "");
#endif
        if (invite != "" && invite != lan.ResumeRoomCode())
        {
            lanCodeText = invite;
            lanInviteCode = invite;
            lanOnlineMode = true;
            overlay = "lan";
            BuildLanLobby();
            return;
        }
        if (lan.TryAutoResume())
        {
            lanOnlineMode = true;
            overlay = "lan";
            BuildLanLobby();
            return;
        }
        if (invite != "")
        {
            // 回座记录已过期：按邀请预填，手动加入
            lanCodeText = invite;
            lanInviteCode = invite;
            lanOnlineMode = true;
            overlay = "lan";
            BuildLanLobby();
        }
    }

    // 粘贴邀请：点按钮才读剪贴板（iOS 此时弹粘贴许可，
    // 拒绝/空走提示）；网页走 jslib 异步回调，读不了降级
    // 提示手动输入
    private void LanPasteInvite()
    {
        LanCaptureInputs();
        LanClick();
        lanPastePending = true;
#if UNITY_WEBGL && !UNITY_EDITOR
        AotNative.ReadClipboard();
#else
        LanApplyClipboardText(GUIUtility.systemCopyBuffer);
#endif
    }

    public void WebClipboardText(string text)
    {
        LanApplyClipboardText(text);
    }

    public void WebClipboardError(string unused)
    {
        if (!lanPastePending) return; // 过期/非本次回调不处理
        lanPastePending = false;
        if (overlay != "lan") return;
        ShowToast("浏览器不让读剪贴板，请手动输房间号");
    }

    // 填房间号必须同步写进输入框：BuildLanLobby 重建前会
    // LanCaptureInputs 读旧输入框，只改 lanCodeText 会被旧空值覆盖
    private void LanSetCodeText(string code)
    {
        lanCodeText = code;
        if (lanCodeInput != null) lanCodeInput.text = code;
    }

    private void LanApplyClipboardText(string text)
    {
        // 状态校验：只处理本次点粘贴的回调，且仍停留在
        // 入口页未进房时才处理；异步回调迟到（已离开/
        // 已加入房间）直接丢弃，不改房间号不弹提示
        if (!lanPastePending) return;
        lanPastePending = false;
        if (overlay != "lan" || lan == null
            || lan.State != "idle") return;
        string clip = NormalizeRoomEntry(text);
        string lanHost, lanCode;
        int lanPort;
        bool isLanInvite = GuandanLan.ExtractLanInvite(clip,
            out lanHost, out lanPort, out lanCode);
        if (lanOnlineMode)
        {
            if (isLanInvite)
            {
                ShowToast("这是局域网邀请，去「局域网联机」粘贴");
                return;
            }
            string code = GuandanLan.ExtractRoomCode(clip);
            if (code == "")
            {
                ShowToast("剪贴板里没找到房间号，请手动输入");
                return;
            }
            LanSetCodeText(code);
            lanInviteCode = code;
            ShowToast("已填房间号 " + code + "，点「加入」进房");
            BuildLanLobby();
            return;
        }
        // 局域网：邀请链接带房主地址直接加入；只有房间号
        // 先填号，点「加入」按号匹配附近发现结果
        LanCaptureInputs();
        lan.Nickname = (lanNickText ?? "").Trim();
        if (isLanInvite)
        {
            if (lanCode != "") lanCodeText = lanCode;
            lan.JoinLanInvite(clip);
            return;
        }
        string onlyCode = GuandanLan.ExtractRoomCode(clip);
        if (onlyCode == "")
        {
            ShowToast("剪贴板里没找到局域网邀请，请手动输房间号");
            return;
        }
        LanSetCodeText(onlyCode);
        ShowToast("已填房间号 " + onlyCode + "，点「加入」进房");
        BuildLanLobby();
    }

    // BGM/音效/震动开关与设置同步。必须走 SetSfx/SetVib（不要
    // 直接给字段赋值）：关音效时 SetSfx 会清语音队列并停掉正在
    // 播/解码的一条，直接赋值绕过清理会残留旧语音。
    private void LanSyncSound()
    {
        if (lanSound == null) return;
        lanSound.SetBgm(setBgm);
        lanSound.SetSfx(setSfx);
        lanSound.SetVib(setVib);
        lanSound.SetVolumes(setVolBgm / 100f, setVolSfx / 100f,
            setVolVoice / 100f);
    }

    // 音色跟头像性别走，不按座位：男头像/self 只用男声
    // 0/1、女头像只用女声 2/3，同性别按座位顺序分两种
    // 音色（同性别超过 2 人时轮换复用，性别绝不串）。
    // 快捷短语与出牌语音都走 Speak(seat)，同受此映射。
    private void ApplyVoiceSpeakersFromAvatars()
    {
        if (lanSound == null) return;
        var speakers = new int[4];
        int maleIdx = 0, femaleIdx = 0;
        for (int seat = 0; seat < 4; seat++)
        {
            string key = avatarKeys[seat] ?? "";
            if (key.StartsWith("female"))
                speakers[seat] = 2 + (femaleIdx++ % 2);
            else
                speakers[seat] = maleIdx++ % 2;
        }
        lanSound.SetVoiceSpeakers(speakers);
    }

    private void LanClick()
    {
        LanSyncSound();
        // 网页版声音要用户手势解锁：联机按钮点击就是手势，
        // 不解锁人物语音不预加载、整局没声音
        if (lanSound != null) lanSound.StartBgm();
#if UNITY_WEBGL && !UNITY_EDITOR
        AotNative.ResumeAudio();
#endif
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

    // 清人物语音队列（跨局/跨房/回房间）：Sound 无公开清队列
    // 接口，借 SetSfx(false) 清队列+停当前条，再按设置恢复。
    // 协调者若给 Sound 加 ClearVoiceQueue() 可替换本实现。
    private void LanClearVoiceQueue()
    {
        if (lanSound == null) return;
        lanSound.SetSfx(false);
        LanSyncSound();
    }

    private void LanResetNet()
    {
        LanClearVoiceQueue();
        lanLobbyPinnedInGame = false;
        lanInviteOn = false;
        lanSettingsOpen = false;
        lanCollectPile.Clear();
        lanCollectIds.Clear();
        lanLastCollect = null;
        netSelftestFast = false;
        pendingGuestSnapshot = null;
        lanGuestDealWait = false;
        netRole = "none";
        netHumanSeats.Clear();
        netTrusteeSeats.Clear();
        netManualTrusteeSeats.Clear();
        netDisconnectedSeats.Clear();
        netMySeat = 0;
        lastNetEvent = null;
        recentNetVoices.Clear();
        guestLastEventSeq = 0;
        guestLastVoiceSeq = 0;
        guestVoiceBoundaryMark = -1;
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


    // 发牌类型：随机 / 不洗牌（真不洗牌，见下）/ 牌力均衡
    // （重发到四家牌力分接近为止，最多试 200 次取最均衡一手）
    private List<List<Card>> LanDealHands(int level)
    {
        string type = RoomCfg.DealType;
        if (netRole == "none" || type == "random")
            return GuandanEngine.Deal(level);
        if (type == "noshuffle")
            return LanDealNoShuffle(level);
        List<List<Card>> best = null;
        double bestScore = double.MaxValue;
        // 试发上限 120 + 时间预算约 6ms（至少试 24 次）：
        // 快设备试满保质量，慢设备到时即停不卡主线程；
        // 均衡度取已试中的最优，质量随试次单调不降。
        float dealDeadline = Time.realtimeSinceStartup + 0.006f;
        for (int trial = 0; trial < 120; trial++)
        {
            if (trial >= 24 && (trial & 7) == 0
                && Time.realtimeSinceStartup > dealDeadline)
                break;
            var hands = GuandanEngine.Deal(level);
            var scores = new double[4];
            for (int seat = 0; seat < 4; seat++)
                scores[seat] = LanHandPowerScore(hands[seat], level);
            double mean = (scores[0] + scores[1] + scores[2]
                + scores[3]) / 4.0;
            double varSum = 0;
            for (int seat = 0; seat < 4; seat++)
                varSum += (scores[seat] - mean) * (scores[seat] - mean);
            if (varSum < bestScore)
            {
                bestScore = varSum;
                best = hands;
                if (varSum <= 8) break;
            }
        }
        return best;
    }

    // 牌力均衡单家评分（服务器同规则，公式以此为准）：
    //   大王 +6 / 小王 +5 / A +3 / 级牌（非 A 时）+2，
    //   逐张计（级牌是 A 时只计 A 的 +3，不叠加）；
    //   同点数 >=4 张：+ 张数*4（王不计入同点数）；
    //   同花顺：每组 +22，按 LanCountSflushes 贪心不重叠提取
    //   （含逢人配补缺口）。与炸弹/大牌分可重叠计（启发式）。
    private static double LanHandPowerScore(List<Card> hand, int level)
    {
        double score = 0;
        string levelText = GuandanEngine.RankText(level);
        var byRank = new Dictionary<string, int>();
        foreach (var c in hand)
        {
            if (c.Rank == "大王") score += 6;
            else if (c.Rank == "小王") score += 5;
            else
            {
                int n;
                byRank.TryGetValue(c.Rank, out n);
                byRank[c.Rank] = n + 1;
                if (c.Rank == "A") score += 3;
                else if (c.Rank == levelText)
                    score += 2;
            }
        }
        foreach (var kv in byRank)
            if (kv.Value >= 4) score += kv.Value * 4;
        score += LanCountSflushes(hand, level) * 22;
        return score;
    }

    // 同花顺组数（贪心不重叠提取，确定性规则供服务器对齐）：
    //   逢人配 = 红桃级牌，单独计数 W，不进花色点数表；
    //   每花色点数表 cnt[2..14]（A=14，王不计）；
    //   反复找窗口 start=1..10（面值 start..start+4，1 视为 A，
    //   即 A2345 / 23456 / ... / 10JQKA），missing = 窗口内
    //   cnt 为 0 的面值个数；missing <= W 时可成组；
    //   每轮取 missing 最小者，相同取 start 最大者；扣掉窗口
    //   内各面值 1 张、W -= missing，组数 +1，直到无可成组。
    //   红桃窗口含级牌面值时 cnt 恒 0（红桃级牌都是逢人配），
    //   由逢人配作本点牌补上，与引擎判定一致。
    private static int LanCountSflushes(List<Card> hand, int level)
    {
        int wilds = 0;
        var cnt = new int[4, 15]; // [花色 0♠1♥2♣3♦, 点数 2..14]
        foreach (var c in hand)
        {
            if (GuandanEngine.IsWild(c, level)) { wilds++; continue; }
            int suit = GuandanEngine.CardSuitInt(c);
            int rank = GuandanEngine.CardRankInt(c);
            if (suit >= 0 && rank >= 2 && rank <= 14)
                cnt[suit, rank]++;
        }
        int groups = 0;
        while (true)
        {
            int bestSuit = -1, bestStart = -1, bestMissing = int.MaxValue;
            for (int suit = 0; suit < 4; suit++)
                for (int start = 1; start <= 10; start++)
                {
                    int missing = 0;
                    for (int i = 0; i < 5; i++)
                    {
                        int face = start + i == 1 ? 14 : start + i;
                        if (cnt[suit, face] == 0) missing++;
                    }
                    if (missing > wilds) continue;
                    if (missing < bestMissing
                        || (missing == bestMissing
                            && start > bestStart))
                    {
                        bestMissing = missing;
                        bestSuit = suit;
                        bestStart = start;
                    }
                }
            if (bestSuit < 0) break;
            for (int i = 0; i < 5; i++)
            {
                int face = bestStart + i == 1 ? 14 : bestStart + i;
                if (cnt[bestSuit, face] > 0) cnt[bestSuit, face]--;
            }
            wilds -= bestMissing;
            groups++;
        }
        return groups;
    }

    // 真不洗牌：拿上一局收牌顺序（出牌顺序 + 结算时各家剩余
    // 手牌，LanOnPlay/LanOnSettle 记录）只切牌不洗发四家。
    // 第一局无记录时模拟一局刚打完的收牌堆
    // （LanSimulateCollectPile），效果与后续局一致。
    // 切牌点在牌堆中段随机（20..87），模拟真人切牌。
    // 发牌一手 9 张轮发（不是逐张）：收牌堆里组合成串，逐张
    // 轮发会把每串均匀拆给四家，模拟实测炸弹反而比随机少
    // （0.79 对 1.38 组/手）；一手 9 张（108/(9*4)=3 轮、
    // 每家正好 27 张）保留成串效果最强，模拟炸弹约 2.45
    // 组/手（3 张约 2.02、随机约 1.40）。服务器同规则。
    private List<List<Card>> LanDealNoShuffle(int level)
    {
        // 收牌堆一次性消费：用过即清，同一堆不重复发第二局
        // （重开/改发牌类型再切回也不会复用旧堆）
        List<Card> pile = lanLastCollect;
        lanLastCollect = null;
        if (pile == null || pile.Count != 108)
            pile = LanSimulateCollectPile(level);
        if (pile.Count != 108) // 兜底：牌堆异常退回随机发牌
            return GuandanEngine.Deal(level);
        int cut = rng.Next(20, 88);
        var hands = new List<List<Card>>
        {
            new List<Card>(), new List<Card>(),
            new List<Card>(), new List<Card>(),
        };
        for (int i = 0; i < 108; i++)
            hands[(i / 9) % 4].Add(pile[(cut + i) % 108]);
        for (int seat = 0; seat < 4; seat++)
            hands[seat] = GuandanEngine.SortHand(hands[seat], level);
        return hands;
    }

    // 模拟刚打完一局的收牌堆（第一局不洗牌用）：
    //   随机发四家手牌 -> 每家一键理牌拆成组合列（炸弹/同花顺/
    //   顺子/连对/三带二/三张/对子/单张，整手不重不漏）->
    //   按一局出牌进程模拟收牌顺序：领出者出一组，其余三家
    //   依次以 65% 概率跟一组同张数组（取最小的一组，模拟
    //   管牌）、否则不出；领出优先出小组合，炸弹类留到后段
    //   （每家只剩炸弹类或全局过半后才领出）；一轮打完由最后
    //   出牌者领出下一轮。某家出完后其余继续，最后剩下的
    //   组合按座位顺序拼在堆尾（末游剩余手牌）。
    //   结果：108 张不重不漏，组合成串、大小牌成簇，与真实
    //   收牌堆同分布量级；每局随机不同。
    private List<Card> LanSimulateCollectPile(int level)
    {
        var hands = GuandanEngine.Deal(level);
        var groups = new List<List<GroupColumn>>();
        for (int seat = 0; seat < 4; seat++)
        {
            var cols = GuandanEngine.GroupHand(hands[seat], level);
            // 出牌顺序键：非炸弹按主牌点数升序（级牌 90/王 99+
            // 自然靠后），炸弹类整体后移；加随机噪声打散同键
            // （噪声预先定死，比较器内不取随机，防排序不一致）
            var noise = new Dictionary<GroupColumn, double>();
            foreach (var g in cols) noise[g] = rng.NextDouble() * 6;
            cols.Sort((a, b) =>
            {
                double ka = LanSimGroupKey(a) + noise[a];
                double kb = LanSimGroupKey(b) + noise[b];
                return ka < kb ? -1 : ka > kb ? 1 : 0;
            });
            groups.Add(cols);
        }
        var pile = new List<Card>(108);
        int leader = rng.Next(0, 4);
        int guard = 0;
        while (pile.Count < 108 && guard++ < 400)
        {
            // 找下一个还有牌的领出者（顺时针找）
            int lead = -1;
            for (int k = 0; k < 4; k++)
                if (groups[(leader + k) % 4].Count > 0)
                { lead = (leader + k) % 4; break; }
            if (lead < 0) break;
            // 只剩一家有牌：剩余组合整段拼堆尾（末游余牌）
            int alive = 0;
            for (int seat = 0; seat < 4; seat++)
                if (groups[seat].Count > 0) alive++;
            if (alive == 1)
            {
                foreach (var g in groups[lead]) pile.AddRange(g.Cards);
                groups[lead].Clear();
                break;
            }
            var leadGroup = LanSimTakeLead(groups[lead],
                pile.Count >= 54);
            if (leadGroup == null) break;
            pile.AddRange(leadGroup.Cards);
            int lastPlayed = lead;
            for (int k = 1; k < 4; k++)
            {
                int seat = (lead + k) % 4;
                if (groups[seat].Count == 0) continue;
                if (rng.NextDouble() >= 0.65) continue; // 不出
                var follow = LanSimTakeFollow(groups[seat],
                    leadGroup.Cards.Count);
                if (follow == null) continue;
                pile.AddRange(follow.Cards);
                lastPlayed = seat;
            }
            leader = lastPlayed;
        }
        // 兜底：模拟未收完的组合按座位顺序拼尾，保证 108 张
        for (int seat = 0; seat < 4; seat++)
            foreach (var g in groups[seat]) pile.AddRange(g.Cards);
        return pile;
    }

    private static double LanSimGroupKey(GroupColumn g)
    {
        // 炸弹类（炸弹/同花顺/天王炸）留到后段出
        return (g.IsBomb ? 200 : 0) + g.MainRank;
    }

    // 领出一组：优先最小的非炸弹组；allowBomb（过半）或只剩
    // 炸弹类时才领炸弹类里最小的一组
    private static GroupColumn LanSimTakeLead(
        List<GroupColumn> cols, bool allowBomb)
    {
        if (cols.Count == 0) return null;
        int pick = 0;
        if (!allowBomb)
            for (int i = 0; i < cols.Count; i++)
                if (!cols[i].IsBomb) { pick = i; break; }
        var g = cols[pick];
        cols.RemoveAt(pick);
        return g;
    }

    // 跟一组同张数的非炸弹组（取主牌最小者，模拟刚好管上）；
    // 没有同张数组则不出（不轻易炸）
    private static GroupColumn LanSimTakeFollow(
        List<GroupColumn> cols, int count)
    {
        int pick = -1;
        for (int i = 0; i < cols.Count; i++)
        {
            if (cols[i].IsBomb || cols[i].Cards.Count != count)
                continue;
            if (pick < 0
                || cols[i].MainRank < cols[pick].MainRank)
                pick = i;
        }
        if (pick < 0) return null;
        var g = cols[pick];
        cols.RemoveAt(pick);
        return g;
    }

    // 房间规则结算：过几（必打封顶/打过结束/翻山三把不过回2）、
    // 局数（打满按级别高低定胜负）、对局时间（到时结算本局后结束）。
    // 返回整场是否结束，note 为结算文案补充。
    private bool LanApplyMatchRules(SettleResult res, int[] prevIdx,
        out string note)
    {
        note = "";
        lanRoundsPlayed++;
        var cfg = RoomCfg;
        if (netRole == "none") return res.MatchWin;
        if (cfg.RuleMode == "rounds" || cfg.RuleMode == "time")
        {
            if (cfg.RuleMode == "rounds" && lanRoundsPlayed < cfg.Rounds) return false;
            if (cfg.RuleMode == "time" && (lanMatchStartAt < 0
                || Time.realtimeSinceStartup - lanMatchStartAt < cfg.Minutes * 60f)) return false;
            note = GuandanEngine.MatchReason(cfg.RuleMode, cfg.PassTarget,
                cfg.Rounds, cfg.Minutes, teamLevelIdx[0] == teamLevelIdx[1]);
            lanMatchEndNote = note;
            return true;
        }
        int targetIdx = cfg.PassTarget == "8" ? 6
            : cfg.PassTarget == "10" ? 8 : 12;
        int win = res.WinTeam;
        if (prevIdx[win] >= targetIdx && res.PartnerRank != 4)
        {
            note = GuandanEngine.MatchReason(cfg.RuleMode, cfg.PassTarget,
                cfg.Rounds, cfg.Minutes, false);
            lanMatchEndNote = note;
            return true;
        }
        if (cfg.PassTarget == "flip" && prevIdx[win] >= 12
            && res.PartnerRank == 4)
        {
            lanFlipFails[win]++;
            if (lanFlipFails[win] >= 3)
            {
                teamLevelIdx[win] = 0;
                roundLevel = 2;
                lanFlipFails[win] = 0;
                note = "翻山三把不过，回到打 2。";
            }
            else
            {
                note = "翻山第 " + lanFlipFails[win]
                    + " 把不过（3把不过回2）。";
            }
            return false;
        }
        if (teamLevelIdx[win] > targetIdx)
        {
            teamLevelIdx[win] = targetIdx; // 必打封顶
            roundLevel = targetIdx + 2;
            note = GuandanEngine.RankText(roundLevel) + "必打。";
        }
        return false;
    }

    // ------------------------------------------------------------ 大厅 UI
    private void LanOpenLobby()
    {
        LanInit();
        LanClick();
        lanOnlineMode = false;
        overlay = "lan";
        BuildLanLobby();
        if (state == "table") { RefreshAction(); RefreshClock(); }
    }

    // 在线联机入口：未进房走在线入口页（创建/输房间号），
    // 进房后与局域网共用房间页（座位/准备/开始/AI/观战）。
    private void OnlineOpenLobby()
    {
        LanInit();
        LanClick();
        lanOnlineMode = true;
        overlay = "lan";
        BuildLanLobby();
        if (state == "table") { RefreshAction(); RefreshClock(); }
    }

    // 关大厅：等待中关大厅 = 离开房间（照正式版/Godot _close_overlay）；
    // 对局中关大厅 = 回牌桌（客人/观战查看大厅、房主确认后已回房间）
    private void LanCloseLobby()
    {
        lanPastePending = false;
        lanCopyInvitePending = false;
        lanScrollThumb = null;
        lanListContentRt = null;
        lanLobbyPinnedInGame = false;
        LanCaptureInputs();
        if (lan != null) lan.StopDiscovery();
        lanRefreshIcon = null;
        lanSearchDot = null;
        // 重连中关大厅也直接离开停重试（不回牌桌干等）
        bool leave = lan != null && lan.State != "idle"
            && !lan.SelftestRunning
            && (!lan.InGame || lan.IsReconnecting);
        overlay = "";
        HideRoomPage();
        HideLanPwdPrompt();
        HideLanEntryCache();
        HideOnlineEntryCache();
        HideLanSettingsCache();
        HideOnlineSettingsCache();
        Clear(overlayLayer);
        lanNickInput = null;
        lanCodeInput = null;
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
        if (state == "table")
        {
            RefreshAction();
            RefreshClock();
            LanAfterCloseOverlay(); // 大厅盖住时挂起的结算在此弹出
        }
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
        if (lanCodeInput != null) lanCodeText = lanCodeInput.text;
        if (lanCustomInput != null) lanCustomText = lanCustomInput.text;
        if (lanRoomPwdInput != null) lanRoomPwdText = lanRoomPwdInput.text;
        if (lanPwdInput != null) lanPwdText = lanPwdInput.text;
    }

    // 联机大厅分发：入口/设置走各自整页缓存，房间页走
    // 骨架常驻（ShowRoomPage），不再整页 Clear 重建
    private void BuildLanLobby()
    {
        LanInit();
        lanLobbyRebuildPending = false;
        LanCaptureInputs();
        if (TryShowLanEntryCache())
        { HideRoomPage(); HideLanPwdPrompt(); return; }
        if (TryShowOnlineEntryCache())
        { HideRoomPage(); SyncLanPwdPrompt(); return; }
        if (TryShowLanSettingsCache())
        { HideRoomPage(); HideLanPwdPrompt(); return; }
        if (TryShowOnlineSettingsCache())
        { HideRoomPage(); HideLanPwdPrompt(); return; }
        HideLanPwdPrompt();
        HideLanEntryCache();
        HideOnlineEntryCache();
        HideLanSettingsCache();
        HideOnlineSettingsCache();
        // 房间设置页：未进房建房时、或进房后房主改设置时都画
        if (lanSettingsOpen && !lan.SelftestRunning
            && (lan.State == "idle" || LanEditingRoomSettings()))
        {
            HideRoomPage();
            Clear(overlayLayer);
            lanNickInput = null;
            lanCodeInput = null;
            lanCustomInput = null;
            overlayDim = MakePopupDim(overlayLayer);
            BuildLanSettingsPage();
            return;
        }
        if (lanSettingsOpen && lan.State != "idle")
            lanSettingsOpen = false;
        // 未进房：附近房间发现页（定版 UI 全屏）
        if (lan.State == "idle" && !lan.SelftestRunning)
        {
            HideRoomPage();
            Clear(overlayLayer);
            lanNickInput = null;
            lanCodeInput = null;
            lanCustomInput = null;
            lanRefreshIcon = null;
            lanSearchDot = null;
            lanScrollThumb = null;
            lanListContentRt = null;
            overlayDim = MakePopupDim(overlayLayer);
            if (lanOnlineMode) BuildOnlineEntryPage();
            else BuildLanDiscoveryPage();
            return;
        }
        ShowRoomPage();
    }

    private void RoomGeom(out float px, out float py,
        out float pw, out float ph, out float cx, out float cy)
    {
        pw = Mathf.Min(836f, W - 28f);
        ph = Mathf.Min(412f, SafeH - 12f);
        px = (W - pw) / 2f;
        py = (SafeH - ph) / 2f;
        cx = W / 2f;
        cy = py + 218f;
    }

    // 房间页骨架：面板/桌/标题/昵称框/设置邀请钮建一次
    // 常驻；座位/底栏/气泡/提示为动态段（见 RefreshRoomView）
    private void EnsureRoomSkeleton()
    {
        string sig = RoomSkeletonSig();
        if (roomCache != null && roomSig == sig) return;
        if (roomCache != null) Destroy(roomCache);
        roomCache = MakeSkeleton(overlayCacheLayer,
            "RoomSkeleton", out roomGroup, out roomRay,
            out roomDim);
        roomSig = sig;
        roomShown = false;
        for (int i = 0; i < 4; i++)
        {
            roomSeatSeg[i] = null;
            roomSeatSig[i] = null;
        }
        roomBottomSig = null;
        roomBubbleSig = null;
        roomToastSig = null;
        float px, py, pw, ph, cx, cy;
        RoomGeom(out px, out py, out pw, out ph, out cx, out cy);
        float pcx = cx, pcy = py + ph / 2f;
        Transform keep = overlayLayer;
        overlayLayer = roomCache.transform;
        try
        {
            LanShadow(pcx, pcy, pw, ph, 0.65f, 24f, 12f);
            var maskGo = new GameObject("LanPanelMask",
                typeof(RectTransform), typeof(Image),
                typeof(Mask));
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
                var rawGo = new GameObject("LanPanelBg",
                    typeof(RectTransform), typeof(RawImage));
                rawGo.transform.SetParent(maskGo.transform, false);
                PlaceIn(rawGo, 0, 0, pw, ph);
                var raw = rawGo.GetComponent<RawImage>();
                raw.texture = bgTex;
                raw.color = new Color(1f, 1f, 1f, 0.85f);
                raw.raycastTarget = false;
                float texAspect = (float)bgTex.width
                    / Mathf.Max(1, bgTex.height);
                float dstAspect = pw / ph;
                if (texAspect > dstAspect)
                {
                    float uw = dstAspect / texAspect;
                    raw.uvRect = new Rect((1f - uw) / 2f, 0f,
                        uw, 1f);
                }
                else
                {
                    float uh = texAspect / dstAspect;
                    raw.uvRect = new Rect(0f, (1f - uh) / 2f,
                        1f, uh);
                }
            }
            GradPanel(overlayLayer, pcx, pcy, pw, ph,
                WithA(NavyLight, 0.78f),
                WithA(NavyDeep, 0.92f), 24f);
            LanStrokeRRect(pcx, pcy, pw, ph, 24f, 2f, Gold);
            LanStrokeRRect(pcx, pcy, pw - 8f, ph - 8f, 20f,
                0.9f, WithA(Gold, 0.35f));
            float x = px + 26f;
            roomTitle = Label(overlayLayer, "◆ 局域网联机 ◆",
                27, GoldLight, x + 130f, py + 34f, 260, 34,
                TextAnchor.MiddleLeft);
            roomTitle.horizontalOverflow =
                HorizontalWrapMode.Overflow;
            roomSub = Label(overlayLayer, "", 12.5f,
                WithA(Cream, 0.85f), x + 220f, py + 58f,
                440, 18, TextAnchor.MiddleLeft);
            roomSub.horizontalOverflow =
                HorizontalWrapMode.Overflow;
            NavyBtn(overlayLayer, "×", px + pw - 35f,
                py + 35f, 38f, 38f, false, 17, LanCloseLobby);
            Label(overlayLayer, "昵称", 15, GoldLight,
                x + 22f, py + 89f, 44, 20,
                TextAnchor.MiddleLeft);
            roomNickInput = LanMakeInput(px + 86f + 107f,
                py + 89f, 214f, 38f, "输入昵称", lanNickText,
                24, 16f, false, v => lanNickText = v);
            roomCodeLabel = Label(overlayLayer, "", 15,
                GoldLight, px + 330f + (pw - 356f) / 2f,
                py + 89f, pw - 356f, 20,
                TextAnchor.MiddleLeft);
            roomCodeLabel.horizontalOverflow =
                HorizontalWrapMode.Overflow;
            roomSettingsView = CaptureNavy(NavyBtn(overlayLayer,
                "房间设置", px + pw - 26f - 62f, py + 89f,
                124f, 38f, false, 15, () =>
                {
                    LanCaptureInputs();
                    LanClick();
                    lanDraft = lan.Settings.Clone();
                    lanSettingsOpen = true;
                    BuildLanLobby();
                }), 38f);
            roomInviteView = CaptureNavy(NavyBtn(overlayLayer,
                "邀请好友", px + pw - 26f - 62f, py + 89f,
                124f, 38f, false, 15, LanCopyInviteLink), 38f);
            LanEllipse(cx, cy + 4f, 524f, 184f,
                new Color(0f, 0f, 0f, 0.35f));
            LanEllipse(cx, cy + 4f, 510f, 176f,
                WithA(Gold, 0.5f));
            LanEllipse(cx, cy + 4f, 496f, 168f,
                new Color(0.03f, 0.14f, 0.20f, 0.92f));
            LanEllipseRing(cx, cy + 4f, 238f, 80f, 1.4f,
                WithA(Gold, 0.45f), 64);
            Label(overlayLayer, "掼 蛋", 30,
                WithA(Gold, 0.55f), cx, cy - 12f, 200, 38,
                TextAnchor.MiddleCenter);
            roomCenterNote = Label(overlayLayer, "", 13,
                WithA(Cream, 0.85f), cx, cy + 18f, 460, 18);
            roomCenterNote.horizontalOverflow =
                HorizontalWrapMode.Overflow;
            for (int seat = 0; seat < 4; seat++)
                roomSeatSeg[seat] = MakeSegment(
                    roomCache.transform, "RoomSeat" + seat);
            roomBubbleSeg = MakeSegment(roomCache.transform,
                "RoomBubbles");
            roomBottomSeg = MakeSegment(roomCache.transform,
                "RoomBottom");
            roomToastSeg = MakeSegment(roomCache.transform,
                "RoomToast");
            roomStatus = Label(overlayLayer, "", 13,
                WithA(Cream, 0.9f), cx, py + ph - 16f,
                pw - 52f, 18);
            roomStatus.horizontalOverflow =
                HorizontalWrapMode.Overflow;
        }
        finally { overlayLayer = keep; }
        SetSkeletonVisible(roomCache, roomGroup, roomRay,
            roomDim, false);
    }

    private string RoomSeatSigOf(int seat)
    {
        NetSeatInfo info = seat < lan.Seats.Count
            ? lan.Seats[seat] : NetSeatInfo.Empty(seat);
        return info.Kind + "|" + info.Nickname + "|"
            + info.Avatar + "|" + info.Ready + "|"
            + info.Online + "|" + lan.HostSeat + "|"
            + lan.MySeat + "|" + LanIsRoomHost() + "|"
            + lan.InGame + "|" + lan.Settings.AllowAi + "|"
            + lan.OnlineMode + "|" + lan.State;
    }

    private string RoomBottomSigOf()
    {
        return lan.State + "|" + LanIsRoomHost() + "|"
            + lan.InGame + "|" + lan.EmptyCount() + "|"
            + lan.MyReady + "|" + lan.IsSpectator + "|"
            + lanInviteOn + "|" + lan.SpectatorCount + "|"
            + lanEmoteOpen + "|" + lanSpectatorOpen + "|"
            + lan.Settings.Spectate + "|" + lan.MySeat + "|"
            + lan.SelftestRunning + "|" + lan.IsHost() + "|"
            + lan.OnlineMode;
    }

    // 房间页原地刷新：标题/副题/房间号/中心字/状态行改
    // 文字，设置邀请钮显隐换位，座位与底栏只重建变了的段
    private void RefreshRoomView()
    {
        float px, py, pw, ph, cx, cy;
        RoomGeom(out px, out py, out pw, out ph, out cx, out cy);
        float x = px + 26f;
        ResetLabelAbs(roomTitle,
            lan.OnlineMode ? "◆ 在线联机 ◆" : "◆ 局域网联机 ◆",
            27, GoldLight, x + 130f, py + 34f, 260, 34,
            TextAnchor.MiddleLeft);
        roomTitle.horizontalOverflow =
            HorizontalWrapMode.Overflow;
        ResetLabelAbs(roomSub,
            lan.State == "idle"
                ? "同一 WiFi 建房 · 朋友在「附近房间」点加入 · 空座位可添加 AI，满 4 座开始"
                : lan.Settings.Summary()
                    + (lan.SpectatorCount > 0
                        ? " · 观战 " + lan.SpectatorCount + " 人"
                            + LanSpectatorNamesText() : ""),
            12.5f, WithA(Cream, 0.85f), x + 220f, py + 58f,
            440, 18, TextAnchor.MiddleLeft);
        roomSub.horizontalOverflow = HorizontalWrapMode.Overflow;
        if (roomNickInput != null)
        {
            roomNickInput.interactable = lan.State == "idle";
            if (!roomNickInput.isFocused
                && roomNickInput.text != lanNickText)
                roomNickInput.text = lanNickText;
        }
        lanNickInput = roomNickInput;
        bool hasCode = lan.State == "hosting" || lan.OnlineMode
            || lan.LanRoomCode != "";
        if (hasCode)
            ResetLabelAbs(roomCodeLabel,
                "房间号 " + (lan.OnlineMode
                    ? lan.OnlineRoomCode : lan.LanRoomCode),
                15, GoldLight, px + 330f + (pw - 356f) / 2f,
                py + 89f, pw - 356f, 20, TextAnchor.MiddleLeft);
        else if (lan.State == "idle")
            ResetLabelAbs(roomCodeLabel,
                "在附近房间列表点加入，或输房间号加入", 14,
                WithA(Cream, 0.9f),
                px + 330f + (pw - 356f) / 2f, py + 89f,
                pw - 356f, 20, TextAnchor.MiddleLeft);
        else
            ResetLabelAbs(roomCodeLabel,
                lan.State == "connecting"
                    ? "正在连接房间…" : "已加入房间 · 等待房主开始",
                14, WithA(Cream, 0.9f),
                px + 330f + (pw - 356f) / 2f, py + 89f,
                pw - 356f, 20, TextAnchor.MiddleLeft);
        roomCodeLabel.horizontalOverflow =
            HorizontalWrapMode.Overflow;
        bool showInvite = hasCode
            && (lan.OnlineMode || lan.State == "hosting");
        bool showSettings = hasCode && LanEditingRoomSettings();
        SetActiveIfChanged(roomSettingsView.Btn.gameObject,
            showSettings);
        if (showSettings)
            Place(roomSettingsView.Btn.gameObject,
                px + pw - 26f - 62f - (showInvite ? 134f : 0f),
                py + 89f, 124f, 38f);
        SetActiveIfChanged(roomInviteView.Btn.gameObject,
            showInvite);
        if (showInvite)
            RestyleNavy(roomInviteView, false,
                lan.OnlineMode
                    ? lan.State == "guest"
                        && lan.OnlineRoomCode != ""
                    : lan.State == "hosting", "邀请好友");
        string centerNote;
        if (lan.OnlineMode)
            centerNote = "房间号 " + lan.OnlineRoomCode
                + " · 发给朋友加入";
        else if (lan.State == "hosting" || lan.LanRoomCode != "")
            centerNote = "房间号 " + lan.LanRoomCode
                + " · 发给朋友加入";
        else if (lan.State == "idle")
            centerNote = "创建房间或在附近房间加入";
        else if (lan.State == "connecting")
            centerNote = "正在连接…";
        else centerNote = "等待房主开始";
        ResetLabelAbs(roomCenterNote, centerNote, 13,
            WithA(Cream, 0.85f), cx, cy + 18f, 460, 18);
        roomCenterNote.horizontalOverflow =
            HorizontalWrapMode.Overflow;
        // 座位段：只重建签名变了的座位（有人进出/准备/+AI
        // 只动一座，其余三座与面板不动）
        float cardW = 196f, cardH = 74f;
        int[] seatOrder = { 2, 3, 1, 0 };
        foreach (int seat in seatOrder)
        {
            string sig = RoomSeatSigOf(seat);
            if (roomSeatSig[seat] == sig) continue;
            roomSeatSig[seat] = sig;
            Clear(roomSeatSeg[seat]);
            Transform keep = overlayLayer;
            overlayLayer = roomSeatSeg[seat];
            try
            {
                if (seat == 2)
                    LanSeatCard(2, cx, py + 112f + cardH / 2f,
                        cardW, cardH);
                else if (seat == 3)
                    LanSeatCard(3, px + 22f + cardW / 2f, cy,
                        cardW, cardH);
                else if (seat == 1)
                    LanSeatCard(1, px + pw - 22f - cardW / 2f,
                        cy, cardW, cardH);
                else
                    LanSeatCard(0, cx, py + 250f + cardH / 2f,
                        cardW, cardH);
            }
            finally { overlayLayer = keep; }
        }
        string bubbleSig = string.Join("|",
            lanLobbyBubbleText);
        if (roomBubbleSig != bubbleSig)
        {
            roomBubbleSig = bubbleSig;
            Clear(roomBubbleSeg);
            Transform keep = overlayLayer;
            overlayLayer = roomBubbleSeg;
            try
            {
                LanDrawLobbyBubbles(px, py, pw, cx, cy,
                    cardW, cardH);
            }
            finally { overlayLayer = keep; }
        }
        if (lan.MySeat >= 0 && lan.State != "idle")
            lanInviteOn = lan.InviteSpectatorOn(lan.MySeat);
        string bottomSig = RoomBottomSigOf();
        if (roomBottomSig != bottomSig)
        {
            roomBottomSig = bottomSig;
            Clear(roomBottomSeg);
            Transform keep = overlayLayer;
            overlayLayer = roomBottomSeg;
            try { BuildRoomBottomSeg(px, py, pw, ph, cx); }
            finally { overlayLayer = keep; }
        }
        float by = py + ph - 72f + 22f;
        string toastSig = lanEmoteToast + "|" + lanEmoteToastText
            + "|" + (time <= lanEmoteToastUntil);
        if (roomToastSig != toastSig)
        {
            roomToastSig = toastSig;
            Clear(roomToastSeg);
            if (lan.State != "idle" && lanEmoteToast != ""
                && time <= lanEmoteToastUntil)
            {
                Transform keep = overlayLayer;
                overlayLayer = roomToastSeg;
                try { LanDrawEmoteToast(cx - 305f, by - 42f); }
                finally { overlayLayer = keep; }
            }
        }
        if (lan.State != "idle" && lanEmoteOpen)
            ShowEmotePanel(roomCache.transform, cx - 210f,
                py + ph - 170f, () => BuildLanLobby());
        else HideEmotePanel();
        if (lan.State != "idle" && lanSpectatorOpen)
            ShowSpectatorPanel(roomCache.transform, cx + 210f,
                py + ph - 140f
                    - LanSpectatorPanelRows(
                        lan.Spectators.Count) * 20f,
                () => BuildLanLobby());
        else HideSpectatorPanel();
        string status;
        Color statusC;
        float statusSize = 13f;
        if (lan.ErrorText != "")
        {
            status = lan.ErrorText;
            statusC = new Color(1.0f, 0.6f, 0.5f);
        }
        else if (lan.SelftestLines.Count > 0)
        {
            status = lan.SelftestLines[
                lan.SelftestLines.Count - 1];
            statusC = WithA(Cream, 0.9f);
            statusSize = 12.5f;
        }
        else if (lan.StatusText != "")
        {
            status = lan.StatusText;
            statusC = WithA(Cream, 0.9f);
        }
        else if (lan.State == "idle")
        {
            status =
#if UNITY_ANDROID
                "首次联机确保与朋友连同一 WiFi；连不上时关掉 VPN 再重进";
#else
                "首次联机请允许「本地网络」权限；误拒后到系统设置开启再重进";
#endif
            statusC = WithA(Cream, 0.65f);
            statusSize = 12f;
        }
        else { status = ""; statusC = WithA(Cream, 0.9f); }
        ResetLabelAbs(roomStatus, status, statusSize, statusC,
            cx, py + ph - 16f, pw - 52f, 18);
        roomStatus.horizontalOverflow =
            HorizontalWrapMode.Overflow;
    }

    // 房间页底栏段：操作钮/表情观战钮，签名变才重建本段
    private void BuildRoomBottomSeg(float px, float py,
        float pw, float ph, float cx)
    {
        float by = py + ph - 72f + 22f;
        if (lan.State == "idle")
        {
            NavyBtn(overlayLayer, "创建房间", cx, by,
                210f, 44f, true, 16,
                () => LanActivate("lan_create"));
        }
        else if ((lan.State == "hosting" || LanIsRoomHost())
            && !lan.InGame)
        {
            int missing = lan.EmptyCount();
            NavyBtn(overlayLayer,
                missing == 0 ? "开始游戏"
                    : "开始游戏（还差 " + missing + " 座）",
                cx - 130f, by, 240f, 44f, true, 16,
                () => LanActivate("lan_start"), missing == 0);
            NavyBtn(overlayLayer, "解散房间", cx + 95f, by,
                170f, 44f, false, 16,
                () => LanActivate("lan_leave"));
            if (missing > 0)
                Label(overlayLayer, "座位满了才能开始", 13,
                    WithA(Cream, 0.8f), cx + 196f + 70f, by,
                    140, 18, TextAnchor.MiddleLeft)
                    .horizontalOverflow =
                    HorizontalWrapMode.Overflow;
        }
        else if (lan.State == "guest" && !lan.InGame
            && lan.IsSpectator)
        {
            Label(overlayLayer, "观战中，等房主开始", 14,
                GoldLight, cx - 130f, by, 240, 20);
            NavyBtn(overlayLayer, "离开房间", cx + 95f, by,
                170f, 44f, false, 16,
                () => LanActivate("lan_leave"));
        }
        else if (lan.State == "guest" && !lan.InGame
            && !LanIsRoomHost())
        {
            NavyBtn(overlayLayer,
                lan.MyReady ? "取消准备" : "准备",
                cx - 130f, by, 240f, 44f, true, 16,
                () => LanActivate("lan_ready"));
            NavyBtn(overlayLayer, "离开房间", cx + 95f, by,
                170f, 44f, false, 16,
                () => LanActivate("lan_leave"));
        }
        if (!lan.InGame && lan.Settings.Spectate == "first"
            && (lan.State == "hosting"
                || (lan.State == "guest" && !lan.IsSpectator))
            && !(LanIsRoomHost() && lan.OnlineMode
                && lan.EmptyCount() > 0))
        {
            NavyBtn(overlayLayer,
                lanInviteOn ? "邀请观战·开" : "邀请观战",
                cx + 305f, by, 130f, 44f, lanInviteOn, 14, () =>
                {
                    LanClick();
                    lanInviteOn = !lanInviteOn;
                    lan.SetInviteSpectator(lanInviteOn);
                    BuildLanLobby();
                });
        }
        if (lan.InGame)
        {
            string inGameNote = lan.IsHost()
                ? "对局进行中，关闭大厅回牌桌"
                : lan.IsSpectator
                    ? "观战继续，关闭大厅回牌桌"
                    : "对局继续进行，关闭大厅回牌桌";
            bool canLeave = !lan.IsHost();
            Label(overlayLayer, inGameNote, 14, GoldLight,
                canLeave ? cx - 75f : cx, by, 400, 20);
            if (canLeave)
                NavyBtn(overlayLayer, "离开房间", cx + 305f, by,
                    130f, 44f, false, 14,
                    () => LanActivate("lan_leave"));
        }
        if (lan.State != "idle")
        {
            NavyBtn(overlayLayer, "表情", cx - 305f, by, 100f,
                44f, lanEmoteOpen, 15, () =>
                {
                    LanClick();
                    lanEmoteOpen = !lanEmoteOpen;
                    lanSpectatorOpen = false;
                    BuildLanLobby();
                });
            if (lan.SpectatorCount > 0)
                NavyBtn(overlayLayer,
                    "观战 " + lan.SpectatorCount + " 人",
                    cx + 305f, by - 52f, 130f, 38f,
                    lanSpectatorOpen, 14, () =>
                    {
                        LanClick();
                        lanSpectatorOpen = !lanSpectatorOpen;
                        lanEmoteOpen = false;
                        BuildLanLobby();
                    });
        }
    }

    private void ShowRoomPage()
    {
        if (lanCopyInvitePending
            && ((lan.OnlineMode && lan.State == "guest"
                    && lan.OnlineRoomCode != "")
                || (!lan.OnlineMode && lan.State == "hosting")))
        {
            lanCopyInvitePending = false;
            LanCopyInviteLink();
        }
        HideOverlayCaches();
        HideSettlementSkeleton();
        HideReturnConfirm();
        Clear(overlayLayer);
        lanCodeInput = null;
        lanCustomInput = null;
        lanRefreshIcon = null;
        lanSearchDot = null;
        lanScrollThumb = null;
        lanListContentRt = null;
        EnsureRoomSkeleton();
        RefreshRoomView();
        roomCache.transform.SetAsLastSibling();
        SetSkeletonVisible(roomCache, roomGroup, roomRay,
            roomDim, true);
        roomShown = true;
        overlayDim = roomDim;
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, "房间页骨架原地刷新");
    }

    private void HideRoomPage()
    {
        if (roomCache == null || !roomShown) return;
        roomShown = false;
        SetSkeletonVisible(roomCache, roomGroup, roomRay,
            roomDim, false);
        if (lanNickInput == roomNickInput) lanNickInput = null;
        HideEmotePanel();
        HideSpectatorPanel();
    }

    // 邀请预填房间的预检提示：列表已加载才判不存在，
    // 满座/对局中加入后是观战，提前说清不让人白点
    private string LanInviteNote()
    {
        if (lanInviteCode == "" || lanCodeText != lanInviteCode
            || lan == null || !lan.OnlineRoomsLoaded)
            return "";
        foreach (var r in lan.OnlineRooms)
        {
            if (r.Code != lanInviteCode) continue;
            if (r.Started) return "该房间对局已开始，加入后观战";
            if (r.Seats >= 4) return "该房间座位已满，加入后观战";
            return r.Locked ? "该房间有密码，点加入后输密码" : "";
        }
        return "没找到这个房间，可能已解散，确认房间号";
    }

    // ------------------------------------------------------------ 联机入口页（V1.7 统一骨架）
    // 在线/局域网同一坐标骨架（定版图 online-lan-lobby-unified-
    // mockup-v2）：左栏昵称胶囊+创建区+立即开房+复制邀请链接，
    // 右栏列表标题/状态点/刷新（图标搜索时旋转）+可滚动房间
    // 列表（标题与底部行固定）+6 位房间号/加入/粘贴邀请。
    // 按钮全部走设置双主题 Btn：国风朱红主/玉绿次金边圆角 10，
    // 电竞蓝紫斜切主/霓虹描边次；所有「加入」同主按钮色。
    private void BuildOnlineEntryPage()
    {
        BuildLobbyEntryPage(true);
    }

    private void BuildLanDiscoveryPage()
    {
        lan.StartDiscovery();
        BuildLobbyEntryPage(false);
    }

    private void BuildLobbyEntryPage(bool online)
    {
        foreach (var _ in BuildLobbyEntrySteps(online)) { }
    }

    // 入口页分块构建：正常打开一次推完（画面不变），预建
    // 时每帧推一块藏进启动/空闲帧，不整页同步冻帧
    private System.Collections.IEnumerable
        BuildLobbyEntrySteps(bool online)
    {
        bool esport = btnStyle == "esport";
        Color accent = esport ? Neon : Gold;
        Color ink = new Color(0.14f, 0.11f, 0.02f);
        Color subBlue = new Color(0.73f, 0.79f, 0.89f);
        Color inputBg = btnStyle=="esport" ? new Color(.04f,.09f,.20f,.92f) : new Color(.01f,.09f,.07f,.94f);

        GradPanel(overlayLayer, W / 2f, H / 2f, W, H,
            btnStyle=="esport" ? new Color(.03f,.07f,.16f) : new Color(.014f,.09f,.08f),
            btnStyle=="esport" ? new Color(.05f,.13f,.28f) : new Color(.02f,.25f,.19f),
            0f);
        LanEllipse(150f, 45f, 260f, 260f, WithA(accent, 0.05f));
        LanEllipse(875f, 400f, 340f, 340f, WithA(accent, 0.08f));
        LanEllipse(800f, 40f, 180f, 180f, WithA(accent, 0.07f));
        var starRng = new System.Random(7);
        for (int i = 0; i < 70; i++)
        {
            float sx = (float)starRng.NextDouble() * W;
            float sy = (float)starRng.NextDouble() * H;
            float sr = 1f + (float)starRng.NextDouble() * 2f;
            LanEllipse(sx, sy, sr, sr,
                WithA(new Color(1f, 0.86f, 0.59f),
                    0.15f + (float)starRng.NextDouble() * 0.35f));
        }

        yield return null;
        // 骨架坐标（956×440 基准，两页完全一致；sOff 为灵动岛
        // 安全区内缩，无刘海/网页 safeM=0 时为 0）
        float sOff = Mathf.Max(0f, safeM - 43f);
        float leftX = 55f + sOff, leftCx = 215f + sOff;
        float listLeft = 415f, listRight = 901f - sOff;
        float listW = listRight - listLeft;
        float listCx = (listLeft + listRight) / 2f;
        float botCy = SafeH - 42f;       // 底部行中心
        float dividerX = (leftCx + 160f + listLeft) * .5f;
        float dividerBottom = botCy + 23f;
        Panel(overlayLayer, dividerX, (110f + dividerBottom) * .5f,
            1f, dividerBottom - 110f, WithA(accent,.28f),false);
        float createY = Mathf.Min(308f, botCy - 74f);
        float shift = 308f - createY;
        float noteCy = (createY + botCy) / 2f; // 两主按钮之间小字行

        // 标题/副标题/主题线 + 右上返回（左箭头图标+文字，次按钮）
        LabelLeft(overlayLayer, online ? "在线联机" : "局域网联机",
            36, Color.white, leftX, 52f);
        LabelLeft(overlayLayer,
            online ? "不用同一 WiFi · 输房间号就能同桌"
                   : "同一 WiFi · 点一下就能同桌",
            17, subBlue, leftX + 1f, 86f);
        Panel(overlayLayer, leftX + 75f, 103f, 148f, 3f, accent, false);
        var backBtn = Btn(overlayLayer, "", 845f - sOff, 54f,
            112f, 38f, false, 18f, LanCloseLobby);
        Color fg = StyleFg();
        IconBar(backBtn.transform, -36f, 0f, -19f, 0f, 2.8f, fg);
        IconBar(backBtn.transform, -36f, 0f, -27f, -7.5f, 2.8f, fg);
        IconBar(backBtn.transform, -36f, 0f, -27f, 7.5f, 2.8f, fg);
        LabelIn(backBtn.transform, "返回", 18f, fg, 14f, 0f, 60f, 30f);

        yield return null;
        // 左栏顶部昵称胶囊：圆点+「昵称」标签+输入+「修改」
        // （整条可点输入，修改区点击同样聚焦；与粘贴邀请分列
        // 左右两栏，不再重叠）
        lanNickInput = LanMakeInput(leftCx, 128f, 320f, 36f,
            "输入昵称", lanNickText, 24, 16f, true,
            v => lanNickText = v, 84f, 56f, 18f, accent, inputBg);
        LanEllipse(leftX + 20f, 128f, 18f, 18f, accent);
        LabelLeft(overlayLayer, "昵称", 14, subBlue, leftX + 36f, 128f);
        Label(overlayLayer, "修改", 14, accent, leftCx + 128f, 128f,
            44, 22);
        LanTextBtn(leftCx + 128f, 128f, 54f, 36f, () =>
        {
            if (lanNickInput != null)
                lanNickInput.ActivateInputField();
        });

        yield return null;
        // 左栏创建区：+ 圆标/创建房间/说明/立即开房/小字/复制邀请
        LanEllipse(leftCx, 190f-shift*.4f, 62f-shift*.85f, 62f-shift*.85f, accent);
        Label(overlayLayer, "＋", 36, ink, leftCx, 192f-shift*.4f, 52, 46);
        Label(overlayLayer, "创建房间", 30, Color.white, leftCx, 239f-shift,
            220, 40);
        Label(overlayLayer,
            online ? "开房生成房间号，发给朋友"
                   : "开房后，附近朋友会自动看到",
            16, subBlue, leftCx, 267f-shift, 320, 24);
        Btn(overlayLayer, "立即开房", leftCx, createY, 300f, 46f,
            true, 20f, () => LanActivate("lan_open_settings"));
        // 小字行：错误/状态优先，其次邀请预检提示/自测入口/提示
        if (lan.ErrorText != "")
        {
            if (lan.ErrorText != lanLastErrorShown)
            {
                lanLastErrorShown = lan.ErrorText;
                ShowToast(lan.ErrorText);
            }
            lanDynNoteLabel = Label(overlayLayer,
                TruncateToWidth(lan.ErrorText, 13f, 316f), 13,
                new Color(1.0f, 0.62f, 0.52f), leftCx, noteCy,
                320, 20);
            lanDynNoteBtn = null;
        }
        else
        {
            lanLastErrorShown = "";
            string inviteNote = online ? LanInviteNote() : "";
            if (inviteNote != "")
            {
                lanDynNoteLabel = Label(overlayLayer, inviteNote, 13,
                    new Color(1.0f, 0.80f, 0.45f), leftCx, noteCy,
                    320, 20);
                lanDynNoteBtn = null;
            }
            else if (!online && !lan.SelftestRunning)
            {
                string selfLabel = lan.SelftestLines.Count > 0
                    ? lan.SelftestLines[lan.SelftestLines.Count - 1]
                    : "开房后可复制邀请链接";
                float selfW = Mathf.Min(300f,
                    MeasureText(selfLabel, 12.5f) + 16f);
                lanDynNoteBtn = null;
                lanDynNoteLabel = Label(overlayLayer, selfLabel, 12.5f,
                    WithA(subBlue, 0.65f), leftCx, noteCy, selfW, 18);
                lanDynNoteLabel.horizontalOverflow =
                    HorizontalWrapMode.Overflow;
            }
            else
            {
                lanDynNoteLabel = Label(overlayLayer,
                    lan.StatusText != "" ? lan.StatusText
                        : "空座位可添加 AI · 满 4 座开始",
                    12.5f, WithA(subBlue, 0.7f), leftCx, noteCy,
                    320, 18);
                lanDynNoteBtn = null;
            }
        }
        Btn(overlayLayer, "复制邀请链接", leftCx, botCy, 300f, 46f,
            false, 18f, LanEntryCopyInvite);

        yield return null;
        // 右栏：列表标题 + 状态点/状态字 + 刷新（图标旋转，次按钮）
        if (online) lan.RefreshOnlineRooms();
        int roomCount = online ? lan.OnlineRooms.Count
            : lan.NearbyRooms.Count;
        bool roomsErr = online && lan.OnlineRoomsError != "";
        LabelLeft(overlayLayer, online ? "在线房间" : "附近房间",
            27, Color.white, listLeft, 128f);
        var dot = LanEllipse(listLeft + 124f, 128f, 14f, 14f, roomsErr
            ? new Color(0.94f, 0.45f, 0.38f)
            : new Color(0.29f, 0.87f, 0.50f));
        lanSearchDot = dot.transform;
        lanDynDotImg = dot;
        string status = roomsErr ? lan.OnlineRoomsError
            : online
                ? !lan.OnlineRoomsLoaded ? "正在连接"
                    : roomCount > 0 ? roomCount + " 个房间" : "已连接"
                : roomCount > 0 ? roomCount + " 个房间 · 正在搜索"
                    : "正在搜索";
        lanDynStatusLabel = LabelLeft(overlayLayer,
            TruncateToWidth(status, 15f, listRight - 92f
                - (listLeft + 138f)),
            15, roomsErr ? new Color(1.0f, 0.62f, 0.52f) : subBlue,
            listLeft + 138f, 128f);
        var refreshBtn = Btn(overlayLayer, "", listRight - 46f, 128f,
            92f, 38f, false, 17f, () =>
            {
                LanCaptureInputs();
                LanClick();
                lanRefreshBoost = 1f;
                if (online) lan.RefreshOnlineRooms(true);
                else lan.RefreshDiscovery();
            });
        lanRefreshIcon = LanRefreshIconIn(refreshBtn.transform,
            -24f, 0f, fg);
        LabelIn(refreshBtn.transform, "刷新", 17f, fg, 13f, 0f,
            52f, 28f);

        yield return null;
        // 右栏房间列表：真滚动（标题/底部行固定，列表上提）
        bool topInput = topRoomInput;
        float viewTop = 156f, viewBot = topInput ? botCy + 23f : botCy - 32f;
        float viewH = viewBot - viewTop;
        const float rowH = 56f, pitch = 64f;
        float contentH = Mathf.Max(viewH, roomCount * pitch + 8f);
        Transform content = MakeScrollView(overlayLayer, listCx,
            viewTop + viewH / 2f, listW, viewH, contentH);
        var contentRt = content.GetComponent<RectTransform>();
        float maxScroll = Mathf.Max(0f, contentH - viewH);
        float saved = Mathf.Clamp(
            online ? lanOnlineScrollY : lanNearbyScrollY,
            0f, maxScroll);
        contentRt.anchoredPosition = new Vector2(
            contentRt.anchoredPosition.x, saved);
        var scroll = content.parent.GetComponent<ScrollRect>();
        scroll.onValueChanged.AddListener(v =>
        {
            if (online) lanOnlineScrollY = contentRt.anchoredPosition.y;
            else lanNearbyScrollY = contentRt.anchoredPosition.y;
        });
        lanListContentRt = contentRt;
        lanDynListContent = content;
        lanDynListCx = listCx;
        lanDynListW = listW;
        lanDynBotCy = botCy;
        lanListViewTop = viewTop;
        lanListViewH = viewH;
        lanListContentH = contentH;
        // 内容虚拟坐标：屏幕 y -> 虚拟 y（照 MakeScrollView 约定）
        System.Func<float, float> vy = screenY =>
            screenY - viewTop - contentH / 2f + H / 2f;
        if (roomCount == 0)
        {
            Label(content, online ? "暂无在线房间" : "暂无附近房间",
                20, WithA(subBlue, 0.95f), listCx,
                vy(viewTop + viewH / 2f - 18f), 400, 30);
            string emptyHint = online
                ? "让朋友先创建房间，或输入房间号加入"
#if UNITY_ANDROID
                : "让朋友先创建房间；确保与朋友连同一 WiFi";
#else
                : "让朋友先创建房间；第一次联机记得允许「本地网络」权限";
#endif
            Label(content, emptyHint, 14, WithA(subBlue, 0.7f), listCx,
                vy(viewTop + viewH / 2f + 14f), listW - 16f, 22);
        }
        for (int i = 0; i < roomCount; i++)
        {
            float rowCy = vy(viewTop + 4f + rowH / 2f + i * pitch);
            if (online)
            {
                var r = lan.OnlineRooms[i];
                string code = r.Code, nick = r.Name;
                bool locked = r.Locked;
                LanEntryRoomRow(content, rowCy, listCx, listW,
                    code, nick != "" ? nick : "房主",
                    r.Seats > 0 ? r.Seats : Mathf.Min(4, r.Players),
                    r.Started, locked, true, "加入", () =>
                    {
                        LanCaptureInputs();
                        lan.Nickname = (lanNickText ?? "").Trim();
                        LanClick();
                        if (locked)
                        {
                            lanPwdPromptCode = code;
                            lanPwdText = "";
                            BuildLanLobby();
                        }
                        else lan.JoinOnlineRoom(code);
                    });
            }
            else
            {
                var r = lan.NearbyRooms[i];
                bool canSpectate = r.Spectate != "off";
                bool joinable = (!r.Full && !r.Started)
                    || canSpectate;
                bool spectateOnly = joinable && (r.Full || r.Started);
                string host = r.Host, code = r.Code;
                int port = r.Port;
                LanEntryRoomRow(content, rowCy, listCx, listW,
                    code != "" ? code : "无房间号", r.Name,
                    r.Players, r.Started, false, joinable,
                    spectateOnly ? "观战" : "加入",
                    () => LanJoinNearby(host, port, code));
            }
        }
        // 滚动条（内容超出视口才画，位置随滚动在 LanUpdate 更新）
        lanScrollThumb = null;
        if (maxScroll > 1f)
        {
            Panel(overlayLayer, listRight - 3f, viewTop + viewH / 2f,
                4f, viewH - 8f, WithA(Color.white, 0.08f),
                true, false, 2f);
            lanListThumbH = Mathf.Max(28f,
                viewH * viewH / contentH);
            lanListThumbX = listRight - 3f;
            var thumb = Panel(overlayLayer, lanListThumbX, viewTop,
                4f, lanListThumbH, WithA(accent, 0.75f),
                true, false, 2f);
            lanScrollThumb = thumb.transform;
            LanPlaceScrollThumb();
        }

        yield return null;
        float joinY = topInput ? 54f : botCy;
        float pasteW = topInput ? 106f : 140f, joinW = topInput ? 76f : 104f, gap = 8f;
        float pasteCx = listRight - (topInput ? 124f : 0f) - pasteW / 2f;
        float joinCx = pasteCx - pasteW / 2f - gap - joinW / 2f;
        float inputW = joinCx - joinW / 2f - gap - listLeft;
        // 允许系统粘贴带空白的内容，再检查六位，避免先截断后误入其他房间。
        var codeField = LanMakeInput(listLeft + inputW / 2f, joinY,
            inputW, 46f, "6 位房间号", lanCodeText, 64, topInput ? 17f : 20f, true,
            null, 16f, 12f, 12f, accent, inputBg);
        lanCodeInput = codeField;
        codeField.onValueChanged.AddListener(value =>
        {
            string number = NormalizeRoomEntry(value);
            if (number != value)
            {
                int anchor = RoomEntryOffset(value, codeField.selectionAnchorPosition);
                int focus = RoomEntryOffset(value, codeField.selectionFocusPosition);
                // 避免再次触发输入回调。写回后让 Unity 将光标位置同步给系统键盘。
                codeField.SetTextWithoutNotify(number);
                codeField.selectionAnchorPosition = anchor;
                codeField.selectionFocusPosition = focus;
            }
            if (lanCodeInput == codeField) lanCodeText = number;
        });
        Btn(overlayLayer, "加入", joinCx, joinY, joinW, 46f,
            true, topInput ? 18f : 20f,
            () => LanActivate(online ? "online_join" : "lan_join"));
        Btn(overlayLayer, "粘贴邀请", pasteCx, joinY, pasteW, 46f,
            false, topInput ? 16f : 17f, LanPasteInvite);

        yield return null;
        // 在线密码房输密码弹窗（加入同主按钮色，取消次按钮）
        if (online && lanPwdPromptCode != "")
        {
            Panel(overlayLayer, W / 2f, H / 2f, W, H,
                new Color(0f, 0f, 0f, 0.55f), false, true);
            Panel(overlayLayer, W / 2f, H / 2f, 420f, 210f,
                new Color(0.07f, 0.15f, 0.30f, 0.98f), true, true, 22f);
            LanStrokeRRect(W / 2f, H / 2f, 420f, 210f, 22f, 1.2f,
                WithA(accent, 0.75f));
            Label(overlayLayer, "输入房间密码", 26, Color.white,
                W / 2f, H / 2f - 70f, 360, 36);
            lanPwdInput = LanMakeInput(W / 2f, H / 2f - 18f, 300f, 46f,
                "房间密码", lanPwdText, 16, 20f, true,
                v => lanPwdText = v, 16f, 12f, 12f, accent, inputBg);
            Btn(overlayLayer, "取消", W / 2f - 95f, H / 2f + 58f,
                160f, 44f, false, 19f, () =>
                {
                    LanClick();
                    lanPwdPromptCode = "";
                    HideLanPwdPrompt();
                    BuildLanLobby();
                });
            Btn(overlayLayer, "加入", W / 2f + 95f, H / 2f + 58f,
                160f, 44f, true, 19f, () =>
                {
                    LanCaptureInputs();
                    lan.Nickname = (lanNickText ?? "").Trim();
                    LanClick();
                    string c = lanPwdPromptCode;
                    lanPwdPromptCode = "";
                    HideLanPwdPrompt();
                    lan.JoinOnlineRoom(c, lanPwdText ?? "");
                });
        }
    }


    // ------------------------------------------------------------ 密码弹窗独立层
    private string LanPwdSig()
    {
        return btnStyle + "|" + safeM + "|" + SafeH + "|"
            + W + "|" + H;
    }

    private void HideLanPwdPrompt()
    {
        lanPwdLayerShown = false;
        if (lanPwdLayer != null)
            lanPwdLayer.SetActive(false);
        if (lanPwdInput != null
            && lanPwdInput == lanPwdLayerInput)
            lanPwdInput = null;
    }

    // 入口缓存显示后同步密码弹窗：有待输密码就在独立层
    // 显示（已显示不重建、保输入焦点），没有就藏起。
    // 弹窗几何/配色逐项同原入口页内嵌版。
    private void SyncLanPwdPrompt()
    {
        if (lanPwdPromptCode == "")
        {
            HideLanPwdPrompt();
            return;
        }
        if (lanPwdLayer != null
            && lanPwdLayerSig != LanPwdSig())
        {
            Destroy(lanPwdLayer);
            lanPwdLayer = null;
            lanPwdLayerInput = null;
            lanPwdLayerShown = false;
        }
        if (lanPwdLayer == null)
        {
            lanPwdLayer = new GameObject("LanPwdLayer",
                typeof(RectTransform), typeof(Canvas),
                typeof(GuandanGuardRaycaster),
                typeof(CanvasGroup));
            lanPwdLayer.transform.SetParent(
                overlayCacheLayer, false);
            Full(lanPwdLayer);
            var canvas = lanPwdLayer.GetComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 45; // 入口缓存 40 之上、Toast 50 之下
            var group = lanPwdLayer.GetComponent<CanvasGroup>();
            group.alpha = 1f;
            group.blocksRaycasts = true;
            lanPwdLayerSig = LanPwdSig();
            bool esport = btnStyle == "esport";
            Color accent = esport ? Neon : Gold;
            Color inputBg = btnStyle=="esport" ? new Color(.04f,.09f,.20f,.92f) : new Color(.01f,.09f,.07f,.94f);
            Transform keepLayer = overlayLayer;
            overlayLayer = lanPwdLayer.transform;
            try
            {
                Panel(overlayLayer, W / 2f, H / 2f, W, H,
                    new Color(0f, 0f, 0f, 0.55f), false, true);
                Panel(overlayLayer, W / 2f, H / 2f, 420f, 210f,
                    new Color(0.07f, 0.15f, 0.30f, 0.98f),
                    true, true, 22f);
                LanStrokeRRect(W / 2f, H / 2f, 420f, 210f, 22f,
                    1.2f, WithA(accent, 0.75f));
                Label(overlayLayer, "输入房间密码", 26,
                    Color.white, W / 2f, H / 2f - 70f, 360, 36);
                lanPwdLayerInput = LanMakeInput(W / 2f,
                    H / 2f - 18f, 300f, 46f, "房间密码",
                    lanPwdText, 16, 20f, true,
                    v => lanPwdText = v, 16f, 12f, 12f, accent,
                    inputBg);
                Btn(overlayLayer, "取消", W / 2f - 95f,
                    H / 2f + 58f, 160f, 44f, false, 19f, () =>
                    {
                        LanClick();
                        lanPwdPromptCode = "";
                        HideLanPwdPrompt();
                        BuildLanLobby();
                    });
                Btn(overlayLayer, "加入", W / 2f + 95f,
                    H / 2f + 58f, 160f, 44f, true, 19f, () =>
                    {
                        LanCaptureInputs();
                        lan.Nickname = (lanNickText ?? "").Trim();
                        LanClick();
                        string c = lanPwdPromptCode;
                        lanPwdPromptCode = "";
                        HideLanPwdPrompt();
                        lan.JoinOnlineRoom(c, lanPwdText ?? "");
                    });
            }
            finally
            {
                overlayLayer = keepLayer;
            }
        }
        lanPwdLayer.transform.SetAsLastSibling();
        lanPwdLayer.SetActive(true);
        lanPwdLayerShown = true;
        lanPwdInput = lanPwdLayerInput;
        if (lanPwdInput != null
            && lanPwdInput.text != lanPwdText)
            lanPwdInput.text = lanPwdText;
    }

    // ------------------------------------------------------------ 局域入口页预建缓存
    // 稳定签名：只含风格/安全区/尺寸，动态变化不作废预建
    private string LanEntrySig()
    {
        return btnStyle + "|" + safeM + "|" + SafeH + "|"
            + W + "|" + H;
    }

    // 动态签名：错误/状态/自测/附近房间，变了只刷动态段
    private string LanEntryDynSig()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(lan != null ? lan.ErrorText : "").Append('|')
            .Append(lan != null ? lan.StatusText : "").Append('|')
            .Append(lan != null && lan.SelftestRunning).Append('|')
            .Append(lan != null && lan.SelftestLines.Count > 0
                ? lan.SelftestLines[lan.SelftestLines.Count - 1]
                : "");
        if (lan != null)
            foreach (var r in lan.NearbyRooms)
                sb.Append('|').Append(r.Code).Append(',')
                    .Append(r.Name).Append(',').Append(r.Players)
                    .Append(',').Append(r.Started).Append(',')
                    .Append(r.Spectate).Append(',').Append(r.Full)
                    .Append(',').Append(r.Host).Append(',')
                    .Append(r.Port);
        return sb.ToString();
    }

    // 动态段原地刷新：小字行/状态字/状态点/房间列表。
    // 列表只重建内容行（通常 0-数行），整页骨架不动。
    private void LanEntryRefreshDynamic()
    {
        string dyn = LanEntryDynSig();
        if (dyn == lanEntryDynSig) return;
        lanEntryDynSig = dyn;
        Color subBlue = new Color(0.73f, 0.79f, 0.89f);
        if (lanEntryNoteLabel != null)
        {
            string note;
            Color col;
            bool selfBtn = false;
            if (lan.ErrorText != "")
            {
                if (lan.ErrorText != lanLastErrorShown)
                {
                    lanLastErrorShown = lan.ErrorText;
                    ShowToast(lan.ErrorText);
                }
                note = TruncateToWidth(lan.ErrorText, 13f, 316f);
                col = new Color(1.0f, 0.62f, 0.52f);
            }
            else
            {
                lanLastErrorShown = "";
                if (!lan.SelftestRunning)
                {
                    note = lan.SelftestLines.Count > 0
                        ? lan.SelftestLines[
                            lan.SelftestLines.Count - 1]
                        : "开房后可复制邀请链接";
                    col = WithA(subBlue, 0.65f);

                }
                else
                {
                    note = lan.StatusText != "" ? lan.StatusText
                        : "空座位可添加 AI · 满 4 座开始";
                    col = WithA(subBlue, 0.7f);
                }
            }
            if (lanEntryNoteLabel.text != note)
                lanEntryNoteLabel.text = note;
            lanEntryNoteLabel.color = col;
            if (lanEntryNoteBtn != null)
                SetActiveIfChanged(lanEntryNoteBtn, selfBtn);
        }
        int roomCount = lan.NearbyRooms.Count;
        if (lanEntryStatusLabel != null)
        {
            string status = roomCount > 0
                ? roomCount + " 个房间 · 正在搜索" : "正在搜索";
            float sOff = Mathf.Max(0f, safeM - 43f);
            float maxW = (901f - sOff) - 92f - (415f + 138f);
            status = TruncateToWidth(status, 15f, maxW);
            if (lanEntryStatusLabel.text != status)
                lanEntryStatusLabel.text = status;
            lanEntryStatusLabel.color = subBlue;
        }
        if (lanEntryDotImg != null)
            lanEntryDotImg.color =
                new Color(0.29f, 0.87f, 0.50f);
        if (lanEntryListContent == null
            || lanEntryListRt == null) return;
        Clear(lanEntryListContent);
        float viewTop = lanEntryListViewTop;
        float viewH = lanEntryListViewH;
        const float rowH = 56f, pitch = 64f;
        float contentH = Mathf.Max(viewH, roomCount * pitch + 8f);
        lanEntryListContentH = contentH;
        lanListContentH = contentH;
        var rt = lanEntryListRt;
        rt.sizeDelta = new Vector2(rt.sizeDelta.x, contentH);
        float maxScroll = Mathf.Max(0f, contentH - viewH);
        float saved = Mathf.Clamp(lanNearbyScrollY, 0f, maxScroll);
        rt.anchoredPosition = new Vector2(
            rt.anchoredPosition.x, saved);
        System.Func<float, float> vy = screenY =>
            screenY - viewTop - contentH / 2f + H / 2f;
        Transform content = lanEntryListContent;
        float listCx = lanEntryListCx, listW = lanEntryListW;
        if (roomCount == 0)
        {
            Label(content, "暂无附近房间", 20,
                WithA(subBlue, 0.95f), listCx,
                vy(viewTop + viewH / 2f - 18f), 400, 30);
            Label(content,
#if UNITY_ANDROID
                "让朋友先创建房间；确保与朋友连同一 WiFi",
#else
                "让朋友先创建房间；第一次联机记得允许「本地网络」权限",
#endif
                14, WithA(subBlue, 0.7f), listCx,
                vy(viewTop + viewH / 2f + 14f), listW - 16f, 22);
        }
        for (int i = 0; i < roomCount; i++)
        {
            float rowCy = vy(viewTop + 4f + rowH / 2f + i * pitch);
            var r = lan.NearbyRooms[i];
            bool canSpectate = r.Spectate != "off";
            bool joinable = (!r.Full && !r.Started) || canSpectate;
            bool spectateOnly = joinable && (r.Full || r.Started);
            string host = r.Host, code = r.Code;
            int port = r.Port;
            LanEntryRoomRow(content, rowCy, listCx, listW,
                code != "" ? code : "无房间号", r.Name,
                r.Players, r.Started, false, joinable,
                spectateOnly ? "观战" : "加入",
                () => LanJoinNearby(host, port, code));
        }
        // 滚动条显隐随内容高（滑块在缓存页内按名找）
        if (lanEntryScrollThumb != null)
            SetActiveIfChanged(
                lanEntryScrollThumb.gameObject, maxScroll > 1f);
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD,
                "局域入口页动态段刷新 房间=" + roomCount);
    }

    private bool LanEntryPrebuildDone()
    {
        return lanEntryPrebuildOff || lanEntryCacheReady;
    }

    // 隐藏缓存页关全部子画布：alpha 0 但画布开着时，字体
    // 图集重建会连带隐藏页全部 Text 重排（回首页 96.9ms
    // 大头）。关画布后隐藏页不参与重排，显示时只重排本页。
    private static void SetCacheCanvases(GameObject cache,
        bool on)
    {
        if (cache == null) return;
        foreach (var c in
            cache.GetComponentsInChildren<Canvas>(true))
            if (c.enabled != on) c.enabled = on;
    }

    private void DiscardLanEntryCache(string why)
    {
        if (lanEntryCache != null) Destroy(lanEntryCache);
        lanEntryCache = null;
        lanEntryCacheGroup = null;
        lanEntryCacheRay = null;
        lanEntryCacheDim = null;
        lanEntryCacheSig = "";
        lanEntryCacheReady = false;
        lanEntryCacheShown = false;
        lanEntrySteps = null;
        lanEntryNickInput = null;
        lanEntryCodeInput = null;
        lanEntryRefreshIcon = null;
        lanEntrySearchDot = null;
        lanEntryScrollThumb = null;
        lanEntryListRt = null;
        lanEntryNoteLabel = null;
        lanEntryStatusLabel = null;
        lanEntryNoteBtn = null;
        lanEntryDotImg = null;
        lanEntryListContent = null;
        lanEntryDynSig = "";
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD,
                "局域入口页预建丢弃(" + why + ")");
    }

    // 推进一步预建（启动期每帧一块/首页空闲点按让路）；
    // 构建期间换入 overlayLayer 与入口页全局引用、推完换
    // 出寄存，首页画面/点按与其它浮层不受影响
    private bool StepLanEntryPrebuild()
    {
        if (lanEntryPrebuildOff || lanEntryCacheReady)
            return false;
        if (overlay == "lan" || lan == null
            || lan.State != "idle" || lan.SelftestRunning)
            return false;
        if (lanEntrySteps == null)
        {
            if (lanEntryCache != null
                && lanEntryCacheSig != LanEntrySig())
                DiscardLanEntryCache("签名变");
            if (lanEntryCache == null)
            {
                lanEntryCache = new GameObject(
                    "LanEntryCache", typeof(RectTransform),
                    typeof(Canvas), typeof(GuandanGuardRaycaster),
                    typeof(CanvasGroup));
                lanEntryCache.transform.SetParent(
                    overlayCacheLayer, false);
                Full(lanEntryCache);
                lanEntryCacheRay = lanEntryCache
                    .GetComponent<GraphicRaycaster>();
                lanEntryCacheRay.enabled = false;
                lanEntryCacheGroup = lanEntryCache
                    .GetComponent<CanvasGroup>();
                lanEntryCacheGroup.alpha = 0f;
                lanEntryCacheGroup.blocksRaycasts = false;
                lanEntryCacheDim = MakePopupDim(
                    lanEntryCache.transform);
                lanEntryCacheDim.raycastTarget = false;
                lanEntryCacheSig = LanEntrySig();
                lanEntryChunk = 0;
                lanEntrySteps = BuildLobbyEntrySteps(false)
                    .GetEnumerator();
                if (FrameLogEnabled)
                    RunLog(LOG_OVERLAY_BUILD, "局域入口页"
                        + (launchDone ? "首页预建开始"
                            : "启动预建开始"));
                return true;
            }
        }
        if (lanEntryCacheSig != LanEntrySig())
        {
            DiscardLanEntryCache("签名变");
            return true;
        }
        Transform keepLayer = overlayLayer;
        var keepNick = lanNickInput;
        var keepCode = lanCodeInput;
        var keepIcon = lanRefreshIcon;
        var keepDot = lanSearchDot;
        var keepThumb = lanScrollThumb;
        var keepList = lanListContentRt;
        float keepTop = lanListViewTop, keepH = lanListViewH;
        float keepContentH = lanListContentH;
        float keepThumbX = lanListThumbX, keepThumbH = lanListThumbH;
        overlayLayer = lanEntryCache.transform;
        lanNickInput = lanEntryNickInput;
        lanCodeInput = lanEntryCodeInput;
        lanRefreshIcon = lanEntryRefreshIcon;
        lanSearchDot = lanEntrySearchDot;
        lanScrollThumb = lanEntryScrollThumb;
        lanListContentRt = lanEntryListRt;
        // Restore this lobby’s geometry before resuming the next build step.
        lanListViewTop = lanEntryListViewTop;
        lanListViewH = lanEntryListViewH;
        lanListContentH = lanEntryListContentH;
        lanListThumbX = lanEntryListThumbX;
        lanListThumbH = lanEntryListThumbH;
        var keepNote = lanDynNoteLabel;
        var keepStatus = lanDynStatusLabel;
        var keepNoteBtn = lanDynNoteBtn;
        var keepDynDot = lanDynDotImg;
        var keepListContent = lanDynListContent;
        float keepListCx = lanDynListCx, keepListW = lanDynListW;
        float keepBotCy = lanDynBotCy;
        lanDynNoteLabel = lanEntryNoteLabel;
        lanDynStatusLabel = lanEntryStatusLabel;
        lanDynNoteBtn = lanEntryNoteBtn;
        lanDynDotImg = lanEntryDotImg;
        lanDynListContent = lanEntryListContent;
        lanDynListCx = lanEntryListCx;
        lanDynListW = lanEntryListW;
        lanDynBotCy = lanEntryBotCy;
        bool more;
        try { more = lanEntrySteps.MoveNext(); }
        finally
        {
            lanEntryNickInput = lanNickInput;
            lanEntryCodeInput = lanCodeInput;
            lanEntryRefreshIcon = lanRefreshIcon;
            lanEntrySearchDot = lanSearchDot;
            lanEntryScrollThumb = lanScrollThumb;
            lanEntryListRt = lanListContentRt;
            lanEntryListViewTop = lanListViewTop;
            lanEntryListViewH = lanListViewH;
            lanEntryListContentH = lanListContentH;
            lanEntryListThumbX = lanListThumbX;
            lanEntryListThumbH = lanListThumbH;
            lanEntryNoteLabel = lanDynNoteLabel;
            lanEntryStatusLabel = lanDynStatusLabel;
            lanEntryNoteBtn = lanDynNoteBtn;
            lanEntryDotImg = lanDynDotImg;
            lanEntryListContent = lanDynListContent;
            lanEntryListCx = lanDynListCx;
            lanEntryListW = lanDynListW;
            lanEntryBotCy = lanDynBotCy;
            lanDynNoteLabel = keepNote;
            lanDynStatusLabel = keepStatus;
            lanDynNoteBtn = keepNoteBtn;
            lanDynDotImg = keepDynDot;
            lanDynListContent = keepListContent;
            lanDynListCx = keepListCx;
            lanDynListW = keepListW;
            lanDynBotCy = keepBotCy;
            overlayLayer = keepLayer;
            lanNickInput = keepNick;
            lanCodeInput = keepCode;
            lanRefreshIcon = keepIcon;
            lanSearchDot = keepDot;
            lanScrollThumb = keepThumb;
            lanListContentRt = keepList;
            lanListViewTop = keepTop;
            lanListViewH = keepH;
            lanListContentH = keepContentH;
            lanListThumbX = keepThumbX;
            lanListThumbH = keepThumbH;
        }
        lanEntryChunk++;
        if (!more)
        {
            lanEntrySteps = null;
            lanEntryCacheReady = true;
            SetCacheCanvases(lanEntryCache, false);
            lanEntryDynSig = LanEntryDynSig();
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, "局域入口页"
                    + (launchDone ? "首页预建完成 块="
                        : "启动预建完成 块=") + lanEntryChunk);
        }
        return true;
    }

    // 首页空闲续建：点按/长帧让路，同四页预建口径
    private void LanEntryPrebuildTick(float dt)
    {
        if (lanEntryPrebuildOff || lanEntryCacheReady) return;
        if (state != "home" || overlay != "") return;
        lanEntryTimer -= dt;
        if (lanEntryTimer > 0f) return;
        if (HomePointerEdge() || dt > 0.05f)
        {
            lanEntryTimer = 0.05f;
            return;
        }
        lanEntryTimer = 0.025f;
        try { StepLanEntryPrebuild(); }
        catch (System.Exception ex)
        {
            lanEntryPrebuildOff = true;
            DiscardLanEntryCache("异常");
            RunLog(LOG_OVERLAY_BUILD,
                "局域入口页预建异常停用 " + ex.GetType().Name);
        }
    }

    private void HideLanEntryCache()
    {
        if (lanEntryCache == null || !lanEntryCacheShown) return;
        lanEntryCacheShown = false;
        SetCacheCanvases(lanEntryCache, false);
        if (lanEntryCacheGroup != null)
        {
            lanEntryCacheGroup.alpha = 0f;
            lanEntryCacheGroup.blocksRaycasts = false;
        }
        if (lanEntryCacheRay != null)
            lanEntryCacheRay.enabled = false;
        if (lanEntryCacheDim != null)
            lanEntryCacheDim.raycastTarget = false;
        lanNickInput = null;
        lanCodeInput = null;
        lanRefreshIcon = null;
        lanSearchDot = null;
        lanScrollThumb = null;
        lanListContentRt = null;
    }

    // 点开局域入口页：缓存就绪且签名对上直接显示（秒出），
    // 否则返回 false 走原整页构建
    private bool TryShowLanEntryCache()
    {
        if (lanOnlineMode || lanSettingsOpen || lan == null
            || lan.State != "idle" || lan.SelftestRunning
            || !lanEntryCacheReady || lanEntryCache == null)
            return false;
        if (lanEntryCacheSig != LanEntrySig())
        {
            DiscardLanEntryCache("签名变");
            return false;
        }
        HideLanSettingsCache();
        HideOnlineEntryCache();
        HideOnlineSettingsCache();
        if (lanEntryCacheShown)
        {
            LanEntryRefreshDynamic();
            return true;
        }
        LanEntryRefreshDynamic();
        Clear(overlayLayer);
        lanEntryCache.transform.SetAsLastSibling();
        SetCacheCanvases(lanEntryCache, true);
        lanEntryCacheGroup.alpha = 1f;
        lanEntryCacheGroup.blocksRaycasts = true;
        lanEntryCacheRay.enabled = true;
        lanEntryCacheDim.raycastTarget = true;
        overlayDim = lanEntryCacheDim;
        lanNickInput = lanEntryNickInput;
        lanCodeInput = lanEntryCodeInput;
        lanRefreshIcon = lanEntryRefreshIcon;
        lanSearchDot = lanEntrySearchDot;
        lanScrollThumb = lanEntryScrollThumb;
        lanListContentRt = lanEntryListRt;
        lanListViewTop = lanEntryListViewTop;
        lanListViewH = lanEntryListViewH;
        lanListContentH = lanEntryListContentH;
        lanListThumbX = lanEntryListThumbX;
        lanListThumbH = lanEntryListThumbH;
        if (lanNickInput != null
            && lanNickInput.text != lanNickText)
            lanNickInput.text = lanNickText;
        if (lanCodeInput != null
            && lanCodeInput.text != lanCodeText)
            lanCodeInput.text = lanCodeText;
        lanEntryCacheShown = true;
        lan.StartDiscovery();
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, "局域入口页缓存命中秒出");
        return true;
    }

    // ------------------------------------------------------------ 在线入口页预建缓存
    // 稳定签名：只含风格/安全区/尺寸，动态变化不作废预建
    private string OnlineEntrySig()
    {
        return btnStyle + "|" + safeM + "|" + SafeH + "|"
            + W + "|" + H;
    }

    // 动态签名：错误/状态/自测/附近房间，变了只刷动态段
    private string OnlineEntryDynSig()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(lan != null ? lan.ErrorText : "").Append('|')
            .Append(lan != null ? lan.StatusText : "").Append('|')
            .Append(lan != null && lan.SelftestRunning).Append('|')
            .Append(lan != null && lan.SelftestLines.Count > 0
                ? lan.SelftestLines[lan.SelftestLines.Count - 1]
                : "");
        if (lan != null)
            foreach (var r in lan.OnlineRooms)
                sb.Append('|').Append(r.Code).Append(',')
                    .Append(r.Name).Append(',').Append(r.Players)
                    .Append(',').Append(r.Started).Append(',')
                    .Append(r.Locked).Append(',')
                    .Append(r.Seats);
        sb.Append('|').Append(lan != null
            ? lan.OnlineRoomsError : "")
            .Append('|').Append(lan != null
                && lan.OnlineRoomsLoaded)
            .Append('|').Append(lanInviteCode)
            .Append('|').Append(lanCodeText);
        return sb.ToString();
    }

    // 动态段原地刷新：小字行/状态字/状态点/房间列表。
    // 列表只重建内容行（通常 0-数行），整页骨架不动。
    private void OnlineEntryRefreshDynamic()
    {
        string dyn = OnlineEntryDynSig();
        if (dyn == onlineEntryDynSig) return;
        onlineEntryDynSig = dyn;
        Color subBlue = new Color(0.73f, 0.79f, 0.89f);
        if (onlineEntryNoteLabel != null)
        {
            string note;
            Color col;
            bool selfBtn = false;
            if (lan.ErrorText != "")
            {
                if (lan.ErrorText != lanLastErrorShown)
                {
                    lanLastErrorShown = lan.ErrorText;
                    ShowToast(lan.ErrorText);
                }
                note = TruncateToWidth(lan.ErrorText, 13f, 316f);
                col = new Color(1.0f, 0.62f, 0.52f);
            }
            else
            {
                lanLastErrorShown = "";
                if (LanInviteNote() != "")
                {
                    note = LanInviteNote();
                    col = new Color(1.0f, 0.80f, 0.45f);
                }
                else
                {
                    note = lan.StatusText != "" ? lan.StatusText
                        : "空座位可添加 AI · 满 4 座开始";
                    col = WithA(subBlue, 0.7f);
                }
            }
            if (onlineEntryNoteLabel.text != note)
                onlineEntryNoteLabel.text = note;
            onlineEntryNoteLabel.color = col;
            if (onlineEntryNoteBtn != null)
                SetActiveIfChanged(onlineEntryNoteBtn, selfBtn);
        }
        int roomCount = lan.OnlineRooms.Count;
        if (onlineEntryStatusLabel != null)
        {
            string status = lan.OnlineRoomsError != ""
                ? lan.OnlineRoomsError
                : !lan.OnlineRoomsLoaded ? "正在连接"
                : roomCount > 0 ? roomCount + " 个房间" : "已连接";
            float sOff = Mathf.Max(0f, safeM - 43f);
            float maxW = (901f - sOff) - 92f - (415f + 138f);
            status = TruncateToWidth(status, 15f, maxW);
            if (onlineEntryStatusLabel.text != status)
                onlineEntryStatusLabel.text = status;
            onlineEntryStatusLabel.color =
                lan.OnlineRoomsError != ""
                    ? new Color(1.0f, 0.62f, 0.52f) : subBlue;
        }
        if (onlineEntryDotImg != null)
            onlineEntryDotImg.color =
                lan.OnlineRoomsError != ""
                    ? new Color(0.94f, 0.45f, 0.38f)
                    : new Color(0.29f, 0.87f, 0.50f);
        if (onlineEntryListContent == null
            || onlineEntryListRt == null) return;
        Clear(onlineEntryListContent);
        float viewTop = onlineEntryListViewTop;
        float viewH = onlineEntryListViewH;
        const float rowH = 56f, pitch = 64f;
        float contentH = Mathf.Max(viewH, roomCount * pitch + 8f);
        onlineEntryListContentH = contentH;
        lanListContentH = contentH;
        var rt = onlineEntryListRt;
        rt.sizeDelta = new Vector2(rt.sizeDelta.x, contentH);
        float maxScroll = Mathf.Max(0f, contentH - viewH);
        float saved = Mathf.Clamp(lanOnlineScrollY, 0f, maxScroll);
        rt.anchoredPosition = new Vector2(
            rt.anchoredPosition.x, saved);
        System.Func<float, float> vy = screenY =>
            screenY - viewTop - contentH / 2f + H / 2f;
        Transform content = onlineEntryListContent;
        float listCx = onlineEntryListCx, listW = onlineEntryListW;
        if (roomCount == 0)
        {
            Label(content, "暂无在线房间", 20,
                WithA(subBlue, 0.95f), listCx,
                vy(viewTop + viewH / 2f - 18f), 400, 30);
            Label(content,
                "让朋友先创建房间，或输入房间号加入",
                14, WithA(subBlue, 0.7f), listCx,
                vy(viewTop + viewH / 2f + 14f), listW - 16f, 22);
        }
        for (int i = 0; i < roomCount; i++)
        {
            float rowCy = vy(viewTop + 4f + rowH / 2f + i * pitch);
            var r = lan.OnlineRooms[i];
            string code = r.Code, nick = r.Name;
            bool locked = r.Locked;
            LanEntryRoomRow(content, rowCy, listCx, listW,
                code, nick != "" ? nick : "房主",
                r.Seats > 0 ? r.Seats
                    : Mathf.Min(4, r.Players),
                r.Started, locked, true, "加入", () =>
                {
                    LanCaptureInputs();
                    lan.Nickname = (lanNickText ?? "").Trim();
                    LanClick();
                    if (locked)
                    {
                        lanPwdPromptCode = code;
                        lanPwdText = "";
                        BuildLanLobby();
                    }
                    else lan.JoinOnlineRoom(code);
                });
        }
        // 滚动条显隐随内容高（滑块在缓存页内按名找）
        if (onlineEntryScrollThumb != null)
            SetActiveIfChanged(
                onlineEntryScrollThumb.gameObject, maxScroll > 1f);
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD,
                "在线入口页动态段刷新 房间=" + roomCount);
    }

    private bool OnlineEntryPrebuildDone()
    {
        return onlineEntryPrebuildOff || onlineEntryCacheReady;
    }

    private void DiscardOnlineEntryCache(string why)
    {
        if (onlineEntryCache != null) Destroy(onlineEntryCache);
        onlineEntryCache = null;
        onlineEntryCacheGroup = null;
        onlineEntryCacheRay = null;
        onlineEntryCacheDim = null;
        onlineEntryCacheSig = "";
        onlineEntryCacheReady = false;
        onlineEntryCacheShown = false;
        onlineEntrySteps = null;
        onlineEntryNickInput = null;
        onlineEntryCodeInput = null;
        onlineEntryRefreshIcon = null;
        onlineEntrySearchDot = null;
        onlineEntryScrollThumb = null;
        onlineEntryListRt = null;
        onlineEntryNoteLabel = null;
        onlineEntryStatusLabel = null;
        onlineEntryNoteBtn = null;
        onlineEntryDotImg = null;
        onlineEntryListContent = null;
        onlineEntryDynSig = "";
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD,
                "在线入口页预建丢弃(" + why + ")");
    }

    // 推进一步预建（启动期每帧一块/首页空闲点按让路）；
    // 构建期间换入 overlayLayer 与入口页全局引用、推完换
    // 出寄存，首页画面/点按与其它浮层不受影响
    private bool StepOnlineEntryPrebuild()
    {
        if (onlineEntryPrebuildOff || onlineEntryCacheReady)
            return false;
        if (overlay == "lan" || lan == null
            || lan.State != "idle" || lan.SelftestRunning)
            return false;
        if (onlineEntrySteps == null)
        {
            if (onlineEntryCache != null
                && onlineEntryCacheSig != OnlineEntrySig())
                DiscardOnlineEntryCache("签名变");
            if (onlineEntryCache == null)
            {
                onlineEntryCache = new GameObject(
                    "OnlineEntryCache", typeof(RectTransform),
                    typeof(Canvas), typeof(GuandanGuardRaycaster),
                    typeof(CanvasGroup));
                onlineEntryCache.transform.SetParent(
                    overlayCacheLayer, false);
                Full(onlineEntryCache);
                onlineEntryCacheRay = onlineEntryCache
                    .GetComponent<GraphicRaycaster>();
                onlineEntryCacheRay.enabled = false;
                onlineEntryCacheGroup = onlineEntryCache
                    .GetComponent<CanvasGroup>();
                onlineEntryCacheGroup.alpha = 0f;
                onlineEntryCacheGroup.blocksRaycasts = false;
                onlineEntryCacheDim = MakePopupDim(
                    onlineEntryCache.transform);
                onlineEntryCacheDim.raycastTarget = false;
                onlineEntryCacheSig = OnlineEntrySig();
                onlineEntryChunk = 0;
                onlineEntrySteps = BuildLobbyEntrySteps(true)
                    .GetEnumerator();
                if (FrameLogEnabled)
                    RunLog(LOG_OVERLAY_BUILD, "在线入口页"
                        + (launchDone ? "首页预建开始"
                            : "启动预建开始"));
                return true;
            }
        }
        if (onlineEntryCacheSig != OnlineEntrySig())
        {
            DiscardOnlineEntryCache("签名变");
            return true;
        }
        Transform keepLayer = overlayLayer;
        var keepNick = lanNickInput;
        var keepCode = lanCodeInput;
        var keepIcon = lanRefreshIcon;
        var keepDot = lanSearchDot;
        var keepThumb = lanScrollThumb;
        var keepList = lanListContentRt;
        float keepTop = lanListViewTop, keepH = lanListViewH;
        float keepContentH = lanListContentH;
        float keepThumbX = lanListThumbX, keepThumbH = lanListThumbH;
        overlayLayer = onlineEntryCache.transform;
        lanNickInput = onlineEntryNickInput;
        lanCodeInput = onlineEntryCodeInput;
        lanRefreshIcon = onlineEntryRefreshIcon;
        lanSearchDot = onlineEntrySearchDot;
        lanScrollThumb = onlineEntryScrollThumb;
        lanListContentRt = onlineEntryListRt;
        // Restore this lobby’s geometry before resuming the next build step.
        lanListViewTop = onlineEntryListViewTop;
        lanListViewH = onlineEntryListViewH;
        lanListContentH = onlineEntryListContentH;
        lanListThumbX = onlineEntryListThumbX;
        lanListThumbH = onlineEntryListThumbH;
        var keepNote = lanDynNoteLabel;
        var keepStatus = lanDynStatusLabel;
        var keepNoteBtn = lanDynNoteBtn;
        var keepDynDot = lanDynDotImg;
        var keepListContent = lanDynListContent;
        float keepListCx = lanDynListCx, keepListW = lanDynListW;
        float keepBotCy = lanDynBotCy;
        lanDynNoteLabel = onlineEntryNoteLabel;
        lanDynStatusLabel = onlineEntryStatusLabel;
        lanDynNoteBtn = onlineEntryNoteBtn;
        lanDynDotImg = onlineEntryDotImg;
        lanDynListContent = onlineEntryListContent;
        lanDynListCx = onlineEntryListCx;
        lanDynListW = onlineEntryListW;
        lanDynBotCy = onlineEntryBotCy;
        bool more;
        try { more = onlineEntrySteps.MoveNext(); }
        finally
        {
            onlineEntryNickInput = lanNickInput;
            onlineEntryCodeInput = lanCodeInput;
            onlineEntryRefreshIcon = lanRefreshIcon;
            onlineEntrySearchDot = lanSearchDot;
            onlineEntryScrollThumb = lanScrollThumb;
            onlineEntryListRt = lanListContentRt;
            onlineEntryListViewTop = lanListViewTop;
            onlineEntryListViewH = lanListViewH;
            onlineEntryListContentH = lanListContentH;
            onlineEntryListThumbX = lanListThumbX;
            onlineEntryListThumbH = lanListThumbH;
            onlineEntryNoteLabel = lanDynNoteLabel;
            onlineEntryStatusLabel = lanDynStatusLabel;
            onlineEntryNoteBtn = lanDynNoteBtn;
            onlineEntryDotImg = lanDynDotImg;
            onlineEntryListContent = lanDynListContent;
            onlineEntryListCx = lanDynListCx;
            onlineEntryListW = lanDynListW;
            onlineEntryBotCy = lanDynBotCy;
            lanDynNoteLabel = keepNote;
            lanDynStatusLabel = keepStatus;
            lanDynNoteBtn = keepNoteBtn;
            lanDynDotImg = keepDynDot;
            lanDynListContent = keepListContent;
            lanDynListCx = keepListCx;
            lanDynListW = keepListW;
            lanDynBotCy = keepBotCy;
            overlayLayer = keepLayer;
            lanNickInput = keepNick;
            lanCodeInput = keepCode;
            lanRefreshIcon = keepIcon;
            lanSearchDot = keepDot;
            lanScrollThumb = keepThumb;
            lanListContentRt = keepList;
            lanListViewTop = keepTop;
            lanListViewH = keepH;
            lanListContentH = keepContentH;
            lanListThumbX = keepThumbX;
            lanListThumbH = keepThumbH;
        }
        onlineEntryChunk++;
        if (!more)
        {
            onlineEntrySteps = null;
            onlineEntryCacheReady = true;
            SetCacheCanvases(onlineEntryCache, false);
            onlineEntryDynSig = OnlineEntryDynSig();
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, "在线入口页"
                    + (launchDone ? "首页预建完成 块="
                        : "启动预建完成 块=") + onlineEntryChunk);
        }
        return true;
    }

    // 首页空闲续建：点按/长帧让路，同四页预建口径
    private void OnlineEntryPrebuildTick(float dt)
    {
        if (onlineEntryPrebuildOff || onlineEntryCacheReady) return;
        if (state != "home" || overlay != "") return;
        onlineEntryTimer -= dt;
        if (onlineEntryTimer > 0f) return;
        if (HomePointerEdge() || dt > 0.0125f)
        {
            onlineEntryTimer = 0.05f;
            return;
        }
        onlineEntryTimer = 0.025f;
        try { StepOnlineEntryPrebuild(); }
        catch (System.Exception ex)
        {
            onlineEntryPrebuildOff = true;
            DiscardOnlineEntryCache("异常");
            RunLog(LOG_OVERLAY_BUILD,
                "在线入口页预建异常停用 " + ex.GetType().Name);
        }
    }

    private void HideOnlineEntryCache()
    {
        if (onlineEntryCache == null || !onlineEntryCacheShown) return;
        onlineEntryCacheShown = false;
        SetCacheCanvases(onlineEntryCache, false);
        if (onlineEntryCacheGroup != null)
        {
            onlineEntryCacheGroup.alpha = 0f;
            onlineEntryCacheGroup.blocksRaycasts = false;
        }
        if (onlineEntryCacheRay != null)
            onlineEntryCacheRay.enabled = false;
        if (onlineEntryCacheDim != null)
            onlineEntryCacheDim.raycastTarget = false;
        lanNickInput = null;
        lanCodeInput = null;
        lanRefreshIcon = null;
        lanSearchDot = null;
        lanScrollThumb = null;
        lanListContentRt = null;
    }

    // 点开在线入口页：缓存就绪且签名对上直接显示（秒出），
    // 否则返回 false 走原整页构建
    private bool TryShowOnlineEntryCache()
    {
        if (!lanOnlineMode || lanSettingsOpen || lan == null
            || lan.State != "idle" || lan.SelftestRunning
            || !onlineEntryCacheReady || onlineEntryCache == null)
            return false;
        if (onlineEntryCacheSig != OnlineEntrySig())
        {
            DiscardOnlineEntryCache("签名变");
            return false;
        }
        HideLanSettingsCache();
        HideOnlineSettingsCache();
        HideLanEntryCache();
        if (onlineEntryCacheShown)
        {
            OnlineEntryRefreshDynamic();
            return true;
        }
        OnlineEntryRefreshDynamic();
        Clear(overlayLayer);
        onlineEntryCache.transform.SetAsLastSibling();
        SetCacheCanvases(onlineEntryCache, true);
        onlineEntryCacheGroup.alpha = 1f;
        onlineEntryCacheGroup.blocksRaycasts = true;
        onlineEntryCacheRay.enabled = true;
        onlineEntryCacheDim.raycastTarget = true;
        overlayDim = onlineEntryCacheDim;
        lanNickInput = onlineEntryNickInput;
        lanCodeInput = onlineEntryCodeInput;
        lanRefreshIcon = onlineEntryRefreshIcon;
        lanSearchDot = onlineEntrySearchDot;
        lanScrollThumb = onlineEntryScrollThumb;
        lanListContentRt = onlineEntryListRt;
        lanListViewTop = onlineEntryListViewTop;
        lanListViewH = onlineEntryListViewH;
        lanListContentH = onlineEntryListContentH;
        lanListThumbX = onlineEntryListThumbX;
        lanListThumbH = onlineEntryListThumbH;
        if (lanNickInput != null
            && lanNickInput.text != lanNickText)
            lanNickInput.text = lanNickText;
        if (lanCodeInput != null
            && lanCodeInput.text != lanCodeText)
            lanCodeInput.text = lanCodeText;
        onlineEntryCacheShown = true;
        lan.RefreshOnlineRooms();
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, "在线入口页缓存命中秒出");
        return true;
    }

    // ------------------------------------------------------------ 房间设置页预建缓存
    // 草稿不进签名：点选项不 Discard 缓存，原地刷新
    private string LanSettingsSig()
    {
        return btnStyle + "|" + safeM + "|" + SafeH + "|" + W
            + "|" + H + "|lan";
    }

    private bool LanSettingsPrebuildDone()
    {
        return lanSetPrebuildOff || lanSetCacheReady;
    }

    private void DiscardLanSettingsCache(string why)
    {
        if (lanSetCache != null) Destroy(lanSetCache);
        lanSetCache = null;
        lanSetCacheGroup = null;
        lanSetCacheRay = null;
        lanSetCacheDim = null;
        lanSetCacheSig = "";
        lanSetCacheReady = false;
        lanSetCacheShown = false;
        lanSetSteps = null;
        lanSetCustomInput = null;
        lanSetRoomPwdInput = null;
        lanSetCacheView = null;
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD,
                "房间设置页预建丢弃(" + why + ")");
    }

    // 推进一步预建：只建局域新建页（立即开房路径），
    // 草稿/风格变化签名对不上丢弃重建
    private bool StepLanSettingsPrebuild()
    {
        if (lanSetPrebuildOff || lanSetCacheReady) return false;
        if (overlay == "lan" || lan == null
            || lan.State != "idle" || lan.SelftestRunning
            || lanOnlineMode)
            return false;
        if (lanSetSteps == null)
        {
            if (lanSetCache != null
                && lanSetCacheSig != LanSettingsSig())
                DiscardLanSettingsCache("签名变");
            if (lanSetCache == null)
            {
                lanSetCache = new GameObject(
                    "LanSettingsCache", typeof(RectTransform),
                    typeof(Canvas), typeof(GuandanGuardRaycaster),
                    typeof(CanvasGroup));
                lanSetCache.transform.SetParent(
                    overlayCacheLayer, false);
                Full(lanSetCache);
                lanSetCacheRay = lanSetCache
                    .GetComponent<GraphicRaycaster>();
                lanSetCacheRay.enabled = false;
                lanSetCacheGroup = lanSetCache
                    .GetComponent<CanvasGroup>();
                lanSetCacheGroup.alpha = 0f;
                lanSetCacheGroup.blocksRaycasts = false;
                lanSetCacheDim = MakePopupDim(
                    lanSetCache.transform);
                lanSetCacheDim.raycastTarget = false;
                lanSetCacheSig = LanSettingsSig();
                lanSetChunk = 0;
                lanSetSteps = BuildLanSettingsSteps()
                    .GetEnumerator();
                if (FrameLogEnabled)
                    RunLog(LOG_OVERLAY_BUILD, "房间设置页"
                        + (launchDone ? "首页预建开始"
                            : "启动预建开始"));
                return true;
            }
        }
        if (lanSetCacheSig != LanSettingsSig())
        {
            DiscardLanSettingsCache("签名变");
            return true;
        }
        Transform keepLayer = overlayLayer;
        var keepCustom = lanCustomInput;
        var keepPwd = lanRoomPwdInput;
        var keepView = lanSetBuildingView;
        if (lanSetCacheView == null)
            lanSetCacheView = new LanSetView();
        lanSetBuildingView = lanSetCacheView;
        overlayLayer = lanSetCache.transform;
        lanCustomInput = lanSetCustomInput;
        lanRoomPwdInput = lanSetRoomPwdInput;
        bool more;
        try { more = lanSetSteps.MoveNext(); }
        finally
        {
            lanSetCustomInput = lanCustomInput;
            lanSetRoomPwdInput = lanRoomPwdInput;
            lanSetCacheView = lanSetBuildingView;
            lanSetBuildingView = keepView;
            overlayLayer = keepLayer;
            lanCustomInput = keepCustom;
            lanRoomPwdInput = keepPwd;
        }
        lanSetChunk++;
        if (!more)
        {
            lanSetSteps = null;
            lanSetCacheReady = true;
            SetCacheCanvases(lanSetCache, false);
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, "房间设置页"
                    + (launchDone ? "首页预建完成 块="
                        : "启动预建完成 块=") + lanSetChunk);
        }
        return true;
    }

    private void LanSettingsPrebuildTick(float dt)
    {
        if (lanSetPrebuildOff || lanSetCacheReady) return;
        if (state != "home" || overlay != "") return;
        lanSetTimer -= dt;
        if (lanSetTimer > 0f) return;
        if (HomePointerEdge() || dt > 0.0125f)
        {
            lanSetTimer = 0.05f;
            return;
        }
        lanSetTimer = 0.025f;
        try { StepLanSettingsPrebuild(); }
        catch (System.Exception ex)
        {
            lanSetPrebuildOff = true;
            DiscardLanSettingsCache("异常");
            RunLog(LOG_OVERLAY_BUILD,
                "房间设置页预建异常停用 " + ex.GetType().Name);
        }
    }

    private void HideLanSettingsCache()
    {
        if (lanSetCache == null || !lanSetCacheShown) return;
        lanSetCacheShown = false;
        SetCacheCanvases(lanSetCache, false);
        if (lanSetCacheGroup != null)
        {
            lanSetCacheGroup.alpha = 0f;
            lanSetCacheGroup.blocksRaycasts = false;
        }
        if (lanSetCacheRay != null) lanSetCacheRay.enabled = false;
        if (lanSetCacheDim != null)
            lanSetCacheDim.raycastTarget = false;
        lanCustomInput = null;
        lanRoomPwdInput = null;
    }

    // 立即开房：缓存就绪且签名对上直接显示（秒出）
    private bool TryShowLanSettingsCache()
    {
        if (!lanSettingsOpen || lanOnlineMode || lan == null
            || lan.State != "idle" || lan.SelftestRunning
            || !lanSetCacheReady || lanSetCache == null)
            return false;
        if (lanSetCacheSig != LanSettingsSig())
        {
            DiscardLanSettingsCache("签名变");
            return false;
        }
        if (lanSetCacheShown)
        {
            // 点选项走这里：草稿已变，原地刷新不 Discard
            RefreshLanSettingsView(lanSetCacheView);
            return true;
        }
        HideLanEntryCache();
        HideOnlineEntryCache();
        HideOnlineSettingsCache();
        Clear(overlayLayer);
        lanSetCache.transform.SetAsLastSibling();
        SetCacheCanvases(lanSetCache, true);
        lanSetCacheGroup.alpha = 1f;
        lanSetCacheGroup.blocksRaycasts = true;
        lanSetCacheRay.enabled = true;
        lanSetCacheDim.raycastTarget = true;
        overlayDim = lanSetCacheDim;
        lanCustomInput = lanSetCustomInput;
        lanRoomPwdInput = lanSetRoomPwdInput;
        if (lanCustomInput != null
            && lanCustomInput.text != lanCustomText)
            lanCustomInput.text = lanCustomText;
        if (lanRoomPwdInput != null
            && lanRoomPwdInput.text != lanRoomPwdText)
            lanRoomPwdInput.text = lanRoomPwdText;
        RefreshLanSettingsView(lanSetCacheView);
        lanSetCacheShown = true;
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, "房间设置页缓存命中秒出");
        return true;
    }

    // ------------------------------------------------------------ 在线房间设置页预建缓存
    private string OnlineSettingsSig()
    {
        return btnStyle + "|" + safeM + "|" + SafeH + "|" + W
            + "|" + H + "|online";
    }

    private bool OnlineSettingsPrebuildDone()
    {
        return onlineSetPrebuildOff || onlineSetCacheReady;
    }

    private void DiscardOnlineSettingsCache(string why)
    {
        if (onlineSetCache != null) Destroy(onlineSetCache);
        onlineSetCache = null;
        onlineSetCacheGroup = null;
        onlineSetCacheRay = null;
        onlineSetCacheDim = null;
        onlineSetCacheSig = "";
        onlineSetCacheReady = false;
        onlineSetCacheShown = false;
        onlineSetSteps = null;
        onlineSetCustomInput = null;
        onlineSetRoomPwdInput = null;
        onlineSetCacheView = null;
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD,
                "在线房间设置页预建丢弃(" + why + ")");
    }

    // 推进一步预建：只建局域新建页（立即开房路径），
    // 草稿/风格变化签名对不上丢弃重建
    private bool StepOnlineSettingsPrebuild()
    {
        if (onlineSetPrebuildOff || onlineSetCacheReady) return false;
        if (overlay == "lan" || lan == null
            || lan.State != "idle" || lan.SelftestRunning)
            return false;
        if (onlineSetSteps == null)
        {
            if (onlineSetCache != null
                && onlineSetCacheSig != OnlineSettingsSig())
                DiscardOnlineSettingsCache("签名变");
            if (onlineSetCache == null)
            {
                onlineSetCache = new GameObject(
                    "OnlineSettingsCache", typeof(RectTransform),
                    typeof(Canvas), typeof(GuandanGuardRaycaster),
                    typeof(CanvasGroup));
                onlineSetCache.transform.SetParent(
                    overlayCacheLayer, false);
                Full(onlineSetCache);
                onlineSetCacheRay = onlineSetCache
                    .GetComponent<GraphicRaycaster>();
                onlineSetCacheRay.enabled = false;
                onlineSetCacheGroup = onlineSetCache
                    .GetComponent<CanvasGroup>();
                onlineSetCacheGroup.alpha = 0f;
                onlineSetCacheGroup.blocksRaycasts = false;
                onlineSetCacheDim = MakePopupDim(
                    onlineSetCache.transform);
                onlineSetCacheDim.raycastTarget = false;
                onlineSetCacheSig = OnlineSettingsSig();
                onlineSetChunk = 0;
                onlineSetSteps = BuildLanSettingsSteps()
                    .GetEnumerator();
                if (FrameLogEnabled)
                    RunLog(LOG_OVERLAY_BUILD, "在线房间设置页"
                        + (launchDone ? "首页预建开始"
                            : "启动预建开始"));
                return true;
            }
        }
        if (onlineSetCacheSig != OnlineSettingsSig())
        {
            DiscardOnlineSettingsCache("签名变");
            return true;
        }
        Transform keepLayer = overlayLayer;
        var keepCustom = lanCustomInput;
        var keepPwd = lanRoomPwdInput;
        bool keepOnline = lanOnlineMode;
        var keepView = lanSetBuildingView;
        if (onlineSetCacheView == null)
            onlineSetCacheView = new LanSetView();
        lanSetBuildingView = onlineSetCacheView;
        lanOnlineMode = true;
        overlayLayer = onlineSetCache.transform;
        lanCustomInput = onlineSetCustomInput;
        lanRoomPwdInput = onlineSetRoomPwdInput;
        bool more;
        try { more = onlineSetSteps.MoveNext(); }
        finally
        {
            onlineSetCustomInput = lanCustomInput;
            onlineSetRoomPwdInput = lanRoomPwdInput;
            onlineSetCacheView = lanSetBuildingView;
            lanSetBuildingView = keepView;
            overlayLayer = keepLayer;
            lanCustomInput = keepCustom;
            lanRoomPwdInput = keepPwd;
            lanOnlineMode = keepOnline;
        }
        onlineSetChunk++;
        if (!more)
        {
            onlineSetSteps = null;
            onlineSetCacheReady = true;
            SetCacheCanvases(onlineSetCache, false);
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, "在线房间设置页"
                    + (launchDone ? "首页预建完成 块="
                        : "启动预建完成 块=") + onlineSetChunk);
        }
        return true;
    }

    private void OnlineSettingsPrebuildTick(float dt)
    {
        if (onlineSetPrebuildOff || onlineSetCacheReady) return;
        if (state != "home" || overlay != "") return;
        onlineSetTimer -= dt;
        if (onlineSetTimer > 0f) return;
        if (HomePointerEdge() || dt > 0.0125f)
        {
            onlineSetTimer = 0.05f;
            return;
        }
        onlineSetTimer = 0.025f;
        try { StepOnlineSettingsPrebuild(); }
        catch (System.Exception ex)
        {
            onlineSetPrebuildOff = true;
            DiscardOnlineSettingsCache("异常");
            RunLog(LOG_OVERLAY_BUILD,
                "在线房间设置页预建异常停用 " + ex.GetType().Name);
        }
    }

    private void HideOnlineSettingsCache()
    {
        if (onlineSetCache == null || !onlineSetCacheShown) return;
        onlineSetCacheShown = false;
        SetCacheCanvases(onlineSetCache, false);
        if (onlineSetCacheGroup != null)
        {
            onlineSetCacheGroup.alpha = 0f;
            onlineSetCacheGroup.blocksRaycasts = false;
        }
        if (onlineSetCacheRay != null) onlineSetCacheRay.enabled = false;
        if (onlineSetCacheDim != null)
            onlineSetCacheDim.raycastTarget = false;
        lanCustomInput = null;
        lanRoomPwdInput = null;
    }

    // 立即开房：缓存就绪且签名对上直接显示（秒出）
    private bool TryShowOnlineSettingsCache()
    {
        if (!lanSettingsOpen || !lanOnlineMode || lan == null
            || lan.State != "idle" || lan.SelftestRunning
            || !onlineSetCacheReady || onlineSetCache == null)
            return false;
        if (onlineSetCacheSig != OnlineSettingsSig())
        {
            DiscardOnlineSettingsCache("签名变");
            return false;
        }
        if (onlineSetCacheShown)
        {
            RefreshLanSettingsView(onlineSetCacheView);
            return true;
        }
        HideLanEntryCache();
        HideOnlineEntryCache();
        HideLanSettingsCache();
        Clear(overlayLayer);
        onlineSetCache.transform.SetAsLastSibling();
        SetCacheCanvases(onlineSetCache, true);
        onlineSetCacheGroup.alpha = 1f;
        onlineSetCacheGroup.blocksRaycasts = true;
        onlineSetCacheRay.enabled = true;
        onlineSetCacheDim.raycastTarget = true;
        overlayDim = onlineSetCacheDim;
        lanCustomInput = onlineSetCustomInput;
        lanRoomPwdInput = onlineSetRoomPwdInput;
        if (lanCustomInput != null
            && lanCustomInput.text != lanCustomText)
            lanCustomInput.text = lanCustomText;
        if (lanRoomPwdInput != null
            && lanRoomPwdInput.text != lanRoomPwdText)
            lanRoomPwdInput.text = lanRoomPwdText;
        RefreshLanSettingsView(onlineSetCacheView);
        onlineSetCacheShown = true;
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, "在线房间设置页缓存命中秒出");
        return true;
    }

    // 房间列表一行（定版图）：房间号大字+房主昵称小字（不拼
    // 房间名标注），座位点+n/4，状态点+等待中/游戏中/已满，
    // 加入/观战主按钮（不可加入置灰）。坐标为滚动内容虚拟坐标。
    private void LanEntryRoomRow(Transform content, float cy,
        float listCx, float listW, string code, string nick,
        int seats, bool started, bool locked, bool joinable,
        string joinLabel, Action onJoin)
    {
        bool esport = btnStyle == "esport";
        Color accent = esport ? Neon : Gold;
        Color subBlue = new Color(0.73f, 0.79f, 0.89f);
        float left = listCx - listW / 2f, right = listCx + listW / 2f;
        Panel(content, listCx, cy, listW, 56f,
            WithA(Color.white, joinable ? 0.07f : 0.04f),
            true, false, 14f);
        var ring = Panel(content, listCx, cy, listW, 56f,
            WithA(accent, joinable ? 0.45f : 0.18f),
            true, false, 14f);
        ring.sprite = RoundedRingSprite(14f, 1.2f);
        ring.type = Image.Type.Sliced;
        LabelLeft(content, code, 21,
            joinable ? Color.white : WithA(Color.white, 0.55f),
            left + 16f, cy - 11f);
        string nickText = TruncateToWidth(nick ?? "", 13f, 130f);
        LabelLeft(content, nickText, 13,
            WithA(subBlue, joinable ? 1f : 0.6f),
            left + 16f, cy + 15f);
        if (locked)
        {
            var lockTex = EmojiTex("🔒");
            if (lockTex != null)
                TexImage(content, lockTex,
                    left + 22f + MeasureText(nickText, 13f),
                    cy + 15f, 15f, 15f);
        }
        seats = Mathf.Clamp(seats, 0, 4);
        for (int i = 0; i < 4; i++)
        {
            var dotImg = Panel(content, right - 276f + i * 17f, cy,
                10f, 10f,
                i < seats ? accent : WithA(Color.white, 0.22f),
                true, false, 5f);
            dotImg.sprite = circleSprite;
            dotImg.type = Image.Type.Simple;
        }
        Label(content, seats + "/4", 16, Color.white,
            right - 196f, cy, 44, 22);
        string stateText = started ? "游戏中"
            : seats >= 4 ? "已满" : "等待中";
        Color stateColor = started || seats >= 4
            ? new Color(0.98f, 0.72f, 0.25f)
            : new Color(0.29f, 0.87f, 0.50f);
        var stateDot = Panel(content, right - 162f, cy, 9f, 9f,
            stateColor, true, false, 4.5f);
        stateDot.sprite = circleSprite;
        stateDot.type = Image.Type.Simple;
        LabelLeft(content, stateText, 14, subBlue, right - 152f, cy);
        Btn(content, joinLabel, right - 50f, cy, 84f, 36f,
            true, 17f, onJoin, joinable, null, !joinable);
    }

    // 滚动条滑块位置（随内容滚动偏移更新）
    private void LanPlaceScrollThumb()
    {
        if (lanScrollThumb == null || lanListContentRt == null)
            return;
        float maxScroll = Mathf.Max(1f,
            lanListContentH - lanListViewH);
        float frac = Mathf.Clamp01(
            lanListContentRt.anchoredPosition.y / maxScroll);
        float y = lanListViewTop + 4f + lanListThumbH / 2f
            + frac * (lanListViewH - 8f - lanListThumbH);
        lanScrollThumb.GetComponent<RectTransform>().anchoredPosition =
            new Vector2(lanListThumbX - W / 2f, H / 2f - y);
    }

    // 入口页「复制邀请链接」：还没开房时先走开房流程，房间
    // 建好（在线连上/局域网 hosting）后自动复制邀请链接
    private void LanEntryCopyInvite()
    {
        LanCaptureInputs();
        if ((lanNickText ?? "").Trim() == "")
        {
            LanClick();
            ShowToast("先填个昵称，再开房复制邀请");
            return;
        }
        lanCopyInvitePending = true;
        LanActivate("lan_open_settings");
        if (!lanSettingsOpen) lanCopyInvitePending = false;
    }

    // 复制邀请链接（在线带房间号网页链接；局域网带房间号+
    // 房主地址，朋友在局域网页粘贴加入；均不带房间密码）
    private void LanCopyInviteLink()
    {
        string invite, code;
        if (lan.OnlineMode)
        {
            if (lan.State != "guest" || lan.OnlineRoomCode == "")
                return;
            code = lan.OnlineRoomCode;
            invite = GuandanLan.BuildInviteText(code);
        }
        else
        {
            if (lan.State != "hosting") return;
            code = lan.LanRoomCode;
            string addr = lan.HostCandidates.Count > 0
                ? lan.HostCandidates[0] : lan.HostAddress;
            int colon = addr.LastIndexOf(':');
            int port;
            if (colon <= 0 || !int.TryParse(
                    addr.Substring(colon + 1), out port))
            {
                ShowToast("邀请链接生成失败，房间号 " + code
                    + " 请手动发给朋友");
                return;
            }
            invite = GuandanLan.BuildLanInviteText(code,
                addr.Substring(0, colon), port);
        }
        LanClick();
#if UNITY_WEBGL && !UNITY_EDITOR
        // jslib 复制无成功回调：不谎报已复制，提示带房间号
        AotNative.CopyText(invite);
        ShowToast("房间号 " + code + "，邀请文案已生成，粘贴发给朋友");
#else
        GUIUtility.systemCopyBuffer = invite;
        if (GUIUtility.systemCopyBuffer == invite)
            ShowToast(lan.OnlineMode
                ? "邀请已复制，发给朋友点链接进房"
                : "邀请已复制，连同一 WiFi 的朋友粘贴就能进房");
        else
            ShowToast("复制失败，房间号 " + code
                + " 请手动发给朋友");
#endif
    }


    // ------------------------------------------------------------ 房间设置页
    // 定版图 room-settings-preview-20261215-1402l（1912×880 除以 2）：
    // 左上标题、右上返回；规则行 + 子选项行在规则正下方切换；
    // 其余设置两列排布，右下创建房间。全部选项真正生效并同步。
    private void BuildLanSettingsPage()
    {
        var keepView = lanSetBuildingView;
        lanSetBuildingView = new LanSetView();
        try
        {
            foreach (var _ in BuildLanSettingsSteps()) { }
        }
        finally { lanSetBuildingView = keepView; }
    }

    // 设置页子行容器：全屏盒，盒内仍用绝对坐标建件，
    // 显隐整盒切换（规则子行/自定义行/密码行）
    private GameObject LanSetRowBox(string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(overlayLayer, false);
        Full(go);
        return go;
    }

    // 设置页动态段原地刷新：选中药丸配色、规则子行/
    // 自定义行/密码行显隐、标题/错误/摘要/按钮文案、
    // 输入框文本。草稿变化只走这里，不重建整页。
    private void RefreshLanSettingsView(LanSetView view)
    {
        if (view == null) return;
        var d = lanDraft;
        Color ink = new Color(0.14f, 0.11f, 0.02f);
        Color goldBtn = new Color(0.83f, 0.68f, 0.22f);
        foreach (var pill in view.Pills)
        {
            int sel;
            switch (pill.Key)
            {
                case "rule":
                    sel = d.RuleMode == "pass" ? 0
                        : d.RuleMode == "rounds" ? 1 : 2; break;
                case "pass":
                    sel = d.PassTarget == "8" ? 0
                        : d.PassTarget == "10" ? 1
                        : d.PassTarget == "flip" ? 3 : 2; break;
                case "rounds":
                    sel = d.Rounds == 3 ? 0 : d.Rounds == 6 ? 1
                        : d.Rounds == 9 ? 2 : 3; break;
                case "minutes":
                    sel = d.Minutes == 30 ? 0
                        : d.Minutes == 60 ? 1 : 2; break;
                case "spectate":
                    sel = d.Spectate == "off" ? 0
                        : d.Spectate == "first" ? 2 : 1; break;
                case "arrange": sel = d.Arrange ? 0 : 1; break;
                case "turn":
                    sel = d.TurnSeconds == 15 ? 0
                        : d.TurnSeconds == 30 ? 1
                        : d.TurnSeconds == 60 ? 2 : 3; break;
                case "deal":
                    sel = d.DealType == "random" ? 0
                        : d.DealType == "noshuffle" ? 1 : 2; break;
                case "tribute": sel = d.Tribute ? 0 : 1; break;
                case "ai": sel = d.AllowAi ? 1 : 0; break;
                default: sel = -1; break;
            }
            bool on = pill.Index == sel;
            if (pill.Bg != null)
                pill.Bg.color = on ? goldBtn
                    : WithA(Color.white, 0.10f);
            if (pill.Stroke != null)
                pill.Stroke.color = on ? goldBtn
                    : WithA(Color.white, 0.28f);
            if (pill.Label != null)
                pill.Label.color = on ? ink
                    : new Color(0.82f, 0.87f, 0.94f);
        }
        if (view.PassRow != null)
            SetActiveIfChanged(view.PassRow,
                d.RuleMode == "pass");
        if (view.RoundsRow != null)
            SetActiveIfChanged(view.RoundsRow,
                d.RuleMode == "rounds");
        if (view.TimeRow != null)
            SetActiveIfChanged(view.TimeRow,
                d.RuleMode == "time");
        bool custom = (d.RuleMode == "rounds"
                && d.Rounds != 3 && d.Rounds != 6
                && d.Rounds != 9)
            || (d.RuleMode == "time"
                && d.Minutes != 30 && d.Minutes != 60);
        if (view.CustomRow != null)
            SetActiveIfChanged(view.CustomRow, custom);
        if (view.CustomLabel != null)
            view.CustomLabel.text = d.RuleMode == "rounds"
                ? "自定义局数" : "自定义分钟";
        if (view.CustomHint != null)
            view.CustomHint.text = d.RuleMode == "rounds"
                ? "填 1-99" : "填 1-600";
        if (view.CustomInput != null
            && view.CustomInput.text != lanCustomText)
            view.CustomInput.text = lanCustomText;
        bool editingRoom = LanEditingRoomSettings();
        if (view.PwdRow != null)
            SetActiveIfChanged(view.PwdRow,
                lanOnlineMode && !editingRoom);
        if (view.PwdInput != null
            && view.PwdInput.text != lanRoomPwdText)
            view.PwdInput.text = lanRoomPwdText;
        if (view.Title != null)
            view.Title.text = editingRoom ? "房间设置"
                : lanOnlineMode ? "创建在线房间" : "创建房间";
        if (view.Error != null)
        {
            string err = lan != null ? lan.ErrorText : "";
            if (view.Error.text != err) view.Error.text = err;
            SetActiveIfChanged(view.Error.gameObject,
                err != "");
        }
        if (view.Summary != null)
            view.Summary.text = d.Summary();
        if (view.CreateLabel != null)
            view.CreateLabel.text =
                editingRoom ? "保存设置" : "创建房间";
    }

    // 设置页分块构建：正常打开一次推完，预建每帧一块
    private System.Collections.IEnumerable BuildLanSettingsSteps()
    {
        Color ink = new Color(0.14f, 0.11f, 0.02f);
        Color subBlue = new Color(0.73f, 0.79f, 0.89f);
        Color goldBtn = new Color(0.83f, 0.68f, 0.22f);
        GradPanel(overlayLayer, W / 2f, H / 2f, W, H,
            btnStyle=="esport" ? new Color(.03f,.07f,.16f) : new Color(.014f,.09f,.08f),
            btnStyle=="esport" ? new Color(.05f,.13f,.28f) : new Color(.02f,.25f,.19f),
            0f);
        var starRng = new System.Random(3);
        for (int i = 0; i < 70; i++)
        {
            float sx = (float)starRng.NextDouble() * W;
            float sy = (float)starRng.NextDouble() * H;
            float sr = 1f + (float)starRng.NextDouble() * 2f;
            LanEllipse(sx, sy, sr, sr,
                WithA(new Color(1f, 0.86f, 0.59f),
                    0.15f + (float)starRng.NextDouble() * 0.35f));
            if (i % 18 == 17) yield return null;
        }
        yield return null;
        bool editingRoom = LanEditingRoomSettings();
        var view = lanSetBuildingView;
        var titleLabel = LabelLeft(overlayLayer,
            editingRoom ? "房间设置"
                : lanOnlineMode ? "创建在线房间" : "创建房间",
            32, Color.white, 55f, 42f);
        if (view != null) view.Title = titleLabel;
        LabelLeft(overlayLayer, "房间设置", 16, subBlue, 56f, 74f);
        Panel(overlayLayer, 56f + 47f, 91f, 94f, 3f, goldBtn, false);
        LanPillBtn(845f, 46f, 112f, 38f, "‹ 返回", Color.white,
            WithA(Color.white, 0.10f), WithA(Color.white, 0.35f), 18,
            () =>
            {
                LanCaptureInputs();
                LanClick();
                lanSettingsOpen = false;
                lanCopyInvitePending = false;
                BuildLanLobby();
            }, true, out _, out _);
        // 错误行常建藏起，刷新时显隐（不进签名）
        var errorLabel = LabelLeft(overlayLayer,
            lan.ErrorText, 13,
            new Color(1.0f, 0.62f, 0.52f), 56f, 100f);
        errorLabel.horizontalOverflow =
            HorizontalWrapMode.Overflow;
        errorLabel.gameObject.SetActive(lan.ErrorText != "");
        if (view != null) view.Error = errorLabel;

        yield return null;
        // 闭包一律读字段 lanDraft 不捕获局部草稿:本页
        // 预建缓存长驻,期间 lanDraft 会被 Clone 换新
        // (编辑房间设置),捕获旧对象点选项写旧草稿、
        // 刷新与确认读新草稿,改了等于没改
        // 规则 + 子选项（正下方切换）
        LanSettingRow("rule", 55f, 128f, "规则",
            new[] { "过几", "局数", "对局时间" },
            lanDraft.RuleMode == "pass" ? 0 : lanDraft.RuleMode == "rounds" ? 1 : 2,
            i =>
            {
                lanDraft.RuleMode = i == 0 ? "pass" : i == 1 ? "rounds" : "time";
                BuildLanLobby();
            }, ink, subBlue, goldBtn);
        // 三个规则子行全建藏起，刷新按 RuleMode 显一藏二，
        // 点规则选项不再整页重建
        Transform keepLayer1 = overlayLayer;
        var passBox = LanSetRowBox("LanSetPassRow");
        if (view != null) view.PassRow = passBox;
        overlayLayer = passBox.transform;
        LanSettingRow("pass", 55f, 176f, "过几",
                new[] { "过8", "过10", "过A", "翻山" },
                lanDraft.PassTarget == "8" ? 0 : lanDraft.PassTarget == "10" ? 1
                    : lanDraft.PassTarget == "flip" ? 3 : 2,
                i =>
                {
                    lanDraft.PassTarget = i == 0 ? "8" : i == 1 ? "10"
                        : i == 3 ? "flip" : "A";
                    BuildLanLobby();
                }, ink, subBlue, goldBtn);
        overlayLayer = keepLayer1;
        var roundsBox = LanSetRowBox("LanSetRoundsRow");
        if (view != null) view.RoundsRow = roundsBox;
        overlayLayer = roundsBox.transform;
        LanSettingRow("rounds", 55f, 176f, "局数",
                new[] { "3局", "6局", "9局", "自定义" },
                lanDraft.Rounds == 3 ? 0 : lanDraft.Rounds == 6 ? 1
                    : lanDraft.Rounds == 9 ? 2 : 3,
                i =>
                {
                    if (i < 3) lanDraft.Rounds = i == 0 ? 3 : i == 1 ? 6 : 9;
                    else if (lanDraft.Rounds == 3 || lanDraft.Rounds == 6 || lanDraft.Rounds == 9)
                        lanDraft.Rounds = 5;
                    lanCustomText = lanDraft.Rounds.ToString();
                    BuildLanLobby();
                }, ink, subBlue, goldBtn);
        overlayLayer = keepLayer1;
        var timeBox = LanSetRowBox("LanSetTimeRow");
        if (view != null) view.TimeRow = timeBox;
        overlayLayer = timeBox.transform;
        LanSettingRow("minutes", 55f, 176f, "对局时间",
                new[] { "30分钟", "60分钟", "自定义" },
                lanDraft.Minutes == 30 ? 0 : lanDraft.Minutes == 60 ? 1 : 2,
                i =>
                {
                    if (i < 2) lanDraft.Minutes = i == 0 ? 30 : 60;
                    else if (lanDraft.Minutes == 30 || lanDraft.Minutes == 60)
                        lanDraft.Minutes = 45;
                    lanCustomText = lanDraft.Minutes.ToString();
                    BuildLanLobby();
                }, ink, subBlue, goldBtn);
        overlayLayer = keepLayer1;
        yield return null;
        // 自定义行常建藏起，刷新按自定义态显隐+改文案
        var customBox = LanSetRowBox("LanSetCustomRow");
        if (view != null) view.CustomRow = customBox;
        Transform keepLayer2 = overlayLayer;
        overlayLayer = customBox.transform;
        var customLabel = LabelLeft(overlayLayer,
            lanDraft.RuleMode == "rounds" ? "自定义局数" : "自定义分钟",
            15, subBlue, 500f, 320f);
        lanCustomInput = LanMakeInput(660f, 320f, 130f, 34f,
            "输入数字", lanCustomText, 3, 15f, true,
            v => lanCustomText = v);
        var customHint = LabelLeft(overlayLayer,
            lanDraft.RuleMode == "rounds" ? "填 1-99" : "填 1-600",
            12, WithA(subBlue, 0.75f), 735f, 320f);
        overlayLayer = keepLayer2;
        if (view != null)
        {
            view.CustomLabel = customLabel;
            view.CustomHint = customHint;
            view.CustomInput = lanCustomInput;
        }

        yield return null;
        LanSettingRow("spectate", 500f, 128f, "观战",
            new[] { "禁止", "允许", "第一视角" },
            lanDraft.Spectate == "off" ? 0 : lanDraft.Spectate == "first" ? 2 : 1,
            i =>
            {
                lanDraft.Spectate = i == 0 ? "off" : i == 2 ? "first" : "allow";
                BuildLanLobby();
            }, ink, subBlue, goldBtn);
        LanSettingRow("arrange", 500f, 176f, "一键理牌",
            new[] { "启用", "不启用" }, lanDraft.Arrange ? 0 : 1,
            i => { lanDraft.Arrange = i == 0; BuildLanLobby(); },
            ink, subBlue, goldBtn);
        yield return null;
        LanSettingRow("turn", 500f, 224f, "出牌时间",
            new[] { "15秒", "30秒", "60秒", "无托管" },
            lanDraft.TurnSeconds == 15 ? 0 : lanDraft.TurnSeconds == 30 ? 1
                : lanDraft.TurnSeconds == 60 ? 2 : 3,
            i =>
            {
                lanDraft.TurnSeconds = i == 0 ? 15 : i == 1 ? 30
                    : i == 2 ? 60 : 0;
                BuildLanLobby();
            }, ink, subBlue, goldBtn);
        LanSettingRow("deal", 500f, 272f, "发牌类型",
            new[] { "随机", "不洗牌", "牌力均衡" },
            lanDraft.DealType == "random" ? 0
                : lanDraft.DealType == "noshuffle" ? 1 : 2,
            i =>
            {
                lanDraft.DealType = i == 0 ? "random"
                    : i == 1 ? "noshuffle" : "balanced";
                BuildLanLobby();
            }, ink, subBlue, goldBtn);
        yield return null;
        LanSettingRow("tribute", 55f, 224f, "级牌",
            new[] { "进还贡", "无进还贡" }, lanDraft.Tribute ? 0 : 1,
            i => { lanDraft.Tribute = i == 0; BuildLanLobby(); },
            ink, subBlue, goldBtn);
        LanSettingRow("ai", 55f, 272f, "添加人机",
            new[] { "禁止", "允许" }, lanDraft.AllowAi ? 1 : 0,
            i => { lanDraft.AllowAi = i == 1; BuildLanLobby(); },
            ink, subBlue, goldBtn);

        yield return null;
        // 密码行常建藏起，刷新按在线/编辑态显隐
        var pwdBox = LanSetRowBox("LanSetPwdRow");
        if (view != null) view.PwdRow = pwdBox;
        Transform keepLayer3 = overlayLayer;
        overlayLayer = pwdBox.transform;
        LabelLeft(overlayLayer, "房间密码", 15, subBlue, 55f, 320f);
        lanRoomPwdInput = LanMakeInput(300f, 320f, 260f, 36f,
            "可不填，填了朋友要输密码进房", lanRoomPwdText, 16,
            15f, true, v => lanRoomPwdText = v);
        overlayLayer = keepLayer3;
        if (view != null) view.PwdInput = lanRoomPwdInput;
        var summaryLabel = LabelLeft(overlayLayer, lanDraft.Summary(),
            14, WithA(subBlue, 0.85f), 55f, 372f);
        summaryLabel.horizontalOverflow =
            HorizontalWrapMode.Overflow;
        if (view != null) view.Summary = summaryLabel;
        LanPillBtn(778f, 401f, 246f, 43f,
            editingRoom ? "保存设置" : "创建房间", ink, goldBtn,
            goldBtn, 21, () => LanActivate("lan_create_confirm"),
            true, out _, out var createLabel);
        if (view != null) view.CreateLabel = createLabel;
        // 建完按当前草稿刷一遍动态段（子行/自定义/密码
        // 显隐与选中态），预建与真打开同一口径
        RefreshLanSettingsView(view);
    }

    private void LanSettingRow(string key, float x, float y,
        string label, string[] opts, int sel,
        Action<int> onPick, Color ink, Color subBlue,
        Color goldBtn)
    {
        float w = 415f, h = 41f;
        Panel(overlayLayer, x + w / 2f, y, w, h,
            WithA(Color.white, 0.08f), true, false, 13f);
        LanStrokeRRect(x + w / 2f, y, w, h, 13f, 1f,
            WithA(Color.white, 0.22f));
        LabelLeft(overlayLayer, label, 17, Color.white, x + 14f, y);
        for (int i = 0; i < opts.Length; i++)
        {
            int captured = i;
            bool on = i == sel;
            var btn = LanPillBtn(x + 95f + i * 76f + 35f, y,
                70f, 25f, opts[i],
                on ? ink : new Color(0.82f, 0.87f, 0.94f),
                on ? goldBtn : WithA(Color.white, 0.10f),
                on ? goldBtn : WithA(Color.white, 0.28f), 14,
                () =>
                {
                    LanCaptureInputs();
                    LanClick();
                    onPick(captured);
                }, true, out var strokeImg, out var pillLabel);
            if (lanSetBuildingView != null)
                lanSetBuildingView.Pills.Add(new LanSetPill
                {
                    Key = key,
                    Index = i,
                    Bg = btn.GetComponent<Image>(),
                    Stroke = strokeImg,
                    Label = pillLabel,
                });
        }
    }

    private void LanJoinNearby(string host, int port, string code)
    {
        LanCaptureInputs();
        lan.Nickname = (lanNickText ?? "").Trim();
        LanClick();
        lan.LanRoomCode = code ?? "";
        lan.JoinHostPort(host, port);
    }

    // 胶囊按钮（房间设置页用：实心/半透明底 + 描边 + 深/白字）
    private Button LanPillBtn(float cx, float cy, float w, float h,
        string label, Color fg, Color bg, Color stroke, float fontSize,
        Action onClick, bool enabled, out Image strokeImg,
        out Text labelText)
    {
        var go = new GameObject("LanPillBtn", typeof(RectTransform),
            typeof(Image), typeof(Button));
        go.transform.SetParent(overlayLayer, false);
        Place(go, cx, cy, w, h);
        var img = go.GetComponent<Image>();
        img.sprite = RoundedSprite(h / 2f);
        img.type = Image.Type.Sliced;
        img.color = bg;
        img.raycastTarget = true;
        strokeImg = LanStrokeRRect(cx, cy, w, h, h / 2f,
            1.2f, stroke);
        labelText = !string.IsNullOrEmpty(label)
            ? LabelIn(go.transform, label, fontSize, fg, 0, 0,
                w - 8f, h - 4f)
            : null;
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        btn.interactable = enabled;
        if (onClick != null && enabled)
            btn.onClick.AddListener(() => onClick());
        go.AddComponent<PressScale>().Scale = 0.94f;
        return btn;
    }

    // 透明点击区（整卡/文字链接）
    private Button LanTextBtn(float cx, float cy, float w, float h,
        Action onClick)
    {
        var go = new GameObject("LanTextBtn", typeof(RectTransform),
            typeof(Image), typeof(Button));
        go.transform.SetParent(overlayLayer, false);
        Place(go, cx, cy, w, h);
        var img = go.GetComponent<Image>();
        img.color = new Color(0f, 0f, 0f, 0f);
        img.raycastTarget = true;
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        if (onClick != null) btn.onClick.AddListener(() => onClick());
        return btn;
    }

    // 刷新图标：弧线段 + 箭头，整体由 LanUpdate 旋转（搜索中动态）
    private Transform LanRefreshIconIn(Transform parent, float dx,
        float dy, Color color)
    {
        var holder = new GameObject("LanRefreshIcon",
            typeof(RectTransform));
        holder.transform.SetParent(parent, false);
        PlaceIn(holder, dx, dy, 24f, 24f);
        float r = 8f;
        for (int i = 0; i < 11; i++)
        {
            float deg = 50f + i * 26f; // 留出右上缺口放箭头
            float rad = deg * Mathf.Deg2Rad;
            var seg = PanelIn(holder.transform,
                Mathf.Cos(rad) * r, Mathf.Sin(rad) * r,
                5.5f, 2.6f, color, true, 1.3f);
            seg.transform.localRotation = Quaternion.Euler(0f, 0f,
                -deg - 90f);
        }
        var head = PanelIn(holder.transform, r * 0.72f, -r * 0.95f,
            6f, 6f, color, false);
        head.transform.localRotation = Quaternion.Euler(0f, 0f, 45f);
        holder.transform.localRotation =
            Quaternion.Euler(0f, 0f, lanRefreshAngle);
        return holder.transform;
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

    // 圆角矩形描边：单张描边环图（原四边+四角弧段拼
    // 30+ 对象，房间页重建大头之一）
    private Image LanStrokeRRect(float cx, float cy, float w,
        float h, float radius, float thickness, Color color)
    {
        float r = Mathf.Min(radius, Mathf.Min(w, h) / 2f);
        var img = Panel(overlayLayer, cx, cy, w, h, color,
            true, false, r);
        img.sprite = RoundedRingSprite(r, thickness);
        img.type = Image.Type.Sliced;
        return img;
    }

    // 空座位圆角虚线框：单张虚线环图缓存（原沿周长拼
    // 30+ 线段对象）
    private readonly Dictionary<string, Sprite> lanDashCache =
        new Dictionary<string, Sprite>();
    private void LanDashedRRect(float cx, float cy, float w, float h,
        float radius, Color color)
    {
        float cw = w - 2f, ch = h - 2f;
        float r = Mathf.Min(radius, Mathf.Min(cw, ch) / 2f);
        string key = "dr" + Mathf.RoundToInt(cw) + "x"
            + Mathf.RoundToInt(ch) + "r" + Mathf.RoundToInt(r);
        Sprite sp;
        if (!lanDashCache.TryGetValue(key, out sp))
        {
            const int sc = 2;
            int tw = Mathf.Max(4, Mathf.RoundToInt(cw * sc));
            int th = Mathf.Max(4, Mathf.RoundToInt(ch * sc));
            var tex = new Texture2D(tw, th,
                TextureFormat.RGBA32, false);
            var px = new Color[tw * th];
            float hw = cw / 2f, hh = ch / 2f;
            float ix = hw - r, iy = hh - r;
            for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                float px_ = (x + 0.5f) / sc - hw;
                float py_ = hh - (y + 0.5f) / sc;
                float qx = Mathf.Clamp(px_, -ix, ix);
                float qy = Mathf.Clamp(py_, -iy, iy);
                float dx = px_ - qx, dy = py_ - qy;
                float dist = Mathf.Sqrt(dx * dx + dy * dy) - r;
                float a = Mathf.Clamp01(0.8f - Mathf.Abs(dist)
                    + 0.5f);
                if (a <= 0f) continue;
                // 沿周长坐标（7 实 7 虚）：按所在边/角估算
                float u;
                if (Mathf.Abs(px_) <= ix && py_ > 0f)
                    u = px_ + hw;
                else if (Mathf.Abs(px_) <= ix)
                    u = cw + ch + (hw - px_);
                else if (Mathf.Abs(py_) <= iy && px_ > 0f)
                    u = cw + (hh - py_);
                else if (Mathf.Abs(py_) <= iy)
                    u = 2f * cw + ch + (py_ + hh);
                else
                {
                    float ang = Mathf.Atan2(
                        Mathf.Abs(py_) - iy,
                        Mathf.Abs(px_) - ix);
                    float arc = ang * r;
                    if (px_ > 0f && py_ > 0f) u = cw - r + arc;
                    else if (px_ > 0f) u = cw + ch - r + arc;
                    else if (py_ < 0f)
                        u = 2f * cw + ch - r + arc;
                    else u = 2f * cw + 2f * ch - r + arc;
                }
                if ((int)(u / 7f) % 2 != 0) a = 0f;
                px[y * tw + x] = new Color(1f, 1f, 1f, a);
            }
            tex.SetPixels(px);
            tex.Apply();
            sp = Sprite.Create(tex, new Rect(0, 0, tw, th),
                new Vector2(0.5f, 0.5f), 200f);
            lanDashCache[key] = sp;
        }
        var go = new GameObject("LanDashed", typeof(RectTransform),
            typeof(Image));
        go.transform.SetParent(overlayLayer, false);
        Place(go, cx, cy, cw, ch);
        var img = go.GetComponent<Image>();
        img.sprite = sp;
        img.color = color;
        img.raycastTarget = false;
    }

    // 椭圆内圈：单张椭圆环图缓存（原 64 段线段对象）
    private readonly Dictionary<string, Sprite> lanEllipseCache =
        new Dictionary<string, Sprite>();
    private void LanEllipseRing(float cx, float cy, float rx, float ry,
        float thickness, Color color, int segments)
    {
        string key = "er" + Mathf.RoundToInt(rx) + "x"
            + Mathf.RoundToInt(ry) + "t"
            + Mathf.RoundToInt(thickness * 10f);
        Sprite sp;
        if (!lanEllipseCache.TryGetValue(key, out sp))
        {
            const int sc = 2;
            int tw = Mathf.Max(4,
                Mathf.RoundToInt(rx * 2f * sc));
            int th = Mathf.Max(4,
                Mathf.RoundToInt(ry * 2f * sc));
            var tex = new Texture2D(tw, th,
                TextureFormat.RGBA32, false);
            var px = new Color[tw * th];
            for (int y = 0; y < th; y++)
            for (int x = 0; x < tw; x++)
            {
                float nx = ((x + 0.5f) / sc - rx) / rx;
                float ny = (ry - (y + 0.5f) / sc) / ry;
                float d = Mathf.Sqrt(nx * nx + ny * ny);
                float dist = Mathf.Abs(d - 1f)
                    * Mathf.Min(rx, ry);
                float a = Mathf.Clamp01(thickness / 2f - dist
                    + 0.5f);
                if (a > 0f)
                    px[y * tw + x] = new Color(1f, 1f, 1f, a);
            }
            tex.SetPixels(px);
            tex.Apply();
            sp = Sprite.Create(tex, new Rect(0, 0, tw, th),
                new Vector2(0.5f, 0.5f), 200f);
            lanEllipseCache[key] = sp;
        }
        var go = new GameObject("LanEllipseRing",
            typeof(RectTransform), typeof(Image));
        go.transform.SetParent(overlayLayer, false);
        Place(go, cx, cy, rx * 2f, ry * 2f);
        var img = go.GetComponent<Image>();
        img.sprite = sp;
        img.color = color;
        img.raycastTarget = false;
    }

    // 虚线圆（空座位头像位）：单张图缓存，原 12 弧段拼
    private void LanDashedCircle(float cx, float cy, float r,
        float thickness, Color color)
    {
        string key = "dc" + Mathf.RoundToInt(r) + "t"
            + Mathf.RoundToInt(thickness * 10f);
        Sprite sp;
        if (!lanEllipseCache.TryGetValue(key, out sp))
        {
            const int sc = 4;
            int tw = Mathf.Max(4,
                Mathf.RoundToInt(r * 2f * sc));
            var tex = new Texture2D(tw, tw,
                TextureFormat.RGBA32, false);
            var px = new Color[tw * tw];
            for (int y = 0; y < tw; y++)
            for (int x = 0; x < tw; x++)
            {
                float dx = (x + 0.5f) / sc - r;
                float dy = r - (y + 0.5f) / sc;
                float dist = Mathf.Abs(
                    Mathf.Sqrt(dx * dx + dy * dy) - r);
                float a = Mathf.Clamp01(thickness / 2f - dist
                    + 0.5f);
                if (a <= 0f) continue;
                float deg = Mathf.Atan2(-dy, dx)
                    * Mathf.Rad2Deg;
                if (deg < 0f) deg += 360f;
                if ((int)(deg / 15f) % 2 != 0) a = 0f;
                px[y * tw + x] = new Color(1f, 1f, 1f, a);
            }
            tex.SetPixels(px);
            tex.Apply();
            sp = Sprite.Create(tex, new Rect(0, 0, tw, tw),
                new Vector2(0.5f, 0.5f), 200f);
            lanEllipseCache[key] = sp;
        }
        var go = new GameObject("LanDashedCircle",
            typeof(RectTransform), typeof(Image));
        go.transform.SetParent(overlayLayer, false);
        Place(go, cx, cy, r * 2f, r * 2f);
        var img = go.GetComponent<Image>();
        img.sprite = sp;
        img.color = color;
        img.raycastTarget = false;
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
        LanEllipseRing(cx, cy, 23f, 23f, 2f, GoldLight, 48);
    }

    private Image LanEllipse(float cx, float cy, float w, float h, Color color)
    {
        var go = new GameObject("LanEllipse", typeof(RectTransform),
            typeof(Image));
        go.transform.SetParent(overlayLayer, false);
        Place(go, cx, cy, w, h);
        var img = go.GetComponent<Image>();
        img.sprite = circleSprite;
        img.color = color;
        img.raycastTarget = false;
        return img;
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

    // 牌桌右下：快捷表情占最右下角，理牌/托管左移腾位
    // （Hayden 定）；观战切视角/名单再往左。返回占用宽度。
    private float LanExtraTableButtons(float rightEdge, float barCy,
        Transform parent)
    {
        // 表情/观战骨架常驻：清面板层前先摘回缓存层，
        // 不被 Clear 误杀（本段末尾按开关重新挂回显示）
        if (emoteCache != null
            && emoteCache.transform.parent == panelLayer)
            emoteCache.transform.SetParent(
                overlayCacheLayer, false);
        if (spectatorCache != null
            && spectatorCache.transform.parent == panelLayer)
            spectatorCache.transform.SetParent(
                overlayCacheLayer, false);
        Clear(panelLayer);
        if (netRole == "none" || lan == null)
        {
            HideEmotePanel();
            HideSpectatorPanel();
            return 0f;
        }
        float used = 0f;
        // 表情按钮（最右下角）
        float ew = 64f;
        Btn(parent, "表情", rightEdge - ew / 2f, barCy,
            ew, 36f, lanEmoteOpen, 14.5f, () =>
            {
                LanClick();
                lanEmoteOpen = !lanEmoteOpen;
                lanSpectatorOpen = false;
                RefreshTable();
            }, true, null, false, 0f, float.NaN, float.NaN,
            1f, false, true, true);
        used += ew + 8f;
        if (IsSpectatorView && RoomCfg.Spectate == "allow")
        {
            string label = "切视角";
            float w = MeasureText(label, 14.5f) + 30f;
            Btn(parent, label, rightEdge - used - w / 2f,
                barCy, w, 36f, false, 14.5f, () =>
                {
                    LanClick();
                    int next = (lan.SpectatorPerspective + 1) % 4;
                    lan.SpectatorPerspective = next;
                    lan.SetSpectatorView(next);
                }, true, null, false, 0f, float.NaN, float.NaN,
                1f, false, true, true);
            used += w + 8f;
        }
        if (lan.SpectatorCount > 0)
        {
            string label = "观战 " + lan.SpectatorCount;
            float w = MeasureText(label, 14.5f) + 30f;
            Btn(parent, label, rightEdge - used - w / 2f,
                barCy, w, 36f, lanSpectatorOpen, 14.5f, () =>
                {
                    LanClick();
                    lanSpectatorOpen = !lanSpectatorOpen;
                    lanEmoteOpen = false;
                    RefreshTable();
                }, true, null, false, 0f, float.NaN, float.NaN,
                1f, false, true, true);
            used += w + 8f;
        }
        else if (IsSpectatorView)
        {
            Label(parent, "观战中", 14.5f, GoldLight,
                rightEdge - used - 30f, barCy, 70, 20);
            used += 70f;
        }
        // 面板向上展开（右下角上方，不压操作组居中区）
        if (lanEmoteOpen)
            ShowEmotePanel(panelLayer, W - safeM - 166f,
                SafeH - 48f - 87f, () => RefreshTable());
        else HideEmotePanel();
        if (lanSpectatorOpen)
            ShowSpectatorPanel(panelLayer, W - safeM - 162f,
                SafeH - 48f - 70f
                    - LanSpectatorPanelRows(
                        lan.Spectators.Count) * 20f,
                () => RefreshTable());
        else HideSpectatorPanel();
        return used;
    }

    private string LanSpectatorNamesText()
    {
        if (lan == null || lan.Spectators.Count == 0) return "";
        var names = new List<string>();
        foreach (var sp in lan.Spectators)
        {
            if (names.Count >= 4) break;
            names.Add(sp.Nickname);
        }
        string tail = lan.Spectators.Count > names.Count
            ? " 等" + lan.Spectators.Count + "人" : "";
        return "（" + string.Join("、", names.ToArray()) + tail + "）";
    }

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
            if (seat == lan.HostSeat) LanCrown(acx, acy - 27f);
        }
        else
        {
            // 虚线圆 r22 + 大加号
            LanDashedCircle(acx, acy, 22f, 1.6f,
                WithA(Gold, 0.6f));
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
        bool canChangeSeat = kind == "empty"
            && lan.CanChangeSeat(seat);
        string sub = seat == lan.HostSeat && kind == "human" ? "房主"
            : kind == "ai" ? "AI 电脑"
            : canChangeSeat ? "点此换座"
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

        // 空座整卡点击换座（透明点击区；须在房主 +AI 按钮
        // 之前建，+AI 后建在上层，点按钮不误触换座）
        if (canChangeSeat)
        {
            int capturedSeat = seat;
            LanTextBtn(cx, cy, cardW, cardH,
                () => LanActivate("lan_change_seat", capturedSeat));
        }

        // 房主添加/移除 AI、踢人按钮（座位卡右下，NavyBtn）；
        // 客人只看状态。在线房主座位可不是 0 号，按钮对非自己座位。
        if (LanIsRoomHost() && !lan.InGame && seat != lan.MySeat)
        {
            float bcx = cx + cardW / 2f - 40f;
            float bcy = cy + cardH / 2f - 24f;
            int captured = seat;
            if (kind == "empty" && lan.Settings.AllowAi)
                NavyBtn(overlayLayer, "+ AI", bcx, bcy, 64f, 32f, true, 14,
                    () => LanActivate("lan_ai_add", captured));
            // 已添加的 AI 随时可移除：关掉「允许人机」只禁新加，
            // 不能把已有 AI 锁死在座位上（HostRemoveAi 本就不查）
            else if (kind == "ai")
                NavyBtn(overlayLayer, "移除", bcx, bcy, 64f, 32f, false, 13,
                    () => LanActivate("lan_ai_remove", captured));
            else if (kind == "human" && lan.OnlineMode)
                NavyBtn(overlayLayer, "踢出", bcx, bcy, 64f, 32f, false, 13,
                    () => LanActivate("lan_kick", captured));
        }
    }

    // 代码建 InputField（照 Godot LineEdit 覆盖层样式 _make_lan_inputs：
    // 底黑0.35、金边0.5宽1、半径10、左右边距12、奶白字、
    // 占位奶白0.45不斜体；入口页昵称胶囊/房间号框传主题边色、
    // 半径与左右内边距，标签区不与输入文字重叠）
    private InputField LanMakeInput(float cx, float cy, float w, float h,
        string placeholder, string text, int maxLength, float fontSize,
        bool interactable, Action<string> onChanged,
        float leftInset = 12f, float rightInset = 12f,
        float radius = 10f, Color? stroke = null, Color? bgColor = null)
    {
        var bg = Panel(overlayLayer, cx, cy, w, h,
            bgColor ?? new Color(0f, 0f, 0f, 0.35f), true, true, radius);
        LanStrokeRRect(cx, cy, w, h, radius, 1.2f,
            stroke.HasValue ? WithA(stroke.Value, 0.85f)
                : WithA(Gold, 0.5f));
        float textDx = (leftInset - rightInset) / 2f;
        float textW = Mathf.Max(20f, w - leftInset - rightInset);

        var textGo = new GameObject("LanInputText", typeof(RectTransform),
            typeof(Text));
        textGo.transform.SetParent(bg.transform, false);
        PlaceIn(textGo, textDx, 0, textW, h - 8f);
        var textComp = StyleText(textGo.GetComponent<Text>(), text ?? "",
            fontSize, Cream, TextAnchor.MiddleLeft, false);
        textComp.horizontalOverflow = HorizontalWrapMode.Overflow;
        // 输入框打字内容任意字：用全量字体防子集缺字
        textComp.font = font;

        var phGo = new GameObject("LanInputPlaceholder",
            typeof(RectTransform), typeof(Text));
        phGo.transform.SetParent(bg.transform, false);
        PlaceIn(phGo, textDx, 0, textW, h - 8f);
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
#if UNITY_WEBGL && !UNITY_EDITOR
        if (interactable && AotNative.HasHtmlInput())
        {
            string wid = "w" + (++webInputSeq);
            webInputs[wid] = input;
            webInputTitles[wid] = placeholder ?? "";
        }
#endif
        return input;
    }

    // 大厅按钮动作（照 main.gd _lan_activate）
    private void LanActivate(string id, int seat = -1)
    {
        LanCaptureInputs();
        lan.Nickname = (lanNickText ?? "").Trim();
        LanClick();
        if ((id == "lan_join" || id == "online_join") && !CompleteRoomEntry(lanCodeText))
        {
            ShowToast(string.IsNullOrEmpty(lanCodeText) ? "请输入 6 位房间号" : "房间号应为 6 位数字，邀请链接请点「粘贴邀请」");
            return;
        }
        switch (id)
        {
            case "lan_create":
                lan.CreateRoom();
                break;
            case "lan_open_settings":
                // 先查状态：已进房且不是可改设置的房主不开页，
                // 不动 lanDraft/Settings
                if (lan.State != "idle"
                    && !LanEditingRoomSettings())
                {
                    lan.ErrorText = "只有房主在开局前能改房间设置";
                    BuildLanLobby();
                    break;
                }
                lan.ErrorText = "";
                if (LanEditingRoomSettings())
                    lanDraft = lan.Settings.Clone();
                lanSettingsOpen = true;
                BuildLanLobby();
                break;
            case "lan_create_confirm":
            {
                // 先查状态再改任何 Settings/草稿：进房后身份
                // 已变（非房主/已开局）直接拒绝，不落草稿
                bool editingRoom = LanEditingRoomSettings();
                if (lan.State != "idle" && !editingRoom)
                {
                    lanSettingsOpen = false;
                    lan.ErrorText = "只有房主在开局前能改房间设置";
                    BuildLanLobby();
                    break;
                }
                // 自定义局数/分钟非法输入明确提示，不静默钳值
                bool customRounds = lanDraft.RuleMode == "rounds"
                    && lanDraft.Rounds != 3 && lanDraft.Rounds != 6
                    && lanDraft.Rounds != 9;
                bool customMinutes = lanDraft.RuleMode == "time"
                    && lanDraft.Minutes != 30
                    && lanDraft.Minutes != 60;
                if (customRounds || customMinutes)
                {
                    int customVal;
                    bool parsed = int.TryParse(
                        (lanCustomText ?? "").Trim(), out customVal);
                    int maxVal = customRounds ? 99 : 600;
                    if (!parsed || customVal < 1
                        || customVal > maxVal)
                    {
                        lan.ErrorText = customRounds
                            ? "自定义局数填 1-99 的数字"
                            : "自定义分钟填 1-600 的数字";
                        BuildLanLobby();
                        break;
                    }
                    if (customRounds) lanDraft.Rounds = customVal;
                    else lanDraft.Minutes = customVal;
                }
                lan.ErrorText = "";
                lanDraft.Sanitize();
                if (editingRoom)
                {
                    // 在线发服务器同步全房；局域网房主本地改并
                    // 大厅广播（客人 lobby 消息套用新设置）
                    if (lan.OnlineMode)
                        lan.OnlineUpdateSettings(lanDraft);
                    else
                        lan.HostUpdateSettings(lanDraft);
                    lanSettingsOpen = false;
                    BuildLanLobby();
                    break;
                }
                bool created = lanOnlineMode
                    ? lan.CreateOnlineRoom(lanDraft, lanRoomPwdText ?? "")
                    : lan.CreateRoom(lanDraft);
                if (created) { lanSettingsOpen = false; BuildLanLobby(); }
                else BuildLanLobby();
                break;
            }
            case "lan_join":
                lan.JoinNearbyByCode(lanCodeText ?? "");
                break;
            case "online_join":
            {
                string code = (lanCodeText ?? "").Trim();
                bool locked = false;
                foreach (var r in lan.OnlineRooms)
                    if (r.Code == code) locked = r.Locked;
                if (locked)
                {
                    lanPwdPromptCode = code;
                    lanPwdText = "";
                    BuildLanLobby();
                }
                else lan.JoinOnlineRoom(code);
                break;
            }
            case "lan_ready":
                lan.ToggleReady();
                break;
            case "lan_start":
                // 在线等服务器 dealing 快照关大厅，不先清浮层
                if (lan.CanStart() && !lan.OnlineMode)
                {
                    overlay = "";
                    HideRoomPage();
                    Clear(overlayLayer);
                    lanNickInput = null;
                            }
                bool started = lan.HostStartGame();
                // 在线开局成功等 dealing 快照关大厅，不整页
                // 重建（原重建处理 40.7ms）；失败才重建显错误
                if (!started && lan.OnlineMode
                    && overlay == "lan")
                    BuildLanLobby();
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
            case "lan_ai_add":
                lan.HostAddAi(seat);
                break;
            case "lan_ai_remove":
                lan.HostRemoveAi(seat);
                break;
            case "lan_kick":
                lan.OnlineKick(seat);
                break;
            case "lan_change_seat":
                lan.ChangeSeat(seat);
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

    private bool LanAnyInputFocused()
    {
        return (lanNickInput != null && lanNickInput.isFocused)
            || (lanCodeInput != null && lanCodeInput.isFocused)
            || (lanPwdInput != null && lanPwdInput.isFocused)
            || (lanRoomPwdInput != null
                && lanRoomPwdInput.isFocused)
            || (lanCustomInput != null && lanCustomInput.isFocused);
    }

    public void NetLobbyChanged()
    {
        // 自动回座失败：在线入口预填原房间号，手动重进
        if (lan != null
            && lan.ResumeFailedSeq != lanResumeFailedSeenSeq)
        {
            lanResumeFailedSeenSeq = lan.ResumeFailedSeq;
            if (lan.ResumeFailedCode != "")
            {
                lanOnlineMode = true;
                lanCodeText = lan.ResumeFailedCode;
                lanInviteCode = lan.ResumeFailedCode;
            }
        }
        if (overlay != "lan") return;
        // 手动输已锁房号密码不对：弹密码框重试（不只靠列表
        // locked 标记，手动输号同样覆盖）
        if (lan != null && lan.BadPasswordSeq != lanBadPwdSeenSeq)
        {
            lanBadPwdSeenSeq = lan.BadPasswordSeq;
            if (lan.BadPasswordCode != "")
            {
                lanOnlineMode = true;
                lanCodeText = lan.BadPasswordCode;
                lanPwdPromptCode = lan.BadPasswordCode;
                lanPwdText = "";
                BuildLanLobby();
                return;
            }
        }
        // 入口页（附近房间/在线/设置）刷新重建时，用户正输
        // 昵称/房间号/密码/自定义数字就暂缓重建（重建会
        // 丢输入焦点与光标），失焦后 LanUpdate 补建；数据
        // 本身已更新，不影响加入
        if (lan != null && lan.State == "idle"
            && LanAnyInputFocused())
        {
            lanLobbyRebuildPending = true;
            return;
        }
        BuildLanLobby();
    }

    // 房主开局（照 main.gd _net_host_start）：真人座位用昵称/头像，
    // 手动添加的 AI 沿用大厅名字/头像，无则随机（兼容旧流程）。
    public void NetHostStart(string m, Dictionary<int, string> humanNames,
        Dictionary<int, string> humanAvatars, bool selftest,
        Dictionary<int, string> aiNames, Dictionary<int, string> aiAvatars)
    {
        netSelftestFast = selftest;
        LanClearVoiceQueue();
        pendingGuestSnapshot = null;
        lanGuestDealWait = false;
        netRole = "host";
        netHumanSeats.Clear();
        if (humanNames != null)
            foreach (var seat in humanNames.Keys) netHumanSeats.Add(seat);
        netHumanSeats.Sort();
        netTrusteeSeats.Clear();
        netManualTrusteeSeats.Clear();
        netDisconnectedSeats.Clear();
        netMySeat = 0;
        LanResetMatchRules();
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
                // AI 名字/头像/音色同性别成套：性别以已给头像
                // 为准，其次已给名字所属池，都没有随机定性别
                string givenName = aiNames != null
                    && aiNames.TryGetValue(seat, out name)
                    && name != "" ? name : null;
                string givenAvatar = aiAvatars != null
                    && aiAvatars.TryGetValue(seat, out avatar)
                    && avatar != "" ? avatar : null;
                bool female;
                if (givenAvatar != null)
                    female = givenAvatar.StartsWith("AvatarFemale");
                else if (givenName != null)
                    female = System.Array.IndexOf(
                        NamePoolFemale, givenName) >= 0
                        || System.Array.IndexOf(
                            NamePoolFemale2, givenName) >= 0;
                else
                    female = rng.Next(0, 2) == 0;
                if (givenName != null)
                {
                    names[seat] = givenName;
                }
                else
                {
                    string[] pool = female
                        ? (rng.Next(0, 2) == 0
                            ? NamePoolFemale : NamePoolFemale2)
                        : NamePoolMale2;
                    var choices = new List<string>();
                    foreach (var n in pool)
                        if (n != names[seat]) choices.Add(n);
                    names[seat] = choices.Count > 0
                        ? choices[rng.Next(0, choices.Count)] : pool[0];
                }
                if (givenAvatar != null)
                {
                    avatarKeys[seat] = LanAvatarKeyFromNet(givenAvatar);
                    malePool.Remove(avatarKeys[seat]);
                    femalePool.Remove(avatarKeys[seat]);
                }
                else
                {
                    avatarKeys[seat] = female
                        ? LanPop(femalePool, "female1")
                        : LanPop(malePool, "male1");
                }
            }
        }
        LanSyncSound();
        ApplyVoiceSpeakersFromAvatars();
        overlay = "";
        HideRoomPage();
        HideSettlementSkeleton();
        Clear(overlayLayer);
        lanNickInput = null;
        ShowTable();
        pendingDealStart = true; // 下一帧 StartRound 广播快照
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
    public string NetRemotePlay(int seat, List<int> cardIds,
        string intentType = "")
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
        // 意图牌型：客人跟钢板带 intentType=trioSeq 时按钢板
        // 判定；不带/非法意图按默认（连对）兼容旧客户端
        string intent = intentType == "trioSeq"
            || intentType == "pairSeq" ? intentType : "";
        var info = GuandanEngine.ClassifyWithIntent(
            cards, roundLevel, intent);
        if (info == null || !info.Valid) return "这不是合法牌型";
        if (lastPlaySeat >= 0 && lastPlaySeat != seat
            && !GuandanEngine.CanBeatWithIntent(cards,
                lastPlayInfo, roundLevel, intent))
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
            if (!netManualTrusteeSeats.Contains(seat))
                netManualTrusteeSeats.Add(seat);
            broadcast = names[seat] + "开启托管";
            if ((phase == "my" || phase == "ai") && currentSeat == seat)
            {
                phase = "ai";
                ScheduleAi(seat);
            }
        }
        else
        {
            netManualTrusteeSeats.Remove(seat);
            if (!netDisconnectedSeats.Contains(seat))
                netTrusteeSeats.Remove(seat);
            broadcast = names[seat] + "取消托管";
            if ((phase == "my" || phase == "ai") && currentSeat == seat)
            {
                aiThinkingSeat = -1;
                aiHasPending = false; aiDecideSeq++;
                countdown = EffectiveTurnSeconds;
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
        if (!netDisconnectedSeats.Contains(seat))
            netDisconnectedSeats.Add(seat);
        broadcast = names[seat] + "断线，AI托管中";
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
        netDisconnectedSeats.Remove(seat);
        if (!netManualTrusteeSeats.Contains(seat))
            netTrusteeSeats.Remove(seat);
        broadcast = names[seat] + "回来了";
        if ((phase == "my" || phase == "ai") && currentSeat == seat)
        {
            aiThinkingSeat = -1;
            aiHasPending = false; aiDecideSeq++;
            countdown = EffectiveTurnSeconds;
            lanTurnSeq++;
        }
        if (state == "table") RefreshTable();
        LanNetBroadcast();
    }

    // 快捷表情到达：座位走头像气泡（复用 bubble），观战/大厅走提示行。
    // 声音各端本地播（发送者也经广播回显，只响一次）：emoji
    // 0..5 只配合成音效（音量跟音效设置），短语 6..11 配人物
    // 语音 emote6..emote11（发送座位的说话人，音量跟语音设置；
    // 观战发送无座位，用说话人 1）。旧端不带 id 按 text 反查。
    public void NetEmote(int seat, string name, string text,
        bool spectator, int emoteId)
    {
        if (emoteId < 0 || emoteId >= GuandanLan.EmoteTexts.Length)
            emoteId = GuandanLan.EmoteIdOf(text);
        if (emoteId >= 0) text = GuandanLan.EmoteTexts[emoteId];
        if (string.IsNullOrEmpty(text)) return;
        LanSyncSound();
        RunLog(LOG_EMOTE, "seat=" + seat + " id=" + emoteId
            + (spectator ? " 观战" : ""));
        if (lanSound != null && emoteId >= 0)
        {
            if (emoteId < 6) lanSound.EmoteSfx(emoteId);
            else if (!spectator && seat >= 0 && seat < 4)
            {
                int local = netRole == "host"
                    ? seat : (seat - netMySeat + 4) % 4;
                lanSound.Speak(local, "emote" + emoteId);
            }
            else lanSound.SpeakSpeaker(1, "emote" + emoteId);
        }
        if (!spectator && seat >= 0 && seat < 4 && lan != null)
        {
            if (state == "table" && lan.InGame && overlay != "lan")
            {
                int local = netRole == "host"
                    ? seat : (seat - netMySeat + 4) % 4;
                if (local >= 0 && local < 4) SetBubble(local, text);
                return;
            }
            // 大厅（或对局中打开大厅）：座位卡旁气泡，不压名字
            lanLobbyBubbleText[seat] = text;
            lanLobbyBubbleUntil[seat] = time + 2.5f;
            if (overlay == "lan") BuildLanLobby();
            return;
        }
        lanEmoteToast = (spectator ? "观战 " : "")
            + (string.IsNullOrEmpty(name) ? "玩家" : name) + "：";
        lanEmoteToastText = text;
        lanEmoteToastUntil = time + 2.5f;
        if (overlay == "lan") BuildLanLobby();
        else if (!(text.Length <= 2 && EmojiTex(text) != null))
            ShowToast(lanEmoteToast + text);
        else ShowToast(lanEmoteToast + "发了个表情");
    }


    // 大厅座位气泡：白底金边胶囊贴座位卡外侧，表情图/短语文字
    private void LanDrawLobbyBubbles(float px, float py, float pw,
        float cx, float cy, float cardW, float cardH)
    {
        for (int seat = 0; seat < 4; seat++)
        {
            lanLobbyBubbleObjs[seat].Clear();
            string text = lanLobbyBubbleText[seat];
            if (string.IsNullOrEmpty(text)
                || time > lanLobbyBubbleUntil[seat]) continue;
            bool isEmoji = text.Length <= 2 && EmojiTex(text) != null;
            float w = isEmoji ? 46f : MeasureText(text, 13.5f) + 26f;
            float bh = isEmoji ? 42f : 29f;
            float bx, byy;
            if (seat == 2) { bx = cx + cardW / 2f + 14f + w / 2f;
                byy = py + 112f + cardH / 2f; }
            else if (seat == 0) { bx = cx + cardW / 2f + 14f + w / 2f;
                byy = py + 250f + cardH / 2f; }
            else if (seat == 3) { bx = px + 22f + cardW / 2f;
                byy = cy - cardH / 2f - 14f - bh / 2f; }
            else { bx = px + pw - 22f - cardW / 2f;
                byy = cy - cardH / 2f - 14f - bh / 2f; }
            var objs = lanLobbyBubbleObjs[seat];
            objs.Add(Panel(overlayLayer, bx, byy, w, bh, Gold,
                true, false, bh / 2f).gameObject);
            objs.Add(Panel(overlayLayer, bx, byy, w - 3.2f, bh - 3.2f,
                Color.white, true, false, (bh - 3.2f) / 2f).gameObject);
            if (isEmoji)
                objs.Add(TexImage(overlayLayer, EmojiTex(text),
                    bx, byy, 32f, 32f).gameObject);
            else
                objs.Add(Label(overlayLayer, text, 13.5f,
                    new Color(0.12f, 0.14f, 0.20f),
                    bx, byy, w - 8f, 24).gameObject);
        }
    }

    // 观战表情提示胶囊（大厅左下、表情按钮上方，不压座位卡）
    private void LanDrawEmoteToast(float leftX, float cy)
    {
        lanEmoteToastObjs.Clear();
        string head = lanEmoteToast;
        string text = lanEmoteToastText;
        bool isEmoji = text.Length <= 2 && EmojiTex(text) != null;
        float headW = MeasureText(head, 13.5f);
        float tailW = isEmoji ? 30f : MeasureText(text, 13.5f);
        float w = headW + tailW + 30f;
        float bx = leftX - 50f + w / 2f;
        lanEmoteToastObjs.Add(Panel(overlayLayer, bx, cy, w, 34f,
            Gold, true, false, 17f).gameObject);
        lanEmoteToastObjs.Add(Panel(overlayLayer, bx, cy, w - 3.2f,
            30.8f, new Color(0.04f, 0.10f, 0.22f, 0.97f),
            true, false, 15.4f).gameObject);
        lanEmoteToastObjs.Add(Label(overlayLayer, head, 13.5f,
            GoldLight, bx - w / 2f + 15f + headW / 2f, cy,
            headW + 4f, 20).gameObject);
        if (isEmoji)
            lanEmoteToastObjs.Add(TexImage(overlayLayer,
                EmojiTex(text), bx - w / 2f + 15f + headW + 15f, cy,
                26f, 26f).gameObject);
        else
            lanEmoteToastObjs.Add(Label(overlayLayer, text, 13.5f,
                Cream, bx - w / 2f + 15f + headW + tailW / 2f, cy,
                tailW + 4f, 20).gameObject);
    }

    // 表情面板（大厅 overlay / 牌桌 bubble 层共用，深蓝金边同风格）
    private void LanEmotePanel(Transform layer, float cx, float cy,
        System.Action onSent)
    {
        float pw = 308f, ph = 158f;
        // 背景挡点击：面板空隙不点穿到手牌/按钮
        Panel(layer, cx, cy, pw, ph, Gold, true, true, 16f);
        Panel(layer, cx, cy, pw - 2.8f, ph - 2.8f,
            new Color(0.04f, 0.10f, 0.22f, 0.97f), true, false, 14.6f);
        Label(layer, "快捷表情", 14, GoldLight, cx - pw / 2f + 52f,
            cy - ph / 2f + 18f, 90, 18, TextAnchor.MiddleLeft);
        var texts = GuandanLan.EmoteTexts;
        for (int i = 0; i < texts.Length; i++)
        {
            int col = i % 6, row = i / 6;
            float bx = cx - pw / 2f + 30f + col * 50f;
            float byy = cy - ph / 2f + 52f + row * 52f;
            string captured = texts[i];
            if (row == 0)
            {
                // 表情行：彩色 PNG + 透明命中钮。图进独立子画布
                // 持有层，按压只缩本图不标脏根画布；EmojiLabel
                // 用 Place 绝对坐标，传屏中心使子件落在持有层
                // 中心（anchoredPosition 归零）。
                var holder = new GameObject("EmoteVisual",
                    typeof(RectTransform), typeof(Canvas));
                holder.transform.SetParent(layer, false);
                Place(holder, bx, byy, 48f, 48f);
                EmojiLabel(holder.transform, captured,
                    W / 2f, H / 2f, 34f);
                HitButton(layer, bx, byy, 48f, 48f, () =>
                {
                    LanClick();
                    if (lan != null && lan.SendEmote(captured))
                    {
                        lanEmoteOpen = false;
                        var cb = onSent ?? emoteOnSent;
                        if (cb != null) cb();
                    }
                    else ShowToast("发太快了，稍等一下");
                }, holder.transform, 0.94f);
            }
            else
            {
                NavyBtn(layer, captured, bx, byy, 48f, 38f, false, 12,
                    () =>
                    {
                        LanClick();
                        if (lan != null && lan.SendEmote(captured))
                        {
                            lanEmoteOpen = false;
                            var cb = onSent ?? emoteOnSent;
                            if (cb != null) cb();
                        }
                        else ShowToast("发太快了，稍等一下");
                    }, true, null, true);
            }
        }
    }

    // 观战面板行数（钳制）：最多显示 6 人，超出加一行
    // 「还有 N 人」；调用方定位 cy 必须用同一行数
    private static int LanSpectatorPanelRows(int count)
    {
        if (count <= 0) return 1;
        return Mathf.Min(count, 6) + (count > 6 ? 1 : 0);
    }

    // 观战名单面板：昵称+视角，房主可移除
    private void LanSpectatorPanel(Transform layer, float cx, float cy,
        System.Action onChanged)
    {
        var list = lan != null ? lan.Spectators
            : new List<NetSpectatorInfo>();
        float pw = 300f;
        int shown = Mathf.Min(list.Count, 6);
        float ph = 64f + LanSpectatorPanelRows(list.Count) * 40f;
        Panel(layer, cx, cy, pw, ph, Gold, true, true, 16f);
        Panel(layer, cx, cy, pw - 2.8f, ph - 2.8f,
            new Color(0.04f, 0.10f, 0.22f, 0.97f), true, false, 14.6f);
        Label(layer, "观战 " + list.Count + " 人", 15, GoldLight,
            cx - pw / 2f + 58f, cy - ph / 2f + 20f, 110, 20,
            TextAnchor.MiddleLeft);
        if (list.Count == 0)
            Label(layer, "暂无观战者", 13, WithA(Cream, 0.8f),
                cx, cy + 12f, 200, 18);
        for (int i = 0; i < shown; i++)
        {
            var sp = list[i];
            float ry = cy - ph / 2f + 56f + i * 40f;
            Label(layer, TruncateToWidth(sp.Nickname, 14f, 116f),
                14, Cream,
                cx - pw / 2f + 66f, ry, 120, 18,
                TextAnchor.MiddleLeft)
                .horizontalOverflow = HorizontalWrapMode.Overflow;
            Label(layer, "看座位 " + (sp.View + 1), 12,
                WithA(Cream, 0.75f), cx + 28f, ry, 80, 16);
            if (LanIsRoomHost())
            {
                int captured = sp.Id;
                NavyBtn(layer, "移除", cx + pw / 2f - 42f, ry,
                    64f, 30f, false, 12, () =>
                    {
                        LanClick();
                        lan.KickSpectator(captured);
                        var cb = onChanged ?? spectatorOnChanged;
                        if (cb != null) cb();
                    }, true, null, true);
            }
        }
        if (list.Count > shown)
            Label(layer, "还有 " + (list.Count - shown) + " 人",
                13, WithA(Cream, 0.75f), cx,
                cy - ph / 2f + 56f + shown * 40f, 200, 18);
    }

    public void NetRoomEnded(string text)
    {
        bool kicked = lan != null && lan.LastKicked;
        if (lan != null) lan.LastKicked = false;
        LanResetNet();
        GoHome();
        broadcast = text;
        if (!string.IsNullOrEmpty(text)) ShowToast(text);
        if (kicked) OnlineOpenLobby(); // 被踢回在线入口页
    }

    // ------------------------------------------------------------ 返回房间
    // 局内「返回」按钮（联机时占原「首页」位）：所有人先统一弹确认窗，
    // 点「确定」后房主结束本局、全员回房间大厅等待（房间不解散，
    // 可重新准备/开始）；客人/观战只打开大厅查看，对局继续，
    // 关闭大厅回牌桌，也可在大厅里离开房间。
    private void LanReturnToRoomButton()
    {
        if (netRole == "none" || lan == null || !lan.InGame) return;
        LanClick();
        // 重连中点返回：立即停重试离开回首页，不弹确认窗
        // 不进大厅（房间可能已没了，确认/大厅路径会卡住）
        if (lan.IsReconnecting)
        {
            lan.LeaveRoom(); // NetRoomEnded 回首页
            return;
        }
        overlay = "lanReturn";
        LanBuildReturnConfirm();
        RefreshAction();
        RefreshClock();
    }

    // 返回房间确认（防误触；房主/客人/观战统一）
    // 面板直接复用双风格 InfoPanelAt（与设置按钮风格同一套参数：
    // 国风金渐变边/玉绿芯/内细金线/四角环，电竞霓虹切角边/
    // 深色芯/accent/发光），按钮走 Btn()，不另自创参数。
    private void LanBuildReturnConfirm()
    {
        HideRoomPage();
        HideSettlementSkeleton();
        Clear(overlayLayer);
        EnsureReturnConfirmSkeleton();
        confirmCache.transform.SetAsLastSibling();
        SetSkeletonVisible(confirmCache, confirmGroup,
            confirmRay, confirmDim, true);
        confirmShown = true;
        overlayDim = confirmDim;
    }

    private void LanCancelReturnToRoom()
    {
        LanClick();
        overlay = "";
        HideReturnConfirm();
        Clear(overlayLayer);
        if (state == "table") { RefreshAction(); RefreshClock(); }
        LanAfterCloseOverlay();
    }

    private void LanConfirmReturnToRoom()
    {
        if (netRole == "none" || lan == null || !lan.InGame)
        {
            // 确认窗开着时对局已结束/已离开：只关窗，不卡在确认窗
            overlay = "";
            HideReturnConfirm();
            Clear(overlayLayer);
            if (state == "table") { RefreshAction(); RefreshClock(); }
            LanAfterCloseOverlay();
            return;
        }
        LanClick();
        if (lan.IsReconnecting)
        {
            // 确认窗开着时断线重连：确定即离开停重试回首页
            overlay = "";
            HideReturnConfirm();
            Clear(overlayLayer);
            lan.LeaveRoom();
            return;
        }
        if (lan.OnlineMode && LanIsRoomHost())
        {
            // 发 returnToRoom，服务器广播后 NetReturnToRoom 回大厅
            lan.HostReturnToRoom();
            overlay = "";
            HideReturnConfirm();
            Clear(overlayLayer);
            if (state == "table") { RefreshAction(); RefreshClock(); }
        }
        else if (netRole == "host")
        {
            if (lan.HostReturnToRoom())
                LanEnterRoomLobby("已返回房间，本局结束");
        }
        else
        {
            lanLobbyPinnedInGame = true;
            HideReturnConfirm();
            overlay = "lan";
            BuildLanLobby();
            RefreshAction();
            RefreshClock();
            ShowToast(IsSpectatorView
                ? "已返回房间查看，观战继续"
                : "已返回房间查看，对局继续");
        }
    }

    // 确认窗直达退出房间：热更新重启自动回座进对局后
    // 也能一键离开，不必先回大厅再找离开钮、不卡对局。
    // 在线房主/客人/观战统一 LeaveRoom（服务器 explicit
    // leave 释放座位、清回座记录），本地立即回首页，
    // 不等服务器回包；局域网房主解散房间。
    private void LanExitRoomFromConfirm()
    {
        overlay = "";
        HideReturnConfirm();
        Clear(overlayLayer);
        lanLobbyPinnedInGame = false;
        if (netRole == "none" || lan == null)
        {
            if (state == "table")
            { RefreshAction(); RefreshClock(); }
            return;
        }
        LanClick();
        bool lanHost = lan.IsHost();
        lan.LeaveRoom(); // 客人/在线: NetRoomEnded 回首页
        if (lanHost)
        {
            LanResetNet();
            GoHome();
        }
    }

    // 房主已结束本局：客人/观战收到 returnToRoom 后同样回大厅
    public void NetReturnToRoom(string text)
    {
        LanEnterRoomLobby(text);
    }

    private void LanEnterRoomLobby(string text)
    {
        lanLobbyPinnedInGame = false;
        gameToken++; // 作废旧对局 AI 待出牌/计时
        trustee = false;
        phase = "idle";
        aiThinkingSeat = -1;
        aiHasPending = false; aiDecideSeq++;
        aiPendingCards = null;
        noBeat = false;
        selectedIds.Clear();
        pendingGuestSnapshot = null;
        lanGuestDealWait = false;
        settlementInfo = null;
        lanSettlementShown = false;
        lanSettlementPending = false;
        lastNetEvent = null;
        recentNetVoices.Clear();
        LanClearVoiceQueue();
        netTrusteeSeats.Clear();
        netManualTrusteeSeats.Clear();
        netDisconnectedSeats.Clear();
        guestAlarmSeats.Clear();
        lanAlarmSeats.Clear();
        fxT = -1f;
        fxRoot = null;
        fxParts.Clear();
        ClearFxLayerKeepSparks();
        HideDealPool(); // 客人路径保发牌池：只隐藏不销毁，下一局复用
        dealFan.Clear();
        // netRole 保留（房主/客人身份不变），回首页底图 + 房间大厅
        BuildHome();
        overlay = "lan";
        BuildLanLobby();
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
                { "comboType", lanTableComboType[s] ?? "" },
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
            { "manualTrusteeSeats",
                LanIntObjList(netManualTrusteeSeats) },
            { "disconnectedSeats",
                LanIntObjList(netDisconnectedSeats) },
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
            { "countdown", EffectiveTurnSeconds <= 0f ? 0
                : Mathf.CeilToInt(Mathf.Max(0f, countdown)) },
            { "message", broadcast }, { "tributeNote", tributeNote },
            { "bubble", bubbleDict },
            { "matchOver", matchOver },
            { "voices", new List<object>(recentNetVoices.ConvertAll(
                v => (object)v)) },
            { "dealSeq", dealSeqCounter },
            { "hostSeat", 0 }, // 局域网房主恒 0 号座，防客人残留在线 hostSeat
            { "settings", RoomCfg.ToDict() },
            { "roundsPlayed", lanRoundsPlayed },
            { "spectators", lan != null ? lan.SpectatorCount : 0 },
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
            snap["lastPlayType"] =
                lanTableComboType[lastPlaySeat] ?? "";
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
            if (lan.IsHost() && !lan.OnlineMode)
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
            if (lan != null && lan.OnlineMode && LanIsRoomHost())
                lan.OnlineRestartRound();
            else
            {
                broadcast = "只有房主可以重开本局";
                if (state == "table") RefreshStatic();
            }
            return true;
        }
        return false;
    }

    private bool LanInterceptNextRound()
    {
        if (netRole == "guest")
        {
            // 新局已开始但结算弹窗还挂着：点下一局直接关弹窗
            if (phase != "settlement" && phase != "settling")
            {
                lanSettlementShown = false;
                lanSettlementPending = false;
                HideSettlementSkeleton();
                Clear(overlayLayer);
                if (state == "table") RefreshTable();
                return true;
            }
            if (lan != null && lan.OnlineMode && LanIsRoomHost())
            {
                lan.OnlineNextRound();
                broadcast = "正在开始下一局…";
                if (state == "table") RefreshStatic();
            }
            else
            {
                broadcast = mode == "quick"
                    ? "等待房主结束房间" : "等待房主开始下一局";
                if (state == "table") RefreshStatic();
            }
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
        // 新一局开始：本局收牌记录清零（上一局完整收牌顺序
        // lanLastCollect 已在结算时存好，发牌时已用过，不动）
        lanCollectPile.Clear();
        lanCollectIds.Clear();
        if (!LanSelftestFastActive()) netSelftestFast = false;
        dealSeqCounter++;
        settlementInfo = null;
        lanSettlementShown = false;
        lanSettlementPending = false;
        lanAlarmSeats.Clear();
        lanGreetPending = true;
        LanClearVoiceQueue(); // 上一局排队语音不带到新局
        for (int seat = 0; seat < 4; seat++)
            lanTableComboType[seat] = null;
        LanNetBroadcast();
    }

    // 客人发牌播完：不本地开打，等房主 playing 快照
    private bool LanGuestFinishDeal()
    {
        if (netRole != "guest") return false;
        for (int seat = 0; seat < 4; seat++)
            counts[seat] = seat < hands.Count ? hands[seat].Count : 0;
        HideDealPool(); // 客人路径保发牌池：只隐藏不销毁，下一局复用
        dealFan.Clear();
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
        phase = currentSeat == 0 && !trustee && !IsSpectatorView ? "my" : "ai";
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
            // 开局招呼（照 main.gd _begin_playing，只在首回合；
            // 只播语音、不出气泡）
            lanGreetPending = false;
            string[] greets = { "greet1", "greet2", "greet3", "greet4" };
            if (rng.NextDouble() < 0.85)
                LanSpeak(seat, greets[rng.Next(0, 4)]);
            if (rng.NextDouble() < 0.5)
            {
                var others = new List<int>();
                for (int s = 0; s < 4; s++) if (s != seat) others.Add(s);
                LanSpeak(others[rng.Next(0, others.Count)],
                    greets[rng.Next(0, 4)]);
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
        // 歧义牌型意图：6 张既可连对又可钢板时，跟上家钢板
        // 按钢板意图发送并本地按钢板校验；领出/跟连对默认
        // 连对不带字段、不弹选择。Engine 约定入口：
        // ClassifyWithIntent(cards, level, intentType) 与
        // CanBeatWithIntent(cards, prev, level, intentType)。
        string intent = "";
        if (cards != null && cards.Count == 6
            && lastPlaySeat >= 0 && lastPlaySeat != 0
            && lastPlayInfo != null
            && lastPlayInfo.Type == "trioSeq")
        {
            var asTrio = GuandanEngine.ClassifyWithIntent(
                cards, roundLevel, "trioSeq");
            if (asTrio != null && asTrio.Valid)
            {
                intent = "trioSeq";
                if (!GuandanEngine.CanBeatWithIntent(cards,
                        lastPlayInfo, roundLevel, intent))
                {
                    SndError();
                    broadcast = "管不住 " + names[lastPlaySeat]
                        + " 的钢板，换大一点的牌或点「不出」";
                    RefreshStatic();
                    return true; // 已拦截，不发意图
                }
            }
        }
        LanClick();
        var ids = new List<int>();
        foreach (var c in cards)
            if (c.Id.HasValue) ids.Add(c.Id.Value);
        lan.GuestSendPlay(ids, intent);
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
        string bubble, string comboType = "")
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
            { "comboType", comboType ?? "" },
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
    // DoPlay/客人事件处理另行 ShowFx）。客人事件 guestOnly=true：
    // 照 Godot 客人侧只播出牌声 + 炸弹声，同花顺/顺子/钢板/连对
    // 的牌型音效客人侧不播（只出特效大字）。
    private void LanPlayComboSound(ComboInfo info, int count,
        bool guestOnly = false)
    {
        LanSyncSound();
        if (lanSound == null) return;
        lanSound.PlayCards();
        if (guestOnly)
        {
            // Bomb() 内部已带一次震动，这里不要再补 Haptic，
            // 否则客人炸弹震两下
            if (info.Type == "bomb" || info.Type == "jokerBomb")
                lanSound.Bomb(count, info.Type == "jokerBomb");
            else if (info.Type == "trioSeq") lanSound.Steel();
            return;
        }
        switch (info.Type)
        {
            case "bomb":
            case "jokerBomb":
                lanSound.Bomb(count, info.Type == "jokerBomb");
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
        // 跟钢板出歧义 6 张：DoPlay 默认判连对，这里按钢板
        // 意图重判，语音/气泡/桌面牌型/事件都按钢板走
        if (cards.Count == 6 && lastPlaySeat >= 0
            && lastPlaySeat != seat && lastPlayInfo != null
            && lastPlayInfo.Type == "trioSeq"
            && info.Type == "pairSeq")
        {
            var asTrio = GuandanEngine.ClassifyWithIntent(
                cards, roundLevel, "trioSeq");
            if (asTrio != null && asTrio.Valid) info = asTrio;
        }
        if (seat >= 0 && seat < 4)
            lanTableComboType[seat] = info.Type;
        // 不洗牌收牌记录：打出的牌按出牌顺序进收牌堆（组内
        // 顺序即打出顺序）。只本地权威路径走到这里（单机/局
        // 域网房主 DoPlay，含远程真人 NetRemotePlay 转 DoPlay
        // 与 AI 代打）；按 id 去重防重复记录。
        foreach (var c in cards)
            if (c.Id.HasValue && lanCollectIds.Add(c.Id.Value))
                lanCollectPile.Add(c);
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
            // 接风台词池：接风/接住了/交给我吧（jf1/jf2），
            // 气泡仍标「接风」认场景
            string[] jfLines = { "jiefeng", "jf1", "jf2" };
            LanSpeak(seat, jfLines[rng.Next(0, 3)]);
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
        // 对手低张警告：某家首次打到剩 1~3 张（sheng 播报后），
        // 对方一家 70% 提醒队友「他没几张了/盯紧他」（opp1/
        // opp2，只语音不气泡）；说话人优先上家对手（提醒下家
        // 对手盯人），已出完则换另一对手，都出完不说。每家每局
        // 只在跨入低张时触发一次，不重复念。
        if (remaining >= 1 && remaining <= 3 && before > 3
            && rng.NextDouble() < 0.7)
        {
            int warn = (seat + 1) % 4;
            if (finished.Contains(warn)) warn = (seat + 3) % 4;
            if (!finished.Contains(warn))
                LanSpeak(warn, rng.Next(0, 2) == 0
                    ? "opp1" : "opp2");
        }
        // 剩 10 张警报（跨过 10 张时响一次）
        if (before > 10 && remaining <= 10 && remaining > 0
            && !lanAlarmSeats.Contains(seat))
        {
            lanAlarmSeats.Add(seat);
            LanSyncSound();
            if (lanSound != null) lanSound.Alarm();
        }
        LanRecordEvent("play", seat, cards, bubble, info.Type);
    }

    // DoPass 钩子：照 main.gd _do_pass 的不出台词池（同座位不连说同一句）
    private void LanOnPass(int seat, bool cannot)
    {
        LanSyncSound();
        if (lanSound != null) lanSound.PassSound();
        // cannot 由 DoPass 算好传入（V1.8 去重复 HintList）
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
    private void LanOnSettle(int up, int matchWinner)
    {
        if (finished.Count != 4) return;
        // 不洗牌收牌堆收尾：已打出顺序 + 各家剩余手牌（座位
        // 0..3 顺序、手牌当前顺序）凑满 108 张存为上一局收
        // 牌顺序，下一局只切不洗。凑不齐（中途重开等）不存，
        // 下一局走模拟收牌堆。
        {
            var pile = new List<Card>(lanCollectPile);
            var seen = new HashSet<int>(lanCollectIds);
            for (int seat = 0; seat < 4 && seat < hands.Count; seat++)
                foreach (var c in hands[seat])
                    if (c.Id.HasValue && seen.Add(c.Id.Value))
                        pile.Add(c);
            if (pile.Count == 108) lanLastCollect = pile;
            lanCollectPile.Clear();
            lanCollectIds.Clear();
        }
        int winTeam = finished[0] % 2;
        int partnerRank = finished.IndexOf((finished[0] + 2) % 4) + 1;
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
            if (matchOver) settlementInfo["matchWinner"] = matchWinner;
        }
        LanSyncSound();
        if (lanSound != null)
        {
            if ((matchOver ? matchWinner : winTeam) == 0) lanSound.Win();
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
        MarkGestureSoft(G_SNAP);
        long snapT = SegBegin();
        LanApplySnapshotInner(snap, bypassDealHold);
        float snapMs = FrameLogEnabled
            ? (float)((System.Diagnostics.Stopwatch.GetTimestamp()
                - snapT) * FlTickMs) : 0f;
        snapCount++;
        snapTotalMs += snapMs;
        if (snapMs > snapMaxMs) snapMaxMs = snapMs;
        if (snapMs > 8f)
            RunLog(LOG_SNAPSHOT, "快照慢 " + snapMs.ToString("0.0")
                + "ms");
    }

    private void LanApplySnapshotInner(
        Dictionary<string, object> snap, bool bypassDealHold)
    {
        if (snap == null) return;
        // 整帧范围校验，非法丢弃不套用（Lan.cs 同步校验，
        // 这里防 pending/合成帧等其它入口）
        if (!GuandanLan.ValidateSnapshot(snap))
        {
            RunLog(LOG_ANOMALY, "快照校验失败丢弃");
            return;
        }
        // yourSeat 必须与 welcome 分配座位一致（观战为视角
        // 座位），不一致说明 handIds 是他人手牌，整帧丢弃
        // 不显示；pending/合成帧同样过这一关。
        if (lan != null && !lan.SnapshotSeatMatches(snap))
        {
            RunLog(LOG_ANOMALY, "快照 yourSeat 与本机座位不一致丢弃");
            return;
        }
        GuandanLan.StripIllegalPartnerHand(snap);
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
        object snapSettings;
        if (snap.TryGetValue("settings", out snapSettings)
            && lan != null)
            lan.Settings = RoomSettings.FromDict(
                snapSettings as Dictionary<string, object>);
        if (lan != null)
        {
            lan.IsSpectator = GuandanJson.GetBool(
                snap, "spectator", lan.IsSpectator);
            if (lan.IsSpectator) lan.SpectatorPerspective = r;
            lan.SpectatorCount = GuandanJson.GetInt(
                snap, "spectators", lan.SpectatorCount);
        }
        lanRoundsPlayed = GuandanJson.GetInt(
            snap, "roundsPlayed", lanRoundsPlayed);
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
        if (!IsSpectatorView) avatarKeys[0] = "self";
        ApplyVoiceSpeakersFromAvatars();
        netHumanSeats.Clear();
        foreach (int s in LanParseIntList(LanSnapGet(snap, "humanSeats")))
            netHumanSeats.Add(rot(s));
        netTrusteeSeats.Clear();
        netManualTrusteeSeats.Clear();
        netDisconnectedSeats.Clear();
        foreach (int s in LanParseIntList(LanSnapGet(snap, "trusteeSeats")))
            netTrusteeSeats.Add(rot(s));
        foreach (int s in LanParseIntList(
                     LanSnapGet(snap, "manualTrusteeSeats")))
            netManualTrusteeSeats.Add(rot(s));
        foreach (int s in LanParseIntList(
                     LanSnapGet(snap, "disconnectedSeats")))
            netDisconnectedSeats.Add(rot(s));
        if (lan != null)
        {
            var specList = LanSnapGet(snap, "spectatorList")
                as List<object>;
            if (specList != null)
            {
                lan.Spectators = new List<NetSpectatorInfo>();
                foreach (var item in specList)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    lan.Spectators.Add(new NetSpectatorInfo
                    {
                        Id = GuandanJson.GetInt(d, "id", 0),
                        Nickname = GuandanJson.GetString(
                            d, "name", "观战者"),
                        View = Mathf.Clamp(
                            GuandanJson.GetInt(d, "view", 0), 0, 3),
                    });
                }
                lan.SpectatorCount = lan.Spectators.Count;
            }
        }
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
        // 剩张警报跨过判定用：套用前各家张数
        var prevCounts = new int[4];
        for (int local = 0; local < 4; local++)
            prevCounts[local] = local < hands.Count
                ? hands[local].Count : 0;
        int snapDealSeq = GuandanJson.GetInt(snap, "dealSeq", -1);
        bool newDeal = snapDealSeq != guestDealSeq;
        if (newDeal)
        {
            guestDealSeq = snapDealSeq;
            allPlayedCards.Clear(); // 记牌历史随新局清（V1.8）
            allPlayedIds.Clear();
            grouped = false;
            groupedGroups = new List<GroupColumn>();
            selectedIds.Clear();
            trustee = false;
            guestAlarmSeats.Clear();
            lanAlarmSeats.Clear();
            LanClearVoiceQueue(); // 跨局清上一局排队语音
            dealT = 0f;
            dealCountShown = -1;
            guestDealStartedAt = Time.realtimeSinceStartup;
            hintStep = 0;
            fxT = -1f;
            ClearFxLayerKeepSparks();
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
        else if (grouped && groupedGroups.Count > 0)
        {
            // 手牌未变也要恢复理牌展平顺序：上面 hands=newHands
            // 把 hands[0] 换成了服务器降序，与 groupedGroups 展平
            // 不一致；任何按下标取 Hand 的选牌都会错位一列。
            var flat = new List<Card>();
            foreach (var g in groupedGroups) flat.AddRange(g.Cards);
            if (flat.Count == myHand.Count) hands[0] = flat;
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
                // 记牌历史累积（V1.8）：桌面牌按 id 去重并入，
                // 客人提示/重连后也能记到已出大牌
                foreach (var c in cs)
                    if (c.Id.HasValue && allPlayedIds.Add(c.Id.Value))
                        allPlayedCards.Add(c);
                passFlag[local] = cs.Count == 0;
                string tpType = GuandanJson.GetString(
                    tp, "comboType", "");
                var tpInfo = cs.Count > 0
                    ? GuandanEngine.ClassifyWithIntent(cs,
                        roundLevel, tpType) : null;
                comboName[local] = tpInfo != null
                    ? tpInfo.Name : "";
            }
        var lastIds = LanParseIntList(LanSnapGet(snap, "lastPlayIds"));
        int snapLastSeat = GuandanJson.GetInt(snap, "lastPlaySeat", -1);
        if (snapLastSeat >= 0 && lastIds.Count > 0)
        {
            var cs = cardsOf(lastIds);
            lastPlaySeat = rot(snapLastSeat);
            // 上家牌型意图随快照下发（lastPlayType），歧义
            // 6 张按钢板/连对原意判定；缺失按默认连对兼容
            lastPlayInfo = GuandanEngine.ClassifyWithIntent(cs,
                roundLevel, GuandanJson.GetString(
                    snap, "lastPlayType", ""));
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
                // 结算动画期(settling,面板2.6s后弹)再收到
                // settlement快照不能覆盖phase:覆盖后Update
                // 的settling分支永不触发、面板永不弹出,
                // 且lanSettlementShown已置true不会重触发
                if (phase != "settling")
                    phase = "settlement";
                break;
            default:
                phase = currentSeat == 0 && !trustee && !IsSpectatorView ? "my" : "ai";
                break;
        }
        trustee = LanParseIntList(
            LanSnapGet(snap, "trusteeSeats")).Contains(r);
        // 客人永不本地调度 AI，清掉旧对局残留的待出牌防误打
        aiHasPending = false; aiDecideSeq++;
        aiPendingCards = null;
        if (snapPhase == "playing")
            phase = currentSeat == 0 && !trustee && !IsSpectatorView ? "my" : "ai";
        lanGuestDealWait = false;
        bool wasTable = state == "table";
        state = "table";
        homeLayer.gameObject.SetActive(false);
        tableLayer.gameObject.SetActive(true);
        if (!wasTable) RefreshTableBg();
        // 新一局发牌自动拉回牌桌（局内查看大厅到此结束）
        if (overlay == "lan"
            && (!lanLobbyPinnedInGame
                || (snapPhase == "dealing" && newDeal)))
        {
            lanLobbyPinnedInGame = false;
            overlay = "";
            HideRoomPage();
            Clear(overlayLayer);
            lanNickInput = null;
            }
        // 新局快照自动关结算弹窗：newDeal 分支已把
        // lanSettlementShown 清掉，不能只靠它判断，
        // 否则弹窗关不掉、下一局按钮点了没反应
        if (snapPhase != "settlement"
            && (lanSettlementShown || prevPhase == "settlement"
                || prevPhase == "settling"))
        {
            lanSettlementShown = false;
            lanSettlementPending = false;
            HideSettlementSkeleton();
            Clear(overlayLayer);
        }
        if (snapPhase == "dealing" && (newDeal || dealFan.Count == 0))
            BuildDealLayer();
        if (snapPhase != "dealing")
        {
            HideDealPool(); // 客人路径保发牌池：只隐藏不销毁，下一局复用
            dealFan.Clear();
            firstMarkRoot = null;
        }
        if (prevPhase == "tribute" && snapPhase == "playing")
            ClearFxLayerKeepSparks();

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
        // 序号回退防御：voices 是最近 24 条追加序列表。列表内
        // 出现序号跌落 = 新纪元条目接在旧纪元后面（对端清零
        // 又没清列表），只处理跌落之后的条目；整表序号都比
        // 已播的小 = 列表已清的新纪元。首次回退把去重序号
        // 清零重播新纪元条目，边界标记保证重复快照不重播。
        int voiceStart = 0;
        int voicePrevSeq = -1;
        int voiceBoundaryPrev = -1;
        int voiceMaxSeq = 0;
        for (int i = 0; i < voices.Count; i++)
        {
            int s = GuandanJson.GetInt(voices[i], "seq", 0);
            if (s <= 0) continue;
            if (s > voiceMaxSeq) voiceMaxSeq = s;
            if (voicePrevSeq > 0 && s < voicePrevSeq)
            {
                voiceStart = i;
                voiceBoundaryPrev = voicePrevSeq;
            }
            voicePrevSeq = s;
        }
        if (voiceStart > 0)
        {
            // 已播序号还在旧纪元范围（窗口 24 内）且这个边界
            // 没处理过（或又一轮回退到了同一边界值）才清零；
            // 重复快照时已播序号是新纪元的小序号，不再清零
            if (guestLastVoiceSeq >= voiceBoundaryPrev - 24
                && guestLastVoiceSeq <= voiceBoundaryPrev
                && (voiceBoundaryPrev != guestVoiceBoundaryMark
                    || guestLastVoiceSeq == voiceBoundaryPrev))
            {
                guestVoiceBoundaryMark = voiceBoundaryPrev;
                guestLastVoiceSeq = 0;
            }
            voices = voices.GetRange(voiceStart,
                voices.Count - voiceStart);
        }
        else if (voiceMaxSeq > 0
            && voiceMaxSeq < guestLastVoiceSeq)
        {
            guestLastVoiceSeq = 0;
        }
        voices.Sort((a, b) => GuandanJson.GetInt(a, "seq", 0)
            .CompareTo(GuandanJson.GetInt(b, "seq", 0)));
        foreach (var v in voices)
        {
            int seq = GuandanJson.GetInt(v, "seq", 0);
            if (seq > 0 && seq > guestLastVoiceSeq)
            {
                guestLastVoiceSeq = seq;
                int voiceSeat = GuandanJson.GetInt(v, "seat", -1);
                int local = voiceSeat >= 0 && voiceSeat <= 3
                    ? rot(voiceSeat) : -1;
                string voiceKey = LanMapServerVoiceKey(
                    GuandanJson.GetString(v, "key", ""));
                LanSyncSound();
                if (lanSound != null && local >= 0 && voiceKey != "")
                    lanSound.Speak(local, voiceKey);
            }
        }

        // 出牌事件音效/特效去重（序号回退同语音：清零去重，
        // 重复快照序号相等不重播）
        var ev = LanSnapGet(snap, "event") as Dictionary<string, object>;
        int evSeq = ev != null
            ? GuandanJson.GetInt(ev, "seq", 0) : 0;
        if (evSeq > 0 && evSeq < guestLastEventSeq)
            guestLastEventSeq = 0;
        if (ev != null && evSeq > guestLastEventSeq)
        {
            guestLastEventSeq = evSeq;
            if (GuandanJson.GetString(ev, "kind", "") == "play")
            {
                var cs = cardsOf(LanParseIntList(
                    LanSnapGet(ev, "cardIds")));
                var info = GuandanEngine.ClassifyWithIntent(cs,
                    roundLevel, GuandanJson.GetString(
                        ev, "comboType", ""));
                if (info != null && info.Valid)
                {
                    // 客人只出牌声+炸弹声，震动由 Bomb() 内部带一次
                    LanPlayComboSound(info, cs.Count, true);
                    int actor = GuandanJson.GetInt(ev, "seat", -1);
                    if (actor >= 0 && actor < 4)
                        ShowFx(info, cs, (actor-r+4)%4);
                    else
                    {
                        string fx = FxWord(info, cs.Count);
                        if (fx != "") ShowFx(fx);
                    }
                }
            }
            else
            {
                LanSyncSound();
                if (lanSound != null) lanSound.PassSound();
            }
        }

        // 剩 10 张警报：跨过判定（11->9 等跳过 10 也响，
        // 与房主侧 LanOnPlay 一致），每局每家一次
        if (snapPhase == "playing")
        {
            for (int local = 0; local < 4; local++)
                if (prevCounts[local] > 10
                    && hands[local].Count <= 10
                    && hands[local].Count > 0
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
            if (!lanSettlementPending)
            {
                LanSyncSound();
                if (lanSound != null && guestResultWin.HasValue)
                {
                    if (guestResultWin.Value) lanSound.Win();
                    else lanSound.Lose();
                }
            }
            if (overlay == "settings" || overlay == "rules"
                || overlay == "lanReturn"
                || (overlay == "lan" && lanLobbyPinnedInGame))
            {
                lanSettlementPending = true;
                RefreshTable();
            }
            else
            {
                // 先播获胜动画，面板 1.55s 后弹（与单机/房主一致）
                settlementFxStarted = true;
                ShowSettlementFx();
                phase = "settling";
                settleDelay = 1.55f;
                lanSettlementShown = true;
                RefreshTable();
            }
        }
        else
        {
            RefreshTable();
            if (snapPhase == "tribute" && tributeNote != "")
                ShowTributePanel();
        }
    }

    // 服务器语音 key 映射到本地语音键；不认识的返回空忽略。
    // 服务器单/对/三带数字点数（s14/p5/t13），本地带牌面字母
    // （sA/p5/tK）；牌型键服务器 full/straight/pairseq/steel/
    // bomb/sflush/jokerbomb，本地 sandaier/shunzi/liandui/
    // gangban/zhadan/tonghuashun/tianwangzha。其余同名直通，
    // 本地缺失的键 Sound 会静默跳过。
    private static string LanMapServerVoiceKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        switch (key)
        {
            case "pDW": case "tDW": return "sDW";
            case "pXW": case "tXW": return "sXW";
            case "full": return "sandaier";
            case "straight": return "shunzi";
            case "pairseq": return "liandui";
            case "steel": return "gangban";
            case "bomb": return "zhadan";
            case "sflush": return "tonghuashun";
            case "jokerbomb": return "tianwangzha";
        }
        if (key.Length >= 2 && (key[0] == 's' || key[0] == 'p'
                || key[0] == 't'))
        {
            int face;
            if (int.TryParse(key.Substring(1), out face))
            {
                // 王牌只有单张语音键 sXW/sDW：对王/三王同样
                // 映射到它，pXW/tDW 等键不存在会被静默丢弃
                if (face == 99) return "sXW";
                if (face == 100) return "sDW";
                if (face >= 2 && face <= 14)
                    return key[0] + GuandanEngine.RankText(face);
                return "";
            }
        }
        return key;
    }

    private static string LanUpgradeText(int up, int next)
    {
        if (up != 0) return "升 " + up + " 级";
        return next == 2 ? "翻山失败，回到打 2" : "保级";
    }

    // 客人结算文案（照 main.gd _guest_settlement_strings）
    private void LanGuestSettlementStrings(
        Dictionary<string, object> info, int r)
    {
        if (info == null || r < 0 || r > 3) return;
        bool win = GuandanJson.GetInt(info, "winTeam", 0) == r % 2;
        guestResultWin = win;
        string[] rankNames = { "头游", "二游", "三游", "末游" };
        string rankLine = "";
        var fin = LanParseIntList(LanSnapGet(info, "finished"));
        var finSeen = new HashSet<int>();
        for (int i = 0; i < fin.Count && i < 4; i++)
        {
            if (fin[i] < 0 || fin[i] > 3 || !finSeen.Add(fin[i]))
                continue; // 非法/重复座位跳过不崩
            int local = (fin[i] - r + 4) % 4;
            rankLine += rankNames[i] + " " + names[local]
                + (local % 2 == 0 ? "（我方）" : "（对方）");
            if (i < 3) rankLine += " · ";
        }
        int bombN = Mathf.Clamp(
            GuandanJson.GetInt(info, "bombCount", 0), 0, 20);
        int mult = Mathf.Min(32, (int)Mathf.Pow(2f, bombN));
        fxLevelNote = "";
        if (GuandanJson.GetBool(info, "matchWin", false))
        {
            var cfg = RoomCfg;
            // 旧房主没有 matchWinner。teamLevelIdx 已旋转到本地视角。
            int fallback = GuandanEngine.MatchWinner(cfg.RuleMode, teamLevelIdx[0],
                teamLevelIdx[1], win ? 0 : 1);
            int winner = GuandanJson.GetInt(info, "matchWinner", -1);
            bool wonMatch = winner < 0 ? fallback == 0 : winner == r % 2;
            guestResultWin = wonMatch;
            settlementTitle = "★ " + (wonMatch ? "我方" : "对方") + " 赢下整场！";
            settlementText = GuandanEngine.MatchReason(cfg.RuleMode, cfg.PassTarget,
                cfg.Rounds, cfg.Minutes, teamLevelIdx[0] == teamLevelIdx[1])
                + RestartHint();
        }
        else
        {
            settlementTitle = win ? "我方获胜" : "对方获胜";
            int up = Mathf.Clamp(GuandanJson.GetInt(info, "up", 0), 0, 3);
            int next = Mathf.Clamp(GuandanJson.GetInt(info, "roundLevelAfter", 2), 2, 14);
            if (mode != "quick") fxLevelNote = LanUpgradeText(up,next) + " · 下一局打 " + GuandanEngine.RankText(next);
            settlementText = (win ? "我方" : "对方") + "头游，队友第 "
                + Mathf.Clamp(GuandanJson.GetInt(info, "partnerRank", 4), 1, 4)
                + " 名，" + LanUpgradeText(up, next) + "。下一局打 "
                + GuandanEngine.RankText(next) + "。";
        }
        settlementText += " 本局倍数 ×" + mult + "（炸弹 " + bombN
            + " 个）。\n" + rankLine;
        // fin[0] 须先查范围：负值 (fin[0]-r+4)%4 在 C# 仍
        // 为负，names 负下标直接崩（校验层已挡，这里兜底）
        if (mode == "quick" && fin.Count > 0
            && fin[0] >= 0 && fin[0] <= 3)
        {
            settlementText = "快速开始结果："
                + (win ? "我方获胜" : "对方获胜")
                + " · 头游 " + names[(fin[0] - r + 4) % 4]
                + " · " + (win ? "我方" : "对方")
                + (Mathf.Clamp(GuandanJson.GetInt(info, "up", 0), 0, 3) == 0
                    ? "保级"
                    : "升 " + Mathf.Clamp(
                        GuandanJson.GetInt(info, "up", 0), 0, 3) + " 级")
                + "。快速开始到此结束，点下面按钮回首页看结果。\n"
                + rankLine;
        }
        broadcast = settlementTitle;
    }

    // ------------------------------------------------------------ 每帧驱动
    // 网页端输入框聚焦即弹 HTML 输入（IME 中文组字）；
    // 原生端走系统键盘，不进此路
    private void WebInputPoll()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        if (webInputOpenId != "" || webInputs.Count == 0) return;
        foreach (var kv in webInputs)
        {
            var input = kv.Value;
            if (input == null || !input.isFocused) continue;
            webInputOpenId = kv.Key;
            string title = webInputTitles[kv.Key];
            input.DeactivateInputField();
            AotNative.ShowHtmlInput(kv.Key, title, input.text,
                input.characterLimit,
                title.Contains("密码"));
            return;
        }
#endif
    }

    // HTML 输入结果回调（jslib SendMessage）：id\n文本，
    // 取消文本为 \u0001
    public void WebHtmlInputResult(string payload)
    {
        if (string.IsNullOrEmpty(payload)) return;
        int nl = payload.IndexOf('\n');
        if (nl < 0) return;
        string id = payload.Substring(0, nl);
        string text = payload.Substring(nl + 1);
        if (id == webInputOpenId) webInputOpenId = "";
        if (text == "\u0001") return;
        InputField input;
        if (!webInputs.TryGetValue(id, out input)
            || input == null) return;
        if (input.characterLimit > 0
            && text.Length > input.characterLimit)
            text = text.Substring(0, input.characterLimit);
        input.text = text; // onValueChanged 同步 lanNickText 等
    }

    private void LanUpdate(float dt)
    {
        WebInputPoll();
        // 大厅气泡/观战提示过期：只销毁气泡物件，不重建大厅
        // （避免打断昵称输入焦点）
        for (int seat = 0; seat < 4; seat++)
            if (!string.IsNullOrEmpty(lanLobbyBubbleText[seat])
                && time > lanLobbyBubbleUntil[seat])
            {
                lanLobbyBubbleText[seat] = "";
                foreach (var go in lanLobbyBubbleObjs[seat])
                    if (go != null) Destroy(go);
                lanLobbyBubbleObjs[seat].Clear();
            }
        if (lanEmoteToast != "" && time > lanEmoteToastUntil)
        {
            lanEmoteToast = "";
            lanEmoteToastText = "";
            foreach (var go in lanEmoteToastObjs)
                if (go != null) Destroy(go);
            lanEmoteToastObjs.Clear();
        }
        // 离开联机页就停发现扫描（防其他关浮层路径漏停）
        if (overlay != "lan" && lan != null && lan.DiscoveryActive)
            lan.StopDiscovery();
        // 在线入口页：房间列表每 4 秒自动刷新（RefreshOnlineRooms
        // 自带 3 秒节流与忙碌守卫；列表没变化不重建大厅）
        if (overlay == "lan" && lanOnlineMode && lan != null
            && lan.State == "idle" && !lanSettingsOpen)
        {
            lanOnlineRoomsT += dt;
            if (lanOnlineRoomsT >= 4f)
            {
                lanOnlineRoomsT = 0f;
                lan.RefreshOnlineRooms();
            }
        }
        else lanOnlineRoomsT = 0f;
        // 输入中暂缓的大厅重建：失焦后补建（附近房间页昵称
        // 输入同样覆盖，不只在线页）
        if (lanLobbyRebuildPending && overlay == "lan"
            && lan != null && lan.State == "idle"
            && !LanAnyInputFocused())
            BuildLanLobby();
        // 入口列表滚动条滑块跟随滚动位置
        if (overlay == "lan" && lanScrollThumb != null)
            LanPlaceScrollThumb();
        // 入口页：刷新图标搜索/连接时旋转（点刷新加速），绿点呼吸
        if (overlay == "lan" && lan != null
            && (lan.DiscoveryActive || lanOnlineMode))
        {
            lanRefreshBoost = Mathf.Max(0f, lanRefreshBoost - dt * 0.7f);
            lanRefreshAngle -= dt * (200f + 520f * lanRefreshBoost);
            // 图标旋转/绿点呼吸降到 30Hz 写变换：原每帧写
            // rotation/scale 把所在子画布整块标脏逐帧重排，
            // 入口页闲置也持续吃渲染（22:27 日志 22ms 帧
            // 串）。角度照常累积，30Hz 写出肉眼无差。
            if ((Time.frameCount & 3) == 0)
            {
                if (lanRefreshIcon != null)
                    lanRefreshIcon.localRotation =
                        Quaternion.Euler(0f, 0f, lanRefreshAngle);
                if (lanSearchDot != null)
                {
                    float pulse = 1f + 0.22f
                        * Mathf.Sin(Time.realtimeSinceStartup * 4.2f);
                    lanSearchDot.localScale =
                        new Vector3(pulse, pulse, 1f);
                }
            }
        }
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
            && EffectiveTurnSeconds > 0f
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

        // 房主远程真人超时：倒计时到由房主代打（照 main.gd _on_timeout）
        if (netRole == "host" && phase == "ai"
            && EffectiveTurnSeconds > 0f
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
                    ClearFxLayerKeepSparks();
                    if (netRole == "guest")
                    {
                        phase = currentSeat == 0 && !trustee && !IsSpectatorView ? "my" : "ai";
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
                if (EffectiveTurnSeconds > 0f) countdown -= dt;
                UpdateClockVisual();
                if (EffectiveTurnSeconds > 0f && countdown <= 0f
                    && netRole != "guest") OnTimeout();
                break;
            case "ai":
                if (EffectiveTurnSeconds > 0f)
                    countdown = Mathf.Max(0f, countdown - dt);
                UpdateClockVisual();
                if (netRole == "host" && LanHostWaitsRemote(currentSeat))
                {
                    if (EffectiveTurnSeconds > 0f && countdown <= 0f)
                        LanHostRemoteTimeout(currentSeat);
                    break;
                }
                // 局域房主 AI 同单机等语音报完再出（原此处
                // 无语音复查，语音没报完就出下一家）
                if (aiVoiceGoverned && aiTimer > 0.12f
                    && lanSound != null
                    && lanSound.VoiceRemainingSeconds() <= 0.03f)
                    aiTimer = 0.02f;
                aiTimer -= dt;
                if (aiTimer <= 0f && aiHasPending)
                {
                    if (aiVoiceGoverned && lanSound != null
                        && Time.time < aiVoiceDeadline
                        && lanSound.VoiceRemainingSeconds() > 0.03f)
                        break;
                    if (aiVoiceGoverned)
                    {
                        aiVoiceGoverned = false;
                        aiTimer = 0.10f;
                        break;
                    }
                    int seat = currentSeat;
                    var cards = aiPendingCards;
                    aiHasPending = false; aiDecideSeq++;
                    if (cards == null || cards.Count == 0) DoPass(seat);
                    else DoPlay(seat, cards);
                }
                break;
            case "settling":
                // 结算面板不抢浮层：等 CloseOverlay 后 Main.cs 驱动
                break;
        }
    }

    // ------------------------------------------------------------ 启动全初始化（Hayden 17:25 拍板）
    // 进入游戏之前全部初始化好：房间页/结算/观战/表情/
    // 进贡/确认/更新/公告骨架启动期建好常驻隐藏（Hayden
    // 18:36 复刻王者荣耀式），打开只显隐+原地填数据，
    // 动态段按签名只重建本段，不再整页销毁重建。
    private System.Collections.IEnumerator launchWarmSteps;
    private bool launchWarmDone;
    private bool launchWarmOff;
    private int launchWarmChunk;
    private float launchWarmTimer;

    private bool LaunchWarmPrebuildDone()
    {
        return launchWarmOff || launchWarmDone;
    }

    private GameObject MakeWarmContainer()
    {
        var go = new GameObject("LaunchWarm",
            typeof(RectTransform), typeof(Canvas),
            typeof(CanvasGroup));
        go.transform.SetParent(overlayCacheLayer, false);
        Full(go);
        var g = go.GetComponent<CanvasGroup>();
        g.alpha = 0f;
        g.blocksRaycasts = false;
        g.interactable = false;
        return go;
    }

    // 在隐藏容器里建一遍：换入 overlayLayer 建、建完销毁
    // 容器（图集/贴图/纹理缓存保留），不挡画面点按
    private void WarmBuild(System.Action build)
    {
        var box = MakeWarmContainer();
        Transform keep = overlayLayer;
        overlayLayer = box.transform;
        try { build(); }
        finally
        {
            overlayLayer = keep;
            Destroy(box);
        }
    }

    // Fx 预热：真 ShowFx 一遍（炸弹火花池建满 44）再
    // 同帧拆根藏火花池，状态恢复；对局特效进行中跳过。
    // fxLayer 在牌桌层下、启动/首页牌桌未激活，不露画面。
    private static readonly string[] launchEffects = {
        "四张炸弹","同花顺","天王炸","顺子","三连对","钢板","我方获胜","对方获胜"
    };
    private int readyEffects;
    private void WarmFxBuild(string title)
    {
        // 跳过/失败也计数，readyEffects 必须能满
        if (fxT >= 0f || fxRoot != null || demoRoot != null)
        {
            readyEffects++;
            return;
        }
        string keepKind = fxKind, keepSuit = fxSuit;
        int keepCount = fxCount;
        Vector2 keepOrigin = fxOrigin;
        try
        {
            if (title == "我方获胜" || title == "对方获胜")
            {
                fxKind = "settlement";
                fxOrigin = new Vector2(W / 2f, SafeH * 0.40f);
                BuildFx(title);
            }
            else ShowFx(title);
        }
        finally
        {
            readyEffects++;
            fxT = -1f;
            ClearFxParts();
            if (fxRoot != null)
            {
                fxRoot.SetActive(false);
                Destroy(fxRoot);
                fxRoot = null;
            }
            if (fxSparkRoot != null)
                fxSparkRoot.SetActive(false);
            fxGroup = null;
            fxSparkGroup = null;
            fxHeadline = null;
            fxKind = keepKind;
            fxSuit = keepSuit;
            fxCount = keepCount;
            fxOrigin = keepOrigin;
        }
    }

    // 气泡预热：临时切牌桌态真 RefreshBubbles 两遍
    // （文字泡+表情泡，视图常驻复用），再藏视图并恢复
    // state/phase/气泡文本；签名作废，下次真刷新原地更新。
    private void WarmBubbleBuild()
    {
        string keepState = state, keepPhase = phase;
        string keepText = bubbleText[0];
        float keepUntil = bubbleUntil[0];
        bool keepDirty = bubbleDirty;
        try
        {
            state = "table";
            phase = "my";
            bubbleText[0] = "不要";
            bubbleUntil[0] = time + 60f;
            RefreshBubbles();
            bubbleText[0] = "😀";
            RefreshBubbles();
            PrewarmGlyphs("不要过接风压住管上炸弹", 13.5f);
        }
        finally
        {
            if (bubbleViews[0] != null
                && bubbleViews[0].Root != null)
                bubbleViews[0].Root.SetActive(false);
            state = keepState;
            phase = keepPhase;
            bubbleText[0] = keepText;
            bubbleUntil[0] = keepUntil;
            bubbleDirty = keepDirty;
            bubbleSigValid = false;
        }
    }

    // Toast 预热：真 ShowToast 一遍（骨架/字形建齐）再
    // 同帧藏起；真 Toast 显示中跳过，不打断它。
    private void WarmToastBuild()
    {
        if (toastRoot == null || toastRoot.activeSelf) return;
        float keepUntil = toastUntil;
        try
        {
            ShowToast("提示");
        }
        finally
        {
            toastRoot.SetActive(false);
            if (toastGroup != null) toastGroup.alpha = 0f;
            toastUntil = keepUntil;
        }
    }

    private System.Collections.IEnumerable LaunchWarmSteps()
    {
        // 骨架常驻（Hayden 18:36）：启动期把房间/结算/
        // 表情/观战/进贡/确认骨架真建好保留隐藏，打开只
        // 显隐+原地填数据，不再建一遍再拆、真打开重建
        EnsureRoomSkeleton();
        PrewarmGlyphs("同一 WiFi 建房 · 朋友在「附近房间」点加入 · 空座位可添加 AI，满 4 座开始观战人房间号发给朋友加入等待房主开始正在连接创建房间或在附近房间加入昵称输入昵称房间设置邀请好友", 12.5f);
        PrewarmGlyphs("昵称房间号房间设置邀请好友在附近房间列表点加入，或输房间号加入正在连接房间已加入房间 · 等待房主开始", 15f);
        yield return null;
        // 四座位段预建（空座态）+ 头像纹理：进房首帧
        // 座位段已就绪，状态变只重建变了的那一座
        if (lan != null)
        {
            float px, py, pw, ph, cx, cy;
            RoomGeom(out px, out py, out pw, out ph,
                out cx, out cy);
            float cardW = 196f, cardH = 74f;
            int[] seatOrder = { 2, 3, 1, 0 };
            foreach (int seat in seatOrder)
            {
                if (roomSeatSeg[seat] == null) continue;
                Clear(roomSeatSeg[seat]);
                Transform keep = overlayLayer;
                overlayLayer = roomSeatSeg[seat];
                try
                {
                    if (seat == 2)
                        LanSeatCard(2, cx,
                            py + 112f + cardH / 2f, cardW, cardH);
                    else if (seat == 3)
                        LanSeatCard(3, px + 22f + cardW / 2f,
                            cy, cardW, cardH);
                    else if (seat == 1)
                        LanSeatCard(1,
                            px + pw - 22f - cardW / 2f, cy,
                            cardW, cardH);
                    else
                        LanSeatCard(0, cx,
                            py + 250f + cardH / 2f, cardW, cardH);
                }
                finally { overlayLayer = keep; }
                roomSeatSig[seat] = RoomSeatSigOf(seat);
            }
        }
        PrewarmGlyphs("空座位等待加入房主AI 电脑已准备未准备掉线托管+ AI移除踢出", 16f);
        PrewarmGlyphs("空座位等待加入点此换座房主AI 电脑已准备未准备掉线托管", 12.5f);
        PrewarmGlyphs("已准备", 11f);
        PrewarmGlyphs("+ AI移除踢出", 14f);
        foreach (string k in new[] { "self", "male1",
            "male2", "male3", "male4", "female1",
            "female2", "female3", "female4" })
            Tex("avatar_" + k);
        yield return null;
        // 底栏按钮各态字形（底栏段首进房按签名建一次）
        WarmBuild(() =>
        {
            float by = SafeH / 2f;
            string[] labels = { "创建房间",
                "开始游戏", "开始游戏（还差 3 座）", "解散房间",
                "观战中，等房主开始", "离开房间", "准备",
                "取消准备", "邀请观战", "邀请观战·开",
                "对局进行中，关闭大厅回牌桌",
                "观战继续，关闭大厅回牌桌",
                "对局继续进行，关闭大厅回牌桌",
                "表情", "观战 9 人", "座位满了才能开始" };
            foreach (string t in labels)
            {
                NavyBtn(overlayLayer, t, W / 2f, by, 240f,
                    44f, true, 16, null);
                NavyBtn(overlayLayer, t, W / 2f, by, 240f,
                    44f, false, 14, null);
            }
            PrewarmGlyphs("首次联机请允许「本地网络」权限；误拒后到系统设置开启再重进首次联机确保与朋友连同一 WiFi；连不上时关掉 VPN 再重进", 12f);
        });
        yield return null;
        EnsureSettlementSkeleton();
        PrewarmGlyphs("我方获胜对方获胜对方赢下整场打 A 成功，全场结束。点击下一局重新从打 2 开始。头游，队友第名，级牌升到快速开始结果：本局结束再来一局回到首页等待房主开始下一局重新开赛", 16f);
        yield return null;
        EnsureEmoteSkeleton();
        foreach (string t in GuandanLan.EmoteTexts)
            EmojiTex(t);
        PrewarmGlyphs("快捷表情发太快了，稍等一下", 14f);
        yield return null;
        EnsureSpectatorSkeleton();
        // 观战名单段预建空态，名单变只重建本段
        Clear(spectatorSeg);
        LanSpectatorPanel(spectatorSeg, W / 2f, SafeH / 2f,
            null);
        spectatorSig = SpectatorListSig();
        PrewarmGlyphs("观战 9 人暂无观战者看座位 1还有 9 人移除切视角观战中", 15f);
        PrewarmGlyphs("看座位 1234还有人移除", 12f);
        yield return null;
        EnsureTributeSkeleton();
        PrewarmGlyphs("进贡抗贡还贡头游末游双下单下", 15.5f);
        yield return null;
        EnsureReturnConfirmSkeleton();
        yield return null;
        // 更新弹窗/公告/密码弹窗字形（骨架在末尾两块建）
        WarmBuild(() =>
        {
            PrewarmGlyphs("发现新版本立即更新稍后再说下载中正在下载更新失败重试知道了版本公告更新内容", 20f);
            PrewarmGlyphs("输入房间密码房间密码取消加入", 26f);
            PrewarmGlyphs("输入房间密码房间密码取消加入", 19f);
            Panel(overlayLayer, W / 2f, H / 2f, 420f, 210f,
                new Color(0.07f, 0.15f, 0.30f, 0.98f),
                true, true, 22f);
            Label(overlayLayer, "输入房间密码", 26,
                Color.white, W / 2f, H / 2f - 70f, 360, 36);
            LanMakeInput(W / 2f, H / 2f - 18f, 300f, 46f,
                "房间密码", "", 16, 20f, false, v => { },
                16f, 12f, 12f, Gold,
                new Color(0.04f, 0.09f, 0.20f, 0.92f));
        });
        yield return null;
        EmojiTex("🔒");
        PrewarmGoldParticlePool(60);
        WarmUpdateDeviceIdentity();
        yield return null;
        // Grow the image pool in capped batches before warming the actual settlement animation.
        int target = Mathf.RoundToInt(220f * ParticleScale());
        while (fxSparkPool.Count < target && !launchDone && fxT<0f)
        {
            PrewarmFxSparksBatch(target);
            yield return null;
        }
        foreach (string title in launchEffects)
        {
            WarmFxBuild(title);
            yield return null;
        }
        WarmBubbleBuild();
        yield return null;
        WarmToastBuild();
        yield return null;
        WarmAnnounceBuild();
        yield return null;
        WarmUpdatePromptBuild();
        yield return null;
    }

    private bool StepLaunchWarm()
    {
        if (launchWarmOff || launchWarmDone) return false;
        if (lan == null) return false;
        if (launchWarmSteps == null)
        {
            launchWarmChunk = 0;
            launchWarmSteps = LaunchWarmSteps()
                .GetEnumerator();
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, "启动全初始化开始"
                    + "（房间/结算/观战/表情/进贡/确认/更新/公告骨架/Fx/气泡/Toast/金粒子）");
            return true;
        }
        bool more = launchWarmSteps.MoveNext();
        launchWarmChunk++;
        if (!more)
        {
            launchWarmSteps = null;
            launchWarmDone = true;
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD,
                    "启动全初始化完成 块=" + launchWarmChunk);
        }
        return true;
    }

    private void LaunchWarmTick(float dt)
    {
        if (launchWarmOff || launchWarmDone) return;
        if (state != "home" || overlay != "") return;
        launchWarmTimer -= dt;
        if (launchWarmTimer > 0f) return;
        if (HomePointerEdge() || dt > 0.0125f)
        {
            launchWarmTimer = 0.05f;
            return;
        }
        launchWarmTimer = 0.025f;
        try { StepLaunchWarm(); }
        catch (System.Exception ex)
        {
            launchWarmOff = true;
            RunLog(LOG_OVERLAY_BUILD,
                "启动全初始化异常停用 " + ex.GetType().Name);
        }
    }
}
