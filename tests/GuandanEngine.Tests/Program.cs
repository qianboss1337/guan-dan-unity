// 「一起来掼蛋」规则引擎表驱动回归测试（无框架依赖，失败退出码 1）。
// 覆盖：108 发牌 / 牌型判定与比较 / 逢人配 / 炸弹同花顺 /
// 进贡抗贡还贡 / 结算升级 / AI 送单回归（2026-12-24 实机 bug）/
// 随机 fuzz 不变式。跑：dotnet run --project tests/GuandanEngine.Tests
using System;
using System.Collections.Generic;
using System.Linq;

static class Program
{
    static int passed, failed;
    static readonly List<string> failures = new List<string>();

    static void Check(string name, bool ok, string extra = "")
    {
        if (ok) { passed++; }
        else
        {
            failed++;
            failures.Add(name + (extra.Length > 0 ? " | " + extra : ""));
            Console.WriteLine("FAIL " + name + " " + extra);
        }
    }

    static void Eq<T>(string name, T got, T want)
    {
        Check(name, EqualityComparer<T>.Default.Equals(got, want),
            "got=" + got + " want=" + want);
    }

    // 牌面简写："♠3 ♥2 ♣10 ♦K 小王 大王"，空格分隔，id 按序分配
    static List<Card> H(string spec)
    {
        var list = new List<Card>();
        int id = 0;
        foreach (string tok in spec.Split(new[] { ' ' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (tok == "小王" || tok == "大王")
                list.Add(new Card(tok, "", id++));
            else
                list.Add(new Card(tok.Substring(1), tok.Substring(0, 1), id++));
        }
        return list;
    }

    static string Ranks(List<Card> cards)
    {
        return string.Join(",", cards.Select(c =>
            c.Rank == "小王" ? "SJ" : c.Rank == "大王" ? "BJ" :
            GuandanEngine.CardRankInt(c).ToString()));
    }

    static int Main()
    {
        DeckAndDeal();
        ClassifyTable();
        WildCards();
        BeatTable();
        Tribute();
        Settle();
        foreach (string mode in new[] { "time", "rounds" })
        {
            Eq(mode + " 末局输但整场赢", GuandanEngine.MatchWinner(mode, 10, 3, 1), 0);
            Eq(mode + " 交换视角", GuandanEngine.MatchWinner(mode, 3, 10, 0), 1);
            Eq(mode + " 同级末局决胜", GuandanEngine.MatchWinner(mode, 3, 3, 1), 1);
            string reason = GuandanEngine.MatchReason(mode, "A", 3, 30, true);
            Check(mode + " 结束原因", reason.Contains("同级") &&
                reason.Contains(mode == "time" ? "30分钟" : "3局"));
        }
        Eq("过关按本局胜方", GuandanEngine.MatchWinner("pass", 6, 9, 0), 0);
        foreach (string target in new[] { "8", "10", "A", "flip" })
            Check("结束文案 " + target, GuandanEngine.MatchReason("pass", target, 3, 30, false)
                .Contains(target == "flip" ? "翻山" : "过" + target));
        AiBlockSingle();
        AiBlockSameType();
        FeedPartnerSmallest();
        AiLeadBlockFiveSix();
        HintBlockLead();
        HintBreak();
        Fuzz();
        Console.WriteLine("\n{0}/{1} 通过", passed, passed + failed);
        if (failed > 0)
        {
            Console.WriteLine("失败项：");
            foreach (string f in failures) Console.WriteLine("  - " + f);
            return 1;
        }
        return 0;
    }

    // ------------------------------------------------------------ 发牌
    static void DeckAndDeal()
    {
        var deck = GuandanEngine.MakeDeck();
        Eq("牌堆108张", deck.Count, 108);
        Eq("牌堆id唯一", deck.Select(c => c.Id.Value).Distinct().Count(), 108);
        foreach (string suit in GuandanEngine.Suits)
            for (int r = 2; r < 15; r++)
            {
                string rank = GuandanEngine.RankText(r);
                Eq("每花色点数2张 " + suit + rank,
                    deck.Count(c => c.Suit == suit && c.Rank == rank), 2);
            }
        Eq("小王2张", deck.Count(c => c.Rank == "小王"), 2);
        Eq("大王2张", deck.Count(c => c.Rank == "大王"), 2);

        for (int seed = 0; seed < 50; seed++)
        {
            var hands = GuandanEngine.Deal("2", new Random(seed));
            Check("发牌四家各27 seed" + seed,
                hands.Count == 4 && hands.All(h => h.Count == 27));
            var ids = hands.SelectMany(h => h).Select(c => c.Id.Value).ToList();
            Check("发牌108不重不漏 seed" + seed,
                ids.Count == 108 && ids.Distinct().Count() == 108);
        }
        // 同种子可复现、不同种子不同序
        var a = GuandanEngine.ShuffleDeck(GuandanEngine.MakeDeck(), new Random(7));
        var b = GuandanEngine.ShuffleDeck(GuandanEngine.MakeDeck(), new Random(7));
        var c2 = GuandanEngine.ShuffleDeck(GuandanEngine.MakeDeck(), new Random(8));
        Check("洗牌同种子复现",
            a.Select(x => x.Id).SequenceEqual(b.Select(x => x.Id)));
        Check("洗牌异种子不同",
            !a.Select(x => x.Id).SequenceEqual(c2.Select(x => x.Id)));
    }

    // ------------------------------------------------------------ 牌型
    static void ClassifyTable()
    {
        // spec, level, type, mainRank, power
        var rows = new[]
        {
            new object[] { "♠3", "2", "single", 3, 0.0 },
            new object[] { "♠2", "2", "single", 90, 0.0 },   // 级牌强度
            new object[] { "小王", "2", "single", 99, 0.0 },
            new object[] { "大王", "2", "single", 100, 0.0 },
            new object[] { "♠5 ♥5", "2", "pair", 5, 0.0 },
            new object[] { "♠2 ♣2", "2", "pair", 90, 0.0 },
            new object[] { "小王 小王", "2", "pair", 99, 0.0 },
            new object[] { "♠8 ♥8 ♣8", "2", "trio", 8, 0.0 },
            new object[] { "♠8 ♥8 ♣8 ♠3 ♥3", "2", "full", 8, 0.0 },
            new object[] { "♠8 ♥8 ♣8 大王 大王", "2", "full", 8, 0.0 }, // 三带王对
            new object[] { "♠3 ♥4 ♣5 ♦6 ♠7", "2", "straight", 7, 0.0 },
            new object[] { "♠A ♥2 ♣3 ♦4 ♠5", "9", "straight", 5, 0.0 }, // A2345
            new object[] { "♠10 ♥J ♣Q ♦K ♠A", "2", "straight", 14, 0.0 },
            new object[] { "♠2 ♥3 ♣4 ♦5 ♠6", "9", "straight", 6, 0.0 }, // 23456合法(双端一致)
            new object[] { "♠2 ♥2 ♣3 ♦3 ♠4 ♥4", "9", "pairSeq", 4, 0.0 },
            new object[] { "♠3 ♥3 ♣4 ♦4 ♠5 ♥5", "2", "pairSeq", 5, 0.0 },
            new object[] { "♠A ♥A ♣2 ♦2 ♠3 ♥3", "9", "pairSeq", 3, 0.0 }, // AA2233
            new object[] { "♠3 ♥3 ♣3 ♦4 ♠4 ♥4", "2", "trioSeq", 4, 0.0 },
            new object[] { "♠A ♥A ♣A ♦2 ♠2 ♥2", "9", "trioSeq", 2, 0.0 }, // AAA222
            new object[] { "♠8 ♥8 ♣8 ♦8", "2", "bomb", 8, 4.0 },
            new object[] { "♠8 ♥8 ♣8 ♦8 ♠8 ♥8", "2", "bomb", 8, 6.0 },
            new object[] { "♠3 ♠4 ♠5 ♠6 ♠7", "2", "sflush", 7, 5.5 },
            new object[] { "小王 小王 大王 大王", "2", "jokerBomb", 1000, 100.0 },
        };
        foreach (var row in rows)
        {
            var info = GuandanEngine.Classify(H((string)row[0]), row[1]);
            string name = "牌型 " + row[0] + " 级" + row[1];
            Check(name + " 合法", info.Valid);
            Eq(name + " type", info.Type, (string)row[2]);
            Eq(name + " main", info.MainRank, (int)row[3]);
            Eq(name + " power", info.Power, (double)row[4]);
        }
        // 非法牌型
        string[] invalid =
        {
            "♠3 ♥4",                 // 散牌两张
            "小王 大王",              // 王不能成对
            "♠3 ♥3 ♣4",              // 对+散
            "♠3 ♥4 ♣5 ♦6",           // 四张顺
            "♠K ♥K ♣A ♦A ♠2 ♥2",     // 连对跨A
            "♠3 ♥3 ♣4 ♦4",           // 两连对不够
            "♠8 ♥8 ♣8 ♠3",           // 三带一
            "♠8 ♥8 ♣8 ♠3 ♥3 ♣3",     // 三带三非钢板（8与3不连）
            "♠3 ♥3 ♣3 ♦3 ♠4",        // 炸+散
        };
        foreach (string spec in invalid)
            Check("非法 " + spec,
                !GuandanEngine.Classify(H(spec), "9").Valid);
    }

    // ------------------------------------------------------------ 逢人配
    static void WildCards()
    {
        // 级牌2，♥2 为逢人配
        var rows = new[]
        {
            new object[] { "♥2 ♠3", "pair", 3 },
            new object[] { "♥2 ♠5 ♥5", "trio", 5 },
            new object[] { "♥2 ♠8 ♥8 ♣8 ♦8", "bomb", 8 },       // 配成5炸
            new object[] { "♠3 ♥4 ♣5 ♦6 ♥2", "straight", 7 },    // 配7成顺
            new object[] { "♥2 ♠3 ♥3 ♣4 ♦4", "full", 4 },        // 配3成三带二
            new object[] { "♥2 ♥2", "pair", 90 },                // 双逢人配对
        };
        foreach (var row in rows)
        {
            var info = GuandanEngine.Classify(H((string)row[0]), "2");
            Check("逢人配 " + row[0] + " 合法", info.Valid);
            Eq("逢人配 " + row[0] + " type", info.Type, (string)row[1]);
Eq("逢人配 " + row[0] + " main", info.MainRank, (int)row[2]);
        }
        Eq("逢人配配5炸power",
            GuandanEngine.Classify(H("♥2 ♠8 ♥8 ♣8 ♦8"), "2").Power, 5.0);
        Check("逢人配不能配王对",
            !GuandanEngine.Classify(H("♥2 大王"), "2").Valid);
        Check("非红桃级牌不是逢人配",
            !GuandanEngine.IsWild(H("♠2")[0], "2") &&
            GuandanEngine.IsWild(H("♥2")[0], "2"));
        // 逢人配同花顺：♥2 配红桃顺
        var sf = GuandanEngine.Classify(H("♥3 ♥4 ♥5 ♥6 ♥2"), "2");
        Check("逢人配同花顺", sf.Valid && sf.Type == "sflush",
            sf.Type);
    }

    // ------------------------------------------------------------ 比较
    static void BeatTable()
    {
        // a, b, level, a 能否压 b
        var rows = new[]
        {
            new object[] { "♠K ♥K", "♠Q ♥Q", "2", true },
            new object[] { "♠Q ♥Q", "♠K ♥K", "2", false },
            new object[] { "♠K ♥K", "♠K ♣K", "2", false },       // 同大不压
            new object[] { "♠8 ♥8 ♣8", "♠K ♥K", "2", false },    // 异型不压
            new object[] { "♠8 ♥8 ♣8 ♦8", "♠A ♥A", "2", true },  // 炸压对
            new object[] { "♠A ♥A", "♠8 ♥8 ♣8 ♦8", "2", false },
            new object[] { "♠3 ♠4 ♠5 ♠6 ♠7", "♠8 ♥8 ♣8 ♦8 ♠8", "2", true },  // 同花顺>5炸
            new object[] { "♠8 ♥8 ♣8 ♦8 ♠8 ♥8", "♠3 ♠4 ♠5 ♠6 ♠7", "2", true }, // 6炸>同花顺
            new object[] { "小王 小王 大王 大王", "♠8 ♥8 ♣8 ♦8 ♠8 ♥8 ♣8 ♦8 ♠8 ♥8", "2", true },
            new object[] { "♠4 ♥5 ♣6 ♦7 ♠8", "♠3 ♥4 ♣5 ♦6 ♠7", "2", true },
            new object[] { "♠2", "♠A", "2", true },              // 级牌>A
            new object[] { "小王", "♠2", "2", true },
            new object[] { "大王", "小王", "2", true },
            new object[] { "♠9 ♥9 ♣9 ♠3 ♥3", "♠8 ♥8 ♣8 大王 大王", "2", true }, // 三带二比三张
            new object[] { "♠4 ♥4 ♣5 ♦5 ♠6 ♥6", "♠3 ♥3 ♣4 ♦4 ♠5 ♥5", "2", true },
            new object[] { "♠3", "♠4", "2", false },
        };
        foreach (var row in rows)
        {
            bool got = GuandanEngine.CanBeat(
                H((string)row[0]), H((string)row[1]), row[2]);
            Eq("比较 " + row[0] + " vs " + row[1], got, (bool)row[3]);
        }
    }

    // ------------------------------------------------------------ 进贡
    static List<List<Card>> Hands(params string[] specs)
    {
        return specs.Select(H).ToList();
    }

    static void Tribute()
    {
        // 单贡：名次 0,1,2,3，末游3进贡头游0，末游先出
        var hands = Hands(
            "♠3 ♠4 ♠5 ♠6",          // 头游，还贡选最小≤10 = 3
            "♠7 ♠8 ♠9",
            "♠10 ♠J ♠Q",
            "♠3 ♥K ♣9 ♦4");          // 末游，贡最大非逢人配 K
        var plan = GuandanEngine.TributePlan(
            new List<int> { 0, 1, 2, 3 }, hands, "2");
        Check("单贡计划合法", plan.Valid && !plan.DoubleDown && !plan.AntiTribute);
        Eq("单贡进贡者", string.Join(",", plan.Givers), "3");
        Eq("单贡先出末游", plan.Leader, 3);
        Eq("单贡贡牌K", plan.Transfers[0].Gift.Rank, "K");
        Eq("单贡还贡3", plan.Transfers[0].Back.Rank, "3");
        Eq("单贡接收者头游", plan.Transfers[0].Receiver, 0);

        var applied = GuandanEngine.ApplyTribute(
            hands, new List<int> { 0, 1, 2, 3 }, "2");
        Eq("进贡后总张数不变",
            applied.Hands.Sum(h => h.Count), hands.Sum(h => h.Count));
        Check("进贡后头游有K", applied.Hands[0].Any(c => c.Rank == "K"));
        Check("进贡后末游有还贡3且无K",
            applied.Hands[3].Count(c => c.Rank == "3") == 2 &&
            !applied.Hands[3].Any(c => c.Rank == "K"));

        // 逢人配不进贡：末游最大是♥2逢人配时贡次大
        var hands2 = Hands("♠3 ♠4", "♠7", "♠8", "♥2 ♠Q ♣4");
        var plan2 = GuandanEngine.TributePlan(
            new List<int> { 0, 1, 2, 3 }, hands2, "2");
        Eq("逢人配不进贡贡Q", plan2.Transfers[0].Gift.Rank, "Q");

        // 还贡不还王/逢人配，选≤10最小
        var back = GuandanEngine.BackCard(H("大王 ♥2 ♠9 ♣5"), "2");
        Eq("还贡选5", back.Rank, "5");

        // 双下：名次 0,2,1,3，大牌给头游小牌给二游，进大牌者先出
        var hands3 = Hands(
            "♠3 ♠4 ♠5",              // 头游0
            "♠9 ♣6 ♦7",              // 三游1，贡9
            "♠3 ♥4 ♣5",              // 二游2
            "♠K ♣6 ♦7");             // 末游3，贡K（大）
        var plan3 = GuandanEngine.TributePlan(
            new List<int> { 0, 2, 1, 3 }, hands3, "2");
        Check("双下判定", plan3.DoubleDown && !plan3.AntiTribute);
        Eq("双下进贡者末游三游", string.Join(",", plan3.Givers), "3,1");
        Eq("双下大牌给头游", plan3.Transfers[0].Receiver, 0);
        Eq("双下大牌K", plan3.Transfers[0].Gift.Rank, "K");
        Eq("双下小牌给二游", plan3.Transfers[1].Receiver, 2);
        Eq("双下进大牌者先出", plan3.Leader, 3);

        // 抗贡：单贡末游两张大王
        var hands4 = Hands("♠3 ♠4", "♠7", "♠8", "大王 大王 ♣4");
        var plan4 = GuandanEngine.TributePlan(
            new List<int> { 0, 1, 2, 3 }, hands4, "2");
        Check("单贡抗贡", plan4.AntiTribute && plan4.Transfers.Count == 0);
        Eq("抗贡头游先出", plan4.Leader, 0);

        // 双下抗贡：两输家合计两张大王
        var hands5 = Hands("♠3 ♠4", "大王 ♣6", "♠3 ♥4", "大王 ♣7");
        var plan5 = GuandanEngine.TributePlan(
            new List<int> { 0, 2, 1, 3 }, hands5, "2");
        Check("双下合计抗贡", plan5.AntiTribute && plan5.Transfers.Count == 0);

        // 一张大王不抗贡
        var hands6 = Hands("♠3 ♠4", "♠7", "♠8", "大王 ♣4 ♣5");
        Check("一张大王不抗贡",
            !GuandanEngine.IsAntiTribute(new List<int> { 0, 1, 2, 3 }, hands6));
    }

    // ------------------------------------------------------------ 结算
    static void Settle()
    {
        // 队友第2升3双扣
        var r = GuandanEngine.SettleRound(
            new List<int> { 0, 2, 1, 3 }, new List<int> { 0, 0 }, 0);
        Eq("双扣升3", r.Up, 3);
        Check("双扣标记", r.DoubleDown);
        Eq("双扣后级别5", r.RoundLevel, 5);
        // 队友第3升2
        r = GuandanEngine.SettleRound(
            new List<int> { 0, 1, 2, 3 }, new List<int> { 0, 0 }, 0);
        Eq("队友三游升2", r.Up, 2);
        Eq("升2后级别4", r.RoundLevel, 4);
        // 队友末游升1
        r = GuandanEngine.SettleRound(
            new List<int> { 0, 1, 3, 2 }, new List<int> { 0, 0 }, 0);
        Eq("队友末游升1", r.Up, 1);
        Eq("升1后级别3", r.RoundLevel, 3);
        // 打A队友非末游整场胜
        r = GuandanEngine.SettleRound(
            new List<int> { 0, 1, 2, 3 }, new List<int> { 12, 5 }, 0);
        Check("打A过A获胜", r.MatchWin);
        // 打A队友末游保级
        r = GuandanEngine.SettleRound(
            new List<int> { 0, 1, 3, 2 }, new List<int> { 12, 5 }, 0);
        Check("打A末游不胜", !r.MatchWin);
        Eq("打A末游升0", r.Up, 0);
        Eq("打A保级仍A", r.RoundLevel, 14);
        // 级别封顶A（打K双扣升3封顶）
        r = GuandanEngine.SettleRound(
            new List<int> { 1, 3, 0, 2 }, new List<int> { 0, 11 }, 0);
        Eq("封顶A", r.RoundLevel, 14);
        Eq("胜队判定", r.WinTeam, 1);
        // 炸弹倍数
        Eq("倍数0炸", GuandanEngine.SettleRound(
            new List<int> { 0, 2, 1, 3 }, new List<int> { 0, 0 }, 0).Multiplier, 1);
        Eq("倍数3炸", GuandanEngine.SettleRound(
            new List<int> { 0, 2, 1, 3 }, new List<int> { 0, 0 }, 3).Multiplier, 8);
        Eq("倍数封顶32", GuandanEngine.SettleRound(
            new List<int> { 0, 2, 1, 3 }, new List<int> { 0, 0 }, 10).Multiplier, 32);
        // 一局结束判定
        Check("双下立即结束",
            GuandanEngine.CheckRoundEnd(new List<int> { 0, 2 }).Ended);
        Check("三人走完结束",
            GuandanEngine.CheckRoundEnd(new List<int> { 0, 1, 3 }).Ended);
        Check("两人异队未结束",
            !GuandanEngine.CheckRoundEnd(new List<int> { 0, 1 }).Ended);
    }

    // ------------------------------------------------------------ AI 送单回归
    // 2026-12-24 Hayden 实机：他剩1张，上家AI送单张给他打走完。
    // 用例与服务端 test_ai_block_single.py 同口径。
    static AiContext Ctx(int partner, int oppMin, int next,
        int seat, int? lastSeat, int[] remaining, bool strong = false)
    {
        return new AiContext
        {
            PartnerRemaining = partner,
            OpponentMinRemaining = oppMin,
            NextOpponentRemaining = next,
            Seat = seat,
            LastSeat = lastSeat,
            RemainingCounts = remaining.ToList(),
            Strong = strong,
        };
    }

    static void AiBlockSingle()
    {
        var lead = Ctx(10, 1, 1, 1, null, new[] { 1, 7, 10, 9 });
        var follow = Ctx(10, 1, 1, 1, 2, new[] { 1, 5, 10, 9 });
        var prev3 = GuandanEngine.Classify(H("♠3"), "2");

        var r = GuandanEngine.Decide(H("♠3 ♠5 ♠7 ♠8 ♥8 ♣8 ♦8"), null, "2", lead).Cards;
        Eq("领出散单+炸弹拆对封堵", Ranks(r), "8,8");
        r = GuandanEngine.FindLead(H("♠3 ♠5 ♠7 ♠8 ♥8 ♣8 ♦8"), "2", 10, 1);
        Eq("FindLead下家剩1不送单", Ranks(r), "8,8");

        r = GuandanEngine.Decide(H("♠3 ♠5 ♠7 ♠9 ♠K ♠A"), null, "2", lead).Cards;
        Eq("只有单张领最大", Ranks(r), "14");

        r = GuandanEngine.Decide(H("♠5 ♠9 ♠K ♠4 ♠6"), prev3, "2", follow).Cards;
        Eq("跟单张用最大单封堵", Ranks(r), "13");
        r = GuandanEngine.FindFollow(H("♠5 ♠9 ♠K ♠4 ♠6"), prev3, "2", follow);
        Eq("FindFollow最大单封堵", Ranks(r), "13");

        r = GuandanEngine.Decide(H("♠4 ♠8 ♥8 ♣8 ♦8 ♠6"), prev3, "2", follow).Cards;
        Eq("跟单张有炸弹封堵", Ranks(r), "8,8,8,8");

        var ctxPartnerLed = Ctx(10, 1, 1, 1, 3, new[] { 1, 5, 9, 10 });
        r = GuandanEngine.Decide(H("♠5 ♠9 ♠K ♠4 ♠6"), prev3, "2", ctxPartnerLed).Cards;
        Eq("队友小单也封堵不让", Ranks(r), "13");

        var ctxFeed = Ctx(1, 5, 5, 1, null, new[] { 5, 7, 9, 1 });
        r = GuandanEngine.Decide(H("♠3 ♠5 ♥5 ♠7 ♠9 ♠J ♠K"), null, "2", ctxFeed).Cards;
        Eq("队友剩1照常送单", Ranks(r), "3");

        var ctxBoth = Ctx(1, 1, 1, 1, null, new[] { 1, 7, 9, 1 });
        r = GuandanEngine.Decide(H("♠3 ♠5 ♥5 ♠7 ♠9 ♠J ♠K"), null, "2", ctxBoth).Cards;
        Check("队友下家都剩1不送单", r.Count != 1, Ranks(r));

        var ctxCalm = Ctx(10, 9, 9, 1, 2, new[] { 9, 5, 10, 9 });
        r = GuandanEngine.Decide(H("♠5 ♠9 ♠K ♠4 ♠6"), prev3, "2", ctxCalm).Cards;
        Eq("不告急跟牌最小管", Ranks(r), "4");

        var ctxStrong = Ctx(10, 1, 1, 1, null, new[] { 1, 7, 10, 9 }, strong: true);
        r = GuandanEngine.Decide(H("♠3 ♠5 ♠7 ♠8 ♥8 ♣8 ♦8"), null, "2", ctxStrong).Cards;
        Check("托管强档不送单", r.Count != 1, Ranks(r));
    }

    // ------------------------------------------------------------ AI 同型封堵回归
    // 下家剩余张数=桌面张数时可能同型一手走完（剩2对子/3三张/
    // 5顺子等），旧口径只封堵剩1单张，跟牌用最小同型、队友
    // 正赢直接不出，都会把下家送走。seat=1：下家对手 seat0、
    // 队友 seat3、上家对手 seat2。
    static void AiBlockSameType()
    {
        var prevPair3 = GuandanEngine.Classify(H("♠3 ♥3"), "2");
        var prevTrio3 = GuandanEngine.Classify(H("♠3 ♥3 ♣3"), "2");
        var handPair = H("♠4 ♥4 ♠K ♥K ♠6 ♠8 ♠10");

        var r = GuandanEngine.Decide(handPair, prevPair3, "2",
            Ctx(10, 2, 2, 1, 2, new[] { 2, 7, 10, 10 })).Cards;
        Eq("跟对子下家剩2用最大对封堵", Ranks(r), "13,13");
        r = GuandanEngine.FindFollow(handPair, prevPair3, "2",
            Ctx(10, 2, 2, 1, 2, new[] { 2, 7, 10, 10 }));
        Eq("FindFollow跟对子下家剩2封堵", Ranks(r), "13,13");

        // 队友正赢（队友领对3、剩5）也不能让，下家对子走完
        r = GuandanEngine.Decide(handPair, prevPair3, "2",
            Ctx(5, 2, 2, 1, 3, new[] { 2, 7, 10, 5 })).Cards;
        Eq("队友正赢对子下家剩2照样封堵", Ranks(r), "13,13");

        r = GuandanEngine.Decide(H("♠4 ♥4 ♣4 ♠K ♥K ♣K ♠6 ♠8"),
            prevTrio3, "2",
            Ctx(10, 3, 3, 1, 2, new[] { 3, 8, 10, 10 })).Cards;
        Eq("跟三张下家剩3用最大三张封堵", Ranks(r), "13,13,13");

        // 队友正赢三张、下家剩3、无大三张：最小炸弹封死
        r = GuandanEngine.Decide(H("♠4 ♥4 ♣4 ♠8 ♥8 ♣8 ♦8 ♠6 ♠9"),
            prevTrio3, "2",
            Ctx(5, 3, 3, 1, 3, new[] { 3, 9, 10, 5 })).Cards;
        Eq("队友正赢三张下家剩3炸弹封堵", Ranks(r), "8,8,8,8");

        // 最大同型已封死（级牌对）不交炸弹
        r = GuandanEngine.Decide(H("♠4 ♥4 ♠2 ♣2 ♠8 ♥8 ♣8 ♦8 ♠6 ♠9"),
            prevPair3, "2",
            Ctx(10, 2, 2, 1, 2, new[] { 2, 10, 10, 10 })).Cards;
        Eq("级牌对封死不交炸弹", Ranks(r), "2,2");

        // 最大对子要拆三张拼、无炸弹：拆组大对封堵，
        // 前瞻池不能选回不拆组的小对
        r = GuandanEngine.Decide(H("♠K ♥K ♣K ♠4 ♥4 ♠6 ♠8 ♠10"),
            prevPair3, "2",
            Ctx(10, 2, 2, 1, 2, new[] { 2, 8, 10, 10 })).Cards;
        Eq("拆三张大对封堵不选回小对", Ranks(r), "13,13");

        // 五张同型：跟顺子下家剩5用最大顺子封堵
        var prevStraight = GuandanEngine.Classify(
            H("♠3 ♥4 ♣5 ♦6 ♠7"), "2");
        r = GuandanEngine.Decide(
            H("♠4 ♥5 ♣6 ♦7 ♠8 ♠10 ♥J ♣Q ♦K ♠A ♠9"),
            prevStraight, "2",
            Ctx(10, 5, 5, 1, 2, new[] { 5, 11, 10, 10 })).Cards;
        Eq("跟顺子下家剩5用最大顺子封堵", Ranks(r), "10,11,12,13,14");

        // 五张同型：跟三带二下家剩5用最大三带二封堵
        var prevFull = GuandanEngine.Classify(H("♠3 ♥3 ♣3 ♠4 ♥4"), "2");
        r = GuandanEngine.Decide(
            H("♠5 ♥5 ♣5 ♠6 ♥6 ♠K ♥K ♣K ♠Q ♥Q ♠7 ♠8"),
            prevFull, "2",
            Ctx(10, 5, 5, 1, 2, new[] { 5, 12, 10, 10 })).Cards;
        Check("跟三带二下家剩5用最大三带二封堵",
            GuandanEngine.Classify(r, "2").Type == "full"
            && GuandanEngine.Classify(r, "2").MainRank == 13,
            Ranks(r));

        // 六张同型：跟连对下家剩6用最大连对封堵
        var prevPairSeq = GuandanEngine.Classify(
            H("♠3 ♥3 ♠4 ♥4 ♠5 ♥5"), "2");
        r = GuandanEngine.Decide(
            H("♠6 ♣6 ♥7 ♦7 ♠8 ♣8 ♥9 ♦9 ♠10 ♣10 ♥J ♦J ♠3"),
            prevPairSeq, "2",
            Ctx(10, 6, 6, 1, 2, new[] { 6, 13, 10, 10 })).Cards;
        Eq("跟连对下家剩6用最大连对封堵", Ranks(r),
            "9,9,10,10,11,11");

        // 对照：不告急照常最小管、队友正赢照常不出
        r = GuandanEngine.Decide(handPair, prevPair3, "2",
            Ctx(10, 9, 9, 1, 2, new[] { 9, 7, 10, 10 })).Cards;
        Eq("不告急跟对子最小管", Ranks(r), "4,4");
        r = GuandanEngine.Decide(handPair, prevPair3, "2",
            Ctx(5, 9, 9, 1, 3, new[] { 9, 7, 10, 5 })).Cards;
        Eq("不告急队友正赢不出", r.Count, 0);

        // 领出不送同型：对手剩3不领小三张
        r = GuandanEngine.Decide(H("♠4 ♥4 ♣4 ♠6 ♠8 ♥8 ♣8 ♦8"),
            null, "2", Ctx(10, 3, 3, 1, null, new[] { 3, 8, 10, 10 })).Cards;
        Eq("领出对手剩3不领小三张", Ranks(r), "6");
    }

    // ------------------------------------------------------------ 送队友最小单回归
    // 旧口径按拆损选送单：拆对子的小单罚分高于散牌大单，
    // 会送 A/7 不送 3，队友剩1多半管不上。点数最小优先。
    static void FeedPartnerSmallest()
    {
        var hand = H("♠3 ♥3 ♠A ♠7 ♥7 ♣7 ♠9 ♥9 ♣9");
        var r = GuandanEngine.Decide(hand, null, "2",
            Ctx(1, 5, 5, 1, null, new[] { 5, 8, 9, 1 })).Cards;
        Eq("送队友剩1送3不送A", Ranks(r), "3");
        r = GuandanEngine.FindLead(hand, "2", 1, 5);
        Eq("FindLead送队友送3不送A", Ranks(r), "3");

        var advice = GuandanEngine.HintAdvice(hand, null, "2",
            Ctx(1, 5, 5, 1, null, new[] { 5, 8, 9, 1 }));
        Check("提示送队友首选3",
            advice.Combos.Count > 0 && Ranks(advice.Combos[0]) == "3",
            advice.Combos.Count > 0 ? Ranks(advice.Combos[0]) : "无组合");

        // 队友剩3抢先手档（有炸弹控制）同样送最小单
        r = GuandanEngine.Decide(H("♠3 ♥3 ♠10 ♠8 ♥8 ♣8 ♦8 ♠6 ♠9"),
            null, "2", Ctx(3, 9, 9, 1, null, new[] { 9, 9, 10, 3 })).Cards;
        Eq("送队友剩3抢先手送最小单", Ranks(r), "3");
    }

    // ------------------------------------------------------------ AI 领出封堵剩5/6回归
    // 对手剩 5 张领小三带二/小顺子、剩 6 张领小连对/小钢板，
    // 对手同型一手走完。旧口径只有剩 1/2/3 有领出过滤，
    // 剩 5/6 只有局势罚分（1800/1500）抵不过 LeadScore
    // 牌型偏好差约 40000，照样首领小同型把对手送走。
    // seat=1：下家对手 seat0、队友 seat3、上家对手 seat2。
    static void AiLeadBlockFiveSix()
    {
        var handFull = H("♠4 ♥4 ♣4 ♠3 ♥3 ♠6 ♠9 ♠J");
        var r = GuandanEngine.Decide(handFull, null, "2",
            Ctx(10, 5, 5, 1, null, new[] { 5, 8, 10, 10 })).Cards;
        Eq("领出对手剩5不领小三带二", Ranks(r), "4,4,4");
        r = GuandanEngine.FindLead(handFull, "2", 10, 5);
        Eq("FindLead对手剩5不领小三带二", Ranks(r), "4,4,4");
        r = GuandanEngine.Decide(handFull, null, "2",
            Ctx(10, 5, 5, 1, null, new[] { 5, 8, 10, 10 },
                strong: true)).Cards;
        Check("托管强档对手剩5不领小三带二",
            GuandanEngine.Classify(r, "2").Type != "full",
            Ranks(r));

        r = GuandanEngine.Decide(H("♠3 ♥4 ♣5 ♦6 ♠7 ♠9 ♠J ♠Q"),
            null, "2", Ctx(10, 5, 5, 1, null,
                new[] { 5, 8, 10, 10 })).Cards;
        Eq("领出对手剩5不领小顺子", Ranks(r), "9");

        r = GuandanEngine.Decide(H("♠3 ♥3 ♠4 ♥4 ♠5 ♥5 ♠8 ♠10"),
            null, "2", Ctx(10, 6, 6, 1, null,
                new[] { 6, 8, 10, 10 })).Cards;
        Eq("领出对手剩6不领小连对", Ranks(r), "8");

        // 对手剩 6 有三带二可选时领三带二，不领钢板解释
        r = GuandanEngine.Decide(H("♠3 ♥3 ♣3 ♠4 ♥4 ♣4 ♠8 ♠10"),
            null, "2", Ctx(10, 6, 6, 1, null,
                new[] { 6, 8, 10, 10 })).Cards;
        Eq("领出对手剩6领三带二不领小钢板", Ranks(r), "3,3,3,4,4");

        // 大组合（main≥12）对手同型多半管不住，照常领
        r = GuandanEngine.Decide(H("♠K ♥K ♣K ♠3 ♥3 ♠6 ♠9 ♠J"),
            null, "2", Ctx(10, 5, 5, 1, null,
                new[] { 5, 8, 10, 10 })).Cards;
        Eq("领出对手剩5大三带二照常领", Ranks(r), "13,13,13,3,3");

        // 对照：对手不告急照常领小三带二
        r = GuandanEngine.Decide(handFull, null, "2",
            Ctx(10, 9, 9, 1, null, new[] { 9, 8, 10, 10 })).Cards;
        Eq("不告急照常领小三带二", Ranks(r), "4,4,4,3,3");

        // 一手走完优先于封堵
        r = GuandanEngine.Decide(H("♠4 ♥4 ♣4 ♠3 ♥3"), null, "2",
            Ctx(10, 5, 5, 1, null, new[] { 5, 5, 10, 10 })).Cards;
        Eq("对手剩5一手走完优先", Ranks(r), "4,4,4,3,3");

        // 只剩小三带二+炸弹：领拆出的三张，不送同型不浪费炸弹
        r = GuandanEngine.Decide(H("♠4 ♥4 ♣4 ♠3 ♥3 ♠8 ♥8 ♣8 ♦8"),
            null, "2", Ctx(10, 5, 5, 1, null,
                new[] { 5, 9, 10, 10 })).Cards;
        Eq("对手剩5只有小三带二炸弹领三张", Ranks(r), "4,4,4");

        // 提示同口径：首选安全牌、危险同型垫底轮换、文案
        var advice = GuandanEngine.HintAdvice(handFull, null, "2",
            Ctx(10, 5, 5, 1, null, new[] { 5, 8, 10, 10 }));
        Check("提示领出对手剩5不首选小三带二",
            advice.Combos.Count > 0
            && Ranks(advice.Combos[0]) == "6"
            && advice.Combos.Any(c =>
                GuandanEngine.Classify(c, "2").Type == "full"),
            advice.Combos.Count > 0
                ? string.Join(" | ", advice.Combos.Select(Ranks))
                : "无组合");
        Check("提示领出对手剩5文案",
            advice.Note.Contains("小三带二"), advice.Note);
        advice = GuandanEngine.HintAdvice(
            H("♠3 ♥3 ♠4 ♥4 ♠5 ♥5 ♠8 ♠10"), null, "2",
            Ctx(10, 6, 6, 1, null, new[] { 6, 8, 10, 10 }));
        Check("提示领出对手剩6不首选小连对",
            advice.Combos.Count > 0
            && Ranks(advice.Combos[0]) == "8"
            && advice.Note.Contains("小连对"),
            (advice.Combos.Count > 0
                ? Ranks(advice.Combos[0]) : "无组合")
            + advice.Note);
    }

    // ------------------------------------------------------------ 提示封堵/领出回归
    static void HintBlockLead()
    {
        var prevPair3 = GuandanEngine.Classify(H("♠3 ♥3"), "2");
        var prevTrio3 = GuandanEngine.Classify(H("♠3 ♥3 ♣3"), "2");
        var prevSingle3 = GuandanEngine.Classify(H("♠3"), "2");

        // 跟对子下家剩2：首选封堵（有炸弹用最小炸弹封死），
        // 不首选小对，炸弹在备选里
        var advice = GuandanEngine.HintAdvice(
            H("♠4 ♥4 ♠K ♥K ♠8 ♥8 ♣8 ♦8 ♠6 ♠10"), prevPair3, "2",
            Ctx(10, 2, 2, 1, 2, new[] { 2, 10, 10, 10 }));
        Check("提示跟对子下家剩2首选封堵",
            advice.Combos.Count > 0
            && Ranks(advice.Combos[0]) == "8,8,8,8",
            advice.Combos.Count > 0 ? Ranks(advice.Combos[0]) : "无组合");
        Check("提示跟对子封堵文案", advice.Note.Contains("封堵"),
            advice.Note);

        // 队友正赢对子下家剩2：不建议不出，首选最大对封堵
        advice = GuandanEngine.HintAdvice(
            H("♠4 ♥4 ♠K ♥K ♠6 ♠8 ♠10"), prevPair3, "2",
            Ctx(5, 2, 2, 1, 3, new[] { 2, 7, 10, 5 }));
        Check("提示队友正赢对子下家剩2封堵",
            advice.Combos.Count > 0
            && Ranks(advice.Combos[0]) == "13,13"
            && advice.PassAdvice.Length == 0,
            (advice.Combos.Count > 0 ? Ranks(advice.Combos[0]) : "无组合")
            + advice.PassAdvice);

        // 跟三张下家剩3：炸弹进备选且首选封堵
        advice = GuandanEngine.HintAdvice(
            H("♠4 ♥4 ♣4 ♠8 ♥8 ♣8 ♦8 ♠6 ♠9 ♠10"), prevTrio3, "2",
            Ctx(10, 3, 3, 1, 2, new[] { 3, 10, 10, 10 }));
        Check("提示跟三张下家剩3炸弹封堵",
            advice.Combos.Count > 0
            && Ranks(advice.Combos[0]) == "8,8,8,8"
            && advice.Combos.Any(c =>
                GuandanEngine.Classify(c, "2").IsBomb),
            advice.Combos.Count > 0 ? Ranks(advice.Combos[0]) : "无组合");

        // 队友正赢单张下家剩1：不建议不出，首选最大单封堵
        advice = GuandanEngine.HintAdvice(
            H("♠4 ♠K ♠6 ♠8 ♠10"), prevSingle3, "2",
            Ctx(5, 1, 1, 1, 3, new[] { 1, 5, 10, 5 }));
        Check("提示队友正赢单张下家剩1封堵",
            advice.Combos.Count > 0
            && Ranks(advice.Combos[0]) == "13"
            && advice.PassAdvice.Length == 0,
            (advice.Combos.Count > 0 ? Ranks(advice.Combos[0]) : "无组合")
            + advice.PassAdvice);

        // 领出对手剩2：不首选小对子，整组炸弹进备选
        advice = GuandanEngine.HintAdvice(
            H("♠4 ♥4 ♠6 ♠9 ♠J ♠8 ♥8 ♣8 ♦8"), null, "2",
            Ctx(10, 2, 2, 1, null, new[] { 2, 8, 10, 10 }));
        Check("提示领出对手剩2不首选小对",
            advice.Combos.Count > 0
            && GuandanEngine.Classify(advice.Combos[0], "2").Type
                != "pair",
            advice.Combos.Count > 0 ? Ranks(advice.Combos[0]) : "无组合");
        Check("提示领出对手剩2炸弹进备选",
            advice.Combos.Any(c =>
                GuandanEngine.Classify(c, "2").IsBomb),
            string.Join(" | ", advice.Combos.Select(Ranks)));
        Check("提示领出对手剩2文案", advice.Note.Contains("小对子"),
            advice.Note);

        // 领出对手剩2只有小对+炸弹：小对垫底、炸弹在备选
        advice = GuandanEngine.HintAdvice(
            H("♠4 ♥4 ♠8 ♥8 ♣8 ♦8"), null, "2",
            Ctx(10, 2, 2, 1, null, new[] { 2, 6, 10, 10 }));
        Check("提示领出只有小对炸弹小对垫底",
            advice.Combos.Count > 0
            && Ranks(advice.Combos[advice.Combos.Count - 1]) == "4,4"
            && advice.Combos.Any(c =>
                GuandanEngine.Classify(c, "2").IsBomb),
            string.Join(" | ", advice.Combos.Select(Ranks)));

        // 领出对手剩1只有散单+炸弹：首选炸弹封堵不送单
        advice = GuandanEngine.HintAdvice(
            H("♠4 ♠6 ♠9 ♠8 ♥8 ♣8 ♦8"), null, "2",
            Ctx(10, 1, 1, 1, null, new[] { 1, 7, 10, 10 }));
        Check("提示领出对手剩1炸弹封堵",
            advice.Combos.Count > 0
            && Ranks(advice.Combos[0]) == "8,8,8,8",
            advice.Combos.Count > 0 ? Ranks(advice.Combos[0]) : "无组合");

        // 领出对手剩3：不首选小三张，炸弹进备选
        advice = GuandanEngine.HintAdvice(
            H("♠4 ♥4 ♣4 ♠6 ♠9 ♠8 ♥8 ♣8 ♦8"), null, "2",
            Ctx(10, 3, 3, 1, null, new[] { 3, 9, 10, 10 }));
        Check("提示领出对手剩3不首选小三张",
            advice.Combos.Count > 0
            && GuandanEngine.Classify(advice.Combos[0], "2").Type
                != "trio"
            && advice.Combos.Any(c =>
                GuandanEngine.Classify(c, "2").IsBomb),
            advice.Combos.Count > 0 ? Ranks(advice.Combos[0]) : "无组合");
    }

    // 提示拆组合回归（2026-12-27 实机截图）：跟顺子只能拆三列
    // 三带二拼顺子时不该首选，建议不出、整组炸弹备选。
    static void HintBreak()
    {
        var hand = H("♠5 ♥5 ♣5 ♦5 ♠5 ♠4 ♥4 ♣4 ♦Q ♠Q " +
            "♥9 ♣9 ♦9 ♠J ♥J ♣6 ♦6 ♠6 ♥10 ♣10 " +
            "♦A 小王 ♠2 ♠8 ♣7 ♦3");
        var prev = GuandanEngine.Classify(H("♠3 ♥4 ♣5 ♦6 ♠7"), "2");
        var advice = GuandanEngine.HintAdvice(hand, prev, "2");
        Check("跟顺子拆三列三带二不首选顺子",
            advice.Combos.Count == 0
            || GuandanEngine.Classify(advice.Combos[0], "2").Type != "straight",
            advice.Combos.Count > 0 ? Ranks(advice.Combos[0]) : "无组合");
        Check("跟顺子拆组合建议不出",
            advice.PassAdvice.Contains("不出")
            || advice.Note.Contains("不出"),
            advice.PassAdvice + advice.Note);
        // 领出同样不拆三带二拼顺子：首选应为整组三带二/散牌
        var lead = GuandanEngine.HintAdvice(hand, null, "2");
        Check("领出不拆三带二拼顺子",
            lead.Combos.Count > 0
            && GuandanEngine.Classify(lead.Combos[0], "2").Type != "straight",
            lead.Combos.Count > 0 ? Ranks(lead.Combos[0]) : "无组合");
    }

    // ------------------------------------------------------------ fuzz
    static void Fuzz()
    {
        var rng = new Random(20261227);
        int trials = 0, bad = 0;
        string[] levels = { "2", "5", "10", "A" };
        for (int t = 0; t < 300; t++)
        {
            var deck = GuandanEngine.ShuffleDeck(
                GuandanEngine.MakeDeck(), rng);
            int n = rng.Next(2, 28);
            var hand = deck.Take(n).ToList();
            string level = levels[rng.Next(levels.Length)];

            // 领出：结果合法、是手牌子集、不重复
            var ctx = Ctx(rng.Next(3, 21), 1, 1, 1, null,
                new[] { 1, n, 10, 9 });
            var r = GuandanEngine.Decide(hand, null, level, ctx).Cards;
            trials++;
            if (!IsLegalSubset(hand, r, level)) bad++;

            // 跟单张：不出或能压
            int prevRank = new[] { 3, 5, 8, 11 }[rng.Next(4)];
            var prev = GuandanEngine.Classify(
                H("♠" + GuandanEngine.RankText(prevRank)), level);
            var ctx2 = Ctx(rng.Next(3, 21), 1, 1, 1, 2,
                new[] { 1, n, 10, 9 });
            r = GuandanEngine.Decide(hand, prev, level, ctx2).Cards;
            trials++;
            if (r.Count > 0 && (!IsLegalSubset(hand, r, level) ||
                !GuandanEngine.CanBeat(r, prev, level))) bad++;

            // GenCombos 全部合法子集
            foreach (var combo in GuandanEngine.GenCombos(hand, level))
            {
                trials++;
                if (!IsLegalSubset(hand, combo, level)) bad++;
            }
        }
        Check("fuzz不变式 " + trials + "次", bad == 0, "违规" + bad);
        Console.WriteLine("fuzz trials=" + trials + " bad=" + bad);
    }

    static bool IsLegalSubset(List<Card> hand, List<Card> play, string level)
    {
        if (play.Count == 0) return false;
        var handIds = new HashSet<int>(hand.Select(c => c.Id.Value));
        var playIds = play.Select(c => c.Id.Value).ToList();
        if (playIds.Distinct().Count() != playIds.Count) return false;
        if (!playIds.All(handIds.Contains)) return false;
        return GuandanEngine.Classify(play, level).Valid;
    }
}
