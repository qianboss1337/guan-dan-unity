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
    private bool pressNarrowing;
    private int pressCardId = -1;
    private bool pressGroupDragged;
    // 整组选中后逐张累积（点几张选几张）：记录正在收窄的
    // 组合列及其已保留子集。列的牌 id 集合与当前选中子集都
    // 与记录一致才算延续收窄；提示/空白清空/出牌等外部改动
    // 会让子集对不上，自动失效，不会误入累积模式。
    private int narrowCol = -1;
    private readonly HashSet<int> narrowColIds = new HashSet<int>();
    private readonly HashSet<int> narrowSelIds = new HashSet<int>();
    private readonly HashSet<int> pressGroupVisited = new HashSet<int>();
    private bool pressLongDone;
    private bool pressMovedFar;
    // 上下滑动选牌：理牌列内纵向刷选单张（横滑是整列选/取消，
    // 两者按起手方向锁定，互不干扰）。pressDragMode 0 未定
    // 1 纵向 2 横向；纵向刷过的牌记 visited，只刷一次不回滚。
    private int pressDragMode;
    private int pressGroupRow = -1;
    private int groupSlideLastRow = -1;
    private readonly HashSet<int> pressCardVisited =
        new HashSet<int>();
    private bool swipeMode;
    private int slideLast = -1;
    private bool peek;
    // peek 透明缓存：手牌层子件的 CanvasGroup 与是否大字。
    // 松手/防御性 SetPeek(false) 在 peek 本就关时直接短路，
    // 不再每次遍历手牌层逐个 GetComponent；按住期间手牌
    // 重建（旧子件销毁使缓存项变 null 或子件数变化）才重建缓存。
    private readonly List<CanvasGroup> peekGroups =
        new List<CanvasGroup>();
    private readonly List<bool> peekGroupBigText =
        new List<bool>();
    private bool peekApplied;
    private int peekCacheChildCount = -1;
    private int pressFinger = -999;
    // 按压开始时的理牌列签名（每列牌 id 集合）。长按/滑动/
    // 释放前复核：期间快照重组/手牌变化导致列对不上就取消
    // 本次按压，不按旧列号误选。
    private ulong pressGroupedSig;
    private bool pressGroupedSigValid;
    private readonly List<Vector2> handCentersCache =
        new List<Vector2>();
    private PointerEventData hitData;
    private readonly List<RaycastResult> hitResults =
        new List<RaycastResult>();
    // 第二指拦截：按压进行中后落下的手指登记在此，守卫射线
    // 器对这些 pointerId 不返回任何命中，按钮点不响、漂浮牌
    // 拖不动；手指抬起且从触摸列表消失后才解除（保证抬起
    // 那一帧的 click 也被拦住）。
    private static readonly HashSet<int> blockedPointers =
        new HashSet<int>();
    private bool guardRaycasterInstalled;

    public static bool IsBlockedPointer(int pointerId)
    {
        return blockedPointers.Contains(pointerId);
    }

    private void EnsureGuardRaycaster()
    {
        if (guardRaycasterInstalled || canvasRt == null) return;
        guardRaycasterInstalled = true;
        var old = canvasRt.GetComponent<GraphicRaycaster>();
        if (old != null && !(old is GuandanGuardRaycaster))
        {
            Object.DestroyImmediate(old);
            canvasRt.gameObject.AddComponent<GuandanGuardRaycaster>();
        }
    }

    // 理牌列签名（FNV 哈希，无分配；原拼字符串，滑动/长按
    // 复核每帧都拼一遍）
    private ulong GroupedSig()
    {
        ulong h = 14695981039346656037UL;
        if (!grouped) return h;
        foreach (var g in groupedGroups)
        {
            foreach (var c in g.Cards)
                h = SigMix(h, c.Id.HasValue ? c.Id.Value + 2 : 1);
            h = SigMix(h, -1);
        }
        return h;
    }

    // 理牌列在按压期间被重组（快照/手牌变化）：按按下那张牌
    // 的 id 重新定位所在列并同步签名，滑动继续，不整次作废。
    // 牌已不在手牌里才返回 false。
    private bool ResyncPressGroup()
    {
        if (!grouped || pressCardId < 0) return false;
        for (int col = 0; col < groupedGroups.Count; col++)
        {
            bool found = false;
            foreach (var c in groupedGroups[col].Cards)
                if (c.Id.HasValue && c.Id.Value == pressCardId)
                    found = true;
            if (!found) continue;
            pressGroupCol = col;
            pressGroupRow = -1;
            for (int r = 0; r < groupedGroups[col].Cards.Count; r++)
                if (groupedGroups[col].Cards[r].Id.HasValue &&
                    groupedGroups[col].Cards[r].Id.Value == pressCardId)
                    pressGroupRow = r;
            if (groupSlideLastRow >= groupedGroups[col].Cards.Count)
                groupSlideLastRow = groupedGroups[col].Cards.Count - 1;
            pressGroupedSig = GroupedSig();
            pressGroupedSigValid = true;
            pressGroupWasAll = groupedGroups[col].Cards.Count > 0;
            foreach (var c in groupedGroups[col].Cards)
                if (!c.Id.HasValue ||
                    !selectedIds.Contains(c.Id.Value))
                    pressGroupWasAll = false;
            pressNarrowing = IsNarrowingCol(col);
            pressGroupVisited.Clear();
            return true;
        }
        return false;
    }

    // 按压状态复核：状态/浮层/阶段/托管已变，本次按压作废
    // （返回 false），防长按/释放时按旧状态误选；理牌列只是
    // 被重组时按牌 id 重新定位，滑动不因此失效
    private bool PressStillValid(bool needGrouped)
    {
        if (state != "table" || overlay != "" || trustee) return false;
        if (phase != "my" && phase != "ai" && phase != "tribute")
            return false;
        if (needGrouped)
        {
            if (!grouped) return false;
            if (pressGroupedSigValid && GroupedSig() != pressGroupedSig
                && !ResyncPressGroup())
                return false;
            if (pressGroupCol < 0
                || pressGroupCol >= groupedGroups.Count)
                return false;
            bool inCol = false;
            foreach (var c in groupedGroups[pressGroupCol].Cards)
                if (c.Id.HasValue && c.Id.Value == pressCardId)
                    inCol = true;
            if (!inCol) return false;
        }
        return true;
    }
    private RectTransform canvasRt;
    private float dealPrevT;

    // 音效/震动绝不抛错打断按钮逻辑：21:21 日志震动
    // P/Invoke 异常让设置页关闭钮的 CloseOverlay 永不
    // 执行（关不掉）。这里全吞，按钮动作照常走。
    private void SndClick()
    {
        try { LanSyncSound(); if (lanSound != null) lanSound.Click(); }
        catch (System.Exception) { }
    }
    private void SndError()
    {
        try { LanSyncSound(); if (lanSound != null) lanSound.Error(); }
        catch (System.Exception) { }
    }
    private void SndHaptic(int ms = 25)
    {
        try
        {
            LanSyncSound();
            if (setVib && lanSound != null) lanSound.Haptic(ms);
        }
        catch (System.Exception) { }
    }
    private void ClickHaptic() { SndClick(); SndHaptic(); }

    private void DealSounds(float prev, float now)
    {
        if (lanSound == null) return;
        LanSyncSound();
        // 扇面展开呼啸 + 逐张剥落飞牌/落牌（与 UpdateDealing 同步）
        if (prev < 0.10f && now >= 0.10f) lanSound.DealWhoosh();
        for (int i = 0; i < 36; i += 4)
        {
            float at = 1.75f + i * 0.052f;
            if (prev < at && now >= at) lanSound.DealWhoosh();
            if (prev < at + 0.72f && now >= at + 0.72f)
                lanSound.DealLand();
        }
        if (prev < 4.35f && now >= 4.35f) lanSound.DealLand();
        if (prev < 4.42f && now >= 4.42f) lanSound.DealLand();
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

    private void ClearNarrow()
    {
        narrowCol = -1;
        narrowColIds.Clear();
        narrowSelIds.Clear();
    }

    // 按当前选中状态刷新收窄记录：子集为空或已选满整组时
    // 退出收窄（下一次短按回到整组选中/只留一张的循环）。
    private void RefreshNarrow(int col)
    {
        ClearNarrow();
        if (col < 0 || col >= groupedGroups.Count) return;
        var cards = groupedGroups[col].Cards;
        if (cards.Count <= 1) return;
        var sel = new HashSet<int>();
        foreach (var c in cards)
        {
            if (!c.Id.HasValue) return;
            if (selectedIds.Contains(c.Id.Value)) sel.Add(c.Id.Value);
        }
        if (sel.Count == 0 || sel.Count == cards.Count) return;
        narrowCol = col;
        foreach (var c in cards) narrowColIds.Add(c.Id.Value);
        foreach (int id in sel) narrowSelIds.Add(id);
    }

    private bool IsNarrowingCol(int col)
    {
        if (col < 0 || col != narrowCol ||
            col >= groupedGroups.Count || narrowSelIds.Count == 0)
            return false;
        var cards = groupedGroups[col].Cards;
        if (cards.Count != narrowColIds.Count) return false;
        foreach (var c in cards)
        {
            if (!c.Id.HasValue || !narrowColIds.Contains(c.Id.Value))
                return false;
            if (selectedIds.Contains(c.Id.Value) !=
                narrowSelIds.Contains(c.Id.Value))
                return false;
        }
        return true;
    }

    // 手牌矩形（与 RefreshHand 同公式），返回每张中心
    private List<Vector2> HandCenters(out float cw, out float ch)
    {
        cw = CardW(); ch = cw * 1.42f;
        // 复用缓存表：调用方（HandIndexAt/GroupColAt）即用即弃
        // 不留存，原每次命中判定新建表
        var centers = handCentersCache;
        centers.Clear();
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
                    var gc = groupedGroups[col].Cards[row];
                    bool gsel = gc.Id.HasValue &&
                        selectedIds.Contains(gc.Id.Value);
                    centers.Add(new Vector2(gx,
                        bottom - ch / 2f - row * stepY - (gsel ? 8f : 0f)));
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
        if (grouped && groupedGroups.Count > 0)
        {
            // 理牌列绘制顺序：列从左到右、列内从上往下画，
            // 底牌（row 最小）在最上层。命中取最上层那张：
            // 列号最大者优先，列内 row 最小者优先。旧逻辑取
            // 下标最大者，点底牌面会误选到上面叠着的牌，
            // 整组选中后单点保留的就不是点中的那张。
            int best = -1;
            int idx = 0;
            for (int col = 0; col < groupedGroups.Count; col++)
            {
                int colBest = -1;
                for (int row = 0; row < groupedGroups[col].Cards.Count; row++)
                {
                    int i = idx + row;
                    if (i < centers.Count && colBest < 0 &&
                        Mathf.Abs(pos.x - centers[i].x) <= cw / 2f + 2f &&
                        Mathf.Abs(pos.y - centers[i].y) <= ch / 2f + 2f)
                        colBest = i; // 列内 row 最小（最上层）
                }
                if (colBest >= 0) best = colBest; // 列号大者在上层
                idx += groupedGroups[col].Cards.Count;
            }
            return best;
        }
        int flatBest = -1;
        for (int i = 0; i < centers.Count; i++)
            if (Mathf.Abs(pos.x - centers[i].x) <= cw / 2f + 2f &&
                Mathf.Abs(pos.y - centers[i].y) <= ch / 2f + 2f)
                flatBest = i; // 下标最大者（照 Godot）
        return flatBest;
    }

    private int GroupColAt(Vector2 pos)
    {
        float cw, ch;
        var centers = HandCenters(out cw, out ch);
        if (centers.Count == 0) return -1;
        float topY = float.MaxValue, botY = float.MinValue;
        foreach (var c in centers)
        { topY = Mathf.Min(topY, c.y); botY = Mathf.Max(botY, c.y); }
        if (pos.y < topY - ch / 2f - 6f || pos.y > botY + ch / 2f + 6f)
            return -1;
        int idx = 0;
        int best = -1;
        for (int col = 0; col < groupedGroups.Count; col++)
        {
            if (idx < centers.Count)
            {
                float left = centers[idx].x - cw / 2f;
                // 列重叠时右侧列画在上层，取列号最大者
                if (pos.x >= left - 1f && pos.x <= left + cw + 1f) best = col;
            }
            idx += groupedGroups[col].Cards.Count;
        }
        return best;
    }

    // 理牌列内纵向行号：列内牌上下叠放、牌面矩形大面积重叠，
    // HandIndexAt 恒取最上层（底牌），纵滑无法靠它分辨行。
    // 按各行中心 y 取最近一行（滑出列顶/列底自然钳到端行）。
    private int GroupRowAt(int col, Vector2 pos)
    {
        if (col < 0 || col >= groupedGroups.Count) return -1;
        float cw, ch;
        var centers = HandCenters(out cw, out ch);
        int start = ColStart(col);
        int best = -1;
        float bestDist = float.MaxValue;
        for (int row = 0; row < groupedGroups[col].Cards.Count; row++)
        {
            int i = start + row;
            if (i >= centers.Count) break;
            float d = Mathf.Abs(pos.y - centers[i].y);
            if (d < bestDist) { bestDist = d; best = row; }
        }
        return best;
    }

    private int ColOfIndex(int handIdx)
    {
        int idx = 0;
        for (int col = 0; col < groupedGroups.Count; col++)
        {
            if (handIdx >= idx &&
                handIdx < idx + groupedGroups[col].Cards.Count)
                return col;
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
        // peek 本就关且没套过透明：松手/防御性调用直接短路，
        // 不遍历手牌层（原每次松手全遍历逐个 GetComponent）
        if (!on && !peek && !peekApplied)
        {
            ApplyPeekLayerAlpha(false);
            return;
        }
        peek = on;
        ApplyPeekAlpha();
        ApplyPeekLayerAlpha(on);
    }

    // 操作组/倒计时 peek 隐藏走 CanvasGroup alpha：原
    // SetActive(false/true) 每次点空白都销毁式重建两层
    // 约 57 个对象的画布批次，正落在取消选中那一帧；
    // alpha 0 + 不吃射线视觉与点击结果一致
    private void ApplyPeekLayerAlpha(bool on)
    {
        if (actionGroup != null)
        {
            float a = on ? 0f : 1f;
            if (actionGroup.alpha != a) actionGroup.alpha = a;
            actionGroup.blocksRaycasts = !on;
            actionGroup.interactable = !on;
        }
        // 操作钮视觉在隔离子画布内，actionGroup 的 alpha 进
        // 不去，逐钮套 VisualGroup（恢复时回各自 BaseAlpha，
        // 禁用钮 0.72 不被冲掉）；命中仍由 actionGroup 挡
        for (int i = 0; i < actionViews.Length; i++)
        {
            var view = actionViews[i];
            if (view == null || view.Press == null ||
                view.Press.Target == null)
                continue;
            if (view.Group == null && !on) continue;
            if (view.Group == null)
            {
                view.Group = view.Press.Target.gameObject
                    .AddComponent<CanvasGroup>();
                view.Group.blocksRaycasts = false;
                view.Group.interactable = false;
                view.Press.VisualGroup = view.Group;
            }
            float a = on ? 0f : view.Press.BaseAlpha;
            if (view.Group.alpha != a) view.Group.alpha = a;
        }
        if (clockGroup != null)
        {
            float a = on ? 0f : 1f;
            if (clockGroup.alpha != a) clockGroup.alpha = a;
            clockGroup.blocksRaycasts = !on;
            clockGroup.interactable = !on;
        }
    }

    // 逐个手牌层子件调 alpha：大字标签（Label 字号 2 倍存储，
    // 大字 >=16pt 即 fontSize>=32，理牌标签 10pt 即 20）保持
    // 不透明，其余（牌、标签底板/文字）peek 时 0.4。按住期间
    // RefreshHand 重建的新子件靠 InputUpdate 每帧重套。
    private void ApplyPeekAlpha()
    {
        if (!peek && !peekApplied) return; // 未开启且无残留：不遍历
        if (handLayer != null)
        {
            // 缓存失效判定：子件数变了，或任一缓存项已被销毁
            // （按住期间 RefreshHand 全量重建，旧子件帧末销毁）
            bool cacheValid = peekCacheChildCount ==
                ActiveChildCount(handLayer);
            if (cacheValid)
                for (int i = 0; i < peekGroups.Count; i++)
                    if (peekGroups[i] == null ||
                        !peekGroups[i].gameObject.activeSelf)
                    { cacheValid = false; break; }
            if (!cacheValid)
            {
                peekGroups.Clear();
                peekGroupBigText.Clear();
                var layerCg = handLayer.GetComponent<CanvasGroup>();
                if (layerCg != null && layerCg.alpha != 1f)
                    layerCg.alpha = 1f; // 整层不再淡
                foreach (Transform child in handLayer)
                {
                    if (!child.gameObject.activeSelf) continue;
                    var t = child.GetComponent<Text>();
                    bool bigText = t != null && t.fontSize >= 32;
                    var cg = child.GetComponent<CanvasGroup>();
                    if (cg == null)
                        cg = child.gameObject.AddComponent<CanvasGroup>();
                    cg.blocksRaycasts = false;
                    cg.interactable = false;
                    peekGroups.Add(cg);
                    peekGroupBigText.Add(bigText);
                }
                peekCacheChildCount = peekGroups.Count;
            }
            for (int i = 0; i < peekGroups.Count; i++)
            {
                float a = peek && !peekGroupBigText[i] ? 0.4f : 1f;
                if (peekGroups[i].alpha != a)
                    peekGroups[i].alpha = a;
            }
        }
        // 徽章/底栏/出牌区/气泡从不套 peek alpha，不用清
        peekApplied = peek;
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

    // 点按是否落在可交互 UI 上（按钮/输入框/滑杆/滚动区/
    // 首页漂浮牌）。只认真控件：装饰图形、遮罩、拦截层等
    // raycast 图形不算按钮——它们盖在手牌上方时若按「有命中
    // 就是按钮」判，按下会被占成 button，滑动选牌整次失效。
    // 浮层/发牌/首页/公告更新弹窗的遮罩由 OnPress 的
    // state/overlay/phase 门先行拦截，不靠这里。禁用按钮
    // （不可出的出牌钮、非己方回合花色钮等）跳过，落到
    // 手牌/空白判定，照滑动选牌规格。
    private bool HitButton(Vector2 screen)
    {
        if (EventSystem.current == null) return false;
        // 复用事件数据/结果表，原每次按压新建
        if (hitData == null)
            hitData = new PointerEventData(EventSystem.current);
        hitData.position = screen;
        hitData.pointerId = pressFinger == -999 ? -1 : pressFinger;
        hitResults.Clear();
        EventSystem.current.RaycastAll(hitData, hitResults);
        foreach (var r in hitResults)
        {
            var go = r.gameObject;
            // 手牌层图形（理牌标签等）不算遮挡，放行选牌
            if (handLayer != null
                && go.transform.IsChildOf(handLayer))
                continue;
            var btn = go.GetComponentInParent<Button>();
            if (btn != null && btn.interactable) return true;
            if (go.GetComponentInParent<FloatCardDrag>() != null)
                return true;
            if (go.GetComponentInParent<InputField>() != null)
                return true;
            if (go.GetComponentInParent<Slider>() != null)
                return true;
            if (go.GetComponentInParent<ScrollRect>() != null)
                return true;
        }
        return false;
    }

    private void InputUpdate()
    {
        TouchLogPoll(); // 触控全参数：每指独立记录
        EnsureGuardRaycaster();
        // 第二指拦截登记：按压进行中，其他手指一律登记拦截，
        // 守卫射线器让它们点不响按钮/拖不动漂浮牌；抬起且从
        // 触摸列表消失后解除（抬起帧的 click 同样被拦）
        if (blockedPointers.Count > 0)
        {
            var present = new HashSet<int>();
            for (int i = 0; i < Input.touchCount; i++)
                present.Add(Input.GetTouch(i).fingerId);
            blockedPointers.RemoveWhere(id => !present.Contains(id));
        }
        if (pressFinger != -999 || pressKind != "")
        {
            for (int i = 0; i < Input.touchCount; i++)
            {
                int fid = Input.GetTouch(i).fingerId;
                if (fid != pressFinger) blockedPointers.Add(fid);
            }
        }
        if (peek) ApplyPeekAlpha(); // 按住期间手牌重建也要保持透明
        // 长按选单张（理牌；托管中不选牌）。手指已滑出 24pt
        // 就不再算长按：原先与移动无关，慢滑/停顿满 0.4 秒
        // 长按先触发、之后拖动被 pressLongDone 挡住，滑动
        // 选牌整次失效。触发前复核状态与理牌列：按住期间开
        // 浮层/进结算/开托管的，取消本次按压，不按旧列误选
        if (pressKind == "group" && !pressLongDone && !pressMovedFar &&
            time - pressTime >= 0.4f && pressCardIdx >= 0
            && !PressStillValid(true))
        {
            pressLongDone = true;
            pressKind = "cancelled";
            SetPeek(false);
        }
        if (!trustee && pressKind == "group" && !pressLongDone &&
            !pressMovedFar &&
            time - pressTime >= 0.4f && pressCardIdx >= 0)
        {
            pressLongDone = true;
            ClearNarrow(); // 长按选单张是独立模式，退出累积
            if (pressCardId >= 0)
            {
                if (selectedIds.Contains(pressCardId))
                    selectedIds.Remove(pressCardId);
                else selectedIds.Add(pressCardId);
            }
            // pressCardId<0（无 id 牌）不选：pressCardIdx 是理牌列
            // 展平下标，而 Hand 快照覆盖后是服务器降序，下标映射
            // 会选到别的牌（点左列选小王、点右列选 6 的根因）。
            hintStep = 0;
            SndClick();
            RefreshHand(); RefreshAction();
        }

        Vector2 screen = Vector2.zero; int phase = -1; // 0 down 1 move 2 up
        bool haveInput = false;
        if (Input.touchCount > 0 || pressFinger != -999)
        {
            // 按 fingerId 跟踪按下那根手指：只读 GetTouch(0) 时，
            // 第一根手指抬起、第二根还按着，GetTouch(0) 变成
            // 第二根，id 对不上就永远等不到释放，peek/选牌卡死。
            bool found = false;
            Touch t = default(Touch);
            for (int i = 0; i < Input.touchCount; i++)
            {
                var cand = Input.GetTouch(i);
                if (pressFinger == -999)
                {
                    // 空闲时只认新按下的手指；其余手指（先抬起
                    // 那根的同伴等）不接管，也不落到鼠标模拟
                    if (pressKind == "" &&
                        cand.phase == TouchPhase.Began)
                    {
                        pressFinger = cand.fingerId;
                        // fingerId 会被系统复用：上一轮被拦截的
                        // 第二指 id 可能就是这根新手指，清掉残留
                        // 拦截，免得这根手指点什么都被守卫挡住
                        blockedPointers.Remove(cand.fingerId);
                        t = cand; found = true; break;
                    }
                }
                else if (cand.fingerId == pressFinger)
                {
                    t = cand; found = true; break;
                }
            }
            if (!found)
            {
                if (pressFinger != -999)
                {
                    // 跟踪的手指已消失却没收到 Ended/Canceled
                    // （多指抬起顺序/切后台丢帧）：取消本次按压
                    // 收尾，不当短按处理，防误选牌/误不出
                    pressFinger = -999;
                    SetPeek(false);
                    pressKind = "";
                    slideLast = -1;
                    blockedPointers.Clear();
                    return;
                }
                if (pressKind == "") return; // 同伴手指不接管
                // pressKind 非空且无跟踪手指 = 鼠标按压中，
                // 落到下面鼠标处理，免漏掉鼠标释放
            }
            else
            {
                haveInput = true;
                screen = t.position;
                phase = t.phase == TouchPhase.Began ? 0
                    : (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) ? 2 : 1;
            }
        }
        if (!haveInput)
        {
            if (Input.GetMouseButtonDown(0)) { screen = Input.mousePosition; phase = 0; }
            else if (Input.GetMouseButtonUp(0)) { screen = Input.mousePosition; phase = 2; }
            else if (Input.GetMouseButton(0) && pressKind != "") { screen = Input.mousePosition; phase = 1; }
            else return;
        }

        Vector2 pos = ScreenToPt(screen);
        if (phase == 0)
        {
            LogTapDown(pos, screen);
            long pressT = FrameLogEnabled ? NowTick() : 0;
            OnPress(pos, screen);
            LogTapHandled("按下:" + pressKind, pressT);
        }
        else if (phase == 1) OnDrag(pos);
        else
        {
            LogTapUp(pos, screen);
            long releaseT = FrameLogEnabled ? NowTick() : 0;
            string releaseKind = pressKind;
            OnRelease(pos);
            LogTapHandled("抬起:" + releaseKind, releaseT);
            pressFinger = -999;
            // 本次按压结束，第二指拦截一并解除（它按下时没
            // 命中任何控件，松开也不会补出 click），防残留
            // id 被下一根手指复用时误拦
            blockedPointers.Clear();
        }
    }

    private void OnPress(Vector2 pos, Vector2 screen)
    {
        LanSyncSound();
        if (lanSound != null) lanSound.StartBgm();
        pressPos = pos; pressTime = time;
        pressLongDone = false; pressMovedFar = false;
        pressGroupCol = -1; pressCardIdx = -1;
        pressCardId = -1; pressGroupDragged = false;
        pressNarrowing = false;
        pressDragMode = 0;
        pressGroupRow = -1;
        groupSlideLastRow = -1;
        pressCardVisited.Clear();
        pressGroupVisited.Clear();
        pressGroupedSigValid = false;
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
                ClearNarrow();
                pressKind = "";
                PassMine();
                return;
            }
            if (grouped)
            {
                pressKind = "group";
                MarkGesture(G_TAP);
                pressGroupedSig = GroupedSig();
                pressGroupedSigValid = true;
                pressCardIdx = idx;
                // 列号由点中的牌反推，保证与 pressCardIdx 同列
                pressGroupCol = ColOfIndex(idx);
                pressGroupWasAll = false;
                pressNarrowing = IsNarrowingCol(pressGroupCol);
                if (pressGroupCol >= 0)
                {
                    var gcards = groupedGroups[pressGroupCol].Cards;
                    int row = idx - ColStart(pressGroupCol);
                    pressGroupRow = row;
                    groupSlideLastRow = row;
                    if (row >= 0 && row < gcards.Count &&
                        gcards[row].Id.HasValue)
                        pressCardId = gcards[row].Id.Value;
                    // 纵滑起点行按手指 y 最近行算（idx 是最上层
                    // 底牌，从列顶往下滑时起点会偏下、漏刷上行）
                    int nearRow = GroupRowAt(pressGroupCol, pos);
                    if (nearRow >= 0)
                    {
                        pressGroupRow = nearRow;
                        groupSlideLastRow = nearRow;
                    }
                    // 纵滑刷选方向：起点牌未选→刷选，
                    // 已选→刷取消（与平铺 swipeMode 同义）
                    swipeMode = true;
                    if (pressGroupRow >= 0 &&
                        pressGroupRow < gcards.Count &&
                        gcards[pressGroupRow].Id.HasValue)
                        swipeMode = !selectedIds.Contains(
                            gcards[pressGroupRow].Id.Value);
                    else if (pressCardId >= 0)
                        swipeMode =
                            !selectedIds.Contains(pressCardId);
                    pressGroupWasAll = gcards.Count > 0;
                    foreach (var c in gcards)
                        if (!c.Id.HasValue ||
                            !selectedIds.Contains(c.Id.Value))
                            pressGroupWasAll = false;
                }
            }
            else
            {
                ClearNarrow();
                pressKind = "hand";
                MarkGesture(G_TAP);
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
        if (Vector2.Distance(pos, pressPos) >= 24f)
        {
            pressMovedFar = true; // 已滑动，不再触发长按选单张
            if (pressKind == "hand" || pressKind == "group")
                MarkGesture(G_SLIDE);
        }
        if (trustee) return; // 按压中途开托管，滑动不再选牌
        // 滑动中状态已变（浮层/结算/托管）：取消；理牌列只是
        // 被重组时 PressStillValid 内按牌 id 重新定位，不取消
        if ((pressKind == "hand" && !PressStillValid(false))
            || (pressKind == "group" && !PressStillValid(true)))
        {
            pressKind = "cancelled";
            SetPeek(false);
            return;
        }
        if (pressKind == "hand")
        {
            // 上下滑动：起手纵向占优就锁定纵向，上滑选、
            // 下滑取消（只作用按下那张，不再横刷其他牌）；
            // 起手横向则照常横滑刷选。原先纵滑滑出牌面
            // idx=-1 什么都不做，上下滑选牌等于失效。
            Vector2 delta = pos - pressPos;
            if (pressDragMode == 0 && delta.magnitude >= 18f)
                pressDragMode =
                    Mathf.Abs(delta.y) > Mathf.Abs(delta.x) ? 1 : 2;
            if (pressDragMode == 1)
            {
                if (Mathf.Abs(delta.y) >= 24f && slideLast >= 0)
                {
                    bool want = delta.y < 0f; // 上滑选、下滑取消
                    if (IsSel(slideLast) != want)
                    {
                        SetSel(slideLast, want);
                        swipeMode = want;
                        hintStep = 0;
                        SndClick(); SndHaptic();
                        RefreshHand(); RefreshAction();
                    }
                }
                return;
            }
            int idx = HandIndexAt(pos);
            if (idx >= 0 && slideLast < 0)
            {
                // 防御：按下记录丢失时以当前牌为滑动起点，
                // 不让整次滑动无声失效
                swipeMode = !IsSel(idx);
                SetSel(idx, swipeMode);
                slideLast = idx;
                hintStep = 0;
                RefreshHand(); RefreshAction();
            }
            else if (idx >= 0 && idx != slideLast)
            {
                for (int i = Mathf.Min(slideLast, idx);
                     i <= Mathf.Max(slideLast, idx); i++)
                    SetSel(i, swipeMode);
                slideLast = idx;
                hintStep = 0;
                RefreshHand(); RefreshAction();
            }
        }
        // 长按选单张后继续横滑也照常整列选/取消：原先
        // pressLongDone 直接挡住拖动，按住停顿一下再滑就
        // 整次失效。松开短按逻辑仍由 pressLongDone 守卫，
        // 不会重复整组动作
        else if (pressKind == "group")
        {
            // 上下滑动选牌（理牌列内）：起手纵向占优锁定纵向，
            // 沿列上下刷选/取消单张，快速滑动补齐中间行，
            // 刷过的牌不回滚。原先拖动只认横滑跨列，列内
            // 上下滑什么都不选、松开还因位移超限不走短按，
            // 整次手势作废。起手横向则照常整列选/取消。
            Vector2 delta = pos - pressPos;
            if (pressDragMode == 0 && delta.magnitude >= 18f)
                pressDragMode =
                    Mathf.Abs(delta.y) > Mathf.Abs(delta.x) ? 1 : 2;
            if (pressDragMode == 1)
            {
                int row = GroupRowAt(pressGroupCol, pos);
                if (row >= 0 && pressGroupCol >= 0)
                {
                    int from = groupSlideLastRow >= 0
                        ? groupSlideLastRow : pressGroupRow;
                    if (from < 0) from = row;
                    bool changed = false;
                    var gcards = groupedGroups[pressGroupCol].Cards;
                    for (int r = Mathf.Min(from, row);
                         r <= Mathf.Max(from, row); r++)
                    {
                        if (r < 0 || r >= gcards.Count) continue;
                        var card = gcards[r];
                        if (!card.Id.HasValue) continue;
                        if (!pressCardVisited.Add(card.Id.Value))
                            continue;
                        if (selectedIds.Contains(card.Id.Value)
                            != swipeMode)
                        {
                            if (swipeMode)
                                selectedIds.Add(card.Id.Value);
                            else
                                selectedIds.Remove(card.Id.Value);
                            changed = true;
                        }
                    }
                    groupSlideLastRow = row;
                    // 纵滑已接管本次手势：松开不再走整组短按
                    pressGroupDragged = true;
                    if (changed)
                    {
                        hintStep = 0;
                        SndClick(); SndHaptic();
                        RefreshHand(); RefreshAction();
                        RefreshNarrow(pressGroupCol);
                    }
                }
                return;
            }
            int col = GroupColAt(pos);
            if (col >= 0 && pressGroupCol >= 0 && col != pressGroupCol)
            {
                bool changed = false;
                for (int c = Mathf.Min(pressGroupCol, col);
                     c <= Mathf.Max(pressGroupCol, col); c++)
                {
                    if (pressGroupVisited.Contains(c)) continue;
                    pressGroupVisited.Add(c);
                    foreach (var card in groupedGroups[c].Cards)
                    {
                        if (!card.Id.HasValue) continue;
                        if (selectedIds.Contains(card.Id.Value)
                            != !pressGroupWasAll)
                        {
                            if (!pressGroupWasAll)
                                selectedIds.Add(card.Id.Value);
                            else selectedIds.Remove(card.Id.Value);
                            changed = true;
                        }
                    }
                }
                if (changed)
                {
                    pressGroupDragged = true;
                    ClearNarrow(); // 滑动整列选/取消，退出累积
                    hintStep = 0;
                    SndClick(); SndHaptic();
                    RefreshHand(); RefreshAction();
                }
            }
        }
    }

    private bool MarkBlankGesture()
    {
        MarkGesture(G_BLANK);
        return true;
    }

    private void OnRelease(Vector2 pos)
    {
        float held = time - pressTime;
        float dist = Vector2.Distance(pos, pressPos);
        if (!trustee && pressKind == "group" && !pressLongDone &&
            !pressGroupDragged && held < 0.4f &&
            dist < 24f && PressStillValid(true))
        {
            // 按列内牌 id 选/取消，不经手牌下标映射，点哪列选哪组
            var gcards = groupedGroups[pressGroupCol].Cards;
            int n = gcards.Count;
            bool inCol = false;
            foreach (var c in gcards)
                if (c.Id.HasValue && c.Id.Value == pressCardId)
                    inCol = true;
            if (n > 1 && pressNarrowing && inCol)
            {
                if (selectedIds.Contains(pressCardId))
                    selectedIds.Remove(pressCardId);
                else selectedIds.Add(pressCardId);
                RefreshNarrow(pressGroupCol);
            }
            else if (n > 1 && pressGroupWasAll && inCol)
            {
                foreach (var c in gcards)
                {
                    if (!c.Id.HasValue) continue;
                    if (c.Id.Value == pressCardId)
                        selectedIds.Add(c.Id.Value);
                    else selectedIds.Remove(c.Id.Value);
                }
                RefreshNarrow(pressGroupCol);
            }
            else
            {
                foreach (var c in gcards)
                {
                    if (!c.Id.HasValue) continue;
                    if (!pressGroupWasAll) selectedIds.Add(c.Id.Value);
                    else selectedIds.Remove(c.Id.Value);
                }
                ClearNarrow();
            }
            hintStep = 0;
            SndClick(); SndHaptic();
            RefreshHand(); RefreshAction();
        }
        else if (pressKind == "blank" && held < 0.25f && dist < 10f &&
            MarkBlankGesture() &&
            state == "table" && overlay == "" && !trustee
            && (phase == "my" || phase == "ai"))
        {
            // 先恢复 peek 再刷新选中：原顺序 RefreshHand/
            // RefreshAction 后再 SetPeek(false)，alpha 恢复+
            // 操作组/时钟重现与选中增量全挤在同一帧末尾；
            // 无选中时不刷新任何层（只恢复 peek）
            SetPeek(false);
            if (noBeat && IsMyTurn)
            { selectedIds.Clear(); ClearNarrow(); PassMine(); }
            else if (selectedIds.Count > 0)
            {
                selectedIds.Clear();
                ClearNarrow();
                hintStep = 0;
                RefreshHand(); RefreshAction();
            }
        }
        else if (pressKind == "trustee_hand" && held < 0.25f && dist < 10f
            && state == "table" && overlay == "" && trustee)
        {
            SetTrustee(false);
        }
        SetPeek(false);
        pressKind = "";
        slideLast = -1;
    }
}

// 第二指守卫射线器：被拦截的 pointerId（按压进行中后落下的
// 手指）不返回任何命中，EventSystem 对它不发 PointerDown/
// Click/Drag，按钮点不响、漂浮牌拖不动；第一指与鼠标照常。
public class GuandanGuardRaycaster : GraphicRaycaster
{
    public override void Raycast(PointerEventData eventData,
        List<RaycastResult> resultAppendList)
    {
        if (eventData != null
            && Main.IsBlockedPointer(eventData.pointerId))
            return;
        base.Raycast(eventData, resultAppendList);
    }
}
