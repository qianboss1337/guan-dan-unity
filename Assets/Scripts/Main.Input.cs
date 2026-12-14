// 滑动选牌/长按/按住空白透明 + 发牌音效调度 + 按钮音 helper。
// 算法照 Godot main.gd _press/_drag/_release 与 SOUND_SLIDE_SPEC.md。
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public partial class Main
{
    private string pressKind = "";
    private Vector2 pressPos;
    private float pressTime;
    private int pressCardIdx = -1;
    private int pressGroupCol = -1;
    private bool pressGroupWasAll;
    private readonly HashSet<int> pressGroupVisited = new HashSet<int>();
    private bool pressLongDone;
    private bool swipeMode;
    private int slideLast = -1;
    private bool peek;
    private int pressFinger = -999;
    private RectTransform canvasRt;
    private float dealPrevT;

    private void SndClick() { LanSyncSound(); if (lanSound != null) lanSound.Click(); }
    private void SndError() { LanSyncSound(); if (lanSound != null) lanSound.Error(); }
    private void SndHaptic(int ms = 25) { LanSyncSound(); if (setVib && lanSound != null) lanSound.Haptic(ms); }
    private void ClickHaptic() { SndClick(); SndHaptic(); }

    private void DealSounds(float prev, float now)
    {
        if (lanSound == null) return;
        LanSyncSound();
        for (int e = 0; e < 56; e += 8)
        {
            float at = 0.14f + e * 0.024f;
            if (prev < at && now >= at) lanSound.DealWhoosh();
            if (prev < at + 0.38f && now >= at + 0.38f) lanSound.DealLand();
        }
        foreach (float at in new[] { 1.86f, 2.14f, 2.48f })
            if (prev < at && now >= at) lanSound.DealLand();
    }

    private bool IsSel(int i)
    {
        return i >= 0 && i < Hand.Count && Hand[i].Id.HasValue &&
            selectedIds.Contains(Hand[i].Id.Value);
    }
    private void SetSel(int i, bool v)
    {
        if (i < 0 || i >= Hand.Count || !Hand[i].Id.HasValue) return;
        if (v) selectedIds.Add(Hand[i].Id.Value);
        else selectedIds.Remove(Hand[i].Id.Value);
    }

    // 手牌矩形（与 RefreshHand 同公式），返回每张中心
    private List<Vector2> HandCenters(out float cw, out float ch)
    {
        cw = CardW(); ch = cw * 1.42f;
        var centers = new List<Vector2>();
        float bottom = HandTop() + HandH() - 6f;
        var hand = Hand;
        if (!grouped)
        {
            float avail = W - 24f - safeM * 2f;
            float step = hand.Count > 1
                ? Mathf.Min(cw * 0.64f, (avail - cw) / (hand.Count - 1)) : 0f;
            float total = cw + step * Mathf.Max(0, hand.Count - 1);
            float x0 = (W - total) / 2f;
            for (int i = 0; i < hand.Count; i++)
                centers.Add(new Vector2(x0 + i * step + cw / 2f,
                    bottom - ch / 2f - (IsSel(i) ? 12f : 0f)));
        }
        else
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
                stepY = Mathf.Max(6f, Mathf.Min(stepY, (capH - ch) / (maxCount - 1)));
            int idx = 0;
            for (int col = 0; col < groupedGroups.Count; col++)
            {
                float gx = x0 + col * (cw + gap) + cw / 2f;
                for (int row = 0; row < groupedGroups[col].Cards.Count; row++)
                {
                    centers.Add(new Vector2(gx,
                        bottom - ch / 2f - row * stepY - (IsSel(idx) ? 8f : 0f)));
                    idx++;
                }
            }
        }
        return centers;
    }

    private int HandIndexAt(Vector2 pos)
    {
        float cw, ch;
        var centers = HandCenters(out cw, out ch);
        int best = -1;
        for (int i = 0; i < centers.Count; i++)
            if (Mathf.Abs(pos.x - centers[i].x) <= cw / 2f + 2f &&
                Mathf.Abs(pos.y - centers[i].y) <= ch / 2f + 2f)
                best = i; // 下标最大者（照 Godot）
        return best;
    }

    private int GroupColAt(Vector2 pos)
    {
        float cw, ch;
        var centers = HandCenters(out cw, out ch);
        int idx = 0;
        for (int col = 0; col < groupedGroups.Count; col++)
        {
            if (idx < centers.Count)
            {
                float left = centers[idx].x - cw / 2f;
                if (pos.x >= left - 1f && pos.x <= left + cw + 1f) return col;
            }
            idx += groupedGroups[col].Cards.Count;
        }
        return -1;
    }

    private int ColStart(int col)
    {
        int s = 0;
        for (int c = 0; c < col && c < groupedGroups.Count; c++)
            s += groupedGroups[c].Cards.Count;
        return s;
    }

    // 按住空白透明（照 Godot peek）：只手牌 + 理牌标签 alpha 0.4
    // （_draw_hand 里 alpha 只传给 _draw_card 与标签），手牌层里
    // 的大字（「取消托管」「对家的牌」「当前没有大过上家的牌」）
    // 照 Godot _gold_big_text 不淡；隐藏操作组与倒计时
    // （_draw_action_cluster/_draw_clock 均 not peek 才画）；
    // 徽章/底栏/出牌区/气泡保持不透明。
    private void SetPeek(bool on)
    {
        peek = on;
        ApplyPeekAlpha();
        if (actionLayer != null) actionLayer.gameObject.SetActive(!on);
        if (clockLayer != null) clockLayer.gameObject.SetActive(!on);
    }

    // 逐个手牌层子件调 alpha：大字标签（Label 字号 2 倍存储，
    // 大字 >=16pt 即 fontSize>=32，理牌标签 10pt 即 20）保持
    // 不透明，其余（牌、标签底板/文字）peek 时 0.4。按住期间
    // RefreshHand 重建的新子件靠 InputUpdate 每帧重套。
    private void ApplyPeekAlpha()
    {
        if (handLayer != null)
        {
            var layerCg = handLayer.GetComponent<CanvasGroup>();
            if (layerCg != null) layerCg.alpha = 1f; // 整层不再淡
            foreach (Transform child in handLayer)
            {
                var t = child.GetComponent<Text>();
                bool bigText = t != null && t.fontSize >= 32;
                var cg = child.GetComponent<CanvasGroup>();
                if (cg == null)
                    cg = child.gameObject.AddComponent<CanvasGroup>();
                cg.blocksRaycasts = false;
                cg.interactable = false;
                cg.alpha = peek && !bigText ? 0.4f : 1f;
            }
        }
        // 徽章/底栏/出牌区/气泡不透明（清掉可能残留的 alpha）
        foreach (var layer in new[] { tableStaticLayer, bubbleLayer })
        {
            if (layer == null) continue;
            var cg = layer.GetComponent<CanvasGroup>();
            if (cg != null) cg.alpha = 1f;
        }
    }

    // 屏幕坐标 -> pt 坐标（原点左上、y 向下）：按画布实际尺寸
    // canvasRt.rect 归一化换算到 W×H pt 空间，不假设画布宽就是
    // 956（CanvasScaler 实际 rect 随屏幕宽高比变化）。
    private Vector2 ScreenToPt(Vector2 screen)
    {
        if (canvasRt == null) return Vector2.zero;
        Vector2 local;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(
            canvasRt, screen, null, out local);
        float cw = canvasRt.rect.width;
        float ch = canvasRt.rect.height;
        if (cw <= 0f || ch <= 0f)
            return new Vector2(local.x + W / 2f, H / 2f - local.y);
        return new Vector2(
            (local.x + cw / 2f) / cw * W,
            (ch / 2f - local.y) / ch * H);
    }

    private bool HitButton(Vector2 screen)
    {
        if (EventSystem.current == null) return false;
        var data = new PointerEventData(EventSystem.current) { position = screen };
        var results = new List<RaycastResult>();
        EventSystem.current.RaycastAll(data, results);
        foreach (var r in results)
        {
            var btn = r.gameObject.GetComponentInParent<UnityEngine.UI.Button>();
            if (btn != null && btn.interactable) return true;
            if (r.gameObject.GetComponentInParent<FloatCardDrag>() != null) return true;
            if (r.gameObject.GetComponentInParent<UnityEngine.UI.InputField>() != null) return true;
            if (r.gameObject.GetComponentInParent<UnityEngine.UI.Slider>() != null) return true;
            // 浮层遮罩等 raycast 图形：占位不选牌
            var g = r.gameObject.GetComponent<UnityEngine.UI.Graphic>();
            if (g != null && g.raycastTarget && overlay != "") return true;
        }
        return false;
    }

    private void InputUpdate()
    {
        if (peek) ApplyPeekAlpha(); // 按住期间手牌重建也要保持透明
        // 长按选单张（理牌；托管中不选牌）
        if (!trustee && pressKind == "group" && !pressLongDone &&
            time - pressTime >= 0.4f && pressCardIdx >= 0)
        {
            pressLongDone = true;
            SetSel(pressCardIdx, !IsSel(pressCardIdx));
            hintStep = 0;
            SndClick();
            RefreshHand(); RefreshAction();
        }

        Vector2 screen; int phase; // 0 down 1 move 2 up
        if (Input.touchCount > 0)
        {
            var t = Input.GetTouch(0);
            if (pressFinger == -999 && t.phase == TouchPhase.Began)
                pressFinger = t.fingerId;
            if (t.fingerId != pressFinger) return;
            screen = t.position;
            phase = t.phase == TouchPhase.Began ? 0
                : (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) ? 2 : 1;
        }
        else if (Input.GetMouseButtonDown(0)) { screen = Input.mousePosition; phase = 0; }
        else if (Input.GetMouseButtonUp(0)) { screen = Input.mousePosition; phase = 2; }
        else if (Input.GetMouseButton(0) && pressKind != "") { screen = Input.mousePosition; phase = 1; }
        else return;

        Vector2 pos = ScreenToPt(screen);
        if (phase == 0) OnPress(pos, screen);
        else if (phase == 1) OnDrag(pos);
        else { OnRelease(pos); pressFinger = -999; }
    }

    private void OnPress(Vector2 pos, Vector2 screen)
    {
        LanSyncSound();
        if (lanSound != null) lanSound.StartBgm();
        pressPos = pos; pressTime = time;
        pressLongDone = false; pressGroupCol = -1; pressCardIdx = -1;
        pressGroupVisited.Clear();
        pressKind = "blank";
        if (state != "table" || overlay != "" || phase == "dealing" ||
            phase == "settling" || phase == "settlement" || phase == "idle")
        { pressKind = "button"; return; }
        if (HitButton(screen)) { pressKind = "button"; return; }

        if (trustee)
        {
            // 托管拦截全部选牌：点到牌面任何位置（理牌列顶、选中
            // 抬升等伸出手牌带的部分）都不选牌。手牌带内短按 =
            // 取消托管（照 Godot trustee_hand），带外只 peek。
            pressKind = pos.y > HandTop() && pos.y < SafeH - 46f
                ? "trustee_hand" : "blank";
            if (phase == "my" || phase == "ai") SetPeek(true);
            return;
        }
        int idx = HandIndexAt(pos);
        if (idx >= 0 && (phase == "my" || phase == "ai" || phase == "tribute"))
        {
            if (noBeat && IsMyTurn)
            {
                selectedIds.Clear();
                pressKind = "";
                PassMine();
                return;
            }
            if (grouped)
            {
                pressKind = "group";
                pressCardIdx = idx;
                pressGroupCol = GroupColAt(pos);
                pressGroupWasAll = false;
                if (pressGroupCol >= 0)
                {
                    int s = ColStart(pressGroupCol);
                    pressGroupWasAll = groupedGroups[pressGroupCol].Cards.Count > 0;
                    for (int i = 0; i < groupedGroups[pressGroupCol].Cards.Count; i++)
                        if (!IsSel(s + i)) pressGroupWasAll = false;
                }
            }
            else
            {
                pressKind = "hand";
                swipeMode = !IsSel(idx);
                SetSel(idx, swipeMode);
                slideLast = idx;
                hintStep = 0;
                SndClick(); SndHaptic();
                RefreshHand(); RefreshAction();
            }
            return;
        }
        if (phase == "my" || phase == "ai") SetPeek(true);
    }

    private void OnDrag(Vector2 pos)
    {
        if (trustee) return; // 按压中途开托管，滑动不再选牌
        if (pressKind == "hand")
        {
            int idx = HandIndexAt(pos);
            if (idx >= 0 && slideLast >= 0 && idx != slideLast)
            {
                for (int i = Mathf.Min(slideLast, idx);
                     i <= Mathf.Max(slideLast, idx); i++)
                    SetSel(i, swipeMode);
                slideLast = idx;
                hintStep = 0;
                RefreshHand(); RefreshAction();
            }
        }
        else if (pressKind == "group" && !pressLongDone)
        {
            int col = GroupColAt(pos);
            if (col >= 0 && pressGroupCol >= 0 && col != pressGroupCol)
            {
                bool changed = false;
                for (int c = Mathf.Min(pressGroupCol, col);
                     c <= Mathf.Max(pressGroupCol, col); c++)
                {
                    if (pressGroupVisited.Contains(c)) continue;
                    pressGroupVisited.Add(c);
                    int s = ColStart(c);
                    for (int i = 0; i < groupedGroups[c].Cards.Count; i++)
                        if (IsSel(s + i) != !pressGroupWasAll)
                        { SetSel(s + i, !pressGroupWasAll); changed = true; }
                }
                if (changed)
                {
                    hintStep = 0;
                    SndClick(); SndHaptic();
                    RefreshHand(); RefreshAction();
                }
            }
        }
    }

    private void OnRelease(Vector2 pos)
    {
        float held = time - pressTime;
        float dist = Vector2.Distance(pos, pressPos);
        if (!trustee && pressKind == "group" && !pressLongDone && held < 0.4f &&
            dist < 24f && pressGroupCol >= 0)
        {
            int s = ColStart(pressGroupCol);
            int n = groupedGroups[pressGroupCol].Cards.Count;
            if (n > 1 && pressGroupWasAll)
            {
                for (int i = 0; i < n; i++) SetSel(s + i, s + i == pressCardIdx);
            }
            else
            {
                for (int i = 0; i < n; i++) SetSel(s + i, !pressGroupWasAll);
            }
            hintStep = 0;
            SndClick(); SndHaptic();
            RefreshHand(); RefreshAction();
        }
        else if (pressKind == "blank" && held < 0.25f && dist < 10f &&
            state == "table" && overlay == "" && !trustee)
        {
            if (noBeat && IsMyTurn) { selectedIds.Clear(); PassMine(); }
            else if (selectedIds.Count > 0)
            {
                selectedIds.Clear();
                hintStep = 0;
                RefreshHand(); RefreshAction();
            }
        }
        else if (pressKind == "trustee_hand" && held < 0.25f && dist < 10f)
        {
            SetTrustee(false);
        }
        SetPeek(false);
        pressKind = "";
        slideLast = -1;
    }
}
