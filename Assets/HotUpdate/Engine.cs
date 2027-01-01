// 「一起来掼蛋」规则引擎 + AI 核心（纯逻辑，无 Unity 场景依赖，可后台线程调用）。
//
// 逐函数移植 Godot 版 engine.gd（GuandanEngine，1957 行），判定细节与之
// 一致（engine.gd 本身逐条移植 iOS Swift 版）：
//  · 两副牌 108 张；级牌 strength=90，小王 99，大王 100，其余 = 点数
//    （2 在非级牌时最小）；逢人配 = 红桃级牌，万能但不能与王成对；
//  · 牌型 single/pair/trio/full/straight/pairSeq/trioSeq/bomb(4 张以上
//    同点，power=张数)/sflush(power=5.5，介于 5 炸与 6 炸之间)/
//    jokerBomb(power=100)；三带二可带王对（888+双大王合法）；
//  · 顺子/连对/钢板/同花顺 main 按自然点数（A2345 main=5、A23 连对
//    main=3、A2 钢板 main=2，顶张为级牌也不放大）；单/对/三/三带二/
//    炸弹 main 保留级牌强度 90；逢人配多种解释取 main 最大者；
//  · CanBeat：炸弹类压非炸弹类，炸弹类先比 power 再比 main，
//    非炸弹类须同 type 同张数再比 main。
//
// 数据约定（与 engine.gd 的 Dictionary 约定一一对应，改为强类型）：
//  · 牌 = Card { Rank: "3".."10"/"J"/"Q"/"K"/"A"/"2"/"小王"/"大王",
//    Suit: "♠"/"♥"/"♣"/"♦" 或 ""（王）, Id: int?（可选，区分两副牌同牌）}。
//    返回的牌都是传入的原 Card 对象（不复制），可按 Id 或引用追踪。
//    无 Id 时按在手牌中的位置临时区分同牌，返回仍是原对象。
//  · levelRank 接受 string（"2".."10"/"J"/"Q"/"K"/"A"）或 int（2..14），
//    故参数类型为 object，与 GDScript Variant 对应。
//  · prev（桌面上一手）接受 List<Card>/Card[]、Classify 返回的 ComboInfo，
//    或 null/空列表表示领出。
//  · Classify 返回 ComboInfo：{Valid, Type, Name, MainRank, Main,
//    Power, BombPower, Count, Length, IsBomb}；Power=BombPower
//    （非炸弹类为 0，同花顺 5.5，天王炸 100）。非法牌 Valid=false。
//  · context（AI/提示局势）见 AiContext：PartnerWinning、
//    PartnerRemaining、OpponentMinRemaining；也可给 Seat + LastSeat +
//    RemainingCounts(4) + Finished 自动推导；SeenCards 给本局已出
//    牌做记牌推断（V1.8，未见大牌/最大可能炸弹）；ThinkMs 见 Decide。
//  · GDScript 返回空 Dictionary 表示「无」之处（GiftCard/BackCard/
//    TributeTransfer.Back），C# 返回 null。
//
// 全部为静态函数。Decide/Hint/Group 可在后台线程调用（分组缓存已加锁），
// 主线程调用时 27 张领出最坏约 0.2-0.3 秒量级，建议配合 AI 思考呈现
// 放后台线程或接受该量级。

using System;
using System.Collections.Generic;
using System.Diagnostics;

/// <summary>一张牌。Rank/Suit 文本约定见文件头；Id 可选（null = 无 id）。</summary>
public class Card
{
    public string Rank;
    public string Suit;
    public int? Id;

    public Card() { Rank = ""; Suit = ""; Id = null; }

    public Card(string rank, string suit, int? id = null)
    {
        Rank = rank;
        Suit = suit;
        Id = id;
    }

    public override string ToString()
    {
        return Suit + Rank + (Id.HasValue ? ("#" + Id.Value) : "");
    }
}

/// <summary>Classify 结果。非法牌 Valid=false、Type=""、其余为 0。</summary>
public class ComboInfo
{
    public bool Valid;
    public string Type = "";
    public string Name = "";
    public int MainRank;
    public int Main;        // MainRank 别名（与 GDScript main 字段对应）
    public double Power;    // 炸弹类威力（非炸弹类 0，同花顺 5.5，天王炸 100）
    public double BombPower; // Power 别名
    public int Count;
    public int Length;      // Count 别名
    public bool IsBomb;
}

/// <summary>一键理牌的一列。</summary>
public class GroupColumn
{
    public List<Card> Cards;
    public string Label;
    public string Type;
    public string Name;
    public int MainRank;
    public double Power;
    public int Count;
    public bool IsBomb;
}

/// <summary>智能提示结果：Combos 由小到大；无组合时 PassAdvice 为建议文案。</summary>
public class HintAdvice
{
    public List<List<Card>> Combos = new List<List<Card>>();
    public string PassAdvice = "";
    public string Note = "";
}

/// <summary>AI 决策结果：Cards 空 = 不出；Evaluated 候选数；Passes 采样轮次。</summary>
public class DecideResult
{
    public List<Card> Cards = new List<Card>();
    public int Evaluated;
    public int Passes;
    public long ElapsedMs;
}

/// <summary>
/// AI/提示局势上下文。直接给 PartnerWinning/PartnerRemaining/
/// OpponentMinRemaining，或给 Seat + RemainingCounts(+Finished/LastSeat)
/// 自动推导（推导时覆盖前三者，与 engine.gd 一致）。
/// </summary>
public class AiContext
{
    public bool PartnerWinning = false;
    public int PartnerRemaining = 27;
    public int OpponentMinRemaining = 27;
    // 下家（出牌顺序紧跟自己的对手）剩余张数，0 = 未知（未知时
    // 退回 OpponentMinRemaining 保守判定）。送队友单张守卫用：
    // 队友剩 2、下家剩 1 时不领小单（下家会先走完/截胡）。
    // 给 Seat + RemainingCounts 时自动推导，覆盖本字段。
    public int NextOpponentRemaining = 0;
    public int ThinkMs = 0;
    // 托管接管强档：候选池更宽、前瞻权重更高、不出再考虑
    // 门槛更宽（普通 AI 不开，免对手太强压真人体验）
    public bool Strong = false;
    public int? Seat = null;
    public int? LastSeat = null;
    public List<int> RemainingCounts = null;
    public List<int> Finished = null;
    // 记牌（V1.8）：本局已公开打出的全部牌（不含自己手牌，
    // 引擎用两副牌总量减已出减自己手牌推断未见大牌/炸弹）。
    // null = 无记牌信息，退回旧口径（保守假设大牌都在外面）。
    public List<Card> SeenCards = null;
}

/// <summary>一笔进贡：Giver 进 Gift 给 Receiver，Receiver 还 Back（可为 null）。</summary>
public class TributeTransfer
{
    public int Giver;
    public int Receiver;
    public Card Gift;
    public Card Back;
}

/// <summary>进贡计划（纯逻辑，不改 hands）。</summary>
public class TributePlan
{
    public bool Valid;
    public bool DoubleDown;
    public bool AntiTribute;
    public List<int> Givers = new List<int>();
    public int Leader;
    public List<TributeTransfer> Transfers = new List<TributeTransfer>();
}

/// <summary>执行进贡结果：Hands 为新四家手牌（已排序，不改入参）。</summary>
public class ApplyTributeResult
{
    public List<List<Card>> Hands;
    public int Leader;
    public bool AntiTribute;
    public bool DoubleDown;
    public List<TributeTransfer> Transfers;
}

/// <summary>一局结算结果。</summary>
public class SettleResult
{
    public int WinTeam;
    public int PartnerRank;
    public int Up;
    public bool DoubleDown; // 双扣（队友第 2 名）
    public bool MatchWin;
    public int[] TeamLevelIdx;
    public int RoundLevel;       // 下一局级牌点数 int
    public string RoundLevelRank; // 下一局级牌文本
    public int Multiplier;
}

/// <summary>本轮全不出后谁领出（接风）。</summary>
public class RoundLeaderResult
{
    public int Leader;
    public bool IsJiefeng;
}

/// <summary>一局是否结束；未结束时 FinishOrder 为入参原样（副本）。</summary>
public class CheckRoundEndResult
{
    public bool Ended;
    public List<int> FinishOrder;
}

public static class GuandanEngine
{
    // 队伍编号与等级数组须使用同一视角。限时、定局同级时由末局决胜。
    public static int MatchWinner(string mode, int first, int second, int roundWinner)
    {
        if ((mode == "rounds" || mode == "time") && first != second)
            return first > second ? 0 : 1;
        return roundWinner;
    }

    public static string MatchReason(string mode, string target, int rounds, int minutes, bool tied)
    {
        if (mode == "rounds" || mode == "time")
            return (mode == "rounds" ? rounds + "局打满" : minutes + "分钟到时")
                + (tied ? "，双方同级，末局胜方获胜。" : "，级别较高的一方获胜。");
        return target == "flip" ? "翻山成功，全场结束。" : "过" + target + "成功，全场结束。";
    }

    public static readonly int[] Levels = { 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 };
    // suit 0♠ 1♥ 2♣ 3♦，与 Swift/Godot 一致
    public static readonly string[] Suits = { "♠", "♥", "♣", "♦" };

    // 内部牌表示：Id、Rank:int(王0)、Suit:int(王-1)、Joker:0/1/2、Orig
    private class ICard
    {
        public int Id;
        public int Rank;
        public int Suit;
        public int Joker;
        public Card Orig;
    }

    // 候选组合：Cards + 生成时已算好的牌型（免重复 Classify）
    private class Cand
    {
        public List<ICard> Cards;
        public ComboInfo Info;
    }

    private class GroupTier
    {
        public HashSet<int> Ids;
        public int Count;
        public int Tier;
        public string Type;
        // 组内展示顺序的 Id 序列与牌型数值（理牌命中缓存时
        // 直接映射，免 OrderedI/ClassifyI 重算；与 GroupCardsI
        // 输出顺序一致）
        public int[] OrderedIds;
        public int MainRank;
        public double Power;
        public bool IsBomb;
    }

    // 理牌分组的拆损档位（带缓存）
    private class GroupedTiers
    {
        public List<GroupTier> Groups;
        public Dictionary<int, int> ById; // 牌id -> 组下标
    }

    private class Candidates
    {
        public List<Cand> Cands;
        public GroupedTiers Grouped;
    }

    private struct Ctx
    {
        public bool PartnerWinning;
        public int PartnerRemaining;
        public int OpponentMin;
        public int NextOpponent;
        public int ThinkMs;
        public bool Strong;
        // V1.8 增强：座位/桌面赢家/队友已走完/记牌。
        // Seat/LastSeat 未知为 -1；PartnerFinished 由
        // PartnerRemaining==0 或 Finished 推导。
        public int Seat;
        public int LastSeat;
        public bool PartnerFinished;
        public int FinishedCount;
        public List<Card> SeenCards;
    }

    // 记牌推断结果（V1.8）：未见牌 = 两副牌总量 - 已出 - 自己手牌。
    // Known=false（调用方没给 SeenCards）时按「大牌全在外面」
    // 保守填充，相关加成自动失效、行为退回旧口径。
    private class SeenInfo
    {
        public bool Known;
        public int MaxUnseenSingle; // 未见最大单张强度
        public int MaxUnseenPair;   // 未见最大对子强度（凑得出对才算）
        public double BiggestBomb;  // 外面可能存在的最大炸弹威力
        public int UnseenWild;      // 未见逢人配张数
        public int UnseenJokers;    // 未见王总张数
    }

    private static readonly Dictionary<string, GroupedTiers> GroupCache =
        new Dictionary<string, GroupedTiers>();
    private static readonly object GroupCacheLock = new object();
    // RemainingEval 结果缓存（第三批）：键 = 级牌 + 记牌参数
    // + 剩余牌多重集（点数/花色/王，不含 Id——评估只依赖
    // 这些，重复牌换哪张副本结果相同）。AI 前瞻短名单的
    // 剩余局面跨回合/托管与 AI 重复命中时免重算分组。
    private class RemainingEvalHit
    {
        public double Look;
        public int Groups;
        public bool Control;
    }
    private static readonly Dictionary<string, RemainingEvalHit>
        RemainingEvalCache = new Dictionary<string, RemainingEvalHit>();
    private static readonly object RemainingEvalCacheLock = new object();
    private static readonly Random SharedRandom = new Random();
    private static readonly object SharedRandomLock = new object();

    // ---------------------------------------------------------------- 基础换算

    /// <summary>levelRank（string/int）-> 内部点数 2..14（A=14）。非法返回 2。</summary>
    public static int LevelToInt(object levelRank)
    {
        if (levelRank is int || levelRank is long || levelRank is float || levelRank is double)
            return Clamp((int)Convert.ToDouble(levelRank), 2, 14); // GDScript int() 截断
        string s = levelRank == null ? "" : levelRank.ToString();
        switch (s)
        {
            case "J": return 11;
            case "Q": return 12;
            case "K": return 13;
            case "A": return 14;
            default:
                int v = ParseLeadingInt(s);
                return v >= 2 ? Clamp(v, 2, 14) : 2;
        }
    }

    // GDScript int(str) 取字符串开头的整数（无则 0）
    private static int ParseLeadingInt(string s)
    {
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
        int sign = 1;
        if (i < s.Length && (s[i] == '-' || s[i] == '+'))
        {
            if (s[i] == '-') sign = -1;
            i++;
        }
        long v = 0;
        bool any = false;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9')
        {
            v = v * 10 + (s[i] - '0');
            if (v > 1000000000L) v = 1000000000L;
            any = true;
            i++;
        }
        return any ? sign * (int)v : 0;
    }

    private static int Clamp(int v, int lo, int hi)
    {
        return v < lo ? lo : (v > hi ? hi : v);
    }

    /// <summary>内部点数 -> rank 文本（2..10/J/Q/K/A）。</summary>
    public static string RankText(int rank)
    {
        switch (rank)
        {
            case 11: return "J";
            case 12: return "Q";
            case 13: return "K";
            case 14: return "A";
            default: return rank.ToString();
        }
    }

    public static Card MakeCard(string rank, string suit, int id = -1)
    {
        Card c = new Card(rank, suit);
        if (id >= 0) c.Id = id;
        return c;
    }

    /// <summary>单张牌的内部点数（王为 0）。</summary>
    public static int CardRankInt(Card card)
    {
        string r = card == null || card.Rank == null ? "" : card.Rank;
        if (r == "小王" || r == "大王") return 0;
        return LevelToInt(r);
    }

    /// <summary>单张牌的内部花色（0♠ 1♥ 2♣ 3♦，王/未知为 -1）。</summary>
    public static int CardSuitInt(Card card)
    {
        string s = card == null || card.Suit == null ? "" : card.Suit;
        return Array.IndexOf(Suits, s);
    }

    public static bool IsWild(Card card, object levelRank)
    {
        return CardSuitInt(card) == 1 && CardRankInt(card) == LevelToInt(levelRank);
    }

    /// <summary>单张强度：大王 100，小王 99，级牌 90，其余 = 点数。</summary>
    public static int Strength(Card card, object levelRank)
    {
        string r = card == null || card.Rank == null ? "" : card.Rank;
        if (r == "大王") return 100;
        if (r == "小王") return 99;
        int level = LevelToInt(levelRank);
        int rank = CardRankInt(card);
        return rank == level ? 90 : rank;
    }

    /// <summary>某点数作牌型主牌时的强度：级牌点数 90，其余 = 点数本身。</summary>
    public static int RankStrength(int rank, object levelRank)
    {
        return rank == LevelToInt(levelRank) ? 90 : rank;
    }

    private static List<ICard> ToInternal(IList<Card> cards)
    {
        List<ICard> outList = new List<ICard>();
        HashSet<int> seen = new HashSet<int>();
        for (int i = 0; i < cards.Count; i++)
        {
            Card c = cards[i];
            string r = c == null || c.Rank == null ? "" : c.Rank;
            int joker = 0;
            int rank = 0;
            int suit = -1;
            if (r == "小王") joker = 1;
            else if (r == "大王") joker = 2;
            else
            {
                rank = LevelToInt(r);
                suit = CardSuitInt(c);
                if (suit < 0) suit = 0; // 约定外兜底：普通牌缺花色按 ♠，避免污染同花判定
            }
            int id = (c != null && c.Id.HasValue) ? c.Id.Value : -(i + 1);
            if (seen.Contains(id)) id = -(100000 + i); // 重复 id 兜底，保证手内唯一
            seen.Add(id);
            outList.Add(new ICard { Id = id, Rank = rank, Suit = suit, Joker = joker, Orig = c });
        }
        return outList;
    }

    private static List<Card> Origs(List<ICard> internals)
    {
        List<Card> outList = new List<Card>();
        foreach (ICard c in internals) outList.Add(c.Orig);
        return outList;
    }

    private static bool IsWildI(ICard c, int level)
    {
        return c.Suit == 1 && c.Rank == level;
    }

    private static int StrengthI(ICard c, int level)
    {
        if (c.Joker == 2) return 100;
        if (c.Joker == 1) return 99;
        return c.Rank == level ? 90 : c.Rank;
    }

    private static int RankStrengthI(int rank, int level)
    {
        return rank == level ? 90 : rank;
    }

    private static int FaceOfVal(int v)
    {
        return (v == 1 || v == 14) ? 14 : v;
    }

    /// <summary>稳定排序（Swift sorted 稳定）；cmp(a,b) 返回 true 表示 a 应排在 b 前。
    /// 单辅助数组原地归并，切分点与合并取舍与旧递归版逐项一致
    /// （mid=count/2，cmp(right,left) 才取右），结果不变；
    /// 旧版每层 GetRange/新 List 分配 O(n log n) 个列表。</summary>
    private static List<T> StableSorted<T>(List<T> arr, Func<T, T, bool> cmp)
    {
        int n = arr.Count;
        if (n <= 1) return new List<T>(arr);
        T[] a = arr.ToArray();
        T[] aux = new T[n];
        StableMerge(a, aux, 0, n, cmp);
        return new List<T>(a);
    }

    private static void StableMerge<T>(T[] a, T[] aux, int lo, int hi,
        Func<T, T, bool> cmp)
    {
        if (hi - lo <= 1) return;
        int mid = lo + (hi - lo) / 2;
        StableMerge(a, aux, lo, mid, cmp);
        StableMerge(a, aux, mid, hi, cmp);
        int i = lo, j = mid, k = lo;
        while (i < mid && j < hi)
        {
            if (cmp(a[j], a[i])) aux[k++] = a[j++];
            else aux[k++] = a[i++];
        }
        while (i < mid) aux[k++] = a[i++];
        while (j < hi) aux[k++] = a[j++];
        for (int t = lo; t < hi; t++) a[t] = aux[t];
    }

    private static List<ICard> Slice(List<ICard> cs, int start, int count)
    {
        // 与 GDScript slice(start, end) 的常用调用等价（此处 count 为张数，已按调用点换算）
        if (start >= cs.Count) return new List<ICard>();
        int n = Math.Min(count, cs.Count - start);
        return cs.GetRange(start, n);
    }

    private static List<ICard> Concat(List<ICard> a, List<ICard> b)
    {
        List<ICard> outList = new List<ICard>(a);
        outList.AddRange(b);
        return outList;
    }

    // ---------------------------------------------------------------- 牌堆/发牌

    /// <summary>
    /// 两副牌 108 张，id 0..107。顺序与 Swift makeDeck 一致：每副按花色
    /// ♠♥♣♦、点数 2..A 生成，最后小王/大王交错追加各两张。
    /// </summary>
    public static List<Card> MakeDeck()
    {
        List<Card> deck = new List<Card>();
        int seq = 0;
        for (int d = 0; d < 2; d++)
            foreach (string suit in Suits)
                for (int r = 2; r < 15; r++)
                    deck.Add(new Card(RankText(r), suit, seq++));
        for (int d = 0; d < 2; d++)
        {
            deck.Add(new Card("小王", "", seq++));
            deck.Add(new Card("大王", "", seq++));
        }
        return deck;
    }

    /// <summary>
    /// 真随机洗牌（返回新数组，不改原数组）。传 rng 可复现（测试用），
    /// 不传用共享随机（Fisher-Yates 均匀洗牌）。
    /// </summary>
    public static List<Card> ShuffleDeck(List<Card> deck, Random rng = null)
    {
        List<Card> outList = new List<Card>(deck);
        if (rng == null)
        {
            lock (SharedRandomLock)
            {
                for (int i = outList.Count - 1; i > 0; i--)
                {
                    int j = SharedRandom.Next(0, i + 1);
                    Card tmp = outList[i]; outList[i] = outList[j]; outList[j] = tmp;
                }
            }
        }
        else
        {
            for (int i = outList.Count - 1; i > 0; i--)
            {
                int j = rng.Next(0, i + 1);
                Card tmp = outList[i]; outList[i] = outList[j]; outList[j] = tmp;
            }
        }
        return outList;
    }

    /// <summary>ShuffleDeck 的别名。</summary>
    public static List<Card> Shuffle(List<Card> deck, Random rng = null)
    {
        return ShuffleDeck(deck, rng);
    }

    /// <summary>
    /// 从给定牌堆轮流发四家（i%4，与 Swift startRound 一致），每家 27 张
    /// 并按 SortHand 排序。deck 不足 108 张时按现有张数发。
    /// </summary>
    public static List<List<Card>> DealFromDeck(List<Card> deck, object levelRank = null)
    {
        if (levelRank == null) levelRank = "2";
        List<List<Card>> hands = new List<List<Card>>
        {
            new List<Card>(), new List<Card>(), new List<Card>(), new List<Card>()
        };
        for (int i = 0; i < deck.Count; i++) hands[i % 4].Add(deck[i]);
        for (int s = 0; s < 4; s++) hands[s] = SortHand(hands[s], levelRank);
        return hands;
    }

    /// <summary>洗牌 + 发牌：返回四家手牌（各 27 张，已排序）。</summary>
    public static List<List<Card>> Deal(object levelRank = null, Random rng = null)
    {
        if (levelRank == null) levelRank = "2";
        return DealFromDeck(ShuffleDeck(MakeDeck(), rng), levelRank);
    }

    // ---------------------------------------------------------------- 牌型判定

    // 内部牌型表示（热路径）；公开 Classify 再展开 Valid/Name/别名字段。
    // 返回 null 表示非法（对应 GDScript 空 Dictionary）。
    private static ComboInfo Info(string type, int mainRank, int length, double power)
    {
        return new ComboInfo
        {
            Valid = true,
            Type = type,
            MainRank = mainRank,
            Main = mainRank,
            Count = length,
            Length = length,
            Power = power,
            BombPower = power,
            IsBomb = type == "bomb" || type == "sflush" || type == "jokerBomb",
        };
    }

    private static string ComboName(string type, int count)
    {
        switch (type)
        {
            case "single": return "单张";
            case "pair": return "对子";
            case "trio": return "三张";
            case "full": return "三带二";
            case "straight": return "顺子";
            case "pairSeq": return "连对";
            case "trioSeq": return "钢板";
            case "sflush": return "同花顺";
            case "jokerBomb": return "天王炸";
            case "bomb": return count + " 张炸弹";
            default: return "";
        }
    }

    private static ComboInfo Invalid(int count)
    {
        return new ComboInfo
        {
            Valid = false, Type = "", Name = "",
            MainRank = 0, Main = 0, Power = 0.0, BombPower = 0.0,
            Count = count, Length = count, IsBomb = false,
        };
    }

    /// <summary>判定一手牌的牌型（Swift Rules.analyze 逐条移植）。</summary>
    public static ComboInfo Classify(IList<Card> cards, object levelRank)
    {
        ComboInfo info = ClassifyI(ToInternal(cards), LevelToInt(levelRank));
        if (info == null) return Invalid(cards.Count);
        info.Name = ComboName(info.Type, info.Count);
        return info;
    }

    /// <summary>Classify 的别名（与 Swift analyze 同名）。</summary>
    public static ComboInfo Analyze(IList<Card> cards, object levelRank)
    {
        return Classify(cards, levelRank);
    }

    public static bool IsValidCombo(IList<Card> cards, object levelRank)
    {
        return Classify(cards, levelRank).Valid;
    }

    /// <summary>按出牌意图判定牌型。唯一真歧义是两张逢人配的 6 张：
    /// 33 44 ♥8 ♥8（级 8）既可作连对 334455（main 5），也可作
    /// 钢板 333444（main 4）。Classify 无意图时默认连对（领出
    /// 口径，成本最低不误判）；intentType="trioSeq" 时按钢板
    /// 判定。意图与牌型不符（该牌组构不成意图牌型）返回
    /// Valid=false，不自动改判其他牌型。intentType 空 = Classify。</summary>
    public static ComboInfo ClassifyAs(IList<Card> cards, object levelRank,
        string intentType)
    {
        int level = LevelToInt(levelRank);
        ComboInfo info = ClassifyAsI(ToInternal(cards), level, intentType);
        if (info == null) return Invalid(cards.Count);
        info.Name = ComboName(info.Type, info.Count);
        return info;
    }

    /// <summary>一手牌的全部合法牌型解释（默认解释在前）。普通牌
    /// 只有 1 个；两张逢人配的连对/钢板歧义牌返回 2 个
    /// [pairSeq, trioSeq]。非法牌返回空列表。</summary>
    public static List<ComboInfo> ClassifyAll(IList<Card> cards,
        object levelRank)
    {
        int level = LevelToInt(levelRank);
        List<ComboInfo> outList = new List<ComboInfo>();
        foreach (ComboInfo info in ClassifyAllI(ToInternal(cards), level))
        {
            info.Name = ComboName(info.Type, info.Count);
            outList.Add(info);
        }
        return outList;
    }

    /// <summary>按上家牌型判定跟牌意图：上家钢板且所选牌可构成
    /// 钢板时按钢板判定（能管钢板时按钢板算），上家连对时按
    /// 连对；prev 空（领出）默认连对。意图解释不存在时退回
    /// 默认 Classify（如拿普通牌跟炸弹，仍返回其本身牌型）。
    /// 出牌落定/播报/存 lastPlayInfo 必须用本入口（或把意图
    /// type 随协议下发），否则钢板会被记成连对、下一手链断掉。</summary>
    public static ComboInfo ClassifyForPrev(IList<Card> cards, object prev,
        object levelRank)
    {
        int level = LevelToInt(levelRank);
        ComboInfo info = ClassifyForPrevI(ToInternal(cards), level,
            PrevInfo(prev, level));
        if (info == null) return Invalid(cards.Count);
        info.Name = ComboName(info.Type, info.Count);
        return info;
    }

    /// <summary>ClassifyAs 的协议层别名（联机意图字段 intentType）。</summary>
    public static ComboInfo ClassifyWithIntent(IList<Card> cards,
        object levelRank, string intentType)
    {
        return ClassifyAs(cards, levelRank, intentType);
    }

    /// <summary>按意图牌型判定 cards 能否压过 prev；意图非法/牌组
    /// 构不成意图牌型返回 false，prev 空（领出）合法恒可。</summary>
    public static bool CanBeatWithIntent(IList<Card> cards, object prev,
        object levelRank, string intentType)
    {
        int level = LevelToInt(levelRank);
        ComboInfo info = ClassifyAsI(ToInternal(cards), level, intentType);
        if (info == null) return false;
        ComboInfo prevInfo = PrevInfo(prev, level);
        IList<Card> prevArr = prev as IList<Card>;
        if (prevArr != null && prevArr.Count > 0 && prevInfo == null)
            return false;
        return CanBeatI(info, prevInfo);
    }

    private static ComboInfo ClassifyAsI(List<ICard> cards, int level,
        string intentType)
    {
        if (string.IsNullOrEmpty(intentType))
            return ClassifyI(cards, level);
        foreach (ComboInfo info in ClassifyAllI(cards, level))
            if (info.Type == intentType) return info;
        return null;
    }

    private static List<ComboInfo> ClassifyAllI(List<ICard> cards, int level)
    {
        List<ComboInfo> outList = new List<ComboInfo>();
        ComboInfo def = ClassifyI(cards, level);
        if (def == null) return outList;
        outList.Add(def);
        // 6 张连对/钢板歧义：默认连对在前，补钢板解释。
        // 其余牌型无第二解释（同花顺已优先于顺子、炸弹优先）。
        if (cards.Count == 6 && def.Type == "pairSeq")
        {
            int w = 0;
            int natural = 0;
            int[] counts = new int[15];
            foreach (ICard c in cards)
            {
                if (c.Suit == 1 && c.Rank == level) w++;
                else if (c.Joker == 0)
                {
                    counts[c.Rank]++;
                    natural++;
                }
            }
            int ts = SeqInfo(counts, natural, w, 2, 3);
            if (ts >= 0) outList.Add(Info("trioSeq", ts, 6, 0.0));
        }
        return outList;
    }

    private static ComboInfo ClassifyForPrevI(List<ICard> cards, int level,
        ComboInfo prev)
    {
        if (prev == null) return ClassifyI(cards, level);
        ComboInfo asPrev = ClassifyAsI(cards, level, prev.Type);
        return asPrev != null ? asPrev : ClassifyI(cards, level);
    }

    // 热路径（AI 候选/提示/理牌每帧多次调用）：计数走定长
    // 数组 counts[点数]，不再分配 Dictionary/List/HashSet，
    // 判定分支与旧版逐项等价（随机对照测试覆盖）。
    private static ComboInfo ClassifyI(List<ICard> cards, int level)
    {
        if (cards.Count == 0) return null;
        int n = cards.Count;
        int w = 0;
        int jokerCount = 0;
        int jokerType = 0;
        bool jokersSame = true;
        int[] counts = new int[15]; // rank -> 张数（非王、非逢人配）
        int distinct = 0;
        int firstRank = 0;
        int natural = 0;
        foreach (ICard c in cards)
        {
            if (c.Suit == 1 && c.Rank == level) w++;
            else if (c.Joker != 0)
            {
                if (jokerCount == 0) jokerType = c.Joker;
                else if (c.Joker != jokerType) jokersSame = false;
                jokerCount++;
            }
            else
            {
                if (counts[c.Rank] == 0)
                {
                    distinct++;
                    if (firstRank == 0 || c.Rank < firstRank)
                        firstRank = c.Rank;
                }
                counts[c.Rank]++;
                natural++;
            }
        }

        if (n == 4 && jokerCount == 4)
            return Info("jokerBomb", 1000, 4, 100.0);

        // 三带二带王对：5 张含一对同种王也放行三带二判定（v2.1.7）
        bool jokerPair = n == 5 && jokerCount == 2 && jokersSame;
        if (jokerCount == 0 || (n <= 3 && jokerCount == n) || jokerPair)
        {
            // 炸弹：4 张以上同点（逢人配可加入）；含王不是炸弹
            if (n >= 4 && jokerCount == 0)
            {
                if (distinct == 1)
                    return Info("bomb", RankStrengthI(firstRank, level), n, n);
                if (distinct == 0)
                    return Info("bomb", 90, n, n);
            }
            if (n == 1)
                return Info("single", StrengthI(cards[0], level), 1, 0.0);
            if (n == 2 && jokerCount == 0)
            {
                if (distinct == 1)
                    return Info("pair", RankStrengthI(firstRank, level), 2, 0.0);
                if (distinct == 0)
                    return Info("pair", 90, 2, 0.0);
                if (distinct == 2 && w == 1)
                    return Info("pair", RankStrengthI(firstRank, level), 2, 0.0);
            }
            if (n == 2 && jokerCount == 2 && cards[0].Joker == cards[1].Joker)
                return Info("pair", cards[0].Joker == 2 ? 100 : 99, 2, 0.0);
            if (n == 3 && jokerCount == 0)
            {
                if (distinct == 1)
                    return Info("trio", RankStrengthI(firstRank, level), 3, 0.0);
                if (distinct == 0)
                    return Info("trio", 90, 3, 0.0);
                if (distinct == 2 && w >= 1)
                {
                    for (int r = 2; r < 15; r++)
                        if (counts[r] == 2)
                            return Info("trio", RankStrengthI(r, level), 3, 0.0);
                }
                if (distinct == 1 && w == 2)
                    return Info("trio", RankStrengthI(firstRank, level), 3, 0.0);
            }
            if (n == 5)
            {
                int fh = FullhouseMain(counts, natural, w,
                    jokerCount == 2, level);
                if (fh >= 0)
                    return Info("full", fh, 5, 0.0);
                if (jokerCount == 0)
                {
                    int stMain; bool stFlush;
                    if (StraightInfo(counts, distinct, w, cards, level, out stMain, out stFlush))
                    {
                        if (stFlush) return Info("sflush", stMain, 5, 5.5);
                        return Info("straight", stMain, 5, 0.0);
                    }
                }
            }
            if (n == 6 && jokerCount == 0)
            {
                int ps = SeqInfo(counts, natural, w, 3, 2);
                if (ps >= 0) return Info("pairSeq", ps, 6, 0.0);
                int ts = SeqInfo(counts, natural, w, 2, 3);
                if (ts >= 0) return Info("trioSeq", ts, 6, 0.0);
            }
        }
        // 逢人配+王 的对子无效等情形落到这里
        return null;
    }

    /// <summary>三带二主牌（-1 不成型）。逢人配歧义取 main 最大（88+44+逢人配=88844）。
    /// jokerPair 时对子组固定王对，逢人配不能代替王。</summary>
    private static int FullhouseMain(int[] counts, int naturalTotal,
        int w, bool jokerPair, int level)
    {
        // 候选点数 = 有自然牌的点数，加逢人配可代表的级牌点数
        // （旧版 cand 列表同集；此处只取 max，遍历序不影响结果）
        int best = -1;
        for (int a = 2; a < 15; a++)
        {
            if (counts[a] == 0 && !(a == level && w > 0)) continue;
            int ca = counts[a];
            if (ca > 3) continue;
            int needA = Math.Max(0, 3 - ca);
            if (jokerPair)
            {
                if (naturalTotal + w != 3) continue;
                if (needA == w) best = Math.Max(best, RankStrengthI(a, level));
                continue;
            }
            for (int b = 2; b < 15; b++)
            {
                if (a == b) continue;
                if (counts[b] == 0 && !(b == level && w > 0)) continue;
                int cb = counts[b];
                if (cb > 2) continue;
                int needB = Math.Max(0, 2 - cb);
                if (ca + cb + w != 5) continue;
                if (needA + needB == w)
                    best = Math.Max(best, RankStrengthI(a, level));
            }
        }
        return best;
    }

    /// <summary>顺子判定。main 自然点数，逢人配歧义取最大，同花顺优先；
    /// 逢人配视为本花色，其余牌同花即同花顺。返回 false = 不成型。</summary>
    private static bool StraightInfo(int[] counts, int distinct, int w,
        List<ICard> cards, int level, out int mainRank, out bool flush)
    {
        mainRank = 0;
        flush = false;
        for (int r = 2; r < 15; r++)
            if (counts[r] > 1) return false;
        int suitMask = 0;
        foreach (ICard c in cards)
            if (!IsWildI(c, level)) suitMask |= 1 << (c.Suit + 1);
        // 同花与否与窗口无关（旧版逐窗口比较 bestFlush 恒同值），
        // 结果即合法窗口 main 最大者 + 是否同花
        bool isFlush = suitMask == 0
            || (suitMask & (suitMask - 1)) == 0;
        bool hasBest = false;
        int bestMain = 0;
        for (int s = 1; s < 11; s++)
        {
            int present = 0;
            for (int i = 0; i < 5; i++)
                if (counts[FaceOfVal(s + i)] > 0) present++;
            // present==distinct 表示自然点数全在窗口内（旧版
            // 逐点查 faces.Contains 同义）
            if (present != distinct || present + w != 5) continue;
            int topVal = s + 4;
            int mr = topVal == 14 ? 14 : topVal;
            if (!hasBest || mr > bestMain)
            {
                hasBest = true;
                bestMain = mr;
            }
        }
        if (!hasBest) return false;
        mainRank = bestMain;
        flush = isFlush;
        return true;
    }

    /// <summary>连对（3 组×2）/钢板（2 组×3）main（-1 不成型）。main 自然点数，
    /// A 低序列取最高非 A 序列值，逢人配歧义取最大。</summary>
    private static int SeqInfo(int[] counts, int naturalTotal, int w,
        int groups, int each)
    {
        int best = -1;
        int s = 1;
        while (s <= 15 - groups)
        {
            int need = 0;
            int used = 0;
            bool ok = true;
            for (int i = 0; i < groups; i++)
            {
                int c = counts[FaceOfVal(s + i)];
                used += c;
                if (c > each) { ok = false; break; }
                need += Math.Max(0, each - c);
            }
            // used==naturalTotal 表示自然牌全在窗口内（旧版逐点
            // 查 faces.Contains 同义；超 each 提前 break 时 used
            // 不完整，但 ok 已为 false 不影响判定）
            if (ok && used == naturalTotal
                && used + w == groups * each && need == w)
            {
                int topVal = s + groups - 1;
                int mr = (s == 1 && topVal <= 5) ? topVal : FaceOfVal(topVal);
                best = Math.Max(best, mr);
            }
            s++;
        }
        return best;
    }

    // ---------------------------------------------------------------- 大小比较

    // prev 归一化：牌数组 / Classify 结果 / 空（领出）-> info 或 null。
    private static ComboInfo PrevInfo(object prev, int level)
    {
        if (prev == null) return null;
        ComboInfo ci = prev as ComboInfo;
        if (ci != null)
        {
            if (!ci.Valid) return null;
            return ci;
        }
        IList<Card> arr = prev as IList<Card>;
        if (arr != null)
        {
            if (arr.Count == 0) return null;
            return ClassifyI(ToInternal(arr), level);
        }
        return null;
    }

    private static bool CanBeatI(ComboInfo info, ComboInfo last)
    {
        if (info == null) return false;
        if (last == null) return true;
        bool aBomb = info.IsBomb;
        bool bBomb = last.IsBomb;
        if (aBomb && !bBomb) return true;
        if (!aBomb && bBomb) return false;
        if (aBomb && bBomb)
        {
            if (info.Power != last.Power) return info.Power > last.Power;
            return info.MainRank > last.MainRank;
        }
        if (info.Type != last.Type || info.Count != last.Count) return false;
        return info.MainRank > last.MainRank;
    }

    /// <summary>cards 能否压过 prev（prev 空 = 领出，合法恒可）。cards 非法返回 false。</summary>
    public static bool CanBeat(IList<Card> cards, object prev, object levelRank)
    {
        int level = LevelToInt(levelRank);
        // 跟牌意图随上家牌型：上家钢板时歧义牌按钢板判定能否管
        ComboInfo info = ClassifyForPrevI(ToInternal(cards), level,
            PrevInfo(prev, level));
        if (info == null) return false;
        // prev 非空但非法：视为不可压（调用方不应传入非法桌面牌）
        IList<Card> prevArr = prev as IList<Card>;
        if (prevArr != null && prevArr.Count > 0 && PrevInfo(prev, level) == null)
            return false;
        return CanBeatI(info, PrevInfo(prev, level));
    }

    /// <summary>已分类结果能否压过 prev（点牌判定「可出」用：
    /// 调用方已 ClassifyForPrev 一次，不再重复分类）。</summary>
    public static bool CanBeatInfo(ComboInfo info, object prev,
        object levelRank)
    {
        int level = LevelToInt(levelRank);
        IList<Card> prevArr = prev as IList<Card>;
        if (prevArr != null && prevArr.Count > 0 &&
            PrevInfo(prev, level) == null)
            return false;
        return CanBeatI(info, PrevInfo(prev, level));
    }

    /// <summary>两手牌比较：1 = a 压 b，-1 = b 压 a，0 = 同大/不可比/任一非法。
    /// a、b 可为牌数组或 Classify 结果（混用亦可）。</summary>
    public static int Compare(object a, object b, object levelRank)
    {
        int level = LevelToInt(levelRank);
        ComboInfo ib = PrevInfo(b, level);
        IList<Card> aCards = a as IList<Card>;
        ComboInfo ia = aCards != null && ib != null
            ? ClassifyForPrevI(ToInternal(aCards), level, ib)
            : PrevInfo(a, level);
        if (ia == null || ib == null) return 0;
        if (CanBeatI(ia, ib)) return 1;
        if (CanBeatI(ib, ia)) return -1;
        return 0;
    }

    // ---------------------------------------------------------------- 排序/组内顺序

    private static List<ICard> SortI(List<ICard> hand, int level)
    {
        return StableSorted(hand, (a, b) =>
        {
            int sa = StrengthI(a, level);
            int sb = StrengthI(b, level);
            if (sa != sb) return sa > sb;
            if (a.Suit != b.Suit) return a.Suit < b.Suit;
            return a.Id < b.Id;
        });
    }

    /// <summary>手牌排序：强度大到小，同强度花色 ♠♥♣♦ 升序（逢人配与级牌同列）。</summary>
    public static List<Card> SortHand(IList<Card> hand, object levelRank)
    {
        return Origs(SortI(ToInternal(hand), LevelToInt(levelRank)));
    }

    private static List<ICard> BySuitI(List<ICard> cs)
    {
        return StableSorted(cs, (a, b) =>
        {
            if (a.Suit != b.Suit) return a.Suit < b.Suit;
            return a.Id < b.Id;
        });
    }

    /// <summary>组内展示顺序（Swift AI.orderedGroup）：顺子/连对/钢板序列升序、
    /// 三带二三前对后、逢人配摆在所代表位置；非法组合退回强度排序。</summary>
    public static List<Card> OrderedGroup(IList<Card> cards, object levelRank)
    {
        int level = LevelToInt(levelRank);
        return Origs(OrderedI(ToInternal(cards), level));
    }

    /// <summary>按意图牌型排组内顺序（歧义牌按钢板出时逢人配摆
    /// 钢板位置，而不是连对位置）。</summary>
    public static List<Card> OrderedGroupAs(IList<Card> cards,
        object levelRank, string intentType)
    {
        int level = LevelToInt(levelRank);
        return Origs(OrderedI(ToInternal(cards), level, intentType));
    }

    /// <summary>按上家牌型排跟牌组内顺序，领出（prev 空）默认连对。</summary>
    public static List<Card> OrderedGroupForPrev(IList<Card> cards,
        object prev, object levelRank)
    {
        int level = LevelToInt(levelRank);
        ComboInfo last = PrevInfo(prev, level);
        return Origs(OrderedI(ToInternal(cards), level,
            last == null ? null : last.Type));
    }

    private static List<ICard> OrderedI(List<ICard> cards, int level,
        string intentType = null)
    {
        ComboInfo info = ClassifyAsI(cards, level, intentType)
            ?? ClassifyI(cards, level);
        if (info == null) return SortI(cards, level);
        List<ICard> wilds = new List<ICard>();
        List<ICard> naturals = new List<ICard>();
        foreach (ICard c in cards)
        {
            if (IsWildI(c, level)) wilds.Add(c);
            else naturals.Add(c);
        }
        List<ICard> ordered = new List<ICard>();
        switch (info.Type)
        {
            case "straight":
            case "sflush":
                ordered = SequenceOrder(naturals, wilds, 5, 1);
                break;
            case "pairSeq":
                ordered = SequenceOrder(naturals, wilds, 3, 2);
                break;
            case "trioSeq":
                ordered = SequenceOrder(naturals, wilds, 2, 3);
                break;
            case "full":
                ordered = FullOrder(naturals, wilds, level);
                break;
            case "jokerBomb":
                ordered = StableSorted(cards, (a, b) =>
                {
                    if (a.Joker != b.Joker) return a.Joker > b.Joker;
                    return a.Id < b.Id;
                });
                break;
            case "bomb":
            case "pair":
            case "trio":
                ordered = Concat(BySuitI(naturals), wilds);
                break;
            case "single":
                ordered = new List<ICard>(cards);
                break;
        }
        if (ordered.Count != cards.Count) return SortI(cards, level);
        // 同集校验零分配（≤12 张重扫；旧版 HashSet 逐调用分配）
        for (int i = 0; i < ordered.Count; i++)
        {
            bool inCards = false;
            for (int j = 0; j < cards.Count; j++)
                if (cards[j].Id == ordered[i].Id) inCards = true;
            if (!inCards) return SortI(cards, level);
            for (int j = 0; j < i; j++)
                if (ordered[j].Id == ordered[i].Id)
                    return SortI(cards, level);
        }
        return ordered;
    }

    private static List<ICard> SequenceOrder(List<ICard> naturals, List<ICard> wilds,
        int groups, int each)
    {
        int[] counts = new int[15];
        int naturalTotal = 0;
        foreach (ICard c in naturals)
            if (c.Joker == 0)
            {
                counts[c.Rank]++;
                naturalTotal++;
            }
        List<ICard> bestOut = new List<ICard>();
        int bestMain = -1;
        int s = 1;
        while (s <= 15 - groups)
        {
            bool ok = true;
            int need = 0;
            int used = 0;
            for (int i = 0; i < groups; i++)
            {
                int c = counts[FaceOfVal(s + i)];
                used += c;
                if (c > each) ok = false;
                need += Math.Max(0, each - c);
            }
            // used==naturalTotal 表示自然点数全在窗口内
            if (ok && used == naturalTotal
                && used + wilds.Count == groups * each
                && need == wilds.Count)
            {
                int topVal = s + groups - 1;
                int mainRank = (s == 1 && topVal <= 5) ? topVal : FaceOfVal(topVal);
                if (mainRank > bestMain)
                {
                    List<ICard> outList = new List<ICard>();
                    int wi = 0;
                    for (int i = 0; i < groups; i++)
                    {
                        int f = FaceOfVal(s + i);
                        List<ICard> cs = new List<ICard>();
                        foreach (ICard c in naturals)
                            if (c.Rank == f) cs.Add(c);
                        cs = BySuitI(cs);
                        outList.AddRange(cs);
                        for (int k = 0; k < each - cs.Count; k++)
                            outList.Add(wilds[wi++]);
                    }
                    bestOut = outList;
                    bestMain = mainRank;
                }
            }
            s++;
        }
        return bestOut;
    }

    private static List<ICard> FullOrder(List<ICard> naturals, List<ICard> wilds, int level)
    {
        int[] counts = new int[15];
        List<ICard> jokerPair = new List<ICard>();
        foreach (ICard c in naturals)
        {
            if (c.Joker != 0) jokerPair.Add(c);
            else counts[c.Rank]++;
        }
        // 候选遍历序与旧版一致（点数升序、级牌缺席时殿后，
        // 对子组再加 -1 双逢人配/-2 王对），并列时先到者胜
        int[] candA = new int[16];
        int candACount = 0;
        for (int r = 2; r < 15; r++)
            if (counts[r] > 0) candA[candACount++] = r;
        if (wilds.Count > 0 && counts[level] == 0)
            candA[candACount++] = level;
        int[] candB = new int[18];
        int candBCount = 0;
        for (int i = 0; i < candACount; i++)
            candB[candBCount++] = candA[i];
        if (wilds.Count >= 2) candB[candBCount++] = -1;
        bool hasJokerPair = jokerPair.Count == 2 && jokerPair[0].Joker == jokerPair[1].Joker;
        if (hasJokerPair) candB[candBCount++] = -2;

        bool hasBest = false;
        int bestScore0 = 0, bestScore1 = 0, bestScore2 = 0;
        int bestA = 0, bestB = 0, bestNeedA = 0;
        for (int ai = 0; ai < candACount; ai++)
        {
            int a = candA[ai];
            for (int bi = 0; bi < candBCount; bi++)
            {
                int b = candB[bi];
                if (a == b) continue;
                int ca = counts[a];
                int cb = b >= 0 ? counts[b] : 0;
                if (ca > 3 || cb > 2) continue;
                int jokerCards = b == -2 ? 2 : 0;
                if (ca + cb + wilds.Count + jokerCards != 5) continue;
                int needA = Math.Max(0, 3 - ca);
                int needB = b >= 0 ? Math.Max(0, 2 - cb) : (b == -1 ? 2 : 0);
                if (needA + needB != wilds.Count) continue;
                int score0 = RankStrengthI(a, level);
                bool greater = score0 != bestScore0
                    ? score0 > bestScore0
                    : ca != bestScore1 ? ca > bestScore1
                    : cb > bestScore2;
                if (!hasBest || greater)
                {
                    hasBest = true;
                    bestScore0 = score0;
                    bestScore1 = ca;
                    bestScore2 = cb;
                    bestA = a; bestB = b; bestNeedA = needA;
                }
            }
        }
        if (!hasBest) return new List<ICard>();
        List<ICard> outList = new List<ICard>();
        List<ICard> trioCs = new List<ICard>();
        foreach (ICard c in naturals)
            if (c.Rank == bestA) trioCs.Add(c);
        outList.AddRange(BySuitI(trioCs));
        outList.AddRange(Slice(wilds, 0, bestNeedA));
        if (bestB >= 0)
        {
            List<ICard> pairCs = new List<ICard>();
            foreach (ICard c in naturals)
                if (c.Rank == bestB) pairCs.Add(c);
            outList.AddRange(BySuitI(pairCs));
        }
        else if (bestB == -2)
        {
            outList.AddRange(jokerPair);
        }
        outList.AddRange(Slice(wilds, bestNeedA, wilds.Count - bestNeedA));
        return outList;
    }

    // ---------------------------------------------------------------- 组合生成

    /// <summary>
    /// 生成手牌中所有值得考虑的组合（Swift AI.genCombos 移植）：单/对/三/
    /// 三带二（含带王对）/顺子（含同花顺）/连对/钢板/各种张数炸弹/天王炸，
    /// 逢人配可补任何缺口（王除外）。每组已按 OrderedGroup 排好。
    /// </summary>
    public static List<List<Card>> GenCombos(IList<Card> hand, object levelRank)
    {
        int level = LevelToInt(levelRank);
        List<List<Card>> outList = new List<List<Card>>();
        foreach (Cand entry in GenCombosI(ToInternal(hand), level, null))
            outList.Add(Origs(OrderedI(entry.Cards, level, entry.Info.Type)));
        return outList;
    }

    private class Part
    {
        public int Rank;
        public List<ICard> Natural;
        public int Wild;
    }

    // 候选去重键：排序后 Id 逐个打包成字符 + 牌型码。
    // Id 超出字符打包范围（约定外大 Id/重复 Id 兜底负数）
    // 时退回字符串拼接，保证键唯一性不打折。
    private static string CandKey(List<ICard> cs, string type)
    {
        int[] ids = new int[cs.Count];
        for (int i = 0; i < cs.Count; i++) ids[i] = cs[i].Id;
        Array.Sort(ids);
        char typeCode;
        switch (type)
        {
            case "single": typeCode = 'a'; break;
            case "pair": typeCode = 'b'; break;
            case "trio": typeCode = 'c'; break;
            case "full": typeCode = 'd'; break;
            case "straight": typeCode = 'e'; break;
            case "pairSeq": typeCode = 'f'; break;
            case "trioSeq": typeCode = 'g'; break;
            case "bomb": typeCode = 'h'; break;
            case "sflush": typeCode = 'i'; break;
            case "jokerBomb": typeCode = 'j'; break;
            default: typeCode = '?'; break;
        }
        for (int i = 0; i < ids.Length; i++)
        {
            if (ids[i] < -30000 || ids[i] > 35535)
                return "|" + string.Join(",", ids) + "|" + type;
        }
        char[] buf = new char[ids.Length + 1];
        buf[0] = typeCode;
        for (int i = 0; i < ids.Length; i++)
            buf[i + 1] = (char)(ids[i] + 30000);
        return new string(buf);
    }

    // 候选签名（牌型/main/张数/威力）字符打包，替代逐候选
    // 拼 "type|main|count|power" 字符串（提示去重/Decide
    // 短名单逐候选调用）；未知牌型退回旧拼串保唯一性
    private static string CandSig(ComboInfo info)
    {
        char typeCode;
        switch (info.Type)
        {
            case "single": typeCode = 'a'; break;
            case "pair": typeCode = 'b'; break;
            case "trio": typeCode = 'c'; break;
            case "full": typeCode = 'd'; break;
            case "straight": typeCode = 'e'; break;
            case "pairSeq": typeCode = 'f'; break;
            case "trioSeq": typeCode = 'g'; break;
            case "bomb": typeCode = 'h'; break;
            case "sflush": typeCode = 'i'; break;
            case "jokerBomb": typeCode = 'j'; break;
            default:
                return info.Type + "|" + info.MainRank + "|"
                    + info.Count + "|" + info.Power.ToString(
                        System.Globalization.CultureInfo
                            .InvariantCulture);
        }
        char[] buf = new char[4];
        buf[0] = typeCode;
        buf[1] = (char)info.MainRank;
        buf[2] = (char)info.Count;
        buf[3] = (char)(info.Power * 2.0);
        return new string(buf);
    }

    // Id 集合键字符打包（MinTurns 记忆化/去重，替代
    // List+Sort+string.Join 拼数字串）；超范围退回拼串
    private static string IdSetKey(List<ICard> cards)
    {
        int[] ids = new int[cards.Count];
        bool outOfRange = false;
        for (int i = 0; i < cards.Count; i++)
        {
            ids[i] = cards[i].Id;
            if (ids[i] < -30000 || ids[i] > 35535)
                outOfRange = true;
        }
        Array.Sort(ids);
        if (outOfRange)
            return "|" + string.Join(",", ids);
        char[] buf = new char[ids.Length + 1];
        buf[0] = '\0';
        for (int i = 0; i < ids.Length; i++)
            buf[i + 1] = (char)(ids[i] + 30000);
        return new string(buf);
    }

    // 出掉 used 后剩余手牌（保序，零分配重扫替代 HashSet+
    // FindAll 闭包；used ≤12 张、手牌 ≤27 张）
    private static List<ICard> RemainingAfter(List<ICard> hand,
        List<ICard> used)
    {
        List<ICard> rest = new List<ICard>(hand.Count);
        foreach (ICard c in hand)
        {
            bool isUsed = false;
            foreach (ICard u in used)
                if (u.Id == c.Id) { isUsed = true; break; }
            if (!isUsed) rest.Add(c);
        }
        return rest;
    }

    // 返回候选列表，Info 为生成时已算好的牌型（免重复 Classify）。
    // grouped 非空时同点数优先取拆损档位小的牌（散牌优先于成型
    // 组合里的牌，保证散牌候选真的生成出来，v2.0.32 提示不拆
    // 同花顺；档位直查分组，免逐调用建 prefer 字典）。
    private static List<Cand> GenCombosI(List<ICard> hand, int level,
        GroupedTiers grouped)
    {
        List<Cand> combos = new List<Cand>();
        HashSet<string> seen = new HashSet<string>();
        // intent 非空时按意图牌型生成候选：两张逢人配的歧义牌
        // 连对/钢板两个候选都要保留（跟钢板时只有钢板解释能管），
        // 去重键带牌型，同组牌不同解释不互相吞掉。
        // 第三批：去重键改字符打包（原 string.Join 逐候选拼
        // 数字串，GenCombos 是 AI 前瞻/理牌的热路径）；单/对/
        // 三/炸弹/天王炸生成时牌型 main 已知，直构 Info 免
        // ClassifyAsI 的字典分配，候选列表与旧版逐项一致
        // （已对照测试）。三带二/顺子/连对/钢板有逢人配歧义
        // 取 main 最大，仍走 Classify。
        Action<List<ICard>, ComboInfo> addKnown = (cs, info) =>
        {
            if (cs.Count == 0 || info == null) return;
            string key = CandKey(cs, info.Type);
            if (!seen.Add(key)) return;
            combos.Add(new Cand { Cards = cs, Info = info });
        };
        Action<List<ICard>, string> addAs = (cs, intent) =>
        {
            if (cs.Count == 0) return;
            // 去重前置：同牌集+同牌型已入池时 Classify 结果
            // 必然被 addKnown 去重，先跳过免重复判定（三带二
            // 双向构造/顺子多窗口同集是主要重复来源）。只查
            // 不插入，判定失败的牌集不污染 seen。
            if (intent != null && seen.Contains(CandKey(cs, intent)))
                return;
            ComboInfo info = ClassifyAsI(cs, level, intent);
            if (info == null) return;
            addKnown(cs, info);
        };
        // 构造牌型已知但 Classify 可能给出别的解释（三带二
        // 构造出级牌五炸、顺子构造出同花顺）时用 assumed 只
        // 做去重前置检查，判定仍走默认 Classify，结果不变
        Action<List<ICard>, string> addAssumed = (cs, assumed) =>
        {
            if (cs.Count == 0) return;
            if (seen.Contains(CandKey(cs, assumed))) return;
            ComboInfo info = ClassifyI(cs, level);
            if (info == null) return;
            addKnown(cs, info);
        };

        List<ICard> wilds = new List<ICard>();
        List<ICard> jokers = new List<ICard>();
        List<ICard>[] byRank = new List<ICard>[15];
        foreach (ICard c in hand)
        {
            if (IsWildI(c, level)) wilds.Add(c);
            else if (c.Joker != 0) jokers.Add(c);
            else
            {
                if (byRank[c.Rank] == null)
                    byRank[c.Rank] = new List<ICard>();
                byRank[c.Rank].Add(c);
            }
        }
        // 同点数排序：拆损档位升序、花色升序、Id 升序（全序，
        // 插入排序原地完成与旧 StableSorted 结果一致）
        for (int r = 2; r < 15; r++)
        {
            List<ICard> cs = byRank[r];
            if (cs == null || cs.Count <= 1) continue;
            for (int i = 1; i < cs.Count; i++)
            {
                ICard key = cs[i];
                int keyTier = 0;
                if (grouped != null)
                {
                    int gi;
                    if (grouped.ById.TryGetValue(key.Id, out gi))
                        keyTier = grouped.Groups[gi].Tier;
                }
                int j = i - 1;
                while (j >= 0)
                {
                    ICard o = cs[j];
                    int oTier = 0;
                    if (grouped != null)
                    {
                        int gi;
                        if (grouped.ById.TryGetValue(o.Id, out gi))
                            oTier = grouped.Groups[gi].Tier;
                    }
                    bool keyFirst = keyTier != oTier
                        ? keyTier < oTier
                        : key.Suit != o.Suit
                            ? key.Suit < o.Suit
                            : key.Id < o.Id;
                    if (!keyFirst) break;
                    cs[j + 1] = o;
                    j--;
                }
                cs[j + 1] = key;
            }
        }

        // 单张：每种牌一张代表（牌型已知，直构 Info）
        for (int r = 2; r < 15; r++)
            if (byRank[r] != null)
                addKnown(new List<ICard> { byRank[r][0] },
                    Info("single", RankStrengthI(r, level), 1, 0.0));
        if (wilds.Count > 0)
            addKnown(new List<ICard> { wilds[0] },
                Info("single", 90, 1, 0.0));
        foreach (int j in new[] { 1, 2 })
        {
            foreach (ICard c in jokers)
            {
                if (c.Joker == j)
                {
                    addKnown(new List<ICard> { c },
                        Info("single", j == 2 ? 100 : 99, 1, 0.0));
                    break;
                }
            }
        }

        // 对子 / 三张（含逢人配补齐）
        for (int r = 2; r < 15; r++)
        {
            List<ICard> cs = byRank[r];
            if (cs == null) continue;
            int main = RankStrengthI(r, level);
            if (cs.Count >= 2)
                addKnown(new List<ICard> { cs[0], cs[1] },
                    Info("pair", main, 2, 0.0));
            if (cs.Count >= 3)
                addKnown(new List<ICard> { cs[0], cs[1], cs[2] },
                    Info("trio", main, 3, 0.0));
            if (wilds.Count > 0 && cs.Count == 1)
                addKnown(new List<ICard> { cs[0], wilds[0] },
                    Info("pair", main, 2, 0.0));
            if (wilds.Count > 0 && cs.Count == 2)
                addKnown(new List<ICard> { cs[0], cs[1], wilds[0] },
                    Info("trio", main, 3, 0.0));
            if (wilds.Count >= 2 && cs.Count == 1)
                addKnown(new List<ICard> { cs[0], wilds[0], wilds[1] },
                    Info("trio", main, 3, 0.0));
        }
        foreach (int j in new[] { 1, 2 })
        {
            List<ICard> js = new List<ICard>();
            foreach (ICard c in jokers) if (c.Joker == j) js.Add(c);
            if (js.Count >= 2)
                addKnown(new List<ICard> { js[0], js[1] },
                    Info("pair", j == 2 ? 100 : 99, 2, 0.0));
        }
        if (wilds.Count >= 2)
            addKnown(new List<ICard> { wilds[0], wilds[1] },
                Info("pair", 90, 2, 0.0));
        if (jokers.Count == 4)
            addKnown(new List<ICard>(jokers),
                Info("jokerBomb", 1000, 4, 100.0));

        // 炸弹：各种张数（自然牌 + 可选逢人配），跟牌能用最小的炸弹压
        for (int r = 2; r < 15; r++)
        {
            List<ICard> cs = byRank[r];
            if (cs == null) continue;
            for (int useWild = 0; useWild <= wilds.Count; useWild++)
                for (int natural = 1; natural <= cs.Count; natural++)
                    if (natural + useWild >= 4 && (cs.Count >= 4 || useWild > 0))
                    {
                        List<ICard> bc = new List<ICard>(
                            natural + useWild);
                        for (int k = 0; k < natural; k++)
                            bc.Add(cs[k]);
                        for (int k = 0; k < useWild; k++)
                            bc.Add(wilds[k]);
                        addKnown(bc,
                            Info("bomb", RankStrengthI(r, level),
                                natural + useWild, natural + useWild));
                    }
        }

        // 三带二：三张组 × 对子组；对子组可为两张逢人配或一对同种王
        List<Part> trioParts = new List<Part>();
        List<Part> pairParts = new List<Part>();
        for (int r = 2; r < 15; r++)
        {
            List<ICard> cs = byRank[r];
            if (cs == null) continue;
            if (cs.Count >= 3)
                trioParts.Add(new Part { Rank = r, Natural = new List<ICard> { cs[0], cs[1], cs[2] }, Wild = 0 });
            if (cs.Count == 2 && wilds.Count > 0)
                trioParts.Add(new Part { Rank = r, Natural = new List<ICard>(cs), Wild = 1 });
            if (cs.Count == 1 && wilds.Count >= 2)
                trioParts.Add(new Part { Rank = r, Natural = new List<ICard>(cs), Wild = 2 });
            if (cs.Count >= 2)
                pairParts.Add(new Part { Rank = r, Natural = new List<ICard> { cs[0], cs[1] }, Wild = 0 });
            if (cs.Count == 1 && wilds.Count > 0)
                pairParts.Add(new Part { Rank = r, Natural = new List<ICard>(cs), Wild = 1 });
        }
        if (wilds.Count >= 2)
            pairParts.Add(new Part { Rank = -1, Natural = new List<ICard>(), Wild = 2 });
        foreach (int j in new[] { 1, 2 })
        {
            List<ICard> js = new List<ICard>();
            foreach (ICard c in jokers) if (c.Joker == j) js.Add(c);
            if (js.Count >= 2)
                pairParts.Add(new Part { Rank = -1 - j, Natural = new List<ICard> { js[0], js[1] }, Wild = 0 });
        }
        foreach (Part t in trioParts)
        {
            foreach (Part p in pairParts)
            {
                if (t.Rank == p.Rank) continue;
                int needWild = t.Wild + p.Wild;
                if (needWild > wilds.Count) continue;
                List<ICard> fc = new List<ICard>(5);
                fc.AddRange(t.Natural);
                fc.AddRange(p.Natural);
                for (int k = 0; k < needWild; k++)
                    fc.Add(wilds[k]);
                addAssumed(fc, "full");
            }
        }

        // 顺子：逐窗口先按花色尝试（凑同花顺，异花色牌留手里），再通用顺子
        for (int s = 1; s < 11; s++)
        {
            for (int suit = 0; suit < 4; suit++)
            {
                List<ICard> pick = new List<ICard>(5);
                int missing = 0;
                for (int i = 0; i < 5; i++)
                {
                    List<ICard> cs = byRank[FaceOfVal(s + i)];
                    ICard found = null;
                    if (cs != null)
                        foreach (ICard c in cs)
                        {
                            if (c.Suit == suit) { found = c; break; }
                        }
                    if (found != null) pick.Add(found);
                    else missing++;
                }
                if (missing <= wilds.Count)
                {
                    for (int k = 0; k < missing; k++)
                        pick.Add(wilds[k]);
                    addAssumed(pick, "straight");
                }
            }
            List<ICard> pick2 = new List<ICard>(5);
            int missing2 = 0;
            for (int i = 0; i < 5; i++)
            {
                List<ICard> cs = byRank[FaceOfVal(s + i)];
                if (cs != null) pick2.Add(cs[0]);
                else missing2++;
            }
            if (missing2 <= wilds.Count)
            {
                for (int k = 0; k < missing2; k++)
                    pick2.Add(wilds[k]);
                addAssumed(pick2, "straight");
            }
        }

        // 连对 / 钢板：逐窗口每点取所需张数，缺口逢人配补。
        // 按窗口意图生成，歧义牌两解释都进候选池（领出侧再
        // 剔除钢板解释，默认连对，见 FilterLeadCandidates）。
        foreach (int[] spec in new[] { new[] { 3, 2 }, new[] { 2, 3 } })
        {
            int groups = spec[0];
            int each = spec[1];
            string seqIntent = groups == 3 ? "pairSeq" : "trioSeq";
            int s = 1;
            while (s <= 15 - groups)
            {
                List<ICard> pick = new List<ICard>(groups * each);
                int need = 0;
                for (int i = 0; i < groups; i++)
                {
                    List<ICard> cs = byRank[FaceOfVal(s + i)];
                    int take = cs == null
                        ? 0 : Math.Min(each, cs.Count);
                    for (int k = 0; k < take; k++)
                        pick.Add(cs[k]);
                    need += each - take;
                }
                if (need <= wilds.Count)
                {
                    for (int k = 0; k < need; k++)
                        pick.Add(wilds[k]);
                    addAs(pick, seqIntent);
                }
                s++;
            }
        }
        return combos;
    }

    // ---------------------------------------------------------------- 一键理牌

    private static int GroupScore(List<ICard> cards, ComboInfo info)
    {
        int weight = 1000;
        switch (info == null ? "" : info.Type)
        {
            case "jokerBomb": weight = 10000; break;
            case "bomb": weight = 8000 + Math.Min(cards.Count, 12) * 100; break;
            case "sflush": weight = 8550; break;
            case "trioSeq": weight = 7000; break;
            case "pairSeq": weight = 6000; break;
            case "full": weight = 5000; break;
            case "straight": weight = 4000; break;
            case "trio": weight = 3000; break;
            case "pair": weight = 2000; break;
            case "single": weight = 1000; break;
        }
        int mainRank = info == null ? 0 : info.MainRank;
        return weight * 100 + cards.Count * 100 + Math.Min(mainRank, 100);
    }

    /// <summary>
    /// 理牌列标签（TableView.groupTag）：单张/对子/三张无标签（""），炸弹红
    /// 「炸弹/五炸…十炸」（11 张以上同 Swift 回到「炸弹」）、同花顺、
    /// 钢板、连对（三连对 cn[3] 为空故只写「连对」，四连对起带数字，
    /// 与 Swift groupTag 原码一致）、顺子、三带二、天王炸。
    /// </summary>
    public static string GroupLabel(ComboInfo info, int count)
    {
        return GroupLabelType(info == null ? "" : info.Type, count);
    }

    private static readonly string[] GroupLabelCn =
        { "", "", "", "", "四", "五", "六", "七", "八", "九", "十" };

    private static string GroupLabelType(string type, int count)
    {
        if (string.IsNullOrEmpty(type)) return "";
        string[] cn = GroupLabelCn;
        switch (type)
        {
            case "jokerBomb": return "天王炸";
            case "bomb":
                return (count >= 5 && count < cn.Length) ? cn[count] + "炸" : "炸弹";
            case "sflush": return "同花顺";
            case "straight": return "顺子";
            case "trioSeq": return "钢板";
            case "pairSeq":
                int pairs = count / 2;
                return (pairs >= 3 && pairs < cn.Length) ? cn[pairs] + "连对" : "连对";
            case "full": return "三带二";
            default: return "";
        }
    }

    /// <summary>
    /// 一键理牌：返回列数组，每列含 Cards/Label/Type/Name/MainRank/
    /// Power/Count/IsBomb，强组合在左、单张在右，组内已排序。
    /// 提取优先级：天王炸 → 6+ 炸 → 同花顺 → 5 炸 → 4 炸 →
    /// 三带二 → 三连对 → 顺子 → 三张 → 对子 → 单张。
    /// 默认不组合钢板（连续三张留作三带二/三张，出牌与提示仍可出钢板）。
    /// </summary>
    public static List<GroupColumn> GroupHand(IList<Card> hand, object levelRank)
    {
        int level = LevelToInt(levelRank);
        // 第三批：复用 GroupedTiersOf 的分组缓存（按手牌集合
        // 签名+级牌缓存，逢人配由级牌决定、无理牌模式参数，
        // 缓存失效条件即手牌集合或级牌变化）。理牌切换来回、
        // 快照同手牌、AI 前瞻已算过的剩余手牌都不再同步全量
        // 重组；每列重建列对象与 Cards 列表（调用方会排序/
        // 清空列列表，不能共享缓存对象），Cards 映射回本次
        // 传入的原 Card 对象。无 Id 或 Id 重复时走原全量路径
        // （内部临时 Id 按位置生成，缓存映射不可靠）。
        List<ICard> handI = ToInternal(hand);
        bool idsOk = hand.Count > 0;
        HashSet<int> seenIds = new HashSet<int>();
        foreach (Card c in hand)
        {
            if (c == null || !c.Id.HasValue
                || !seenIds.Add(c.Id.Value))
            {
                idsOk = false;
                break;
            }
        }
        List<GroupColumn> outList = new List<GroupColumn>();
        if (idsOk)
        {
            // 缓存里存了组内顺序与牌型数值，直接映射原 Card，
            // 免逐组 OrderedI/ClassifyI（结果与全量路径一致）
            Dictionary<int, ICard> byId = new Dictionary<int, ICard>();
            foreach (ICard c in handI) byId[c.Id] = c;
            foreach (GroupTier g in GroupedTiersOf(handI, level).Groups)
            {
                List<Card> cards = new List<Card>(g.Count);
                foreach (int id in g.OrderedIds)
                {
                    ICard c;
                    if (byId.TryGetValue(id, out c)) cards.Add(c.Orig);
                }
                outList.Add(new GroupColumn
                {
                    Cards = cards,
                    Label = GroupLabelType(g.Type, g.Count),
                    Type = g.Type,
                    Name = ComboName(g.Type, g.Count),
                    MainRank = g.MainRank,
                    Power = g.Power,
                    Count = g.Count,
                    IsBomb = g.IsBomb,
                });
            }
            return outList;
        }
        foreach (List<ICard> g in GroupCardsI(handI, level))
        {
            ComboInfo info = ClassifyI(g, level);
            outList.Add(new GroupColumn
            {
                Cards = Origs(g),
                Label = GroupLabel(info, g.Count),
                Type = info == null ? "" : info.Type,
                Name = ComboName(info == null ? "" : info.Type, g.Count),
                MainRank = info == null ? 0 : info.MainRank,
                Power = info == null ? 0.0 : info.Power,
                Count = g.Count,
                IsBomb = info != null && info.IsBomb,
            });
        }
        return outList;
    }

    // 理牌组三带二时整组取牌：三张/对子须把该点数在牌池里取完，
    // 不从另一组三张里拆两张凑对（33344455 应组 44455+333，
    // 而不是 44433+55+3；只有 333444 时保留两组三张，不硬凑）。
    // 逢人配补齐（对子+逢人配成三张、单张+逢人配成对子）仍可组。
    // poolCount 由调用方按当前牌池算好传入（同一轮扫描内
    // 牌池不变，旧版逐候选重算两本 Dictionary）
    private static bool FullKeepsWholeRanks(List<ICard> cs,
        int[] poolCount, int level)
    {
        for (int i = 0; i < cs.Count; i++)
        {
            ICard c = cs[i];
            if (c.Joker != 0 || IsWildI(c, level)) continue;
            bool seenBefore = false;
            int taken = 0;
            for (int j = 0; j < cs.Count; j++)
            {
                ICard x = cs[j];
                if (x.Joker != 0 || IsWildI(x, level)
                    || x.Rank != c.Rank) continue;
                taken++;
                if (j < i) seenBefore = true;
            }
            if (!seenBefore && taken != poolCount[c.Rank])
                return false;
        }
        return true;
    }

    // 理牌提取阶段 {type, minCount, maxCount}（静态表，
    // 旧版每调用分配 object[][] 并装箱）
    private static readonly string[] GroupStageTypes =
    {
        "jokerBomb", "bomb", "sflush", "bomb", "bomb", "full",
        "pairSeq", "straight", "trio", "pair", "single",
    };
    private static readonly int[] GroupStageMin =
        { 4, 6, 5, 5, 4, 5, 6, 5, 3, 2, 1 };
    private static readonly int[] GroupStageMax =
        { 4, 12, 5, 5, 4, 5, 6, 5, 3, 2, 1 };

    private static List<List<ICard>> GroupCardsI(List<ICard> hand, int level)
    {
        if (hand.Count == 0) return new List<List<ICard>>();
        List<ICard> pool = new List<ICard>(hand);
        List<List<ICard>> groups = new List<List<ICard>>();
        // 与 Swift 等价的优化：牌池不变时不重复生成组合（Swift 每阶段
        // 都重新 genCombos，同一牌池结果相同）；提取一组后才重新生成。
        List<Cand> combos = GenCombosI(pool, level, null);
        for (int stage = 0; stage < GroupStageTypes.Length; stage++)
        {
            string stageType = GroupStageTypes[stage];
            int stageMin = GroupStageMin[stage];
            int stageMax = GroupStageMax[stage];
            while (pool.Count > 0)
            {
                int[] poolCount = null;
                if (stageType == "full")
                {
                    poolCount = new int[15];
                    foreach (ICard c in pool)
                    {
                        if (c.Joker != 0 || IsWildI(c, level))
                            continue;
                        poolCount[c.Rank]++;
                    }
                }
                List<ICard> best = null;
                int bestWilds = 0;
                int bestScore = -1;
                foreach (Cand entry in combos)
                {
                    List<ICard> cs = entry.Cards;
                    ComboInfo info = entry.Info;
                    if (info.Type != stageType || cs.Count < stageMin || cs.Count > stageMax)
                        continue;
                    if (stageType == "full"
                        && !FullKeepsWholeRanks(cs, poolCount, level))
                        continue;
                    int wilds = 0;
                    foreach (ICard c in cs) if (IsWildI(c, level)) wilds++;
                    int score = GroupScore(cs, info);
                    if (best != null)
                    {
                        if (score < bestScore) continue;
                        if (score == bestScore && wilds >= bestWilds) continue;
                    }
                    best = cs;
                    bestWilds = wilds;
                    bestScore = score;
                }
                if (best == null) break;
                groups.Add(OrderedI(best, level));
                pool = RemainingAfter(pool, best);
                if (pool.Count > 0)
                    combos = GenCombosI(pool, level, null);
            }
        }
        foreach (ICard c in pool) groups.Add(new List<ICard> { c });
        // 成列排序：评分降序（稳定，强组合在左）
        List<KeyValuePair<List<ICard>, int>> scored =
            new List<KeyValuePair<List<ICard>, int>>();
        foreach (List<ICard> g in groups)
            scored.Add(new KeyValuePair<List<ICard>, int>(g, GroupScore(g, ClassifyI(g, level))));
        scored = StableSorted(scored, (a, b) => a.Value > b.Value);
        List<List<ICard>> outList = new List<List<ICard>>();
        foreach (KeyValuePair<List<ICard>, int> x in scored) outList.Add(x.Key);
        return outList;
    }

    // ---------------------------------------------------------------- 代价评估

    private static int BreakTier(string type, int count)
    {
        switch (type)
        {
            case "jokerBomb": return 6000;
            case "sflush": return 5500;
            case "bomb": return 4500 + count * 100;
            case "trioSeq": return 3500;
            case "pairSeq": return 3000;
            case "straight": return 2500;
            case "full": return 2000;
            case "trio": return 1000;
            case "pair": return 600;
            default: return 0;
        }
    }

    // 理牌分组的拆损档位（带缓存）。缓存键字符打包：每牌
    // 两字符（Id 偏移 + 点数/花色/王编码）排序后拼串，与旧版
    // 逐牌拼 "id:rank:suit:joker" 字符串同集合同命中语义，
    // 免每调用分配 n 个字符串+列表（AI 前瞻逐剩余局面调用）。
    // Id 超出打包范围时退回旧字符串键。
    private static string GroupCacheKey(List<ICard> hand, int level)
    {
        long[] codes = new long[hand.Count];
        for (int i = 0; i < hand.Count; i++)
        {
            ICard c = hand[i];
            if (c.Id < -30000 || c.Id > 35535)
            {
                List<string> sigs = new List<string>();
                foreach (ICard x in hand)
                    sigs.Add(x.Id + ":" + x.Rank + ":" + x.Suit
                        + ":" + x.Joker);
                sigs.Sort(StringComparer.Ordinal);
                return level + "|" + string.Join(",", sigs);
            }
            int tail = c.Rank * 32 + (c.Suit + 1) * 4 + c.Joker;
            codes[i] = ((long)(c.Id + 30000) << 16) | (uint)tail;
        }
        Array.Sort(codes);
        char[] buf = new char[codes.Length * 2 + 1];
        buf[0] = (char)level;
        for (int i = 0; i < codes.Length; i++)
        {
            buf[i * 2 + 1] = (char)(codes[i] >> 16);
            buf[i * 2 + 2] = (char)(codes[i] & 0xFFFF);
        }
        return new string(buf);
    }

    private static GroupedTiers GroupedTiersOf(List<ICard> hand, int level)
    {
        string key = GroupCacheKey(hand, level);
        lock (GroupCacheLock)
        {
            GroupedTiers hit;
            if (GroupCache.TryGetValue(key, out hit)) return hit;
        }
        List<GroupTier> groups = new List<GroupTier>();
        Dictionary<int, int> byId = new Dictionary<int, int>();
        foreach (List<ICard> g in GroupCardsI(hand, level))
        {
            ComboInfo info = ClassifyI(g, level);
            HashSet<int> ids = new HashSet<int>();
            int[] orderedIds = new int[g.Count];
            for (int i = 0; i < g.Count; i++)
            {
                ids.Add(g[i].Id);
                orderedIds[i] = g[i].Id;
                byId[g[i].Id] = groups.Count;
            }
            groups.Add(new GroupTier
            {
                Ids = ids,
                Count = g.Count,
                Tier = BreakTier(info == null ? "" : info.Type, g.Count),
                Type = info == null ? "" : info.Type,
                OrderedIds = orderedIds,
                MainRank = info == null ? 0 : info.MainRank,
                Power = info == null ? 0.0 : info.Power,
                IsBomb = info != null && info.IsBomb,
            });
        }
        GroupedTiers outTiers = new GroupedTiers { Groups = groups, ById = byId };
        lock (GroupCacheLock)
        {
            if (GroupCache.Count > 64) GroupCache.Clear();
            GroupCache[key] = outTiers;
        }
        return outTiers;
    }

    /// <summary>结构拆损：候选只取走某个成型组合列的一部分时，按被拆
    /// 组合的价值罚分；整组出/散牌为 0。</summary>
    // 拆损计数零分配：候选 ≤12 张，按组下标去重后重扫计数
    // （旧版每候选分配 Dictionary，AI/提示评分逐候选调用）。
    private static int StructuralBreakPenalty(List<ICard> cards,
        GroupedTiers grouped)
    {
        int penalty = 0;
        for (int i = 0; i < cards.Count; i++)
        {
            int gi;
            if (!grouped.ById.TryGetValue(cards[i].Id, out gi))
                continue;
            bool seenBefore = false;
            int taken = 0;
            for (int j = 0; j < cards.Count; j++)
            {
                int gj;
                if (!grouped.ById.TryGetValue(cards[j].Id, out gj)
                    || gj != gi) continue;
                taken++;
                if (j < i) seenBefore = true;
            }
            if (seenBefore) continue;
            GroupTier g = grouped.Groups[gi];
            if (g.Count > 1 && taken < g.Count) penalty += g.Tier;
        }
        return penalty;
    }

    /// <summary>候选是否拆了炸弹类整组（炸弹/同花顺/天王炸列只取走一部分）。
    /// 提示专用：拆炸弹拼三带二等普通牌型不进提示候选（见 HintAdviceI）。</summary>
    private static bool BreaksBombGroup(List<ICard> cards, GroupedTiers grouped)
    {
        for (int i = 0; i < cards.Count; i++)
        {
            int gi;
            if (!grouped.ById.TryGetValue(cards[i].Id, out gi))
                continue;
            GroupTier g = grouped.Groups[gi];
            if (g.Count <= 1
                || !(g.Type == "bomb" || g.Type == "sflush"
                    || g.Type == "jokerBomb"))
                continue;
            bool seenBefore = false;
            int taken = 0;
            for (int j = 0; j < cards.Count; j++)
            {
                int gj;
                if (!grouped.ById.TryGetValue(cards[j].Id, out gj)
                    || gj != gi) continue;
                taken++;
                if (j < i) seenBefore = true;
            }
            if (!seenBefore && taken < g.Count) return true;
        }
        return false;
    }

    /// <summary>不拆炸弹类整组的候选（一手走完除外，与提示同
    /// 口径）。AI 候选池先过这层，拆炸弹拼普通牌型不进决策。</summary>
    private static List<Cand> IntactCandidates(List<Cand> cands,
        GroupedTiers grouped, int handSize)
    {
        List<Cand> outList = new List<Cand>(cands.Count);
        foreach (Cand c in cands)
            if (c.Cards.Count == handSize
                || !BreaksBombGroup(c.Cards, grouped))
                outList.Add(c);
        return outList;
    }

    /// <summary>领出口径过滤：两张逢人配歧义牌领出默认连对，
    /// 剔除其钢板解释候选（钢板解释只在跟钢板时用）。普通
    /// 钢板（构不成连对）不受影响，照常可领。</summary>
    private static List<Cand> FilterLeadCandidates(List<Cand> cands, int level)
    {
        // 连对/钢板双解释只在恰两张逢人配时成立（无逢人配
        // 点数集大小矛盾、一张逢人配必有点数 ≥3 破连对），
        // 非双逢人配的钢板候选免 ClassifyAsI 重判
        List<Cand> outList = new List<Cand>(cands.Count);
        foreach (Cand c in cands)
        {
            if (c.Info.Type == "trioSeq" && c.Cards.Count == 6)
            {
                int wilds = 0;
                foreach (ICard x in c.Cards)
                    if (IsWildI(x, level)) wilds++;
                if (wilds == 2
                    && ClassifyAsI(c.Cards, level, "pairSeq") != null)
                    continue;
            }
            outList.Add(c);
        }
        return outList;
    }

    /// <summary>拆牌代价（v2.0.32）：候选部分动了某个成型组合列就按组合价值罚分；
    /// 整组出/整组拼组/散牌不罚。逢人配另计小价；三带二带王对计大价。</summary>
    private static int BreakPenalty(List<ICard> cards, GroupedTiers grouped,
        ComboInfo info, int level)
    {
        int penalty = StructuralBreakPenalty(cards, grouped);
        int wildUsed = 0;
        int jokerUsed = 0;
        foreach (ICard c in cards)
        {
            if (IsWildI(c, level)) wildUsed++;
            if (c.Joker != 0) jokerUsed++;
        }
        bool structured = info.Type == "full" || info.Type == "straight"
            || info.Type == "pairSeq" || info.Type == "trioSeq" || info.Type == "sflush";
        penalty += wildUsed * (structured ? 40 : 120);
        if (info.Type == "full") penalty += jokerUsed * 3000;
        return penalty;
    }

    private static int FollowCost(List<ICard> cards, GroupedTiers grouped,
        ComboInfo info, int level)
    {
        if (info.IsBomb)
            return 100000 + (int)(info.Power * 1000.0) + info.MainRank;
        return info.MainRank * 20 + cards.Count * 2
            + BreakPenalty(cards, grouped, info, level);
    }

    private static int LeadScore(List<ICard> cards, GroupedTiers grouped,
        ComboInfo info, int level)
    {
        if (info.IsBomb)
            return 100000 + (int)(info.Power * 1000.0) + info.MainRank;
        int pref = 5;
        switch (info.Type)
        {
            case "full":
            case "pairSeq":
            case "trioSeq": pref = 0; break;
            case "straight": pref = 1; break;
            case "trio": pref = 2; break;
            case "pair": pref = 3; break;
            case "single": pref = 4; break;
        }
        return pref * 10000 + info.MainRank * 20 - cards.Count * 15
            + BreakPenalty(cards, grouped, info, level) * 3;
    }

    // 候选组合 + 理牌分组
    private static Candidates CandidatesOf(List<ICard> hand, int level)
    {
        GroupedTiers grouped = GroupedTiersOf(hand, level);
        return new Candidates { Cands = GenCombosI(hand, level, grouped), Grouped = grouped };
    }

    private static Cand BestByCost(List<Cand> cands, GroupedTiers grouped, int level,
        bool lead)
    {
        Cand best = null;
        int bestCost = 0;
        foreach (Cand c in cands)
        {
            int cost = lead
                ? LeadScore(c.Cards, grouped, c.Info, level)
                : FollowCost(c.Cards, grouped, c.Info, level);
            if (best == null || cost < bestCost)
            {
                best = c;
                bestCost = cost;
            }
        }
        return best;
    }

    // 次优管法：最便宜管法若拆成型组合，宁可主牌大一两档
    // 用整组/散牌管。有效代价 = FollowCost + 结构拆损/20
    // （FollowCost 已含拆损原值，再加一成：拆对子多抵约
    // 1.5 档主牌、拆三带二约 5 档，模拟校准，过重会交大牌
    // 失控制）；全是拆法时仍取拆损最小者。守卫（拆损≥4000
    // 忍住等）在调用方按选中者判定，不变。服务器同口径。
    private static Cand BestFollow(List<Cand> cands,
        GroupedTiers grouped, int level)
    {
        Cand best = null;
        int bestCost = 0;
        foreach (Cand c in cands)
        {
            int cost = FollowCost(c.Cards, grouped, c.Info, level)
                + StructuralBreakPenalty(c.Cards, grouped) / 20;
            if (best == null || cost < bestCost)
            {
                best = c;
                bestCost = cost;
            }
        }
        return best;
    }

    // 送队友单张选牌：队友要能管上走牌，点数最小优先，拆损
    // 只作同点数时的次序。旧口径按 FollowCost 选，拆对子的
    // 小单（3）罚分高于散牌大单（A/7），会送大单不送小单，
    // 队友剩 1 张时多半管不上、送单失效。
    private static Cand BestFeedSingle(List<Cand> singles,
        GroupedTiers grouped, int level)
    {
        Cand best = null;
        int bestCost = 0;
        foreach (Cand c in singles)
        {
            int cost = FollowCost(c.Cards, grouped, c.Info, level);
            if (best == null || c.Info.MainRank < best.Info.MainRank
                || (c.Info.MainRank == best.Info.MainRank
                    && cost < bestCost))
            {
                best = c;
                bestCost = cost;
            }
        }
        return best;
    }

    // 残局同型封堵威胁：下家剩余张数恰等于桌面张数时，下家
    // 可能同型一手走完（剩 1 单张/2 对子/3 三张/5 顺子或
    // 三带二/6 连对或钢板），必须封堵，队友正赢也不能让。
    // 桌面已是同型最大（大王单/对、三张或三带二到级牌、
    // 顺子类到顶）时下家同型管不住，不构成威胁照常。
    private static bool IsBlockThreat(ComboInfo last, int nextOpponent)
    {
        if (last == null || last.IsBomb) return false;
        if (nextOpponent != last.Count) return false;
        switch (last.Type)
        {
            case "single":
            case "pair":
                return last.MainRank < 100;
            case "trio":
            case "full":
                return last.MainRank < 90;
            case "straight":
            case "pairSeq":
            case "trioSeq":
                return last.MainRank < 14;
            default:
                return false;
        }
    }

    // 封堵候选是否已封死同型：级牌/王档（单/对/三/三带二
    // main≥90）、顺子类到顶（main=14），或记牌确认外面
    // 没有更大的单/对。封死就不用交炸弹。
    private static bool IsBossBlock(ComboInfo info, SeenInfo seen)
    {
        switch (info.Type)
        {
            case "single":
                return info.MainRank >= 90
                    || (seen != null && seen.Known
                        && info.MainRank >= seen.MaxUnseenSingle);
            case "pair":
                return info.MainRank >= 90
                    || (seen != null && seen.Known
                        && info.MainRank >= seen.MaxUnseenPair);
            case "trio":
            case "full":
                return info.MainRank >= 90;
            case "straight":
            case "pairSeq":
            case "trioSeq":
                return info.MainRank >= 14;
            default:
                return false;
        }
    }

    // 同型封堵选牌（AI 跟牌与提示共用）：不拆组的最大同型
    // 已封死用它；否则有炸弹用最小炸弹封死（候选看全部能
    // 管的牌，含拆组拼的炸弹，不受不拆组过滤限制，下家
    // 走完代价高于拆组）；无炸弹用全部候选里最大同型
    // （含拆组拼的大对/大三张），绝不用最小同型送走。
    private static Cand BlockCandidate(List<Cand> beatAll,
        List<Cand> intact, GroupedTiers grouped, int level,
        ComboInfo last, SeenInfo seen)
    {
        Cand biggestIntact = null;
        int biggestIntactCost = 0;
        foreach (Cand c in intact)
        {
            if (c.Info.IsBomb || c.Info.Type != last.Type) continue;
            int cost = FollowCost(c.Cards, grouped, c.Info, level);
            if (biggestIntact == null
                || c.Info.MainRank > biggestIntact.Info.MainRank
                || (c.Info.MainRank == biggestIntact.Info.MainRank
                    && cost < biggestIntactCost))
            {
                biggestIntact = c;
                biggestIntactCost = cost;
            }
        }
        if (biggestIntact != null
            && IsBossBlock(biggestIntact.Info, seen))
            return biggestIntact;
        List<Cand> bombs = beatAll.FindAll(c => c.Info.IsBomb);
        if (bombs.Count > 0)
            return BestByCost(bombs, grouped, level, false);
        Cand biggestAll = null;
        int biggestAllCost = 0;
        foreach (Cand c in beatAll)
        {
            if (c.Info.IsBomb || c.Info.Type != last.Type) continue;
            int cost = FollowCost(c.Cards, grouped, c.Info, level);
            if (biggestAll == null
                || c.Info.MainRank > biggestAll.Info.MainRank
                || (c.Info.MainRank == biggestAll.Info.MainRank
                    && cost < biggestAllCost))
            {
                biggestAll = c;
                biggestAllCost = cost;
            }
        }
        return biggestAll;
    }

    /// <summary>提示候选补齐理牌的整列组合：GenCombos 按散牌优先取牌，
    /// 同点数有散牌时顺子/连对等候选会拿散牌拼、只动成型列的一部分，
    /// 反被计拆损，整列原样出的候选反而不存在。把每列（2 张以上）
    /// 原样加入候选，提示才能优先整组出。</summary>
    private static List<Cand> WithGroupedCandidates(List<Cand> cands,
        List<ICard> hand, GroupedTiers grouped, int level)
    {
        List<Cand> outList = new List<Cand>(cands);
        HashSet<string> seen = new HashSet<string>();
        foreach (Cand c in cands) seen.Add(CandKey(c.Cards, c.Info.Type));
        Dictionary<int, ICard> byId = new Dictionary<int, ICard>();
        foreach (ICard c in hand) byId[c.Id] = c;
        foreach (GroupTier g in grouped.Groups)
        {
            if (g.Count <= 1) continue;
            List<ICard> cards = new List<ICard>(g.Count);
            foreach (int id in g.OrderedIds)
            {
                ICard c;
                if (byId.TryGetValue(id, out c)) cards.Add(c);
            }
            if (cards.Count != g.Count || g.Type.Length == 0)
                continue;
            // g.Type/MainRank/Power 即该组 Classify 结果，
            // 直构 Info 免逐组重判（字段与 ClassifyI 一致）
            ComboInfo info = Info(g.Type, g.MainRank, g.Count,
                g.Power);
            string key = CandKey(cards, info.Type);
            if (!seen.Add(key)) continue;
            outList.Add(new Cand { Cards = cards, Info = info });
        }
        return outList;
    }

    private static List<List<ICard>> DedupSorted(List<Cand> cands, GroupedTiers grouped,
        int level, bool lead, Func<Cand, int> extra = null)
    {
        List<KeyValuePair<Cand, int>> scored = new List<KeyValuePair<Cand, int>>();
        foreach (Cand c in cands)
        {
            int score = lead
                ? LeadScore(c.Cards, grouped, c.Info, level)
                : FollowCost(c.Cards, grouped, c.Info, level);
            // 提示领出不主动拆组合：LeadScore 的牌型偏好差最大约 40000
            // （三带二 pref0 vs 单张 pref4），拆一列顺子只罚 2500*3，
            // 三带二拆两列顺子仍排在散牌/整组前面。提示排序再按结构
            // 拆损重罚（拆顺子 +40000、拆对子 +9600），使任何拆组合
            // 的候选都排在散牌与整组之后；连点轮换仍可翻到它。
            // 只影响提示列表顺序，不改 AI 的 LeadScore 决策。
            // 跟牌同理：FollowCost 只计拆损原值（拆两列三带二
            // 4000），仍排在整组炸弹（100000）前被首选；提示排序
            // 重罚拆损，整组/散牌管法先行（2026-12-27 实机：
            // 跟顺子拆三列三带二拼顺子被首选）。
            score += StructuralBreakPenalty(c.Cards, grouped)
                * (lead ? 16 : 15);
            if (extra != null) score += extra(c);
            scored.Add(new KeyValuePair<Cand, int>(c, score));
        }
        scored = StableSorted(scored, (a, b) => a.Value < b.Value);
        List<List<ICard>> outList = new List<List<ICard>>();
        HashSet<string> seen = new HashSet<string>();
        foreach (KeyValuePair<Cand, int> s in scored)
        {
            ComboInfo info = s.Key.Info;
            string sig = CandSig(info);
            if (seen.Contains(sig)) continue;
            seen.Add(sig);
            outList.Add(s.Key.Cards);
            if (outList.Count >= 40) break;
        }
        return outList;
    }

    // ---------------------------------------------------------------- 局势上下文

    // context 归一化。支持 Seat/LastSeat/RemainingCounts/Finished 推导。
    private static Ctx ParseContext(AiContext context)
    {
        if (context == null) context = new AiContext();
        bool partnerWinning = context.PartnerWinning;
        int partnerRemaining = context.PartnerRemaining;
        int opponentMin = context.OpponentMinRemaining;
        // 下家剩余：显式给的优先，未知（0）退回对手最少张数
        // 保守判定（与旧提示口径一致，不会误送单张）
        int nextOpponent = context.NextOpponentRemaining > 0
            ? context.NextOpponentRemaining : opponentMin;
        if (context.Seat.HasValue && context.RemainingCounts != null)
        {
            int seat = context.Seat.Value;
            List<int> counts = context.RemainingCounts;
            List<int> finished = context.Finished ?? new List<int>();
            if (counts.Count == 4)
            {
                int partner = (seat + 2) % 4;
                partnerRemaining = finished.Contains(partner) ? 0 : counts[partner];
                List<int> opp = new List<int>();
                foreach (int s in new[] { (seat + 1) % 4, (seat + 3) % 4 })
                    if (!finished.Contains(s)) opp.Add(counts[s]);
                opponentMin = opp.Count > 0 ? MinOf(opp) : 27;
                // 出牌顺序逆时针：下家 = seat+3（NextSeat），
                // 旧代码误取 seat+1（上家），送队友守卫看错人，
                // V1.8 更正。下家已出完则轮次跳过他、直达队友，
                // 不构成截胡。
                int next = (seat + 3) % 4;
                nextOpponent = finished.Contains(next) ? 27 : counts[next];
            }
            if (context.LastSeat.HasValue)
                partnerWinning = context.LastSeat.Value == (seat + 2) % 4;
        }
        int seatOut = context.Seat.HasValue ? context.Seat.Value : -1;
        List<int> finishedOut = context.Finished ?? new List<int>();
        bool partnerFinished = partnerRemaining == 0
            || (seatOut >= 0 && finishedOut.Contains((seatOut + 2) % 4));
        return new Ctx
        {
            PartnerWinning = partnerWinning,
            PartnerRemaining = partnerRemaining,
            OpponentMin = opponentMin,
            NextOpponent = nextOpponent,
            ThinkMs = context.ThinkMs,
            Strong = context.Strong,
            Seat = seatOut,
            LastSeat = context.LastSeat.HasValue
                ? context.LastSeat.Value : -1,
            PartnerFinished = partnerFinished,
            FinishedCount = finishedOut.Count,
            SeenCards = context.SeenCards,
        };
    }

    // 记牌推断：未见 = 总量 - 已出 - 自己手牌。
    // 每点数共 8 张（两副×四花色），大小王各 2 张，
    // 逢人配（红桃级牌）共 2 张。
    private static SeenInfo AnalyzeSeen(List<ICard> hand, int level,
        List<Card> seenCards)
    {
        SeenInfo info = new SeenInfo
        {
            Known = seenCards != null,
            MaxUnseenSingle = 100,
            MaxUnseenPair = 100,
            BiggestBomb = 100.0,
            UnseenWild = 2,
            UnseenJokers = 4,
        };
        if (seenCards == null) return info;
        int[] unseen = new int[15]; // 下标=点数 2..14
        for (int r = 2; r < 15; r++) unseen[r] = 8;
        int unseenSmall = 2, unseenBig = 2, unseenWild = 2;
        // 已出牌可达近百张，直解析 Card 计数，不走 ToInternal
        // 分配整串 ICard+HashSet（与 ToInternal 的点数/花色/
        // 王/逢人配判定逐项一致）
        foreach (Card card in seenCards)
        {
            string r = card == null || card.Rank == null
                ? "" : card.Rank;
            if (r == "小王") unseenSmall--;
            else if (r == "大王") unseenBig--;
            else
            {
                int rank = LevelToInt(r);
                if (rank >= 2 && rank < 15) unseen[rank]--;
                if (rank == level && CardSuitInt(card) == 1)
                    unseenWild--;
            }
        }
        foreach (ICard c in hand)
        {
            if (c.Joker == 1) unseenSmall--;
            else if (c.Joker == 2) unseenBig--;
            else
            {
                if (c.Rank >= 2 && c.Rank < 15) unseen[c.Rank]--;
                if (IsWildI(c, level)) unseenWild--;
            }
        }
        if (unseenSmall < 0) unseenSmall = 0;
        if (unseenBig < 0) unseenBig = 0;
        if (unseenWild < 0) unseenWild = 0;
        info.UnseenWild = unseenWild;
        info.UnseenJokers = unseenSmall + unseenBig;
        int maxSingle = 0, maxPair = 0;
        for (int r = 2; r < 15; r++)
        {
            if (unseen[r] <= 0) continue;
            int s = RankStrengthI(r, level);
            if (s > maxSingle) maxSingle = s;
            // 对子：同点两张，或一张+逢人配（逢人配本身是级牌，
            // 与级牌成对强度 90 已被同点两张覆盖口径内）
            // 逢人配本身是级牌、已计在 unseen[level] 里：
            // 级牌成对只看 unseen[level]>=2，非级牌才可
            // 一张+逢人配（原写法级牌只剩一张逢人配也
            // 误报有对）
            if ((unseen[r] >= 2
                    || (r != level && unseenWild > 0))
                && s > maxPair)
                maxPair = s;
        }
        if (unseenSmall > 0) maxSingle = Math.Max(maxSingle, 99);
        if (unseenBig > 0) maxSingle = 100;
        if (unseenSmall >= 2) maxPair = Math.Max(maxPair, 99);
        if (unseenBig >= 2) maxPair = 100;
        info.MaxUnseenSingle = maxSingle;
        info.MaxUnseenPair = maxPair;
        // 外面可能的最大炸弹：某点未见张数+未见逢人配（逢人配
        // 可补炸弹；但逢人配是级牌、已计在 unseen[level]，
        // 级牌炸不再加 unseenWild，防重复计数高估外面炸弹），
        // 同花顺威力 5.5 只要外面还有成顺可能就
        // 保守计入（未见牌 ≥5 张且逢人配/同花未绝），天王炸
        // 需四张王全在外面才可能。
        double biggest = 0.0;
        for (int r = 2; r < 15; r++)
        {
            int n = Math.Max(0, unseen[r])
                + (r == level ? 0 : unseenWild);
            if (n >= 4 && n > biggest) biggest = n;
        }
        int unseenTotal = unseenSmall + unseenBig;
        for (int r = 2; r < 15; r++) unseenTotal += Math.Max(0, unseen[r]);
        if (unseenTotal >= 5 && biggest < 5.5) biggest = 5.5;
        if (unseenSmall + unseenBig >= 4) biggest = 100.0;
        info.BiggestBomb = biggest;
        return info;
    }

    private static int MinOf(List<int> xs)
    {
        int m = xs[0];
        foreach (int x in xs) if (x < m) m = x;
        return m;
    }

    // ---------------------------------------------------------------- 领出/跟牌

    private static List<ICard> FindLeadI(List<ICard> hand, int level,
        int partnerRemaining, int nextOpponentRemaining = 27)
    {
        Candidates res = CandidatesOf(hand, level);
        if (res.Cands.Count == 0)
            return hand.Count > 0
                ? new List<ICard> { hand[0] }
                : new List<ICard>();
        Ctx ctx = new Ctx
        {
            PartnerRemaining = partnerRemaining,
            NextOpponent = nextOpponentRemaining,
            // OpponentMin 至少取下家张数：下家剩 1 时领出不送
            // 单张守卫（LeadFrom 看 OpponentMin）才生效，
            // 旧写死 27 绕过守卫
            OpponentMin = nextOpponentRemaining,
            Seat = -1,
            LastSeat = -1,
            PartnerFinished = partnerRemaining == 0,
        };
        return LeadFrom(res.Cands, res.Grouped, hand.Count, level,
            ctx, AnalyzeSeen(hand, level, null), hand);
    }

    // 炸弹是否值得出（V1.8 记牌/残局/接风口径，旧门槛保留）：
    // 对手 ≤2、自己 ≤6、桌面炸弹且对手 ≤4 照旧；新增对手剩 3
    // 且刚出多张（再领一手可能走完）、队友已走完抢先手冲刺、
    // 记牌确认外面没有更大的炸弹且残局时用炸弹锁局。
    private static bool BombWorth(int handSize, ComboInfo last, Ctx ctx,
        SeenInfo seen, double myBombPower)
    {
        if (ctx.OpponentMin <= 2 || handSize <= 6) return true;
        if (last != null && last.IsBomb && ctx.OpponentMin <= 4)
            return true;
        if (ctx.OpponentMin <= 3 && last != null && last.Count >= 2
            && handSize <= 14) return true;
        if (ctx.PartnerFinished && handSize <= 10
            && ctx.OpponentMin <= 8) return true;
        if (seen != null && seen.Known && myBombPower > seen.BiggestBomb
            && handSize <= 8 && ctx.OpponentMin <= 6) return true;
        // 中盘炸弹拦截：对手剩 ≤6 且刚甩大组合（多张、主牌≥Q）
        // 逼近走完，自己还有 ≥9 张中盘，用小炸弹（≤5 炸/同花顺）
        // 截断其节奏抢回领出；大炸弹留残局，不在此浪费。
        if (last != null && !last.IsBomb && ctx.OpponentMin <= 6
            && handSize >= 9 && last.Count >= 2 && last.MainRank >= 12
            && myBombPower > 0 && myBombPower <= 5.5) return true;
        return false;
    }

    private static List<ICard> LeadFrom(List<Cand> allCands, GroupedTiers grouped,
        int handSize, int level, Ctx ctx, SeenInfo seen,
        List<ICard> hand)
    {
        // 领出默认连对：歧义牌钢板解释不进领出池
        List<Cand> cands = FilterLeadCandidates(allCands, level);
        List<Cand> finishing = cands.FindAll(c => c.Cards.Count == handSize);
        if (finishing.Count > 0)
            return BestByCost(finishing, grouped, level, false).Cards;
        // 送队友小单张守卫：队友剩 ≤2 且下家剩 1 时不领小单
        // （下家紧跟出手，会先走完或截胡；队友剩 2 下家剩 1
        // 正是此情形）。送单也不拆炸弹，与提示同口径；无不
        // 拆炸弹单张时落到普通领出。选牌点数最小优先（拆损
        // 只作同点次序），不按拆损选散牌大单。
        if (ctx.PartnerRemaining > 0 && ctx.PartnerRemaining <= 2
            && ctx.NextOpponent != 1
            && (ctx.PartnerRemaining == 1
                || ctx.OpponentMin != 1))
        {
            List<Cand> singles = IntactCandidates(
                cands.FindAll(c => c.Info.Type == "single"),
                grouped, handSize);
            if (singles.Count > 0)
                return BestFeedSingle(singles, grouped, level).Cards;
        }
        // 送队友抢先手（V1.8）：队友剩 3~4 张、自己还留有控制
        // （炸弹组或记牌确认的大单）且对手不告急时，领小单让
        // 队友上大单抢先手再出完剩余组合；无控制时照常结构领出。
        if (ctx.PartnerRemaining >= 3 && ctx.PartnerRemaining <= 4
            && handSize >= 7 && ctx.NextOpponent > 2
            && ctx.OpponentMin > 2)
        {
            bool control = false;
            foreach (GroupTier g in grouped.Groups)
                if (g.Type == "bomb" || g.Type == "sflush"
                    || g.Type == "jokerBomb") control = true;
            if (!control && seen != null && seen.Known)
                foreach (ICard c in hand)
                    if (StrengthI(c, level) >= seen.MaxUnseenSingle)
                        control = true;
            if (control)
            {
                List<Cand> smallSingles = IntactCandidates(
                    cands.FindAll(c => c.Info.Type == "single"
                        && c.Info.MainRank <= 10),
                    grouped, handSize);
                if (smallSingles.Count > 0)
                    return BestFeedSingle(smallSingles, grouped,
                        level).Cards;
            }
        }
        // 分级让牌（领出）：队友剩 5~6 张、自己牌多且有控制、
        // 对手不告急时领小单让队友抢先手出大组合（比 3~4 张
        // 档更严：自己 ≥12 张、对手 >4、下家 >2、小单 ≤9）。
        if (ctx.PartnerRemaining >= 5 && ctx.PartnerRemaining <= 6
            && handSize >= 12 && ctx.NextOpponent > 2
            && ctx.OpponentMin > 4)
        {
            bool control5 = false;
            foreach (GroupTier g in grouped.Groups)
                if (g.Type == "bomb" || g.Type == "sflush"
                    || g.Type == "jokerBomb") control5 = true;
            if (control5)
            {
                List<Cand> smallSingles5 = IntactCandidates(
                    cands.FindAll(c => c.Info.Type == "single"
                        && c.Info.MainRank <= 9),
                    grouped, handSize);
                if (smallSingles5.Count > 0)
                    return BestFeedSingle(smallSingles5, grouped,
                        level).Cards;
            }
        }
        // 不拆炸弹，与提示领出同口径：非炸弹不拆组优先，其次
        // 整组炸弹，实在无候选（手牌全在炸弹类列里）才放行原池，
        // 领出不能不出牌。
        List<Cand> intact = IntactCandidates(cands, grouped, handSize);
        List<Cand> nonBomb = intact.FindAll(c => !c.Info.IsBomb);
        List<Cand> wholeBombs = intact.FindAll(c => c.Info.IsBomb);
        // 残局先炸后小（V1.8）：只剩炸弹+1~2 张小牌时先领炸弹
        // 抢下这一轮，再出小牌走完；小牌若是级牌/王则先出小牌
        // 留炸弹兜底（落到普通领出）。
        if (wholeBombs.Count > 0 && nonBomb.Count > 0
            && grouped.Groups.Count == 2)
        {
            Cand bomb = BestByCost(wholeBombs, grouped, level, false);
            int restCount = handSize - bomb.Cards.Count;
            if (restCount >= 1 && restCount <= 2)
            {
                HashSet<int> bombIds = new HashSet<int>();
                foreach (ICard c in bomb.Cards) bombIds.Add(c.Id);
                int restMax = 0;
                foreach (ICard c in hand)
                    if (!bombIds.Contains(c.Id))
                        restMax = Math.Max(restMax, StrengthI(c, level));
                if (restMax <= 14) return bomb.Cards;
            }
        }
        List<Cand> pool = nonBomb.Count > 0 ? nonBomb
            : (wholeBombs.Count > 0 ? wholeBombs : cands);
        // 不送对手走（V1.8）：对手剩 1 张不领单张、剩 2 张不领
        // 小对子、剩 3 张不领小三张、剩 5 张不领小三带二/小
        // 顺子、剩 6 张不领小连对/小钢板（有其他可选时）；
        // 级牌/王对子、大组合对手管不住可领。只剩危险牌型
        // 时整组炸弹封堵。
        if (ctx.OpponentMin == 1)
        {
            List<Cand> noSingle = pool.FindAll(
                c => c.Info.Type != "single");
            if (noSingle.Count > 0) pool = noSingle;
            else
            {
                // 不拆组池只剩单张（如散单+炸弹）：扩到全部
                // 非单张候选（整组炸弹/拆组对子等），宁可拆
                // 组/炸也不领小单把剩 1 张的对手送走；拆组
                // 取张数最少的非炸弹组合（拆炸弹组出对子留
                // 一对，好过拆三张只剩单张）；实在只有单张
                // 可选时领最大单张封堵，不领小单
                List<Cand> expanded = cands.FindAll(
                    c => c.Info.Type != "single");
                if (expanded.Count > 0)
                {
                    List<Cand> nonBombExp = expanded.FindAll(
                        c => !c.Info.IsBomb);
                    if (nonBombExp.Count > 0)
                    {
                        int fewest = int.MaxValue;
                        foreach (Cand c in nonBombExp)
                            fewest = Math.Min(fewest,
                                c.Cards.Count);
                        expanded = nonBombExp.FindAll(
                            c => c.Cards.Count == fewest);
                    }
                    return BestByCost(expanded, grouped, level,
                        true).Cards;
                }
                Cand biggestSingle = pool[0];
                foreach (Cand c in pool)
                    if (c.Info.MainRank
                        > biggestSingle.Info.MainRank)
                        biggestSingle = c;
                return biggestSingle.Cards;
            }
        }
        else if (ctx.OpponentMin == 2)
        {
            List<Cand> noSmallPair = pool.FindAll(c =>
                !(c.Info.Type == "pair" && c.Info.MainRank < 90));
            if (noSmallPair.Count > 0) pool = noSmallPair;
            else if (wholeBombs.Count > 0) pool = wholeBombs;
        }
        else if (ctx.OpponentMin == 3)
        {
            // 对手剩 3 张不领小三张（同型一手走完），有其他
            // 可选时避开；只剩小三张时整组炸弹封堵优先。
            List<Cand> noSmallTrio = pool.FindAll(c =>
                !(c.Info.Type == "trio" && c.Info.MainRank < 90));
            if (noSmallTrio.Count > 0) pool = noSmallTrio;
            else if (wholeBombs.Count > 0) pool = wholeBombs;
        }
        else if (ctx.OpponentMin == 5)
        {
            // 对手剩 5 张不领小三带二/小顺子（同型一手走完，
            // 与剩 1/2/3 同口径补齐；旧版只有局势罚分 1800，
            // 抵不过 LeadScore 牌型偏好差约 40000，照样首领
            // 小三带二把对手送走）。main≥12 的大组合对手同型
            // 多半管不住，照常领；只剩小同型时整组炸弹封堵。
            List<Cand> noSmallFive = pool.FindAll(c =>
                !((c.Info.Type == "full"
                        || c.Info.Type == "straight")
                    && c.Info.MainRank <= 11));
            if (noSmallFive.Count > 0) pool = noSmallFive;
            else if (wholeBombs.Count > 0) pool = wholeBombs;
        }
        else if (ctx.OpponentMin == 6)
        {
            // 对手剩 6 张不领小连对/小钢板（同型一手走完）。
            List<Cand> noSmallSix = pool.FindAll(c =>
                !((c.Info.Type == "pairSeq"
                        || c.Info.Type == "trioSeq")
                    && c.Info.MainRank <= 11));
            if (noSmallSix.Count > 0) pool = noSmallSix;
            else if (wholeBombs.Count > 0) pool = wholeBombs;
        }
        return BestByCost(pool, grouped, level, true).Cards;
    }

    /// <summary>AI 领出（Swift AI.findLead）：一手走完优先；队友剩 ≤2 张且
    /// 下家不剩 1 张时出最小单张送队友；否则成型组合优先、不拆
    /// 炸弹（与提示同口径），不轻易领炸弹。歧义牌领出默认连对。</summary>
    public static List<Card> FindLead(IList<Card> hand, object levelRank,
        int partnerRemaining = 27, int nextOpponentRemaining = 27)
    {
        int level = LevelToInt(levelRank);
        return Origs(OrderedI(FindLeadI(ToInternal(hand), level,
            partnerRemaining, nextOpponentRemaining), level));
    }

    private static List<ICard> FindFollowI(List<ICard> hand, ComboInfo last,
        int level, Ctx ctx)
    {
        Candidates res = CandidatesOf(hand, level);
        return FollowFrom(res.Cands, res.Grouped, hand.Count, last, level,
            ctx, AnalyzeSeen(hand, level, ctx.SeenCards));
    }

    // 队友在本轮是否还没轮到（在我之后出手）：出牌顺序
    // lastSeat -> +3 -> +2 -> +1，位置 = (lastSeat-seat) mod 4。
    private static bool PartnerActsAfterMe(Ctx ctx)
    {
        if (ctx.Seat < 0 || ctx.LastSeat < 0) return false;
        int partner = (ctx.Seat + 2) % 4;
        int myPos = ((ctx.LastSeat - ctx.Seat) % 4 + 4) % 4;
        int partnerPos = ((ctx.LastSeat - partner) % 4 + 4) % 4;
        return partnerPos > myPos;
    }

    private static List<ICard> FollowFrom(List<Cand> allCands, GroupedTiers grouped,
        int handSize, ComboInfo last, int level, Ctx ctx, SeenInfo seen)
    {
        List<Cand> cands = allCands.FindAll(c => CanBeatI(c.Info, last));
        if (cands.Count == 0) return new List<ICard>();
        List<Cand> finishing = cands.FindAll(c => c.Cards.Count == handSize);
        if (finishing.Count > 0)
            return BestByCost(finishing, grouped, level, false).Cards;
        // 不拆炸弹，与提示跟牌同口径：拆炸弹拼的管法不进候选；
        // 只有拆炸弹能管时，残局封堵才放行，否则宁可不出、
        // 保留炸弹整组（BombWorth 含 V1.8 记牌/接风口径）。
        List<Cand> intact = IntactCandidates(cands, grouped, handSize);
        // 同型封堵威胁（下家张数=桌面张数）：只有拆炸弹能管
        // 也放行封堵，不受 BombWorth 门槛限制。
        bool blockThreat = IsBlockThreat(last, ctx.NextOpponent);
        if (intact.Count == 0)
        {
            if (!blockThreat
                && !BombWorth(handSize, last, ctx, seen, 0.0))
                return new List<ICard>();
        }
        else cands = intact;
        // 残局同型封堵：下家剩余张数恰等于桌面张数时（剩 1
        // 单张/2 对子/3 三张/5 顺子或三带二/6 连对或钢板），
        // 绝不用最小同型跟、也不能过牌（下家同型打掉就一手
        // 走完）。封堵口径见 BlockCandidate：最大同型已封死
        // 用它，否则最小炸弹封死，无炸弹用最大同型。队友
        // 正赢也一样封堵，不让下家打掉队友的小牌走完；桌面
        // 已是同型最大时下家管不住，不进此分支照常。
        if (blockThreat)
        {
            Cand block = BlockCandidate(
                allCands.FindAll(c => CanBeatI(c.Info, last)),
                intact, grouped, level, last, seen);
            if (block != null) return block.Cards;
            return new List<ICard>();
        }
        if (ctx.PartnerWinning)
        {
            // 队友已走完且其最后一手不大：便宜管上抢先手接风，
            // 不让后面对手管掉队友的牌夺走领出权。
            if (ctx.PartnerFinished && !last.IsBomb
                && last.MainRank <= 11)
            {
                List<Cand> cheap0 = cands.FindAll(c => !c.Info.IsBomb
                    && c.Info.MainRank <= 14);
                if (cheap0.Count > 0)
                    return BestByCost(cheap0, grouped, level, false).Cards;
                return new List<ICard>();
            }
            // 队友大牌/炸弹/剩牌不多绝不压（V1.8 收紧：旧口径
            // 队友剩 >10 且自己 ≤6 就压，经常压掉队友的先手）；
            // 只有自己快走完、队友牌还很多、能用小牌便宜接管
            // 时才压。
            if (last.IsBomb || last.MainRank >= 13)
                return new List<ICard>();
            if (ctx.PartnerRemaining <= 12) return new List<ICard>();
            // 分级：队友剩 13~14 自己 ≤5 才接管；队友 ≥15 且
            // 桌面小（≤9）自己 ≤8 可便宜接管抢节奏。
            if (handSize > 5 && !(ctx.PartnerRemaining >= 15
                && handSize <= 8 && last.MainRank <= 9))
                return new List<ICard>();
            List<Cand> cheap = cands.FindAll(c => !c.Info.IsBomb
                && c.Info.MainRank <= 11);
            if (cheap.Count == 0) return new List<ICard>();
            return BestByCost(cheap, grouped, level, false).Cards;
        }
        // 对手正赢、队友还没轮到且队友剩牌少：不抬高门槛挡
        // 队友走牌，让队友自己管（对手告急 ≤2 时照常封堵）。
        if (ctx.PartnerRemaining > 0 && ctx.PartnerRemaining <= 4
            && ctx.OpponentMin > 2 && last.MainRank <= 12
            && PartnerActsAfterMe(ctx))
            return new List<ICard>();
        // 分级让牌：队友剩 5~6 还没轮到、桌面小，自己最便宜
        // 管法也要交 Q 以上大牌时让队友自己管，不抬门槛。
        if (ctx.PartnerRemaining >= 5 && ctx.PartnerRemaining <= 6
            && ctx.OpponentMin > 2 && last.MainRank <= 9
            && PartnerActsAfterMe(ctx))
        {
            List<Cand> nb = cands.FindAll(c => !c.Info.IsBomb);
            if (nb.Count > 0
                && BestFollow(nb, grouped, level).Info.MainRank >= 12)
                return new List<ICard>();
        }
        List<Cand> nonBomb = cands.FindAll(c => !c.Info.IsBomb);
        if (nonBomb.Count > 0)
        {
            Cand best = BestFollow(nonBomb, grouped, level);
            // 管牌需拆两列以上成型组合（拆损 ≥4000，如拆三列
            // 三带二拼顺子）且不告急：宁可不出保结构，与提示
            // 同口径（2026-12-27 实机）。
            if (StructuralBreakPenalty(best.Cards, grouped) >= 4000
                && handSize > 10 && ctx.OpponentMin > 2
                && !ctx.PartnerFinished)
                return new List<ICard>();
            // 大牌忍住收紧：只能甩级牌/王、桌面不大、对手不告急
            // 就忍（旧口径自己 >10/对手 >5，收紧为 >8/>3）；
            // 队友已走完冲刺时不忍，抢先手优先。
            if (best.Info.MainRank >= 90 && last.MainRank < 60
                && handSize > 8 && ctx.OpponentMin > 3
                && !ctx.PartnerFinished)
                return new List<ICard>();
            // A 级控制牌忍住：最便宜管法就是 A 单/A 对、桌面 ≤8、
            // 自己 >12 张对手不告急，留 A 当控制不为小牌交出去。
            if ((best.Info.Type == "single" || best.Info.Type == "pair")
                && best.Info.MainRank >= 14 && best.Info.MainRank < 90
                && last.MainRank <= 8 && handSize > 12
                && ctx.OpponentMin > 5 && !ctx.PartnerFinished)
                return new List<ICard>();
            // 记牌忍住（V1.8）：最便宜的管法就是外面管不住的
            // 大单/大对（王/级牌已出完时 A 也是），桌面又小，
            // 留着当控制牌，不为小牌交出去。
            if (seen != null && seen.Known && !ctx.PartnerFinished
                && handSize > 10 && ctx.OpponentMin > 5
                && last.MainRank <= 10
                && ((best.Info.Type == "single"
                        && best.Info.MainRank >= seen.MaxUnseenSingle)
                    || (best.Info.Type == "pair"
                        && best.Info.MainRank >= seen.MaxUnseenPair)))
                return new List<ICard>();
            return best.Cards;
        }
        // 只有炸弹能压：值得才炸（最小的炸弹先用）
        Cand bestBomb = BestByCost(cands, grouped, level, false);
        if (!BombWorth(handSize, last, ctx, seen, bestBomb.Info.Power))
            return new List<ICard>();
        return bestBomb.Cards;
    }

    /// <summary>AI 跟牌（Swift AI.findFollow）：空数组 = 不出。队友正赢且牌不多
    /// 不压队友；有非炸弹用最小的压；只有炸弹能压时残局/手牌少才炸。</summary>
    public static List<Card> FindFollow(IList<Card> hand, object prev, object levelRank,
        AiContext context = null)
    {
        int level = LevelToInt(levelRank);
        ComboInfo last = PrevInfo(prev, level);
        Ctx ctx = ParseContext(context);
        if (last == null)
            return FindLead(hand, levelRank, ctx.PartnerRemaining,
                ctx.NextOpponent);
        List<ICard> picked = FindFollowI(ToInternal(hand), last, level, ctx);
        return picked.Count > 0
            ? Origs(OrderedI(picked, level, last.Type))
            : new List<Card>();
    }

    // ---------------------------------------------------------------- 提示

    private static List<List<ICard>> HintI(List<ICard> hand, ComboInfo last, int level)
    {
        Candidates res = CandidatesOf(hand, level);
        List<Cand> cands = WithGroupedCandidates(res.Cands, hand,
            res.Grouped, level);
        if (last != null)
            cands = cands.FindAll(c => CanBeatI(c.Info, last));
        else
            cands = FilterLeadCandidates(cands, level);
        if (cands.Count == 0) return new List<List<ICard>>();
        return DedupSorted(cands, res.Grouped, level, last == null);
    }

    /// <summary>可出组合列表由小到大（Swift AI.hint）：prev 空为领出建议，
    /// 否则只列能压过 prev 的（炸弹类垫底）。每组已排序。</summary>
    public static List<List<Card>> HintList(IList<Card> hand, object prev, object levelRank)
    {
        int level = LevelToInt(levelRank);
        List<List<Card>> outList = new List<List<Card>>();
        ComboInfo last = PrevInfo(prev, level);
        foreach (List<ICard> cs in HintI(ToInternal(hand), last, level))
            outList.Add(Origs(OrderedI(cs, level,
                last == null ? null : last.Type)));
        return outList;
    }

    /// <summary>手牌里是否存在能压过 prev 的组合（「要不起」
    /// 判定用）。第三批定向判定：按上家牌型只查同型候选的
    /// 存在性 + 炸弹类，找到即早退，不再全量 CandidatesOf
    /// 生成候选池、逐候选拼 IdKey（过牌帧计算尖峰）。
    /// 口径与旧全量判定一致：GenCombos 对每种牌型都是完备
    /// 生成（任一子集构成的牌型，池里必有同型同 main 同
    /// 张数/威力的代表），理牌整列候选同理；等价性已用
    /// 随机手牌对旧实现对照测试。逢人配只补缺口、不能与
    /// 王成对等规则与 Classify/GenCombos 逐项对齐。</summary>
    public static bool HasBeat(IList<Card> hand, object prev,
        object levelRank)
    {
        int level = LevelToInt(levelRank);
        ComboInfo last = PrevInfo(prev, level);
        if (hand == null || hand.Count == 0) return false;
        if (last == null) return true; // 领出：任一单张即合法候选

        // 计数：自然牌按点数/花色，逢人配与王单独计
        int[] nat = new int[15];
        int[,] natSuit = new int[15, 4];
        int wild = 0, smallJoker = 0, bigJoker = 0;
        foreach (ICard c in ToInternal(hand))
        {
            if (IsWildI(c, level)) wild++;
            else if (c.Joker == 1) smallJoker++;
            else if (c.Joker == 2) bigJoker++;
            else
            {
                nat[c.Rank]++;
                if (c.Suit >= 0 && c.Suit < 4) natSuit[c.Rank, c.Suit]++;
            }
        }

        // 炸弹类：压一切非炸弹；对炸弹比威力再比 main
        Func<double, int, bool> bombBeats = (power, main) =>
            !last.IsBomb || power > last.Power
            || (power == last.Power && main > last.MainRank);
        if (smallJoker + bigJoker >= 4 && bombBeats(100.0, 1000))
            return true;
        // 同花顺（威力 5.5）：逐窗口逐花色，缺口逢人配补
        for (int s = 1; s < 11; s++)
        {
            int main = s + 4;
            if (!bombBeats(5.5, main)) continue;
            for (int suit = 0; suit < 4; suit++)
            {
                int missing = 0;
                for (int i = 0; i < 5; i++)
                    if (natSuit[FaceOfVal(s + i), suit] == 0) missing++;
                if (missing <= wild) return true;
            }
        }
        // 同点炸弹：自然牌至少 1 张，逢人配补张数，威力=张数
        for (int r = 2; r < 15; r++)
        {
            if (nat[r] == 0) continue;
            for (int total = 4; total <= nat[r] + wild; total++)
                if (bombBeats(total, RankStrengthI(r, level)))
                    return true;
        }
        if (last.IsBomb) return false;

        // 非炸弹：须同型同张数、main 更大
        switch (last.Type)
        {
            case "single":
                if (bigJoker > 0 && 100 > last.MainRank) return true;
                if (smallJoker > 0 && 99 > last.MainRank) return true;
                if (wild > 0 && 90 > last.MainRank) return true;
                for (int r = 2; r < 15; r++)
                    if (nat[r] > 0
                        && RankStrengthI(r, level) > last.MainRank)
                        return true;
                return false;
            case "pair":
                if (bigJoker >= 2 && 100 > last.MainRank) return true;
                if (smallJoker >= 2 && 99 > last.MainRank) return true;
                if (wild >= 2 && 90 > last.MainRank) return true;
                for (int r = 2; r < 15; r++)
                    if ((nat[r] >= 2 || (nat[r] >= 1 && wild >= 1))
                        && RankStrengthI(r, level) > last.MainRank)
                        return true;
                return false;
            case "trio":
                for (int r = 2; r < 15; r++)
                    if (nat[r] >= 1 && nat[r] + wild >= 3
                        && RankStrengthI(r, level) > last.MainRank)
                        return true;
                return false;
            case "full":
                for (int a = 2; a < 15; a++)
                {
                    if (nat[a] == 0
                        || RankStrengthI(a, level) <= last.MainRank)
                        continue;
                    int needA = Math.Max(0, 3 - nat[a]);
                    if (needA > wild) continue;
                    // 对子组：王对 / 两张逢人配 / 自然对子（可逢人配补）
                    if (smallJoker >= 2 || bigJoker >= 2) return true;
                    if (needA + 2 <= wild) return true;
                    for (int b = 2; b < 15; b++)
                    {
                        if (b == a || nat[b] == 0) continue;
                        int needB = Math.Max(0, 2 - nat[b]);
                        if (needA + needB <= wild) return true;
                    }
                }
                return false;
            case "straight":
                for (int s = 1; s < 11; s++)
                {
                    if (s + 4 <= last.MainRank) continue;
                    int missing = 0;
                    for (int i = 0; i < 5; i++)
                        if (nat[FaceOfVal(s + i)] == 0) missing++;
                    if (missing <= wild) return true;
                }
                return false;
            case "pairSeq":
            case "trioSeq":
                int groups = last.Type == "pairSeq" ? 3 : 2;
                int each = last.Type == "pairSeq" ? 2 : 3;
                for (int s = 1; s <= 15 - groups; s++)
                {
                    int top = s + groups - 1;
                    int main = (s == 1 && top <= 5)
                        ? top : FaceOfVal(top);
                    if (main <= last.MainRank) continue;
                    int need = 0;
                    for (int i = 0; i < groups; i++)
                        need += Math.Max(0,
                            each - nat[FaceOfVal(s + i)]);
                    if (need <= wild) return true;
                }
                return false;
            default:
                return false;
        }
    }

    private static HintAdvice HintAdviceI(List<ICard> hand, ComboInfo last, int level,
        bool partnerWinning, int partnerRemaining, int opponentMin,
        int nextOpponent = 27, SeenInfo seen = null)
    {
        // Combos 先存内部牌，公开 HintAdvice 再换回原 Card（见下方包装）
        List<List<ICard>> combosI = new List<List<ICard>>();
        string passAdvice = "";
        string note = "";
        Candidates res = CandidatesOf(hand, level);
        GroupedTiers grouped = res.Grouped;
        List<Cand> allCands = WithGroupedCandidates(res.Cands, hand,
            grouped, level);
        if (allCands.Count == 0)
            return MakeAdvice(combosI, passAdvice, note, level,
                last == null ? null : last.Type);
        List<Cand> finishing = allCands.FindAll(c =>
            c.Cards.Count == hand.Count
            && (last == null || CanBeatI(c.Info, last)));

        if (last != null)
        {
            List<Cand> beatable = allCands.FindAll(c => CanBeatI(c.Info, last));
            if (beatable.Count == 0)
            {
                passAdvice = "没有能管住的牌，建议点「不出」";
                return MakeAdvice(combosI, passAdvice, note, level,
                last == null ? null : last.Type);
            }
            // 同型封堵威胁（下家张数=桌面张数）时队友正赢也
            // 不能建议不出：下家同型打掉队友的牌就一手走完，
            // 必须封堵（与 AI FollowFrom 同口径）。
            bool blockThreat = IsBlockThreat(last, nextOpponent);
            if (finishing.Count == 0 && partnerWinning && !blockThreat
                && partnerRemaining <= 10 && partnerRemaining > 0)
            {
                passAdvice = "队友正赢，建议点「不出」让队友走";
                return MakeAdvice(combosI, passAdvice, note, level,
                last == null ? null : last.Type);
            }
            // 提示不拆炸弹：拆炸弹/同花顺/天王炸整组拼出的普通牌型
            // （如 AAA44 拆两个四炸管 QQQKK）不进候选；一手走完除外。
            // 只有残局封堵（对手 ≤2 张/自己 ≤6 张/桌面炸弹且对手 ≤4 张）
            // 且别无不拆炸弹的管法时，拆炸弹才作最后手段放行。
            bool bombWorth = opponentMin <= 2 || hand.Count <= 6
                || blockThreat
                || (last.IsBomb && opponentMin <= 4);
            List<Cand> intact = beatable.FindAll(c =>
                c.Cards.Count == hand.Count
                || !BreaksBombGroup(c.Cards, grouped));
            bool breaksBombOnly = intact.Count == 0;
            if (breaksBombOnly && !bombWorth)
            {
                passAdvice = "管牌需拆炸弹，建议点「不出」";
                return MakeAdvice(combosI, passAdvice, note, level,
                last == null ? null : last.Type);
            }
            List<Cand> usable = breaksBombOnly ? beatable : intact;
            List<Cand> nonBomb = usable.FindAll(c => !c.Info.IsBomb);
            // 管牌需拆两列以上成型组合（如拆三列三带二拼顺子
            // 管顺子，拆损 ≥4000）且对手不告急：建议不出，
            // 整组炸弹作备选轮换，不拆组合硬管。
            if (!bombWorth && finishing.Count == 0
                && nonBomb.Count > 0
                && nonBomb.TrueForAll(c =>
                    StructuralBreakPenalty(c.Cards, grouped) >= 4000))
            {
                List<Cand> wholeBombs = usable.FindAll(c =>
                    c.Info.IsBomb
                    && !BreaksBombGroup(c.Cards, grouped));
                combosI = DedupSorted(wholeBombs, grouped, level, false);
                passAdvice = "管牌需拆组合，建议点「不出」"
                    + (combosI.Count > 0 ? "；整组炸弹备选" : "");
                return MakeAdvice(combosI, passAdvice, note, level,
                    last.Type);
            }
            List<Cand> pool = nonBomb.Count == 0 || bombWorth
                ? usable : nonBomb;
            if (blockThreat)
            {
                // 封堵首选置顶（最大同型封死/最小炸弹/最大
                // 同型，见 BlockCandidate），其余候选（含整组
                // 炸弹备选）随后轮换；绝不首选最小同型送走。
                Cand block = BlockCandidate(beatable, intact,
                    grouped, level, last, seen);
                List<Cand> blockPool = new List<Cand>(pool);
                if (block != null && !blockPool.Contains(block))
                    blockPool.Add(block);
                combosI = DedupSorted(blockPool, grouped, level,
                    false);
                if (block != null)
                {
                    combosI = combosI.FindAll(cs =>
                    {
                        ComboInfo ci = block.Info.IsBomb
                            ? ClassifyI(cs, level)
                            : ClassifyAsI(cs, level, last.Type);
                        return ci == null
                            || ci.Type != block.Info.Type
                            || ci.MainRank != block.Info.MainRank
                            || ci.Count != block.Info.Count
                            || ci.Power != block.Info.Power;
                    });
                    combosI.Insert(0, block.Cards);
                }
            }
            else
                combosI = DedupSorted(pool, grouped, level, false);
            if (nonBomb.Count == 0 && !bombWorth && finishing.Count == 0
                && combosI.Count > 0)
                // 只剩整组炸弹能管（或本要拆炸弹才拼得出普通牌型）：
                // 先建议不出，整组炸弹作备选轮换，不拆炸弹。
                note = intact.Count < beatable.Count
                    ? "管牌需拆炸弹，建议点「不出」；整组炸弹备选"
                    : "只能整组炸弹管牌，建议点「不出」；整组炸弹备选";
            else if (blockThreat && combosI.Count > 0)
                note = "下家只剩 " + nextOpponent + " 张，封堵！";
            else if (opponentMin <= 2 && combosI.Count > 0)
                note = "对手只剩 " + opponentMin + " 张，封堵！";
        }
        else
        {
            // 领出默认连对：歧义牌钢板解释不进提示池
            allCands = FilterLeadCandidates(allCands, level);
            finishing = FilterLeadCandidates(finishing, level);
            if (finishing.Count > 0)
            {
                combosI = DedupSorted(finishing, grouped, level, false);
                note = "可以一手出完！";
                return MakeAdvice(combosI, passAdvice, note, level,
                last == null ? null : last.Type);
            }
            if (partnerRemaining > 0 && partnerRemaining <= 2
                && nextOpponent != 1)
            {
                // 送队友也不拆炸弹：单张/其余候选都先剔除拆炸弹组的
                List<Cand> singles = allCands.FindAll(c =>
                    c.Info.Type == "single"
                    && !BreaksBombGroup(c.Cards, grouped));
                if (singles.Count > 0)
                {
                    List<Cand> rest = allCands.FindAll(c =>
                        c.Info.Type != "single" && !c.Info.IsBomb
                        && !BreaksBombGroup(c.Cards, grouped));
                    // 送单点数最小优先（拆损只作同点次序），
                    // 不按拆损把散牌大单排到拆对小单前面
                    combosI = DedupSorted(singles, grouped, level,
                        false, (c) => c.Info.MainRank * 100000);
                    combosI.AddRange(DedupSorted(rest, grouped, level, true));
                    note = "队友只剩 " + partnerRemaining + " 张，出小牌送队友";
                    return MakeAdvice(combosI, passAdvice, note, level,
                last == null ? null : last.Type);
                }
                // 无不拆炸弹的单张可送：落到下面普通领出（整组优先）
            }
            // 领出提示同样不拆炸弹：非炸弹候选先剔除拆炸弹组的；
            // 剔完只剩整组炸弹就提示最小整组炸弹，实在无候选才放行原池
            List<Cand> nonBomb = allCands.FindAll(c => !c.Info.IsBomb
                && !BreaksBombGroup(c.Cards, grouped));
            List<Cand> wholeBombs = allCands.FindAll(c => c.Info.IsBomb
                && !BreaksBombGroup(c.Cards, grouped));
            // 对手残局领出不送同型：剩 1 不首选单张、剩 2 不
            // 首选小对子、剩 3 不首选小三张、剩 5 不首选小
            // 三带二/小顺子、剩 6 不首选小连对/小钢板（对手
            // 同型一手走完，与 AI LeadFrom 同口径）。安全候选
            // 在前、整组炸弹作备选居中、危险牌型垫底轮换；
            // 旧口径只给小对子加 3000 罚分抵不过牌型偏好差、
            // 且炸弹根本不进备选池，小对子照样首选把对手
            // 送走。各层截断保炸弹备选不被 40 组上限挤掉。
            Func<Cand, bool> dangerous = (c) =>
                (opponentMin == 1 && c.Info.Type == "single"
                    && c.Info.MainRank < 100)
                || (opponentMin == 2 && c.Info.Type == "pair"
                    && c.Info.MainRank < 90)
                || (opponentMin == 3 && c.Info.Type == "trio"
                    && c.Info.MainRank < 90)
                || (opponentMin == 5
                    && (c.Info.Type == "full"
                        || c.Info.Type == "straight")
                    && c.Info.MainRank <= 11)
                || (opponentMin == 6
                    && (c.Info.Type == "pairSeq"
                        || c.Info.Type == "trioSeq")
                    && c.Info.MainRank <= 11);
            List<Cand> safe = nonBomb.FindAll(c => !dangerous(c));
            List<Cand> risky = nonBomb.FindAll(c => dangerous(c));
            if ((opponentMin == 1 || opponentMin == 2
                    || opponentMin == 3 || opponentMin == 5
                    || opponentMin == 6)
                && (risky.Count > 0 || wholeBombs.Count > 0))
            {
                List<List<ICard>> safeCombos = DedupSorted(safe,
                    grouped, level, true);
                combosI.AddRange(safeCombos.GetRange(0,
                    Math.Min(24, safeCombos.Count)));
                combosI.AddRange(DedupSorted(wholeBombs, grouped,
                    level, false));
                List<List<ICard>> riskyCombos = DedupSorted(risky,
                    grouped, level, true);
                combosI.AddRange(riskyCombos.GetRange(0,
                    Math.Min(8, riskyCombos.Count)));
                note = opponentMin == 1
                    ? "对手只剩 1 张，不出单张封堵他"
                    : opponentMin == 2
                        ? "对手只剩 2 张，不出小对子封堵他"
                        : opponentMin == 3
                            ? "对手只剩 3 张，不出小三张封堵他"
                            : opponentMin == 5
                                ? "对手只剩 5 张，不出小三带二/小顺子封堵他"
                                : "对手只剩 6 张，不出小连对/小钢板封堵他";
            }
            else
            {
                List<Cand> pool = nonBomb.Count > 0 ? nonBomb
                    : (wholeBombs.Count > 0 ? wholeBombs : allCands);
                combosI = DedupSorted(pool, grouped, level, true);
            }
        }
        // 一手走完插到最前（跟牌时）
        if (finishing.Count > 0)
        {
            Cand f = BestByCost(finishing, grouped, level, false);
            HashSet<int> fIds = new HashSet<int>();
            foreach (ICard c in f.Cards) fIds.Add(c.Id);
            List<List<ICard>> combos = combosI.FindAll(cs =>
            {
                if (cs.Count != fIds.Count) return true;
                foreach (ICard c in cs)
                    if (!fIds.Contains(c.Id)) return true;
                return false;
            });
            combos.Insert(0, f.Cards);
            combosI = combos;
            if (string.IsNullOrEmpty(note)) note = "可以一手出完！";
        }
        return MakeAdvice(combosI, passAdvice, note, level,
                last == null ? null : last.Type);
    }

    private static HintAdvice MakeAdvice(List<List<ICard>> combosI, string passAdvice,
        string note, int level, string intentType = null)
    {
        HintAdvice advice = new HintAdvice { PassAdvice = passAdvice, Note = note };
        foreach (List<ICard> cs in combosI)
            advice.Combos.Add(Origs(OrderedI(cs, level, intentType)));
        return advice;
    }

    /// <summary>
    /// 智能提示（Swift AI.hintAdvice）：Combos 由小到大、PassAdvice（无组合时
    /// 建议文案）、Note。跟牌最小管牌、连点轮换、领出不主动拆组合
    /// （散牌/整组先行，拆组合的候选排在后面轮换）、队友正赢建议不出、
    /// 对手残局封堵、队友剩少牌送小牌、一手走完优先。
    /// 提示不拆炸弹：拆炸弹/同花顺/天王炸整组拼的普通牌型不进候选，
    /// 只剩整组炸弹能管时先建议不出、整组炸弹备选；一手走完与残局
    /// 封堵别无管法时除外。
    /// </summary>
    public static HintAdvice HintAdvice(IList<Card> hand, object prev, object levelRank,
        AiContext context = null)
    {
        int level = LevelToInt(levelRank);
        Ctx ctx = ParseContext(context);
        List<ICard> handI = ToInternal(hand);
        return HintAdviceI(handI, PrevInfo(prev, level), level,
            ctx.PartnerWinning, ctx.PartnerRemaining, ctx.OpponentMin,
            ctx.NextOpponent, AnalyzeSeen(handI, level, ctx.SeenCards));
    }

    /// <summary>提示第 hintStep 组（连点轮换，超出取模）；无可提示返回空数组。</summary>
    public static List<Card> FindHint(IList<Card> hand, object prev, object levelRank,
        int hintStep = 0, AiContext context = null)
    {
        List<List<Card>> combos = HintAdvice(hand, prev, levelRank, context).Combos;
        if (combos.Count == 0) return new List<Card>();
        int idx = ((hintStep % combos.Count) + combos.Count) % combos.Count;
        return combos[idx];
    }

    // ---------------------------------------------------------------- AI 决策

    // 残局算牌（V1.8）：剩余 ≤10 张时递归估最少出完手数
    // （候选生成+记忆化，节点预算兜底防爆炸）。注意不是
    // 精确最少：候选走 IntactCandidates 不拆炸弹/同花顺/
    // 天王炸，拆炸能少一手的路线发现不了，结果是上界
    // （高估难度）；单张剪枝与每层试 24 个候选上限同样
    // 可能漏最优。截断过的节点不入记忆化（见 exact），
    // 防把上界当精确值缓存复用。理牌组数只是
    // 一种分法，此估算能发现理牌没分出的两手走完路线。
    // exact 全树共享：任一节点截断/剪枝置 false，整棵
    // 树都不入记忆化（子节点上界会污染父节点 best，
    // 只看本节点穷尽不够）
    private static int MinTurns(List<ICard> cards, int level,
        Dictionary<string, int> memo, ref int budget,
        ref bool exact)
    {
        if (cards.Count == 0) return 0;
        if (ClassifyI(cards, level) != null) return 1;
        string key = IdSetKey(cards);
        int hit;
        if (memo.TryGetValue(key, out hit)) return hit;
        if (budget-- <= 0) return 9;
        Candidates res = CandidatesOf(cards, level);
        List<Cand> cands = IntactCandidates(res.Cands, res.Grouped,
            cards.Count);
        // 大组合优先试（手数下界先命中可早停），单张只在
        // 打完后剩一手时有意义，其余剪掉
        cands = StableSorted(cands,
            (a, b) => a.Cards.Count > b.Cards.Count);
        int best = 9;
        HashSet<string> triedRest = new HashSet<string>();
        int tried = 0;
        foreach (Cand c in cands)
        {
            if (tried >= 24 || budget <= 0)
            { exact = false; break; }
            List<ICard> rest = RemainingAfter(cards, c.Cards);
            if (c.Cards.Count == 1 && rest.Count > 0
                && ClassifyI(rest, level) == null)
            { exact = false; continue; }
            string restKey = IdSetKey(rest);
            if (!triedRest.Add(restKey)) continue;
            tried++;
            int val = 1 + MinTurns(rest, level, memo,
                ref budget, ref exact);
            if (val < best) best = val;
            if (best <= 2) break;
        }
        // 只缓存穷尽节点：截断/剪枝得的上界入缓存会让
        // 同手牌在别的分支被当精确值，系统性高估
        if (exact && budget > 0) memo[key] = best;
        return best;
    }

    // 剩余手牌结构评估（V1.8 加重）：组数/单张/弱单张罚，
    // 保留炸弹/记牌确认的控制牌（外面管不住的大单大对）奖。
    // 返回罚分（越小越好），groupsOut 带出组数供局势调整。
    // 第三批加结果缓存：键含级牌、记牌已知/未见最大单对、
    // 剩余牌多重集；命中结果与直算逐项一致。
    private static double RemainingEval(List<ICard> remaining, int level,
        SeenInfo seen, out int groupsOut, out bool controlOut)
    {
        if (remaining.Count == 0)
        {
            groupsOut = 0;
            controlOut = false;
            return -6000.0;
        }
        int[] codes = new int[remaining.Count];
        for (int i = 0; i < remaining.Count; i++)
        {
            ICard c = remaining[i];
            codes[i] = c.Joker != 0
                ? 1000 + c.Joker
                : c.Rank * 8 + (c.Suit + 1);
        }
        Array.Sort(codes);
        char[] buf = new char[codes.Length];
        for (int i = 0; i < codes.Length; i++)
            buf[i] = (char)codes[i];
        string key = level + "|"
            + (seen != null && seen.Known
                ? seen.MaxUnseenSingle + "," + seen.MaxUnseenPair
                : "x")
            + "|" + new string(buf);
        lock (RemainingEvalCacheLock)
        {
            RemainingEvalHit hit;
            if (RemainingEvalCache.TryGetValue(key, out hit))
            {
                groupsOut = hit.Groups;
                controlOut = hit.Control;
                return hit.Look;
            }
        }
        double look = RemainingEvalUncached(remaining, level, seen,
            out groupsOut, out controlOut);
        lock (RemainingEvalCacheLock)
        {
            if (RemainingEvalCache.Count > 256)
                RemainingEvalCache.Clear();
            RemainingEvalCache[key] = new RemainingEvalHit
            {
                Look = look,
                Groups = groupsOut,
                Control = controlOut,
            };
        }
        return look;
    }

    private static double RemainingEvalUncached(List<ICard> remaining,
        int level, SeenInfo seen, out int groupsOut, out bool controlOut)
    {
        groupsOut = 0;
        controlOut = false;
        if (remaining.Count == 0) return -6000.0; // 出完最好
        Dictionary<int, ICard> byId = new Dictionary<int, ICard>();
        foreach (ICard c in remaining) byId[c.Id] = c;
        List<GroupTier> groups = GroupedTiersOf(remaining, level).Groups;
        groupsOut = groups.Count;
        int singles = 0, weakSingles = 0, bombGroups = 0, bossControl = 0;
        foreach (GroupTier g in groups)
        {
            if (g.Type == "bomb" || g.Type == "sflush"
                || g.Type == "jokerBomb")
            {
                bombGroups++;
                controlOut = true;
            }
            if (g.Count == 1)
            {
                singles++;
                foreach (int id in g.Ids)
                {
                    ICard c;
                    if (!byId.TryGetValue(id, out c)) continue;
                    int s = StrengthI(c, level);
                    if (seen != null && seen.Known
                        && s >= seen.MaxUnseenSingle)
                    {
                        bossControl++;
                        controlOut = true;
                    }
                    else if (s <= 11) weakSingles++;
                }
            }
            else if (g.Type == "pair" && seen != null && seen.Known)
            {
                // g.MainRank 即该组 Classify 结果，免逐组重算
                if (g.MainRank >= seen.MaxUnseenPair)
                {
                    bossControl++;
                    controlOut = true;
                }
            }
        }
        double look = groups.Count * 300.0 + singles * 420.0
            + weakSingles * 300.0 - bombGroups * 900.0
            - bossControl * 650.0;
        // 残局用最少手数替代组数口径（更准）：每手 1500，
        // 理牌组数与最少手数差一手即明显拉开候选差距
        if (remaining.Count <= 10)
        {
            int budget = 500;
            bool exact = true;
            int turns = MinTurns(remaining, level,
                new Dictionary<string, int>(), ref budget,
                ref exact);
            if (turns < 9)
                look += turns * 1500.0 - groups.Count * 300.0;
        }
        return look;
    }

    // 局势调整分（V1.8）：记牌/配合队友/残局，负=更想出。
    // 量级对齐 FollowCost（main*20）与 LeadScore 同档差，
    // 能在同类候选间改选，不推翻战略门槛与牌型偏好大档。
    private static double SituationalAdjust(Cand c, int groupsAfter,
        bool controlAfter, Ctx ctx, SeenInfo seen, ComboInfo last,
        int handSize)
    {
        double adj = 0.0;
        ComboInfo info = c.Info;
        bool bossSingle = seen != null && seen.Known
            && info.Type == "single"
            && info.MainRank >= seen.MaxUnseenSingle;
        bool bossPair = seen != null && seen.Known
            && info.Type == "pair"
            && info.MainRank >= seen.MaxUnseenPair;
        // 出完后只剩一组（下手走完）/两组带控制：残局重奖
        if (groupsAfter == 1)
            adj -= handSize <= 12 ? 9000.0 : 3500.0;
        else if (groupsAfter == 2 && controlAfter)
            adj -= handSize <= 12 ? 4000.0 : 1200.0;
        if (info.IsBomb)
        {
            // 炸完还是散牌一堆：浪费；炸完接近走完：值得
            if (groupsAfter >= 4 && ctx.OpponentMin > 4) adj += 2500.0;
            if (groupsAfter <= 2) adj -= 2500.0;
            if (seen != null && seen.Known
                && info.Power > seen.BiggestBomb
                && ctx.OpponentMin <= 6) adj -= 800.0; // 无敌炸锁局
        }
        if (last == null)
        {
            // 领出配合：队友剩 3~5 张领小单/小对/小三带二给
            // 队友上牌抢先手（剩 ≤2 的送单走门槛定案）
            if (ctx.PartnerRemaining >= 3 && ctx.PartnerRemaining <= 5
                && !ctx.PartnerFinished
                && ctx.NextOpponent != 1
                && ctx.OpponentMin != 1)
            {
                if ((info.Type == "single" || info.Type == "pair")
                    && info.MainRank <= 11)
                {
                    adj -= 1500.0;
                    if (controlAfter) adj -= 700.0;
                }
                if (ctx.PartnerRemaining == 5 && info.Type == "full"
                    && info.MainRank <= 9) adj -= 1200.0;
                if (info.Type == "single" && info.MainRank >= 14)
                    adj += 900.0; // 大单队友多半管不住
            }
            // 队友剩 6~8 张也适度领小牌给队友上牌机会
            if (ctx.PartnerRemaining >= 6 && ctx.PartnerRemaining <= 8
                && !ctx.PartnerFinished
                && ctx.NextOpponent != 1
                && ctx.OpponentMin != 1
                && (info.Type == "single" || info.Type == "pair")
                && info.MainRank <= 10) adj -= 700.0;
            // 不送对手：对手剩 2 张小对子送走（池已过滤，兜底罚）；
            // 对手残局张数与领出牌型同型时避开小牌型（对手同型
            // 一手走完的风险），大牌型（级牌以上）不受影响
            if (ctx.OpponentMin == 2 && info.Type == "pair"
                && info.MainRank < 90) adj += 6000.0;
            if (ctx.OpponentMin == 3 && info.Type == "trio"
                && info.MainRank <= 13) adj += 2500.0;
            if (ctx.OpponentMin == 5
                && (info.Type == "full" || info.Type == "straight")
                && info.MainRank <= 11) adj += 1800.0;
            if (ctx.OpponentMin == 6
                && (info.Type == "pairSeq" || info.Type == "trioSeq")
                && info.MainRank <= 11) adj += 1500.0;
            if (ctx.OpponentMin == 1 && info.Type == "single")
                adj += 6000.0; // 兜底罚：池已过滤，防前瞻选回小单
            if (ctx.OpponentMin <= 3 && info.Type == "single"
                && info.MainRank <= 10 && ctx.PartnerRemaining > 5
                && !ctx.PartnerFinished) adj += 900.0;
            // 队友已走完（接风冲刺）：多出牌、结构牌出大一点抢轮次
            if (ctx.PartnerFinished)
            {
                adj -= c.Cards.Count * 260.0;
                if (info.Type != "single" && info.MainRank <= 14)
                    adj -= info.MainRank * 30.0;
                if (info.Type == "single" && handSize > 4) adj += 500.0;
            }
            // 残局先大后小：记牌确认外面没炸弹时先领控制牌锁局
            if (handSize <= 12 && (bossSingle || bossPair)
                && groupsAfter <= 2)
                adj -= (seen.BiggestBomb < 4.0) ? 2500.0 : 800.0;
        }
        else
        {
            // 跟牌封堵：对手剩牌少时用外面管不住的大牌封死
            if (ctx.OpponentMin <= 4 && (bossSingle || bossPair))
                adj -= 1100.0;
            // 对手不告急时留控制牌，不为小桌面交出去
            if (ctx.OpponentMin > 8 && (bossSingle || bossPair)
                && last.MainRank <= 11 && !ctx.PartnerFinished)
                adj += 1300.0;
            if (ctx.PartnerFinished) adj -= c.Cards.Count * 150.0;
            // 对手剩 1~2 张必须管上：多张管法优先消耗
            if (ctx.OpponentMin <= 2 && !info.IsBomb)
                adj -= c.Cards.Count * 120.0;
        }
        return adj;
    }

    /// <summary>
    /// AI 真实思考决策（Swift AI.decide 移植 + V1.8 增强）：战略
    /// 门槛由 FindLead/FindFollow 把关（记牌推断未见大牌/炸弹、
    /// 队友大牌不压/送队友抢先手/接风冲刺、不拆炸弹、残局
    /// 先炸后小与先大后小），前瞻在同类战略池内选优（剩余结构
    /// 评估加重、残局放大、局势加减分）。托管与 AI 同走此入口、
    /// 同等牌力。返回 Cards（空=不出）、
    /// Evaluated 候选数、Passes 采样轮次、ElapsedMs。
    /// 与 Swift 的差异：Swift 必须烧满调用方给的思考预算（1.2–2.5 秒，
    /// 后台线程）；这里默认 ThinkMs=0 只做一轮前瞻立即返回（不阻塞
    /// 主线程，UI 层自行延迟呈现思考节奏）。context 给 ThinkMs>0 时
    /// 按 Swift 做未来局面采样迭代加深直到截止——会阻塞调用线程，
    /// 调用方应放后台线程或接受阻塞。
    /// </summary>
    public static DecideResult Decide(IList<Card> hand, object prev, object levelRank,
        AiContext context = null)
    {
        Stopwatch sw = Stopwatch.StartNew();
        int level = LevelToInt(levelRank);
        List<ICard> handI = ToInternal(hand);
        ComboInfo last = PrevInfo(prev, level);
        Ctx ctx = ParseContext(context);
        int thinkMs = ctx.ThinkMs;

        Candidates res = CandidatesOf(handI, level);
        List<Cand> allCands = res.Cands;
        GroupedTiers grouped = res.Grouped;
        SeenInfo seenInfo = AnalyzeSeen(handI, level, ctx.SeenCards);
        List<ICard> baseCards;
        if (last != null)
        {
            baseCards = FollowFrom(allCands, grouped, handI.Count, last,
                level, ctx, seenInfo);
        }
        else if (allCands.Count == 0)
        {
            baseCards = handI.Count > 0
                ? new List<ICard> { handI[0] }
                : new List<ICard>();
        }
        else
        {
            baseCards = LeadFrom(allCands, grouped, handI.Count, level,
                ctx, seenInfo, handI);
        }

        // 不出再考虑（V1.8 残局算牌）：门槛忍住/不炸时，若某种
        // 管法出完只剩一两组（下手接近走完），改管抢先手；
        // 队友正赢的让牌不推翻，炸弹管法要求对手更告急。
        if (last != null && baseCards.Count == 0 && !ctx.PartnerWinning
            && ctx.OpponentMin <= (ctx.Strong ? 12 : 8))
        {
            List<Cand> beat = IntactCandidates(
                allCands.FindAll(c => CanBeatI(c.Info, last)),
                grouped, handI.Count);
            Cand reconsider = null;
            int reconsiderGroups = 99;
            foreach (Cand c in beat)
            {
                if (c.Info.IsBomb && ctx.OpponentMin
                    > (ctx.Strong ? 8 : 6)
                    && !ctx.PartnerFinished) continue;
                List<ICard> rest = RemainingAfter(handI, c.Cards);
                int gAfter = rest.Count == 0 ? 0
                    : GroupedTiersOf(rest, level).Groups.Count;
                if (gAfter <= (ctx.Strong ? 3 : 2)
                    && gAfter < reconsiderGroups)
                {
                    reconsider = c;
                    reconsiderGroups = gAfter;
                }
            }
            if (reconsider != null) baseCards = reconsider.Cards;
        }

        Func<Cand, int> baseCost = (c) =>
        {
            // 次优管法同口径：拆组合管法在前瞻池同样加罚，
            // 整组/散牌次优管法优先入选。
            if (last != null) return FollowCost(c.Cards, grouped, c.Info, level)
                + StructuralBreakPenalty(c.Cards, grouped) / 20;
            return LeadScore(c.Cards, grouped, c.Info, level);
        };

        // 决定不出 / 一手走完 / 无候选 / 送队友小单张：直接定案
        // （送队友是 findLead 的战略门槛，前瞻池按领出评分会选成型组合
        // 覆盖它，这里保留门槛结论；ThinkMs>0 时评估做满思考时间）
        bool partnerFeed = last == null && baseCards.Count == 1
            && handI.Count > 1
            && ctx.PartnerRemaining >= 1
            && ctx.PartnerRemaining <= 6
            && ctx.NextOpponent != 1
            && (ctx.PartnerRemaining == 1
                || ctx.OpponentMin != 1);
        if (baseCards.Count == 0 || allCands.Count == 0
            || baseCards.Count >= handI.Count || partnerFeed)
        {
            int passes0 = 0;
            while (thinkMs > 0 && sw.ElapsedMilliseconds < thinkMs)
            {
                passes0++;
                int best = 2147483647;
                foreach (Cand c in allCands)
                    best = Math.Min(best, baseCost(c));
                if (best == 2147483647) break;
            }
            return new DecideResult
            {
                Cards = baseCards.Count > 0
                    ? Origs(OrderedI(baseCards, level,
                        last == null ? null : last.Type))
                    : new List<Card>(),
                Evaluated = allCands.Count,
                Passes = passes0,
                ElapsedMs = sw.ElapsedMilliseconds,
            };
        }

        // 战略池：与门槛结论同类（炸弹/非炸弹），跟牌只看能管上的
        // 门槛结论按桌面牌型解释（连对/钢板歧义时与跟牌意图一致，
        // 同型封堵守卫才能认出 base 的牌型/main）
        ComboInfo baseInfo = ClassifyForPrevI(baseCards, level, last);
        bool baseIsBomb = baseInfo != null && baseInfo.IsBomb;
        List<Cand> pool = allCands.FindAll(c =>
        {
            if (c.Info.IsBomb != baseIsBomb) return false;
            return last == null || CanBeatI(c.Info, last);
        });
        if (pool.Count == 0) pool = allCands;
        // 前瞻池与门槛结论同口径：领出剔歧义钢板解释；不拆
        // 炸弹（跟牌只有拆炸弹能管且残局放行时门槛已放行，
        // 此时 intact 为空保留原池；领出无不拆候选时同理）
        if (last == null) pool = FilterLeadCandidates(pool, level);
        List<Cand> intactPool = IntactCandidates(pool, grouped,
            handI.Count);
        if (intactPool.Count > 0) pool = intactPool;
        // 对手剩 1 张领出不送单张、剩 2 张不送小对子封堵
        // （与 LeadFrom 门槛同口径；有其他可选时才排除）
        if (last == null && ctx.OpponentMin == 1)
        {
            List<Cand> noSingle = pool.FindAll(c => c.Info.Type != "single");
            if (noSingle.Count > 0) pool = noSingle;
            else
            {
                // 与 LeadFrom 同口径：不拆组池只剩单张时扩到
                // 全部非单张（炸弹/拆组对子，拆组取张数最少
                // 的非炸弹组合），实在只有单张时只留最大单
                // 张，防前瞻把门槛结论选回小单送走
                List<Cand> expanded = FilterLeadCandidates(
                    allCands, level).FindAll(
                    c => c.Info.Type != "single");
                if (expanded.Count > 0)
                {
                    List<Cand> nonBombExp = expanded.FindAll(
                        c => !c.Info.IsBomb);
                    if (nonBombExp.Count > 0)
                    {
                        int fewest = int.MaxValue;
                        foreach (Cand c in nonBombExp)
                            fewest = Math.Min(fewest,
                                c.Cards.Count);
                        expanded = nonBombExp.FindAll(
                            c => c.Cards.Count == fewest);
                    }
                    pool = expanded;
                }
                else if (pool.Count > 0)
                {
                    int top = int.MinValue;
                    foreach (Cand c in pool)
                        top = Math.Max(top, c.Info.MainRank);
                    pool = pool.FindAll(
                        c => c.Info.MainRank == top);
                }
            }
        }
        else if (last == null && ctx.OpponentMin == 2)
        {
            List<Cand> noSmallPair = pool.FindAll(c =>
                !(c.Info.Type == "pair" && c.Info.MainRank < 90));
            if (noSmallPair.Count > 0) pool = noSmallPair;
        }
        else if (last == null && ctx.OpponentMin == 3)
        {
            List<Cand> noSmallTrio = pool.FindAll(c =>
                !(c.Info.Type == "trio" && c.Info.MainRank < 90));
            if (noSmallTrio.Count > 0) pool = noSmallTrio;
        }
        else if (last == null && ctx.OpponentMin == 5)
        {
            // 与 LeadFrom 同口径：对手剩 5 不领小三带二/小顺子，
            // 防前瞻评分把门槛结论选回小同型送走
            List<Cand> noSmallFive = pool.FindAll(c =>
                !((c.Info.Type == "full"
                        || c.Info.Type == "straight")
                    && c.Info.MainRank <= 11));
            if (noSmallFive.Count > 0) pool = noSmallFive;
        }
        else if (last == null && ctx.OpponentMin == 6)
        {
            List<Cand> noSmallSix = pool.FindAll(c =>
                !((c.Info.Type == "pairSeq"
                        || c.Info.Type == "trioSeq")
                    && c.Info.MainRank <= 11));
            if (noSmallSix.Count > 0) pool = noSmallSix;
        }
        // 残局同型封堵（与 FollowFrom 同口径）：前瞻池只留
        // 门槛结论的封堵档（最大同型 main，或最小炸弹的
        // power/main），防评分把封堵选回最小同型送走、或
        // 换成更大的炸弹浪费。门槛结论可能是拆组拼的最大
        // 同型（不在不拆组池里），故同型池从全部候选取。
        if (last != null && IsBlockThreat(last, ctx.NextOpponent))
        {
            if (baseIsBomb && baseInfo != null)
            {
                List<Cand> sameBomb = pool.FindAll(c =>
                    c.Info.IsBomb
                    && c.Info.Power == baseInfo.Power
                    && c.Info.MainRank == baseInfo.MainRank);
                if (sameBomb.Count > 0) pool = sameBomb;
            }
            else if (baseInfo != null && baseInfo.Type == last.Type)
            {
                List<Cand> poolSame = allCands.FindAll(c =>
                    !c.Info.IsBomb && c.Info.Type == last.Type
                    && c.Info.MainRank == baseInfo.MainRank
                    && CanBeatI(c.Info, last));
                if (poolSame.Count > 0) pool = poolSame;
            }
        }

        // 同牌型/同 main/同张数只留代价最低，取靠前 16；
        // 另保留最便宜的单张/对子各一（V1.8 送队友/残局候选，
        // 领出牌型偏好会把单张挤出前 16，局势加成无从生效）
        List<KeyValuePair<Cand, int>> scoredPool =
            new List<KeyValuePair<Cand, int>>();
        foreach (Cand c in pool)
            scoredPool.Add(new KeyValuePair<Cand, int>(c, baseCost(c)));
        scoredPool = StableSorted(scoredPool, (a, b) => a.Value < b.Value);
        HashSet<string> seen = new HashSet<string>();
        List<Cand> shortlist = new List<Cand>();
        // 与 shortlist 对齐的 baseCost，前瞻 totals 直接复用，
        // 不再逐候选重算 LeadScore/FollowCost+拆损
        List<int> shortlistCosts = new List<int>();
        foreach (KeyValuePair<Cand, int> entry in scoredPool)
        {
            Cand c = entry.Key;
            ComboInfo info = c.Info;
            string sig = CandSig(info);
            if (seen.Contains(sig)) continue;
            seen.Add(sig);
            shortlist.Add(c);
            shortlistCosts.Add(entry.Value);
            if (shortlist.Count >= (ctx.Strong ? 28 : 16)) break;
        }
        foreach (string reserveType in new[] { "single", "pair" })
        {
            if (shortlist.Exists(c => c.Info.Type == reserveType))
                continue;
            foreach (KeyValuePair<Cand, int> entry in scoredPool)
            {
                if (entry.Key.Info.Type != reserveType) continue;
                shortlist.Add(entry.Key);
                shortlistCosts.Add(entry.Value);
                break;
            }
        }

        // 前瞻：剩余手牌结构（V1.8 加重+残局放大）+ 局势调整
        double lookScale = handI.Count <= 8 ? 2.2
            : (handI.Count <= 12 ? 1.6 : 1.0);
        if (ctx.Strong) lookScale *= 1.35;
        List<double> totals = new List<double>();
        for (int si = 0; si < shortlist.Count; si++)
        {
            Cand c = shortlist[si];
            List<ICard> remaining = RemainingAfter(handI, c.Cards);
            int groupsAfter;
            bool controlAfter;
            double look = RemainingEval(remaining, level, seenInfo,
                out groupsAfter, out controlAfter);
            double adj = SituationalAdjust(c, groupsAfter, controlAfter,
                ctx, seenInfo, last, handI.Count);
            totals.Add(shortlistCosts[si] + look * lookScale + adj);
        }

        // 未来局面采样迭代加深（仅 ThinkMs>0，与 Swift 相同口径）
        int[] sampleMains = { 5, 7, 9, 11, 13, 14 };
        List<double> futureSum = new List<double>();
        List<int> futureN = new List<int>();
        for (int i = 0; i < shortlist.Count; i++)
        {
            futureSum.Add(0.0);
            futureN.Add(0);
        }
        int passes = 0;
        while (thinkMs > 0 && sw.ElapsedMilliseconds < thinkMs)
        {
            passes++;
            for (int i = 0; i < shortlist.Count; i++)
            {
                List<ICard> remaining = RemainingAfter(handI,
                    shortlist[i].Cards);
                if (remaining.Count == 0) continue;
                int mainRank = sampleMains[(passes + i) % sampleMains.Length];
                ComboInfo fakeLast;
                switch ((passes / sampleMains.Length + i) % 4)
                {
                    case 0: fakeLast = Info("single", mainRank, 1, 0.0); break;
                    case 1: fakeLast = Info("pair", mainRank, 2, 0.0); break;
                    case 2: fakeLast = Info("full", mainRank, 5, 0.0); break;
                    default: fakeLast = Info("straight", mainRank, 5, 0.0); break;
                }
                Candidates remRes = CandidatesOf(remaining, level);
                GroupedTiers remGrouped = remRes.Grouped;
                List<Cand> follows = remRes.Cands.FindAll(c =>
                    CanBeatI(c.Info, fakeLast) && !c.Info.IsBomb);
                if (follows.Count > 0)
                {
                    Cand best = BestByCost(follows, remGrouped, level, false);
                    futureSum[i] = futureSum[i]
                        + FollowCost(best.Cards, remGrouped, best.Info, level) / 20.0;
                }
                else
                {
                    futureSum[i] = futureSum[i] + 90.0;
                }
                futureN[i] = futureN[i] + 1;
            }
        }

        int bestIdx = 0;
        double bestTotal = double.PositiveInfinity;
        for (int i = 0; i < shortlist.Count; i++)
        {
            double future = futureN[i] > 0 ? futureSum[i] / futureN[i] : 0.0;
            double total = totals[i] + future;
            if (total < bestTotal)
            {
                bestTotal = total;
                bestIdx = i;
            }
        }
        return new DecideResult
        {
            Cards = Origs(OrderedI(shortlist[bestIdx].Cards, level,
                last == null ? null : last.Type)),
            Evaluated = allCands.Count,
            Passes = passes,
            ElapsedMs = sw.ElapsedMilliseconds,
        };
    }

    /// <summary>AI 出牌：空数组 = 不出，prev 空 = 领出。见 Decide。</summary>
    public static List<Card> ChooseMove(IList<Card> hand, object prev, object levelRank,
        AiContext context = null)
    {
        return Decide(hand, prev, levelRank, context).Cards;
    }

    // ---------------------------------------------------------------- 花色同花顺

    /// <summary>
    /// 某花色的全部同花顺组（Swift GameState.findSuitFlushes）：逢人配可补
    /// 缺口，红桃时逢人配也可作本点牌。排序先看拆牌代价（理牌已成列的
    /// 整组同花顺最优先，其次少拆炸弹/组合、少用逢人配），代价相同再按
    /// main 升序——不能只按 main 排，否则会先选借逢人配拼的小同花顺，
    /// 把现成整组和炸弹一起拆掉。suit 接受
    /// "♠"/"♥"/"♣"/"♦" 或 int 0..3。组内顺序与 Swift 一致（序列面值序，
    /// 补缺口的逢人配在末尾；作本点时在该点位置）。
    /// </summary>
    public static List<List<Card>> FindSuitSflushes(IList<Card> hand, object suit,
        object levelRank)
    {
        int level = LevelToInt(levelRank);
        int suitI = (suit is int || suit is long || suit is float || suit is double)
            ? (int)Convert.ToDouble(suit)
            : Array.IndexOf(Suits, suit == null ? "" : suit.ToString());
        if (suitI < 0 || suitI > 3) return new List<List<Card>>();
        List<ICard> internalHand = ToInternal(hand);
        GroupedTiers grouped = GroupedTiersOf(internalHand, level);
        Func<ICard, int> tierOf = c =>
        {
            int gi = grouped.ById.ContainsKey(c.Id) ? grouped.ById[c.Id] : -1;
            return gi >= 0 ? grouped.Groups[gi].Tier : 0;
        };
        Dictionary<int, List<ICard>> byRank = new Dictionary<int, List<ICard>>();
        List<ICard> wilds = new List<ICard>();
        foreach (ICard c in internalHand)
        {
            if (c.Joker != 0) continue;
            if (IsWildI(c, level)) wilds.Add(c);
            else if (c.Suit == suitI)
            {
                if (!byRank.ContainsKey(c.Rank)) byRank[c.Rank] = new List<ICard>();
                byRank[c.Rank].Add(c);
            }
        }
        // 同点数多张时优先取拆损小的那张（散牌/低价值组合里的），
        // 不要随手拿走炸弹列里的牌；逢人配同理。
        foreach (List<ICard> cs in byRank.Values)
        {
            List<ICard> sorted = StableSorted(cs, (a, b) =>
                tierOf(a) != tierOf(b) ? tierOf(a) < tierOf(b) : a.Id < b.Id);
            cs.Clear();
            cs.AddRange(sorted);
        }
        wilds = StableSorted(wilds, (a, b) =>
            tierOf(a) != tierOf(b) ? tierOf(a) < tierOf(b) : a.Id < b.Id);
        // {combo, main, 拆牌代价, 逢人配张数}
        List<object[]> groups = new List<object[]>();
        HashSet<string> seen = new HashSet<string>();
        for (int s = 1; s < 11; s++)
        {
            List<int> faces = new List<int>();
            for (int i = 0; i < 5; i++) faces.Add(FaceOfVal(s + i));
            List<ICard> pick = new List<ICard>();
            int missing = 0;
            bool wildAsSelf = false;
            foreach (int f in faces)
            {
                List<ICard> cs = byRank.ContainsKey(f) ? byRank[f] : new List<ICard>();
                if (cs.Count > 0) pick.Add(cs[0]);
                else if (suitI == 1 && f == level && wilds.Count > 0)
                {
                    pick.Add(wilds[0]);
                    wildAsSelf = true;
                }
                else missing++;
            }
            if (missing > wilds.Count - (wildAsSelf ? 1 : 0)) continue;
            List<ICard> combo = new List<ICard>(pick);
            int wi = wildAsSelf ? 1 : 0;
            for (int k = 0; k < missing; k++) combo.Add(wilds[wi++]);
            if (combo.Count != 5) continue;
            ComboInfo info = ClassifyI(combo, level);
            if (info == null || info.Type != "sflush") continue;
            string sig = string.Join(",", faces) + "|w" + missing
                + (wildAsSelf ? "s" : "");
            if (seen.Contains(sig)) continue;
            seen.Add(sig);
            int wildUsed = missing + (wildAsSelf ? 1 : 0);
            groups.Add(new object[]
            {
                combo, info.MainRank,
                BreakPenalty(combo, grouped, info, level), wildUsed,
            });
        }
        groups = StableSorted(groups, (a, b) =>
        {
            int pa = (int)a[2], pb = (int)b[2];
            if (pa != pb) return pa < pb;
            int wa = (int)a[3], wb = (int)b[3];
            if (wa != wb) return wa < wb;
            return (int)a[1] < (int)b[1];
        });
        List<List<Card>> outList = new List<List<Card>>();
        foreach (object[] g in groups)
            outList.Add(Origs((List<ICard>)g[0]));
        return outList;
    }

    /// <summary>某花色同花顺第 step 组（重复点同花色轮换）；没有返回空数组。</summary>
    public static List<Card> FindSuitSflush(IList<Card> hand, object suit,
        object levelRank, int step = 0)
    {
        List<List<Card>> groups = FindSuitSflushes(hand, suit, levelRank);
        if (groups.Count == 0) return new List<Card>();
        int idx = ((step % groups.Count) + groups.Count) % groups.Count;
        return groups[idx];
    }

    /// <summary>该花色当前能否组成同花顺（含逢人配补位）——花色按钮彩色/灰色判定。</summary>
    public static bool SuitSflushAvailable(IList<Card> hand, object suit, object levelRank)
    {
        return FindSuitSflushes(hand, suit, levelRank).Count > 0;
    }

    // ---------------------------------------------------------------- 进贡/还贡/抗贡

    /// <summary>贡牌：最大牌（逢人配除外，按 strength；同大取手牌中先出现者，
    /// 与 Swift giftCard 一致）。无可选返回 null。</summary>
    public static Card GiftCard(IList<Card> hand, object levelRank)
    {
        int level = LevelToInt(levelRank);
        ICard best = null;
        int bestStrength = -1;
        foreach (ICard c in ToInternal(hand))
        {
            if (IsWildI(c, level)) continue;
            int s = StrengthI(c, level);
            if (best == null || s > bestStrength)
            {
                best = c;
                bestStrength = s;
            }
        }
        return best != null ? best.Orig : null;
    }

    /// <summary>还贡牌：≤10 的最小牌（非王非逢人配，按 strength 取最小）；无 ≤10
    /// 时兜底最小的非王非逢人配牌。无可选返回 null。
    /// 注意在收到贡牌之前选（不会把刚收到的牌还回去），见 TributePlan。</summary>
    public static Card BackCard(IList<Card> hand, object levelRank)
    {
        int level = LevelToInt(levelRank);
        List<ICard> handI = ToInternal(hand);
        foreach (int limit in new[] { 10, 99 })
        {
            ICard best = null;
            int bestStrength = 0;
            foreach (ICard c in handI)
            {
                if (c.Joker != 0 || IsWildI(c, level)) continue;
                if (c.Rank > limit) continue;
                int s = StrengthI(c, level);
                if (best == null || s < bestStrength)
                {
                    best = c;
                    bestStrength = s;
                }
            }
            if (best != null) return best.Orig;
        }
        return null;
    }

    /// <summary>进贡者座位（末游在前）：单贡 [末游]，双下 [末游, 三游]。</summary>
    public static List<int> TributeGivers(IList<int> lastFinish)
    {
        if (lastFinish == null || lastFinish.Count != 4) return new List<int>();
        bool doubleDown = lastFinish[1] % 2 == lastFinish[0] % 2;
        return doubleDown
            ? new List<int> { lastFinish[3], lastFinish[2] }
            : new List<int> { lastFinish[3] };
    }

    /// <summary>抗贡判定：单贡进贡者 ≥2 张大王；双下两名输家合计 ≥2 张大王。</summary>
    public static bool IsAntiTribute(IList<int> lastFinish, List<List<Card>> hands)
    {
        int big = 0;
        foreach (int seat in TributeGivers(lastFinish))
        {
            foreach (Card c in hands[seat])
                if (c != null && c.Rank == "大王") big++;
        }
        return big >= 2;
    }

    private class PlannedGift
    {
        public int Giver;
        public Card Gift;
    }

    /// <summary>
    /// 进贡计划（纯逻辑，不改 hands；Swift GameState.doTribute）：
    /// 单贡末游→头游、末游先出；双下大牌给头游小牌给二游（同大末游的
    /// 给头游）、进大牌者先出；抗贡无人进贡、头游先出。
    /// lastFinish 非 4 人名次时 Valid=false、Leader=红桃 3 所在座位。
    /// </summary>
    public static TributePlan TributePlan(IList<int> lastFinish,
        List<List<Card>> hands, object levelRank)
    {
        if (lastFinish == null || lastFinish.Count != 4
            || hands == null || hands.Count != 4)
        {
            return new TributePlan
            {
                Valid = false, DoubleDown = false, AntiTribute = false,
                Givers = new List<int>(),
                Leader = FirstLeaderHearts3(hands),
                Transfers = new List<TributeTransfer>(),
            };
        }
        bool doubleDown = lastFinish[1] % 2 == lastFinish[0] % 2;
        List<int> givers = TributeGivers(lastFinish);
        if (IsAntiTribute(lastFinish, hands))
        {
            return new TributePlan
            {
                Valid = true, DoubleDown = doubleDown, AntiTribute = true,
                Givers = givers, Leader = lastFinish[0],
                Transfers = new List<TributeTransfer>(),
            };
        }
        List<PlannedGift> planned = new List<PlannedGift>(); // 末游在前
        foreach (int giver in givers)
        {
            Card gift = GiftCard(hands[giver], levelRank);
            if (gift != null)
                planned.Add(new PlannedGift { Giver = giver, Gift = gift });
        }
        if (planned.Count == 2)
        {
            int s0 = Strength(planned[0].Gift, levelRank);
            int s1 = Strength(planned[1].Gift, levelRank);
            if (s1 > s0)
            {
                PlannedGift tmp = planned[0];
                planned[0] = planned[1];
                planned[1] = tmp;
            }
        }
        List<int> receivers = doubleDown
            ? new List<int> { lastFinish[0], lastFinish[1] }
            : new List<int> { lastFinish[0] };
        List<TributeTransfer> transfers = new List<TributeTransfer>();
        int leader = lastFinish[0];
        for (int idx = 0; idx < planned.Count; idx++)
        {
            int giver = planned[idx].Giver;
            int recv = receivers[Math.Min(idx, receivers.Count - 1)];
            // 还贡在收到贡牌之前从接收者原手牌选
            Card back = BackCard(hands[recv], levelRank);
            transfers.Add(new TributeTransfer
            {
                Giver = giver, Receiver = recv,
                Gift = planned[idx].Gift, Back = back,
            });
            if (idx == 0) leader = giver;
        }
        return new TributePlan
        {
            Valid = true, DoubleDown = doubleDown, AntiTribute = false,
            Givers = givers, Leader = leader, Transfers = transfers,
        };
    }

    /// <summary>执行进贡：返回新四家手牌（已排序，不改入参）、Leader、
    /// AntiTribute、DoubleDown、Transfers。按 id 移除/加入牌；
    /// 无 id 的牌按 rank+suit 匹配移除一张。</summary>
    public static ApplyTributeResult ApplyTribute(List<List<Card>> hands,
        IList<int> lastFinish, object levelRank)
    {
        TributePlan plan = TributePlan(lastFinish, hands, levelRank);
        List<List<Card>> newHands = new List<List<Card>>();
        foreach (List<Card> h in hands) newHands.Add(new List<Card>(h));
        foreach (TributeTransfer t in plan.Transfers)
        {
            RemoveOne(newHands[t.Giver], t.Gift);
            if (t.Back != null)
            {
                RemoveOne(newHands[t.Receiver], t.Back);
                newHands[t.Giver].Add(t.Back);
            }
            newHands[t.Receiver].Add(t.Gift);
        }
        for (int s = 0; s < newHands.Count; s++)
            newHands[s] = SortHand(newHands[s], levelRank);
        return new ApplyTributeResult
        {
            Hands = newHands, Leader = plan.Leader,
            AntiTribute = plan.AntiTribute, DoubleDown = plan.DoubleDown,
            Transfers = plan.Transfers,
        };
    }

    private static void RemoveOne(List<Card> hand, Card card)
    {
        if (card != null && card.Id.HasValue)
        {
            for (int i = 0; i < hand.Count; i++)
            {
                int hid = hand[i] != null && hand[i].Id.HasValue
                    ? hand[i].Id.Value : -999999;
                if (hid == card.Id.Value)
                {
                    hand.RemoveAt(i);
                    return;
                }
            }
        }
        for (int i = 0; i < hand.Count; i++)
        {
            string hr = hand[i] == null || hand[i].Rank == null ? "" : hand[i].Rank;
            string hs = hand[i] == null || hand[i].Suit == null ? "" : hand[i].Suit;
            string cr = card == null || card.Rank == null ? "" : card.Rank;
            string cs = card == null || card.Suit == null ? "" : card.Suit;
            if (hr == cr && hs == cs)
            {
                hand.RemoveAt(i);
                return;
            }
        }
    }

    // ---------------------------------------------------------------- 升级结算

    /// <summary>队友名次 -> 升级数：第 2 名升 3、第 3 名升 2、第 4 名升 1。</summary>
    public static int UpgradeForPartnerRank(int partnerRank)
    {
        return partnerRank == 2 ? 3 : (partnerRank == 3 ? 2 : 1);
    }

    /// <summary>
    /// 一局结算（Swift GameState.settle）：finishOrder 为四人名次座位，
    /// teamLevelIdx 为两队当前级别下标（Levels 下标，0=打 2，12=打 A），
    /// bombCount 为本局炸弹类个数（倍数 min(32, 2^bombCount)）。
    /// 打 A 时队友非末游整场获胜（Up 保留名次对应值但级别不再升），
    /// 队友末游 Up=0 保级；其余情况级别封顶 A。
    /// </summary>
    public static SettleResult SettleRound(IList<int> finishOrder,
        IList<int> teamLevelIdx, int bombCount = 0)
    {
        List<int> f = finishOrder == null
            ? new List<int>() : new List<int>(finishOrder);
        int winTeam = f.Count >= 1 ? f[0] % 2 : 0;
        int partnerRank = 4;
        if (f.Count == 4)
            partnerRank = f.IndexOf((f[0] + 2) % 4) + 1;
        int up = UpgradeForPartnerRank(partnerRank);
        int[] idx = (teamLevelIdx != null && teamLevelIdx.Count == 2)
            ? new[] { teamLevelIdx[0], teamLevelIdx[1] }
            : new[] { 0, 0 };
        bool matchWin = false;
        if (idx[winTeam] >= Levels.Length - 1)
        {
            if (partnerRank != 4) matchWin = true;
            else up = 0;
        }
        if (!matchWin)
            idx[winTeam] = Math.Min(Levels.Length - 1, idx[winTeam] + up);
        int roundLevel = Levels[idx[winTeam]];
        return new SettleResult
        {
            WinTeam = winTeam,
            PartnerRank = partnerRank,
            Up = up,
            DoubleDown = partnerRank == 2,
            MatchWin = matchWin,
            TeamLevelIdx = idx,
            RoundLevel = roundLevel,
            RoundLevelRank = RankText(roundLevel),
            Multiplier = Math.Min(32, (int)Math.Pow(2.0, bombCount)),
        };
    }

    // ---------------------------------------------------------------- 流程辅助

    /// <summary>对家座位。</summary>
    public static int PartnerSeat(int seat)
    {
        return (seat + 2) % 4;
    }

    /// <summary>下家座位（逆时针出牌，下家在右手边）：座位 -1 mod 4。</summary>
    public static int NextSeat(int seat)
    {
        return (seat + 3) % 4;
    }

    /// <summary>上家座位（左手边）：座位 +1 mod 4。</summary>
    public static int PrevSeat(int seat)
    {
        return (seat + 1) % 4;
    }

    public static List<int> AliveSeats(IList<int> finished)
    {
        List<int> outList = new List<int>();
        for (int s = 0; s < 4; s++)
            if (finished == null || !finished.Contains(s)) outList.Add(s);
        return outList;
    }

    /// <summary>逆时针下一个未走完的座位。</summary>
    public static int NextAlive(int seat, IList<int> finished)
    {
        int n = seat;
        // GDScript 为无限循环（四人全走完时不会被调用）；此处加一圈上限兜底，
        // 正常输入（至少一人未走完）结果与 GDScript 完全一致。
        for (int i = 0; i < 4; i++)
        {
            n = (n + 3) % 4;
            if (finished == null || !finished.Contains(n)) return n;
        }
        return n;
    }

    /// <summary>首局先出：红桃 3 所在座位（两张取座位号小者），找不到返回 0。</summary>
    public static int FirstLeaderHearts3(List<List<Card>> hands)
    {
        if (hands == null) return 0;
        for (int seat = 0; seat < hands.Count; seat++)
        {
            foreach (Card c in hands[seat])
                if (c != null && c.Rank == "3" && c.Suit == "♥")
                    return seat;
        }
        return 0;
    }

    /// <summary>本轮全不出后谁领出（接风，v2.1.7）：赢家未走完自己领出；赢家已
    /// 走完由其对家接风领出；对家也走完才取逆时针下家。</summary>
    public static RoundLeaderResult RoundLeader(int lastSeat, IList<int> finished)
    {
        if (finished != null && finished.Contains(lastSeat))
        {
            int partner = (lastSeat + 2) % 4;
            if (!finished.Contains(partner))
                return new RoundLeaderResult { Leader = partner, IsJiefeng = true };
            return new RoundLeaderResult
            {
                Leader = NextAlive(lastSeat, finished), IsJiefeng = false
            };
        }
        return new RoundLeaderResult { Leader = lastSeat, IsJiefeng = false };
    }

    /// <summary>本轮结束所需不出次数：赢家已走完需其余全不出，否则除赢家外全不出。</summary>
    public static int PassesNeeded(int lastSeat, IList<int> finished)
    {
        int active = AliveSeats(finished).Count;
        return (finished != null && finished.Contains(lastSeat)) ? active : active - 1;
    }

    /// <summary>一局是否结束（Swift checkRoundEnd）：3 人走完补末游；一队两人
    /// 先走完（双下）立即结算，剩余名次按座位顺序补齐。
    /// 未结束时 FinishOrder 为入参原样（副本）。</summary>
    public static CheckRoundEndResult CheckRoundEnd(IList<int> finished)
    {
        List<int> f = finished == null
            ? new List<int>() : new List<int>(finished);
        if (f.Count >= 3)
        {
            List<int> rest = AliveSeats(f);
            if (rest.Count > 0) f.Add(rest[0]);
            return new CheckRoundEndResult { Ended = true, FinishOrder = f };
        }
        if (f.Count == 2 && f[0] % 2 == f[1] % 2)
        {
            f.AddRange(AliveSeats(f));
            return new CheckRoundEndResult { Ended = true, FinishOrder = f };
        }
        return new CheckRoundEndResult { Ended = false, FinishOrder = f };
    }

    /// <summary>领出超时自动出最小一手（Swift onCountdownTimeout，v2.1.7）：
    /// 不拆炸弹类整组、不甩炸弹（非炸弹类优先），main 最小、张数少优先；
    /// 手里只剩炸弹类时整组出。</summary>
    public static List<Card> TimeoutLead(IList<Card> hand, object levelRank)
    {
        int level = LevelToInt(levelRank);
        List<ICard> handI = ToInternal(hand);
        List<List<ICard>> hints = HintI(handI, null, level);
        if (hints.Count == 0) return new List<Card>();
        List<HashSet<int>> bombGroups = new List<HashSet<int>>();
        foreach (List<ICard> g in GroupCardsI(handI, level))
        {
            ComboInfo info = ClassifyI(g, level);
            if (info != null && info.IsBomb)
            {
                HashSet<int> ids = new HashSet<int>();
                foreach (ICard c in g) ids.Add(c.Id);
                bombGroups.Add(ids);
            }
        }
        List<List<ICard>> safe = hints.FindAll(cs =>
        {
            HashSet<int> ids = new HashSet<int>();
            foreach (ICard c in cs) ids.Add(c.Id);
            foreach (HashSet<int> group in bombGroups)
            {
                int taken = 0;
                foreach (int id in group)
                    if (ids.Contains(id)) taken++;
                if (taken != 0 && taken != group.Count) return false;
            }
            return true;
        });
        List<List<ICard>> nonBomb = safe.FindAll(cs =>
        {
            ComboInfo info = ClassifyI(cs, level);
            return info == null || !info.IsBomb;
        });
        List<List<ICard>> pool = nonBomb.Count > 0
            ? nonBomb
            : (safe.Count > 0 ? safe : hints);
        List<ICard> best = null;
        int bestMain = 0;
        foreach (List<ICard> cs in pool)
        {
            ComboInfo info = ClassifyI(cs, level);
            int mainRank = info == null ? 0 : info.MainRank;
            if (best == null || mainRank < bestMain
                || (mainRank == bestMain && cs.Count < best.Count))
            {
                best = cs;
                bestMain = mainRank;
            }
        }
        return Origs(OrderedI(best, level));
    }
}
