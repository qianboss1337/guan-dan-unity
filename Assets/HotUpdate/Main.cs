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
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public partial class Main : MonoBehaviour, IGuandanNetGame
{
    // ------------------------------------------------------------ 常量/配色
    private const float W = 956f;          // pt 宽（全屏基准）
    private const float H = 440f;          // pt 高
    private const string AppVersion = "V1.9.4";
    private const float DealTotal = 4.90f; // 发牌总长，不可跳过（试玩空间扇形节奏+级牌提示）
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
    // 分图集字体（2026-12-20 彻底解决图集重建）：同一动态
    // 字体全游戏共用一张 4096 图集，字形装不下就整张清空
    // 重建、全部 Text 连带重排（回首页 91ms/托管 72ms）。
    // 克隆 Font 实测共用同一图集纹理会互相污染，不能用；
    // 改用同源子集字体文件各占一张图集：浮层四页+联机
    // 入口/设置缓存页用 font_overlay，首页用 font_home，
    // 牌桌/房间/结算/昵称等动态文案用全量 font。子集只含
    // 源码文案字（228KB/份），文案含子集外字（昵称等）
    // 自动回退全量字体，绝不缺字。
    private Font fontOverlay;
    private Font fontHome;
    // 特效大字专用子集字体（font_fx，36 字）：52-80 号
    // 大字形单字 312-480px，八档全预热进 main 图集约
    // 28M px 超 4096 图集 16.7M，启动爆 86 条装不下
    // （18:46 日志）；大字独占一张图集、预热只暖实际
    // 文案字（约 9M px），main 只剩常规字号
    private Font fontFx;
    private const string FxCharset =
        "天王炸同花顺子钢板三连对四五六七八九十张弹"
        + "0123456789♠♥♣♦★";
    private readonly HashSet<string> glyphRequested =
        new HashSet<string>();
    private readonly Dictionary<string, Texture2D> texCache =
        new Dictionary<string, Texture2D>();
    private Sprite roundedSprite;
    private Sprite circleSprite;
    private Sprite softSprite;
    private readonly Dictionary<int, Sprite> roundedCache = new Dictionary<int, Sprite>();
    private readonly Dictionary<string, Sprite> gradCache =
        new Dictionary<string, Sprite>();
    private readonly Dictionary<string, Sprite> ringShapeCache =
        new Dictionary<string, Sprite>();
    private Sprite cutSprite; // 电竞斜切角白图（左上/右下切角）
    private readonly System.Random rng = new System.Random();

    private Transform homeLayer;
    private Transform tableLayer;
    private Transform tableBgLayer;
    private Transform tableStaticLayer; // 级牌框/播报/徽章/出牌区/底栏
    // 静态层分段（点牌/过牌掉帧深查）：原 RefreshStatic 整层
    // 销毁重建约 300 个对象且在根 Canvas 上连带全表重排，过牌/
    // 出牌每回合必走。拆成 14 段各带签名，只重建真变的段
    // （过牌只动播报/两家徽章/一家出牌区/己方徽章约 55 个）；
    // 无按钮段独立子画布（不进根画布重排与射线遍历），有按钮
    // 段（右上/花色/底栏钮）留根画布，射线层级与原来一致，
    // 不冒浮层遮罩被穿透的风险。段序即原绘制顺序，层叠不变。
    private Transform staticFrameLayer;     // 空白+级牌框
    private Transform staticBroadcastLayer; // 播报栏
    private Transform staticTopLayer;       // 右上四钮（根画布）
    private readonly Transform[] staticBadgeLayers =
        new Transform[4];                   // 四家徽章（己方在底栏段后）
    private readonly Transform[] staticPlayedLayers =
        new Transform[4];                   // 四家出牌区
    private Transform staticBottomLayer;    // 底栏背景
    private Transform staticSuitLayer;      // 花色钮（根画布）
    private Transform staticBottomBtnLayer; // 联机钮/托管/理牌（根画布）
    private readonly ulong[] staticSectionSigs = new ulong[14];
    private readonly bool[] staticSectionValid = new bool[14];
    private readonly int[] staticSectionChildCounts = new int[14];
    // 花色钮明暗原地更新登记（回合翻转不再重建整段）
    private class SuitPart
    {
        public Image Img;
        public Text Txt;
        public Color Col;      // suitAlpha=1 时的颜色
        public bool ScaleAlpha;
    }
    private readonly List<SuitPart> suitParts = new List<SuitPart>();
    private readonly List<Image> suitRingImgs = new List<Image>();
    // 花色钮原地换色登记：新一局同花顺可用性变化只改
    // 环/芯/光晕/字色与光晕显隐，不整段销毁重建（发牌
    // 首帧静段来源之一）。光晕常驻建好、按可用性显隐。
    private class SuitView
    {
        public SuitPart Glow;
        public SuitPart Ring;
        public SuitPart Core;
        public SuitPart Label;
    }
    private readonly SuitView[] suitViews = new SuitView[4];
    private string suitViewStyle;
    private float suitViewSafeM = -1f;
    private float suitViewSafeB = -1f;
    // 级牌框两行文字登记：级数变化只改字，不整段重建
    private Text frameTeamLabel;
    private Text frameRoundLabel;
    private string frameViewStyle;
    private float frameViewSafeM = -1f;
    private static readonly int[] BadgeSeatOrder = { 2, 1, 3 };
    // 过牌回合帧原地复用视图（播报/徽章/出牌区标记）：结构
    // 对不上（风格/名字/头像/低牌/名次等变化）自动回退原
    // 段重建。播报原每回合销毁重建约 60 个对象（喇叭图标
    // 46 件），徽章两家约 19 个，出牌区标记 3 个。
    private class BroadcastPart
    {
        public RectTransform Rt;
        public int Kind;
    }
    private class BroadcastView
    {
        public GameObject Root;
        public string Style;
        public readonly List<BroadcastPart> Parts =
            new List<BroadcastPart>();
        public Transform IconHolder;
        public readonly List<Text> Lines = new List<Text>();
    }
    private BroadcastView broadcastView;
    private class BadgeView
    {
        public Image Outer;
        public Image Border;
        public Image Inner;
        public Image AvatarRing;
        public RectTransform AvatarMaskRt;
        public RectTransform AvatarInnerRt;
        public RawImage AvatarRaw;
        public Text NameLabel;
        public Text CountLabel;
        public Image LowHalo;
        public Image LowRing;
        public Image LowDisc;
        public Text LowLabel;
        public Image RankOuter;
        public Image RankInner;
        public Text RankLabel;
        public string Name;
        public string AvatarKey;
        public bool Compact;
        public Vector2 Center;
        public int FinishedIdx;
        public bool Low;
        public string TrusteeFlag;
        public bool Dealing;
    }
    private readonly BadgeView[] badgeViews = new BadgeView[4];
    private class PlayedMarkerView
    {
        public GameObject Root;
        public Image Border;
        public Image Core;
        public Text Label;
    }
    private readonly PlayedMarkerView[] playedMarkers =
        new PlayedMarkerView[4];
    private Transform playedMarkerPool;
    // 出牌区牌面池：每座位复用牌面视图换贴图/边框/角标，
    // 每回合不再销毁新建约 30 个对象（静段 2-9ms 主源）。
    private readonly float[] dropAges = { -1f, -1f, -1f, -1f };
    private readonly float[] dropSteps = new float[4];
    private class PlayedCardView
    {
        public CanvasGroup DropAlpha;
        public Vector2 Rest;
        public float Tilt;
        public GameObject Root;
        public Image Border;
        public Image Shadow;
        public RectTransform FaceRt;
        public Image FaceImg;
        public RawImage Raw;
        public GameObject BadgeHolder;
        public string BadgeKey;
    }
    private readonly List<PlayedCardView>[] playedCardPools =
    {
        new List<PlayedCardView>(), new List<PlayedCardView>(),
        new List<PlayedCardView>(), new List<PlayedCardView>(),
    };
    private class PlayedComboView
    {
        public Image Panel;
        public Text Label;
    }
    private readonly PlayedComboView[] playedComboViews =
        new PlayedComboView[4];
    private Transform badgeAnimLayer; // 思考金点/低牌光晕（独立子画布）
    private Transform handLayer;
    private Transform handTextLayer; // 手牌大字（peek 不淡，独立层）
    private Transform actionLayer;
    private Transform clockLayer;
    private CanvasGroup actionGroup; // peek 隐藏走 alpha，不 SetActive 重建
    private CanvasGroup clockGroup;
    private Transform bubbleLayer;
    private Transform dealLayer;
    private Transform fxLayer;
    private Transform panelLayer; // 表情/观战面板：盖手牌，不盖 overlay 弹窗
    private Transform overlayLayer;
    private Transform overlayCacheLayer; // 设置/规则缓存层（独立子画布）
    private Transform toastLayer;
    private float badgeAnimAccum; // 徽章呼吸 30Hz 节流累积
    private bool badgeTickFrame;
    private int lastClockSec = -999;
    private bool lastClockUrgent;
    private float lastClockFill = -1f;

    private CanvasScaler canvasScaler; // 动态 match 防裁切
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
    // 设置页静态文案表：每次构建不再分配数组
    private static readonly string[] VolTitles =
        { "背景音乐音量", "音效音量", "人物语音音量" };
    private static readonly string[] VolIcons =
        { "music", "speaker", "speaker" };
    private static readonly string[] StyleIds =
        { "guofeng", "esport" };
    private static readonly string[] StyleNames =
        { "国风金玉", "现代电竞" };
    // 三项音量 0–100（默认 100 保持原听感，滑杆 5 一档）
    private float setVolBgm = 100f;
    private float setVolSfx = 100f;
    private float setVolVoice = 100f;

    // 首页漂浮牌（只初始化一次：回首页/重建保留位置角度，不重新洗牌）
    private readonly List<RectTransform> floatCards = new List<RectTransform>();
    private List<GameObject> preservedFloats; // BuildHome 保层摘下的漂浮牌
    // 首页静态子树常驻复用：背景容器（雪层之下）+ 标题/
    // 模式卡/联机/规则设置/版本容器（雪层之上、粒子/漂浮
    // 牌之下），签名（风格/安全区/背景图/网页版）不变时
    // BuildHome 只显隐+校层序，不再销毁重建约 130 个对象
    // （回首页处理 30.8ms 主源，点规则/设置排在其后）。
    // 容器不加子画布：首页 CanvasGroup 淡入要能传到静态件。
    private Transform homeBgLayer;
    private Transform homeStaticLayer;
    private string homeStaticSig;
    // 首页钮按压隔离：视觉进独立子画布，按下缩放只重排本钮
    // 十余图形，不再标脏根画布整页静态件（约 130 图形，
    // 回首页点钮卡住主因之一）。子画布不吃 homeLayer 的
    // CanvasGroup 入场淡入，故登记每钮视觉组、入场 0.45s
    // 内由 UpdateExtras 同步 alpha，终态与原来逐项一致。
    private readonly List<CanvasGroup> homeEnterGroups =
        new List<CanvasGroup>();
    // Btn/NavyBtn 最近一次的视觉层（隔离时为子画布层，
    // 否则为钮根）：首页钮的图标/文字须挂视觉层才随按压
    // 一起缩放，调用方紧跟 Btn 取用
    private Transform lastBtnVisual;
    private int tableBgBuiltIdx = -1; // 牌桌背景已建图号，同图不重建
    private readonly List<Vector2> floatVel = new List<Vector2>();
    private bool floatInit;
    private readonly List<Vector2> floatSavedPos = new List<Vector2>();
    private readonly List<float> floatSavedRot = new List<float>();

    // Toast / FPS
    private GameObject toastRoot;
    private Text toastText;
    private CanvasGroup toastGroup;
    // Toast 骨架常驻复用（启动预建步 43 建齐双风格全件）：
    // ShowToast 只原地改矩形/贴图/颜色/显隐，不再每次
    // Clear+新建 6-7 件（首次 Toast 落在回首页/开局帧）
    private Image toastGlow;
    private Image toastShadow;
    private Image toastEdge;
    private Image toastCore;
    private Image toastRing;
    private Image toastDotGlow;
    private Image toastDot;
    private float toastUntil = -1f;
    private float toastShownAt = -10f;
    private bool toastSettled;
    private float toastCx;
    private float toastCy;
    private float toastW;
    private float toastH = 40f;
    private Text fpsText;
    private int fpsFrames;
    private float fpsTimer;

    // ------------------------------------------------------------
    // 帧时埋点（测试包专用）：本次运行 >12.5ms 尖峰帧全量
    // 保留（List 追加，不再环形覆盖旧尖峰），导出/发送/复制
    // 都是从启动到当刻的完整日志。每帧开销 = 一次时间戳 +
    // 一次 GC 读数，尖峰时才写结构，导出时才拼字符串。
    // V1.9 正式版保留运行日志与设置页复制/导出/发送选项，
    // 只隐藏顶部尖峰指示器。分段是脚本耗时，日志
    // 「余」= 帧时 - 脚本段，含 Canvas 重建/渲染/GC/调度。
    // 超长兜底（防挂机数小时/锁 60 帧时尖峰 60 条/秒把内存
    // 与导出文本撑爆）：尖峰软上限 6 万条（结构约 80B/条，
    // 约 4.8MB；正常一局几百条，软上限够连续打数小时），
    // 超过后只收 >=25ms 大尖峰到硬上限 10 万条（约 8MB），
    // 被丢的小尖峰计数写进日志头，不静默丢。事件同理见
    // RunLog 处。帧时中位统计的 600 帧窗口是统计口径，
    // 不是日志保留，照旧滚动。
    private const bool FrameLogEnabled = true; // 正式版保留日志
    private const bool SpikeIndicatorEnabled = false; // 只隐藏顶部指示器
    private const int G_NONE = 0, G_TAP = 1, G_SLIDE = 2, G_BLANK = 3,
        G_PASS = 4, G_PLAY = 5, G_HINT = 6, G_SUIT = 7, G_TRUSTEE = 8,
        G_SORT = 9, G_TOP = 10, G_DEAL = 11, G_AI = 12, G_SNAP = 13,
        G_BTN = 14;
    private static readonly string[] GestureNames =
    {
        "无手势", "点牌", "滑牌", "点空白", "过牌", "出牌", "提示",
        "花色", "托管", "理牌", "右上钮", "发牌", "AI出牌", "快照",
        "按钮",
    };
    private struct Spike
    {
        public float T, Ms, Static, Hand, Action, Table, Input, Ai, Snap;
        // 帧阶段（上一帧）：帧后=LateUpdate结束->preWillRender，
        // 重排=preWillRender->willRender（C#布局/图形重建），
        // 渲染余=willRender->本帧Update（原生合批/绘制/呈现/
        // vsync等待/调度，引擎不给细分，见日志头注）。-1=无样本
        public float Post, Canvas, Render;
        public int Gesture, Seat, Sel, HandCount;
        public string Phase;
        public long GcDelta;
    }
    private readonly List<Spike> spikes = new List<Spike>(1024);
    private const int SpikeSoftCap = 60000;
    private const int SpikeHardCap = 100000;
    private const float SpikeBigMs = 25f; // 软上限后只收大尖峰
    private int spikeDropped;
    private int spikeCount { get { return spikes.Count; } }
    private float flLastRealtime = -1f;
    // 全帧帧时环形缓冲（验 120 是否真生效：中位数/<=10ms 占比）
    private readonly float[] frameMsRing = new float[600];
    private int frameMsHead;
    private int frameMsCount;
    private int flGesture;
    private float flGestureAt = -10f;
    private float segStatic, segHand, segAction, segTable, segInput,
        segAi, segSnap;
    private long flGcLast;
    private Text spikeText;
    private float flTextTimer;
    private static readonly double FlTickMs =
        1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private long SegBegin()
    {
        return FrameLogEnabled
            ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
    }

    private void SegEnd(ref float acc, long start)
    {
        if (FrameLogEnabled && start != 0)
            acc += (float)((System.Diagnostics.Stopwatch
                .GetTimestamp() - start) * FlTickMs);
    }

    // ------------------------------------------------------------
    // 日志盲区补齐（同 FrameLogEnabled 开关，正式版改 false
    // 全关）：点按时间链、首页基线分项、画布重排/渲染分段、
    // 浮层分帧构建、浮层视觉状态。只记数值与状态，不记密码/
    // 卡密/房间密码/订阅/昵称。每帧新增开销：画布两回调各
    // 一次时间戳，首页三项各两次时间戳，余皆事件时才跑。
    private static long NowTick()
    {
        return System.Diagnostics.Stopwatch.GetTimestamp();
    }

    private static float TickMs(long from, long to)
    {
        return from == 0 || to == 0 ? -1f
            : (float)((to - from) * FlTickMs);
    }

    private static string F1(float v)
    {
        return v < 0f ? "-" : v.ToString("0.0");
    }

    private static string F2(float v)
    {
        return v < 0f ? "-" : v.ToString("0.00");
    }

    // 帧阶段打点：LateUpdate 结束 / preWillRenderCanvases /
    // willRenderCanvases。willRender 回调里 CanvasUpdateRegistry
    // 做布局+图形重建；本回调订阅后前几帧重订阅到队尾，
    // 保证打点在重建之后。原生合批/绘制/呈现/vsync 等待在
    // willRender 之后到下一帧 Update 之间，引擎不给细分，
    // 合记「渲染余」（日志头注明，不冒充纯 GPU 时间）。
    private long flLateTick, flPreWillTick, flWillTick;
    private int flLateFrame = -1, flPreWillFrame = -1,
        flWillFrame = -1, flWillResub;
    private float canvasSumPost, canvasSumRebuild, canvasSumRender;
    private float canvasMaxPost, canvasMaxRebuild, canvasMaxRender;
    private int canvasSamples;

    private void OnPreWillRenderCanvases()
    {
        if (!FrameLogEnabled) return;
        flPreWillTick = NowTick();
        flPreWillFrame = Time.frameCount;
    }

    private void OnWillRenderCanvases()
    {
        if (!FrameLogEnabled) return;
        if (flWillResub < 3)
        {
            flWillResub++;
            Canvas.willRenderCanvases -= OnWillRenderCanvases;
            Canvas.willRenderCanvases += OnWillRenderCanvases;
        }
        flWillTick = NowTick();
        flWillFrame = Time.frameCount;
        FlushPendingVisible(flWillTick);
    }

    private string CanvasSummaryText()
    {
        if (canvasSamples == 0) return "画布样本不足";
        return "画布样本=" + canvasSamples
            + " 帧后均=" + F1(canvasSumPost / canvasSamples)
            + "ms 最大=" + F1(canvasMaxPost)
            + " 重排均=" + F1(canvasSumRebuild / canvasSamples)
            + "ms 最大=" + F1(canvasMaxRebuild)
            + " 渲染余均=" + F1(canvasSumRender / canvasSamples)
            + "ms 最大=" + F1(canvasMaxRender) + "ms";
    }

    // 点按时间链：按下/抬起由 InputUpdate 轮询记录（与按钮
    // 事件系统同帧先后不定，日志头注明；时间戳本身可对齐），
    // 处理完成含 OnPress/OnRelease 与按钮回调两处。
    private int tapSeq;
    private long tapDownTick, tapUpTick, tapClickDoneTick;
    private int tapDownFrame = -1, tapUpFrame = -1;
    private float tapDownT = -1f, tapUpT = -1f;

    // 点按坐标+射线命中对象名：回首页点规则/设置无响应时，
    // 一眼看出点位与最上层拦截者（漂浮牌曾盖按钮吃点按）。
    // 只在日志开时多跑一次 RaycastAll，正式版零开销。
    private string TapHitText(Vector2 pos, Vector2 screen)
    {
        return TapHitText(pos, screen,
            pressFinger == -999 ? -1 : pressFinger);
    }

    private string TapHitText(Vector2 pos, Vector2 screen,
        int pointerId)
    {
        string text = " 坐标pt=(" + pos.x.ToString("0")
            + "," + pos.y.ToString("0") + ") 屏幕=("
            + screen.x.ToString("0") + ","
            + screen.y.ToString("0") + ") 命中=[";
        if (EventSystem.current == null)
            return text + "无EventSystem]";
        if (hitData == null)
            hitData = new PointerEventData(EventSystem.current);
        hitData.position = screen;
        hitData.pointerId = pointerId;
        hitResults.Clear();
        EventSystem.current.RaycastAll(hitData, hitResults);
        int shown = 0;
        foreach (var r in hitResults)
        {
            if (shown >= 6) break;
            if (shown > 0) text += ">";
            var go = r.gameObject;
            text += go.name;
            if (go.transform.parent != null)
                text += "(" + go.transform.parent.name + ")";
            shown++;
        }
        if (shown == 0) text += "无";
        else if (hitResults.Count > shown)
            text += ">+" + (hitResults.Count - shown);
        return text + "]";
    }

    private void LogTapDown(Vector2 pos, Vector2 screen)
    {
        if (!FrameLogEnabled) return;
        tapSeq++;
        tapDownTick = NowTick();
        tapDownFrame = Time.frameCount;
        tapDownT = Time.realtimeSinceStartup;
        RunLog(LOG_TAP, "#" + tapSeq + " 按下 t="
            + tapDownT.ToString("0.000") + " frame=" + tapDownFrame
            + " state=" + state + " overlay="
            + (overlay == "" ? "无" : overlay) + " phase=" + phase
            + TapHitText(pos, screen));
    }

    private void LogTapUp(Vector2 pos, Vector2 screen)
    {
        if (!FrameLogEnabled) return;
        tapUpTick = NowTick();
        tapUpFrame = Time.frameCount;
        tapUpT = Time.realtimeSinceStartup;
        RunLog(LOG_TAP, "#" + tapSeq + " 抬起 t="
            + tapUpT.ToString("0.000") + " frame=" + tapUpFrame
            + " 按住=" + F1(TickMs(tapDownTick, tapUpTick)) + "ms"
            + TapHitText(pos, screen));
    }

    private void LogTapHandled(string kind, long startTick)
    {
        if (!FrameLogEnabled || startTick == 0) return;
        long done = NowTick();
        RunLog(LOG_TAP, "#" + tapSeq + " 处理完成 " + kind
            + " t=" + Time.realtimeSinceStartup.ToString("0.000")
            + " frame=" + Time.frameCount
            + " 处理=" + F1(TickMs(startTick, done)) + "ms"
            + " 按下->完成=" + F1(TickMs(tapDownTick, done)) + "ms"
            + " 抬起->完成="
            + (tapUpTick > tapDownTick
                ? F1(TickMs(tapUpTick, done)) + "ms" : "-"));
    }


    // 触控全参数（Hayden 要求全部参数）：每指独立跟踪
    // 按下/移动/抬起/取消，坐标(pt+屏幕)、时长、位移、
    // 路径长、最大位移、移动次数、命中对象、第二指拦截、
    // 按压分类、漂浮拖动与转发按钮。移动逐帧全记会以
    // 120 条/秒刷爆完整保留日志，故移动按 >=2pt 或
    // >=33ms 采样记一条（采样间路径长/最大位移仍逐帧
    // 累计不丢），抬起汇总全量数值。正式版开关全关。
    private class TouchTrack
    {
        public int Seq, FingerId, MoveCount, LoggedMoves;
        public long DownTick, LastLogTick;
        public float DownT;
        public Vector2 DownPt, DownScreen, LastPt, LastScreen,
            LastLogPt;
        public float PathLen, MaxDist;
        public string DownHit = "";
    }
    private readonly System.Collections.Generic.Dictionary<int,
        TouchTrack> touchTracks =
        new System.Collections.Generic.Dictionary<int,
            TouchTrack>();
    private int touchSeq;
    private TouchTrack mouseTrack;

    private static string PtText(Vector2 v)
    {
        return "(" + v.x.ToString("0.0") + ","
            + v.y.ToString("0.0") + ")";
    }

    private string FloatDragStateText()
    {
        int pressed = 0, dragging = 0;
        string names = "";
        if (floatCards != null)
            for (int i = 0; i < floatCards.Count; i++)
            {
                var rt = floatCards[i];
                if (rt == null) continue;
                var d = rt.GetComponent<FloatCardDrag>();
                if (d == null) continue;
                if (d.Pressed) pressed++;
                if (d.Dragging)
                {
                    dragging++;
                    if (names != "") names += ",";
                    names += rt.name;
                }
            }
        return " 漂浮按住=" + pressed + " 漂浮拖动=" + dragging
            + (names != "" ? "[" + names + "]" : "");
    }

    private void TouchLogBegin(int fingerId, Vector2 screen,
        string source)
    {
        if (!FrameLogEnabled) return;
        Vector2 pt = ScreenToPt(screen);
        var tr = new TouchTrack
        {
            Seq = ++touchSeq, FingerId = fingerId,
            DownTick = NowTick(),
            DownT = Time.realtimeSinceStartup,
            DownPt = pt, DownScreen = screen,
            LastPt = pt, LastScreen = screen, LastLogPt = pt,
        };
        tr.LastLogTick = tr.DownTick;
        tr.DownHit = TapHitText(pt, screen, fingerId);
        if (fingerId == -2) mouseTrack = tr;
        else touchTracks[fingerId] = tr;
        RunLog(LOG_TOUCH, "#" + tr.Seq + " 按下 指=" + fingerId
            + " 源=" + source + " t=" + tr.DownT.ToString("0.000")
            + " frame=" + Time.frameCount
            + " 坐标pt=" + PtText(pt) + " 屏幕=" + PtText(screen)
            + " 同屏指=" + Input.touchCount
            + " 拦截=" + (IsBlockedPointer(fingerId) ? "是" : "否")
            + " state=" + state + " overlay="
            + (overlay == "" ? "无" : overlay) + " phase=" + phase
            + FloatDragStateText() + tr.DownHit);
    }

    private void TouchLogMove(int fingerId, Vector2 screen,
        Vector2 deltaScreen, string touchPhase)
    {
        if (!FrameLogEnabled) return;
        TouchTrack tr;
        if (fingerId == -2) tr = mouseTrack;
        else if (!touchTracks.TryGetValue(fingerId, out tr))
        { TouchLogBegin(fingerId, screen, "移动补记"); return; }
        if (tr == null) return;
        Vector2 pt = ScreenToPt(screen);
        float step = Vector2.Distance(pt, tr.LastPt);
        tr.PathLen += step;
        tr.MoveCount++;
        float dist = Vector2.Distance(pt, tr.DownPt);
        if (dist > tr.MaxDist) tr.MaxDist = dist;
        tr.LastPt = pt; tr.LastScreen = screen;
        long now = NowTick();
        if (Vector2.Distance(pt, tr.LastLogPt) < 2f
            && TickMs(tr.LastLogTick, now) < 33f)
            return;
        tr.LastLogPt = pt; tr.LastLogTick = now;
        tr.LoggedMoves++;
        RunLog(LOG_TOUCH, "#" + tr.Seq + " 移动 指=" + fingerId
            + " 阶段=" + touchPhase + " t="
            + Time.realtimeSinceStartup.ToString("0.000")
            + " frame=" + Time.frameCount
            + " 坐标pt=" + PtText(pt) + " 屏幕=" + PtText(screen)
            + " 增量屏幕=" + PtText(deltaScreen)
            + " 位移=" + dist.ToString("0.0") + "pt 路径="
            + tr.PathLen.ToString("0.0") + "pt 最大位移="
            + tr.MaxDist.ToString("0.0") + "pt 移动帧="
            + tr.MoveCount + " 已记=" + tr.LoggedMoves
            + " 按压分类=" + (pressKind == "" ? "无" : pressKind)
            + FloatDragStateText());
    }

    private void TouchLogEnd(int fingerId, Vector2 screen,
        string touchPhase)
    {
        if (!FrameLogEnabled) return;
        TouchTrack tr;
        if (fingerId == -2) { tr = mouseTrack; mouseTrack = null; }
        else if (!touchTracks.TryGetValue(fingerId, out tr))
        {
            RunLog(LOG_TOUCH, "抬起 指=" + fingerId + " 阶段="
                + touchPhase + " 无按下记录 屏幕=" + PtText(screen)
                + TapHitText(ScreenToPt(screen), screen, fingerId));
            return;
        }
        else touchTracks.Remove(fingerId);
        if (tr == null) return;
        Vector2 pt = ScreenToPt(screen);
        tr.PathLen += Vector2.Distance(pt, tr.LastPt);
        float dist = Vector2.Distance(pt, tr.DownPt);
        if (dist > tr.MaxDist) tr.MaxDist = dist;
        long now = NowTick();
        RunLog(LOG_TOUCH, "#" + tr.Seq + " "
            + (touchPhase == "Canceled" ? "取消" : "抬起")
            + " 指=" + fingerId + " 阶段=" + touchPhase + " t="
            + Time.realtimeSinceStartup.ToString("0.000")
            + " frame=" + Time.frameCount
            + " 时长=" + F1(TickMs(tr.DownTick, now)) + "ms"
            + " 起pt=" + PtText(tr.DownPt) + " 止pt=" + PtText(pt)
            + " 起屏幕=" + PtText(tr.DownScreen)
            + " 止屏幕=" + PtText(screen)
            + " 位移=" + dist.ToString("0.0") + "pt 路径="
            + tr.PathLen.ToString("0.0") + "pt 最大位移="
            + tr.MaxDist.ToString("0.0") + "pt 移动帧="
            + tr.MoveCount + " 已记移动=" + tr.LoggedMoves
            + " 按压分类=" + (pressKind == "" ? "无" : pressKind)
            + " 拦截=" + (IsBlockedPointer(fingerId) ? "是" : "否")
            + FloatDragStateText()
            + TapHitText(pt, screen, fingerId));
    }

    // 每帧轮询全部手指（不只 pressFinger 那根）：第二指
    // 按下/移动/抬起与拦截状态一并记。鼠标无触摸时记
    // 指=-2（编辑器/网页调试）。
    private void TouchLogPoll()
    {
        if (!FrameLogEnabled) return;
        for (int i = 0; i < Input.touchCount; i++)
        {
            var t = Input.GetTouch(i);
            if (t.phase == TouchPhase.Began)
                TouchLogBegin(t.fingerId, t.position, "触摸");
            else if (t.phase == TouchPhase.Moved
                || t.phase == TouchPhase.Stationary)
                TouchLogMove(t.fingerId, t.position, t.deltaPosition,
                    t.phase.ToString());
            else TouchLogEnd(t.fingerId, t.position,
                t.phase.ToString());
        }
        if (Input.touchCount == 0)
        {
            if (Input.GetMouseButtonDown(0))
                TouchLogBegin(-2, Input.mousePosition, "鼠标");
            else if (Input.GetMouseButton(0) && mouseTrack != null)
                TouchLogMove(-2, Input.mousePosition, Vector2.zero,
                    "MouseMove");
            else if (Input.GetMouseButtonUp(0))
                TouchLogEnd(-2, Input.mousePosition, "MouseUp");
        }
    }

    // 漂浮牌触控事件（FloatCardDrag 回调）：按下记落点
    // 按钮，抬起记是否转发、位移与拖动状态，拖动起止
    // 记牌名与位置。转发成功单独一条，一眼对齐按钮日志。
    public void LogFloatCardTouch(string evt, Transform card,
        Vector2 screen, Button btn, bool dragging, bool pressed,
        float distPx)
    {
        if (!FrameLogEnabled) return;
        var rt = card as RectTransform;
        RunLog(LOG_TOUCH, "漂浮 " + evt + " 牌="
            + (card != null ? card.name : "无")
            + " t=" + Time.realtimeSinceStartup.ToString("0.000")
            + " frame=" + Time.frameCount
            + " 屏幕=" + PtText(screen)
            + " 坐标pt=" + PtText(ScreenToPt(screen))
            + (rt != null ? " 牌位=" + PtText(rt.anchoredPosition)
                : "")
            + " 落点按钮=" + (btn != null ? btn.name : "无")
            + " 拖动=" + (dragging ? "是" : "否")
            + " 按住=" + (pressed ? "是" : "否")
            + (distPx >= 0f
                ? " 位移px=" + distPx.ToString("0.0") : "")
            + FloatDragStateText());
    }

    // 首页基线分项：0雪 1漂浮(含拖动轮询/粒子生成) 2粒子更新。
    // 只累计不逐帧记，5 秒窗口汇总一条（PollRunLog 触发）。
    private readonly float[] homeSegSum = new float[3];
    private readonly float[] homeSegMax = new float[3];
    private readonly int[] homeSegCalls = new int[3];
    private int homeSegFrames;
    private float homeSegWindowAt = -1f;

    private void HomeSegEnd(int idx, long start)
    {
        if (!FrameLogEnabled || start == 0 || state != "home")
            return;
        float ms = TickMs(start, NowTick());
        homeSegSum[idx] += ms;
        if (ms > homeSegMax[idx]) homeSegMax[idx] = ms;
        homeSegCalls[idx]++;
        if (homeSegWindowAt < 0f)
            homeSegWindowAt = Time.realtimeSinceStartup;
    }

    private void FlushHomeBaseline(float now)
    {
        if (homeSegFrames < 30 || homeSegWindowAt < 0f
            || now - homeSegWindowAt < 5f)
            return;
        string[] names = { "雪", "漂浮", "粒子" };
        string msg = "窗口=" + F1(now - homeSegWindowAt)
            + "s 帧=" + homeSegFrames;
        for (int i = 0; i < 3; i++)
            msg += " " + names[i] + "均/帧="
                + (homeSegSum[i] / homeSegFrames).ToString("0.000")
                + "ms 最大单次=" + F1(homeSegMax[i])
                + "ms 调用=" + homeSegCalls[i];
        msg += " 雪花数=" + snowflakes.Count
            + " 漂浮牌数=" + floatCards.Count
            + " 粒子数=" + goldParticles.Count;
        RunLog(LOG_HOME, msg);
        for (int i = 0; i < 3; i++)
        {
            homeSegSum[i] = 0f;
            homeSegMax[i] = 0f;
            homeSegCalls[i] = 0;
        }
        homeSegFrames = 0;
        homeSegWindowAt = now;
    }

    // 浮层分帧构建每块耗时（设置/规则/日志/许可共用格式）
    private void LogOverlayChunk(string name, int idx, float ms,
        float totalMs, bool done, string mode)
    {
        if (!FrameLogEnabled) return;
        RunLog(LOG_OVERLAY_BUILD, name + " 块#" + idx + " " + mode
            + " 耗时=" + F1(ms) + "ms 累计=" + F1(totalMs)
            + "ms frame=" + Time.frameCount
            + " 状态=" + (done ? "完成" : "继续"));
    }

    // 浮层开/关过渡逐帧日志（2026-12-21 残影定位补）：
    // dt/t/根 alpha/chunk alpha min-max/遮罩/缩放逐帧
    // 记录，查 chunk 与根 alpha 是否同步、尾段低 alpha
    // 停留多久。只在 FrameLogEnabled 时记，过渡期
    // 每页约 15-30 行。注意：不许在此直接引用
    // ProfilerRecorder/FrameTimingManager 等未保留的
    // 引擎类型，v13 红屏即因此（AOT 元数据已裁剪）。
    private void LogOverlayAnimFrame(string name, float dt,
        float t, bool closing, CanvasGroup rootGroup,
        List<CanvasGroup> chunks, Image dim, GameObject root)
    {
        if (!FrameLogEnabled) return;
        float minA = 1f, maxA = 0f;
        int n = 0;
        if (chunks != null)
            foreach (var g in chunks)
            {
                if (g == null) continue;
                n++;
                if (g.alpha < minA) minA = g.alpha;
                if (g.alpha > maxA) maxA = g.alpha;
            }
        RunLog(LOG_OVERLAY_BUILD, name
            + (closing ? " 关闭帧" : " 打开帧")
            + " t=" + F2(t)
            + " dt=" + F1(dt * 1000f) + "ms"
            + " frame=" + Time.frameCount
            + " 根alpha=" + (rootGroup != null
                ? F2(rootGroup.alpha) : "-")
            + " chunkAlpha=" + (n > 0
                ? F2(minA) + "-" + F2(maxA) : "-")
            + " 块=" + n
            + " 遮罩=" + (dim != null
                ? F2(dim.color.a) : "-")
            + " 缩放=" + (root != null
                ? F2(root.transform.localScale.x) : "-"));
    }

    // 浮层开/关起止日志：精确 t+frame+时刻，与逐帧
    // 日志对齐算实际过渡时长/呈现帧数
    private void LogOverlayAnimEdge(string name, string edge,
        float t, int chunks)
    {
        if (!FrameLogEnabled) return;
        RunLog(LOG_OVERLAY_BUILD, name + " " + edge
            + " t=" + F2(t)
            + " frame=" + Time.frameCount
            + " 时刻=" + Time.realtimeSinceStartup
                .ToString("0.000")
            + " 块=" + chunks);
    }

    // 浮层首帧可见：打开时登记，willRenderCanvases（重建后、
    // 呈现前）打点，即该浮层第一次进画面那一帧。
    private string pendingVisibleName = "";
    private long pendingVisibleArmTick, pendingVisibleDownTick,
        pendingVisibleUpTick;
    private CanvasGroup pendingVisibleGroup;
    private Image pendingVisibleDim;
    private GameObject pendingVisibleRoot;

    private void ArmOverlayVisible(string name, GameObject root,
        CanvasGroup group, Image dim)
    {
        if (!FrameLogEnabled) return;
        pendingVisibleName = name;
        pendingVisibleRoot = root;
        pendingVisibleGroup = group;
        pendingVisibleDim = dim;
        pendingVisibleArmTick = NowTick();
        pendingVisibleDownTick = tapDownTick;
        pendingVisibleUpTick = tapUpTick;
    }

    private void FlushPendingVisible(long willTick)
    {
        if (pendingVisibleName == "") return;
        string name = pendingVisibleName;
        pendingVisibleName = "";
        bool shown = pendingVisibleRoot != null
            && pendingVisibleRoot.activeInHierarchy;
        RunLog(LOG_TAP, name + " 首帧可见 t="
            + Time.realtimeSinceStartup.ToString("0.000")
            + " frame=" + Time.frameCount
            + " 呈现=" + (shown ? "是" : "否(已关/未激活)")
            + " 打开->可见="
            + F1(TickMs(pendingVisibleArmTick, willTick)) + "ms"
            + " 按下->可见="
            + F1(TickMs(pendingVisibleDownTick, willTick)) + "ms"
            + " 抬起->可见="
            + (pendingVisibleUpTick > pendingVisibleDownTick
                ? F1(TickMs(pendingVisibleUpTick, willTick)) + "ms"
                : "-")
            + " 面板alpha="
            + (pendingVisibleGroup != null
                ? F2(pendingVisibleGroup.alpha) : "-")
            + " 遮罩alpha="
            + (pendingVisibleDim != null
                ? F2(pendingVisibleDim.color.a) : "-"));
        pendingVisibleRoot = null;
        pendingVisibleGroup = null;
        pendingVisibleDim = null;
    }

    // 浮层打开时视觉状态：抓透明度/风格/层级/构建状态回归。
    // 面板alpha=CanvasGroup 动画值，遮罩alpha实际=Image 当前值
    // （动画中），目标=动画终态常量，芯alpha=面板芯常量。
    private void LogOverlayVisual(string name, string buildState,
        GameObject root, CanvasGroup group, Image dim,
        GameObject container, float dimTarget, float coreAlpha,
        float openMs)
    {
        if (!FrameLogEnabled) return;
        string layer = "-", sibling = "-", sort = "-",
            canvasOn = "-";
        if (root != null && root.transform.parent != null)
        {
            layer = root.transform.parent.name;
            sibling = root.transform.GetSiblingIndex() + "/"
                + root.transform.parent.childCount;
        }
        string chunkInfo = "-";
        if (container != null)
        {
            var c = container.GetComponent<Canvas>();
            if (c != null)
            {
                sort = c.sortingOrder
                    + (c.overrideSorting ? "/override" : "/继承");
                canvasOn = c.enabled.ToString();
            }
            // chunk alpha/画布开关/容器根层序：面板看不见
            // 却挡点按时一锤定音（此前只记根 alpha，盲区）
            var groups =
                container.GetComponentsInChildren<CanvasGroup>(true);
            float minA = 1f;
            int canvasOff = 0;
            foreach (var g in groups)
            {
                if (g.alpha < minA) minA = g.alpha;
                var gc = g.GetComponent<Canvas>();
                if (gc != null && !gc.enabled) canvasOff++;
            }
            chunkInfo = "组" + groups.Length
                + " 最小alpha=" + F2(groups.Length > 0 ? minA : 0f)
                + " 画布关=" + canvasOff
                + " 容器层序=" + container.transform.GetSiblingIndex()
                + "/" + (container.transform.parent != null
                    ? container.transform.parent.childCount : 0)
                + " 根世界xy=" + (root != null
                    ? F1(root.transform.position.x) + ","
                        + F1(root.transform.position.y) : "-");
        }
        RunLog(LOG_VISUAL, name + " 打开 构建=" + buildState
            + " 打开处理=" + F1(openMs) + "ms 风格=" + btnStyle
            + " 面板alpha="
            + (group != null ? F2(group.alpha) : "-")
            + " 遮罩alpha实际="
            + (dim != null ? F2(dim.color.a) : "-")
            + " 遮罩alpha目标=" + F2(dimTarget)
            + " 面板芯alpha=" + F2(coreAlpha)
            + " 缩放="
            + (root != null
                ? F2(root.transform.localScale.x) : "-")
            + " 层级=" + layer + "#" + sibling
            + " 子画布排序=" + sort + " 子画布启用=" + canvasOn
            + " 激活="
            + (root != null
                ? root.activeInHierarchy.ToString() : "-")
            + " 子件数="
            + (root != null ? root.transform.childCount : 0)
            + " chunk[" + chunkInfo + "]");
    }

    // 视觉状态快照：发牌各阶段/回首页时记手牌、操作组、
    // 时钟、气泡、浮层、漂浮牌射线的实际可见性。原日志
    // 只记事件与浮层 alpha，手牌提前露出、漂浮牌拖不动
    // 这类画面问题抓不到（盲区），靠此快照一锤定音。
    private void LogVisualSnapshot(string reason)
    {
        if (!FrameLogEnabled) return;
        int handActive = 0;
        foreach (var v in handCardViews)
            if (v.Rt != null && v.Rt.gameObject.activeInHierarchy)
                handActive++;
        int floatRay = 0, floatActive = 0;
        foreach (var rt in floatCards)
        {
            if (rt == null) continue;
            if (rt.gameObject.activeInHierarchy) floatActive++;
            var img = rt.GetComponent<Image>();
            if (img != null && img.raycastTarget) floatRay++;
        }
        RunLog(LOG_VISUAL, "快照 " + reason
            + " state=" + state + " phase=" + phase
            + " overlay=" + (overlay == "" ? "无" : overlay)
            + " 手牌视图=" + handActive + "/" + handCardViews.Count
            + " 手牌层活跃子件="
            + (handLayer != null ? ActiveChildCount(handLayer) : -1)
            + " 预备=" + dealHandReady
            + " 已激活=" + dealHandShownCount
            + " 操作组alpha="
            + (actionGroup != null ? F2(actionGroup.alpha) : "-")
            + " 操作层活跃子件="
            + (actionLayer != null
                ? ActiveChildCount(actionLayer) : -1)
            + " 时钟alpha="
            + (clockGroup != null ? F2(clockGroup.alpha) : "-")
            + " 时钟激活="
            + (clockRoot != null
                ? clockRoot.activeInHierarchy.ToString() : "-")
            + " 气泡层活跃子件="
            + (bubbleLayer != null
                ? ActiveChildCount(bubbleLayer) : -1)
            + " 漂浮牌活跃=" + floatActive
            + " 射线开=" + floatRay + "/" + floatCards.Count
            + " dealT=" + F2(dealT));
    }

    private int flLoggedGesture = -1;
    private float flLoggedGestureAt = -10f;
    private void MarkGesture(int g)
    {
        if (!FrameLogEnabled) return;
        flGesture = g;
        flGestureAt = Time.realtimeSinceStartup;
        if (g != G_BTN && (g != flLoggedGesture
            || flGestureAt - flLoggedGestureAt > 0.3f))
        {
            flLoggedGesture = g;
            flLoggedGestureAt = flGestureAt;
            RunLog(LOG_GESTURE, GestureNames[g]
                + " sel=" + selectedIds.Count
                + " hand=" + Hand.Count);
        }
    }

    // AI/快照等系统事件不抢用户手势归属：200ms 内有用户
    // 手势时不覆盖
    private void MarkGestureSoft(int g)
    {
        if (!FrameLogEnabled) return;
        float now = Time.realtimeSinceStartup;
        if (now - flGestureAt > 0.2f)
        {
            flGesture = g;
            flGestureAt = now;
        }
    }

    // 每帧 Update 开头调用：帧时 = 上次 Update 开头到本次的
    // 间隔（含上帧渲染与本帧回调），分段累计同属该间隔
    private void FrameLogTick()
    {
        if (!FrameLogEnabled) return;
        float now = Time.realtimeSinceStartup;
        long tickNow = NowTick();
        long gc = GC.GetTotalMemory(false);
        if (state == "home") homeSegFrames++;
        // 上一帧阶段耗时：回调帧号对上才算，暂停/切后台的
        // 跨帧样本丢弃（-1）
        float postMs = -1f, rebuildMs = -1f, renderMs = -1f;
        int prevFrame = Time.frameCount - 1;
        if (flWillFrame == prevFrame && flPreWillFrame == prevFrame)
        {
            rebuildMs = TickMs(flPreWillTick, flWillTick);
            renderMs = TickMs(flWillTick, tickNow);
            if (flLateFrame == prevFrame)
                postMs = TickMs(flLateTick, flPreWillTick);
            if (rebuildMs >= 0f && rebuildMs < 1000f
                && renderMs >= 0f && renderMs < 1000f)
            {
                canvasSamples++;
                canvasSumRebuild += rebuildMs;
                canvasSumRender += renderMs;
                if (rebuildMs > canvasMaxRebuild)
                    canvasMaxRebuild = rebuildMs;
                if (renderMs > canvasMaxRender)
                    canvasMaxRender = renderMs;
                if (postMs >= 0f && postMs < 1000f)
                {
                    canvasSumPost += postMs;
                    if (postMs > canvasMaxPost)
                        canvasMaxPost = postMs;
                }
            }
        }
        if (flLastRealtime >= 0f)
        {
            float ms = (now - flLastRealtime) * 1000f;
            if (ms > 0f && ms < 1000f)
            {
                frameMsRing[frameMsHead] = ms;
                frameMsHead = (frameMsHead + 1) % frameMsRing.Length;
                if (frameMsCount < frameMsRing.Length) frameMsCount++;
            }
            if (ms > 12.5f && ms < 1000f)
            {
                int g = flGesture;
                if (now - flGestureAt > 0.2f + ms / 1000f)
                    g = phase == "dealing" ? G_DEAL
                        : segSnap > 0.5f ? G_SNAP : G_NONE;
                if (spikes.Count < SpikeSoftCap
                    || (ms >= SpikeBigMs
                        && spikes.Count < SpikeHardCap))
                    spikes.Add(new Spike
                    {
                        T = now, Ms = ms, Gesture = g,
                        Phase = phase,
                        Seat = currentSeat, Sel = selectedIds.Count,
                        HandCount = Hand.Count,
                        Static = segStatic, Hand = segHand,
                        Action = segAction, Table = segTable,
                        Input = segInput, Ai = segAi, Snap = segSnap,
                        Post = postMs, Canvas = rebuildMs,
                        Render = renderMs,
                        GcDelta = gc - flGcLast,
                    });
                else spikeDropped++;
                if (ms > 20f)
                    RunLog(LOG_GESTURE, "大尖峰 " + ms.ToString("0")
                        + "ms " + GestureNames[g]);
            }
        }
        flGcLast = gc;
        flLastRealtime = now;
        PollRunLog(now);
        segStatic = segHand = segAction = segTable = segInput =
            segAi = segSnap = 0f;
        flTextTimer += Time.unscaledDeltaTime;
        if (SpikeIndicatorEnabled && flTextTimer >= 0.5f
            && spikeText != null)
        {
            flTextTimer = 0f;
            int recent = 0;
            for (int i = 0; i < spikeCount; i++)
                if (now - spikes[i].T <= 5f) recent++;
            if (spikeCount > 0)
            {
                var last = spikes[spikeCount - 1];
                spikeText.text = "尖峰 " + last.Ms.ToString("0")
                    + "ms " + GestureNames[last.Gesture]
                    + " · 5秒" + recent + "次";
            }
            else spikeText.text = "尖峰 无";
        }
    }

    // 近 600 帧帧时中位数与 <=10ms 占比：120 真生效时中位
    // 数约 8.3ms、占比高；锁 60 或渲染吃满时中位数约 16.6ms
    private string FrameStatsText()
    {
        if (frameMsCount < 30) return "帧时样本不足";
        var arr = new float[frameMsCount];
        System.Array.Copy(frameMsRing, arr, frameMsCount);
        System.Array.Sort(arr);
        float med = arr[frameMsCount / 2];
        float p90 = arr[Mathf.Min(frameMsCount - 1,
            (int)(frameMsCount * 0.9f))];
        int fast = 0;
        for (int i = 0; i < frameMsCount; i++)
            if (arr[i] <= 10f) fast++;
        return "帧时中位=" + med.ToString("0.0") + "ms p90="
            + p90.ToString("0.0") + "ms <=10ms占"
            + (fast * 100 / frameMsCount) + "% vSync="
            + QualitySettings.vSyncCount;
    }

    private string BuildFrameLogText()
    {
        // 预估容量免反复扩容拷贝（尖峰行约 160 字/条）
        var sb = new System.Text.StringBuilder(
            256 + spikeCount * 160);
        sb.Append("帧时日志 ").Append(AppVersion)
            .Append(" 尖峰").Append(spikeCount)
            .Append("条(本次全量,未覆盖)")
            .Append(spikeDropped > 0
                ? " 超上限丢小尖峰" + spikeDropped + "条" : "")
            .Append(" 阈值12.5ms 分段=脚本ms 余=帧时-脚本段 "
                + "帧后=LateUpdate->preWillRender "
                + "重排=preWillRender->willRender(C#布局/图形重建) "
                + "渲染余=willRender->下帧Update(原生合批/绘制/"
                + "呈现/vsync等待/调度,引擎不给细分,-1=无样本)\n");
        for (int i = 0; i < spikeCount; i++)
        {
            var s = spikes[i];
            float script = s.Input + s.Ai + s.Snap
                + (s.Table > 0f ? s.Table
                    : s.Static + s.Hand + s.Action);
            float rest = Mathf.Max(0f, s.Ms - script);
            sb.AppendFormat(
                "t={0:0.0} ms={1:0.0} {2} phase={3} seat={4} "
                + "sel={5} hand={6} 静={7:0.0} 手={8:0.0} "
                + "操={9:0.0} 桌={10:0.0} 入={11:0.0} "
                + "AI={12:0.0} 快={13:0.0} 余={14:0.0} "
                + "帧后={16:0.0} 重排={17:0.0} 渲染余={18:0.0} "
                + "gc={15}KB\n",
                s.T, s.Ms, GestureNames[s.Gesture], s.Phase,
                s.Seat, s.Sel, s.HandCount, s.Static, s.Hand,
                s.Action, s.Table, s.Input, s.Ai, s.Snap, rest,
                s.GcDelta / 1024, s.Post, s.Canvas, s.Render);
        }
        return sb.ToString();
    }


    // ------------------------------------------------------------
    // 完整运行日志（测试包专用）：本次运行事件全量保留
    // （List 追加，不再 2000 条环形覆盖），关键事件全记、
    // 高频只记变化/尖峰/采样。绝不记密码、卡密、房间
    // 密码、订阅、昵称；房间号可记。FrameLogEnabled 关时
    // 全部短路（正式版隐藏设置页日志行）。
    // 超长兜底：事件软上限 10 万条（结构+消息串约
    // 200B/条，约 20MB；实测一局几千条，软上限够连续
    // 打十几小时），超过后只收异常/对局异常到硬上限
    // 15 万条（约 30MB），被丢的普通事件计数写进日志头，
    // 异常不丢。单条消息截 2000 字防异常文本爆量。
    public const int LOG_BOOT = 0, LOG_PAGE = 1, LOG_BTN = 2,
        LOG_GESTURE = 3, LOG_DEAL = 4, LOG_TURN = 5, LOG_AI = 6,
        LOG_VOICE = 7, LOG_EMOTE = 8, LOG_NET = 9, LOG_ROOM = 10,
        LOG_UPDATE = 11, LOG_BACKEND = 12, LOG_SETTING = 13,
        LOG_ERROR = 14, LOG_MEMORY = 15, LOG_DEVICE = 16,
        LOG_RESOURCE = 17, LOG_AUDIO = 18, LOG_SAVE = 19,
        LOG_ANOMALY = 20, LOG_LIFECYCLE = 21, LOG_LAYOUT = 22,
        LOG_SNAPSHOT = 23, LOG_TAP = 24, LOG_HOME = 25,
        LOG_CANVAS = 26, LOG_OVERLAY_BUILD = 27, LOG_VISUAL = 28,
        LOG_PARAM = 29, LOG_TOUCH = 30;
    private static readonly string[] LogCatNames =
    {
        "启动", "页面", "按钮", "手势", "发牌", "回合", "AI",
        "语音", "表情", "网络", "大厅房间", "更新下载", "后台请求",
        "设置", "异常", "内存", "设备", "资源", "音频", "存档",
        "对局异常", "生命周期", "布局", "快照", "点按", "首页基线",
        "画布", "浮层构建", "视觉", "参数", "触控",
    };
    private struct LogEv { public float T; public int Cat; public string Msg; }
    private static readonly List<LogEv> logEvents =
        new List<LogEv>(4096);
    private const int LogSoftCap = 100000;
    private const int LogHardCap = 150000;
    private const int LogMsgMaxChars = 2000;
    private static int logDropped;
    private static readonly object logLock = new object();
    private static bool logHooksInstalled;
    private static int logCount
    {
        get { lock (logLock) { return logEvents.Count; } }
    }

    public static void RunLog(int cat, string msg)
    {
        if (!FrameLogEnabled || msg == null) return;
        if (msg.Length > LogMsgMaxChars)
            msg = msg.Substring(0, LogMsgMaxChars)
                + "…[截断" + (msg.Length - LogMsgMaxChars) + "字]";
        lock (logLock)
        {
            bool critical = cat == LOG_ERROR
                || cat == LOG_ANOMALY;
            if (logEvents.Count < LogSoftCap
                || (critical && logEvents.Count < LogHardCap))
                logEvents.Add(new LogEv
                {
                    T = Time.realtimeSinceStartup,
                    Cat = cat, Msg = msg,
                });
            else logDropped++;
        }
    }

    private void LogButtonClick(string name, Action action)
    {
        MarkGesture(G_BTN);
        if (!FrameLogEnabled) { action(); return; }
        long t = NowTick();
        action();
        long done = NowTick();
        tapClickDoneTick = done;
        float ms = TickMs(t, done);
        // 末尾保留「 处理ms」格式（解析器按此取按钮耗时排行）；
        // 抬起可能尚未被 InputUpdate 轮询到（事件系统先行），
        // 那时抬起->开始记 -，按下->完成仍可对齐
        RunLog(LOG_BTN, (string.IsNullOrEmpty(name) ? "钮" : name)
            + " 点击开始t="
            + (Time.realtimeSinceStartup - ms / 1000f)
                .ToString("0.000")
            + " frame=" + Time.frameCount
            + " 按下t=" + (tapDownT >= 0f
                ? tapDownT.ToString("0.000") : "-")
            + " 抬起t=" + (tapUpT >= 0f && tapUpTick > tapDownTick
                ? tapUpT.ToString("0.000") : "-")
            + " 抬起->开始="
            + (tapUpTick > tapDownTick
                ? F1(TickMs(tapUpTick, t)) + "ms" : "-")
            + " 按下->完成=" + F1(TickMs(tapDownTick, done)) + "ms"
            + " 处理完成t="
            + Time.realtimeSinceStartup.ToString("0.000")
            + " " + ms.ToString("0.0") + "ms");
    }

    private void InstallLogHooks()
    {
        if (!FrameLogEnabled || logHooksInstalled) return;
        logHooksInstalled = true;
        Application.logMessageReceived += (cond, stack, type) =>
        {
            if (type == LogType.Error || type == LogType.Exception
                || type == LogType.Assert)
            {
                string first = stack ?? "";
                int nl = first.IndexOf('\n');
                if (nl > 0) first = first.Substring(0, nl);
                RunLog(LOG_ERROR, type + " " + cond + " | " + first);
            }
        };
        Application.lowMemory += () =>
            RunLog(LOG_MEMORY, "系统内存警告 GC="
                + (GC.GetTotalMemory(false) / 1048576) + "MB");
        Canvas.preWillRenderCanvases += OnPreWillRenderCanvases;
        Canvas.willRenderCanvases += OnWillRenderCanvases;
    }

    // 状态转换轮询（每帧字符串/整数比较，开销可忽略）：
    // 页面/浮层/阶段/座位/联机状态/房间/观战/发牌阶段
    private string pollState, pollOverlay, pollPhase, pollLanState,
        pollRoom;
    private int pollSeat = -99, pollSpectators = -1, dealStage = -1;
    private float periodicTimer, deviceTimer, latencyLogAt = -99f;
    private int snapCount;
    private float snapTotalMs, snapMaxMs;
    private BatteryStatus pollBattery = BatteryStatus.Unknown;
    private NetworkReachability pollReach =
        NetworkReachability.NotReachable;
    private int pollRefresh = -1;

    private void PollRunLog(float now)
    {
        FlushHomeBaseline(now);
        if (state != pollState || overlay != pollOverlay)
        {
            RunLog(LOG_PAGE, "state=" + state + " overlay="
                + (overlay == "" ? "无" : overlay));
            pollState = state; pollOverlay = overlay;
            LogVisualSnapshot("页面/浮层变化");
        }
        if (phase != pollPhase || currentSeat != pollSeat)
        {
            if (state == "table")
                RunLog(LOG_TURN, "phase=" + phase + " seat="
                    + currentSeat + " 剩张=" + counts[0] + "/"
                    + counts[1] + "/" + counts[2] + "/" + counts[3]
                    + " passes=" + passes + " 上家=" + lastPlaySeat
                    + (trustee ? " 托管" : "")
                    + (grouped ? " 理牌" : ""));
            pollPhase = phase; pollSeat = currentSeat;
        }
        if (phase == "dealing")
        {
            int stage = dealT < 1.14f ? 0 : dealT < 1.75f ? 1
                : dealT < 4.29f ? 2 : 3;
            if (stage != dealStage)
            {
                dealStage = stage;
                RunLog(LOG_DEAL, new[]
                    { "扇面展开", "波纹停留", "逐张剥落", "落定" }[stage]
                    + " t=" + dealT.ToString("0.00"));
                LogVisualSnapshot("发牌阶段" + stage);
            }
        }
        else dealStage = -1;
        if (lan != null)
        {
            string room = lan.OnlineMode ? lan.OnlineRoomCode
                : lan.LanRoomCode;
            if (lan.State != pollLanState || room != pollRoom
                || lan.SpectatorCount != pollSpectators)
            {
                RunLog(LOG_ROOM, "联机=" + lan.State
                    + (lan.OnlineMode ? " 在线" : " 局域网")
                    + " 房间=" + (room == "" ? "无" : room)
                    + " 座位=" + lan.MySeat
                    + " 观战=" + lan.SpectatorCount
                    + (lan.IsSpectator ? " 观战中" : ""));
                pollLanState = lan.State; pollRoom = room;
                pollSpectators = lan.SpectatorCount;
            }
            if (lan.LatencyMs > 200 && now - latencyLogAt > 10f)
            {
                latencyLogAt = now;
                RunLog(LOG_NET, "延迟异常 " + lan.LatencyMs + "ms");
            }
        }
        deviceTimer += Time.unscaledDeltaTime;
        if (deviceTimer >= 5f)
        {
            deviceTimer = 0f;
            if (SystemInfo.batteryStatus != pollBattery
                || Application.internetReachability != pollReach)
            {
                pollBattery = SystemInfo.batteryStatus;
                pollReach = Application.internetReachability;
                RunLog(LOG_DEVICE, "电量="
                    + Mathf.RoundToInt(SystemInfo.batteryLevel * 100)
                    + "% " + pollBattery + " 网络=" + pollReach);
            }
            int refresh = Mathf.RoundToInt((float)Screen
                .currentResolution.refreshRateRatio.value);
            if (refresh != pollRefresh)
            {
                pollRefresh = refresh;
                RunLog(LOG_DEVICE, "实际刷新率=" + refresh
                    + "Hz 目标=" + Application.targetFrameRate);
            }
        }
        periodicTimer += Time.unscaledDeltaTime;
        if (periodicTimer >= 30f)
        {
            periodicTimer = 0f;
            RunLog(LOG_MEMORY, "GC="
                + (GC.GetTotalMemory(false) / 1048576) + "MB 尖峰="
                + spikeCount + " 快照=" + snapCount + "条 均="
                + (snapCount > 0
                    ? (snapTotalMs / snapCount).ToString("0.0") : "0")
                + "ms 最大=" + snapMaxMs.ToString("0.0") + "ms"
                + (lan != null && lan.LatencyMs >= 0
                    ? " 延迟=" + lan.LatencyMs + "ms" : "")
                + " " + FrameStatsText());
            RunLog(LOG_CANVAS, CanvasSummaryText()
                + "（30秒窗口）");
            canvasSamples = 0;
            canvasSumPost = canvasSumRebuild = canvasSumRender = 0f;
            canvasMaxPost = canvasMaxRebuild = canvasMaxRender = 0f;
            snapCount = 0; snapTotalMs = 0f; snapMaxMs = 0f;
        }
    }

    // 全部游戏参数快照（复制日志时刻；启动时另记一条[参数]）。
    // 敏感项绝不入：密码/卡密/房间密码/订阅/昵称/邀请链接。
    private string BuildParamSnapshotText()
    {
        var sa = Screen.safeArea;
        string room = lan == null ? "-"
            : lan.OnlineMode ? lan.OnlineRoomCode : lan.LanRoomCode;
        return "参数快照(复制时刻) 版本=" + AppVersion
            + " 平台=" + Application.platform
            + " 设备=" + SystemInfo.deviceModel
            + " 系统=" + SystemInfo.operatingSystem
            + " 屏幕=" + Screen.width + "x" + Screen.height
            + " 安全区px=" + Mathf.RoundToInt(sa.x) + ","
            + Mathf.RoundToInt(sa.y) + ","
            + Mathf.RoundToInt(sa.width) + "x"
            + Mathf.RoundToInt(sa.height)
            + " safeM=" + F1(safeM) + "pt safeB=" + F1(safeB) + "pt"
            + " 刷新=" + Mathf.RoundToInt((float)Screen
                .currentResolution.refreshRateRatio.value)
            + "Hz 目标帧=" + Application.targetFrameRate
            + " vSync=" + QualitySettings.vSyncCount
            + " 电量=" + Mathf.RoundToInt(
                SystemInfo.batteryLevel * 100) + "% "
            + SystemInfo.batteryStatus
            + " 网络可达=" + Application.internetReachability
            + "\n设置 BGM=" + setBgm + " 音量BGM=" + F1(setVolBgm)
            + " SFX=" + setSfx + " 音量SFX=" + F1(setVolSfx)
            + " 音量语音=" + F1(setVolVoice)
            + " 震动=" + setVib + " FPS显示=" + setFps
            + " 风格=" + btnStyle + " 牌桌背景=" + setBg
            + " 首页背景序=" + homeBgIdx
            + " 按钮大小=" + F1(setScale) + "%"
            + "\n牌局 state=" + state + " mode=" + mode
            + " phase=" + phase + " overlay="
            + (overlay == "" ? "无" : overlay)
            + " 级牌=" + GuandanEngine.RankText(roundLevel)
            + "(" + roundLevel + ") 双方等级="
            + GuandanEngine.RankText(teamLevelIdx[0] + 2) + "/"
            + GuandanEngine.RankText(teamLevelIdx[1] + 2)
            + " 出牌时间=" + F1(EffectiveTurnSeconds) + "s"
            + " 倒计时剩余=" + F1(countdown) + "s"
            + " 托管=" + trustee + " 理牌=" + grouped
            + " 当前座位=" + currentSeat
            + " 我的座位=" + (lan != null ? lan.MySeat : -1)
            + " 观战视角=" + IsSpectatorView
            + " 剩张=" + counts[0] + "/" + counts[1] + "/"
            + counts[2] + "/" + counts[3]
            + " 手牌=" + Hand.Count + " 选中=" + selectedIds.Count
            + " 上家=" + lastPlaySeat + " passes=" + passes
            + " 炸弹=" + bombCount
            + " 已出完=" + finished.Count
            + " 首出座位=" + firstMarkSeat
            + "\n房间规则 " + RoomCfg.Summary()
            + " (ruleMode=" + RoomCfg.RuleMode
            + " passTarget=" + RoomCfg.PassTarget
            + " rounds=" + RoomCfg.Rounds
            + " minutes=" + RoomCfg.Minutes
            + " spectate=" + RoomCfg.Spectate
            + " arrange=" + RoomCfg.Arrange
            + " turnSeconds=" + RoomCfg.TurnSeconds
            + " dealType=" + RoomCfg.DealType
            + " tribute=" + RoomCfg.Tribute
            + " allowAi=" + RoomCfg.AllowAi + ")"
            + "\n网络 netRole=" + netRole
            + " 联机状态=" + (lan != null ? lan.State : "-")
            + " 模式=" + (lan != null && lan.OnlineMode
                ? "在线" : "局域网/单机")
            + " 房间号=" + (string.IsNullOrEmpty(room) ? "无" : room)
            + " 观战人数=" + (lan != null ? lan.SpectatorCount : 0)
            + " 延迟=" + (lan != null ? lan.LatencyMs : -1) + "ms"
            + " 服务器=" + ServerConfig.Host + ":"
            + ServerConfig.Port + "/" + ServerConfig.Domain
            + " 更新状态=" + updateStatus
            + " 更新版本=" + (updateTag == "" ? "无" : updateTag)
            + " 更新弹窗=" + updateShow + " 公告弹窗=" + announceShow
            + "\n视觉透明度 玻璃遮罩=" + F2(GlassDimAlpha)
            + " 玻璃芯=" + F2(GlassCoreAlpha)
            + " 更新弹窗遮罩/芯=" + F2(GlassDimAlpha) + "/"
            + F2(GlassCoreAlpha)
            + " 日志页遮罩/芯=" + F2(GlassDimAlpha) + "/"
            + F2(GlassCoreAlpha)
            + " 公告弹窗遮罩/芯=" + F2(GlassDimAlpha) + "/"
            + F2(GlassCoreAlpha)
            + " 设置页遮罩/芯=" + F2(GlassDimAlpha) + "/"
            + F2(GlassCoreAlpha)
            + " 许可页遮罩/芯=" + F2(GlassDimAlpha) + "/"
            + F2(GlassCoreAlpha)
            + " 规则页遮罩/芯=" + F2(GlassDimAlpha) + "/"
            + F2(GlassCoreAlpha)
            + " 浮层动画t=" + F2(overlayT)
            + " 浮层关闭中=" + overlayClosing
            // 根外黑罩实际值：隐藏期必须 0/停用，常驻非零
            // 即全屏变暗（18:46 公告0.62+更新0.25 叠加）
            + " 公告罩实际=" + (announceDim == null ? "无"
                : F2(announceDim.color.a) + "/"
                + (announceDim.gameObject.activeSelf
                    ? "启用" : "停用"))
            + " 更新罩实际=" + (updateDim == null ? "无"
                : F2(updateDim.color.a) + "/"
                + (updateDim.gameObject.activeSelf
                    ? "启用" : "停用"))
            + "\n" + CanvasSummaryText() + "（自上次30秒汇总）"
            + "\n注:渲染余含原生合批/绘制/呈现/vsync等待/调度,"
            + "引擎不给GPU细分;点按按下/抬起为InputUpdate轮询时刻,"
            + "与按钮事件系统同帧先后不定,延迟以时间戳差为准;"
            + "触控每指按下/抬起全记,移动>=2pt或>=33ms采样"
            + "(路径/最大位移逐帧累计);"
            + "敏感项(密码/卡密/房间密码/订阅/昵称)不记录";
    }

    private string BuildRunLogText()
    {
        // 快照后拼文本：后台线程（AI 决策等）同时 RunLog
        // 不会让枚举中途变更；尖峰只在主线程写，直接读
        LogEv[] evSnap;
        int droppedSnap;
        lock (logLock)
        {
            evSnap = logEvents.ToArray();
            droppedSnap = logDropped;
        }
        var sb = new System.Text.StringBuilder(
            4096 + evSnap.Length * 80 + spikeCount * 160);
        sb.Append("运行日志 ").Append(AppVersion)
            .Append(" 设备=").Append(SystemInfo.deviceModel)
            .Append(" 系统=").Append(SystemInfo.operatingSystem)
            .Append(" 屏幕=").Append(Screen.width).Append('x')
            .Append(Screen.height)
            .Append(" 刷新=").Append(Mathf.RoundToInt((float)Screen
                .currentResolution.refreshRateRatio.value))
            .Append("Hz 目标帧=").Append(Application.targetFrameRate)
            .Append(" 电量=").Append(Mathf.RoundToInt(
                SystemInfo.batteryLevel * 100)).Append("% ")
            .Append(SystemInfo.batteryStatus)
            .Append(" 网络=").Append(Application.internetReachability)
            .Append(" 服务器=").Append(ServerConfig.Host).Append(':')
            .Append(ServerConfig.Port).Append('/')
            .Append(ServerConfig.Domain)
            .Append(" 风格=").Append(btnStyle)
            .Append(" 按钮大小=").Append(setScale).Append('%')
            .Append(" 背景=").Append(setBg)
            .Append(" 事件=").Append(evSnap.Length)
            .Append(" 尖峰=").Append(spikeCount)
            .Append(" 保留=本次运行全量未覆盖")
            .Append(droppedSnap > 0
                ? " 超上限丢普通事件" + droppedSnap + "条" : "")
            .Append(spikeDropped > 0
                ? " 超上限丢小尖峰" + spikeDropped + "条" : "")
            .Append(' ').Append(FrameStatsText()).Append('\n');
        sb.Append(BuildParamSnapshotText()).Append('\n');
        for (int i = 0; i < evSnap.Length; i++)
        {
            var e = evSnap[i];
            sb.AppendFormat("[{0:0.0}][{1}] {2}\n", e.T,
                LogCatNames[e.Cat], e.Msg);
        }
        sb.Append(BuildFrameLogText());
        return sb.ToString();
    }

    private void CopyRunLog()
    {
        string text = BuildRunLogText();
#if UNITY_WEBGL && !UNITY_EDITOR
        AotNative.CopyText(text);
        ShowToast("运行日志已生成，粘贴发回即可");
#else
        GUIUtility.systemCopyBuffer = text;
        if (GUIUtility.systemCopyBuffer == text)
            ShowToast("运行日志已复制 " + logCount
                + " 条，粘贴发回即可");
        else
            ShowToast("复制失败，再点一次试试");
#endif
    }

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
    // AI 自适应节奏：上一家语音（牌型/剩张/台词串行队列）没
    // 报完，下一家 AI 等报完再出。aiVoiceGoverned=本次等待由
    // 语音时长主导（到期复查队列，报完留 0.1 秒再出）；
    // aiVoiceDeadline 防队列异常/表情刷屏把对局拖死（上限
    // 6.5 秒，正常一手台词链约 1~3 秒盖得住）。
    private bool aiVoiceGoverned;
    private float aiVoiceDeadline;
    private int aiThinkingSeat = -1;
    private List<Card> aiPendingCards;
    private bool aiHasPending;
    // AI 决策延后一帧（V1.8 回合切换帧率）：ScheduleAi 只登记，
    // 下一帧 Update 开头才跑 Decide，避免与回合切换的全量
    // RefreshTable 叠在同一帧。aiTimer 照常从调度时起算，
    // 思考节奏不变（决策远在计时到期前就绪）。
    // aiDecideSeq 每次调度/作废（aiHasPending=false 处）递增，
    // 延后执行时序号对不上就丢弃，防托管取消/重开/快照后误打。
    // 第三批：Decide 移后台线程（27 张领出前瞻约 18 个候选
    // ×剩余局面分组，同步跑单独吃满一帧预算，是出牌/过牌
    // 后下一帧掉帧主因）。Engine 为纯逻辑、静态缓存已加锁，
    // 输入在调度时已快照（手牌副本/上下文副本/上家信息只读），
    // 后台结果与同步算逐项一致，AI 选牌口径不变；完成回
    // 主线程轮询、序号/座位/阶段复核后才落定。WebGL 无线程
    // 保持同步算；后台异常回主线程同步重算兜底。
    private int aiDecideSeq;
    private int aiDecidePendingSeq = -1;
    private int aiDecideFrame = -1;
    private int aiDecideSeat = -1;
    private List<Card> aiDecideHand;
    private object aiDecidePrev;
    private AiContext aiDecideCtx;
    private int aiDecideLevel;
    private class AiDecideJob
    {
        public int Seq;
        public Task<DecideResult> Task;
        public int HandCount;
        public object Prev;
        public AiContext Ctx;
        public float StartTime;
        public List<Card> Hand;
        public int Level;
    }
    private AiDecideJob aiDecideJob;
    // 气泡合并刷新：SetBubble 只记脏，RefreshTable 顺带建一次，
    // 否则 LateUpdate 补建（同帧渲染前，出现时机不变）。
    // 出牌一回合原先 SetBubble 两次 + RefreshTable 一次共建三遍。
    private bool bubbleDirty;
    // 手牌/操作组/首出标记增量刷新签名（V1.8）：输入没变就
    // 不销毁重建。签名覆盖各自全部绘制输入，见各 Refresh。
    private ulong handSig;
    private bool handSigValid;
    private int handChildCount = -1;
    // 手牌选中增量更新：除选中外输入没变时，只原地改变化
    // 那几张的抬升/金边/阴影/牌面内缩，不销毁重建整层
    // （27 张 × 每张数个子件，点击/滑动选牌掉帧主因）。
    private ulong handSigNoSel;
    private bool handSigNoSelValid;
    private class HandCardView
    {
        public int Id;
        public RectTransform Rt;
        public Image Border;
        public Image Shadow;
        public RectTransform FaceRt;
        public Image FaceImg;
        public RawImage FaceRaw; // 整图牌面，变暗原地改色
        public float BaseY;
        public float Lift;
        public float Cw;
        public bool Sel;
        public bool Dim;
        public bool Joker;
        public CanvasGroup PeekCg;
        public int RoundLevel;
    }
    private readonly List<HandCardView> handCardViews =
        new List<HandCardView>();
    // 理牌/还原/出牌后剩余手牌视图复用池：按牌 id 复用已有
    // 视图只改位置/层级/选中态，不再销毁重建 27 张（日志
    // 理牌切换手牌段 6-13ms）。池内为当前未显示的视图。
    private readonly List<HandCardView> handCardPool =
        new List<HandCardView>();
    // 理牌列左下角标签（牌型名）：贴在列底牌左下角，
    // 底牌选中抬升时标签必须跟着抬（原坐标写死不跟动）。
    // 登记底牌 id，增量选中更新时同步移位。
    private class HandTagView
    {
        public int CardId;
        public RectTransform PanelRt;
        public RectTransform LabelRt;
        public Image PanelImg;
        public Text Label;
        public CanvasGroup PanelCg;
        public CanvasGroup LabelCg;
        public float PanelBaseY;
        public float LabelBaseY;
        public bool Sel;
    }
    private readonly List<HandTagView> handTagViews =
        new List<HandTagView>();
    private readonly List<HandTagView> handTagPool =
        new List<HandTagView>();
    private ulong actionSig;
    private bool actionSigValid;
    private int actionChildCount = -1;
    // 出牌钮增量更新：actionSig 只含除 canPlay 外的输入，
    // 点牌翻转可出时只原地改出牌钮状态，不销毁重建三钮
    private bool actionCanPlay;
    // CanPlaySelected 缓存：选中集合/上家牌型/级牌没变不重算
    private ulong canPlayCacheKey;
    private bool canPlayCacheValid;
    private bool canPlayCacheValue;
    // 手牌大字状态缓存（noBeat/trustee/看对家），没变不重建
    private int handBigTextKey = -1;
    // 操作组三钮持久复用：回合翻转只显隐/移位/改明暗，不再
    // 销毁重建约 46 个对象。结构/风格/大小对不上回退重建。
    private class ActionBtnView
    {
        public Button Btn;
        public Image Hit;
        public Image Border;
        public Image Inner;
        public Sprite InnerOn;
        public Sprite InnerOff;
        public Sprite InnerNormal;
        public readonly List<Image> Decor = new List<Image>();
        public readonly List<Image> IconParts = new List<Image>();
        public Transform IconHolder;
        public Text Label;
        public CanvasGroup Group;
        public PressScale Press;
        public Image Shadow;
        public Transform Visual;
    }
    // 底栏托管/理牌钮持久视图：连点只原地改字/芯/宽，
    // 不整段销毁重建（连点掉帧+按压中途重建吞点击根源）
    private readonly ActionBtnView[] bottomBtnViews =
        new ActionBtnView[2]; // 托管/理牌
    private ulong bottomBtnStructSig;
    private bool bottomBtnStructValid;
    private float bottomBtnRightEdge;
    private int homeRevealStep = -1; // 回首页分帧显雪/粒子/漂浮
    private readonly ActionBtnView[] actionViews =
        new ActionBtnView[3]; // 不出/提示/出牌
    private string actionViewStyle;
    private float actionViewScale = -1f;
    private ulong firstMarkSig;
    private bool firstMarkSigValid;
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
    // 提示缓存：手牌集合+上家牌型+级牌+局势标量为键，轮换
    // 组合不重算 HintAdvice（全候选枚举）也不重分类牌型名
    private ulong hintCacheKey;
    private bool hintCacheValid;
    private HintAdvice hintCacheAdvice;
    private readonly List<string> hintCacheNames =
        new List<string>();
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
    // 按座位分开登记：徽章段单独重建时只清该座位的金点/光晕，
    // 其余座位呼吸动画不断
    private readonly List<Image>[] thinkingDots =
    {
        new List<Image>(), new List<Image>(),
        new List<Image>(), new List<Image>(),
    };
    private readonly List<Image>[] lowHalos =
    {
        new List<Image>(), new List<Image>(),
        new List<Image>(), new List<Image>(),
    };
    // 时钟/气泡签名跳过：RefreshTable 每回合都调，原每次销毁
    // 重建；输入没变（同回合快照/表情等反复刷新）不重建
    private ulong clockSig;
    private bool clockSigValid;
    private int clockChildCount = -1;
    private ulong bubbleSig;
    private bool bubbleSigValid;
    private int bubbleChildCount = -1;
    private float clockViewScale = -1f;
    private class BubbleView
    {
        public GameObject Root;
        public Image Border;
        public Image Core;
        public Text Label;
        public RawImage Emoji;
    }
    private readonly BubbleView[] bubbleViews = new BubbleView[4];
    private bool firstMarkSettled; // 首出入场完成：稳态不再每帧写变换
    private string fxLevelNote = "";
    private Graphic fxHeadline;
    private Material fxLight;
    private bool fxLightLoaded;
    private Material LightMaterial()
    {
        if (!fxLightLoaded)
        {
            var shader = Resources.Load<Shader>("GuandanFXLight");
            if (shader != null && shader.isSupported) fxLight = new Material(shader);
            fxLightLoaded = true;
        }
        return fxLight;
    }
    private void OnDestroy()
    {
        if (fxLight != null) Destroy(fxLight);
        foreach (var sprite in fxTexCache.Values)
            if (sprite != null) { Destroy(sprite.texture); Destroy(sprite); }
        fxTexCache.Clear();
    }
    private float fxLabelBaseScale = 1f;
    private float fxT = -1f;
    // 发牌性能：CanvasGroup 缓存（免每帧 GetComponent）+ 落定标记
    // （落定/未出场的牌不再每帧重算重设，效果时长不变）
    private readonly List<CanvasGroup> dealMyGroups =
        new List<CanvasGroup>();
    private readonly List<bool> dealMyDone = new List<bool>();
    private readonly List<bool> dealMyPlateau = new List<bool>();
    private GameObject firstMarkRoot;
    private GameObject firstMarkObj;
    private RectTransform firstMarkInner;
    private CanvasGroup firstMarkGroup;
    private Image firstMarkGlow;
    private Color firstMarkAccent = Gold;
    private readonly List<Text> firstMarkStars = new List<Text>();
    // 首出徽章原地更新登记：先出座位/名字变化只改箭头
    // 方向与名字，不整件销毁重建（发牌首帧来源之一）
    private Image firstMarkShaft;
    private Image firstMarkHead;
    private Text firstMarkNameLabel;
    private string firstMarkViewStyle;
    private float firstMarkViewSafeM = -1f;
    private CanvasGroup tributeGroup;
    // 结算/进贡骨架常驻（Hayden 18:36）：容器启动建好，
    // 内容段按文案签名只重建本段，关闭只隐藏不销毁
    private GameObject settlementCache, tributeRoot;
    private CanvasGroup settlementGroup;
    private GraphicRaycaster settlementRay;
    private Image settlementDim;
    private Transform settlementSeg, tributeSeg;
    private string settlementSig, tributeSig;
    private bool settlementShown;
    private bool settlementFxStarted;
    private void EnsureSettlementSkeleton()
    {
        if (settlementCache != null) return;
        settlementCache = MakeSkeleton(overlayCacheLayer,
            "SettlementSkeleton", out settlementGroup,
            out settlementRay, out settlementDim);
        settlementSeg = MakeSegment(
            settlementCache.transform, "SettlementSeg");
        settlementSig = null;
        settlementShown = false;
        SetSkeletonVisible(settlementCache, settlementGroup,
            settlementRay, settlementDim, false);
    }
    private void HideSettlementSkeleton()
    {
        if (settlementCache == null || !settlementShown)
            return;
        settlementShown = false;
        SetSkeletonVisible(settlementCache, settlementGroup,
            settlementRay, settlementDim, false);
    }
    private void EnsureTributeSkeleton()
    {
        if (tributeRoot != null) return;
        tributeRoot = new GameObject("TributePanel",
            typeof(RectTransform), typeof(CanvasGroup));
        tributeRoot.transform.SetParent(fxLayer, false);
        Full(tributeRoot);
        tributeGroup = tributeRoot.GetComponent<CanvasGroup>();
        tributeGroup.alpha = 0f;
        tributeSeg = MakeSegment(tributeRoot.transform,
            "TributeSeg");
        tributeSig = null;
        tributeRoot.SetActive(false);
    }
    private void HideTributeSkeleton()
    {
        if (tributeRoot != null)
            tributeRoot.SetActive(false);
        if (tributeGroup != null) tributeGroup.alpha = 0f;
    }
    private Sprite diamondSprite;
    // 程序生成贴图共用像素缓冲：每种圆角/渐变/圆环图原先
    // 各分配 Color[128*128]=256KB（圆环 256 图 1MB），浮层
    // 首次构建一次生成十几张，单帧 GC 1.9-2.5MB（第四份
    // 日志）。SetPixels 是拷贝进纹理，缓冲可安全复用；
    // 全部在主线程生成且逐像素全覆盖，无残留串图。
    private static readonly Color[] Px128 = new Color[128 * 128];
    private static readonly Color[] Px256 = new Color[256 * 256];
    private static readonly Color[] Px96 = new Color[96 * 96];
    private string fxKind = "";
    private float fxDur = 0.95f;
    private float lastShakeY;
    private int fxPoolCursor;
    private int fxLabelCursor;
    private readonly List<Text> fxLabelPool = new List<Text>();
    private int fxCount;
    private string fxSuit = "";
    private Vector2 fxOrigin;

    private CanvasGroup fxGroup;
    private CanvasGroup fxSparkGroup;
    private RectTransform tableRt;
    private float lastShakeX;
    private int prewarmStep;
    // 预建末步：0-13 牌图 / 14-31 牌桌静态段+发牌/手牌池 /
    // 32-35 四家出牌池 / 36 理牌标签池 / 37-38 火花池 /
    // 39-41 特效大字字形+圆环图 / 42 气泡四座 / 43 Toast
    // 骨架 / 44 名字池+时钟数字字形 / 45-47 引擎假手牌预热
    private const int PrewarmLastStep = 50;
    private float prewarmTimer = 2.5f;
    // 引擎假手牌预热状态：非 WebGL 后台线程一次跑完
    // Deal/GroupHand/HintAdvice/Decide/Classify（JIT+候选
    // 生成+分组/评估缓存全暖），WebGL 无后台线程改分帧
    // 每步一调用（步 45 发牌+分类+理牌、46 提示、47 决策）
    private bool engineWarmStarted;
    private List<List<Card>> engineWarmHands;
    // 首页分帧预建牌桌（静态段/操作组/时钟/首出/发牌池/
    // 手牌池）：预建期间放行三处「非 table 不建」守卫，对象
    // 建在未激活的 tableLayer 下不可见不可点；进对局首帧
    // 只剩原地更新。见 PrewarmTick。
    private bool prewarmTableBuild;
    // 落定手牌预备：级牌提示期（4.55s 后，己方牌面已全部
    // 落定）提前把真实手牌视图建好并分批激活在发牌牌面
    // 正下方（同位同图，画面不变），落定帧不再新建/激活
    // 27 张。dealHandReady 表示视图已建、激活进度见
    // dealHandShownCount；落定 RefreshHand 校验 id 全对
    // 才走快速路径，任一对不上回退原路径。
    private bool dealHandReady;
    private bool dealHandPrebuilding;
    private int dealHandShownCount;
    private int dealStaticStep = -1; // 发牌首帧静态段分帧进度
    private GameObject fxRoot;
    private readonly List<FxPart> fxParts = new List<FxPart>();
    // 特效火花池：火花根常驻 fxLayer 跨特效复用。原先每次
    // BuildFx 整层 Clear+新建 26-44 火花及全部图元，同花顺
    // 出牌第二帧 50ms（第四份日志）。火花只换色/尺寸/位置；
    // FxPart 对象同样池化。外部 Clear(fxLayer) 销毁后引用
    // 变假 null，BuildFx 自检重建。
    private GameObject fxSparkRoot;
    private readonly List<Image> fxSparkPool = new List<Image>();
    private readonly List<FxPart> fxPartPool = new List<FxPart>();
    private float overlayT = 1f;
    private float overlayAppliedAlpha = 1f; // 上帧已写 alpha
    private bool overlayClosing;
    private float overlayCloseScale = 1f; // 关闭冻结缩放
    private GameObject overlayRoot;
    private CanvasGroup overlayGroup;
    private Image overlayDim;
    // 设置/规则浮层缓存：首次构建后保留，重复打开只显隐+
    // 刷新动态值，不再每次销毁重建数百对象（日志实测打开
    // 设置/规则按钮处理 17-65ms、尖峰 43-74ms，是最贵路径）。
    // 缓存容器挂独立 cacheLayer，不被各处 Clear(overlayLayer)
    // 误伤联机/结算浮层；签名含全部动态输入，变了才重建。
    private class OverlayCache
    {
        public string Sig;
        public GameObject Container;
        public Canvas ContainerCanvas;
        public GraphicRaycaster ContainerRaycaster;
        public GameObject Root;
        public CanvasGroup Group;
        public Image Dim;
        public RectTransform ScrollRt;
        public Text LogLabel;
        // 内容分块子画布的 CanvasGroup 登记：父级 alpha 不进
        // 子画布，开/关动画逐块同步；显隐逐块开关画布/射线器
        public List<CanvasGroup> ChunkGroups;
        public List<Action> SyncActions; // 设置页控件同步(随页)
        // 块画布/射线器组件缓存+显隐状态：显隐原逐块
        // GetComponent(39块x2页)且 Hide 全表逐个查，
        // 是切主题当帧处理零头大户；状态已知直接早退
        public List<Canvas> ChunkCanvases;
        public List<GraphicRaycaster> ChunkRaycasters;
        public bool Visible, VisibleKnown;
    }
    // 另一风格的设置/规则缓存：切主题来回不重建、直接
    // 交叉过渡（原每次切都分帧建39块约0.32s旧页盖着
    // 没反馈，Hayden:没有过渡动画还会卡屏）
    private readonly Dictionary<string, OverlayCache>
        overlayAltCaches = new Dictionary<string, OverlayCache>();
    private OverlayCache styleFadeFrom;
    private readonly Dictionary<string, OverlayCache> overlayCaches =
        new Dictionary<string, OverlayCache>();
    private Text settingsLogLabel;
    // 设置页控件原地同步登记（缓存签名去 volatile 值后靠它）：
    // BuildSettingsSteps 建页时逐控件登记「按当前设置值原地
    // 刷新」委托，建完才整体换入本字段；缓存命中/恢复时
    // 逐个执行。开关/滑杆/背景格的点击也走同一委托原地
    // 更新，不再整页重建。委托只引用本页控件，页销毁后
    // 下一页建完即替换，旧委托不再被调用（签名含风格，
    // 旧风格页恢复命中时本字段仍是该页登记，见建完换入）
    private List<Action> settingsSyncActions;
    // 浮层首次构建分帧：点按当帧只建遮罩+面板骨架（可见、
    // 可点外关闭），内容下一帧补齐。骨架与内容面板同尺寸
    // 同色，内容盖上无跳变。禁止预热式提前构建（10:44
    // 首页冻结教训）：只在点按后分帧，点按优先。
    private bool deferOverlayBuild;
    // 设置/规则骨架已建真玻璃框时内容步骤不再重复建（双芯变深）
    private bool settingsPanelBuilt;
    private string pendingOverlayName = "";
    private string pendingOverlaySig = "";
    private GameObject pendingOverlayContainer;
    // 内容构建迭代器：每帧只推进一步（一个区块），单帧目标
    // <12ms。原先骨架下一帧整表构建，规则 90ms/设置 63ms
    // 冻帧（第五份日志）；分块后内容渐进补齐，关得快取消。
    private System.Collections.IEnumerator pendingOverlaySteps;
    private int pendingChunkIdx; // 日志:分帧构建块号/累计耗时
    private float pendingChunkTotalMs;
    // 分块子画布登记：pending=正在建的，active=当前可见的
    // （含待建），replaced=重建期间留顶的旧面板（可点取消/
    // 换风格，建完才销毁，不闪骨架）
    private List<CanvasGroup> pendingChunkGroups;
    private List<CanvasGroup> activeOverlayChunkGroups;
    // 规则离屏建完再整页显示：正文字形总量大，实际像素
    // 预热仍被图集淘汰、构建中段 textureRebuilt 连带整
    // 容器重排（14:49 日志规则 75ms）。改内容块 alpha 0
    // +关射线离屏分帧建、开动画暂停在首帧（骨架+遮罩
    // 作点按反馈），建完恢复射线并从头整页淡入，图集
    // 重建卡帧落在静态骨架期、不进过渡动画。设置已达标
    // 不走此路；旧面板留顶重建本就盖住新内容也不走。
    private bool pendingOverlayOffscreen;
    private int pendingSkeletonChunks; // 骨架块数(其后为内容)
    private OverlayCache replacedOverlayCache;
    // 切主题过渡：新面板建完不瞬间换下，旧面板淡出缩小、
    // 新面板淡入放大交叉 0.28s（-1=无过渡）。旧面板过渡期
    // 关射线防误点旧风格钮。
    private float styleFadeT = -1f;
    // 发牌首帧拆帧：点开局当帧只切首页→牌桌背景，
    // 下一帧才 StartRound 建发牌层。原同帧整树切换+
    // 发牌池激活，处理 10.6ms+渲染余 25.5ms=26ms
    // （20:31 日志）；拆开各付一半，中间一帧牌桌
    // 背景约 8ms 肉眼无差
    private bool pendingDealStart;
    private const float StyleFadeDur = 0.25f;
    // 切主题分段计时（日志定位用）：BuildOverlay 命中路径
    // 各段耗时，RequestStyleChange 汇总打一行
    private float segHideMs, segShowMs, segSyncMs, segFadeMs;
    private string segPath = "";
    // 启动预渲染：八页（四页×双风格）预建完逐页启用画布
    // 一帧（alpha 0、启动层盖住），首显合批/纹理上传落在
    // 启动期。原藏时关 chunk Canvas，第一次打开/切主题
    // 首显渲染余 28ms（20:19 日志第一次切 29ms、之后
    // 13-19ms），分段脚本只占 6ms。
    private readonly List<OverlayCache> warmRenderQueue =
        new List<OverlayCache>();
    private OverlayCache warmRenderCurrent;
    private bool warmRenderStarted;
    private bool warmRenderDone;
    // 四页浮层（设置/规则/更新日志/开源许可）启动期全
    // 建好藏着、点开秒出（Hayden 16:15 拍板，接受启动
    // 多等约一秒）：启动动画期间分帧推进预建，动画播完
    // 若还没建齐则停在末帧等，上限 LaunchSeconds+1 秒，
    // 超时未建齐的转首页空闲续建（点按优先、长帧让路，
    // 同 15:31 方案）。与 10:44 预热冻结的区别是分帧
    // 推进不整页同步建、且启动期本就不可点按。预建状态
    // 独立寄存不占浮层全局字段，打开别的页/进对局只是
    // 暂停，签名变（换风格/安全区/设置项）才丢弃重建。
    // 容器画布保持启用让图集重建在启动/空闲帧摊掉，但
    // 内容 alpha 0、容器射线器关、遮罩不吃点按，画面与
    // 点按不受影响。点开同名页时接管半成品转离屏续建
    // （骨架立即可见），建完登记缓存，点开即缓存命中
    // 整页淡入。
    private class OverlayPrebuild
    {
        public string Name, Sig, Style;
        public GameObject Container, Root;
        public CanvasGroup Group;
        public Image Dim;
        public List<CanvasGroup> ChunkGroups;
        public System.Collections.IEnumerator Steps;
        public int ChunkIdx, SkeletonChunks;
        public float TotalMs, MaxFrameMs;
        public RectTransform ScrollRt;
        public bool PanelBuilt;
        public Text LogLabel; // 设置页日志行（缓存刷新用）
    }
    // 双风格各一份预建（key=页|风格）：启动期四页x双风格
    // 全建齐，切主题后 rules/changelog/licenses 不再在
    // 首页空闲重建新风格（19:43 日志 rules 块#12 18ms+
    // 重排 26ms=47.9ms 大卡根因）
    private readonly Dictionary<string, OverlayPrebuild>
        overlayPrebuilds =
            new Dictionary<string, OverlayPrebuild>();
    private static readonly string[] PrebuildStyles =
        { "guofeng", "esport" };
    // 四页预建顺序：文字量大的先建，启动上限内尽量全齐
    private static readonly string[] PrebuildPages =
        { "changelog", "rules", "settings", "licenses" };
    private float overlayPrebuildTimer; // 首页续建步间隔
    private float overlayPrebuildWait; // 长帧让路累计(防饿死)
    private bool overlayPrebuildOff; // 异常后停用，不连带首页
    // 换风格后景（首页静态件/牌桌各段）分帧重建队列：浮层
    // 内容建完才推进，每帧只推一步，点按/切状态即取消
    private System.Collections.IEnumerator styleBehindSteps;
    private Transform styleHomeNewStatic;
    private readonly List<RectTransform> dealMyCards =
        new List<RectTransform>();
    private readonly List<RectTransform> dealFan =
        new List<RectTransform>();
    private readonly List<CanvasGroup> dealFanGroups =
        new List<CanvasGroup>();
    private readonly List<bool> dealFanLifted = new List<bool>();
    // 己方发牌牌面换图延后：首帧只登记待换下标，扇面展开
    // 期每帧换 9 张（牌面 2.5s 后才翻出，首帧换 27 张纹理
    // 是发牌首帧脚本大头之一）
    private int dealMyResetIdx = -1;
    private int dealMyResetReuse;
    // 发牌流畅：飞行起点/落点/贝塞尔控制点预计算缓存，
    // 每帧只插值，不再重算 FanPose/FanLanding/三角函数
    private readonly Vector2[] dealFanFrom = new Vector2[FanCount];
    private readonly Vector2[] dealFanP1 = new Vector2[FanCount];
    private readonly Vector2[] dealFanP2 = new Vector2[FanCount];
    private readonly Vector2[] dealFanLand = new Vector2[FanCount];
    private readonly float[] dealFanFromRot = new float[FanCount];
    private readonly float[] dealFanLandRot = new float[FanCount];
    private readonly float[] dealFanBend = new float[FanCount];
    private float dealCacheSafeM = -1f;
    private float dealCacheSafeB = -1f;
    // 徽章「剩X张」标签登记：发牌期落牌计数原地改字，
    // 不再每落4张 RefreshStatic 重建四家徽章（周期性卡顿）
    private readonly Text[] badgeCountLabels = new Text[4];
    private CanvasGroup dealPillGroup;
    private RectTransform dealLevelPrompt;
    private CanvasGroup dealLevelGroup;
    private GameObject dealBlocker;
    // 发牌对象池：36 扇面牌背+27 己方牌面+拦截/胶囊/级牌
    // 提示跨局复用。原先每局 BuildDealLayer 新建约 250 对象、
    // FinishDeal 整层销毁，首帧 45-49ms、落定 30-42ms
    // （第四份日志静段 12-20 + 桌段 12-23）。池对象常驻
    // dealLayer，局间只隐藏；外部 Clear(dealLayer)（联机
    // 路径）销毁后池引用变假 null，BuildDealLayer 自检重建。
    private readonly List<GameObject> dealMyPool =
        new List<GameObject>();
    private readonly List<GameObject> dealFanPool =
        new List<GameObject>();
    // 发牌池组件缓存（与池同序）：复用时免逐张
    // GetComponent/GetComponentInChildren 遍历
    private readonly List<RectTransform> dealMyPoolRts =
        new List<RectTransform>();
    private readonly List<CanvasGroup> dealMyPoolGroups =
        new List<CanvasGroup>();
    private readonly List<RawImage> dealMyPoolRaws =
        new List<RawImage>();
    private readonly List<RectTransform> dealFanPoolRts =
        new List<RectTransform>();
    private readonly List<CanvasGroup> dealFanPoolGroups =
        new List<CanvasGroup>();
    private GameObject dealPillObj;
    private GameObject dealPromptObj;
    private Text dealPromptRank;
    private Text dealPromptTitle;
    private Text dealPromptSub;
    private float dealPoolCw = -1f;
    private RectTransform settingsContentRt;
    private float settingsScrollY;

    private float SafeW { get { return W - safeM * 2f; } }
    private float SafeH { get { return H - safeB; } }
    private static readonly List<Card> EmptyHand = new List<Card>();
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
        float awakeT0 = Time.realtimeSinceStartup;
        InstallLogHooks();
        RunLog(LOG_BOOT, "Awake 开始");
        // 横屏双向自由翻：先设允许方向、最后设 AutoRotation
        // （Unity 官方示例顺序；游戏版实测翻岛右后翻不回左，
        //  原型同设置正常，差异在启动动画/重 Awake 时序，
        //  故 Start、启动动画结束、回前台、每次翻转后都重申，
        //  只重申双向允许，不指定某一边、不拿陀螺仪判方向）
        ApplyOrientation();
        perfMode = Mathf.Clamp(PlayerPrefs.GetInt("gd_perf_mode",4),0,4); // 默认极致120帧
        fxDetail = Mathf.Clamp(PlayerPrefs.GetInt("gd_fx_detail",0),0,3);
        ApplyFrameRate();
        if (FindObjectOfType<AudioListener>() == null)
            gameObject.AddComponent<AudioListener>();

        font = Resources.Load<Font>("font");
        if (font == null)
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        fontOverlay = Resources.Load<Font>("font_overlay") ?? font;
        fontHome = Resources.Load<Font>("font_home") ?? font;
        fontFx = Resources.Load<Font>("font_fx") ?? font;
        // 图集重建日志：动态字体扩容触发时全部 Text 重排，
        // 记 frame 与当时浮层，定位中段重排是否图集引起
        if (font != null && FrameLogEnabled)
            Font.textureRebuilt += f =>
                RunLog(LOG_CANVAS, "字体图集重建 frame="
                    + Time.frameCount + " 字体="
                    + (f == fontOverlay ? "overlay"
                        : f == fontHome ? "home"
                        : f == fontFx ? "fx" : "main")
                    + " 浮层=" + overlay
                    + " 状态=" + state);
        roundedSprite = RoundedSprite(10f);
        circleSprite = MakeCircleSprite();
        softSprite = MakeSoftSprite();
        cutSprite = MakeCutSprite();
        LoadSettings();
        RunLog(LOG_BOOT, "设置加载 "
            + ((Time.realtimeSinceStartup - awakeT0) * 1000f)
                .ToString("0") + "ms 风格=" + btnStyle
            + " 背景=" + setBg + " 按钮大小=" + setScale + "%");
        ComputeSafe();

        var canvasGo = new GameObject("Canvas", typeof(Canvas),
            typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(W, H);
        canvasScaler = scaler;
        ApplyCanvasMatch();
        if (FindObjectOfType<EventSystem>() == null)
            new GameObject("EventSystem", typeof(EventSystem),
                typeof(StandaloneInputModule));

        canvasRt = canvasGo.GetComponent<RectTransform>();
        // Cover areas outside the 956x440 layout on tablets and ultra-wide screens.
        var surround = GradPanel(canvasRt,W/2,H/2,W,H,new Color(.016f,.052f,.076f),new Color(.012f,.026f,.045f),0f);
        Full(surround.gameObject);
        surround.raycastTarget=false;
        homeLayer = MakeLayer(canvasGo.transform, "Home");
        tableLayer = MakeLayer(canvasGo.transform, "Table");
        // 牌桌自带子画布：炸弹震屏每帧移动 tableLayer，原在根
        // 画布上连带整桌图形重排批（日志炸弹后持续 22-23ms）；
        // 子画布移动只改矩阵不重排批。守卫射线器保按钮点击与
        // 第二指拦截，层序与原一致
        tableLayer.gameObject.AddComponent<Canvas>();
        tableLayer.gameObject.AddComponent<GuandanGuardRaycaster>();
        tableRt = tableLayer.GetComponent<RectTransform>();
        tableBgLayer = MakeLayer(tableLayer, "TableBg");
        // 背景/手牌/气泡独立子画布（V1.8）：三层均无可点图形
        // （raycastTarget 全关，手牌点选走 InputUpdate 坐标判定），
        // 无 GraphicRaycaster 不吃点击、层级顺序不变；重建时
        // 只重排本层，不连带根 Canvas 全量重排。静态层有按钮
        // 且与底栏/面板相邻，子画布射线排序未经真机验证，不动；
        // 操作组见下单独隔离。
        tableBgLayer.gameObject.AddComponent<Canvas>();
        tableStaticLayer = MakeLayer(tableLayer, "TableStatic");
        // 静态分段层（段序=原绘制顺序）：无按钮段加子画布隔离
        // 重排与射线遍历；右上/花色/底栏钮段留根画布保射线层级
        staticFrameLayer = MakeLayer(tableStaticLayer, "StaticFrame");
        staticFrameLayer.gameObject.AddComponent<Canvas>();
        staticBroadcastLayer = MakeLayer(tableStaticLayer,
            "StaticBroadcast");
        staticBroadcastLayer.gameObject.AddComponent<Canvas>();
        staticTopLayer = MakeLayer(tableStaticLayer, "StaticTop");
        foreach (int seat in new[] { 2, 1, 3 })
        {
            staticBadgeLayers[seat] = MakeLayer(tableStaticLayer,
                "StaticBadge" + seat);
            staticBadgeLayers[seat].gameObject.AddComponent<Canvas>();
        }
        for (int seat = 0; seat < 4; seat++)
        {
            staticPlayedLayers[seat] = MakeLayer(tableStaticLayer,
                "StaticPlayed" + seat);
            staticPlayedLayers[seat].gameObject.AddComponent<Canvas>();
        }
        staticBottomLayer = MakeLayer(tableStaticLayer, "StaticBottom");
        staticBottomLayer.gameObject.AddComponent<Canvas>();
        staticBadgeLayers[0] = MakeLayer(tableStaticLayer,
            "StaticBadge0");
        staticBadgeLayers[0].gameObject.AddComponent<Canvas>();
        staticSuitLayer = MakeLayer(tableStaticLayer, "StaticSuit");
        staticBottomBtnLayer = MakeLayer(tableStaticLayer,
            "StaticBottomBtn");
        badgeAnimLayer = MakeLayer(tableLayer, "BadgeAnim");
        // 徽章呼吸动画独立子画布：金点/光晕 30Hz 改色缩放
        // 只重建本层，不连带根 Canvas 全量重建（FPS）。
        // 无 GraphicRaycaster：本层纯装饰不吃点击
        badgeAnimLayer.gameObject.AddComponent<Canvas>();
        handLayer = MakeLayer(tableLayer, "Hand");
        handLayer.gameObject.AddComponent<Canvas>(); // 见上：无可点图形
        // 大字独立层（手牌之上、操作组之下）：peek 只淡手牌层
        // 子件，大字保持不透明；noBeat/trustee 进出只换本层
        // 2~4 个标签，不再连带手牌全量重建
        handTextLayer = MakeLayer(tableLayer, "HandText");
        handTextLayer.gameObject.AddComponent<Canvas>();
        actionLayer = MakeLayer(tableLayer, "Action");
        // 操作组独立子画布：点牌选中翻转「可出」时 RefreshAction
        // 销毁重建三钮，原在根 Canvas 上会连带静态层等整张根
        // 画布全量重排（点牌掉帧剩余主因）；隔离后只重排本层
        // 三钮。带守卫射线器（同根画布，第二指拦截不失效）；
        // 浮层打开时 OpenOverlay 已 RefreshAction 清空本层，
        // 表情/观战面板在右下不压操作组居中区，射线排序无重叠
        // 冲突。层级顺序不变（同手牌/时钟子画布）。
        actionLayer.gameObject.AddComponent<Canvas>();
        actionLayer.gameObject.AddComponent<GuandanGuardRaycaster>();
        actionGroup = actionLayer.gameObject.AddComponent<CanvasGroup>();
        clockLayer = MakeLayer(tableLayer, "Clock");
        // 时钟/特效独立子画布：每帧动画只重建本层，
        // 不连带整张牌桌 Canvas（FPS 优化，层级顺序不变）
        clockLayer.gameObject.AddComponent<Canvas>();
        clockGroup = clockLayer.gameObject.AddComponent<CanvasGroup>();
        dealLayer = MakeLayer(tableLayer, "Deal");
        // 发牌层独立子画布（全平台）：63 张飞牌每帧动只重建
        // 发牌层，不连带牌桌；守卫射线器保发牌拦截层吞点按
        dealLayer.gameObject.AddComponent<Canvas>();
        dealLayer.gameObject.AddComponent<GuandanGuardRaycaster>();
        bubbleLayer = MakeLayer(tableLayer, "Bubbles"); // 气泡在发牌之上
        bubbleLayer.gameObject.AddComponent<Canvas>(); // 纯装饰，无可点图形
        fxLayer = MakeLayer(tableLayer, "Fx");
        var fxCanvas = fxLayer.gameObject.AddComponent<Canvas>();
        // 特效压过牌桌全部子画布（时钟/发牌/气泡同为
        // sortingOrder=0 继承时绘制序不稳，特效可能被盖）
        fxCanvas.overrideSorting = true;
        fxCanvas.sortingOrder = 30;
        panelLayer = MakeLayer(tableLayer, "Panel");
        overlayLayer = MakeLayer(canvasGo.transform, "Overlay");
        // 设置/规则缓存层：独立子画布+守卫射线器，打开/关闭
        // 动画只重排本层，不连带根画布；层序在浮层之上、
        // Toast 之下，与原浮层一致
        overlayCacheLayer = MakeLayer(canvasGo.transform,
            "OverlayCache");
        // 强制排序压过首页/牌桌全部子画布（此前全员
        // sortingOrder=0 继承，显隐/激活切换后绘制序可被
        // 首页子画布盖住：面板射线还在、画面不见，
        // Hayden 回首页点规则设置「没有打开成功」而日志
        // 记录打开；射线序与绘制序不一致正是此症状）
        var overlayCacheCanvas =
            overlayCacheLayer.gameObject.AddComponent<Canvas>();
        overlayCacheCanvas.overrideSorting = true;
        overlayCacheCanvas.sortingOrder = 40;
        overlayCacheLayer.gameObject
            .AddComponent<GuandanGuardRaycaster>();
        toastLayer = MakeLayer(canvasGo.transform, "Toast");
        // Toast 独立子画布：弹出/淡出动画每帧改位置缩放透明度，
        // 原在根 Canvas 上连带整表重排；纯装饰无射线器不吃点击。
        // ShowToast 的 SetAsLastSibling 只调根层序，子画布跟随
        var toastCanvas =
            toastLayer.gameObject.AddComponent<Canvas>();
        toastCanvas.overrideSorting = true;
        toastCanvas.sortingOrder = 50; // 浮层之上
        // 出牌区标记池：段重建前把标记摘到池里躲过 Clear，
        // 下次过牌/已出完原地复用（池本身不渲染不吃点击）
        var poolGo = new GameObject("PlayedMarkerPool",
            typeof(RectTransform));
        poolGo.transform.SetParent(tableLayer, false);
        Full(poolGo);
        playedMarkerPool = poolGo.transform;
        poolGo.SetActive(false);
        tableLayer.gameObject.SetActive(false);

        // FPS（设置里开，左上角）
        fpsText = Label(toastLayer, "", 13, GoldLight, 52, 16, 96, 22,
            TextAnchor.MiddleLeft);
        fpsText.gameObject.SetActive(setFps);
        // 帧时埋点：FPS 旁尖峰小字（测试包专用）
        // 红色尖峰小字放顶部中间空白带：左避状态胶囊/FPS、
        // 右避首页日志/许可钮与对局右上钮，下避对家头像，
        // 首页与对局都不挡按钮/手牌/头像（Hayden 指定）
        spikeText = Label(toastLayer, "", 12,
            new Color(1f, 0.55f, 0.45f), W / 2f, 16, 230, 22,
            TextAnchor.MiddleCenter);
        spikeText.gameObject.SetActive(SpikeIndicatorEnabled);

        // Toast（快速局提示样式：位置/宽高在 ShowToast 按实测字宽定）
        toastRoot = new GameObject("Toast", typeof(RectTransform),
            typeof(CanvasGroup));
        toastRoot.transform.SetParent(toastLayer, false);
        toastGroup = toastRoot.GetComponent<CanvasGroup>();
        toastGroup.blocksRaycasts = false;
        Place(toastRoot, W / 2f, H * 0.30f, 200f, 40f);
        toastRoot.SetActive(false);

        HotfixLoadLocal(); // 热更资源先于首页构建生效
        string[] homeBgs = { "HomeBg1", "HomeBg2", "HomeBg4" };
        homeBgIdx = rng.Next(0, homeBgs.Length);
        BuildHome();
        LanInit();
        StartBgm();
        InitExtras(canvasGo.transform);
        RunLog(LOG_BOOT, "Awake 完成 "
            + ((Time.realtimeSinceStartup - awakeT0) * 1000f)
                .ToString("0") + "ms 服务器=" + ServerConfig.Host
            + ":" + ServerConfig.Port + "/" + ServerConfig.Domain);
        if (FrameLogEnabled)
            RunLog(LOG_PARAM, BuildParamSnapshotText()
                .Replace("\n", " | "));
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

    private string lastSettingsLog;
    private void SaveSettings()
    {
        string snap = "bgm=" + setBgm + " sfx=" + setSfx
            + " vib=" + setVib + " fps=" + setFps
            + " scale=" + setScale + " bg=" + setBg
            + " style=" + btnStyle + " vol=" + setVolBgm + "/"
            + setVolSfx + "/" + setVolVoice;
        if (snap != lastSettingsLog)
        {
            if (lastSettingsLog != null)
                RunLog(LOG_SETTING, snap);
            lastSettingsLog = snap;
        }
        PlayerPrefs.SetInt("set_bgm", setBgm ? 1 : 0);
        PlayerPrefs.SetInt("set_sfx", setSfx ? 1 : 0);
        PlayerPrefs.SetInt("set_vib", setVib ? 1 : 0);
        PlayerPrefs.SetInt("set_fps", setFps ? 1 : 0);
        PlayerPrefs.SetInt("gd_perf_mode",perfMode);
        PlayerPrefs.SetInt("gd_fx_detail",fxDetail);
        PlayerPrefs.SetFloat("set_scale", setScale);
        PlayerPrefs.SetInt("set_bg", setBg);
        PlayerPrefs.SetString("set_btn_style", btnStyle);
        PlayerPrefs.SetFloat("set_vol_bgm", setVolBgm);
        PlayerPrefs.SetFloat("set_vol_sfx", setVolSfx);
        PlayerPrefs.SetFloat("set_vol_voice", setVolVoice);
        // 不当帧落盘：iOS PlayerPrefs.Save 同步写 plist，
        // 切主题/拖滑杆当帧 11-16ms 处理的大头。Set 已进
        // 内存，延迟合并落盘（Update 计时/切后台/退出刷）
        settingsSavePending = true;
        settingsSaveAt = Time.realtimeSinceStartup + 0.8f;
    }

    private bool settingsSavePending;
    private float settingsSaveAt;
    private void FlushSettingsSave()
    {
        if (!settingsSavePending) return;
        settingsSavePending = false;
        PlayerPrefs.Save();
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused) FlushSettingsSave();
        // 切回前台顺带查热更（防重入+5 分钟节流在
        // HotfixCheckTrigger 内，冷启动刚查过不重复）
        else HotfixCheckTrigger(1);
    }

    private void OnApplicationQuit()
    {
        FlushSettingsSave();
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
        HotfixCheckTrigger(0);
    }

    private System.Collections.IEnumerator ReapplyAfterSplash()
    {
        while (!UnityEngine.Rendering.SplashScreen.isFinished)
            yield return null;
        ApplyOrientation();
    }

    private int perfMode, fxDetail, warmTextureIndex, slowWindows, fastWindows;
    private bool autoLow;
    private float sampleTime;
    private int sampleFrames;
    private Transform demoRoot, demoStage;
    private readonly string[] demoNames = {"顺子","连对","钢板","炸弹","同花顺","王炸","结算"};
    private static readonly string[] demoKinds = {"straight","pairSeq","trioSeq","bomb","sflush","jokerBomb","settlement"};
    private static readonly string[] preloadNames = {
        "mFlush","cloud","mRocket","mJets","mBoost","mKing","plate","mPink","mGold",
        "streak_gold","streak_pink","cup3","lost3","coin3","inner3","outer3","mBomb",
        "fireball","smoketint","spr_fire","spr_glow_gold","spr_glow_pink","spr_smoke","won3","rays"
    };

    private static int DesiredFps(int mode, bool low, bool web, int hz)
    {
        if (mode == 4 && !web) return 120;
        int cap = mode == 1 || (mode == 0 && low) ? 30 : 60;
        return hz > 0 ? Mathf.Min(cap,hz) : cap;
    }

    private void ApplyFrameRate()
    {
        QualitySettings.vSyncCount = 0;
        int hz = Mathf.RoundToInt((float)Screen.currentResolution.refreshRateRatio.value);
        Application.targetFrameRate = DesiredFps(perfMode,autoLow,
            Application.platform == RuntimePlatform.WebGLPlayer,hz);
        sampleTime=0f;
        sampleFrames=slowWindows=fastWindows=0;
    }

    private float ParticleScale()
    {
        float scale = fxDetail == 1 ? .4f : fxDetail == 2 ? .75f : fxDetail == 3 ? 1f :
            perfMode == 1 || (perfMode == 0 && autoLow) ? .4f : perfMode <= 2 ? .75f : 1f;
        return IsWebExtras() ? Mathf.Min(.55f,scale) : scale;
    }

    private void PerformanceTick(float dt)
    {
        if (warmTextureIndex < preloadNames.Length && (!launchDone || state=="home")
            && demoRoot == null && overlay == "" && (!launchDone || Time.frameCount%2==0))
        {
            string asset = preloadNames[warmTextureIndex++];
            // 失败也计数：单张贴图坏不能让 CoreReady 永远不满卡到超时
            try { FxTex(asset); }
            catch (Exception err) { Debug.LogWarning("FX "+asset+" "+err.Message); }
            finally { readyTextures++; }
        }
        if (perfMode!=0 || !launchDone || dt<=0f || dt>.25f || !Application.isFocused) return;
        sampleTime+=dt;
        sampleFrames++;
        if (sampleTime<2f) return;
        float fps=sampleFrames/sampleTime;
        sampleFrames=0;
        sampleTime=0;
        // Wait for sustained load. At the lower cap, allow a fresh trial after 20 stable seconds.
        if (!autoLow)
        {
            slowWindows = fps < 36f && Application.targetFrameRate>36 ? slowWindows+1 : 0;
            if (slowWindows>=2) { autoLow=true; ApplyFrameRate(); }
        }
        else
        {
            fastWindows = fps>=28.5f ? fastWindows+1 : 0;
            if (fastWindows>=10) { autoLow=false; ApplyFrameRate(); }
        }
    }

    private void BuildPerformanceRows(Transform parent,float x,float width,float y,List<Action> syncs)
    {
        Action refreshBoth = null;
        for (int row=0;row<2;row++)
        {
            bool quality=row==1;
            float cy=y+row*62+26;
            GlassRow(parent,W/2f,cy,width,52f);
            SettingsIcon(parent,x+30,cy,quality?"sparkle":"speed");
            LabelLeft(parent,quality?"特效强度":"性能模式",16f,Cream,x+56,cy-8);
            var caption=LabelLeft(parent,"",11f,WithA(Cream,.78f),x+56,cy+12);
            string[] items=quality?new[]{"跟随","低","中","高"}:new[]{"智能","省电","流畅","高清","极致"};
            float left=x+227, w=(width-241)/items.Length;
            var marks=new GameObject[items.Length];
            Action refresh=()=>{
                int current=quality?fxDetail:perfMode;
                for(int j=0;j<marks.Length;j++)
                    if(marks[j]!=null) marks[j].SetActive(j==current);
                if(caption!=null) caption.text=quality ? "粒子数量 "+Mathf.RoundToInt(ParticleScale()*100f)+"%" :
                    perfMode==0 ? "自动调节 · 30–60 帧" : "目标 "+Application.targetFrameRate+" 帧";
            };
            syncs.Add(refresh);
            refreshBoth += refresh;
            for(int i=0;i<items.Length;i++)
            {
                int index=i;
                float cx=left+(i+.5f)*w;
                Btn(parent,items[i],cx,cy-2,w-8,34,false,14f,()=>{
                    if(quality) fxDetail=index;
                    else { perfMode=index; autoLow=false; ApplyFrameRate(); }
                    ClickHaptic();
                    SaveSettings();
                    refreshBoth();
                });
                marks[i]=Panel(parent,cx,cy+20,w*.62f,3,AccentText(),true,false,1.5f).gameObject;
            }
            refresh();
        }
    }

    private void OpenDemo()
    {
        if (demoRoot!=null || overlayClosing) return;
        if (state!="home" || netRole!="none" || fxT>=0f)
        {
            ShowToast("请回到首页，在设置中试玩特效");
            return;
        }
        demoRoot=MakeLayer(canvasRt,"FxPreview");
        var canvas=demoRoot.gameObject.AddComponent<Canvas>();
        canvas.overrideSorting=true;
        canvas.sortingOrder=46;
        demoRoot.gameObject.AddComponent<GuandanGuardRaycaster>();
        Panel(demoRoot,W/2,H/2,W,H,new Color(.012f,.024f,.07f,.98f),false,true);
        InfoPanelAt(demoRoot,W/2,SafeH/2,W-40,SafeH-26);
        demoStage=MakeLayer(demoRoot,"FxStage");
        Label(demoRoot,"特效试玩",19,AccentText(),W/2,39,230,32);
        Btn(demoRoot,"返回设置",W-98,41,118,35,false,15,CloseDemo);
        for(int i=0;i<demoNames.Length;i++)
        {
            int id=i;
            Btn(demoRoot,demoNames[i],W/2+(i-3)*119,SafeH-51,108,42,false,17,()=>PlayDemo(id));
        }
        PlayDemo(3);
    }

    private void PlayDemo(int id)
    {
        if (demoRoot==null) return;
        fxKind=demoKinds[id];
        fxOrigin=new Vector2(W/2f,SafeH*(id==6?.4f:.48f));
        BuildFx(id==6?"我方获胜":demoNames[id]);
        if (lanSound==null) return;
        switch(id)
        {
            case 0:lanSound.Straight();break;
            case 1:lanSound.PairSeq();break;
            case 2:lanSound.Steel();break;
            case 3:lanSound.Bomb();break;
            case 4:lanSound.Sflush();break;
            case 5:lanSound.Bomb(4,true);break;
            case 6:lanSound.Win();break;
        }
    }

    private void CloseDemo()
    {
        if (demoRoot==null) return;
        if (fxSparkRoot!=null && fxSparkRoot.transform.parent==demoStage)
        {
            fxSparkRoot.SetActive(false);
            fxSparkRoot.transform.SetParent(fxLayer,false);
        }
        demoRoot.gameObject.SetActive(false);
        Destroy(demoRoot.gameObject);
        demoRoot=demoStage=null;
        fxRoot=null;
        fxGroup=fxSparkGroup=null;
        fxHeadline=null;
        fxT=-1f;
        ClearFxParts();
    }


    private void OnApplicationFocus(bool focused)
    {
        RunLog(LOG_LIFECYCLE, focused ? "回前台" : "切后台");
        if (focused)
        {
            ApplyOrientation();
            // 切后台/锁屏回来系统可能重置帧率上限，重申一次
            ApplyFrameRate();
        }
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
        float unit=Mathf.Min(Screen.width/W,Screen.height/H);
        float padX=(Screen.width-W*unit)*.5f;
        float padY=(Screen.height-H*unit)*.5f;
        float left=(Screen.safeArea.x-padX)/unit;
        float right=(Screen.width-Screen.safeArea.xMax-padX)/unit;
        safeM = Mathf.Clamp(Mathf.Max(left, right), 0f, 59f); // 左右对称（岛侧为准）
        safeB = Mathf.Clamp((Screen.safeArea.y-padY)/unit, 0f, 34f);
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

    private static void Clear(Transform layer)
    {
        for (int i = layer.childCount - 1; i >= 0; i--)
        {
            var child = layer.GetChild(i).gameObject;
            child.SetActive(false); // 立即不渲染/不吃点击，Destroy 是延迟的
            Destroy(child);
        }
    }

    // 活跃子对象数：签名跳过的子数校验必须用这个。Clear 后
    // 旧对象 SetActive(false) 但 Destroy 延迟到帧末，childCount
    // 含待销毁对象；重建时按 childCount 记录、下一帧旧对象
    // 真销毁后数目对不上，签名明明没变也整层重建——手牌增量/
    // 操作组/静态层跳过全被这一条打穿（点牌仍掉帧隐藏主因）
    private static int ActiveChildCount(Transform layer)
    {
        int n = 0;
        for (int i = 0; i < layer.childCount; i++)
            if (layer.GetChild(i).gameObject.activeSelf) n++;
        return n;
    }

    // 原地复用重置：矩形/缩放/旋转逐项归位，防复用残留
    // 同值守卫：原地更新路径每回合无条件写矩形/颜色/文字，
    // 同值写也标脏子画布整段重排批（静段余量来源之一）。
    // 值没变就不写，画面逐项不变。
    private static void SetRectCore(RectTransform rt,
        Vector2 pos, float w, float h)
    {
        var center = new Vector2(0.5f, 0.5f);
        if (rt.anchorMin != center) rt.anchorMin = center;
        if (rt.anchorMax != center) rt.anchorMax = center;
        if (rt.pivot != center) rt.pivot = center;
        var size = new Vector2(w, h);
        if (rt.sizeDelta != size) rt.sizeDelta = size;
        if (rt.anchoredPosition != pos) rt.anchoredPosition = pos;
        if (rt.localScale != Vector3.one)
            rt.localScale = Vector3.one;
        if (rt.localRotation != Quaternion.identity)
            rt.localRotation = Quaternion.identity;
    }

    private static void SetRectAbs(RectTransform rt, float cx,
        float cy, float w, float h)
    {
        SetRectCore(rt, new Vector2(cx - W / 2f, H / 2f - cy),
            w, h);
    }

    private static void SetRectIn(RectTransform rt, float dx,
        float dy, float w, float h)
    {
        SetRectCore(rt, new Vector2(dx, -dy), w, h);
    }

    private static void SetGraphicColor(Graphic g, Color c)
    {
        if (g != null && g.color != c) g.color = c;
    }

    private static void SetActiveIfChanged(GameObject go, bool on)
    {
        if (go != null && go.activeSelf != on) go.SetActive(on);
    }

    // 文字原地重置（与 StyleText 同口径）
    // 字形口径（2026-12-20 恢复清晰+图集减负）：全员 2 倍
    // 超采样（17:42 版整数号 1x 字形 Hayden 实机说字糊，
    // 作废）；同时字号按 1.18 倍几何档位归并栅格化
    // （13.5/14/14.5/15/15.5/16 不再各占一份字形），
    // transform 缩放补偿到精确视觉尺寸，超采样倍率
    // 1.84-2.17 仍清晰，图集字形份数大减不再被挤掉。
    private static float TextBucket(float size)
    {
        if (size >= 55f) return size;
        double k = System.Math.Round(
            System.Math.Log(size / 9.0) / System.Math.Log(1.18));
        return (float)(9.0 * System.Math.Pow(1.18, k));
    }
    private static int TextFontSize(float size)
    {
        return Mathf.Max(1, Mathf.RoundToInt(TextBucket(size) * 2f));
    }
    private static float TextBaseScale(float size)
    {
        // fontSize * 缩放 = 精确视觉字号
        return size / TextFontSize(size);
    }
    // 画布匹配: 屏幕比基准 956x440 窄(电脑16:9)时 match=0
    // 按宽缩放保 956 宽不裁左右; 更宽(手机19.5:9) match=1
    // 按高缩放保 440 高不裁上下。旧固定 0.5 在 16:9 下
    // 画布宽只有约865pt, 左右各裁约45pt(更新日志钮被切)。
    private void ApplyCanvasMatch()
    {
        if (canvasScaler == null) return;
        float aspect = Screen.height > 0
            ? (float)Screen.width / Screen.height : W / H;
        canvasScaler.matchWidthOrHeight =
            aspect >= W / H ? 1f : 0f;
    }
    private float CanvasScaleFactor()
    {
        // 按 CanvasScaler 动态 match 公式直接算：
        // 启动预建时 canvas.scaleFactor 还没布局是 1.0，
        // 拿它预热/测宽请求的是小一号字形（日志实锤
        // 画布缩放=1.0），真字形进图集仍扩容重建。
        if (Screen.width > 0 && Screen.height > 0)
            return (float)Screen.width / Screen.height >= W / H
                ? Screen.height / H
                : Screen.width / W;
        if (canvasRt != null)
        {
            var rootCanvas = canvasRt.GetComponent<Canvas>();
            if (rootCanvas != null && rootCanvas.scaleFactor > 0f)
                return rootCanvas.scaleFactor;
        }
        return 1f;
    }
    // 图集实际字形像素 = fontSize * 画布缩放（uGUI 口径）
    private int TextGlyphPx(float size)
    {
        return Mathf.Max(1, Mathf.RoundToInt(
            TextFontSize(size) * CanvasScaleFactor()));
    }

    // 按挂载层选字体图集：浮层缓存层=overlay 子集、首页=
    // home 子集、其余=全量；启动隐藏预建容器（LaunchWarm）
    // 建的是房间/结算等全量页，必须用全量字体预热对图集。
    // 文案含子集外字自动回退全量（昵称/房名不缺字）。
    private Font FontFor(Transform parent, string text)
    {
        Font pick = font;
        for (var t = parent; t != null; t = t.parent)
        {
            if (t.name == "LaunchWarm") { pick = font; break; }
            // 特效大字走 font_fx 独占图集（进贡面板同挂
            // fxLayer，文案不在 FxCharset 内自动回退全量）
            if (t == fxLayer) { pick = fontFx; break; }
            if (t == overlayCacheLayer) { pick = fontOverlay; break; }
            if (t == homeLayer) { pick = fontHome; break; }
            if (t == tableLayer || t == overlayLayer
                || t == toastLayer) { pick = font; break; }
        }
        if (pick != font && !string.IsNullOrEmpty(text))
        {
            string charset = pick == fontFx
                ? FxCharset : SubsetCharset;
            foreach (char ch in text)
                if (charset.IndexOf(ch) < 0)
                    return font;
        }
        return pick;
    }

    // 建标签时立刻把字形请求进对应图集：隐藏缓存页画布
    // 关着时 uGUI 不生成字形，真打开才进图集触发重建
    // （回首页进局域页 91ms 根因之一）；预建期请求完，
    // 打开只剩显示。已请求过的（字体+像素+文案）跳过。
    private void RequestGlyphs(Font f, string text, float size)
    {
        if (f == null || string.IsNullOrEmpty(text)) return;
        int px = TextGlyphPx(size);
        string key = (f == fontOverlay ? "o" : f == fontHome ? "h"
            : f == fontFx ? "x" : "m")
            + px + "|" + text;
        if (!glyphRequested.Add(key)) return;
        if (glyphRequested.Count > 16384) glyphRequested.Clear();
        f.RequestCharactersInTexture(text, px, FontStyle.Normal);
    }

    private void ResetLabelAbs(Text t, string text, float size,
        Color color, float cx, float cy, float w, float h,
        TextAnchor align = TextAnchor.MiddleCenter)
    {
        var pickFont = FontFor(t.transform.parent, text);
        if (t.font != pickFont) t.font = pickFont;
        if (t.text != text) t.text = text;
        RequestGlyphs(pickFont, text, size);
        int fs = TextFontSize(size);
        if (t.fontSize != fs) t.fontSize = fs;
        SetGraphicColor(t, color);
        if (t.alignment != align) t.alignment = align;
        if (t.fontStyle != FontStyle.Normal)
            t.fontStyle = FontStyle.Normal;
        if (t.horizontalOverflow != HorizontalWrapMode.Wrap)
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
        if (t.verticalOverflow != VerticalWrapMode.Overflow)
            t.verticalOverflow = VerticalWrapMode.Overflow;
        if (t.raycastTarget) t.raycastTarget = false;
        var rt = t.GetComponent<RectTransform>();
        var center = new Vector2(0.5f, 0.5f);
        if (rt.anchorMin != center) rt.anchorMin = center;
        if (rt.anchorMax != center) rt.anchorMax = center;
        if (rt.pivot != center) rt.pivot = center;
        float inv = 1f / TextBaseScale(size);
        var size2 = new Vector2(w * inv, h * inv);
        if (rt.sizeDelta != size2) rt.sizeDelta = size2;
        var pos = new Vector2(cx - W / 2f, H / 2f - cy);
        if (rt.anchoredPosition != pos) rt.anchoredPosition = pos;
        if (rt.localRotation != Quaternion.identity)
            rt.localRotation = Quaternion.identity;
        float bs = TextBaseScale(size);
        var sc = new Vector3(bs, bs, 1f);
        if (t.transform.localScale != sc)
            t.transform.localScale = sc;
    }

    private void ResetLabelIn(Text t, string text, float size,
        Color color, float dx, float dy, float w, float h,
        TextAnchor align = TextAnchor.MiddleCenter)
    {
        ResetLabelAbs(t, text, size, color, W / 2f + dx, H / 2f + dy,
            w, h, align);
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
        if (hotfixTextures.TryGetValue(name, out t) && t != null)
            return t; // 热更新贴图覆盖内置同名资源
        if (!texCache.TryGetValue(name, out t))
        {
            long texT = SegBegin();
            t = Resources.Load<Texture2D>(name);
            float texMs = FrameLogEnabled
                ? (float)((System.Diagnostics.Stopwatch
                    .GetTimestamp() - texT) * FlTickMs) : 0f;
            if (t == null)
                RunLog(LOG_RESOURCE, "资源缺失回退 " + name);
            else if (texMs > 5f)
                RunLog(LOG_RESOURCE, "资源慢加载 " + name + " "
                    + texMs.ToString("0.0") + "ms");
            texCache[name] = t;
        }
        return t;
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
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
        // 左右镜像（|x-63.5| 对称）只算左半，内区 dx=dy=0
        // 免开方：像素值与原逐像素公式逐项一致，首次生成
        // （进对局各段新半径集中出现）约省一半循环+大半开方
        for (int y = 0; y < size; y++)
        {
            float dy = Mathf.Max(Mathf.Abs(y - size / 2f + 0.5f) - (size / 2f - r * 2f), 0f);
            for (int x = 0; x < size / 2; x++)
            {
                float dx = Mathf.Max(Mathf.Abs(x - size / 2f + 0.5f) - (size / 2f - r * 2f), 0f);
                float a = dx == 0f && dy == 0f ? 1f
                    : Mathf.Clamp01(r * 2f
                        - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
                var c = new Color(1f, 1f, 1f, a);
                px[y * size + x] = c;
                px[y * size + (size - 1 - x)] = c;
            }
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
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
        for (int y = 0; y < size; y++)
        {
            Color col = Color.Lerp(bottom, top, y / (float)(size - 1));
            float baseA = col.a;
            float dy = Mathf.Max(Mathf.Abs(y - size / 2f + 0.5f) -
                (size / 2f - r * 2f), 0f);
            // 左右镜像+内区免开方，同 RoundedSprite，像素不变
            for (int x = 0; x < size / 2; x++)
            {
                float dx = Mathf.Max(Mathf.Abs(x - size / 2f + 0.5f) -
                    (size / 2f - r * 2f), 0f);
                col.a = dx == 0f && dy == 0f ? baseA
                    : baseA * Mathf.Clamp01(r * 2f
                        - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
                px[y * size + x] = col;
                px[y * size + (size - 1 - x)] = col;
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
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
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
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
        for (int y = 0; y < size; y++)
        {
            float dy = Mathf.Max(Mathf.Abs(y - size / 2f + 0.5f) -
                (size / 2f - r * 2f), 0f);
            // 左右镜像+内区免开方，同 RoundedSprite，像素不变
            for (int x = 0; x < size / 2; x++)
            {
                float dx = Mathf.Max(Mathf.Abs(x - size / 2f + 0.5f) -
                    (size / 2f - r * 2f), 0f);
                float d = dx == 0f && dy == 0f ? 0f
                    : Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(r * 2f - d + 0.5f) -
                    Mathf.Clamp01(r * 2f - thickness * 2f - d + 0.5f);
                var c = new Color(1f, 1f, 1f, Mathf.Clamp01(a));
                px[y * size + x] = c;
                px[y * size + (size - 1 - x)] = c;
            }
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
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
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
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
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
    private struct MeasureKey : System.IEquatable<MeasureKey>
    {
        public float Size;
        public string Text;
        public bool Equals(MeasureKey other)
        {
            return Size == other.Size && Text == other.Text;
        }
        public override bool Equals(object obj)
        {
            return obj is MeasureKey && Equals((MeasureKey)obj);
        }
        public override int GetHashCode()
        {
            return Size.GetHashCode() * 397
                ^ (Text != null ? Text.GetHashCode() : 0);
        }
    }
    private readonly Dictionary<MeasureKey, float> measureCache =
        new Dictionary<MeasureKey, float>();
    private float MeasureText(string text, float size)
    {
        if (string.IsNullOrEmpty(text) || font == null) return 0f;
        // 结构体键免每次拼 "字号|文本" 字符串分配
        var key = new MeasureKey { Size = size, Text = text };
        float cached;
        if (measureCache.TryGetValue(key, out cached)) return cached;
        int fs = TextGlyphPx(size);
        font.RequestCharactersInTexture(text, fs, FontStyle.Normal);
        float w = 0f;
        foreach (char ch in text) w += CharAdvance(ch, fs);
        w *= size / fs;
        if (measureCache.Count >= 1024) measureCache.Clear();
        measureCache[key] = w;
        return w;
    }

    // 浮层首次构建前一次性预热本页全部字形：动态字体图集
    // 扩容会触发 Font.textureRebuilt，全部已建 Text 一起
    // 重排（日志：更新日志块#7 后 36ms、块#17 后 85ms，
    // 块脚本本身只 0.3-3ms；缓存重开无新字形则干净）。
    // 内容还没建时先把字形全进图集，图集只重建一次、当时
    // 只有骨架+首页文字；之后每块新增文字无新字形，不再
    // 连带整容器重排。字号口径：StyleText 设 fontSize=size*2，
    // uGUI 动态字体按 pixelsPerUnit（=画布 scaleFactor，本机
    // 2868/956=3）栅格化，图集里实际字形像素=size*2*3。
    // 原预热只按 size*2 请求，进的是小一号字形，构建中段
    // 真字形进图集仍扩容重建（日志：规则预热 308 字形后
    // 仍重建 8 次、更新日志块#11 重建后 65ms）。现按实际
    // 像素预热；大字形集分批（PrewarmGlyphsSteps）免预热
    // 本身一帧栅格化几百个大字形又成尖峰。
    private void PrewarmGlyphs(string text, float size,
        Font target = null)
    {
        var f = target ?? font;
        if (string.IsNullOrEmpty(text) || f == null) return;
        var seen = new HashSet<char>();
        var sb = new System.Text.StringBuilder();
        foreach (char ch in text)
            if (seen.Add(ch)) sb.Append(ch);
        float canvasScale = CanvasScaleFactor();
        int fs = TextGlyphPx(size);
        long preT = FrameLogEnabled ? NowTick() : 0;
        f.RequestCharactersInTexture(sb.ToString(), fs,
            FontStyle.Normal);
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, "字形预热 字号=" + F1(size)
                + " 实际像素=" + fs
                + " 画布缩放=" + F1(canvasScale)
                + " 字形=" + sb.Length + " 耗时="
                + F1(TickMs(preT, NowTick())) + "ms");
    }

    // 大字形集分批预热：每批 48 字形，调用方逐批 yield，
    // 一帧一批（用法：foreach (var _ in Steps) yield return null;）
    private System.Collections.IEnumerable PrewarmGlyphsSteps(
        string text, float size, Font target = null)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        var seen = new HashSet<char>();
        var sb = new System.Text.StringBuilder();
        foreach (char ch in text)
            if (seen.Add(ch)) sb.Append(ch);
        string uniq = sb.ToString();
        for (int i = 0; i < uniq.Length; i += 48)
        {
            int n = Mathf.Min(48, uniq.Length - i);
            PrewarmGlyphs(uniq.Substring(i, n), size, target);
            yield return null;
        }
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
    private readonly System.Text.StringBuilder wrapBuilder =
        new System.Text.StringBuilder();
    private List<string> WrapLines(string text, float size, float maxW)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;
        int fs = TextGlyphPx(size);
        if (font != null)
            font.RequestCharactersInTexture(text, fs,
                FontStyle.Normal);
        // 复用缓冲：折行不重入（不自调用），免每段分配
        var cur = wrapBuilder;
        cur.Length = 0;
        float curW = 0f;
        foreach (char ch in text)
        {
            float cw = font != null
                ? CharAdvance(ch, fs) * size / fs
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
        int fs = TextGlyphPx(size);
        if (font != null)
            font.RequestCharactersInTexture(text, fs,
                FontStyle.Normal);
        float w = 0f;
        int i = 0;
        for (; i < text.Length; i++)
        {
            float cw = font != null
                ? CharAdvance(text[i], fs) * size / fs
                : size * 0.5f;
            if (w + cw + ellW > maxW) break;
            w += cw;
        }
        return text.Substring(0, i) + "…";
    }

    // 左对齐文字：leftX 为文字左边缘（照 Godot _text_left）
    private Text LabelLeft(Transform parent, string text, float size,
        Color color, float leftX, float cy)
    {
        float w = MeasureText(text, size);
        var t = Label(parent, text, size, color, leftX + w / 2f, cy,
            w + 4f, size * 1.5f, TextAnchor.MiddleLeft);
        // 宽已实测，免 Text 内部再折行一遍（重排批省一趟
        // 布局，也防实测略超框时折成两行叠字）
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        return t;
    }

    private Text LabelInLeft(Transform parent, string text, float size,
        Color color, float leftDx, float dy)
    {
        float w = MeasureText(text, size);
        var t = LabelIn(parent, text, size, color, leftDx + w / 2f, dy,
            w + 4f, size * 1.5f, TextAnchor.MiddleLeft);
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        return t;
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
                w / bands + 0.5f, 1.5f,
                WithA(btnStyle == "esport" ? Neon : Gold, a), false);
        }
    }

    // 菱形图（牌背中央菱形/箭头，|x|+|y|<=1）
    private Sprite DiamondSprite()
    {
        if (diamondSprite != null) return diamondSprite;
        const int size = 96;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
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

    // 双风格卡片（设置/许可预览定版）：国风玉绿渐变圆角26
    // +金边0.35；电竞深蓝斜切14+霓虹边+右下紫accent。
    // 芯色同 InfoPanelIn，alpha 0.88-0.92 保证玻璃框上可读
    private Color AccentText()
    {
        return btnStyle == "esport"
            ? new Color(0.55f, 0.95f, 1.0f) : GoldLight;
    }

    private void StyleCard(Transform parent, float cx, float cy,
        float w, float h)
    {
        if (btnStyle == "esport")
        {
            var core = Panel(parent, cx, cy, w, h, Color.white,
                true, false, 14f);
            core.sprite = CutGradSprite(
                WithA(EsportCore, 0.92f),
                WithA(EsportCore, 0.92f), 14f);
            core.type = Image.Type.Sliced;
            var edge = Panel(parent, cx, cy, w, h,
                WithA(Neon, 0.55f), false);
            edge.sprite = CutRingSprite(14f, 1.2f);
            edge.type = Image.Type.Sliced;
            var acc = Panel(parent, cx + w / 2f - 16f,
                cy + h / 2f - 5f, 18f, 2.2f,
                new Color(0.72f, 0.30f, 1.0f, 0.85f), false);
            acc.transform.localRotation =
                Quaternion.Euler(0, 0, 18f);
        }
        else
        {
            float r = Mathf.Min(26f, h / 2f);
            GradPanel(parent, cx, cy, w, h,
                new Color(0.07f, 0.38f, 0.28f, 0.88f),
                new Color(0.02f, 0.20f, 0.15f, 0.92f), r);
            var ring = Panel(parent, cx, cy, w, h,
                new Color(0.95f, 0.75f, 0.35f, 0.35f),
                true, false, r);
            ring.sprite = RoundedRingSprite(r, 1f);
            ring.type = Image.Type.Sliced;
        }
    }

    // 内容坐标版（许可页滚动内容 dx/dy）
    private void StyleCardIn(Transform parent, float dx, float dy,
        float w, float h)
    {
        if (btnStyle == "esport")
        {
            var core = PanelIn(parent, dx, dy, w, h, Color.white,
                true, 14f);
            core.sprite = CutGradSprite(
                WithA(EsportCore, 0.92f),
                WithA(EsportCore, 0.92f), 14f);
            core.type = Image.Type.Sliced;
            var edge = PanelIn(parent, dx, dy, w, h,
                WithA(Neon, 0.55f), false);
            edge.sprite = CutRingSprite(14f, 1.2f);
            edge.type = Image.Type.Sliced;
            var acc = PanelIn(parent, dx + w / 2f - 16f,
                dy + h / 2f - 5f, 18f, 2.2f,
                new Color(0.72f, 0.30f, 1.0f, 0.85f), false);
            acc.transform.localRotation =
                Quaternion.Euler(0, 0, 18f);
        }
        else
        {
            float r = Mathf.Min(26f, h / 2f);
            GradPanelIn(parent, dx, dy, w, h,
                new Color(0.07f, 0.38f, 0.28f, 0.88f),
                new Color(0.02f, 0.20f, 0.15f, 0.92f), r);
            var ring = PanelIn(parent, dx, dy, w, h,
                new Color(0.95f, 0.75f, 0.35f, 0.35f), true, r);
            ring.sprite = RoundedRingSprite(r, 1f);
            ring.type = Image.Type.Sliced;
        }
    }

    // 设置行卡片底（双风格，见 StyleCard）
    private void GlassRow(Transform parent, float cx, float cy, float w,
        float h)
    {
        StyleCard(parent, cx, cy, w, h);
    }

    // 设置行金圈图标（照 Godot _settings_icon：r16 金圈 + 15 图标）
    private void SettingsIcon(Transform parent, float cx, float cy,
        string kind)
    {
        bool esport = btnStyle == "esport";
        var fill = Panel(parent, cx, cy, 32f, 32f,
            WithA(esport ? Neon : Gold, 0.16f), true, false, 16f);
        fill.sprite = circleSprite;
        var ring = Panel(parent, cx, cy, 33f, 33f,
            WithA(esport ? Neon : Gold, 0.45f), false);
        ring.sprite = RingSprite(31f / 33f);
        ring.type = Image.Type.Simple;
        var holder = new GameObject("IconHolder", typeof(RectTransform));
        holder.transform.SetParent(parent, false);
        Place(holder, cx, cy, 15f, 15f);
        IconIn(holder.transform, kind, 0, 0, 15f, AccentText());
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
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, "滚动视口 内容高="
                + F1(contentH) + " 视口高=" + F1(h)
                + " 高度构建前固定无布局组");
        return contentGo.transform;
    }

    private Sprite MakeCircleSprite()
    {
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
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

    // 软边径向渐变精灵（照试玩 CSS radial-gradient+blur）：
    // 中心不透明、边缘平滑归零。特效火球/云团/光带/烟/火焰
    // 粒子全用它；硬边圆盘叠出来是实心黑盘/大红椭圆，
    // 与试玩完全对不上（2026-12-27 Hayden 录屏）。
    private Sprite MakeSoftSprite()
    {
        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = Px128;
        float r = size / 2f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x - r + 0.5f) / r;
            float dy = (y - r + 0.5f) / r;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float a = Mathf.Clamp01(1f - d * d);
            a = a * a * (3f - 2f * a);
            px[y * size + x] = new Color(1f, 1f, 1f, a);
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
        // 2 倍超采样保清晰，字号档位归并减图集份数（见
        // TextBucket），按挂载层选分图集字体
        t.font = FontFor(t.transform.parent, text);
        RequestGlyphs(t.font, text, size);
        t.text = text;
        t.fontSize = TextFontSize(size);
        t.color = color;
        t.alignment = align;
        t.fontStyle = FontStyle.Normal;
        var rt = t.GetComponent<RectTransform>();
        float inv = 1f / TextBaseScale(size);
        rt.sizeDelta = new Vector2(rt.sizeDelta.x * inv,
            rt.sizeDelta.y * inv);
        float bs = TextBaseScale(size);
        t.transform.localScale = new Vector3(bs, bs, 1f);
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        // 全游戏文案无富文本标签，关掉免每标签重排时解析，
        // 玩家名含 <> 也不会被当标签吞掉
        t.supportRichText = false;
        t.raycastTarget = false;
        return t;
    }

    // 按压隔离内层：独立子画布（无射线器，命中仍走根节点原
    // 画布的透明图，浮层遮罩照常挡住下层钮）；alphaMul 的
    // CanvasGroup 必须与子画布同体，父级 CanvasGroup 的 alpha
    // 不进子画布（peek 隐藏操作组另在 ApplyPeekLayerAlpha
    // 逐钮套 VisualGroup，见 Main.Input.cs）。
    private Transform MakePressVisual(GameObject go, float w, float h,
        float alphaMul, out CanvasGroup group)
    {
        var visualGo = new GameObject("PressVisual",
            typeof(RectTransform), typeof(Canvas));
        visualGo.transform.SetParent(go.transform, false);
        PlaceIn(visualGo, 0, 0, w, h);
        group = null;
        if (alphaMul < 0.999f)
        {
            group = visualGo.AddComponent<CanvasGroup>();
            group.alpha = alphaMul;
            group.blocksRaycasts = false;
            group.interactable = false;
        }
        return visualGo.transform;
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
        bool clickableWhenDim = false, bool raycast = true,
        bool isolatePress = false, string forceStyle = null)
    {
        // forceStyle：设置页风格段预览各自风格（国风段与
        // 「重新检查」同款金边/内线/四角环，电竞段霓虹斜切）
        bool esport = (forceStyle ?? btnStyle) == "esport";
        var go = new GameObject("Btn", typeof(RectTransform), typeof(Image),
            typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        // 按压隔离（对局内钮+首页钮）：根节点只留透明命中图
        // 留在原画布（射线层序/浮层遮挡/禁用态与原来逐项
        // 一致），全部视觉进内层子画布，PressScale 只缩放
        // 内层——按下/抬起只重排本钮十余图形，不再标脏根
        // 画布 75-110 / 操作组约 45 / 首页静态约 130 图形。
        // 浮层/滚动列表钮仍不隔离：子画布会断 CanvasGroup
        // 淡入与 Mask 裁切；首页钮的入场淡入由 homeEnterGroups
        // 同步（见字段注释），图标/文字挂 lastBtnVisual。
        Transform visual = go.transform;
        CanvasGroup visualGroup = null;
        Image border;
        if (isolatePress)
        {
            visual = MakePressVisual(go, w, h, alphaMul,
                out visualGroup);
            var hit = go.GetComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0f);
            hit.raycastTarget = raycast;
            var borderGo = new GameObject("Border",
                typeof(RectTransform), typeof(Image));
            borderGo.transform.SetParent(visual, false);
            PlaceIn(borderGo, 0, 0, w, h);
            border = borderGo.GetComponent<Image>();
            border.raycastTarget = false;
        }
        else
        {
            border = go.GetComponent<Image>();
            border.raycastTarget = raycast;
        }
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
        var sh = PanelIn(visual, 0, 3f, w, h,
            esport && prominent ? new Color(0.72f, 0.30f, 1.0f, 0.26f)
                : new Color(0f, 0f, 0f, 0.45f), true, 10f);
        if (esport)
        {
            sh.sprite = cutSprite;
            sh.type = Image.Type.Sliced;
            sh.pixelsPerUnitMultiplier = 14f / cut;
        }
        // 隔离时边框是内层首个子件，阴影创建序在其后与原
        // 「根图先画、阴影子件后画」深度序一致，不再置首
        if (!isolatePress) sh.transform.SetAsFirstSibling();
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
        var inner = GradPanelIn(visual, 0, 0, w - inset * 2f, h - inset * 2f,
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
            PanelIn(visual, 0, -lh / 2f, lw, 1f, lineCol, false);
            PanelIn(visual, 0, lh / 2f, lw, 1f, lineCol, false);
            PanelIn(visual, -lw / 2f, 0, 1f, lh, lineCol, false);
            PanelIn(visual, lw / 2f, 0, 1f, lh, lineCol, false);
            var cc = new Color(0.98f, 0.82f, 0.45f, dim ? 0.4f : 0.9f);
            foreach (var cpos in new[] {
                new Vector2(-w / 2f + 9f, -h / 2f + 9f),
                new Vector2(w / 2f - 9f, -h / 2f + 9f),
                new Vector2(-w / 2f + 9f, h / 2f - 9f),
                new Vector2(w / 2f - 9f, h / 2f - 9f) })
            {
                var ring = PanelIn(visual, cpos.x, cpos.y, 9f, 9f, cc, false);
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
            var acc = PanelIn(visual, (ax1 + ax2) / 2f,
                (ay1 + ay2) / 2f, alen, 2.2f, edge, false);
            acc.transform.localRotation = Quaternion.Euler(0, 0,
                Mathf.Atan2(-(ay2 - ay1), ax2 - ax1) * Mathf.Rad2Deg);
        }
        Color fg = prominent
            ? (esport ? Color.white : new Color(1.0f, 0.93f, 0.78f))
            : forceStyle != null
                ? (esport ? new Color(0.75f, 0.95f, 1.0f)
                    : GoldLight)
                : StyleFg();
        if (dim || !enabled) fg = WithA(fg, 0.45f);
        float textDx = 0f;
        if (!string.IsNullOrEmpty(icon))
        {
            IconIn(visual, icon,
                float.IsNaN(iconDx) ? -w / 2f + 32f : iconDx, 0f,
                iconSize > 0f ? iconSize : Mathf.Min(27f, h * 0.5f), fg);
            textDx = float.IsNaN(textDxOverride) ? 16f : textDxOverride;
        }
        if (!string.IsNullOrEmpty(label))
            LabelIn(visual, label, fontSize, fg, textDx, 0,
                w - 8f - (icon != null ? 32f : 0f), h - 4f);
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = border;
        btn.transition = Selectable.Transition.None;
        btn.interactable = enabled && (!dim || clickableWhenDim);
        if (onClick != null) btn.onClick.AddListener(
                () => LogButtonClick(
                    string.IsNullOrEmpty(label)
                        ? (icon ?? "钮") : label, onClick));
        if (alphaMul < 0.999f && !isolatePress)
            go.AddComponent<CanvasGroup>().alpha = alphaMul;
        var press = go.AddComponent<PressScale>();
        press.Scale = 0.96f;
        press.BaseAlpha = alphaMul;
        if (isolatePress)
        {
            press.Target = visual;
            press.VisualGroup = visualGroup;
        }
        lastBtnVisual = visual;
        return btn;
    }

    // 首页隔离钮登记入场淡入组：视觉子画布自带 CanvasGroup，
    // 入场期间 alpha 跟 homeCanvasGroup 同步（UpdateExtras），
    // 其余时间 alpha=1 与原来一致。返回视觉层供挂图标/文字。
    private Transform RegisterHomeBtnVisual()
    {
        var visual = lastBtnVisual;
        if (visual != null)
        {
            var group = visual.GetComponent<CanvasGroup>();
            if (group == null)
            {
                group = visual.gameObject.AddComponent<CanvasGroup>();
                group.blocksRaycasts = false;
                group.interactable = false;
            }
            // 入场淡入中途新建（右上钮补挂）先对齐当前进度，
            // 不闪一帧全不透明
            if (homeEnterT < 1f && homeCanvasGroup != null)
                group.alpha = homeCanvasGroup.alpha;
            homeEnterGroups.Add(group);
        }
        return visual;
    }

    // NavyGold 按钮（照 Godot _navy_gold_btn，固定深蓝/金不跟随风格）：
    // 规则/联机/公告用。prominent=金渐变深字，普通=深蓝渐变金亮字
    private Button NavyBtn(Transform parent, string label, float cx, float cy,
        float w, float h, bool prominent, float fontSize, Action onClick,
        bool enabled = true, string icon = null,
        bool isolatePress = false)
    {
        var go = new GameObject("NavyBtn", typeof(RectTransform), typeof(Image),
            typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        Transform visual = go.transform;
        CanvasGroup visualGroup = null;
        Image border;
        if (isolatePress)
        {
            visual = MakePressVisual(go, w, h, 1f, out visualGroup);
            var hit = go.GetComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0f);
            hit.raycastTarget = true;
            var borderGo = new GameObject("Border",
                typeof(RectTransform), typeof(Image));
            borderGo.transform.SetParent(visual, false);
            PlaceIn(borderGo, 0, 0, w, h);
            border = borderGo.GetComponent<Image>();
            border.raycastTarget = false;
        }
        else
            border = go.GetComponent<Image>();
        border.sprite = RoundedSprite(Mathf.Min(10f, h / 2f));
        border.type = Image.Type.Sliced;
        border.color = enabled ? Gold : new Color(0.35f, 0.38f, 0.43f, 0.7f);
        var sh = PanelIn(visual, 0, 2f, w, h,
            new Color(0f, 0f, 0f, 0.45f), true, 10f);
        if (!isolatePress) sh.transform.SetAsFirstSibling();
        Color top = !enabled ? new Color(0.13f, 0.15f, 0.19f)
            : prominent ? GoldLight : NavyLight;
        Color bot = !enabled ? new Color(0.08f, 0.09f, 0.12f)
            : prominent ? GoldDark : Navy;
        GradPanelIn(visual, 0, 0, w - 2.4f, h - 2.4f, top, bot, 9f);
        Color fg = prominent ? new Color(0.25f, 0.15f, 0f) : GoldLight;
        if (!enabled) fg = WithA(Cream, 0.45f);
        float textDx = 0f;
        if (!string.IsNullOrEmpty(icon))
        {
            IconIn(visual, icon, -w / 2f + 28f, 0f,
                Mathf.Min(22f, h * 0.48f), fg);
            textDx = 14f;
        }
        if (!string.IsNullOrEmpty(label))
            LabelIn(visual, label, fontSize, fg, textDx, 0,
                w - 8f - (icon != null ? 28f : 0f), h - 4f);
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = border;
        btn.transition = Selectable.Transition.None;
        btn.interactable = enabled;
        if (onClick != null) btn.onClick.AddListener(
                () => LogButtonClick(
                    string.IsNullOrEmpty(label)
                        ? (icon ?? "钮") : label, onClick));
        var press = go.AddComponent<PressScale>();
        press.Scale = 0.94f;
        if (isolatePress)
        {
            press.Target = visual;
            press.VisualGroup = visualGroup;
        }
        lastBtnVisual = visual;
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
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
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
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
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
        var px = size == 256 ? Px256 : size == 96 ? Px96 : Px128;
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
        Action onClick, string icon = null, bool isolatePress = false)
    {
        var go = new GameObject("CircleBtn", typeof(RectTransform),
            typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, diameter, diameter);
        Transform visual = go.transform;
        CanvasGroup visualGroup = null;
        Image img;
        if (isolatePress)
        {
            visual = MakePressVisual(go, diameter, diameter, 1f,
                out visualGroup);
            var hit = go.GetComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0f);
            hit.raycastTarget = true;
            var ringGo = new GameObject("Border",
                typeof(RectTransform), typeof(Image));
            ringGo.transform.SetParent(visual, false);
            PlaceIn(ringGo, 0, 0, diameter, diameter);
            img = ringGo.GetComponent<Image>();
            img.raycastTarget = false;
        }
        else
            img = go.GetComponent<Image>();
        img.sprite = circleSprite;
        img.color = ring;
        // 阴影
        var sh = PanelIn(visual, 0, 2f, diameter, diameter,
            new Color(0f, 0f, 0f, 0.40f), true, diameter / 2f);
        sh.sprite = circleSprite;
        if (!isolatePress) sh.transform.SetAsFirstSibling();
        var innerGo = new GameObject("Core", typeof(RectTransform), typeof(Image));
        innerGo.transform.SetParent(visual, false);
        PlaceIn(innerGo, 0, 0, diameter - 6f, diameter - 6f);
        var inner = innerGo.GetComponent<Image>();
        inner.sprite = circleSprite;
        inner.color = core;
        inner.raycastTarget = false;
        if (!string.IsNullOrEmpty(icon))
            IconIn(visual, icon, 0, 0, diameter * 0.44f, fg);
        else if (!string.IsNullOrEmpty(label))
            LabelIn(visual, label, fontSize, fg, 0, 0, diameter, diameter);
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        if (onClick != null) btn.onClick.AddListener(
                () => LogButtonClick(
                    string.IsNullOrEmpty(label)
                        ? (icon ?? "钮") : label, onClick));
        var press = go.AddComponent<PressScale>();
        press.Scale = 0.94f;
        if (isolatePress)
        {
            press.Target = visual;
            press.VisualGroup = visualGroup;
        }
        return btn;
    }

    // 透明扩大命中区（视觉不变，照 Godot 按钮 rect 命中）
    private void HitButton(Transform parent, float cx, float cy,
        float w, float h, Action onClick,
        Transform pressTarget = null, float pressScale = 0.94f)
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
        if (onClick != null) btn.onClick.AddListener(
                () => LogButtonClick("命中区", onClick));
        // 命中区盖在视觉钮之上时（右上四钮/表情图），原视觉钮
        // 的 PressScale 永远收不到按下（同级兄弟非父子）；把
        // 按压反馈挂到命中区、缩放隔离的视觉层，反馈才真生效
        if (pressTarget != null)
        {
            var press = go.AddComponent<PressScale>();
            press.Scale = pressScale;
            press.Target = pressTarget;
        }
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
        float diameter, bool highlight, BadgeView view = null)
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
            if (view != null)
            {
                view.AvatarRaw = raw;
                view.AvatarInnerRt =
                    rawGo.GetComponent<RectTransform>();
            }
        }
        else
        {
            var fill = PanelIn(maskGo.transform, 0, 0, diameter,
                diameter, NavyLight);
            if (view != null)
                view.AvatarInnerRt =
                    fill.GetComponent<RectTransform>();
        }
        if (view != null)
        {
            view.AvatarRing = ring;
            view.AvatarMaskRt = maskGo.GetComponent<RectTransform>();
        }
    }

    // Toast 骨架建齐（双风格全件，层序同原新建顺序）：
    // 启动预建步 43 先建，ShowToast 首用时自检补建；
    // 外部销毁任一件整骨架重建，不显残缺
    private void EnsureToastSkeleton()
    {
        if (toastGlow != null && toastShadow != null
            && toastEdge != null && toastCore != null
            && toastRing != null && toastDotGlow != null
            && toastDot != null && toastText != null
            && toastGlow.transform.parent == toastRoot.transform)
            return;
        Clear(toastRoot.transform);
        toastGlow = PanelIn(toastRoot.transform, 0, 0, 210f, 50f,
            WithA(Neon, 0.28f), true, 14f);
        toastShadow = PanelIn(toastRoot.transform, 0, 4f, 200f, 40f,
            new Color(0f, 0f, 0f, 0.50f), true, 20f);
        toastEdge = GradPanelIn(toastRoot.transform, 0, 0, 200f, 40f,
            GoldLight, GoldDark, 20f);
        toastCore = GradPanelIn(toastRoot.transform, 0, 0, 197f, 37f,
            new Color(0.07f, 0.38f, 0.28f, 0.94f),
            new Color(0.02f, 0.20f, 0.15f, 0.95f), 18.5f);
        toastRing = PanelIn(toastRoot.transform, 0, 0, 191f, 31f,
            new Color(0.98f, 0.82f, 0.45f, 0.40f), true, 15.5f);
        toastDotGlow = PanelIn(toastRoot.transform, 0, 0, 15f, 15f,
            WithA(Neon, 0.35f), false);
        toastDotGlow.sprite = circleSprite;
        toastDot = PanelIn(toastRoot.transform, 0, 0, 8f, 8f,
            GoldLight, false);
        toastDot.sprite = circleSprite;
        toastText = LabelIn(toastRoot.transform, "", 15f, GoldLight,
            8f, 0, 156f, 34f);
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
        // 骨架常驻复用：只原地改矩形/贴图/颜色/显隐，
        // 几何与配色逐项同原 Clear+新建画法
        EnsureToastSkeleton();
        if (esport)
        {
            // 发光层 + 阴影 + 霓虹切角边 + 深色芯
            SetActiveIfChanged(toastGlow.gameObject, true);
            SetRectIn(toastGlow.rectTransform, 0, 0,
                w + 10f, h + 10f);
            toastGlow.sprite = cutSprite;
            toastGlow.type = Image.Type.Sliced;
            SetGraphicColor(toastGlow, WithA(Neon, 0.28f));
            SetRectIn(toastShadow.rectTransform, 0, 4f, w, h);
            toastShadow.sprite = cutSprite;
            toastShadow.type = Image.Type.Sliced;
            SetGraphicColor(toastShadow,
                new Color(0f, 0f, 0f, 0.55f));
            SetRectIn(toastEdge.rectTransform, 0, 0, w, h);
            toastEdge.sprite = cutSprite;
            toastEdge.type = Image.Type.Sliced;
            SetGraphicColor(toastEdge, Neon);
            SetRectIn(toastCore.rectTransform, 0, 0,
                w - 3f, h - 3f);
            toastCore.sprite = cutSprite;
            toastCore.type = Image.Type.Sliced;
            SetGraphicColor(toastCore, WithA(EsportCore, 0.94f));
            SetActiveIfChanged(toastRing.gameObject, false);
        }
        else
        {
            // 阴影 + 金渐变胶囊边 + 玉绿渐变芯 + 内细金线
            float rad = Mathf.Min(h / 2f, 20f); // 多行时不超圆
            SetActiveIfChanged(toastGlow.gameObject, false);
            SetRectIn(toastShadow.rectTransform, 0, 4f, w, h);
            toastShadow.sprite = RoundedSprite(rad);
            toastShadow.type = Image.Type.Sliced;
            SetGraphicColor(toastShadow,
                new Color(0f, 0f, 0f, 0.50f));
            SetRectIn(toastEdge.rectTransform, 0, 0, w, h);
            toastEdge.sprite = GradRoundedSprite(
                GoldLight, GoldDark, rad);
            toastEdge.type = Image.Type.Sliced;
            SetGraphicColor(toastEdge, Color.white);
            SetRectIn(toastCore.rectTransform, 0, 0,
                w - 3f, h - 3f);
            toastCore.sprite = GradRoundedSprite(
                new Color(0.07f, 0.38f, 0.28f, 0.94f),
                new Color(0.02f, 0.20f, 0.15f, 0.95f),
                Mathf.Min((h - 3f) / 2f, 18.5f));
            toastCore.type = Image.Type.Sliced;
            SetGraphicColor(toastCore, Color.white);
            SetActiveIfChanged(toastRing.gameObject, true);
            SetRectIn(toastRing.rectTransform, 0, 0,
                w - 9f, h - 9f);
            toastRing.sprite = RoundedRingSprite(
                Mathf.Min((h - 9f) / 2f, 15.5f), 1f);
            toastRing.type = Image.Type.Sliced;
            SetGraphicColor(toastRing,
                new Color(0.98f, 0.82f, 0.45f, 0.40f));
        }
        // 状态圆点（电竞带发光底）
        float dotX = Mathf.Max(-textW / 2f - 4f, -w / 2f + 18f);
        SetActiveIfChanged(toastDotGlow.gameObject, esport);
        if (esport)
        {
            SetRectIn(toastDotGlow.rectTransform, dotX, 0,
                15f, 15f);
            toastDotGlow.sprite = circleSprite;
            toastDotGlow.type = Image.Type.Simple;
            SetGraphicColor(toastDotGlow, WithA(Neon, 0.35f));
        }
        SetRectIn(toastDot.rectTransform, dotX, 0, 8f, 8f);
        toastDot.sprite = circleSprite;
        toastDot.type = Image.Type.Simple;
        SetGraphicColor(toastDot, esport ? Neon : GoldLight);
        ResetLabelIn(toastText, shown, 15f,
            esport ? new Color(0.87f, 0.96f, 1.0f) : GoldLight,
            8f, 0, w - 44f, h - 6f);
        toastRoot.transform.localScale = new Vector3(0.96f, 0.96f, 1f);
        if (toastGroup != null) toastGroup.alpha = 0f;
        toastRoot.SetActive(true);
        toastShownAt = time;
        toastSettled = false;
        toastUntil = time + 1.5f;
    }

    // ------------------------------------------------------------ 牌面
    // 经典造型全套整图（card_<花色>_<点数>，角标两角、数字牌
    // 图案数量与点数一致，J/Q/K 经典双头人物，大小王同人物
    // 大王红黑、小王黑白、两角竖排 JOKER）；级牌/逢人配角标
    // 仍叠加在图上。图缺失时回退旧程序画法。
    private static string CardTexName(Card card)
    {
        if (card.Rank == "大王") return "joker_big";
        if (card.Rank == "小王") return "joker_small";
        string s = card.Suit == "♠" ? "s" : card.Suit == "♥" ? "h"
            : card.Suit == "♣" ? "c" : card.Suit == "♦" ? "d" : "";
        return s.Length == 0 ? "" : "card_" + s + "_" + card.Rank;
    }
    private GameObject CardView(Transform parent, Card card, float cx, float cy,
        float cw, bool selected, bool dimmed, Action onClick = null,
        bool showBadge = true, bool borderless = false)
    {
        float ch = cw * 1.42f;
        float radius = Mathf.Max(4f, cw * 0.12f);
        var go = new GameObject("Card", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, cw, ch);
        var border = go.GetComponent<Image>();
        border.sprite = RoundedSprite(radius);
        border.type = Image.Type.Sliced;
        // 描边：选中 2.4 金 / 普通 0.8 金褐 alpha0.38（根图露边即描边）
        float inset = borderless ? 0f : selected ? 2.4f : 0.8f;
        border.color = borderless ? Color.clear : selected ? Gold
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
            selected && !borderless ? WithA(Gold, 0.65f) : WithA(NavyDeep, 0.35f),
            true, radius);
        shadow.gameObject.name = "CardShadow";
        shadow.transform.SetAsFirstSibling();

        bool joker = card.Rank == "大王" || card.Rank == "小王";
        string texName = CardTexName(card);
        var cardTex = texName.Length > 0 ? Tex(texName) : null;
        if (cardTex != null)
        {
            var tex = cardTex;
            {
                // 圆角裁切（Mask）+ 整图全幅映射：牌图 480×680
                // 与牌面框 1:1.42 比例基本一致（480/680≈0.706，
                // 1/1.42≈0.704），全幅 uv 不拉伸。不能按
                // tex.width/height 算居中裁切：非 2 的幂贴图导入
                // 时会被引擎缩放（如 512×512），算出的比例是假
                // 的，会把左右角标裁掉（手牌/漂浮牌实机已现）。
                float iw = cw - inset * 2f, ih = ch - inset * 2f;
                var maskGo = new GameObject("CardFace",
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
                raw.uvRect = new Rect(0f, 0f, 1f, 1f);
                if (dimmed) raw.color = new Color(0.84f, 0.84f, 0.87f);
            }
            if (!joker) DrawLevelBadge(go, card, cw, ch, showBadge);
            return go;
        }

        // 渐变白面（上白下米，dimmed 上灰下深灰）
        var face = GradPanelIn(go.transform, 0, 0, cw - inset * 2f, ch - inset * 2f,
            dimmed ? new Color(0.82f, 0.82f, 0.84f) : Color.white,
            dimmed ? new Color(0.70f, 0.70f, 0.72f)
                : new Color(0.96f, 0.94f, 0.88f),
            Mathf.Max(2f, radius - inset));
        face.gameObject.name = "CardFace";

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

        DrawLevelBadge(go, card, cw, ch, showBadge);
        return go;
    }

    // 级牌/逢人配角标（金渐变 + 金褐描边，字号 0.20w，58 宽时 11.6）
    private void DrawLevelBadge(GameObject go, Card card, float cw,
        float ch, bool showBadge)
    {
        if (!showBadge || card.Rank != GuandanEngine.RankText(roundLevel))
            return;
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

    // 牌背：白边框 + 亮宝蓝面板 + 金菱形（main.gd _draw_card_back）
    private GameObject CardBack(Transform parent, float cx, float cy, float cw)
    {
        float ch = cw * 1.42f;
        float radius = Mathf.Max(3f, cw * 0.12f);
        var go = new GameObject("CardBack", typeof(RectTransform), typeof(Image));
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
        // 经典红牌背整图（缺图回退下面旧程序画法）
        var backTex = Tex("card_back");
        if (backTex != null)
        {
            float bw2 = cw - 2.8f, bh2 = ch - 2.8f;
            var maskGo = new GameObject("CardBackFace",
                typeof(RectTransform), typeof(Image), typeof(Mask));
            maskGo.transform.SetParent(go.transform, false);
            PlaceIn(maskGo, 0, 0, bw2, bh2);
            var maskImg = maskGo.GetComponent<Image>();
            maskImg.sprite = RoundedSprite(Mathf.Max(2f, radius - 1.4f));
            maskImg.type = Image.Type.Sliced;
            maskImg.raycastTarget = false;
            maskGo.GetComponent<Mask>().showMaskGraphic = false;
            var rawGo = new GameObject("Back", typeof(RectTransform),
                typeof(RawImage));
            rawGo.transform.SetParent(maskGo.transform, false);
            PlaceIn(rawGo, 0, 0, bw2, bh2);
            var raw = rawGo.GetComponent<RawImage>();
            raw.texture = backTex;
            raw.raycastTarget = false;
            return go;
        }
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
    private RawImage homeArtwork;
    private Vector2 artworkSize;
    private void FitHomeArt()
    {
        if(homeArtwork==null || canvasRt==null)return;
        Vector2 size=canvasRt.rect.size;
        if(size==artworkSize || size.y<1f || size.x<1f)return;
        artworkSize=size;
        // Cover the canvas, keeping the portrait in the left quarter.
        float ratio=(size.x/size.y)/(W/H);
        homeArtwork.uvRect=ratio<1f ? new Rect(.028f*(1-ratio),0,ratio,1)
            : new Rect(0,.5f*(1-1/ratio),1,1/ratio);
    }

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
        // 首页静态子树签名：风格/安全区/背景图/网页版任一
        // 变化才重建静态件，其余 BuildHome（退出对局回首页、
        // 联机回大厅等）只显隐复用。背景图同一次运行不变，
        // 安全区翻转与换风格走重建，画面逐项与原一致。
        string homeSig = HomeStaticSig();
        bool reuseHome = homeBgLayer != null &&
            homeStaticLayer != null &&
            homeBgLayer.parent == homeLayer &&
            homeStaticLayer.parent == homeLayer &&
            homeStaticSig == homeSig &&
            ActiveChildCount(homeBgLayer) > 0 &&
            ActiveChildCount(homeStaticLayer) > 0;
        // 保层：雪层(300片)/粒子层/漂浮牌/右上钮跨 BuildHome
        // 复用。原先 Clear(homeLayer) 全销毁，回首页后
        // EnsureHomeFxLayers 同步重建 300 雪花+漂浮牌重建，
        // 点规则/设置正好排在重活后面体感卡住（日志回首页
        // 帧 28/25ms、处理只 0.6-2.4ms）。先摘到画布根，
        // Clear 后挂回；复用路径不 Clear，只校层序。
        var keepSnow = extrasSnowLayer;
        var keepParticles = extrasParticleLayer;
        // 右上钮只在风格/安全区签名未变时保层，变了让
        // Clear 销毁、EnsureHomeTopButtons 按新签名重建
        var keepTop = homeTopSig == btnStyle + "|" +
            Mathf.RoundToInt(safeM * 2f) ? homeTopRoot : null;
        var keepFloats = new List<GameObject>();
        // 复用路径不摘挂保层件：摘到画布根再挂回会让雪300/
        // 粒子/漂浮整层层级标脏，回首页首帧整页重排（32ms
        // 大头）。只有静态重建（Clear）时才摘挂躲销毁。
        if (!reuseHome)
        {
            if (keepSnow != null && keepSnow.parent == homeLayer)
                keepSnow.SetParent(canvasRt, false);
            if (keepParticles != null
                && keepParticles.parent == homeLayer)
                keepParticles.SetParent(canvasRt, false);
            if (keepTop != null
                && keepTop.transform.parent == homeLayer)
                keepTop.transform.SetParent(canvasRt, false);
            foreach (var rt in floatCards)
                if (rt != null && rt.parent == homeLayer)
                {
                    keepFloats.Add(rt.gameObject);
                    rt.SetParent(canvasRt, false);
                }
            Clear(homeLayer);
            homeBgLayer = MakeLayer(homeLayer, "HomeBg");
            if (keepSnow != null)
                keepSnow.SetParent(homeLayer, false);
            homeStaticLayer = MakeLayer(homeLayer, "HomeStatic");
            homeStaticSig = homeSig;
            if (keepParticles != null)
                keepParticles.SetParent(homeLayer, false);
        }
        else
        {
            foreach (var rt in floatCards)
                if (rt != null && rt.parent == homeLayer)
                    keepFloats.Add(rt.gameObject);
        }
        preservedFloats = keepFloats;
        fxCheckT = 0f; // 下一帧 EnsureHomeFxLayers 校正雪/粒子层序
        // 回首页首帧已要整页画布启用重排，雪/漂浮/粒子步进
        // 累积清零错到下一帧，不与首帧重排叠加（慢一帧恢复
        // 飘动肉眼无差）；立刻点钮时按压帧也不背环境动画重排
        snowAccum = 0f;
        floatAccum = 1f / 120f; // 与雪 tick 错相半帧
        goldAccum = 0f;
        SetActiveIfChanged(homeLayer.gameObject, true);
        SetActiveIfChanged(tableLayer.gameObject, false);
        // 回首页保险：入场组不许残留半透明/不可点，漂浮牌
        // 按压残留逐张复位（隐藏期间抬起事件收不到）
        if (homeCanvasGroup != null)
        {
            if (homeCanvasGroup.alpha != 1f)
                homeCanvasGroup.alpha = 1f;
            if (!homeCanvasGroup.interactable)
                homeCanvasGroup.interactable = true;
            if (!homeCanvasGroup.blocksRaycasts)
                homeCanvasGroup.blocksRaycasts = true;
        }
        foreach (var rt in floatCards)
        {
            if (rt == null) continue;
            var drag = rt.GetComponent<FloatCardDrag>();
            if (drag != null) drag.ResetPress();
        }
        floatCards.Clear();
        // floatVel 保留（速度不重置）；首次初始化时在下方填充

        if (!reuseHome)
        {
        // 静态件重建：旧隔离钮视觉组随 Clear 销毁，只剔除
        // 已失效登记，下方各钮重新登记；右上钮保层时其组
        // 保留，入场淡入中途重建也不丢同步
        homeEnterGroups.RemoveAll(g => g == null);

        string[] homeBgs = { "HomeBg1", "HomeBg2", "HomeBg4" };
        var bgTex = Tex(homeBgs[Mathf.Clamp(homeBgIdx, 0, 2)]);
        if (bgTex != null)
        {
            homeArtwork=TexImage(homeBgLayer,bgTex,W/2,H/2,W,H,false);
            Full(homeArtwork.gameObject);
            artworkSize=Vector2.zero;
            FitHomeArt();
        }
        else
            GradPanel(homeBgLayer, W / 2f, H / 2f, W, H, NavyLight, NavyDeep, 0f);

        var homeStaticSteps =
            BuildHomeStaticSteps(homeStaticLayer);
        while (homeStaticSteps.MoveNext()) { }

        } // !reuseHome 静态件构建结束（复用时整段跳过）

        // 9 张漂浮牌（层序在首页静态按钮之下：从按钮后飘过、
        // 不吃按钮点按，空白区照常可拖；统一宽，固定相对坐标
        // 避人脸/按钮区，照 Godot _init_float_cards；只初始化一次）
        {
            float cw = Mathf.Clamp(SafeW*.05f,38f,48f);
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
                    float spd = 18f + (float)rng.NextDouble() * 14f;
                    floatVel.Add(new Vector2(Mathf.Cos(ang) * spd,
                        Mathf.Sin(ang) * spd));
                }
                floatInit = true;
            }
            if (preservedFloats != null && preservedFloats.Count == 9
                && !first)
            {
                // 复用保层漂浮牌：挂回静态按钮之下，位置角度原样
                foreach (var go in preservedFloats)
                {
                    // 复用路径同父级不摘挂：SetParent 同值也
                    // 标脏层级，9张牌逐张触发整页重排
                    if (go.transform.parent != homeLayer)
                        go.transform.SetParent(homeLayer, false);
                    SetActiveIfChanged(go, true);
                    floatCards.Add(
                        go.GetComponent<RectTransform>());
                }
                preservedFloats = null;
            }
            else
            {
            if (preservedFloats != null)
            {
                foreach (var go in preservedFloats)
                    if (go != null) Destroy(go);
                preservedFloats = null;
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
                var go = CardView(homeLayer, card, cx, cy, cw, false, false,
                    null, false);
                go.GetComponent<Image>().raycastTarget = true;
                // 每张漂浮牌独立子画布：每帧移动只重排本牌，
                // 不连带首页根画布（标题/按钮）全量重排；
                // 带守卫射线器保拖动与第二指拦截
                go.AddComponent<Canvas>();
                go.AddComponent<GuandanGuardRaycaster>();
                go.AddComponent<CanvasGroup>().alpha=.7f;
                var drag = go.AddComponent<FloatCardDrag>();
                drag.Main = this;
                go.transform.localRotation = Quaternion.Euler(0f, 0f, rotZ);
                floatCards.Add(go.GetComponent<RectTransform>());
            }
            }
        }
        // 右上钮保层挂回最上层（风格/安全区变化时
        // EnsureHomeTopButtons 按签名自行重建）
        if (keepTop != null)
        {
            if (keepTop.transform.parent != homeLayer)
                keepTop.transform.SetParent(homeLayer, false);
            SetActiveIfChanged(keepTop, true);
        }
        // 层序逐项校正：背景 < 雪 < 粒子 < 漂浮牌 < 静态件
        // （标题/模式卡/规则设置钮）< 右上钮。漂浮牌原在静态
        // 件之上，飘到规则/设置钮上就吃掉点按（回首页点不开
        // 根因）；降到静态件之下后从按钮后飘过，空白区照常
        // 可拖。复用路径摘挂后不靠下一帧才校正。
        int order = 0;
        // 层序已对不写：SetSiblingIndex 同值也标脏层级
        System.Action<Transform> setOrder = t =>
        {
            if (t.GetSiblingIndex() != order)
                t.SetSiblingIndex(order);
            order++;
        };
        // 不再分帧显：19:08版先藏雪/粒子/漂浮再逐帧
        // 激活，每激活一层整层画布重排一帧，回首页连串
        // 30/21/24/24ms（19:21日志）。全部首帧同显，
        // 只付一次重排；隐藏浮层真关画布后常驻提交已
        // 大减，首帧有余量
        homeRevealStep = -1;
        if (keepSnow != null)
            SetActiveIfChanged(keepSnow.gameObject, true);
        if (keepParticles != null)
            SetActiveIfChanged(keepParticles.gameObject, true);
        foreach (var rt in floatCards)
            if (rt != null)
                SetActiveIfChanged(rt.gameObject, true);
        // 层序与 EnsureHomeFxLayers 稳态一致（粒子紧贴
        // 漂浮牌之下），免回首页下一帧它再挪粒子层标脏
        setOrder(homeBgLayer);
        if (keepSnow != null && keepSnow.parent == homeLayer)
            setOrder(keepSnow);
        if (keepParticles != null &&
            keepParticles.parent == homeLayer)
            setOrder(keepParticles);
        foreach (var rt in floatCards)
            if (rt != null && rt.parent == homeLayer)
                setOrder(rt);
        setOrder(homeStaticLayer);
        if (keepTop != null && keepTop.transform.parent == homeLayer)
            setOrder(keepTop.transform);
    }

    // 拖动漂浮牌只在漂浮带内提层（紧贴静态按钮层之下），
    // 不再 SetAsLastSibling 盖到按钮之上吃下一次点按
    public void RaiseFloatCard(Transform card)
    {
        if (card == null || homeLayer == null
            || card.parent != homeLayer)
            return;
        if (homeStaticLayer == null) return;
        int top=homeStaticLayer.GetSiblingIndex();
        card.SetSiblingIndex(Mathf.Max(0,top-(card.GetSiblingIndex()<top?1:0)));
    }

    private string HomeStaticSig()
    {
        return btnStyle + "|" +
            Mathf.RoundToInt(safeM * 1024f) + "|" +
            Mathf.RoundToInt(safeB * 1024f) + "|" + homeBgIdx +
            "|" + (IsWebExtras() ? 1 : 0);
    }

    private static readonly string[] HomeSmallLabels =
        { "规则", "设置" };
    private static readonly string[] HomeSmallIcons =
        { "book", "gear" };

    // 首页静态件分块子画布：入场淡入组登记（父级 alpha 不进
    // 子画布），其余与浮层分块同理，坐标/层序不变
    private Transform HomeStaticChunk(Transform layer, bool raycast)
    {
        float alpha = homeEnterT < 1f && homeCanvasGroup != null
            ? homeCanvasGroup.alpha : 1f;
        return OverlayChunk(layer, homeEnterGroups, raycast, alpha);
    }

    // 首页静态件构建（标题/模式卡/联机行/小钮/版本号）：
    // BuildHome 同步跑完，换风格时在旧静态层下分帧建新层、
    // 建完换下（StyleBehindSteps），排版逐项与原一致
    private System.Collections.IEnumerator BuildHomeStaticSteps(
        Transform layer)
    {
        Transform chunk;
        float cxr = Mathf.Min(W * .735f, W-safeM-195f);
        float titleH = 62f + 6f + 17f;
        float modeH = 72f;
        float lanH = 41f;
        float smallH = 39f;
        float total = titleH + modeH * 2f + lanH + smallH + 40f;
        float y = Mathf.Clamp((SafeH-total)/2f, 39f, 58f);

        // 标题与副标题采用描边，背景图保持通透。
        chunk = HomeStaticChunk(layer, false);
        // Keep contrast on light artwork without a panel behind the menu.
        Color ink=new Color(.055f,.034f,.018f,.88f);
        for(int i=0;i<4;i++)
            Label(chunk,"一起来掼蛋",52f,ink,cxr+(i%2==0?-1.6f:1.6f),
                y+31f+(i<2?-1.5f:2.5f),420,64);
        Label(chunk, "一起来掼蛋", 52f, GoldLight,
            cxr, y + 31f, 420, 64);
        // 副标题 + 左右 64x1.5 金饰线 + 黑影
        string sub = "◆ 两副牌 · 逢人配 · 升级打 A ◆";
        float subY = y + 62f + 6f + 8.5f;
        float subW = MeasureText(sub, 14f);
        Ornament(chunk, cxr - subW / 2f - 10f - 32f, subY, 64f, true);
        for(int i=0;i<4;i++)
            Label(chunk,sub,14f,ink,cxr+(i%2==0?-1f:1f),subY+(i<2?-1f:1f),420,20);
        Label(chunk, sub, 14f, WithA(Cream, 0.95f),
            cxr, subY, 420, 20);
        Ornament(chunk, cxr + subW / 2f + 10f + 32f, subY, 64f, false);
        y += titleH + 10f;
        yield return null; // 标题一块

        float bw = Mathf.Min(360f, W * 0.40f);
        chunk = HomeStaticChunk(layer, true);
        ModeCard(chunk, cxr, y + modeH / 2f, bw, modeH, "轻松短局", "快速开始",
            "只打一副牌 · 打完立即结算", false, () => { ClickHaptic(); StartGame("quick"); });
        y += modeH + 10f;
        yield return null; // 模式卡一块
        chunk = HomeStaticChunk(layer, true);
        ModeCard(chunk, cxr, y + modeH / 2f, bw, modeH, "经典长局", "完整对局",
            "升级打 A · 进贡还贡，一路打到过 A", true, () => { ClickHaptic(); StartGame("full"); });
        y += modeH + 10f;
        yield return null; // 模式卡一块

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
                chunk = HomeStaticChunk(layer, true);
                Btn(chunk, "",
                    cxr - halfW / 2f - gap / 2f, y + lanH / 2f,
                    halfW, lanH, false, 19f, () =>
                    {
                        ClickHaptic();
                        OnlineOpenLobby();
                    }, isolatePress: true);
                var onlineVisW = RegisterHomeBtnVisual();
                IconIn(onlineVisW, "globe",
                    -halfW / 2f + 40f, 0f, 19f, fg);
                LabelInLeft(onlineVisW, "在线联机", 19f, fg,
                    -halfW / 2f + 58f, 0f);
                yield return null; // 联机钮一块
                chunk = HomeStaticChunk(layer, true);
                Btn(chunk, "",
                    cxr + halfW / 2f + gap / 2f, y + lanH / 2f,
                    halfW, lanH, false, 19f, () =>
                    {
                        ClickHaptic();
                        OpenExternalUrl(
                            "https://github.com/qianboss1337/guan-dan-unity/releases/latest");
                    }, isolatePress: true);
                var dlVis = RegisterHomeBtnVisual();
                IconIn(dlVis, "wifi",
                    -halfW / 2f + 40f, 0f, 19f, fg);
                LabelInLeft(dlVis, "下载 App", 19f, fg,
                    -halfW / 2f + 58f, 0f);
                yield return null; // 联机钮一块
            }
            else
            {
            // 在线联机（服务器房间转发，跨网络）
            chunk = HomeStaticChunk(layer, true);
            Btn(chunk, "", cxr - halfW / 2f - gap / 2f,
                y + lanH / 2f, halfW, lanH, false, 19f, () =>
                {
                    ClickHaptic();
                    if (web)
                        OpenExternalUrl(
                            "https://github.com/qianboss1337/guan-dan-unity/releases/latest");
                    else
                        OnlineOpenLobby();
                }, isolatePress: true);
            var onlineVis = RegisterHomeBtnVisual();
            IconIn(onlineVis, "globe",
                -halfW / 2f + 40f, 0f, 19f, fg);
            LabelInLeft(onlineVis,
                "在线联机", 19f, fg,
                -halfW / 2f + 58f, 0f);
            yield return null; // 联机钮一块
            // 局域网联机
            chunk = HomeStaticChunk(layer, true);
            Btn(chunk, "", cxr + halfW / 2f + gap / 2f,
                y + lanH / 2f, halfW, lanH, false, 19f, () =>
                {
                    ClickHaptic();
                    if (web)
                        OpenExternalUrl(
                            "https://github.com/qianboss1337/guan-dan-unity/releases/latest");
                    else
                        LanOpenLobby();
                }, isolatePress: true);
            var lanVis = RegisterHomeBtnVisual();
            IconIn(lanVis, "wifi",
                -halfW / 2f + 40f, 0f, 19f, fg);
            LabelInLeft(lanVis, "局域网联机", 19f, fg,
                -halfW / 2f + 58f, 0f);
            yield return null; // 联机钮一块
            }
        }
        y += lanH + 10f;

        // 规则/设置：各宽107（52+17+6+实测16），间距14，图标16，文字16左对齐
        {
            string[] smallLabels = HomeSmallLabels;
            string[] smallIcons = HomeSmallIcons;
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
                chunk = HomeStaticChunk(layer, true);
                Btn(chunk, "", scx, y + smallH / 2f, smallW,
                    smallH, false, 16f, smallActions[idx],
                    isolatePress: true);
                var smallVis = RegisterHomeBtnVisual();
                Color fg = StyleFg();
                IconIn(smallVis, smallIcons[i],
                    -smallW / 2f + 26f + 8.5f, 0f, 16f, fg);
                LabelInLeft(smallVis, smallLabels[i], 16f, fg,
                    -smallW / 2f + 26f + 17f + 6f, 0f);
                yield return null; // 小钮一块
            }
        }

        // 版本号右下（黑影 + GoldLight0.95，左边缘实测定位）
        {
            float vw = MeasureText(AppVersion, 13f);
            float vx = W - safeM - 16f - vw;
            chunk = HomeStaticChunk(layer, false);
            LabelLeft(chunk, AppVersion, 13f,
                new Color(0f, 0f, 0f, 0.65f), vx, SafeH - 15.5f);
            LabelLeft(chunk, AppVersion, 13f, WithA(GoldLight, 0.95f),
                vx, SafeH - 16.5f);
        }

    }

    private void ModeCard(Transform parent, float cx, float cy, float w,
        float h, string tag, string title, string desc, bool prominent,
        Action onClick)
    {
        Btn(parent, "", cx, cy, w, h, prominent, 26f, onClick,
            isolatePress: true);
        var vis = RegisterHomeBtnVisual();
        // 主卡字：国风奶油(1,0.93,0.78) / 电竞白；普通卡 StyleFg
        Color fg = prominent
            ? (btnStyle == "esport" ? Color.white
                : new Color(1.0f, 0.93f, 0.78f))
            : StyleFg();
        LabelIn(vis, tag, 12f, WithA(fg, 0.85f), 0, -h / 2f + 14f,
            w - 16f, 16);
        LabelIn(vis, title, 24f, fg, 0, -h / 2f + 35f, w - 16f, 32);
        LabelIn(vis, desc, 12.5f, WithA(fg, 0.85f), 0,
            -h / 2f + 56f, w - 16f, 16);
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

    private float ActionCenterY()
    {
        float offset = grouped ? 51f : 32f;
        return Mathf.Max(160f+27f*setScale/100f, HandTop()-offset);
    }

    private float GroupedHeight()
    {
        // Selected cards lift by 8. Keep them below the action row on inset screens.
        // Reserve the maximum button footprint so changing scale never shifts touch targets.
        float limit=SafeH-56f-8f-Mathf.Max(195.1f,HandTop()-51f)-35.1f-5f;
        return Mathf.Min(HandH()+6f,Mathf.Max(CardW()*1.42f+24f,limit));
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
            case 1: return new Vector2(safeM + SafeW * 0.29f, 131f);
            case 2: return new Vector2(W / 2f, 131f);
            case 3: return new Vector2(safeM + SafeW * 0.71f, 131f);
            default: return new Vector2(W / 2f + 16f, HandTop() - 50f);
        }
    }

    private void ShowTable()
    {
        // 兜底：非大厅态进牌桌藏房间骨架，防残留盖桌
        if (overlay != "lan") HideRoomPage();
        state = "table";
        homeLayer.gameObject.SetActive(false);
        ArmDealStaticFraming();
        tableLayer.gameObject.SetActive(true);
        RefreshTableBg();
        // 不在此 RefreshTable：两个调用方（StartGame/联机
        // 开局）紧接着 StartRound，同帧以发牌状态 RefreshTable
        // 一次即可。原先先按上一局残留状态整表刷一遍（徽章/
        // 手牌重建）再被发牌状态覆盖，纯浪费在发牌首帧。
    }

    // 发牌静态层分帧布防：发牌首帧只激活背景+发牌层，
    // 静态段/手牌/操作/时钟/气泡整层同帧激活是渲染余
    // 37ms 主源，静态段随发牌展开一帧一段激活
    // （RefreshStaticInner 步进），其余落定 RefreshTable
    // 非发牌分支统一激活。首页开局/联机开局经 ShowTable
    // 布防；重开/下一局/再来一局不经 ShowTable、上一局
    // 各段还露着，原先 dealStaticStep=-1 全量同帧刷新，
    // 现 StartRound 统一布防补齐（重复布防全是同值守卫
    // 空转，不叠开销）
    private void ArmDealStaticFraming()
    {
        if (state != "table") return;
        dealStaticStep = 0;
        foreach (var layer in AllStaticSections())
            if (layer != null)
                SetActiveIfChanged(layer.gameObject, false);
        if (badgeAnimLayer != null)
            SetActiveIfChanged(badgeAnimLayer.gameObject, false);
        SetActiveIfChanged(handLayer.gameObject, false);
        SetActiveIfChanged(handTextLayer.gameObject, false);
        SetActiveIfChanged(actionLayer.gameObject, false);
        SetActiveIfChanged(clockLayer.gameObject, false);
        SetActiveIfChanged(bubbleLayer.gameObject, false);
    }

    private void RefreshTableBg()
    {
        // 同图且已建不重建（进对局每局都调）；设置里换图
        // 时 setBg 已变、签名对不上照常重建
        if (tableBgBuiltIdx == setBg &&
            ActiveChildCount(tableBgLayer) > 0)
            return;
        tableBgBuiltIdx = setBg;
        Clear(tableBgLayer);
        var tex = Tex("TableBgOval" + (setBg + 1));
        if (tex != null)
        {
            // 原全屏黑10%罩合并进背景色乘0.9（背景不透明，
            // 画面逐像素一致），省一层全屏overdraw常驻绘制
            var bgImg = TexImage(tableBgLayer, tex, W / 2f,
                H / 2f, W, H, true);
            Full(bgImg.gameObject);
            bgImg.color = new Color(0.86f, 0.86f, 0.86f, 1f);
        }
        else
        {
            Panel(tableBgLayer, W / 2f, H / 2f, W, H, Navy, false);
        }
    }

    private void RefreshTable()
    {
        long segT = SegBegin();
        RefreshStatic();
        // 发牌期手牌/操作组/时钟/气泡全不可见，首帧不刷
        // （签名计算+显隐写入白白标脏）；落定 BeginTurn
        // 的 RefreshTable 一次补齐。手牌预建走
        // UpdateDealing 直调 RefreshHand，不受此跳过影响。
        if (phase == "dealing" && !dealHandReady &&
            (handCardViews.Count > 0 ||
             ActiveChildCount(handLayer) > 0))
            // 发牌期跳过 RefreshHand 时上一局手牌视图仍
            // 激活可见（扇面未落定手牌全露回归）：先隐藏
            // 入池，落定/预备激活才显示。预备期 dealHandReady
            // 后分批激活在发牌牌面下，不在此隐藏。
            HideHandViewsToPool();
        if (phase != "dealing")
        {
            dealStaticStep = -1;
            SetActiveIfChanged(handLayer.gameObject, true);
            SetActiveIfChanged(handTextLayer.gameObject, true);
            SetActiveIfChanged(actionLayer.gameObject, true);
            SetActiveIfChanged(clockLayer.gameObject, true);
            SetActiveIfChanged(bubbleLayer.gameObject, true);
            RefreshHand();
            RefreshAction();
            RefreshClock();
            RefreshBubbles();
        }
        RefreshFirstMark();
        SegEnd(ref segTable, segT);
    }

    // 静态层分段增量刷新（点牌/过牌掉帧深查）：原整层签名
    // 跳过只救输入全不变的刷新，过牌/出牌每回合签名必变，
    // 整层约 300 个对象销毁重建 + 根 Canvas 全量重排，120fps
    // 的 8.3ms 帧预算必爆。现拆 14 段各带签名，只重建真变
    // 的段：过牌只动播报/两家徽章/一家出牌区/己方徽章；
    // 右上四钮、级牌框、底栏钮、花色钮（明暗原地改）全跳过。
    // 每段签名须覆盖该段全部绘制输入，漏一项画面陈旧——
    // 改绘制时同步改对应 Sig 函数。
    private void RefreshStatic()
    {
        long segT = SegBegin();
        RefreshStaticInner();
        SegEnd(ref segStatic, segT);
    }

    private void RefreshStaticInner()
    {
        if (state != "table")
        {
            if (staticSectionValid[0])
            {
                // 出牌区标记先摘回池里躲过 Clear，跨局复用；
                // 播报/徽章视图随段销毁，登记一并作废
                for (int seat = 0; seat < 4; seat++)
                    DetachPlayedMarker(seat);
                broadcastView = null;
                for (int seat = 0; seat < 4; seat++)
                {
                    badgeViews[seat] = null;
                    playedCardPools[seat].Clear();
                    playedComboViews[seat] = null;
                }
                foreach (var layer in AllStaticSections())
                    Clear(layer);
                if (badgeAnimLayer != null) Clear(badgeAnimLayer);
                for (int seat = 0; seat < 4; seat++)
                {
                    thinkingDots[seat].Clear();
                    lowHalos[seat].Clear();
                }
                suitParts.Clear();
                suitRingImgs.Clear();
                for (int i = 0; i < 4; i++) suitViews[i] = null;
                suitViewStyle = null;
                bottomBtnViews[0] = null;
                bottomBtnViews[1] = null;
                bottomBtnStructValid = false;
                frameTeamLabel = null;
                frameRoundLabel = null;
                frameViewStyle = null;
                for (int i = 0; i < staticSectionValid.Length; i++)
                    staticSectionValid[i] = false;
            }
            return;
        }
        // 发牌展开期静态段分帧激活+刷新：一帧一段。
        // 首帧（dealT=0，点按处理帧）一段都不刷，只出背景
        // +扇面中心牌；级牌框与播报拆两帧，约 10 帧齐
        // （扇面展开 0.95s 内），首帧脚本不再叠静态刷新
        if (phase == "dealing" && dealStaticStep >= 0)
        {
            if (dealT <= 0f) return;
            switch (dealStaticStep)
            {
                case 0:
                    SetActiveIfChanged(
                        staticFrameLayer.gameObject, true);
                    RefreshFrameSection();
                    break;
                case 1:
                    SetActiveIfChanged(
                        staticBroadcastLayer.gameObject, true);
                    RefreshBroadcastSection();
                    break;
                case 2:
                    SetActiveIfChanged(
                        staticTopLayer.gameObject, true);
                    RefreshStaticSection(2, StaticTopSig(),
                        staticTopLayer, BuildStaticTop);
                    break;
                case 3:
                case 4:
                case 5:
                {
                    int seat = BadgeSeatOrder[dealStaticStep - 3];
                    SetActiveIfChanged(
                        staticBadgeLayers[seat].gameObject, true);
                    if (badgeAnimLayer != null)
                        SetActiveIfChanged(
                            badgeAnimLayer.gameObject, true);
                    RefreshBadgeSection(seat, SeatCenter(seat),
                        false);
                    break;
                }
                case 6:
                case 7:
                case 8:
                case 9:
                {
                    int seat = dealStaticStep - 6;
                    SetActiveIfChanged(
                        staticPlayedLayers[seat].gameObject,
                        true);
                    RefreshPlayedSection(seat);
                    break;
                }
                case 10:
                    SetActiveIfChanged(
                        staticBottomLayer.gameObject, true);
                    RefreshStaticSection(11, StaticBottomSig(),
                        staticBottomLayer, BuildStaticBottom);
                    break;
                case 11:
                    SetActiveIfChanged(
                        staticSuitLayer.gameObject, true);
                    RefreshSuitSection();
                    ApplySuitAlpha();
                    break;
                default:
                    SetActiveIfChanged(
                        staticBadgeLayers[0].gameObject, true);
                    SetActiveIfChanged(
                        staticBottomBtnLayer.gameObject, true);
                    RefreshBadgeSection(0,
                        new Vector2(safeM + 59f, SafeH - 23f), true);
                    RefreshBottomBtnSection();
                    dealStaticStep = -1;
                    return;
            }
            dealStaticStep++;
            return;
        }
        foreach (var layer in AllStaticSections())
            if (layer != null)
                SetActiveIfChanged(layer.gameObject, true);
        if (badgeAnimLayer != null)
            SetActiveIfChanged(badgeAnimLayer.gameObject, true);
        RefreshFrameSection();
        RefreshBroadcastSection();
        RefreshStaticSection(2, StaticTopSig(), staticTopLayer,
            BuildStaticTop);
        foreach (int seat in BadgeSeatOrder)
            RefreshBadgeSection(seat, SeatCenter(seat), false);
        for (int seat = 0; seat < 4; seat++)
            RefreshPlayedSection(seat);
        RefreshStaticSection(11, StaticBottomSig(), staticBottomLayer,
            BuildStaticBottom);
        RefreshBadgeSection(0, new Vector2(safeM + 59f, SafeH - 23f),
            true);
        RefreshSuitSection();
        RefreshBottomBtnSection();
        ApplySuitAlpha();
    }

    private Transform[] AllStaticSections()
    {
        return new[]
        {
            staticFrameLayer, staticBroadcastLayer, staticTopLayer,
            staticBadgeLayers[0], staticBadgeLayers[1],
            staticBadgeLayers[2], staticBadgeLayers[3],
            staticPlayedLayers[0], staticPlayedLayers[1],
            staticPlayedLayers[2], staticPlayedLayers[3],
            staticBottomLayer, staticSuitLayer, staticBottomBtnLayer,
        };
    }

    private void RefreshStaticSection(int idx, ulong sig,
        Transform layer, Action build)
    {
        if (staticSectionValid[idx] && sig == staticSectionSigs[idx] &&
            ActiveChildCount(layer) == staticSectionChildCounts[idx])
            return;
        Clear(layer);
        build();
        staticSectionSigs[idx] = sig;
        staticSectionValid[idx] = true;
        staticSectionChildCounts[idx] = ActiveChildCount(layer);
    }

    // 级牌框段：签名变先试原地改两行文字（级数变化是
    // 发牌首帧常态），风格/安全区变化回退整段重建
    private void RefreshFrameSection()
    {
        ulong sig = StaticFrameSig();
        if (staticSectionValid[0] && sig == staticSectionSigs[0] &&
            ActiveChildCount(staticFrameLayer) ==
                staticSectionChildCounts[0])
            return;
        if (!TryUpdateFrameInPlace())
        {
            Clear(staticFrameLayer);
            frameTeamLabel = null;
            frameRoundLabel = null;
            BuildStaticFrame();
        }
        staticSectionSigs[0] = sig;
        staticSectionValid[0] = true;
        staticSectionChildCounts[0] =
            ActiveChildCount(staticFrameLayer);
    }

    private bool TryUpdateFrameInPlace()
    {
        if (frameTeamLabel == null || frameRoundLabel == null ||
            frameViewStyle != btnStyle ||
            Mathf.Abs(frameViewSafeM - safeM) > 0.001f ||
            frameTeamLabel.transform.parent != staticFrameLayer ||
            frameRoundLabel.transform.parent != staticFrameLayer)
            return false;
        string team = "我方 " +
            GuandanEngine.RankText(teamLevelIdx[0] + 2) +
            " · 对方 " +
            GuandanEngine.RankText(teamLevelIdx[1] + 2);
        string round = "本局打 " +
            GuandanEngine.RankText(roundLevel) +
            " · 逢人配 ♥" + GuandanEngine.RankText(roundLevel);
        float tw = MeasureText(team, 13f);
        ResetLabelAbs(frameTeamLabel, team, 13f, StyleFg(),
            safeM + 14f + tw / 2f, 55f, tw + 4f, 19.5f,
            TextAnchor.MiddleLeft);
        float rw = MeasureText(round, 12f);
        ResetLabelAbs(frameRoundLabel, round, 12f,
            WithA(StyleFg(), 0.85f), safeM + 14f + rw / 2f, 73f,
            rw + 4f, 18f, TextAnchor.MiddleLeft);
        return true;
    }

    // 花色段：签名变先试原地换色（可用性变化），风格/
    // 安全区变化回退整段重建
    private void RefreshSuitSection()
    {
        ulong sig = StaticSuitSig();
        if (staticSectionValid[12] && sig == staticSectionSigs[12] &&
            ActiveChildCount(staticSuitLayer) ==
                staticSectionChildCounts[12])
            return;
        if (!TryUpdateSuitInPlace())
        {
            Clear(staticSuitLayer);
            suitParts.Clear();
            suitRingImgs.Clear();
            for (int i = 0; i < 4; i++) suitViews[i] = null;
            BuildSuitButtons();
        }
        staticSectionSigs[12] = sig;
        staticSectionValid[12] = true;
        staticSectionChildCounts[12] =
            ActiveChildCount(staticSuitLayer);
    }

    private bool TryUpdateSuitInPlace()
    {
        if (suitViewStyle != btnStyle ||
            Mathf.Abs(suitViewSafeM - safeM) > 0.001f ||
            Mathf.Abs(suitViewSafeB - safeB) > 0.001f)
            return false;
        for (int i = 0; i < 4; i++)
        {
            var v = suitViews[i];
            if (v == null || v.Glow == null || v.Ring == null ||
                v.Core == null || v.Label == null ||
                v.Ring.Img == null || v.Core.Img == null ||
                v.Glow.Img == null || v.Label.Txt == null)
                return false;
        }
        string[] suits = { "♠", "♥", "♣", "♦" };
        for (int i = 0; i < 4; i++)
        {
            var v = suitViews[i];
            bool has = SuitHas(i);
            bool red = suits[i] == "♥" || suits[i] == "♦";
            v.Ring.Col = has
                ? (btnStyle == "esport" ? Neon : Gold)
                : new Color(0.35f, 0.38f, 0.43f);
            v.Core.Col = !has ? new Color(0.10f, 0.12f, 0.17f)
                : btnStyle == "esport"
                    ? new Color(0.05f, 0.07f, 0.16f)
                    : new Color(0.05f, 0.34f, 0.25f);
            v.Glow.Col = btnStyle == "esport"
                ? new Color(0.72f, 0.30f, 1.0f, 0.32f)
                : new Color(1.0f, 0.78f, 0.25f, 0.28f);
            v.Label.Col = has
                ? (red ? new Color(1.0f, 0.36f, 0.42f) : Cream)
                : new Color(0.42f, 0.45f, 0.50f);
            v.Label.ScaleAlpha = !has;
            SetActiveIfChanged(v.Glow.Img.gameObject, has);
        }
        // 明暗由 RefreshStaticInner 末尾 ApplySuitAlpha 套用
        return true;
    }

    // 播报段：签名变先试原地改文字/高度，结构对不上回退重建
    private void RefreshBroadcastSection()
    {
        ulong sig = StaticBroadcastSig();
        if (staticSectionValid[1] && sig == staticSectionSigs[1] &&
            ActiveChildCount(staticBroadcastLayer) ==
                staticSectionChildCounts[1])
            return;
        if (!TryUpdateBroadcastInPlace())
        {
            Clear(staticBroadcastLayer);
            broadcastView = null;
            BuildStaticBroadcast();
        }
        staticSectionSigs[1] = sig;
        staticSectionValid[1] = true;
        staticSectionChildCounts[1] =
            ActiveChildCount(staticBroadcastLayer);
    }

    // 徽章段：回合翻转/思考/剩张原地改，结构对不上回退重建
    private void RefreshBadgeSection(int seat, Vector2 center,
        bool compact)
    {
        int idx = 3 + seat;
        ulong sig = StaticBadgeSig(seat);
        var layer = staticBadgeLayers[seat];
        if (staticSectionValid[idx] && sig == staticSectionSigs[idx] &&
            ActiveChildCount(layer) == staticSectionChildCounts[idx])
            return;
        if (!TryUpdateBadgeInPlace(seat, center, compact))
        {
            Clear(layer);
            ClearBadgeAnim(seat);
            badgeViews[seat] = null;
            SeatBadge(seat, center, compact, layer);
        }
        staticSectionSigs[idx] = sig;
        staticSectionValid[idx] = true;
        staticSectionChildCounts[idx] = ActiveChildCount(layer);
    }

    // 出牌区段：牌面/牌型标签/标记全部池化复用原地更新，
    // 不再每回合销毁新建（静段脚本 2-9ms 主源）
    private void RefreshPlayedSection(int seat)
    {
        int idx = 7 + seat;
        ulong sig = StaticPlayedSig(seat);
        var layer = staticPlayedLayers[seat];
        if (staticSectionValid[idx] && sig == staticSectionSigs[idx] &&
            ActiveChildCount(layer) == staticSectionChildCounts[idx])
            return;
        UpdatePlayedZone(seat, layer);
        staticSectionSigs[idx] = sig;
        staticSectionValid[idx] = true;
        staticSectionChildCounts[idx] = ActiveChildCount(layer);
    }

    private void DetachPlayedMarker(int seat)
    {
        var view = playedMarkers[seat];
        if (view == null || view.Root == null ||
            playedMarkerPool == null)
            return;
        if (view.Root.transform.parent == playedMarkerPool)
            return;
        view.Root.SetActive(false);
        view.Root.transform.SetParent(playedMarkerPool, false);
    }

    private void ClearBadgeAnim(int seat)
    {
        foreach (var img in thinkingDots[seat])
            if (img != null)
            {
                img.gameObject.SetActive(false); // Destroy 延迟帧末，先隐藏防多渲染一帧
                Destroy(img.gameObject);
            }
        thinkingDots[seat].Clear();
        foreach (var img in lowHalos[seat])
            if (img != null)
            {
                img.gameObject.SetActive(false);
                Destroy(img.gameObject);
            }
        lowHalos[seat].Clear();
    }

    private ulong StaticFrameSig()
    {
        ulong h = 14695981039346656037UL;
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, teamLevelIdx[0]);
        h = SigMix(h, teamLevelIdx[1]);
        h = SigMix(h, roundLevel);
        h = SigMixStr(h, btnStyle);
        return h;
    }

    private ulong StaticBroadcastSig()
    {
        ulong h = 14695981039346656037UL;
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, phase != "dealing" ? 1 : 0);
        h = SigMixStr(h, broadcast);
        h = SigMixStr(h, btnStyle);
        return h;
    }

    private ulong StaticTopSig()
    {
        ulong h = 14695981039346656037UL;
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMixStr(h, btnStyle);
        h = SigMix(h, netRole != "none" && lan != null && lan.InGame
            ? 1 : 0);
        return h;
    }

    private ulong StaticBadgeSig(int seat)
    {
        ulong h = 14695981039346656037UL;
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
        h = SigMix(h, phase == "dealing" ? 0
            : (phase == "my" || phase == "ai") ? 1 : 2);
        // 只混本家布尔（SeatBadge 只用 isCurrent/thinking）：
        // 混全局座位号会让回合一换四家徽章全重建
        h = SigMix(h, (phase == "my" || phase == "ai") &&
            currentSeat == seat ? 1 : 0);
        h = SigMix(h, aiThinkingSeat == seat ? 1 : 0);
        h = SigMixStr(h, names[seat]);
        h = SigMixStr(h, avatarKeys[seat]);
        h = SigMix(h, counts[seat]);
        h = SigMix(h, finished.IndexOf(seat));
        h = SigMix(h, netDisconnectedSeats.Contains(seat) ? 1 : 0);
        h = SigMix(h, netManualTrusteeSeats.Contains(seat) ? 1 : 0);
        return h;
    }

    private ulong StaticPlayedSig(int seat)
    {
        ulong h = 14695981039346656037UL;
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
        h = SigMix(h, phase != "dealing" ? 1 : 0);
        h = SigMix(h, passFlag[seat] ? 1 : 0);
        h = SigMixStr(h, comboName[seat]);
        h = SigMixCards(h, playedCards[seat], false);
        h = SigMix(h, lastPlaySeat == seat ? 1 : 0);
        h = SigMix(h, finished.Contains(seat) ? 1 : 0);
        h = SigMix(h, roundLevel);
        return h;
    }

    private ulong StaticBottomSig()
    {
        ulong h = 14695981039346656037UL;
        h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
        h = SigMixStr(h, btnStyle);
        return h;
    }

    private ulong StaticSuitSig()
    {
        // IsMyTurn 不进签名：明暗/可点由 ApplySuitAlpha 原地改。
        // 手牌本身不进签名，只混四花色同花顺可用性四位：
        // 出牌/理牌重排后可用性没变就不重建花色段（原含整手
        // 牌顺序，每次出牌都重建约 17 个对象在根画布上）
        ulong h = 14695981039346656037UL;
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
        h = SigMixStr(h, btnStyle);
        for (int i = 0; i < 4; i++)
            h = SigMix(h, SuitHas(i) ? 1 : 0);
        return h;
    }

    private ulong StaticBottomBtnSig(bool includeState = true)
    {
        ulong h = 14695981039346656037UL;
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
        h = SigMixStr(h, btnStyle);
        if (includeState)
        {
            h = SigMix(h, trustee ? 1 : 0);
            h = SigMix(h, grouped ? 1 : 0);
        }
        h = SigMix(h, RoomCfg.Arrange ? 1 : 0);
        // 联机附加钮/表情观战面板（LanExtraTableButtons 与面板
        // 同段重建，面板输入变化必须触发本段）
        h = SigMixStr(h, netRole);
        h = SigMix(h, lan != null ? 1 : 0);
        if (lan != null)
        {
            h = SigMix(h, lan.InGame ? 1 : 0);
            h = SigMix(h, lan.SpectatorCount);
            h = SigMix(h, lan.Spectators.Count);
            // 观战名单细节不进底栏签名：名单段自带签名
            // 原地重建本段，名单变不再连带底栏整段重建
        }
        h = SigMix(h, lanEmoteOpen ? 1 : 0);
        h = SigMix(h, lanSpectatorOpen ? 1 : 0);
        h = SigMix(h, IsSpectatorView ? 1 : 0);
        h = SigMixStr(h, RoomCfg.Spectate);
        return h;
    }

    private void BuildStaticFrame()
    {
        // 点空白：无牌可管时过牌，否则取消选择（在最底层，不挡按钮/手牌）
        var blankGo = new GameObject("Blank", typeof(RectTransform),
            typeof(Image), typeof(Button));
        blankGo.transform.SetParent(staticFrameLayer, false);
        Full(blankGo);
        var blankImg = blankGo.GetComponent<Image>();
        blankImg.color = new Color(0f, 0f, 0f, 0f);
        blankImg.raycastTarget = false;
        var blankBtn = blankGo.GetComponent<Button>();
        blankBtn.transition = Selectable.Transition.None;
        blankBtn.onClick.AddListener(OnBlankClicked);

        // 级牌框（左上 160×51，文字左对齐 x=safeM+14）
        InfoPanelAt(staticFrameLayer, safeM + 82f, 64f, 160f, 51f);
        frameTeamLabel = LabelLeft(staticFrameLayer,
            "我方 " + GuandanEngine.RankText(teamLevelIdx[0] + 2) +
            " · 对方 " + GuandanEngine.RankText(teamLevelIdx[1] + 2),
            13f, StyleFg(), safeM + 14f, 55f);
        frameRoundLabel = LabelLeft(staticFrameLayer,
            "本局打 " + GuandanEngine.RankText(roundLevel) +
            " · 逢人配 ♥" + GuandanEngine.RankText(roundLevel),
            12f, WithA(StyleFg(), 0.85f), safeM + 14f, 73f);
        frameViewStyle = btnStyle;
        frameViewSafeM = safeM;

    }

    // 播报栏（宽176，喇叭图标11 + 文字12.5 实测折行，左对齐
    // x+30）：面板件与喇叭图标（46 件）只建一次登记成视图，
    // 之后每回合/每次提示只原地改文字、行数与面板高度；
    // 风格变化结构对不上时 RefreshBroadcastSection 回退重建。
    // 面板几何逐项照 InfoPanelIn（宽176、高 bh）。
    private void BuildStaticBroadcast()
    {
        var view = new BroadcastView { Style = btnStyle };
        var root = new GameObject("Broadcast", typeof(RectTransform));
        root.transform.SetParent(staticBroadcastLayer, false);
        Place(root, safeM + 2f + 160f + 4f + 104f, 62f, 208f, 51f);
        view.Root = root;
        var t = root.transform;
        if (btnStyle == "esport")
        {
            AddBroadcastPart(view, PanelIn(t, 0, 0, 215f, 58f,
                WithA(Neon, 0.22f), true, 14f), 0, true);
            AddBroadcastPart(view, PanelIn(t, 0, 3f, 208f, 51f,
                new Color(0f, 0f, 0f, 0.5f), true, 14f), 1, true);
            AddBroadcastPart(view, PanelIn(t, 0, 0, 208f, 51f,
                Neon, true, 14f), 2, true);
            AddBroadcastPart(view, PanelIn(t, 0, 0, 204.4f, 47.4f,
                new Color(0.05f, 0.07f, 0.16f, 0.97f), true, 12f),
                3, true);
            var acc = PanelIn(t, 96f, 19.5f, 14f, 2.2f, Neon, false);
            acc.transform.localRotation = Quaternion.Euler(0, 0, 45f);
            AddBroadcastPart(view, acc, 4, false);
        }
        else
        {
            AddBroadcastPart(view, PanelIn(t, 0, 3f, 208f, 51f,
                new Color(0f, 0f, 0f, 0.45f), true, 14f), 0, false);
            AddBroadcastPart(view, GradPanelIn(t, 0, 0, 208f, 51f,
                GoldLight, GoldDark, 14f), 1, false);
            AddBroadcastPart(view, GradPanelIn(t, 0, 0, 204f, 47f,
                new Color(0.07f, 0.38f, 0.28f, 0.96f),
                new Color(0.02f, 0.20f, 0.15f, 0.97f), 12f),
                2, false);
            var lineCol = new Color(0.98f, 0.82f, 0.45f, 0.55f);
            AddBroadcastPart(view, PanelIn(t, 0, -20.5f, 198f, 1f,
                lineCol, false), 3, false);
            AddBroadcastPart(view, PanelIn(t, 0, 20.5f, 198f, 1f,
                lineCol, false), 4, false);
            AddBroadcastPart(view, PanelIn(t, -99f, 0, 1f, 41f,
                lineCol, false), 5, false);
            AddBroadcastPart(view, PanelIn(t, 99f, 0, 1f, 41f,
                lineCol, false), 6, false);
            var cc = new Color(0.98f, 0.82f, 0.45f, 0.9f);
            for (int i = 0; i < 4; i++)
            {
                var ring = PanelIn(t, i % 2 == 0 ? -95f : 95f,
                    i < 2 ? -16.5f : 16.5f, 9f, 9f, cc, false);
                ring.sprite = RingSprite(5.8f / 9f);
                ring.type = Image.Type.Simple;
                AddBroadcastPart(view, ring, 7 + i, false);
            }
        }
        // 喇叭图标独立子画布：播报改字只重排面板+文字约
        // 13 图形，图标 46 件不连带重排批
        var iconHolder = new GameObject("BroadcastIcon",
            typeof(RectTransform), typeof(Canvas));
        iconHolder.transform.SetParent(t, false);
        PlaceIn(iconHolder, -86.5f, -9.5f, 11f, 11f);
        IconIn(iconHolder.transform, "speaker", 0, 0, 11f, StyleFg());
        view.IconHolder = iconHolder.transform;
        broadcastView = view;
        TryUpdateBroadcastInPlace();
    }

    private void AddBroadcastPart(BroadcastView view, Image img,
        int kind, bool cut)
    {
        if (cut)
        {
            img.sprite = cutSprite;
            img.type = Image.Type.Sliced;
        }
        img.raycastTarget = false;
        view.Parts.Add(new BroadcastPart
        {
            Rt = img.GetComponent<RectTransform>(),
            Kind = kind,
        });
    }

    private bool TryUpdateBroadcastInPlace()
    {
        var view = broadcastView;
        if (view == null || view.Root == null ||
            view.Root.transform.parent != staticBroadcastLayer ||
            view.Style != btnStyle || view.IconHolder == null)
            return false;
        foreach (var part in view.Parts)
            if (part.Rt == null) return false;
        if (broadcast == "" || phase == "dealing")
        {
            SetActiveIfChanged(view.Root, false);
            return true;
        }
        var lines = WrapLines(broadcast, 12.5f, 208f - 24f - 11f - 7f);
        float bh = Mathf.Max(51f, lines.Count * 17.5f + 18f);
        float bx = safeM + 2f + 160f + 4f;
        SetActiveIfChanged(view.Root, true);
        SetRectAbs(view.Root.GetComponent<RectTransform>(),
            bx + 104f, 62f, 208f, bh);
        foreach (var part in view.Parts)
            LayoutBroadcastPart(part, bh);
        SetRectIn(view.IconHolder.GetComponent<RectTransform>(),
            -86.5f, -bh / 2f + 16f, 11f, 11f);
        // 行标签池：不够才新建（长播报首次），多余隐藏
        while (view.Lines.Count < lines.Count)
            view.Lines.Add(LabelIn(view.Root.transform, "", 12.5f,
                StyleFg(), 0, 0, 100f, 18.75f,
                TextAnchor.MiddleLeft));
        for (int i = 0; i < view.Lines.Count; i++)
        {
            var label = view.Lines[i];
            if (label == null) return false;
            if (i >= lines.Count)
            {
                SetActiveIfChanged(label.gameObject, false);
                continue;
            }
            SetActiveIfChanged(label.gameObject, true);
            float w = MeasureText(lines[i], 12.5f);
            ResetLabelIn(label, lines[i], 12.5f, StyleFg(),
                -74f + w / 2f, -bh / 2f + 17.75f + 17.5f * i,
                w + 4f, 18.75f, TextAnchor.MiddleLeft);
        }
        return true;
    }

    private void LayoutBroadcastPart(BroadcastPart part, float bh)
    {
        // 几何照 InfoPanelIn：宽176、高 bh，dy 向下为正
        if (broadcastView.Style == "esport")
        {
            switch (part.Kind)
            {
                case 0: SetRectIn(part.Rt, 0, 0, 215f, bh + 7f); break;
                case 1: SetRectIn(part.Rt, 0, 3f, 208f, bh); break;
                case 2: SetRectIn(part.Rt, 0, 0, 208f, bh); break;
                case 3: SetRectIn(part.Rt, 0, 0, 204.4f, bh - 3.6f); break;
                default:
                    SetRectIn(part.Rt, 96f, bh / 2f - 6f, 14f, 2.2f);
                    part.Rt.localRotation =
                        Quaternion.Euler(0, 0, 45f);
                    break;
            }
        }
        else
        {
            switch (part.Kind)
            {
                case 0: SetRectIn(part.Rt, 0, 3f, 208f, bh); break;
                case 1: SetRectIn(part.Rt, 0, 0, 208f, bh); break;
                case 2: SetRectIn(part.Rt, 0, 0, 204f, bh - 4f); break;
                case 3:
                    SetRectIn(part.Rt, 0, -(bh - 10f) / 2f, 198f, 1f);
                    break;
                case 4:
                    SetRectIn(part.Rt, 0, (bh - 10f) / 2f, 198f, 1f);
                    break;
                case 5: SetRectIn(part.Rt, -99f, 0, 1f, bh - 10f); break;
                case 6: SetRectIn(part.Rt, 99f, 0, 1f, bh - 10f); break;
                case 7:
                    SetRectIn(part.Rt, -95f, -bh / 2f + 9f, 9f, 9f);
                    break;
                case 8:
                    SetRectIn(part.Rt, 95f, -bh / 2f + 9f, 9f, 9f);
                    break;
                case 9:
                    SetRectIn(part.Rt, -95f, bh / 2f - 9f, 9f, 9f);
                    break;
                default:
                    SetRectIn(part.Rt, 95f, bh / 2f - 9f, 9f, 9f);
                    break;
            }
        }
    }

    private void BuildStaticTop()
    {
        // 次要操作展开在常用入口左侧。
        // 联机对局中「首页」换成「返回」回房间（不加第五钮，位置不变；
        // 房主确认后结束本局回大厅，客人/观战查看大厅），单机不变
        bool inLanGame = netRole != "none" && lan != null && lan.InGame;
        var extra=MakeLayer(staticTopLayer,"Secondary");
        string[] topLabels = inLanGame
            ? new[] { "规则", "重开", "更多", "设置", "返回" }
            : new[] { "规则", "重开", "更多", "设置", "首页" };
        string[] topIcons = inLanGame
            ? new[] { "book", "restart", "more", "gear", "back" }
            : new[] { "book", "restart", "more", "gear", "home" };
        Action[] topActions = {
            () => { ClickHaptic(); OpenOverlay("rules"); },
            () => { ClickHaptic(); RestartRound(); },
            () => { ClickHaptic(); extra.gameObject.SetActive(!extra.gameObject.activeSelf); },
            () => { ClickHaptic(); OpenOverlay("settings"); },
            () => { ClickHaptic(); if(inLanGame)LanReturnToRoomButton();else GoHome(); }
        };
        Action<int> run=idx=>{
            if(idx!=2)extra.gameObject.SetActive(false);
            topActions[idx]();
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
            Transform mount=i<2?extra:staticTopLayer;
            if (btnStyle == "esport")
            {
                var glow = Panel(mount, ccx, 24f, 46f, 46f,
                    WithA(Neon, 0.20f), true, false, 23f);
                glow.sprite = circleSprite;
            }
            var circle = CircleBtn(mount, "", ccx, 24f,
                40f, topRing, topCore, topFg, 16f,
                () => { MarkGesture(G_TOP); run(idx); },
                i==2 ? "" : topIcons[i], true);
            if(i==2)for(int dot=-1;dot<=1;dot++){
                var pip=Panel(mount,ccx+dot*7,24,4,4,topFg,true,false,2);
                pip.sprite=circleSprite;
            }
            Label(mount, topLabels[i], 10.5f, topFg, ccx, 50f,
                48, 14);
            // 命中区 48x54（照 Godot _draw_top_right rect y6 高54）；
            // 按压缩放挂命中区、只缩圆钮隔离视觉层（小字不缩，
            // 与原 PressScale 只缩圆钮一致）
            int hitIdx = idx;
            HitButton(mount, ccx, 33f, 48f, 54f,
                () => run(hitIdx),
                circle.transform.Find("PressVisual"), 0.94f);
        }
        extra.gameObject.SetActive(false);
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

    // 徽章构建一次登记视图，回合翻转/思考点/剩张走
    // TryUpdateBadgeInPlace 原地改（边框色/内层显隐/头像环/
    // 名字色/剩张文字/思考点显隐与位置/整体 1.06 缩放几何），
    // 名字/头像/低牌/名次/托管标志/发牌阶段变化回退重建。
    private string BadgeTrusteeFlag(int seat)
    {
        return netDisconnectedSeats.Contains(seat) ? "断线托管"
            : netManualTrusteeSeats.Contains(seat) ? "托管中" : "";
    }

    private bool BadgeLow(int seat)
    {
        return counts[seat] <= 10 && counts[seat] > 0 &&
            phase != "dealing";
    }

    private void SeatBadge(int seat, Vector2 center, bool compact,
        Transform parent)
    {
        var view = new BadgeView
        {
            Name = names[seat],
            AvatarKey = avatarKeys[seat],
            Compact = compact,
            Center = center,
            FinishedIdx = finished.IndexOf(seat),
            Low = BadgeLow(seat),
            TrusteeFlag = BadgeTrusteeFlag(seat),
            Dealing = phase == "dealing",
        };
        view.Outer = Panel(parent, center.x, center.y, 10f, 10f,
            Color.white, true, false, 16f);
        view.Border = Panel(parent, center.x, center.y, 10f, 10f,
            Color.white, true, false, 14f);
        view.Inner = Panel(parent, center.x, center.y, 10f, 10f,
            new Color(0f, 0f, 0f, 0.42f), true, false, 12.6f);
        Avatar(parent, avatarKeys[seat], center.x, center.y,
            compact ? 34f : 42f, false, view);
        view.NameLabel = LabelLeft(parent, names[seat], 14f, Cream,
            center.x, center.y);
        view.CountLabel = LabelLeft(parent, "", 11.5f, Cream,
            center.x, center.y);
        badgeCountLabels[seat] = view.CountLabel;
        // 思考三金点池：常驻登记，显隐原地切（呼吸动画照常）
        for (int i = 0; i < 3; i++)
        {
            var dot = Panel(badgeAnimLayer, center.x, center.y,
                5f, 5f, WithA(GoldLight, 0.6f), true, false, 2.5f);
            dot.sprite = circleSprite;
            dot.gameObject.SetActive(false);
            thinkingDots[seat].Add(dot);
        }
        // 低牌/名次件常驻建好按状态显隐（ApplyBadgeLayout
        // 切换）：发牌开始（低牌/名次清零）与落定不再因
        // 结构变化整段重建四家徽章
        view.LowHalo = Panel(badgeAnimLayer, center.x, center.y,
            26f, 26f, new Color(1f, 0.1f, 0.1f, 0.35f),
            true, false, 13f);
        view.LowHalo.sprite = circleSprite;
        lowHalos[seat].Add(view.LowHalo);
        view.LowRing = Panel(parent, center.x, center.y,
            18.6f, 18.6f, Color.white, true, false, 9.3f);
        view.LowRing.sprite = circleSprite;
        view.LowDisc = Panel(parent, center.x, center.y,
            17f, 17f, new Color(0.92f, 0.16f, 0.14f),
            true, false, 8.5f);
        view.LowDisc.sprite = circleSprite;
        view.LowLabel = Label(parent, "!", 10f, Color.white,
            center.x, center.y, 17, 14);
        view.RankOuter = Panel(parent, center.x, center.y,
            10f, 20f, GoldLight, true, false, 10f);
        view.RankInner = Panel(parent, center.x, center.y,
            10f, 18f, Color.white, true, false, 9f);
        view.RankLabel = Label(parent, "", 11f, Color.white,
            center.x, center.y, 10, 18);
        badgeViews[seat] = view;
        ApplyBadgeLayout(seat, view, center, compact);
    }

    private bool TryUpdateBadgeInPlace(int seat, Vector2 center,
        bool compact)
    {
        var view = badgeViews[seat];
        if (view == null || view.Outer == null ||
            view.Border == null || view.Inner == null ||
            view.AvatarRing == null || view.AvatarMaskRt == null ||
            view.AvatarInnerRt == null || view.NameLabel == null ||
            view.CountLabel == null)
            return false;
        if (view.Outer.transform.parent != staticBadgeLayers[seat])
            return false;
        if (thinkingDots[seat].Count != 3)
            return false;
        foreach (var dot in thinkingDots[seat])
            if (dot == null) return false;
        if (view.LowHalo == null || view.LowRing == null ||
            view.LowDisc == null || view.LowLabel == null ||
            view.RankOuter == null || view.RankInner == null ||
            view.RankLabel == null)
            return false;
        // 名字/头像/名次/低牌/托管/发牌阶段/中心变化全部
        // 原地更新（ApplyBadgeLayout 逐项重排几何文字显隐）：
        // 发牌开始与落定四家徽章不再整段销毁重建。头像只
        // 换贴图；缺图回退画法（无 Raw）时才整段重建。
        if (view.AvatarKey != avatarKeys[seat])
        {
            var tex = Tex("avatar_" + avatarKeys[seat]);
            if (tex == null || view.AvatarRaw == null)
                return false;
            view.AvatarRaw.texture = tex;
        }
        view.Name = names[seat];
        view.AvatarKey = avatarKeys[seat];
        view.Compact = compact;
        view.Center = center;
        view.FinishedIdx = finished.IndexOf(seat);
        view.Low = BadgeLow(seat);
        view.TrusteeFlag = BadgeTrusteeFlag(seat);
        view.Dealing = phase == "dealing";
        ApplyBadgeLayout(seat, view, center, compact);
        return true;
    }

    // 徽章几何/颜色/文字唯一口径（构建与原地更新共用，逐项
    // 照原 SeatBadge：当前回合 1.06 倍、金边、思考宽 +24）
    private void ApplyBadgeLayout(int seat, BadgeView view,
        Vector2 center, bool compact)
    {
        bool isCurrent = (phase == "my" || phase == "ai") &&
            currentSeat == seat;
        float avatar = compact ? 34f : 42f;
        float padH = compact ? 7f : 9f;
        float padV = compact ? 4f : 6f;
        string trusteeFlag = view.TrusteeFlag;
        int widthCount = phase == "dealing" ? 27 : counts[seat];
        float textW = Mathf.Max(MeasureText(names[seat], 14f),
            MeasureText("剩 " + widthCount + " 张"
                + (trusteeFlag == "" ? "" : " · " + trusteeFlag),
                11.5f));
        bool thinking = aiThinkingSeat == seat;
        float w = padH * 2f + avatar + 8f + textW +
            (thinking ? 24f : 0f);
        float h = avatar + padV * 2f;
        float scale = isCurrent ? 1.06f : 1f;
        float rw = w * scale, rh = h * scale;
        SetRectAbs(view.Outer.rectTransform,
            center.x, center.y, rw + 8f, rh + 8f);
        SetGraphicColor(view.Outer, isCurrent ? WithA(Gold, 0.18f)
            : new Color(0f, 0f, 0f, 0.25f));
        view.Outer.raycastTarget = false;
        SetRectAbs(view.Border.rectTransform,
            center.x, center.y, rw, rh);
        SetGraphicColor(view.Border, isCurrent ? (btnStyle=="esport" ? Neon : Gold)
            : new Color(0f, 0f, 0f, 0.30f));
        view.Border.raycastTarget = false;
        SetActiveIfChanged(view.Inner.gameObject, isCurrent);
        if (isCurrent)
        {
            SetRectAbs(view.Inner.rectTransform,
                center.x, center.y, rw - 2.8f, rh - 2.8f);
            SetGraphicColor(view.Inner, new Color(0f, 0f, 0f, 0.42f));
            view.Inner.raycastTarget = false;
        }
        float acx = center.x - rw / 2f + padH * scale +
            avatar * scale / 2f;
        float ar = avatar * scale / 2f;
        float ringThick = isCurrent ? 3f : 1.4f;
        SetRectAbs(view.AvatarRing.rectTransform,
            acx, center.y, avatar * scale + ringThick * 2f,
            avatar * scale + ringThick * 2f);
        SetGraphicColor(view.AvatarRing, isCurrent ? AccentText()
            : WithA(AccentText(), 0.6f));
        view.AvatarRing.raycastTarget = false;
        SetRectAbs(view.AvatarMaskRt, acx, center.y,
            avatar * scale, avatar * scale);
        SetRectIn(view.AvatarInnerRt, 0, 0,
            avatar * scale, avatar * scale);
        if (view.AvatarRaw != null)
        {
            SetGraphicColor(view.AvatarRaw, Color.white);
            view.AvatarRaw.uvRect = new Rect(0f, 0f, 1f, 1f);
            view.AvatarRaw.raycastTarget = false;
        }
        float tx = center.x - rw / 2f +
            (padH + avatar + 8f) * scale;
        float nameW = MeasureText(names[seat], 14f);
        ResetLabelAbs(view.NameLabel, names[seat], 14f,
            isCurrent ? GoldLight : Cream,
            tx + nameW / 2f, center.y - 8f, nameW + 4f, 21f,
            TextAnchor.MiddleLeft);
        string remain = finished.Contains(seat)
            ? "已出完"
            : "剩 " + counts[seat] + " 张";
        if (trusteeFlag != "") remain += " · " + trusteeFlag;
        float remainW = MeasureText(remain, 11.5f);
        float labelW = remainW + 4f;
        float labelCx = tx + remainW / 2f;
        if (phase == "dealing")
        {
            float needW = MeasureText("剩 27 张"
                + (trusteeFlag == "" ? "" : " · " + trusteeFlag),
                11.5f) + 4f;
            if (needW > labelW)
            {
                labelCx += (needW - labelW) / 2f;
                labelW = needW;
            }
        }
        ResetLabelAbs(view.CountLabel, remain, 11.5f,
            trusteeFlag == "断线托管"
                ? new Color(1.0f, 0.62f, 0.52f)
                : trusteeFlag != "" ? GoldLight
                : WithA(Cream, 0.75f),
            labelCx, center.y + 9f, labelW, 17.25f,
            TextAnchor.MiddleLeft);
        badgeCountLabels[seat] = view.CountLabel;
        for (int i = 0; i < thinkingDots[seat].Count; i++)
        {
            var dot = thinkingDots[seat][i];
            SetActiveIfChanged(dot.gameObject, thinking);
            if (!thinking) continue;
            SetRectAbs(dot.rectTransform,
                tx + textW + 6f + i * 8f, center.y, 5f, 5f);
            SetGraphicColor(dot, WithA(GoldLight, 0.6f));
            dot.raycastTarget = false;
        }
        SetActiveIfChanged(view.LowHalo.gameObject, view.Low);
        SetActiveIfChanged(view.LowRing.gameObject, view.Low);
        SetActiveIfChanged(view.LowDisc.gameObject, view.Low);
        SetActiveIfChanged(view.LowLabel.gameObject, view.Low);
        if (view.Low)
        {
            float lpx = acx + ar - 2f;
            float lpy = center.y - ar + 2f;
            SetRectAbs(view.LowHalo.rectTransform,
                lpx, lpy, 26f, 26f);
            view.LowHalo.raycastTarget = false;
            SetRectAbs(view.LowRing.rectTransform,
                lpx, lpy, 18.6f, 18.6f);
            SetGraphicColor(view.LowRing, Color.white);
            view.LowRing.raycastTarget = false;
            SetRectAbs(view.LowDisc.rectTransform,
                lpx, lpy, 17f, 17f);
            SetGraphicColor(view.LowDisc, new Color(0.92f, 0.16f, 0.14f));
            view.LowDisc.raycastTarget = false;
            ResetLabelAbs(view.LowLabel, "!", 10f, Color.white,
                lpx, lpy, 17f, 14f);
        }
        bool showRank = view.FinishedIdx >= 0;
        SetActiveIfChanged(view.RankOuter.gameObject, showRank);
        SetActiveIfChanged(view.RankInner.gameObject, showRank);
        SetActiveIfChanged(view.RankLabel.gameObject, showRank);
        if (showRank)
        {
            string[] rankNames = { "头游", "二游", "三游", "末游" };
            Color[] rankCols =
            {
                new Color(0.92f, 0.30f, 0.18f),
                new Color(0.95f, 0.55f, 0.16f),
                new Color(0.25f, 0.48f, 0.85f),
                new Color(0.45f, 0.48f, 0.54f),
            };
            int fi = view.FinishedIdx;
            float lw = MeasureText(rankNames[fi], 11f) + 14f;
            float ly = center.y - rh / 2f - 1f +
                (seat == 2 ? 16f : 0f);
            SetRectAbs(view.RankOuter.rectTransform,
                acx, ly, lw, 20f);
            SetGraphicColor(view.RankOuter, GoldLight);
            view.RankOuter.raycastTarget = false;
            SetRectAbs(view.RankInner.rectTransform,
                acx, ly, lw - 2f, 18f);
            SetGraphicColor(view.RankInner, rankCols[fi]);
            view.RankInner.raycastTarget = false;
            ResetLabelAbs(view.RankLabel, rankNames[fi], 11f,
                Color.white, acx, ly, lw, 18f);
        }
    }

    // 过牌/已出完标记复用视图：每座位一份（边框+芯+字），
    // 段重建前摘回池里，下次用逐项重置尺寸/颜色/圆角/文字，
    // 过牌帧不再新建 3 个对象。
    private void ShowPlayedMarker(int seat, Transform parent,
        Vector2 center, string text, float fontSize, float tw,
        float th, Color borderCol, Color fg)
    {
        var view = playedMarkers[seat];
        if (view == null || view.Root == null || view.Border == null ||
            view.Core == null || view.Label == null)
        {
            view = new PlayedMarkerView();
            view.Root = new GameObject("PlayedMarker",
                typeof(RectTransform));
            view.Root.transform.SetParent(parent, false);
            view.Border = PanelIn(view.Root.transform, 0, 0, tw, th,
                borderCol, true, th / 2f);
            view.Core = PanelIn(view.Root.transform, 0, 0,
                tw - 2f, th - 2f, new Color(0f, 0f, 0f, 0.42f),
                true, th / 2f - 1f);
            view.Label = LabelIn(view.Root.transform, text, fontSize,
                fg, 0, 0, tw, th - 4f);
            playedMarkers[seat] = view;
        }
        else
        {
            view.Root.transform.SetParent(parent, false);
            view.Root.SetActive(true);
        }
        SetRectAbs(view.Root.GetComponent<RectTransform>(),
            center.x, center.y, tw, th);
        SetRectIn(view.Border.rectTransform,
            0, 0, tw, th);
        view.Border.sprite = RoundedSprite(th / 2f);
        view.Border.type = Image.Type.Sliced;
        view.Border.color = borderCol;
        view.Border.raycastTarget = false;
        SetRectIn(view.Core.GetComponent<RectTransform>(),
            0, 0, tw - 2f, th - 2f);
        view.Core.sprite = RoundedSprite(th / 2f - 1f);
        view.Core.type = Image.Type.Sliced;
        view.Core.color = new Color(0f, 0f, 0f, 0.42f);
        view.Core.raycastTarget = false;
        view.Label.gameObject.SetActive(true);
        ResetLabelIn(view.Label, text, fontSize, fg, 0, 0,
            tw, th - 4f);
    }

    // 出牌区单张池视图新建（UpdatePlayedZone 补缺与启动
    // 预建共用，结构逐项一致）：cw=36 同出牌区几何
    private PlayedCardView CreatePlayedCardView(Transform parent,
        Card card, float cx, float cy, bool isLast)
    {
        float cw = 39f;
        float ch = cw * 1.42f;
        var go = CardView(parent, card, cx, cy, cw,
            false, false, null, false, true);
        var faceT = go.transform.Find("CardFace");
        var shadowT = go.transform.Find("CardShadow");
        var holder = new GameObject("BadgeHolder",
            typeof(RectTransform));
        holder.transform.SetParent(go.transform, false);
        PlaceIn(holder, 0, 0, cw, ch);
        var dropAlpha = go.GetComponent<CanvasGroup>();
        if (dropAlpha == null) dropAlpha = go.AddComponent<CanvasGroup>();
        return new PlayedCardView
        {
            DropAlpha = dropAlpha,
            Root = go,
            Border = go.GetComponent<Image>(),
            Shadow = shadowT != null
                ? shadowT.GetComponent<Image>() : null,
            FaceRt = faceT != null
                ? faceT.GetComponent<RectTransform>()
                : null,
            FaceImg = faceT != null
                ? faceT.GetComponent<Image>() : null,
            Raw = faceT != null && faceT.childCount > 0
                ? faceT.GetChild(0).GetComponent<RawImage>()
                : null,
            BadgeHolder = holder,
            BadgeKey = null,
        };
    }

    private void HidePlayedCards(int seat)
    {
        foreach (var v in playedCardPools[seat])
            if (v.Root != null)
                SetActiveIfChanged(v.Root, false);
        var combo = playedComboViews[seat];
        if (combo != null)
        {
            if (combo.Panel != null)
                SetActiveIfChanged(combo.Panel.gameObject, false);
            if (combo.Label != null)
                SetActiveIfChanged(combo.Label.gameObject, false);
        }
    }

    // 出牌区原地更新：几何/颜色/角标与原 PlayedZone+CardView
    // 逐项一致（cw=36、选中金边 2.4、牌型标签在下方）。
    // 缺整图贴图时回退原销毁重建画法（程序画牌面）。
    private void ApplyDrop(PlayedCardView card, float elapsed)
    {
        var rt = (RectTransform)card.Root.transform;
        float u = FxCurve(elapsed / .30f, .45f, .05f, .65f, 1f);
        float fall = Mathf.Clamp01(u/.74f), rebound = Mathf.Clamp01((u-.74f)/.26f);
        float offset = Mathf.Lerp(.14f*SafeH,-4f,fall) + rebound*4f;
        rt.anchoredPosition = card.Rest + Vector2.up*offset;
        rt.localRotation = Quaternion.Euler(0,0,card.Tilt*(1f-fall));
        rt.localScale = new Vector3(1.1f-.06f*fall-.04f*rebound,1.1f-.18f*fall+.08f*rebound,1f);
        card.DropAlpha.alpha = Mathf.Clamp01(u/.30f);
    }

    private void UpdateDrops(float dt)
    {
        for (int seat=0;seat<4;seat++)
        {
            if (dropAges[seat]<0f) continue;
            var pool=playedCardPools[seat];
            dropAges[seat]+=dt;
            int n=playedCards[seat] == null ? 0 : playedCards[seat].Count;
            bool done = seat!=lastPlaySeat || n==0 || dropAges[seat] >= .3f+(n-1)*dropSteps[seat];
            for (int i=0;i<pool.Count;i++)
                if (pool[i].Root!=null && pool[i].Root.activeSelf)
                    ApplyDrop(pool[i],done ? 1f : dropAges[seat]-i*dropSteps[seat]);
            if (done) dropAges[seat]=-1f;
        }
    }

    private void UpdatePlayedZone(int seat, Transform parent)
    {
        Vector2 center = PlayedCenter(seat);
        if (passFlag[seat])
        {
            HidePlayedCards(seat);
            float tw = MeasureText("不出", 17f) + 32f;
            ShowPlayedMarker(seat, parent, center, "不出", 17f,
                tw, 34f, WithA(Cream, 0.35f), WithA(Cream, 0.9f));
            return;
        }
        var cards = playedCards[seat];
        if (cards == null || cards.Count == 0)
        {
            HidePlayedCards(seat);
            if (finished.Contains(seat))
            {
                float tw2 = MeasureText("已出完", 15f) + 28f;
                ShowPlayedMarker(seat, parent, center, "已出完",
                    15f, tw2, 30f, WithA(Gold, 0.55f), GoldLight);
            }
            else DetachPlayedMarker(seat);
            return;
        }
        DetachPlayedMarker(seat);
        float cw = 39f;
        float ch = cw * 1.42f;
        float radius = Mathf.Max(4f, cw * 0.12f);
        float step = cards.Count > 6 ? 14f : 19f;
        float total = cw + step * (cards.Count - 1);
        bool isLast = lastPlaySeat == seat;
        var pool = playedCardPools[seat];
        // 池内视图结构校验：任一损坏整池作废走新建
        for (int i = pool.Count - 1; i >= 0; i--)
            if (pool[i].Root == null || pool[i].Border == null ||
                pool[i].Raw == null ||
                pool[i].Root.transform.parent != parent)
                pool.RemoveAt(i);
        for (int i = 0; i < cards.Count; i++)
        {
            Card card = cards[i];
            string texName = CardTexName(card);
            var tex = texName.Length > 0 ? Tex(texName) : null;
            float cx = center.x - total / 2f + step * i + cw / 2f;
            float cy = center.y - 8f;
            if (tex == null)
            {
                // 缺图回退：隐藏池视图，原画法新建（极少发生）
                if (i < pool.Count)
                    SetActiveIfChanged(pool[i].Root, false);
                CardView(parent, card, cx, cy, cw, false, false, null, true, true);
                continue;
            }
            PlayedCardView v;
            if (i < pool.Count) v = pool[i];
            else
            {
                v = CreatePlayedCardView(parent, card, cx, cy,
                    isLast);
                pool.Add(v);
            }
            SetActiveIfChanged(v.Root, true);
            Place(v.Root, cx, cy, cw, ch);
            v.Tilt = i%2==0 ? 5f : -5f;
            v.Rest = ((RectTransform)v.Root.transform).anchoredPosition;
            ApplyDrop(v, dropAges[seat] < 0f ? 1f : dropAges[seat] - i * dropSteps[seat]);
            v.Root.transform.SetSiblingIndex(i);
            float inset = 0f; // 出牌无边框
            v.Border.sprite = RoundedSprite(radius);
            v.Border.type = Image.Type.Sliced;
            SetGraphicColor(v.Border, Color.clear);
            v.Border.raycastTarget = false;
            if (v.Shadow != null)
                SetGraphicColor(v.Shadow, WithA(NavyDeep, 0.35f));
            float iw = cw - inset * 2f, ih = ch - inset * 2f;
            if (v.FaceRt != null)
            {
                PlaceIn(v.FaceRt.gameObject, 0, 0, iw, ih);
                if (v.FaceImg != null)
                {
                    v.FaceImg.sprite = RoundedSprite(
                        Mathf.Max(2f, radius - inset));
                    v.FaceImg.type = Image.Type.Sliced;
                    v.FaceImg.raycastTarget = false;
                }
                if (v.Raw != null)
                {
                    PlaceIn(v.Raw.gameObject, 0, 0, iw, ih);
                    if (v.Raw.texture != tex) v.Raw.texture = tex;
                    v.Raw.uvRect = new Rect(0f, 0f, 1f, 1f);
                    SetGraphicColor(v.Raw, Color.white);
                    v.Raw.raycastTarget = false;
                }
            }
            // 级/配角标：键变才重画 holder 内 3 件，否则显隐
            bool joker = card.Rank == "大王" || card.Rank == "小王";
            string badgeKey = !joker &&
                card.Rank == GuandanEngine.RankText(roundLevel)
                ? (card.Suit == "♥" ? "配" : "级") + roundLevel
                : "";
            if (v.BadgeKey != badgeKey)
            {
                v.BadgeKey = badgeKey;
                Clear(v.BadgeHolder.transform);
                if (badgeKey != "")
                    DrawLevelBadge(v.BadgeHolder, card, cw, ch,
                        true);
            }
            SetActiveIfChanged(v.BadgeHolder, badgeKey != "");
        }
        for (int i = cards.Count; i < pool.Count; i++)
            SetActiveIfChanged(pool[i].Root, false);
        string label = comboName[seat] ?? "";
        var combo = playedComboViews[seat];
        if (label == "")
        {
            if (combo != null)
            {
                if (combo.Panel != null)
                    SetActiveIfChanged(combo.Panel.gameObject,
                        false);
                if (combo.Label != null)
                    SetActiveIfChanged(combo.Label.gameObject,
                        false);
            }
            return;
        }
        float tw3 = MeasureText(label, 11.5f) + 16f;
        float ly = center.y + ch / 2f - 5f + 9.5f;
        // Keep the combo name beside the play, clear of scaled action controls.
        if(seat==1 || seat==3){
            float offset=(total+tw3)*.5f+5f;
            // Place on the inside for long plays to avoid the seat portrait.
            float sign=seat==1 ? -1f : 1f;
            if(total+tw3*2>215f)sign=-sign;
            center.x+=sign*offset;
            ly=center.y-8f;
        }
        else if(seat==2){
            // Clear the clock and action row even when the player groups their hand later.
            ly=center.y-ch/2f-20f;
        }
        if (combo == null || combo.Panel == null ||
            combo.Label == null ||
            combo.Panel.transform.parent != parent)
        {
            combo = new PlayedComboView
            {
                Panel = Panel(parent, center.x, ly, tw3, 19f,
                    new Color(0f, 0f, 0f, 0.4f), true, false,
                    9.5f),
                Label = Label(parent, label, 11.5f, GoldLight,
                    center.x, ly, tw3, 17),
            };
            playedComboViews[seat] = combo;
        }
        SetActiveIfChanged(combo.Panel.gameObject, true);
        SetActiveIfChanged(combo.Label.gameObject, true);
        Place(combo.Panel.gameObject, center.x, ly, tw3, 19f);
        combo.Panel.sprite = RoundedSprite(9.5f);
        combo.Panel.type = Image.Type.Sliced;
        SetGraphicColor(combo.Panel,
            new Color(0f, 0f, 0f, 0.4f));
        combo.Panel.raycastTarget = false;
        ResetLabelAbs(combo.Label, label, 11.5f, GoldLight,
            center.x, ly, tw3, 17f);
        combo.Panel.transform.SetSiblingIndex(cards.Count);
        combo.Label.transform.SetSiblingIndex(cards.Count + 1);
    }

    // 四花色同花顺可用性（缓存）：只取决于手牌与级牌，
    // AI 回合间手牌没变时直接用缓存，免四遍全枚举
    // 手牌集合签名（与顺序无关）：理牌展平/快照重排不重算
    private ulong HandSetSig()
    {
        ulong sum = 0, xors = 0;
        for (int i = 0; i < Hand.Count; i++)
        {
            Card c = Hand[i];
            ulong v = (ulong)(c.Id.HasValue ? c.Id.Value + 1000
                : (c.Rank.GetHashCode() * 31 + c.Suit.GetHashCode()));
            unchecked
            {
                v *= 11400714819323198485UL;
                v ^= v >> 29;
                sum += v;
                xors ^= v;
            }
        }
        ulong h = SigMix(14695981039346656037UL, Hand.Count);
        h = SigMix(h, (int)(sum & 0xffffffffUL));
        h = SigMix(h, (int)(sum >> 32));
        h = SigMix(h, (int)(xors & 0xffffffffUL));
        h = SigMix(h, (int)(xors >> 32));
        return h;
    }

    private bool SuitHas(int idx)
    {
        ulong h = HandSetSig();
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

    private void BuildStaticBottom()
    {
        float barCy = SafeH - 23f;
        Color barCol = btnStyle == "esport"
            ? new Color(0.04f, 0.03f, 0.10f, 0.80f)
            : new Color(0.02f, 0.10f, 0.08f, 0.78f);
        // 背景 y=SafeH-48 高50，金线在顶部
        Panel(staticBottomLayer, W / 2f, barCy, W, 50f, barCol, false);
        Panel(staticBottomLayer, W / 2f, SafeH - 48f, W, 1f,
            btnStyle == "esport" ? new Color(0.20f, 0.85f, 1.0f, 0.55f)
                : WithA(Gold, 0.45f), false);

    }

    private void BuildSuitButtons()
    {
        float barCy = SafeH - 23f;
        suitParts.Clear();
        suitRingImgs.Clear();
        // 花色按钮：一键选该花色同花顺；环厚3.5 芯d35，有同花顺光晕r24.5，
        // 非己方回合 alpha0.75，发牌期按可用着色
        string[] suits = { "♠", "♥", "♣", "♦" };
        float sx = W / 2f - (42f * 4f + 10f * 3f) / 2f;
        // 明暗由 ApplySuitAlpha 原地改，构建按 alpha=1 登记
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
                ? new Color(0.72f, 0.30f, 1.0f, 0.32f)
                : new Color(1.0f, 0.78f, 0.25f, 0.28f);
            // 按压/明暗隔离：阴影+光晕进独立子画布（不随按压
            // 缩放，与原一致；回合明暗改色只重排本钮装饰，不
            // 标脏根画布），环/芯/字进按压视觉子画布，根节点
            // 透明命中图留在根画布保射线序与浮层遮挡。
            var decorGo = new GameObject("SuitDecor",
                typeof(RectTransform), typeof(Canvas));
            decorGo.transform.SetParent(staticSuitLayer, false);
            Place(decorGo, ccx, barCy, 42f, 42f);
            var sh = PanelIn(decorGo.transform, 0, 3f, 42f, 42f,
                new Color(0f, 0f, 0f, 0.40f), true, 21f);
            sh.sprite = circleSprite;
            suitParts.Add(new SuitPart { Img = sh,
                Col = new Color(0f, 0f, 0f, 0.40f),
                ScaleAlpha = true });
            // 光晕常驻建好按可用性显隐：可用性变化走
            // TryUpdateSuitInPlace 换色，不整段重建
            var glow = PanelIn(decorGo.transform, 0, 0, 49f, 49f,
                glowCol, true, 24.5f);
            glow.sprite = circleSprite;
            glow.gameObject.SetActive(has);
            var glowPart = new SuitPart { Img = glow,
                Col = glowCol, ScaleAlpha = true };
            suitParts.Add(glowPart);
            var ringGo = new GameObject("SuitBtn", typeof(RectTransform),
                typeof(Image), typeof(Button));
            ringGo.transform.SetParent(staticSuitLayer, false);
            Place(ringGo, ccx, barCy, 42f, 42f);
            var hitImg = ringGo.GetComponent<Image>();
            hitImg.color = new Color(0f, 0f, 0f, 0f);
            CanvasGroup suitGroup;
            Transform visual = MakePressVisual(ringGo, 42f, 42f, 1f,
                out suitGroup);
            var ringImg = PanelIn(visual, 0, 0, 42f, 42f,
                ringCol, true, 21f);
            ringImg.sprite = circleSprite;
            var ringPart = new SuitPart { Img = ringImg,
                Col = ringCol, ScaleAlpha = true };
            suitParts.Add(ringPart);
            suitRingImgs.Add(hitImg);
            var core = PanelIn(visual, 0, 0, 35f, 35f,
                coreCol, true, 17.5f);
            core.sprite = circleSprite;
            var corePart = new SuitPart { Img = core,
                Col = coreCol, ScaleAlpha = true };
            suitParts.Add(corePart);
            Color fg = has
                ? (red ? new Color(1.0f, 0.36f, 0.42f) : Cream)
                : new Color(0.42f, 0.45f, 0.50f);
            var suitLabel = LabelIn(visual, suit, 20f,
                fg, 0, 0, 42, 42);
            var labelPart = new SuitPart { Txt = suitLabel,
                Col = fg, ScaleAlpha = !has };
            suitParts.Add(labelPart);
            suitViews[i] = new SuitView
            {
                Glow = glowPart, Ring = ringPart, Core = corePart,
                Label = labelPart,
            };
            hitImg.raycastTarget = IsMyTurn; // 非己方回合不拦截点按
            var sbtn = ringGo.GetComponent<Button>();
            sbtn.targetGraphic = hitImg;
            sbtn.transition = Selectable.Transition.None;
            string captured = suit;
            sbtn.onClick.AddListener(() => SuitPick(captured));
            var suitPress = ringGo.AddComponent<PressScale>();
            suitPress.Scale = 0.94f;
            suitPress.Target = visual;
        }
        suitViewStyle = btnStyle;
        suitViewSafeM = safeM;
        suitViewSafeB = safeB;
    }

    // 花色钮明暗/可点原地更新：回合翻转只改颜色不重建整段
    private void ApplySuitAlpha()
    {
        float suitAlpha = IsMyTurn ? 1f : 0.75f;
        foreach (var part in suitParts)
        {
            Color c = WithA(part.Col,
                part.Col.a * (part.ScaleAlpha ? suitAlpha : 1f));
            if (part.Img != null) SetGraphicColor(part.Img, c);
            else if (part.Txt != null) SetGraphicColor(part.Txt, c);
        }
        foreach (var ring in suitRingImgs)
            if (ring != null && ring.raycastTarget != IsMyTurn)
                ring.raycastTarget = IsMyTurn;
    }

    // 底栏段刷新：结构签名(风格/安全区/联机附加钮/面板
    // 开关)不变时托管/理牌只原地改，不销毁重建——连点
    // 每下原重建两钮约30件+Clear(panelLayer)，静段
    // 3.6-6.8ms超8.3预算、下一帧呈现掉60；且按压中途
    // 状态翻转重建会吞掉这次点击(58.45日志实锤)
    private void RefreshBottomBtnSection()
    {
        ulong sig = StaticBottomBtnSig();
        if (staticSectionValid[13] && sig == staticSectionSigs[13]
            && ActiveChildCount(staticBottomBtnLayer)
                == staticSectionChildCounts[13])
            return;
        if (TryUpdateBottomBtnsInPlace())
        {
            staticSectionSigs[13] = sig;
            staticSectionValid[13] = true;
            staticSectionChildCounts[13] =
                ActiveChildCount(staticBottomBtnLayer);
            return;
        }
        Clear(staticBottomBtnLayer);
        bottomBtnViews[0] = null;
        bottomBtnViews[1] = null;
        bottomBtnStructValid = false;
        BuildBottomButtons();
        staticSectionSigs[13] = sig;
        staticSectionValid[13] = true;
        staticSectionChildCounts[13] =
            ActiveChildCount(staticBottomBtnLayer);
    }

    private bool TryUpdateBottomBtnsInPlace()
    {
        if (!bottomBtnStructValid
            || bottomBtnStructSig != StaticBottomBtnSig(false))
            return false;
        for (int i = 0; i < 2; i++)
        {
            var v = bottomBtnViews[i];
            if (v == null || v.Btn == null || v.Border == null
                || v.Inner == null || v.Label == null
                || v.Visual == null
                || v.Btn.transform.parent != staticBottomBtnLayer)
                return false;
        }
        float barCy = SafeH - 23f;
        string trusteeLabel = trustee ? "托管中" : "托管";
        string sortLabel = grouped ? "还原" : "理牌";
        float tw1 = MeasureText(trusteeLabel, 14.5f) + 30f;
        float tw2 = MeasureText(sortLabel, 14.5f) + 30f;
        PlaceBottomBtn(bottomBtnViews[0],
            bottomBtnRightEdge - tw2 - 8f - tw1 / 2f, barCy, tw1);
        PlaceBottomBtn(bottomBtnViews[1],
            bottomBtnRightEdge - tw2 / 2f, barCy, tw2);
        SetBottomBtnState(bottomBtnViews[0], trusteeLabel,
            trustee, false, true);
        SetBottomBtnState(bottomBtnViews[1], sortLabel,
            false, !RoomCfg.Arrange, RoomCfg.Arrange);
        return true;
    }

    private void PlaceBottomBtn(ActionBtnView v, float cx,
        float cy, float w)
    {
        float h = 36f;
        SetRectAbs(v.Btn.GetComponent<RectTransform>(), cx, cy,
            w, h);
        SetRectIn(v.Visual.GetComponent<RectTransform>(),
            0f, 0f, w, h);
        SetRectIn(v.Border.GetComponent<RectTransform>(),
            0f, 0f, w, h);
        if (v.Shadow != null)
            SetRectIn(v.Shadow.GetComponent<RectTransform>(),
                0f, 3f, w, h);
        bool esport = btnStyle == "esport";
        float inset = esport ? 1.8f : 2f;
        SetRectIn(v.Inner.GetComponent<RectTransform>(), 0f, 0f,
            w - inset * 2f, h - inset * 2f);
        // 标签不能走 SetRectIn：StyleText 是 2 倍字号+
        // TextBaseScale 缩放、sizeDelta 已放大 inv 倍，
        // SetRectCore 会把缩放重置为 1 且框宽减半，字
        // 变两倍大挤成竖排（19:08 包右下托管/理牌变形
        // 实锤）。按 StyleText 同口径原地设几何。
        {
            var lrt = v.Label.GetComponent<RectTransform>();
            float inv = 1f / TextBaseScale(14.5f);
            var lsize = new Vector2((w - 8f) * inv,
                (h - 4f) * inv);
            if (lrt.sizeDelta != lsize) lrt.sizeDelta = lsize;
            if (lrt.anchoredPosition != Vector2.zero)
                lrt.anchoredPosition = Vector2.zero;
            float bs = TextBaseScale(14.5f);
            var lsc = new Vector3(bs, bs, 1f);
            if (lrt.localScale != lsc) lrt.localScale = lsc;
            if (v.Label.horizontalOverflow
                != HorizontalWrapMode.Overflow)
                v.Label.horizontalOverflow =
                    HorizontalWrapMode.Overflow;
        }
        if (!esport && v.Decor.Count == 8)
        {
            float lw = w - 10f, lh = h - 10f;
            SetRectIn(v.Decor[0].GetComponent<RectTransform>(),
                0f, -lh / 2f, lw, 1f);
            SetRectIn(v.Decor[1].GetComponent<RectTransform>(),
                0f, lh / 2f, lw, 1f);
            SetRectIn(v.Decor[2].GetComponent<RectTransform>(),
                -lw / 2f, 0f, 1f, lh);
            SetRectIn(v.Decor[3].GetComponent<RectTransform>(),
                lw / 2f, 0f, 1f, lh);
            float[] rx = { -w / 2f + 9f, w / 2f - 9f,
                -w / 2f + 9f, w / 2f - 9f };
            float[] ry = { -h / 2f + 9f, -h / 2f + 9f,
                h / 2f - 9f, h / 2f - 9f };
            for (int i = 0; i < 4; i++)
                SetRectIn(
                    v.Decor[4 + i].GetComponent<RectTransform>(),
                    rx[i], ry[i], 9f, 9f);
        }
        else if (esport && v.Decor.Count == 1)
        {
            float cut = Mathf.Min(14f, h * 0.32f);
            float ax1 = w / 2f - cut - 10f, ay1 = h / 2f - 1.8f;
            float ax2 = w / 2f - 1.8f, ay2 = h / 2f - cut + 8f;
            float alen = Mathf.Sqrt((ax2 - ax1) * (ax2 - ax1)
                + (ay2 - ay1) * (ay2 - ay1));
            var acc = v.Decor[0];
            SetRectIn(acc.GetComponent<RectTransform>(),
                (ax1 + ax2) / 2f, (ay1 + ay2) / 2f, alen, 2.2f);
            acc.transform.localRotation = Quaternion.Euler(0, 0,
                Mathf.Atan2(-(ay2 - ay1), ax2 - ax1)
                    * Mathf.Rad2Deg);
        }
    }

    // 原地切底栏钮态，逐项与 Btn(prominent/dim/enabled)
    // 重建一致；InnerOn=prominent芯 InnerOff=普通/禁用芯
    private void SetBottomBtnState(ActionBtnView v, string label,
        bool prominent, bool dim, bool enabled)
    {
        bool esport = btnStyle == "esport";
        if (v.Label.text != label) v.Label.text = label;
        v.Inner.sprite = prominent ? v.InnerOn
            : dim ? v.InnerOff : v.InnerNormal;
        v.Inner.color = Color.white;
        if (esport)
            v.Border.color = dim
                ? new Color(0.35f, 0.38f, 0.43f)
                : prominent ? new Color(0.72f, 0.30f, 1.0f)
                : Neon;
        if (v.Shadow != null)
            v.Shadow.color = esport && prominent
                ? new Color(0.72f, 0.30f, 1.0f, 0.26f)
                : new Color(0f, 0f, 0f, 0.45f);
        if (!esport)
            for (int i = 0; i < v.Decor.Count; i++)
                v.Decor[i].color = new Color(0.98f, 0.82f, 0.45f,
                    i < 4 ? (dim ? 0.35f : 0.65f)
                        : (dim ? 0.4f : 0.9f));
        else if (v.Decor.Count > 0)
            v.Decor[0].color = dim
                ? new Color(0.35f, 0.38f, 0.43f)
                : prominent ? new Color(0.72f, 0.30f, 1.0f)
                : Neon;
        Color fg = prominent
            ? (esport ? Color.white
                : new Color(1.0f, 0.93f, 0.78f))
            : StyleFg();
        if (dim || !enabled) fg = WithA(fg, 0.45f);
        v.Label.color = fg;
        v.Btn.interactable = enabled && !dim;
    }

    private ActionBtnView CaptureBottomBtn(Button btn)
    {
        if (btn == null) return null;
        var visual = btn.transform.Find("PressVisual");
        if (visual == null) return null;
        var view = new ActionBtnView
        {
            Btn = btn,
            Hit = btn.GetComponent<Image>(),
            Press = btn.GetComponent<PressScale>(),
            Visual = visual,
        };
        bool seenShadow = false;
        for (int i = 0; i < visual.childCount; i++)
        {
            var child = visual.GetChild(i);
            if (child.name == "Border")
                view.Border = child.GetComponent<Image>();
            else if (child.name == "GradPanel")
                view.Inner = child.GetComponent<Image>();
            else if (child.name == "Label")
                view.Label = child.GetComponent<Text>();
            else if (child.name == "Panel")
            {
                if (!seenShadow)
                {
                    seenShadow = true;
                    view.Shadow = child.GetComponent<Image>();
                    continue;
                }
                var img = child.GetComponent<Image>();
                if (img != null) view.Decor.Add(img);
            }
        }
        bool esport = btnStyle == "esport";
        if (view.Border == null || view.Inner == null
            || view.Label == null
            || view.Decor.Count != (esport ? 1 : 8))
            return null;
        float h = 36f;
        float cut = Mathf.Min(14f, h * 0.32f);
        if (esport)
        {
            view.InnerOn = CutGradSprite(
                new Color(0.05f, 0.45f, 0.95f),
                new Color(0.45f, 0.16f, 0.85f), cut - 1.8f);
            view.InnerNormal = CutGradSprite(EsportCore,
                EsportCore, cut - 1.8f);
            var dimCore = new Color(0.10f, 0.11f, 0.16f);
            view.InnerOff = CutGradSprite(dimCore, dimCore,
                cut - 1.8f);
        }
        else
        {
            view.InnerOn = GradRoundedSprite(
                new Color(0.80f, 0.18f, 0.10f),
                new Color(0.52f, 0.07f, 0.05f), 8f);
            view.InnerNormal = GradRoundedSprite(
                new Color(0.07f, 0.38f, 0.28f),
                new Color(0.02f, 0.20f, 0.15f), 8f);
            view.InnerOff = GradRoundedSprite(
                new Color(0.20f, 0.26f, 0.23f),
                new Color(0.11f, 0.15f, 0.13f), 8f);
        }
        return view;
    }

    private void BuildBottomButtons()
    {
        float barCy = SafeH - 23f;
        // 右下：托管 + 理牌/还原（宽=实测+30，右缘 W-safeM-12，字14.5）
        string trusteeLabel = trustee ? "托管中" : "托管";
        string sortLabel = grouped ? "还原" : "理牌";
        float tw1 = MeasureText(trusteeLabel, 14.5f) + 30f;
        float tw2 = MeasureText(sortLabel, 14.5f) + 30f;
        float rightEdge = W - safeM - 12f;
        rightEdge -= LanExtraTableButtons(rightEdge, barCy,
            staticBottomBtnLayer);
        bottomBtnRightEdge = rightEdge;
        var trusteeBtn = Btn(staticBottomBtnLayer, trusteeLabel,
            rightEdge - tw2 - 8f - tw1 / 2f, barCy, tw1, 36f, trustee,
            14.5f, () => SetTrustee(!trustee), true, null, false,
            0f, float.NaN, float.NaN, 1f, false, true, true);
        var sortBtn = Btn(staticBottomBtnLayer, sortLabel,
            rightEdge - tw2 / 2f, barCy, tw2, 36f, false, 14.5f, SortToggle,
            RoomCfg.Arrange, null, !RoomCfg.Arrange,
            0f, float.NaN, float.NaN, 1f, false, true, true);
        bottomBtnViews[0] = CaptureBottomBtn(trusteeBtn);
        bottomBtnViews[1] = CaptureBottomBtn(sortBtn);
        bottomBtnStructSig = StaticBottomBtnSig(false);
        bottomBtnStructValid = bottomBtnViews[0] != null
            && bottomBtnViews[1] != null;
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
        h = SigMix(h, roundLevel);
        bool viewing = ViewingPartner();
        h = SigMix(h, viewing ? 1 : 0);
        if (viewing)
            return SigMixCards(h, hands[2], false);
        // trustee/noBeat 不进签名：变暗原地改色、大字独立层
        // 显隐（ApplyHandDim/RefreshHandBigText），进出不再
        // 全量重建手牌（过牌掉帧最重路径）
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
        long segT = SegBegin();
        RefreshHandInner();
        SegEnd(ref segHand, segT);
    }

    private void RefreshHandInner()
    {
        // 理牌列为空时原构建内会先 RefreshGrouped（并展平手牌）；
        // 提前到签名之前，签名才反映刷新后的列结构，终态不变
        if (grouped && groupedGroups.Count == 0 && state == "table" &&
            phase != "dealing" && !ViewingPartner() && Hand.Count > 0)
            RefreshGrouped();
        // 变暗/大字先原地套用（noBeat/trustee 进出只改色+
        // 换大字层，不重建手牌）；视图对不上 dimOk=false
        // 时下面不走跳过/增量，回退全量重建
        // 发牌期/首页手牌视图已隐藏入池，不必逐张改色，
        // 落定复用时 ResetHandCardFace 统一套变暗
        bool dimOk = state != "table" || phase == "dealing"
            ? true : ApplyHandDim(trustee || noBeat);
        RefreshHandBigText();
        // 落定快速路径：级牌提示期已把手牌视图建好并分批
        // 激活（UpdateDealing），此处只校验 id 顺序/牌宽/
        // 级牌/激活态全对就登记签名跳过重建；任一对不上
        // （联机快照换牌等）作废预备走下面原路径。变暗已
        // 由上面 ApplyHandDim 原地套用。
        if (dealHandReady && state == "table" &&
            phase != "dealing")
        {
            dealHandReady = false;
            bool readyOk = dimOk && !grouped &&
                !ViewingPartner() && selectedIds.Count == 0 &&
                Hand.Count > 0 &&
                handCardViews.Count == Hand.Count;
            float cwNow = CardW();
            for (int i = 0; readyOk && i < Hand.Count; i++)
            {
                var v = handCardViews[i];
                readyOk = v.Rt != null &&
                    v.Rt.gameObject.activeSelf && !v.Sel &&
                    v.Id == (Hand[i].Id.HasValue
                        ? Hand[i].Id.Value : -1) &&
                    Mathf.Abs(v.Cw - cwNow) < 0.01f &&
                    v.RoundLevel == roundLevel;
            }
            if (readyOk)
            {
                handSig = HandSignature();
                handSigValid = true;
                handSigNoSel = HandSignature(false);
                handSigNoSelValid = true;
                handChildCount = ActiveChildCount(handLayer);
                return;
            }
        }
        ulong sig = HandSignature();
        if (dimOk && handSigValid && sig == handSig &&
            ActiveChildCount(handLayer) == handChildCount)
            return; // 输入没变：不销毁重建
        // 只变选中（点牌/滑动/提示/花色钮/空白清空）：原地
        // 改变化那几张，不整层销毁重建。其余输入任一变化
        // （手牌/理牌列/托管/无牌可管/安全区等）走全量重建。
        ulong sigNoSel = HandSignature(false);
        if (dimOk && handSigNoSelValid && sigNoSel == handSigNoSel &&
            ActiveChildCount(handLayer) == handChildCount &&
            Hand.Count > 0 && handCardViews.Count == Hand.Count &&
            ApplyHandSelection())
        {
            handSig = sig;
            handSigValid = true;
            return;
        }
        RefreshHandBuild();
        handSig = sig;
        handSigValid = true;
        handSigNoSel = sigNoSel;
        handSigNoSelValid = true;
        handChildCount = ActiveChildCount(handLayer);
    }

    private HandCardView RegisterHandCard(GameObject go, Card card,
        float cw, bool sel, bool dim, float lift)
    {
        // 每张手牌独立子画布：选中增量更新只改变化那几张，
        // 但原先同属手牌子画布，改一张的颜色/位置就标脏
        // 整层，27 张约 170 个图形全量重排批处理（点牌仍
        // 掉帧的剩余主因）。隔离后只重排变化那张的数个
        // 子件。无 GraphicRaycaster（手牌点选走坐标判定，
        // 同手牌层），层级顺序不变（同各层子画布既有模式）；
        // peek 的 CanvasGroup 加在同一子件上，与 Canvas 共存。
        if (go.GetComponent<Canvas>() == null)
            go.AddComponent<Canvas>();
        // peek 的 CanvasGroup 建牌时就挂好并登记：原先第一次
        // 按空白才逐张 AddComponent（约 30~40 个）+遍历，
        // 正落在点空白取消选中那一帧
        var peekCg = go.GetComponent<CanvasGroup>();
        if (peekCg == null) peekCg = go.AddComponent<CanvasGroup>();
        peekCg.blocksRaycasts = false;
        peekCg.interactable = false;
        peekGroups.Add(peekCg);
        peekGroupBigText.Add(false);
        var rt = go.GetComponent<RectTransform>();
        var faceT = go.transform.Find("CardFace");
        var shadowT = go.transform.Find("CardShadow");
        // Joker 字段现表示「整图牌面」（经典全套牌都是整图），
        // 选中增量更新时同步图层尺寸与裁切
        string texName = CardTexName(card);
        var tex = texName.Length > 0 ? Tex(texName) : null;
        bool joker = tex != null;
        var view = new HandCardView
        {
            Id = card.Id.HasValue ? card.Id.Value : -1,
            Rt = rt,
            Border = go.GetComponent<Image>(),
            Shadow = shadowT != null
                ? shadowT.GetComponent<Image>() : null,
            FaceRt = faceT != null
                ? faceT.GetComponent<RectTransform>() : null,
            FaceImg = faceT != null
                ? faceT.GetComponent<Image>() : null,
            FaceRaw = faceT != null && faceT.childCount > 0
                ? faceT.GetChild(0).GetComponent<RawImage>() : null,
            BaseY = rt.anchoredPosition.y - (sel ? lift : 0f),
            // 存满抬升量（理牌 8/平铺 12），不能存当前 lift：
            // 建时未选中的牌 lift=0，增量选中时就抬不起来
            Lift = grouped ? 8f : 12f,
            Cw = cw,
            Sel = sel,
            Dim = dim,
            Joker = joker,
            PeekCg = peekCg,
            RoundLevel = roundLevel,
        };
        handCardViews.Add(view);
        return view;
    }

    // 原地套用当前选中状态到已建手牌视图（与 CardView 选中
    // 绘制逐项一致：抬升/金边色/阴影色/牌面内缩与圆角）。
    // 视图与手牌对不上返回 false，调用方回退全量重建。
    private bool ApplyHandSelection()
    {
        foreach (var v in handCardViews)
            if (v.Rt == null || v.Border == null) return false;
        foreach (var t in handTagViews)
            if (t.PanelRt == null || t.LabelRt == null) return false;
        // 理牌列标签跟随列底牌抬升（理牌抬升量 8）
        foreach (var t in handTagViews)
        {
            bool sel = t.CardId >= 0 && selectedIds.Contains(t.CardId);
            if (sel == t.Sel) continue;
            t.Sel = sel;
            var pp = t.PanelRt.anchoredPosition;
            pp.y = t.PanelBaseY + (sel ? 8f : 0f);
            t.PanelRt.anchoredPosition = pp;
            var lp = t.LabelRt.anchoredPosition;
            lp.y = t.LabelBaseY + (sel ? 8f : 0f);
            t.LabelRt.anchoredPosition = lp;
        }
        foreach (var v in handCardViews)
        {
            bool sel = v.Id >= 0 && selectedIds.Contains(v.Id);
            if (sel == v.Sel) continue;
            v.Sel = sel;
            var pos = v.Rt.anchoredPosition;
            pos.y = v.BaseY + (sel ? v.Lift : 0f);
            v.Rt.anchoredPosition = pos;
            v.Border.color = sel ? AccentText()
                : new Color(GoldDark.r, GoldDark.g, GoldDark.b, 0.38f);
            if (v.Shadow != null)
                v.Shadow.color = sel ? WithA(AccentText(), .85f)
                    : WithA(NavyDeep, 0.35f);
            if (v.FaceRt != null)
            {
                float ch = v.Cw * 1.42f;
                float radius = Mathf.Max(4f, v.Cw * 0.12f);
                float inset = sel ? 2.4f : 0.8f;
                float iw = v.Cw - inset * 2f;
                float ih = ch - inset * 2f;
                v.FaceRt.sizeDelta = new Vector2(iw, ih);
                if (v.FaceImg != null)
                {
                    if (v.Joker)
                        v.FaceImg.sprite = RoundedSprite(
                            Mathf.Max(2f, radius - inset));
                    else
                        v.FaceImg.sprite = GradRoundedSprite(
                            v.Dim ? new Color(0.82f, 0.82f, 0.84f)
                                : Color.white,
                            v.Dim ? new Color(0.70f, 0.70f, 0.72f)
                                : new Color(0.96f, 0.94f, 0.88f),
                            Mathf.Min(Mathf.Max(2f, radius - inset),
                                ih / 2f));
                }
                // 大小王图层随牌面内缩同步尺寸与裁切
                if (v.Joker && v.FaceRt.childCount > 0)
                {
                    var rawRt = v.FaceRt.GetChild(0)
                        .GetComponent<RectTransform>();
                    if (rawRt != null)
                        rawRt.sizeDelta = new Vector2(iw, ih);
                    var raw = v.FaceRt.GetChild(0)
                        .GetComponent<RawImage>();
                    // 整图全幅映射（同 CardView，不按导入后
                    // 贴图尺寸裁切，防角标被裁）
                    if (raw != null)
                        raw.uvRect = new Rect(0f, 0f, 1f, 1f);
                }
            }
        }
        return true;
    }

    // noBeat/trustee 变暗原地改色：整图牌面只改 RawImage
    // 颜色（与 CardView dimmed 逐项一致），不重建手牌。
    // 视图与手牌对不上或缺图回退画法时返回 false 走全量。
    private bool ApplyHandDim(bool dim)
    {
        if (ViewingPartner() || Hand.Count == 0) return true;
        if (handCardViews.Count != Hand.Count) return false;
        foreach (var v in handCardViews)
        {
            if (v.Rt == null || v.Border == null) return false;
            if (v.Dim == dim) continue;
            if (!v.Joker || v.FaceRaw == null) return false;
            v.Dim = dim;
            v.FaceRaw.color = dim
                ? new Color(0.84f, 0.84f, 0.87f) : Color.white;
        }
        return true;
    }

    // 手牌大字（当前没有大过上家的牌/取消托管/对家的牌）
    // 独立层显隐：状态没变不重建，peek 不淡本层
    private void RefreshHandBigText()
    {
        int kind;
        if (state != "table" || phase == "dealing") kind = 0;
        else if (ViewingPartner()) kind = 1;
        else if (Hand.Count == 0) kind = 0;
        else if (noBeat && !trustee) kind = 2;
        else if (trustee) kind = 3;
        else kind = 0;
        int key = kind * 1000000 +
            Mathf.RoundToInt(CardW() * 4f) * 1000 +
            Mathf.RoundToInt(safeB * 4f);
        if (key == handBigTextKey &&
            (handTextLayer == null ||
             ActiveChildCount(handTextLayer) ==
                 (kind == 0 ? 0 : 2)))
            return;
        handBigTextKey = key;
        if (handTextLayer == null) return;
        Clear(handTextLayer);
        float cw = CardW();
        if (kind == 1)
        {
            GoldBigText("对家的牌", 34);
        }
        else if (kind == 2)
        {
            float cy = HandTop() + HandH() - 6f - cw * 0.71f;
            Label(handTextLayer, "当前没有大过上家的牌", 25,
                GoldLight, W / 2f, cy - 12f, 520, 32,
                TextAnchor.MiddleCenter, true);
            Label(handTextLayer, "（点击空白处过牌）", 16,
                GoldLight, W / 2f, cy + 16f, 520, 24);
        }
        else if (kind == 3)
        {
            GoldBigText("取消托管", 36);
        }
    }

    // 手牌视图复用：当前手牌每张都能在已建视图/池里按 id
    // 找到（理牌/还原同手牌、出牌后剩余子集）时，只改位置/
    // 层级/选中/变暗/标签，不销毁重建。任一对不上返回 false
    // 走原全量重建。几何公式与 RefreshHandBuild 逐项一致。
    private bool TryReuseHandViews()
    {
        // dealHandPrebuilding：级牌提示期提前建手牌（见
        // UpdateDealing），其余发牌期仍不画手牌
        if (state != "table" ||
            (phase == "dealing" && !dealHandPrebuilding) ||
            ViewingPartner() || Hand.Count == 0)
            return false;
        float cw = CardW();
        float ch = cw * 1.42f;
        float bottom = HandTop() + HandH() - 6f;
        var byId = new Dictionary<int, HandCardView>();
        var allRegistered = new List<HandCardView>();
        foreach (var v in handCardViews)
            if (!allRegistered.Contains(v)) allRegistered.Add(v);
        foreach (var v in handCardPool)
            if (!allRegistered.Contains(v)) allRegistered.Add(v);
        foreach (var v in allRegistered)
            if (v.Id >= 0 && v.Rt != null && v.Border != null &&
                v.Rt.parent == handLayer &&
                Mathf.Abs(v.Cw - cw) < 0.01f &&
                v.RoundLevel == roundLevel && v.PeekCg != null &&
                !byId.ContainsKey(v.Id))
                byId[v.Id] = v;
        // 跨局复用：新一局手牌 id 全变，按 id 找不到时用
        // spare 整图视图换贴图/角标顶替（落定手牌段 8-13ms
        // 主源：原发牌期整层销毁、落定新建 27 张）。缺图
        // 回退画法的视图无 FaceRaw，不作 spare。
        var byIdViews = new HashSet<HandCardView>(byId.Values);
        var spares = new List<HandCardView>();
        foreach (var v in allRegistered)
            if (!byIdViews.Contains(v) && v.Rt != null &&
                v.Border != null && v.FaceRaw != null &&
                v.Rt.parent == handLayer &&
                Mathf.Abs(v.Cw - cw) < 0.01f && v.PeekCg != null)
                spares.Add(v);
        var assigned = new Dictionary<int, HandCardView>();
        var resetViews = new HashSet<HandCardView>();
        foreach (var c in Hand)
        {
            if (!c.Id.HasValue) return false;
            HandCardView v;
            if (byId.TryGetValue(c.Id.Value, out v))
            {
                assigned[c.Id.Value] = v;
                continue;
            }
            string texName = CardTexName(c);
            if (spares.Count == 0 || texName.Length == 0 ||
                Tex(texName) == null)
            {
                // 池不够（首局/首页预建一半）或缺图：只新建
                // 缺的这一张补齐，不再整层销毁已建视图重来
                // （原回退全量构建 Clear 掉预建池，落定帧
                // 27 张全新建）。新视图登记后摘出当前列表，
                // 由下面统一排位/登记。
                var go = CardView(handLayer, c, W / 2f, bottom,
                    cw, false, trustee || noBeat);
                v = RegisterHandCard(go, c, cw, false,
                    trustee || noBeat, 0f);
                handCardViews.Remove(v);
                peekGroups.RemoveAt(peekGroups.Count - 1);
                peekGroupBigText.RemoveAt(
                    peekGroupBigText.Count - 1);
                allRegistered.Add(v);
                assigned[c.Id.Value] = v;
                continue;
            }
            v = spares[spares.Count - 1];
            spares.RemoveAt(spares.Count - 1);
            assigned[c.Id.Value] = v;
            resetViews.Add(v);
        }
        if (grouped && groupedGroups.Count == 0) RefreshGrouped();

        // 计算目标布局（绘制顺序与原构建一致）
        var order = new List<HandCardView>();
        var orderCards = new List<Card>();
        var posX = new List<float>();
        var posY = new List<float>();
        var tagSpecs = new List<object[]>();
        if (grouped)
        {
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
            float capH = GroupedHeight();
            float stepY = cw * 0.40f;
            if (maxCount > 1)
                stepY = Mathf.Max(6f,
                    Mathf.Min(stepY, (capH - ch) / (maxCount - 1)));
            for (int col = 0; col < groupedGroups.Count; col++)
            {
                var grp = groupedGroups[col];
                float gx = x0 + col * (cw + gap) + cw / 2f;
                for (int row = grp.Cards.Count - 1; row >= 0; row--)
                {
                    Card card = grp.Cards[row];
                    if (!card.Id.HasValue ||
                        !assigned.ContainsKey(card.Id.Value))
                        return false;
                    order.Add(assigned[card.Id.Value]);
                    orderCards.Add(card);
                    posX.Add(gx);
                    posY.Add(bottom - ch / 2f - row * stepY);
                }
                string tag = grp.Label ?? "";
                if (tag != "" && grp.Cards.Count > 0)
                {
                    Card bc = grp.Cards[0];
                    float tagH = tag.Length * 11f + 7f;
                    tagSpecs.Add(new object[]
                    {
                        bc.Id.HasValue ? bc.Id.Value : -1, tag,
                        gx - cw / 2f + 9.5f,
                        bottom - tagH / 2f - 3f, tagH,
                        order.Count, // 标签层级插在该列牌之后
                    });
                }
            }
            if (order.Count != Hand.Count) return false;
        }
        else
        {
            float avail = W - 24f - safeM * 2f;
            float step = Hand.Count > 1
                ? Mathf.Min(cw * 0.64f,
                    (avail - cw) / (Hand.Count - 1))
                : 0f;
            float total = cw + step * (Hand.Count - 1);
            float x0 = (W - total) / 2f;
            for (int i = 0; i < Hand.Count; i++)
            {
                order.Add(assigned[Hand[i].Id.Value]);
                orderCards.Add(Hand[i]);
                posX.Add(x0 + i * step + cw / 2f);
                posY.Add(bottom - ch / 2f);
            }
        }

        // 标签池：现有+池内，逐个重置文字/颜色/尺寸/位置。
        // 不够用必须在动任何视图之前回退，防半截状态
        var tagPool = new List<HandTagView>();
        foreach (var t in handTagViews)
            if (t.PanelRt != null && t.LabelRt != null &&
                t.PanelImg != null && t.Label != null &&
                t.PanelCg != null && t.LabelCg != null &&
                t.PanelRt.parent == handLayer)
                tagPool.Add(t);
        foreach (var t in handTagPool)
            if (t.PanelRt != null && t.LabelRt != null &&
                t.PanelImg != null && t.Label != null &&
                t.PanelCg != null && t.LabelCg != null &&
                t.PanelRt.parent == handLayer &&
                !tagPool.Contains(t))
                tagPool.Add(t);
        bool dim = trustee || noBeat;
        for (int i = 0; i < order.Count; i++)
            if (resetViews.Contains(order[i]))
                ResetHandCardFace(order[i], orderCards[i], dim);
        var used = new HashSet<HandCardView>(order);
        handCardPool.Clear();
        foreach (var v in allRegistered)
            if (!used.Contains(v) && v.Rt != null)
            {
                SetActiveIfChanged(v.Rt.gameObject, false);
                if (v.Rt.parent == handLayer)
                    handCardPool.Add(v);
            }
        var newTags = new List<HandTagView>();
        for (int i = 0; i < tagSpecs.Count; i++)
        {
            var spec = tagSpecs[i];
            HandTagView t;
            if (i < tagPool.Count) t = tagPool[i];
            else
            {
                // 首次理牌标签池为空：新建标签件（之后复用），
                // 结构与全量构建的标签逐项一致
                var tp = Panel(handLayer, 0f, 0f, 15f, 20f,
                    new Color(1f, 1f, 1f, 0.95f));
                var tl = Label(handLayer, "", 10, Color.black,
                    0f, 0f, 15, 20);
                tp.gameObject.AddComponent<Canvas>();
                tl.gameObject.AddComponent<Canvas>();
                var pcg = tp.gameObject.AddComponent<CanvasGroup>();
                var lcg = tl.gameObject.AddComponent<CanvasGroup>();
                pcg.blocksRaycasts = false;
                pcg.interactable = false;
                lcg.blocksRaycasts = false;
                lcg.interactable = false;
                t = new HandTagView
                {
                    PanelRt = tp.GetComponent<RectTransform>(),
                    LabelRt = tl.GetComponent<RectTransform>(),
                    PanelImg = tp,
                    Label = tl,
                    PanelCg = pcg,
                    LabelCg = lcg,
                };
                tagPool.Add(t);
            }
            string tag = (string)spec[1];
            float tagCx = (float)spec[2];
            float tagCy = (float)spec[3];
            float tagH = (float)spec[4];
            t.CardId = (int)spec[0];
            bool tagSel = t.CardId >= 0 &&
                selectedIds.Contains(t.CardId);
            t.PanelRt.gameObject.SetActive(true);
            t.LabelRt.gameObject.SetActive(true);
            Place(t.PanelRt.gameObject, tagCx,
                tagCy - (tagSel ? 8f : 0f), 15f, tagH);
            t.PanelImg.color = new Color(1f, 1f, 1f, 0.95f);
            t.PanelImg.sprite =
                RoundedSprite(Mathf.Min(14f, tagH / 2f));
            t.PanelImg.type = Image.Type.Sliced;
            t.PanelImg.raycastTarget = false;
            string vertical = "";
            for (int k = 0; k < tag.Length; k++)
                vertical += (k > 0 ? "\n" : "") + tag[k];
            ResetLabelAbs(t.Label, vertical, 10f, TagColor(tag),
                tagCx, tagCy - (tagSel ? 8f : 0f), 15f, tagH);
            t.PanelBaseY = t.PanelRt.anchoredPosition.y -
                (tagSel ? 8f : 0f);
            t.LabelBaseY = t.LabelRt.anchoredPosition.y -
                (tagSel ? 8f : 0f);
            t.Sel = tagSel;
            newTags.Add(t);
        }
        handTagPool.Clear();
        for (int i = tagSpecs.Count; i < tagPool.Count; i++)
        {
            tagPool[i].PanelRt.gameObject.SetActive(false);
            tagPool[i].LabelRt.gameObject.SetActive(false);
            handTagPool.Add(tagPool[i]);
        }

        handCardViews.Clear();
        handCardViews.AddRange(order);
        handTagViews.Clear();
        handTagViews.AddRange(newTags);
        peekGroups.Clear();
        peekGroupBigText.Clear();
        for (int i = 0; i < order.Count; i++)
        {
            var v = order[i];
            v.Rt.gameObject.SetActive(true);
            bool sel = selectedIds.Contains(v.Id);
            v.Lift = grouped ? 8f : 12f;
            v.BaseY = (H / 2f - posY[i]);
            v.Rt.sizeDelta = new Vector2(cw, ch);
            v.Rt.anchoredPosition = new Vector2(
                posX[i] - W / 2f,
                v.BaseY + (sel ? v.Lift : 0f));
            v.Rt.localScale = Vector3.one;
            v.Rt.localRotation = Quaternion.identity;
            if (v.Dim != dim)
            {
                v.Dim = dim;
                if (v.FaceRaw != null)
                    v.FaceRaw.color = dim
                        ? new Color(0.84f, 0.84f, 0.87f)
                        : Color.white;
            }
            v.Sel = !sel; // 强制 ApplyHandSelection 全量套选中态
            peekGroups.Add(v.PeekCg);
            peekGroupBigText.Add(false);
        }
        foreach (var t in newTags)
        {
            peekGroups.Add(t.PanelCg);
            peekGroupBigText.Add(false);
            peekGroups.Add(t.LabelCg);
            peekGroupBigText.Add(false);
        }
        // 层级：牌按绘制序，标签插在所属列牌之后
        int sibling = 0;
        var tagAt = new Dictionary<int, HandTagView>();
        for (int i = 0; i < tagSpecs.Count; i++)
            tagAt[(int)tagSpecs[i][5]] = newTags[i];
        for (int i = 0; i <= order.Count; i++)
        {
            HandTagView tv;
            if (tagAt.TryGetValue(i, out tv))
            {
                tv.PanelRt.SetSiblingIndex(sibling++);
                tv.LabelRt.SetSiblingIndex(sibling++);
            }
            if (i < order.Count)
                order[i].Rt.SetSiblingIndex(sibling++);
        }
        ApplyHandSelection();
        // 杂散活跃子件（看对家牌面等）单独销毁，池内隐藏
        // 视图保留；防跨状态残留盖在手牌上
        var keepGo = new HashSet<GameObject>();
        foreach (var v in order) keepGo.Add(v.Rt.gameObject);
        foreach (var t in newTags)
        {
            keepGo.Add(t.PanelRt.gameObject);
            keepGo.Add(t.LabelRt.gameObject);
        }
        for (int i = handLayer.childCount - 1; i >= 0; i--)
        {
            var child = handLayer.GetChild(i).gameObject;
            if (child.activeSelf && !keepGo.Contains(child))
            {
                child.SetActive(false);
                Destroy(child);
            }
        }
        peekCacheChildCount = ActiveChildCount(handLayer);
        foreach (var cg in peekGroups)
            cg.alpha = peek ? 0.4f : 1f;
        return true;
    }

    // spare 手牌视图换牌：整图贴图/级牌角标/变暗逐项重置，
    // 选中态由 TryReuseHandViews 强制 ApplyHandSelection 套用
    private void ResetHandCardFace(HandCardView view, Card card,
        bool dim)
    {
        string texName = CardTexName(card);
        var tex = texName.Length > 0 ? Tex(texName) : null;
        if (view.FaceRaw != null && tex != null &&
            view.FaceRaw.texture != tex)
            view.FaceRaw.texture = tex;
        if (view.FaceRaw != null)
        {
            view.FaceRaw.uvRect = new Rect(0f, 0f, 1f, 1f);
            SetGraphicColor(view.FaceRaw, dim
                ? new Color(0.84f, 0.84f, 0.87f) : Color.white);
        }
        view.Dim = dim;
        bool joker = card.Rank == "大王" || card.Rank == "小王";
        bool needBadge = !joker &&
            card.Rank == GuandanEngine.RankText(roundLevel);
        var go = view.Rt.gameObject;
        int n = go.transform.childCount;
        // 子件序：阴影、CardFace、[角标底、角标渐变、角标字]
        if (needBadge && n <= 2)
            DrawLevelBadge(go, card, view.Cw, view.Cw * 1.42f,
                true);
        else if (n > 2)
        {
            for (int i = 2; i < n; i++)
                SetActiveIfChanged(
                    go.transform.GetChild(i).gameObject, needBadge);
            if (needBadge)
            {
                var label = go.transform.GetChild(n - 1)
                    .GetComponent<Text>();
                string badge = card.Suit == "♥" ? "配" : "级";
                if (label != null && label.text != badge)
                    label.text = badge;
            }
        }
        view.Id = card.Id.HasValue ? card.Id.Value : -1;
        view.RoundLevel = roundLevel;
        view.Joker = tex != null;
    }

    // 手牌视图隐藏入池（发牌期/首页/手牌清空/看对家）：
    // 不销毁，落定/下一局 TryReuseHandViews 换图复用；
    // 杂散活跃子件（对家牌面）单独销毁不连带池
    private void HideHandViewsToPool()
    {
        dealHandReady = false; // 预备视图已隐藏，落定走原路径
        foreach (var v in handCardViews)
            if (v.Rt != null)
            {
                SetActiveIfChanged(v.Rt.gameObject, false);
                if (v.Rt.parent == handLayer &&
                    !handCardPool.Contains(v))
                    handCardPool.Add(v);
            }
        handCardViews.Clear();
        foreach (var t in handTagViews)
        {
            if (t.PanelRt != null)
                SetActiveIfChanged(t.PanelRt.gameObject, false);
            if (t.LabelRt != null)
                SetActiveIfChanged(t.LabelRt.gameObject, false);
            if (t.PanelRt != null && t.LabelRt != null &&
                t.PanelRt.parent == handLayer &&
                !handTagPool.Contains(t))
                handTagPool.Add(t);
        }
        handTagViews.Clear();
        peekGroups.Clear();
        peekGroupBigText.Clear();
        peekCacheChildCount = -1;
        for (int i = handLayer.childCount - 1; i >= 0; i--)
        {
            var child = handLayer.GetChild(i).gameObject;
            if (child.activeSelf)
            {
                child.SetActive(false);
                Destroy(child);
            }
        }
    }

    private void RefreshHandBuild()
    {
        if (TryReuseHandViews()) return;
        // 发牌期/首页/手牌清空：视图隐藏入池不销毁，落定
        // 与下一局换图复用（原整层销毁是落定新建 27 张的
        // 前因）
        if (state != "table" ||
            (phase == "dealing" && !dealHandPrebuilding) ||
            (Hand.Count == 0 && !ViewingPartner()))
        {
            HideHandViewsToPool();
            return;
        }
        float cw = CardW();
        float ch = cw * 1.42f;
        float bottom = HandTop() + HandH() - 6f;

        if (ViewingPartner())
        {
            // 己方视图入池保留，只清杂散后建对家牌面
            HideHandViewsToPool();
            var cards = hands[2];
            float avail = W - 24f - safeM * 2f;
            float step = cards.Count > 1
                ? Mathf.Min(cw * 0.64f, (avail - cw) / (cards.Count - 1))
                : 0f;
            float total = cw + step * Mathf.Max(0, cards.Count - 1);
            float x0 = (W - total) / 2f;
            for (int i = 0; i < cards.Count; i++)
            {
                var pgo = CardView(handLayer, cards[i],
                    x0 + i * step + cw / 2f,
                    bottom - ch / 2f, cw, false, true);
                var pcg = pgo.GetComponent<CanvasGroup>();
                if (pcg == null)
                    pcg = pgo.AddComponent<CanvasGroup>();
                pcg.blocksRaycasts = false;
                pcg.interactable = false;
                peekGroups.Add(pcg);
                peekGroupBigText.Add(false);
            }
            peekCacheChildCount = ActiveChildCount(handLayer);
            if (peek)
                foreach (var cg in peekGroups) cg.alpha = 0.4f;
            return;
        }

        handCardViews.Clear();
        handTagViews.Clear();
        handCardPool.Clear();
        handTagPool.Clear();
        peekGroups.Clear();
        peekGroupBigText.Clear();
        peekCacheChildCount = -1;
        Clear(handLayer);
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
            float capH = GroupedHeight();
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
                    RegisterHandCard(go, card, cw, sel, dim, lift);
                }
                string tag = grp.Label ?? "";
                if (tag != "" && grp.Cards.Count > 0)
                {
                    // 标签贴列底牌（Cards[0]）左下角：底牌选中
                    // 抬升 8 时标签同步上移，增量更新靠登记跟随
                    Card bottomCard = grp.Cards[0];
                    bool tagSel = bottomCard.Id.HasValue &&
                        selectedIds.Contains(bottomCard.Id.Value);
                    float tagH = tag.Length * 11f + 7f;
                    float tagCx = gx - cw / 2f + 9.5f;
                    float tagCy = bottom - tagH / 2f - 3f -
                        (tagSel ? 8f : 0f);
                    var tagPanel = Panel(handLayer, tagCx, tagCy, 15f,
                        tagH, new Color(1f, 1f, 1f, 0.95f));
                    string vertical = "";
                    for (int k = 0; k < tag.Length; k++)
                        vertical += (k > 0 ? "\n" : "") + tag[k];
                    var tagLabel = Label(handLayer, vertical, 10,
                        TagColor(tag), tagCx, tagCy, 15, tagH);
                    // 独立子画布隔离（同手牌）：标签移位只重排
                    // 自身，不标脏整个手牌层
                    if (tagPanel.gameObject.GetComponent<Canvas>() == null)
                        tagPanel.gameObject.AddComponent<Canvas>();
                    if (tagLabel.gameObject.GetComponent<Canvas>() == null)
                        tagLabel.gameObject.AddComponent<Canvas>();
                    foreach (var tagGo in new[]
                        { tagPanel.gameObject, tagLabel.gameObject })
                    {
                        var tcg = tagGo.GetComponent<CanvasGroup>();
                        if (tcg == null)
                            tcg = tagGo.AddComponent<CanvasGroup>();
                        tcg.blocksRaycasts = false;
                        tcg.interactable = false;
                        peekGroups.Add(tcg);
                        peekGroupBigText.Add(false);
                    }
                    var panelRt = tagPanel.GetComponent<RectTransform>();
                    var labelRt = tagLabel.GetComponent<RectTransform>();
                    handTagViews.Add(new HandTagView
                    {
                        CardId = bottomCard.Id.HasValue
                            ? bottomCard.Id.Value : -1,
                        PanelRt = panelRt,
                        LabelRt = labelRt,
                        PanelImg = tagPanel,
                        Label = tagLabel,
                        PanelCg =
                            tagPanel.GetComponent<CanvasGroup>(),
                        LabelCg =
                            tagLabel.GetComponent<CanvasGroup>(),
                        PanelBaseY = panelRt.anchoredPosition.y -
                            (tagSel ? 8f : 0f),
                        LabelBaseY = labelRt.anchoredPosition.y -
                            (tagSel ? 8f : 0f),
                        Sel = tagSel,
                    });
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
                var go = CardView(handLayer, card, x0 + i * step + cw / 2f,
                    bottom - ch / 2f - lift, cw, sel, dim,
                    null);
                RegisterHandCard(go, card, cw, sel, dim, lift);
            }
        }

        peekCacheChildCount = ActiveChildCount(handLayer);
        if (peek)
            foreach (var cg in peekGroups) cg.alpha = 0.4f;
    }

    private void GoldBigText(string text, int size)
    {
        float cy = HandTop() + HandH() - 6f - CardW() * 0.71f;
        Label(handTextLayer, text, size, new Color(0.45f, 0.22f, 0f),
            W / 2f + 1.8f, cy + 1.8f, 520, size + 12,
            TextAnchor.MiddleCenter, true);
        Label(handTextLayer, text, size, GoldLight, W / 2f, cy, 520, size + 12,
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
        if (noBeat && IsMyTurn) { PassMine(); return; }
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
        if (selectedIds.Count == 0) return false;
        // 缓存：选中集合（与顺序无关）+上家牌型+级牌没变，
        // RefreshAction 反复调用（快照/表情/滑动同帧）不重算
        ulong key = 14695981039346656037UL;
        ulong sum = 0, xors = 0;
        foreach (int id in selectedIds)
        {
            unchecked
            {
                ulong v = (ulong)(id + 1000) *
                    11400714819323198485UL;
                v ^= v >> 29;
                sum += v;
                xors ^= v;
            }
        }
        key = SigMix(key, selectedIds.Count);
        key = SigMix(key, (int)(sum & 0xffffffffUL));
        key = SigMix(key, (int)(sum >> 32));
        key = SigMix(key, (int)(xors & 0xffffffffUL));
        key = SigMix(key, (int)(xors >> 32));
        key = SigMix(key, lastPlaySeat);
        if (lastPlayInfo != null)
        {
            key = SigMixStr(key, lastPlayInfo.Type);
            key = SigMix(key, lastPlayInfo.MainRank);
            key = SigMix(key, lastPlayInfo.Count);
            key = SigMix(key,
                (int)(lastPlayInfo.Power * 1000.0));
        }
        key = SigMix(key, roundLevel);
        if (canPlayCacheValid && key == canPlayCacheKey)
            return canPlayCacheValue;
        bool result = CanPlaySelectedUncached();
        canPlayCacheKey = key;
        canPlayCacheValid = true;
        canPlayCacheValue = result;
        return result;
    }

    private bool CanPlaySelectedUncached()
    {
        var cards = SelectedCards();
        if (cards.Count == 0) return false;
        // 只分类一次：原 Classify 判合法 + CanBeat 内再分类一遍，
        // 点牌每下算两遍；ClassifyForPrev 含上家意图回退，合法性
        // 与 Classify 一致
        bool follow = lastPlaySeat >= 0 && lastPlaySeat != 0;
        var info = GuandanEngine.ClassifyForPrev(cards,
            follow ? lastPlayInfo : null, roundLevel);
        if (!info.Valid) return false;
        if (follow)
            return GuandanEngine.CanBeatInfo(info, lastPlayInfo,
                roundLevel);
        return true;
    }

    private void RefreshAction()
    {
        long segT = SegBegin();
        RefreshActionInner();
        SegEnd(ref segAction, segT);
    }

    private void RefreshActionInner()
    {
        // 操作组三钮持久复用：签名输入 = 是否己方回合/浮层/
        // 无牌可管/可过/理牌（位置）/按钮大小与风格/安全区。
        // 签名没变不碰；签名变（回合翻转/浮层/无牌可管）只
        // 显隐/移位/改明暗，不再销毁重建约 46 个对象；结构/
        // 风格/大小对不上回退全量重建。可出不进签名：点牌
        // 翻转只原地改出牌钮状态。
        ulong h = 14695981039346656037UL;
        bool myTurn = IsMyTurn;
        bool canPlay = false;
        h = SigMix(h, myTurn ? 1 : 0);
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
            }
        }
        if (actionSigValid && h == actionSig &&
            ActiveChildCount(actionLayer) == actionChildCount)
        {
            if (canPlay == actionCanPlay) return;
            if (actionViews[2] != null && actionViews[2].Btn != null)
            {
                SetActionBtnDim(actionViews[2], !canPlay,
                    canPlay ? 1f : 0.72f, canPlay, canPlay);
                actionCanPlay = canPlay;
                return;
            }
            // 出牌钮引用失效（结构对不上等）：回退全量重建
        }
        if (!TryUpdateActionInPlace(canPlay))
            RefreshActionBuild(canPlay);
        actionSig = h;
        actionSigValid = true;
        actionCanPlay = canPlay;
        actionChildCount = ActiveChildCount(actionLayer);
    }

    private bool ActionViewsValid()
    {
        if (actionViewStyle != btnStyle ||
            Mathf.Abs(actionViewScale - setScale / 100f) > 0.001f)
            return false;
        for (int i = 0; i < 3; i++)
        {
            var v = actionViews[i];
            if (v == null || v.Btn == null || v.Hit == null ||
                v.Border == null || v.Inner == null ||
                v.Label == null || v.IconHolder == null ||
                v.Press == null || v.Press.Target == null ||
                v.Btn.transform.parent != actionLayer)
                return false;
        }
        return true;
    }

    private bool TryUpdateActionInPlace(bool canPlay)
    {
        if (!ActionViewsValid()) return false;
        float scale = setScale / 100f;
        float posY = ActionCenterY();
        float bw = 128f * scale;
        float bh = 54f * scale;
        if (state != "table" || !IsMyTurn || overlay != "")
        {
            for (int i = 0; i < 3; i++)
                actionViews[i].Btn.gameObject.SetActive(false);
            return true;
        }
        bool canPass = lastPlaySeat >= 0 && lastPlaySeat != 0;
        if (noBeat)
        {
            // 无牌可管：不出居中+32*scale，图标 26*scale 在
            // 左+30*scale，文字中心左+78*scale（图标持有层
            // 按 26/27 缩放等效原重建的 26 图标几何）
            PlaceActionBtn(actionViews[0], W / 2f + 32f * scale,
                posY, bw, bh, -bw / 2f + 30f * scale,
                -bw / 2f + 78f * scale, 26f / 27f);
            SetActionBtnDim(actionViews[0], false, 1f, true, true);
            actionViews[1].Btn.gameObject.SetActive(false);
            actionViews[2].Btn.gameObject.SetActive(false);
            return true;
        }
        PlaceActionBtn(actionViews[0], W / 2f - 172f * scale,
            posY, bw, bh, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale, 1f);
        PlaceActionBtn(actionViews[1], W / 2f + 32f * scale,
            posY, bw, bh, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale, 1f);
        PlaceActionBtn(actionViews[2], W / 2f + 172f * scale,
            posY, bw, bh, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale, 1f);
        // 禁用整钮 alpha0.72；禁用不出仍可点播报错误，
        // 禁用出牌不拦截（落到空白），与原重建逐项一致
        SetActionBtnDim(actionViews[0], !canPass,
            canPass ? 1f : 0.72f, true, true);
        SetActionBtnDim(actionViews[1], false, 1f, true, true);
        SetActionBtnDim(actionViews[2], !canPlay,
            canPlay ? 1f : 0.72f, canPlay, canPlay);
        return true;
    }

    private void PlaceActionBtn(ActionBtnView view, float cx,
        float cy, float bw, float bh, float iconDx, float textDx,
        float iconScale)
    {
        view.Btn.gameObject.SetActive(true);
        SetRectAbs(view.Btn.GetComponent<RectTransform>(),
            cx, cy, bw, bh);
        var iconRt = view.IconHolder.GetComponent<RectTransform>();
        iconRt.anchoredPosition = new Vector2(iconDx, 0f);
        iconRt.localScale = new Vector3(iconScale, iconScale, 1f);
        var labelRt = view.Label.GetComponent<RectTransform>();
        labelRt.anchoredPosition = new Vector2(textDx, 0f);
    }

    // 登记操作钮各部件（隔离视觉层内：边框/阴影/芯/装饰/
    // 图标/文字），结构对不上返回 null 走回退重建
    private ActionBtnView CaptureActionBtn(Button btn, float bh,
        int iconPartCount)
    {
        if (btn == null) return null;
        var visual = btn.transform.Find("PressVisual");
        if (visual == null) return null;
        var view = new ActionBtnView
        {
            Btn = btn,
            Hit = btn.GetComponent<Image>(),
            Press = btn.GetComponent<PressScale>(),
        };
        view.Visual = visual;
        bool seenShadow = false;
        for (int i = 0; i < visual.childCount; i++)
        {
            var child = visual.GetChild(i);
            if (child.name == "Border")
                view.Border = child.GetComponent<Image>();
            else if (child.name == "GradPanel")
                view.Inner = child.GetComponent<Image>();
            else if (child.name == "Icon")
            {
                view.IconHolder = child;
                for (int j = 0; j < child.childCount; j++)
                {
                    var img = child.GetChild(j).GetComponent<Image>();
                    if (img != null) view.IconParts.Add(img);
                }
            }
            else if (child.name == "Label")
                view.Label = child.GetComponent<Text>();
            else if (child.name == "Panel")
            {
                if (!seenShadow)
                {
                    seenShadow = true;
                    view.Shadow = child.GetComponent<Image>();
                    continue;
                }
                var img = child.GetComponent<Image>();
                if (img != null) view.Decor.Add(img);
            }
        }
        bool esport = btnStyle == "esport";
        if (view.Hit == null || view.Border == null ||
            view.Inner == null || view.Label == null ||
            view.IconHolder == null || view.Press == null ||
            view.IconParts.Count != iconPartCount ||
            view.Decor.Count != (esport ? 1 : 8))
            return null;
        view.Group = view.Press.VisualGroup;
        // 两态芯图预先算好（渐变图有缓存）：翻转只换 sprite
        float cut = Mathf.Min(14f, bh * 0.32f);
        if (esport)
        {
            view.InnerOn = CutGradSprite(EsportCore, EsportCore,
                cut - 1.8f);
            var dimCore = new Color(0.10f, 0.11f, 0.16f);
            view.InnerOff = CutGradSprite(dimCore, dimCore,
                cut - 1.8f);
        }
        else
        {
            view.InnerOn = GradRoundedSprite(
                new Color(0.07f, 0.38f, 0.28f),
                new Color(0.02f, 0.20f, 0.15f), 8f);
            view.InnerOff = GradRoundedSprite(
                new Color(0.20f, 0.26f, 0.23f),
                new Color(0.11f, 0.15f, 0.13f), 8f);
        }
        return view;
    }

    // 原地切换操作钮明暗两态，逐项与 Btn(dim, enabled,
    // alphaMul, raycast) 重建一致：芯图/边色(电竞)/装饰
    // 透明度/图标文字色/整钮 alpha/可点与射线。阴影、国风
    // 金边两态相同，不动。peek 时 alpha 归零（父级
    // CanvasGroup 的 alpha 不进隔离子画布，逐钮套用）。
    private void SetActionBtnDim(ActionBtnView view, bool dim,
        float alphaMul, bool interactable, bool raycast)
    {
        bool esport = btnStyle == "esport";
        view.Inner.sprite = dim ? view.InnerOff : view.InnerOn;
        view.Inner.color = Color.white;
        view.Inner.raycastTarget = false;
        if (esport)
            view.Border.color = dim
                ? new Color(0.35f, 0.38f, 0.43f) : Neon;
        view.Border.raycastTarget = false;
        if (esport)
        {
            if (view.Decor.Count > 0)
                view.Decor[0].color = dim
                    ? new Color(0.35f, 0.38f, 0.43f) : Neon;
        }
        else
        {
            for (int i = 0; i < view.Decor.Count; i++)
                view.Decor[i].color = new Color(0.98f, 0.82f, 0.45f,
                    i < 4 ? (dim ? 0.35f : 0.65f)
                        : (dim ? 0.4f : 0.9f));
        }
        Color fg = StyleFg();
        if (dim) fg = WithA(fg, 0.45f);
        for (int i = 0; i < view.IconParts.Count; i++)
            view.IconParts[i].color = fg;
        view.Label.color = fg;
        view.Btn.interactable = interactable;
        view.Hit.color = new Color(0f, 0f, 0f, 0f);
        view.Hit.raycastTarget = raycast;
        view.Press.BaseAlpha = alphaMul;
        if (view.Group == null)
        {
            view.Group = view.Press.Target.gameObject
                .AddComponent<CanvasGroup>();
            view.Group.blocksRaycasts = false;
            view.Group.interactable = false;
            view.Press.VisualGroup = view.Group;
        }
        view.Group.alpha = peek ? 0f : alphaMul;
    }

    private void RefreshActionBuild(bool canPlay)
    {
        Clear(actionLayer);
        for (int i = 0; i < 3; i++) actionViews[i] = null;
        actionViewStyle = null;
        actionViewScale = -1f;
        // 首页预建放行：三钮建好后 TryUpdateActionInPlace
        // 按非己方回合隐藏，进对局首帧只原地显隐
        if (state != "table" && !prewarmTableBuild) return;
        float scale = setScale / 100f;
        float posY = ActionCenterY();
        float bw = 128f * scale;
        float bh = 54f * scale;
        float fs = 21f * scale;
        bool canPass = lastPlaySeat >= 0 && lastPlaySeat != 0;
        // 三钮一次建齐登记（隐藏/无牌可管态也建，之后回合
        // 翻转全走原地显隐）；图标 27*scale 在左+32*scale，
        // 文字中心右-40*scale，隔离按压视觉层
        var pass = Btn(actionLayer, "不出", W / 2f - 172f * scale,
            posY, bw, bh, false, fs,
            () => { SndHaptic(); PassMine(); }, true, "cross",
            !canPass, 27f * scale, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale, canPass ? 1f : 0.72f, true,
            true, true);
        var hint = Btn(actionLayer, "提示", W / 2f + 32f * scale,
            posY, bw, bh, false, fs,
            () => { SndHaptic(); Hint(); }, true, "bulb",
            false, 27f * scale, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale, 1f, false, true, true);
        var play = Btn(actionLayer, "出牌", W / 2f + 172f * scale,
            posY, bw, bh, false, fs,
            () => { SndHaptic(); PlayMine(); },
            canPlay, "card", !canPlay, 27f * scale,
            -bw / 2f + 32f * scale, bw / 2f - 40f * scale,
            canPlay ? 1f : 0.72f, false, canPlay, true);
        actionViews[0] = CaptureActionBtn(pass, bh, 2);
        actionViews[1] = CaptureActionBtn(hint, bh, 3);
        actionViews[2] = CaptureActionBtn(play, bh, 2);
        actionViewStyle = btnStyle;
        actionViewScale = scale;
        if (TryUpdateActionInPlace(canPlay)) return;
        // 结构对不上：回退原单态重建（每回合重建，行为不变）
        Clear(actionLayer);
        for (int i = 0; i < 3; i++) actionViews[i] = null;
        actionViewStyle = null;
        actionViewScale = -1f;
        if (!IsMyTurn || overlay != "") return;
        if (noBeat)
        {
            Btn(actionLayer, "不出", W / 2f + 32f * scale, posY,
                bw, bh, false, fs,
                () => { SndHaptic(); PassMine(); }, true,
                "cross", false, 26f * scale, -bw / 2f + 30f * scale,
                -bw / 2f + 78f * scale, 1f, false, true, true);
            return;
        }
        Btn(actionLayer, "不出", W / 2f - 172f * scale, posY, bw, bh,
            false, fs, () => { SndHaptic(); PassMine(); }, true,
            "cross", !canPass, 27f * scale, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale, canPass ? 1f : 0.72f, true,
            true, true);
        Btn(actionLayer, "提示", W / 2f + 32f * scale, posY, bw, bh,
            false, fs, () => { SndHaptic(); Hint(); }, true, "bulb",
            false, 27f * scale, -bw / 2f + 32f * scale,
            bw / 2f - 40f * scale, 1f, false, true, true);
        Btn(actionLayer, "出牌", W / 2f + 172f * scale, posY,
            bw, bh, false, fs, () => { SndHaptic(); PlayMine(); },
            canPlay, "card", !canPlay, 27f * scale,
            -bw / 2f + 32f * scale, bw / 2f - 40f * scale,
            canPlay ? 1f : 0.72f, false, canPlay, true);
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
                        ActionCenterY());
                return new Vector2(W / 2f - 96f, HandTop() - 62f);
        }
    }

    private void RefreshClock()
    {
        // 签名跳过：同回合 RefreshTable 反复调用（快照/表情/
        // 提示）不再销毁重建时钟十余件；座位/阶段/浮层/托管/
        // 理牌（己方位置）/大小/安全区任一变化才重建
        ulong h = 14695981039346656037UL;
        h = SigMix(h, state == "table" ? 1 : 0);
        h = SigMix(h, phase == "my" ? 1 : phase == "ai" ? 2 : 0);
        h = SigMix(h, overlay != "" ? 1 : 0);
        h = SigMix(h, trustee ? 1 : 0);
        h = SigMix(h, currentSeat);
        h = SigMix(h, grouped ? 1 : 0);
        h = SigMix(h, Mathf.RoundToInt(setScale * 1024f));
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
        if (clockSigValid && h == clockSig &&
            ActiveChildCount(clockLayer) == clockChildCount)
        {
            UpdateClockVisual();
            return;
        }
        clockSig = h;
        clockSigValid = true;
        // 座位/阶段翻转原地移位显隐，不销毁重建 15 件；
        // 大小变化结构对不上才回退重建
        if (TryUpdateClockInPlace())
        {
            clockChildCount = ActiveChildCount(clockLayer);
            return;
        }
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
        clockViewScale = -1f;
        // 首页预建放行：时钟建齐后 TryUpdateClockInPlace
        // 按非对局隐藏，进对局首帧只原地移位显隐
        if (state != "table" && !prewarmTableBuild)
        { clockChildCount = 0; return; }
        // 隐藏态也一次建齐登记，之后翻转全走原地显隐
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
        clockViewScale = scale;
        TryUpdateClockInPlace();
        clockChildCount = ActiveChildCount(clockLayer);
    }

    private bool TryUpdateClockInPlace()
    {
        if (clockRoot == null || clockFill == null ||
            clockText == null || clockGlow == null ||
            clockRoot.transform.parent != clockLayer ||
            Mathf.Abs(clockViewScale - setScale / 100f) > 0.001f)
            return false;
        bool visible = state == "table" &&
            (phase == "my" || phase == "ai") &&
            !(overlay != "" && phase == "my") &&
            !(trustee && currentSeat == 0);
        clockRoot.SetActive(visible);
        if (!visible) return true;
        float scale = setScale / 100f;
        float size = 52f * scale;
        Vector2 pos = ClockPos(currentSeat);
        SetRectAbs(clockRoot.GetComponent<RectTransform>(),
            pos.x, pos.y, size, size);
        // 数值缓存清零：新回合秒数/环/紧急色/脉冲缩放逐项
        // 由 UpdateClockVisual 重套，不残留上一家状态
        lastClockSec = -999;
        lastClockFill = -1f;
        lastClockUrgent = false;
        UpdateClockVisual();
        return true;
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
            || (fill <= 0f && lastClockFill > 0f)
            || (fill >= 1f && lastClockFill < 1f))
        {
            lastClockFill = fill;
            clockFill.fillAmount = fill;
        }
        if (urgent && perfMode!=1)
        {
            float pulse=1.045f+.045f*Mathf.Cos(v*6.283185f);
            clockRoot.transform.localScale=new Vector3(pulse,pulse,1);
        }
        int sec = noLimit ? -1 : Mathf.CeilToInt(v);
        if (sec != lastClockSec || urgent != lastClockUrgent)
        {
            lastClockSec = sec;
            lastClockUrgent = urgent;
            clockFill.color = urgent ? Color.red : (btnStyle=="esport" ? Neon : Gold);
            clockText.text = noLimit ? "∞" : sec.ToString();
            clockText.color = urgent
                ? new Color(1f, 0.45f, 0.42f) : Cream;
            if (clockGlow != null)
                clockGlow.color = urgent
                    ? new Color(1f, 0.1f, 0.1f, 0.5f)
                    : WithA(Gold, 0.4f);
            foreach (var part in clockAlarmParts)
                if (part != null)
                    part.color = urgent ? Color.red : (btnStyle=="esport" ? Neon : Gold);
            if (!urgent || perfMode==1) clockRoot.transform.localScale=Vector3.one;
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
        if (FrameLogEnabled)
        {
            flLateTick = NowTick();
            flLateFrame = Time.frameCount;
        }
    }

    // 单座气泡视图建齐登记（RefreshBubbles 首用与启动
    // 预建步 42 共用）：已建且组件齐全直接返回
    private BubbleView EnsureBubbleView(int seat)
    {
        var view = bubbleViews[seat];
        if (view != null && view.Root != null
            && view.Border != null && view.Core != null
            && view.Label != null && view.Emoji != null
            && view.Root.transform.parent == bubbleLayer)
            return view;
        view = new BubbleView();
        // 气泡根独立子画布：一家改字/显隐不连带其余家
        view.Root = new GameObject("Bubble",
            typeof(RectTransform), typeof(Canvas));
        view.Root.transform.SetParent(bubbleLayer, false);
        view.Border = PanelIn(view.Root.transform, 0, 0,
            44f, 27f, Gold, true, 13.5f);
        view.Core = PanelIn(view.Root.transform, 0, 0,
            40.8f, 23.8f, Color.white, true, 11.9f);
        var emojiGo = new GameObject("BubbleEmoji",
            typeof(RectTransform), typeof(RawImage));
        emojiGo.transform.SetParent(view.Root.transform,
            false);
        PlaceIn(emojiGo, 0, 0, 30f, 30f);
        view.Emoji = emojiGo.GetComponent<RawImage>();
        view.Emoji.raycastTarget = false;
        view.Label = LabelIn(view.Root.transform, "", 13.5f,
            new Color(0.12f, 0.14f, 0.20f), 0, 0, 36f, 24f);
        bubbleViews[seat] = view;
        return view;
    }

    private void RefreshBubbles()
    {
        bubbleDirty = false;
        // 签名跳过：RefreshTable 每回合都调，气泡文本/过期状态/
        // 安全区没变不销毁重建（过期由 Update 清文本后签名变）
        ulong h = 14695981039346656037UL;
        h = SigMix(h, state == "table" ? 1 : 0);
        h = SigMix(h, phase == "dealing" ? 0
            : phase == "settlement" ? 2 : 1);
        h = SigMix(h, Mathf.RoundToInt(safeM * 1024f));
        h = SigMix(h, Mathf.RoundToInt(safeB * 1024f));
        for (int seat = 0; seat < 4; seat++)
        {
            string t = bubbleText[seat];
            h = SigMixStr(h, string.IsNullOrEmpty(t) ||
                time > bubbleUntil[seat] ? "" : t);
        }
        if (bubbleSigValid && h == bubbleSig &&
            ActiveChildCount(bubbleLayer) == bubbleChildCount)
            return;
        bubbleSig = h;
        bubbleSigValid = true;
        // 每座位气泡视图持久复用：文本/表情/过期只原地改
        // 尺寸位置文字贴图与显隐，不再整层销毁重建
        bool show = state == "table" && phase != "dealing" &&
            phase != "settlement";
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
            bool visible = show && !string.IsNullOrEmpty(text) &&
                time <= bubbleUntil[seat];
            var view = bubbleViews[seat];
            if (!visible)
            {
                if (view != null && view.Root != null)
                    view.Root.SetActive(false);
                continue;
            }
            view = EnsureBubbleView(seat);
            bool isEmoji = text.Length <= 2 &&
                EmojiTex(text) != null;
            float w = isEmoji ? 44f : MeasureText(text, 13.5f) + 24f;
            float bh = isEmoji ? 40f : 27f;
            Vector2 pos = positions[seat];
            if (seat == 2)
                pos.x = Mathf.Max(pos.x, W / 2f + 40f + w / 2f);
            view.Root.SetActive(true);
            SetRectAbs(view.Root.GetComponent<RectTransform>(),
                pos.x, pos.y, w, bh);
            SetRectIn(view.Border.rectTransform,
                0, 0, w, bh);
            view.Border.sprite = RoundedSprite(bh / 2f);
            view.Border.type = Image.Type.Sliced;
            view.Border.color = Gold;
            view.Border.raycastTarget = false;
            SetRectIn(view.Core.GetComponent<RectTransform>(),
                0, 0, w - 3.2f, bh - 3.2f);
            view.Core.sprite = RoundedSprite((bh - 3.2f) / 2f);
            view.Core.type = Image.Type.Sliced;
            view.Core.color = Color.white;
            view.Core.raycastTarget = false;
            view.Emoji.gameObject.SetActive(isEmoji);
            view.Label.gameObject.SetActive(!isEmoji);
            if (isEmoji)
            {
                SetRectIn(view.Emoji.GetComponent<RectTransform>(),
                    0, 0, 30f, 30f);
                view.Emoji.texture = EmojiTex(text);
                view.Emoji.color = Color.white;
                view.Emoji.uvRect = new Rect(0f, 0f, 1f, 1f);
                view.Emoji.raycastTarget = false;
            }
            else
            {
                ResetLabelIn(view.Label, text, 13.5f,
                    new Color(0.12f, 0.14f, 0.20f), 0, 0,
                    w - 8f, 24f);
            }
        }
        bubbleChildCount = ActiveChildCount(bubbleLayer);
    }

    private class FxPart
    {
        public string Kind = "";
        public RectTransform Rt;
        public Image Img;
        public Text Txt;
        public int Index;
        public float Delay;
        public Color BaseColor;
        public Vector2 BasePos; // pt 坐标（y 向下）
        public Vector2 Pos;
        public Vector2 Vel;
        public float Radius;
        public float Ttl;
        public float Grav;
        public float Drag = 0.97f;
        public float Spin;
        public float Rot;
        public readonly List<RectTransform> Segs =
            new List<RectTransform>();
    }

    private FxPart AddFxPart(string kind, GameObject go, int index,
        Color color, Vector2 basePos, float delay = 0f)
    {
        FxPart part;
        if (fxPartPool.Count > 0)
        {
            part = fxPartPool[fxPartPool.Count - 1];
            fxPartPool.RemoveAt(fxPartPool.Count - 1);
            part.Segs.Clear();
        }
        else part = new FxPart();
        part.Kind = kind;
        part.Rt = go.GetComponent<RectTransform>();
        part.Img = go.GetComponent<Image>();
        part.Txt = go.GetComponent<Text>();
        part.Index = index;
        part.Delay = delay;
        part.BaseColor = color;
        part.BasePos = basePos;
        part.Pos = basePos;
        part.Vel = Vector2.zero;
        part.Radius = 0f;
        part.Ttl = 0f;
        part.Grav = 0f;
        part.Drag = 0.97f;
        part.Spin = 0f;
        part.Rot = 0f;
        fxParts.Add(part);
        return part;
    }

    // 特效部件归池（对象复用，图元 GameObject 仍随 fxRoot 销毁）
    private void ClearFxParts()
    {
        for (int i = 0; i < fxParts.Count; i++)
            fxPartPool.Add(fxParts[i]);
        fxParts.Clear();
    }

    private static void SetFxPos(RectTransform rt, Vector2 pt)
    {
        rt.anchoredPosition = new Vector2(pt.x - W / 2f, H / 2f - pt.y);
    }

    private void ShowSettlementFx()
    {
        fxKind = "settlement"; fxCount = 0; fxSuit = "★";
        fxOrigin = new Vector2(W / 2f, SafeH * 0.40f);
        BuildFx(settlementTitle);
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
        fxOrigin = new Vector2(W / 2f, SafeH * 0.45f);
        BuildFx(text);
    }

    private void ShowFx(ComboInfo info, List<Card> cards, int seat)
    {
        dropAges[seat] = -1f;
        string word = FxWord(info, cards.Count);
        if (word == "") return;
        fxKind = info.Type;
        fxCount = cards.Count;
        fxSuit = "★";
        foreach (var c in cards)
            if (!string.IsNullOrEmpty(c.Suit)) { fxSuit = c.Suit; break; }
        fxOrigin = PlayedCenter(seat) - Vector2.up * 8f;
        dropAges[seat] = 0f;
        dropSteps[seat] = fxKind == "straight" ? .042f : fxKind == "jokerBomb" ? .044f :
            fxKind == "sflush" ? .040f : fxKind == "bomb" ? .036f : .038f;
        BuildFx(word);
    }

    // 特效照试玩空间逐项还原（956 基准 pt，1cqw=9.56pt）：
    // 锚定出牌牌堆局部爆发、牌始终可见；各牌型大小/速度/
    // 位置/时长与试玩一致：炸弹小火球 167x115 字37 0.62s、
    // 同花顺云团 593x287 字129 1.15s、顺子/连对光带
    // 421x105 字50 0.68s、钢板 380x118 字60 砸落1.15s、
    // 王炸火球+火箭109x185升空高空绽放2.70s、结算光芒
    // 金币彩带+横幅4.6s。三带二无特效、无倍数、无白光遮牌。
    private static int FxN(int n, float scale)
    {
        return Mathf.Max(2, Mathf.RoundToInt(n * scale));
    }

    private float FxRand(float a, float b)
    {
        return a + (float)kickRng.NextDouble() * (b - a);
    }

    // Web Animations cubic-bezier: solve x(u)=time before evaluating y(u).
    private static float FxCurve(float time, float x1, float y1, float x2, float y2)
    {
        if (time <= 0f || time >= 1f) return Mathf.Clamp01(time);
        float lo = 0f, hi = 1f;
        for (int i = 0; i < 15; ++i)
        {
            float u = (lo + hi) * .5f, v = 1f - u;
            float x = u * (3f * v * (x1 * v + x2 * u) + u * u);
            if (x < time) lo = u; else hi = u;
        }
        float a = (lo + hi) * .5f, b = 1f - a;
        return a * (3f * b * (y1 * b + y2 * a) + a * a);
    }

    private static readonly float[] FxFlightX = { 0f, -4f, 4f, 0f };
    private static readonly float[] FxFlightY = { 0f, .28f, .68f, 1f };
    private Vector2 FxFlight(Vector2 start, float time, out float size, out float angle)
    {
        float k = FxCurve((time - 1.16f) / .70f, .55f, .05f, .85f, .45f);
        size = FxSeg(k, FxRocketUpT, FxRocketUpScV);
        angle = FxSeg(k, FxRocketUpT, FxRocketUpRotV);
        return start + new Vector2(FxSeg(k, FxRocketUpT, FxFlightX),
            -Mathf.Max(60f, start.y - SafeH * .17f) * FxSeg(k, FxRocketUpT, FxFlightY));
    }

    private static float FxSeg(float t, float[] ts, float[] vs)
    {
        if (t <= ts[0]) return vs[0];
        for (int i = 1; i < ts.Length; i++)
            if (t <= ts[i])
            {
                float k = (t - ts[i - 1]) /
                    Mathf.Max(0.0001f, ts[i] - ts[i - 1]);
                return Mathf.Lerp(vs[i - 1], vs[i], k);
            }
        return vs[vs.Length - 1];
    }


    // 特效关键帧静态数组：UpdateFx 每帧零分配（GC 消除）
    private static readonly float[] FxT01 = { 0f, 1f };
    private static readonly float[] FxFlashT = { 0f, 0.14f, 1f };
    private static readonly float[] FxFlashV = { 0f, 1f, 0f };
    private static readonly float[] FxFireScT = { 0f, 0.30f, 0.48f, 0.72f, 1f };
    private static readonly float[] FxFireScV = { 0.30f, 1.16f, 1.0f, 1.08f, 1.22f };
    private static readonly float[] FxFireAlT = { 0f,.30f,.72f,1f };
    private static readonly float[] FxFireAlV = { 0f, 1f, 0.92f, 0f };
    private static readonly float[] FxFireDyT = { 0f, 0.72f, 1f };
    private static readonly float[] FxFireDyV = { 0f, -2f, -7f };
    private static readonly float[] FxSmokeAlT = { 0f, 0.42f, 0.74f, 1f };
    private static readonly float[] FxSmokeAlV = { 0f, 0.45f, 0.28f, 0f };
    private static readonly float[] FxSmokeScT = { 0f,.42f,.74f,1f };
    private static readonly float[] FxSmokeScV = { .7f,1f,1.12f,1.25f };
    private static readonly float[] FxFlushScT = { 0f, 0.30f, 0.48f, 0.92f, 1.15f };
    private static readonly float[] FxFlushScV = { 0.72f, 1.05f, 1f, 1.01f, 1.03f };
    private static readonly float[] FxFlushAlT = { 0f,.299f,.92f,1.15f };
    private static readonly float[] FxFlushAlV = { 0f, 1f, 1f, 0f };
    private static readonly float[] FxFlushDyT = { 0f, 0.48f, 0.92f, 1.15f };
    private static readonly float[] FxFlushDyV = { 0f, -6f, -14f, -34f };
    private static readonly float[] FxStreakT = { 0f, 0.23f, 0.42f, 0.68f };
    private static readonly float[] FxStreakDxV = { -93f, 0f, 17f, 84f };
    private static readonly float[] FxStreakSxV = { 0.55f, 1.06f, 1f, 0.9f };
    private static readonly float[] FxStreakAlT = { 0f,.2312f,.4216f,.68f };
    private static readonly float[] FxStreakAlV = { 0f, 1f, 1f, 0f };
    private static readonly float[] FxPlateDyT = { 0f, 0.34f, 1.15f };
    private static readonly float[] FxPlateDyV = { -120f, 0f, 0f };
    private static readonly float[] FxPlateAlT = { 0f, 0.72f, 1.15f };
    private static readonly float[] FxPlateAlV = { 1f, 1f, 0f };
    private static readonly float[] FxRocketScT = { 0.52f, 0.715f, 0.82f };
    private static readonly float[] FxRocketScV = { 0.40f, 1.08f, 1f };
    private static readonly float[] FxRocketUpT = { 0f,.30f,.65f,1f };
    private static readonly float[] FxRocketUpScV = { 1f, 0.97f, 0.90f, 0.84f };
    private static readonly float[] FxRocketUpRotV = { 0f, 1.6f, -1.2f, 0f };
    private static readonly float[] FxRaysT = { 0f, 1.38f, 3.68f, 4.60f };
    private static readonly float[] FxRaysAlV = { 0f, 1f, 0.9f, 0f };
    private static readonly float[] FxRaysScV = { 0.7f, 1f, 1.04f, 1.06f };
    private static readonly float[] FxRaysRotV = { 0f, -38f, -105f, -128f };
    private static readonly float[] FxBannerRot = { 5f,-1f,0f,0f,0f,0f };
    private static readonly float[] FxBannerScT = { 0f,.15f,.22f,.30f,.82f,1f };
    private static readonly float[] FxBannerScV = { 1.85f, 0.94f, 1.05f, 1f, 1.015f, 1.04f };
    private static readonly float[] FxBannerAlT = { 0f,.15f,.82f,1f };
    private static readonly float[] FxBannerAlV = { 0f, 1f, 1f, 0f };
    private static readonly float[] FxBannerRiseT = { .30f,.82f,1f };
    private static readonly float[] FxBannerRiseV = { 0f, 14f, 60f };

    private void EnsureFxSparkRoot()
    {
        if (fxSparkRoot == null)
        {
            fxSparkPool.Clear();
            fxSparkRoot = new GameObject("FxSparks",
                typeof(RectTransform), typeof(CanvasGroup));
            fxSparkRoot.transform.SetParent(fxLayer, false);
            Full(fxSparkRoot);
        }
        var target = demoStage != null ? demoStage : fxLayer;
        if (fxSparkRoot.transform.parent != target) fxSparkRoot.transform.SetParent(target,false);
        fxSparkRoot.transform.SetAsLastSibling();
        fxSparkRoot.SetActive(true);
        fxSparkGroup = fxSparkRoot.GetComponent<CanvasGroup>();
        fxSparkGroup.alpha = 1f;
    }

    // 粒子统一走常驻池（图元/字形两池），只换色/尺寸/位置，
    // 不在特效触发帧新建几十个对象。kind: streak/glow/smoke/
    // flame/petal/coin/ribbon（图元） heart/star（字形）
    private void AddFxParticle(string kind, Vector2 pos, Vector2 vel,
        float ttl, float size, Color col, float delay = 0f,
        float grav = 0f, float drag = 0.97f, float spin = 0f)
    {
        GameObject go;
        if (kind == "heart" || kind == "star")
        {
            int idx = fxLabelCursor++;
            Text lb;
            if (idx < fxLabelPool.Count && fxLabelPool[idx] != null)
                lb = fxLabelPool[idx];
            else
            {
                lb = Label(fxSparkRoot.transform,
                    kind == "heart" ? "♥" : "★", 20f, col,
                    pos.x, pos.y, 40f, 40f);
                if (idx < fxLabelPool.Count) fxLabelPool[idx] = lb;
                else fxLabelPool.Add(lb);
            }
            lb.text = kind == "heart" ? "♥" : "★";
            lb.color = col;
            go = lb.gameObject;
            Place(go, pos.x, pos.y, size * 2.4f, size * 2.4f);
            float bs = TextBaseScale(20f) * (size / 10f);
            go.transform.localScale = new Vector3(bs, bs, 1f);
        }
        else
        {
            int idx = fxPoolCursor++;
            Image img;
            if (idx < fxSparkPool.Count && fxSparkPool[idx] != null)
                img = fxSparkPool[idx];
            else
            {
                img = Panel(fxSparkRoot.transform, pos.x, pos.y,
                    size, size, col, true, false, size / 2f);
                if (idx < fxSparkPool.Count) fxSparkPool[idx] = img;
                else fxSparkPool.Add(img);
            }
            bool rect = kind == "streak" || kind == "ribbon";
            // Reset on every checkout: smoke and coins must not inherit additive blending.
            img.material = kind == "flame" || kind == "glow" || kind == "streak"
                ? LightMaterial() : null;
            img.sprite = kind == "coin" ? FxTex("coin3") : rect ? RoundedSprite(3f)
                : kind == "flame" ? FxTex("spr_fire")
                : kind == "smoke" ? FxTex("spr_smoke")
                : kind == "glow" ? FxTex(col.r > 0.9f && col.g < 0.85f
                    ? "spr_glow_pink" : "spr_glow_gold")
                : kind == "petal" ? softSprite : circleSprite;
            img.type = rect ? Image.Type.Sliced : Image.Type.Simple;
            img.color = kind == "flame" || kind == "glow"
                || kind == "smoke"
                ? new Color(1f, 1f, 1f, col.a) : col;
            go = img.gameObject;
            float w = kind == "streak" ? size * 7f
                : kind == "petal" ? size * 1.1f
                : kind == "ribbon" ? size * 0.55f : size;
            float h = kind == "streak" ? size * 0.55f
                : kind == "petal" ? size * 1.7f
                : kind == "ribbon" ? size * 2.2f : size;
            Place(go, pos.x, pos.y, w, h);
            go.transform.localScale = Vector3.one;
            go.transform.localRotation = Quaternion.identity;
        }
        go.SetActive(delay <= 0f);
        var part = AddFxPart("p:" + kind, go, 0, col, pos, delay);
        part.Vel = vel;
        part.Ttl = ttl;
        part.Radius = size;
        part.Grav = grav;
        part.Drag = drag;
        part.Spin = spin;
        part.Rot = FxRand(0f, 360f);
    }

    private void FxSparks(Vector2 c, int n, Color[] cols, float speed,
        float ttl, float size, float grav, float delay = 0f,
        float angle = -999f, float spread = 6.283f, float up = 0f)
    {
        for (int i = 0; i < n; i++)
        {
            float a = (angle < -100f
                ? FxRand(0f, Mathf.PI * 2f) : angle)
                + FxRand(-spread / 2f, spread / 2f);
            float sp = speed * FxRand(0.35f, 1.3f);
            AddFxParticle("streak", c,
                new Vector2(Mathf.Cos(a) * sp,
                    Mathf.Sin(a) * sp - up),
                ttl * FxRand(0.6f, 1.3f), size * FxRand(0.6f, 1.5f),
                cols[i % cols.Length], delay, grav, 0.965f);
        }
    }

    private void FxGlow(Vector2 c, int n, Color col, float power,
        float delay = 0f)
    {
        for (int i = 0; i < n; i++)
        {
            float a = FxRand(0f, Mathf.PI * 2f);
            float sp = FxRand(35f, 200f) * power;
            AddFxParticle("glow", c,
                new Vector2(Mathf.Cos(a) * sp,
                    Mathf.Sin(a) * sp - FxRand(15f, 90f)),
                FxRand(0.55f, 1.1f), FxRand(22f, 54f) * power,
                col, delay, 55f, 0.93f, -12f);
        }
    }

    private void FxSmoke(Vector2 c, int n, float power,
        float delay = 0f)
    {
        for (int i = 0; i < n; i++)
        {
            float a = FxRand(0f, Mathf.PI * 2f);
            float sp = FxRand(15f, 110f) * power;
            AddFxParticle("smoke",
                c + new Vector2(FxRand(-26f, 26f),
                    FxRand(-12f, 12f)),
                new Vector2(Mathf.Cos(a) * sp,
                    Mathf.Sin(a) * sp * 0.55f - FxRand(35f, 95f)),
                FxRand(0.8f, 1.6f), FxRand(55f, 120f) * power,
                new Color(0.47f, 0.31f, 0.27f, 0.38f),
                delay + FxRand(0.05f, 0.25f), -55f, 0.94f,
                FxRand(60f, 120f));
        }
    }

    private void FxFlameParts(Vector2 c, int n, float power,
        float delay = 0f, float sizeFactor = .5f)
    {
        Color[] cols =
        {
            new Color(0.98f, 0.75f, 0.14f, 0.85f),
            new Color(0.98f, 0.45f, 0.09f, 0.85f),
            new Color(0.86f, 0.15f, 0.15f, 0.7f),
        };
        for (int i = 0; i < n; i++)
        {
            float a = FxRand(0f, Mathf.PI * 2f);
            float sp = FxRand(25f, 230f) * power;
            AddFxParticle("flame",
                c + new Vector2(FxRand(-12f, 12f),
                    FxRand(-8f, 8f)),
                new Vector2(Mathf.Cos(a) * sp,
                    Mathf.Sin(a) * sp - FxRand(30f, 150f) * power),
                FxRand(0.35f, 0.8f), FxRand(40f, 105f) * power * sizeFactor,
                cols[i % cols.Length], delay, -220f, 0.9f,
                FxRand(70f, 160f) * sizeFactor);
        }
    }

    private void FxCoins(Vector2 c, int n, float spread, float delay)
    {
        for (int i = 0; i < n; i++)
            AddFxParticle("coin",
                new Vector2(c.x + FxRand(-spread, spread), c.y),
                new Vector2(FxRand(-180f, 180f),
                    FxRand(-540f, -290f)),
                FxRand(1.7f, 2.6f), FxRand(9f, 16f) * 2f,
                new Color(0.96f, 0.77f, 0.33f),
                delay + FxRand(0f, 0.5f), 740f, 1f,
                FxRand(7f, 14f));
    }

    private void FxRibbons(int n, float delay)
    {
        Color[] cols =
        {
            new Color(0.98f, 0.80f, 0.08f),
            new Color(0.96f, 0.45f, 0.71f),
            new Color(0.22f, 0.74f, 0.97f),
            new Color(0.64f, 0.90f, 0.21f),
            new Color(0.98f, 0.57f, 0.24f),
            new Color(0.91f, 0.47f, 0.98f),
            Color.white,
        };
        for (int i = 0; i < n; i++)
        {
            bool side = rng.NextDouble() < 0.5;
            AddFxParticle("ribbon",
                new Vector2(side ? FxRand(0f, W * 0.3f)
                        : FxRand(W * 0.7f, W),
                    -20f - FxRand(0f, SafeH * 0.4f)),
                new Vector2(FxRand(-38f, 38f),
                    FxRand(76f, 180f)),
                FxRand(2.7f, 4f), FxRand(15f, 28f),
                cols[i % cols.Length], delay, 52f, 1f,
                FxRand(-7f, 7f));
        }
    }

    private GameObject FxGroup(string name, Transform root,
        Vector2 center, float w, float h)
    {
        var go = new GameObject(name, typeof(RectTransform),
            typeof(CanvasGroup));
        go.transform.SetParent(root, false);
        Place(go, center.x, center.y, w, h);
        return go;
    }

    private Image FxEllipse(Transform parent, float dx, float dy,
        float w, float h, Color col)
    {
        var img = PanelIn(parent, dx, dy, w, h, col, false);
        img.sprite = circleSprite;
        img.type = Image.Type.Simple;
        return img;
    }

    // 软边椭圆（径向渐变）：火球/云团/光带/烟团/尾焰用
    private Image FxEllipseSoft(Transform parent, float dx, float dy,
        float w, float h, Color col)
    {
        var img = PanelIn(parent, dx, dy, w, h, col, false);
        img.sprite = softSprite;
        img.type = Image.Type.Simple;
        return img;
    }

    // 火球组（炸弹/王炸共用）：167x115 橙红分层火焰+旋涡+球心字
    private void BuildFireball(Transform root, Vector2 center,
        string word)
    {
        var g = FxGroup("FxFireball", root, center, 167f, 115f);
        var gt = g.transform;
        FxImg(gt, "fireball", 0, 0, 167f, 115f);
        var swirl = FxGroup("FxSwirl", gt, Vector2.zero, 184f, 128f);
        PlaceIn(swirl, 0, 0, 184f, 128f);
        FxImg(gt, "inner3", 0, 0, 157f, 104f);
        FxImg(swirl.transform, "outer3", 0, 0, 190f, 140f);
        FxImg(gt, word == "王炸" ? "mKing" : "mBomb", 0, 0, 150f, 88f);
        var part = AddFxPart("fireball", g, 0, Color.white, center);
        part.Segs.Add(swirl.GetComponent<RectTransform>());
        var smoke = FxImg(root, "smoketint", 0, 0, 287f, 143f);
        Place(smoke.gameObject, center.x, center.y, 287f, 143f);
        smoke.transform.SetAsFirstSibling();
        AddFxPart("smoketint", smoke.gameObject, 0,
            new Color(1f, 1f, 1f, 0.45f), center);
    }

    private void BuildRocket(Transform root, Vector2 center)
    {
        const float height = 185.46f;
        var g = FxGroup("FxRocket", root, center, 109f, height);
        var part = AddFxPart("rocket", g, 0, Color.white, center);
        // SVG viewBox 200 x 340. Scale both flame layers from the nozzle at y=262.
        foreach (string name in new[] { "mJets", "mBoost" })
        {
            var jet = FxImg(g.transform, name, 0, 0, 109f, 42.55f).rectTransform;
            jet.pivot = new Vector2(.5f,1f);
            jet.anchoredPosition = new Vector2(0, -height * 92f / 340f);
            part.Segs.Add(jet);
        }
        FxImg(g.transform, "mRocket", 0, 0, 109f, height);
        g.SetActive(false);
    }

    private readonly Vector2[] kick = new Vector2[16];
    private readonly System.Random kickRng = new System.Random();
    private Vector2 ShakeAt(float elapsed, float duration, float amplitude)
    {
        if (elapsed < 0f || elapsed >= duration) return Vector2.zero;
        float frame = FxCurve(elapsed/duration,0f,0f,.58f,1f)*15f;
        int k = Mathf.Min(14,(int)frame);
        return Vector2.Lerp(kick[k],kick[k+1],frame-k)*amplitude;
    }

    private void BuildFx(string text)
    {
        RunLog(LOG_TURN, "特效触发 kind=" + fxKind + " text=" + text
            + " state=" + state + " phase=" + phase);
        if (fxRoot != null)
        {
            fxRoot.SetActive(false);
            Destroy(fxRoot);
            fxRoot = null;
        }
        ClearFxParts();
        fxPoolCursor = 0;
        fxLabelCursor = 0;
        for (int i=0;i<14;i++)
            kick[i] = new Vector2((float)kickRng.NextDouble()*2-1,(float)kickRng.NextDouble()*2-1)
                * Mathf.Pow(1f-i/14f,1.6f);
        fxRoot = new GameObject("FxRoot", typeof(RectTransform),
            typeof(CanvasGroup));
        fxRoot.transform.SetParent(demoStage != null ? demoStage : fxLayer, false);
        Full(fxRoot);
        fxGroup = fxRoot.GetComponent<CanvasGroup>();
        fxGroup.alpha = 1f;
        var root = fxRoot.transform;
        Vector2 center = fxOrigin;
        float scale = ParticleScale();

        string word = text;
        if (fxKind == "bomb") word = "炸弹";
        else if (fxKind == "jokerBomb") word = "王炸";
        else if (fxKind == "pairSeq") word = "连对";

        fxDur = 0.95f;
        if (fxKind == "jokerBomb") fxDur = 2.70f;
        else if (fxKind == "sflush") fxDur = 1.32f;
        else if (fxKind == "straight" || fxKind == "pairSeq")
            fxDur = 0.90f;
        else if (fxKind == "trioSeq") fxDur = 1.34f;
        else if (fxKind == "settlement") fxDur = 4.60f;

        EnsureFxSparkRoot();

        if (fxKind == "bomb" || fxKind == "jokerBomb")
        {
            var flash = Panel(root, W / 2f, H / 2f, W, H,
                new Color(1f, 0.97f, 0.88f, 0f), false);
            AddFxPart("flash", flash.gameObject, 0,
                new Color(1f, 0.97f, 0.88f,
                    fxKind == "bomb" ? 0.10f : 0f),
                new Vector2(W / 2f, H / 2f));
            BuildFireball(root, center, word);
            FxFlameParts(center, FxN(13, scale), 1f);
            FxSparks(center, FxN(34, scale),
                new[]
                {
                    new Color(0.98f, 0.75f, 0.14f),
                    new Color(0.98f, 0.57f, 0.24f),
                    new Color(0.98f, 0.45f, 0.09f),
                    new Color(0.86f, 0.15f, 0.15f),
                }, 330f, 0.55f, 5.2f, 480f);
            AddFxRing(root, center, new Color(0.98f, 0.45f, 0.09f),
                0f, W * 0.15f, 0.55f);
            FxSmoke(center, FxN(7, scale), 0.7f);
            if (fxKind == "jokerBomb")
            {
                BuildRocket(root, center);
                Vector2 top = new Vector2(center.x, SafeH * 0.15f);
                // 点火/升空尾焰烟迹（按火箭轨迹预置延迟粒子）
                int ignition = FxN(6, scale), trail = FxN(24, scale);
                for (int i = 0; i < ignition + trail; ++i)
                {
                    bool rising = i >= ignition;
                    float d = rising ? 1.16f + .672f * (i - ignition + 1) / trail
                                     : .80f + .33f * (i + 1) / ignition;
                    Vector2 nozzle = center + Vector2.up * (SafeH * .16f);
                    if (rising)
                    {
                        Vector2 body = FxFlight(center, d, out float size, out float angle);
                        nozzle = body + new Vector2(Mathf.Sin(angle * Mathf.Deg2Rad), 1f) * (81.6f * size);
                    }
                    float spread = rising ? 22f : 45f;
                    AddFxParticle("flame", nozzle + new Vector2(FxRand(-4f,4f),0),
                        new Vector2(FxRand(-spread,spread), rising ? FxRand(150f,240f) : FxRand(110f,200f)),
                        FxRand(.28f,.46f), FxRand(19f,36f), new Color(.98f,.55f,.12f,.85f),
                        d, 0f, .9f, rising ? 36f : 30f);
                    AddFxParticle("smoke", nozzle + new Vector2(FxRand(-10f,10f), rising ? SafeH*.04f : 0f),
                        new Vector2(FxRand(-30f,30f), FxRand(30f,76f)), FxRand(1f,1.6f),
                        FxRand(36f,64f), new Color(.42f,.30f,.27f,.65f),
                        d,-36f,.95f,FxRand(36f,70f));
                }
                AddFxRing(root,
                    new Vector2(center.x, center.y + SafeH * 0.16f),
                    new Color(0.98f, 0.45f, 0.09f), 0.80f,
                    W * 0.14f, 0.55f);
                // 高空绽放 1.88s
                FxFlameParts(top, FxN(18, scale), .75f, 1.86f, .55f);
                FxSparks(top, FxN(60, scale),
                    new[]
                    {
                        new Color(0.98f, 0.75f, 0.14f),
                        new Color(0.98f, 0.57f, 0.24f),
                        new Color(0.98f, 0.45f, 0.09f),
                        new Color(0.86f, 0.15f, 0.15f),
                        new Color(0.96f, 0.45f, 0.71f),
                    }, 380f, 0.8f, 5.4f, 380f, 1.86f);
                for (int i = 0; i < FxN(16, scale); i++)
                {
                    float a = FxRand(0f, Mathf.PI * 2f);
                    float sp = FxRand(45f, 230f);
                    AddFxParticle("star", top,
                        new Vector2(Mathf.Cos(a) * sp,
                            Mathf.Sin(a) * sp - 70f),
                        FxRand(0.7f, 1.4f), FxRand(4f, 10f),
                        new Color(0.98f, 0.75f, 0.14f),
                        1.86f, 140f, 0.975f);
                }
                AddFxRing(root, top, new Color(0.98f, 0.45f, 0.09f),
                    1.86f, W * 0.26f, 0.70f);
                FxSmoke(top, FxN(8, scale), 0.8f, 1.86f);
                FxCoins(new Vector2(top.x, top.y + SafeH * 0.06f),
                    FxN(16, scale), W * 0.11f, 2.16f);
            }
        }
        else if (fxKind == "sflush")
        {
            Vector2 fc = new Vector2(center.x,
                center.y + SafeH * 0.06f);
            var g = FxGroup("FxFlush", root, fc, 593f, 287f);
            var gt = g.transform;
            FxImg(gt, "cloud", 0, 0, 593f, 287f);
            FxImg(gt, "mFlush", 0, 0, 520f, 220f);
            AddFxPart("flush", g, 0, Color.white, fc);
            FxGlow(center, FxN(14, scale),
                new Color(1f, 0.80f, 0.90f, 0.75f), 0.95f);
            Color[] petalCols =
            {
                new Color(1f, 0.83f, 0.91f),
                new Color(1f, 0.72f, 0.84f),
                new Color(1f, 0.95f, 0.97f),
                new Color(0.98f, 0.66f, 0.83f),
                new Color(1f, 0.91f, 0.66f),
            };
            for (int i = 0; i < FxN(30, scale); i++)
                AddFxParticle("petal",
                    new Vector2(center.x + FxRand(-W * 0.24f,
                            W * 0.24f),
                        center.y + FxRand(-SafeH * 0.16f,
                            SafeH * 0.05f)),
                    new Vector2(FxRand(-26f, 26f),
                        FxRand(28f, 66f)),
                    FxRand(1.1f, 1.9f), FxRand(4.5f, 9f),
                    petalCols[i % petalCols.Length],
                    FxRand(0f, 0.35f), 0f, 1f, FxRand(-2.6f, 2.6f));
            for (int i = 0; i < FxN(18, scale); i++)
            {
                float a = FxRand(0f, Mathf.PI * 2f);
                float sp = FxRand(45f, 230f);
                AddFxParticle("star",
                    new Vector2(center.x, center.y - SafeH * 0.05f),
                    new Vector2(Mathf.Cos(a) * sp,
                        Mathf.Sin(a) * sp - 70f),
                    FxRand(0.7f, 1.4f), FxRand(4f, 10f),
                    new Color(1f, 0.83f, 0.91f), 0f, 140f, 0.975f);
            }
        }
        else if (fxKind == "straight" || fxKind == "pairSeq")
        {
            bool pink = fxKind == "pairSeq";
            var g = FxGroup("FxStreak", root, center, 421f, 105f);
            var gt = g.transform;
            FxImg(gt, pink ? "streak_pink" : "streak_gold",
                0, 0, 421f, 105f);
            FxImg(gt, pink ? "mPink" : "mGold", 0, 0, 210f, 104f);
            AddFxPart("streak", g, 0, Color.white, center);
            FxSparks(new Vector2(center.x - W * 0.16f, center.y),
                FxN(30, scale), pink
                    ? new[]
                    {
                        new Color(1f, 0.83f, 0.91f),
                        new Color(0.98f, 0.66f, 0.83f),
                        Color.white,
                    }
                    : new[]
                    {
                        new Color(1f, 0.91f, 0.54f),
                        new Color(1f, 0.69f, 0.13f),
                        Color.white,
                    }, 560f, 0.5f, 5f, 60f, 0f, 0f, 0.34f);
            FxGlow(center, FxN(8, scale), pink
                ? new Color(1f, 0.80f, 0.90f, 0.7f)
                : new Color(1f, 0.90f, 0.65f, 0.7f), 0.7f);
            if (pink)
            {
                Color[] heartCols =
                {
                    new Color(0.98f, 0.44f, 0.52f),
                    new Color(0.96f, 0.45f, 0.71f),
                    new Color(0.99f, 0.65f, 0.65f),
                    new Color(0.96f, 0.77f, 0.33f),
                };
                for (int i = 0; i < FxN(12, scale); i++)
                    AddFxParticle("heart",
                        new Vector2(center.x + FxRand(-12f, 12f),
                            center.y - SafeH * 0.09f),
                        new Vector2(FxRand(-140f, 140f),
                            FxRand(-230f, -60f)),
                        FxRand(0.85f, 1.5f), FxRand(5f, 10f),
                        heartCols[i % heartCols.Length],
                        0f, 230f, 0.972f);
            }
            else
                for (int i = 0; i < FxN(10, scale); i++)
                {
                    float a = FxRand(0f, Mathf.PI * 2f);
                    float sp = FxRand(45f, 230f);
                    AddFxParticle("star",
                        new Vector2(center.x,
                            center.y - SafeH * 0.08f),
                        new Vector2(Mathf.Cos(a) * sp,
                            Mathf.Sin(a) * sp - 70f),
                        FxRand(0.7f, 1.4f), FxRand(4f, 10f),
                        new Color(1f, 0.91f, 0.54f),
                        0f, 140f, 0.975f);
                }
        }
        else if (fxKind == "trioSeq")
        {
            var g = FxGroup("FxPlate", root, center, 380f, 118f);
            var gt = g.transform;
            PanelIn(gt, 0, 8f, 380f, 118f,
                new Color(0f, 0f, 0f, 0.5f), true, 18f);
            FxImg(gt, "plate", 0, 0, 380f, 118f);
            var label = FxWord(gt, word, 60f,
                new Color(0.16f, 0.18f, 0.24f),
                new Color(0.35f, 0.05f, 0.02f, 0.75f),
                0, 0, 320f, 80f, 1.3f);
            var part = AddFxPart("plate", g, 0, Color.white, center);
            part.Segs.Add(label.GetComponent<RectTransform>());
            part.Radius = TextBaseScale(60f);
            AddFxRing(root, new Vector2(center.x, center.y + 52f),
                new Color(0.80f, 0.85f, 0.92f), 0.33f,
                W * 0.345f, 0.80f);
            FxSparks(center, FxN(26, scale),
                new[]
                {
                    new Color(1f, 0.80f, 0.25f),
                    new Color(1f, 0.55f, 0.12f),
                    new Color(0.95f, 0.30f, 0.10f),
                    new Color(1f, 0.92f, 0.60f),
                }, 330f, 0.7f, 5.4f, 430f, 0.33f);
        }
        else if (fxKind == "settlement")
        {
            var flash = Panel(root, W / 2f, H / 2f, W, H,
                new Color(1f, 0.97f, 0.88f, 0f), false);
            AddFxPart("flash", flash.gameObject, 0,
                new Color(1f, 0.97f, 0.88f, 0.35f),
                new Vector2(W / 2f, H / 2f));
            Vector2 rc = new Vector2(W / 2f, SafeH * 0.40f);
            var rays = FxGroup("FxRays", root, rc, 1434f, 1434f);
            FxImg(rays.transform, "rays", 0, 0, 1434f, 1434f);
            AddFxPart("rays", rays, 0, Color.white, rc);
            string banner = text == "" ? "我方获胜" : text;
            fxHeadline = SettlementHeading(root,banner,W/2f,SafeH*.2f,78f,W*.9f);
            fxLabelBaseScale = fxHeadline.transform.localScale.x;
            FxCoins(new Vector2(W * 0.5f, SafeH * 0.42f),
                FxN(42, scale), W * 0.20f, 0f);
            FxRibbons(FxN(64, scale), 0f);
            foreach (float sx in new[] { 0.2f, 0.8f })
                for (int i = 0; i < FxN(26, scale); i++)
                {
                    float a = FxRand(0f, Mathf.PI * 2f);
                    float sp = FxRand(45f, 230f);
                    AddFxParticle("star",
                        new Vector2(W * sx, SafeH * 0.30f),
                        new Vector2(Mathf.Cos(a) * sp,
                            Mathf.Sin(a) * sp - 70f),
                        FxRand(0.7f, 1.4f), FxRand(4f, 10f),
                        new Color(0.99f, 0.90f, 0.54f),
                        0f, 140f, 0.975f);
                }
            AddFxRing(root, rc, new Color(0.98f, 0.80f, 0.08f),
                0f, W * 0.50f, 1.25f);
            for (int i = 0; i < FxN(30, scale); i++)
                AddFxParticle("coin",
                    new Vector2(FxRand(W * 0.04f, W * 0.96f),
                        -24f - FxRand(0f, SafeH * 0.5f)),
                    new Vector2(FxRand(-24f, 24f),
                        FxRand(115f, 250f)),
                    FxRand(2.5f, 3.6f), FxRand(9f, 15f) * 2f,
                    new Color(0.96f, 0.77f, 0.33f),
                    1.05f + FxRand(0f, 0.75f), 145f, 1f,
                    FxRand(6f, 12f));
            FxRibbons(FxN(40, scale), 1.05f);
            FxGlow(new Vector2(W*.5f,SafeH*.34f), FxN(18,scale),
                new Color(1f,.85f,.35f,.8f), .9f, 1.55f);
            FxCoins(new Vector2(W * 0.5f, SafeH * 0.50f),
                FxN(26, scale), W * 0.26f, 2.05f);
        }

        // 特效主体压粒子层（试玩 fireball/flush/streak z52 >
        // canvas z30）：不然烟粒子盖住火球字成黑盘
        if (fxSparkRoot != null && fxRoot != null)
            fxSparkRoot.transform.SetSiblingIndex(
                fxRoot.transform.GetSiblingIndex());
        for (int i = fxPoolCursor; i < fxSparkPool.Count; i++)
            if (fxSparkPool[i] != null)
                fxSparkPool[i].gameObject.SetActive(false);
        for (int i = fxLabelCursor; i < fxLabelPool.Count; i++)
            if (fxLabelPool[i] != null)
                fxLabelPool[i].gameObject.SetActive(false);
        fxT = 0f;
        UpdateFx(0f);
    }

    private void AddFxRing(Transform root, Vector2 center, Color col,
        float delay, float maxR, float ttl)
    {
        var ring = Panel(root, center.x, center.y, 80f, 46f,
            WithA(col, 0.8f), false);
        ring.sprite = RingSprite(fxKind == "settlement" ? .986f : .975f);
        ring.type = Image.Type.Simple;
        var part = AddFxPart("ring", ring.gameObject, 0, col,
            center, delay);
        part.Radius = maxR;
        part.Ttl = ttl;
        ring.gameObject.SetActive(delay <= 0f);
    }

    // 清特效层但保留火花池
    private void ClearFxLayerKeepSparks()
    {
        for (int i = fxLayer.childCount - 1; i >= 0; i--)
        {
            var child = fxLayer.GetChild(i).gameObject;
            if (child == fxSparkRoot) continue;
            if (child == tributeRoot) continue;
            child.SetActive(false);
            Destroy(child);
        }
        if (fxSparkRoot != null) fxSparkRoot.SetActive(false);
        HideTributeSkeleton();
        fxRoot = null;
    }

    // 只冻结爆点粒子，避免影响牌局时钟、出牌输入及后续火箭发射。
    private static float FxParticleAge(string kind, float time, float delay)
    {
        float age = time - delay;
        if (kind == "bomb") age -= Mathf.Max(0f, .045f - delay);
        if (kind == "jokerBomb")
        {
            age -= Mathf.Max(0f, .055f - delay);
            if (time > 1.86f) age -= Mathf.Clamp(time - Mathf.Max(1.86f,delay), 0f,
                Mathf.Max(0f, 1.93f - Mathf.Max(1.86f,delay)));
        }
        if (kind == "trioSeq" && time > .33f)
            age -= Mathf.Clamp(time - Mathf.Max(.33f,delay),0f,
                Mathf.Max(0f,.37f - Mathf.Max(.33f,delay)));
        return age;
    }

    private void UpdateFx(float dt)
    {
        if (fxT < 0f) return;
        fxT += dt;
        float lead = fxKind == "settlement" ? 0f : fxKind == "bomb" ? .15f :
            fxKind == "sflush" ? .17f : (fxKind == "straight" || fxKind == "pairSeq") ? .18f : .16f;
        float t = fxT - lead;
        if (fxGroup != null) fxGroup.alpha = t < 0f ? 0f : 1f;
        if (fxSparkGroup != null) fxSparkGroup.alpha = t < 0f ? 0f : 1f;
        if (t < 0f) t = 0f;
        dt = Mathf.Min(dt, t);
        // 震屏照试玩：炸弹 0.30s/5、王炸分段、钢板落点 0.30s/5
        Vector2 shake = Vector2.zero;
        if (fxT >= lead)
        {
            if (fxKind == "bomb") shake = ShakeAt(t,.30f,5f);
            if (fxKind == "trioSeq") shake = ShakeAt(t-.33f,.30f,5f);
            if (fxKind == "jokerBomb")
                shake = t < .80f ? ShakeAt(t,.42f,8f) :
                    t < 1.16f ? ShakeAt(t-.8f,.70f,3.5f) :
                    t < 1.86f ? ShakeAt(t-1.16f,.62f,5f) : ShakeAt(t-1.86f,.48f,7f);
        }
        float shakeX = shake.x, shakeY = shake.y;
        if (demoStage != null) ((RectTransform)demoStage).anchoredPosition = shake;
        else if (tableRt != null &&
            (Mathf.Abs(shakeX - lastShakeX) > 0.01f ||
             Mathf.Abs(shakeY - lastShakeY) > 0.01f))
        {
            lastShakeX = shakeX;
            lastShakeY = shakeY;
            tableRt.anchoredPosition = new Vector2(shakeX, shakeY);
        }
        if (fxT > fxDur)
        {
            fxT = -1f;
            fxGroup = null;
            fxSparkGroup = null;
            fxHeadline = null;
            ClearFxParts();
            if (fxSparkRoot != null) fxSparkRoot.SetActive(false);
            if (tableRt != null)
                tableRt.anchoredPosition = Vector2.zero;
            lastShakeX = 0f;
            lastShakeY = 0f;
            if (phase != "tribute" && fxRoot != null)
            {
                fxRoot.SetActive(false);
                Destroy(fxRoot);
                fxRoot = null;
            }
            return;
        }
        // 结算横幅：1.85 砸入→0.94→1.05→1，2.4s 上飘淡出
        if (fxHeadline != null && fxKind == "settlement")
        {
            float bt = FxCurve(t / 2.4f,.16f,.9f,.24f,1f);
            var tilt = Quaternion.Euler(0,0,FxSeg(bt,FxBannerScT,FxBannerRot));
            fxHeadline.transform.localRotation = tilt;
            float bs = fxLabelBaseScale * FxSeg(bt,FxBannerScT,FxBannerScV);
            fxHeadline.transform.localScale = new Vector3(bs,bs,1f);
            SetFxPos(fxHeadline.rectTransform,new Vector2(W/2f,SafeH*.2f-FxSeg(bt,FxBannerRiseT,FxBannerRiseV)));
            fxHeadline.color = WithA(fxHeadline.color,FxSeg(bt,FxBannerAlT,FxBannerAlV));
        }
        foreach (var part in fxParts)
        {
            if (part.Rt == null) continue;
            switch (part.Kind)
            {
                case "flash":
                {
                    float dur = fxKind == "settlement" ? 0.42f : 0.18f;
                    float a = part.BaseColor.a * FxSeg(FxCurve(t/dur,0f,0f,.58f,1f), FxFlashT, FxFlashV);
                    part.Img.color = WithA(part.BaseColor, a);
                    break;
                }
                case "fireball":
                {
                    float hold = fxKind == "jokerBomb" ? 0.65f : 0.62f;
                    float ht = FxCurve(t / hold,.16f,.9f,.24f,1f);
                    float sc = FxSeg(ht, FxFireScT, FxFireScV);
                    float al = FxSeg(ht, FxFireAlT, FxFireAlV);
                    float dy = FxSeg(ht, FxFireDyT, FxFireDyV);
                    part.Rt.localScale = new Vector3(sc, sc, 1f);
                    SetFxPos(part.Rt, part.BasePos +
                        new Vector2(0f, dy));
                    var cg = part.Rt.GetComponent<CanvasGroup>();
                    if (cg == null)
                        cg = part.Rt.gameObject
                            .AddComponent<CanvasGroup>();
                    cg.alpha = al;
                    if (part.Segs.Count > 0)
                    {
                        float swirl = FxCurve(t / hold,.2f,.7f,.3f,1f);
                        part.Segs[0].localRotation = Quaternion.Euler(0,0,-150f*swirl);
                        float z = .8f + .32f*swirl;
                        part.Segs[0].localScale = new Vector3(z,z,1f);
                    }
                    break;
                }
                case "smoketint":
                {
                    float hold = fxKind == "jokerBomb" ? 0.65f : 0.62f;
                    float lt = t - hold * 0.32f;
                    float dur = hold + 0.26f;
                    float al = lt < 0f ? 0f : FxSeg(FxCurve(lt/dur,0f,0f,.58f,1f), FxSmokeAlT, FxSmokeAlV);
                    float sc = lt < 0f ? 0.7f : FxSeg(FxCurve(lt/dur,0f,0f,.58f,1f), FxSmokeScT, FxSmokeScV);
                    part.Rt.localScale = new Vector3(sc, sc, 1f);
                    part.Img.color = WithA(part.BaseColor,
                        al / 0.45f * part.BaseColor.a);
                    break;
                }
                case "flush":
                {
                    float localTime = 1.15f * FxCurve(t/1.15f,.25f,.8f,.3f,1f);
                    float sc = FxSeg(localTime, FxFlushScT, FxFlushScV);
                    float al = FxSeg(localTime, FxFlushAlT, FxFlushAlV);
                    float dy = FxSeg(localTime, FxFlushDyT, FxFlushDyV);
                    part.Rt.localScale = new Vector3(sc, sc, 1f);
                    SetFxPos(part.Rt, part.BasePos +
                        new Vector2(0f, dy));
                    var cg = part.Rt.GetComponent<CanvasGroup>();
                    if (cg == null)
                        cg = part.Rt.gameObject
                            .AddComponent<CanvasGroup>();
                    cg.alpha = al;
                    break;
                }
                case "streak":
                {
                    float localTime = .68f * FxCurve(t/.68f,.2f,.8f,.3f,1f);
                    float dx = FxSeg(localTime, FxStreakT, FxStreakDxV);
                    float sx = FxSeg(localTime, FxStreakT, FxStreakSxV);
                    float al = FxSeg(localTime, FxStreakAlT, FxStreakAlV);
                    part.Rt.localScale = new Vector3(sx, 1f, 1f);
                    SetFxPos(part.Rt, part.BasePos +
                        new Vector2(dx, 0f));
                    var cg = part.Rt.GetComponent<CanvasGroup>();
                    if (cg == null)
                        cg = part.Rt.gameObject
                            .AddComponent<CanvasGroup>();
                    cg.alpha = al;
                    break;
                }
                case "plate":
                {
                    float localTime = 1.15f * FxCurve(t/1.15f,.16f,.84f,.3f,1f);
                    float dy = FxSeg(localTime, FxPlateDyT, FxPlateDyV);
                    float al = FxSeg(localTime, FxPlateAlT, FxPlateAlV);
                    SetFxPos(part.Rt, part.BasePos +
                        new Vector2(0f, dy));
                    var cg = part.Rt.GetComponent<CanvasGroup>();
                    if (cg == null)
                        cg = part.Rt.gameObject
                            .AddComponent<CanvasGroup>();
                    cg.alpha = al;
                    if (part.Segs.Count > 0)
                    {
                        float w = FxCurve(t/.30f,.2f,.9f,.3f,1.25f);
                        float ws = w < .72f ? .2f + .94f*w/.72f : 1.14f - .14f*(w-.72f)/.28f;
                        float bs = part.Radius * ws;
                        part.Segs[0].localScale =
                            new Vector3(bs, bs, 1f);
                    }
                    break;
                }
                case "rocket":
                {
                    bool show = t >= 0.52f && t < 1.86f;
                    if (part.Rt.gameObject.activeSelf != show)
                        part.Rt.gameObject.SetActive(show);
                    if (!show) break;
                    float sc, rx = part.BasePos.x, y = part.BasePos.y, rot = 0f;
                    if (t < 0.80f)
                    {
                        float k = FxCurve((t-.52f)/.3f,.2f,.9f,.3f,1.15f);
                        sc = FxSeg(.52f+.3f*k, FxRocketScT, FxRocketScV);
                        part.Rt.GetComponent<CanvasGroup>().alpha = Mathf.Clamp01(k/.65f);
                    }
                    else if (t < 1.16f)
                    {
                        sc = 1f;
                        y += Mathf.Sin(t * 120f) * 1.5f;
                    }
                    else
                    {
                        Vector2 point = FxFlight(part.BasePos,t,out sc,out rot);
                        rx = point.x;
                        y = point.y;
                    }
                    if (t >= .80f) part.Rt.GetComponent<CanvasGroup>().alpha = 1f;
                    part.Rt.localScale = new Vector3(sc, sc, 1f);
                    part.Rt.localRotation =
                        Quaternion.Euler(0, 0, rot);
                    SetFxPos(part.Rt,
                        new Vector2(rx, y));
                    bool boost = t >= 1.16f;
                    float cycle = boost ? (t-1.16f)/.09f : (t-.80f)/.11f;
                    float pulse = FxCurve(Mathf.PingPong(cycle,1f),.42f,0f,.58f,1f);
                    for (int i=0; i<part.Segs.Count; ++i)
                    {
                        var jet = part.Segs[i];
                        SetActiveIfChanged(jet.gameObject,t >= .80f && i == (boost ? 1 : 0));
                        jet.localScale = new Vector3(.92f+.16f*pulse,.82f+.36f*pulse,1f);
                    }
                    break;
                }
                case "rays":
                {
                    float al = FxSeg(t, FxRaysT, FxRaysAlV);
                    float sc = FxSeg(t, FxRaysT, FxRaysScV);
                    float rot = FxSeg(t, FxRaysT, FxRaysRotV);
                    part.Rt.localScale = new Vector3(sc, sc, 1f);
                    part.Rt.localRotation =
                        Quaternion.Euler(0, 0, rot);
                    var cg = part.Rt.GetComponent<CanvasGroup>();
                    if (cg == null)
                        cg = part.Rt.gameObject
                            .AddComponent<CanvasGroup>();
                    cg.alpha = al;
                    break;
                }
                case "ring":
                {
                    float lt = FxParticleAge(fxKind, t, part.Delay);
                    bool show = lt >= 0f && lt <= part.Ttl;
                    if (part.Rt.gameObject.activeSelf != show)
                        part.Rt.gameObject.SetActive(show);
                    if (!show) break;
                    float k = Mathf.Clamp01(lt / part.Ttl);
                    float r = part.Radius *
                        (1f - Mathf.Pow(1f - k, 3f));
                    part.Rt.sizeDelta =
                        new Vector2(r * 2f, r * 1.16f);
                    SetFxPos(part.Rt, part.BasePos);
                    float al = k < 0.1f ? k / 0.1f
                        : 1f - Mathf.Pow((k - 0.1f) / 0.9f, 1.6f);
                    part.Img.color = WithA(part.BaseColor,
                        0.95f * Mathf.Max(0f, al));
                    break;
                }
                default:
                {
                    if (!part.Kind.StartsWith("p:")) break;
                    float lt = FxParticleAge(fxKind, t, part.Delay);
                    bool show = lt >= 0f && lt <= part.Ttl;
                    if (part.Rt.gameObject.activeSelf != show)
                        part.Rt.gameObject.SetActive(show);
                    if (!show) break;
                    float previous = FxParticleAge(fxKind,t-dt,part.Delay);
                    float step = Mathf.Clamp(lt - Mathf.Max(0f,previous),0f,.05f);
                    if (step > 0f && lt > 0f)
                    {
                        part.Vel = new Vector2(
                            part.Vel.x * Mathf.Pow(part.Drag,
                                step * 60f),
                            (part.Vel.y + part.Grav * step) *
                                Mathf.Pow(part.Drag, step * 60f));
                        part.Pos += part.Vel * step;
                        if (part.Kind == "p:petal")
                            part.Pos.x += Mathf.Sin(
                                lt * 2.4f + part.Rot) * 36f * step;
                        if (part.Kind == "p:ribbon")
                            part.Pos.x += Mathf.Sin(
                                lt * 5f + part.Rot) * 44f * step;
                        part.Rot += part.Spin * step * 57.3f;
                    }
                    float k = Mathf.Clamp01(lt / part.Ttl);
                    float al = k < 0.1f ? k / 0.1f
                        : 1f - Mathf.Pow((k - 0.1f) / 0.9f, 1.6f);
                    al = Mathf.Max(0f, al);
                    SetFxPos(part.Rt, part.Pos);
                    if (part.Kind == "p:streak")
                    {
                        float ang = Mathf.Atan2(part.Vel.y,
                            part.Vel.x);
                        part.Rt.localRotation =
                            Quaternion.Euler(0, 0,
                                -ang * Mathf.Rad2Deg);
                        if (part.Img != null)
                            part.Img.color = WithA(
                                part.BaseColor, al);
                    }
                    else if (part.Kind == "p:coin")
                    {
                        float sq = Mathf.Abs(Mathf.Cos(
                            lt * part.Spin));
                        part.Rt.localScale =
                            new Vector3(Mathf.Max(0.12f, sq), 1f, 1f);
                        if (part.Img != null)
                            part.Img.color = WithA(
                                Color.white,
                                Mathf.Min(1f, al * 1.8f));
                    }
                    else if (part.Kind == "p:petal" ||
                        part.Kind == "p:ribbon")
                    {
                        part.Rt.localRotation =
                            Quaternion.Euler(0, 0, part.Rot);
                        if (part.Img != null)
                            part.Img.color = WithA(
                                part.BaseColor,
                                Mathf.Min(1f, al * 1.7f) * 0.94f);
                    }
                    else if (part.Kind == "p:heart" ||
                        part.Kind == "p:star")
                    {
                        if (part.Kind == "p:star")
                            part.Rt.localRotation =
                                Quaternion.Euler(0, 0, lt * 258f);
                        if (part.Txt != null)
                            part.Txt.color = WithA(
                                part.BaseColor, al);
                    }
                    else
                    {
                        float size = Mathf.Max(2f,
                            part.Radius + part.Spin * lt);
                        part.Rt.sizeDelta =
                            new Vector2(size, size);
                        if (part.Img != null)
                            part.Img.color = WithA(
                                part.Kind == "p:flame"
                                || part.Kind == "p:glow"
                                || part.Kind == "p:smoke"
                                    ? Color.white : part.BaseColor,
                                al * part.BaseColor.a);
                    }
                    break;
                }
            }
        }
    }

    // ------------------------------------------------------------ 对局流程
    private void RandomizeAi()
    {
        names[0] = "你";
        // AI 人物绑定：名字/头像/音色同性别成套，1 男 2 女
        // 随机落座，不按座位强制性别；音色由头像性别决定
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
        var personas = new List<string[]>
        {
            new[] { PickName(NamePoolMale2, ""), male },
            new[] { PickName(NamePoolFemale, ""), females[0] },
            new[] { PickName(NamePoolFemale2, ""), females[1] },
        };
        for (int i = personas.Count - 1; i > 0; i--)
        {
            int j = rng.Next(0, i + 1);
            var tmp = personas[i];
            personas[i] = personas[j];
            personas[j] = tmp;
        }
        avatarKeys = new[] { "self", personas[0][1],
            personas[1][1], personas[2][1] };
        names[1] = personas[0][0];
        names[2] = personas[1][0];
        names[3] = personas[2][0];
        ApplyVoiceSpeakersFromAvatars();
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
        pendingDealStart = true;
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
        HideSettlementSkeleton();
        HideRoomPage();
        HideReturnConfirm();
        HideEmotePanel();
        HideSpectatorPanel();
        SetPeek(false); // 防按住透明残留到首页/下一局
        gameToken++;
        trustee = false;
        phase = "idle";
        firstMarkSeat = -1;
        noBeat = false;
        aiThinkingSeat = -1;
        aiHasPending = false; aiDecideSeq++;
        fxT = -1f;
        fxRoot = null;
        ClearFxParts();
        if (tableRt != null)
        {
            lastShakeX = 0f;
            tableRt.anchoredPosition = Vector2.zero;
        }
        dealFan.Clear();
        dealMyCards.Clear();
        // dealBlocker/发牌池保留，下一局复用不重建
        // 首出标记只隐藏不销毁：整件保留到下一局，座位/名字
        // 变化走 TryUpdateFirstMarkInPlace 原地更新，风格/
        // 安全区变化才整件重建（RefreshFirstMark 内判定）。
        // 签名作废防同座位同名字时签名命中早退、标记停在
        // 隐藏态不显（UpdateFirstMarkAnim 每帧也会按可见
        // 条件纠正显隐，双保险）
        if (firstMarkObj != null)
            SetActiveIfChanged(firstMarkObj, false);
        firstMarkSigValid = false;
        BuildHome();
        // 牌桌已隐藏后再清特效/隐藏发牌池：同帧在可见牌桌
        // 上逐件 SetActive/Clear 会叠进回首页首帧重排
        ClearFxLayerKeepSparks();
        HideDealPool();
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
        dealHandReady = false;
        dealHandShownCount = 0;
        phase = "dealing";
        fxT = -1f;
        fxRoot = null;
        ClearFxParts();
        ClearFxLayerKeepSparks();
        if (tableRt != null)
        {
            lastShakeX = 0f;
            tableRt.anchoredPosition = Vector2.zero;
        }
        broadcast = "发牌中…";
        // 重开/下一局补发牌静态层分帧（见
        // ArmDealStaticFraming）：布防后 RefreshTable
        // 首帧 dealT=0 一段不刷，展开期一帧一段
        ArmDealStaticFraming();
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

    private static float Kf(float t, float[] values, float[] times)
    {
        if (t <= times[0]) return values[0];
        for (int i = 1; i < times.Length; i++)
        {
            if (t <= times[i])
            {
                float span = times[i] - times[i - 1];
                float k = span <= 0f ? 1f : (t - times[i - 1]) / span;
                return Mathf.Lerp(values[i - 1], values[i], k);
            }
        }
        return values[values.Length - 1];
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
        // 同值不写：静止牌（牌堆待展开/已落定）不标脏画布
        var ap = new Vector2(pos.x - W / 2f, H / 2f - pos.y);
        if ((rt.anchoredPosition - ap).sqrMagnitude > 0.000001f)
            rt.anchoredPosition = ap;
        var rot = Quaternion.Euler(0, 0, -rotDeg);
        if (Mathf.Abs(Quaternion.Dot(rt.localRotation, rot))
            < 0.999999f)
            rt.localRotation = rot;
        if (Mathf.Abs(rt.localScale.x - scale) > 0.0001f)
            rt.localScale = new Vector3(scale, scale, 1f);
        if (group != null)
        {
            float a = Mathf.Clamp01(alpha);
            if (Mathf.Abs(group.alpha - a) > 0.001f)
                group.alpha = a;
        }
    }

    // 扇形发牌（照试玩空间方案二还原）：36 张牌背（每家 9 张
    // 视觉牌）绕桌心下方扇轴展开成 ±78° 大扇面，停留波纹，
    // 再逐张从扇面剥落四家。扇轴 (478,294)、半径
    // 99→142、展开 950ms（中心先两侧后错开 11ms）、停留到
    // 1.75s、每 52ms 剥一张、飞行 720ms 三次贝塞尔切线离扇。
    private const int FanCount = 36;
    private const float FanHoldUntil = 1.75f;
    private const float FanPeelStep = 0.052f;
    private const float FanFlyDur = 0.72f;
    private const float FanCardW = 35f; // 扇面牌宽（整体缩小约两成）
    private const float FanUpShift = 20f; // 扇面整体上移量

    // 缓动用乘法不用 Pow：36 张牌每帧算，Pow 开销大
    private static float EaseOutQuint(float v)
    {
        float u = 1f - Mathf.Clamp01(v);
        return 1f - u * u * u * u * u;
    }

    private static float EaseOutBackSoft(float v)
    {
        float t = Mathf.Clamp01(v) - 1f;
        const float c = 1.15f;
        return 1f + (c + 1f) * t * t * t + c * t * t;
    }

    private static Vector2 CubicBezier(Vector2 a, Vector2 b,
        Vector2 c, Vector2 d, float t)
    {
        float u = 1f - t;
        return a * (u * u * u) + b * (3f * u * u * t) +
               c * (3f * u * t * t) + d * (t * t * t);
    }

    private static float LerpAngleDeg(float a, float b, float t)
    {
        float d = (b - a) % 360f;
        if (d > 180f) d -= 360f;
        if (d < -180f) d += 360f;
        return a + d * t;
    }

    private static float FanThetaMax(int i)
    {
        return (i - (FanCount - 1) / 2f) / ((FanCount - 1) / 2f)
            * 78f;
    }

    // 扇面位姿：展开前是桌心牌堆，展开后绕扇轴成扇+波纹
    private static void FanPose(int i, float t, out Vector2 pos,
        out float rot, out float scale)
    {
        float delay = Mathf.Abs(i - (FanCount - 1) / 2f) * 0.011f;
        if (t < delay)
        {
            int k = FanCount - i;
            pos = new Vector2(W / 2f + (k % 5 - 2) * 0.8f,
                H / 2f - FanUpShift - Mathf.Min(k, 14) * 0.55f);
            rot = (i % 7 - 3) * 0.69f;
            scale = 1f;
            return;
        }
        float p = Mathf.Clamp01((t - delay) / 0.95f);
        float e = EaseOutQuint(p);
        float theta = FanThetaMax(i) * EaseOutBackSoft(p);
        float radius = Mathf.Lerp(99f, 142f, e);
        float amp = Mathf.Clamp01((t - 1.05f) / 0.38f);
        float wave = Mathf.Sin(t / 0.36f - i * 0.42f);
        radius += wave * 2.4f * amp;
        theta += Mathf.Sin(t / 0.36f - i * 0.42f + 1.2f)
            * 0.286f * amp;
        float rad = theta * Mathf.Deg2Rad;
        pos = new Vector2(W / 2f + Mathf.Sin(rad) * radius,
            H / 2f + 94f - FanUpShift - Mathf.Cos(rad) * radius);
        rot = theta;
        scale = 0.96f + 0.04f * e;
    }

    // 剥落落点：每家 9 张在面前展开成摞（照试玩 landing）
    private Vector2 FanLanding(int seat, int idx, out float rot)
    {
        float off = idx - 4f;
        switch (seat)
        {
            case 0:
                rot = off * 2f;
                return new Vector2(W / 2f + off * 36f,
                    HandTop() + HandH() - 6f - CardW() * 0.71f
                    - 28f + Mathf.Abs(off) * 2.2f);
            case 2:
                rot = off * 2f;
                return PilePos(2) + new Vector2(-off * 30f,
                    -Mathf.Abs(off) * 2.2f);
            case 1:
                rot = -90f + off * 1.7f;
                return PilePos(1) + new Vector2(
                    -Mathf.Abs(off) * 2.2f, off * 27f);
            default:
                rot = 90f + off * 1.7f;
                return PilePos(3) + new Vector2(
                    Mathf.Abs(off) * 2.2f, -off * 27f);
        }
    }

    // 预计算每张扇面牌的飞行轨迹（起点位姿/落点/控制点），
    // 安全区变化时在 UpdateDealing 里重算
    private void BuildFanCache()
    {
        dealCacheSafeM = safeM;
        dealCacheSafeB = safeB;
        for (int i = 0; i < FanCount; i++)
        {
            int seat = DealSeatOrder[i % 4];
            int idx = i / 4;
            float flyStart = FanHoldUntil + i * FanPeelStep;
            Vector2 from;
            float fromRot, fromScale;
            FanPose(i, flyStart, out from, out fromRot, out fromScale);
            float landRot;
            Vector2 land = FanLanding(seat, idx, out landRot);
            float theta = FanThetaMax(i) * Mathf.Deg2Rad;
            float lr = landRot * Mathf.Deg2Rad;
            dealFanFrom[i] = from;
            dealFanFromRot[i] = fromRot;
            dealFanLand[i] = land;
            dealFanLandRot[i] = landRot;
            dealFanP1[i] = from + new Vector2(
                Mathf.Sin(theta), -Mathf.Cos(theta)) * 84f;
            dealFanP2[i] = land + new Vector2(
                Mathf.Sin(lr), -Mathf.Cos(lr)) * 74f;
            dealFanBend[i] = theta >= 0f ? 4.58f : -4.58f;
        }
    }

    // 发牌层：拦截层 + 己方牌面 + 36 张扇面牌背
    // + 发牌中胶囊 + 级牌提示
    // 隐藏发牌池（落定/回首页）：只关显隐不销毁，下一局
    // BuildDealLayer 直接复用，免整层销毁+重建尖峰
    private void HideDealPool()
    {
        for (int i = 0; i < dealLayer.childCount; i++)
        {
            var go = dealLayer.GetChild(i).gameObject;
            if (go.activeSelf) go.SetActive(false);
        }
    }

    // 发牌整件（拦截层/胶囊/级牌提示）：首局在发牌首帧
    // 现建含文字字形，是首帧成本之一；预建期先建好藏起，
    // BuildDealLayer 只激活/改级牌文字。showBlocker=false
    // 为预建藏起（牌桌层本身未激活，双保险不挡首页点按）
    private void EnsureDealChrome(bool showBlocker)
    {
        // 发牌期拦截顶/底栏按钮与牌桌点按（不可跳过）
        if (dealBlocker == null)
        {
            dealBlocker = new GameObject("DealBlocker",
                typeof(RectTransform), typeof(Image));
            dealBlocker.transform.SetParent(dealLayer, false);
            Full(dealBlocker);
            var blockerImg = dealBlocker.GetComponent<Image>();
            blockerImg.color = new Color(0f, 0f, 0f, 0f);
            blockerImg.raycastTarget = true;
        }
        if (dealBlocker.transform.GetSiblingIndex() != 0)
            dealBlocker.transform.SetAsFirstSibling();
        SetActiveIfChanged(dealBlocker, showBlocker);

        // 「发牌中…」胶囊（牌堆下方 +64）
        if (dealPillObj == null)
        {
            float tw = MeasureText("发牌中…", 15f);
            float pillW = tw + 32f;
            float pillH = 15f * 1.25f + 12f;
            dealPillObj = new GameObject("DealPill",
                typeof(RectTransform), typeof(CanvasGroup));
            dealPillObj.transform.SetParent(dealLayer, false);
            Place(dealPillObj, W / 2f, 240f - FanUpShift,
                pillW, pillH);
            PanelIn(dealPillObj.transform, 0, 0, pillW, pillH,
                WithA(Gold, 0.55f), true, pillH / 2f);
            PanelIn(dealPillObj.transform, 0, 0, pillW - 2f,
                pillH - 2f, new Color(0f, 0f, 0f, 0.45f), true,
                pillH / 2f);
            LabelIn(dealPillObj.transform, "发牌中…", 15f,
                GoldLight, 0, 0, pillW, pillH);
        }
        dealPillGroup = dealPillObj.GetComponent<CanvasGroup>();
        if (dealPillGroup.alpha != 0f) dealPillGroup.alpha = 0f;
        SetActiveIfChanged(dealPillObj, false);

        // 中央级牌提示 308x124（剥落完成后 4.35 浮现）：
        // 复用时只改级牌点数三处文字
        string rankText = GuandanEngine.RankText(roundLevel);
        if (dealPromptObj == null)
        {
            dealPromptObj = new GameObject("DealLevel",
                typeof(RectTransform), typeof(CanvasGroup));
            dealPromptObj.transform.SetParent(dealLayer, false);
            Place(dealPromptObj, W / 2f, SafeH * 0.42f, 308f, 124f);
            var pt = dealPromptObj.transform;
            PanelIn(pt, 0, 0, 308f, 124f, Gold, true, 18f);
            PanelIn(pt, 0, 0, 304.8f, 120.8f,
                new Color(Navy.r, Navy.g, Navy.b, 0.92f), true, 16.4f);
            PanelIn(pt, -99f, 0, 62f, 88f, Gold, true, 10f);
            GradPanelIn(pt, -99f, 0, 58.8f, 84.8f, Color.white,
                new Color(0.96f, 0.94f, 0.88f), 9f);
            dealPromptRank = LabelIn(pt, rankText, 40f, CardRed,
                -99f, -16f, 62f, 50f);
            LabelIn(pt, "♥", 22f, CardRed, -99f, 19f, 62f, 30f);
            float bw = MeasureText("级牌", 11f) + 14f;
            float bh = 11f * 1.25f + 4f;
            float bx = -68f - bw / 2f + 6f;
            PanelIn(pt, bx, -50f + bh / 2f, bw, bh,
                new Color(0.96f, 0.45f, 0.07f), true, bh / 2f);
            LabelIn(pt, "级牌", 11f, Color.white, bx,
                -50f + bh / 2f, bw, bh);
            dealPromptTitle = LabelInLeft(pt, "本局打 " + rankText,
                26f, GoldLight, -50f, -17f);
            dealPromptSub = LabelInLeft(pt, "逢人配 ♥" + rankText,
                16f, Cream, -50f, 18f);
        }
        else
        {
            if (dealPromptRank != null &&
                dealPromptRank.text != rankText)
                dealPromptRank.text = rankText;
            string title = "本局打 " + rankText;
            if (dealPromptTitle != null &&
                dealPromptTitle.text != title)
                dealPromptTitle.text = title;
            string sub = "逢人配 ♥" + rankText;
            if (dealPromptSub != null &&
                dealPromptSub.text != sub)
                dealPromptSub.text = sub;
        }
        dealLevelPrompt =
            dealPromptObj.GetComponent<RectTransform>();
        dealLevelGroup = dealPromptObj.GetComponent<CanvasGroup>();
        if (dealLevelGroup.alpha != 0f) dealLevelGroup.alpha = 0f;
        if (dealLevelPrompt.localScale != Vector3.one)
            dealLevelPrompt.localScale = Vector3.one;
        SetActiveIfChanged(dealPromptObj, false);
    }

    private void BuildDealLayer()
    {
        dealFan.Clear();
        dealMyCards.Clear();
        dealMyGroups.Clear();
        dealFanGroups.Clear();
        dealFanLifted.Clear();
        dealMyDone.Clear();
        dealMyPlateau.Clear();
        Vector2 deck = new Vector2(W / 2f, H / 2f - FanUpShift);
        float cw = CardW();
        // 池失效判定：外部 Clear 销毁（假 null）/牌宽变化
        // （安全区翻转）时整池重建；其余直接复用，缺几张
        // 补几张——首页分帧预建只建了一半就开局时，已建的
        // 不再整池销毁重来（原判定要求数量恰好相等，预建
        // 半成品全浪费在发牌首帧）。手牌数少于池时多余的
        // 隐藏保留下一局。拦截/胶囊/提示缺了下面单独补建。
        bool poolOk = dealFanPoolRts.Count == dealFanPool.Count
            && dealFanPoolGroups.Count == dealFanPool.Count
            && dealMyPoolRts.Count == dealMyPool.Count
            && dealMyPoolGroups.Count == dealMyPool.Count
            && dealMyPoolRaws.Count == dealMyPool.Count
            && ((dealFanPool.Count == 0 && dealMyPool.Count == 0)
                || Mathf.Abs(dealPoolCw - cw) < 0.01f);
        if (poolOk)
            foreach (var go in dealFanPool)
                if (go == null) { poolOk = false; break; }
        if (poolOk)
            foreach (var go in dealMyPool)
                if (go == null) { poolOk = false; break; }
        if (poolOk)
            foreach (var rt in dealFanPoolRts)
                if (rt == null) { poolOk = false; break; }
        if (poolOk)
            foreach (var rt in dealMyPoolRts)
                if (rt == null) { poolOk = false; break; }
        if (!poolOk)
        {
            Clear(dealLayer);
            dealMyPool.Clear();
            dealFanPool.Clear();
            dealMyPoolRts.Clear();
            dealMyPoolGroups.Clear();
            dealMyPoolRaws.Clear();
            dealFanPoolRts.Clear();
            dealFanPoolGroups.Clear();
            dealBlocker = null;
            dealPillObj = null;
            dealPromptObj = null;
        }
        dealPoolCw = cw;

        EnsureDealChrome(true);

        // 己方牌面（按手牌序飞入）：复用时只换牌图与级牌角标，
        // 池里不够的才新建补齐（首页预建/首局）
        int reuseMy = dealMyPool.Count;
        for (int idx = 0; idx < Hand.Count; idx++)
        {
            var card = Hand[idx];
            GameObject go;
            CanvasGroup myGroup;
            RectTransform myRt;
            if (idx < reuseMy)
            {
                go = dealMyPool[idx];
                myGroup = dealMyPoolGroups[idx];
                myRt = dealMyPoolRts[idx];
                // 换图延后到展开期分帧（见 UpdateDealing）
            }
            else
            {
                go = CardView(dealLayer, card, deck.x, deck.y, cw,
                    false, false);
                myGroup = go.AddComponent<CanvasGroup>();
                myGroup.alpha = 0f;
                go.AddComponent<Canvas>();
                myRt = go.GetComponent<RectTransform>();
                dealMyPool.Add(go);
                dealMyPoolRts.Add(myRt);
                dealMyPoolGroups.Add(myGroup);
                dealMyPoolRaws.Add(
                    go.GetComponentInChildren<RawImage>(true));
            }
            if (myGroup.alpha != 0f) myGroup.alpha = 0f;
            SetActiveIfChanged(go, false);
            dealMyCards.Add(myRt);
            dealMyGroups.Add(myGroup);
            dealMyDone.Add(false);
            dealMyPlateau.Add(false);
        }
        // 池比手牌多（观战/手牌数变化）：多余的隐藏保留
        for (int idx = Hand.Count; idx < dealMyPool.Count; idx++)
            SetActiveIfChanged(dealMyPool[idx], false);

        // 扇形展开：36 张牌背完全一致，复用只归位隐藏，
        // 池里不够的才新建补齐
        int reuseFan = dealFanPool.Count;
        for (int i = 0; i < FanCount; i++)
        {
            GameObject back;
            CanvasGroup fanGroup;
            RectTransform fanRt;
            if (i < reuseFan)
            {
                back = dealFanPool[i];
                fanGroup = dealFanPoolGroups[i];
                fanRt = dealFanPoolRts[i];
                var deckPos = new Vector2(
                    deck.x - W / 2f, H / 2f - deck.y);
                if (fanRt.anchoredPosition != deckPos)
                    fanRt.anchoredPosition = deckPos;
                if (fanRt.localRotation != Quaternion.identity)
                    fanRt.localRotation = Quaternion.identity;
                if (fanRt.localScale != Vector3.one)
                    fanRt.localScale = Vector3.one;
            }
            else
            {
                back = CardBack(dealLayer, deck.x, deck.y, FanCardW);
                fanGroup = back.AddComponent<CanvasGroup>();
                fanGroup.alpha = 0f;
                back.AddComponent<Canvas>();
                fanRt = back.GetComponent<RectTransform>();
                dealFanPool.Add(back);
                dealFanPoolRts.Add(fanRt);
                dealFanPoolGroups.Add(fanGroup);
            }
            if (fanGroup.alpha != 0f) fanGroup.alpha = 0f;
            SetActiveIfChanged(back, false);
            dealFan.Add(fanRt);
            dealFanGroups.Add(fanGroup);
            dealFanLifted.Add(false);
        }
        dealMyResetReuse = reuseMy;
        dealMyResetIdx = reuseMy > 0 ? 0 : -1;
        BuildFanCache();

        UpdateDealing(0f);
    }

    // 复用己方发牌牌面：换整图纹理；级牌/逢人配角标按需
    // 显隐（角标是 CardView 末尾 3 个子件：底/渐变/字）
    private void ResetDealMyCard(GameObject go, RectTransform rt,
        RawImage raw, Card card, float cw)
    {
        string texName = CardTexName(card);
        if (raw != null && texName.Length > 0)
        {
            var tex = Tex(texName);
            if (tex != null && raw.texture != tex)
                raw.texture = tex;
        }
        bool joker = card.Rank == "大王" || card.Rank == "小王";
        bool needBadge = !joker
            && card.Rank == GuandanEngine.RankText(roundLevel);
        int n = go.transform.childCount;
        // 子件序：阴影、CardFace、[角标底、角标渐变、角标字]
        if (needBadge && n <= 2)
            DrawLevelBadge(go, card, cw, cw * 1.42f, true);
        else if (n > 2)
        {
            for (int i = 2; i < n; i++)
                SetActiveIfChanged(
                    go.transform.GetChild(i).gameObject, needBadge);
            if (needBadge)
            {
                var label = go.transform.GetChild(n - 1)
                    .GetComponent<Text>();
                string badge = card.Suit == "♥" ? "配" : "级";
                if (label != null && label.text != badge)
                    label.text = badge;
            }
        }
        if (rt.localRotation != Quaternion.identity)
            rt.localRotation = Quaternion.identity;
        if (rt.localScale != Vector3.one)
            rt.localScale = Vector3.one;
    }

    // 首出徽章（照 Godot _draw_first_mark）：宽98 中心(w-safeM-64,92)，
    // 整局保留到首出/过牌（firstMarkSeat 清 -1 时消失），箭头圆+星+呼吸
    private void RefreshFirstMark()
    {
        // 增量跳过（V1.8）：输入（座位/风格/安全区/名字/显隐）
        // 没变就不销毁重建；入场/呼吸动画按绝对时间算，
        // 跳过不影响动画。外部已销毁对象时签名对不上实物，
        // 靠 firstMarkObj 空否校验强制重建。
        // prewarmTableBuild：首页预建整件（动画守卫仍按
        // state 隐藏），进对局首帧只原地改箭头/名字
        bool visible = (state == "table" || prewarmTableBuild) &&
            firstMarkSeat >= 0 && phase != "settlement";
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
            visible == (firstMarkObj != null &&
                (visible || !firstMarkObj.activeSelf)))
            return;
        firstMarkSig = h;
        firstMarkSigValid = true;
        if (!visible)
        {
            // 只隐藏不销毁：下一局先出座位/名字变化走原地
            // 更新，不再每局整件重建（发牌首帧来源之一）
            if (firstMarkObj != null)
                SetActiveIfChanged(firstMarkObj, false);
            return;
        }
        if (TryUpdateFirstMarkInPlace())
        {
            UpdateFirstMarkAnim();
            return;
        }
        if (firstMarkObj != null)
        {
            firstMarkObj.SetActive(false);
            Destroy(firstMarkObj);
            firstMarkObj = null;
            firstMarkRoot = null;
            firstMarkInner = null;
            firstMarkGroup = null;
            firstMarkGlow = null;
            firstMarkShaft = null;
            firstMarkHead = null;
            firstMarkNameLabel = null;
            firstMarkStars.Clear();
        }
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
        firstMarkSettled = false;
        var inner = new GameObject("FirstMarkInner", typeof(RectTransform),
            typeof(CanvasGroup));
        inner.transform.SetParent(root.transform, false);
        Place(inner, W - safeM - 64f, 92f, 98f, 46f);
        firstMarkInner = inner.GetComponent<RectTransform>();
        firstMarkGroup = inner.GetComponent<CanvasGroup>();
        firstMarkRoot = inner;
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
        firstMarkShaft = PanelIn(t, -24f + d.x * 0.5f, d.y * 0.5f,
            15f, 2.6f, arrowCol, true, 1.3f);
        firstMarkShaft.transform.localRotation =
            Quaternion.Euler(0, 0, ang);
        firstMarkHead = PanelIn(t, -24f + d.x * 9f, d.y * 9f,
            9f, 11f, arrowCol, false);
        firstMarkHead.sprite = DiamondSprite();
        firstMarkHead.type = Image.Type.Simple;
        firstMarkHead.transform.localRotation =
            Quaternion.Euler(0, 0, ang - 90f);
        // 文字左对齐（左缘 dx=-2）
        LabelInLeft(t, "首 出", 17f, StyleFg(), -2f, -8f);
        firstMarkNameLabel = LabelInLeft(t, names[firstMarkSeat],
            11f, WithA(StyleFg(), 0.92f), -2f, 10f);
        firstMarkViewStyle = btnStyle;
        firstMarkViewSafeM = safeM;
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

    // 先出座位/名字原地更新：箭头方向+名字逐项照构建
    // 几何；风格/安全区变化（面板色/位置）回退整件重建
    private bool TryUpdateFirstMarkInPlace()
    {
        if (firstMarkObj == null || firstMarkInner == null ||
            firstMarkGroup == null || firstMarkGlow == null ||
            firstMarkShaft == null || firstMarkHead == null ||
            firstMarkNameLabel == null ||
            firstMarkViewStyle != btnStyle ||
            Mathf.Abs(firstMarkViewSafeM - safeM) > 0.001f ||
            firstMarkObj.transform.parent != tableLayer)
            return false;
        Vector2[] dirs =
        {
            new Vector2(-0.7f, 0.7f), new Vector2(-1f, 0f),
            new Vector2(-0.7f, -0.7f), new Vector2(0f, 1f),
        };
        Vector2 d = dirs[Mathf.Clamp(firstMarkSeat, 0, 3)];
        float ang = Mathf.Atan2(-d.y, d.x) * Mathf.Rad2Deg;
        SetRectIn(firstMarkShaft.GetComponent<RectTransform>(),
            -24f + d.x * 0.5f, d.y * 0.5f, 15f, 2.6f);
        firstMarkShaft.transform.localRotation =
            Quaternion.Euler(0, 0, ang);
        SetRectIn(firstMarkHead.GetComponent<RectTransform>(),
            -24f + d.x * 9f, d.y * 9f, 9f, 11f);
        firstMarkHead.transform.localRotation =
            Quaternion.Euler(0, 0, ang - 90f);
        float nw = MeasureText(names[firstMarkSeat], 11f);
        ResetLabelIn(firstMarkNameLabel, names[firstMarkSeat],
            11f, WithA(StyleFg(), 0.92f), -2f + nw / 2f, 10f,
            nw + 4f, 16.5f, TextAnchor.MiddleLeft);
        firstMarkRoot = firstMarkInner.gameObject;
        firstMarkSettled = false;
        return true;
    }

    private void UpdateFirstMarkAnim()
    {
        if (firstMarkObj == null || firstMarkInner == null) return;
        // 隐藏复用后显隐以可见条件为准：结算/首出已过/
        // 回首页不再被动画重新显示（原靠销毁防此）
        bool show = state == "table" && firstMarkSeat >= 0 &&
            phase != "settlement" &&
            (phase != "dealing" || dealT >= DealTotal - 0.48f);
        if (firstMarkObj.activeSelf != show)
            firstMarkObj.SetActive(show);
        if (!show)
        {
            firstMarkSettled = false;
            return;
        }
        float enter = phase == "dealing"
            ? Mathf.Clamp01((dealT - (DealTotal - 0.48f)) / 0.48f) : 1f;
        // 入场完成稳态：不再每帧写位置/缩放/旋转/透明度
        // （每帧写必脏本层画布），只留下方 30Hz 光晕呼吸
        if (!(enter >= 1f && firstMarkSettled))
        {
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
            firstMarkSettled = enter >= 1f;
        }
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
        HideDealPool(); // 池保留下一局复用，不整层销毁
        dealFan.Clear();
        dealMyCards.Clear();
        // dealBlocker 引用保留（已随池隐藏）：原先在此置空，
        // 下一局 BuildDealLayer 池判定必失效、整池销毁重建
        // 63 张牌，发牌池化等于没做（后续局首帧 46-49ms 主源）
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
        fxRoot = null;
        ClearFxParts();
        ClearFxLayerKeepSparks();
        var lines = new List<string>();
        foreach (string part in tributeNote.Replace("。", "，").Split('，'))
            if (part.Trim() != "") lines.Add(part.Trim());
        if (lines.Count == 0) lines.Add(tributeNote);
        EnsureTributeSkeleton();
        string sig = W + "|" + SafeH + "|"
            + string.Join("|", lines.ToArray());
        if (tributeSig != sig)
        {
            tributeSig = sig;
            Clear(tributeSeg);
            float pw = Mathf.Min(520f, W - 48f);
            float ph = 18f + 30f + 8f + lines.Count * 22f + 18f;
            float cy = SafeH * 0.44f;
            var t = tributeSeg;
            Panel(t, W / 2f, cy + 10f, pw, ph,
                new Color(0f, 0f, 0f, 0.55f), true, false, 22f);
            Panel(t, W / 2f, cy, pw, ph, WithA(Gold, 0.9f),
                true, false, 22f);
            GradPanel(t, W / 2f, cy, pw - 3.6f, ph - 3.6f,
                new Color(NavyLight.r, NavyLight.g,
                    NavyLight.b, 0.96f),
                new Color(NavyDeep.r, NavyDeep.g,
                    NavyDeep.b, 0.96f), 20.2f);
            Panel(t, W / 2f, cy, pw - 10f, ph - 10f,
                WithA(GoldLight, 0.35f), true, false, 18f);
            GradPanel(t, W / 2f, cy, pw - 12f, ph - 12f,
                new Color(NavyLight.r, NavyLight.g,
                    NavyLight.b, 0.96f),
                new Color(NavyDeep.r, NavyDeep.g,
                    NavyDeep.b, 0.96f), 17f);
            Label(t, "进贡", 22f, GoldLight, W / 2f,
                cy - ph / 2f + 33f, pw - 40f, 28);
            for (int k = 0; k < lines.Count; k++)
                Label(t, lines[k], 15.5f, Cream, W / 2f,
                    cy - ph / 2f + 66f + k * 22f, pw - 40f, 20);
        }
        tributeRoot.SetActive(true);
        tributeGroup.alpha = 1f;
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
        if (!GuandanEngine.HasBeat(Hand, lastPlayInfo, roundLevel))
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
            // 托管接管强档：更宽候选+未来采样（后台线程算，
            // 不占主线程；WebGL 同步算不给采样预算防冻帧）
            Strong = (seat == 0 && trustee)
                || netTrusteeSeats.Contains(seat),
#if UNITY_WEBGL
            ThinkMs = 0,
#else
            ThinkMs = ((seat == 0 && trustee)
                || netTrusteeSeats.Contains(seat)) ? 350 : 0,
#endif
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
        aiVoiceGoverned = false;
        aiDecideStartTime = Time.time;
        aiThinkingSeat = seat;
        // Decide 延后到下一帧（V1.8）：本帧是回合切换
        // RefreshTable 全量重建帧，同步决策叠加成掉帧尖峰。
        // 输入在此刻快照（手牌副本/上家/上下文/级牌），
        // 下帧算出的结果与原同步算完全一致。
        // aiHasPending 待决策就绪才置 true，
        // 计时到期守卫照常防未就绪误打。
        aiDecideSeq++;
        RunLog(LOG_AI, "调度 seat=" + seat + " 手牌="
            + hands[seat].Count + (prev != null ? " 跟牌" : " 领出"));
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

    // 下一帧 Update 开头启动延后的 AI 决策（后台线程算，
    // 主线程轮询完成）。序号被作废（托管取消/重开/回首页/
    // 快照覆盖/新调度）或座位阶段已变就丢弃，绝不把旧
    // 决策打出去。旧任务未算完时新调度等它结束再启动，
    // 避免两个 Decide 并发抢缓存锁。
    private void RunDeferredAiDecide()
    {
        if (aiDecidePendingSeq < 0) return;
        if (Time.frameCount <= aiDecideFrame) return; // 至少隔一帧
        if (aiDecideJob != null
            && aiDecideJob.Seq != aiDecidePendingSeq)
        {
            // 已作废/被新调度取代的旧任务：等它算完丢弃
            if (!aiDecideJob.Task.IsCompleted) return;
            aiDecideJob = null;
        }
        if (aiDecideJob == null)
        {
            int seq = aiDecidePendingSeq;
            if (seq != aiDecideSeq)
            {
                aiDecidePendingSeq = -1;
                return;
            }
            if (state != "table" || phase != "ai" ||
                currentSeat != aiDecideSeat ||
                aiThinkingSeat != aiDecideSeat)
            {
                aiDecidePendingSeq = -1;
                return;
            }
            var job = new AiDecideJob
            {
                Seq = seq,
                HandCount = aiDecideHand.Count,
                Prev = aiDecidePrev,
                Ctx = aiDecideCtx,
                StartTime = aiDecideStartTime,
                Hand = aiDecideHand,
                Level = aiDecideLevel,
            };
            aiDecideHand = null;
            aiDecidePrev = null;
            aiDecideCtx = null;
#if UNITY_WEBGL
            // WebGL 无后台线程：同步算（与第三批前一致）。
            // Decide 抛异常必须兜底:异常穿出 Update 后
            // aiDecidePendingSeq 未清,下一帧同输入重试
            // 再抛,每帧抛错且回合永不推进
            DecideResult syncDecision;
            try
            {
                syncDecision = GuandanAI.Decide(job.Hand,
                    job.Prev, job.Level, job.Ctx);
            }
            catch (Exception e)
            {
                syncDecision = AiFallbackDecision(job, e);
            }
            aiDecidePendingSeq = -1;
            FinishAiDecide(job, syncDecision);
#else
            var hand = job.Hand;
            var prev = job.Prev;
            int level = job.Level;
            var ctx = job.Ctx;
            job.Task = Task.Run(() =>
                GuandanAI.Decide(hand, prev, level, ctx));
            aiDecideJob = job;
#endif
            return;
        }
        if (!aiDecideJob.Task.IsCompleted) return;
        var doneJob = aiDecideJob;
        aiDecideJob = null;
        aiDecidePendingSeq = -1;
        if (doneJob.Seq != aiDecideSeq) return;
        if (state != "table" || phase != "ai" ||
            currentSeat != aiDecideSeat ||
            aiThinkingSeat != aiDecideSeat)
            return;
        DecideResult decision;
        try
        {
            decision = doneJob.Task.Result;
        }
        catch (Exception bgEx)
        {
            // 后台异常兜底：主线程同步重算（旧行为），不误打。
            // 重算再抛不能穿出:此时 pending 已清、无待出
            // 牌,异常穿出后回合永久卡死,落安全兜底决策
            try
            {
                decision = GuandanAI.Decide(doneJob.Hand,
                    doneJob.Prev, doneJob.Level, doneJob.Ctx);
            }
            catch (Exception e)
            {
                RunLog(LOG_ANOMALY, "AI后台决策异常 "
                    + bgEx.GetType().Name);
                decision = AiFallbackDecision(doneJob, e);
            }
        }
        FinishAiDecide(doneJob, decision);
    }

    // AI 决策异常安全兜底：跟牌直接过牌（合法）；
    // 领出不能过,出最小单张。兜底本身再抛就退到
    // 手牌首张/过牌,保证回合必推进不卡死。
    private DecideResult AiFallbackDecision(
        AiDecideJob job, Exception e)
    {
        RunLog(LOG_ANOMALY, "AI决策异常兜底 seat="
            + aiDecideSeat + " " + e.GetType().Name
            + " " + e.Message);
        var result = new DecideResult();
        try
        {
            if (job.Prev == null && job.Hand != null
                && job.Hand.Count > 0)
            {
                Card best = job.Hand[0];
                int bestStrength = GuandanEngine.Strength(
                    best, job.Level);
                for (int i = 1; i < job.Hand.Count; i++)
                {
                    int st = GuandanEngine.Strength(
                        job.Hand[i], job.Level);
                    if (st < bestStrength)
                    {
                        bestStrength = st;
                        best = job.Hand[i];
                    }
                }
                result.Cards.Add(best);
            }
        }
        catch (Exception)
        {
            result.Cards.Clear();
            if (job.Prev == null && job.Hand != null
                && job.Hand.Count > 0)
                result.Cards.Add(job.Hand[0]);
        }
        return result;
    }

    // 决策落定（主线程）：拟人思考/语音自适应等待与第三批
    // 前一致，思考时长从调度时起算，后台计算耗时已包含在内。
    private void FinishAiDecide(AiDecideJob job, DecideResult decision)
    {
        if (job.Seq != aiDecideSeq) return;
        RunLog(LOG_AI, "决策完成 seat=" + aiDecideSeat + " 耗时="
            + ((Time.time - job.StartTime) * 1000f).ToString("0")
            + "ms 候选=" + decision.Evaluated
            + " 手牌=" + job.HandCount + " 结果="
            + (decision.Cards == null || decision.Cards.Count == 0
                ? "过牌" : decision.Cards.Count + "张")
#if UNITY_WEBGL
            + " 同步"
#else
            + " 后台"
#endif
            );
        float think = HumanThinkSeconds(job.HandCount,
            job.Prev as ComboInfo, decision.Cards, job.Ctx);
        // 自适应节奏：等待 = max(拟人思考, 上一家语音队列剩余
        // +0.12 秒间隔)，语音长就等语音、语音短不额外拖慢；
        // 自测加速档（LanAdjustAiTimer 压缩）不等待语音。
        float adjusted = LanAdjustAiTimer(think);
        float voiceWait = 0f;
        if (adjusted >= think - 0.001f && lanSound != null)
            voiceWait = lanSound.VoiceRemainingSeconds() + 0.40f;
        aiVoiceGoverned = voiceWait > adjusted;
        aiVoiceDeadline = job.StartTime + 6.5f;
        float wait = Mathf.Max(adjusted,
            Mathf.Min(voiceWait, 6.5f));
        aiTimer = Mathf.Max(0.03f,
            wait - (Time.time - job.StartTime));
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
            if (ctx != null && ctx.PartnerWinning) { lo = 0.70f; hi = 1.20f; }
            else if (prev != null && (prev.IsBomb || prev.MainRank >= 13))
            { lo = 0.85f; hi = 1.40f; }
            else { lo = 1.30f; hi = 2.10f; }
        }
        else if (cards.Count >= handCount)
        {
            lo = 0.80f; hi = 1.30f; // 一手走完，利落
        }
        else
        {
            var info = GuandanEngine.Classify(cards, roundLevel);
            if (info != null && info.IsBomb) { lo = 1.50f; hi = 2.50f; }
            else if (prev == null)
            {
                // 领出：手牌越多越要规划，残局领出也慎重
                if (handCount > 18) { lo = 1.35f; hi = 2.20f; }
                else if (handCount <= 8) { lo = 1.10f; hi = 1.85f; }
                else { lo = 1.00f; hi = 1.70f; }
                if (ctx != null && ctx.PartnerRemaining <= 4
                    && cards.Count == 1) { lo = 0.80f; hi = 1.30f; }
            }
            else if (info != null && info.MainRank >= 90)
            { lo = 1.40f; hi = 2.20f; } // 交级牌/王，犹豫一下
            else { lo = 0.95f; hi = 1.65f; } // 普通跟牌
            if (ctx != null && (ctx.OpponentMinRemaining <= 3
                || ctx.PartnerRemaining <= 2))
            { lo += 0.20f; hi += 0.40f; } // 残局关键手
        }
        float t = lo + (hi - lo) * r;
        double roll = rng.NextDouble();
        if (roll < 0.08) t *= 0.75f;        // 偶尔快出（不再秒出）
        else if (roll > 0.94) t *= 1.45f;   // 偶尔长考
        return Mathf.Clamp(t, 0.65f, 3.2f);
    }

    private void PlayMine()
    {
        MarkGesture(G_PLAY);
        if (!IsMyTurn) return;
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
            RunLog(LOG_ANOMALY, "玩家非法牌型拦截 sel=" + cards.Count);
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
        MarkGesture(G_PASS);
        if (!IsMyTurn) return;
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
        if (seat != currentSeat)
            RunLog(LOG_ANOMALY, "出牌座位不一致 seat=" + seat
                + " current=" + currentSeat);
        bool wasBeat = lastPlaySeat >= 0 && lastPlaySeat != seat;
        // 意图随上家：跟钢板时歧义 6 张按钢板落定，领出默认连对
        var info = GuandanEngine.ClassifyForPrev(cards,
            wasBeat ? lastPlayInfo : null, roundLevel);
        if (!info.Valid)
        {
            RunLog(LOG_ANOMALY, "非法牌型拦截 seat=" + seat
                + " 张数=" + cards.Count);
            return;
        }
        RunLog(LOG_TURN, "出牌 seat=" + seat + " " + info.Name
            + " " + cards.Count + "张 剩"
            + (hands[seat].Count - cards.Count));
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
        if (seat != currentSeat)
            RunLog(LOG_ANOMALY, "过牌座位不一致 seat=" + seat
                + " current=" + currentSeat);
        if (lastPlaySeat < 0 || lastPlaySeat == seat) return;
        RunLog(LOG_TURN, "过牌 seat=" + seat);
        aiThinkingSeat = -1;
        aiHasPending = false; aiDecideSeq++;
        firstMarkSeat = -1;
        playedCards[seat] = new List<Card>();
        passFlag[seat] = true;
        comboName[seat] = "";
        passes++;
        // 只判有无可管（HasBeat 同候选池，不生成提示列表）：
        // 结果传给 LanOnPass 台词池
        bool cannot = !GuandanEngine.HasBeat(hands[seat], lastPlayInfo,
            roundLevel);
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
        int matchWinner = GuandanEngine.MatchWinner(RoomCfg.RuleMode,
            teamLevelIdx[0], teamLevelIdx[1], res.WinTeam);
        string[] rankNames = { "头游", "二游", "三游", "末游" };
        string rankLine = "";
        for (int i = 0; i < 4; i++)
        {
            rankLine += rankNames[i] + " " + names[finished[i]] +
                (finished[i] % 2 == 0 ? "（我方）" : "（对方）");
            if (i < 3) rankLine += " · ";
        }
        fxLevelNote = matchOver || mode=="quick" ? "" :
            LanUpgradeText(res.Up,roundLevel) + " · 下一局打 " + GuandanEngine.RankText(roundLevel);
        string winName = res.WinTeam == 0 ? "我方" : "对方";
        if (matchOver)
        {
            settlementTitle = "★ " + (matchWinner == 0 ? "我方" : "对方") + " 赢下整场！";
            settlementText = (matchNote != "" ? matchNote
                : "打 A 成功，全场结束。")
                + RestartHint();
        }
        else
        {
            settlementTitle = winName + "获胜";
            settlementText = winName + "头游，队友第 " + res.PartnerRank +
                " 名，" + LanUpgradeText(res.Up, roundLevel) + "。下一局打 " +
                GuandanEngine.RankText(roundLevel) + "。"
                + (matchNote != "" ? matchNote : "");
        }
        settlementText += " 本局倍数 ×" + res.Multiplier +
            "（炸弹 " + bombCount + " 个）。\n" + rankLine;
        if (mode == "quick")
        {
            settlementText = "快速开始结果：" + winName + "获胜 · 头游 " +
                names[finished[0]] + " · " + winName
                + (res.Up == 0 ? "保级" : "升 " + res.Up + " 级")
                + "。快速开始到此结束，点「再来一局」直接重开，或回到首页。\n" +
                rankLine;
        }
        broadcast = settlementTitle;
        phase = "settling";
        settleDelay = 1.55f;
        settlementFxStarted = true;
        ShowSettlementFx();
        RefreshTable();
        LanOnSettle(res.Up, matchWinner);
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
        MarkGesture(G_HINT);
        if (!IsMyTurn) return;
        SndClick();
        object prev = null;
        if (lastPlaySeat >= 0 && lastPlaySeat != 0) prev = lastPlayInfo;
        // 缓存键：手牌集合签名 + 上家座位/牌型（类型/主牌/
        // 张数/威力/炸弹）+ 级牌 + 局势标量（队友正赢/队友
        // 剩张/对手最少/下家剩张，与 MakeContext(0) 推导
        // 逐项一致，HintAdvice 只用这四项）。连点轮换组合
        // 命中缓存，不重跑全候选枚举、不重分类牌型名；
        // 提示口径与轮换顺序（hintStep 取模）不变。
        int partnerRemaining = finished.Contains(2) ? 0 : counts[2];
        int opponentMin = 27;
        foreach (int o in new[] { 1, 3 })
            if (!finished.Contains(o))
                opponentMin = Mathf.Min(opponentMin, counts[o]);
        int nextRemaining = finished.Contains(3) ? 27 : counts[3];
        ulong key = HandSetSig();
        key = SigMix(key, roundLevel);
        key = SigMix(key, lastPlaySeat);
        if (prev != null && lastPlayInfo != null)
        {
            key = SigMixStr(key, lastPlayInfo.Type);
            key = SigMix(key, lastPlayInfo.MainRank);
            key = SigMix(key, lastPlayInfo.Count);
            key = SigMix(key, (int)(lastPlayInfo.Power * 1000.0));
            key = SigMix(key, lastPlayInfo.IsBomb ? 1 : 0);
        }
        key = SigMix(key, lastPlaySeat == 2 ? 1 : 0);
        key = SigMix(key, partnerRemaining);
        key = SigMix(key, opponentMin);
        key = SigMix(key, nextRemaining);
        HintAdvice advice;
        if (hintCacheValid && key == hintCacheKey &&
            hintCacheAdvice != null &&
            hintCacheNames.Count == hintCacheAdvice.Combos.Count)
        {
            advice = hintCacheAdvice;
        }
        else
        {
            advice = GuandanEngine.HintAdvice(Hand, prev, roundLevel,
                MakeContext(0));
            hintCacheNames.Clear();
            for (int i = 0; i < advice.Combos.Count; i++)
                hintCacheNames.Add(GuandanEngine.ClassifyForPrev(
                    advice.Combos[i], prev, roundLevel).Name);
            hintCacheAdvice = advice;
            hintCacheKey = key;
            hintCacheValid = true;
        }
        if (advice.Combos.Count == 0)
        {
            SndError(); broadcast = advice.PassAdvice != ""
                ? advice.PassAdvice
                : "没有能管住的牌，建议点「不出」";
            RefreshStatic();
            return;
        }
        int pickIdx = hintStep % advice.Combos.Count;
        var pick = advice.Combos[pickIdx];
        bool firstHint = hintStep == 0;
        hintStep++;
        SelectCards(pick);
        string pickName = hintCacheNames[pickIdx];
        broadcast = "提示：" + pickName + "（再点一次提示换一组合）";
        if (advice.Note != "" && firstHint)
            broadcast = advice.Note + " 提示：" + pickName;
        // 播报段原地改字（RefreshStatic 内），手牌走增量
        // 选中，操作组可出原地翻转，均不重建静态段
        RefreshStatic();
        RefreshHand();
        RefreshAction();
    }

    private void SuitPick(string suit)
    {
        MarkGesture(G_SUIT);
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
        MarkGesture(G_SORT);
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
        // 理牌切换会上下移动操作组（grouped 时 posY 上移 32），
        // 倒计时须同步刷新到同一 posY 与按钮中心对齐；只刷
        // 操作组会让时钟留在旧高度，压在按钮与手牌之间。
        RefreshClock();
    }

    private void SetTrustee(bool on)
    {
        MarkGesture(G_TRUSTEE);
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
        // 只刷真变的：静态(播报/徽章/底栏原地)+手牌变暗
        // +操作组+时钟；整表刷连带气泡/首出标记白标脏
        RefreshStatic();
        RefreshHand();
        RefreshAction();
        RefreshClock();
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
    // 牌图分批预载：免发牌首帧集中加载。浮层不再预热——
    // 10:44 包在启动/进首页期间同步全量构建四浮层（各
    // 45-74ms）叠加画布重排，首页点规则/设置直接卡住；
    // 浮层回到点按首次构建、之后缓存显隐的已验证路径。
    // 预载只在启动动画结束、无浮层/公告/更新弹窗时跑，
    // 每步 4 张、间隔 0.3 秒，点按打开浮层立即让路。
    // 本帧有手指落下/抬起（点按边沿）：首页环境动画与预载
    // 让路一帧，按压反馈/浮层首帧不与雪/漂浮重排抢帧；
    // 动画累积 dt 不丢，下一帧补步进，速度不变、肉眼无差
    private static bool HomePointerEdge()
    {
        for (int i = 0; i < Input.touchCount; i++)
        {
            var phase = Input.GetTouch(i).phase;
            if (phase == TouchPhase.Began ||
                phase == TouchPhase.Ended ||
                phase == TouchPhase.Canceled)
                return true;
        }
        return Input.GetMouseButtonDown(0) ||
            Input.GetMouseButtonUp(0);
    }

    private void PrewarmTick(float dt)
    {
        if (state != "home" || overlay != "" || !launchDone
            || announceShow || updateShow)
            return;
        // 四页预建续建只在牌图/牌桌预建的步间空帧推进，
        // 同一帧不叠两份构建活
        if (prewarmStep > PrewarmLastStep || prewarmTimer > dt)
            OverlayPrebuildTick(dt);
        if (prewarmStep > PrewarmLastStep)
        {
            // 牌桌预建齐了再续建入口/设置页缓存（点按优先）
            if (!LanEntryPrebuildDone()) LanEntryPrebuildTick(dt);
            else if (!OnlineEntryPrebuildDone())
                OnlineEntryPrebuildTick(dt);
            else if (!LanSettingsPrebuildDone())
                LanSettingsPrebuildTick(dt);
            else if (!OnlineSettingsPrebuildDone())
                OnlineSettingsPrebuildTick(dt);
            else LaunchWarmTick(dt);
            return;
        }
        prewarmTimer -= dt;
        if (prewarmTimer > 0f) return;
        if (HomePointerEdge())
        {
            prewarmTimer = 0.05f; // 点按帧不加载，稍后补
            return;
        }
        PrewarmStepOnce();
    }

    // 牌图/牌桌/发牌池预建单步（首页空闲与启动期共用）：
    // 启动期每帧推一步藏进启动动画，进首页立刻开局也不
    // 再在发牌首帧补建池（原首页预建牌图步间隔 0.3 秒，
    // 光牌图就拖 4 秒多，快手开局必撞未建齐）
    private void PrewarmStepOnce()
    {
        if (prewarmStep > PrewarmLastStep) return;
        if (prewarmStep <= 13)
        {
            prewarmTimer = 0.3f;
            string[] suits = { "s", "h", "c", "d" };
            string[] ranks = { "A", "2", "3", "4", "5", "6",
                "7", "8", "9", "10", "J", "Q", "K" };
            int from = prewarmStep * 4;
            for (int i = from; i < from + 4 && i < 52; i++)
                Tex("card_" + suits[i / 13] + "_" + ranks[i % 13]);
            if (prewarmStep == 0)
            {
                Tex("joker_big"); Tex("joker_small");
                Tex("card_back");
            }
            prewarmStep++;
            return;
        }
        // 牌图齐了再分帧预建牌桌：每步一个静态段/一批池
        // 对象，间隔 0.04 秒，单步约 1-3ms，首页漂浮牌
        // 不卡（对象全建在未激活的 tableLayer 下，无画布
        // 重排）。进对局首帧（原静段 13-22ms + 建池余量
        // 24-61ms）只剩各段原地更新与补齐缺的池对象；
        // 预建一半就开局也行，BuildDealLayer/TryReuse
        // 只补缺的。风格/安全区/名字等预建后变化时各段
        // 签名与原地校验照常触发重建，不显陈旧画面。
        prewarmTimer = 0.04f;
        switch (prewarmStep)
        {
            case 14:
                RefreshTableBg();
                RefreshFrameSection();
                break;
            case 15: RefreshBroadcastSection(); break;
            case 16:
                RefreshStaticSection(2, StaticTopSig(),
                    staticTopLayer, BuildStaticTop);
                break;
            case 17:
            case 18:
            case 19:
            {
                int seat = BadgeSeatOrder[prewarmStep - 17];
                RefreshBadgeSection(seat, SeatCenter(seat),
                    false);
                break;
            }
            case 20:
                RefreshBadgeSection(0,
                    new Vector2(safeM + 59f, SafeH - 23f), true);
                break;
            case 21:
                RefreshPlayedSection(0);
                RefreshPlayedSection(1);
                break;
            case 22:
                RefreshPlayedSection(2);
                RefreshPlayedSection(3);
                break;
            case 23:
                RefreshStaticSection(11, StaticBottomSig(),
                    staticBottomLayer, BuildStaticBottom);
                RefreshSuitSection();
                break;
            case 24:
                // 联机时 BuildBottomButtons 会 Clear(panelLayer)
                // 连带表情/观战面板，签名跳过时面板不重建，
                // 故只预建单机底栏钮，联机首帧照常构建
                if (netRole == "none")
                    RefreshBottomBtnSection();
                break;
            case 25:
                prewarmTableBuild = true;
                RefreshAction();
                prewarmTableBuild = false;
                break;
            case 26:
                prewarmTableBuild = true;
                RefreshClock();
                prewarmTableBuild = false;
                break;
            case 27:
            {
                int keepSeat = firstMarkSeat;
                firstMarkSeat = 0;
                prewarmTableBuild = true;
                RefreshFirstMark();
                prewarmTableBuild = false;
                firstMarkSeat = keepSeat;
                break;
            }
            case 28: // 扇面牌背池，每批 6 张
                PrewarmDealFanBatch();
                if (dealFanPool.Count < FanCount) return;
                break;
            case 29: // 己方发牌牌面池，每批 5 张
                PrewarmDealMyBatch();
                if (dealMyPool.Count < 27) return;
                break;
            case 30: // 手牌视图池，每批 5 张
                PrewarmHandBatch();
                if (handCardViews.Count + handCardPool.Count
                    < 27) return;
                break;
            case 31: // 发牌拦截/胶囊/级牌提示整件预建藏起
                EnsureDealChrome(false);
                break;
            // 以下为启动全初始化增步：出牌/理牌/火花池与
            // 特效/气泡/Toast/名字时钟/引擎，首局首帧不再
            // 新建池对象、不再首现大字字形、不再首跑引擎
            case 32: PrewarmPlayedSeat(0); break;
            case 33: PrewarmPlayedSeat(1); break;
            case 34: PrewarmPlayedSeat(2); break;
            case 35: PrewarmPlayedSeat(3); break;
            case 36: PrewarmHandTags(); break;
            case 37: // 火花池每批 22 个
                PrewarmFxSparksBatch();
                if (fxSparkPool.Count < 44) return;
                break;
            case 38:
                PrewarmFxSparksBatch();
                if (fxSparkPool.Count < 44) return;
                break;
            case 39: // 特效圆环图 + 大字字形（顺子/钢板档）
                // 只暖各档实际文案字、进 font_fx 图集：全字
                // 集八档进 main 约 28M px 爆 4096 图集
                // （18:46 启动 86 条装不下），收窄后约 9M
                RingSprite(0.982f);
                PrewarmGlyphs("顺子连对", 50f, fontFx);
                PrewarmGlyphs("钢板", 60f, fontFx);
                PrewarmGlyphs("♠♥♣♦★", 26f, fontFx);
                break;
            case 40: // 大字字形（同花顺/天王炸/六张炸弹档）
                PrewarmGlyphs("同花顺", 129f, fontFx);
                PrewarmGlyphs("炸弹王炸", 37f, fontFx);
                break;
            case 41: // 大字字形（炸弹档 70/73/79/80）
                PrewarmGlyphs("♥★", 20f, fontFx);
                break;
            case 42: // 气泡四座视图建齐藏起
                for (int seat = 0; seat < 4; seat++)
                {
                    var bv = EnsureBubbleView(seat);
                    if (bv.Root != null
                        && string.IsNullOrEmpty(bubbleText[seat]))
                        bv.Root.SetActive(false);
                }
                break;
            case 43: // Toast 骨架建齐（根保持隐藏）
                EnsureToastSkeleton();
                break;
            case 44: PrewarmNameClockGlyphs(); break;
            case 45: EngineWarmStep(45); break;
            case 46: EngineWarmStep(46); break;
            case 47: EngineWarmStep(47); break;
            case 48: // 首页首显预热：雪/粒子/右上钮启动期
                // 建齐(回首页只分帧显，不再首帧新建300雪花)
                EnsureHomeFxLayers();
                EnsureHomeTopButtons();
                break;
            case 49: // 背景纹理全档进显存：换背景/进对局
                // 首帧不再首载大图
                Tex("HomeBg1"); Tex("HomeBg2"); Tex("HomeBg4");
                for (int i = 1; i <= 8; i++)
                    Tex("TableBgOval" + i);
                break;
            case 50: // 发牌/底栏各态字形：首局首帧不首现
                PrewarmGlyphs("发牌中…托管托管中理牌还原表情",
                    14.5f);
                PrewarmGlyphs("发牌中…", 15f);
                break;
        }
        prewarmStep++;
    }

    // 预建通用牌：级牌点数红桃，角标子件齐全，后续换图
    // 只切换角标显隐/文字，不再新建角标三件
    private Card PrewarmCard()
    {
        return new Card(
            GuandanEngine.RankText(roundLevel), "♥");
    }

    private void PrewarmDealFanBatch()
    {
        dealPoolCw = CardW();
        for (int n = 0; n < 6 && dealFanPool.Count < FanCount;
            n++)
        {
            var back = CardBack(dealLayer, W / 2f,
                H / 2f - FanUpShift, FanCardW);
            var group = back.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            back.AddComponent<Canvas>();
            dealFanPool.Add(back);
            dealFanPoolRts.Add(
                back.GetComponent<RectTransform>());
            dealFanPoolGroups.Add(group);
            back.SetActive(false);
        }
    }

    private void PrewarmDealMyBatch()
    {
        float cw = CardW();
        dealPoolCw = cw;
        var card = PrewarmCard();
        for (int n = 0; n < 5 && dealMyPool.Count < 27; n++)
        {
            var go = CardView(dealLayer, card, W / 2f,
                H / 2f - FanUpShift, cw, false, false);
            var group = go.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            go.AddComponent<Canvas>();
            dealMyPool.Add(go);
            dealMyPoolRts.Add(go.GetComponent<RectTransform>());
            dealMyPoolGroups.Add(group);
            dealMyPoolRaws.Add(
                go.GetComponentInChildren<RawImage>(true));
            go.SetActive(false);
        }
    }

    private void PrewarmHandBatch()
    {
        float cw = CardW();
        var card = PrewarmCard();
        for (int n = 0; n < 5 &&
            handCardViews.Count + handCardPool.Count < 27; n++)
        {
            var go = CardView(handLayer, card, W / 2f,
                HandTop() + HandH() - 6f, cw, false, false);
            var view = RegisterHandCard(go, card, cw, false,
                false, 0f);
            handCardViews.Remove(view);
            peekGroups.RemoveAt(peekGroups.Count - 1);
            peekGroupBigText.RemoveAt(peekGroupBigText.Count - 1);
            handCardPool.Add(view);
            go.SetActive(false);
        }
    }


    // 单家出牌池预建：8 张牌面+牌型标签+不出标记建齐
    // 藏起（多张出牌/过牌首帧只原地更新）。已有池对象
    // 不动（回首页续建时可能带上一局状态，下一局段签名/
    // 活跃子数校验照常触发原地刷新）；新建件全隐藏，
    // 不改变段活跃子数、签名跳过不受影响
    private void PrewarmPlayedSeat(int seat)
    {
        var layer = staticPlayedLayers[seat];
        if (layer == null) return;
        var pool = playedCardPools[seat];
        for (int i = pool.Count - 1; i >= 0; i--)
            if (pool[i].Root == null || pool[i].Border == null
                || pool[i].Raw == null
                || pool[i].Root.transform.parent != layer)
                pool.RemoveAt(i);
        Vector2 center = PlayedCenter(seat);
        var card = PrewarmCard();
        while (pool.Count < 8)
        {
            var v = CreatePlayedCardView(layer, card,
                center.x, center.y - 8f, false);
            v.Root.SetActive(false);
            pool.Add(v);
        }
        var combo = playedComboViews[seat];
        if (combo == null || combo.Panel == null
            || combo.Label == null
            || combo.Panel.transform.parent != layer)
        {
            float ly = center.y + 36f * 1.42f / 2f - 5f + 9.5f;
            combo = new PlayedComboView
            {
                Panel = Panel(layer, center.x, ly, 60f, 19f,
                    new Color(0f, 0f, 0f, 0.4f), true, false,
                    9.5f),
                Label = Label(layer, "", 11.5f, GoldLight,
                    center.x, ly, 60f, 17),
            };
            combo.Panel.gameObject.SetActive(false);
            combo.Label.gameObject.SetActive(false);
            playedComboViews[seat] = combo;
        }
        var marker = playedMarkers[seat];
        if (marker == null || marker.Root == null
            || marker.Border == null || marker.Core == null
            || marker.Label == null)
        {
            float tw = MeasureText("不出", 17f) + 32f;
            ShowPlayedMarker(seat, layer, center, "不出", 17f,
                tw, 34f, WithA(Cream, 0.35f),
                WithA(Cream, 0.9f));
            DetachPlayedMarker(seat); // 摘回标记池藏起
        }
    }

    // 理牌列标签池预建 10 个：首次理牌不再新建 20 件
    // （结构与手牌增量构建的标签逐项一致，藏在手牌层）
    private void PrewarmHandTags()
    {
        for (int i = handTagPool.Count - 1; i >= 0; i--)
        {
            var t = handTagPool[i];
            if (t.PanelRt == null || t.LabelRt == null
                || t.PanelImg == null || t.Label == null
                || t.PanelCg == null || t.LabelCg == null
                || t.PanelRt.parent != handLayer)
                handTagPool.RemoveAt(i);
        }
        while (handTagViews.Count + handTagPool.Count < 10)
        {
            var tp = Panel(handLayer, 0f, 0f, 15f, 20f,
                new Color(1f, 1f, 1f, 0.95f));
            var tl = Label(handLayer, "", 10, Color.black,
                0f, 0f, 15, 20);
            tp.gameObject.AddComponent<Canvas>();
            tl.gameObject.AddComponent<Canvas>();
            var pcg = tp.gameObject.AddComponent<CanvasGroup>();
            var lcg = tl.gameObject.AddComponent<CanvasGroup>();
            pcg.blocksRaycasts = false;
            pcg.interactable = false;
            lcg.blocksRaycasts = false;
            lcg.interactable = false;
            tp.gameObject.SetActive(false);
            tl.gameObject.SetActive(false);
            handTagPool.Add(new HandTagView
            {
                PanelRt = tp.GetComponent<RectTransform>(),
                LabelRt = tl.GetComponent<RectTransform>(),
                PanelImg = tp,
                Label = tl,
                PanelCg = pcg,
                LabelCg = lcg,
            });
        }
    }

    // 火花池预建一批（目标 44=炸弹类满额）：首炸不再
    // 新建 44 个火花。根不存在（联机路径 Clear(fxLayer)
    // 已销毁）时同 BuildFx 口径清池重建根并藏起
    private void PrewarmFxSparksBatch(int goal=44)
    {
        if (fxSparkRoot == null)
        {
            fxSparkPool.Clear();
            fxSparkRoot = new GameObject("FxSparks",
                typeof(RectTransform), typeof(CanvasGroup));
            fxSparkRoot.transform.SetParent(fxLayer, false);
            Full(fxSparkRoot);
            fxSparkGroup = fxSparkRoot.GetComponent<CanvasGroup>();
        }
        fxSparkRoot.SetActive(false);
        Color[] sparkCols =
        {
            new Color(1f, 0.80f, 0.25f),
            new Color(1f, 0.55f, 0.12f),
            new Color(0.95f, 0.30f, 0.10f),
            new Color(1f, 0.92f, 0.60f),
        };
        int added = 0;
        for (int i = 0; i < fxSparkPool.Count && added < 22; i++)
        {
            if (fxSparkPool[i] != null) continue;
            var sp = Panel(fxSparkRoot.transform, W / 2f,
                SafeH * 0.38f, 6f, 6f, sparkCols[i % 4],
                true, false, 3f);
            sp.sprite = circleSprite;
            sp.gameObject.SetActive(false);
            fxSparkPool[i] = sp;
            added++;
        }
        while (fxSparkPool.Count < goal && added < 22)
        {
            int i = fxSparkPool.Count;
            var sp = Panel(fxSparkRoot.transform, W / 2f,
                SafeH * 0.38f, 6f, 6f, sparkCols[i % 4],
                true, false, 3f);
            sp.sprite = circleSprite;
            sp.gameObject.SetActive(false);
            fxSparkPool.Add(sp);
            added++;
        }
    }

    // 名字池+时钟数字字形：随机 AI 名首局出现在徽章
    // (14)/播报(12.5)/首出标记(11) 不再首现字形；时钟
    // 数字按当前按钮大小档+100% 档预热（改大小后新档
    // 数字仍可能首现，属设置变更非首局路径）
    private void PrewarmNameClockGlyphs()
    {
        string allNames = "你大壮"
            + string.Join("", NamePoolMale2)
            + string.Join("", NamePoolFemale)
            + string.Join("", NamePoolFemale2);
        PrewarmGlyphs(allNames, 14f);
        PrewarmGlyphs(allNames, 12.5f);
        PrewarmGlyphs(allNames + "首出★", 11f);
        float clockSize = 20f * setScale / 100f;
        PrewarmGlyphs("0123456789∞", clockSize);
        if (Mathf.Abs(clockSize - 20f) > 0.01f)
            PrewarmGlyphs("0123456789∞", 20f);
    }

    // 引擎假手牌预热：固定种子假发一局（不碰游戏 rng，
    // 结果丢弃），Deal/GroupHand/HintAdvice/Decide/
    // Classify 全路径首跑在启动期，首局发牌/理牌/提示/
    // AI 首决策不再付 JIT+候选生成首跑成本。非 WebGL
    // 后台线程一次跑完（纯逻辑不碰 Unity 对象，引擎
    // 缓存自带锁同 AI 后台决策口径）；WebGL 无后台
    // 线程，分三步在启动/首页空闲帧各跑一类调用
    private void EngineWarmStep(int step)
    {
#if UNITY_WEBGL
        try
        {
            if (step == 45)
            {
                engineWarmHands = GuandanEngine.Deal(2,
                    new System.Random(20261220));
                var hand = engineWarmHands[0];
                GuandanEngine.Classify(
                    hand.GetRange(0, 1), 2);
                GuandanEngine.GroupHand(hand, 2);
            }
            else if (engineWarmHands == null) return;
            else if (step == 46)
            {
                var prev = GuandanEngine.Classify(
                    engineWarmHands[1].GetRange(0, 1), 2);
                GuandanEngine.HintAdvice(engineWarmHands[0],
                    null, 2, EngineWarmContext(0));
                GuandanEngine.HintAdvice(engineWarmHands[0],
                    prev, 2, EngineWarmContext(0));
            }
            else
            {
                var prev = GuandanEngine.Classify(
                    engineWarmHands[1].GetRange(0, 1), 2);
                GuandanEngine.Decide(engineWarmHands[2],
                    null, 2, EngineWarmContext(2));
                GuandanEngine.Decide(engineWarmHands[3],
                    prev, 2, EngineWarmContext(3));
            }
        }
        catch (System.Exception) { /* 预热失败不影响游戏 */ }
#else
        if (engineWarmStarted) return;
        engineWarmStarted = true;
        Task.Run(() =>
        {
            try
            {
                var hands = GuandanEngine.Deal(2,
                    new System.Random(20261220));
                for (int seat = 0; seat < 4; seat++)
                    GuandanEngine.GroupHand(hands[seat], 2);
                var prev = GuandanEngine.Classify(
                    hands[1].GetRange(0, 1), 2);
                var groups = GuandanEngine.GroupHand(hands[0], 2);
                if (groups.Count > 0)
                    GuandanEngine.Classify(groups[0].Cards, 2);
                GuandanEngine.HintAdvice(hands[0], null, 2,
                    EngineWarmContext(0));
                GuandanEngine.HintAdvice(hands[0], prev, 2,
                    EngineWarmContext(0));
                GuandanEngine.Decide(hands[2], null, 2,
                    EngineWarmContext(2));
                GuandanEngine.Decide(hands[3], prev, 2,
                    EngineWarmContext(3));
                var strong = EngineWarmContext(0);
                strong.Strong = true; // 托管强档分支一并暖
                GuandanEngine.Decide(hands[0], prev, 2, strong);
            }
            catch (System.Exception) { /* 预热失败不影响游戏 */ }
        });
#endif
    }

    private static AiContext EngineWarmContext(int seat)
    {
        return new AiContext
        {
            Seat = seat,
            RemainingCounts = new List<int> { 27, 27, 27, 27 },
            Finished = new List<int>(),
            SeenCards = new List<Card>(),
            ThinkMs = 0,
        };
    }

    // 四页是否全建齐（缓存签名有效）：启动动画播完后
    // 靠它决定停末帧等还是进首页。异常停用时视为齐，
    // 不让预建问题卡住启动。
    private bool OverlayPrebuildAllDone()
    {
        if (overlayPrebuildOff) return true;
        foreach (string name in PrebuildPages)
            foreach (string style in PrebuildStyles)
                if (FindOverlayCache(name,
                        PrebuildSig(name, style)) == null)
                    return false;
        return true;
    }

    // 主/另一风格缓存表任一命中签名即算有（双风格预建
    // 完成判定与 Step 去重共用）
    private OverlayCache FindOverlayCache(string name, string sig)
    {
        OverlayCache cache;
        if (overlayCaches.TryGetValue(name, out cache)
            && cache != null && cache.Sig == sig
            && cache.Container != null)
            return cache;
        if (overlayAltCaches.TryGetValue(name, out cache)
            && cache != null && cache.Sig == sig
            && cache.Container != null)
            return cache;
        return null;
    }

    // 启动动画期间推进四页预建：每帧按脚本耗时预算推
    // 若干块（至少一块、至多四块），图集重建的重排帧
    // 落在启动期；启动期不可点按，无点按让路。异常只
    // 停预建，不连带启动动画。
    // 启动全建是否全齐：四页浮层+牌桌/发牌池+局域入口页
    private bool LaunchPrebuildAllDone()
    {
        return OverlayPrebuildAllDone()
            && warmRenderDone
            && prewarmStep > PrewarmLastStep
            && LanEntryPrebuildDone()
            && OnlineEntryPrebuildDone()
            && LanSettingsPrebuildDone()
            && OnlineSettingsPrebuildDone()
            && LaunchWarmPrebuildDone();
    }

    // 预渲染推进一帧：关上一页、开下一页（alpha 0）。
    // 八页约 9 帧，启动动画内摊完；超时转首页时
    // OverlayPrebuildTick 继续推进（点按让路同预建）。
    private void WarmRenderTick()
    {
        if (warmRenderDone) return;
        if (!OverlayPrebuildAllDone()) return;
        if (warmRenderCurrent != null)
        {
            SetOverlayCacheVisible(warmRenderCurrent, false);
            warmRenderCurrent = null;
        }
        if (warmRenderQueue.Count == 0)
        {
            if (warmRenderStarted)
            {
                warmRenderDone = true;
                return;
            }
            warmRenderStarted = true;
            foreach (var kv in overlayCaches)
                if (kv.Value != null
                    && kv.Value.Container != null)
                    warmRenderQueue.Add(kv.Value);
            foreach (var kv in overlayAltCaches)
                if (kv.Value != null
                    && kv.Value.Container != null
                    && !warmRenderQueue.Contains(kv.Value))
                    warmRenderQueue.Add(kv.Value);
            if (warmRenderQueue.Count == 0)
            {
                warmRenderDone = true;
                return;
            }
        }
        var cache = warmRenderQueue[0];
        warmRenderQueue.RemoveAt(0);
        warmRenderCurrent = cache;
        SetOverlayCacheVisible(cache, true);
        // alpha 0 不可见、射线关：只让画布合批渲染一帧
        if (cache.Group != null) cache.Group.alpha = 0f;
        SetChunkGroupsAlpha(cache.ChunkGroups, 0f);
        SetOverlayCacheRaycast(cache, false);
        if (cache.Dim != null)
            cache.Dim.color = new Color(0f, 0f, 0f, 0f);
        // 下一帧 Tick 先关当前页，队列空才标完成
    }

    private void LaunchPrebuildTick()
    {
        if (LaunchPrebuildAllDone()) return;
        try
        {
            // 牌桌/发牌池每帧一步（约 65 步藏进启动动画），
            // 局域入口页每帧一块，四页浮层按脚本预算推进；
            // 三者同帧各推一小步，启动动画不被整页构建冻住
            if (prewarmStep <= PrewarmLastStep) PrewarmStepOnce();
            StepLaunchWarm();
            // Optional pages can continue while waiting for a click or during home idle.
            if (!CoreReady()) return;
            StepLanEntryPrebuild();
            StepOnlineEntryPrebuild();
            StepLanSettingsPrebuild();
            StepOnlineSettingsPrebuild();
            if (overlayPrebuildOff) return;
            if (OverlayPrebuildAllDone())
            {
                WarmRenderTick();
                return;
            }
            long t0 = NowTick();
            for (int n = 0; n < 8; n++)
            {
                bool stepped = false;
                // 当前风格先建（先能秒出），另一风格随后
                string other = btnStyle == "esport"
                    ? "guofeng" : "esport";
                foreach (string st in
                    new[] { btnStyle, other })
                {
                    foreach (string name in PrebuildPages)
                        if (StepOverlayPrebuild(name, st))
                        { stepped = true; break; }
                    if (stepped) break;
                }
                if (!stepped) return;
                if (TickMs(t0, NowTick()) > 5f) return;
            }
        }
        catch (System.Exception ex)
        {
            overlayPrebuildOff = true;
            warmRenderDone = true;
            lanEntryPrebuildOff = true;
            onlineEntryPrebuildOff = true;
            lanSetPrebuildOff = true;
            onlineSetPrebuildOff = true;
            launchWarmOff = true;
            DiscardLanEntryCache("异常");
            DiscardOnlineEntryCache("异常");
            DiscardLanSettingsCache("异常");
            DiscardOnlineSettingsCache("异常");
            DiscardAllPrebuilds("异常");
            RunLog(LOG_OVERLAY_BUILD, "启动预建异常停用 "
                + ex.GetType().Name);
        }
    }

    // 首页空闲续建（启动上限内没建齐的页）：点按优先——
    // 有手指按下（含拖漂浮牌）整步让路，上一帧已长也让路，
    // 让路累计超 3 秒才放宽帧长门槛防饿死（60Hz 设备）。
    private void OverlayPrebuildTick(float dt)
    {
        if (overlayPrebuildOff) return;
        overlayPrebuildTimer -= dt;
        if (overlayPrebuildTimer > 0f) return;
        if (Input.touchCount > 0 || Input.GetMouseButton(0)
            || HomePointerEdge())
        {
            overlayPrebuildTimer = 0.05f; // 点按优先，稍后再试
            return;
        }
        if (dt > 0.0125f && overlayPrebuildWait < 3f)
        {
            overlayPrebuildWait += dt;
            overlayPrebuildTimer = dt > 0.02f ? 0.25f : 0.03f;
            return;
        }
        overlayPrebuildWait = 0f;
        overlayPrebuildTimer = 0.025f; // 步间隔，约每 3 帧一块
        try
        {
            string other = btnStyle == "esport"
                ? "guofeng" : "esport";
            foreach (string st in new[] { btnStyle, other })
                foreach (string name in PrebuildPages)
                    if (StepOverlayPrebuild(name, st)) return;
            // 启动超时未预渲染完：首页空闲续推（无浮层时）
            if (overlay == "") WarmRenderTick();
        }
        catch (System.Exception ex)
        {
            overlayPrebuildOff = true;
            DiscardAllPrebuilds("异常");
            RunLog(LOG_OVERLAY_BUILD, "首页预建异常停用 "
                + ex.GetType().Name);
        }
    }

    private OverlayPrebuild PrebuildOf(string name, string style)
    {
        OverlayPrebuild pre;
        return overlayPrebuilds.TryGetValue(
            name + "|" + style, out pre) ? pre : null;
    }

    private void SetPrebuild(string name, string style,
        OverlayPrebuild pre)
    {
        if (pre == null)
            overlayPrebuilds.Remove(name + "|" + style);
        else
            overlayPrebuilds[name + "|" + style] = pre;
    }

    private void DiscardPrebuild(string name, string style,
        string why)
    {
        var pre = PrebuildOf(name, style);
        DiscardOverlayPrebuild(ref pre, why);
        SetPrebuild(name, style, null);
    }

    private void DiscardAllPrebuilds(string why)
    {
        foreach (string name in PrebuildPages)
            foreach (string style in PrebuildStyles)
                DiscardPrebuild(name, style, why);
    }

    private string PrebuildSig(string name, string style)
    {
        return name == "settings" || name == "rules"
            ? OverlayCacheSigFor(name, style)
            : ExtrasPageSigFor(name, style);
    }

    private void DiscardOverlayPrebuild(
        ref OverlayPrebuild pre, string why)
    {
        if (pre == null) return;
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, pre.Name + " 预建丢弃("
                + why + ") 已建块=" + pre.ChunkIdx);
        if (pre.Container != null) Destroy(pre.Container);
        pre = null;
    }

    // 推进一步；返回 true 表示本步占了帧（另一页下步再说）。
    // 缓存已有效或签名已变时不建/丢弃，返回 false 让另一页走。
    private bool StepOverlayPrebuild(string name, string style)
    {
        if (FindOverlayCache(name,
                PrebuildSig(name, style)) != null)
        {
            DiscardPrebuild(name, style, "已有缓存");
            return false;
        }
        var pre = PrebuildOf(name, style);
        if (pre != null && pre.Sig != PrebuildSig(name, style))
        {
            DiscardPrebuild(name, style, "签名变");
            pre = null;
        }
        if (pre == null)
        {
            pre = BeginOverlayPrebuild(name, style);
            SetPrebuild(name, style, pre);
            return true; // 建骨架占一步，下步再推内容
        }
        // 全局字段换入推进一块再换出：构建步骤读 overlayRoot/
        // pendingChunkGroups（设置/规则）或 extrasChunkGroups/
        // extrasPageContentRt（日志/许可），寄存期间不占全局，
        // 打开别的浮层/进对局天然暂停不被误毁
        GameObject keepRoot = overlayRoot;
        CanvasGroup keepGroup = overlayGroup;
        Image keepDim = overlayDim;
        var keepChunks = pendingChunkGroups;
        var keepExtrasChunks = extrasChunkGroups;
        RectTransform keepScroll = settingsContentRt;
        RectTransform keepExtrasScroll = extrasPageContentRt;
        bool keepPanelBuilt = settingsPanelBuilt;
        Text keepLogLabel = settingsLogLabel;
        overlayRoot = pre.Root;
        overlayGroup = pre.Group;
        overlayDim = pre.Dim;
        pendingChunkGroups = pre.ChunkGroups;
        extrasChunkGroups = pre.ChunkGroups;
        settingsContentRt = pre.ScrollRt;
        extrasPageContentRt = pre.ScrollRt;
        settingsPanelBuilt = pre.PanelBuilt;
        settingsLogLabel = pre.LogLabel;
        // 构建步骤读全局 btnStyle：推进一块期间换入目标
        // 风格再换出（双风格预建），闭包同步委托在页面
        // 真成为当前风格时才跑、读的仍是当时 btnStyle
        string keepStyle = btnStyle;
        btnStyle = pre.Style;
        long chunkT = FrameLogEnabled ? NowTick() : 0;
        bool more;
        try { more = pre.Steps.MoveNext(); }
        finally { btnStyle = keepStyle; }
        float chunkMs = FrameLogEnabled
            ? TickMs(chunkT, NowTick()) : 0f;
        pre.ScrollRt = name == "settings" || name == "rules"
            ? settingsContentRt : extrasPageContentRt;
        pre.PanelBuilt = settingsPanelBuilt;
        pre.LogLabel = settingsLogLabel;
        overlayRoot = keepRoot;
        overlayGroup = keepGroup;
        overlayDim = keepDim;
        pendingChunkGroups = keepChunks;
        extrasChunkGroups = keepExtrasChunks;
        settingsContentRt = keepScroll;
        extrasPageContentRt = keepExtrasScroll;
        settingsPanelBuilt = keepPanelBuilt;
        settingsLogLabel = keepLogLabel;
        pre.ChunkIdx++;
        pre.TotalMs += chunkMs;
        if (chunkMs > pre.MaxFrameMs) pre.MaxFrameMs = chunkMs;
        LogOverlayChunk(name, pre.ChunkIdx, chunkMs,
            pre.TotalMs, !more, launchDone ? "首页预建" : "启动预建");
        HidePrebuildChunks(pre); // 新块 alpha 0+关射线
        if (more) return true;
        FinishOverlayPrebuild(name, pre);
        return true;
    }

    private OverlayPrebuild BeginOverlayPrebuild(string name,
        string style)
    {
        var pre = new OverlayPrebuild
        {
            Name = name,
            Style = style,
            Sig = PrebuildSig(name, style),
            ChunkGroups = new List<CanvasGroup>(),
            PanelBuilt = true, // 骨架即真玻璃框，内容不重建框
        };
        pre.Container = new GameObject("OverlayCache_" + name,
            typeof(RectTransform), typeof(Canvas),
            typeof(GuandanGuardRaycaster));
        pre.Container.transform.SetParent(overlayCacheLayer, false);
        Full(pre.Container);
        // 画布启用让图集重建在启动/空闲帧摊掉；射线器关+
        // 遮罩不吃点按+内容 alpha 0，画面与点按不受影响
        pre.Container.GetComponent<GraphicRaycaster>().enabled =
            false;
        bool mainPage = name == "settings" || name == "rules";
        pre.Dim = MakePopupDim(pre.Container.transform,
            mainPage ? (Action)CloseOverlay
                : CloseExtrasPage);
        pre.Dim.raycastTarget = false;
        pre.Dim.color = new Color(0f, 0f, 0f, 0f);
        pre.Root = new GameObject(
            mainPage ? "OverlayRoot" : "ExtrasPage",
            typeof(RectTransform), typeof(CanvasGroup));
        pre.Root.transform.SetParent(pre.Container.transform,
            false);
        Full(pre.Root);
        pre.Group = pre.Root.GetComponent<CanvasGroup>();
        pre.Group.alpha = 0f;
        // 骨架尺寸与各页点开构建逐项一致（真玻璃框）
        float pw, ph;
        switch (name)
        {
            case "settings":
                pw = Mathf.Min(800f, W - 48f);
                ph = Mathf.Min(470f, SafeH - 24f);
                break;
            case "changelog":
                pw = Mathf.Min(680f, W - 56f);
                ph = Mathf.Min(458f, SafeH - 32f);
                break;
            default: // rules / licenses
                pw = Mathf.Min(720f, W - 48f);
                ph = SafeH - 36f;
                break;
        }
        var skel = OverlayChunk(pre.Root.transform,
            pre.ChunkGroups, false, 0f);
        string keepStyle = btnStyle;
        btnStyle = style; // 骨架玻璃框按目标风格建
        try
        {
            ExtrasShadow(skel, W / 2f, SafeH / 2f, pw, ph,
                14f, 8f, 0.30f);
            GlassPanel(skel, W / 2f, SafeH / 2f, pw, ph);
        }
        finally { btnStyle = keepStyle; }
        pre.SkeletonChunks = pre.ChunkGroups.Count;
        HidePrebuildChunks(pre);
        switch (name)
        {
            case "settings":
                pre.Steps = BuildSettingsSteps(); break;
            case "rules":
                pre.Steps = BuildRulesSteps(); break;
            case "licenses":
                pre.Steps = BuildLicensesSteps(
                    pre.Root.transform, true); break;
            default:
                pre.Steps = BuildChangelogSteps(
                    pre.Root.transform, true); break;
        }
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, name
                + (launchDone ? " 首页预建开始" : " 启动预建开始"));
        return pre;
    }

    private static void HidePrebuildChunks(OverlayPrebuild pre)
    {
        foreach (var g in pre.ChunkGroups)
        {
            if (g == null) continue;
            if (g.alpha != 0f) g.alpha = 0f;
            g.blocksRaycasts = false;
            var ray = g.GetComponent<GraphicRaycaster>();
            if (ray != null && ray.enabled) ray.enabled = false;
        }
    }

    private void FinishOverlayPrebuild(string name,
        OverlayPrebuild pre)
    {
        // 恢复射线后登记缓存并藏起：下次点开走缓存命中，
        // 整页淡入无骨架等待（SetOverlayCacheVisible 藏时
        // 再关射线/alpha，开时逐项恢复，与正常缓存一致）
        RestoreOffscreenChunks(pre.ChunkGroups,
            pre.SkeletonChunks);
        pre.Dim.raycastTarget = true;
        var cache = new OverlayCache
        {
            Sig = pre.Sig,
            Container = pre.Container,
            ContainerCanvas =
                pre.Container.GetComponent<Canvas>(),
            ContainerRaycaster =
                pre.Container.GetComponent<GraphicRaycaster>(),
            Root = pre.Root,
            Group = pre.Group,
            Dim = pre.Dim,
            ScrollRt = pre.ScrollRt,
            LogLabel = pre.LogLabel,
            ChunkGroups = pre.ChunkGroups,
            SyncActions = name == "settings"
                ? settingsSyncActions : null,
        };
        // 目标风格=当前进主表，否则进另一风格表（切过去
        // 直接命中，不在首页空闲重建）
        var dict = pre.Style == btnStyle
            ? overlayCaches : overlayAltCaches;
        OverlayCache stale;
        if (dict.TryGetValue(name, out stale)
            && stale.Container != null
            && stale.Container != pre.Container)
            Destroy(stale.Container); // 旧签名缓存不留隐藏残骸
        dict[name] = cache;
        SetOverlayCacheVisible(cache, false);
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, name
                + (launchDone ? " 首页预建完成 块="
                    : " 启动预建完成 块=")
                + pre.ChunkIdx + " 累计脚本="
                + F1(pre.TotalMs) + "ms 最长块="
                + F1(pre.MaxFrameMs) + "ms");
        SetPrebuild(name, pre.Style, null);
    }

    // 点开同名页接管预建半成品：转现有离屏续建，骨架
    // 立即可见、动画暂停，建完整页淡入；签名已变则丢弃
    // 走正常构建。返回 true 表示已接管（调用方跳过构建）。
    private bool AdoptMainPrebuild(string name)
    {
        var pre = PrebuildOf(name, btnStyle);
        if (pre == null) return false;
        if (pre.Sig != OverlayCacheSig(name)
            || pre.Container == null)
        {
            DiscardPrebuild(name, btnStyle, "签名变");
            return false;
        }
        // 已有旧缓存（签名已变，如设置页更新状态变化）时
        // 不接管半成品：BuildOverlay 旧面板留顶秒出、新
        // 内容后台分帧换上，比骨架等待观感好；预建半成品
        // 留着，关页后首页续建完成再登记缓存
        OverlayCache stale;
        if (overlayCaches.TryGetValue(name, out stale)
            && stale.Container != null
            && stale.Container != pre.Container)
            return false;
        SetPrebuild(name, btnStyle, null);
        HideOverlayCaches();
        pre.Container.transform.SetAsLastSibling();
        pre.Container.GetComponent<GraphicRaycaster>().enabled =
            true;
        pre.Dim.raycastTarget = true;
        overlayRoot = pre.Root;
        overlayGroup = pre.Group;
        overlayDim = pre.Dim;
        settingsContentRt = pre.ScrollRt;
        settingsPanelBuilt = pre.PanelBuilt;
        settingsLogLabel = pre.LogLabel;
        pendingChunkGroups = pre.ChunkGroups;
        activeOverlayChunkGroups = pre.ChunkGroups;
        pendingOverlayName = name;
        pendingOverlaySig = pre.Sig;
        pendingOverlayContainer = pre.Container;
        pendingOverlaySteps = pre.Steps;
        pendingChunkIdx = pre.ChunkIdx;
        pendingChunkTotalMs = pre.TotalMs;
        pendingOverlayOffscreen = true;
        pendingSkeletonChunks = pre.SkeletonChunks;
        if (pre.ChunkGroups.Count > 0
            && pre.ChunkGroups[0] != null)
            pre.ChunkGroups[0].blocksRaycasts = true;
        ApplyOverlayAnim();
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, name + " 预建接管 已建块="
                + pre.ChunkIdx);
        return true;
    }

    private bool AdoptExtrasPrebuild(string kind)
    {
        var pre = PrebuildOf(kind, btnStyle);
        if (pre == null) return false;
        if (pre.Sig != ExtrasPageSig(kind)
            || pre.Container == null)
        {
            DiscardPrebuild(kind, btnStyle, "签名变");
            return false;
        }
        SetPrebuild(kind, btnStyle, null);
        OverlayCache stale;
        if (overlayCaches.TryGetValue(kind, out stale)
            && stale.Container != null
            && stale.Container != pre.Container)
        {
            Destroy(stale.Container);
            overlayCaches.Remove(kind);
        }
        HideOverlayCaches();
        pre.Container.transform.SetAsLastSibling();
        pre.Container.GetComponent<GraphicRaycaster>().enabled =
            true;
        pre.Dim.raycastTarget = true;
        extrasPageContainer = pre.Container;
        extrasPageRoot = pre.Root;
        extrasPageGroup = pre.Group;
        extrasPageDim = pre.Dim;
        extrasPageKind = kind;
        extrasPageContentRt = pre.ScrollRt;
        if (extrasPageContentRt != null)
            extrasPageContentRt.anchoredPosition = Vector2.zero;
        extrasChunkGroups = pre.ChunkGroups;
        activeExtrasChunkGroups = pre.ChunkGroups;
        extrasPendingKind = kind;
        extrasPageSteps = pre.Steps;
        extrasChunkIdx = pre.ChunkIdx;
        extrasChunkTotalMs = pre.TotalMs;
        extrasPendingOffscreen = true;
        extrasSkeletonChunks = pre.SkeletonChunks;
        if (pre.ChunkGroups.Count > 0
            && pre.ChunkGroups[0] != null)
            pre.ChunkGroups[0].blocksRaycasts = true;
        ApplyExtrasPageAnim();
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, kind + " 预建接管 已建块="
                + pre.ChunkIdx);
        return true;
    }

    private void OpenOverlay(string name)
    {
        if (phase == "dealing") return; // 发牌期不打开浮层
        prewarmTimer = Mathf.Max(prewarmTimer, 1f); // 预载让路
        SetPeek(false); // 浮层下手牌/操作组不能残留透明隐藏
        settingsScrollY = 0f;
        settingsContentRt = null;
        // 日志/许可关闭中被程序打开本页：先把 extras 页
        // 收尾藏净，不让它停在半透明残影（其 Update 只
        // 在 overlay 为日志/许可时推进，改名后永不收尾）
        if (extrasOverlayClosing)
        {
            extrasOverlayClosing = false;
            extrasPageKind = "";
            extrasPageRoot = null;
            extrasPageGroup = null;
            extrasPageDim = null;
            extrasPageContentRt = null;
            extrasPageContainer = null;
            HideOverlayCaches();
        }
        // 关一半再开同页：t 连续反向，不重置到 0.06
        // 让 alpha 瞬间归零再淡入（残影跳变）
        bool reopenSame = overlay == name && overlayClosing;
        overlay = name;
        if (!reopenSame)
            overlayT = OverlayOpenFrom; // 首帧微可见，连续淡入
        else
            // 同帧关闭又重开：关闭已同帧藏文字（alpha 0）
            // 而 t/appliedAlpha 仍为 1，Apply 会早退永不
            // 写回、文字永久不可见。清 applied 标记强制
            // 下一次 Apply 全量写回 alpha+射线。
            overlayAppliedAlpha = -1f;
        overlayClosing = false;
        LogOverlayAnimEdge(name, "打开开始", overlayT,
            activeOverlayChunkGroups != null
                ? activeOverlayChunkGroups.Count : 0);
        long openT = FrameLogEnabled ? NowTick() : 0;
        OverlayCache preCache;
        bool cacheHit = (name == "settings" || name == "rules")
            && overlayCaches.TryGetValue(name, out preCache)
            && preCache.Sig == OverlayCacheSig(name)
            && preCache.Container != null;
        deferOverlayBuild = true; // 首次构建分帧，缓存命中不受影响
        // 预建半成品接管续建（骨架立即可见）；已预建完成
        // 则上面 cacheHit 为真、BuildOverlay 走缓存命中秒出
        if (!((name == "settings" || name == "rules")
            && AdoptMainPrebuild(name)))
            BuildOverlay();
        deferOverlayBuild = false;
        // 重开同页同帧写回文字 alpha（BuildOverlay 待建
        // 同名早退路径不调 Apply，不补这笔要等下一帧）
        if (reopenSame) ApplyOverlayAnim();
        if (FrameLogEnabled)
        {
            GameObject container = pendingOverlayContainer;
            OverlayCache cache;
            if (container == null
                && overlayCaches.TryGetValue(name, out cache))
                container = cache.Container;
            string buildState = pendingOverlayContainer != null
                ? (replacedOverlayCache != null
                    ? "骨架分帧(旧面板留顶)"
                    : pendingOverlayOffscreen
                        ? "离屏建完再显示" : "骨架分帧")
                : cacheHit ? "缓存命中" : "同步建成";
            LogOverlayVisual(name, buildState, overlayRoot,
                overlayGroup, overlayDim, container,
                GlassDimAlpha, GlassCoreAlpha,
                TickMs(openT, NowTick()));
            ArmOverlayVisible(name, overlayRoot, overlayGroup,
                overlayDim);
        }
        // 首页开浮层不刷新对局操作组/时钟：两者在已隐藏的
        // tableLayer 里，签名含浮层状态必变、原地更新纯浪费
        // 点按帧；进对局 RefreshTable 会全量刷新（同
        // FinishCloseOverlay 的 state 守卫）
        if (state == "table")
        {
            RefreshAction();
            RefreshClock();
        }
    }

    private void CloseOverlay()
    {
        if (demoRoot != null) { CloseDemo(); return; }
        if (overlay == "lan") { LanCloseLobby(); return; }
        if (overlay == "lanReturn") { LanCancelReturnToRoom(); return; }
        if (overlay == "settings" || overlay == "rules")
        {
            // 关闭中再点关闭/遮罩不许瞬间 Finish：原落入
            // FinishCloseOverlay 从 alpha 中途一帧消失，
            // 与日志/许可的 closing 守卫对齐（残影跳变）
            if (!overlayClosing)
            {
                overlayClosing = true; // t 连续递减，不跳变
                overlayCloseScale = overlayRoot != null
                    ? overlayRoot.transform.localScale.x : 1f;
                // 四页关闭先藏文字只淡面板（v17）：同帧
                // 写文字块 alpha 0，不等下一帧 Update
                ApplyOverlayAnim();
                LogOverlayAnimEdge(overlay, "关闭开始",
                    overlayT,
                    activeOverlayChunkGroups != null
                        ? activeOverlayChunkGroups.Count : 0);
            }
            return;
        }
        FinishCloseOverlay();
    }

    // 缓存浮层显隐走 Canvas.enabled 而非 SetActive：SetActive
    // 会让数百图形逐个 OnDisable/OnEnable 重新注册、整层重排批
    // （日志：重复打开按钮处理只 3-8ms，尖峰却 40-63ms 全在
    // 渲染/Canvas 余量）。关 Canvas 组件图形仍登记在册、批次
    // 保留，只是不绘制；射线器同步关，隐藏时不吃点击不挡下层。
    private static void EnsureChunkComponents(OverlayCache cache)
    {
        if (cache.ChunkGroups == null) return;
        if (cache.ChunkCanvases != null
            && cache.ChunkCanvases.Count
                == cache.ChunkGroups.Count)
            return;
        cache.ChunkCanvases = new List<Canvas>();
        cache.ChunkRaycasters = new List<GraphicRaycaster>();
        foreach (var g in cache.ChunkGroups)
        {
            cache.ChunkCanvases.Add(g != null
                ? g.GetComponent<Canvas>() : null);
            cache.ChunkRaycasters.Add(g != null
                ? g.GetComponent<GraphicRaycaster>() : null);
        }
    }

    private static void SetOverlayCacheVisible(OverlayCache cache,
        bool visible)
    {
        if (cache == null || cache.Container == null) return;
        // 状态已知且一致直接早退：HideOverlayCaches 全表
        // 调用、切主题连点时不再逐块重复写
        if (cache.VisibleKnown && cache.Visible == visible)
        {
            // 预渲染页 alpha0/射线关启用中被点开：状态同为
            // 可见早退会漏恢复射线，显示路径补一次（显
            // 路径低频，藏路径全表调用仍零成本早退）
            if (visible) SetOverlayCacheRaycast(cache, true);
            return;
        }
        cache.Visible = visible;
        cache.VisibleKnown = true;
        if (cache.ContainerCanvas != null
            && cache.ContainerCanvas.enabled != visible)
            cache.ContainerCanvas.enabled = visible;
        if (cache.ContainerRaycaster != null
            && cache.ContainerRaycaster.enabled != visible)
            cache.ContainerRaycaster.enabled = visible;
        if (cache.ContainerCanvas == null)
            cache.Container.SetActive(visible); // 旧缓存兜底
        // 分块子画布逐块同步：父画布关掉不保证子画布不画/
        // 不吃点击，显隐必须落到每块（开/关时各走一遍）。
        // 隐藏必须真关 chunk Canvas：原只 alpha=0，嵌套
        // 子画布独立渲染不剔除，四页约130个隐藏画布数百
        // 图形每帧 alpha0 全量提交，把120fps预算吃满、
        // 稍有负载就掉档持续21-24ms（19:21日志持续段
        // 根因）。入口页 SetCacheCanvases 同口径已验证。
        // 显示时 alpha 由紧随的 Apply*Anim/交叉过渡逐帧
        // 写回（图形标脏，Mask剔除残留随之重算）
        EnsureChunkComponents(cache);
        if (cache.ChunkGroups != null)
            for (int i = 0; i < cache.ChunkGroups.Count; i++)
            {
                var group = cache.ChunkGroups[i];
                if (group == null) continue;
                var cv = cache.ChunkCanvases[i];
                if (cv != null && cv.enabled != visible)
                    cv.enabled = visible;
                var ray = cache.ChunkRaycasters[i];
                if (ray != null && ray.enabled != visible)
                    ray.enabled = visible;
                if (group.blocksRaycasts != visible)
                    group.blocksRaycasts = visible;
                if (!visible && group.alpha != 0f)
                    group.alpha = 0f;
            }
        if (!visible)
        {
            // 隐藏终态全复位：根 alpha/遮罩/缩放不留尾值
            // （原停在 alpha≈0.002、scale≈0.97，靠画布关
            // 不渲染；任何绕过画布开关的路径都会把尾值
            // 残影露出来）。重开时 Apply*Anim/交叉过渡在
            // 同调用栈写回全套，无中间帧。
            if (cache.Group != null && cache.Group.alpha != 0f)
                cache.Group.alpha = 0f;
            if (cache.Dim != null && cache.Dim.color.a != 0f)
                cache.Dim.color = new Color(0f, 0f, 0f, 0f);
            if (cache.Root != null
                && cache.Root.transform.localScale != Vector3.one)
                cache.Root.transform.localScale = Vector3.one;
        }
    }

    private void HideOverlayCaches(
        OverlayCache exceptA = null, OverlayCache exceptB = null)
    {
        foreach (var kv in overlayCaches)
            if (kv.Value != exceptA && kv.Value != exceptB)
                SetOverlayCacheVisible(kv.Value, false);
        // 另一风格缓存同样真藏（原漏掉，切过主题后整页
        // alpha0 子画布常驻提交，持续掉帧翻倍）
        foreach (var kv in overlayAltCaches)
            if (kv.Value != exceptA && kv.Value != exceptB)
                SetOverlayCacheVisible(kv.Value, false);
        // 重建期间留顶的旧面板不在缓存表里，同样要藏
        // （BuildOverlay 内部重建路径会在藏后重新显它）
        if (replacedOverlayCache != exceptA
            && replacedOverlayCache != exceptB)
            SetOverlayCacheVisible(replacedOverlayCache, false);
    }

    private void FinishCloseOverlay()
    {
        LogOverlayAnimEdge(overlay, "关闭结束", overlayT,
            activeOverlayChunkGroups != null
                ? activeOverlayChunkGroups.Count : 0);
        // 内容还没补齐就关闭：取消待建并销毁骨架容器，
        // 不留半成品缓存（下次打开重新分帧构建）
        if (pendingOverlayContainer != null)
        {
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, pendingOverlayName
                    + " 构建取消(关闭) 已建块=" + pendingChunkIdx
                    + " 累计=" + F1(pendingChunkTotalMs) + "ms");
            Destroy(pendingOverlayContainer);
            pendingOverlayContainer = null;
            pendingOverlayName = "";
            pendingOverlaySteps = null;
            pendingChunkGroups = null;
        }
        pendingOverlayOffscreen = false;
        DestroyReplacedOverlay();
        activeOverlayChunkGroups = null;
        overlay = "";
        overlayClosing = false;
        overlayT = 1f;
        overlayRoot = null;
        overlayGroup = null;
        overlayDim = null;
        HideOverlayCaches(); // 缓存保留，下次打开只显隐
        HideRoomPage();
        HideSettlementSkeleton();
        HideReturnConfirm();
        Clear(overlayLayer);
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
        // 回首页/开局时待建浮层与留顶旧面板必须一并取消：
        // 原先只藏缓存，待建容器（带全屏遮罩）留在缓存层
        // 挡住首页按钮，再点同名浮层又因签名相同在
        // BuildOverlay 提前返回、面板永不出现，overlay
        // 非空还让漂浮牌整组停住（回首页卡住点不开根源）
        if (pendingOverlayContainer != null)
        {
            Destroy(pendingOverlayContainer);
            pendingOverlayContainer = null;
            pendingOverlayName = "";
            pendingOverlaySteps = null;
            pendingChunkGroups = null;
        }
        pendingOverlayOffscreen = false;
        DestroyReplacedOverlay();
        activeOverlayChunkGroups = null;
        ResetExtrasPageState();
        HideRoomPage();
        HideSettlementSkeleton();
        HideReturnConfirm();
        HideEmotePanel();
        HideSpectatorPanel();
        HideLanEntryCache();
        HideLanSettingsCache();
        blockedPointers.Clear();
        pressFinger = -999;
        pressKind = "";
        HideOverlayCaches();
    }

    // 设置/规则缓存签名：只留结构输入（安全区/风格）。
    // 设置值（开关/音量/大小/背景）不再进签名：改任一
    // 设置不再整页销毁重建，控件点击与缓存命中都走
    // settingsSyncActions 原地同步（见 BuildSettingsSteps）。
    // 检查更新行副标题/按钮文案走 syncs 原地同步（见
    // BuildUpdateSettingsRow 返回的同步委托），状态不再
    // 进签名：启动后检查完成不再让设置页签名变化、首页
    // 空闲整页重预建（19:43 日志 t=6.1 settings 首页
    // 预建 39 块根因）。日志条数同样原地刷新
    private string OverlayCacheSig(string name)
    {
        return OverlayCacheSigFor(name, btnStyle);
    }

    private string OverlayCacheSigFor(string name, string style)
    {
        return name + "|" + SafeH + "|" + safeM + "|" + style;
    }

    // 设置页缓存命中/恢复时逐控件原地同步当前设置值
    private void SyncSettingsControls(
        OverlayCache cache = null)
    {
        // 同步委托随页存缓存：双风格两页并存时全局登记
        // 只剩最后一页，切回旧页跑错页委托控件状态陈旧
        var actions = cache != null && cache.SyncActions != null
            ? cache.SyncActions : settingsSyncActions;
        if (actions == null) return;
        foreach (var sync in actions)
            if (sync != null) sync();
    }

    private float OverlayAlphaNow()
    {
        return OverlayFade(overlayT);
    }

    // 内容分块子画布：每小块独立 Canvas，新增图形只重排本块，
    // 不再连带已建内容整层重排批（首次构建越往后越冻的根源：
    // 规则末块 39+44ms、日志末块 64+83ms，脚本段却为 0）。
    // 块与父层同矩形（Full），子件坐标/层序与原来逐项一致；
    // raycast 块带守卫射线器保按钮/滑杆/第二指拦截，纯文字块
    // 不带，拖动滚动照常落到视口。alpha 由登记表逐块同步。
    private Transform OverlayChunk(Transform parent,
        List<CanvasGroup> registry, bool raycast, float alpha)
    {
        var go = new GameObject("OverlayChunk",
            typeof(RectTransform), typeof(Canvas),
            typeof(CanvasGroup));
        go.transform.SetParent(parent, false);
        Full(go);
        if (raycast)
            go.AddComponent<GuandanGuardRaycaster>();
        var group = go.GetComponent<CanvasGroup>();
        group.alpha = alpha;
        if (registry != null) registry.Add(group);
        return go.transform;
    }

    // 分块 alpha 同步：与根 alpha 同帧同值全写，不许
    // 交错/跳写制造 chunk 间 alpha 不同步（2026-12-21
    // 运行日志：关闭尖峰脚本段≤0.7ms、重排 0-0.6ms，
    // 渲染余占 84-96%，瓶颈是透明玻璃全屏混合+缩放
    // 重绘掉 vsync，不是逐块重建；交错半写省不出
    // 帧时、反而让半页 alpha 落后一帧成尾巴）。同值
    // 不写免标脏是唯一保留的守卫。
    private static void SetChunkGroupsAlpha(
        List<CanvasGroup> groups, float alpha)
    {
        if (groups == null) return;
        for (int i = 0; i < groups.Count; i++)
            if (groups[i] != null && groups[i].alpha != alpha)
                groups[i].alpha = alpha; // 同值不写，免标脏重排
    }

    // 四页关闭先藏文字只淡面板（Hayden 拍板 v16 更新
    // 日志、v17 推广规则/设置/许可）：四页第 0 块逐页
    // 核对均为玻璃面板骨架（预建/分帧骨架或同步建框
    // 首块，设置/规则首块另含透明挡板），照常淡出；
    // 其余文字/标题/按钮块 alpha 直接 0。只写 alpha
    // 不关画布，不触发重排/图集；关一半再开 closing
    // 置 false 后 SetChunkGroupsAlpha 写回全 alpha
    // 文字自动恢复；隐藏终态全块 alpha 归零复位。
    private static void SetClosingChunkAlpha(
        List<CanvasGroup> groups, float alpha)
    {
        if (groups == null) return;
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            if (g == null) continue;
            float target = i == 0 ? alpha : 0f;
            if (g.alpha != target) g.alpha = target;
            // 关闭动画中文字/按钮块已不可见，不许再吃
            // 点击（盲点触发设置项/关闭钮）；第 0 块
            // 面板骨架含透明挡板，保留射线挡住遮罩误关，
            // 遮罩区点击照常走 dim。重开时 Apply 的
            // 非关闭分支 SetChunkGroupsRaycast 恢复。
            if (i > 0 && g.blocksRaycasts)
                g.blocksRaycasts = false;
        }
    }

    private static void SetChunkGroupsRaycast(
        List<CanvasGroup> groups, bool on)
    {
        if (groups == null) return;
        for (int i = 0; i < groups.Count; i++)
            if (groups[i] != null
                && groups[i].blocksRaycasts != on)
                groups[i].blocksRaycasts = on;
    }

    // 离屏构建期逐块显隐：骨架块随动画 alpha，内容块
    // alpha 0 且关射线（不可见按钮/滚动不吃点按，遮罩
    // 点外关闭照常）；建完 RestoreOffscreenChunks 恢复
    private static void ApplyOffscreenChunks(
        List<CanvasGroup> groups, int skeletonChunks,
        float skeletonAlpha)
    {
        if (groups == null) return;
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            if (g == null) continue;
            if (i < skeletonChunks)
            {
                if (g.alpha != skeletonAlpha)
                    g.alpha = skeletonAlpha;
            }
            else
            {
                if (g.alpha != 0f) g.alpha = 0f;
                g.blocksRaycasts = false;
                var ray = g.GetComponent<GraphicRaycaster>();
                if (ray != null && ray.enabled) ray.enabled = false;
            }
        }
    }

    private static void RestoreOffscreenChunks(
        List<CanvasGroup> groups, int skeletonChunks)
    {
        if (groups == null) return;
        for (int i = skeletonChunks; i < groups.Count; i++)
        {
            var g = groups[i];
            if (g == null) continue;
            g.blocksRaycasts = true;
            var ray = g.GetComponent<GraphicRaycaster>();
            if (ray != null) ray.enabled = true;
        }
    }

    // 过渡完旧风格页不销毁、停进另一风格缓存：下次切
    // 回直接命中交叉过渡，不再分帧重建39块
    private void ParkReplacedOverlay(string name)
    {
        styleFadeT = -1f;
        if (replacedOverlayCache == null) return;
        var old = replacedOverlayCache;
        replacedOverlayCache = null;
        // 过渡期旧遮罩被清零（单遮罩），停进另一风格
        // 缓存前恢复口径，下次切回/打开不缺遮罩
        if (old.Dim != null)
            old.Dim.color =
                new Color(0f, 0f, 0f, GlassDimAlpha);
        // 过渡缩放残留复位：停放页下次普通打开动画终态
        // 早退不纠正缩放，不复位会停在 0.97
        if (old.Root != null
            && old.Root.transform.localScale != Vector3.one)
            old.Root.transform.localScale = Vector3.one;
        SetOverlayCacheVisible(old, false);
        OverlayCache stale;
        if (overlayAltCaches.TryGetValue(name, out stale)
            && stale != null && stale != old
            && stale.Container != null)
            Destroy(stale.Container);
        overlayAltCaches[name] = old;
    }

    private void DestroyReplacedOverlay()
    {
        styleFadeT = -1f;
        if (replacedOverlayCache == null) return;
        // 另一风格的旧页不销毁、停进另一风格缓存：关页/
        // 连点打断过渡后切回仍命中，不在首页空闲重建
        string sig = replacedOverlayCache.Sig ?? "";
        string page = sig.StartsWith("settings|") ? "settings"
            : sig.StartsWith("rules|") ? "rules" : null;
        if (page != null && !sig.EndsWith("|" + btnStyle))
        {
            ParkReplacedOverlay(page);
            return;
        }
        if (replacedOverlayCache.Container != null)
        {
            replacedOverlayCache.Container.SetActive(false);
            Destroy(replacedOverlayCache.Container);
        }
        replacedOverlayCache = null;
    }

    private void ApplyOverlayAnim()
    {
        // 开动画已达终态（t=1 且非关闭）且 alpha 已写满
        // 1：不再每帧同值写根画布。t 刚到 1 的那帧
        // alpha 还差最后一笔（交错半写时半数块落后一
        // 帧），必须补写满 1 再早退，否则面板长期停在
        // 0.96-0.99。关闭过程不跳过；重开 t 从 0 走。
        if (!overlayClosing && overlayT >= 1f
            && overlayAppliedAlpha >= 1f) return;
        // 遮罩随弹窗淡入/淡出：开 easeOutCubic，关按 0.22s 进度
        if (overlayDim != null)
        {
            float f = OverlayFade(overlayT);
            float dimA = GlassDimAlpha; // 设置/规则同玻璃遮罩
            // 单遮罩：旧页留顶（重建/关时）由旧遮罩承担
            // 淡入淡出，新遮罩保持透明，两层叠加成黑幕；
            // 交叉过渡期 ApplyStyleFade 接管（新全量旧清零）
            bool oldOwnsDim = replacedOverlayCache != null
                && styleFadeT < 0f;
            var dimColor = new Color(0f, 0f, 0f,
                oldOwnsDim ? 0f : dimA * f);
            if (overlayDim.color != dimColor)
                overlayDim.color = dimColor;
            if (oldOwnsDim && replacedOverlayCache.Dim != null
                && replacedOverlayCache.Dim.color.a != dimA * f)
                replacedOverlayCache.Dim.color =
                    new Color(0f, 0f, 0f, dimA * f);
        }
        float sc = OverlayScaleNow(overlayT, overlayClosing,
            overlayCloseScale);
        float alpha = OverlayAlphaNow();
        overlayAppliedAlpha = alpha;
        if (overlayRoot != null
            && overlayRoot.transform.localScale.x != sc)
            overlayRoot.transform.localScale =
                new Vector3(sc, sc, 1f);
        if (overlayGroup != null
            && overlayGroup.alpha != alpha)
            overlayGroup.alpha = alpha;
        // 分块子画布不继承父级 alpha，逐块同步同一值；
        // 离屏构建期内容块保持 alpha 0（见字段注释）
        if (pendingOverlayOffscreen
            && pendingOverlayContainer != null)
            ApplyOffscreenChunks(activeOverlayChunkGroups,
                pendingSkeletonChunks, alpha);
        else if (overlayClosing)
            SetClosingChunkAlpha(activeOverlayChunkGroups,
                alpha);
        else
        {
            SetChunkGroupsAlpha(activeOverlayChunkGroups, alpha);
            // 关闭时关掉的文字块射线在重开/打开时恢复
            SetChunkGroupsRaycast(activeOverlayChunkGroups,
                true);
        }
        // 重建期间留顶的旧面板与新面板同动画，关时一起淡出；
        // 切主题交叉过渡期由 ApplyStyleFade 独占两边 alpha
        if (replacedOverlayCache != null && styleFadeT < 0f)
        {
            // 关闭不缩放：旧页缩放冻结当前值不写（写 sc
            // 会让交叉过渡中的旧页跳变）；打开期照常同步
            if (!overlayClosing
                && replacedOverlayCache.Root != null
                && replacedOverlayCache.Root.transform
                    .localScale.x != sc)
                replacedOverlayCache.Root.transform.localScale =
                    new Vector3(sc, sc, 1f);
            if (replacedOverlayCache.Group != null
                && replacedOverlayCache.Group.alpha != alpha)
                replacedOverlayCache.Group.alpha = alpha;
            // 切主题交叉中关闭：旧页同样先藏文字只淡面板
            if (overlayClosing)
                SetClosingChunkAlpha(
                    replacedOverlayCache.ChunkGroups, alpha);
            else
            {
                SetChunkGroupsAlpha(
                    replacedOverlayCache.ChunkGroups, alpha);
                SetChunkGroupsRaycast(
                    replacedOverlayCache.ChunkGroups, true);
            }
            // 遮罩已在上方单层处理，不再复制成双层
        }
    }

    private static void SetOverlayCacheRaycast(OverlayCache cache,
        bool on)
    {
        if (cache == null) return;
        if (cache.ContainerRaycaster != null
            && cache.ContainerRaycaster.enabled != on)
            cache.ContainerRaycaster.enabled = on;
        if (cache.ChunkGroups == null) return;
        EnsureChunkComponents(cache);
        for (int i = 0; i < cache.ChunkGroups.Count; i++)
        {
            var g = cache.ChunkGroups[i];
            if (g == null) continue;
            if (g.blocksRaycasts != on) g.blocksRaycasts = on;
            var ray = cache.ChunkRaycasters[i];
            if (ray != null && ray.enabled != on)
                ray.enabled = on;
        }
    }

    // 切主题过渡一帧：只缩放不淡入淡出。原双页逐块
    // alpha 交叉：68 个分块子画布每帧改 alpha 整块
    // 重建，脚本分段只有约 6ms、尖峰却每下 20-26ms
    // 全在渲染余（20:31 日志连切 10 次）。alpha 一次
    // 置 1（同值守卫不重复写），新页在上 0.94→1 放大
    // 盖住旧页、旧页 1→0.97 缩小，过渡照样看得见，
    // 变换只改矩阵不重建画布网格
    private void ApplyStyleFade()
    {
        if (styleFadeT < 0f || replacedOverlayCache == null)
            return;
        float e = OverlayFade(styleFadeT);
        if (overlayGroup != null && overlayGroup.alpha != 1f)
            overlayGroup.alpha = 1f;
        SetChunkGroupsAlpha(activeOverlayChunkGroups, 1f);
        if (overlayRoot != null)
        {
            float sc = Mathf.Lerp(0.94f, 1f, e);
            overlayRoot.transform.localScale =
                new Vector3(sc, sc, 1f);
        }
        var old = replacedOverlayCache;
        // 单遮罩：新页遮罩接管全量、旧页遮罩清零，两层
        // 0.25 叠加是切主题黑幕（0.44 暗）根因之一
        if (overlayDim != null
            && overlayDim.color.a != GlassDimAlpha)
            overlayDim.color =
                new Color(0f, 0f, 0f, GlassDimAlpha);
        if (old.Dim != null && old.Dim.color.a != 0f)
            old.Dim.color = new Color(0f, 0f, 0f, 0f);
        if (old.Group != null && old.Group.alpha != 1f)
            old.Group.alpha = 1f;
        SetChunkGroupsAlpha(old.ChunkGroups, 1f);
        if (old.Root != null)
        {
            float sc = Mathf.Lerp(1f, 0.97f, e);
            old.Root.transform.localScale =
                new Vector3(sc, sc, 1f);
        }
    }

    private void UpdateOverlayAnim(float dt)
    {
        // 本帧进来时切主题交叉过渡还在走：后景重建整帧
        // 让路（见下方 styleBehindSteps 门控），过渡收尾
        // 帧（停放旧页）也不叠后景步，下一帧才开工
        bool styleTransitionActive = styleFadeT >= 0f;
        // 切主题交叉过渡推进（浮层开动画已终态时
        // ApplyOverlayAnim 会早退，过渡独立走这里）
        if (styleFadeT >= 0f)
        {
            if (overlayClosing && replacedOverlayCache != null
                && (overlay == "settings" || overlay == "rules"))
            {
                // 交叉过渡中关闭：不立即停放旧页（两页 alpha
                // 都是 1、玻璃透明，旧页一帧抽走成断层残
                // 影）。结束交叉，ApplyOverlayAnim 把新旧两
                // 页同 alpha/scale 一起淡出（旧遮罩接管单
                // 层），FinishCloseOverlay 时再停放旧页。
                styleFadeT = -1f;
            }
            else if (replacedOverlayCache == null
                || (overlay != "settings" && overlay != "rules"))
            {
                DestroyReplacedOverlay();
                if (overlayGroup != null && !overlayClosing)
                    overlayGroup.alpha = OverlayAlphaNow();
                SetChunkGroupsAlpha(activeOverlayChunkGroups,
                    OverlayAlphaNow());
                if (overlayRoot != null)
                    overlayRoot.transform.localScale = Vector3.one;
            }
            else
            {
                styleFadeT += OverlayAnimDt(dt) / StyleFadeDur;
                if (styleFadeT >= 1f)
                {
                    ParkReplacedOverlay(overlay);
                    if (overlayGroup != null)
                        overlayGroup.alpha = 1f;
                    SetChunkGroupsAlpha(
                        activeOverlayChunkGroups, 1f);
                    if (overlayRoot != null)
                        overlayRoot.transform.localScale =
                            Vector3.one;
                }
                else ApplyStyleFade();
            }
        }
        // 自愈：浮层状态在、面板却不在（待建被取消/异常残留）
        // 时重建，不让隐形遮罩挡按钮、漂浮牌停住
        if ((overlay == "settings" || overlay == "rules")
            && !overlayClosing && overlayRoot == null
            && pendingOverlayContainer == null
            && replacedOverlayCache == null)
            BuildOverlay();
        if (pendingOverlayContainer != null
            && overlay == pendingOverlayName && !overlayClosing
            && (pendingOverlayOffscreen
                || !(overlayT < 1f && dt > 0.012f)))
        { // 动画期长帧跳过内容构建保过渡帧率；离屏构建
          // 动画暂停中，不让路、每帧推进一块尽快建完
            try { StepPendingOverlayBuild(); }
            catch (System.Exception ex)
            {
                RunLog(LOG_OVERLAY_BUILD, pendingOverlayName
                    + " 构建异常取消 " + ex.GetType().Name);
                if (pendingOverlayContainer != null)
                    Destroy(pendingOverlayContainer);
                pendingOverlayContainer = null;
                pendingOverlayName = "";
                pendingOverlaySteps = null;
                pendingChunkGroups = null;
                DestroyReplacedOverlay();
                overlayRoot = null;
                BuildOverlay();
            }
        }
        else if (styleBehindSteps != null
            && extrasPageSteps == null
            && !styleTransitionActive && styleFadeT < 0f
            && !overlayClosing && overlayT >= 1f)
        {
            // 换风格后景分帧：浮层内容建完、且切主题交叉
            // 过渡（及开/关动画）全结束才轮到后景，每帧
            // 只推一步；日志/许可在建时同样让路。原先过渡
            // 0.32s 内后景步与双页缩放同帧抢帧，是切主题
            // 掉帧来源之一，后景在遮罩下晚 0.32s 无感。
            // 关页后 overlayT 复位 1、closing 清零，门控
            // 自动放行，不会把后景饿死
            if (!styleBehindSteps.MoveNext())
                styleBehindSteps = null;
        }
        if (overlay != "settings" && overlay != "rules") return;
        float adt = OverlayAnimDt(dt);
        if (overlayClosing)
        {
            overlayT -= adt / OverlayCloseDur;
            // 截尾：低 alpha 尾巴不呈现，直接收尾隐藏
            if (overlayT <= OverlayCloseCutT)
            { FinishCloseOverlay(); return; }
        }
        else if (!(pendingOverlayOffscreen
            && pendingOverlayContainer != null))
        {
            overlayT = Mathf.Min(1f, overlayT + adt / OverlayOpenDur);
        }
        ApplyOverlayAnim();
        if (overlayClosing || overlayT < 1f)
            LogOverlayAnimFrame(overlay, dt, overlayT,
                overlayClosing, overlayGroup,
                activeOverlayChunkGroups, overlayDim,
                overlayRoot);
    }

    // 弹窗统一变暗遮罩：单层、放大到屏外、建在缩放根之外，
    // 弹窗外整屏均匀变暗且无边框阶梯；onClick 非空时点外关闭
    // （面板区由透明挡板/滚动视口挡住，不会误关）
    private Image MakePopupDim(Transform parent, Action onClick = null,
        float alpha = PopupDimAlpha)
    {
        var dim = Panel(parent, W / 2f, H / 2f, W + 160f, H + 160f,
            new Color(0f, 0f, 0f, alpha), false, true);
        dim.raycastTarget = true;
        if (onClick != null)
        {
            var btn = dim.gameObject.AddComponent<Button>();
            btn.targetGraphic = dim;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(
                () => LogButtonClick("遮罩关闭", onClick));
        }
        return dim;
    }

    private void BuildOverlay()
    {
        // 切主题过渡中再重建（连点换风格）：先结束过渡、
        // 销毁旧面板并恢复新面板不透明，避免两块旧面板叠
        if (styleFadeT >= 0f)
        {
            DestroyReplacedOverlay();
            if (overlayGroup != null) overlayGroup.alpha = 1f;
            SetChunkGroupsAlpha(activeOverlayChunkGroups, 1f);
            if (overlayRoot != null)
                overlayRoot.transform.localScale = Vector3.one;
        }
        // 分帧构建未完时的内部重建（开关/风格/背景连点）：
        // 不再同步补齐冻帧——签名没变就让它建完，变了就取消
        // 待建、按新签名重新分帧（旧面板留顶可继续点，点按
        // 优先）；切到别的浮层则取消待建与留顶旧面板
        bool forceDefer = false;
        if (pendingOverlayContainer != null
            && pendingOverlayName != overlay)
        {
            Destroy(pendingOverlayContainer);
            pendingOverlayContainer = null;
            pendingOverlayName = "";
            pendingOverlaySteps = null;
            pendingChunkGroups = null;
            DestroyReplacedOverlay();
        }
        else if (pendingOverlayContainer != null)
        {
            if (OverlayCacheSig(overlay) == pendingOverlaySig)
                return; // 正在建的就是要的，不打断
            Destroy(pendingOverlayContainer);
            pendingOverlayContainer = null;
            pendingOverlayName = "";
            pendingOverlaySteps = null;
            pendingChunkGroups = null;
            forceDefer = true;
        }
        // 设置页内部重建（开关/风格/背景）保留滚动位置与开/关动画进度
        if (overlay == "settings" && settingsContentRt != null)
            settingsScrollY = settingsContentRt.anchoredPosition.y;
        Clear(overlayLayer);
        overlayRoot = null;
        overlayGroup = null;
        overlayDim = null;
        if (overlay == "settings" || overlay == "rules")
        {
            string sig = OverlayCacheSig(overlay);
            OverlayCache cache;
            bool cacheHit = overlayCaches.TryGetValue(overlay,
                    out cache)
                && cache.Sig == sig && cache.Container != null;
            if (!cacheHit)
            {
                // 另一风格缓存命中：与当前缓存互换，切主题
                // 立刻交叉过渡，不分帧重建
                OverlayCache alt;
                if (overlayAltCaches.TryGetValue(overlay, out alt)
                    && alt != null && alt.Sig == sig
                    && alt.Container != null)
                {
                    OverlayCache cur;
                    overlayCaches.TryGetValue(overlay, out cur);
                    overlayCaches[overlay] = alt;
                    if (cur != null && cur.Container != null)
                        overlayAltCaches[overlay] = cur;
                    else
                        overlayAltCaches.Remove(overlay);
                    cache = alt;
                    cacheHit = true;
                }
            }
            if (cacheHit)
            {
                // 切主题命中：旧页留顶交叉过渡(过渡完停进
                // 另一风格缓存)；普通打开照常只显隐
                bool styleFade = styleFadeFrom != null
                    && styleFadeFrom != cache
                    && styleFadeFrom.Container != null
                    && !overlayClosing && overlayT >= 1f;
                if (styleFade)
                {
                    DestroyReplacedOverlay();
                    replacedOverlayCache = styleFadeFrom;
                }
                else
                    DestroyReplacedOverlay();
                styleFadeFrom = null;
                // 切主题旧页留顶过渡：旧页本就可见，原先
                // Hide 全表把它整页关掉(34块画布/射线器)
                // 紧接着再整页打开，白开关68个子画布，是
                // 切主题处理11-17ms大头。例外跳过旧页与
                // 新页，只藏其它页
                long segT = FrameLogEnabled ? NowTick() : 0;
                HideOverlayCaches(
                    styleFade ? replacedOverlayCache : null,
                    cache);
                if (FrameLogEnabled)
                    segHideMs = TickMs(segT, NowTick());
                segT = FrameLogEnabled ? NowTick() : 0;
                cache.Container.transform.SetAsLastSibling();
                SetOverlayCacheVisible(cache, true);
                if (FrameLogEnabled)
                    segShowMs = TickMs(segT, NowTick());
                activeOverlayChunkGroups = cache.ChunkGroups;
                overlayRoot = cache.Root;
                overlayGroup = cache.Group;
                overlayDim = cache.Dim;
                settingsContentRt = cache.ScrollRt;
                if (settingsContentRt != null)
                    settingsContentRt.anchoredPosition =
                        new Vector2(0f, settingsScrollY);
                if (cache.LogLabel != null)
                    cache.LogLabel.text = "事件 " + logCount
                        + " · 尖峰 " + spikeCount
                        + " · 本次全保留";
                segT = FrameLogEnabled ? NowTick() : 0;
                if (overlay == "settings") SyncSettingsControls(cache);
                if (FrameLogEnabled)
                    segSyncMs = TickMs(segT, NowTick());
                segT = FrameLogEnabled ? NowTick() : 0;
                ApplyOverlayAnim();
                if (styleFade)
                {
                    styleFadeT = 0f;
                    SetOverlayCacheRaycast(
                        replacedOverlayCache, false);
                    ApplyStyleFade();
                }
                if (FrameLogEnabled)
                    segFadeMs = TickMs(segT, NowTick());
                segPath = styleFade ? "缓存交叉" : "缓存命中";
                return;
            }
            // 连点切回原签名：取消待建、留顶旧面板直接恢复
            // 为缓存，不重建（换风格来回点不冻帧）
            if (replacedOverlayCache != null
                && replacedOverlayCache.Sig == sig
                && replacedOverlayCache.Container != null)
            {
                var restored = replacedOverlayCache;
                replacedOverlayCache = null;
                overlayCaches[overlay] = restored;
                if (restored.Dim != null)
                    restored.Dim.color = new Color(0f, 0f, 0f,
                        GlassDimAlpha);
                HideOverlayCaches(restored);
                SetOverlayCacheVisible(restored, true);
                overlayRoot = restored.Root;
                overlayGroup = restored.Group;
                overlayDim = restored.Dim;
                activeOverlayChunkGroups = restored.ChunkGroups;
                settingsContentRt = restored.ScrollRt;
                if (settingsContentRt != null)
                    settingsContentRt.anchoredPosition =
                        new Vector2(0f, settingsScrollY);
                if (overlay == "settings")
                    SyncSettingsControls(restored);
                ApplyOverlayAnim();
                return;
            }
            bool defer = deferOverlayBuild || forceDefer;
            if (cache != null && cache.Container != null)
            {
                overlayCaches.Remove(overlay);
                if (defer && replacedOverlayCache == null)
                {
                    // 旧面板留顶：新内容在它下面分帧建，建完
                    // 才换下；期间旧面板可点（关/再换风格取消）
                    replacedOverlayCache = cache;
                }
                else
                {
                    SetOverlayCacheVisible(cache, false);
                    Destroy(cache.Container);
                }
            }
            if (!defer) DestroyReplacedOverlay();
            HideOverlayCaches(replacedOverlayCache);
            if (replacedOverlayCache != null)
                SetOverlayCacheVisible(replacedOverlayCache, true);
            // 容器自带子画布+守卫射线器：显隐只开关这两个组件，
            // 图形批次保留（见 SetOverlayCacheVisible）。子画布
            // 继承父层排序，层序与原浮层一致；射线只查本容器
            // 图形，第二指拦截走守卫射线器与原一致。
            var container = new GameObject("OverlayCache_" + overlay,
                typeof(RectTransform), typeof(Canvas),
                typeof(GuandanGuardRaycaster));
            container.transform.SetParent(overlayCacheLayer, false);
            Full(container);
            if (replacedOverlayCache != null
                && replacedOverlayCache.Container != null)
                container.transform.SetSiblingIndex(
                    replacedOverlayCache.Container.transform
                        .GetSiblingIndex());
            pendingChunkGroups = new List<CanvasGroup>();
            activeOverlayChunkGroups = pendingChunkGroups;
            // 单层变暗遮罩在缩放根之外，点外关闭。设置/规则
            // 遮罩口径是 GlassDimAlpha：原建时 PopupDimAlpha
            // (0.62)，切主题时开动画已终态 ApplyOverlayAnim
            // 早退不纠正，新遮罩 0.62 叠旧页 0.25 成黑幕。
            // 旧页留顶期间新遮罩先透明，交叉过渡时才接管，
            // 全程只许一层遮罩（见 ApplyStyleFade）
            overlayDim = MakePopupDim(container.transform,
                CloseOverlay,
                replacedOverlayCache != null
                    ? 0f : GlassDimAlpha);
            overlayRoot = new GameObject("OverlayRoot",
                typeof(RectTransform), typeof(CanvasGroup));
            overlayRoot.transform.SetParent(container.transform,
                false);
            Full(overlayRoot);
            overlayGroup = overlayRoot.GetComponent<CanvasGroup>();
            settingsLogLabel = null;
            settingsPanelBuilt = defer
                && replacedOverlayCache == null;
            pendingOverlayOffscreen = defer
                && overlay == "rules"
                && replacedOverlayCache == null;
            pendingSkeletonChunks = 0;
            if (defer)
            {
                // 点按当帧只出骨架：面板外形与内容面板同
                // 尺寸同色，内容分块原地盖上；遮罩已可
                // 点外关闭，动画照常走，不冻帧不空窗。
                // 旧面板留顶时骨架被盖住，不必建
                if (replacedOverlayCache == null)
                {
                    float pw = overlay == "settings"
                        ? Mathf.Min(800f, W - 48f)
                        : Mathf.Min(720f, W - 48f);
                    float ph = overlay == "settings"
                        ? Mathf.Min(470f, SafeH - 24f)
                        : SafeH - 36f;
                    var skel = OverlayChunk(overlayRoot.transform,
                        pendingChunkGroups, false,
                        OverlayAlphaNow());
                    // 骨架即真玻璃框（设置/规则同款双风格），
                    // 内容步骤跳过建框，防双芯变深
                    ExtrasShadow(skel, W / 2f, SafeH / 2f,
                        pw, ph, 14f, 8f, 0.30f);
                    GlassPanel(skel, W / 2f, SafeH / 2f,
                        pw, ph);
                    pendingSkeletonChunks =
                        pendingChunkGroups.Count;
                }
                pendingOverlayName = overlay;
                pendingOverlaySig = sig;
                pendingOverlayContainer = container;
                ApplyOverlayAnim();
                return;
            }
            BuildOverlayContent(container, sig);
            ApplyOverlayAnim();
            return;
        }
        HideOverlayCaches();
        if (overlay == "lanReturn") { LanBuildReturnConfirm(); return; }
        HideReturnConfirm();
        HideSettlementSkeleton();
        // 变暗遮罩（吃点击，防点穿到牌桌；联机页重建时同款）
        overlayDim = MakePopupDim(overlayLayer);
        if (overlay == "lan") BuildLanLobby();
    }

    // 分帧推进浮层内容：每帧一个区块，全部完成才登记缓存。
    // 骨架已在 overlayRoot 下，内容同尺寸渐进盖上，排版与
    // 一次构建逐项一致；中途关闭由 FinishCloseOverlay 取消。
    private void StepPendingOverlayBuild()
    {
        var container = pendingOverlayContainer;
        string name = pendingOverlayName;
        if (container == null) { pendingOverlaySteps = null; return; }
        if (overlay != name)
        {
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, name + " 构建取消 已建块="
                    + pendingChunkIdx + " 累计="
                    + F1(pendingChunkTotalMs) + "ms");
            Destroy(container);
            pendingOverlayContainer = null;
            pendingOverlayName = "";
            pendingOverlaySteps = null;
            pendingChunkGroups = null;
            DestroyReplacedOverlay();
            return;
        }
        if (pendingOverlaySteps == null)
        {
            settingsLogLabel = null;
            pendingChunkIdx = 0;
            pendingChunkTotalMs = 0f;
            pendingOverlaySteps = name == "settings"
                ? BuildSettingsSteps() : BuildRulesSteps();
        }
        // 每帧预算内连推多块：原一帧一块，设置39块要
        // 0.32s才建完、旧页盖着没反馈像卡屏。预算2.2ms
        // (单块最大约5ms偶超)，约8-12帧建完；开动画期
        // UpdateOverlayAnim 长帧让路逻辑不变
        bool more = true;
        long budgetT = NowTick();
        while (more)
        {
            long chunkT = FrameLogEnabled ? NowTick() : 0;
            more = pendingOverlaySteps.MoveNext();
            if (FrameLogEnabled)
            {
                float chunkMs = TickMs(chunkT, NowTick());
                pendingChunkIdx++;
                pendingChunkTotalMs += chunkMs;
                LogOverlayChunk(name, pendingChunkIdx, chunkMs,
                    pendingChunkTotalMs, !more, "分帧");
            }
            if (TickMs(budgetT, NowTick()) >= 2.2f) break;
        }
        if (more) return;
        pendingOverlaySteps = null;
        pendingOverlayContainer = null;
        pendingOverlayName = "";
        if (pendingOverlayOffscreen)
        {
            // 离屏建完：恢复内容射线，整页从头淡入缩放
            pendingOverlayOffscreen = false;
            RestoreOffscreenChunks(pendingChunkGroups,
                pendingSkeletonChunks);
            overlayT = OverlayOpenFrom;
            if (FrameLogEnabled)
                RunLog(LOG_OVERLAY_BUILD, name
                    + " 离屏建完整页显示 块=" + pendingChunkIdx);
            ApplyOverlayAnim();
        }
        overlayCaches[name] = new OverlayCache
        {
            Sig = pendingOverlaySig,
            Container = container,
            ContainerCanvas = container.GetComponent<Canvas>(),
            ContainerRaycaster =
                container.GetComponent<GraphicRaycaster>(),
            Root = overlayRoot,
            Group = overlayGroup,
            Dim = overlayDim,
            ScrollRt = settingsContentRt,
            LogLabel = settingsLogLabel,
            ChunkGroups = pendingChunkGroups,
            SyncActions = name == "settings"
                ? settingsSyncActions : null,
        };
        pendingChunkGroups = null;
        if (replacedOverlayCache != null && !overlayClosing
            && overlayT >= 1f)
        {
            // 切主题交叉过渡：旧面板留顶淡出、新面板在下
            // 淡入，UpdateOverlayAnim 推进，完才销毁旧面板
            styleFadeT = 0f;
            SetOverlayCacheRaycast(replacedOverlayCache, false);
            ApplyStyleFade();
        }
        else
            DestroyReplacedOverlay(); // 新面板建完，换下旧面板
    }

    private void BuildOverlayContent(GameObject container, string sig)
    {
        var steps = overlay == "settings"
            ? BuildSettingsSteps() : BuildRulesSteps();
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
                LogOverlayChunk(overlay, chunkIdx, chunkMs,
                    chunkTotal, !more, "同步");
            }
            if (!more) break;
        }
        overlayCaches[overlay] = new OverlayCache
        {
            Sig = sig,
            Container = container,
            ContainerCanvas = container.GetComponent<Canvas>(),
            ContainerRaycaster =
                container.GetComponent<GraphicRaycaster>(),
            Root = overlayRoot,
            Group = overlayGroup,
            Dim = overlayDim,
            ScrollRt = settingsContentRt,
            LogLabel = settingsLogLabel,
            ChunkGroups = pendingChunkGroups,
            // 同步构建路径没有 name 局部变量，裸 name 是
            // MonoBehaviour 的 GameObject 名、恒不等于
            // "settings"，会把同步委托误登记为 null；
            // 与另两处登记一致用当前浮层名判定
            SyncActions = overlay == "settings"
                ? settingsSyncActions : null,
        };
        pendingChunkGroups = null;
    }

    // 面板标题头（照 Godot _panel_header：饰线 + ◆ + 24 标题 + ◆）
    private void PanelHeader(float panelLeft, float panelTop, float pw,
        string title, Transform parent = null)
    {
        if (parent == null) parent = overlayRoot.transform;
        float hy = panelTop + 31f;
        float tw = MeasureText(title, 24f);
        float cx = panelLeft + pw / 2f;
        float segL = cx - tw / 2f - 34f - (panelLeft + 28f);
        float segR = panelLeft + pw - 28f - (cx + tw / 2f + 34f);
        if (segL > 20f)
            Ornament(parent, panelLeft + 28f + segL / 2f, hy, segL,
                true);
        if (segR > 20f)
            Ornament(parent, cx + tw / 2f + 34f + segR / 2f, hy,
                segR, false);
        Color diaC = btnStyle == "esport" ? Neon : Gold;
        GlassText(Label(parent, "◆", 10f, diaC, cx - tw / 2f - 18f,
            hy, 16, 14));
        GlassText(Label(parent, title, 24f, AccentText(), cx, hy,
            tw + 8f, 32));
        GlassText(Label(parent, "◆", 10f, diaC, cx + tw / 2f + 18f,
            hy, 16, 14));
    }

    private int settingsTab;
    private System.Collections.IEnumerator BuildSettingsSteps()
    {
        // 本页控件原地同步登记：逐控件收集，建完才换入
        // settingsSyncActions（中途取消不污染上一页登记）
        var syncs = new List<Action>();
        // 字形预热一块（见 PrewarmGlyphs）：本页全部文案
        // 先进图集，内容块不再触发整容器重排
        string setText = "背景音乐牌桌背景乐音效与人物语音出牌与台词"
            + "性能模式智能省电流畅高清极致特效强度跟随低中高特效试玩"
            + "显示帧率左上角帧数震动反馈按钮触感按钮风格"
            + "出牌按钮与闹钟大小运行日志复制日志导出发送"
            + "牌桌背景当前设置关闭事件尖峰本次全保留"
            + "检查更新正在检查已是最新版本检查失败请确认网络后重试"
            + "发现新版本检查中重新检查去下载"
            + string.Join("", VolTitles)
            + string.Join("", StyleNames)
            + string.Join("", TableBgNames)
            + updateTag;
        foreach (var _ in PrewarmGlyphsSteps(setText, 16f, fontOverlay))
            yield return null;
        foreach (var _ in PrewarmGlyphsSteps(
            setText + "首页对局按钮首出信息框·–"
            + UpdateSettingsSubtitle(), 11f, fontOverlay))
            yield return null;
        PrewarmGlyphs("设置", 24f, fontOverlay);
        PrewarmGlyphs("◆", 10f, fontOverlay);
        PrewarmGlyphs(string.Join("", StyleNames)
            + UpdateSettingsButtonText(), 14f, fontOverlay);
        // 17=音量/大小百分比+关闭钮（原漏预热，块#18
        // 大小行 17% 首现触发中段重排 45ms）；15=日志三钮
        PrewarmGlyphs("0123456789%关闭", 17f, fontOverlay);
        PrewarmGlyphs("复制日志导出txt发送", 15f, fontOverlay);
        yield return null; // 字形预热一块
        // 变暗遮罩已在 BuildOverlay 建于缩放根之外
        float pw = Mathf.Min(800f, W - 48f);
        float ph = Mathf.Min(470f, SafeH - 24f);
        float panelLeft = W / 2f - pw / 2f;
        float panelTop = SafeH / 2f - ph / 2f;
        float ix = panelLeft + 18f + 62f;
        float iw = pw - 36f - 124f;
        // 滑杆行统一栅格（音量三行+大小行共用，逐项核算）：
        // 图标中心 ix+30、标签左 ix+56（与开关/风格/日志/
        // 背景行同列），标签列宽 176（最长「出牌按钮与
        // 闹钟大小」144 + 间隔 32），滑杆轨道左 ix+232；
        // 百分比列宽 64、右边缘 ix+iw-14（与开关/风格段/
        // 日志钮右边缘同列），轨道右 = 百分比列左 - 18
        // = ix+iw-96，轨道宽 = iw-328（iw=764 时 436，
        // 原轨道左 panelLeft+330=ix+312、宽 360，标签后
        // 空 160 才到滑杆）。窄屏保轨道至少 180，标签列
        // 相应让位。行高 52、行距 10、行距步进 62 全页
        // 统一，音量卡三行中心 26/88/150 同此步进。
        float sliderRight = ix + iw - 96f;
        float sliderLeft = Mathf.Min(ix + 232f, sliderRight - 180f);
        float sliderW = sliderRight - sliderLeft;
        float pctCx = ix + iw - 46f; // 宽64，右边缘 ix+iw-14
        // 每小块独立子画布（OverlayChunk）：新增只重排本块，
        // 单帧目标 <12ms；坐标/层序与一次构建逐项一致
        var groups = pendingChunkGroups;
        Transform chunk;
        // 透明玻璃框（预览定版）：与更新弹窗/日志页/公告
        // 弹窗同 GlassPanel，遮罩 GlassDimAlpha、芯
        // GlassCoreAlpha、阴影 0.30 三处透明度一致
        chunk = OverlayChunk(overlayRoot.transform, groups, true,
            OverlayAlphaNow());
        if (!settingsPanelBuilt)
        {
            ExtrasShadow(chunk, W / 2f, SafeH / 2f, pw, ph, 14f,
                8f, 0.30f);
            GlassPanel(chunk, W / 2f, SafeH / 2f, pw, ph);
        }
        settingsPanelBuilt = false;
        // 面板区透明挡板：点面板内不关闭（照 Godot panel rect 判定），
        // 标题/关闭区拖动转发滚动（Godot 面板内非按钮区拖动滚动）
        var blocker = Panel(chunk, W / 2f, SafeH / 2f,
            pw, ph, new Color(0f, 0f, 0f, 0f), true, true, 14f);
        yield return null; // 面板一块

        // 滚动内容（照 Godot _settings_metrics，内容高约662；
        // 网页版无检查更新行，内容高与排版同步少 62）
        float colW = (iw - 28f - 24f) / 4f;
        float thumbH = Mathf.Min(colW * 9f / 16f, Mathf.Max(46f,(ph-300f)/2f));
        float cellH = thumbH + 18f;
        float gridH = cellH * 2f + 8f;
        float bgH = 12f + 32f + 8f + gridH + 12f;
        float viewTop = panelTop+55f, viewH=ph-120f;
        string[] tabs={"音频设置","画面设置","操作设置","个性设置","关于游戏"};
        float[] heights={248f,248f,124f,62f+bgH+6f, (IsWebExtras()?62f:124f)+(FrameLogEnabled?112f:0f)};
        var pages=new Transform[tabs.Length];
        var marks=new GameObject[tabs.Length];
        var fwd=blocker.gameObject.AddComponent<DragScrollForwarder>();
        chunk=OverlayChunk(overlayRoot.transform,groups,true,OverlayAlphaNow());
        float tabStep=Mathf.Min(54f,viewH/tabs.Length);
        Action selectPage=()=>{
            for(int n=0;n<pages.Length;n++){
                if(pages[n]==null) continue;
                bool selected=n==settingsTab;
                SetActiveIfChanged(pages[n].parent.gameObject,selected);
                SetActiveIfChanged(marks[n],selected);
                if(selected) fwd.Target=pages[n].parent.GetComponent<ScrollRect>();
            }
        };
        for(int n=0;n<tabs.Length;n++){
            int index=n;
            float ty=viewTop+tabStep*(n+.5f);
            Btn(chunk,tabs[n],panelLeft+73f,ty,108f,tabStep-10f,false,16f,()=>{
                ClickHaptic();settingsTab=index;selectPage();
            },alphaMul:1f);
            marks[n]=Panel(chunk,panelLeft+73f,ty+tabStep*.5f-2f,72,3,AccentText(),true,false,1.5f).gameObject;
            heights[n]=Mathf.Max(viewH,heights[n]);
            pages[n]=MakeScrollView(overlayRoot.transform,W/2f,viewTop+viewH/2f,iw,viewH,heights[n]);
            ((RectTransform)pages[n].parent).anchoredPosition+=new Vector2(62,0);
        }
        settingsContentRt=(RectTransform)pages[0];
        selectPage();
        syncs.Add(selectPage);
        Transform content=pages[0];
        float y=H/2f-heights[0]/2f+3f;
        yield return null;
        // 四个开关（两列）
        float toggleColW = (iw - 10f) / 2f;
        chunk = OverlayChunk(content, groups, true,
            OverlayAlphaNow());
        syncs.Add(SettingToggle(chunk, ix + toggleColW / 2f,
            y + 26f, toggleColW,
            "背景音乐", "牌桌背景乐", "music", setBgm,
            v => { setBgm = v; SaveSettings(); StartBgm(); },
            () => setBgm));
        yield return null; // 开关一块
        chunk = OverlayChunk(content, groups, true,
            OverlayAlphaNow());
        syncs.Add(SettingToggle(chunk,
            ix + toggleColW + 10f + toggleColW / 2f,
            y + 26f, toggleColW, "音效与人物语音", "出牌与台词",
            "speaker", setSfx,
            v => { setSfx = v; SaveSettings(); LanSyncSound(); },
            () => setSfx));
        y += 62f;
        yield return null; // 开关一块

        // 三项音量合一卡：一张双风格卡高176（三行中心
        // y+26/88/150，步进62与全页行距统一，总占186），
        // 每行图标/标签/滑杆/百分比同中心线对齐，行间
        // 分隔线在两中心中点 y+57/119，左右内缩14
        float[] volVals = { setVolBgm, setVolSfx, setVolVoice };
        chunk = OverlayChunk(content, groups, false,
            OverlayAlphaNow());
        GlassRow(chunk, W / 2f, y + 88f, iw, 176f);
        Panel(chunk, W / 2f, y + 57f, iw - 28f, 1f,
            WithA(btnStyle == "esport" ? Neon : Gold, 0.14f),
            false);
        Panel(chunk, W / 2f, y + 119f, iw - 28f, 1f,
            WithA(btnStyle == "esport" ? Neon : Gold, 0.14f),
            false);
        yield return null; // 音量合一卡一块
        for (int vi = 0; vi < VolTitles.Length; vi++)
        {
            int idx = vi;
            chunk = OverlayChunk(content, groups, false,
                OverlayAlphaNow());
            SettingsIcon(chunk, ix + 30f, y + 26f, VolIcons[idx]);
            LabelLeft(chunk, VolTitles[idx], 16f, Cream, ix + 56f, y + 26f);
            var volLabel = Label(chunk, Mathf.RoundToInt(volVals[idx]) + "%",
                17f, AccentText(), pctCx, y + 26f, 64, 24,
                TextAnchor.MiddleRight);
            yield return null; // 音量行标签一块
            chunk = OverlayChunk(content, groups, true,
                OverlayAlphaNow());
            var volSlider = BuildSlider(chunk,
                sliderLeft + sliderW / 2f, y + 26f, sliderW,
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
            int volIdx = idx;
            var volSyncLabel = volLabel;
            syncs.Add(() =>
            {
                if (volSlider == null) return;
                float cur = volIdx == 0 ? setVolBgm
                    : volIdx == 1 ? setVolSfx : setVolVoice;
                volSlider.SetValueWithoutNotify(cur);
                if (volSyncLabel != null)
                    volSyncLabel.text =
                        Mathf.RoundToInt(cur) + "%";
            });
            y += 62f;
            yield return null; // 音量滑杆一块
        }
        content=pages[1]; y=H/2f-heights[1]/2f+3f;
        chunk = OverlayChunk(content, groups, true,
            OverlayAlphaNow());
        syncs.Add(SettingToggle(chunk, W/2f,
            y + 26f, iw,
            "显示帧率", "左上角帧数", "speed", setFps, v =>
            {
                setFps = v;
                SaveSettings();
                if (fpsText != null) fpsText.gameObject.SetActive(v);
            }, () => setFps));
        yield return null; // 开关一块
        y+=62f;
        chunk = OverlayChunk(content, groups, true, OverlayAlphaNow());
        BuildPerformanceRows(chunk,ix,iw,y,syncs);
        y += 124f;
        yield return null;
        chunk = OverlayChunk(content, groups, true, OverlayAlphaNow());
        GlassRow(chunk, W / 2f, y + 26f, iw, 52f);
        SettingsIcon(chunk, ix + 30f, y + 26f, "sparkle");
        LabelLeft(chunk, "特效试玩", 16f, Cream, ix + 56f, y + 18f);
        LabelLeft(chunk, "预览炸弹 / 同花顺 / 结算等特效", 11f,
            WithA(Cream, .78f), ix + 56f, y + 38f);
        Btn(chunk, "打开试玩", ix + iw - 14f - 72f, y + 26f,
            144f, 38f, false, 16f, () => { ClickHaptic(); OpenDemo(); });
        y += 62f;
        yield return null;
        content=pages[3]; y=H/2f-heights[3]/2f+3f;
        // 按钮风格两段式
        chunk = OverlayChunk(content, groups, false,
            OverlayAlphaNow());
        GlassRow(chunk, W / 2f, y + 26f, iw, 52f);
        SettingsIcon(chunk, ix + 30f, y + 26f, "sparkle");
        LabelLeft(chunk, "按钮风格", 16f, Cream, ix + 56f, y + 19f);
        LabelLeft(chunk, "首页 · 对局按钮 · 首出 · 信息框", 11f,
            WithA(Cream, 0.6f), ix + 56f, y + 38f);
        yield return null; // 风格行底一块
        float segW = 118f;
        float segX = ix + iw - 14f - segW * 2f - 8f;
        for (int i = 0; i < 2; i++)
        {
            string sid = StyleIds[i];
            bool sel = btnStyle == sid;
            float scx = segX + i * (segW + 8f) + segW / 2f;
            chunk = OverlayChunk(content, groups, true,
                OverlayAlphaNow());
            // 两段都走核心 Btn 并强制各自风格：国风段与下方
            // 「重新检查」逐项同款（金渐变边/玉绿芯/内细金线/
            // 四角环），不再自绘简版金环；未选段 alpha 压暗
            // 但样式可辨。Btn 自带按压缩放，命中区另扩 6pt。
            string segId = sid;
            Btn(chunk, StyleNames[i], scx, y + 26f, segW, 34f,
                false, 14f,
                () => { ClickHaptic(); RequestStyleChange(segId); },
                alphaMul: sel ? 1f : 0.55f, forceStyle: sid);
            HitButton(chunk, scx, y + 26f, segW + 6f, 46f, () =>
            {
                ClickHaptic();
                RequestStyleChange(sid);
            });
            yield return null; // 风格段一块
        }
        y += 62f;

        content=pages[2]; y=H/2f-heights[2]/2f+3f;
        chunk = OverlayChunk(content, groups, true,
            OverlayAlphaNow());
        syncs.Add(SettingToggle(chunk,
            W/2f,
            y + 26f, iw, "震动反馈", "按钮触感", "wave",
            setVib,
            v => { setVib = v; SaveSettings(); LanSyncSound(); },
            () => setVib));
        y += 62f;
        yield return null; // 开关一块

        // 操作组大小滑杆 70–130（同音量行统一栅格）
        chunk = OverlayChunk(content, groups, false,
            OverlayAlphaNow());
        GlassRow(chunk, W / 2f, y + 26f, iw, 52f);
        SettingsIcon(chunk, ix + 30f, y + 26f, "slider");
        LabelLeft(chunk, "出牌按钮与闹钟大小", 16f, Cream, ix + 56f,
            y + 19f);
        LabelLeft(chunk, "70% – 130%", 11f, WithA(Cream, 0.6f),
            ix + 56f, y + 38f);
        var scaleLabel = Label(chunk, Mathf.RoundToInt(setScale) + "%",
            17f, AccentText(), pctCx, y + 26f, 64, 24,
            TextAnchor.MiddleRight);
        yield return null; // 大小行底一块
        chunk = OverlayChunk(content, groups, true,
            OverlayAlphaNow());
        var scaleSlider = BuildSlider(chunk,
            sliderLeft + sliderW / 2f, y + 26f, sliderW,
            70f, 130f, setScale, v =>
            {
                setScale = Mathf.Clamp(
                    Mathf.Round(v / 5f) * 5f, 70f, 130f);
                scaleLabel.text = Mathf.RoundToInt(setScale) + "%";
                SaveSettings();
                if (state == "table") { RefreshAction(); RefreshClock(); }
            });
        var scaleSyncLabel = scaleLabel;
        syncs.Add(() =>
        {
            if (scaleSlider == null) return;
            scaleSlider.SetValueWithoutNotify(setScale);
            if (scaleSyncLabel != null)
                scaleSyncLabel.text =
                    Mathf.RoundToInt(setScale) + "%";
        });
        y += 62f;

        yield return null; // 大小滑杆一块
        content=pages[4]; y=H/2f-heights[4]/2f+3f;
        chunk=OverlayChunk(content,groups,true,OverlayAlphaNow());
        GlassRow(chunk,W/2f,y+26f,iw,52f);
        LabelLeft(chunk,"一起来掼蛋  "+AppVersion,18,AccentText(),ix+22,y+26);
        AboutRowButton(chunk,"开源许可",W/2f,y+26,iw,false,()=>{
            ClickHaptic();CloseOverlay();OpenExtrasPage("licenses");
        });
        y+=62;
        yield return null;
        // 检查更新行（Extras 构建，整行命中在按钮下层，按钮保留按压）
        chunk = OverlayChunk(content, groups, true,
            OverlayAlphaNow());
        Action updSync;
        float updH = BuildUpdateSettingsRow(chunk, W / 2f,
            y + 26f, iw, out updSync);
        if (updSync != null) syncs.Add(updSync);
        if (updH > 0f) y += 62f;
        yield return null; // 更新行一块

        // 运行日志行（正式版保留复制/导出/发送）
        if (FrameLogEnabled)
        {
            chunk = OverlayChunk(content, groups, true,
                OverlayAlphaNow());
            GlassRow(chunk, W / 2f, y + 52f, iw, 104f);
            SettingsIcon(chunk, ix + 30f, y + 26f, "speed");
            LabelLeft(chunk, "运行日志", 16f, Cream, ix + 56f,
                y + 19f);
            settingsLogLabel = LabelLeft(chunk,
                "事件 " + logCount + " · 尖峰 "
                + spikeCount + " · 本次全保留", 13f,
                WithA(Cream, 0.82f), ix + 56f, y + 38f);
            // 统计信息独占上方，按钮等宽分配到第二行。
            float logBtnW = (iw - 44f) / 3f;
            float logBtnRight = ix + iw - 14f;
            Btn(chunk, "复制日志",
                logBtnRight - logBtnW * 2.5f - 16f, y + 74f,
                logBtnW, 40f, false, 15f, CopyRunLog);
            Btn(chunk, "导出txt",
                logBtnRight - logBtnW * 1.5f - 8f, y + 74f,
                logBtnW, 40f, false, 15f, ExportRunLog);
            Btn(chunk, "发送日志",
                logBtnRight - logBtnW * 0.5f, y + 74f,
                logBtnW, 40f, true, 15f, SendRunLog);
            y += 112f;
            yield return null; // 日志行一块
        }

        content=pages[3]; y=H/2f-heights[3]/2f+65f;
        // 牌桌背景 4×2 网格（选中态原地同步：边框/勾/
        // 名称色/「当前」文案随 setBg 逐格刷新，点选不再
        // 整页重建；同步委托先于格子登记，分帧建格期间
        // 点选已建格也能即时刷新，未建格按新 setBg 建）
        var bgFrames = new List<Image>();
        var bgDiscs = new List<GameObject>();
        var bgHolders = new List<GameObject>();
        var bgNameLabels = new List<Text>();
        var bgCellX = new List<float>();
        var bgCellY = new List<float>();
        Text bgCurrentLabel = null;
        float bgColW = colW;
        float bgThumbH = thumbH;
        Action bgSync = () =>
        {
            for (int i = 0; i < bgFrames.Count; i++)
            {
                bool sel = i == setBg;
                if (bgFrames[i] != null)
                {
                    SetRectAbs(bgFrames[i].rectTransform,
                        bgCellX[i], bgCellY[i],
                        bgColW + (sel ? 5f : 2f),
                        bgThumbH + (sel ? 5f : 2f));
                    SetGraphicColor(bgFrames[i], sel
                        ? (btnStyle == "esport" ? Neon : Gold)
                        : WithA(Color.white, 0.22f));
                }
                if (bgDiscs[i] != null)
                    SetActiveIfChanged(bgDiscs[i], sel);
                if (bgHolders[i] != null)
                    SetActiveIfChanged(bgHolders[i], sel);
                if (bgNameLabels[i] != null)
                    SetGraphicColor(bgNameLabels[i], sel
                        ? AccentText() : WithA(Cream, 0.75f));
            }
            if (bgCurrentLabel != null)
                bgCurrentLabel.text =
                    "当前：" + TableBgNames[setBg];
        };
        syncs.Add(bgSync);
        chunk = OverlayChunk(content, groups, false,
            OverlayAlphaNow());
        GlassRow(chunk, W / 2f, y + bgH / 2f, iw, bgH);
        SettingsIcon(chunk, ix + 30f, y + 28f, "photo");
        LabelLeft(chunk, "牌桌背景", 16f, Cream, ix + 56f, y + 23f);
        bgCurrentLabel = LabelLeft(chunk,
            "当前：" + TableBgNames[setBg], 11f,
            WithA(Cream, 0.6f), ix + 56f, y + 39f);
        yield return null; // 背景行底一块
        float gridY = y + 52f;
        for (int i = 0; i < 8; i++)
        {
            int idx = i;
            int col = i % 4;
            int row = i / 4;
            float tcx = ix + 14f + col * (colW + 8f) + colW / 2f;
            float tcy = gridY + row * (cellH + 8f) + thumbH / 2f;
            bool sel = idx == setBg;
            chunk = OverlayChunk(content, groups, true,
                OverlayAlphaNow());
            var bgFrame = Panel(chunk, tcx, tcy,
                colW + (sel ? 5f : 2f),
                thumbH + (sel ? 5f : 2f),
                sel ? (btnStyle == "esport" ? Neon : Gold)
                    : WithA(Color.white, 0.22f),
                true, false, 8f);
            bgFrames.Add(bgFrame);
            bgCellX.Add(tcx);
            bgCellY.Add(tcy);
            // 缩略图圆角8裁切
            var maskGo = new GameObject("ThumbMask", typeof(RectTransform),
                typeof(Image), typeof(Mask), typeof(Button));
            maskGo.transform.SetParent(chunk, false);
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
                setBg = idx;
                SaveSettings();
                if (state == "table") RefreshTableBg();
                bgSync(); // 选中态原地刷新，不整页重建
            });
            // 勾选圆底+勾每格都建、非选中隐藏，同步时显隐
            var disc = Panel(chunk, tcx + colW / 2f - 11f,
                tcy - thumbH / 2f + 11f, 16f, 16f,
                new Color(0f, 0f, 0f, 0.55f), true, false, 8f);
            disc.sprite = circleSprite;
            disc.gameObject.SetActive(sel);
            bgDiscs.Add(disc.gameObject);
            var holder = new GameObject("CheckHolder",
                typeof(RectTransform));
            holder.transform.SetParent(chunk, false);
            Place(holder, tcx + colW / 2f - 11f,
                tcy - thumbH / 2f + 11f, 11f, 11f);
            IconIn(holder.transform, "check", 0, 0, 11f,
                AccentText());
            holder.SetActive(sel);
            bgHolders.Add(holder);
            bgNameLabels.Add(Label(chunk, TableBgNames[idx], 11f,
                sel ? AccentText() : WithA(Cream, 0.75f), tcx,
                tcy + thumbH / 2f + 11f, colW, 15));
            int hitBg = idx;
            HitButton(chunk, tcx, tcy + 9f, colW, cellH, () =>
            {
                ClickHaptic();
                setBg = hitBg;
                SaveSettings();
                if (state == "table") RefreshTableBg();
                bgSync();
            });
            yield return null; // 背景格一块（缩略图遮罩单独重排）
        }
        y += bgH + 10f;

        // 标题头（饰线 seg=iw/2-54，◆ 在中心±42）
        float hy = panelTop + 29f;
        float seg = iw / 2f - 54f;
        chunk = OverlayChunk(overlayRoot.transform, groups, false,
            OverlayAlphaNow());
        Ornament(chunk, ix + seg / 2f, hy, seg, true);
        Color diaC = btnStyle == "esport" ? Neon : Gold;
        GlassText(Label(chunk, "◆", 10f, diaC, W / 2f - 42f, hy,
            16, 14));
        GlassText(Label(chunk, "设置", 24f, AccentText(), W / 2f,
            hy, 80, 32));
        yield return null; // 标题左半一块
        chunk = OverlayChunk(overlayRoot.transform, groups, false,
            OverlayAlphaNow());
        GlassText(Label(chunk, "◆", 10f, diaC, W / 2f + 42f, hy,
            16, 14));
        Ornament(chunk, ix + iw - seg / 2f, hy, seg, false);
        yield return null; // 标题右半一块

        // 关闭（预览定版）：居中宽320，国风金 NavyBtn 主钮 /
        // 电竞蓝紫 ExtrasBtn 主钮，同日志页关闭钮口径
        float closeCy = panelTop + ph - 35f;
        chunk = OverlayChunk(overlayRoot.transform, groups, true,
            OverlayAlphaNow());
        if (btnStyle == "esport")
            ExtrasBtn(chunk, "关闭", W / 2f, closeCy,
                Mathf.Min(320f, iw), 42f, true, 17f,
                () => { CloseOverlay(); ClickHaptic(); });
        else
            NavyBtn(chunk, "关闭", W / 2f, closeCy,
                Mathf.Min(320f, iw), 42f, true, 17f,
                () => { CloseOverlay(); ClickHaptic(); });
        selectPage();
        // 整页建完才换入同步登记（见 settingsSyncActions）
        settingsSyncActions = syncs;
    }

    // 换按钮风格：设置面板分帧重建（旧面板留顶可点，见
    // BuildOverlay），首页/牌桌后景随后逐段分帧刷新。
    // 原先点按当帧同步重建设置+首页/牌桌（54/47ms 冻帧）。
    // 连点换回原风格走 BuildOverlay 的恢复路径直接取消；
    // 点已选风格不做无谓重建
    private void RequestStyleChange(string sid)
    {
        if (sid == btnStyle) return;
        long styleT0 = FrameLogEnabled ? NowTick() : 0;
        segHideMs = segShowMs = segSyncMs = segFadeMs = -1f;
        segPath = "分帧重建";
        // 记住当前可见页：新风格缓存命中时与它交叉过渡；
        // 未命中时 BuildOverlay 旧页留顶分帧建、建完过渡
        OverlayCache curCache;
        styleFadeFrom = overlayCaches.TryGetValue(overlay,
            out curCache) ? curCache : null;
        btnStyle = sid;
        SaveSettings();
        // 取消上一轮后景队列与其半成品新静态层
        styleBehindSteps = null;
        if (styleHomeNewStatic != null)
        {
            Destroy(styleHomeNewStatic.gameObject);
            styleHomeNewStatic = null;
        }
        long styleT1 = FrameLogEnabled ? NowTick() : 0;
        deferOverlayBuild = true;
        BuildOverlay();
        deferOverlayBuild = false;
        styleFadeFrom = null;
        styleBehindSteps = StyleBehindSteps(state);
        if (FrameLogEnabled)
            RunLog(LOG_OVERLAY_BUILD, "切主题分段 路径="
                + segPath + " 保存="
                + F1(TickMs(styleT0, styleT1)) + "ms 藏页="
                + F1(segHideMs) + "ms 显新页="
                + F1(segShowMs) + "ms 同步控件="
                + F1(segSyncMs) + "ms 过渡首帧="
                + F1(segFadeMs) + "ms 总="
                + F1(TickMs(styleT0, NowTick())) + "ms");
    }

    // 后景分帧：UpdateOverlayAnim 在浮层内容建完后每帧推
    // 一步；切状态（进对局/回首页）即取消，半成品不留
    private System.Collections.IEnumerator StyleBehindSteps(
        string fromState)
    {
        if (fromState == "home")
        {
            if (homeStaticLayer == null
                || homeStaticSig == HomeStaticSig())
                yield break;
            Transform oldStatic = homeStaticLayer;
            var newStatic = MakeLayer(homeLayer, "HomeStatic");
            newStatic.SetSiblingIndex(
                oldStatic.GetSiblingIndex());
            styleHomeNewStatic = newStatic;
            var steps = BuildHomeStaticSteps(newStatic);
            while (steps.MoveNext())
            {
                if (state != "home"
                    || styleHomeNewStatic != newStatic)
                {
                    if (styleHomeNewStatic == newStatic)
                    {
                        Destroy(newStatic.gameObject);
                        styleHomeNewStatic = null;
                    }
                    yield break;
                }
                yield return null;
            }
            if (state != "home"
                || styleHomeNewStatic != newStatic)
            {
                if (styleHomeNewStatic == newStatic)
                {
                    Destroy(newStatic.gameObject);
                    styleHomeNewStatic = null;
                }
                yield break;
            }
            homeStaticLayer = newStatic;
            homeStaticSig = HomeStaticSig();
            styleHomeNewStatic = null;
            oldStatic.gameObject.SetActive(false);
            Destroy(oldStatic.gameObject);
            // 右上钮由 EnsureHomeTopButtons 按新签名补挂
            // （已独立子画布，补挂只重排本层）
        }
        else if (fromState == "table")
        {
            // 与 RefreshTable 同序逐段：每段签名守卫，只重建
            // 风格真变的段；期间正常出牌刷新先跑则本队列
            // 后续步自动变空转
            var actions = new Action[]
            {
                RefreshFrameSection,
                RefreshBroadcastSection,
                () => RefreshStaticSection(2, StaticTopSig(),
                    staticTopLayer, BuildStaticTop),
                () => RefreshBadgeSection(BadgeSeatOrder[0],
                    SeatCenter(BadgeSeatOrder[0]), false),
                () => RefreshBadgeSection(BadgeSeatOrder[1],
                    SeatCenter(BadgeSeatOrder[1]), false),
                () => RefreshBadgeSection(BadgeSeatOrder[2],
                    SeatCenter(BadgeSeatOrder[2]), false),
                () => RefreshPlayedSection(0),
                () => RefreshPlayedSection(1),
                () => RefreshPlayedSection(2),
                () => RefreshPlayedSection(3),
                () => RefreshStaticSection(11, StaticBottomSig(),
                    staticBottomLayer, BuildStaticBottom),
                () => RefreshBadgeSection(0,
                    new Vector2(safeM + 59f, SafeH - 23f), true),
                RefreshSuitSection,
                RefreshBottomBtnSection,
                ApplySuitAlpha,
                RefreshHand,
                RefreshAction,
                RefreshClock,
                RefreshBubbles,
                RefreshFirstMark,
            };
            foreach (var action in actions)
            {
                if (state != "table") yield break;
                action();
                yield return null;
            }
        }
    }

    // 设置开关行：状态原地翻转（轨道色/圆钮位），点击
    // 不再整页重建；返回同步委托供缓存命中时按当前
    // 设置值刷新（getValue 为设置字段读取器）
    private Action SettingToggle(Transform parent, float cx, float cy,
        float w, string title, string sub, string icon, bool value,
        Action<bool> onChange, Func<bool> getValue)
    {
        bool cur = value;
        GlassRow(parent, cx, cy, w, 52f);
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
        var knobShadow = PanelIn(go.transform, cur ? 10f : -10f, 1f,
            27f, 27f, new Color(0f, 0f, 0f, 0.25f), true, 13.5f);
        knobShadow.sprite = circleSprite;
        var knob = PanelIn(go.transform, cur ? 10f : -10f, 0, 27f, 27f,
            Color.white, true, 13.5f);
        knob.sprite = circleSprite;
        Action apply = () =>
        {
            if (img == null || knob == null
                || knobShadow == null) return;
            SetGraphicColor(img, cur
                ? (btnStyle == "esport"
                    ? new Color(0.05f, 0.45f, 0.95f) : Gold)
                : new Color(0.45f, 0.48f, 0.55f, 0.55f));
            SetRectIn(knobShadow.rectTransform,
                cur ? 10f : -10f, 1f, 27f, 27f);
            SetRectIn(knob.rectTransform,
                cur ? 10f : -10f, 0, 27f, 27f);
        };
        apply();
        Action flip = () =>
        {
            cur = !cur;
            onChange(cur);
            ClickHaptic();
            if (title == "震动反馈" && cur) SndHaptic(60);
            apply(); // 原地刷新，不整页重建
        };
        // 整行可点（照 Godot _add_btn 整行 rect）
        HitButton(parent, cx, cy, w, 52f, flip);
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        btn.onClick.AddListener(() => flip());
        return () => { cur = getValue(); apply(); };
    }

    private Slider BuildSlider(Transform parent, float cx, float cy,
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
        fillImg.color = btnStyle == "esport"
            ? new Color(0.30f, 0.55f, 1.0f) : Gold;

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
        slider.onValueChanged.AddListener(v =>
        {
            float snapped = Mathf.Clamp(Mathf.Round(v / 5f) * 5f,
                min, max);
            if (Mathf.Abs(slider.value - snapped) > 0.01f)
                slider.value = snapped;
            onChange(snapped);
        });
        return slider; // 供设置页同步委托原地设值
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
    private static List<RuleSection> rulesSectionsCache;
    private static List<RuleSection> RulesSections()
    {
        // 平台运行期不变，整表只建一次（原每次打开重分配
        // 9 章对象+全部字符串数组）
        if (rulesSectionsCache != null) return rulesSectionsCache;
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
        rulesSectionsCache = sections;
        return sections;
    }

    private System.Collections.IEnumerator BuildRulesSteps()
    {
        // 字形预热一块（见 PrewarmGlyphs）
        var preSecs = RulesSections();
        var preBody = new System.Text.StringBuilder();
        var preTitle = new System.Text.StringBuilder();
        foreach (var s in preSecs)
        {
            preTitle.Append(s.Title);
            foreach (string ln in s.Lines) preBody.Append(ln);
        }
        foreach (var _ in PrewarmGlyphsSteps(
            preBody.ToString(), 15f, fontOverlay))
            yield return null;
        PrewarmGlyphs(preTitle.ToString(), 18f, fontOverlay);
        PrewarmGlyphs("掼蛋规则", 24f, fontOverlay);
        PrewarmGlyphs("知道了", 17f, fontOverlay);
        PrewarmGlyphs("◆", 9f, fontOverlay);
        PrewarmGlyphs("◆", 10f, fontOverlay); // 标题头菱形（原漏）
        yield return null; // 字形预热一块
        // 变暗遮罩已在 BuildOverlay 建于缩放根之外
        // 双风格同步设置/许可：透明玻璃框（遮罩 GlassDimAlpha、
        // 芯 GlassCoreAlpha、阴影 0.30），每章一卡 StyleCard
        // （国风玉绿圆角金边 / 电竞深蓝斜切霓虹边）
        float pw = Mathf.Min(720f, W - 48f);
        float ph = SafeH - 36f;
        float panelLeft = W / 2f - pw / 2f;
        float panelTop = SafeH / 2f - ph / 2f;
        bool esport = btnStyle == "esport";
        Color bodyC = esport ? new Color(0.88f, 0.97f, 1.0f)
            : Cream;
        var groups = pendingChunkGroups;
        Transform chunk;
        chunk = OverlayChunk(overlayRoot.transform, groups, true,
            OverlayAlphaNow());
        if (!settingsPanelBuilt)
        {
            ExtrasShadow(chunk, W / 2f, SafeH / 2f, pw, ph, 14f,
                8f, 0.30f);
            GlassPanel(chunk, W / 2f, SafeH / 2f, pw, ph);
        }
        settingsPanelBuilt = false;
        // 面板区透明挡板：点面板内不关闭
        Panel(chunk, W / 2f, SafeH / 2f, pw, ph,
            new Color(0f, 0f, 0f, 0f), true, true, 14f);
        yield return null; // 玻璃框+挡板一块
        chunk = OverlayChunk(overlayRoot.transform, groups, false,
            OverlayAlphaNow());
        PanelHeader(panelLeft, panelTop, pw, "掼蛋规则", chunk);
        yield return null; // 标题一块

        var sections = RulesSections();
        // 卡宽 pw-48（左右各留 24）；正文菱形卡左+20、
        // 文字卡左+37、右留 20，折行宽 pw-105
        float wrapW = pw - 105f;
        // 折行只算一次：原先量高一遍、建字又一遍，首次打开
        // 规则页重复折行分配（日志首次 47+75ms 的一部分）
        var wrapped = new List<List<List<string>>>();
        var secHeights = new List<float>();
        float contentH = 8f;
        for (int wi = 0; wi < sections.Count; wi++)
        {
            var sec = sections[wi];
            var secLines = new List<List<string>>();
            // 卡内：节头中心卡顶+24、正文首行卡顶+52、
            // 行高 21、段距 3、末行底到卡底约 16
            float secH = 52f + (sec.Title=="牌型" ? 80f : 0f);
            foreach (string line in sec.Lines)
            {
                var wl = WrapLines(line, 15f, wrapW);
                secLines.Add(wl);
                secH += wl.Count * 21f + 3f;
            }
            wrapped.Add(secLines);
            secHeights.Add(secH);
            contentH += secH + 12f;
            // 折行纯脚本无图形，3 章一帧（原每章一帧白等）
            if (wi % 3 == 2) yield return null;
        }
        float viewTop = panelTop + 50f;
        float viewH = ph - 120f;
        Transform content = MakeScrollView(overlayRoot.transform, W / 2f,
            viewTop + viewH / 2f, pw - 24f, viewH, contentH);
        yield return null; // 滚动视口一块
        float cardLeft = panelLeft + 24f;
        float y = H / 2f - contentH / 2f + 8f;
        for (int si = 0; si < sections.Count; si++)
        {
            var sec = sections[si];
            float secH = secHeights[si];
            chunk = OverlayChunk(content, groups, false,
                OverlayAlphaNow());
            // 每章一卡（双风格，见 StyleCard）
            StyleCard(chunk, W / 2f, y + secH / 2f, pw - 48f, secH);
            // 章图标圈 r15 + 章名18（同许可页节头参数）
            float icx = cardLeft + 28f;
            float icy = y + 24f;
            var ring = Panel(chunk, icx, icy, 30f, 30f,
                WithA(esport ? Neon : Gold, 0.5f),
                true, false, 15f);
            ring.sprite = circleSprite;
            var fill = Panel(chunk, icx, icy, 28f, 28f,
                esport ? EsportCore
                    : new Color(0.03f, 0.20f, 0.15f),
                true, false, 14f);
            fill.sprite = circleSprite;
            var holder = new GameObject("RuleIcon",
                typeof(RectTransform));
            holder.transform.SetParent(chunk, false);
            Place(holder, icx, icy, 15f, 15f);
            IconIn(holder.transform, sec.Icon, 0, 0, 15f,
                AccentText());
            GlassText(LabelLeft(chunk, sec.Title, 18f,
                AccentText(), cardLeft + 52f, icy));
            float lineY = y + 52f;
            if(sec.Title=="牌型"){
                string[] examples={"三连对","钢板","同花顺"};
                string[] ranks={"445566","777888","34567"};
                string[] suits={"♠♥♣♦♠♥","♠♥♣♠♥♣","♥♥♥♥♥"};
                for(int ex=0;ex<3;ex++){
                    float mid=W/2f+(ex-1)*(pw-78)/3;
                    Label(chunk,examples[ex],13,AccentText(),mid,lineY+3,130,19);
                    for(int n=0;n<ranks[ex].Length;n++){
                        var card=CardView(chunk,new Card(ranks[ex][n].ToString(),suits[ex][n].ToString()),
                            mid+(n-(ranks[ex].Length-1)*.5f)*25f,lineY+39,30,false,false,null,false,true);
                        card.GetComponent<Image>().raycastTarget=false;
                    }
                    yield return null;
                }
                lineY+=80;
            }
            yield return null; // 章卡+章头一块
            // 正文每 2 行一块子画布：整章一块时末章连带已建
            // 内容整层重排 39+44ms，现每块只重排本块 4 个标签
            int lineInChunk = 0;
            chunk = null;
            foreach (var wl in wrapped[si])
            {
                foreach (string ln in wl)
                {
                    if (chunk == null)
                        chunk = OverlayChunk(content, groups,
                            false, OverlayAlphaNow());
                    LabelLeft(chunk, "◆", 9f,
                        esport ? Neon : Gold,
                        cardLeft + 20f, lineY);
                    LabelLeft(chunk, ln, 15f, WithA(bodyC, 0.92f),
                        cardLeft + 37f, lineY);
                    lineY += 21f;
                    if (++lineInChunk >= 2)
                    {
                        lineInChunk = 0;
                        chunk = null;
                        yield return null; // 正文 2 行一块
                    }
                }
                lineY += 3f;
            }
            y += secH + 12f;
            if (chunk != null) yield return null; // 章尾余行一块
        }

        float btnW = 108f + MeasureText("知道了", 17f);
        chunk = OverlayChunk(overlayRoot.transform, groups, true,
            OverlayAlphaNow());
        // 关闭钮双风格（同设置/许可口径）
        if (esport)
            ExtrasBtn(chunk, "知道了", W / 2f,
                panelTop + ph - 39f, btnW, 46f, true, 17f,
                () => { CloseOverlay(); ClickHaptic(); });
        else
            NavyBtn(chunk, "知道了", W / 2f,
                panelTop + ph - 39f, btnW, 46f, true, 17f,
                () => { CloseOverlay(); ClickHaptic(); });
    }

    private float fxPanelAge = -1f, fxPanelHeight;
    private Image nextGlow;
    private Transform fxCup;
    private Vector3 fxCupScale;
    private void UpdateFxPanel(float dt)
    {
        if (fxPanelAge < 0f || settlementSeg == null) return;
        fxPanelAge += dt;
        float u = FxCurve(fxPanelAge/.64f,.2f,.9f,.3f,1.12f);
        float a = Mathf.Clamp01(u/.68f);
        float size = u < .68f ? .82f+.215f*a : 1.035f-.035f*(u-.68f)/.32f;
        settlementSeg.localScale = new Vector3(size,size,1f);
        ((RectTransform)settlementSeg).anchoredPosition = new Vector2(0,-.12f*fxPanelHeight*(1f-a));
        settlementGroup.alpha = a;
        if (fxCup != null)
        {
            float v = FxCurve((fxPanelAge-.12f)/.72f,.2f,.9f,.3f,1.3f);
            float k = (v-.55f)/.45f;
            fxCup.localScale = fxCupScale * (v < .55f ? .4f+.82f*v/.55f : 1.22f-.22f*k);
            fxCup.localRotation = Quaternion.Euler(0,0,v < .55f ? 14f-20f*v/.55f : -6f+6f*k);
        }
        if (fxPanelAge >= .84f) fxPanelAge = -1f;
    }

    private Graphic SettlementHeading(Transform parent,string title,float x,float y,float size,float maxWidth)
    {
        if (title == "我方获胜" || title == "对方获胜")
        {
            float width = Mathf.Min(size*5.57f,maxWidth);
            var art = Panel(parent,x,y,width,width*210f/624f,Color.white,false);
            art.sprite = FxTex(title == "我方获胜" ? "won3" : "lost3");
            return art;
        }
        size *= Mathf.Min(1f,maxWidth/Mathf.Max(1f,MeasureText(title,size)));
        var label = Label(parent,title,size,AccentText(),x,y,maxWidth,size*1.45f);
        label.fontStyle = FontStyle.Bold;
        var stroke = label.gameObject.AddComponent<Outline>();
        stroke.effectColor = btnStyle=="esport" ? EsportCore : new Color(.29f,.12f,.01f,.95f);
        stroke.effectDistance = new Vector2(1,-1)*(.04f*size/TextBaseScale(size));
        return label;
    }

    private void SettlementTile(float x, float y, float w, float h, bool highlight, bool badge = false)
    {
        bool esports = btnStyle == "esport";
        Color edge = esports ? Neon : Gold;
        Color fill = esports
            ? (highlight ? new Color(.055f,.22f,.34f) : new Color(.075f,.105f,.215f))
            : (highlight ? new Color(.21f,.255f,.125f) : new Color(.025f,.185f,.155f));
        float r = esports ? 8f : (badge ? h/2f : 9f);
        var line = Panel(settlementSeg,x,y,w,h,WithA(edge,highlight ? .95f : .40f),true,false,r);
        var core = Panel(settlementSeg,x,y,w-3f,h-3f,fill,true,false,r-1.5f);
        if (esports)
        {
            line.sprite = CutGradSprite(Color.white,Color.white,r);
            core.sprite = CutGradSprite(Color.white,Color.white,r-1.5f);
            line.type = core.type = Image.Type.Sliced;
        }
    }

    private void DrawPodium(float pw,float y)
    {
        string[] places = {"头游","二游","三游","末游"};
        float step = (pw-44f)/4f;
        for (int i=0;i<4;i++)
        {
            int seat = finished[i];
            if (seat<0 || seat>3) continue;
            float x=W/2f+(i-1.5f)*step;
            SettlementTile(x,y,step-9f,53f,i==0);
            Color medal=i==0 ? (btnStyle=="esport"?Neon:Gold) : i==1 ? new Color(.8f,.88f,.96f)
                : i==2 ? new Color(.94f,.63f,.38f) : new Color(.54f,.65f,.7f);
            Panel(settlementSeg,x,y-25,step*.48f,3f,medal,true,false,1.5f);
            Label(settlementSeg,places[i]+" · "+(seat%2==0?"我方":"对方"),14f,
                i==0 ? AccentText() : (btnStyle=="esport" ? new Color(.74f,.83f,.98f) : new Color(.78f,.9f,.81f)),x,y-11,step-15,20);
            Label(settlementSeg,TruncateToWidth(names[seat],17f,step-26),17f,Cream,x,y+10,step-16,23);
        }
    }

    private string RestartHint()
    {
        return netRole == "guest" && !LanIsRoomHost()
            ? "等待房主重新开赛。" : "点击「重新开赛」从打 2 开始。";
    }

    private void ShowSettlement()
    {
        SetPeek(false); // 结算弹窗下不能残留 peek 透明/隐藏
        phase = "settlement";
        HideOverlayCaches();
        HideRoomPage();
        HideReturnConfirm();
        lanEmoteOpen = false;
        lanSpectatorOpen = false;
        HideEmotePanel();
        HideSpectatorPanel();
        Clear(overlayLayer);
        EnsureSettlementSkeleton();
        string sig = btnStyle + "|" + W + "|" + SafeH + "|"
            + settlementTitle + "|" + settlementText + "|"
            + netRole + "|" + LanIsRoomHost() + "|" + mode
            + "|" + matchOver + "|" + fxLevelNote;
        if (settlementSig != sig)
        {
            settlementSig = sig;
            Clear(settlementSeg);
            float pw = Mathf.Min(880f, W-32f, Mathf.Max(520f,W*.78f));
            bool podium = finished.Count == 4 && SafeH >= 320f && pw>=490f;
            var lines = new List<string>();
            string body = settlementText;
            int rankBreak = body.LastIndexOf('\n');
            if (podium && rankBreak >= 0 && body.Substring(rankBreak+1).StartsWith("头游 "))
                body = body.Substring(0,rankBreak);
            foreach (string para in body.Split('\n'))
                if (para.Trim()!="") lines.AddRange(WrapLines(para,16f,pw-96f));
            float fixedH = podium ? 217f : 155f;
            float textH = Mathf.Clamp(lines.Count*25f,25f,Mathf.Max(25f,SafeH-fixedH-24f));
            float ph = fixedH+textH, cy=SafeH/2f, panelTop=cy-ph/2f;
            fxPanelHeight=ph;
            bool esports = btnStyle == "esport";
            InfoPanelAt(settlementSeg,W/2f,cy,pw,ph);
            bool lost=settlementTitle=="对方获胜";
            if(lost) Panel(settlementSeg,W/2f,cy,pw-6,ph-6,new Color(.07f,.12f,.21f,.78f),true,false,12);
            string title=settlementTitle!=""?settlementTitle:"本局结束";
            float titleSize = matchOver ? 35f : 48f;
            float titleW = Mathf.Min(pw-112,MeasureText(title,titleSize));
            bool levelBadge = !matchOver && mode!="quick" && fxLevelNote!="" && pw>650f;
            float headingX = W/2f - (levelBadge ? 103f : 0f);
            float cupX=headingX-titleW/2f-20f;
            if (levelBadge)
            {
                float bx=headingX+titleW/2+153f;
                SettlementTile(bx,panelTop+43,191f,34f,true,true);
                float badgeSize=Mathf.Min(17f,17f*174f/Mathf.Max(1f,MeasureText(fxLevelNote,17f)));
                Label(settlementSeg,fxLevelNote,badgeSize,AccentText(),bx,panelTop+43,181,27);
            }
            var halo=Panel(settlementSeg,cupX,panelTop+43,108,108,WithA(lost?new Color(.52f,.69f,.9f):(esports ? Neon : Gold),lost?.25f:.55f),false);
            halo.sprite=softSprite;
            var cup=Panel(settlementSeg,cupX,panelTop+43,62,62,Color.white,false);
            cup.sprite=FxTex("cup3");
            if(lost)cup.color=new Color(.62f,.74f,.86f);
            fxCup=cup.transform;
            fxCupScale=fxCup.localScale;
            SettlementHeading(settlementSeg,title,headingX+32f,panelTop+42,titleSize,pw-105);
            Color titleC=AccentText(),bodyC=esports ? new Color(.88f,.97f,1f) : Cream;
            float ty=panelTop+74;
            if (podium) DrawPodium(pw,ty+textH+32);
            float contentH = lines.Count * 25f;
            Transform content = MakeScrollView(settlementSeg, W / 2f,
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
                var up = Panel(settlementSeg, sx, sy - 7.5f, 10f, 7f,
                    WithA(titleC, 0.7f), false);
                up.sprite = DiamondSprite();
                var down = Panel(settlementSeg, sx, sy + 7.5f, 10f, 7f,
                    WithA(titleC, 0.7f), false);
                down.sprite = DiamondSprite();
            }
            float by = panelTop + ph - 42f;
            nextGlow=null;
            if(netRole!="guest" || LanIsRoomHost()){
                float bwGlow=Mathf.Min(210f,(pw-88f)/2f);
                nextGlow=Panel(settlementSeg,W/2f-bwGlow/2-8,by,bwGlow+12,60,
                    WithA(esports ? Neon : Gold,.18f),true,false,14);
            }
            if (netRole == "guest" && !LanIsRoomHost())
            {
                if (mode == "quick")
                {
                    float gbw = MeasureText("回到首页", 20f) + 104f;
                    Btn(settlementSeg, "回到首页", W / 2f, by, gbw, 50f,
                        true, 20f, () => { ClickHaptic(); GoHome(); });
                }
                else
                {
                    // 客人等待房主时也能退出房间（双钮等宽居中）
                    float bw = Mathf.Min(210f, (pw - 72f - 16f) / 2f);
                    Btn(settlementSeg, matchOver ? "等待房主重新开赛" : "等待房主开始下一局",
                        W / 2f - bw / 2f - 8f, by, bw, 50f, true, 20f,
                        () => { ClickHaptic(); NextRound(); });
                    Btn(settlementSeg, "退出房间",
                        W / 2f + bw / 2f + 8f, by, bw, 50f, false, 20f,
                        () => { ClickHaptic(); GoHome(); });
                }
            }
            else if (mode == "quick")
            {
                float bw = Mathf.Min(210f, (pw - 72f - 16f) / 2f);
                Btn(settlementSeg, "再来一局", W / 2f - bw / 2f - 8f, by,
                    bw, 50f, true, 20f,
                    () => { ClickHaptic(); PlayAgainQuick(); });
                Btn(settlementSeg, "回到首页", W / 2f + bw / 2f + 8f, by,
                    bw, 50f, false, 20f,
                    () => { ClickHaptic(); GoHome(); });
            }
            else
            {
                // 完整模式双钮等宽居中：左下一局/重新开赛，
                // 右联机退出房间、单机回到首页（GoHome 内
                // LanInterceptGoHome 处理房主解散/客人离开）
                string label = matchOver ? "重新开赛" : "下一局";
                string exitLabel = netRole != "none"
                    ? "退出房间" : "回到首页";
                float bw = Mathf.Min(210f, (pw - 72f - 16f) / 2f);
                Btn(settlementSeg, label, W / 2f - bw / 2f - 8f, by,
                    bw, 50f, true, 20f,
                    () => { ClickHaptic(); NextRound(); });
                Btn(settlementSeg, exitLabel, W / 2f + bw / 2f + 8f, by,
                    bw, 50f, false, 20f,
                    () => { ClickHaptic(); GoHome(); });
            }
        }
        settlementCache.transform.SetAsLastSibling();
        SetSkeletonVisible(settlementCache, settlementGroup,
            settlementRay, settlementDim, true);
        if (!settlementShown) fxPanelAge = 0f;
        settlementShown = true;
        UpdateFxPanel(0f);
        if (!settlementFxStarted) ShowSettlementFx();
        settlementFxStarted = false;
        overlayDim = settlementDim;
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
        if (demoRoot != null) { CloseDemo(); return; }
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
                GoHome();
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

    // 回首页分帧显推进：一帧一层，点按不受影响
    // (背景+静态按钮首帧已可点)
    private void UpdateHomeReveal()
    {
        if (homeRevealStep < 0) return;
        if (state != "home") { homeRevealStep = -1; return; }
        switch (homeRevealStep)
        {
            case 0:
                if (extrasSnowLayer != null)
                    SetActiveIfChanged(
                        extrasSnowLayer.gameObject, true);
                break;
            case 1:
                if (extrasParticleLayer != null)
                    SetActiveIfChanged(
                        extrasParticleLayer.gameObject, true);
                break;
            default:
                foreach (var rt in floatCards)
                    if (rt != null)
                        SetActiveIfChanged(rt.gameObject, true);
                homeRevealStep = -1;
                return;
        }
        homeRevealStep++;
    }

    private Image activeRing;
    private void TickTurnRing()
    {
        var ring=state=="table" && (phase=="my" || phase=="ai") &&
            currentSeat>=0 && currentSeat<4 && badgeViews[currentSeat]!=null
            ? badgeViews[currentSeat].AvatarRing : null;
        if(activeRing!=ring){
            if(activeRing!=null)activeRing.transform.localScale=Vector3.one;
            activeRing=ring;
        }
        if(ring!=null){
            float k=perfMode==1 || autoLow || overlay!="" ? 1f : 1.035f+.035f*Mathf.Sin(time*4f);
            ring.transform.localScale=new Vector3(k,k,1);
        }
    }
    private void Update()
    {
        if(state=="home")FitHomeArt();
        TickTurnRing();
        if (pendingDealStart)
        {
            pendingDealStart = false;
            if (state == "table") StartRound(true);
        }
        if (settingsSavePending
            && Time.realtimeSinceStartup >= settingsSaveAt)
            FlushSettingsSave();
        FrameLogTick();
        PerformanceTick(Time.unscaledDeltaTime);
        if (demoRoot != null)
        {
            if (state!="home" || overlay!="settings" || overlayClosing || netRole!="none"
                || Screen.width!=lastScreenW || Screen.height!=lastScreenH || updateShow || announceShow)
                CloseDemo();
            else if (fxT>=0f) UpdateFx(Time.deltaTime);
        }
        float dt = Time.deltaTime;
        time += dt;
        long segAiT = SegBegin();
        RunDeferredAiDecide(); // AI 决策后台算、主线程轮询落定（第三批）
        SegEnd(ref segAi, segAiT);
        HandleAndroidBack();
        long segSnapT = SegBegin();
        LanUpdate(dt);
        SegEnd(ref segSnap, segSnapT);
        UpdateOverlayAnim(dt);
        UpdateHomeReveal();
        long segInputT = SegBegin();
        InputUpdate();
        SegEnd(ref segInput, segInputT);

        // 屏幕尺寸/安全区变化（左右横屏翻转）→ 重算并重排
        if (Screen.width != lastScreenW || Screen.height != lastScreenH ||
            Screen.safeArea != lastSafeArea)
        {
            ApplyOrientation(); // 翻转后重申双向允许，防单边卡住
            ApplyCanvasMatch(); // 全屏/窗口比例变化防裁切
            ComputeSafe();
            RunLog(LOG_LAYOUT, "屏幕/安全区变化 " + Screen.width
                + "x" + Screen.height + " safeM="
                + safeM.ToString("0") + " safeB="
                + safeB.ToString("0"));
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
                else if (phase == "settlement"
                    && settlementShown)
                    ShowSettlement();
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
                // 静止期不每帧重设，避免标脏重建
                if (!(age >= 0.35f && toastUntil - time > 0.3f &&
                    toastSettled))
                {
                toastSettled = age >= 0.35f &&
                    toastUntil - time > 0.3f;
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
            for (int seat = 0; seat < 4; seat++)
                for (int i = 0; i < thinkingDots[seat].Count; i++)
                {
                    if (thinkingDots[seat][i] == null) continue;
                    float a = 0.35f + 0.65f *
                        Mathf.Abs(Mathf.Sin(time * 7f - (i % 3) * 1.05f));
                    thinkingDots[seat][i].color = WithA(GoldLight, a);
                }
            float lowPulse = 0.6f + 0.4f * Mathf.Sin(time * 5.7f);
            for (int seat = 0; seat < 4; seat++)
                foreach (var halo in lowHalos[seat])
                {
                    if (halo == null) continue;
                    halo.transform.localScale =
                        new Vector3(lowPulse, lowPulse, 1f);
                }
        }
        UpdateFirstMarkAnim();

        if (lanSound != null)
            lanSound.PredecodeAllowed =
                state == "home" && overlay == ""
                && launchDone && homeEnterT >= 1f
                && styleFadeT < 0f;
        bool extrasStop = UpdateExtras(dt);
        // 预建异常不能连带冻结首页动画/点按：隔离并停预建
        try { PrewarmTick(dt); }
        catch (System.Exception ex)
        {
            prewarmStep = 99;
            RunLog(LOG_OVERLAY_BUILD, "首页预建异常停用 "
                + ex.GetType().Name);
        }
        if (extrasStop) return;
        if (state == "home") return;
        if (state != "table") return;

        // 特效（时长 1.15，照 Godot fx_t）
        UpdateDrops(dt);
        if (fxT >= 0f) UpdateFx(dt);
        if (settlementShown){
            UpdateFxPanel(dt);
            if(nextGlow!=null && perfMode!=1 && !autoLow)
                nextGlow.color=WithA(btnStyle=="esport"?Neon:Gold,.19f+.11f*Mathf.Sin(time*3.5f));
        }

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
                    ClearFxLayerKeepSparks();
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
                // 语音提前报完（估算偏长/中途关语音）就提前出，
                // 不傻等估算时长；只在语音主导等待时查队列。
                if (aiVoiceGoverned && aiTimer > 0.12f
                    && lanSound != null
                    && lanSound.VoiceRemainingSeconds() <= 0.03f)
                    aiTimer = 0.02f;
                aiTimer -= dt;
                if (aiTimer <= 0f && aiHasPending)
                {
                    // 语音主导的等待到期复查：估算偏短/等待期间
                    // 又入队了新台词时继续等，真正报完留 0.1 秒
                    // 再出；到 6.5 秒上限或语音已关直接放行。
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
                    MarkGestureSoft(G_AI);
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
                     || overlay == "lanReturn"
                     || (overlay == "lan"
                         && lanLobbyPinnedInGame)))
                    settleDelay = 0.05f; // 等浮层关闭再弹结算
                else if (settleDelay <= 0f)
                {
                    settleDelay = -1f;
                    ShowSettlement();
                }
                break;
        }
    }

    // 发牌动画（扇形展开版）：36 张牌背 0–1.14s
    // 绕扇轴展开成 ±78° 大扇面，波纹停留到 1.75s，每 52ms
    // 从扇面左到右逐张剥落（己→右→对→左轮转）飞行 720ms，
    // 末张 4.29s 落定；己方牌面随落牌每 3 张分组翻出滑入
    // 手牌位；级牌提示 4.35、首出徽章 4.42，总长 4.90s
    // 不可跳过。全部预建对象原地更新，零分配。
    private static readonly int[] DealSeatOrder = { 0, 3, 2, 1 };
    private void UpdateDealing(float dt)
    {
        float prevT = dealT;
        dealT += dt;
        if (dt > 0f && dealStaticStep >= 0) RefreshStatic();
        if (dt > 0f) DealSounds(prevT, dealT);
        float t = dealT;
        // 己方牌面换图分帧：展开期每帧 9 张，剥落前换完
        if (dealMyResetIdx >= 0 && dt > 0f)
        {
            float rcw = CardW();
            int end = Mathf.Min(Hand.Count,
                dealMyResetIdx + 9);
            for (; dealMyResetIdx < end; dealMyResetIdx++)
            {
                int idx = dealMyResetIdx;
                if (idx < dealMyResetReuse
                    && idx < dealMyPool.Count)
                    ResetDealMyCard(dealMyPool[idx],
                        dealMyPoolRts[idx],
                        dealMyPoolRaws[idx], Hand[idx], rcw);
            }
            if (dealMyResetIdx >= Hand.Count)
                dealMyResetIdx = -1;
        }
        int landedTotal = 0;
        if (dealFan.Count > 0 &&
            (dealCacheSafeM != safeM || dealCacheSafeB != safeB))
            BuildFanCache();

        // 扇面 36 张：展开/停留/剥落/落定
        for (int i = 0; i < dealFan.Count; i++)
        {
            int seat = DealSeatOrder[i % 4];
            float flyStart = FanHoldUntil + i * FanPeelStep;
            float landAt = flyStart + FanFlyDur;
            if (t >= landAt) landedTotal++;
            if (t > landAt + 0.27f) continue; // 已落定不再重设
            Vector2 pos;
            float rot, scale, alpha = 1f;
            if (t < flyStart)
            {
                // 扇面激活按展开延迟分帧：首帧只中心几张，
                // 36 张同帧激活是首帧渲染主源之一
                float actDelay = Mathf.Abs(
                    i - (FanCount - 1) / 2f) * 0.011f;
                if (t + 0.004f < actDelay) continue;
                FanPose(i, t, out pos, out rot, out scale);
            }
            else
            {
                if (i < dealFanLifted.Count && !dealFanLifted[i])
                {
                    dealFanLifted[i] = true;
                    dealFan[i].SetAsLastSibling();
                }
                if (t < landAt)
                {
                    // 轨迹预计算缓存，每帧只插值；飞行缓动改
                    // EaseInOut（峰值速度 1.5 倍均速，原
                    // Smootherstep 1.875 倍，中段窜、两头顿）
                    float q = (t - flyStart) / FanFlyDur;
                    float e = EaseInOut(q);
                    pos = CubicBezier(dealFanFrom[i], dealFanP1[i],
                        dealFanP2[i], dealFanLand[i], e);
                    rot = LerpAngleDeg(dealFanFromRot[i],
                        dealFanLandRot[i], e)
                        + Mathf.Sin(q * Mathf.PI) * dealFanBend[i];
                    scale = 1f + Mathf.Sin(q * Mathf.PI) * 0.15f;
                }
                else
                {
                    pos = dealFanLand[i];
                    rot = dealFanLandRot[i];
                    float settle = t - landAt;
                    scale = 1f + (settle < 0.26f
                        ? Mathf.Sin(settle / 0.26f * Mathf.PI)
                            * 0.07f : 0f);
                    // 己方落牌与牌面翻出交叉淡出
                    if (seat == 0)
                        alpha = 1f - Mathf.Clamp01(settle / 0.25f);
                }
            }
            SetDealCard(dealFan[i],
                i < dealFanGroups.Count ? dealFanGroups[i] : null,
                pos, rot, scale, alpha);
        }

        // 己方牌面：每张落牌翻出 3 张，滑入最终手牌位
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
            for (int index = 0; index < hand.Count
                && index < dealMyCards.Count; index++)
            {
                if (index < dealMyDone.Count && dealMyDone[index])
                    continue;
                int group = index / 3;
                float start = FanHoldUntil + group * 4 * FanPeelStep
                    + FanFlyDur;
                if (t < start) continue;
                // 己方第 group 张落牌即扇面第 group*4 张，取缓存
                float landRot = dealFanLandRot[group * 4];
                Vector2 land = dealFanLand[group * 4];
                var from = land + new Vector2(
                    (index % 3 - 1) * 18f, 0f);
                var finalPos = new Vector2(
                    x0 + index * step + cw / 2f, bottom - ch / 2f);
                float q = Mathf.Clamp01((t - start) / 0.38f);
                float e = EaseInOut(q);
                Vector2 pos = Vector2.Lerp(from, finalPos, e);
                float rot = LerpAngleDeg(landRot, 0f, e);
                float scale = Mathf.Lerp(FanCardW / cw, 1f, e);
                float alpha = Mathf.Clamp01((t - start) / 0.12f);
                SetDealCard(dealMyCards[index],
                    index < dealMyGroups.Count
                        ? dealMyGroups[index] : null,
                    pos, rot, scale, alpha);
                if (q >= 1f && index < dealMyDone.Count)
                    dealMyDone[index] = true;
            }
        }

        // 发牌中胶囊（扇面内侧，剥落开始后淡出）
        if (dealPillGroup != null)
        {
            float pillAlpha = Kf4(t, 0f, 1f, 1f, 0f,
                0f, 0.25f, FanHoldUntil, FanHoldUntil + 0.23f);
            if (Mathf.Abs(dealPillGroup.alpha - pillAlpha) > 0.001f)
                dealPillGroup.alpha = pillAlpha;
            bool show = pillAlpha > 0.003f;
            if (dealPillGroup.gameObject.activeSelf != show)
                dealPillGroup.gameObject.SetActive(show);
        }

        // 级牌提示（全部落定后浮现）
        if (dealLevelPrompt != null && dealLevelGroup != null)
        {
            float pAlpha = t < 4.35f ? 0f : Kf4(t, 0f, 1f, 1f, 0f,
                4.35f, 4.57f, 4.72f, DealTotal);
            float pScale = Kf3(t, 0.72f, 1f, 1f, 4.35f, 4.57f,
                DealTotal);
            if (Mathf.Abs(dealLevelGroup.alpha - pAlpha) > 0.001f)
                dealLevelGroup.alpha = pAlpha;
            bool show = pAlpha > 0.003f;
            if (dealLevelPrompt.gameObject.activeSelf != show)
                dealLevelPrompt.gameObject.SetActive(show);
            if (show && Mathf.Abs(dealLevelPrompt.localScale.x
                - pScale) > 0.0001f)
                dealLevelPrompt.localScale =
                    new Vector3(pScale, pScale, 1f);
            if (show && dealLevelPrompt.GetSiblingIndex()
                != dealLayer.childCount - 1)
                dealLevelPrompt.SetAsLastSibling();
        }

        // 落定手牌预备（分帧）：己方牌面末组 4.51s 落定、
        // 级牌提示 4.35-4.90 浮现停留，这段只有提示淡入
        // 淡出。4.55s 先把真实手牌视图建好并全部隐藏
        // （复用池换图/补齐，首局也只新建缺的），随后
        // 4.65/4.75/4.85 分三批激活在发牌牌面正下方并
        // 同步隐藏对应发牌牌面——同位同图同尺寸，画面
        // 逐项不变；落定帧（FinishDeal）不再新建+激活
        // 27 张手牌（原落定 30ms 主源），只剩隐藏扇面/
        // 徽章播报原地更新。理牌态开局不存在（StartRound
        // grouped=false 且发牌期拦截点按），仍守卫跳过。
        if (t >= 4.55f && !dealHandReady && !grouped &&
            Hand.Count > 0 && state == "table")
        {
            // 手牌层发牌期整层关闭（ArmDealStaticFraming）：
            // 预备分批激活前必须先开层，否则真实手牌渲染
            // 不出来、发牌牌面却逐批隐藏，手牌逐批消失
            // 落定才整排闪现（闪烁回归根因）
            SetActiveIfChanged(handLayer.gameObject, true);
            dealHandPrebuilding = true;
            RefreshHandBuild();
            dealHandPrebuilding = false;
            if (handCardViews.Count == Hand.Count)
            {
                foreach (var v in handCardViews)
                    if (v.Rt != null)
                        SetActiveIfChanged(v.Rt.gameObject,
                            false);
                dealHandShownCount = 0;
                dealHandReady = true;
            }
        }
        if (dealHandReady && dealHandShownCount <
            handCardViews.Count)
        {
            int target = t >= DealTotal - 0.05f
                ? handCardViews.Count
                : t >= 4.85f ? handCardViews.Count
                : t >= 4.75f ? handCardViews.Count * 2 / 3
                : t >= 4.65f ? handCardViews.Count / 3 : 0;
            while (dealHandShownCount < target)
            {
                int i = dealHandShownCount++;
                var v = handCardViews[i];
                if (v.Rt != null)
                    SetActiveIfChanged(v.Rt.gameObject, true);
                if (i < dealMyCards.Count &&
                    dealMyCards[i] != null)
                    SetActiveIfChanged(
                        dealMyCards[i].gameObject, false);
            }
        }

        // 落牌计数：每落 4 张更新一批（每张视觉牌 = 3 张真牌）
        int batch = landedTotal >= FanCount
            ? FanCount : landedTotal / 4 * 4;
        if (batch != dealCountShown)
        {
            dealCountShown = batch;
            bool labelsOk = true;
            for (int seat = 0; seat < 4; seat++)
            {
                int landed = 0;
                for (int i = 0; i < batch; i++)
                    if (DealSeatOrder[i % 4] == seat) landed++;
                counts[seat] = Mathf.Min(27, landed * 3);
                // 原地改计数文字，不重建徽章段（原每 208ms
                // 四家徽章销毁重建，是剥落期周期性卡顿源）
                var label = badgeCountLabels[seat];
                if (label == null) { labelsOk = false; continue; }
                string flag = netDisconnectedSeats.Contains(seat)
                    ? " · 断线托管"
                    : netManualTrusteeSeats.Contains(seat)
                        ? " · 托管中" : "";
                label.text = "剩 " + counts[seat] + " 张" + flag;
            }
            if (!labelsOk) RefreshStatic();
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
    // 隔离钮的视觉层（独立子画布）：只缩放它，根节点命中图
    // 不动、原画布不标脏。null = 缩放自身（非对局钮原行为）。
    public Transform Target;
    public CanvasGroup VisualGroup;
    public float BaseAlpha = 1f;
    private Vector3 baseScale = Vector3.one;
    private bool pressed;
    private Coroutine tween;
    private void Awake() { baseScale = transform.localScale; }
    private Transform Scaled { get {return Target!=null ? Target : transform;} }
    private System.Collections.IEnumerator EaseScale(float factor,float duration)
    {
        Transform visual=Scaled;
        var from=visual.localScale;
        var to=baseScale*factor;
        for(float t=0;t<duration && visual!=null;t+=Time.unscaledDeltaTime){
            float u=Mathf.Clamp01((t+Time.unscaledDeltaTime)/duration);
            visual.localScale=Vector3.LerpUnclamped(from,to,1f-(1f-u)*(1f-u));
            yield return null;
        }
        if(visual!=null)visual.localScale=to;
        tween=null;
    }
    private void Animate(bool down){
        if(!isActiveAndEnabled || pressed==down)return;
        pressed=down;
        if(tween!=null) StopCoroutine(tween);
        tween=StartCoroutine(EaseScale(down?Scale:1f,down?.08f:.12f));
    }
    public void OnPointerDown(PointerEventData e){Animate(true);}
    public void OnPointerUp(PointerEventData e){Animate(false);}
    public void OnPointerExit(PointerEventData e){Animate(false);}
    private void OnDisable(){
        if(tween==null && !pressed)return;
        if(tween!=null)StopCoroutine(tween);
        tween=null;pressed=false;
        Scaled.localScale=baseScale;
    }
}

// 首页漂浮牌拖动（松手后继续按原速度飘，不回原位）
public class FloatCardDrag : MonoBehaviour, IBeginDragHandler, IDragHandler,
    IEndDragHandler, IPointerDownHandler, IPointerUpHandler,
    ICanvasRaycastFilter
{
    public Main Main;
    public bool Dragging { get; private set; }
    // 静止按住也算抓住（高亮微弹、暂停漂移），松开恢复
    public bool Pressed { get; private set; }

    // 视觉顶层、点按/拖动分辨：原落点在按钮上整牌射线
    // 穿透，右侧模式卡面积大，牌压在右半屏按钮区几乎
    // 整张拖不了。现牌面射线常开可拖；按下记落点按钮，
    // 抬起未拖动（位移小）才转发按钮点击，拖动则不触发。
    private Vector2 downPos;
    private Button downBtn;
    public bool IsRaycastLocationValid(Vector2 screenPos,
        Camera eventCamera)
    {
        return true;
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        Pressed = true;
        downPos = eventData.position;
        downBtn = Main != null
            ? Main.HomeBtnAt(eventData.position) : null;
        if (Main != null)
        {
            Main.LogFloatCardTouch("按下", transform,
                eventData.position, downBtn, Dragging, Pressed, -1f);
            Main.RaiseFloatCard(transform);
        }
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        Pressed = false;
        var btn = downBtn;
        downBtn = null;
        float distPx = Vector2.Distance(eventData.position, downPos);
        bool forward = btn != null && !Dragging && distPx < 30f
            && btn.isActiveAndEnabled && btn.interactable;
        if (Main != null)
            Main.LogFloatCardTouch(forward ? "抬起转发按钮"
                : "抬起未转发", transform, eventData.position,
                btn, Dragging, Pressed, distPx);
        if (forward) btn.onClick.Invoke();
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        Dragging = true;
        if (Main != null)
        {
            Main.LogFloatCardTouch("开始拖动", transform,
                eventData.position, downBtn, Dragging, Pressed,
                Vector2.Distance(eventData.position, downPos));
            Main.RaiseFloatCard(transform);
        }
    }

    public void OnDrag(PointerEventData eventData)
    {
        var rt = GetComponent<RectTransform>();
        var canvas = GetComponentInParent<Canvas>();
        // 漂浮牌带子画布，缩放取根画布
        float scale = canvas != null
            && canvas.rootCanvas.scaleFactor > 0f
            ? canvas.rootCanvas.scaleFactor : 1f;
        rt.anchoredPosition += eventData.delta / scale;
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        Dragging = false;
        if (Main != null)
            Main.LogFloatCardTouch("结束拖动", transform,
                eventData.position, downBtn, Dragging, Pressed,
                Vector2.Distance(eventData.position, downPos));
    }

    // 进对局 homeLayer 隐藏时抬起事件收不到，Pressed/Dragging
    // 残留会让该牌回首页永远停住；禁用即复位
    private void OnDisable()
    {
        Pressed = false;
        Dragging = false;
        downBtn = null;
    }

    public void ResetPress()
    {
        Pressed = false;
        Dragging = false;
        downBtn = null;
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

