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
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public partial class Main : MonoBehaviour, IGuandanNetGame
{
    // ------------------------------------------------------------ 常量/配色
    private const float W = 956f;          // pt 宽（全屏基准）
    private const float H = 440f;          // pt 高
    private const string AppVersion = "V1.1.4";
    private const float DealTotal = 2.82f; // 发牌总长，不可跳过（main.gd DealTiming）
    private const float TurnSeconds = 15f; // 每回合倒计时

    private static readonly Color NavyDeep = new Color(0.02f, 0.05f, 0.12f);
    private static readonly Color Navy = new Color(0.04f, 0.10f, 0.22f);
    private static readonly Color NavyLight = new Color(0.10f, 0.19f, 0.38f);
    private static readonly Color Gold = new Color(0.98f, 0.72f, 0.18f);
    private static readonly Color GoldLight = new Color(1.0f, 0.87f, 0.48f);
    private static readonly Color GoldDark = new Color(0.72f, 0.50f, 0.12f);
    private static readonly Color Cream = new Color(1.0f, 0.97f, 0.90f);
    private static readonly Color CardRed = new Color(0.85f, 0.10f, 0.16f);
    private static readonly Color CardBlack = new Color(0.08f, 0.10f, 0.16f);
    private static readonly Color Jade = new Color(0.04f, 0.30f, 0.22f);      // 国风金玉芯
    private static readonly Color Neon = new Color(0.20f, 0.85f, 1.0f);       // 现代电竞边
    private static readonly Color EsportCore = new Color(0.05f, 0.07f, 0.16f);

    private static readonly string[] TableBgNames =
    {
        "皇家深蓝", "翡翠竹韵", "朱砂祥云", "紫夜星河",
        "黑金曜石", "青花瓷韵", "丝绒酒红", "深海听涛",
    };
    private static readonly string[] NamePoolMale1 =
    {
        "大壮", "铁牛", "老根", "大山", "石头", "虎子", "刚子",
        "大强", "雷子", "山哥", "老黑", "铁山", "洪亮", "大海",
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

    // ------------------------------------------------------------ 基础/UI 状态
    private Font font;
    private readonly Dictionary<string, Texture2D> texCache =
        new Dictionary<string, Texture2D>();
    private Sprite roundedSprite; // 64×64 圆角白图，9-slice 拉伸
    private Sprite circleSprite;
    private AudioSource bgmSource;
    private readonly System.Random rng = new System.Random();

    private Transform homeLayer;
    private Transform tableLayer;
    private Transform tableBgLayer;
    private Transform tableStaticLayer; // 级牌框/播报/徽章/出牌区/底栏
    private Transform handLayer;
    private Transform actionLayer;
    private Transform clockLayer;
    private Transform bubbleLayer;
    private Transform dealLayer;
    private Transform fxLayer;
    private Transform overlayLayer;
    private Transform toastLayer;

    private float safeM; // 安全区左右对称边距 pt（灵动岛侧）
    private float safeB; // 安全区底部边距 pt（Home 条）
    private int lastScreenW;
    private int lastScreenH;
    private Rect lastSafeArea;

    private string state = "home"; // home / table
    private string overlay = "";   // "" / settings / rules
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

    // 首页漂浮牌
    private readonly List<RectTransform> floatCards = new List<RectTransform>();
    private readonly List<Vector2> floatVel = new List<Vector2>();

    // Toast / FPS
    private GameObject toastRoot;
    private Text toastText;
    private float toastUntil = -1f;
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
    private bool dealHandShown;
    private float tributeT = -1f;
    private float settleDelay = -1f;
    private float countdown = TurnSeconds;
    private float aiTimer;
    private int aiThinkingSeat = -1;
    private List<Card> aiPendingCards;
    private bool aiHasPending;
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
    private Text thinkingText;
    private Text fxLabel;
    private float fxT = -1f;
    private readonly List<RectTransform> dealBacks = new List<RectTransform>();
    private GameObject firstMarkRoot;

    private float SafeW { get { return W - safeM * 2f; } }
    private float SafeH { get { return H - safeB; } }
    private List<Card> Hand
    {
        get { return hands != null && hands.Count > 0 ? hands[0] : new List<Card>(); }
    }
    private bool IsMyTurn
    {
        get { return state == "table" && phase == "my" && currentSeat == 0 && !trustee; }
    }

    // ------------------------------------------------------------ 启动
    private void Awake()
    {
        // 横屏双向自由翻（与方向原型一致，Hayden 实测正常）
        Screen.orientation = ScreenOrientation.AutoRotation;
        Screen.autorotateToPortrait = false;
        Screen.autorotateToPortraitUpsideDown = false;
        Screen.autorotateToLandscapeLeft = true;
        Screen.autorotateToLandscapeRight = true;
        Application.targetFrameRate = 120;

        font = Resources.Load<Font>("font");
        if (font == null)
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        roundedSprite = MakeRoundedSprite();
        circleSprite = MakeCircleSprite();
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
        tableStaticLayer = MakeLayer(tableLayer, "TableStatic");
        handLayer = MakeLayer(tableLayer, "Hand");
        bubbleLayer = MakeLayer(tableLayer, "Bubbles");
        actionLayer = MakeLayer(tableLayer, "Action");
        clockLayer = MakeLayer(tableLayer, "Clock");
        dealLayer = MakeLayer(tableLayer, "Deal");
        fxLayer = MakeLayer(tableLayer, "Fx");
        overlayLayer = MakeLayer(canvasGo.transform, "Overlay");
        toastLayer = MakeLayer(canvasGo.transform, "Toast");
        tableLayer.gameObject.SetActive(false);

        // FPS（设置里开，左上角）
        fpsText = Label(toastLayer, "", 13, GoldLight, 52, 16, 96, 22,
            TextAnchor.MiddleLeft);
        fpsText.gameObject.SetActive(setFps);

        // Toast（首页提示，如局域网未上线）
        toastRoot = Panel(toastLayer, W / 2f, 34, 420, 40,
            new Color(0.02f, 0.08f, 0.16f, 0.92f)).gameObject;
        toastText = Label(toastRoot.transform, "", 15, GoldLight, 0, 0, 400, 36);
        // toastRoot 本身已 Place 过，子文字改成居中全填
        Full(toastText.gameObject);
        toastRoot.SetActive(false);

        string[] homeBgs = { "HomeBg1", "HomeBg2", "HomeBg4" };
        homeBgIdx = rng.Next(0, homeBgs.Length);
        BuildHome();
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
        PlayerPrefs.Save();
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
        safeM = Mathf.Clamp(Mathf.Max(left, right), 0f, 80f); // 左右对称（岛侧为准）
        safeB = Mathf.Clamp(Screen.safeArea.y * py, 0f, 40f);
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

    private static Color WithA(Color c, float a)
    {
        c.a = a;
        return c;
    }

    private Color StyleCore()
    {
        return btnStyle == "esport" ? EsportCore : Jade;
    }

    private Color StyleRing()
    {
        return btnStyle == "esport" ? Neon : Gold;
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

    private Sprite MakeRoundedSprite()
    {
        const int size = 64;
        const float radius = 16f;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = Mathf.Max(Mathf.Abs(x - size / 2f + 0.5f) - (size / 2f - radius), 0f);
            float dy = Mathf.Max(Mathf.Abs(y - size / 2f + 0.5f) - (size / 2f - radius), 0f);
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float a = Mathf.Clamp01(radius - d + 0.5f);
            px[y * size + x] = new Color(1f, 1f, 1f, a);
        }
        tex.SetPixels(px);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size),
            new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
            new Vector4(radius, radius, radius, radius));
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
        Color color, bool rounded = true, bool raycast = false)
    {
        var go = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        var img = go.GetComponent<Image>();
        img.sprite = rounded ? roundedSprite : null;
        img.type = rounded ? Image.Type.Sliced : Image.Type.Simple;
        img.color = color;
        img.raycastTarget = raycast;
        return img;
    }

    private Image PanelIn(Transform parent, float dx, float dy, float w, float h,
        Color color, bool rounded = true)
    {
        var go = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        PlaceIn(go, dx, dy, w, h);
        var img = go.GetComponent<Image>();
        img.sprite = rounded ? roundedSprite : null;
        img.type = rounded ? Image.Type.Sliced : Image.Type.Simple;
        img.color = color;
        img.raycastTarget = false;
        return img;
    }

    private Text Label(Transform parent, string text, int size, Color color,
        float cx, float cy, float w, float h,
        TextAnchor align = TextAnchor.MiddleCenter, bool bold = false)
    {
        var go = new GameObject("Label", typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        return StyleText(go.GetComponent<Text>(), text, size, color, align, bold);
    }

    private Text LabelIn(Transform parent, string text, int size, Color color,
        float dx, float dy, float w, float h,
        TextAnchor align = TextAnchor.MiddleCenter, bool bold = false)
    {
        var go = new GameObject("Label", typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        PlaceIn(go, dx, dy, w, h);
        return StyleText(go.GetComponent<Text>(), text, size, color, align, bold);
    }

    private Text StyleText(Text t, string text, int size, Color color,
        TextAnchor align, bool bold)
    {
        t.font = font;
        t.text = text;
        t.fontSize = size;
        t.color = color;
        t.alignment = align;
        t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        return t;
    }

    // 通用按钮：金边 + 风格芯（prominent=金底深字），文字可多行
    private Button Btn(Transform parent, string label, float cx, float cy,
        float w, float h, bool prominent, int fontSize, Action onClick,
        bool enabled = true)
    {
        var go = new GameObject("Btn", typeof(RectTransform), typeof(Image),
            typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, w, h);
        var border = go.GetComponent<Image>();
        border.sprite = roundedSprite;
        border.type = Image.Type.Sliced;
        border.color = enabled ? StyleRing() : new Color(0.35f, 0.38f, 0.43f);
        var inner = PanelIn(go.transform, 0, 0, w - 3f, h - 3f,
            prominent ? Gold : StyleCore());
        if (!enabled) inner.color = WithA(inner.color, 0.55f);
        var fg = prominent ? new Color(0.25f, 0.15f, 0f) : StyleFg();
        if (!enabled) fg = WithA(fg, 0.55f);
        LabelIn(go.transform, label, fontSize, fg, 0, 0, w - 8f, h - 4f,
            TextAnchor.MiddleCenter, true);
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = border;
        btn.transition = Selectable.Transition.None;
        btn.interactable = enabled;
        if (onClick != null) btn.onClick.AddListener(() => onClick());
        return btn;
    }

    private Button CircleBtn(Transform parent, string label, float cx, float cy,
        float diameter, Color ring, Color core, Color fg, int fontSize,
        Action onClick)
    {
        var go = new GameObject("CircleBtn", typeof(RectTransform),
            typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, diameter, diameter);
        var img = go.GetComponent<Image>();
        img.sprite = circleSprite;
        img.color = ring;
        var innerGo = new GameObject("Core", typeof(RectTransform), typeof(Image));
        innerGo.transform.SetParent(go.transform, false);
        PlaceIn(innerGo, 0, 0, diameter - 5f, diameter - 5f);
        var inner = innerGo.GetComponent<Image>();
        inner.sprite = circleSprite;
        inner.color = core;
        inner.raycastTarget = false;
        LabelIn(go.transform, label, fontSize, fg, 0, 0, diameter, diameter,
            TextAnchor.MiddleCenter, true);
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        if (onClick != null) btn.onClick.AddListener(() => onClick());
        return btn;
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
        var ringGo = new GameObject("AvatarRing", typeof(RectTransform),
            typeof(Image));
        ringGo.transform.SetParent(parent, false);
        Place(ringGo, cx, cy, diameter + 4f, diameter + 4f);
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

    private void ShowToast(string text)
    {
        toastText.text = text;
        toastRoot.SetActive(true);
        toastUntil = time + 2.4f;
    }

    // ------------------------------------------------------------ 牌面
    // 照 main.gd _draw_card：白面金边、左上角点数+花色、中央大花色、
    // 级牌/逢人配角标；大小王整图 + 左上角标注胶囊。
    private GameObject CardView(Transform parent, Card card, float cx, float cy,
        float cw, bool selected, bool dimmed, Action onClick = null)
    {
        float ch = cw * 1.42f;
        var go = new GameObject("Card", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, cw, ch);
        var border = go.GetComponent<Image>();
        border.sprite = roundedSprite;
        border.type = Image.Type.Sliced;
        border.color = selected ? Gold : WithA(GoldDark, 0.55f);
        border.raycastTarget = onClick != null;
        if (onClick != null)
        {
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = border;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() => onClick());
        }
        float inset = selected ? 2.6f : 1.4f;
        PanelIn(go.transform, 0, 0, cw - inset * 2f, ch - inset * 2f,
            dimmed ? new Color(0.80f, 0.80f, 0.82f) : Color.white);

        bool joker = card.Rank == "大王" || card.Rank == "小王";
        if (joker)
        {
            var tex = Tex(card.Rank == "大王" ? "joker_big" : "joker_small");
            if (tex != null)
            {
                var rawGo = new GameObject("Joker", typeof(RectTransform),
                    typeof(RawImage));
                rawGo.transform.SetParent(go.transform, false);
                PlaceIn(rawGo, 0, 0, cw - inset * 2f, ch - inset * 2f);
                var raw = rawGo.GetComponent<RawImage>();
                raw.texture = tex;
                raw.raycastTarget = false;
                if (dimmed) raw.color = new Color(0.82f, 0.82f, 0.85f);
            }
            float fs = Mathf.Max(8f, cw * 0.19f);
            float lw = fs * 2f + 8f;
            float lh = fs * 1.25f + 2f;
            PanelIn(go.transform, -cw / 2f + cw * 0.05f + lw / 2f,
                -ch / 2f + cw * 0.05f + lh / 2f, lw, lh,
                new Color(0f, 0f, 0f, 0.62f));
            LabelIn(go.transform, card.Rank, Mathf.RoundToInt(fs),
                card.Rank == "大王" ? GoldLight : Color.white,
                -cw / 2f + cw * 0.05f + lw / 2f,
                -ch / 2f + cw * 0.05f + lh / 2f, lw, lh,
                TextAnchor.MiddleCenter, true);
            return go;
        }

        Color ink = (card.Suit == "♥" || card.Suit == "♦") ? CardRed : CardBlack;
        if (dimmed) ink = Color.Lerp(ink, new Color(0.45f, 0.45f, 0.48f), 0.55f);
        int rankFs = Mathf.RoundToInt(cw * 0.34f);
        int suitFs = Mathf.RoundToInt(cw * 0.30f);
        float tx = -cw / 2f + cw * 0.09f + cw * 0.17f;
        LabelIn(go.transform, card.Rank, rankFs, ink, tx,
            -ch / 2f + cw * 0.05f + rankFs * 0.58f, cw * 0.5f, rankFs * 1.2f,
            TextAnchor.MiddleCenter, true);
        LabelIn(go.transform, card.Suit, suitFs, ink, tx,
            -ch / 2f + cw * 0.05f + rankFs * 1.16f - cw * 0.04f + suitFs * 0.5f,
            cw * 0.5f, suitFs * 1.2f);
        LabelIn(go.transform, card.Suit, Mathf.RoundToInt(cw * 0.62f),
            WithA(ink, 0.92f), cw * 0.10f, ch * 0.16f, cw, cw);

        // 级牌/逢人配角标（红桃级牌=配，其余=级）
        if (card.Rank == GuandanEngine.RankText(roundLevel))
        {
            string badge = card.Suit == "♥" ? "配" : "级";
            float bfs = Mathf.Max(8f, cw * 0.20f);
            float bw = bfs + 8f;
            float bh = bfs * 1.25f + 2f;
            float bx = cw / 2f - cw * 0.05f - bw / 2f;
            float by = -ch / 2f + cw * 0.05f + bh / 2f;
            PanelIn(go.transform, bx, by, bw, bh, Gold);
            LabelIn(go.transform, badge, Mathf.RoundToInt(bfs),
                new Color(0.30f, 0.18f, 0f), bx, by, bw, bh,
                TextAnchor.MiddleCenter, true);
        }
        return go;
    }

    // 牌背：白边框 + 亮宝蓝面板 + 金菱形（main.gd _draw_card_back）
    private GameObject CardBack(Transform parent, float cx, float cy, float cw)
    {
        float ch = cw * 1.42f;
        var go = new GameObject("CardBack", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        Place(go, cx, cy, cw, ch);
        var border = go.GetComponent<Image>();
        border.sprite = roundedSprite;
        border.type = Image.Type.Sliced;
        border.color = new Color(0.98f, 0.96f, 0.90f);
        border.raycastTarget = false;
        PanelIn(go.transform, 0, 0, cw * 0.86f, ch * 0.90f,
            new Color(0.14f, 0.29f, 0.59f));
        LabelIn(go.transform, "◆", Mathf.RoundToInt(cw * 0.34f), GoldLight,
            0, 0, cw, cw);
        return go;
    }

    // ------------------------------------------------------------ 首页
    // 照 main.gd _draw_home：人物占左半屏，标题+模式卡在右半屏（cx=wp*0.735）
    private void BuildHome()
    {
        state = "home";
        overlay = "";
        Clear(overlayLayer);
        Clear(homeLayer);
        homeLayer.gameObject.SetActive(true);
        tableLayer.gameObject.SetActive(false);
        floatCards.Clear();
        floatVel.Clear();

        string[] homeBgs = { "HomeBg1", "HomeBg2", "HomeBg4" };
        var bgTex = Tex(homeBgs[Mathf.Clamp(homeBgIdx, 0, 2)]);
        if (bgTex != null)
            TexImage(homeLayer, bgTex, W / 2f, H / 2f, W, H, true);
        else
            Panel(homeLayer, W / 2f, H / 2f, W, H, Navy, false);

        // 9 张漂浮牌（背景层之上、按钮之下；可拖动，松手继续飘）
        string[] ranks = { "A", "K", "Q", "J", "10", "9", "8", "大王", "小王" };
        string[] suits = { "♠", "♥", "♣", "♦", "♥", "♠", "♦", "", "" };
        for (int i = 0; i < 9; i++)
        {
            float cw = 52f + (float)rng.NextDouble() * 14f;
            float cx = 60f + (float)rng.NextDouble() * (W - 120f);
            float cy = 56f + (float)rng.NextDouble() * (SafeH - 112f);
            var card = new Card(ranks[i], suits[i]);
            var go = CardView(homeLayer, card, cx, cy, cw, false, false);
            go.GetComponent<Image>().raycastTarget = true;
            var drag = go.AddComponent<FloatCardDrag>();
            drag.Main = this;
            float rot = -18f + (float)rng.NextDouble() * 36f;
            go.transform.localRotation = Quaternion.Euler(0f, 0f, rot);
            floatCards.Add(go.GetComponent<RectTransform>());
            float ang = (float)rng.NextDouble() * Mathf.PI * 2f;
            float speed = 14f + (float)rng.NextDouble() * 22f;
            floatVel.Add(new Vector2(Mathf.Cos(ang) * speed,
                Mathf.Sin(ang) * speed));
        }

        float cxr = W * 0.735f;
        float titleH = 62f + 6f + 17f;
        float modeH = 72f;
        float lanH = 41f;
        float smallH = 39f;
        float total = titleH + modeH * 2f + lanH + smallH + 40f;
        float y = Mathf.Max(46f, (SafeH - total) / 2f);

        // 标题金字深阴影（亮背景靠阴影衬托）
        Label(homeLayer, "一起来掼蛋", 52, new Color(0f, 0f, 0f, 0.55f),
            cxr, y + 34f, 420, 64, TextAnchor.MiddleCenter, true);
        Label(homeLayer, "一起来掼蛋", 52, GoldLight,
            cxr, y + 31f, 420, 64, TextAnchor.MiddleCenter, true);
        Label(homeLayer, "◆ 两副牌 · 逢人配 · 升级打 A ◆", 14,
            WithA(Cream, 0.95f), cxr, y + 62f + 6f + 8.5f, 420, 20);
        y += titleH + 10f;

        float bw = Mathf.Min(360f, W * 0.40f);
        ModeCard(cxr, y + modeH / 2f, bw, modeH, "轻松短局", "快速开始",
            "只打一副牌 · 打完立即结算", false, () => { ClickHaptic(); StartGame("quick"); });
        y += modeH + 10f;
        ModeCard(cxr, y + modeH / 2f, bw, modeH, "经典长局", "完整对局",
            "升级打 A · 进贡还贡，一路打到过 A", true, () => { ClickHaptic(); StartGame("full"); });
        y += modeH + 10f;

        // 局域网联机：单机版先占位（Unity 联机未移植）
        Btn(homeLayer, "局域网联机　同 WiFi · 可添加 AI", cxr, y + lanH / 2f,
            330, lanH, false, 17,
            () => { ClickHaptic(); LanOpenLobby(); });
        y += lanH + 10f;

        Btn(homeLayer, "规则", cxr - 76f, y + smallH / 2f, 138, smallH,
            false, 16, () => { SndClick(); OpenOverlay("rules"); });
        Btn(homeLayer, "设置", cxr + 76f, y + smallH / 2f, 138, smallH,
            false, 16, () => { SndClick(); OpenOverlay("settings"); });

        Label(homeLayer, AppVersion, 13, WithA(GoldLight, 0.95f),
            W - safeM - 16f - 30f, SafeH - 16.5f, 60, 18,
            TextAnchor.MiddleRight);
    }

    private void ModeCard(float cx, float cy, float w, float h, string tag,
        string title, string desc, bool prominent, Action onClick)
    {
        var btn = Btn(homeLayer, "", cx, cy, w, h, prominent, 20, onClick);
        var fg = prominent ? new Color(0.25f, 0.15f, 0f) : StyleFg();
        LabelIn(btn.transform, tag, 12, WithA(fg, 0.85f), 0, -h / 2f + 14f,
            w - 16f, 16);
        LabelIn(btn.transform, title, 26, fg, 0, -h / 2f + 38f, w - 16f, 32,
            TextAnchor.MiddleCenter, true);
        LabelIn(btn.transform, desc, 12, WithA(fg, 0.85f), 0, -h / 2f + 61f,
            w - 16f, 16);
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
    }

    // 级牌框 / 播报栏 / 右上按钮 / 徽章 / 出牌区 / 底栏
    private void RefreshStatic()
    {
        Clear(tableStaticLayer);
        thinkingText = null;
        if (state != "table") return;

        // 点空白：无牌可管时过牌，否则取消选择（在最底层，不挡按钮/手牌）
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

        // 级牌框（左上 160×51）
        InfoPanel(safeM + 82f, 64f, 160f, 51f);
        Label(tableStaticLayer,
            "我方 " + GuandanEngine.RankText(teamLevelIdx[0] + 2) +
            " · 对方 " + GuandanEngine.RankText(teamLevelIdx[1] + 2),
            13, StyleFg(), safeM + 82f, 55f, 148, 18);
        Label(tableStaticLayer,
            "本局打 " + GuandanEngine.RankText(roundLevel) +
            " · 逢人配 ♥" + GuandanEngine.RankText(roundLevel),
            12, WithA(StyleFg(), 0.85f), safeM + 82f, 73f, 148, 18);

        // 播报栏（级牌框右侧，宽 176 起、按文字自适应高）
        if (broadcast != "" && phase != "dealing")
        {
            int lines = Mathf.Max(1,
                Mathf.CeilToInt(broadcast.Length / 11f));
            float bh = Mathf.Max(51f, lines * 17.5f + 18f);
            float bcx = safeM + 2f + 160f + 4f + 88f;
            InfoPanel(bcx, 62f, 176f, bh);
            Label(tableStaticLayer, broadcast, 12, StyleFg(), bcx, 62f,
                152, bh - 12f);
        }

        // 右上：规则 / 设置 / 首页 / 重开（圆钮直径 40 + 下方小字）
        string[] topLabels = { "规则", "设置", "首页", "重开" };
        Action[] topActions =
        {
            () => OpenOverlay("rules"),
            () => OpenOverlay("settings"),
            GoHome,
            RestartRound,
        };
        float cell = 48f;
        float totalW = cell * 4f + 6f * 3f;
        float tx = W - safeM - 12f - totalW;
        for (int i = 0; i < 4; i++)
        {
            float ccx = tx + cell / 2f + i * (cell + 6f);
            int idx = i;
            CircleBtn(tableStaticLayer, topLabels[i].Substring(0, 1), ccx, 24f,
                40f, StyleRing(), StyleCore(), StyleFg(), 16,
                () => topActions[idx]());
            Label(tableStaticLayer, topLabels[i], 10, StyleFg(), ccx, 50f,
                48, 14);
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
        Panel(tableStaticLayer, cx, cy, w, h, StyleRing());
        Panel(tableStaticLayer, cx, cy, w - 3f, h - 3f,
            WithA(StyleCore(), 0.96f));
    }

    private void SeatBadge(int seat, Vector2 center, bool compact)
    {
        bool isCurrent = (phase == "my" || phase == "ai") &&
            currentSeat == seat;
        float avatar = compact ? 34f : 42f;
        float padH = compact ? 7f : 9f;
        float padV = compact ? 4f : 6f;
        float textW = Mathf.Max(names[seat].Length * 14f, 62f);
        bool thinking = aiThinkingSeat == seat;
        float w = padH * 2f + avatar + 8f + textW + (thinking ? 24f : 0f);
        float h = avatar + padV * 2f;
        float scale = isCurrent ? 1.06f : 1f;
        w *= scale;
        h *= scale;
        Panel(tableStaticLayer, center.x, center.y, w + 8f, h + 8f,
            isCurrent ? WithA(Gold, 0.18f) : new Color(0f, 0f, 0f, 0.25f));
        Panel(tableStaticLayer, center.x, center.y, w, h,
            new Color(0f, 0f, 0f, isCurrent ? 0.42f : 0.30f));
        if (isCurrent)
        {
            // 当前回合金边（四条细边近似描边）
            Panel(tableStaticLayer, center.x, center.y - h / 2f, w, 2f, Gold, false);
            Panel(tableStaticLayer, center.x, center.y + h / 2f, w, 2f, Gold, false);
            Panel(tableStaticLayer, center.x - w / 2f, center.y, 2f, h, Gold, false);
            Panel(tableStaticLayer, center.x + w / 2f, center.y, 2f, h, Gold, false);
        }
        float acx = center.x - w / 2f + padH * scale + avatar * scale / 2f;
        Avatar(tableStaticLayer, avatarKeys[seat], acx, center.y,
            avatar * scale, isCurrent);
        float textCx = center.x - w / 2f +
            (padH + avatar + 8f) * scale + textW * scale / 2f;
        Label(tableStaticLayer, names[seat], 14,
            isCurrent ? GoldLight : Cream, textCx, center.y - 8f,
            textW + 8f, 18, TextAnchor.MiddleLeft, true);
        string remain = finished.Contains(seat)
            ? "已出完"
            : "剩 " + counts[seat] + " 张";
        Label(tableStaticLayer, remain, 11, WithA(Cream, 0.75f), textCx,
            center.y + 9f, textW + 8f, 16, TextAnchor.MiddleLeft);
        if (thinking)
        {
            thinkingText = Label(tableStaticLayer, "…", 16, GoldLight,
                center.x + w / 2f - 14f, center.y, 24, 20);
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
            float ly = center.y - h / 2f - 1f + (seat == 2 ? 16f : 0f);
            Panel(tableStaticLayer, acx, ly, 44f, 20f, rankCols[fi]);
            Label(tableStaticLayer, rankNames[fi], 11, Color.white, acx, ly,
                44, 18, TextAnchor.MiddleCenter, true);
        }
    }

    private void PlayedZone(int seat)
    {
        Vector2 center = PlayedCenter(seat);
        if (passFlag[seat])
        {
            Panel(tableStaticLayer, center.x, center.y, 64f, 34f,
                new Color(0f, 0f, 0f, 0.42f));
            Label(tableStaticLayer, "不出", 17, WithA(Cream, 0.9f),
                center.x, center.y, 64, 30);
            return;
        }
        var cards = playedCards[seat];
        if (cards == null || cards.Count == 0)
        {
            if (finished.Contains(seat))
            {
                Panel(tableStaticLayer, center.x, center.y, 72f, 30f,
                    new Color(0f, 0f, 0f, 0.42f));
                Label(tableStaticLayer, "已出完", 15, GoldLight,
                    center.x, center.y, 72, 28);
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
            float tw = label.Length * 12f + 20f;
            float ly = center.y - 8f + ch / 2f + 6f;
            Panel(tableStaticLayer, center.x, ly, tw, 19f,
                new Color(0f, 0f, 0f, 0.4f));
            Label(tableStaticLayer, label, 11, GoldLight, center.x, ly,
                tw, 17);
        }
    }

    private void BottomBar()
    {
        float barCy = SafeH - 23f;
        Color barCol = btnStyle == "esport"
            ? new Color(0.04f, 0.03f, 0.10f, 0.80f)
            : new Color(0.02f, 0.10f, 0.08f, 0.78f);
        Panel(tableStaticLayer, W / 2f, barCy + 2f, W, 50f, barCol, false);
        Panel(tableStaticLayer, W / 2f, SafeH - 48f, W, 1f,
            WithA(StyleRing(), 0.45f), false);
        SeatBadge(0, new Vector2(safeM + 59f, barCy), true);

        // 花色按钮：一键选该花色同花顺，有则彩色金边、无则灰
        string[] suits = { "♠", "♥", "♣", "♦" };
        float sx = W / 2f - (42f * 4f + 10f * 3f) / 2f;
        for (int i = 0; i < 4; i++)
        {
            string suit = suits[i];
            bool has = phase != "dealing" &&
                GuandanEngine.SuitSflushAvailable(Hand, suit, roundLevel);
            bool red = suit == "♥" || suit == "♦";
            Color ring = has ? Gold : new Color(0.35f, 0.38f, 0.43f);
            Color core = has ? StyleCore() : new Color(0.10f, 0.12f, 0.17f);
            Color fg = has
                ? (red ? new Color(1.0f, 0.36f, 0.42f) : Cream)
                : new Color(0.42f, 0.45f, 0.50f);
            CircleBtn(tableStaticLayer, suit, sx + i * 52f + 21f, barCy,
                42f, ring, core, fg, 20, () => SuitPick(suit));
        }

        // 右下：托管 + 理牌/还原
        Btn(tableStaticLayer, trustee ? "托管中" : "托管",
            W - safeM - 12f - 132f, barCy, 72f, 36f, trustee, 14,
            () => SetTrustee(!trustee));
        Btn(tableStaticLayer, grouped ? "还原" : "理牌",
            W - safeM - 12f - 52f, barCy, 72f, 36f, false, 14, SortToggle);
    }

    // ------------------------------------------------------------ 手牌
    private bool ViewingPartner()
    {
        return (phase == "my" || phase == "ai" || phase == "tribute" ||
                phase == "settling") && finished.Contains(0) &&
            !finished.Contains(2) && hands.Count > 2 && hands[2].Count > 0;
    }

    private void RefreshHand()
    {
        Clear(handLayer);
        if (state != "table" || phase == "dealing" && !dealHandShown) return;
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
                    Card captured = card;
                    int capturedCol = col;
                    CardView(handLayer, card, gx,
                        bottom - ch / 2f - row * stepY - lift, cw, sel, dim,
                        null);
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
                Card captured = card;
                CardView(handLayer, card, x0 + i * step + cw / 2f,
                    bottom - ch / 2f - lift, cw, sel, dim,
                    null);
            }
        }

        if (noBeat && !trustee)
        {
            float cy = HandTop() + HandH() - 6f - cw * 0.71f;
            Label(handLayer, "当前没有大过上家的牌", 25, GoldLight,
                W / 2f, cy - 12f, 520, 32, TextAnchor.MiddleCenter, true);
            Label(handLayer, "（点击空白处过牌）", 16, GoldLight,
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

    private void OnCardClicked(Card card)
    {
        if (state != "table" || overlay != "" || phase == "dealing") return;
        if (trustee) { SetTrustee(false); return; }
        if (!card.Id.HasValue) return;
        if (selectedIds.Contains(card.Id.Value))
            selectedIds.Remove(card.Id.Value);
        else
            selectedIds.Add(card.Id.Value);
        RefreshHand();
        RefreshAction();
    }

    // 理牌模式点牌：整组未全选时整组选；已整组选中时只留这一张
    // （Godot 是短按整组/长按单张，这里用点按两段式近似）
    private void OnGroupedCardClicked(Card card, int col)
    {
        if (state != "table" || overlay != "" || phase == "dealing") return;
        if (trustee) { SetTrustee(false); return; }
        if (col < 0 || col >= groupedGroups.Count || !card.Id.HasValue) return;
        var grp = groupedGroups[col];
        bool allSelected = grp.Cards.Count > 0;
        foreach (var c in grp.Cards)
            if (!c.Id.HasValue || !selectedIds.Contains(c.Id.Value))
                allSelected = false;
        if (allSelected && grp.Cards.Count > 1)
        {
            selectedIds.Clear();
            selectedIds.Add(card.Id.Value);
        }
        else if (allSelected)
        {
            selectedIds.Remove(card.Id.Value);
        }
        else
        {
            foreach (var c in grp.Cards)
                if (c.Id.HasValue) selectedIds.Add(c.Id.Value);
        }
        RefreshHand();
        RefreshAction();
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
        var cards = SelectedCards();
        if (cards.Count == 0) return false;
        if (!GuandanEngine.Classify(cards, roundLevel).Valid) return false;
        if (lastPlaySeat >= 0 && lastPlaySeat != 0)
            return GuandanEngine.CanBeat(cards, lastPlayInfo, roundLevel);
        return true;
    }

    private void RefreshAction()
    {
        Clear(actionLayer);
        if (!IsMyTurn || overlay != "") return;
        float scale = setScale / 100f;
        float posY = HandTop() - (grouped ? 84f : 52f);
        float bw = 128f * scale;
        float bh = 54f * scale;
        int fs = Mathf.RoundToInt(21f * scale);
        bool canPass = lastPlaySeat >= 0 && lastPlaySeat != 0;
        if (noBeat)
        {
            Btn(actionLayer, "不出", W / 2f + 64f * scale, posY, bw, bh,
                false, fs, () => { SndHaptic(); PassMine(); }, true);
            return;
        }
        Btn(actionLayer, "不出", W / 2f - 172f * scale, posY, bw, bh,
            false, fs, () => { SndHaptic(); PassMine(); }, true);
        Btn(actionLayer, "提示", W / 2f + 32f * scale, posY, bw, bh,
            false, fs, Hint);
        Btn(actionLayer, "出牌", W / 2f + 172f * scale, posY, bw, bh,
            false, fs, () => { SndHaptic(); PlayMine(); }, CanPlaySelected());
    }

    private Vector2 ClockPos(int seat)
    {
        float scale = setScale / 100f;
        switch (seat)
        {
            case 1:
                return new Vector2(safeM + 68f + 82f, SafeH * 0.34f);
            case 2:
                return new Vector2(W / 2f, 90f);
            case 3:
                return new Vector2(W - safeM - 68f - 82f, SafeH * 0.34f);
            default:
                if (IsMyTurn)
                    return new Vector2(W / 2f - 64f * scale,
                        HandTop() - (grouped ? 84f : 52f));
                return new Vector2(W / 2f - 96f, HandTop() - 62f);
        }
    }

    private void RefreshClock()
    {
        Clear(clockLayer);
        clockRoot = null;
        clockFill = null;
        clockText = null;
        if (state != "table" || overlay != "") return;
        if (phase != "my" && phase != "ai") return;
        float scale = setScale / 100f;
        float size = 52f * scale;
        Vector2 pos = ClockPos(currentSeat);

        clockRoot = new GameObject("Clock", typeof(RectTransform),
            typeof(Image));
        clockRoot.transform.SetParent(clockLayer, false);
        Place(clockRoot, pos.x, pos.y, size, size);
        var bg = clockRoot.GetComponent<Image>();
        bg.sprite = circleSprite;
        bg.color = Navy;
        bg.raycastTarget = false;

        var fillGo = new GameObject("ClockFill", typeof(RectTransform),
            typeof(Image));
        fillGo.transform.SetParent(clockRoot.transform, false);
        PlaceIn(fillGo, 0, 0, size - 4f, size - 4f);
        clockFill = fillGo.GetComponent<Image>();
        clockFill.sprite = circleSprite;
        clockFill.type = Image.Type.Filled;
        clockFill.fillMethod = Image.FillMethod.Radial360;
        clockFill.fillOrigin = (int)Image.Origin360.Top;
        clockFill.fillClockwise = false;
        clockFill.color = Gold;
        clockFill.raycastTarget = false;

        var coreGo = new GameObject("ClockCore", typeof(RectTransform),
            typeof(Image));
        coreGo.transform.SetParent(clockRoot.transform, false);
        PlaceIn(coreGo, 0, 0, size - 13f, size - 13f);
        var core = coreGo.GetComponent<Image>();
        core.sprite = circleSprite;
        core.color = NavyDeep;
        core.raycastTarget = false;

        clockText = LabelIn(clockRoot.transform, "15",
            Mathf.RoundToInt(20f * scale), Cream, 0, 2f, size, size,
            TextAnchor.MiddleCenter, true);
        UpdateClockVisual();
    }

    private void UpdateClockVisual()
    {
        if (clockRoot == null || clockFill == null || clockText == null) return;
        float v = Mathf.Max(0f, countdown);
        bool urgent = v <= 5f;
        clockFill.fillAmount = Mathf.Clamp01(v / TurnSeconds);
        clockFill.color = urgent ? Color.red : Gold;
        clockText.text = Mathf.CeilToInt(v).ToString();
        clockText.color = urgent ? new Color(1f, 0.45f, 0.42f) : Cream;
    }

    // ------------------------------------------------------------ 气泡/特效
    private void SetBubble(int seat, string text)
    {
        bubbleText[seat] = text;
        bubbleUntil[seat] = time + 2.2f;
        RefreshBubbles();
    }

    private void RefreshBubbles()
    {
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
            float w = text.Length * 14f + 24f;
            Vector2 pos = positions[seat];
            if (seat == 2)
                pos.x = Mathf.Max(pos.x, W / 2f + 40f + w / 2f);
            Panel(bubbleLayer, pos.x, pos.y, w, 27f, Color.white);
            Label(bubbleLayer, text, 13, new Color(0.12f, 0.14f, 0.20f),
                pos.x, pos.y, w - 8f, 24);
        }
    }

    private void ShowFx(string text)
    {
        Clear(fxLayer);
        Panel(fxLayer, W / 2f, SafeH * 0.42f, 460f, 92f,
            new Color(0f, 0f, 0f, 0f));
        fxLabel = Label(fxLayer, text, 56, GoldLight, W / 2f,
            SafeH * 0.42f, 640, 80, TextAnchor.MiddleCenter, true);
        fxT = 0f;
    }

    // ------------------------------------------------------------ 对局流程
    private void RandomizeAi()
    {
        names[0] = "你";
        names[1] = PickName(NamePoolMale1, names[1]);
        names[2] = PickName(NamePoolMale2, names[2]);
        names[3] = PickName(NamePoolFemale, names[3]);
        var malePool = new List<string> { "male1", "male2", "male3", "male4" };
        var males = new List<string>();
        for (int i = 0; i < 2; i++)
        {
            int pick = rng.Next(0, malePool.Count);
            males.Add(malePool[pick]);
            malePool.RemoveAt(pick);
        }
        string female = "female" + (rng.Next(0, 4) + 1);
        avatarKeys = new[] { "self", males[0], males[1], female };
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
        mode = m;
        teamLevelIdx[0] = 0;
        teamLevelIdx[1] = 0;
        roundLevel = 2;
        lastFinish = new List<int>();
        matchOver = false;
        trustee = false;
        RandomizeAi();
        overlay = "";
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
        Clear(overlayLayer);
        StartRound(true);
    }

    private void NextRound()
    {
        if (LanInterceptNextRound()) return;
        Clear(overlayLayer);
        overlay = "";
        if (mode == "quick") { GoHome(); return; }
        if (matchOver)
        {
            teamLevelIdx[0] = 0;
            teamLevelIdx[1] = 0;
            roundLevel = 2;
            lastFinish = new List<int>();
            matchOver = false;
            trustee = false;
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
        if (LanInterceptGoHome()) return;
        gameToken++;
        trustee = false;
        phase = "idle";
        firstMarkSeat = -1;
        noBeat = false;
        aiThinkingSeat = -1;
        aiHasPending = false;
        fxT = -1f;
        Clear(fxLayer);
        Clear(dealLayer);
        dealBacks.Clear();
        firstMarkRoot = null;
        BuildHome();
    }

    private void StartRound(bool first)
    {
        gameToken++;
        hands = GuandanEngine.Deal(roundLevel);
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
        aiHasPending = false;
        settleDelay = -1f;
        tributeT = -1f;
        countdown = TurnSeconds;
        tributeNote = "";

        int leader;
        string note;
        if (first || lastFinish.Count != 4)
        {
            leader = GuandanEngine.FirstLeaderHearts3(hands);
            note = "红桃 3 先出";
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
        dealHandShown = false;
        phase = "dealing";
        broadcast = "发牌中…";
        dealPrevT = 0f;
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

    private void BuildDealLayer()
    {
        Clear(dealLayer);
        dealBacks.Clear();
        for (int i = 0; i < 56; i++)
        {
            var back = CardBack(dealLayer, W / 2f, SafeH * 0.42f, 36f);
            back.SetActive(false);
            dealBacks.Add(back.GetComponent<RectTransform>());
        }
        // 首出徽章（发牌 2.48s 后右上滑入，这里简化为淡入显示）
        firstMarkRoot = Panel(dealLayer, W - safeM - 64f, 92f, 98f, 46f,
            StyleRing()).gameObject;
        var inner = PanelIn(firstMarkRoot.transform, 0, 0, 95f, 43f,
            StyleCore());
        inner.raycastTarget = false;
        LabelIn(firstMarkRoot.transform, "首 出", 17, StyleFg(), 12f, -8f,
            70, 20, TextAnchor.MiddleCenter, true);
        LabelIn(firstMarkRoot.transform,
            firstMarkSeat >= 0 ? names[firstMarkSeat] : "", 11, StyleFg(),
            12f, 10f, 70, 16);
        firstMarkRoot.SetActive(false);
    }

    private void FinishDeal()
    {
        if (LanGuestFinishDeal()) return;
        if (phase != "dealing") return;
        for (int seat = 0; seat < 4; seat++)
            counts[seat] = hands[seat].Count;
        Clear(dealLayer);
        dealBacks.Clear();
        firstMarkRoot = null;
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
        Clear(fxLayer);
        var lines = new List<string>();
        foreach (string part in tributeNote.Replace("。", "，").Split('，'))
            if (part.Trim() != "") lines.Add(part.Trim());
        if (lines.Count == 0) lines.Add(tributeNote);
        float pw = Mathf.Min(520f, W - 48f);
        float ph = 18f + 30f + 8f + lines.Count * 22f + 18f;
        float cy = SafeH * 0.44f;
        Panel(fxLayer, W / 2f, cy, pw, ph, WithA(Gold, 0.9f));
        Panel(fxLayer, W / 2f, cy, pw - 3f, ph - 3f,
            new Color(NavyLight.r, NavyLight.g, NavyLight.b, 0.96f));
        Label(fxLayer, "进贡", 22, GoldLight, W / 2f,
            cy - ph / 2f + 33f, pw - 40f, 28,
            TextAnchor.MiddleCenter, true);
        for (int i = 0; i < lines.Count; i++)
            Label(fxLayer, lines[i], 15, Cream, W / 2f,
                cy - ph / 2f + 66f + i * 22f, pw - 40f, 20);
    }

    private void BeginTurn(int seat)
    {
        currentSeat = seat;
        countdown = TurnSeconds;
        aiThinkingSeat = -1;
        aiHasPending = false;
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

    private AiContext MakeContext(int seat)
    {
        int partner = (seat + 2) % 4;
        int partnerRemaining = finished.Contains(partner)
            ? 0 : hands[partner].Count;
        int opponentMin = 27;
        foreach (int o in new[] { (seat + 1) % 4, (seat + 3) % 4 })
            if (!finished.Contains(o))
                opponentMin = Mathf.Min(opponentMin, hands[o].Count);
        return new AiContext
        {
            PartnerWinning = lastPlaySeat == partner,
            PartnerRemaining = partnerRemaining,
            OpponentMinRemaining = opponentMin,
        };
    }

    private void ScheduleAi(int seat)
    {
        var ctx = MakeContext(seat);
        object prev = null;
        if (lastPlaySeat >= 0 && lastPlaySeat != seat)
            prev = lastPlayInfo;
        float complexity = hands[seat].Count / 27f +
            (prev == null ? 0.35f
                : (lastPlayInfo != null && lastPlayInfo.IsBomb ? 0.55f : 0.15f)) +
            (ctx.OpponentMinRemaining <= 2 || ctx.PartnerRemaining <= 2
                ? 0.2f : 0f);
        aiTimer = LanAdjustAiTimer(Mathf.Clamp(
            1.05f + complexity * 0.9f + (float)rng.NextDouble() * 0.25f,
            1.2f, 2.5f));
        aiThinkingSeat = seat;
        var decision = GuandanAI.Decide(hands[seat], prev, roundLevel, ctx);
        aiPendingCards = decision.Cards;
        aiHasPending = true;
    }

    private void PlayMine()
    {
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
            SndError(); broadcast = "这不是合法牌型，换一组合试试";
            RefreshStatic();
            return;
        }
        if (lastPlaySeat >= 0 && lastPlaySeat != 0 &&
            !GuandanEngine.CanBeat(cards, lastPlayInfo, roundLevel))
        {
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
        var info = GuandanEngine.Classify(cards, roundLevel);
        if (!info.Valid) return;
        aiThinkingSeat = -1;
        aiHasPending = false;
        firstMarkSeat = -1;
        bool wasBeat = lastPlaySeat >= 0 && lastPlaySeat != seat;
        int remaining = hands[seat].Count - cards.Count;
        if (info.IsBomb)
        {
            bombCount++;
        }
        // 牌型特效大字（炸弹/同花顺/钢板/连对/顺子/天王炸）
        string fx = FxWord(info, cards.Count);
        if (fx != "") ShowFx(fx);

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

        var ordered = GuandanEngine.OrderedGroup(cards, roundLevel);
        RemoveCards(seat, cards);
        lastPlaySeat = seat;
        lastPlayInfo = info;
        playedCards[seat] = ordered;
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
        aiHasPending = false;
        firstMarkSeat = -1;
        playedCards[seat] = new List<Card>();
        passFlag[seat] = true;
        comboName[seat] = "";
        passes++;
        bool cannot = GuandanEngine.HintList(hands[seat], lastPlayInfo,
            roundLevel).Count == 0;
        SetBubble(seat, cannot ? "要不起" : "不出");
        LanOnPass(seat);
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
        aiHasPending = false;
        if (finished.Count != 4) return;
        lastFinish = new List<int>(finished);
        var res = GuandanEngine.SettleRound(finished, teamLevelIdx, bombCount);
        matchOver = res.MatchWin;
        teamLevelIdx[0] = res.TeamLevelIdx[0];
        teamLevelIdx[1] = res.TeamLevelIdx[1];
        roundLevel = res.RoundLevel;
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
            settlementTitle = "🏆 " + winName + " 赢下整场！";
            settlementText = "打 A 成功，全场结束。点击下一局重新从打 2 开始。";
        }
        else
        {
            settlementTitle = winName + "获胜";
            settlementText = winName + "头游，队友第 " + res.PartnerRank +
                " 名，升 " + res.Up + " 级。下一局打 " +
                GuandanEngine.RankText(roundLevel) + "。";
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
        if (!IsMyTurn) return;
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
        var info = GuandanEngine.Classify(pick, roundLevel);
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
        if (sfCycleSuit == suit && sfCycleSig == sig)
            sfCycleIdx = (sfCycleIdx + 1) % groups.Count;
        else
        {
            sfCycleSuit = suit;
            sfCycleIdx = 0;
            sfCycleSig = sig;
        }
        SelectCards(groups[sfCycleIdx]);
        hintStep = 0;
        broadcast = "已选中 " + suit + " 同花顺（第 " + (sfCycleIdx + 1) +
            "/" + groups.Count + " 组），点「出牌」即可打出" +
            (groups.Count > 1 ? "；再点一次 " + suit + " 换下一组" : "");
        RefreshStatic();
        RefreshHand();
        RefreshAction();
    }

    private void SortToggle()
    {
        if (state != "table" || phase == "dealing") return;
        SndClick();
        grouped = !grouped;
        if (grouped)
        {
            RefreshGrouped();
            broadcast = "已一键理牌：按牌型组合分组，点整组选中、再点只留单张";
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
                aiHasPending = false;
                phase = "my";
                countdown = TurnSeconds;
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
        overlay = name;
        BuildOverlay();
        RefreshAction();
        RefreshClock();
    }

    private void CloseOverlay()
    {
        if (overlay == "lan") { LanCloseLobby(); return; }
        overlay = "";
        Clear(overlayLayer);
        if (state == "table")
        {
            RefreshAction();
            RefreshClock();
        }
        LanAfterCloseOverlay();
    }

    private void BuildOverlay()
    {
        Clear(overlayLayer);
        // 遮罩（吃点击，防点穿到牌桌）
        var dim = Panel(overlayLayer, W / 2f, H / 2f, W, H,
            new Color(0.01f, 0.08f, 0.12f, 0.55f), false, true);
        dim.raycastTarget = true;
        if (overlay == "settings") BuildSettings();
        else if (overlay == "rules") BuildRules();
        else if (overlay == "lan") BuildLanLobby();
    }

    private void OverlayPanel(float pw, float ph, string title)
    {
        float cy = SafeH / 2f;
        Panel(overlayLayer, W / 2f, cy, pw, ph, Gold);
        Panel(overlayLayer, W / 2f, cy, pw - 3f, ph - 3f,
            new Color(0.03f, 0.10f, 0.20f, 0.97f));
        Label(overlayLayer, "◆ " + title + " ◆", 24, GoldLight,
            W / 2f, cy - ph / 2f + 29f, 320, 32,
            TextAnchor.MiddleCenter, true);
    }

    private void BuildSettings()
    {
        float pw = Mathf.Min(800f, W - 48f);
        float ph = Mathf.Min(532f, SafeH - 8f);
        OverlayPanel(pw, ph, "设置");
        float cy0 = SafeH / 2f - ph / 2f;
        float ix = W / 2f - pw / 2f + 18f;
        float iw = pw - 36f;
        float y = cy0 + 14f + 30f + 10f + 2f;

        // 四个开关（两列）
        float colW = (iw - 10f) / 2f;
        SettingToggle(ix + colW / 2f, y + 26f, colW, "背景音乐",
            "牌桌背景乐", setBgm, v => { setBgm = v; SaveSettings(); StartBgm(); });
        SettingToggle(ix + colW + 10f + colW / 2f, y + 26f, colW,
            "音效与人物语音", "出牌与台词", setSfx,
            v => { setSfx = v; SaveSettings(); LanSyncSound(); SndClick(); SndHaptic(); });
        y += 62f;
        SettingToggle(ix + colW / 2f, y + 26f, colW, "显示帧率",
            "左上角帧数", setFps, v =>
            {
                setFps = v;
                SaveSettings();
                if (fpsText != null) fpsText.gameObject.SetActive(v);
            });
        SettingToggle(ix + colW + 10f + colW / 2f, y + 26f, colW,
            "震动反馈", "按钮触感", setVib, v => { setVib = v; SaveSettings(); LanSyncSound(); SndClick(); if (v) SndHaptic(60); });
        y += 62f;

        // 按钮风格两段式
        Panel(overlayLayer, W / 2f, y + 26f, iw, 52f,
            new Color(1f, 1f, 1f, 0.06f));
        Label(overlayLayer, "按钮风格", 16, Cream, ix + 56f + 60f, y + 19f,
            220, 20, TextAnchor.MiddleLeft);
        Label(overlayLayer, "首页 · 对局按钮 · 首出 · 信息框", 11,
            WithA(Cream, 0.6f), ix + 56f + 110f, y + 38f, 320, 16,
            TextAnchor.MiddleLeft);
        float segW = 118f;
        float segX = ix + iw - 14f - segW * 2f - 8f;
        string[] styles = { "guofeng", "esport" };
        string[] styleNames = { "国风金玉", "现代电竞" };
        for (int i = 0; i < 2; i++)
        {
            string sid = styles[i];
            bool sel = btnStyle == sid;
            float scx = segX + i * (segW + 8f) + segW / 2f;
            Color core = sid == "guofeng" ? Jade : EsportCore;
            Color ring = sid == "guofeng" ? Gold : Neon;
            Color fg = sid == "guofeng"
                ? GoldLight : new Color(0.75f, 0.95f, 1.0f);
            var go = new GameObject("StyleSeg", typeof(RectTransform),
                typeof(Image), typeof(Button));
            go.transform.SetParent(overlayLayer, false);
            Place(go, scx, y + 26f, segW, 34f);
            var img = go.GetComponent<Image>();
            img.sprite = roundedSprite;
            img.type = Image.Type.Sliced;
            img.color = WithA(ring, sel ? 1f : 0.45f);
            PanelIn(go.transform, 0, 0, segW - 3f, 31f, WithA(core, sel ? 1f : 0.6f));
            LabelIn(go.transform, styleNames[i], 14, WithA(fg, sel ? 1f : 0.75f),
                0, 0, segW, 30, TextAnchor.MiddleCenter, sel);
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() =>
            {
                btnStyle = sid;
                SaveSettings();
                BuildOverlay();
                if (state == "home") BuildHomeKeepOverlay();
                else RefreshTable();
            });
        }
        y += 62f;

        // 操作组大小滑杆 70–130
        Panel(overlayLayer, W / 2f, y + 26f, iw, 52f,
            new Color(1f, 1f, 1f, 0.06f));
        Label(overlayLayer, "出牌按钮与闹钟大小", 16, Cream,
            ix + 56f + 80f, y + 19f, 260, 20, TextAnchor.MiddleLeft);
        Label(overlayLayer, "70% – 130%", 11, WithA(Cream, 0.6f),
            ix + 56f + 60f, y + 38f, 220, 16, TextAnchor.MiddleLeft);
        var scaleLabel = Label(overlayLayer,
            Mathf.RoundToInt(setScale) + "%", 17, GoldLight,
            ix + iw - 42f, y + 26f, 70, 24);
        BuildSlider(ix + 330f + (iw - 330f - 110f) / 2f, y + 26f,
            iw - 330f - 110f, 70f, 130f, setScale, v =>
            {
                setScale = Mathf.Round(v);
                scaleLabel.text = Mathf.RoundToInt(setScale) + "%";
                SaveSettings();
                if (state == "table") { RefreshAction(); RefreshClock(); }
            });
        y += 62f;

        BuildUpdateSettingsRow(overlayLayer, W / 2f, y + 26f, iw);
        y += 62f;

        // 牌桌背景 4×2 网格
        float thumbW = (iw - 28f - 24f) / 4f;
        float thumbH = thumbW * 9f / 16f;
        Label(overlayLayer, "牌桌背景", 16, Cream, ix + 56f + 40f, y + 14f,
            180, 20, TextAnchor.MiddleLeft);
        Label(overlayLayer, "当前：" + TableBgNames[setBg], 11,
            WithA(Cream, 0.6f), ix + 56f + 60f, y + 30f, 220, 16,
            TextAnchor.MiddleLeft);
        float gridY = y + 44f;
        for (int i = 0; i < 8; i++)
        {
            int idx = i;
            int col = i % 4;
            int row = i / 4;
            float tcx = ix + 14f + col * (thumbW + 8f) + thumbW / 2f;
            float tcy = gridY + row * (thumbH + 22f) + thumbH / 2f;
            bool sel = idx == setBg;
            Panel(overlayLayer, tcx, tcy, thumbW + 4f, thumbH + 4f,
                sel ? Gold : WithA(Color.white, 0.22f));
            var tex = Tex("TableBgOval" + (idx + 1));
            GameObject thumbGo;
            if (tex != null)
            {
                thumbGo = TexImage(overlayLayer, tex, tcx, tcy, thumbW,
                    thumbH, true).gameObject;
            }
            else
            {
                thumbGo = Panel(overlayLayer, tcx, tcy, thumbW, thumbH,
                    NavyLight).gameObject;
            }
            var raw = thumbGo.GetComponent<RawImage>();
            if (raw != null) raw.raycastTarget = true;
            var img = thumbGo.GetComponent<Image>();
            if (img != null) img.raycastTarget = true;
            var btn = thumbGo.AddComponent<Button>();
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() =>
            {
                setBg = idx;
                SaveSettings();
                if (state == "table") RefreshTableBg();
                BuildOverlay();
            });
            if (sel)
                Label(overlayLayer, "✓", 14, GoldLight,
                    tcx + thumbW / 2f - 11f, tcy - thumbH / 2f + 11f,
                    22, 20, TextAnchor.MiddleCenter, true);
            Label(overlayLayer, TableBgNames[idx], 11,
                sel ? GoldLight : WithA(Cream, 0.75f), tcx,
                tcy + thumbH / 2f + 9f, thumbW, 15);
        }

        Btn(overlayLayer, "关闭", W / 2f, cy0 + ph - 35f, iw, 42f,
            true, 17, CloseOverlay);
    }

    // 首页换按钮风格后重建首页但保留设置浮层在最上
    private void BuildHomeKeepOverlay()
    {
        string keep = overlay;
        BuildHome();
        overlay = keep;
        BuildOverlay();
    }

    private void SettingToggle(float cx, float cy, float w, string title,
        string sub, bool value, Action<bool> onChange)
    {
        Panel(overlayLayer, cx, cy, w, 52f, new Color(1f, 1f, 1f, 0.06f));
        Label(overlayLayer, title, 16, Cream, cx - w / 2f + 56f + 70f,
            cy - 7f, 240, 20, TextAnchor.MiddleLeft);
        Label(overlayLayer, sub, 11, WithA(Cream, 0.6f),
            cx - w / 2f + 56f + 70f, cy + 12f, 240, 16, TextAnchor.MiddleLeft);
        // 开关：胶囊底 + 圆钮
        float tx = cx + w / 2f - 39.5f;
        var go = new GameObject("Toggle", typeof(RectTransform),
            typeof(Image), typeof(Button));
        go.transform.SetParent(overlayLayer, false);
        Place(go, tx, cy, 51f, 31f);
        var img = go.GetComponent<Image>();
        img.sprite = roundedSprite;
        img.type = Image.Type.Sliced;
        img.color = value ? new Color(0.20f, 0.78f, 0.35f)
            : new Color(0.35f, 0.38f, 0.43f);
        var knobGo = new GameObject("Knob", typeof(RectTransform),
            typeof(Image));
        knobGo.transform.SetParent(go.transform, false);
        PlaceIn(knobGo, value ? 10f : -10f, 0, 27f, 27f);
        var knob = knobGo.GetComponent<Image>();
        knob.sprite = circleSprite;
        knob.color = Color.white;
        knob.raycastTarget = false;
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.transition = Selectable.Transition.None;
        btn.onClick.AddListener(() =>
        {
            onChange(!value);
            BuildOverlay();
        });
    }

    private void BuildSlider(float cx, float cy, float w, float min,
        float max, float value, Action<float> onChange)
    {
        var go = new GameObject("Slider", typeof(RectTransform),
            typeof(Slider));
        go.transform.SetParent(overlayLayer, false);
        Place(go, cx, cy, w, 24f);

        var bgGo = new GameObject("Background", typeof(RectTransform),
            typeof(Image));
        bgGo.transform.SetParent(go.transform, false);
        Full(bgGo);
        var bgImg = bgGo.GetComponent<Image>();
        bgImg.sprite = roundedSprite;
        bgImg.type = Image.Type.Sliced;
        bgImg.color = new Color(1f, 1f, 1f, 0.3f);
        var bgRt = bgGo.GetComponent<RectTransform>();
        bgRt.offsetMin = new Vector2(0f, 10f);
        bgRt.offsetMax = new Vector2(0f, -10f);

        var fillArea = new GameObject("Fill Area", typeof(RectTransform));
        fillArea.transform.SetParent(go.transform, false);
        Full(fillArea);
        var faRt = fillArea.GetComponent<RectTransform>();
        faRt.offsetMin = new Vector2(5f, 10f);
        faRt.offsetMax = new Vector2(-15f, -10f);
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
        haRt.offsetMin = new Vector2(10f, 0f);
        haRt.offsetMax = new Vector2(-10f, 0f);
        var handleGo = new GameObject("Handle", typeof(RectTransform),
            typeof(Image));
        handleGo.transform.SetParent(handleArea.transform, false);
        var handleRt = handleGo.GetComponent<RectTransform>();
        handleRt.sizeDelta = new Vector2(26f, 26f);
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
        slider.value = value;
        slider.onValueChanged.AddListener(v => onChange(v));
    }

    private void BuildRules()
    {
        float pw = Mathf.Min(720f, W - 48f);
        float ph = SafeH - 36f;
        OverlayPanel(pw, ph, "掼蛋规则");

        // 滚动区
        float viewW = pw - 44f;
        float viewH = ph - 62f - 72f;
        float viewCy = SafeH / 2f - ph / 2f + 62f + viewH / 2f;
        var viewGo = new GameObject("RulesView", typeof(RectTransform),
            typeof(Image), typeof(Mask), typeof(ScrollRect));
        viewGo.transform.SetParent(overlayLayer, false);
        Place(viewGo, W / 2f, viewCy, viewW, viewH);
        var viewImg = viewGo.GetComponent<Image>();
        viewImg.color = new Color(1f, 1f, 1f, 0.04f);
        viewGo.GetComponent<Mask>().showMaskGraphic = false;

        string body = RulesText();
        var contentGo = new GameObject("Content", typeof(RectTransform),
            typeof(Text));
        contentGo.transform.SetParent(viewGo.transform, false);
        var contentRt = contentGo.GetComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0f, 1f);
        contentRt.anchorMax = new Vector2(1f, 1f);
        contentRt.pivot = new Vector2(0.5f, 1f);
        float contentH = 1020f;
        contentRt.sizeDelta = new Vector2(0f, contentH);
        contentRt.anchoredPosition = Vector2.zero;
        var text = contentGo.GetComponent<Text>();
        text.font = font;
        text.text = body;
        text.fontSize = 15;
        text.color = WithA(Cream, 0.92f);
        text.alignment = TextAnchor.UpperLeft;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.lineSpacing = 1.35f;
        text.raycastTarget = false;
        text.supportRichText = true;

        var scroll = viewGo.GetComponent<ScrollRect>();
        scroll.content = contentRt;
        scroll.viewport = viewGo.GetComponent<RectTransform>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 24f;

        Btn(overlayLayer, "知道了", W / 2f,
            SafeH / 2f + ph / 2f - 39f, 180f, 46f, true, 17, CloseOverlay);
    }

    private static string RulesText()
    {
        // 照 main.gd _rules_sections（单机版不含局域网联机章）
        return
            "<b><color=#FFDE7A>基本玩法</color></b>\n" +
            "◆ 四人两副牌（108 张），对家为一队，每人 27 张。\n" +
            "◆ 轮流出牌，逆时针进行，下家在右手边；先出完者为头游，其后依次二游、三游、末游。\n" +
            "◆ 快速开始只打一副牌立即结算；完整对局从打 2 开始升级，一路打到过 A 分胜负。\n\n" +
            "<b><color=#FFDE7A>牌型</color></b>\n" +
            "◆ 单张 / 对子 / 三张 / 三带二（三带二要整手出）。\n" +
            "◆ 顺子：5 张连续，A 可作最大，也可作最小（如 A 2 3 4 5）。\n" +
            "◆ 连对：3 对连续；钢板：2 组连续三张。\n" +
            "◆ 普通牌型只能管同类型、同张数的牌，比大小看主牌点数；炸弹可以管一切普通牌型。\n\n" +
            "<b><color=#FFDE7A>大小顺序</color></b>\n" +
            "◆ 单张大小：大王 > 小王 > 级牌 > A > K > Q > J > 10 > … > 3 > 2（级牌除外时）。\n" +
            "◆ 炸弹大小：4 张炸弹 < 5 张 < 同花顺 < 6 张 < 7 张 < 8 张 < 天王炸（4 张王）。\n" +
            "◆ 同张数炸弹之间比点数；同花顺按主牌点数比大小。\n\n" +
            "<b><color=#FFDE7A>逢人配</color></b>\n" +
            "◆ 红桃级牌是「逢人配」，是百搭牌，可以代替除大小王外的任意一张牌，凑对子、顺子、炸弹都可以。\n" +
            "◆ 逢人配单独打出时按级牌本身计算。\n\n" +
            "<b><color=#FFDE7A>进贡与抗贡</color></b>\n" +
            "◆ 上一局末游向头游进贡一张最大的牌（逢人配除外）；双下时两名输家各进一张最大的牌，大牌给头游、小牌给二游。\n" +
            "◆ 赢家回一张不大于 10 的小牌给进贡者（还贡）；没有不大于 10 的牌时回最小的一张。\n" +
            "◆ 进贡方手中有两张大王可以抗贡（双下时两名输家合计两张大王也可抗贡），免除进贡；无人进贡时由头游先出。\n" +
            "◆ 进贡的人先出牌（双贡时进大牌的人先出）。\n\n" +
            "<b><color=#FFDE7A>升级与打 A</color></b>\n" +
            "◆ 双下（包揽头游、二游）：升 3 级；头游 + 三游：升 2 级；头游 + 末游：升 1 级。\n" +
            "◆ 从打 2 开始逐级上升，打到 A 时必须拿到头游且对家不是末游才能过 A 获胜，否则继续打 A。\n" +
            "◆ 三把不过 A 则退回打 2 重新开始（以游戏内结算提示为准）。\n\n" +
            "<b><color=#FFDE7A>接风</color></b>\n" +
            "◆ 头游出完最后一手牌无人管得起时，由其对家接风领出下一轮。\n" +
            "◆ 若对家也已出完，则由下家领出。\n\n" +
            "<b><color=#FFDE7A>操作小贴士</color></b>\n" +
            "◆ 点按手牌选牌，点空白处取消选择。\n" +
            "◆ 花色按钮一键选取该花色的同花顺；「理牌」按牌型分组显示。\n" +
            "◆ 出牌操作组固定居中、己方回合才显示，大小在设置里调整；每回合 15 秒，超时自动处理。\n" +
            "◆ 托管后由 AI 代打，点手牌或右下「托管中」按钮随时接管。";
    }

    private void ShowSettlement()
    {
        phase = "settlement";
        Clear(overlayLayer);
        var dim = Panel(overlayLayer, W / 2f, H / 2f, W, H,
            new Color(0f, 0f, 0f, 0.5f), false, true);
        dim.raycastTarget = true;
        float pw = Mathf.Min(560f, W - 48f);
        float ph = Mathf.Min(300f, SafeH - 24f);
        float cy = SafeH / 2f;
        Panel(overlayLayer, W / 2f, cy, pw, ph, Gold);
        Panel(overlayLayer, W / 2f, cy, pw - 3f, ph - 3f, Navy);
        Label(overlayLayer, settlementTitle, 32, GoldLight, W / 2f,
            cy - ph / 2f + 48f, pw - 48f, 42,
            TextAnchor.MiddleCenter, true);
        Label(overlayLayer, settlementText, 16, Cream, W / 2f,
            cy - 6f, pw - 72f, ph - 150f);
        float by = cy + ph / 2f - 53f;
        if (mode == "quick")
        {
            float bw = Mathf.Min(210f, (pw - 72f - 16f) / 2f);
            Btn(overlayLayer, "再来一局", W / 2f - bw / 2f - 8f, by, bw, 50f,
                true, 20, PlayAgainQuick);
            Btn(overlayLayer, "回到首页", W / 2f + bw / 2f + 8f, by, bw, 50f,
                false, 20, GoHome);
        }
        else
        {
            string label = matchOver ? "重新开赛" : "下一局";
            Btn(overlayLayer, label, W / 2f - 118f, by, 220f, 50f,
                true, 20, NextRound);
            Btn(overlayLayer, "回到首页", W / 2f + 118f, by, 220f, 50f,
                false, 20, GoHome);
        }
        RefreshTable();
    }

    // ------------------------------------------------------------ 每帧更新
    private void Update()
    {
        float dt = Time.deltaTime;
        time += dt;
        LanUpdate(dt);
        InputUpdate();

        // 屏幕尺寸/安全区变化（左右横屏翻转）→ 重算并重排
        if (Screen.width != lastScreenW || Screen.height != lastScreenH ||
            Screen.safeArea != lastSafeArea)
        {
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

        if (toastUntil > 0f && time > toastUntil)
        {
            toastRoot.SetActive(false);
            toastUntil = -1f;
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

        if (UpdateExtras(dt)) return;
        if (state == "home") return;
        if (state != "table") return;

        // 特效大字淡出
        if (fxT >= 0f)
        {
            fxT += dt;
            if (fxLabel != null)
            {
                float a = fxT < 0.15f ? fxT / 0.15f
                    : Mathf.Clamp01(1f - (fxT - 0.9f) / 0.5f);
                fxLabel.color = WithA(GoldLight, a);
                float s = 1f + 0.12f * Mathf.Clamp01(fxT / 0.18f);
                fxLabel.transform.localScale = new Vector3(s, s, 1f);
            }
            if (fxT > 1.4f)
            {
                fxT = -1f;
                if (phase != "tribute") Clear(fxLayer);
            }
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

        // AI 思考省略号动画
        if (thinkingText != null)
        {
            int dots = 1 + (int)(time * 2.5f) % 3;
            thinkingText.text = new string('·', dots);
        }

        if (overlay != "") return; // 设置/规则打开时暂停对局计时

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
                    if (!LanGuestTributeDone()) BeginTurn(pendingLeader);
                }
                break;
            case "my":
                countdown -= dt;
                UpdateClockVisual();
                if (countdown <= 0f) OnTimeout();
                break;
            case "ai":
                countdown = Mathf.Max(0f, countdown - dt);
                UpdateClockVisual();
                aiTimer -= dt;
                if (aiTimer <= 0f && aiHasPending)
                {
                    int seat = currentSeat;
                    var cards = aiPendingCards;
                    aiHasPending = false;
                    if (cards == null || cards.Count == 0)
                        DoPass(seat);
                    else
                        DoPlay(seat, cards);
                }
                break;
            case "settling":
                settleDelay -= dt;
                if (settleDelay <= 0f)
                {
                    settleDelay = -1f;
                    ShowSettlement();
                }
                break;
        }
    }

    // 发牌动画：0.14 起每 24ms 发一手（共 56 手）飞行 0.38s，
    // 计数分 7 批 +4，1.86 理牌（手牌出现），2.48 首出徽章，2.82 结束。
    private void UpdateDealing(float dt)
    {
        float prevT = dealT;
        dealT += dt;
        DealSounds(prevT, dealT);
        Vector2 from = new Vector2(W / 2f, SafeH * 0.42f);
        int[] seatOrder = { 0, 3, 2, 1 }; // 逆时针发牌方向
        for (int i = 0; i < dealBacks.Count; i++)
        {
            float start = 0.14f + i * 0.024f;
            float t = (dealT - start) / 0.38f;
            var rt = dealBacks[i];
            if (rt == null) continue;
            if (t < 0f || t >= 1f)
            {
                if (rt.gameObject.activeSelf) rt.gameObject.SetActive(false);
                continue;
            }
            if (!rt.gameObject.activeSelf) rt.gameObject.SetActive(true);
            int seat = seatOrder[i % 4];
            Vector2 to = seat == 0
                ? new Vector2(W / 2f, HandTop() + HandH() / 2f)
                : SeatCenter(seat);
            float e = 1f - Mathf.Pow(1f - t, 3f); // easeOutCubic
            Vector2 pos = Vector2.Lerp(from, to, e);
            pos.y -= Mathf.Sin(t * Mathf.PI) * 26f; // 抛物线弧
            rt.anchoredPosition = new Vector2(pos.x - W / 2f, H / 2f - pos.y);
            float s = Mathf.Lerp(0.55f, 1f, e);
            rt.localScale = new Vector3(s, s, 1f);
            rt.localRotation = Quaternion.Euler(0f, 0f,
                Mathf.Lerp(-14f, 0f, e) * (seat == 1 ? -1f : 1f));
        }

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
        if (!dealHandShown && dealT >= 1.86f)
        {
            dealHandShown = true;
            RefreshHand();
        }
        if (firstMarkRoot != null)
            firstMarkRoot.SetActive(dealT >= 2.48f);
        if (dealT >= DealTotal) FinishDeal();
    }

    private void UpdateFloatCards(float dt)
    {
        for (int i = 0; i < floatCards.Count; i++)
        {
            var rt = floatCards[i];
            if (rt == null) continue;
            var drag = rt.GetComponent<FloatCardDrag>();
            if (drag != null && drag.Dragging) continue;
            Vector2 pos = rt.anchoredPosition + floatVel[i] * dt;
            Vector2 vel = floatVel[i];
            float maxX = W / 2f - 44f;
            float maxY = H / 2f - 52f;
            if (pos.x < -maxX || pos.x > maxX)
            {
                vel.x = -vel.x;
                pos.x = Mathf.Clamp(pos.x, -maxX, maxX);
            }
            if (pos.y < -maxY || pos.y > maxY)
            {
                vel.y = -vel.y;
                pos.y = Mathf.Clamp(pos.y, -maxY, maxY);
            }
            floatVel[i] = vel;
            rt.anchoredPosition = pos;
            rt.localRotation = Quaternion.Euler(0f, 0f,
                rt.localEulerAngles.z + vel.x * dt * 0.06f);
        }
    }
}

// 首页漂浮牌拖动（松手后继续按原速度飘，不回原位）
public class FloatCardDrag : MonoBehaviour, IBeginDragHandler, IDragHandler,
    IEndDragHandler
{
    public Main Main;
    public bool Dragging { get; private set; }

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
//   AI 出牌（1.2–2.5s 思考）、15 秒倒计时+超时处理、托管、进贡/抗贡、
//   接风、结算（快速/完整/打 A/重新开赛）、设置（BGM/音效/震动/帧率/
//   按钮风格/操作组大小/牌桌背景，PlayerPrefs 持久化）、规则简版滚动页、
//   气泡、牌型特效大字、BGM 播放、横屏双向自由翻+安全区适配。
// 未移植（后续）：局域网联机（首页按钮占位提示）、人物语音 VoiceData
//   与音效（setSfx 只存开关）、启动动画、滑动选牌/长按选单张（理牌用
//   点按两段式近似）、按住空白透明看牌、首页漂浮牌金色粒子轨迹与
//   陀螺仪、状态栏（时间/电量）、更新检测/更新日志/开源许可页、
//   倒计时闹钟图标与脉冲、首出徽章滑入动画（简化为显示）。
