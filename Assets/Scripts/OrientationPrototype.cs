using UnityEngine;
using UnityEngine.UI;

// 方向原型：横屏双向自由翻 + 牌桌图全屏 + 方向读数
// 验证目标：启动灵动岛在左、左右横屏各翻一次到位、不双翻、不卡边
public class OrientationPrototype : MonoBehaviour
{
    private Text _label;

    private void Awake()
    {
        // 只允许左右横屏，禁止竖屏，系统按姿态自由翻
        Screen.orientation = ScreenOrientation.AutoRotation;
        Screen.autorotateToPortrait = false;
        Screen.autorotateToPortraitUpsideDown = false;
        Screen.autorotateToLandscapeLeft = true;
        Screen.autorotateToLandscapeRight = true;

        var canvasGo = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler));
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1917, 884);
        scaler.matchWidthOrHeight = 0.5f;

        var bgGo = new GameObject("TableBg", typeof(RectTransform), typeof(RawImage));
        bgGo.transform.SetParent(canvasGo.transform, false);
        var bgRect = bgGo.GetComponent<RectTransform>();
        bgRect.anchorMin = Vector2.zero;
        bgRect.anchorMax = Vector2.one;
        bgRect.offsetMin = Vector2.zero;
        bgRect.offsetMax = Vector2.zero;
        bgGo.GetComponent<RawImage>().texture = Resources.Load<Texture2D>("TableBgOval1");

        var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
        labelGo.transform.SetParent(canvasGo.transform, false);
        var labelRect = labelGo.GetComponent<RectTransform>();
        labelRect.anchorMin = new Vector2(0.5f, 0.5f);
        labelRect.anchorMax = new Vector2(0.5f, 0.5f);
        labelRect.sizeDelta = new Vector2(1400, 300);
        _label = labelGo.GetComponent<Text>();
        _label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        _label.fontSize = 64;
        _label.alignment = TextAnchor.MiddleCenter;
        _label.color = Color.white;
    }

    private void Update()
    {
        _label.text = "Orientation: " + Screen.orientation
            + "\n" + Screen.width + " x " + Screen.height
            + "\nSafeArea x=" + Screen.safeArea.x.ToString("F0");
    }
}
