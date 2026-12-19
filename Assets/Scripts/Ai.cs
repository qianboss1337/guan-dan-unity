// 「一起来掼蛋」AI 入口（移植 Godot 版 ai.gd / iOS Swift Engine.swift 的 AI）。
//
// 实现核心在 Engine.cs（GuandanEngine 的 GenCombos/代价评估/
// FindLead/FindFollow/HintAdvice/Decide），因为提示与理牌共用同一套
// 候选生成+拆牌代价；本文件是 AI 专用薄封装，避免两脚本循环引用。
// 数据约定同 Engine.cs：牌 Card，levelRank string/int，
// prev 牌数组/ComboInfo/null=领出，context 见 Engine.cs 头注释。
//
// 行为（V1.8 增强）：候选生成完备（逢人配补缺口、各种张数炸弹、
// 三带二带王对）+ 按理牌分组计拆牌代价（不拆同花顺/炸弹、散牌先行）
// + 前瞻剩余手牌结构选优（残局精确算最少手数）；context 给
// SeenCards 时记牌推断未见大牌/最大可能炸弹（控制牌留用、
// 无敌炸锁局、残局先大后小）；队友大牌不压、队友剩 ≤2 张领
// 小单张送、剩 3~4 张有控制时领小单送抢先手、队友未轮到时
// 不抬门槛挡队友、队友走完接风冲刺；对手剩 1 张不领单张、
// 剩 2 张不领小对子；只有炸弹能管时残局/封堵才炸；桌面不大
// 不甩级牌/王与记牌确认的控制牌；首出不无故拆/甩炸弹、
// 残局先炸后小、一手走完优先。托管与 AI 同走 Decide 同等牌力，
// 思考呈现节奏由 Main.HumanThinkSeconds 拟人化。
// 默认立即返回（不烧思考时间）；context.ThinkMs>0 时按 Swift 做
// 未来局面采样迭代加深，会阻塞调用线程，见 GuandanEngine.Decide。

using System.Collections.Generic;

public static class GuandanAI
{

    /// <summary>AI 出牌，返回 Evaluated/Passes/ElapsedMs。</summary>
    public static DecideResult Decide(IList<Card> hand, object prev, object levelRank,
        AiContext context = null)
    {
        return GuandanEngine.Decide(hand, prev, levelRank, context);
    }



}
