// 「一起来掼蛋」Unity 单机版主界面（uGUI 代码建 UI，无预制体）。
//
// 对照 Godot 版 project/scripts/main.gd 的布局与单机流程移植：
// 坐标系沿用 Godot/iOS 的 pt 基准 956×440（横屏），所有 Place() 的
// (cx, cy) 都是「中心 x / 距顶边 y」，与 main.gd 的绘制坐标一一对应。
// 规则/AI 用已移植的 Engine.cs（GuandanEngine）/ Ai.cs（GuandanAI），
// 素材走 Resources（HomeBg1/2/4、TableBgOval1-8、avatar_*、
// joker_big/joker_small、BGM、font）。
//
// 座位序与 Godot 一致：0 你（底）/ 1 左家 / 2 对家（顶）/ 3 右家；
// 出牌逆时针，下家在右手边（NextSeat = seat+3 mod 4）。
// 本文件只做单机：局域网联机、人物语音、启动动画、滑动选牌、漂浮粒子/陀螺仪、
// 状态栏、更新检测见 Main.LanUi.cs / Main.Extras.cs / Main.Input.cs。

using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public partial class Main : MonoBehaviour, IGuandanNetGame
{
    // ------------------------------------------------------------ 常量/配色
    private const float W = 956f;          // pt 宽（全屏基准）
    private const float H = 440f;          // pt 高
    private const string AppVersion = "V1.9";
    private const float DealTotal = 2.82f; // 发牌总长，不可跳过（main.gd DealTiming）
    private const float TurnSeconds = 30f; // 每回合倒计时
    // 所有弹窗统一：弹窗外画面变暗（单层黑遮罩，置于缩放根之外，
    // 避免内层遮罩缩放时在弹窗外露出灰色边框阶梯）
    private const float PopupDimAlpha = 0.62f;

    private static readonly Color NavyDeep = new Color(0.02f, 0.05f, 0.12f);
    private static readonly Color Navy = new Color(0.04f, 0.10f, 0.22f);
    private static readonly Color NavyLight = new Color(0.10f, 0.19f, 0.38f);
    private static readonly Color Gold = new Color(0.98f, 0.72f, 0.18f);
    private static readonly Color GoldLight = new Color(1.0f, 0.87f, 0.48f);
    private static readonly Color GoldDark = new Color(0.72f, 0.50f, 0.12f);
    private static readonly Color Cream = new Color(1.0f, 0.97f, 0.90f);
    private static readonly Color CardRed = new Color(0.85f, 0.10f, 0.16f);
    private static readonly Color CardBlack = new Color(0.08f, 0.10f, 0.16f);
    private static readonly Color Neon = new Color(0.20f, 0.85f, 1.0f);       // 现代电竞边
    private static readonly Color EsportCore = new Color(0.05f, 0.07f, 0.16f);

    private static readonly string[] TableBgNames =
    {
        "皇家深蓝", "翡翠竹韵", "朱砂祥云", "紫夜星河",
        "黑金曜石", "青花瓷韵", "丝绒酒红", "深海听涛",
    };
    private static readonly string[] NamePoolMale2 =
    {
        "阿哲", "子轩", "明轩", "浩宇", "文博", "俊熙", "晨阳",
        "嘉言", "书航", "润泽", "天宇", "子睿", "景明", "怀远",
    };
    private static readonly string[] NamePoolFemale =
    {
        "小花", "小雪", "朵朵", "小月", "晴晴", "小雨", "甜甜",
        "小琳", "梦琪", "晓彤", "欣怡", "婉儿", "小桃", "灵儿",
    };
    private static readonly string[] NamePoolFemale2 =
    {
        "安安", "可可", "乐乐", "宁宁", "然然", "思思", "彤彤",
        "薇薇", "瑶瑶", "依依", "悠悠", "芸芸", "知知", "子衿",
    };

    // ------------------------------------------------------------ 基础/UI 状态
    private Font font;
    private readonly Dictionary<string, Texture2D> texCache =
        new Dictionary<string, Texture2D>();
    private Sprite roundedSprite;
    private Sprite circleSprite;
    private readonly Dictionary<int, Sprite> roundedCache = new Dictionary<int, Sprite>();
    private readonly Dictionary<string, Sprite> gradCache =
        new Dictionary<string, Sprite>();
    private readonly Dictionary<string, Sprite> ringShapeCache =
        new Dictionary<string, Sprite>();
    private Sprite cutSprite; // 电竞斜切角白图（左上/右下切角）
    // 牌面/牌背对象池（帧率优化）：每回合 RefreshTable/手牌
    // 重建原先整批 Destroy+new（每张牌 5-7 个 GameObject），
    // 现按视觉签名（牌/选中/变暗/角标/牌宽）回收复用同一
    // 子树，画面逐像素不变；带 Button 的牌不入池。
    private readonly Dictionary<string, List<GameObject>> cardPool =
        new Dictionary<string, List<GameObject>>();
    private Transform cardPoolRoot;
    private int cardPoolCount;
    private RectTransform tableRt; // 缓存，免每帧 GetComponent
    private CanvasGroup fxGroup;
    private static readonly List<Card> EmptyHand = new List<Card>();
    private static readonly string[] SecText = BuildSecText();
    private static string[] BuildSecText()
    {
        var a = new string[100];
        for (int i = 0; i < a.Length; i++) a[i] = i.ToString();
        return a;
    }
    private readonly System.Random rng = new System.Random();

    private Transform homeLayer;
    private Transform homeFloatLayer; // 首页漂浮牌独立子画布（BuildHome 重建）
    private Transform tableLayer;
    private Transform tableBgLayer;
    private Transform tableStaticLayer; // 级牌框/播报/徽章/出牌区/底栏
    private Transform badgeAnimLayer; // 思考金点/低牌光晕（独立子画布）
    private Transform handLayer;
    private Transform actionLayer;
    private Transform clockLayer;
    private Transform bubbleLayer;
    private Transform dealLayer;
    private Transform fxLayer;
    private Transform panelLayer; // 表情/观战面板：盖手牌，不盖 overlay 弹窗
    private Transform overlayLayer;
    private Transform noticeLayer; // 断线横幅/浮层倒计时：盖浮层、不盖 Toast
    private Transform toastLayer;
    private GameObject overlayClockRoot;
    private Image overlayClockBg;
    private Text overlayClockText;
    private string overlayClockSig = "";
    private bool sleepNeverApplied;
    private bool sleepStateInit;
    // 破坏性操作统一确认窗（解散/离开/踢出/重开/回首页/
    // 返回房间共用同一套面板与按钮，见 ShowDestructiveConfirm）
    private string confirmTitle = "";
    private string confirmBody = "";
    private string confirmOkLabel = "确定";
    private Action confirmAction;
    private string confirmReturnOverlay = "";
    private float badgeAnimAccum; // 徽章呼吸 30Hz 节流累积
    private bool badgeTickFrame;
    private int lastClockSec = -999;
    private bool lastClockUrgent;
    private float lastClockFill = -1f;

    private float safeM; // 安全区左右对称边距 pt（灵动岛侧）
    private float safeB; // 安全区底部边距 pt（Home 条）
    private int lastScreenW;
    private int lastScreenH;
    private Rect lastSafeArea;

    private string state = "home"; // home / table
    private string overlay = "";   // "" / settings / rules
    private float lastBackAt = -10f; // 安卓首页双击返回退出计时
    private int homeBgIdx;         // 冷启动随机一张，同一次运行不变
    private float time;

    // 设置（PlayerPrefs 持久化，默认值同 Godot AppSettings）
    private bool setBgm = true;
    private bool setSfx = true;
    private bool setVib = true;
    private bool setFps;
    private float setScale = 100f; // 操作组/闹钟大小 70–130
    private int setBg;             // 牌桌背景 0–7（TableBgOval1-8）
    private string btnStyle = "guofeng"; // guofeng / esport
    // 三项音量 0–100（默认 100 保持原听感，滑杆 5 一档）
    private float setVolBgm = 100f;
    private float setVolSfx = 100f;
    private float setVolVoice = 100f;

    // 首页漂浮牌（只初始化一次：回首页/重建保留位置角度，不重新洗牌）
    private readonly List<RectTransform> floatCards = new List<RectTransform>();
    private readonly List<Vector2> floatVel = new List<Vector2>();
    private bool floatInit;
    private readonly List<Vector2> floatSavedPos = new List<Vector2>();
    private readonly List<float> floatSavedRot = new List<float>();

    // Toast / FPS
    private GameObject toastRoot;
    private CanvasGroup toastGroup;
    private float toastUntil = -1f;
    private float toastShownAt = -10f;
    private float toastCx;
    private float toastCy;
    private float toastW;
    private float toastH = 40f;
    private Text fpsText;
    private int fpsFrames;
    private float fpsTimer;

    // ------------------------------------------------------------ 对局状态
    private string mode = "full"; // quick / full
    private string phase = "idle"; // dealing / tribute / my / ai / settling / settlement
    private List<List<Card>> hands = new List<List<Card>>();
    private readonly int[] teamLevelIdx = { 0, 0 };
    private int roundLevel = 2;
    private List<int> lastFinish = new List<int>();
    private List<int> finished = new List<int>();
    private int lastPlaySeat = -1;
    private ComboInfo lastPlayInfo;
    private int passes;
    private int jiefengSeat = -1;
    private int bombCount;
    private int pendingLeader;
    private string pendingNote = "";
    private string tributeNote = "";
    private int currentSeat;
    private int firstMarkSeat = -1;
    private float dealT;
    private int dealCountShown = -1;
    private float tributeT = -1f;
    private float settleDelay = -1f;
    private float countdown = TurnSeconds;
    private float aiTimer;
    private int aiThinkingSeat = -1;
    private List<Card> aiPendingCards;
    private bool aiHasPending;
    // AI 决策延后一帧（V1.8 回合切换帧率）：ScheduleAi 只登记，
    // 下一帧 Update 开头才跑 Decide，避免与回合切换的全量
    // RefreshTable 叠在同一帧。aiTimer 照常从调度时起算，
    // 思考节奏不变（决策远在计时到期前就绪）。
    // aiDecideSeq 每次调度/作废（aiHasPending=false 处）递增，
    // 延后执行时序号对不上就丢弃，防托管取消/重开/快照后误打。
    private int aiDecideSeq;
    private int aiDecidePendingSeq = -1;
    private int aiDecideFrame = -1;
    private int aiDecideSeat = -1;
    private List<Card> aiDecideHand;
    private object aiDecidePrev;
    private AiContext aiDecideCtx;
    private int aiDecideLevel;
    // 气泡合并刷新：SetBubble 只记脏，RefreshTable 顺带建一次，
    // 否则 LateUpdate 补建（同帧渲染前，出现时机不变）。
    // 出牌一回合原先 SetBubble 两次 + RefreshTable 一次共建三遍。
    private bool bubbleDirty;
    // 手牌/操作组/首出标记增量刷新签名（V1.8）：输入没变就
    // 不销毁重建。签名覆盖各自全部绘制输入，见各 Refresh。
    private ulong handSig;
    private bool handSigValid;
    private int handChildCount = -1;
    // 手牌增量选中更新（滑动保 120 帧）：结构签名（不含选中）
    // 没变时只换选中状态变了的那几张牌，不整层销毁重建。
    private ulong handStructSig;
    private bool handStructSigValid;
    private class HandView
    {
        public Card Card;
        public GameObject Go;
        public float Cx;
        public float CyBase; // 未抬升中心 y
        public float Lift;
        public bool Sel;
        public bool Dim;
    }
    private readonly List<HandView> handViews = new List<HandView>();
    private readonly List<Card> selectedScratch = new List<Card>();
    private ulong actionSig;
    private bool actionSigValid;
    private int actionChildCount = -1;
    private ulong firstMarkSig;
    private bool firstMarkSigValid;
    // 静态层（级牌框/播报/右上钮/徽章/出牌区/底栏/表情面板）
    // 增量刷新签名：输入没变不整层销毁重建，见 RefreshStatic。
    private ulong staticSig;
    private bool staticSigValid;
    private int staticChildCount = -1;
    private int staticBadgeChildCount = -1;
    private int staticPanelChildCount = -1;
    // 底栏四花色同花顺可用性缓存（手牌+级牌没变不重算，
    // 原每回合 RefreshStatic 算四遍全枚举）
    private ulong suitHasSig;
    private bool suitHasValid;
    private readonly bool[] suitHasCache = new bool[4];
    private bool trustee;
    private bool grouped;
    private List<GroupColumn> groupedGroups = new List<GroupColumn>();
    private readonly HashSet<int> selectedIds = new HashSet<int>();
    private int hintStep;
    private bool noBeat;
    private string broadcast = "";
    private readonly string[] names = { "你", "大壮", "阿哲", "小花" };
    private string[] avatarKeys = { "self", "male1", "male2", "female1" };
    private readonly List<Card>[] playedCards = new List<Card>[4];
    // 记牌历史（V1.8）：本局已公开打出的全部牌，喂给 AI 上下文
    // SeenCards 推断未见大牌/炸弹。playedCards 只存当前一轮
    // 桌面显示、每轮清掉，不能替代。按牌 id 去重（快照合并）。
    private readonly List<Card> allPlayedCards = new List<Card>();
    private readonly HashSet<int> allPlayedIds = new HashSet<int>();
    private float aiDecideStartTime;
    private readonly bool[] passFlag = new bool[4];
    private readonly string[] comboName = new string[4];
    private readonly int[] counts = { 27, 27, 27, 27 };
    private readonly string[] bubbleText = new string[4];
    private readonly float[] bubbleUntil = new float[4];
    private bool matchOver;
    private string settlementTitle = "";
    private string settlementText = "";
    private string sfCycleSuit = "";
    private int sfCycleIdx;
    private string sfCycleSig = "";
    private int gameToken; // 回首页/重开时递增，作废旧的 AI 待出牌

    // 动态 UI 引用（每帧更新，不重建）
    private GameObject clockRoot;
    private Image clockFill;
    private Text clockText;
    private Image clockGlow;
    private readonly List<Image> clockAlarmParts = new List<Image>();
    private readonly List<Image> thinkingDots = new List<Image>();
    private readonly List<Image> lowHalos = new List<Image>();
    private Text fxLabel;
    private float fxT = -1f;
    private readonly List<RectTransform> dealBacks = new List<RectTransform>();
    // 发牌性能：CanvasGroup 缓存（免每帧 GetComponent）+ 落定标记
    // （落定/未出场的牌不再每帧重算重设，效果时长不变）
    private readonly List<CanvasGroup> dealBackGroups =
        new List<CanvasGroup>();
    private readonly List<CanvasGroup> dealMyGroups =
        new List<CanvasGroup>();
    private readonly List<CanvasGroup> dealPileGroups =
        new List<CanvasGroup>();
    private readonly List<CanvasGroup> dealDeckGroups =
        new List<CanvasGroup>();
    private readonly List<bool> dealMyDone = new List<bool>();
    private readonly List<bool> dealMyPlateau = new List<bool>();
    private Image dealRingImg;
    private readonly List<bool> dealPileDone = new List<bool>();
    private GameObject firstMarkObj;
    private RectTransform firstMarkInner;
    private CanvasGroup firstMarkGroup;
    private Image firstMarkGlow;
    private Color firstMarkAccent = Gold;
    private readonly List<Text> firstMarkStars = new List<Text>();
    private CanvasGroup tributeGroup;
    private Sprite diamondSprite;
    private string fxKind = "";
    private int fxCount;
    private string fxSuit = "";
    private Vector2 fxOrigin;
    private Text fxShadowLabel;
    private GameObject fxRoot;
    private readonly List<FxPart> fxParts = new List<FxPart>();
    private float overlayT = 1f;
    private bool overlayClosing;
    private GameObject overlayRoot;
    private CanvasGroup overlayGroup;
    private Image overlayDim;
    private readonly List<RectTransform> dealMyCards =
        new List<RectTransform>();
    private readonly List<RectTransform> dealPiles =
        new List<RectTransform>();
    private readonly List<RectTransform> dealDeck =
        new List<RectTransform>();
    private RectTransform dealRing;
    private CanvasGroup dealPillGroup;
    private RectTransform dealLevelPrompt;
    private CanvasGroup dealLevelGroup;
    private GameObject dealBlocker;
    private RectTransform settingsContentRt;
    private float settingsScrollY;

    private float SafeW { get { return W - safeM * 2f; } }
    private float SafeH { get { return H - safeB; } }
    private List<Card> Hand
    {
        get { return hands != null && hands.Count > 0 ? hands[0] : EmptyHand; }
    }
    private bool IsMyTurn
    {
        get { return state == "table" && phase == "my" && currentSeat == 0 && !trustee && !IsSpectatorView; }
    }

    // ------------------------------------------------------------ 启动
    private void Awake()
    {
        // 横屏双向自由翻：先设允许方向、最后设 AutoRotation
        // （Unity 官方示例顺序；游戏版实测翻岛右后翻不回左，
        //  原型同设置正常，差异在启动动画/重 Awake 时序，
        //  故 Start、启动动画结束、回前台、每次翻转后都重申，
        //  只重申双向允许，不指定某一边、不拿陀螺仪判方向）
        ApplyOrientation();
        // 锁帧：vSync 关掉 targetFrameRate 才真正生效（部分
        // 平台 vSync>0 时忽略 targetFrameRate）；原生锁 120
        // （ProMotion 上限），网页锁 60（浏览器 rAF 上限）。
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate =
            Application.platform == RuntimePlatform.WebGLPlayer ? 60 : 120;
        // 增量 GC：Mode 枚举只有 Enabled/Manual/Disabled，
        // 没有 Incremental（增量靠 PlayerSettings.gcIncremental
        // 在打包脚本里开，启动时生效）；这里只保证 GC 处于
        // Enabled，不被别处关掉。
        UnityEngine.Scripting.GarbageCollector.GCMode =
            UnityEngine.Scripting.GarbageCollector.Mode.Enabled;
        if (FindObjectOfType<AudioListener>() == null)
            gameObject.AddComponent<AudioListener>();

        font = Resources.Load<Font>("font");
        if (font == null)
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        roundedSprite = RoundedSprite(10f);
        circleSprite = MakeCircleSprite();
        cutSprite = MakeCutSprite();
        LoadSettings();
        ComputeSafe();

        var canvasGo = new GameObject("Canvas", typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(W, H);
        scaler.matchWidthOrHeight = 0.5f;
        if (FindObjectOfType<EventSystem>() == null)
            new GameObject("EventSystem", typeof(EventSystem),
                typeof(StandaloneInputModule));

        canvasRt = canvasGo.GetComponent<RectTransform>();
        homeLayer = MakeLayer(canvasGo.transform, "Home");
        tableLayer = MakeLayer(canvasGo.transform, "Table");
        tableBgLayer = MakeLayer(tableLayer, "TableBg");
        // 背景/手牌/气泡独立子画布（V1.8）：三层均无可点图形
        // （raycastTarget 全关，手牌点选走 InputUpdate 坐标判定），
        // 无 GraphicRaycaster 不吃点击、层级顺序不变；重建时
        // 只重排本层，不连带根 Canvas 全量重排。静态/操作层
        // 有按钮，子画布射线排序未经真机验证，不动。
        tableBgLayer.gameObject.AddComponent<Canvas>();
        tableStaticLayer = MakeLayer(tableLayer, "TableStatic");
        badgeAnimLayer = MakeLayer(tableLayer, "BadgeAnim");
        // 徽章呼吸动画独立子画布：金点/光晕 30Hz 改色缩放
        // 只重建本层，不连带根 Canvas 全量重建（FPS）。
        // 无 GraphicRaycaster：本层纯装饰不吃点击
        badgeAnimLayer.gameObject.AddComponent<Canvas>();
        handLayer = MakeLayer(tableLayer, "Hand");
        handLayer.gameObject.AddComponent<Canvas>(); // 见上：无可点图形
        actionLayer = MakeLayer(tableLayer, "Action");
        clockLayer = MakeLayer(tableLayer, "Clock");
        // 时钟/特效独立子画布：每帧动画只重建本层，
        // 不连带整张牌桌 Canvas（FPS 优化，层级顺序不变）
        clockLayer.gameObject.AddComponent<Canvas>();
        dealLayer = MakeLayer(tableLayer, "Deal");
        // 发牌层独立子画布（全平台）：飞牌每帧动只重建发牌层，
        // 不再连带整张牌桌 Canvas 重建（原仅网页版，原生发牌
        // 同样每帧连带静态/手牌层重排）。子画布继承排序、
        // 层级顺序不变；带 GraphicRaycaster 保证发牌拦截层
        // 照常吞点按（与网页版已验证路径同一套）。
        dealLayer.gameObject.AddComponent<Canvas>();
        dealLayer.gameObject.AddComponent<GraphicRaycaster>();
        bubbleLayer = MakeLayer(tableLayer, "Bubbles"); // 气泡在发牌之上
        bubbleLayer.gameObject.AddComponent<Canvas>(); // 纯装饰，无可点图形
        fxLayer = MakeLayer(tableLayer, "Fx");
        fxLayer.gameObject.AddComponent<Canvas>();
        panelLayer = MakeLayer(tableLayer, "Panel");
        overlayLayer = MakeLayer(canvasGo.transform, "Overlay");
        noticeLayer = MakeLayer(canvasGo.transform, "Notice");
        toastLayer = MakeLayer(canvasGo.transform, "Toast");
        tableLayer.gameObject.SetActive(false);

        // FPS（设置里开，左上角）
        fpsText = Label(toastLayer, "", 13, GoldLight, 52, 16, 96, 22,
            TextAnchor.MiddleLeft);
        fpsText.gameObject.SetActive(setFps);

        // Toast（快速局提示样式：位置/宽高在 ShowToast 按实测字宽定）
        toastRoot = new GameObject("Toast", typeof(RectTransform),
            typeof(CanvasGroup));
        toastRoot.transform.SetParent(toastLayer, false);
        toastGroup = toastRoot.GetComponent<CanvasGroup>();
        toastGroup.blocksRaycasts = false;
        Place(toastRoot, W / 2f, H * 0.30f, 200f, 40f);
        toastRoot.SetActive(false);

        string[] homeBgs = { "HomeBg1", "HomeBg2", "HomeBg4" };
        homeBgIdx = rng.Next(0, homeBgs.Length);
        // 牌池根节点：常驻隐藏，回收的牌挂这里不渲染
        var poolGo = new GameObject("CardPool");
        poolGo.transform.SetParent(transform, false);
        poolGo.SetActive(false);
        cardPoolRoot = poolGo.transform;
        BuildHome();
        StartCoroutine(PreloadAssets());
        LanInit();
        StartBgm();
        InitExtras(canvasGo.transform);
    }

    private void LoadSettings()
    {
        setBgm = PlayerPrefs.GetInt("set_bgm", 1) != 0;
        setSfx = PlayerPrefs.GetInt("set_sfx", 1) != 0;
        setVib = PlayerPrefs.GetInt("set_vib", 1) != 0;
        setFps = PlayerPrefs.GetInt("set_fps", 0) != 0;
        setScale = Mathf.Clamp(PlayerPrefs.GetFloat("set_scale", 100f), 70f, 130f);
        setBg = Mathf.Clamp(PlayerPrefs.GetInt("set_bg", 0), 0, 7);
        btnStyle = PlayerPrefs.GetString("set_btn_style", "guofeng");
        if (btnStyle != "guofeng" && btnStyle != "esport") btnStyle = "guofeng";
        setVolBgm = Mathf.Clamp(PlayerPrefs.GetFloat("set_vol_bgm", 100f), 0f, 100f);
        setVolSfx = Mathf.Clamp(PlayerPrefs.GetFloat("set_vol_sfx", 100f), 0f, 100f);
        setVolVoice = Mathf.Clamp(PlayerPrefs.GetFloat("set_vol_voice", 100f), 0f, 100f);
    }

    private void SaveSettings()
    {
        PlayerPrefs.SetInt("set_bgm", setBgm ? 1 : 0);
        PlayerPrefs.SetInt("set_sfx", setSfx ? 1 : 0);
        PlayerPrefs.SetInt("set_vib", setVib ? 1 : 0);
        PlayerPrefs.SetInt("set_fps", setFps ? 1 : 0);
        PlayerPrefs.SetFloat("set_scale", setScale);
        PlayerPrefs.SetInt("set_bg", setBg);
        PlayerPrefs.SetString("set_btn_style", btnStyle);
        PlayerPrefs.SetFloat("set_vol_bgm", setVolBgm);
        PlayerPrefs.SetFloat("set_vol_sfx", setVolSfx);
        PlayerPrefs.SetFloat("set_vol_voice", setVolVoice);
        PlayerPrefs.Save();
    }

    private static void ApplyOrientation()
    {
        Screen.autorotateToPortrait = false;
        Screen.autorotateToPortraitUpsideDown = false;
        Screen.autorotateToLandscapeLeft = true;
        Screen.autorotateToLandscapeRight = true;
        Screen.orientation = ScreenOrientation.AutoRotation;
    }

    private void Start()
    {
        ApplyOrientation();
        StartCoroutine(ReapplyAfterSplash());
    }

    private System.Collections.IEnumerator ReapplyAfterSplash()
    {
        while (!UnityEngine.Rendering.SplashScreen.isFinished)
            yield return null;
        ApplyOrientation();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (focused) ApplyOrientation();
    }

    private void StartBgm()
    {
        if (lanSound != null) lanSound.SetBgm(setBgm);
    }

    private void ComputeSafe()
    {
        lastScreenW = Screen.width;
        lastScreenH = Screen.height;
        lastSafeArea = Screen.safeArea;
        if (Screen.width <= 0 || Screen.height <= 0) { safeM = 0; safeB = 0; return; }
        float px = W / Screen.width;
        float py = H / Screen.height;
        float left = Screen.safeArea.x * px;
        float right = (Screen.width - Screen.safeArea.xMax) * px;
        safeM = Mathf.Clamp(Mathf.Max(left, right), 0f, 59f); // 左右对称（岛侧为准）
        safeB = Mathf.Clamp(Screen.safeArea.y * py, 0f, 34f);
    }

    // ------------------------------------------------------------ UI 基础件
    private Transform MakeLayer(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        Full(go);
        return go.transform;
    }

    private static void Full(GameObject go)
    {
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    // 中心定位：cx 为距左 x，cy 为距顶 y（Godot 坐标），父层须为全屏层或
    // 已 Place 的容器（容器内坐标以容器中心为原点、y 向下为正时另行换算）。
    private static void Place(GameObject go, float cx, float cy, float w, float h)
    {
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(w, h);
        rt.anchoredPosition = new Vector2(cx - W / 2f, H / 2f - cy);
    }

    // 容器内定位：dx/dy 相对容器中心，dy 向下为正
    private static void PlaceIn(GameObject go, float dx, float dy, float w, float h)
    {
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(w, h);
        rt.anchoredPosition = new Vector2(dx, -dy);
    }

    private void Clear(Transform layer)
    {
        for (int i = layer.childCount - 1; i >= 0; i--)
        {
            var child = layer.GetChild(i).gameObject;
            child.SetActive(false); // 立即不渲染/不吃点击，Destroy 是延迟的
            if (!RecycleCard(child)) Destroy(child);
        }
    }

    // 牌面/牌背回收进池：名字带视觉签名且无 Button 才收；
    // 重置发牌/偷看动画残留（旋转/缩放/CanvasGroup 透明），
    // 多余 CanvasGroup 销毁防逐局累积。池上限 192 张。
    private bool RecycleCard(GameObject go)
    {
        if (cardPoolRoot == null || cardPoolCount >= 192) return false;
        string name = go.name;
        if (!name.StartsWith("Card|") && !name.StartsWith("CardBack|"))
            return false;
        if (go.GetComponent<Button>() != null) return false;
        var rt = go.GetComponent<RectTransform>();
        rt.localScale = Vector3.one;
        rt.localRotation = Quaternion.identity;
        var groups = go.GetComponents<CanvasGroup>();
        for (int i = 0; i < groups.Length; i++)
        {
            groups[i].alpha = 1f;
            if (i > 0) Destroy(groups[i]);
        }
        go.transform.SetParent(cardPoolRoot, false);
        List<GameObject> list;
        if (!cardPool.TryGetValue(name, out list))
        {
            list = new List<GameObject>();
            cardPool[name] = list;
        }
        list.Add(go);
        cardPoolCount++;
        return true;
    }

    private GameObject TakePooledCard(string key, Transform parent,
        float cx, float cy, float cw, float ch)
    {
        List<GameObject> list;
        if (!cardPool.TryGetValue(key, out list) || list.Count == 0)
            return null;
        var go = list[list.Count - 1];
        list.RemoveAt(list.Count - 1);
        cardPoolCount--;
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, cw, ch);
        var rt = go.GetComponent<RectTransform>();
        rt.localScale = Vector3.one;
        rt.localRotation = Quaternion.identity;
        var group = go.GetComponent<CanvasGroup>();
        if (group != null) group.alpha = 1f;
        go.SetActive(true);
        return go;
    }

    // 预加载：首帧后逐帧暖缓存（大小王/头像/牌桌背景/首页
    // 背景/常用圆角/点数花色字宽），进牌桌与发牌时不再
    // 同步解码图片/生成精灵卡一帧。一帧一件，不抢首帧。
    private IEnumerator PreloadAssets()
    {
        yield return null;
        string[] texNames =
        {
            "joker_big", "joker_small", "avatar_self",
            "avatar_male1", "avatar_male2", "avatar_male3",
            "avatar_male4", "avatar_female1", "avatar_female2",
            "avatar_female3", "avatar_female4",
        };
        foreach (var n in texNames) { Tex(n); yield return null; }
        // 背景常驻管理：11 张背景各 1917×884，只常驻本次首页
        // 背景 + 当前牌桌背景两张；其余不预解码（原全预加载
        // 11 张常驻显存/内存）。设置页缩略图按需加载全部 8 张，
        // 关设置/进牌桌时 ReleaseUnusedBgTextures 释放非当前张，
        // 画质与显示不变（用到时 Tex 同步加载，单张解码一帧内）。
        string[] homeBgs = { "HomeBg1", "HomeBg2", "HomeBg4" };
        Tex(homeBgs[Mathf.Clamp(homeBgIdx, 0, 2)]);
        yield return null;
        Tex("TableBgOval" + (setBg + 1));
        yield return null;
        float[] radii = { 4f, 6f, 8f, 10f, 14f, 15.5f, 21f, 24f };
        foreach (var r in radii) { RoundedSprite(r); yield return null; }
        string[] glyphs =
            { "2", "3", "4", "5", "6", "7", "8", "9", "10",
              "J", "Q", "K", "A", "♠", "♥", "♣", "♦",
              "大王", "小王", "级", "配" };
        foreach (var g in glyphs) MeasureText(g, 20f);
    }

    private static Color WithA(Color c, float a)
    {
        c.a = a;
        return c;
    }



    private Color StyleFg()
    {
        return btnStyle == "esport"
            ? new Color(0.75f, 0.95f, 1.0f)
            : new Color(0.98f, 0.88f, 0.62f);
    }

    private Texture2D Tex(string name)
    {
        Texture2D t;
        if (!texCache.TryGetValue(name, out t))
        {
            t = Resources.Load<Texture2D>(name);
            texCache[name] = t;
        }
        return t;
    }

    // 背景常驻管理：只保留本次首页背景与当前牌桌背景常驻，
    // 其余背景纹理（设置页缩略图加载的 8 张等）卸载释放。
    // 调用时机须保证非当前背景已无在屏引用：设置浮层关闭后、
    // 进牌桌刷新背景时（设置打开期间缩略图在屏，不调用）。
    // 头像/王牌/emoji 等小图不释放（常驻复用、体积小）。
    private void ReleaseUnusedBgTextures()
    {
        string[] homeBgs = { "HomeBg1", "HomeBg2", "HomeBg4" };
        string keepHome = homeBgs[Mathf.Clamp(homeBgIdx, 0, 2)];
        string keepTable = "TableBgOval" + (setBg + 1);
        List<string> drop = null;
        foreach (var kv in texCache)
        {
            string n = kv.Key;
            bool isBg = n.StartsWith("HomeBg") ||
                n.StartsWith("TableBgOval");
            if (!isBg || n == keepHome || n == keepTable) continue;
            if (drop == null) drop = new List<string>();
            drop.Add(n);
        }
        if (drop == null) return;
        foreach (string n in drop)
        {
            Texture2D t = texCache[n];
            texCache.Remove(n);
            if (t != null) Resources.UnloadAsset(t);
        }
    }

    // 按半径分档的圆角 9-slice（Godot 各处半径不同：按钮10/信息框14/
    // 面板22-30/牌面~7，不能统一16）
    private Sprite RoundedSprite(float radius)
    {
        int key = Mathf.RoundToInt(radius * 2f);
        Sprite sp;
        if (roundedCache.TryGetValue(key, out sp)) return sp;
        const int size = 128;
        float r = Mathf.Clamp(radius, 0.5f, 60f);
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = Mathf.Max(Mathf.Abs(x - size / 2f + 0.5f) - (size / 2f - r * 2f), 0f);
            float dy = Mathf.Max(Mathf.Abs(y - size / 2f + 0.5f) - (size / 2f - r * 2f), 0f);
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float a = Mathf.Clamp01(r * 2f - d + 0.5f);
            px[y * size + x] = new Color(1f, 1f, 1f, a);
        }
        tex.SetPixels(px);
        tex.Apply();
        int border = Mathf.RoundToInt(r * 2f);
        sp = Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 200f, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
        roundedCache[key] = sp;
        return sp;
    }

    // 竖直渐变圆角图（照 Godot _grad_rect：顶/底色逐行 lerp，
    // alpha 含圆角形状；9-slice 边框 = 半径，中心拉伸）
    private Sprite GradRoundedSprite(Color top, Color bottom, float radius)
    {
        float r = Mathf.Clamp(radius, 0.5f, 60f);
        string key = "gr" + ColorUtility.ToHtmlStringRGBA(top) +
            ColorUtility.ToHtmlStringRGBA(bottom) + "_" +
            Mathf.RoundToInt(r * 2f);
        Sprite sp;
        if (gradCache.TryGetValue(key, out sp)) return sp;
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            Color col = Color.Lerp(bottom, top, y / (float)(size - 1));
            float baseA = col.a;
            for (int x = 0; x < size; x++)
            {
                float dx = Mathf.Max(Mathf.Abs(x - size / 2f + 0.5f) -
                    (size / 2f - r * 2f), 0f);
                float dy = Mathf.Max(Mathf.Abs(y - size / 2f + 0.5f) -
                    (size / 2f - r * 2f), 0f);
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                col.a = baseA * Mathf.Clamp01(r * 2f - d + 0.5f);
                px[y * size + x] = col;
            }
        }
        tex.SetPixels(px);
        tex.Apply();
        int border = Mathf.RoundToInt(r * 2f);
        sp = Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 200f, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
        gradCache[key] = sp;
        return sp;
    }

    // 竖直渐变斜切图（电竞芯：左上/右下切角 cut，渐变同上）
    private Sprite CutGradSprite(Color top, Color bottom, float cut)
    {
        float c = Mathf.Clamp(cut, 1f, 30f);
        string key = "cg" + ColorUtility.ToHtmlStringRGBA(top) +
            ColorUtility.ToHtmlStringRGBA(bottom) + "_" +
            Mathf.RoundToInt(c * 2f);
        Sprite sp;
        if (gradCache.TryGetValue(key, out sp)) return sp;
        const int size = 128;
        float ct = c * 2f; // 2x 超采样
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            Color col = Color.Lerp(bottom, top, y / (float)(size - 1));
            float baseA = col.a;
            for (int x = 0; x < size; x++)
            {
                float a = 1f;
                if (x < ct && size - 1 - y < ct)
                    a = Mathf.Clamp01((x + (size - 1 - y) - ct) / 1.414f + 0.5f);
                if (size - 1 - x < ct && y < ct)
                    a = Mathf.Clamp01(((size - 1 - x) + y - ct) / 1.414f + 0.5f);
                col.a = baseA * a;
                px[y * size + x] = col;
            }
        }
        tex.SetPixels(px);
        tex.Apply();
        int border = Mathf.RoundToInt(ct);
        sp = Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 200f, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
        gradCache[key] = sp;
        return sp;
    }

    // 圆角描边环（只有边、中心透明：半透明芯下不能垫实心边框图，
    // 否则边色透过芯把整行染成边色，如玻璃行/风格段未选态）
    private Sprite RoundedRingSprite(float radius, float thickness)
    {
        float r = Mathf.Clamp(radius, 0.5f, 60f);
        string key = "rr" + Mathf.RoundToInt(r * 2f) + "_" +
            Mathf.RoundToInt(thickness * 2f);
        Sprite sp;
        if (ringShapeCache.TryGetValue(key, out sp)) return sp;
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = Mathf.Max(Mathf.Abs(x - size / 2f + 0.5f) -
                (size / 2f - r * 2f), 0f);
            float dy = Mathf.Max(Mathf.Abs(y - size / 2f + 0.5f) -
                (size / 2f - r * 2f), 0f);
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float a = Mathf.Clamp01(r * 2f - d + 0.5f) -
                Mathf.Clamp01(r * 2f - thickness * 2f - d + 0.5f);
            px[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
        }
        tex.SetPixels(px);
        tex.Apply();
        int border = Mathf.RoundToInt(r * 2f);
        sp = Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 200f, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
        ringShapeCache[key] = sp;
        return sp;
    }

    // 斜切描边环（电竞段边，中心透明同上）
    private Sprite CutRingSprite(float cut, float thickness)
    {
        float c = Mathf.Clamp(cut, 1f, 30f);
        string key = "cr" + Mathf.RoundToInt(c * 2f) + "_" +
            Mathf.RoundToInt(thickness * 2f);
        Sprite sp;
        if (ringShapeCache.TryGetValue(key, out sp)) return sp;
        const int size = 128;
        float ct = c * 2f;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            // 到斜切边的有符号距离（左上/右下两条斜边取小者）
            float dTl = (x + (size - 1 - y) - ct) / 1.414f;
            float dBr = ((size - 1 - x) + y - ct) / 1.414f;
            float d = Mathf.Min(dTl, dBr);
            float a = Mathf.Clamp01(d + 0.5f) -
                Mathf.Clamp01(d - thickness * 2f + 0.5f);
            // 直边（上/右/下/左）同样留环
            float edge = Mathf.Min(Mathf.Min(x, size - 1 - x),
                Mathf.Min(y, size - 1 - y));
            a = Mathf.Max(a, Mathf.Clamp01(edge + 0.5f) -
                Mathf.Clamp01(edge - thickness * 2f + 0.5f));
            // 斜切外侧必须透明
            a *= Mathf.Clamp01(d + 0.5f);
            px[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
        }
        tex.SetPixels(px);
        tex.Apply();
        int border = Mathf.RoundToInt(ct);
        sp = Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 200f, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
        ringShapeCache[key] = sp;
        return sp;
    }

    // 电竞斜切角（左上/右下切14，9-slice 边框14）
    private Sprite MakeCutSprite()
    {
        const int size = 128;
        const float cut = 28f; // 2x 超采样
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float a = 1f;
            float tl = (cut - x) + (cut - (size - 1 - y)); // 左上三角
            if (x < cut && size - 1 - y < cut) a = Mathf.Clamp01((x + (size - 1 - y) - cut) / 1.414f + 0.5f);
            if (size - 1 - x < cut && y < cut) a = Mathf.Clamp01(((size - 1 - x) + y - cut) / 1.414f + 0.5f);
            px[y * size + x] = new Color(1f, 1f, 1f, a);
        }
        tex.SetPixels(px);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 200f, 0, SpriteMeshType.FullRect,
            new Vector4(cut, cut, cut, cut));
    }

    // 实测字宽（照 Godot _text_w），不再按字数估算。
    // 结果缓存：全量重建时同文本同字号反复测量
    // （徽章/按钮/折行），缓存免重复 RequestCharactersInTexture
    private readonly Dictionary<string, float> measureCache =
        new Dictionary<string, float>();
    private float MeasureText(string text, float size)
    {
        if (string.IsNullOrEmpty(text) || font == null) return 0f;
        string key = size.ToString("0.0") + "|" + text;
        float cached;
        if (measureCache.TryGetValue(key, out cached)) return cached;
        int fs = Mathf.Max(1, Mathf.RoundToInt(size * 2f));
        font.RequestCharactersInTexture(text, fs, FontStyle.Normal);
        float w = 0f;
        foreach (char ch in text) w += CharAdvance(ch, fs);
        w /= 2f;
        if (measureCache.Count >= 1024) measureCache.Clear();
        measureCache[key] = w;
        return w;
    }

    // 单字步进宽（2 倍字号像素）：折行增量累加用
    private float CharAdvance(char ch, int fs)
    {
        CharacterInfo ci;
        if (font.GetCharacterInfo(ch, out ci, fs, FontStyle.Normal))
            return ci.advance;
        return fs * 0.5f;
    }


    // 逐字折行（照 Godot _wrap：超宽才断行）。增量累加
    // 单字宽，O(n)；原逐字整串重测为 O(n^2)，长文本卡顿
    private List<string> WrapLines(string text, float size, float maxW)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;
        int fs = Mathf.Max(1, Mathf.RoundToInt(size * 2f));
        if (font != null)
            font.RequestCharactersInTexture(text, fs,
                FontStyle.Normal);
        var cur = new System.Text.StringBuilder();
        float curW = 0f;
        foreach (char ch in text)
        {
            float cw = font != null ? CharAdvance(ch, fs) / 2f
                : size * 0.5f;
            if (cur.Length > 0 && curW + cw > maxW)
            {
                lines.Add(cur.ToString());
                cur.Length = 0;
                curW = 0f;
            }
            cur.Append(ch);
            curW += cw;
        }
        if (cur.Length > 0) lines.Add(cur.ToString());
        return lines;
    }

    // 按实测宽截断加省略号（房名/昵称等长文本防溢出压按钮）
    private string TruncateToWidth(string text, float size, float maxW)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (MeasureText(text, size) <= maxW) return text;
        float ellW = MeasureText("…", size);
        int fs = Mathf.Max(1, Mathf.RoundToInt(size * 2f));
        if (font != null)
            font.RequestCharactersInTexture(text, fs,
                FontStyle.Normal);
        float w = 0f;
        int i = 0;
        for (; i < text.Length; i++)
        {
            float cw = font != null
                ? CharAdvance(text[i], fs) / 2f : size * 0.5f;
            if (w + cw + ellW > maxW) break;
            w += cw;
        }
        if (i == 0) return SafeFirstChar(text, "") + "…";
        if (char.IsHighSurrogate(text[i - 1])) i--;
        return text.Substring(0, i) + "…";
    }

    // 左对齐文字：leftX 为文字左边缘（照 Godot _text_left）
    private Text LabelLeft(Transform parent, string text, float size,
        Color color, float leftX, float cy)
    {
        float w = MeasureText(text, size);
        return Label(parent, text, size, color, leftX + w / 2f, cy,
            w + 4f, size * 1.5f, TextAnchor.MiddleLeft);
    }

    private Text LabelInLeft(Transform parent, string text, float size,
        Color color, float leftDx, float dy)
    {
        float w = MeasureText(text, size);
        return LabelIn(parent, text, size, color, leftDx + w / 2f, dy,
            w + 4f, size * 1.5f, TextAnchor.MiddleLeft);
    }

    // 金饰线（照 Godot _ornament：8 段渐变，flipped=左透右金）
    private void Ornament(Transform parent, float cx, float cy, float w,
        bool flipped)
    {
        const int bands = 8;
        for (int i = 0; i < bands; i++)
        {
            float t = i / (float)bands;
            float a = (flipped ? t : 1f - t) * 0.85f;
            Panel(parent, cx - w / 2f + w * t + w / bands / 2f, cy,
                w / bands + 0.5f, 1.5f, WithA(Gold, a), false);
        }
    }

    // 菱形图（牌背中央菱形/箭头，|x|+|y|<=1）
    private Sprite DiamondSprite()
    {
        if (diamondSprite != null) return diamondSprite;
        const int size = 96;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = Mathf.Abs(x - size / 2f + 0.5f) / (size / 2f);
            float dy = Mathf.Abs(y - size / 2f + 0.5f) / (size / 2f);
            px[y * size + x] = new Color(1f, 1f, 1f,
                Mathf.Clamp01((1f - dx - dy) * size / 2f + 0.5f));
        }
        tex.SetPixels(px);
        tex.Apply();
        diamondSprite = Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f);
        return diamondSprite;
    }

    // 信息框（照 Godot _info_panel 双风格）：级牌框/播报/首出/Toast 共用
    private void InfoPanelIn(Transform parent, float dx, float dy,
        float w, float h)
    {
        if (btnStyle == "esport")
        {
            var glow = PanelIn(parent, dx, dy, w + 7f, h + 7f,
                WithA(Neon, 0.22f), true, 14f);
            glow.sprite = cutSprite;
            glow.type = Image.Type.Sliced;
            var sh = PanelIn(parent, dx, dy + 3f, w, h,
                new Color(0f, 0f, 0f, 0.5f), true, 14f);
            sh.sprite = cutSprite;
            sh.type = Image.Type.Sliced;
            var edge = PanelIn(parent, dx, dy, w, h, Neon, true, 14f);
            edge.sprite = cutSprite;
            edge.type = Image.Type.Sliced;
            var core = PanelIn(parent, dx, dy, w - 3.6f, h - 3.6f,
                new Color(0.05f, 0.07f, 0.16f, 0.97f), true, 12f);
            core.sprite = cutSprite;
            core.type = Image.Type.Sliced;
            var acc = PanelIn(parent, dx + w / 2f - 8f, dy + h / 2f - 6f,
                14f, 2.2f, Neon, false);
            acc.transform.localRotation = Quaternion.Euler(0, 0, 45f);
        }
        else
        {
            PanelIn(parent, dx, dy + 3f, w, h,
                new Color(0f, 0f, 0f, 0.45f), true, 14f);
            GradPanelIn(parent, dx, dy, w, h, GoldLight, GoldDark, 14f);
            GradPanelIn(parent, dx, dy, w - 4f, h - 4f,
                new Color(0.07f, 0.38f, 0.28f, 0.96f),
                new Color(0.02f, 0.20f, 0.15f, 0.97f), 12f);
            var lineCol = new Color(0.98f, 0.82f, 0.45f, 0.55f);
            float lw = w - 10f, lh = h - 10f;
            PanelIn(parent, dx, dy - lh / 2f, lw, 1f, lineCol, false);
            PanelIn(parent, dx, dy + lh / 2f, lw, 1f, lineCol, false);
            PanelIn(parent, dx - lw / 2f, dy, 1f, lh, lineCol, false);
            PanelIn(parent, dx + lw / 2f, dy, 1f, lh, lineCol, false);
            var cc = new Color(0.98f, 0.82f, 0.45f, 0.9f);
            foreach (var cpos in new[] {
                new Vector2(dx - w / 2f + 9f, dy - h / 2f + 9f),
                new Vector2(dx + w / 2f - 9f, dy - h / 2f + 9f),
                new Vector2(dx - w / 2f + 9f, dy + h / 2f - 9f),
                new Vector2(dx + w / 2f - 9f, dy + h / 2f - 9f) })
            {
                var ring = PanelIn(parent, cpos.x, cpos.y, 9f, 9f, cc,
                    false);
                ring.sprite = RingSprite(5.8f / 9f);
                ring.type = Image.Type.Simple;
            }
        }
    }

    private void InfoPanelAt(Transform parent, float cx, float cy,
        float w, float h)
    {
        var go = new GameObject("InfoPanel", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        InfoPanelIn(go.transform, 0, 0, w, h);
    }

    // 设置行玻璃底（照 Godot _glass_row：白0.07 + 金边0.35，半径26）
    private void GlassRow(Transform parent, float cx, float cy, float w,
        float h)
    {
        Panel(parent, cx, cy, w, h, new Color(1f, 1f, 1f, 0.07f),
            true, false, 26f);
        var ring = Panel(parent, cx, cy, w, h,
            new Color(0.95f, 0.75f, 0.35f, 0.35f), true, false, 26f);
        ring.sprite = RoundedRingSprite(26f, 1f);
        ring.type = Image.Type.Sliced;
    }

    // 设置行金圈图标（照 Godot _settings_icon：r16 金圈 + 15 图标）
    private void SettingsIcon(Transform parent, float cx, float cy,
        string kind)
    {
        var fill = Panel(parent, cx, cy, 32f, 32f, WithA(Gold, 0.16f),
            true, false, 16f);
        fill.sprite = circleSprite;
        var ring = Panel(parent, cx, cy, 33f, 33f, WithA(Gold, 0.45f),
            false);
        ring.sprite = RingSprite(31f / 33f);
        ring.type = Image.Type.Simple;
        var holder = new GameObject("IconHolder", typeof(RectTransform));
        holder.transform.SetParent(parent, false);
        Place(holder, cx, cy, 15f, 15f);
        IconIn(holder.transform, kind, 0, 0, 15f, GoldLight);
    }

    // 滚动视图：内容宽 W 居中，子件仍可用 Place 绝对坐标
    // （内容顶边对应虚拟 y = H/2-contentH/2，调用方据此排版）
    private Transform MakeScrollView(Transform parent, float cx, float cy,
        float w, float h, float contentH)
    {
        var viewGo = new GameObject("ScrollView", typeof(RectTransform),
            typeof(Image), typeof(Mask), typeof(ScrollRect));
        viewGo.transform.SetParent(parent, false);
        Place(viewGo, cx, cy, w, h);
        var viewImg = viewGo.GetComponent<Image>();
        viewImg.color = Color.white;
        viewImg.raycastTarget = true;
        viewGo.GetComponent<Mask>().showMaskGraphic = false;
        var contentGo = new GameObject("Content", typeof(RectTransform));
        contentGo.transform.SetParent(viewGo.transform, false);
        var contentRt = contentGo.GetComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0.5f, 1f);
        contentRt.anchorMax = new Vector2(0.5f, 1f);
        contentRt.pivot = new Vector2(0.5f, 1f);
        contentRt.sizeDelta = new Vector2(W, contentH);
        // 内容宽 W 且子件用绝对坐标：视图不在屏幕中心时
        // 横向补偿 W/2-cx，否则子件整体右偏被右边截断
        contentRt.anchoredPosition = new Vector2(W / 2f - cx, 0f);
        var scroll = viewGo.GetComponent<ScrollRect>();
        scroll.content = contentRt;
        scroll.viewport = viewGo.GetComponent<RectTransform>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.inertia = false;
        scroll.scrollSensitivity = 46f;
        return contentGo.transform;
    }

    private Sprite MakeCircleSprite()
    {
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        float r = size / 2f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = x - r + 0.5f;
            float dy = y - r + 0.5f;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            px[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(r - d + 0.5f));
        }
        tex.SetPixels(px);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f);
    }

    private Image Panel(Transform parent, float cx, float cy, float w, float h,
        Color color, bool rounded = true, bool raycast = false, float radius = 14f)
    {
        var go = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        var img = go.GetComponent<Image>();
        img.sprite = rounded ? RoundedSprite(Mathf.Min(radius, h / 2f)) : null;
        img.type = rounded ? Image.Type.Sliced : Image.Type.Simple;
        img.color = color;
        img.raycastTarget = raycast;
        return img;
    }

    private Image PanelIn(Transform parent, float dx, float dy, float w, float h,
        Color color, bool rounded = true, float radius = 14f)
    {
        var go = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        PlaceIn(go, dx, dy, w, h);
        var img = go.GetComponent<Image>();
        img.sprite = rounded ? RoundedSprite(Mathf.Min(radius, h / 2f)) : null;
        img.type = rounded ? Image.Type.Sliced : Image.Type.Simple;
        img.color = color;
        img.raycastTarget = false;
        return img;
    }

    // 渐变面板（照 Godot _grad_rect 单层顶→底渐变，颜色烘进图）
    private Image GradPanel(Transform parent, float cx, float cy, float w, float h,
        Color top, Color bottom, float radius = 14f)
    {
        var go = new GameObject("GradPanel", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        var img = go.GetComponent<Image>();
        img.sprite = GradRoundedSprite(top, bottom,
            Mathf.Min(radius, h / 2f));
        img.type = Image.Type.Sliced;
        img.color = Color.white;
        img.raycastTarget = false;
        return img;
    }

    private Image GradPanelIn(Transform parent, float dx, float dy, float w, float h,
        Color top, Color bottom, float radius = 10f)
    {
        var go = new GameObject("GradPanel", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        PlaceIn(go, dx, dy, w, h);
        var img = go.GetComponent<Image>();
        img.sprite = GradRoundedSprite(top, bottom,
            Mathf.Min(radius, h / 2f));
        img.type = Image.Type.Sliced;
        img.color = Color.white;
        img.raycastTarget = false;
        return img;
    }

    private Text Label(Transform parent, string text, float size, Color color,
        float cx, float cy, float w, float h,
        TextAnchor align = TextAnchor.MiddleCenter, bool bold = false)
    {
        var go = new GameObject("Label", typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        return StyleText(go.GetComponent<Text>(), text, size, color, align, bold);
    }

    private Text LabelIn(Transform parent, string text, float size, Color color,
        float dx, float dy, float w, float h,
        TextAnchor align = TextAnchor.MiddleCenter, bool bold = false)
    {
        var go = new GameObject("Label", typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        PlaceIn(go, dx, dy, w, h);
        return StyleText(go.GetComponent<Text>(), text, size, color, align, bold);
    }

    private Text StyleText(Text t, string text, float size, Color color,
        TextAnchor align, bool bold)
    {
        // Godot 单字重无加粗、小数号：2x 字号 + 0.5 缩放实现小数号
        t.font = font;
        t.text = text;
        t.fontSize = Mathf.Max(1, Mathf.RoundToInt(size * 2f));
        t.color = color;
        t.alignment = align;
        t.fontStyle = FontStyle.Normal;
        var rt = t.GetComponent<RectTransform>();
        rt.sizeDelta = new Vector2(rt.sizeDelta.x * 2f, rt.sizeDelta.y * 2f);
        t.transform.localScale = new Vector3(0.5f, 0.5f, 1f);
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        return t;
    }

    // 游戏按钮（照 Godot _game_btn_preview 双风格）：
    // 国风=金渐变边内缩2+玉绿/朱红渐变芯+内细金线+云纹角+阴影，圆角10
    // 电竞=斜切角+霓虹/紫边+深色/蓝紫芯+accent线+发光
    // prominent=主按钮（朱红/蓝紫），dim=禁用灰绿/灰蓝
    private Button Btn(Transform parent, string label, float cx, float cy,
        float w, float h, bool prominent, float fontSize, Action onClick,
        bool enabled = true, string icon = null, bool dim = false,
        float iconSize = 0f, float iconDx = float.NaN,
        float textDxOverride = float.NaN, float alphaMul = 1f,
        bool clickableWhenDim = false, bool raycast = true)
    {
        bool esport = btnStyle == "esport";
        var go = new GameObject("Btn", typeof(RectTransform), typeof(Image),
            typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        var border = go.GetComponent<Image>();
        border.raycastTarget = raycast;
        float cut = Mathf.Min(14f, h * 0.32f); // Godot 电竞切角
        Color edge = esport
            ? (dim ? new Color(0.35f, 0.38f, 0.43f)
                : prominent ? new Color(0.72f, 0.30f, 1.0f) : Neon)
            : Gold;
        if (esport)
        {
            border.sprite = cutSprite;
            border.type = Image.Type.Sliced;
            border.pixelsPerUnitMultiplier = 14f / cut;
            border.color = edge;
        }
        else
        {
            // 国风外框金渐变（dim 也不变灰，照 _game_btn_preview）
            border.sprite = GradRoundedSprite(GoldLight, GoldDark,
                Mathf.Min(10f, h / 2f));
            border.type = Image.Type.Sliced;
            border.color = Color.white;
        }
        // 阴影/发光（垫在按钮下，偏移 y+3 向下）
        var sh = PanelIn(go.transform, 0, 3f, w, h,
            esport && prominent ? new Color(0.72f, 0.30f, 1.0f, 0.26f)
                : new Color(0f, 0f, 0f, 0.45f), true, 10f);
        if (esport)
        {
            sh.sprite = cutSprite;
            sh.type = Image.Type.Sliced;
            sh.pixelsPerUnitMultiplier = 14f / cut;
        }
        sh.transform.SetAsFirstSibling();
        // 芯
        float inset = esport ? 1.8f : 2f;
        Color coreTop, coreBot;
        if (dim)
        {
            coreTop = esport ? new Color(0.10f, 0.11f, 0.16f) : new Color(0.20f, 0.26f, 0.23f);
            coreBot = esport ? coreTop : new Color(0.11f, 0.15f, 0.13f);
        }
        else if (prominent)
        {
            coreTop = esport ? new Color(0.05f, 0.45f, 0.95f) : new Color(0.80f, 0.18f, 0.10f);
            coreBot = esport ? new Color(0.45f, 0.16f, 0.85f) : new Color(0.52f, 0.07f, 0.05f);
        }
        else
        {
            coreTop = esport ? EsportCore : new Color(0.07f, 0.38f, 0.28f);
            coreBot = esport ? EsportCore : new Color(0.02f, 0.20f, 0.15f);
        }
        var inner = GradPanelIn(go.transform, 0, 0, w - inset * 2f, h - inset * 2f,
            coreTop, coreBot, 8f);
        if (esport)
        {
            inner.sprite = CutGradSprite(coreTop, coreBot, cut - 1.8f);
            inner.type = Image.Type.Sliced;
        }
        if (!esport)
        {
            // 内细金线 + 云纹角（四角小弧用小圆环近似）
            var lineCol = new Color(0.98f, 0.82f, 0.45f, dim ? 0.35f : 0.65f);
            float lw = w - 10f, lh = h - 10f;
            PanelIn(go.transform, 0, -lh / 2f, lw, 1f, lineCol, false);
            PanelIn(go.transform, 0, lh / 2f, lw, 1f, lineCol, false);
            PanelIn(go.transform, -lw / 2f, 0, 1f, lh, lineCol, false);
            PanelIn(go.transform, lw / 2f, 0, 1f, lh, lineCol, false);
            var cc = new Color(0.98f, 0.82f, 0.45f, dim ? 0.4f : 0.9f);
            foreach (var cpos in new[] {
                new Vector2(-w / 2f + 9f, -h / 2f + 9f),
                new Vector2(w / 2f - 9f, -h / 2f + 9f),
                new Vector2(-w / 2f + 9f, h / 2f - 9f),
                new Vector2(w / 2f - 9f, h / 2f - 9f) })
            {
                var ring = PanelIn(go.transform, cpos.x, cpos.y, 9f, 9f, cc, false);
                ring.sprite = RingSprite(5.8f / 9f);
                ring.type = Image.Type.Simple;
            }
        }
        else
        {
            // 右下 accent 短线（照 Godot：(e.x-cut-10,e.y-1.8)-
            // (e.x-1.8,e.y-cut+8)，贴底边斜切）
            float ax1 = w / 2f - cut - 10f, ay1 = h / 2f - 1.8f;
            float ax2 = w / 2f - 1.8f, ay2 = h / 2f - cut + 8f;
            float alen = Mathf.Sqrt((ax2 - ax1) * (ax2 - ax1) +
                (ay2 - ay1) * (ay2 - ay1));
            var acc = PanelIn(go.transform, (ax1 + ax2) / 2f,
                (ay1 + ay2) / 2f, alen, 2.2f, edge, false);
            acc.transform.localRotation = Quaternion.Euler(0, 0,
                Mathf.Atan2(-(ay2 - ay1), ax2 - ax1) * Mathf.Rad2Deg);
        }
        Color fg = prominent
            ? (esport ? Color.white : new Color(1.0f, 0.93f, 0.78f))
            : StyleFg();
        if (dim || !enabled) fg = WithA(fg, 0.45f);
        float textDx = 0f;
        if (!string.IsNullOrEmpty(icon))
        {
            IconIn(go.transform, icon,
                float.IsNaN(iconDx) ? -w / 2f + 32f : iconDx, 0f,
                iconSize > 0f ? iconSize : Mathf.Min(27f, h * 0.5f), fg);
            textDx = float.IsNaN(textDxOverride) ? 16f : textDxOverride;
        }
        if (!string.IsNullOrEmpty(label))
            LabelIn(go.transform, label, fontSize, fg, textDx, 0,
                w - 8f - (icon != null ? 32f : 0f), h - 4f);
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = border;
        btn.transition = Selectable.Transition.None;
        btn.interactable = enabled && (!dim || clickableWhenDim);
        if (onClick != null) btn.onClick.AddListener(() => onClick());
        if (alphaMul < 0.999f)
            go.AddComponent<CanvasGroup>().alpha = alphaMul;
        go.AddComponent<PressScale>().Scale = 0.96f;
        return btn;
    }

    // NavyGold 按钮（照 Godot _navy_gold_btn，固定深蓝/金不跟随风格）：
    // 规则/联机/公告用。prominent=金渐变深字，普通=深蓝渐变金亮字
    private Button NavyBtn(Transform parent, string label, float cx, float cy,
        float w, float h, bool prominent, float fontSize, Action onClick,
        bool enabled = true, string icon = null)
    {
        var go = new GameObject("NavyBtn", typeof(RectTransform), typeof(Image),
            typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        var border = go.GetComponent<Image>();
        border.sprite = RoundedSprite(Mathf.Min(10f, h / 2f));
        border.type = Image.Type.Sliced;
        border.color = enabled ? Gold : new Color(0.35f, 0.38f, 0.43f, 0.7f);
        var sh = PanelIn(go.transform, 0, 2f, w, h,
            new Color(0f, 0f, 0f, 0.45f), true, 10f);
        sh.transform.SetAsFirstSibling();
        Color top = !enabled ? new Color(0.13f, 0.15f, 0.19f)
            : prominent ? GoldLight : NavyLight;
        Color bot = !enabled ? new Color(0.08f, 0.09f, 0.12f)
            : prominent ? GoldDark : Navy;
        GradPanelIn(go.transform, 0, 0, w - 2.4f, h - 2.4f, top, bot, 9f);
        Color fg = prominent ? new Color(0.25f, 0.15f, 0f) : GoldLight;
        if (!enabled) fg = WithA(Cream, 0.45f);
        float textDx = 0f;
        if (!string.IsNullOrEmpty(icon))
        {
            IconIn(go.transform, icon, -w / 2f + 28f, 0f,
                Mathf.Min(22f, h * 0.48f), fg);
            textDx = 14f;
        }
        if (!string.IsNullOrEmpty(label))
            LabelIn(go.transform, label, fontSize, fg, textDx, 0,
                w - 8f - (icon != null ? 28f : 0f), h - 4f);
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = border;
        btn.transition = Selectable.Transition.None;
        btn.interactable = enabled;
        if (onClick != null) btn.onClick.AddListener(() => onClick());
        go.AddComponent<PressScale>().Scale = 0.94f;
        return btn;
    }


    private readonly Dictionary<int, Sprite> ringCache =
        new Dictionary<int, Sprite>();

    // 圆环纹理（innerRatio=内半径/外半径），图标/特效火圈共用
    private Sprite RingSprite(float innerRatio)
    {
        int key = Mathf.RoundToInt(innerRatio * 1000f);
        Sprite sp;
        if (ringCache.TryGetValue(key, out sp)) return sp;
        const int size = 256;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        float r = size / 2f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x - r + 0.5f) / r;
            float dy = (y - r + 0.5f) / r;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float a = Mathf.Clamp01((1f - d) * r + 0.5f) *
                Mathf.Clamp01((d - innerRatio) * r + 0.5f);
            px[y * size + x] = new Color(1f, 1f, 1f, a);
        }
        tex.SetPixels(px);
        tex.Apply();
        sp = Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f);
        ringCache[key] = sp;
        return sp;
    }

    // wifi 纹理（照 Godot _icon wifi：3 道上弧 + 圆点，解析绘制，
    // 不再用实心圆叠遮罩）
    private Sprite globeSprite;
    private Sprite GlobeSprite()
    {
        if (globeSprite != null) return globeSprite;
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        float c = size / 2f, r = 56f, lw = 7f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = x + 0.5f - c, dy = y + 0.5f - c;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float a = 0f;
            // 外圈
            a = Mathf.Max(a, Mathf.Clamp01(lw / 2f - Mathf.Abs(d - r) + 0.5f));
            // 赤道横线
            if (Mathf.Abs(dx) < r)
                a = Mathf.Max(a, Mathf.Clamp01(lw / 2f - Mathf.Abs(dy) + 0.5f));
            // 竖椭圆经线：(dx/(r*0.45))^2+(dy/r)^2=1
            float e = Mathf.Sqrt((dx * dx) / (r * 0.45f * r * 0.45f)
                + (dy * dy) / (r * r));
            a = Mathf.Max(a, Mathf.Clamp01(lw / 2f - Mathf.Abs(e - 1f) * r * 0.45f + 0.5f));
            px[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
        }
        tex.SetPixels(px);
        tex.Apply();
        globeSprite = Sprite.Create(tex,
            new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        return globeSprite;
    }

    private Sprite WifiSprite()
    {
        if (wifiSprite != null) return wifiSprite;
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        float cy = 4.5f / 16f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x + 0.5f) / size - 0.5f;
            float dy = 0.5f - (y + 0.5f) / size - cy;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float a = 0f;
            if (d <= 1.6f / 16f) a = 1f;
            float ang = Mathf.Atan2(dy, dx);
            if (ang > -Mathf.PI * 0.78f && ang < -Mathf.PI * 0.22f)
                for (int i = 0; i < 3; i++)
                {
                    float rr = (3.5f + i * 3.2f) / 16f;
                    float half = 1.7f / 16f / 2f;
                    a = Mathf.Max(a, Mathf.Clamp01(
                        (half - Mathf.Abs(d - rr)) * size + 0.5f));
                }
            px[y * size + x] = new Color(1f, 1f, 1f, a);
        }
        tex.SetPixels(px);
        tex.Apply();
        wifiSprite = Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f);
        return wifiSprite;
    }

    // 图标内线段（局部坐标 dy 向下）
    private void IconBar(Transform t, float x1, float y1, float x2,
        float y2, float width, Color color)
    {
        float len = Mathf.Sqrt((x2 - x1) * (x2 - x1) +
            (y2 - y1) * (y2 - y1));
        var bar = PanelIn(t, (x1 + x2) / 2f, (y1 + y2) / 2f, len, width,
            color, true, width / 2f);
        bar.transform.localRotation = Quaternion.Euler(0, 0,
            Mathf.Atan2(-(y2 - y1), x2 - x1) * Mathf.Rad2Deg);
    }

    private void IconDisc(Transform t, float dx, float dy, float d,
        Color color)
    {
        var disc = PanelIn(t, dx, dy, d, d, color, true, d / 2f);
        disc.sprite = circleSprite;
    }

    private void IconRing(Transform t, float dx, float dy, float d,
        float thick, Color color)
    {
        var ring = PanelIn(t, dx, dy, d, d, color, false);
        ring.sprite = RingSprite(Mathf.Clamp01(1f - thick * 2f / d));
        ring.type = Image.Type.Simple;
    }

    // 图标内弧（角度照 Godot：y 向下，PI*1.5 为正上）
    private void IconArc(Transform t, float cx, float cy, float r,
        float a0, float a1, float width, Color color)
    {
        const int seg = 16;
        for (int i = 0; i < seg; i++)
        {
            float aa = Mathf.Lerp(a0, a1, i / (float)seg);
            float ab = Mathf.Lerp(a0, a1, (i + 1) / (float)seg);
            IconBar(t, cx + Mathf.Cos(aa) * r, cy + Mathf.Sin(aa) * r,
                cx + Mathf.Cos(ab) * r, cy + Mathf.Sin(ab) * r,
                width, color);
        }
    }

    private void IconFrame(Transform t, float cx, float cy, float w,
        float h, float width, Color color)
    {
        IconBar(t, cx - w / 2f, cy - h / 2f, cx + w / 2f, cy - h / 2f,
            width, color);
        IconBar(t, cx - w / 2f, cy + h / 2f, cx + w / 2f, cy + h / 2f,
            width, color);
        IconBar(t, cx - w / 2f, cy - h / 2f, cx - w / 2f, cy + h / 2f,
            width, color);
        IconBar(t, cx + w / 2f, cy - h / 2f, cx + w / 2f, cy + h / 2f,
            width, color);
    }

    // 图标（形状拼绘，照 Godot _btn_icon/_icon 的种类）
    private void IconIn(Transform parent, string kind, float dx, float dy,
        float size, Color color)
    {
        var root = new GameObject("Icon", typeof(RectTransform));
        root.transform.SetParent(parent, false);
        PlaceIn(root, dx, dy, size, size);
        var t = root.transform;
        float u = size / 24f;
        switch (kind)
        {
            case "cross":
            case "pass":
                foreach (float rot in new[] { 45f, -45f })
                {
                    var bar = PanelIn(t, 0, 0, size * 0.72f, 2.6f * u, color, true, 1.3f * u);
                    bar.transform.localRotation = Quaternion.Euler(0, 0, rot);
                }
                break;
            case "bulb":
            case "hint":
                var bulb = PanelIn(t, 0, -size * 0.10f, size * 0.62f, size * 0.62f, color, true, size * 0.31f);
                bulb.sprite = circleSprite;
                PanelIn(t, 0, size * 0.30f, size * 0.34f, 2.4f * u, color, false);
                PanelIn(t, 0, size * 0.42f, size * 0.26f, 2.4f * u, color, false);
                break;
            case "card":
            case "play":
                PanelIn(t, -size * 0.10f, 0, size * 0.52f, size * 0.74f, color, true, 3f * u);
                var arrow = PanelIn(t, size * 0.22f, size * 0.18f, size * 0.42f, 2.6f * u, color, true, 1.3f * u);
                arrow.transform.localRotation = Quaternion.Euler(0, 0, -35f);
                break;
            case "wifi":
            {
                var img = PanelIn(t, 0, 0, size, size, color, false);
                img.sprite = WifiSprite();
                img.type = Image.Type.Simple;
                break;
            }
            case "globe":
            {
                var img = PanelIn(t, 0, 0, size, size, color, false);
                img.sprite = GlobeSprite();
                img.type = Image.Type.Simple;
                break;
            }
            case "book":
                PanelIn(t, -size * 0.20f, 0, size * 0.38f, size * 0.72f, color, true, 2f * u);
                PanelIn(t, size * 0.20f, 0, size * 0.38f, size * 0.72f, WithA(color, 0.75f), true, 2f * u);
                break;
            case "gear":
                var gear = PanelIn(t, 0, 0, size * 0.78f, size * 0.78f, color, true, size * 0.39f);
                gear.sprite = circleSprite;
                for (int i = 0; i < 6; i++)
                {
                    var tooth = PanelIn(t, 0, 0, size * 0.98f, 3.4f * u, color, false);
                    tooth.transform.localRotation = Quaternion.Euler(0, 0, i * 30f);
                }
                var hub = PanelIn(t, 0, 0, size * 0.34f, size * 0.34f,
                    new Color(0.04f, 0.10f, 0.22f), true, size * 0.17f);
                hub.sprite = circleSprite;
                break;
            case "home":
            case "house":
                var roofL = PanelIn(t, -size * 0.22f, -size * 0.20f, size * 0.58f, 3f * u, color, true, 1.5f * u);
                roofL.transform.localRotation = Quaternion.Euler(0, 0, -38f);
                var roofR = PanelIn(t, size * 0.22f, -size * 0.20f, size * 0.58f, 3f * u, color, true, 1.5f * u);
                roofR.transform.localRotation = Quaternion.Euler(0, 0, 38f);
                PanelIn(t, 0, size * 0.16f, size * 0.58f, size * 0.52f, color, false);
                break;
            case "back":
                // 房门 + 右箭头：左侧门框，箭头从门内指向右侧
                IconFrame(t, -size * 0.18f, 0, size * 0.52f,
                    size * 0.78f, 3f * u, color);
                IconBar(t, -size * 0.05f, 0, size * 0.40f, 0,
                    3f * u, color);
                IconBar(t, size * 0.40f, 0, size * 0.20f,
                    -size * 0.22f, 3f * u, color);
                IconBar(t, size * 0.40f, 0, size * 0.20f,
                    size * 0.22f, 3f * u, color);
                break;
            case "restart":
            {
                float v = size / 16f;
                IconArc(t, 0, 0, 6.2f * v, Mathf.PI * 0.35f,
                    Mathf.PI * 2.05f, 2f * v, color);
                float tx = Mathf.Cos(Mathf.PI * 0.35f) * 6.2f * v;
                float ty = Mathf.Sin(Mathf.PI * 0.35f) * 6.2f * v;
                // 箭头三角三边（Godot tip 偏移点）
                IconBar(t, tx + 3.6f * v, ty - 0.6f * v,
                    tx - 0.8f * v, ty - 3.8f * v, 2.2f * v, color);
                IconBar(t, tx - 0.8f * v, ty - 3.8f * v,
                    tx - 0.6f * v, ty + 2.6f * v, 2.2f * v, color);
                IconBar(t, tx - 0.6f * v, ty + 2.6f * v,
                    tx + 3.6f * v, ty - 0.6f * v, 2.2f * v, color);
                break;
            }
            case "doc":
                PanelIn(t, 0, 0, size * 0.62f, size * 0.80f, color, true, 2f * u);
                PanelIn(t, 0, -size * 0.14f, size * 0.40f, 2.2f * u,
                    new Color(0.04f, 0.10f, 0.22f), false);
                PanelIn(t, 0, size * 0.04f, size * 0.40f, 2.2f * u,
                    new Color(0.04f, 0.10f, 0.22f), false);
                PanelIn(t, 0, size * 0.22f, size * 0.28f, 2.2f * u,
                    new Color(0.04f, 0.10f, 0.22f), false);
                break;
            case "speaker":
            {
                float v = size / 16f;
                // 喇叭体多边形近似：左柄 + 梯形锥（横条填充）
                PanelIn(t, -5f * v, 0, 4f * v, 5f * v, color, false);
                for (int i = 0; i < 13; i++)
                {
                    float yy = -6f * v + i * 1f * v;
                    float ay = Mathf.Abs(yy) / v;
                    float xl = ay <= 2.5f ? -3f
                        : -3f + (ay - 2.5f) * 1.25f;
                    PanelIn(t, (xl + 2f) / 2f * v, yy,
                        (2f - xl) * v, 1.05f * v, color, false);
                }
                for (int i = 0; i < 2; i++)
                    IconArc(t, 2.5f * v, 0, (3.5f + i * 3f) * v,
                        -Mathf.PI * 0.32f, Mathf.PI * 0.32f,
                        1.7f * v, color);
                break;
            }
            case "check":
                var c1 = PanelIn(t, -size * 0.16f, size * 0.10f, size * 0.42f, 3f * u, color, true, 1.5f * u);
                c1.transform.localRotation = Quaternion.Euler(0, 0, -45f);
                var c2 = PanelIn(t, size * 0.14f, -size * 0.06f, size * 0.68f, 3f * u, color, true, 1.5f * u);
                c2.transform.localRotation = Quaternion.Euler(0, 0, 45f);
                break;
            case "music":
            {
                float v = size / 16f;
                IconDisc(t, -3.5f * v, 5f * v, 6.4f * v, color);
                IconBar(t, -0.6f * v, 5f * v, -0.6f * v, -6f * v,
                    2f * v, color);
                var flag = PanelIn(t, 2.7f * v, -4.9f * v, 6.8f * v,
                    4.2f * v, color, false);
                flag.transform.localRotation =
                    Quaternion.Euler(0, 0, 17f);
                break;
            }
            case "speed":
            {
                float v = size / 16f;
                IconArc(t, 0, 2f * v, 7f * v, Mathf.PI * 1.05f,
                    Mathf.PI * 1.95f, 2f * v, color);
                IconBar(t, 0, 2f * v, 4.5f * v, -3.5f * v, 2f * v,
                    color);
                IconDisc(t, 0, 2f * v, 3.6f * v, color);
                break;
            }
            case "wave":
            {
                float v = size / 16f;
                float[] hs = { 4f, 9f, 13f, 9f, 4f };
                for (int i = 0; i < 5; i++)
                    IconBar(t, (i - 2f) * 3.4f * v, -hs[i] * v / 2f,
                        (i - 2f) * 3.4f * v, hs[i] * v / 2f, 2.2f * v,
                        color);
                break;
            }
            case "photo":
            {
                float v = size / 16f;
                IconFrame(t, 0, 0, 15f * v, 12f * v, 1.6f * v, color);
                IconDisc(t, -3.5f * v, -2.5f * v, 3.6f * v, color);
                float[,] pts = { { -7f, 5.5f }, { -1f, -1f },
                    { 3f, 2.5f }, { 5.5f, -0.5f }, { 7f, 5.5f } };
                for (int i = 0; i < 4; i++)
                    IconBar(t, pts[i, 0] * v, pts[i, 1] * v,
                        pts[i + 1, 0] * v, pts[i + 1, 1] * v, 2f * v,
                        color);
                break;
            }
            case "slider":
            {
                float v = size / 16f;
                IconBar(t, -7f * v, 0, 7f * v, 0, 2f * v, color);
                IconDisc(t, 2f * v, 0, 6.8f * v, color);
                break;
            }
            case "sparkle":
                LabelIn(t, "★", size, color, 0, 0, size, size);
                break;
            case "person":
            {
                float v = size / 16f;
                IconDisc(t, -3.4f * v, -3f * v, 6.4f * v, color);
                IconDisc(t, 3.4f * v, -3f * v, 6.4f * v, color);
                PanelIn(t, 0, 4.25f * v, 15f * v, 6.5f * v, color,
                    true, 3f * v);
                break;
            }
            case "stack":
            {
                float v = size / 16f;
                for (int i = 0; i < 3; i++)
                    IconFrame(t, (-1.5f + i * 1.6f) * v,
                        (-1f + i * 3.4f) * v, 9f * v, 12f * v,
                        1.5f * v, color);
                break;
            }
            case "sort":
            {
                float v = size / 16f;
                IconBar(t, -3f * v, -7f * v, -3f * v, 6f * v,
                    1.8f * v, color);
                IconBar(t, -6f * v, 2f * v, -3f * v, 7f * v,
                    1.8f * v, color);
                IconBar(t, 0, 2f * v, -3f * v, 7f * v, 1.8f * v,
                    color);
                IconBar(t, 3f * v, -6f * v, 3f * v, 7f * v,
                    1.8f * v, color);
                IconBar(t, 0, -2f * v, 3f * v, -7f * v, 1.8f * v,
                    color);
                IconBar(t, 6f * v, -2f * v, 3f * v, -7f * v,
                    1.8f * v, color);
                break;
            }
            case "gift":
            {
                float v = size / 16f;
                PanelIn(t, 0, 3f * v, 13f * v, 8f * v, color, true,
                    1.5f * v);
                PanelIn(t, 0, -2.75f * v, 15f * v, 3.5f * v, color,
                    true, 1.5f * v);
                IconBar(t, 0, -4.5f * v, 0, 7f * v, 1.8f * v,
                    new Color(0.04f, 0.10f, 0.22f, color.a));
                IconRing(t, -3f * v, -5.5f * v, 5.2f * v, 1.6f * v,
                    color);
                IconRing(t, 3f * v, -5.5f * v, 5.2f * v, 1.6f * v,
                    color);
                break;
            }
            case "chart":
            {
                float v = size / 16f;
                float[,] pts = { { -7f, 6f }, { -2f, 0f },
                    { 1f, 2.5f }, { 6.5f, -6f } };
                for (int i = 0; i < 3; i++)
                    IconBar(t, pts[i, 0] * v, pts[i, 1] * v,
                        pts[i + 1, 0] * v, pts[i + 1, 1] * v, 2f * v,
                        color);
                IconBar(t, 2.5f * v, -6.5f * v, 7.5f * v, -7f * v,
                    2f * v, color);
                IconBar(t, 7.5f * v, -7f * v, 7f * v, -2f * v,
                    2f * v, color);
                break;
            }
            case "wind":
            {
                float v = size / 16f;
                for (int i = 0; i < 3; i++)
                {
                    float yy = (i - 1f) * 4.6f * v;
                    float end = (4f - i * 1.6f) * v;
                    IconBar(t, -7f * v, yy, end, yy, 1.9f * v, color);
                    IconArc(t, end, yy - 1.8f * v, 1.8f * v,
                        -Mathf.PI * 0.5f, Mathf.PI * 0.9f, 1.7f * v,
                        color);
                }
                break;
            }
            case "hand":
            {
                float v = size / 16f;
                IconRing(t, 0, -1f * v, 9.2f * v, 1.8f * v, color);
                IconArc(t, 0, -1f * v, 7.2f * v, Mathf.PI * 1.15f,
                    Mathf.PI * 1.85f, 1.7f * v, color);
                IconBar(t, 0, 3.6f * v, 0, 7.5f * v, 2f * v, color);
                break;
            }
            case "alarm":
            {
                float v = size / 16f;
                IconRing(t, 0, 1.5f * v, 11.2f * v, 1.8f * v, color);
                IconBar(t, 0, 1.5f * v, 0, -2.2f * v, 1.6f * v,
                    color);
                IconBar(t, 0, 1.5f * v, 3f * v, 2.8f * v, 1.6f * v,
                    color);
                IconBar(t, -4.5f * v, -5.5f * v, -6.5f * v, -7.5f * v,
                    2f * v, color);
                IconBar(t, 4.5f * v, -5.5f * v, 6.5f * v, -7.5f * v,
                    2f * v, color);
                break;
            }
            default:
                LabelIn(t, kind, size * 0.8f, color, 0, 0, size, size);
                break;
        }
    }

    private Button CircleBtn(Transform parent, string label, float cx, float cy,
        float diameter, Color ring, Color core, Color fg, float fontSize,
        Action onClick, string icon = null)
    {
        var go = new GameObject("CircleBtn", typeof(RectTransform),
            typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, diameter, diameter);
        var img = go.GetComponent<Image>();
        img.sprite = circleSprite;
        img.color = ring;
        // 阴影
        var sh = PanelIn(go.transform, 0, 2f, diameter, diameter,
            new Color(0f, 0f, 0f, 0.40f), true, diameter / 2f);
        sh.sprite = circleSprite;
        sh.transform.SetAsFirstSibling();
        var innerGo = new GameObject("Core", typeof(RectTransform), typeof(Image));
        innerGo.transform.SetParent(go.transform, false);
        PlaceIn(innerGo, 0, 0, diameter - 6f, diameter - 6f);
        var inner = innerGo.GetComponent<Image>();
        inner.sprite = circleSprite;
        inner.color = core;
        inner.raycastTarget = false;
        if (!string.IsNullOrEmpty(icon))
            IconIn(go.transform, icon, 0, 0, diameter * 0.44f, fg);
        else if (!string.IsNullOrEmpty(label))
            LabelIn(go.transform, label, fontSize, fg, 0, 0, diameter, diameter);
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        if (onClick != null) btn.onClick.AddListener(() => onClick());
        go.AddComponent<PressScale>().Scale = 0.94f;
        return btn;
    }

    // 透明扩大命中区（视觉不变，照 Godot 按钮 rect 命中）
    private void HitButton(Transform parent, float cx, float cy,
        float w, float h, Action onClick)
    {
        var go = new GameObject("Hit", typeof(RectTransform),
            typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        var img = go.GetComponent<Image>();
        img.color = new Color(0f, 0f, 0f, 0f);
        img.raycastTarget = true;
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        if (onClick != null) btn.onClick.AddListener(() => onClick());
    }

    // 图片（fillCrop=按目标宽高比居中裁切铺满，照 Godot scaledToFill）
    private RawImage TexImage(Transform parent, Texture2D tex, float cx,
        float cy, float w, float h, bool fillCrop = false)
    {
        var go = new GameObject("Tex", typeof(RectTransform), typeof(RawImage));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        var raw = go.GetComponent<RawImage>();
        raw.texture = tex;
        raw.raycastTarget = false;
        if (fillCrop && tex != null && tex.height > 0)
        {
            float texAspect = (float)tex.width / tex.height;
            float dstAspect = w / h;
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
        return raw;
    }


    // 圆形头像：金环 + Mask 圆裁
    private void Avatar(Transform parent, string key, float cx, float cy,
        float diameter, bool highlight)
    {
        float ringThick = highlight ? 3f : 1.4f;
        var ringGo = new GameObject("AvatarRing", typeof(RectTransform),
            typeof(Image));
        ringGo.transform.SetParent(parent, false);
        Place(ringGo, cx, cy, diameter + ringThick * 2f,
            diameter + ringThick * 2f);
        var ring = ringGo.GetComponent<Image>();
        ring.sprite = circleSprite;
        ring.color = highlight ? GoldLight : WithA(Gold, 0.6f);
        ring.raycastTarget = false;

        var maskGo = new GameObject("AvatarMask", typeof(RectTransform),
            typeof(Image), typeof(Mask));
        maskGo.transform.SetParent(parent, false);
        Place(maskGo, cx, cy, diameter, diameter);
        var maskImg = maskGo.GetComponent<Image>();
        maskImg.sprite = circleSprite;
        maskImg.raycastTarget = false;
        maskGo.GetComponent<Mask>().showMaskGraphic = false;
        var tex = Tex("avatar_" + key);
        if (tex != null)
        {
            var rawGo = new GameObject("Avatar", typeof(RectTransform),
                typeof(RawImage));
            rawGo.transform.SetParent(maskGo.transform, false);
            PlaceIn(rawGo, 0, 0, diameter, diameter);
            var raw = rawGo.GetComponent<RawImage>();
            raw.texture = tex;
            raw.raycastTarget = false;
        }
        else
        {
            PanelIn(maskGo.transform, 0, 0, diameter, diameter, NavyLight);
        }
    }

    // 小弹窗（Toast）：双风格跟随设置——国风玉绿金边胶囊 /
    // 电竞霓虹切角发光；上方居中约三成高处，不挡对家头像与右上按钮，
    // 牌桌/大厅/首页通用。弹出动画在 Update 里驱动（上浮+放大+淡入，
    // 消失前淡出）。
    private void ShowToast(string text)
    {
        bool esport = btnStyle == "esport";
        // 长文本折行（最多 3 行，超出截断加省略号），
        // 不再单行溢出胶囊/屏幕
        float maxTextW = W - 160f - 58f;
        var toastLines = WrapLines(text, 15f, maxTextW);
        if (toastLines.Count > 3)
        {
            toastLines.RemoveRange(3, toastLines.Count - 3);
            toastLines[2] = TruncateToWidth(
                toastLines[2] + "…", 15f, maxTextW);
        }
        string shown = string.Join("\n", toastLines.ToArray());
        float textW = 0f;
        foreach (string ln in toastLines)
            textW = Mathf.Max(textW, MeasureText(ln, 15f));
        float h = 40f + Mathf.Max(0, toastLines.Count - 1) * 20f;
        float w = Mathf.Clamp(textW + 58f, 120f, W - 160f);
        toastCx = W / 2f;
        // 联机入口页标题/昵称/列表标题在上方三成处，提示条
        // 下移到 176 不压标题；牌桌/房间页仍在对家下方
        toastCy = overlay == "lan" && lan != null
            && lan.State == "idle" ? 176f : H * 0.30f;
        toastW = w;
        toastH = h;
        // 层级提到所有弹窗之上（Extras 等后建层可能盖住 Toast）
        if (toastLayer != null) toastLayer.SetAsLastSibling();
        Place(toastRoot, toastCx, toastCy - 8f, w, h);
        Clear(toastRoot.transform);
        if (esport)
        {
            // 发光层 + 阴影 + 霓虹切角边 + 深色芯
            var glow = PanelIn(toastRoot.transform, 0, 0, w + 10f,
                h + 10f, WithA(Neon, 0.28f), true, 14f);
            glow.sprite = cutSprite;
            glow.type = Image.Type.Sliced;
            var sh = PanelIn(toastRoot.transform, 0, 4f, w, h,
                new Color(0f, 0f, 0f, 0.55f), true, 14f);
            sh.sprite = cutSprite;
            sh.type = Image.Type.Sliced;
            var edge = PanelIn(toastRoot.transform, 0, 0, w, h,
                Neon, true, 14f);
            edge.sprite = cutSprite;
            edge.type = Image.Type.Sliced;
            var core = PanelIn(toastRoot.transform, 0, 0, w - 3f,
                h - 3f, WithA(EsportCore, 0.94f), true, 12f);
            core.sprite = cutSprite;
            core.type = Image.Type.Sliced;
        }
        else
        {
            // 阴影 + 金渐变胶囊边 + 玉绿渐变芯 + 内细金线
            float rad = Mathf.Min(h / 2f, 20f); // 多行时不超圆
            PanelIn(toastRoot.transform, 0, 4f, w, h,
                new Color(0f, 0f, 0f, 0.50f), true, rad);
            GradPanelIn(toastRoot.transform, 0, 0, w, h,
                GoldLight, GoldDark, rad);
            GradPanelIn(toastRoot.transform, 0, 0, w - 3f, h - 3f,
                new Color(0.07f, 0.38f, 0.28f, 0.94f),
                new Color(0.02f, 0.20f, 0.15f, 0.95f),
                Mathf.Min((h - 3f) / 2f, 18.5f));
            var ring = PanelIn(toastRoot.transform, 0, 0, w - 9f,
                h - 9f, new Color(0.98f, 0.82f, 0.45f, 0.40f),
                true, Mathf.Min((h - 9f) / 2f, 15.5f));
            ring.sprite = RoundedRingSprite(
                Mathf.Min((h - 9f) / 2f, 15.5f), 1f);
            ring.type = Image.Type.Sliced;
        }
        // 状态圆点（电竞带发光底）
        float dotX = Mathf.Max(-textW / 2f - 4f, -w / 2f + 18f);
        if (esport)
        {
            var dg = PanelIn(toastRoot.transform, dotX, 0, 15f, 15f,
                WithA(Neon, 0.35f), false);
            dg.sprite = circleSprite;
        }
        var dot = PanelIn(toastRoot.transform, dotX, 0, 8f, 8f,
            esport ? Neon : GoldLight, false);
        dot.sprite = circleSprite;
        LabelIn(toastRoot.transform, shown, 15f,
            esport ? new Color(0.87f, 0.96f, 1.0f) : GoldLight,
            8f, 0, w - 44f, h - 6f);
        toastRoot.transform.localScale = new Vector3(0.96f, 0.96f, 1f);
        if (toastGroup != null) toastGroup.alpha = 0f;
        toastRoot.SetActive(true);
        toastShownAt = time;
        // 时长按字数/行数：短提示不拖、长错误读得完。
        // 约每字 0.055 秒 + 每多一行 0.5 秒，夹在 1.8–4.5 秒
        float toastDur = Mathf.Clamp(
            1.55f + shown.Length * 0.055f
                + Mathf.Max(0, toastLines.Count - 1) * 0.5f,
            1.8f, 4.5f);
        toastUntil = time + toastDur;
    }

    // ------------------------------------------------------------ 牌面
    // 照 main.gd _draw_card：白面金边、左上角点数+花色、中央大花色、
    // 级牌/逢人配角标；大小王整图 + 左上角标注胶囊。
    private GameObject CardView(Transform parent, Card card, float cx, float cy,
        float cw, bool selected, bool dimmed, Action onClick = null,
        bool showBadge = true)
    {
        float ch = cw * 1.42f;
        float radius = Mathf.Max(4f, cw * 0.12f);
        // 对象池：签名含角标级牌（级牌变了角标不同），
        // 牌宽量化到 0.01，同签名子树逐像素一致可直接复用
        string poolKey = null;
        if (onClick == null)
        {
            poolKey = "Card|" + card.Rank + "|" + card.Suit + "|" +
                (selected ? 1 : 0) + (dimmed ? 1 : 0) +
                (showBadge ? 1 : 0) + "|" + roundLevel + "|" +
                Mathf.RoundToInt(cw * 100f);
            var pooled = TakePooledCard(poolKey, parent, cx, cy, cw, ch);
            if (pooled != null)
            {
                // 启动页曾把王牌描边改金，复用前按签名恢复
                pooled.GetComponent<Image>().color = selected ? Gold
                    : new Color(GoldDark.r, GoldDark.g, GoldDark.b,
                        0.38f);
                return pooled;
            }
        }
        var go = new GameObject(poolKey ?? "Card",
            typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, cw, ch);
        var border = go.GetComponent<Image>();
        border.sprite = RoundedSprite(radius);
        border.type = Image.Type.Sliced;
        // 描边：选中 2.4 金 / 普通 0.8 金褐 alpha0.38（根图露边即描边）
        float inset = selected ? 2.4f : 0.8f;
        border.color = selected ? Gold
            : new Color(GoldDark.r, GoldDark.g, GoldDark.b, 0.38f);
        border.raycastTarget = onClick != null;
        if (onClick != null)
        {
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = border;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() => onClick());
        }
        // 阴影（选中金0.65 / 普通深蓝0.35，偏移 y+2）
        var shadow = PanelIn(go.transform, 0, 2f, cw, ch,
            selected ? WithA(Gold, 0.65f) : WithA(NavyDeep, 0.35f),
            true, radius);
        shadow.transform.SetAsFirstSibling();

        bool joker = card.Rank == "大王" || card.Rank == "小王";
        if (joker)
        {
            var tex = Tex(card.Rank == "大王" ? "joker_big" : "joker_small");
            if (tex != null)
            {
                // 圆角裁切 + scaledToFill（Mask + uvRect 居中裁）
                float iw = cw - inset * 2f, ih = ch - inset * 2f;
                var maskGo = new GameObject("JokerMask",
                    typeof(RectTransform), typeof(Image), typeof(Mask));
                maskGo.transform.SetParent(go.transform, false);
                PlaceIn(maskGo, 0, 0, iw, ih);
                var maskImg = maskGo.GetComponent<Image>();
                maskImg.sprite = RoundedSprite(Mathf.Max(2f, radius - inset));
                maskImg.type = Image.Type.Sliced;
                maskImg.raycastTarget = false;
                maskGo.GetComponent<Mask>().showMaskGraphic = false;
                var rawGo = new GameObject("Joker", typeof(RectTransform),
                    typeof(RawImage));
                rawGo.transform.SetParent(maskGo.transform, false);
                PlaceIn(rawGo, 0, 0, iw, ih);
                var raw = rawGo.GetComponent<RawImage>();
                raw.texture = tex;
                raw.raycastTarget = false;
                if (tex.height > 0)
                {
                    float texAspect = (float)tex.width / tex.height;
                    float dstAspect = iw / ih;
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
                if (dimmed) raw.color = new Color(0.84f, 0.84f, 0.87f);
            }
            float fs = Mathf.Max(8f, cw * 0.19f);
            float lw = MeasureText(card.Rank, fs) + 8f;
            float lh = fs * 1.25f + 2f;
            float lx = -cw / 2f + cw * 0.05f + lw / 2f;
            float ly = -ch / 2f + cw * 0.05f + lh / 2f;
            PanelIn(go.transform, lx, ly, lw, lh,
                card.Rank == "大王" ? Gold : new Color(1f, 1f, 1f, 0.7f),
                true, lh / 2f);
            PanelIn(go.transform, lx, ly, lw - 1.6f, lh - 1.6f,
                new Color(0f, 0f, 0f, 0.62f), true, lh / 2f);
            LabelIn(go.transform, card.Rank, fs,
                card.Rank == "大王" ? GoldLight : Color.white,
                lx, ly, lw, lh);
            return go;
        }

        // 渐变白面（上白下米，dimmed 上灰下深灰）
        GradPanelIn(go.transform, 0, 0, cw - inset * 2f, ch - inset * 2f,
            dimmed ? new Color(0.82f, 0.82f, 0.84f) : Color.white,
            dimmed ? new Color(0.70f, 0.70f, 0.72f)
                : new Color(0.96f, 0.94f, 0.88f),
            Mathf.Max(2f, radius - inset));

        Color ink = (card.Suit == "♥" || card.Suit == "♦") ? CardRed : CardBlack;
        if (dimmed) ink = Color.Lerp(ink, new Color(0.45f, 0.45f, 0.48f), 0.55f);
        float rankFs = cw * 0.34f;
        float suitFs = cw * 0.30f;
        // 点数/花色左对齐（左缘 = -cw/2+0.09cw，按实测字宽定位）
        float rankW = MeasureText(card.Rank, rankFs);
        LabelIn(go.transform, card.Rank, rankFs, ink,
            -cw / 2f + cw * 0.09f + rankW / 2f,
            -ch / 2f + cw * 0.05f + rankFs * 0.58f, rankW + 4f, rankFs * 1.2f);
        float suitW = MeasureText(card.Suit, suitFs);
        LabelIn(go.transform, card.Suit, suitFs, ink,
            -cw / 2f + cw * 0.09f + suitW / 2f,
            -ch / 2f + cw * 0.05f + rankFs * 1.16f - cw * 0.04f + suitFs * 0.5f,
            suitW + 4f, suitFs * 1.2f);
        LabelIn(go.transform, card.Suit, cw * 0.62f,
            WithA(ink, 0.92f), cw * 0.10f, ch * 0.16f, cw, cw);

        // 级牌/逢人配角标（金渐变 + 金褐描边，字号 0.20w，58 宽时 11.6）
        if (showBadge && card.Rank == GuandanEngine.RankText(roundLevel))
        {
            string badge = card.Suit == "♥" ? "配" : "级";
            float bfs = Mathf.Max(8f, cw * 0.20f);
            float bw = MeasureText(badge, bfs) + 8f;
            float bh = bfs * 1.25f + 2f;
            float bx = cw / 2f - cw * 0.05f - bw / 2f;
            float by = -ch / 2f + cw * 0.05f + bh / 2f;
            PanelIn(go.transform, bx, by, bw, bh, GoldDark, true, bh / 2f);
            GradPanelIn(go.transform, bx, by, bw - 1.6f, bh - 1.6f,
                GoldLight, GoldDark, bh / 2f);
            LabelIn(go.transform, badge, bfs,
                new Color(0.30f, 0.18f, 0f), bx, by, bw, bh);
        }
        return go;
    }

    // 牌背：白边框 + 亮宝蓝面板 + 金菱形（main.gd _draw_card_back）
    private GameObject CardBack(Transform parent, float cx, float cy, float cw)
    {
        float ch = cw * 1.42f;
        float radius = Mathf.Max(3f, cw * 0.12f);
        string poolKey = "CardBack|" + Mathf.RoundToInt(cw * 100f);
        var pooled = TakePooledCard(poolKey, parent, cx, cy, cw, ch);
        if (pooled != null) return pooled;
        var go = new GameObject(poolKey,
            typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, cw, ch);
        var border = go.GetComponent<Image>();
        border.sprite = RoundedSprite(radius);
        border.type = Image.Type.Sliced;
        border.color = Gold; // 外金边 1.4
        border.raycastTarget = false;
        var shadow = PanelIn(go.transform, 0, 1.5f, cw, ch,
            WithA(Navy, 0.30f), true, radius);
        shadow.transform.SetAsFirstSibling();
        PanelIn(go.transform, 0, 0, cw - 2.8f, ch - 2.8f,
            new Color(0.98f, 0.96f, 0.90f), true, radius - 1.4f);
        // 内金边 + 蓝渐变芯（内缩 0.07w）
        float iw = cw - cw * 0.14f, ih = ch - cw * 0.14f;
        float ir = Mathf.Max(2f, cw * 0.08f);
        PanelIn(go.transform, 0, 0, iw + 2.4f, ih + 2.4f, Gold, true, ir + 1.2f);
        GradPanelIn(go.transform, 0, 0, iw, ih,
            new Color(0.18f, 0.36f, 0.68f), new Color(0.10f, 0.22f, 0.50f),
            ir);
        // 中央金菱形（d=0.17w，高 1.35d 半轴）
        float d = cw * 0.17f;
        var dia = PanelIn(go.transform, 0, 0, d * 2f, d * 2.7f, GoldLight,
            false);
        dia.sprite = DiamondSprite();
        dia.type = Image.Type.Simple;
        return go;
    }

    // ------------------------------------------------------------ 首页
    // 照 main.gd _draw_home：人物占左半屏，标题+模式卡在右半屏（cx=wp*0.735）
    private void BuildHome()
    {
        state = "home";
        overlay = "";
        ResetOverlayState();
        Clear(overlayLayer);
        // 重建前保存漂浮牌当前位置/角度（只初始化一次，不重新洗牌）
        if (floatInit && floatCards.Count == 9)
        {
            floatSavedPos.Clear();
            floatSavedRot.Clear();
            foreach (var rt in floatCards)
            {
                if (rt == null)
                {
                    floatSavedPos.Add(Vector2.zero);
                    floatSavedRot.Add(0f);
                    continue;
                }
                floatSavedPos.Add(new Vector2(
                    rt.anchoredPosition.x + W / 2f,
                    H / 2f - rt.anchoredPosition.y));
                floatSavedRot.Add(rt.localEulerAngles.z);
            }
        }
        Clear(homeLayer);
        homeLayer.gameObject.SetActive(true);
        tableLayer.gameObject.SetActive(false);
        floatCards.Clear();
        // floatVel 保留（速度不重置）；首次初始化时在下方填充

        string[] homeBgs = { "HomeBg1", "HomeBg2", "HomeBg4" };
        var bgTex = Tex(homeBgs[Mathf.Clamp(homeBgIdx, 0, 2)]);
        if (bgTex != null)
            TexImage(homeLayer, bgTex, W / 2f, H / 2f, W, H, false);
        else
            GradPanel(homeLayer, W / 2f, H / 2f, W, H, NavyLight, NavyDeep, 0f);

        float cxr = W * 0.735f;
        float titleH = 62f + 6f + 17f;
        float modeH = 72f;
        float lanH = 41f;
        float smallH = 39f;
        float total = titleH + modeH * 2f + lanH + smallH + 40f;
        float y = Mathf.Max(46f, (SafeH - total) / 2f);

        // 标题三层：黑0.55@y+34 / 金0.45@y+33 / 黑0.75影+GoldLight@y+31
        Label(homeLayer, "一起来掼蛋", 52f, new Color(0f, 0f, 0f, 0.55f),
            cxr, y + 34f, 420, 64);
        Label(homeLayer, "一起来掼蛋", 52f, WithA(Gold, 0.45f),
            cxr, y + 33f, 420, 64);
        Label(homeLayer, "一起来掼蛋", 52f, new Color(0f, 0f, 0f, 0.75f),
            cxr, y + 34f, 420, 64);
        Label(homeLayer, "一起来掼蛋", 52f, GoldLight,
            cxr, y + 31f, 420, 64);
        // 副标题 + 左右 64x1.5 金饰线 + 黑影
        string sub = "◆ 两副牌 · 逢人配 · 升级打 A ◆";
        float subY = y + 62f + 6f + 8.5f;
        float subW = MeasureText(sub, 14f);
        Ornament(homeLayer, cxr - subW / 2f - 10f - 32f, subY, 64f, true);
        Label(homeLayer, sub, 14f, new Color(0f, 0f, 0f, 0.65f),
            cxr, subY + 1f, 420, 20);
        Label(homeLayer, sub, 14f, WithA(Cream, 0.95f),
            cxr, subY, 420, 20);
        Ornament(homeLayer, cxr + subW / 2f + 10f + 32f, subY, 64f, false);
        y += titleH + 10f;

        float bw = Mathf.Min(360f, W * 0.40f);
        ModeCard(cxr, y + modeH / 2f, bw, modeH, "轻松短局", "快速开始",
            "只打一副牌 · 打完立即结算", false, () => { ClickHaptic(); StartGame("quick"); });
        y += modeH + 10f;
        ModeCard(cxr, y + modeH / 2f, bw, modeH, "经典长局", "完整对局",
            "升级打 A · 进贡还贡，一路打到过 A", true, () => { ClickHaptic(); StartGame("full"); });
        y += modeH + 10f;

        // 联机行：在线联机（左）+ 局域网联机（右）并排，高41，
        // 总宽与模式卡一致；网页版不支持联机：换下载 App 提示
        {
            bool web = IsWebExtras();
            float gap = 10f;
            float halfW = (bw - gap) / 2f;
            Color fg = StyleFg();
            if (web)
            {
                // 网页版：在线联机（左）+ 下载 App（右，局域网网页做不了）
                var onlineBtnW = Btn(homeLayer, "",
                    cxr - halfW / 2f - gap / 2f, y + lanH / 2f,
                    halfW, lanH, false, 19f, () =>
                    {
                        ClickHaptic();
                        OnlineOpenLobby();
                    });
                IconIn(onlineBtnW.transform, "globe",
                    -halfW / 2f + 40f, 0f, 19f, fg);
                LabelInLeft(onlineBtnW.transform, "在线联机", 19f, fg,
                    -halfW / 2f + 58f, 0f);
                var dlBtn = Btn(homeLayer, "",
                    cxr + halfW / 2f + gap / 2f, y + lanH / 2f,
                    halfW, lanH, false, 19f, () =>
                    {
                        ClickHaptic();
                        OpenExternalUrl(
                            "https://github.com/qianboss1337/guan-dan-unity/releases/latest");
                    });
                IconIn(dlBtn.transform, "wifi",
                    -halfW / 2f + 40f, 0f, 19f, fg);
                LabelInLeft(dlBtn.transform, "下载 App", 19f, fg,
                    -halfW / 2f + 58f, 0f);
            }
            else
            {
            // 在线联机（服务器房间转发，跨网络）
            var onlineBtn = Btn(homeLayer, "", cxr - halfW / 2f - gap / 2f,
                y + lanH / 2f, halfW, lanH, false, 19f, () =>
                {
                    ClickHaptic();
                    if (web)
                        OpenExternalUrl(
                            "https://github.com/qianboss1337/guan-dan-unity/releases/latest");
                    else
                        OnlineOpenLobby();
                });
            IconIn(onlineBtn.transform, "globe",
                -halfW / 2f + 40f, 0f, 19f, fg);
            LabelInLeft(onlineBtn.transform,
                "在线联机", 19f, fg,
                -halfW / 2f + 58f, 0f);
            // 局域网联机
            var lanBtn = Btn(homeLayer, "", cxr + halfW / 2f + gap / 2f,
                y + lanH / 2f, halfW, lanH, false, 19f, () =>
                {
                    ClickHaptic();
                    if (web)
                        OpenExternalUrl(
                            "https://github.com/qianboss1337/guan-dan-unity/releases/latest");
                    else
                        LanOpenLobby();
                });
            IconIn(lanBtn.transform, "wifi",
                -halfW / 2f + 40f, 0f, 19f, fg);
            LabelInLeft(lanBtn.transform, "局域网联机", 19f, fg,
                -halfW / 2f + 58f, 0f);
            }
        }
        y += lanH + 10f;

        // 规则/设置：各宽107（52+17+6+实测16），间距14，图标16，文字16左对齐
        {
            string[] smallLabels = { "规则", "设置" };
            string[] smallIcons = { "book", "gear" };
            Action[] smallActions =
            {
                () => { SndClick(); OpenOverlay("rules"); },
                () => { SndClick(); OpenOverlay("settings"); },
            };
            float smallW = 52f + 17f + 6f + MeasureText("规则", 16f);
            float sx = cxr - (smallW * 2f + 14f) / 2f;
            for (int i = 0; i < 2; i++)
            {
                int idx = i;
                float scx = sx + smallW / 2f + i * (smallW + 14f);
                var btn = Btn(homeLayer, "", scx, y + smallH / 2f, smallW,
                    smallH, false, 16f, smallActions[idx]);
                Color fg = StyleFg();
                IconIn(btn.transform, smallIcons[i],
                    -smallW / 2f + 26f + 8.5f, 0f, 16f, fg);
                LabelInLeft(btn.transform, smallLabels[i], 16f, fg,
                    -smallW / 2f + 26f + 17f + 6f, 0f);
            }
        }

        // 版本号右下（黑影 + GoldLight0.95，左边缘实测定位）
        {
            float vw = MeasureText(AppVersion, 13f);
            float vx = W - safeM - 16f - vw;
            LabelLeft(homeLayer, AppVersion, 13f,
                new Color(0f, 0f, 0f, 0.65f), vx, SafeH - 15.5f);
            LabelLeft(homeLayer, AppVersion, 13f, WithA(GoldLight, 0.95f),
                vx, SafeH - 16.5f);
        }

        // 9 张漂浮牌（按钮之后创建=最上层可拖；统一宽，固定相对坐标
        // 避人脸/按钮区，照 Godot _init_float_cards；只初始化一次）
        // 独立子画布：漂浮/拖动每帧动只重建本层，不连带首页
        // 标题/按钮/背景整层重排。带 GraphicRaycaster 保拖动
        // 命中；层序仍在按钮之上、右上角按钮与金粒子层由
        // Extras 按本层 sibling 定位（粒子在牌下、按钮在牌上）。
        homeFloatLayer = MakeLayer(homeLayer, "HomeFloat");
        homeFloatLayer.gameObject.AddComponent<Canvas>();
        homeFloatLayer.gameObject.AddComponent<GraphicRaycaster>();
        {
            float cw = Mathf.Min(64f, Mathf.Max(42f, SafeW * 0.075f));
            string[] ranks = { "大王", "A", "K", "小王", "Q", "J", "10", "9", "8" };
            string[] suits = { "", "♠", "♥", "", "♦", "♣", "♥", "♠", "♦" };
            float[] relX = { 0.38f, 0.07f, 0.56f, 0.95f, 0.47f, 0.96f, 0.54f, 0.24f, 0.07f };
            float[] relY = { 0.16f, 0.72f, 0.12f, 0.88f, 0.55f, 0.42f, 0.92f, 0.90f, 0.42f };
            float[] rots = { -14f, 10f, 13f, -10f, 8f, -7f, -6f, 7f, 5f };
            bool first = !floatInit;
            if (first)
            {
                floatVel.Clear();
                for (int i = 0; i < 9; i++)
                {
                    float ang = (float)rng.NextDouble() * Mathf.PI * 2f;
                    float spd = 30f + (float)rng.NextDouble() * 22f;
                    floatVel.Add(new Vector2(Mathf.Cos(ang) * spd,
                        Mathf.Sin(ang) * spd));
                }
                floatInit = true;
            }
            for (int i = 0; i < 9; i++)
            {
                float cx, cy, rotZ;
                if (!first && i < floatSavedPos.Count &&
                    floatSavedPos[i] != Vector2.zero)
                {
                    cx = floatSavedPos[i].x;
                    cy = floatSavedPos[i].y;
                    rotZ = floatSavedRot[i];
                }
                else
                {
                    cx = safeM + relX[i] * SafeW;
                    cy = relY[i] * SafeH;
                    rotZ = -rots[i]; // Godot 顺时针为正，Unity z 反号
                }
                var card = new Card(ranks[i], suits[i]);
                var go = CardView(homeFloatLayer, card, cx, cy, cw, false,
                    false, null, false);
                go.GetComponent<Image>().raycastTarget = true;
                var drag = go.AddComponent<FloatCardDrag>();
                go.transform.localRotation = Quaternion.Euler(0f, 0f, rotZ);
                floatCards.Add(go.GetComponent<RectTransform>());
            }
        }
    }

    private void ModeCard(float cx, float cy, float w, float h, string tag,
        string title, string desc, bool prominent, Action onClick)
    {
        var btn = Btn(homeLayer, "", cx, cy, w, h, prominent, 26f, onClick);
        // 主卡字：国风奶油(1,0.93,0.78) / 电竞白；普通卡 StyleFg
        Color fg = prominent
            ? (btnStyle == "esport" ? Color.white
                : new Color(1.0f, 0.93f, 0.78f))
            : StyleFg();
        LabelIn(btn.transform, tag, 12f, WithA(fg, 0.85f), 0, -h / 2f + 14f,
            w - 16f, 16);
        LabelIn(btn.transform, title, 26f, fg, 0, -h / 2f + 38f, w - 16f, 32);
        LabelIn(btn.transform, desc, 12.5f, WithA(fg, 0.85f), 0,
            -h / 2f + 61f, w - 16f, 16);
    }

    // ------------------------------------------------------------ 牌桌布局
    private float CardW()
    {
        return Mathf.Clamp(SafeW / 14.3f, 46f, 58f);
    }

    private float HandH()
    {
        return CardW() * 1.42f + 60f;
    }

    private float HandTop()
    {
        return SafeH - 4f - 46f - HandH();
    }

    private Vector2 SeatCenter(int seat)
    {
        switch (seat)
        {
            case 1: return new Vector2(safeM + 68f, SafeH * 0.34f);
            case 2: return new Vector2(W / 2f, finished.Contains(2) ? 44f : 34f);
            case 3: return new Vector2(W - safeM - 68f, SafeH * 0.34f);
            default: return new Vector2(safeM + 59f, SafeH - 23f);
        }
    }

    private Vector2 PlayedCenter(int seat)
    {
        switch (seat)
        {
            case 1: return new Vector2(safeM + SafeW * 0.29f, SafeH * 0.38f);
            case 2: return new Vector2(W / 2f, SafeH * 0.31f);
            case 3: return new Vector2(safeM + SafeW * 0.71f, SafeH * 0.38f);
            default: return new Vector2(W / 2f + 16f, HandTop() - 50f);
        }
    }

    private void ShowTable()
    {
        state = "table";
        homeLayer.gameObject.SetActive(false);
        tableLayer.gameObject.SetActive(true);
        RefreshTableBg();
        RefreshTable();
    }

    private void RefreshTableBg()
    {
        // 背景常驻管理：进牌桌/换背景后释放非当前背景；
        // 设置浮层打开时缩略图在屏引用全部 8 张，不释放
        // （关设置时 FinishCloseOverlay 统一释放）。
        if (overlay != "settings") ReleaseUnusedBgTextures();
        Clear(tableBgLayer);
        var tex = Tex("TableBgOval" + (setBg + 1));
        if (tex != null)
        {
            TexImage(tableBgLayer, tex, W / 2f, H / 2f, W, H, true);
            Panel(tableBgLayer, W / 2f, H / 2f, W, H,
                new Color(0f, 0f, 0f, 0.10f), false);
        }
        else
        {
            Panel(tableBgLayer, W / 2f, H / 2f, W, H, Navy, false);
        }
    }

    private void RefreshTable()
    {
        RefreshStatic();
        RefreshHand();
        RefreshAction();
        RefreshClock();
        RefreshBubbles();
        RefreshFirstMark();
    }

    // 静态层全部绘制输入的签名：状态/阶段类别/安全区/按钮
    // 风格/级牌与播报/联机返回钮/四家（名字头像张数名次
    // 托管标志出牌区不出牌型）/当前与思考座位/手牌（花色
    // 同花顺可用）/己方回合与托管理牌/房间设置（理牌观战）/
    // 表情与观战面板（开关/观战名单/房主移除钮）。任一变化
    // 才重建；同回合重复调用（选牌/广播/快照合并等）整层
    // 跳过，不再销毁重建上百个对象。签名只读现有状态，
    // 不触发 SuitHas 枚举（手牌本身入签名即可）。
    private ulong StaticSignature()
    {
        ulong h = 14695981039346656037UL;
        h = SigMix(h, state == "table" ? 1 : 0);
        h = SigMix(h, phase == "dealing" ? 0
            : (phase == "my" || phase == "ai") ? 1 : 2);
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
        h = SigMixStr(h, btnStyle);
        h = SigMix(h, teamLevelIdx[0]);
        h = SigMix(h, teamLevelIdx[1]);
        h = SigMix(h, roundLevel);
        h = SigMixStr(h, broadcast);
        h = SigMixStr(h, netRole);
        h = SigMix(h, lan != null && lan.InGame ? 1 : 0);
        h = SigMix(h, currentSeat);
        h = SigMix(h, aiThinkingSeat);
        h = SigMix(h, lastPlaySeat);
        for (int seat = 0; seat < 4; seat++)
        {
            h = SigMixStr(h, names[seat]);
            h = SigMixStr(h, seat < avatarKeys.Length
                ? avatarKeys[seat] : "");
            h = SigMix(h, counts[seat]);
            h = SigMix(h, finished.IndexOf(seat));
            h = SigMix(h, netDisconnectedSeats.Contains(seat) ? 1 : 0);
            h = SigMix(h, netManualTrusteeSeats.Contains(seat) ? 1 : 0);
            h = SigMix(h, passFlag[seat] ? 1 : 0);
            h = SigMixStr(h, comboName[seat]);
            h = SigMixCards(h, playedCards[seat], false);
        }
        h = SigMixCards(h, Hand, false);
        h = SigMix(h, IsMyTurn ? 1 : 0);
        h = SigMix(h, trustee ? 1 : 0);
        h = SigMix(h, grouped ? 1 : 0);
        // 单机 RoomCfg 每次 new 默认对象，签名里直接混默认值免分配
        if (netRole != "none" && lan != null)
        {
            var cfg = lan.Settings;
            h = SigMix(h, cfg.Arrange ? 1 : 0);
            h = SigMixStr(h, cfg.Spectate);
        }
        else
        {
            h = SigMix(h, 1);
            h = SigMixStr(h, "allow");
        }
        h = SigMix(h, IsSpectatorView ? 1 : 0);
        h = SigMix(h, lanEmoteOpen ? 1 : 0);
        h = SigMix(h, lanSpectatorOpen ? 1 : 0);
        if (lan != null)
        {
            h = SigMix(h, lan.SpectatorCount);
            h = SigMix(h, LanIsRoomHost() ? 1 : 0);
            var specs = lan.Spectators;
            h = SigMix(h, specs != null ? specs.Count : -1);
            if (specs != null)
                for (int i = 0; i < specs.Count && i < 6; i++)
                {
                    h = SigMixStr(h, specs[i].Nickname);
                    h = SigMix(h, specs[i].View);
                    h = SigMix(h, specs[i].Id);
                }
        }
        return h;
    }

    private void RefreshStatic()
    {
        ulong sig = StaticSignature();
        if (staticSigValid && sig == staticSig &&
            tableStaticLayer.childCount == staticChildCount &&
            badgeAnimLayer.childCount == staticBadgeChildCount &&
            panelLayer.childCount == staticPanelChildCount)
            return; // 输入没变：不销毁重建（徽章动画引用照常有效）
        RefreshStaticBuild();
        staticSig = sig;
        staticSigValid = true;
        staticChildCount = tableStaticLayer.childCount;
        staticBadgeChildCount = badgeAnimLayer.childCount;
        staticPanelChildCount = panelLayer.childCount;
    }

    // 级牌框 / 播报栏 / 右上按钮 / 徽章 / 出牌区 / 底栏
    private void RefreshStaticBuild()
    {
        Clear(tableStaticLayer);
        if (badgeAnimLayer != null) Clear(badgeAnimLayer);
        thinkingDots.Clear();
        lowHalos.Clear();
        if (state != "table") return;

        // 点空白：只取消选择（无牌可管也只认「不出」按钮，
        // 不点空白过牌；在最底层，不挡按钮/手牌）
        var blankGo = new GameObject("Blank", typeof(RectTransform),
            typeof(Image), typeof(Button));
        blankGo.transform.SetParent(tableStaticLayer, false);
        Full(blankGo);
        var blankImg = blankGo.GetComponent<Image>();
        blankImg.color = new Color(0f, 0f, 0f, 0f);
        blankImg.raycastTarget = false;
        var blankBtn = blankGo.GetComponent<Button>();
        blankBtn.transition = Selectable.Transition.None;
        blankBtn.onClick.AddListener(OnBlankClicked);

        // 级牌框（左上 160×51，文字左对齐 x=safeM+14）
        InfoPanel(safeM + 82f, 64f, 160f, 51f);
        LabelLeft(tableStaticLayer,
            "我方 " + GuandanEngine.RankText(teamLevelIdx[0] + 2) +
            " · 对方 " + GuandanEngine.RankText(teamLevelIdx[1] + 2),
            13f, StyleFg(), safeM + 14f, 55f);
        LabelLeft(tableStaticLayer,
            "本局打 " + GuandanEngine.RankText(roundLevel) +
            " · 逢人配 ♥" + GuandanEngine.RankText(roundLevel),
            12f, WithA(StyleFg(), 0.85f), safeM + 14f, 73f);

        // 播报栏（宽176，喇叭图标11 + 文字12.5 实测折行，左对齐 x+30）
        if (broadcast != "" && phase != "dealing")
        {
            var lines = WrapLines(broadcast, 12.5f, 176f - 24f - 11f - 7f);
            float lh = 17.5f;
            float bh = Mathf.Max(51f, lines.Count * lh + 18f);
            float bx = safeM + 2f + 160f + 4f;
            float bcx = bx + 88f;
            float btop = 62f - bh / 2f;
            InfoPanel(bcx, 62f, 176f, bh);
            var iconHolder = new GameObject("BroadcastIcon",
                typeof(RectTransform));
            iconHolder.transform.SetParent(tableStaticLayer, false);
            Place(iconHolder, bx + 17.5f, btop + 16f, 11f, 11f);
            IconIn(iconHolder.transform, "speaker", 0, 0, 11f, StyleFg());
            for (int i = 0; i < lines.Count; i++)
                LabelLeft(tableStaticLayer, lines[i], 12.5f, StyleFg(),
                    bx + 30f, btop + 9f + lh * i + lh / 2f);
        }

        // 右上：规则/设置/首页/重开（圆钮直径40 图标 + 下方小字10.5）；
        // 联机对局中「首页」换成「返回」回房间（不加第五钮，位置不变；
        // 房主确认后结束本局回大厅，客人/观战查看大厅），单机不变
        bool inLanGame = netRole != "none" && lan != null && lan.InGame;
        string[] topLabels = inLanGame
            ? new[] { "规则", "设置", "返回", "重开" }
            : new[] { "规则", "设置", "首页", "重开" };
        string[] topIcons = inLanGame
            ? new[] { "book", "gear", "back", "restart" }
            : new[] { "book", "gear", "home", "restart" };
        Action[] topActions = inLanGame
            ? new Action[]
            {
                () => { ClickHaptic(); OpenOverlay("rules"); },
                () => { ClickHaptic(); OpenOverlay("settings"); },
                () => { ClickHaptic(); LanReturnToRoomButton(); },
                () => { ClickHaptic(); ConfirmRestartRound(); },
            }
            : new Action[]
            {
                () => { ClickHaptic(); OpenOverlay("rules"); },
                () => { ClickHaptic(); OpenOverlay("settings"); },
                () => { ClickHaptic(); ConfirmGoHome(); },
                () => { ClickHaptic(); ConfirmRestartRound(); },
            };
        Color topRing = btnStyle == "esport" ? Neon : Gold;
        Color topCore = btnStyle == "esport"
            ? new Color(0.05f, 0.07f, 0.16f, 0.97f)
            : new Color(0.04f, 0.30f, 0.22f, 0.97f);
        Color topFg = btnStyle == "esport"
            ? new Color(0.75f, 0.95f, 1.0f)
            : new Color(0.98f, 0.88f, 0.62f);
        float cell = 48f;
        float totalW = cell * topLabels.Length
            + 6f * (topLabels.Length - 1);
        float tx = W - safeM - 12f - totalW;
        for (int i = 0; i < topLabels.Length; i++)
        {
            float ccx = tx + cell / 2f + i * (cell + 6f);
            int idx = i;
            if (btnStyle == "esport")
            {
                var glow = Panel(tableStaticLayer, ccx, 24f, 46f, 46f,
                    WithA(Neon, 0.20f), true, false, 23f);
                glow.sprite = circleSprite;
            }
            CircleBtn(tableStaticLayer, "", ccx, 24f,
                40f, topRing, topCore, topFg, 16f,
                () => topActions[idx](), topIcons[i]);
            Label(tableStaticLayer, topLabels[i], 10.5f, topFg, ccx, 50f,
                48, 14);
            // 命中区 48x54（照 Godot _draw_top_right rect y6 高54）
            int hitIdx = idx;
            HitButton(tableStaticLayer, ccx, 33f, 48f, 54f,
                () => topActions[hitIdx]());
        }

        // 四家徽章（己方在底栏里画紧凑版）
        SeatBadge(2, SeatCenter(2), false);
        SeatBadge(1, SeatCenter(1), false);
        SeatBadge(3, SeatCenter(3), false);

        // 出牌区
        if (phase != "dealing")
            for (int seat = 0; seat < 4; seat++)
                PlayedZone(seat);

        BottomBar();
    }

    private void InfoPanel(float cx, float cy, float w, float h)
    {
        InfoPanelAt(tableStaticLayer, cx, cy, w, h);
    }

    // 徽章半宽（照 Godot _badge_half_w：实测字宽，当前回合 scale1.06）
    private float BadgeHalfW(int seat)
    {
        float textW = Mathf.Max(MeasureText(names[seat], 14f),
            MeasureText("剩 " + counts[seat] + " 张"
                + (netDisconnectedSeats.Contains(seat)
                    ? " · 断线托管"
                    : netManualTrusteeSeats.Contains(seat)
                        ? " · 托管中" : ""), 11.5f));
        float w = 18f + 42f + 8f + textW +
            (aiThinkingSeat == seat ? 24f : 0f);
        return w * 1.06f / 2f;
    }

    private void SeatBadge(int seat, Vector2 center, bool compact)
    {
        bool isCurrent = (phase == "my" || phase == "ai") &&
            currentSeat == seat;
        float avatar = compact ? 34f : 42f;
        float padH = compact ? 7f : 9f;
        float padV = compact ? 4f : 6f;
        // 托管标志：手动「托管中」/断线「断线托管」（联机座位）
        string trusteeFlag = netDisconnectedSeats.Contains(seat)
            ? "断线托管"
            : netManualTrusteeSeats.Contains(seat) ? "托管中" : "";
        // 名字14 / 剩X张11.5 实测字宽，不再字数估算
        float textW = Mathf.Max(MeasureText(names[seat], 14f),
            MeasureText("剩 " + counts[seat] + " 张"
                + (trusteeFlag == "" ? "" : " · " + trusteeFlag),
                11.5f));
        bool thinking = aiThinkingSeat == seat;
        float w = padH * 2f + avatar + 8f + textW + (thinking ? 24f : 0f);
        float h = avatar + padV * 2f;
        float scale = isCurrent ? 1.06f : 1f;
        float rw = w * scale, rh = h * scale;
        Panel(tableStaticLayer, center.x, center.y, rw + 8f, rh + 8f,
            isCurrent ? WithA(Gold, 0.18f) : new Color(0f, 0f, 0f, 0.25f),
            true, false, 16f);
        // 当前回合圆角描边（金1.4），不用四直边
        if (isCurrent)
        {
            Panel(tableStaticLayer, center.x, center.y, rw, rh, Gold,
                true, false, 14f);
            Panel(tableStaticLayer, center.x, center.y, rw - 2.8f, rh - 2.8f,
                new Color(0f, 0f, 0f, 0.42f), true, false, 12.6f);
        }
        else
        {
            Panel(tableStaticLayer, center.x, center.y, rw, rh,
                new Color(0f, 0f, 0f, 0.30f), true, false, 14f);
        }
        float acx = center.x - rw / 2f + padH * scale + avatar * scale / 2f;
        float ar = avatar * scale / 2f;
        Avatar(tableStaticLayer, avatarKeys[seat], acx, center.y,
            avatar * scale, isCurrent);
        // 名字/牌数左缘对齐 tx
        float tx = center.x - rw / 2f + (padH + avatar + 8f) * scale;
        LabelLeft(tableStaticLayer, names[seat], 14f,
            isCurrent ? GoldLight : Cream, tx, center.y - 8f);
        string remain = finished.Contains(seat)
            ? "已出完"
            : "剩 " + counts[seat] + " 张";
        if (trusteeFlag != "") remain += " · " + trusteeFlag;
        LabelLeft(tableStaticLayer, remain, 11.5f,
            trusteeFlag == "断线托管"
                ? new Color(1.0f, 0.62f, 0.52f)
                : trusteeFlag != "" ? GoldLight
                : WithA(Cream, 0.75f),
            tx, center.y + 9f);
        // 思考三金点呼吸（替代省略号）
        if (thinking)
        {
            for (int i = 0; i < 3; i++)
            {
                var dot = Panel(badgeAnimLayer,
                    tx + textW + 6f + i * 8f, center.y, 5f, 5f,
                    WithA(GoldLight, 0.6f), true, false, 2.5f);
                dot.sprite = circleSprite;
                thinkingDots.Add(dot);
            }
        }
        // 低牌数 ≤10：红 ! 圆 + 脉冲光晕
        if (counts[seat] <= 10 && counts[seat] > 0 && phase != "dealing")
        {
            float lpx = acx + ar - 2f;
            float lpy = center.y - ar + 2f;
            var halo = Panel(badgeAnimLayer, lpx, lpy, 26f, 26f,
                new Color(1f, 0.1f, 0.1f, 0.35f), true, false, 13f);
            halo.sprite = circleSprite;
            lowHalos.Add(halo);
            var ringW = Panel(tableStaticLayer, lpx, lpy, 18.6f, 18.6f,
                Color.white, true, false, 9.3f);
            ringW.sprite = circleSprite;
            var disc = Panel(tableStaticLayer, lpx, lpy, 17f, 17f,
                new Color(0.92f, 0.16f, 0.14f), true, false, 8.5f);
            disc.sprite = circleSprite;
            Label(tableStaticLayer, "!", 10f, Color.white, lpx, lpy, 17, 14);
        }
        int fi = finished.IndexOf(seat);
        if (fi >= 0)
        {
            string[] rankNames = { "头游", "二游", "三游", "末游" };
            Color[] rankCols =
            {
                new Color(0.92f, 0.30f, 0.18f), new Color(0.95f, 0.55f, 0.16f),
                new Color(0.25f, 0.48f, 0.85f), new Color(0.45f, 0.48f, 0.54f),
            };
            float lw = MeasureText(rankNames[fi], 11f) + 14f;
            float ly = center.y - rh / 2f - 1f + (seat == 2 ? 16f : 0f);
            Panel(tableStaticLayer, acx, ly, lw, 20f, GoldLight,
                true, false, 10f);
            Panel(tableStaticLayer, acx, ly, lw - 2f, 18f, rankCols[fi],
                true, false, 9f);
            Label(tableStaticLayer, rankNames[fi], 11f, Color.white, acx, ly,
                lw, 18);
        }
    }

    private void PlayedZone(int seat)
    {
        Vector2 center = PlayedCenter(seat);
        if (passFlag[seat])
        {
            float tw = MeasureText("不出", 17f) + 32f;
            Panel(tableStaticLayer, center.x, center.y, tw, 34f,
                WithA(Cream, 0.35f), true, false, 17f);
            Panel(tableStaticLayer, center.x, center.y, tw - 2f, 32f,
                new Color(0f, 0f, 0f, 0.42f), true, false, 16f);
            Label(tableStaticLayer, "不出", 17f, WithA(Cream, 0.9f),
                center.x, center.y, tw, 30);
            return;
        }
        var cards = playedCards[seat];
        if (cards == null || cards.Count == 0)
        {
            if (finished.Contains(seat))
            {
                float tw2 = MeasureText("已出完", 15f) + 28f;
                Panel(tableStaticLayer, center.x, center.y, tw2, 30f,
                    WithA(Gold, 0.55f), true, false, 15f);
                Panel(tableStaticLayer, center.x, center.y, tw2 - 2f, 28f,
                    new Color(0f, 0f, 0f, 0.42f), true, false, 14f);
                Label(tableStaticLayer, "已出完", 15f, GoldLight,
                    center.x, center.y, tw2, 28);
            }
            return;
        }
        float cw = 36f;
        float ch = cw * 1.42f;
        float step = cards.Count > 6 ? 15f : 19f;
        float total = cw + step * (cards.Count - 1);
        bool isLast = lastPlaySeat == seat;
        for (int i = 0; i < cards.Count; i++)
        {
            CardView(tableStaticLayer, cards[i],
                center.x - total / 2f + step * i + cw / 2f,
                center.y - 8f, cw, isLast, false);
        }
        string label = comboName[seat] ?? "";
        if (label != "")
        {
            float tw = MeasureText(label, 11.5f) + 16f;
            float ly = center.y + ch / 2f - 5f + 9.5f; // 中心 y+30.1
            Panel(tableStaticLayer, center.x, ly, tw, 19f,
                new Color(0f, 0f, 0f, 0.4f), true, false, 9.5f);
            Label(tableStaticLayer, label, 11.5f, GoldLight, center.x, ly,
                tw, 17);
        }
    }

    // 四花色同花顺可用性（缓存）：只取决于手牌与级牌，
    // AI 回合间手牌没变时直接用缓存，免四遍全枚举
    private bool SuitHas(int idx)
    {
        ulong h = SigMixCards(14695981039346656037UL, Hand, false);
        h = SigMix(h, roundLevel);
        if (!suitHasValid || h != suitHasSig)
        {
            string[] suits = { "♠", "♥", "♣", "♦" };
            for (int i = 0; i < 4; i++)
                suitHasCache[i] = GuandanEngine.SuitSflushAvailable(
                    Hand, suits[i], roundLevel);
            suitHasSig = h;
            suitHasValid = true;
        }
        return suitHasCache[idx];
    }

    private void BottomBar()
    {
        float barCy = SafeH - 23f;
        Color barCol = btnStyle == "esport"
            ? new Color(0.04f, 0.03f, 0.10f, 0.80f)
            : new Color(0.02f, 0.10f, 0.08f, 0.78f);
        // 背景 y=SafeH-48 高50，金线在顶部
        Panel(tableStaticLayer, W / 2f, barCy, W, 50f, barCol, false);
        Panel(tableStaticLayer, W / 2f, SafeH - 48f, W, 1f,
            btnStyle == "esport" ? new Color(0.20f, 0.85f, 1.0f, 0.55f)
                : WithA(Gold, 0.45f), false);
        SeatBadge(0, new Vector2(safeM + 59f, barCy), true);

        // 花色按钮：一键选该花色同花顺；环厚3.5 芯d35，有同花顺光晕r24.5，
        // 非己方回合 alpha0.75，发牌期按可用着色
        string[] suits = { "♠", "♥", "♣", "♦" };
        float sx = W / 2f - (42f * 4f + 10f * 3f) / 2f;
        float suitAlpha = IsMyTurn ? 1f : 0.75f;
        for (int i = 0; i < 4; i++)
        {
            string suit = suits[i];
            bool has = SuitHas(i);
            bool red = suit == "♥" || suit == "♦";
            float ccx = sx + i * 52f + 21f;
            Color ringCol = has
                ? (btnStyle == "esport" ? Neon : Gold)
                : new Color(0.35f, 0.38f, 0.43f);
            Color coreCol = !has ? new Color(0.10f, 0.12f, 0.17f)
                : btnStyle == "esport" ? new Color(0.05f, 0.07f, 0.16f)
                : new Color(0.05f, 0.34f, 0.25f);
            Color glowCol = btnStyle == "esport"
                ? new Color(0.72f, 0.30f, 1.0f, 0.32f * suitAlpha)
                : new Color(1.0f, 0.78f, 0.25f, 0.28f * suitAlpha);
            var sh = Panel(tableStaticLayer, ccx, barCy + 3f, 42f, 42f,
                new Color(0f, 0f, 0f, 0.40f * suitAlpha), true, false, 21f);
            sh.sprite = circleSprite;
            if (has)
            {
                var glow = Panel(tableStaticLayer, ccx, barCy, 49f, 49f,
                    glowCol, true, false, 24.5f);
                glow.sprite = circleSprite;
            }
            var ringGo = new GameObject("SuitBtn", typeof(RectTransform),
                typeof(Image), typeof(Button));
            ringGo.transform.SetParent(tableStaticLayer, false);
            Place(ringGo, ccx, barCy, 42f, 42f);
            var ringImg = ringGo.GetComponent<Image>();
            ringImg.sprite = circleSprite;
            ringImg.color = WithA(ringCol, suitAlpha);
            var core = PanelIn(ringGo.transform, 0, 0, 35f, 35f,
                WithA(coreCol, suitAlpha), true, 17.5f);
            core.sprite = circleSprite;
            Color fg = has
                ? (red ? new Color(1.0f, 0.36f, 0.42f) : Cream)
                : new Color(0.42f, 0.45f, 0.50f, suitAlpha);
            LabelIn(ringGo.transform, suit, 20f, fg, 0, 0, 42, 42);
            ringImg.raycastTarget = IsMyTurn; // 非己方回合不拦截点按
            var sbtn = ringGo.GetComponent<Button>();
            sbtn.targetGraphic = ringImg;
            sbtn.transition = Selectable.Transition.None;
            string captured = suit;
            sbtn.onClick.AddListener(() => SuitPick(captured));
            ringGo.AddComponent<PressScale>().Scale = 0.94f;
        }

        // 右下：托管 + 理牌/还原（宽=实测+30，右缘 W-safeM-12，字14.5）
        string trusteeLabel = trustee ? "托管中" : "托管";
        string sortLabel = grouped ? "还原" : "理牌";
        float tw1 = MeasureText(trusteeLabel, 14.5f) + 30f;
        float tw2 = MeasureText(sortLabel, 14.5f) + 30f;
        float rightEdge = W - safeM - 12f;
        rightEdge -= LanExtraTableButtons(rightEdge, barCy);
        Btn(tableStaticLayer, trusteeLabel,
            rightEdge - tw2 - 8f - tw1 / 2f, barCy, tw1, 36f, trustee,
            14.5f, () => SetTrustee(!trustee));
        Btn(tableStaticLayer, sortLabel,
            rightEdge - tw2 / 2f, barCy, tw2, 36f, false, 14.5f, SortToggle,
            RoomCfg.Arrange, null, !RoomCfg.Arrange);
    }

    // ------------------------------------------------------------ 手牌
    private bool ViewingPartner()
    {
        return (phase == "my" || phase == "ai" || phase == "tribute" ||
                phase == "settling") && finished.Contains(0) &&
            !finished.Contains(2) && hands.Count > 2 && hands[2].Count > 0;
    }

    // 签名混合（FNV-1a，无分配）：增量刷新判输入是否变化
    private static ulong SigMix(ulong h, int v)
    {
        unchecked
        {
            h ^= (uint)v;
            h *= 1099511628211UL;
            h ^= (uint)(v >> 16);
            h *= 1099511628211UL;
            return h;
        }
    }

    private static ulong SigMixStr(ulong h, string s)
    {
        if (s == null) return SigMix(h, -1);
        h = SigMix(h, s.Length);
        for (int i = 0; i < s.Length; i++) h = SigMix(h, s[i]);
        return h;
    }

    private ulong SigMixCards(ulong h, List<Card> cards, bool withSel)
    {
        h = SigMix(h, cards != null ? cards.Count : -1);
        if (cards == null) return h;
        for (int i = 0; i < cards.Count; i++)
        {
            Card c = cards[i];
            h = SigMixStr(h, c.Rank);
            h = SigMixStr(h, c.Suit);
            h = SigMix(h, c.Id.HasValue ? c.Id.Value : -1);
            if (withSel)
                h = SigMix(h, c.Id.HasValue &&
                    selectedIds.Contains(c.Id.Value) ? 1 : 0);
        }
        return h;
    }

    // 手牌绘制全部输入的签名：状态/阶段类别/看对家/手牌顺序与
    // 选中/理牌列结构与标签/托管与无牌可管（变暗+大字）/
    // 级牌（配·级角标）/安全区（布局）。任一变化才重建；
    // AI 回合间手牌没变时整层跳过（原每回合销毁重建 27 张）。
    private ulong HandSignature(bool withSel = true)
    {
        ulong h = 14695981039346656037UL;
        h = SigMix(h, state == "table" ? 1 : 0);
        // 阶段只影响：发牌期不画、看对家资格（my/ai/tribute/settling）
        h = SigMix(h, phase == "dealing" ? 0
            : (phase == "my" || phase == "ai" || phase == "tribute" ||
               phase == "settling") ? 1 : 2);
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
        h = SigMix(h, Mathf.RoundToInt(CardW() * 1024f));
        h = SigMix(h, roundLevel);
        bool viewing = ViewingPartner();
        h = SigMix(h, viewing ? 1 : 0);
        if (viewing)
            return SigMixCards(h, hands[2], false);
        h = SigMix(h, trustee ? 1 : 0);
        h = SigMix(h, noBeat ? 1 : 0);
        h = SigMix(h, grouped ? 1 : 0);
        h = SigMix(h, Hand.Count); // 理牌列陈旧时手牌清空也要重建
        if (grouped)
        {
            h = SigMix(h, groupedGroups.Count);
            for (int i = 0; i < groupedGroups.Count; i++)
            {
                h = SigMixStr(h, groupedGroups[i].Label);
                h = SigMixCards(h, groupedGroups[i].Cards, withSel);
            }
        }
        else
        {
            h = SigMixCards(h, Hand, withSel);
        }
        return h;
    }

    private void RefreshHand()
    {
        // 理牌列为空时原构建内会先 RefreshGrouped（并展平手牌）；
        // 提前到签名之前，签名才反映刷新后的列结构，终态不变
        if (grouped && groupedGroups.Count == 0 && state == "table" &&
            phase != "dealing" && !ViewingPartner() && Hand.Count > 0)
            RefreshGrouped();
        ulong sig = HandSignature();
        if (handSigValid && sig == handSig &&
            handLayer.childCount == handChildCount)
            return; // 输入没变：不销毁重建
        ulong structSig = HandSignature(false);
        // 只有选中变了（滑动选牌每跨一张）：只换变化的牌，
        // 其余 20 多张不动，免整层回收/重挂/重批卡帧
        if (handStructSigValid && structSig == handStructSig &&
            handLayer.childCount == handChildCount &&
            TryRefreshHandSelection())
        {
            handSig = sig;
            handSigValid = true;
            handChildCount = handLayer.childCount;
            return;
        }
        RefreshHandBuild();
        handSig = sig;
        handSigValid = true;
        handStructSig = structSig;
        handStructSigValid = true;
        handChildCount = handLayer.childCount;
    }

    // 增量选中刷新：结构不变时逐张比对选中态，变了的牌
    // 回收旧视图、从池里取新选中态视图原位换上（同层级
    // 顺序，像素与整层重建一致）。视图对不上返回 false
    // 交回整层重建。
    private bool TryRefreshHandSelection()
    {
        if (handViews.Count == 0) return false;
        float cw = CardW();
        for (int i = 0; i < handViews.Count; i++)
        {
            var v = handViews[i];
            if (v.Go == null || v.Go.transform.parent != handLayer)
                return false;
        }
        for (int i = 0; i < handViews.Count; i++)
        {
            var v = handViews[i];
            bool sel = v.Card.Id.HasValue &&
                selectedIds.Contains(v.Card.Id.Value);
            if (sel == v.Sel) continue;
            int sibling = v.Go.transform.GetSiblingIndex();
            v.Go.SetActive(false);
            if (!RecycleCard(v.Go)) Destroy(v.Go);
            var go = CardView(handLayer, v.Card, v.Cx,
                v.CyBase - (sel ? v.Lift : 0f), cw, sel, v.Dim, null);
            go.transform.SetSiblingIndex(sibling);
            v.Go = go;
            v.Sel = sel;
        }
        if (peek) ApplyPeekAlpha(); // 新换上的牌也要透明
        return true;
    }

    private void RefreshHandBuild()
    {
        handViews.Clear();
        Clear(handLayer);
        if (state != "table" || phase == "dealing") return;
        float cw = CardW();
        float ch = cw * 1.42f;
        float bottom = HandTop() + HandH() - 6f;

        if (ViewingPartner())
        {
            var cards = hands[2];
            float avail = W - 24f - safeM * 2f;
            float step = cards.Count > 1
                ? Mathf.Min(cw * 0.64f, (avail - cw) / (cards.Count - 1))
                : 0f;
            float total = cw + step * Mathf.Max(0, cards.Count - 1);
            float x0 = (W - total) / 2f;
            for (int i = 0; i < cards.Count; i++)
                CardView(handLayer, cards[i], x0 + i * step + cw / 2f,
                    bottom - ch / 2f, cw, false, true);
            GoldBigText("对家的牌", 34);
            return;
        }

        var hand = Hand;
        if (hand.Count == 0) return;
        bool dim = trustee || noBeat;

        if (grouped)
        {
            if (groupedGroups.Count == 0) RefreshGrouped();
            int cols = Mathf.Max(groupedGroups.Count, 1);
            float avail = W - 24f - safeM * 2f;
            float gap = 3f;
            if (cols > 1)
                gap = Mathf.Min(3f, Mathf.Max(-cw * 0.38f,
                    (avail - cols * cw) / (cols - 1)));
            float total = cols * cw + Mathf.Max(0, cols - 1) * gap;
            float x0 = safeM + 12f + (avail - total) / 2f;
            int maxCount = 1;
            foreach (var g in groupedGroups)
                maxCount = Mathf.Max(maxCount, g.Cards.Count);
            float capH = HandH() + 54f - 18f;
            float stepY = cw * 0.40f;
            if (maxCount > 1)
                stepY = Mathf.Max(6f,
                    Mathf.Min(stepY, (capH - ch) / (maxCount - 1)));
            for (int col = 0; col < groupedGroups.Count; col++)
            {
                var grp = groupedGroups[col];
                float gx = x0 + col * (cw + gap) + cw / 2f;
                // 列内底牌最小在下、往上渐大；从上往下画保证底牌在上层
                for (int row = grp.Cards.Count - 1; row >= 0; row--)
                {
                    Card card = grp.Cards[row];
                    bool sel = card.Id.HasValue &&
                        selectedIds.Contains(card.Id.Value);
                    float lift = sel ? 8f : 0f;
                    var go = CardView(handLayer, card, gx,
                        bottom - ch / 2f - row * stepY - lift, cw, sel, dim,
                        null);
                    handViews.Add(new HandView
                    {
                        Card = card, Go = go, Cx = gx,
                        CyBase = bottom - ch / 2f - row * stepY,
                        Lift = 8f, Sel = sel, Dim = dim,
                    });
                }
                string tag = grp.Label ?? "";
                if (tag != "")
                {
                    float tagH = tag.Length * 11f + 7f;
                    float tagCx = gx - cw / 2f + 9.5f;
                    float tagCy = bottom - tagH / 2f - 3f;
                    Panel(handLayer, tagCx, tagCy, 15f, tagH,
                        new Color(1f, 1f, 1f, 0.95f));
                    string vertical = "";
                    for (int k = 0; k < tag.Length; k++)
                        vertical += (k > 0 ? "\n" : "") + tag[k];
                    Label(handLayer, vertical, 10, TagColor(tag), tagCx,
                        tagCy, 15, tagH);
                }
            }
        }
        else
        {
            float avail = W - 24f - safeM * 2f;
            float step = hand.Count > 1
                ? Mathf.Min(cw * 0.64f, (avail - cw) / (hand.Count - 1))
                : 0f;
            float total = cw + step * (hand.Count - 1);
            float x0 = (W - total) / 2f;
            for (int i = 0; i < hand.Count; i++)
            {
                Card card = hand[i];
                bool sel = card.Id.HasValue &&
                    selectedIds.Contains(card.Id.Value);
                float lift = sel ? 12f : 0f;
                float cx = x0 + i * step + cw / 2f;
                var go = CardView(handLayer, card, cx,
                    bottom - ch / 2f - lift, cw, sel, dim,
                    null);
                handViews.Add(new HandView
                {
                    Card = card, Go = go, Cx = cx,
                    CyBase = bottom - ch / 2f,
                    Lift = 12f, Sel = sel, Dim = dim,
                });
            }
        }

        if (noBeat && !trustee)
        {
            float cy = HandTop() + HandH() - 6f - cw * 0.71f;
            Label(handLayer, "当前没有大过上家的牌", 25, GoldLight,
                W / 2f, cy - 12f, 520, 32, TextAnchor.MiddleCenter, true);
            Label(handLayer, "（点「不出」过牌）", 16, GoldLight,
                W / 2f, cy + 16f, 520, 24);
        }
        else if (trustee)
        {
            GoldBigText("取消托管", 36);
        }
    }

    private void GoldBigText(string text, int size)
    {
        float cy = HandTop() + HandH() - 6f - CardW() * 0.71f;
        Label(handLayer, text, size, new Color(0.45f, 0.22f, 0f),
            W / 2f + 1.8f, cy + 1.8f, 520, size + 12,
            TextAnchor.MiddleCenter, true);
        Label(handLayer, text, size, GoldLight, W / 2f, cy, 520, size + 12,
            TextAnchor.MiddleCenter, true);
    }

    private static Color TagColor(string tag)
    {
        if (tag.Contains("炸")) return new Color(0.85f, 0.10f, 0.16f);
        if (tag.Contains("同花")) return new Color(0.72f, 0.48f, 0.05f);
        if (tag == "钢板") return new Color(0.35f, 0.25f, 0.75f);
        if (tag.Contains("连对")) return new Color(0.20f, 0.35f, 0.80f);
        if (tag == "三带二") return new Color(0.85f, 0.45f, 0.08f);
        if (tag == "三张") return new Color(0.05f, 0.50f, 0.55f);
        if (tag.Contains("顺")) return new Color(0.10f, 0.55f, 0.25f);
        return new Color(0.35f, 0.38f, 0.45f);
    }



    private void OnBlankClicked()
    {
        if (state != "table" || overlay != "") return;
        // 无牌可管只认「不出」按钮，点空白不再过牌
        if (selectedIds.Count > 0)
        {
            selectedIds.Clear();
            RefreshHand();
            RefreshAction();
        }
    }

    // ------------------------------------------------------------ 操作组/倒计时
    private List<Card> SelectedCards()
    {
        var outList = new List<Card>();
        foreach (var c in Hand)
            if (c.Id.HasValue && selectedIds.Contains(c.Id.Value))
                outList.Add(c);
        return outList;
    }

    private bool CanPlaySelected()
    {
        if (!IsMyTurn) return false;
        // 复用缓冲：滑动选牌每跨一张都判定，免每次 new List
        selectedScratch.Clear();
        foreach (var c in Hand)
            if (c.Id.HasValue && selectedIds.Contains(c.Id.Value))
                selectedScratch.Add(c);
        var cards = selectedScratch;
        if (cards.Count == 0) return false;
        if (!GuandanEngine.Classify(cards, roundLevel).Valid) return false;
        if (lastPlaySeat >= 0 && lastPlaySeat != 0)
            return GuandanEngine.CanBeat(cards, lastPlayInfo, roundLevel);
        return true;
    }

    private void RefreshAction()
    {
        // 增量跳过（V1.8）：操作组绘制输入 = 是否己方回合/
        // 浮层/无牌可管/可过/可出/理牌（位置）/按钮大小与风格/
        // 安全区。滑动选牌时反复调用，输入没变就不重建三钮；
        // 回合切换这些输入必变，照常重建，行为不变。
        ulong h = 14695981039346656037UL;
        bool myTurn = IsMyTurn;
        bool canPlay = false;
        h = SigMix(h, myTurn ? 1 : 0);
        h = SigMix(h, lanPlayPending
            ? (lanPendingKind == "pass" ? 2 : 1) : 0);
        if (myTurn && overlay == "")
        {
            h = SigMix(h, noBeat ? 1 : 0);
            h = SigMix(h, grouped ? 1 : 0);
            h = SigMix(h, Mathf.RoundToInt(setScale * 1024f));
            h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
            h = SigMixStr(h, btnStyle);
            if (!noBeat)
            {
                h = SigMix(h, lastPlaySeat >= 0 && lastPlaySeat != 0
                    ? 1 : 0);
                canPlay = CanPlaySelected();
                h = SigMix(h, canPlay ? 1 : 0);
            }
        }
        if (actionSigValid && h == actionSig &&
            actionLayer.childCount == actionChildCount)
            return;
        RefreshActionBuild(canPlay);
        actionSig = h;
        actionSigValid = true;
        actionChildCount = actionLayer.childCount;
    }

    private void RefreshActionBuild(bool canPlay)
    {
        Clear(actionLayer);
        if (!IsMyTurn || overlay != "") return;
        float scale = setScale / 100f;
        float posY = HandTop() - (grouped ? 84f : 52f);
        float bw = 128f * scale;
        float bh = 54f * scale;
        float fs = 21f * scale;
        bool canPass = lastPlaySeat >= 0 && lastPlaySeat != 0;
        if (noBeat)
        {
            // 无牌可管：时钟中心-70*scale，不出中心+32*scale，
            // 图标 26*scale 在左+30*scale，文字中心左+78*scale。
            // pending 时按钮变灰改「不出中…」，等服务器确认
            Btn(actionLayer,
                lanPlayPending ? "不出…" : "不出",
                W / 2f + 32f * scale, posY, bw, bh,
                false, fs, () => { SndHaptic(); PassMine(); },
                !lanPlayPending,
                "cross", lanPlayPending, 26f * scale,
                -bw / 2f + 30f * scale,
                -bw / 2f + 78f * scale,
                lanPlayPending ? 0.72f : 1f);
            return;
        }
        if (lanPlayPending)
        {
            // 联机出牌 pending：三钮原位变灰不可点，已发的那
            // 个改「出牌…/不出…」，快照回来自动恢复
            Btn(actionLayer,
                lanPendingKind == "pass" ? "不出…" : "不出",
                W / 2f - 172f * scale, posY, bw, bh,
                false, fs, () => { }, false, "cross", true,
                27f * scale, -bw / 2f + 32f * scale,
                bw / 2f - 40f * scale, 0.72f, false);
            Btn(actionLayer, "提示", W / 2f + 32f * scale, posY,
                bw, bh, false, fs, () => { }, false, "bulb", true,
                27f * scale, -bw / 2f + 32f * scale,
                bw / 2f - 40f * scale, 0.72f, false);
            Btn(actionLayer,
                lanPendingKind == "play" ? "出牌…" : "出牌",
                W / 2f + 172f * scale, posY, bw, bh,
                false, fs, () => { }, false, "card", true,
                27f * scale, -bw / 2f + 32f * scale,
                bw / 2f - 40f * scale, 0.72f, false);
            return;
        }
        // 图标 27*scale 在左+32*scale，文字中心右-40*scale；
        // 禁用整钮 alpha0.72（照 Godot _game_btn alpha），
        // 禁用不出仍可点播报错误，禁用出牌不拦截（落到空白）
        Btn(actionLayer, "不出", W / 2f - 172f * scale, posY, bw, bh,
            false, fs, () => { SndHaptic(); PassMine(); }, true, "cross",
            !canPass, 27f * scale, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale, canPass ? 1f : 0.72f, true);
        Btn(actionLayer, "提示", W / 2f + 32f * scale, posY, bw, bh,
            false, fs, () => { SndHaptic(); Hint(); }, true, "bulb",
            false, 27f * scale, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale);
        // canPlay 由 RefreshAction 签名时算好传入，免重复 Classify
        Btn(actionLayer, "出牌", W / 2f + 172f * scale, posY, bw, bh,
            false, fs, () => { SndHaptic(); PlayMine(); }, canPlay,
            "card", !canPlay, 27f * scale, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale, canPlay ? 1f : 0.72f, false,
            canPlay);
    }

    private Vector2 ClockPos(int seat)
    {
        float scale = setScale / 100f;
        switch (seat)
        {
            case 1:
            {
                Vector2 c = SeatCenter(1);
                return new Vector2(c.x + BadgeHalfW(1) + 6f + 26f, c.y);
            }
            case 2:
            {
                Vector2 c = SeatCenter(2);
                return new Vector2(c.x, c.y + 56f); // 已出完时 y=100
            }
            case 3:
            {
                Vector2 c = SeatCenter(3);
                return new Vector2(c.x - BadgeHalfW(3) - 6f - 26f, c.y);
            }
            default:
                if (IsMyTurn)
                    return new Vector2(W / 2f - 70f * scale,
                        HandTop() - (grouped ? 84f : 52f));
                return new Vector2(W / 2f - 96f, HandTop() - 62f);
        }
    }

    private void RefreshClock()
    {
        Clear(clockLayer);
        // 重建后清数值缓存：否则同秒重建时 UpdateClockVisual
        // 以为没变化，新时钟停在初始 "15"/满环
        lastClockSec = -999;
        lastClockFill = -1f;
        lastClockUrgent = false;
        clockRoot = null;
        clockFill = null;
        clockText = null;
        clockGlow = null;
        clockAlarmParts.Clear();
        if (state != "table") return;
        if (phase != "my" && phase != "ai") return;
        if (overlay != "" && phase == "my") return;
        if (trustee && currentSeat == 0) return; // 托管不画己方时钟
        float scale = setScale / 100f;
        float size = 52f * scale;
        Vector2 pos = ClockPos(currentSeat);

        clockRoot = new GameObject("Clock", typeof(RectTransform));
        clockRoot.transform.SetParent(clockLayer, false);
        Place(clockRoot, pos.x, pos.y, size, size);
        var root = clockRoot.transform;

        // 阴影/光晕（≤5 红，平时金0.4）
        clockGlow = PanelIn(root, 0, 2f, size, size, WithA(Gold, 0.4f),
            true, size / 2f);
        clockGlow.sprite = circleSprite;
        // 外金圈 alpha0.35 厚1.6*scale
        var outer = PanelIn(root, 0, 0, size, size, WithA(Gold, 0.35f),
            true, size / 2f);
        outer.sprite = circleSprite;
        // 深蓝渐变底（圆裁）
        float gradD = size - 3.2f * scale;
        var maskGo = new GameObject("ClockMask", typeof(RectTransform),
            typeof(Image), typeof(Mask));
        maskGo.transform.SetParent(root, false);
        PlaceIn(maskGo, 0, 0, gradD, gradD);
        var maskImg = maskGo.GetComponent<Image>();
        maskImg.sprite = circleSprite;
        maskImg.raycastTarget = false;
        maskGo.GetComponent<Mask>().showMaskGraphic = false;
        GradPanelIn(maskGo.transform, 0, 0, gradD, gradD, NavyLight,
            NavyDeep, gradD / 2f);
        // 进度环轨道（金0.22，环宽4*scale）
        var track = PanelIn(root, 0, 0, size - 3f * scale,
            size - 3f * scale, WithA(Gold, 0.22f), true, size / 2f);
        track.sprite = circleSprite;
        // 进度填充（顺时针，顶部起）
        var fillGo = new GameObject("ClockFill", typeof(RectTransform),
            typeof(Image));
        fillGo.transform.SetParent(root, false);
        PlaceIn(fillGo, 0, 0, size - 3f * scale, size - 3f * scale);
        clockFill = fillGo.GetComponent<Image>();
        clockFill.sprite = circleSprite;
        clockFill.type = Image.Type.Filled;
        clockFill.fillMethod = Image.FillMethod.Radial360;
        clockFill.fillOrigin = (int)Image.Origin360.Top;
        clockFill.fillClockwise = true;
        clockFill.color = Gold;
        clockFill.raycastTarget = false;
        // 芯（盖住填充中心，留环宽4*scale）
        var core = PanelIn(root, 0, 0, size - 11f * scale,
            size - 11f * scale, NavyDeep, true, size / 2f);
        core.sprite = circleSprite;
        // 闹钟图标（y-11*scale，10*scale）
        float ay = -11f * scale;
        float ad = 10f * scale;
        var alarmRing = PanelIn(root, 0, ay, ad, ad, Gold, true, ad / 2f);
        alarmRing.sprite = circleSprite;
        clockAlarmParts.Add(alarmRing);
        var alarmHole = PanelIn(root, 0, ay, ad - 3.6f * scale,
            ad - 3.6f * scale, NavyDeep, true, ad / 2f);
        alarmHole.sprite = circleSprite;
        var handV = PanelIn(root, 0, ay - 1.6f * scale, 1.6f * scale,
            3.7f * scale, Gold, false);
        clockAlarmParts.Add(handV);
        var handD = PanelIn(root, 1.5f * scale, ay + 0.7f * scale,
            3.4f * scale, 1.6f * scale, Gold, false);
        handD.transform.localRotation = Quaternion.Euler(0, 0, -40f);
        clockAlarmParts.Add(handD);
        foreach (float sgn in new[] { -1f, 1f })
        {
            var bell = PanelIn(root, sgn * 5.5f * scale, ay - 5.5f * scale,
                3.4f * scale, 2f * scale, Gold, false);
            bell.transform.localRotation =
                Quaternion.Euler(0, 0, sgn * 45f);
            clockAlarmParts.Add(bell);
        }
        clockText = LabelIn(root, "15", 20f * scale, Cream, 0, 8f * scale,
            size, size * 0.6f);
        UpdateClockVisual();
    }

    private void UpdateClockVisual()
    {
        if (clockRoot == null || clockFill == null || clockText == null) return;
        float v = Mathf.Max(0f, countdown);
        bool noLimit = EffectiveTurnSeconds <= 0f;
        bool urgent = !noLimit && v <= 5f;
        // 只在数值真正变化时赋值：同值赋值也标脏触发重建。
        // fillAmount 量化到约 1/240 步进，肉眼仍连续。
        float fill = noLimit ? 1f
            : Mathf.Clamp01(v / EffectiveTurnSeconds);
        if (Mathf.Abs(fill - lastClockFill) >= 1f / 240f
            || fill <= 0f || fill >= 1f)
        {
            lastClockFill = fill;
            clockFill.fillAmount = fill;
        }
        int sec = noLimit ? -1 : Mathf.CeilToInt(v);
        if (sec != lastClockSec || urgent != lastClockUrgent)
        {
            lastClockSec = sec;
            lastClockUrgent = urgent;
            clockFill.color = urgent ? Color.red : Gold;
            clockText.text = noLimit ? "∞"
                : (sec >= 0 && sec < SecText.Length
                    ? SecText[sec] : sec.ToString());
            clockText.color = urgent
                ? new Color(1f, 0.45f, 0.42f) : Cream;
            if (clockGlow != null)
                clockGlow.color = urgent
                    ? new Color(1f, 0.1f, 0.1f, 0.5f)
                    : WithA(Gold, 0.4f);
            foreach (var part in clockAlarmParts)
                if (part != null)
                    part.color = urgent ? Color.red : Gold;
            // ≤5 红环脉冲：偶数秒放大 1.09
            float s = urgent && sec % 2 == 0 ? 1.09f : 1f;
            clockRoot.transform.localScale =
                new Vector3(s, s, 1f);
        }
    }

    // ------------------------------------------------------------ 气泡/特效
    private void SetBubble(int seat, string text)
    {
        bubbleText[seat] = text;
        bubbleUntil[seat] = time + 2.2f;
        // 只记脏不立即重建（V1.8）：同一回合出牌/过牌会连设
        // 两次气泡（简版+台词池覆盖）再跟 RefreshTable，原先
        // 同帧建三遍。现 RefreshTable 顺带建一次；没有
        // RefreshTable 跟随的（表情/结算台词/快照）由
        // LateUpdate 在本帧渲染前补建，出现时机不变。
        // bubbleText 立即写入，读它的接风判断等不受影响。
        bubbleDirty = true;
    }

    private void LateUpdate()
    {
        if (bubbleDirty) RefreshBubbles();
    }

    private void RefreshBubbles()
    {
        bubbleDirty = false;
        Clear(bubbleLayer);
        if (state != "table" || phase == "dealing" ||
            phase == "settlement") return;
        float margin = safeM + 12f;
        var positions = new[]
        {
            new Vector2(margin + 118f, HandTop() - 22f),
            new Vector2(margin + 140f, SafeH * 0.34f - 44f),
            new Vector2(W / 2f + 122f, 84f),
            new Vector2(W - margin - 140f, SafeH * 0.34f - 44f),
        };
        for (int seat = 0; seat < 4; seat++)
        {
            string text = bubbleText[seat];
            if (string.IsNullOrEmpty(text) || time > bubbleUntil[seat])
                continue;
            bool isEmoji = text.Length <= 2
                && EmojiTex(text) != null;
            float w = isEmoji ? 44f : MeasureText(text, 13.5f) + 24f;
            float bh = isEmoji ? 40f : 27f;
            Vector2 pos = positions[seat];
            if (seat == 2)
                pos.x = Mathf.Max(pos.x, W / 2f + 40f + w / 2f);
            Panel(bubbleLayer, pos.x, pos.y, w, bh, Gold,
                true, false, bh / 2f);
            Panel(bubbleLayer, pos.x, pos.y, w - 3.2f, bh - 3.2f,
                Color.white, true, false, (bh - 3.2f) / 2f);
            if (isEmoji)
                EmojiLabel(bubbleLayer, text, pos.x, pos.y, 30f);
            else
                Label(bubbleLayer, text, 13.5f,
                    new Color(0.12f, 0.14f, 0.20f),
                    pos.x, pos.y, w - 8f, 24);
        }
    }

    private class FxPart
    {
        public string Kind = "";
        public RectTransform Rt;
        public Image Img;
        public int Index;
        public float Delay;
        public Color BaseColor;
        public Vector2 BasePos; // pt 坐标（y 向下）
        public Vector2 Pos;
        public Vector2 Vel;
        public readonly List<RectTransform> Segs =
            new List<RectTransform>();
    }

    private FxPart AddFxPart(string kind, GameObject go, int index,
        Color color, Vector2 basePos, float delay = 0f)
    {
        var part = new FxPart
        {
            Kind = kind,
            Rt = go.GetComponent<RectTransform>(),
            Img = go.GetComponent<Image>(),
            Index = index,
            BaseColor = color,
            BasePos = basePos,
            Pos = basePos,
            Delay = delay,
        };
        fxParts.Add(part);
        return part;
    }

    private static void SetFxPos(RectTransform rt, Vector2 pt)
    {
        rt.anchoredPosition = new Vector2(pt.x - W / 2f, H / 2f - pt.y);
    }

    // 客人事件只有大字文案时反推 kind/张数（花色未知用 ★）
    private void ShowFx(string text)
    {
        fxKind = "";
        fxCount = 0;
        fxSuit = "★";
        if (text == "天王炸") { fxKind = "jokerBomb"; fxCount = 4; }
        else if (text == "同花顺") { fxKind = "sflush"; fxCount = 5; }
        else if (text == "顺子") { fxKind = "straight"; fxCount = 5; }
        else if (text == "钢板") { fxKind = "trioSeq"; fxCount = 6; }
        else if (text == "三连对") { fxKind = "pairSeq"; fxCount = 6; }
        else if (text.EndsWith("张炸弹"))
        {
            fxKind = "bomb";
            string[] cn = { "", "", "", "", "四", "五", "六", "七",
                "八", "九", "十" };
            for (int i = 4; i < cn.Length; i++)
                if (text.StartsWith(cn[i])) fxCount = i;
            if (fxCount == 0) fxCount = 4;
        }
        fxOrigin = new Vector2(W / 2f, SafeH * 0.38f);
        BuildFx(text);
    }

    private void ShowFx(ComboInfo info, List<Card> cards, int seat)
    {
        string word = FxWord(info, cards.Count);
        if (word == "") return;
        fxKind = info.Type;
        fxCount = cards.Count;
        fxSuit = "★";
        foreach (var c in cards)
            if (!string.IsNullOrEmpty(c.Suit)) { fxSuit = c.Suit; break; }
        fxOrigin = PlayedCenter(seat);
        BuildFx(word);
    }

    // 特效（照 Godot _draw_fx/_fx_ring/_fx_band/_spawn_sparks）：
    // 中心 (W/2, SafeH*0.38)，时长 1.15，0.72 后淡出，
    // 大字 easeOutBack(t/0.30) 生长；图元用 PanelIn/Label 拼，
    // 每帧只改 transform/颜色不重建。
    private void BuildFx(string text)
    {
        Clear(fxLayer);
        fxParts.Clear();
        fxGroup = null;
        fxRoot = new GameObject("FxRoot", typeof(RectTransform),
            typeof(CanvasGroup));
        fxRoot.transform.SetParent(fxLayer, false);
        Full(fxRoot);
        var root = fxRoot.transform;
        Vector2 center = new Vector2(W / 2f, SafeH * 0.38f);

        if (fxKind == "jokerBomb")
        {
            var flash = Panel(root, W / 2f, H / 2f, W, H,
                new Color(1f, 0.82f, 0.30f, 0f), false);
            AddFxPart("flash", flash.gameObject, 0,
                new Color(1f, 0.82f, 0.30f, 0.30f), center);
            for (int i = 0; i < 12; i++)
            {
                var ray = Panel(root, center.x, center.y, 10f, 5f,
                    new Color(1f, 0.85f, 0.35f, 0.75f), true, false,
                    2.5f);
                AddFxPart("ray", ray.gameObject, i,
                    new Color(1f, 0.85f, 0.35f, 0.75f), center);
            }
            AddFxRing(root, center, new Color(1f, 0.85f, 0.35f), 0f);
        }
        else if (fxKind == "bomb")
        {
            for (int i = 0; i < 3; i++)
            {
                var col = new Color(1f, 0.45f - i * 0.08f, 0.10f,
                    0.30f - i * 0.08f);
                var fire = Panel(root, center.x, center.y, 60f, 60f,
                    col, true, false, 30f);
                fire.sprite = circleSprite;
                AddFxPart("fire", fire.gameObject, i, col, center);
            }
            AddFxRing(root, center, new Color(1f, 0.55f, 0.15f), 0f);
            AddFxRing(root, center, new Color(1f, 0.80f, 0.30f),
                0.12f);
        }
        else if (fxKind == "sflush" || fxKind == "straight")
        {
            Color bandCol = fxKind == "sflush"
                ? new Color(1f, 0.80f, 0.25f)
                : new Color(0.35f, 0.85f, 0.80f);
            for (int i = 0; i < 5; i++)
            {
                var col = WithA(bandCol, 0.30f - i * 0.05f);
                var band = Panel(root, center.x, center.y, 231f, 70f,
                    col, false);
                band.transform.localRotation =
                    Quaternion.Euler(0, 0, 34.8f);
                AddFxPart("band", band.gameObject, i, col, center);
            }
            foreach (float dy in new[] { -58f, 58f })
            {
                var col = WithA(bandCol, 0.65f);
                var line = Panel(root, W / 2f, center.y + dy,
                    W - 120f, 2.5f, col, false);
                AddFxPart("bandline", line.gameObject, 0, col,
                    new Vector2(W / 2f, center.y + dy));
            }
            if (fxKind == "sflush")
                for (int i = 0; i < 9; i++)
                {
                    var glyph = Label(root, fxSuit, 26f,
                        new Color(1f, 0.84f, 0.35f, 0.85f),
                        center.x + (i - 4) * 44f, center.y + 70f,
                        44f, 34f);
                    AddFxPart("glyph", glyph.gameObject, i,
                        new Color(1f, 0.84f, 0.35f, 0.85f),
                        new Vector2(center.x + (i - 4) * 44f,
                            center.y + 70f));
                }
        }
        else if (fxKind == "trioSeq")
        {
            float plateW = Mathf.Min(W * 0.46f, 380f);
            var plate = new GameObject("FxPlate", typeof(RectTransform));
            plate.transform.SetParent(root, false);
            Place(plate, center.x, center.y, plateW, 118f);
            var pt = plate.transform;
            PanelIn(pt, 0, 8f, plateW, 118f,
                new Color(0f, 0f, 0f, 0.5f), true, 14f);
            PanelIn(pt, 0, 0, plateW, 118f,
                new Color(1f, 0.82f, 0.35f, 0.95f), true, 18f);
            GradPanelIn(pt, 0, 0, plateW - 6f, 112f,
                new Color(0.72f, 0.76f, 0.82f, 0.96f),
                new Color(0.38f, 0.42f, 0.50f, 0.96f), 15f);
            foreach (float bx in new[] { -168f, 168f })
            foreach (float by in new[] { -34f, 34f })
            {
                var bolt = PanelIn(pt, bx, by, 10f, 10f,
                    new Color(0.25f, 0.28f, 0.34f), true, 5f);
                bolt.sprite = circleSprite;
            }
            AddFxPart("plate", plate, 0, Color.white, center);
            AddFxRing(root, new Vector2(center.x, center.y + 52f),
                new Color(0.80f, 0.85f, 0.92f), 0.34f);
        }
        else if (fxKind == "pairSeq")
        {
            Color[] cols =
            {
                new Color(1f, 0.78f, 0.28f),
                new Color(0.55f, 0.90f, 1f),
                new Color(1f, 0.55f, 0.65f),
            };
            for (int i = 0; i < 3; i++)
            for (int side = 0; side < 2; side++)
            {
                var col = WithA(cols[i], side == 0 ? 0.9f : 0.55f);
                var arc = new GameObject("FxArc",
                    typeof(RectTransform));
                arc.transform.SetParent(root, false);
                Full(arc);
                var part = AddFxPart("arc", arc, i * 2 + side, col,
                    center);
                for (int k = 0; k < 24; k++)
                {
                    var seg = Panel(arc.transform, center.x, center.y,
                        10f, 7f, col, true, false, 3.5f);
                    part.Segs.Add(seg.GetComponent<RectTransform>());
                }
            }
        }

        // 火花（炸弹类 44 / 其他 26，从出牌区中心喷出）
        bool bombLike = fxKind == "bomb" || fxKind == "jokerBomb";
        int sparkN = bombLike ? 44 : 26;
        Color[] sparkCols =
        {
            new Color(1f, 0.80f, 0.25f), new Color(1f, 0.55f, 0.12f),
            new Color(0.95f, 0.30f, 0.10f),
            new Color(1f, 0.92f, 0.60f),
        };
        for (int i = 0; i < sparkN; i++)
        {
            float ang = (float)rng.NextDouble() * Mathf.PI * 2f;
            float dist = 70f + (float)rng.NextDouble() * 190f;
            float r = 2f + (float)rng.NextDouble() * 3f;
            var col = sparkCols[i % 4];
            var spark = Panel(root, fxOrigin.x, fxOrigin.y, r * 2f,
                r * 2f, col, true, false, r);
            spark.sprite = circleSprite;
            var part = AddFxPart("spark", spark.gameObject, i, col,
                fxOrigin);
            part.Vel = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) *
                dist / 0.55f;
        }

        // 大字（字号照 Godot，影 +2/+2）
        float size = 52f;
        if (fxKind == "jokerBomb") size = 76f;
        else if (fxKind == "sflush") size = 64f;
        else if (fxKind == "trioSeq" || fxKind == "pairSeq") size = 60f;
        else if (fxKind == "straight") size = 52f;
        else if (fxKind == "bomb")
            size = 58f + Mathf.Min(22f, fxCount * 3f);
        fxShadowLabel = Label(root, text, size,
            new Color(0.35f, 0.05f, 0.02f, 0.75f),
            center.x + 2f, center.y + 2f, 720f, size + 24f);
        Color ink = new Color(1f, 0.86f, 0.38f);
        if (fxKind == "straight") ink = new Color(0.55f, 0.95f, 0.88f);
        else if (fxKind == "trioSeq") ink = new Color(0.16f, 0.18f, 0.24f);
        fxLabel = Label(root, text, size, ink, center.x, center.y,
            720f, size + 24f);
        fxT = 0f;
        UpdateFx(0f);
    }

    private void AddFxRing(Transform root, Vector2 center, Color col,
        float delay)
    {
        var ring = Panel(root, center.x, center.y, 80f, 80f,
            WithA(col, 0.8f), false);
        ring.sprite = RingSprite(0.982f);
        ring.type = Image.Type.Simple;
        AddFxPart("ring", ring.gameObject, 0, col, center, delay);
    }

    private void UpdateFx(float dt)
    {
        if (fxT < 0f) return;
        fxT += dt;
        // 震屏（炸弹/天王炸前 0.42s，照 Godot shake_x）
        float shakeX = 0f;
        if (fxT < 0.42f && (fxKind == "bomb" || fxKind == "jokerBomb"))
        {
            float amp = fxKind == "jokerBomb"
                ? 9f : Mathf.Min(8f, 3f + fxCount * 0.7f);
            shakeX = Mathf.Sin(fxT * 55f) * amp * (1f - fxT / 0.42f);
        }
        if (tableLayer != null)
        {
            if (tableRt == null)
                tableRt = tableLayer.GetComponent<RectTransform>();
            tableRt.anchoredPosition = new Vector2(shakeX, 0f);
        }
        if (fxT > 1.15f)
        {
            fxT = -1f;
            fxRoot = null; fxGroup = null;
            fxLabel = null;
            fxShadowLabel = null;
            fxParts.Clear();
            if (phase != "tribute") Clear(fxLayer);
            return;
        }
        float t = fxT;
        float fade = Mathf.Clamp01(1f - Mathf.Max(0f, t - 0.72f) / 0.43f);
        float grow = EaseOutBack(Mathf.Clamp01(t / 0.30f));
        if (fxRoot != null)
        {
            if (fxGroup == null)
                fxGroup = fxRoot.GetComponent<CanvasGroup>();
            if (fxGroup != null) fxGroup.alpha = fade;
        }
        // StyleText 已 0.5 缩放实现小数号，生长须 0.5*grow 防双倍字号
        if (fxLabel != null)
        {
            fxLabel.transform.localScale =
                new Vector3(0.5f * grow, 0.5f * grow, 1f);
            var c = fxLabel.color; c.a = fade; fxLabel.color = c;
        }
        if (fxShadowLabel != null)
        {
            fxShadowLabel.transform.localScale =
                new Vector3(0.5f * grow, 0.5f * grow, 1f);
            var c = fxShadowLabel.color;
            c.a = 0.75f * fade;
            fxShadowLabel.color = c;
        }
        Vector2 center = new Vector2(W / 2f, SafeH * 0.38f);
        foreach (var part in fxParts)
        {
            if (part.Rt == null) continue;
            switch (part.Kind)
            {
                case "flash":
                    part.Img.color = WithA(part.BaseColor,
                        part.BaseColor.a * Mathf.Clamp01(t / 0.15f));
                    break;
                case "ray":
                {
                    float ang = Mathf.PI * 2f * part.Index / 12f +
                        t * 0.6f;
                    float len = Mathf.Lerp(60f, 560f,
                        EaseOutCubic(Mathf.Clamp01(t / 0.5f)));
                    var dir = new Vector2(Mathf.Cos(ang),
                        Mathf.Sin(ang));
                    part.Rt.sizeDelta = new Vector2(len, 5f);
                    SetFxPos(part.Rt, center + dir * len / 2f);
                    part.Rt.localRotation = Quaternion.Euler(0, 0,
                        -ang * Mathf.Rad2Deg);
                    break;
                }
                case "ring":
                {
                    float rt2 = Mathf.Max(0f, t - part.Delay);
                    float rr = Mathf.Lerp(40f, 330f,
                        EaseOutCubic(Mathf.Clamp01(rt2 / 0.55f)));
                    part.Rt.sizeDelta = new Vector2(rr * 2f, rr * 2f);
                    SetFxPos(part.Rt, part.BasePos);
                    part.Img.color = WithA(part.BaseColor,
                        0.8f * Mathf.Clamp01(1f - rt2 / 0.8f));
                    part.Rt.gameObject.SetActive(t >= part.Delay);
                    break;
                }
                case "fire":
                {
                    float fr = Mathf.Lerp(30f, 190f + fxCount * 14f,
                        EaseOutCubic(Mathf.Clamp01(t / 0.45f)));
                    float d = (fr - part.Index * 26f) * 2f;
                    part.Rt.gameObject.SetActive(d > 4f);
                    if (d > 4f)
                        part.Rt.sizeDelta = new Vector2(d, d);
                    break;
                }
                case "band":
                {
                    float sweep = Mathf.Lerp(-W * 0.6f, W * 0.6f,
                        EaseOutCubic(Mathf.Clamp01(t / 0.65f)));
                    SetFxPos(part.Rt, new Vector2(
                        center.x + sweep - part.Index * 46f, center.y));
                    break;
                }
                case "glyph":
                {
                    float rise = EaseOutCubic(Mathf.Clamp01(t / 0.9f)) *
                        (120f + (part.Index % 3) * 26f);
                    SetFxPos(part.Rt, new Vector2(part.BasePos.x,
                        part.BasePos.y - rise));
                    break;
                }
                case "plate":
                {
                    float drop = EaseOutCubic(
                        Mathf.Clamp01(t / 0.34f));
                    SetFxPos(part.Rt, new Vector2(center.x,
                        center.y - (1f - drop) * 120f));
                    break;
                }
                case "arc":
                {
                    int i = part.Index / 2;
                    int side = part.Index % 2;
                    float rr = (86f + i * 30f) * grow;
                    float a0 = (side == 0 ? Mathf.PI * 1.05f
                        : Mathf.PI * 0.05f) + t * 0.5f;
                    float a1 = (side == 0 ? Mathf.PI * 1.95f
                        : Mathf.PI * 0.95f) + t * 0.5f;
                    for (int k = 0; k < part.Segs.Count; k++)
                    {
                        float aa = Mathf.Lerp(a0, a1,
                            k / (float)part.Segs.Count);
                        float ab = Mathf.Lerp(a0, a1,
                            (k + 1) / (float)part.Segs.Count);
                        var pa = center + new Vector2(
                            Mathf.Cos(aa), Mathf.Sin(aa)) * rr;
                        var pb = center + new Vector2(
                            Mathf.Cos(ab), Mathf.Sin(ab)) * rr;
                        var seg = part.Segs[k];
                        seg.sizeDelta = new Vector2(
                            Vector2.Distance(pa, pb) + 2f, 7f);
                        SetFxPos(seg, (pa + pb) / 2f);
                        seg.localRotation = Quaternion.Euler(0, 0,
                            -Mathf.Atan2(pb.y - pa.y, pb.x - pa.x) *
                            Mathf.Rad2Deg);
                    }
                    break;
                }
                case "spark":
                {
                    if (dt > 0f)
                    {
                        part.Vel = part.Vel *
                            Mathf.Pow(0.12f, dt) +
                            new Vector2(0f, 260f) * dt;
                        part.Pos += part.Vel * dt;
                    }
                    SetFxPos(part.Rt, part.Pos);
                    part.Img.color = WithA(part.BaseColor,
                        Mathf.Clamp01(1f - t / 0.95f));
                    break;
                }
            }
        }
    }

    // ------------------------------------------------------------ 对局流程
    private void RandomizeAi()
    {
        names[0] = "你";
        // 四角色音色：己方男一、座位1男二、座位2女一、座位3女二
        names[1] = PickName(NamePoolMale2, names[1]);
        names[2] = PickName(NamePoolFemale, names[2]);
        names[3] = PickName(NamePoolFemale2, names[3]);
        string male = "male" + (rng.Next(0, 4) + 1);
        var femalePool = new List<string>
            { "female1", "female2", "female3", "female4" };
        var females = new List<string>();
        for (int i = 0; i < 2; i++)
        {
            int pick = rng.Next(0, femalePool.Count);
            females.Add(femalePool[pick]);
            femalePool.RemoveAt(pick);
        }
        avatarKeys = new[] { "self", male, females[0], females[1] };
    }

    private string PickName(string[] pool, string avoid)
    {
        string pick = pool[rng.Next(0, pool.Length)];
        int guard = 0;
        while (pick == avoid && guard++ < 8)
            pick = pool[rng.Next(0, pool.Length)];
        return pick;
    }

    private void StartGame(string m)
    {
        LanPrepareSingleGame();
        LanResetMatchRules();
        mode = m;
        teamLevelIdx[0] = 0;
        teamLevelIdx[1] = 0;
        roundLevel = 2;
        lastFinish = new List<int>();
        matchOver = false;
        trustee = false;
        RandomizeAi();
        overlay = "";
        ResetOverlayState();
        Clear(overlayLayer);
        ShowTable();
        StartRound(true);
    }

    private void RestartRound()
    {
        if (LanInterceptRestart()) return;
        if (state != "table") return;
        trustee = false;
        matchOver = false;
        overlay = "";
        ResetOverlayState();
        Clear(overlayLayer);
        StartRound(true);
    }

    private void NextRound()
    {
        if (LanInterceptNextRound()) return;
        Clear(overlayLayer);
        overlay = "";
        ResetOverlayState();
        if (mode == "quick") { GoHome(); return; }
        if (matchOver)
        {
            teamLevelIdx[0] = 0;
            teamLevelIdx[1] = 0;
            roundLevel = 2;
            lastFinish = new List<int>();
            matchOver = false;
            trustee = false;
            LanResetMatchRules();
            RandomizeAi();
            StartRound(true);
            return;
        }
        StartRound(false);
    }

    private void PlayAgainQuick()
    {
        // 快速开始再来一局：重抽 AI、从打 2 开始（照 Godot play_again）
        Clear(overlayLayer);
        overlay = "";
        ResetOverlayState();
        teamLevelIdx[0] = 0;
        teamLevelIdx[1] = 0;
        roundLevel = 2;
        lastFinish = new List<int>();
        matchOver = false;
        trustee = false;
        RandomizeAi();
        StartRound(true);
    }

    private void GoHome()
    {
        bool wasQuick = mode == "quick" && phase == "settlement";
        string quickNote = settlementTitle;
        if (LanInterceptGoHome()) return;
        SetPeek(false); // 防按住透明残留到首页/下一局
        gameToken++;
        trustee = false;
        phase = "idle";
        firstMarkSeat = -1;
        noBeat = false;
        aiThinkingSeat = -1;
        aiHasPending = false; aiDecideSeq++;
        fxT = -1f;
        fxRoot = null; fxGroup = null;
        fxParts.Clear();
        if (tableLayer != null)
            if (tableRt == null)
                tableRt = tableLayer.GetComponent<RectTransform>();
            tableRt.anchoredPosition = Vector2.zero;
        Clear(fxLayer);
        Clear(dealLayer);
        dealBacks.Clear();
        dealMyCards.Clear();
        dealPiles.Clear();
        dealDeck.Clear();
        dealBlocker = null;
        if (firstMarkObj != null)
        {
            Destroy(firstMarkObj);
            firstMarkObj = null;
        }
        BuildHome();
        if (wasQuick && quickNote != "")
            ShowToast("快速开始结果：" + quickNote);
    }

    private void StartRound(bool first)
    {
        gameToken++;
        hands = LanDealHands(roundLevel);
        allPlayedCards.Clear();
        allPlayedIds.Clear();
        finished = new List<int>();
        for (int seat = 0; seat < 4; seat++)
        {
            playedCards[seat] = new List<Card>();
            passFlag[seat] = false;
            comboName[seat] = "";
            bubbleText[seat] = "";
            bubbleUntil[seat] = 0f;
            counts[seat] = 0;
        }
        lastPlaySeat = -1;
        lastPlayInfo = null;
        selectedIds.Clear();
        passes = 0;
        jiefengSeat = -1;
        bombCount = 0;
        hintStep = 0;
        sfCycleSuit = "";
        grouped = false;
        groupedGroups = new List<GroupColumn>();
        noBeat = false;
        aiThinkingSeat = -1;
        aiHasPending = false; aiDecideSeq++;
        settleDelay = -1f;
        tributeT = -1f;
        countdown = EffectiveTurnSeconds;
        tributeNote = "";

        int leader;
        string note;
        if (first || lastFinish.Count != 4)
        {
            leader = GuandanEngine.FirstLeaderHearts3(hands);
            note = "红桃 3 先出";
        }
        else if (!RoomCfg.Tribute)
        {
            leader = lastFinish[0];
            note = "无进还贡，头游先出";
            tributeNote = "";
        }
        else
        {
            leader = DoTribute(out note);
            tributeNote = note;
        }
        pendingLeader = leader;
        pendingNote = note;
        currentSeat = leader;
        firstMarkSeat = leader;
        dealT = 0f;
        dealCountShown = -1;
        phase = "dealing";
        fxT = -1f;
        fxRoot = null; fxGroup = null;
        fxParts.Clear();
        Clear(fxLayer);
        if (tableLayer != null)
            if (tableRt == null)
                tableRt = tableLayer.GetComponent<RectTransform>();
            tableRt.anchoredPosition = Vector2.zero;
        broadcast = "发牌中…";
        BuildDealLayer();
        RefreshTable();
        LanOnStartRound();
    }

    // 进贡/还贡/抗贡（照 main.gd _do_tribute），返回先出座位
    private int DoTribute(out string note)
    {
        var plan = GuandanEngine.TributePlan(lastFinish, hands, roundLevel);
        var notes = new List<string>();
        if (plan.AntiTribute)
        {
            foreach (int giver in plan.Givers)
                notes.Add(names[giver] + " 抗贡");
            note = string.Join("；", notes.ToArray()) + "。";
            return plan.Leader;
        }
        var applied = GuandanEngine.ApplyTribute(hands, lastFinish, roundLevel);
        hands = applied.Hands;
        foreach (var t in applied.Transfers)
        {
            notes.Add(names[t.Giver] + " 进贡 " + CardName(t.Gift) +
                " 给 " + names[t.Receiver]);
        }
        note = string.Join("；", notes.ToArray()) + "。";
        return applied.Leader;
    }

    private static string CardName(Card c)
    {
        if (c == null) return "";
        if (c.Rank == "大王" || c.Rank == "小王") return c.Rank;
        return c.Suit + c.Rank;
    }

    private Vector2 PilePos(int seat)
    {
        float sideX = Mathf.Min(198f, SafeW * 0.27f);
        switch (seat)
        {
            case 1: return new Vector2(safeM + sideX, SafeH * 0.38f);
            case 2: return new Vector2(W / 2f,
                Mathf.Max(130f, SafeH * 0.26f));
            case 3: return new Vector2(W - safeM - sideX,
                SafeH * 0.38f);
            default: return new Vector2(W / 2f, HandTop() - 66f);
        }
    }


    // Kf 无分配版：发牌每帧百余张牌调用，数组版每 call 分配
    // 两个 float[]，WebGL 下 GC 压力大；标量版数学完全一致。
    private static float Kf3(float t, float v0, float v1, float v2,
        float t0, float t1, float t2)
    {
        if (t <= t0) return v0;
        if (t <= t1)
        {
            float span = t1 - t0;
            return Mathf.Lerp(v0, v1, span <= 0f ? 1f : (t - t0) / span);
        }
        if (t <= t2)
        {
            float span = t2 - t1;
            return Mathf.Lerp(v1, v2, span <= 0f ? 1f : (t - t1) / span);
        }
        return v2;
    }

    private static float Kf4(float t, float v0, float v1, float v2,
        float v3, float t0, float t1, float t2, float t3)
    {
        if (t <= t0) return v0;
        if (t <= t1)
        {
            float span = t1 - t0;
            return Mathf.Lerp(v0, v1, span <= 0f ? 1f : (t - t0) / span);
        }
        if (t <= t2)
        {
            float span = t2 - t1;
            return Mathf.Lerp(v1, v2, span <= 0f ? 1f : (t - t1) / span);
        }
        if (t <= t3)
        {
            float span = t3 - t2;
            return Mathf.Lerp(v2, v3, span <= 0f ? 1f : (t - t2) / span);
        }
        return v3;
    }

    private static float Kf5(float t, float v0, float v1, float v2,
        float v3, float v4, float t0, float t1, float t2, float t3,
        float t4)
    {
        if (t <= t0) return v0;
        if (t <= t1)
        {
            float span = t1 - t0;
            return Mathf.Lerp(v0, v1, span <= 0f ? 1f : (t - t0) / span);
        }
        if (t <= t2)
        {
            float span = t2 - t1;
            return Mathf.Lerp(v1, v2, span <= 0f ? 1f : (t - t1) / span);
        }
        if (t <= t3)
        {
            float span = t3 - t2;
            return Mathf.Lerp(v2, v3, span <= 0f ? 1f : (t - t2) / span);
        }
        if (t <= t4)
        {
            float span = t4 - t3;
            return Mathf.Lerp(v3, v4, span <= 0f ? 1f : (t - t3) / span);
        }
        return v4;
    }

    private static Vector2 Bezier(Vector2 a, Vector2 c, Vector2 b,
        float t)
    {
        float u = 1f - t;
        return a * (u * u) + c * (2f * u * t) + b * (t * t);
    }

    private static float EaseInOut(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    // 发牌牌定位：pos 为 pt（y 向下），rot 为 Godot 顺时针角度
    private static void SetDealCard(RectTransform rt, CanvasGroup group,
        Vector2 pos, float rotDeg, float scale, float alpha)
    {
        if (rt == null) return;
        bool show = alpha > 0.003f;
        if (rt.gameObject.activeSelf != show)
            rt.gameObject.SetActive(show);
        if (!show) return;
        rt.anchoredPosition = new Vector2(pos.x - W / 2f,
            H / 2f - pos.y);
        rt.localRotation = Quaternion.Euler(0, 0, -rotDeg);
        rt.localScale = new Vector3(scale, scale, 1f);
        if (group != null) group.alpha = Mathf.Clamp01(alpha);
    }

    // 发牌层（照 Godot _draw_dealing）：拦截层 + 三家落摞 + 己方
    // 牌面飞 + 三家牌背飞 + 中央牌堆呼吸圈 + 发牌中胶囊 + 级牌提示
    private void BuildDealLayer()
    {
        Clear(dealLayer);
        dealBacks.Clear();
        dealMyCards.Clear();
        dealPiles.Clear();
        dealDeck.Clear();
        dealBlocker = null;
        dealMyCards.Clear();
        dealPiles.Clear();
        dealDeck.Clear();
        dealRing = null;
        dealPillGroup = null;
        dealLevelPrompt = null;
        dealLevelGroup = null;
        dealBackGroups.Clear();
        dealMyGroups.Clear();
        dealPileGroups.Clear();
        dealDeckGroups.Clear();
        dealMyDone.Clear();
        dealPileDone.Clear();
        dealMyPlateau.Clear();
        dealRingImg = null;
        Vector2 deck = new Vector2(W / 2f, SafeH * 0.40f);

        // 发牌期拦截顶/底栏按钮与牌桌点按（不可跳过，照 Godot
        // _press dealing 吞掉全部点按；浮层另在 OpenOverlay 守卫）
        dealBlocker = new GameObject("DealBlocker",
            typeof(RectTransform), typeof(Image));
        dealBlocker.transform.SetParent(dealLayer, false);
        Full(dealBlocker);
        var blockerImg = dealBlocker.GetComponent<Image>();
        blockerImg.color = new Color(0f, 0f, 0f, 0f);
        blockerImg.raycastTarget = true;

        // 三家落摞（飞牌之下）：每家 8 张牌背 36 宽
        foreach (int seat in new[] { 1, 2, 3 })
        {
            float rot = seat == 1 ? -90f : (seat == 3 ? 90f : 0f);
            for (int i = 0; i < 8; i++)
            {
                var back = CardBack(dealLayer, PilePos(seat).x,
                    PilePos(seat).y, 36f);
                var pileGroup = back.AddComponent<CanvasGroup>();
                pileGroup.alpha = 0f;
                back.SetActive(false);
                var rt = back.GetComponent<RectTransform>();
                rt.localRotation = Quaternion.Euler(0, 0, -rot);
                dealPiles.Add(rt);
                dealPileGroups.Add(pileGroup);
                dealPileDone.Add(false);
            }
        }

        // 己方牌面（按手牌序飞入）
        float cw = CardW();
        foreach (var card in Hand)
        {
            var go = CardView(dealLayer, card, deck.x, deck.y, cw,
                false, false);
            var myGroup = go.AddComponent<CanvasGroup>();
            myGroup.alpha = 0f;
            go.SetActive(false);
            dealMyCards.Add(go.GetComponent<RectTransform>());
            dealMyGroups.Add(myGroup);
            dealMyDone.Add(false);
            dealMyPlateau.Add(false);
        }

        // 三家飞牌背：56 手中非己方 42 手，每手 2 张（末手 1 张）
        int[] seatOrder = { 0, 3, 2, 1 };
        for (int emission = 0; emission < 56; emission++)
        {
            int seat = seatOrder[emission % 4];
            if (seat == 0) continue;
            int pairCount = emission / 4 < 13 ? 2 : 1;
            for (int pair = 0; pair < pairCount; pair++)
            {
                var back = CardBack(dealLayer, deck.x, deck.y, 36f);
                var backGroup = back.AddComponent<CanvasGroup>();
                backGroup.alpha = 0f;
                back.SetActive(false);
                dealBacks.Add(back.GetComponent<RectTransform>());
                dealBackGroups.Add(backGroup);
            }
        }

        // 中央牌堆：金色呼吸光圈 + 三层牌背 46 宽 ±5°
        var ring = Panel(dealLayer, deck.x, deck.y, 90f, 90f,
            WithA(Gold, 0.34f), false);
        ring.sprite = RingSprite(0.956f);
        ring.type = Image.Type.Simple;
        dealRing = ring.GetComponent<RectTransform>();
        dealRingImg = ring;
        for (int i = 0; i < 3; i++)
        {
            var back = CardBack(dealLayer, deck.x, deck.y, 46f);
            var deckGroup = back.AddComponent<CanvasGroup>();
            deckGroup.alpha = 0f;
            dealDeck.Add(back.GetComponent<RectTransform>());
            dealDeckGroups.Add(deckGroup);
        }

        // 「发牌中…」胶囊（牌堆下方 +64）
        {
            float tw = MeasureText("发牌中…", 15f);
            float pillW = tw + 32f;
            float pillH = 15f * 1.25f + 12f;
            var pill = new GameObject("DealPill", typeof(RectTransform),
                typeof(CanvasGroup));
            pill.transform.SetParent(dealLayer, false);
            Place(pill, W / 2f, SafeH * 0.40f + 64f, pillW, pillH);
            dealPillGroup = pill.GetComponent<CanvasGroup>();
            dealPillGroup.alpha = 0f;
            PanelIn(pill.transform, 0, 0, pillW, pillH,
                WithA(Gold, 0.55f), true, pillH / 2f);
            PanelIn(pill.transform, 0, 0, pillW - 2f, pillH - 2f,
                new Color(0f, 0f, 0f, 0.45f), true, pillH / 2f);
            LabelIn(pill.transform, "发牌中…", 15f, GoldLight, 0, 0,
                pillW, pillH);
        }

        // 中央级牌提示 308x124（2.14 浮现，照 Godot _draw_level_prompt）
        {
            var prompt = new GameObject("DealLevel",
                typeof(RectTransform), typeof(CanvasGroup));
            prompt.transform.SetParent(dealLayer, false);
            Place(prompt, W / 2f, SafeH * 0.42f, 308f, 124f);
            dealLevelPrompt = prompt.GetComponent<RectTransform>();
            dealLevelGroup = prompt.GetComponent<CanvasGroup>();
            dealLevelGroup.alpha = 0f;
            prompt.SetActive(false);
            var pt = prompt.transform;
            PanelIn(pt, 0, 0, 308f, 124f, Gold, true, 18f);
            PanelIn(pt, 0, 0, 304.8f, 120.8f,
                new Color(Navy.r, Navy.g, Navy.b, 0.92f), true, 16.4f);
            string rankText = GuandanEngine.RankText(roundLevel);
            PanelIn(pt, -99f, 0, 62f, 88f, Gold, true, 10f);
            GradPanelIn(pt, -99f, 0, 58.8f, 84.8f, Color.white,
                new Color(0.96f, 0.94f, 0.88f), 9f);
            LabelIn(pt, rankText, 40f, CardRed, -99f, -16f, 62f, 50f);
            LabelIn(pt, "♥", 22f, CardRed, -99f, 19f, 62f, 30f);
            float bw = MeasureText("级牌", 11f) + 14f;
            float bh = 11f * 1.25f + 4f;
            float bx = -68f - bw / 2f + 6f;
            PanelIn(pt, bx, -50f + bh / 2f, bw, bh,
                new Color(0.96f, 0.45f, 0.07f), true, bh / 2f);
            LabelIn(pt, "级牌", 11f, Color.white, bx, -50f + bh / 2f,
                bw, bh);
            LabelInLeft(pt, "本局打 " + rankText, 26f, GoldLight,
                -50f, -17f);
            LabelInLeft(pt, "逢人配 ♥" + rankText, 16f, Cream,
                -50f, 18f);
        }
        UpdateDealing(0f);
    }

    // 首出徽章（照 Godot _draw_first_mark）：宽98 中心(w-safeM-64,92)，
    // 整局保留到首出/过牌（firstMarkSeat 清 -1 时消失），箭头圆+星+呼吸
    private void RefreshFirstMark()
    {
        // 增量跳过（V1.8）：输入（座位/风格/安全区/名字/显隐）
        // 没变就不销毁重建；入场/呼吸动画按绝对时间算，
        // 跳过不影响动画。外部已销毁对象时签名对不上实物，
        // 靠 firstMarkObj 空否校验强制重建。
        bool visible = state == "table" && firstMarkSeat >= 0 &&
            phase != "settlement";
        ulong h = 14695981039346656037UL;
        h = SigMix(h, visible ? 1 : 0);
        if (visible)
        {
            h = SigMix(h, firstMarkSeat);
            h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
            h = SigMixStr(h, btnStyle);
            h = SigMixStr(h, names[firstMarkSeat]);
        }
        if (firstMarkSigValid && h == firstMarkSig &&
            visible == (firstMarkObj != null))
            return;
        firstMarkSig = h;
        firstMarkSigValid = true;
        if (firstMarkObj != null)
        {
            firstMarkObj.SetActive(false);
            Destroy(firstMarkObj);
            firstMarkObj = null;
            firstMarkInner = null;
            firstMarkGroup = null;
            firstMarkGlow = null;
            firstMarkStars.Clear();
        }
        if (state != "table" || firstMarkSeat < 0 ||
            phase == "settlement") return;
        firstMarkAccent = btnStyle == "esport" ? Neon : Gold;
        var root = new GameObject("FirstMark", typeof(RectTransform));
        root.transform.SetParent(tableLayer, false);
        Full(root);
        // 独立子画布：入场位移/光晕星星呼吸只重建本层，
        // 不连带根 Canvas（FPS）；纯装饰无 Raycaster 不吃点击
        root.AddComponent<Canvas>();
        root.transform.SetSiblingIndex(
            clockLayer.GetSiblingIndex() + 1);
        firstMarkObj = root;
        var inner = new GameObject("FirstMarkInner", typeof(RectTransform),
            typeof(CanvasGroup));
        inner.transform.SetParent(root.transform, false);
        Place(inner, W - safeM - 64f, 92f, 98f, 46f);
        firstMarkInner = inner.GetComponent<RectTransform>();
        firstMarkGroup = inner.GetComponent<CanvasGroup>();
        var t = inner.transform;
        firstMarkGlow = PanelIn(t, 0, 0, 104f, 52f,
            WithA(firstMarkAccent, 0.14f), true, 18f);
        InfoPanelIn(t, 0, 0, 98f, 46f);
        // 箭头圆（中心 dx=-24，r15）
        var ringC = PanelIn(t, -24f, 0, 30f, 30f,
            new Color(1.0f, 0.95f, 0.75f), true, 15f);
        ringC.sprite = circleSprite;
        var disc = PanelIn(t, -24f, 0, 27.2f, 27.2f, firstMarkAccent,
            true, 13.6f);
        disc.sprite = circleSprite;
        Vector2[] dirs =
        {
            new Vector2(-0.7f, 0.7f), new Vector2(-1f, 0f),
            new Vector2(-0.7f, -0.7f), new Vector2(0f, 1f),
        };
        Vector2 d = dirs[Mathf.Clamp(firstMarkSeat, 0, 3)];
        var arrowCol = new Color(0.35f, 0.20f, 0f);
        float ang = Mathf.Atan2(-d.y, d.x) * Mathf.Rad2Deg;
        var shaft = PanelIn(t, -24f + d.x * 0.5f, d.y * 0.5f, 15f, 2.6f,
            arrowCol, true, 1.3f);
        shaft.transform.localRotation = Quaternion.Euler(0, 0, ang);
        var head = PanelIn(t, -24f + d.x * 9f, d.y * 9f, 9f, 11f,
            arrowCol, false);
        head.sprite = DiamondSprite();
        head.type = Image.Type.Simple;
        head.transform.localRotation = Quaternion.Euler(0, 0, ang - 90f);
        // 文字左对齐（左缘 dx=-2）
        LabelInLeft(t, "首 出", 17f, StyleFg(), -2f, -8f);
        LabelInLeft(t, names[firstMarkSeat], 11f,
            WithA(StyleFg(), 0.92f), -2f, 10f);
        // 七颗呼吸星
        float[,] starPts =
        {
            { -52f, -22f }, { -30f, -30f }, { 6f, -32f }, { 40f, -26f },
            { 54f, -4f }, { 34f, 26f }, { -44f, 24f },
        };
        for (int i = 0; i < 7; i++)
        {
            var star = LabelIn(t, "★", 9f, WithA(firstMarkAccent, 0.6f),
                starPts[i, 0], starPts[i, 1], 14f, 14f);
            firstMarkStars.Add(star);
        }
        UpdateFirstMarkAnim();
    }

    private void UpdateFirstMarkAnim()
    {
        if (firstMarkObj == null || firstMarkInner == null) return;
        bool show = phase != "dealing" || dealT >= 2.48f;
        if (firstMarkObj.activeSelf != show)
            firstMarkObj.SetActive(show);
        if (!show) return;
        float enter = phase == "dealing"
            ? Mathf.Clamp01((dealT - 2.48f) / 0.48f) : 1f;
        float t = 1f - enter;
        float e = 1f - 2.70158f * t * t * t + 1.70158f * t * t;
        // easeOutBack 入场：右滑入 + 弹跳缩放 + 轻旋回正
        float baseX = (W - safeM - 64f) - W / 2f;
        float baseY = H / 2f - 92f;
        firstMarkInner.anchoredPosition =
            new Vector2(baseX + 52f * (1f - e), baseY);
        float sc = Mathf.Lerp(0.3f, 1f, e);
        firstMarkInner.localScale = new Vector3(sc, sc, 1f);
        firstMarkInner.localRotation =
            Quaternion.Euler(0, 0, -8f * (1f - e));
        if (firstMarkGroup != null)
            firstMarkGroup.alpha = Mathf.Clamp01(enter * 3f);
        // 光晕/星星呼吸同徽章 30Hz 节流，入场位移仍每帧
        if (!badgeTickFrame) return;
        float pulse = 0.5f + 0.5f * Mathf.Sin(time * 6f);
        if (firstMarkGlow != null)
            firstMarkGlow.color =
                WithA(firstMarkAccent, 0.10f + 0.08f * pulse);
        for (int i = 0; i < firstMarkStars.Count; i++)
        {
            if (firstMarkStars[i] == null) continue;
            float a = 0.3f + 0.7f *
                Mathf.Abs(Mathf.Sin(time * 4.2f + i * 0.9f));
            firstMarkStars[i].color = WithA(firstMarkAccent, a);
        }
    }

    private void FinishDeal()
    {
        if (LanGuestFinishDeal()) return;
        if (phase != "dealing") return;
        for (int seat = 0; seat < 4; seat++)
            counts[seat] = hands[seat].Count;
        Clear(dealLayer);
        dealBacks.Clear();
        dealMyCards.Clear();
        dealPiles.Clear();
        dealDeck.Clear();
        dealBlocker = null;
        broadcast = (pendingNote != "" ? pendingNote + " · " : "") +
            names[pendingLeader] + " 先出牌。本局打 " +
            GuandanEngine.RankText(roundLevel) + "，红桃 " +
            GuandanEngine.RankText(roundLevel) + " 是逢人配。";
        if (tributeNote != "")
        {
            phase = "tribute";
            tributeT = 1.6f;
            ShowTributePanel();
            RefreshTable();
            LanOnTributeShown();
        }
        else
        {
            BeginTurn(pendingLeader);
        }
    }

    private void ShowTributePanel()
    {
        fxT = -1f;
        fxRoot = null; fxGroup = null;
        fxParts.Clear();
        Clear(fxLayer);
        var lines = new List<string>();
        foreach (string part in tributeNote.Replace("。", "，").Split('，'))
            if (part.Trim() != "") lines.Add(part.Trim());
        if (lines.Count == 0) lines.Add(tributeNote);
        float pw = Mathf.Min(520f, W - 48f);
        float ph = 18f + 30f + 8f + lines.Count * 22f + 18f;
        float cy = SafeH * 0.44f;
        var root = new GameObject("TributePanel", typeof(RectTransform),
            typeof(CanvasGroup));
        root.transform.SetParent(fxLayer, false);
        Full(root);
        tributeGroup = root.GetComponent<CanvasGroup>();
        tributeGroup.alpha = 1f;
        var t = root.transform;
        // 阴影 + 深蓝渐变（半径22）+ 金边1.8 + 内线
        Panel(t, W / 2f, cy + 10f, pw, ph, new Color(0f, 0f, 0f, 0.55f),
            true, false, 22f);
        Panel(t, W / 2f, cy, pw, ph, WithA(Gold, 0.9f), true, false, 22f);
        GradPanel(t, W / 2f, cy, pw - 3.6f, ph - 3.6f,
            new Color(NavyLight.r, NavyLight.g, NavyLight.b, 0.96f),
            new Color(NavyDeep.r, NavyDeep.g, NavyDeep.b, 0.96f), 20.2f);
        Panel(t, W / 2f, cy, pw - 10f, ph - 10f,
            WithA(GoldLight, 0.35f), true, false, 18f);
        GradPanel(t, W / 2f, cy, pw - 12f, ph - 12f,
            new Color(NavyLight.r, NavyLight.g, NavyLight.b, 0.96f),
            new Color(NavyDeep.r, NavyDeep.g, NavyDeep.b, 0.96f), 17f);
        Label(t, "进贡", 22f, GoldLight, W / 2f,
            cy - ph / 2f + 33f, pw - 40f, 28);
        for (int i = 0; i < lines.Count; i++)
            Label(t, lines[i], 15.5f, Cream, W / 2f,
                cy - ph / 2f + 66f + i * 22f, pw - 40f, 20);
    }

    private void BeginTurn(int seat)
    {
        currentSeat = seat;
        countdown = EffectiveTurnSeconds;
        aiThinkingSeat = -1;
        aiHasPending = false; aiDecideSeq++;
        noBeat = false;
        phase = seat == 0 && !trustee ? "my" : "ai";
        if (seat == 0 && trustee)
            ScheduleAi(seat);
        else if (seat != 0 && !LanHostWaitsRemote(seat))
            ScheduleAi(seat);
        else if (seat == 0)
            CheckNoBeat();
        LanOnBeginTurn(seat);
        RefreshTable();
    }

    private void CheckNoBeat()
    {
        if (phase != "my" || trustee || lastPlaySeat < 0 ||
            lastPlaySeat == 0) return;
        if (GuandanEngine.HintList(Hand, lastPlayInfo, roundLevel).Count == 0)
        {
            selectedIds.Clear();
            noBeat = true;
        }
    }

    // AI/托管/提示共用上下文（V1.8 增强）：座位/桌面赢家/四家
    // 张数/已走完/记牌历史全给，托管与 AI 同走 Decide 同等牌力。
    // 下家 = seat+3（逆时针出牌顺序，旧代码误取 seat+1 上家）。
    private AiContext MakeContext(int seat)
    {
        int partner = (seat + 2) % 4;
        int partnerRemaining = finished.Contains(partner)
            ? 0 : counts[partner];
        int opponentMin = 27;
        foreach (int o in new[] { (seat + 1) % 4, (seat + 3) % 4 })
            if (!finished.Contains(o))
                opponentMin = Mathf.Min(opponentMin, counts[o]);
        int nextSeat = (seat + 3) % 4;
        return new AiContext
        {
            PartnerWinning = lastPlaySeat == partner,
            PartnerRemaining = partnerRemaining,
            OpponentMinRemaining = opponentMin,
            NextOpponentRemaining = finished.Contains(nextSeat)
                ? 27 : counts[nextSeat],
            Seat = seat,
            LastSeat = lastPlaySeat >= 0 ? (int?)lastPlaySeat : null,
            RemainingCounts = new List<int>(counts),
            Finished = new List<int>(finished),
            SeenCards = new List<Card>(allPlayedCards),
        };
    }

    private void ScheduleAi(int seat)
    {
        var ctx = MakeContext(seat);
        object prev = null;
        if (lastPlaySeat >= 0 && lastPlaySeat != seat)
            prev = lastPlayInfo;
        // 拟人思考时长（V1.8）：决策就绪后按实际牌面定（简单
        // 快、复杂慢、随机浮动，见 HumanThinkSeconds），此处先
        // 给占位计时防未就绪误打（aiHasPending 守卫照常生效）。
        aiTimer = LanAdjustAiTimer(0.45f);
        aiDecideStartTime = Time.time;
        aiThinkingSeat = seat;
        // Decide 延后到下一帧（V1.8）：本帧是回合切换
        // RefreshTable 全量重建帧，同步决策叠加成掉帧尖峰。
        // 输入在此刻快照（手牌副本/上家/上下文/级牌），
        // 下帧算出的结果与原同步算完全一致。
        // aiHasPending 待决策就绪才置 true，
        // 计时到期守卫照常防未就绪误打。
        aiDecideSeq++;
        aiDecidePendingSeq = aiDecideSeq;
        aiDecideFrame = Time.frameCount;
        aiDecideSeat = seat;
        aiDecideHand = new List<Card>(hands[seat]);
        aiDecidePrev = prev;
        aiDecideCtx = ctx;
        aiDecideLevel = roundLevel;
        aiPendingCards = null;
        aiHasPending = false; // 调度本身不作废（序号已在上面登记）
    }

    // 下一帧 Update 开头执行延后的 AI 决策。序号被作废
    // （托管取消/重开/回首页/快照覆盖/新调度）或座位阶段
    // 已变就丢弃，绝不把旧决策打出去。
    private void RunDeferredAiDecide()
    {
        if (aiDecidePendingSeq < 0) return;
        if (Time.frameCount <= aiDecideFrame) return; // 至少隔一帧
        int seq = aiDecidePendingSeq;
        aiDecidePendingSeq = -1;
        if (seq != aiDecideSeq) return;
        if (state != "table" || phase != "ai" ||
            currentSeat != aiDecideSeat ||
            aiThinkingSeat != aiDecideSeat)
            return;
        var decision = GuandanAI.Decide(aiDecideHand, aiDecidePrev,
            aiDecideLevel, aiDecideCtx);
        // AI 耗时日志：Decide 在主线程跑，超半帧（8ms）才记，
        // 正常回合零日志零分配；掉帧时能从日志定位是 AI 算
        // 还是 UI 重建（座位/手牌张数/领出跟牌/候选数/采样轮次）
        if (decision.ElapsedMs >= 8)
            Debug.Log("[AI] Decide " + decision.ElapsedMs + "ms seat=" +
                aiDecideSeat + " hand=" + aiDecideHand.Count +
                (aiDecidePrev == null ? " lead" : " follow") +
                " evaluated=" + decision.Evaluated +
                " passes=" + decision.Passes +
                " cards=" + (decision.Cards != null
                    ? decision.Cards.Count : 0));
        float think = HumanThinkSeconds(aiDecideHand.Count,
            aiDecidePrev as ComboInfo, decision.Cards, aiDecideCtx);
        aiDecideHand = null;
        aiDecidePrev = null;
        aiDecideCtx = null;
        if (seq != aiDecideSeq) return; // Decide 期间无重入，防御
        // 思考时长从调度时起算，扣掉已流逝的一帧左右
        aiTimer = Mathf.Max(0.03f, LanAdjustAiTimer(think)
            - (Time.time - aiDecideStartTime));
        aiPendingCards = decision.Cards;
        aiHasPending = true;
    }

    // 拟人思考时间（V1.8）：简单牌快、复杂牌慢、随机浮动不
    // 固定间隔，总节奏比旧 1.2~2.5 秒固定档更快（均值约
    // 0.9 秒）。队友正赢让牌/要不起快过，炸弹/大牌/残局
    // 关键手多想一会儿，偶尔秒出或长考。
    private float HumanThinkSeconds(int handCount, ComboInfo prev,
        List<Card> cards, AiContext ctx)
    {
        float r = (float)((rng.NextDouble() + rng.NextDouble()) * 0.5);
        float lo, hi;
        if (cards == null || cards.Count == 0)
        {
            // 不出：队友正赢/桌面大牌要不起快过，忍住不压多想
            if (ctx != null && ctx.PartnerWinning) { lo = 0.45f; hi = 0.85f; }
            else if (prev != null && (prev.IsBomb || prev.MainRank >= 13))
            { lo = 0.55f; hi = 1.0f; }
            else { lo = 0.95f; hi = 1.6f; }
        }
        else if (cards.Count >= handCount)
        {
            lo = 0.55f; hi = 0.95f; // 一手走完，利落
        }
        else
        {
            var info = GuandanEngine.Classify(cards, roundLevel);
            if (info != null && info.IsBomb) { lo = 1.1f; hi = 1.9f; }
            else if (prev == null)
            {
                // 领出：手牌越多越要规划，残局领出也慎重
                if (handCount > 18) { lo = 0.95f; hi = 1.65f; }
                else if (handCount <= 8) { lo = 0.75f; hi = 1.35f; }
                else { lo = 0.7f; hi = 1.25f; }
                if (ctx != null && ctx.PartnerRemaining <= 4
                    && cards.Count == 1) { lo = 0.55f; hi = 0.95f; }
            }
            else if (info != null && info.MainRank >= 90)
            { lo = 1.0f; hi = 1.65f; } // 交级牌/王，犹豫一下
            else { lo = 0.6f; hi = 1.2f; } // 普通跟牌
            if (ctx != null && (ctx.OpponentMinRemaining <= 3
                || ctx.PartnerRemaining <= 2))
            { lo += 0.15f; hi += 0.3f; } // 残局关键手
        }
        float t = lo + (hi - lo) * r;
        double roll = rng.NextDouble();
        if (roll < 0.08) t *= 0.65f;        // 偶尔秒出
        else if (roll > 0.94) t *= 1.45f;   // 偶尔长考
        return Mathf.Clamp(t, 0.4f, 2.4f);
    }

    private void PlayMine()
    {
        if (!IsMyTurn || lanPlayPending) return;
        var cards = SelectedCards();
        if (cards.Count == 0)
        {
            SndError(); broadcast = "先点选手牌，再出牌";
            RefreshStatic();
            return;
        }
        var info = GuandanEngine.Classify(cards, roundLevel);
        if (!info.Valid)
        {
            SndError(); broadcast = "这不是合法牌型，换一组合试试";
            RefreshStatic();
            return;
        }
        if (lastPlaySeat >= 0 && lastPlaySeat != 0 &&
            !GuandanEngine.CanBeat(cards, lastPlayInfo, roundLevel))
        {
            SndError();
            broadcast = "管不住 " + names[lastPlaySeat] + " 的" +
                lastPlayInfo.Name + "，换大一点的牌或点「不出」";
            RefreshStatic();
            return;
        }
        noBeat = false;
        SndClick();
        if (!LanGuestSendPlay(cards)) DoPlay(0, cards);
    }

    private void PassMine()
    {
        if (!IsMyTurn || lanPlayPending) return;
        if (lastPlaySeat < 0 || lastPlaySeat == 0)
        {
            SndError(); broadcast = "这一轮由你先出，不能不出";
            RefreshStatic();
            return;
        }
        noBeat = false;
        if (!LanGuestSendPass()) DoPass(0);
    }

    private void RemoveCards(int seat, List<Card> cards)
    {
        var ids = new HashSet<int>();
        foreach (var c in cards)
            if (c.Id.HasValue) ids.Add(c.Id.Value);
        hands[seat].RemoveAll(c =>
            c.Id.HasValue && ids.Contains(c.Id.Value));
        counts[seat] = hands[seat].Count;
        if (seat == 0)
        {
            selectedIds.Clear();
            if (grouped) RefreshGrouped();
        }
    }

    private void RefreshGrouped()
    {
        groupedGroups = GuandanEngine.GroupHand(Hand, roundLevel);
        var flat = new List<Card>();
        foreach (var g in groupedGroups) flat.AddRange(g.Cards);
        hands[0] = flat;
    }

    private void DoPlay(int seat, List<Card> cards)
    {
        bool wasBeat = lastPlaySeat >= 0 && lastPlaySeat != seat;
        // 意图随上家：跟钢板时歧义 6 张按钢板落定，领出默认连对
        var info = GuandanEngine.ClassifyForPrev(cards,
            wasBeat ? lastPlayInfo : null, roundLevel);
        if (!info.Valid) return;
        aiThinkingSeat = -1;
        aiHasPending = false; aiDecideSeq++;
        firstMarkSeat = -1;
        int remaining = hands[seat].Count - cards.Count;
        if (info.IsBomb)
        {
            bombCount++;
        }
        // 牌型特效（炸弹震动在 Bomb() 内部，只震一次）
        ShowFx(info, cards, seat);

        string bubble = PlaySpeechText(info, cards.Count);
        if (jiefengSeat == seat && !wasBeat)
        {
            bubble = "接风，" + bubble;
            jiefengSeat = -1;
        }
        if (remaining == 0) bubble += "，我出完了";
        else if (remaining >= 1 && remaining <= 3)
            bubble += "，还剩" + remaining + "张";
        SetBubble(seat, bubble);
        LanOnPlay(seat, cards, info);

        RemoveCards(seat, cards);
        lastPlaySeat = seat;
        lastPlayInfo = info;
        playedCards[seat] = new List<Card>(cards); // 按打出顺序显示
        foreach (var c in cards)
            if (c.Id.HasValue && allPlayedIds.Add(c.Id.Value))
                allPlayedCards.Add(c); // 记牌历史（V1.8）
        passFlag[seat] = false;
        comboName[seat] = info.Name;
        passes = 0;
        hintStep = 0;
        if (hands[seat].Count == 0 && !finished.Contains(seat))
        {
            finished.Add(seat);
            broadcast = names[seat] + " 出完牌，获得第 " +
                finished.Count + " 名！";
        }
        else
        {
            broadcast = names[seat] + " 出了 " + info.Name +
                "（" + cards.Count + " 张）";
        }
        Advance(seat);
    }

    private static string FxWord(ComboInfo info, int count)
    {
        switch (info.Type)
        {
            case "bomb":
                string[] cn = { "", "", "", "", "四", "五", "六", "七",
                    "八", "九", "十" };
                return (count >= 4 && count < cn.Length ? cn[count] : "" + count) +
                    "张炸弹";
            case "jokerBomb": return "天王炸";
            case "sflush": return "同花顺";
            case "straight": return "顺子";
            case "trioSeq": return "钢板";
            case "pairSeq": return "三连对";
            default: return "";
        }
    }

    private string PlaySpeechText(ComboInfo info, int count)
    {
        switch (info.Type)
        {
            case "single": return MainFaceText(info);
            case "pair": return "对" + MainFaceText(info);
            case "trio": return "三张" + MainFaceText(info);
            case "full": return "三带二";
            case "straight": return "顺子";
            case "pairSeq": return "连对";
            case "trioSeq": return "钢板";
            case "bomb": return FxWord(info, count) + "！";
            case "sflush": return "同花顺！";
            case "jokerBomb": return "天王炸！";
            default: return info.Name;
        }
    }

    private string MainFaceText(ComboInfo info)
    {
        int m = info.MainRank;
        if (m == 100) return "大王";
        if (m == 99) return "小王";
        if (m == 90) return GuandanEngine.RankText(roundLevel);
        return GuandanEngine.RankText(m);
    }

    private void DoPass(int seat)
    {
        if (lastPlaySeat < 0 || lastPlaySeat == seat) return;
        aiThinkingSeat = -1;
        aiHasPending = false; aiDecideSeq++;
        firstMarkSeat = -1;
        playedCards[seat] = new List<Card>();
        passFlag[seat] = true;
        comboName[seat] = "";
        passes++;
        // HintList 全枚举只算一次（V1.8）：结果传给 LanOnPass
        // 台词池，原先两处各算一遍
        bool cannot = GuandanEngine.HintList(hands[seat], lastPlayInfo,
            roundLevel).Count == 0;
        SetBubble(seat, cannot ? "要不起" : "不出");
        LanOnPass(seat, cannot);
        hintStep = 0;
        broadcast = names[seat] + " 不出";
        Advance(seat);
    }

    private void Advance(int fromSeat)
    {
        var end = GuandanEngine.CheckRoundEnd(finished);
        if (end.Ended)
        {
            finished = end.FinishOrder;
            Settle();
            return;
        }
        if (lastPlaySeat < 0)
        {
            BeginTurn(GuandanEngine.NextAlive(fromSeat, finished));
            return;
        }
        if (passes >= GuandanEngine.PassesNeeded(lastPlaySeat, finished))
        {
            var rl = GuandanEngine.RoundLeader(lastPlaySeat, finished);
            if (rl.IsJiefeng) jiefengSeat = rl.Leader;
            for (int seat = 0; seat < 4; seat++)
            {
                playedCards[seat] = new List<Card>();
                passFlag[seat] = false;
                comboName[seat] = "";
            }
            lastPlaySeat = -1;
                lastPlayInfo = null;
            passes = 0;
            broadcast = "新的一轮，" + names[rl.Leader] + " 先出";
            BeginTurn(rl.Leader);
            return;
        }
        int next = GuandanEngine.NextAlive(fromSeat, finished);
        if (next == lastPlaySeat && passes > 0)
            next = GuandanEngine.NextAlive(next, finished);
        BeginTurn(next);
    }

    private void Settle()
    {
        firstMarkSeat = -1;
        aiThinkingSeat = -1;
        aiHasPending = false; aiDecideSeq++;
        if (finished.Count != 4) return;
        lastFinish = new List<int>(finished);
        var prevIdx = new[] { teamLevelIdx[0], teamLevelIdx[1] };
        var res = GuandanEngine.SettleRound(finished, teamLevelIdx, bombCount);
        teamLevelIdx[0] = res.TeamLevelIdx[0];
        teamLevelIdx[1] = res.TeamLevelIdx[1];
        roundLevel = res.RoundLevel;
        string matchNote;
        matchOver = LanApplyMatchRules(res, prevIdx, out matchNote);
        string[] rankNames = { "头游", "二游", "三游", "末游" };
        string rankLine = "";
        for (int i = 0; i < 4; i++)
        {
            rankLine += rankNames[i] + " " + names[finished[i]] +
                (finished[i] % 2 == 0 ? "（我方）" : "（对方）");
            if (i < 3) rankLine += " · ";
        }
        string winName = res.WinTeam == 0 ? "我方" : "对方";
        if (matchOver)
        {
            settlementTitle = matchNote != ""
                && (RoomCfg.RuleMode == "rounds"
                    || RoomCfg.RuleMode == "time")
                ? "★ 整场结束" : "★ " + winName + " 赢下整场！";
            settlementText = (matchNote != "" ? matchNote
                : "打 A 成功，全场结束。")
                + "点击下一局重新从打 2 开始。";
        }
        else
        {
            settlementTitle = winName + "获胜";
            settlementText = winName + "头游，队友第 " + res.PartnerRank +
                " 名，升 " + res.Up + " 级。下一局打 " +
                GuandanEngine.RankText(roundLevel) + "。"
                + (matchNote != "" ? matchNote : "");
        }
        settlementText += " 本局倍数 ×" + res.Multiplier +
            "（炸弹 " + bombCount + " 个）。\n" + rankLine;
        if (mode == "quick")
        {
            settlementText = "快速开始结果：" + winName + "获胜 · 头游 " +
                names[finished[0]] + " · " + winName + "升 " + res.Up +
                " 级。快速开始到此结束，点「再来一局」直接重开，或回到首页。\n" +
                rankLine;
        }
        broadcast = settlementTitle;
        phase = "settling";
        settleDelay = 0.65f;
        RefreshTable();
        LanOnSettle();
    }

    // ------------------------------------------------------------ 提示/花色/理牌/托管
    private void SelectCards(List<Card> cards)
    {
        selectedIds.Clear();
        foreach (var c in cards)
            if (c.Id.HasValue) selectedIds.Add(c.Id.Value);
    }

    private void Hint()
    {
        if (!IsMyTurn || lanPlayPending) return;
        SndClick();
        object prev = null;
        if (lastPlaySeat >= 0 && lastPlaySeat != 0) prev = lastPlayInfo;
        var advice = GuandanEngine.HintAdvice(Hand, prev, roundLevel,
            MakeContext(0));
        if (advice.Combos.Count == 0)
        {
            SndError(); broadcast = advice.PassAdvice != ""
                ? advice.PassAdvice
                : "没有能管住的牌，建议点「不出」";
            RefreshStatic();
            return;
        }
        var pick = advice.Combos[hintStep % advice.Combos.Count];
        bool firstHint = hintStep == 0;
        hintStep++;
        SelectCards(pick);
        var info = GuandanEngine.ClassifyForPrev(pick, prev, roundLevel);
        broadcast = "提示：" + info.Name + "（再点一次提示换一组合）";
        if (advice.Note != "" && firstHint)
            broadcast = advice.Note + " 提示：" + info.Name;
        RefreshStatic();
        RefreshHand();
        RefreshAction();
    }

    private void SuitPick(string suit)
    {
        if (!IsMyTurn) return;
        SndClick();
        var groups = GuandanEngine.FindSuitSflushes(Hand, suit, roundLevel);
        if (groups.Count == 0)
        {
            broadcast = "你手里没有 " + suit + " 的同花顺";
            RefreshStatic();
            return;
        }
        var sigParts = new List<string>();
        foreach (var g in groups)
        {
            var ids = new List<int>();
            foreach (var c in g) ids.Add(c.Id.HasValue ? c.Id.Value : 0);
            ids.Sort();
            sigParts.Add(string.Join(",", ids.ConvertAll(i => i.ToString())
                .ToArray()));
        }
        string sig = string.Join(";", sigParts.ToArray());
        // 跟牌时先落在能管住上家的那组上；都管不住也选中第一组，
        // 但播报要明说管不住，不能假装点「出牌」就能打出。
        object prev = (lastPlaySeat >= 0 && lastPlaySeat != 0)
            ? (object)lastPlayInfo : null;
        int firstBeatable = -1;
        if (prev != null)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                if (GuandanEngine.CanBeat(groups[i], prev, roundLevel))
                {
                    firstBeatable = i;
                    break;
                }
            }
        }
        if (sfCycleSuit == suit && sfCycleSig == sig)
            sfCycleIdx = (sfCycleIdx + 1) % groups.Count;
        else
        {
            sfCycleSuit = suit;
            sfCycleIdx = firstBeatable >= 0 ? firstBeatable : 0;
            sfCycleSig = sig;
        }
        SelectCards(groups[sfCycleIdx]);
        hintStep = 0;
        bool canPlay = prev == null
            || GuandanEngine.CanBeat(groups[sfCycleIdx], prev, roundLevel);
        broadcast = "已选中 " + suit + " 同花顺（第 " + (sfCycleIdx + 1) +
            "/" + groups.Count + " 组），" +
            (canPlay ? "点「出牌」即可打出"
                : "这组管不住上家的" + lastPlayInfo.Name) +
            (groups.Count > 1 ? "；再点一次 " + suit + " 换下一组" : "");
        RefreshStatic();
        RefreshHand();
        RefreshAction();
    }

    private void SortToggle()
    {
        if (state != "table" || phase == "dealing") return;
        if (!RoomCfg.Arrange)
        {
            broadcast = "房主关闭了一键理牌";
            RefreshStatic();
            return;
        }
        SndClick();
        grouped = !grouped;
        if (grouped)
        {
            RefreshGrouped();
            broadcast = "已一键理牌：按牌型组合分组，短按整组选、长按选单张";
        }
        else
        {
            groupedGroups = new List<GroupColumn>();
            hands[0] = GuandanEngine.SortHand(Hand, roundLevel);
            broadcast = "已恢复按点数排序";
        }
        RefreshStatic();
        RefreshHand();
        RefreshAction();
    }

    private void SetTrustee(bool on)
    {
        if (IsSpectatorView) return;
        if (phase == "dealing") return; // 发牌期不可托管
        if (LanInterceptSetTrustee(on)) return;
        if (state != "table") return;
        trustee = on;
        if (on)
        {
            noBeat = false;
            broadcast = "已开启托管，AI 替你出牌 · 点任意手牌或再点托管取消";
            if (phase == "my" && currentSeat == 0)
            {
                phase = "ai";
                ScheduleAi(0);
            }
        }
        else
        {
            if (currentSeat == 0 && phase == "ai")
            {
                aiThinkingSeat = -1;
                aiHasPending = false; aiDecideSeq++;
                phase = "my";
                countdown = EffectiveTurnSeconds;
                CheckNoBeat();
            }
            broadcast = "已取消托管，恢复手动出牌";
        }
        RefreshTable();
        LanAfterSetTrustee();
    }

    private void OnTimeout()
    {
        if (netRole == "guest") return;
        int seat = currentSeat;
        if (seat != 0 || trustee) return; // AI 由思考计时出牌
        if (lastPlaySeat >= 0 && lastPlaySeat != seat)
        {
            selectedIds.Clear();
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
                selectedIds.Clear();
                DoPlay(seat, lead);
                broadcast = "考虑超时，系统帮你出了最小的牌";
                RefreshStatic();
            }
        }
    }

    // ------------------------------------------------------------ 浮层（设置/规则/结算）
    private void OpenOverlay(string name)
    {
        if (phase == "dealing") return; // 发牌期不打开浮层
        // 同值守卫：同一弹窗已打开且不在关闭动画中，不重建
        // 不重置滚动/开启动画（连点/重复触发零成本）
        if (overlay == name && !overlayClosing && overlayRoot != null)
            return;
        SetPeek(false); // 浮层下手牌/操作组不能残留透明隐藏
        settingsScrollY = 0f;
        settingsContentRt = null;
        overlay = name;
        overlayT = 0f;
        overlayClosing = false;
        BuildOverlay();
        RefreshAction();
        RefreshClock();
    }

    private void CloseOverlay()
    {
        if (overlay == "lan") { LanCloseLobby(); return; }
        if (overlay == "confirm") { CancelDestructiveConfirm(); return; }
        if ((overlay == "settings" || overlay == "rules") &&
            !overlayClosing)
        {
            // 关动画照 Godot _close_overlay：overlay_t=min(t,0.22)
            // 后按 delta/0.22 递减，归零才真正清除
            overlayClosing = true;
            overlayT = Mathf.Min(overlayT, 0.22f);
            return;
        }
        FinishCloseOverlay();
    }

    private void FinishCloseOverlay()
    {
        overlay = "";
        overlayClosing = false;
        overlayT = 1f;
        overlayRoot = null;
        overlayGroup = null;
        overlayDim = null;
        Clear(overlayLayer);
        // 背景常驻管理：设置缩略图已随浮层清除，释放非当前
        // 背景纹理，只留首页+当前牌桌两张常驻
        ReleaseUnusedBgTextures();
        if (state == "table")
        {
            RefreshAction();
            RefreshClock();
        }
        LanAfterCloseOverlay();
    }

    private void ResetOverlayState()
    {
        overlayClosing = false;
        overlayT = 1f;
        overlayRoot = null;
        overlayGroup = null;
        overlayDim = null;
    }

    private void ApplyOverlayAnim()
    {
        // 遮罩随弹窗淡入/淡出：开 easeOutCubic，关按 0.22s 进度
        if (overlayDim != null)
        {
            float f = overlayClosing
                ? Mathf.Clamp01(overlayT / 0.22f)
                : EaseOutCubic(overlayT);
            overlayDim.color = new Color(0f, 0f, 0f,
                PopupDimAlpha * f);
        }
        if (overlayRoot == null) return;
        float e = EaseOutCubic(overlayT);
        float sc = overlayClosing
            ? Mathf.Lerp(0.96f, 1f, e)
            : Mathf.Lerp(0.92f, 1f, e);
        overlayRoot.transform.localScale = new Vector3(sc, sc, 1f);
        if (overlayGroup != null)
            overlayGroup.alpha = Mathf.Clamp01(overlayT * 1.6f);
    }

    private void UpdateOverlayAnim(float dt)
    {
        if (overlay != "settings" && overlay != "rules") return;
        if (overlayClosing)
        {
            overlayT -= dt / 0.22f;
            if (overlayT <= 0f) { FinishCloseOverlay(); return; }
        }
        else
        {
            overlayT = Mathf.Min(1f, overlayT + dt / 0.30f);
        }
        ApplyOverlayAnim();
    }

    // 弹窗统一变暗遮罩：单层、放大到屏外、建在缩放根之外，
    // 弹窗外整屏均匀变暗且无边框阶梯；onClick 非空时点外关闭
    // （面板区由透明挡板/滚动视口挡住，不会误关）
    private Image MakePopupDim(Transform parent, Action onClick = null)
    {
        var dim = Panel(parent, W / 2f, H / 2f, W + 160f, H + 160f,
            new Color(0f, 0f, 0f, PopupDimAlpha), false, true);
        dim.raycastTarget = true;
        if (onClick != null)
        {
            var btn = dim.gameObject.AddComponent<Button>();
            btn.targetGraphic = dim;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() => onClick());
        }
        return dim;
    }

    private void BuildOverlay()
    {
        // 设置页内部重建（开关/风格/背景）保留滚动位置与开/关动画进度
        if (overlay == "settings" && settingsContentRt != null)
            settingsScrollY = settingsContentRt.anchoredPosition.y;
        Clear(overlayLayer);
        overlayRoot = null;
        overlayGroup = null;
        overlayDim = null;
        if (overlay == "settings" || overlay == "rules")
        {
            // 单层变暗遮罩在缩放根之外，点外关闭
            overlayDim = MakePopupDim(overlayLayer, CloseOverlay);
            overlayRoot = new GameObject("OverlayRoot",
                typeof(RectTransform), typeof(CanvasGroup));
            overlayRoot.transform.SetParent(overlayLayer, false);
            Full(overlayRoot);
            overlayGroup = overlayRoot.GetComponent<CanvasGroup>();
            if (overlay == "settings") BuildSettings();
            else BuildRules();
            ApplyOverlayAnim();
            return;
        }
        if (overlay == "confirm") { BuildDestructiveConfirm(); return; }
        // 变暗遮罩（吃点击，防点穿到牌桌；联机页重建时同款）
        overlayDim = MakePopupDim(overlayLayer);
        if (overlay == "lan") BuildLanLobby();
    }

    // 面板标题头（照 Godot _panel_header：饰线 + ◆ + 24 标题 + ◆）
    private void PanelHeader(float panelLeft, float panelTop, float pw,
        string title)
    {
        float hy = panelTop + 31f;
        float tw = MeasureText(title, 24f);
        float cx = panelLeft + pw / 2f;
        float segL = cx - tw / 2f - 34f - (panelLeft + 28f);
        float segR = panelLeft + pw - 28f - (cx + tw / 2f + 34f);
        if (segL > 20f)
            Ornament(overlayRoot.transform, panelLeft + 28f + segL / 2f, hy, segL,
                true);
        if (segR > 20f)
            Ornament(overlayRoot.transform, cx + tw / 2f + 34f + segR / 2f, hy,
                segR, false);
        Label(overlayRoot.transform, "◆", 10f, Gold, cx - tw / 2f - 18f, hy, 16, 14);
        Label(overlayRoot.transform, title, 24f, GoldLight, cx, hy, tw + 8f, 32);
        Label(overlayRoot.transform, "◆", 10f, Gold, cx + tw / 2f + 18f, hy, 16, 14);
    }

    private void BuildSettings()
    {
        // 变暗遮罩已在 BuildOverlay 建于缩放根之外
        float pw = Mathf.Min(800f, W - 48f);
        float ph = Mathf.Min(470f, SafeH - 24f);
        float panelLeft = W / 2f - pw / 2f;
        float panelTop = SafeH / 2f - ph / 2f;
        float ix = panelLeft + 18f;
        float iw = pw - 36f;
        // 面板半径30：金边 + 深蓝底 + 内白线
        Panel(overlayRoot.transform, W / 2f, SafeH / 2f, pw, ph,
            new Color(1.0f, 0.88f, 0.50f, 0.95f), true, false, 30f);
        Panel(overlayRoot.transform, W / 2f, SafeH / 2f, pw - 3f, ph - 3f,
            new Color(0.03f, 0.10f, 0.20f, 0.97f), true, false, 28.5f);
        Panel(overlayRoot.transform, W / 2f, SafeH / 2f, pw - 4f, ph - 4f,
            new Color(1f, 1f, 1f, 0.14f), true, false, 28f);
        Panel(overlayRoot.transform, W / 2f, SafeH / 2f, pw - 6f, ph - 6f,
            new Color(0.03f, 0.10f, 0.20f, 0.97f), true, false, 27f);
        // 面板区透明挡板：点面板内不关闭（照 Godot panel rect 判定），
        // 标题/关闭区拖动转发滚动（Godot 面板内非按钮区拖动滚动）
        var blocker = Panel(overlayRoot.transform, W / 2f, SafeH / 2f,
            pw, ph, new Color(0f, 0f, 0f, 0f), true, true, 30f);

        // 滚动内容（照 Godot _settings_metrics，内容高约662；
        // 网页版无检查更新行，内容高与排版同步少 62）
        float colW = (iw - 28f - 24f) / 4f;
        float thumbH = colW * 9f / 16f;
        float cellH = thumbH + 18f;
        float gridH = cellH * 2f + 8f;
        float bgH = 12f + 32f + 8f + gridH + 12f;
        float contentH = 4f + 114f + 10f + 52f + 10f + 52f + 10f +
            (IsWebExtras() ? 186f : 186f + 62f) + bgH + 10f;
        float viewTop = panelTop + 54f;
        float viewH = ph - 120f;
        // 毛玻璃视口底（照 Godot frost 深蓝渐变压暗后的
        // 合成色；标题/关闭区是更亮的裁切带色 (0.03,0.10,0.20)，
        // 故只铺视口区，8 条横带近似竖直渐变）
        for (int i = 0; i < 8; i++)
        {
            float t = (viewTop + viewH * (i + 0.5f) / 8f - panelTop) / ph;
            var frost = new Color(
                0.2475f * (0.03f + 0.05f * (1f - t)) + 0.0055f,
                0.2475f * (0.12f + 0.045f * (1f - t)) + 0.044f,
                0.2475f * (0.23f + 0.03f * (1f - t)) + 0.066f, 0.99f);
            Panel(overlayRoot.transform, W / 2f,
                viewTop + viewH * (i + 0.5f) / 8f, pw - 6f,
                viewH / 8f + 0.5f, frost, false);
        }
        Transform content = MakeScrollView(overlayRoot.transform, W / 2f,
            viewTop + viewH / 2f, iw, viewH, contentH);
        var fwd = blocker.gameObject.AddComponent<DragScrollForwarder>();
        fwd.Target = content.parent.GetComponent<ScrollRect>();
        settingsContentRt = content.GetComponent<RectTransform>();
        if (settingsScrollY > 0f)
            settingsContentRt.anchoredPosition = new Vector2(0f,
                Mathf.Min(settingsScrollY,
                    Mathf.Max(0f, contentH - viewH)));
        float y = H / 2f - contentH / 2f + 2f; // 内容顶 +2

        // 四个开关（两列）
        float toggleColW = (iw - 10f) / 2f;
        SettingToggle(content, ix + toggleColW / 2f, y + 26f, toggleColW,
            "背景音乐", "牌桌背景乐", "music", setBgm,
            v => { setBgm = v; SaveSettings(); StartBgm(); });
        SettingToggle(content, ix + toggleColW + 10f + toggleColW / 2f,
            y + 26f, toggleColW, "音效与人物语音", "出牌与台词", "speaker",
            setSfx, v => { setSfx = v; SaveSettings(); LanSyncSound(); });
        y += 62f;

        // 三项音量滑杆（背景音乐/音效/人物语音，0–100）。
        // 样式复用操作组大小滑杆行。
        string[] volTitles = { "背景音乐音量", "音效音量", "人物语音音量" };
        string[] volIcons = { "music", "speaker", "speaker" };
        float[] volVals = { setVolBgm, setVolSfx, setVolVoice };
        for (int vi = 0; vi < volTitles.Length; vi++)
        {
            int idx = vi;
            GlassRow(content, W / 2f, y + 26f, iw, 52f);
            SettingsIcon(content, ix + 30f, y + 26f, volIcons[idx]);
            LabelLeft(content, volTitles[idx], 16f, Cream, ix + 56f, y + 26f);
            var volLabel = Label(content, Mathf.RoundToInt(volVals[idx]) + "%",
                17f, GoldLight, ix + iw - 42f, y + 26f, 70, 24);
            float vTrackLeft = panelLeft + 330f;
            float vTrackW = pw - 440f;
            BuildSlider(content, vTrackLeft + vTrackW / 2f, y + 26f, vTrackW,
                0f, 100f, volVals[idx], v =>
                {
                    float nv = Mathf.Clamp(Mathf.Round(v / 5f) * 5f, 0f, 100f);
                    if (idx == 0) setVolBgm = nv;
                    else if (idx == 1) setVolSfx = nv;
                    else setVolVoice = nv;
                    volLabel.text = Mathf.RoundToInt(nv) + "%";
                    SaveSettings();
                    LanSyncSound(); // 立即生效（含正在播的）
                });
            y += 62f;
        }
        SettingToggle(content, ix + toggleColW / 2f, y + 26f, toggleColW,
            "显示帧率", "左上角帧数", "speed", setFps, v =>
            {
                setFps = v;
                SaveSettings();
                if (fpsText != null) fpsText.gameObject.SetActive(v);
            });
        SettingToggle(content, ix + toggleColW + 10f + toggleColW / 2f,
            y + 26f, toggleColW, "震动反馈", "按钮触感", "wave", setVib,
            v => { setVib = v; SaveSettings(); LanSyncSound(); });
        y += 62f;

        // 按钮风格两段式
        GlassRow(content, W / 2f, y + 26f, iw, 52f);
        SettingsIcon(content, ix + 30f, y + 26f, "sparkle");
        LabelLeft(content, "按钮风格", 16f, Cream, ix + 56f, y + 19f);
        LabelLeft(content, "首页 · 对局按钮 · 首出 · 信息框", 11f,
            WithA(Cream, 0.6f), ix + 56f, y + 38f);
        float segW = 118f;
        float segX = ix + iw - 14f - segW * 2f - 8f;
        string[] styles = { "guofeng", "esport" };
        string[] styleNames = { "国风金玉", "现代电竞" };
        for (int i = 0; i < 2; i++)
        {
            string sid = styles[i];
            bool sel = btnStyle == sid;
            float scx = segX + i * (segW + 8f) + segW / 2f;
            var go = new GameObject("StyleSeg", typeof(RectTransform),
                typeof(Image), typeof(Button));
            go.transform.SetParent(content, false);
            Place(go, scx, y + 26f, segW, 34f);
            var img = go.GetComponent<Image>();
            if (sid == "guofeng")
            {
                img.sprite = GradRoundedSprite(
                    new Color(0.07f, 0.38f, 0.28f, sel ? 1f : 0.55f),
                    new Color(0.02f, 0.20f, 0.15f, sel ? 1f : 0.55f),
                    10f);
                img.type = Image.Type.Sliced;
                img.color = Color.white;
                var ring = PanelIn(go.transform, 0, 0, segW, 34f,
                    sel ? Gold : WithA(Gold, 0.45f), true, 10f);
                ring.sprite = RoundedRingSprite(10f, sel ? 2f : 1.2f);
                ring.type = Image.Type.Sliced;
                LabelIn(go.transform, styleNames[i], 14f,
                    sel ? GoldLight : WithA(GoldLight, 0.75f),
                    0, 0, segW, 30);
            }
            else
            {
                // 霓虹外发光两层（grow5/2.5）+ 芯 + 斜切边环，
                // 本体图透明只吃点击，避免边色垫在半透明芯下
                img.sprite = RoundedSprite(10f);
                img.type = Image.Type.Sliced;
                img.color = new Color(0f, 0f, 0f, 0f);
                foreach (float grow in new[] { 5f, 2.5f })
                {
                    float ga = grow > 2.5f
                        ? (sel ? 0.20f : 0.08f)
                        : (sel ? 0.38f : 0.16f);
                    var glow = PanelIn(go.transform, 0, 0,
                        segW + grow * 2f, 34f + grow * 2f,
                        WithA(Neon, ga), true, 10f);
                    glow.sprite = CutGradSprite(WithA(Neon, ga),
                        WithA(Neon, ga), 10f + grow);
                    glow.type = Image.Type.Sliced;
                    glow.color = Color.white;
                }
                var core = PanelIn(go.transform, 0, 0, segW - 3.6f, 30.4f,
                    new Color(0.05f, 0.07f, 0.16f, sel ? 1f : 0.82f),
                    true, 8f);
                core.sprite = CutGradSprite(
                    new Color(0.05f, 0.07f, 0.16f, sel ? 1f : 0.82f),
                    new Color(0.05f, 0.07f, 0.16f, sel ? 1f : 0.82f),
                    8.2f);
                core.type = Image.Type.Sliced;
                core.color = Color.white;
                var edgeRing = PanelIn(go.transform, 0, 0, segW, 34f,
                    WithA(Neon, sel ? 1f : 0.75f), true, 10f);
                edgeRing.sprite = CutRingSprite(10f, 1.8f);
                edgeRing.type = Image.Type.Sliced;
                // 右下 accent（照 Godot 段内斜线端点）
                var acc = PanelIn(go.transform, segW / 2f - 10.9f,
                    17f - 4.9f, 19.2f, 2.2f,
                    new Color(0.72f, 0.30f, 1.0f, sel ? 1f : 0.7f), false);
                acc.transform.localRotation = Quaternion.Euler(0, 0,
                    Mathf.Atan2(6.2f, 18.2f) * Mathf.Rad2Deg);
                LabelIn(go.transform, styleNames[i], 14f,
                    new Color(0.75f, 0.95f, 1.0f, sel ? 1f : 0.8f),
                    0, 0, segW, 30);
            }
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() =>
            {
                ClickHaptic();
                if (btnStyle == sid) return; // 同值守卫：已选风格不重建
                btnStyle = sid;
                SaveSettings();
                BuildOverlay();
                if (state == "home") BuildHomeKeepOverlay();
                else RefreshTable();
            });
            HitButton(content, scx, y + 26f, segW + 6f, 46f, () =>
            {
                ClickHaptic();
                if (btnStyle == sid) return; // 同值守卫
                btnStyle = sid;
                SaveSettings();
                BuildOverlay();
                if (state == "home") BuildHomeKeepOverlay();
                else RefreshTable();
            });
        }
        y += 62f;

        // 操作组大小滑杆 70–130（轨道左 panel+330，宽 panel-440）
        GlassRow(content, W / 2f, y + 26f, iw, 52f);
        SettingsIcon(content, ix + 30f, y + 26f, "slider");
        LabelLeft(content, "出牌按钮与闹钟大小", 16f, Cream, ix + 56f,
            y + 19f);
        LabelLeft(content, "70% – 130%", 11f, WithA(Cream, 0.6f),
            ix + 56f, y + 38f);
        var scaleLabel = Label(content, Mathf.RoundToInt(setScale) + "%",
            17f, GoldLight, ix + iw - 42f, y + 26f, 70, 24);
        float trackLeft = panelLeft + 330f;
        float trackW = pw - 440f;
        BuildSlider(content, trackLeft + trackW / 2f, y + 26f, trackW,
            70f, 130f, setScale, v =>
            {
                setScale = Mathf.Clamp(
                    Mathf.Round(v / 5f) * 5f, 70f, 130f);
                scaleLabel.text = Mathf.RoundToInt(setScale) + "%";
                SaveSettings();
                if (state == "table") { RefreshAction(); RefreshClock(); }
            });
        y += 62f;

        // 检查更新行（Extras 构建，整行命中在按钮下层，按钮保留按压）
        float updH = BuildUpdateSettingsRow(content, W / 2f, y + 26f, iw);
        if (updH > 0f) y += 62f;

        // 牌桌背景 4×2 网格
        GlassRow(content, W / 2f, y + bgH / 2f, iw, bgH);
        SettingsIcon(content, ix + 30f, y + 28f, "photo");
        LabelLeft(content, "牌桌背景", 16f, Cream, ix + 56f, y + 23f);
        LabelLeft(content, "当前：" + TableBgNames[setBg], 11f,
            WithA(Cream, 0.6f), ix + 56f, y + 39f);
        float gridY = y + 52f;
        for (int i = 0; i < 8; i++)
        {
            int idx = i;
            int col = i % 4;
            int row = i / 4;
            float tcx = ix + 14f + col * (colW + 8f) + colW / 2f;
            float tcy = gridY + row * (cellH + 8f) + thumbH / 2f;
            bool sel = idx == setBg;
            Panel(content, tcx, tcy, colW + (sel ? 5f : 2f),
                thumbH + (sel ? 5f : 2f),
                sel ? Gold : WithA(Color.white, 0.22f),
                true, false, 8f);
            // 缩略图圆角8裁切
            var maskGo = new GameObject("ThumbMask", typeof(RectTransform),
                typeof(Image), typeof(Mask), typeof(Button));
            maskGo.transform.SetParent(content, false);
            Place(maskGo, tcx, tcy, colW, thumbH);
            var maskImg = maskGo.GetComponent<Image>();
            maskImg.sprite = RoundedSprite(8f);
            maskImg.type = Image.Type.Sliced;
            maskImg.raycastTarget = true;
            maskGo.GetComponent<Mask>().showMaskGraphic = false;
            var tex = Tex("TableBgOval" + (idx + 1));
            if (tex != null)
            {
                var rawGo = new GameObject("Thumb", typeof(RectTransform),
                    typeof(RawImage));
                rawGo.transform.SetParent(maskGo.transform, false);
                PlaceIn(rawGo, 0, 0, colW, thumbH);
                var raw = rawGo.GetComponent<RawImage>();
                raw.texture = tex;
                raw.raycastTarget = false;
                if (tex.height > 0)
                {
                    float texAspect = (float)tex.width / tex.height;
                    float dstAspect = colW / thumbH;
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
            }
            else
            {
                PanelIn(maskGo.transform, 0, 0, colW, thumbH, NavyLight,
                    true, 8f);
            }
            var btn = maskGo.GetComponent<Button>();
            btn.targetGraphic = maskImg;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() =>
            {
                ClickHaptic();
                if (setBg == idx) return; // 同值守卫：已选背景不重建
                setBg = idx;
                SaveSettings();
                if (state == "table") RefreshTableBg();
                BuildOverlay();
            });
            if (sel)
            {
                var disc = Panel(content, tcx + colW / 2f - 11f,
                    tcy - thumbH / 2f + 11f, 16f, 16f,
                    new Color(0f, 0f, 0f, 0.55f), true, false, 8f);
                disc.sprite = circleSprite;
                var holder = new GameObject("CheckHolder",
                    typeof(RectTransform));
                holder.transform.SetParent(content, false);
                Place(holder, tcx + colW / 2f - 11f,
                    tcy - thumbH / 2f + 11f, 11f, 11f);
                IconIn(holder.transform, "check", 0, 0, 11f, GoldLight);
            }
            Label(content, TableBgNames[idx], 11f,
                sel ? GoldLight : WithA(Cream, 0.75f), tcx,
                tcy + thumbH / 2f + 11f, colW, 15);
            int hitBg = idx;
            HitButton(content, tcx, tcy + 9f, colW, cellH, () =>
            {
                ClickHaptic();
                if (setBg == hitBg) return; // 同值守卫
                setBg = hitBg;
                SaveSettings();
                if (state == "table") RefreshTableBg();
                BuildOverlay();
            });
        }
        y += bgH + 10f;

        // 标题头（饰线 seg=iw/2-54，◆ 在中心±42）
        float hy = panelTop + 29f;
        float seg = iw / 2f - 54f;
        Ornament(overlayRoot.transform, ix + seg / 2f, hy, seg, true);
        Label(overlayRoot.transform, "◆", 10f, Gold, W / 2f - 42f, hy, 16, 14);
        Label(overlayRoot.transform, "设置", 24f, GoldLight, W / 2f, hy, 80, 32);
        Label(overlayRoot.transform, "◆", 10f, Gold, W / 2f + 42f, hy, 16, 14);
        Ornament(overlayRoot.transform, ix + iw - seg / 2f, hy, seg, false);

        // 关闭：金底高光半径21
        float closeCy = panelTop + ph - 35f;
        var closeGo = new GameObject("CloseBtn", typeof(RectTransform),
            typeof(Image), typeof(Button));
        closeGo.transform.SetParent(overlayRoot.transform, false);
        Place(closeGo, W / 2f, closeCy, iw, 42f);
        var closeImg = closeGo.GetComponent<Image>();
        closeImg.sprite = RoundedSprite(21f);
        closeImg.type = Image.Type.Sliced;
        closeImg.color = Gold;
        PanelIn(closeGo.transform, 0, -42f * 0.225f, iw, 42f * 0.55f,
            WithA(GoldLight, 0.55f), true, 21f);
        LabelIn(closeGo.transform, "关闭", 17f,
            new Color(0.25f, 0.15f, 0f), 0, 0, iw, 42);
        var closeBtn = closeGo.GetComponent<Button>();
        closeBtn.targetGraphic = closeImg;
        closeBtn.transition = Selectable.Transition.None;
        closeBtn.onClick.AddListener(() => { ClickHaptic(); CloseOverlay(); });
    }

    // 首页换按钮风格后重建首页但保留设置浮层在最上
    private void BuildHomeKeepOverlay()
    {
        string keep = overlay;
        BuildHome();
        overlay = keep;
        BuildOverlay();
    }

    private void SettingToggle(Transform parent, float cx, float cy,
        float w, string title, string sub, string icon, bool value,
        Action<bool> onChange)
    {
        GlassRow(parent, cx, cy, w, 52f);
        // 整行可点（照 Godot _add_btn 整行 rect）
        HitButton(parent, cx, cy, w, 52f, () =>
        {
            onChange(!value);
            ClickHaptic();
            if (title == "震动反馈" && !value) SndHaptic(60);
            BuildOverlay();
        });
        SettingsIcon(parent, cx - w / 2f + 30f, cy, icon);
        // 标签左边缘 = 行左 +56
        LabelLeft(parent, title, 16f, Cream, cx - w / 2f + 56f, cy - 7f);
        LabelLeft(parent, sub, 11f, WithA(Cream, 0.6f),
            cx - w / 2f + 56f, cy + 12f);
        // 开关 51x31：开金 / 关(0.45,0.48,0.55,0.55)，圆钮 d27
        float tx = cx + w / 2f - 39.5f;
        var go = new GameObject("Toggle", typeof(RectTransform),
            typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, tx, cy, 51f, 31f);
        var img = go.GetComponent<Image>();
        img.sprite = RoundedSprite(15.5f);
        img.type = Image.Type.Sliced;
        img.color = value ? Gold : new Color(0.45f, 0.48f, 0.55f, 0.55f);
        var knobShadow = PanelIn(go.transform, value ? 10f : -10f, 1f,
            27f, 27f, new Color(0f, 0f, 0f, 0.25f), true, 13.5f);
        knobShadow.sprite = circleSprite;
        var knob = PanelIn(go.transform, value ? 10f : -10f, 0, 27f, 27f,
            Color.white, true, 13.5f);
        knob.sprite = circleSprite;
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        btn.onClick.AddListener(() =>
        {
            onChange(!value);
            ClickHaptic();
            if (title == "震动反馈" && !value) SndHaptic(60);
            BuildOverlay();
        });
    }

    private void BuildSlider(Transform parent, float cx, float cy,
        float w, float min, float max, float value, Action<float> onChange)
    {
        var go = new GameObject("Slider", typeof(RectTransform),
            typeof(Slider));
        go.transform.SetParent(parent, false);
        // 命中区照 Godot：轨道左右各扩 14、高 40；轨道在内缩 14 处
        Place(go, cx, cy, w + 28f, 40f);

        var bgGo = new GameObject("Background", typeof(RectTransform),
            typeof(Image));
        bgGo.transform.SetParent(go.transform, false);
        Full(bgGo);
        var bgImg = bgGo.GetComponent<Image>();
        bgImg.sprite = roundedSprite;
        bgImg.type = Image.Type.Sliced;
        bgImg.color = new Color(1f, 1f, 1f, 0.3f);
        var bgRt = bgGo.GetComponent<RectTransform>();
        bgRt.offsetMin = new Vector2(14f, 18f);
        bgRt.offsetMax = new Vector2(-14f, -18f);

        var fillArea = new GameObject("Fill Area", typeof(RectTransform));
        fillArea.transform.SetParent(go.transform, false);
        Full(fillArea);
        var faRt = fillArea.GetComponent<RectTransform>();
        faRt.offsetMin = new Vector2(14f, 18f);
        faRt.offsetMax = new Vector2(-14f, -18f);
        var fillGo = new GameObject("Fill", typeof(RectTransform),
            typeof(Image));
        fillGo.transform.SetParent(fillArea.transform, false);
        Full(fillGo);
        var fillImg = fillGo.GetComponent<Image>();
        fillImg.sprite = roundedSprite;
        fillImg.type = Image.Type.Sliced;
        fillImg.color = Gold;

        var handleArea = new GameObject("Handle Slide Area",
            typeof(RectTransform));
        handleArea.transform.SetParent(go.transform, false);
        Full(handleArea);
        var haRt = handleArea.GetComponent<RectTransform>();
        // Slider 会把 handle 纵向锚点拉满父高，父高须等于圆钮直径 26
        haRt.offsetMin = new Vector2(14f, 7f);
        haRt.offsetMax = new Vector2(-14f, -7f);
        var handleGo = new GameObject("Handle", typeof(RectTransform),
            typeof(Image));
        handleGo.transform.SetParent(handleArea.transform, false);
        var handleRt = handleGo.GetComponent<RectTransform>();
        handleRt.sizeDelta = new Vector2(26f, 0f); // 高由锚点拉满 26，照 Godot 半径13
        var handleImg = handleGo.GetComponent<Image>();
        handleImg.sprite = circleSprite;
        handleImg.color = Color.white;

        var slider = go.GetComponent<Slider>();
        slider.fillRect = fillGo.GetComponent<RectTransform>();
        slider.handleRect = handleRt;
        slider.targetGraphic = handleImg;
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = min;
        slider.maxValue = max;
        slider.wholeNumbers = false;
        slider.value = value;
        // 同值守卫：吸附回写 slider.value 会重入回调、拖动中
        // 同一档位反复触发，原先每下都 SaveSettings+同步声音/
        // 刷新操作组。值没变不重复 onChange，终态不变。
        float lastSent = value;
        slider.onValueChanged.AddListener(v =>
        {
            float snapped = Mathf.Clamp(Mathf.Round(v / 5f) * 5f,
                min, max);
            if (Mathf.Abs(slider.value - snapped) > 0.01f)
                slider.value = snapped;
            if (Mathf.Abs(snapped - lastSent) < 0.01f) return;
            lastSent = snapped;
            onChange(snapped);
        });
    }

    private class RuleSection
    {
        public string Title;
        public string Icon;
        public string[] Lines;
        public RuleSection(string title, string icon, params string[] lines)
        {
            Title = title;
            Icon = icon;
            Lines = lines;
        }
    }

    // 照 Godot _rules_sections（含局域网联机章 5 条、操作小贴士 5 条）
    // 网页版无联机：隐藏局域网联机章（同 Godot 网页版）
    private static List<RuleSection> RulesSections()
    {
        var sections = new List<RuleSection>
        {
            new RuleSection("基本玩法", "person",
                "四人两副牌（108 张），对家为一队，每人 27 张。",
                "轮流出牌，逆时针进行，下家在右手边；先出完者为头游，其后依次二游、三游、末游。",
                "快速开始只打一副牌立即结算；完整对局从打 2 开始升级，一路打到过 A 分胜负。"),
            new RuleSection("牌型", "stack",
                "单张 / 对子 / 三张 / 三带二（三带二要整手出）。",
                "顺子：5 张连续，A 可作最大，也可作最小（如 A 2 3 4 5）。",
                "连对：3 对连续；钢板：2 组连续三张。",
                "普通牌型只能管同类型、同张数的牌，比大小看主牌点数；炸弹可以管一切普通牌型。"),
            new RuleSection("大小顺序", "sort",
                "单张大小：大王 > 小王 > 级牌 > A > K > Q > J > 10 > … > 3 > 2（级牌除外时）。",
                "炸弹大小：4 张炸弹 < 5 张 < 同花顺 < 6 张 < 7 张 < 8 张 < 天王炸（4 张王）。",
                "同张数炸弹之间比点数；同花顺按主牌点数比大小。"),
            new RuleSection("逢人配", "sparkle",
                "红桃级牌是「逢人配」，是百搭牌，可以代替除大小王外的任意一张牌，凑对子、顺子、炸弹都可以。",
                "逢人配单独打出时按级牌本身计算。"),
            new RuleSection("进贡与抗贡", "gift",
                "上一局末游向头游进贡一张最大的牌（逢人配除外）；双下时两名输家各进一张最大的牌，大牌给头游、小牌给二游。",
                "赢家回一张不大于 10 的小牌给进贡者（还贡）；没有不大于 10 的牌时回最小的一张。",
                "进贡方手中有两张大王可以抗贡（双下时两名输家合计两张大王也可抗贡），免除进贡；无人进贡时由头游先出。",
                "进贡的人先出牌（双贡时进大牌的人先出）。"),
            new RuleSection("升级与打 A", "chart",
                "双下（包揽头游、二游）：升 3 级；头游 + 三游：升 2 级；头游 + 末游：升 1 级。",
                "从打 2 开始逐级上升，打到 A 时必须拿到头游且对家不是末游才能过 A 获胜，否则继续打 A。",
                "三把不过 A 则退回打 2 重新开始（以游戏内结算提示为准）。"),
            new RuleSection("接风", "wind",
                "头游出完最后一手牌无人管得起时，由其对家接风领出下一轮。",
                "若对家也已出完，则由下家领出。"),
            new RuleSection("操作小贴士", "hand",
                "滑动手牌可连续选牌，点按切换，点空白处取消选择。",
                "按住牌桌空白处不放，手牌变半透明、倒计时和操作按钮隐藏，方便看牌桌，松开恢复。",
                "花色按钮一键选取该花色的同花顺；「理牌」按牌型分组显示。",
                "出牌操作组固定居中、己方回合才显示，大小在设置里调整；每回合 30 秒，超时自动处理。",
                "托管后由 AI 代打，点中央「取消托管」大字或右下「托管中」按钮随时接管。"),
        };
        if (!IsWebExtras())
            sections.Add(new RuleSection("局域网联机", "wifi",
                "和朋友连同一个 WiFi，一人点「局域网联机」再点「创建房间」，选好房间设置（过几/局数/对局时间、观战、理牌、出牌时间、发牌、进还贡、人机）后开房，设置全房同步生效。",
                #if UNITY_ANDROID
                "朋友点「局域网联机」，在「附近房间」里点「加入」即可同桌；找不到时也可手动输入房间地址（IP:端口）。第一次联机时确保与朋友连同一 WiFi。",
#else
                "朋友点「局域网联机」，在「附近房间」里点「加入」即可同桌；找不到时也可手动输入房间地址（IP:端口）。第一次联机时记得允许「本地网络」权限。",
#endif
                "空座位旁点「+ AI」可手动添加 AI 陪打，不想要了点「移除」；真人进房后点「准备」。",
                "四个座位都满了，房主点「开始游戏」开打。满座或对局中时，房主允许观战的房间可点「观战」加入；第一视角观战跟随邀请者视角。",
                "中途掉线不用慌，会自动托管代打，重新进房就能回到自己的座位。"));
        return sections;
    }

    private void BuildRules()
    {
        // 变暗遮罩已在 BuildOverlay 建于缩放根之外
        float pw = Mathf.Min(720f, W - 48f);
        float ph = SafeH - 36f;
        float panelLeft = W / 2f - pw / 2f;
        float panelTop = SafeH / 2f - ph / 2f;
        // 面板半径22 深蓝渐变 + 金边1.8
        Panel(overlayRoot.transform, W / 2f, SafeH / 2f, pw, ph, Gold,
            true, false, 22f);
        GradPanel(overlayRoot.transform, W / 2f, SafeH / 2f, pw - 3.6f, ph - 3.6f,
            NavyLight, NavyDeep, 20.2f);
        Panel(overlayRoot.transform, W / 2f, SafeH / 2f, pw, ph,
            new Color(0f, 0f, 0f, 0f), true, true, 22f);
        PanelHeader(panelLeft, panelTop, pw, "掼蛋规则");

        var sections = RulesSections();
        float wrapW = pw - 44f - 17f;
        float total = 0f;
        foreach (var sec in sections)
        {
            total += 26f;
            foreach (string line in sec.Lines)
                total += WrapLines(line, 15f, wrapW).Count * 21f + 3f;
            total += 12f;
        }
        float contentH = total + 24f;
        float viewTop = panelTop + 50f;
        float viewH = ph - 120f;
        Transform content = MakeScrollView(overlayRoot.transform, W / 2f,
            viewTop + viewH / 2f, pw - 24f, viewH, contentH);
        float y = H / 2f - contentH / 2f + 12f;
        foreach (var sec in sections)
        {
            // 章图标圈 r15 + 章名18
            float icx = panelLeft + 37f;
            var ring = Panel(content, icx, y, 30f, 30f, WithA(Gold, 0.5f),
                true, false, 15f);
            ring.sprite = circleSprite;
            var fill = Panel(content, icx, y, 28f, 28f, WithA(Gold, 0.16f),
                true, false, 14f);
            fill.sprite = circleSprite;
            var holder = new GameObject("RuleIcon", typeof(RectTransform));
            holder.transform.SetParent(content, false);
            Place(holder, icx, y, 15f, 15f);
            IconIn(holder.transform, sec.Icon, 0, 0, 15f, GoldLight);
            LabelLeft(content, sec.Title, 18f, GoldLight,
                panelLeft + 61f, y);
            y += 26f;
            foreach (string line in sec.Lines)
            {
                foreach (string ln in WrapLines(line, 15f, wrapW))
                {
                    LabelLeft(content, "◆", 9f, Gold, panelLeft + 22f, y);
                    LabelLeft(content, ln, 15f, WithA(Cream, 0.92f),
                        panelLeft + 39f, y);
                    y += 21f;
                }
                y += 3f;
            }
            y += 12f;
        }

        float btnW = 108f + MeasureText("知道了", 17f);
        NavyBtn(overlayRoot.transform, "知道了", W / 2f,
            panelTop + ph - 39f, btnW, 46f, true, 17f,
            () => { ClickHaptic(); CloseOverlay(); });
    }

    private void ShowSettlement()
    {
        SetPeek(false); // 结算弹窗下不能残留 peek 透明/隐藏
        phase = "settlement";
        Clear(overlayLayer);
        overlayDim = MakePopupDim(overlayLayer);
        float pw = Mathf.Min(560f, W - 48f);
        // 正文按 16pt / pw-72 实测折行，动态高 174+min(行*25, 0.42SafeH)
        var lines = new List<string>();
        foreach (string para in settlementText.Split('\n'))
        {
            if (para.Trim() == "") continue;
            lines.AddRange(WrapLines(para, 16f, pw - 96f));
        }
        float textH = Mathf.Min(lines.Count * 25f, SafeH * 0.42f);
        float ph = Mathf.Min(174f + textH, SafeH - 24f);
        float cy = SafeH / 2f;
        float panelTop = cy - ph / 2f;
        // 双风格跟随设置（与更新弹窗/返回确认窗一致）：
        // 国风金玉=金渐变边/玉绿芯/内细金线/四角环，
        // 现代电竞=霓虹切角边/深色芯/accent/发光
        bool esport = btnStyle == "esport";
        InfoPanelAt(overlayLayer, W / 2f, cy, pw, ph);
        Color titleC = esport
            ? new Color(0.55f, 0.95f, 1.0f) : GoldLight;
        Color bodyC = esport
            ? new Color(0.88f, 0.97f, 1.0f) : Cream;
        string title = settlementTitle != "" ? settlementTitle : "本局结束";
        Label(overlayLayer, title, 32f, titleC, W / 2f,
            panelTop + 48f, pw - 48f, 42);
        // 正文可滚动（行高25）
        float ty = panelTop + 82f;
        float contentH = lines.Count * 25f;
        Transform content = MakeScrollView(overlayLayer, W / 2f,
            ty + textH / 2f, pw - 48f, textH, Mathf.Max(contentH, 1f));
        float ly = H / 2f - Mathf.Max(contentH, 1f) / 2f + 12.5f;
        foreach (string ln in lines)
        {
            // 已按实测字宽预折行：禁止 Label 内部再自动换行，
            // 否则实际字宽略超框宽时一行变两行、上下叠字
            var lt = Label(content, ln, 16f, bodyC, W / 2f, ly,
                pw - 72f, 24);
            lt.horizontalOverflow = HorizontalWrapMode.Overflow;
            ly += 25f;
        }
        if (contentH > textH + 1f)
        {
            float sx = W / 2f + pw / 2f - 22f;
            float sy = ty + textH / 2f;
            var up = Panel(overlayLayer, sx, sy - 7.5f, 10f, 7f,
                WithA(titleC, 0.7f), false);
            up.sprite = DiamondSprite();
            var down = Panel(overlayLayer, sx, sy + 7.5f, 10f, 7f,
                WithA(titleC, 0.7f), false);
            down.sprite = DiamondSprite();
        }
        float by = panelTop + ph - 53f;
        if (netRole == "guest" && !LanIsRoomHost())
        {
            string glabel = mode == "quick" ? "回到首页" : "等待房主开始下一局";
            float gbw = MeasureText(glabel, 20f) + 104f;
            Btn(overlayLayer, glabel, W / 2f, by, gbw, 50f, true, 20f,
                () => { ClickHaptic(); if (mode == "quick") GoHome(); else NextRound(); });
        }
        else if (mode == "quick")
        {
            float bw = Mathf.Min(210f, (pw - 72f - 16f) / 2f);
            Btn(overlayLayer, "再来一局", W / 2f - bw / 2f - 8f, by,
                bw, 50f, true, 20f,
                () => { ClickHaptic(); PlayAgainQuick(); });
            Btn(overlayLayer, "回到首页", W / 2f + bw / 2f + 8f, by,
                bw, 50f, false, 20f,
                () => { ClickHaptic(); GoHome(); });
        }
        else
        {
            // 完整模式单钮宽=实测+104，文案随状态
            string label = matchOver ? "重新开赛" : "下一局";
            float bw = MeasureText(label, 20f) + 104f;
            Btn(overlayLayer, label, W / 2f, by, bw, 50f, true, 20f,
                () => { ClickHaptic(); NextRound(); });
        }
        RefreshTable();
    }

    // ------------------------------------------------------------ 每帧更新
    // 安卓返回键（KeyCode.Escape）：逐层关闭，不直接退出。
    // 公告须点「知道了」确认已读，返回键忽略；更新弹窗/浮层
    // 走各自关闭逻辑（联机大厅关闭=离开房间、返回房间确认窗
    // 关闭=取消，均为现有按钮同款行为）；联机对局中弹返回房间
    // 确认窗；单机对局回首页；首页双击才退出。iOS/WebGL 空操作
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
        if (state == "table")
        {
            if (netRole != "none" && lan != null && lan.InGame)
                LanReturnToRoomButton();
            else
                ConfirmGoHome();
            return;
        }
        if (time - lastBackAt < 2f)
            Application.Quit();
        else
        {
            lastBackAt = time;
            ShowToast("再按一次返回键退出游戏");
        }
#endif
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        time += dt;
        RunDeferredAiDecide(); // 上帧调度的 AI 决策，本帧算（V1.8）
        HandleAndroidBack();
        LanUpdate(dt);
        UpdateSleepTimeout();
        UpdateOverlayClock();
        UpdateOverlayAnim(dt);
        InputUpdate();

        // 屏幕尺寸/安全区变化（左右横屏翻转）→ 重算并重排
        if (Screen.width != lastScreenW || Screen.height != lastScreenH ||
            Screen.safeArea != lastSafeArea)
        {
            ApplyOrientation(); // 翻转后重申双向允许，防单边卡住
            ComputeSafe();
            if (state == "home")
            {
                string keep = overlay;
                BuildHome();
                overlay = keep;
                if (overlay != "") BuildOverlay();
            }
            else
            {
                RefreshTableBg();
                RefreshTable();
                if (overlay != "") BuildOverlay();
            }
        }

        if (toastUntil > 0f)
        {
            if (time > toastUntil)
            {
                toastRoot.SetActive(false);
                toastUntil = -1f;
            }
            else
            {
                // 弹出：0.35 秒上浮 8pt + 0.96→1 放大 + 淡入；
                // 最后 0.3 秒淡出
                float age = time - toastShownAt;
                float p = Mathf.Clamp01(age / 0.35f);
                float e = 1f - Mathf.Pow(1f - p, 3f);
                float remain = toastUntil - time;
                float alpha = Mathf.Min(e,
                    Mathf.Clamp01(remain / 0.3f));
                if (toastGroup != null) toastGroup.alpha = alpha;
                float sc = 0.96f + 0.04f * e;
                toastRoot.transform.localScale =
                    new Vector3(sc, sc, 1f);
                Place(toastRoot, toastCx, toastCy - 8f * (1f - e),
                    toastW, toastH);
            }
        }

        if (setFps && fpsText != null)
        {
            fpsFrames++;
            fpsTimer += dt;
            if (fpsTimer >= 0.5f)
            {
                fpsText.text = Mathf.RoundToInt(fpsFrames / fpsTimer) + " FPS";
                fpsFrames = 0;
                fpsTimer = 0f;
            }
        }

        // 徽章动态：思考三金点呼吸 + 低牌数红光晕脉冲。
        // 呼吸动画 30Hz 更新足够（相位按绝对时间算，不漂移），
        // 避免 120Hz 下每帧改颜色触发整张 Canvas 重建。
        badgeAnimAccum += dt;
        badgeTickFrame = badgeAnimAccum >= 1f / 30f;
        if (badgeTickFrame)
        {
            badgeAnimAccum = 0f;
            for (int i = 0; i < thinkingDots.Count; i++)
            {
                if (thinkingDots[i] == null) continue;
                float a = 0.35f + 0.65f *
                    Mathf.Abs(Mathf.Sin(time * 7f - (i % 3) * 1.05f));
                thinkingDots[i].color = WithA(GoldLight, a);
            }
            float lowPulse = 0.6f + 0.4f * Mathf.Sin(time * 5.7f);
            foreach (var halo in lowHalos)
            {
                if (halo == null) continue;
                halo.transform.localScale =
                    new Vector3(lowPulse, lowPulse, 1f);
            }
        }
        UpdateFirstMarkAnim();

        if (UpdateExtras(dt)) return;
        if (state == "home") return;
        if (state != "table") return;

        // 特效（时长 1.15，照 Godot fx_t）
        if (fxT >= 0f) UpdateFx(dt);

        // 气泡过期
        bool bubbleExpired = false;
        for (int seat = 0; seat < 4; seat++)
            if (!string.IsNullOrEmpty(bubbleText[seat]) &&
                time > bubbleUntil[seat])
            {
                bubbleText[seat] = "";
                bubbleExpired = true;
            }
        if (bubbleExpired) RefreshBubbles();

        // 单机浮层不暂停对局（照 Godot）；联机浮层计时由
        // LanDriveNetTimers 补驱动，这里避免双驱动
        if (overlay != "" && netRole != "none") return;

        switch (phase)
        {
            case "dealing":
                UpdateDealing(dt * LanDealSpeedFactor());
                break;
            case "tribute":
                tributeT -= dt;
                if (tributeGroup != null)
                    tributeGroup.alpha = tributeT < 0.3f
                        ? Mathf.Clamp01(tributeT / 0.3f) : 1f;
                if (tributeT <= 0f)
                {
                    tributeT = -1f;
                    Clear(fxLayer);
                    if (!LanGuestTributeDone()) BeginTurn(pendingLeader);
                }
                break;
            case "my":
                if (EffectiveTurnSeconds > 0f) countdown -= dt;
                UpdateClockVisual();
                if (EffectiveTurnSeconds > 0f && countdown <= 0f)
                    OnTimeout();
                break;
            case "ai":
                if (EffectiveTurnSeconds > 0f)
                    countdown = Mathf.Max(0f, countdown - dt);
                UpdateClockVisual();
                aiTimer -= dt;
                if (aiTimer <= 0f && aiHasPending)
                {
                    int seat = currentSeat;
                    var cards = aiPendingCards;
                    aiHasPending = false; aiDecideSeq++;
                    if (cards == null || cards.Count == 0)
                        DoPass(seat);
                    else
                        DoPlay(seat, cards);
                }
                break;
            case "settling":
                settleDelay -= dt;
                if (settleDelay <= 0f &&
                    (overlay == "settings" || overlay == "rules"
                     || overlay == "confirm"))
                    settleDelay = 0.05f; // 等浮层关闭再弹结算
                else if (settleDelay <= 0f)
                {
                    settleDelay = -1f;
                    ShowSettlement();
                }
                break;
        }
    }


    // ------------------------------------------------------------ 破坏确认统一
    // 解散/离开/踢出/重开/回首页/返回房间全部走这一套：
    // 同一面板（双风格 InfoPanelAt）、同一按钮（Btn）、
    // 取消在左、确认在右，点遮罩=取消。returnOverlay 为
    // "lan" 时取消后重建大厅（确认窗盖住大厅的场景）。
    private bool InActiveRound()
    {
        return state == "table" && (phase == "dealing"
            || phase == "tribute" || phase == "my"
            || phase == "ai");
    }

    private void ConfirmGoHome()
    {
        if (!InActiveRound()) { GoHome(); return; }
        ShowDestructiveConfirm("当前正在对局中",
            "确定回到首页吗？本局将结束。", "回首页", GoHome);
    }

    private void ConfirmRestartRound()
    {
        // 客人非房主点重开只有提示文案，不弹确认
        bool guestNoRight = netRole == "guest"
            && !(lan != null && lan.OnlineMode && LanIsRoomHost());
        if (!InActiveRound() || guestNoRight)
        {
            RestartRound();
            return;
        }
        ShowDestructiveConfirm("当前正在对局中",
            netRole == "none"
                ? "确定重开本局吗？当前进度将作废。"
                : "确定重开本局吗？全员当前进度将作废。",
            "重开", RestartRound);
    }

    private void ShowDestructiveConfirm(string title, string body,
        string okLabel, Action action, string returnOverlay = "")
    {
        SetPeek(false);
        LanCaptureInputs(); // 确认窗盖大厅前先存输入，取消重建不丢
        confirmTitle = title ?? "";
        confirmBody = body ?? "";
        confirmOkLabel = string.IsNullOrEmpty(okLabel)
            ? "确定" : okLabel;
        confirmAction = action;
        confirmReturnOverlay = returnOverlay ?? "";
        overlay = "confirm";
        BuildDestructiveConfirm();
        if (state == "table") { RefreshAction(); RefreshClock(); }
    }

    private void BuildDestructiveConfirm()
    {
        Clear(overlayLayer);
        overlayDim = MakePopupDim(overlayLayer,
            CancelDestructiveConfirm);
        overlayDim.color = new Color(0.01f, 0.03f, 0.08f, 0.55f);
        bool esport = btnStyle == "esport";
        float pw = Mathf.Min(500f, W - 48f);
        float ph = 250f;
        float cx = W / 2f;
        float cy = SafeH / 2f;
        InfoPanelAt(overlayLayer, cx, cy, pw, ph);
        Label(overlayLayer, confirmTitle, 32,
            esport ? Color.white : new Color(1.0f, 0.93f, 0.78f),
            cx, cy - 62f, pw - 48f, 44);
        Label(overlayLayer, confirmBody,
            confirmBody.Length > 18 ? 21f : 25f, StyleFg(),
            cx, cy - 8f, pw - 48f, 56);
        float bw = 176f;
        Btn(overlayLayer, "取消", cx - 106f, cy + 72f, bw, 54f,
            false, 21, CancelDestructiveConfirm);
        Btn(overlayLayer, confirmOkLabel, cx + 106f, cy + 72f,
            bw, 54f, true, 21, AcceptDestructiveConfirm);
    }

    private void CancelDestructiveConfirm()
    {
        LanClick();
        confirmAction = null;
        string back = confirmReturnOverlay;
        confirmReturnOverlay = "";
        if (back == "lan")
        {
            overlay = "lan";
            BuildLanLobby();
        }
        else
        {
            overlay = "";
            Clear(overlayLayer);
        }
        if (state == "table") { RefreshAction(); RefreshClock(); }
        LanAfterCloseOverlay();
    }

    private void AcceptDestructiveConfirm()
    {
        LanClick();
        Action action = confirmAction;
        confirmAction = null;
        confirmReturnOverlay = "";
        overlay = "";
        Clear(overlayLayer);
        if (state == "table") { RefreshAction(); RefreshClock(); }
        if (action != null) action();
    }

    // ------------------------------------------------------------ 浮层倒计时
    // 设置/规则/大厅/确认窗盖住牌桌时回合照常走（联机不
    // 暂停、单机浮层也不暂停），己方时钟原本被浮层挡住
    // 看不见，容易莫名超时。右上角浮一枚倒计时牌，盖在
    // 浮层之上；≤5 秒变红。无浮层时不显示（牌桌时钟照旧）。
    private void UpdateOverlayClock()
    {
        bool show = state == "table" && overlay != ""
            && (phase == "my" || phase == "ai")
            && EffectiveTurnSeconds > 0f;
        if (!show)
        {
            if (overlayClockRoot != null
                && overlayClockRoot.activeSelf)
                overlayClockRoot.SetActive(false);
            overlayClockSig = "";
            return;
        }
        int sec = Mathf.Max(0, Mathf.CeilToInt(countdown));
        bool urgent = sec <= 5;
        string who = trustee && currentSeat == 0 ? "托管中"
            : currentSeat == 0 && !IsSpectatorView ? "轮到你"
            : names[currentSeat] + " 出牌";
        string text = TruncateToWidth(
            who + " · 还剩 " + sec + " 秒", 15f, 184f);
        bool bannerShown = lanBannerRoot != null
            && lanBannerRoot.activeSelf;
        string sig = text + "|" + urgent + "|"
            + Mathf.RoundToInt(safeM) + "|" + bannerShown;
        if (sig == overlayClockSig && overlayClockRoot != null
            && overlayClockRoot.activeSelf) return;
        overlayClockSig = sig;
        if (noticeLayer == null) return;
        float w = 196f, h = 36f;
        float cx = W - safeM - w / 2f - 6f;
        // 断线横幅在顶部时下移一行，防与横幅按钮重叠
        float cy = bannerShown ? 66f : 25f;
        if (overlayClockRoot == null)
        {
            overlayClockRoot = new GameObject("OverlayClock",
                typeof(RectTransform));
            overlayClockRoot.transform.SetParent(noticeLayer,
                false);
            overlayClockBg = Panel(overlayClockRoot.transform,
                0f, 0f, w, h, NavyDeep, true, false, h / 2f);
            // Panel 用绝对坐标 Place，子层需改回相对中心
            PlaceIn(overlayClockBg.gameObject, 0f, 0f, w, h);
            overlayClockText = LabelIn(overlayClockRoot.transform,
                text, 15f, GoldLight, 0f, 0f, w - 12f, h,
                TextAnchor.MiddleCenter, true);
        }
        Place(overlayClockRoot, cx, cy, w, h);
        overlayClockBg.color = urgent
            ? new Color(0.45f, 0.06f, 0.06f, 0.94f)
            : new Color(0.02f, 0.08f, 0.18f, 0.92f);
        overlayClockText.text = text;
        overlayClockText.color = urgent
            ? new Color(1f, 0.62f, 0.58f) : GoldLight;
        overlayClockRoot.SetActive(true);
        noticeLayer.SetAsLastSibling();
        if (toastLayer != null) toastLayer.SetAsLastSibling();
    }

    // ------------------------------------------------------------ 防锁屏
    // 对局中/联机房间内不自动锁屏（想牌、等朋友准备时
    // 屏幕不灭）；回首页恢复系统设置，省电不常亮。
    private void UpdateSleepTimeout()
    {
        bool never = state == "table"
            || (lan != null && lan.State != "idle");
        if (sleepStateInit && never == sleepNeverApplied) return;
        sleepStateInit = true;
        sleepNeverApplied = never;
        Screen.sleepTimeout = never
            ? SleepTimeout.NeverSleep
            : SleepTimeout.SystemSetting;
    }

    // 发牌动画（照 Godot _draw_dealing 时间线）：0.14 起每 24ms
    // 一手 2 张共 56 手逆时针己→右→对→左，飞行 0.38 贝塞尔，
    // 己方牌面抬高 28 理牌 1.86–2.18 滑入，三家落摞，牌堆呼吸圈，
    // 发牌中胶囊，级牌提示 2.14，首出徽章 2.48，总长 2.82。
    private void UpdateDealing(float dt)
    {
        float prevT = dealT;
        dealT += dt;
        if (dt > 0f) DealSounds(prevT, dealT);
        float t = dealT;
        Vector2 deck = new Vector2(W / 2f, SafeH * 0.40f);
        int[] seatOrder = { 0, 3, 2, 1 };

        // 三家落摞逐张出现
        int pileIdx = 0;
        foreach (int seat in new[] { 1, 2, 3 })
        {
            Vector2 center = PilePos(seat);
            float rot = seat == 1 ? -90f : (seat == 3 ? 90f : 0f);
            for (int i = 0; i < 8; i++)
            {
                int needed = i * 4 + 1;
                int flightIndex = (needed + 1) / 2 - 1;
                float appear = 0.14f +
                    (flightIndex * 4 + seat) * 0.024f + 0.38f + 0.03f;
                float alpha = Mathf.Clamp01((t - appear) / 0.08f);
                if (pileIdx < dealPiles.Count && alpha > 0.003f &&
                    (pileIdx >= dealPileDone.Count ||
                     !dealPileDone[pileIdx]))
                {
                    float offset = i - 3.5f;
                    var pos = center + new Vector2(
                        seat == 2 ? offset * 2f : offset * 10f,
                        seat == 2 ? offset * 9f : offset * 1.5f);
                    SetDealCard(dealPiles[pileIdx],
                        pileIdx < dealPileGroups.Count
                            ? dealPileGroups[pileIdx] : null,
                        pos, rot, 1f, alpha);
                    if (alpha >= 1f &&
                        pileIdx < dealPileDone.Count)
                        dealPileDone[pileIdx] = true;
                }
                pileIdx++;
            }
        }

        // 己方牌面飞入抬高底排 → 理牌滑入最终位置
        {
            var hand = Hand;
            float cw = CardW();
            float ch = cw * 1.42f;
            float bottom = HandTop() + HandH() - 6f;
            float avail = W - 24f - safeM * 2f;
            float step = hand.Count > 1
                ? Mathf.Min(cw * 0.64f, (avail - cw) / (hand.Count - 1))
                : 0f;
            float total = cw + step * Mathf.Max(0, hand.Count - 1);
            float x0 = (W - total) / 2f;
            for (int emission = 0; emission < 56; emission += 4)
            {
                int flightIndex = emission / 4;
                for (int pair = 0; pair < 2; pair++)
                {
                    int index = flightIndex * 2 + pair;
                    if (index >= hand.Count ||
                        index >= dealMyCards.Count) continue;
                    float start = 0.14f + emission * 0.024f +
                        pair * 0.035f;
                    if (t < start) continue; // 未出场：保持隐藏不重算
                    if (index < dealMyDone.Count && dealMyDone[index])
                        continue; // 已落定：不再每帧重设
                    // 飞到抬高排后到理牌前静止：只设一次
                    if (t < 1.86f && index < dealMyPlateau.Count &&
                        dealMyPlateau[index]) continue;
                    var finalPos = new Vector2(
                        x0 + index * step + cw / 2f, bottom - ch / 2f);
                    var raised = new Vector2(
                        W / 2f + (finalPos.x - W / 2f) * 0.97f,
                        finalPos.y - 28f);
                    var control = new Vector2(
                        (deck.x + raised.x) / 2f +
                            (index % 3 - 1) * 26f,
                        Mathf.Min(deck.y, raised.y) - 46f);
                    float tilt = (index % 5 - 2) * 2.2f;
                    float flightEnd = start + 0.38f;
                    Vector2 pos;
                    if (t < start) pos = deck;
                    else if (t < flightEnd)
                        pos = Bezier(deck, control, raised,
                            EaseOutCubic((t - start) / 0.38f));
                    else if (t < 1.86f) pos = raised;
                    else if (t < 2.18f)
                        pos = Vector2.Lerp(raised, finalPos,
                            EaseInOut((t - 1.86f) / 0.32f));
                    else pos = finalPos;
                    float rot = Kf4(t, -16f, tilt, tilt, 0f,
                        start, flightEnd, 1.86f, 2.18f);
                    float scale = Kf5(t, 0.78f, 1.17f, 1.07f, 1.07f,
                        1f, start, start + 0.19f, flightEnd, 1.86f,
                        2.18f);
                    float dur = 2.18f - start;
                    float alpha = Kf3(t, 0f, 1f, 1f,
                        start, start + dur * 0.02f, 2.18f);
                    SetDealCard(dealMyCards[index],
                        index < dealMyGroups.Count
                            ? dealMyGroups[index] : null,
                        pos, rot, scale, alpha);
                    if (t >= 2.18f && index < dealMyDone.Count)
                        dealMyDone[index] = true;
                    if (t >= flightEnd && t < 1.86f &&
                        index < dealMyPlateau.Count)
                        dealMyPlateau[index] = true;
                }
            }
        }

        // 三家牌背飞向落摞
        {
            int backIdx = 0;
            for (int emission = 0; emission < 56; emission++)
            {
                int seat = seatOrder[emission % 4];
                if (seat == 0) continue;
                int flightIndex = emission / 4;
                int pairCount = flightIndex < 13 ? 2 : 1;
                for (int pair = 0; pair < pairCount; pair++)
                {
                    if (backIdx >= dealBacks.Count) break;
                    float start = 0.14f + emission * 0.024f +
                        pair * 0.03f;
                    float dur = 0.38f + 0.04f;
                    if (t < start || t > start + dur)
                    {
                        // 未出场/已落摞消失：确保隐藏后跳过重算
                        if (dealBacks[backIdx].gameObject.activeSelf)
                            dealBacks[backIdx].gameObject
                                .SetActive(false);
                        backIdx++;
                        continue;
                    }
                    var pile = PilePos(seat);
                    float fan = (flightIndex % 5 - 2) * 5f;
                    var target = pile + new Vector2(
                        seat == 2 ? fan * 0.4f : fan,
                        seat == 2 ? fan : fan * 0.15f);
                    var control = new Vector2(
                        (deck.x + target.x) / 2f,
                        Mathf.Min(deck.y, target.y) - 52f);
                    float endRot = seat == 1 ? -90f
                        : (seat == 3 ? 90f : 0f);
                    float flightEnd = start + 0.38f;
                    Vector2 pos = target;
                    if (t >= start && t < flightEnd)
                        pos = Bezier(deck, control, target,
                            EaseOutCubic((t - start) / 0.38f));
                    float rot = Kf3(t, -18f, endRot, endRot,
                        start, flightEnd, start + dur);
                    float scale = Kf4(t, 0.80f, 1.12f, 1f, 1f,
                        start, start + 0.19f, flightEnd, start + dur);
                    float alpha = Kf4(t, 0f, 1f, 1f, 0f,
                        start, start + dur * 0.05f, flightEnd,
                        start + dur);
                    SetDealCard(dealBacks[backIdx],
                        backIdx < dealBackGroups.Count
                            ? dealBackGroups[backIdx] : null,
                        pos, rot, scale, alpha);
                    backIdx++;
                }
            }
        }

        // 中央牌堆 + 呼吸圈
        {
            float deckAlpha = Kf4(t, 0f, 1f, 1f, 0f,
                0f, 0.18f, 1.86f, 2.18f);
            float deckScale = Kf4(t, 0.7f, 1f, 0.86f, 0.86f,
                0f, 0.18f, 1.86f, 2.18f);
            float pulseP = Mathf.Repeat(t / 0.52f, 2f);
            if (pulseP > 1f) pulseP = 2f - pulseP;
            float ringScale = Mathf.Lerp(1f, 1.07f, EaseInOut(pulseP));
            if (dealRing != null)
            {
                bool show = deckAlpha > 0.003f;
                if (dealRing.gameObject.activeSelf != show)
                    dealRing.gameObject.SetActive(show);
                float d = 90f * ringScale * deckScale;
                dealRing.sizeDelta = new Vector2(d, d);
                dealRing.anchoredPosition = new Vector2(
                    deck.x - W / 2f, H / 2f - deck.y);
                if (dealRingImg != null)
                    dealRingImg.color =
                        WithA(Gold, 0.45f * 0.75f * deckAlpha);
            }
            for (int i = 0; i < dealDeck.Count; i++)
            {
                if (t > 2.18f &&
                    !dealDeck[i].gameObject.activeSelf) continue;
                var pos = deck + new Vector2((i - 1) * 3f,
                    (1 - i) * 3f) * deckScale;
                SetDealCard(dealDeck[i],
                    i < dealDeckGroups.Count ? dealDeckGroups[i] : null,
                    pos, (i - 1) * 5f, deckScale, deckAlpha);
            }
        }

        // 发牌中胶囊
        if (dealPillGroup != null)
        {
            float pillAlpha = Kf4(t, 0f, 1f, 1f, 0f,
                0f, 0.25f, 1.61f, 1.86f);
            dealPillGroup.alpha = pillAlpha;
            bool show = pillAlpha > 0.003f;
            if (dealPillGroup.gameObject.activeSelf != show)
                dealPillGroup.gameObject.SetActive(show);
        }

        // 级牌提示
        if (dealLevelPrompt != null && dealLevelGroup != null)
        {
            float pAlpha = t < 2.14f ? 0f : Kf4(t, 0f, 1f, 1f, 0f,
                2.14f, 2.38f, 2.60f, 2.82f);
            float pScale = Kf3(t, 0.72f, 1f, 1f, 2.14f, 2.38f,
                2.82f);
            dealLevelGroup.alpha = pAlpha;
            bool show = pAlpha > 0.003f;
            if (dealLevelPrompt.gameObject.activeSelf != show)
                dealLevelPrompt.gameObject.SetActive(show);
            dealLevelPrompt.localScale =
                new Vector3(pScale, pScale, 1f);
        }

        // 落牌计数分 7 批 +4
        int cnt = 0;
        for (int round = 0; round < 7; round++)
        {
            float landAt = 0.14f + (round * 8 + 7) * 0.024f + 0.38f;
            if (dealT >= landAt) cnt = Mathf.Min(27, (round + 1) * 4);
        }
        if (cnt != dealCountShown)
        {
            dealCountShown = cnt;
            for (int seat = 0; seat < 4; seat++) counts[seat] = cnt;
            RefreshStatic();
        }
        if (dealT >= DealTotal) FinishDeal();
    }

}

// 面板非滚动区拖动转发到 ScrollRect（设置页标题/关闭区滚动）
public class DragScrollForwarder : MonoBehaviour, IBeginDragHandler,
    IDragHandler, IEndDragHandler
{
    public ScrollRect Target;
    public void OnBeginDrag(PointerEventData e)
    {
        if (Target != null) Target.OnBeginDrag(e);
    }
    public void OnDrag(PointerEventData e)
    {
        if (Target != null) Target.OnDrag(e);
    }
    public void OnEndDrag(PointerEventData e)
    {
        if (Target != null) Target.OnEndDrag(e);
    }
}

// 按压缩放反馈：滑出/禁用/销毁前必须复位，防缩放残留
public class PressScale : MonoBehaviour, IPointerDownHandler,
    IPointerUpHandler, IPointerExitHandler
{
    public float Scale = 0.96f;
    private Vector3 baseScale = Vector3.one;
    private bool pressed;
    private void Awake() { baseScale = transform.localScale; }
    public void OnPointerDown(PointerEventData e)
    {
        pressed = true;
        transform.localScale = baseScale * Scale;
    }
    public void OnPointerUp(PointerEventData e) { ResetScale(); }
    public void OnPointerExit(PointerEventData e) { ResetScale(); }
    private void OnDisable() { ResetScale(); }
    private void ResetScale()
    {
        if (!pressed) return;
        pressed = false;
        transform.localScale = baseScale;
    }
}

// 首页漂浮牌拖动（松手后继续按原速度飘，不回原位）
public class FloatCardDrag : MonoBehaviour, IBeginDragHandler, IDragHandler,
    IEndDragHandler, IPointerDownHandler, IPointerUpHandler
{
    public bool Dragging { get; private set; }
    // 静止按住也算抓住（高亮微弹、暂停漂移），松开恢复
    public bool Pressed { get; private set; }

    public void OnPointerDown(PointerEventData eventData)
    {
        Pressed = true;
        transform.SetAsLastSibling();
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        Pressed = false;
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        Dragging = true;
        transform.SetAsLastSibling();
    }

    public void OnDrag(PointerEventData eventData)
    {
        var rt = GetComponent<RectTransform>();
        var canvas = GetComponentInParent<Canvas>();
        float scale = canvas != null && canvas.scaleFactor > 0f
            ? canvas.scaleFactor : 1f;
        rt.anchoredPosition += eventData.delta / scale;
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        Dragging = false;
    }
}

// ---------------------------------------------------------------- 缺口清单
// 已实现：首页（3 背景冷启动随机/标题/快速开始/完整对局/规则/设置/
//   9 张漂浮牌可拖）、牌桌 8 背景、发牌动画（2.82s 不可跳过）、
//   手牌点选/理牌分组/花色同花顺、提示轮换、出牌/不出/无牌可管、
//   AI 出牌（拟人思考节奏，简单快复杂慢）、30 秒倒计时+超时处理、托管、进贡/抗贡、
//   接风、结算（快速/完整/打 A/重新开赛）、设置（BGM/音效/震动/帧率/
//   按钮风格/操作组大小/牌桌背景，PlayerPrefs 持久化）、规则简版滚动页、
//   气泡、牌型特效大字、BGM 播放、横屏双向自由翻+安全区适配。
// 未移植（后续）：局域网联机（首页按钮占位提示）、人物语音 VoiceData
//   与音效（setSfx 只存开关）、启动动画、滑动选牌/长按选单张（理牌用
//   点按两段式近似）、按住空白透明看牌、首页漂浮牌金色粒子轨迹与
//   陀螺仪、状态栏（时间/电量）、更新检测/更新日志/开源许可页、
//   倒计时闹钟图标与脉冲、首出徽章滑入动画（简化为显示）。
