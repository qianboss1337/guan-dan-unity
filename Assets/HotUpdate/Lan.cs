// 「一起来掼蛋」局域网联机（Unity 版），逐项移植 Godot 版 lan.gd
// （1047 行）。协议与正式版/Godot 版完全相同（TCP + 每行一个 JSON，
// 端口 39127 起顺延 50 个），Unity 版可与正式版/Godot 版同房混打：
//  · 房主权威、客人发意图、按收件人快照、5 秒心跳 20 秒判死、
//    token 重连；附近房间自动发现（UDP 39177：加入页子网单播扫描
//   + 广播，房主应答房间号/昵称/人数，点加入或输 6 位房间号
//   按号匹配发现结果直连；邀请链接带房主地址，粘贴可加入）。
//  · 建房后 4 个空座（房主占 0 号座），不自动 AI 补位：每座旁手动
//    「+ AI」添加/移除，座位满才能开始；真人可点准备（房主不强制
//    全员准备）。联机固定完整对局（升级打 A），mode 恒 "full"。
//  · 本类只管传输与房间状态，游戏逻辑通过 IGuandanNetGame 回调进
//    主逻辑（对应 lan.gd 里 game._net_* 一组回调）。
//  · 含联机自测：本机建房 + 3 个虚拟客户端回环打一局（RunSelfTest）。
//
// 用法（主逻辑集成时）：
//   var lan = gameObject.AddComponent<GuandanLan>();
//   lan.Setup(this); // this 实现 IGuandanNetGame
//   lan.Nickname = "小明"; lan.CreateRoom(); lan.HostAddAi(1); ...
//   lan.JoinNearbyByCode("343767"); lan.ToggleReady();
//   lan.GuestSendPlay(ids); lan.GuestSendPass(); lan.LeaveRoom();
// 在线联机为服务器权威：连 /ws/game/<房间号>，所有人走 guest
// 流程，房主管理动作发上行（start/addAi/kick/settings 等），
// 房主身份看服务器下发的 hostSeat。局域网仍房主权威不动。

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
#if !UNITY_WEBGL
using System.Net.WebSockets;
#endif
using UnityEngine;
using UnityEngine.Networking;

/// <summary>主逻辑需实现的联机回调（对应 lan.gd 的 game._net_*）。</summary>
public interface IGuandanNetGame
{
    /// <summary>房主开局：names/avatars 为真人座位，aiNames/aiAvatars
    /// 为房主手动添加的 AI 座位（键均为座位号）。</summary>
    void NetHostStart(string mode, Dictionary<int, string> names,
        Dictionary<int, string> avatars, bool selftest,
        Dictionary<int, string> aiNames, Dictionary<int, string> aiAvatars);
    /// <summary>客人出牌意图，返回错误文案（""=成功）。</summary>
    // intentType: 歧义牌型意图（"trioSeq" 钢板 / "pairSeq" 连对，
    // 空=默认判定）；旧客户端不带时传空，房主按旧逻辑兼容。
    string NetRemotePlay(int seat, List<int> cardIds,
        string intentType = "");
    /// <summary>客人不出意图，返回错误文案（""=成功）。</summary>
    string NetRemotePass(int seat);
    void NetSetTrustee(int seat, bool on);
    void NetSeatDisconnected(int seat);
    void NetSeatReconnected(int seat);
    /// <summary>按收件人生成快照（只含该座位可见信息）。</summary>
    Dictionary<string, object> NetMakeSnapshot(int seat, List<int> onlineSeats);
    void NetApplySnapshot(Dictionary<string, object> snap);
    /// <summary>客人侧房间结束回首页。</summary>
    void NetRoomEnded(string text);
    /// <summary>房主结束本局、全员返回房间大厅（房间不解散）。</summary>
    void NetReturnToRoom(string text);
    /// <summary>大厅状态变化，刷新 UI。</summary>
    void NetLobbyChanged();
    /// <summary>快捷表情/短语（seat 主机坐标，观战 seat=-2；
    /// emoteId 为 EmoteTexts 下标 0..11，旧端不带时 -1，
    /// 接收方按 text 反查）。</summary>
    void NetEmote(int seat, string name, string text, bool spectator,
        int emoteId);
    /// <summary>播报栏文案（断线重连/操作被拒提示写这里）。</summary>
    string Broadcast { get; set; }
    /// <summary>四家当前手牌张数（自测张数同步检查用）。</summary>
    List<int> HandCounts { get; }
    /// <summary>自测：房主托管 AI 代打。</summary>
    void NetSelftestHostTrustee();
    /// <summary>自测结束（通过与否看 GuandanLan.SelftestLines）。</summary>
    void NetSelftestDone();
    /// <summary>自测加速开关（动画/思考时间压缩）。</summary>
    bool NetSelftestFast { get; set; }
}

/// <summary>大厅座位信息（主机坐标）。Kind: human/ai/empty。</summary>
public class NetSeatInfo
{
    public int Seat;
    public string Nickname = "";
    public string Avatar = "";
    public bool Human;
    public bool Ready;
    public bool Online;
    public string Kind = "empty";

    public Dictionary<string, object> ToDict()
    {
        return new Dictionary<string, object>
        {
            { "seat", Seat }, { "nickname", Nickname }, { "avatar", Avatar },
            { "human", Human }, { "ready", Ready }, { "online", Online },
            { "kind", Kind },
        };
    }

    public static NetSeatInfo FromDict(Dictionary<string, object> d)
    {
        var info = new NetSeatInfo
        {
            Seat = GuandanJson.GetInt(d, "seat", -1),
            Nickname = GuandanJson.GetString(d, "nickname", ""),
            Avatar = GuandanJson.GetString(d, "avatar", ""),
            Human = GuandanJson.GetBool(d, "human", false),
            Ready = GuandanJson.GetBool(d, "ready", false),
            Online = GuandanJson.GetBool(d, "online", false),
        };
        info.Kind = GuandanJson.GetString(d, "kind",
            info.Human ? "human" : "ai");
        return info;
    }

    public static NetSeatInfo Empty(int seat)
    {
        return new NetSeatInfo { Seat = seat, Kind = "empty" };
    }
}

/// <summary>观战者信息（lobby spectatorList 同步）。</summary>
public class NetSpectatorInfo
{
    public int Id;
    public string Nickname = "";
    public int View;
}

/// <summary>附近房间（自动发现结果）。</summary>
public class LanRoomInfo
{
    public string Host = "";      // 房主 IP（以 UDP 来源地址为准）
    public int Port;
    public string Name = "";      // 房主昵称（列表小字显示，不拼房间名）
    public string Code = "";      // 6 位房间号（旧版房主无此字段为空）
    public int Players;           // 已占座位 0-4（含 AI）
    public bool Started;          // 对局已开始
    public string Spectate = "allow"; // off/allow/first
    public long LastSeenMs;
    public bool Full { get { return Players >= 4; } }
    public string Key { get { return Host + ":" + Port; } }
}


/// <summary>房间设置（房主建房时定，广播给全房，真正生效）。
/// RuleMode: pass=过几 / rounds=局数 / time=对局时间；
/// Spectate: off=禁止 / allow=允许 / first=第一视角（邀请者视角）。</summary>
public class RoomSettings
{
    public string RuleMode = "pass";
    public string PassTarget = "A";      // 8 / 10 / A / flip(翻山)
    public int Rounds = 3;
    public int Minutes = 30;
    public string Spectate = "allow";
    public bool Arrange = true;          // 一键理牌
    public int TurnSeconds = 30;         // 0=无托管不限时
    public string DealType = "random";   // random/noshuffle/balanced
    public bool Tribute = true;          // 进还贡
    public bool AllowAi = true;          // 添加人机

    public RoomSettings Clone() { return (RoomSettings)MemberwiseClone(); }

    public Dictionary<string, object> ToDict()
    {
        return new Dictionary<string, object>
        {
            { "ruleMode", RuleMode }, { "passTarget", PassTarget },
            { "rounds", Rounds }, { "minutes", Minutes },
            { "spectate", Spectate }, { "arrange", Arrange },
            { "turnSeconds", TurnSeconds }, { "dealType", DealType },
            { "tribute", Tribute }, { "allowAi", AllowAi },
        };
    }

    public static RoomSettings FromDict(Dictionary<string, object> d)
    {
        var r = new RoomSettings();
        if (d == null) return r;
        r.RuleMode = GuandanJson.GetString(d, "ruleMode", r.RuleMode);
        r.PassTarget = GuandanJson.GetString(d, "passTarget", r.PassTarget);
        r.Rounds = GuandanJson.GetInt(d, "rounds", r.Rounds);
        r.Minutes = GuandanJson.GetInt(d, "minutes", r.Minutes);
        r.Spectate = GuandanJson.GetString(d, "spectate", r.Spectate);
        r.Arrange = GuandanJson.GetBool(d, "arrange", r.Arrange);
        r.TurnSeconds = GuandanJson.GetInt(d, "turnSeconds", r.TurnSeconds);
        r.DealType = GuandanJson.GetString(d, "dealType", r.DealType);
        r.Tribute = GuandanJson.GetBool(d, "tribute", r.Tribute);
        r.AllowAi = GuandanJson.GetBool(d, "allowAi", r.AllowAi);
        r.Sanitize();
        return r;
    }

    public void Sanitize()
    {
        if (RuleMode != "rounds" && RuleMode != "time") RuleMode = "pass";
        if (PassTarget != "8" && PassTarget != "10" && PassTarget != "flip")
            PassTarget = "A";
        Rounds = Math.Max(1, Math.Min(99, Rounds));
        Minutes = Math.Max(1, Math.Min(600, Minutes));
        if (Spectate != "off" && Spectate != "first") Spectate = "allow";
        if (TurnSeconds != 0 && TurnSeconds != 15 && TurnSeconds != 30 && TurnSeconds != 60)
            TurnSeconds = 30;
        if (DealType != "noshuffle" && DealType != "balanced")
            DealType = "random";
    }

    public string Summary()
    {
        string rule = RuleMode == "rounds" ? Rounds + "局"
            : RuleMode == "time" ? Minutes + "分钟"
            : PassTarget == "flip" ? "翻山" : "过" + PassTarget;
        string spec = Spectate == "off" ? "禁止观战"
            : Spectate == "first" ? "第一视角观战" : "允许观战";
        string deal = DealType == "noshuffle" ? "不洗牌"
            : DealType == "balanced" ? "牌力均衡" : "随机发牌";
        return rule + " · " + spec + " · "
            + (Arrange ? "一键理牌" : "不理牌") + " · "
            + (TurnSeconds == 0 ? "无托管" : TurnSeconds + "秒") + " · "
            + deal + " · " + (Tribute ? "进还贡" : "无进还贡") + " · "
            + (AllowAi ? "可加人机" : "禁人机");
    }
}

/// <summary>极简 JSON 编解码（Unity JsonUtility 不支持 Dictionary）。
/// 解析结果：Dictionary&lt;string,object&gt; / List&lt;object&gt; /
/// string / long（整数）/ double / bool / null。整数归一为 long，
/// 避免座位/牌 id 对不上（同 lan.gd normalize）。Sound.cs 的
/// VoiceData 解析也用本类。</summary>
public static class GuandanJson
{
    // 嵌套深度上限：正常协议消息（快照/大厅/语音表）深度
    // 不超过约 6 层，64 已极宽裕；深嵌套 {/[ 无上限递归
    // 会栈溢出直接崩进程（catch 拦不住），超限抛
    // FormatException 走 Parse 的 catch 安全返回 null。
    public const int MaxParseDepth = 64;

    public static object Parse(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        int pos = 0;
        try
        {
            var v = ParseValue(text, ref pos, 0);
            SkipWs(text, ref pos);
            return pos == text.Length ? v : null;
        }
        catch (Exception) { return null; }
    }

    static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && (s[pos] == ' ' || s[pos] == '\t'
               || s[pos] == '\n' || s[pos] == '\r')) pos++;
    }

    static object ParseValue(string s, ref int pos, int depth)
    {
        if (depth > MaxParseDepth)
            throw new FormatException("depth");
        SkipWs(s, ref pos);
        if (pos >= s.Length) throw new FormatException("eof");
        char c = s[pos];
        if (c == '{')
        {
            pos++;
            var dict = new Dictionary<string, object>();
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == '}') { pos++; return dict; }
            while (true)
            {
                SkipWs(s, ref pos);
                string key = ParseString(s, ref pos);
                SkipWs(s, ref pos);
                if (pos >= s.Length || s[pos] != ':') throw new FormatException(":");
                pos++;
                dict[key] = ParseValue(s, ref pos, depth + 1);
                SkipWs(s, ref pos);
                if (pos < s.Length && s[pos] == ',') { pos++; continue; }
                if (pos < s.Length && s[pos] == '}') { pos++; return dict; }
                throw new FormatException("}");
            }
        }
        if (c == '[')
        {
            pos++;
            var list = new List<object>();
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == ']') { pos++; return list; }
            while (true)
            {
                list.Add(ParseValue(s, ref pos, depth + 1));
                SkipWs(s, ref pos);
                if (pos < s.Length && s[pos] == ',') { pos++; continue; }
                if (pos < s.Length && s[pos] == ']') { pos++; return list; }
                throw new FormatException("]");
            }
        }
        if (c == '"') return ParseString(s, ref pos);
        if (c == 't') { Expect(s, ref pos, "true"); return true; }
        if (c == 'f') { Expect(s, ref pos, "false"); return false; }
        if (c == 'n') { Expect(s, ref pos, "null"); return null; }
        return ParseNumber(s, ref pos);
    }

    static void Expect(string s, ref int pos, string lit)
    {
        if (pos + lit.Length > s.Length
            || s.Substring(pos, lit.Length) != lit)
            throw new FormatException(lit);
        pos += lit.Length;
    }

    static string ParseString(string s, ref int pos)
    {
        if (pos >= s.Length || s[pos] != '"') throw new FormatException("quote");
        pos++;
        var sb = new StringBuilder();
        while (pos < s.Length)
        {
            char c = s[pos++];
            if (c == '"') return sb.ToString();
            if (c == '\\')
            {
                if (pos >= s.Length) break;
                char e = s[pos++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (pos + 4 > s.Length) throw new FormatException("\\u");
                        int code = Convert.ToInt32(s.Substring(pos, 4), 16);
                        pos += 4;
                        // 代理对
                        if (code >= 0xD800 && code <= 0xDBFF
                            && pos + 6 <= s.Length && s[pos] == '\\' && s[pos + 1] == 'u')
                        {
                            int low = Convert.ToInt32(s.Substring(pos + 2, 4), 16);
                            if (low >= 0xDC00 && low <= 0xDFFF)
                            {
                                pos += 6;
                                sb.Append((char)code);
                                sb.Append((char)low);
                                break;
                            }
                        }
                        sb.Append((char)code);
                        break;
                    default: throw new FormatException("escape");
                }
            }
            else sb.Append(c);
        }
        throw new FormatException("unterminated string");
    }

    static object ParseNumber(string s, ref int pos)
    {
        int start = pos;
        while (pos < s.Length && "+-0123456789.eE".IndexOf(s[pos]) >= 0) pos++;
        if (pos == start) throw new FormatException("number");
        string num = s.Substring(start, pos - start);
        double d = double.Parse(num, System.Globalization.CultureInfo.InvariantCulture);
        // 整数值归一为 long（同 lan.gd normalize）
        if (d == Math.Floor(d) && Math.Abs(d) < 9007199254740992.0)
            return (long)d;
        return d;
    }

    public static string Stringify(object v)
    {
        var sb = new StringBuilder();
        WriteValue(sb, v);
        return sb.ToString();
    }

    static volatile bool _warmedUp;

    /// <summary>启动期预热：用代表性小载荷把 Stringify/Parse
    /// 的首次 JIT 与类型初始化挪到启动阶段，免得第一次联机
    /// 收发消息那帧才付。纯内存计算：不发包、不枚举网卡、
    /// 不读 PlayerPrefs，不触发本地网络权限。幂等，重复调
    /// 直接返回。启动流程调 GuandanLan.Warmup() 即可（内含
    /// 本方法），单独调本方法也行。</summary>
    public static void Warmup()
    {
        if (_warmedUp) return;
        _warmedUp = true;
        var sample = new Dictionary<string, object>
        {
            { "type", "warmup" }, { "v", 1 }, { "started", false },
            { "ratio", 1.5 },
            { "seats", new List<object> { 0L, 1L, 2L, 3L } },
            { "nested", new Dictionary<string, object>
                { { "name", "玩家" }, { "ready", true } } },
        };
        Parse(Stringify(sample));
    }

    static void WriteValue(StringBuilder sb, object v)
    {
        if (v == null) { sb.Append("null"); return; }
        if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
        if (v is string) { WriteString(sb, (string)v); return; }
        if (v is Dictionary<string, object>)
        {
            sb.Append('{');
            bool first = true;
            foreach (var kv in (Dictionary<string, object>)v)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteString(sb, kv.Key);
                sb.Append(':');
                WriteValue(sb, kv.Value);
            }
            sb.Append('}');
            return;
        }
        if (v is System.Collections.IEnumerable)
        {
            sb.Append('[');
            bool first = true;
            foreach (var item in (System.Collections.IEnumerable)v)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteValue(sb, item);
            }
            sb.Append(']');
            return;
        }
        if (v is float || v is double)
        {
            double d = Convert.ToDouble(v);
            if (d == Math.Floor(d) && Math.Abs(d) < 9007199254740992.0)
                sb.Append(((long)d).ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
            else
                sb.Append(d.ToString("R",
                    System.Globalization.CultureInfo.InvariantCulture));
            return;
        }
        // int/long 等整数类型
        sb.Append(Convert.ToInt64(v).ToString(
            System.Globalization.CultureInfo.InvariantCulture));
    }

    static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u" + ((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    // 字典取值小工具（类型不符回退默认值）
    public static string GetString(Dictionary<string, object> d, string key, string def)
    {
        object v;
        return d != null && d.TryGetValue(key, out v) && v is string ? (string)v : def;
    }

    public static int GetInt(Dictionary<string, object> d, string key, int def)
    {
        object v;
        if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
        try { return (int)Convert.ToInt64(v); } catch (Exception) { return def; }
    }

    public static long GetLong(Dictionary<string, object> d, string key, long def)
    {
        object v;
        if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
        try { return Convert.ToInt64(v); } catch (Exception) { return def; }
    }

    public static bool GetBool(Dictionary<string, object> d, string key, bool def)
    {
        object v;
        return d != null && d.TryGetValue(key, out v) && v is bool ? (bool)v : def;
    }
}

/// <summary>在线服务器地址（V1.7 远程下发）。
/// version-unity.json 与服务器 /api/version 带可选字段
///   "server": {"host": "1.2.3.4", "port": 8989,
///              "domain": "example.com"}
/// App 查更新时读到并校验通过后生效、存 PlayerPrefs，
/// 冷启动先用上次生效值；旧文件无此字段/读不到时用包里
/// 写死的默认常量。以后换服务器只改版本文件（与新机后端
/// 环境变量），已装的 V1.7+ 自动跟过去，不用发新版救人。
///
/// 明文放行方案（打包时系统例外只放行默认 IP，远程新 IP
/// 的 http/ws 在 iOS ATS/安卓上会被系统拦）：
///  · 域名通道 https/wss 不受明文例外限制，任何新域名
///    配好证书即可用，是换机后的主通道；
///  · IP 通道 http/ws 只在 host 仍是默认 IP（例外名单内）
///    时排第一（国内直连域名被拦时靠它）；host 已换新时
///    域名排第一、IP 退为兜底（网页版浏览器无 ATS 限制
///    照常可用；原生端若系统拦下，连接阶段快速失败后
///    自动回退域名，不干等超时）。V1.7 打包时若决定放宽
///    明文例外（Editor 后处理文件，不在本文件），IP 兜底
///    在原生端也能真正通，代码不用再改。
///  · 邀请链接是发给朋友浏览器打开的，不受 App 明文
///    例外限制，始终用远程 host:port 的 http 网页地址。
///  · 下载白名单随远程 host/domain 动态扩展，但包的
///    sha256 强制校验不变（Main.Extras）。
///
/// 防投毒：字段严格校验（host 只认公网 IPv4 字面量，
/// 拒绝内网/回环/保留段，防把 App 引去打局域网设备或
/// 把设备标识头发给内网服务；domain 只认合法主机名，
/// 拒绝镜像/GitHub 等第三方域名冒充服务器；port 只认
/// 80/443/1024-65535）。且新地址须多源确认才生效：
/// 同一轮查更新里至少两个独立源组（服务器/jsDelivr/
/// statically/gh-proxy/raw）给出同一地址，或与上一轮待
/// 确认值一致（两轮确认），单个镜像被篡改改不动地址。
/// </summary>
public static class ServerConfig
{
    // 包里写死的默认地址：远程配置缺失/非法/未确认时用它。
    // 明文例外（iOS ATS/安卓 networkSecurityConfig）打包时
    // 只放行 DefaultHost，改这里必须同步改 Editor 后处理。
    public const string DefaultHost = "42.194.194.77";
    public const int DefaultPort = 8989;
    public const string DefaultDomain = "qian.baqian.space";

    const string PrefHost = "server_host";
    const string PrefPort = "server_port";
    const string PrefDomain = "server_domain";
    const string PrefPendingHost = "server_pending_host";
    const string PrefPendingPort = "server_pending_port";
    const string PrefPendingDomain = "server_pending_domain";

    static bool _loaded;
    static string _host = DefaultHost;
    static int _port = DefaultPort;
    static string _domain = DefaultDomain;

    static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        // 上次生效的远程配置（存前已校验，读回再校验一遍，
        // PlayerPrefs 被改坏也不认）
        string h = PlayerPrefs.GetString(PrefHost, "");
        int p = PlayerPrefs.GetInt(PrefPort, 0);
        string d = PlayerPrefs.GetString(PrefDomain, "");
        if (IsValid(h, p, d))
        {
            _host = h.Trim();
            _port = p;
            _domain = d.Trim().ToLowerInvariant();
        }
    }

    public static string Host
    {
        get { EnsureLoaded(); return _host; }
    }
    public static int Port
    {
        get { EnsureLoaded(); return _port; }
    }
    public static string Domain
    {
        get { EnsureLoaded(); return _domain; }
    }
    // IP 通道是否仍在打包明文例外名单内（决定 IP/域名排序）
    public static bool IpCleartextAllowed
    {
        get { return Host == DefaultHost; }
    }

    public static string HttpIpBase()
    {
        return "http://" + Host + ":" + Port;
    }
    public static string HttpsDomainBase()
    {
        return "https://" + Domain;
    }
    public static string WsIpBase()
    {
        return "ws://" + Host + ":" + Port + "/ws/game/";
    }
    public static string WssDomainBase()
    {
        return "wss://" + Domain + "/ws/game/";
    }
    // 邀请链接基址：朋友浏览器打开，不受 App 明文例外限制
    public static string InvitePlayUrl()
    {
        return HttpIpBase() + "/play/?room=";
    }

    // 字段校验（下发值与 PlayerPrefs 读回共用）
    public static bool IsValid(string host, int port, string domain)
    {
        return IsPublicIpv4(host) && IsValidPort(port)
            && IsValidDomain(domain);
    }

    public static bool IsValidPort(int port)
    {
        return port == 80 || port == 443
            || (port >= 1024 && port <= 65535);
    }

    // 只认公网 IPv4 字面量：四段十进制、无前导零（防八进制
    // 解析差异）、拒绝内网/回环/链路本地/组播/保留段
    public static bool IsPublicIpv4(string host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        string[] parts = host.Trim().Split('.');
        if (parts.Length != 4) return false;
        int[] o = new int[4];
        for (int i = 0; i < 4; i++)
        {
            string s = parts[i];
            if (s.Length == 0 || s.Length > 3) return false;
            if (s.Length > 1 && s[0] == '0') return false;
            foreach (char c in s)
                if (c < '0' || c > '9') return false;
            if (!int.TryParse(s, out o[i]) || o[i] > 255)
                return false;
        }
        if (o[0] == 0 || o[0] == 10 || o[0] == 127) return false;
        if (o[0] == 172 && o[1] >= 16 && o[1] <= 31) return false;
        if (o[0] == 192 && o[1] == 168) return false;
        if (o[0] == 169 && o[1] == 254) return false;
        if (o[0] == 100 && o[1] >= 64 && o[1] <= 127) return false;
        if (o[0] >= 224) return false; // 组播/保留/广播
        if (o[0] == 192 && o[1] == 0) return false; // 192.0.0/24 等
        if (o[0] == 198 && (o[1] == 18 || o[1] == 19))
            return false; // 基准测试段
        return true;
    }

    // 只认合法主机名：小写字母/数字/连字符标签、至少一个
    // 点、末段纯字母≥2；拒绝 IP 字面量、尾点、以及更新
    // 镜像/GitHub 等第三方域名冒充服务器（设备标识头与
    // 房间流量不能被引去第三方）
    static readonly string[] DomainDenylist =
    {
        "github.com", "raw.githubusercontent.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "cdn.jsdelivr.net", "fastly.jsdelivr.net",
        "gcore.jsdelivr.net", "cdn.statically.io", "gh-proxy.com",
    };
    public static bool IsValidDomain(string domain)
    {
        if (string.IsNullOrEmpty(domain)) return false;
        string d = domain.Trim().ToLowerInvariant();
        if (d.Length < 4 || d.Length > 253) return false;
        if (d.StartsWith(".") || d.EndsWith(".")) return false;
        if (!d.Contains(".")) return false;
        if (IsPublicIpv4(d)) return false;
        string[] labels = d.Split('.');
        foreach (string label in labels)
        {
            if (label.Length == 0 || label.Length > 63)
                return false;
            if (label[0] == '-' || label[label.Length - 1] == '-')
                return false;
            foreach (char c in label)
                if (!((c >= 'a' && c <= 'z')
                    || (c >= '0' && c <= '9') || c == '-'))
                    return false;
        }
        string tld = labels[labels.Length - 1];
        if (tld.Length < 2) return false;
        foreach (char c in tld)
            if (c < 'a' || c > 'z') return false;
        foreach (string bad in DomainDenylist)
            if (d == bad || d.EndsWith("." + bad)) return false;
        return true;
    }

    // 应用一个候选地址。confirmed=true 表示已多源确认
    // （Main.Extras 统计源组后传入）；未确认的新地址只存
    // 待确认，与上一轮待确认一致时按两轮确认生效。
    // 返回 true 表示当前生效地址发生了变化。
    public static bool ApplyCandidate(string host, int port,
        string domain, bool confirmed)
    {
        EnsureLoaded();
        if (!IsValid(host, port, domain)) return false;
        host = host.Trim();
        domain = domain.Trim().ToLowerInvariant();
        if (host == _host && port == _port && domain == _domain)
        {
            ClearPending();
            return false;
        }
        if (!confirmed)
        {
            string ph = PlayerPrefs.GetString(PrefPendingHost, "");
            int pp = PlayerPrefs.GetInt(PrefPendingPort, 0);
            string pd = PlayerPrefs.GetString(PrefPendingDomain, "");
            if (!(ph == host && pp == port && pd == domain))
            {
                PlayerPrefs.SetString(PrefPendingHost, host);
                PlayerPrefs.SetInt(PrefPendingPort, port);
                PlayerPrefs.SetString(PrefPendingDomain, domain);
                PlayerPrefs.Save();
                return false; // 第一轮先记下，下一轮再确认
            }
            // 与上一轮待确认一致：两轮确认通过
        }
        _host = host;
        _port = port;
        _domain = domain;
        PlayerPrefs.SetString(PrefHost, host);
        PlayerPrefs.SetInt(PrefPort, port);
        PlayerPrefs.SetString(PrefDomain, domain);
        ClearPending();
        PlayerPrefs.Save();
        return true;
    }

    static void ClearPending()
    {
        PlayerPrefs.DeleteKey(PrefPendingHost);
        PlayerPrefs.DeleteKey(PrefPendingPort);
        PlayerPrefs.DeleteKey(PrefPendingDomain);
        PlayerPrefs.Save();
    }
}

public class GuandanLan : MonoBehaviour
{
    public const int BasePort = 39127;
    public const int DiscoveryPort = 39177; // 附近房间 UDP 发现端口
    public const float HeartbeatSec = 1f;
    public const float DeadSec = 20.0f;
    public const int MaxLineBytes = 1024 * 1024;
#if UNITY_ANDROID
    public const string Guidance =
        "连不上：确认与朋友连同一 WiFi（访客网络/AP 隔离会导致连不上），并关掉 VPN 再重试。";
#else
    public const string Guidance =
        "没有本地网络权限：请打开 设置 → 隐私与安全性 → 本地网络 → 打开「一起来掼蛋」，再回来重试。确认与朋友连同一 WiFi（访客网络/AP 隔离会导致连不上）。";
#endif

    class Conn
    {
        public TcpClient Client;
        public NetworkStream Stream;
        public readonly List<byte> Buffer = new List<byte>();
        public int Seat = -1;
        public long LastSeenMs;
        public long CreatedMs;
        public volatile bool Closed;
        public bool JoinSent;
        public bool Closing { get { return Closed || _closeAfterFlush; } }
        // 异步发送队列：主线程只入队，后台 BeginWrite 逐条发，
        // 慢/假死对端不卡主线程；队列超限判恶意/假死断开。
        public const int MaxSendQueueMsgs = 64;
        public const int MaxSendQueueBytes = 2 * 1024 * 1024;
        public const int MaxPollMsgsPerFrame = 32;
        public const int MaxPollBytesPerFrame = 256 * 1024;
        public const int MaxMsgsPerSecond = 120;
        // 接收总缓冲硬上限：单行上限只在无换行时触发挡不住
        // 「大量小行」——每帧读入 256KB 只处理 32 条，无效行
        // 又不计消息速率，缓冲可无界增长爆内存。总缓冲超
        // 2MB（单行上限 2 倍，正常快照行远小于此且逐帧
        // 排空）直接断开。字节速率上限防持续洪泛烧 CPU：
        // 正常对局快照/心跳远低于 4MB/s，断线追赶突发也
        // 有足够余量。
        public const int MaxBufferBytes = 2 * 1024 * 1024;
        public const int MaxRecvBytesPerSecond = 4 * 1024 * 1024;
        readonly Queue<byte[]> _sendQueue = new Queue<byte[]>();
        readonly object _sendLock = new object();
        long _sendQueuedBytes;
        volatile bool _sendInFlight;
        long _sendStartedTick; // Stopwatch 时间戳（回调线程可用，
                               // 不碰 Unity Time API）
        volatile bool _closeAfterFlush;
        Timer _forceCloseTimer;
        long _rateWindowMs;
        int _rateCount;
        long _byteRateWindowMs;
        long _byteRateCount;
        public long LastReadyBroadcastMs; // ready 广播限速（房主侧）
        bool _connecting;
        IAsyncResult _connectResult;
        // 在线服务器连接：无 TCP，消息经 OnlineRelay 收发
        // （/ws/game 裸 JSON、/ws/relay 定向信封，见 OnlineRelay
        // 类头；断开即本连接断开）。
        public OnlineRelay Relay;
        public readonly Queue<Dictionary<string, object>> Inbox =
            new Queue<Dictionary<string, object>>();
        long _connectDeadlineMs;
        // 连接超时：目标不可达时 BeginConnect 可能长时间不返回，
        // 9 秒未连上判死，避免客人一直卡在 connecting。
        public const int ConnectTimeoutMs = 9000;
        // 发送超时：对端假死/网络拥塞时 Write 不无限阻塞主线程。
        public const int SendTimeoutMs = 3000;

        public Conn(TcpClient client)
        {
            Client = client;
            Client.NoDelay = true;
            LastSeenMs = NowMs();
            CreatedMs = LastSeenMs;
            ApplySendTimeout();
            try { Stream = client.GetStream(); ApplySendTimeout(); }
            catch (Exception) { _connecting = true; } // 异步连接未完成
        }

        // 异步连接专用：保存 BeginConnect 的结果，连接完成/失败/
        // 超时都在 IsConnectedPeer 里收尾（EndConnect 只调一次）。
        public Conn(TcpClient client, IAsyncResult connectResult)
            : this(client)
        {
            _connectResult = connectResult;
            _connecting = connectResult != null;
            _connectDeadlineMs = NowMs() + ConnectTimeoutMs;
            if (connectResult == null) Closed = true; // BeginConnect 已抛错
        }

        public Conn(OnlineRelay relay)
        {
            Relay = relay;
            LastSeenMs = NowMs();
            CreatedMs = LastSeenMs;
        }

        void ApplySendTimeout()
        {
            try { if (Client != null) Client.SendTimeout = SendTimeoutMs; }
            catch (Exception) { }
            try { if (Stream != null) Stream.WriteTimeout = SendTimeoutMs; }
            catch (Exception) { }
        }

        public static long NowMs()
        {
            return (long)(Time.realtimeSinceStartup * 1000f);
        }

        public bool IsConnectedPeer()
        {
            CheckSendTimeout();
            if (Relay != null)
                return !Closed && Relay.Connected;
            if (Closed || Client == null) return false;
            if (_connectResult != null)
            {
                if (!_connectResult.IsCompleted)
                {
                    if (NowMs() > _connectDeadlineMs) Close(); // 连接超时判死
                    return false;
                }
                try { Client.EndConnect(_connectResult); }
                catch (Exception)
                {
                    _connectResult = null;
                    _connecting = false;
                    Closed = true;
                    return false;
                }
                _connectResult = null;
                _connecting = false;
                LastSeenMs = NowMs();
            }
            if (Stream == null)
            {
                try { Stream = Client.GetStream(); ApplySendTimeout(); }
                catch (Exception) { return false; }
                _connecting = false;
            }
            return Client.Connected;
        }

        public void SendMsg(Dictionary<string, object> msg)
        {
            if (Relay != null)
            {
                if (!Closed) Relay.Send(msg);
                return;
            }
            if (Closed || Client == null) return;
            if (!IsConnectedPeer()) return;
            byte[] data;
            try { data = EncodeMsg(msg); }
            catch (Exception) { return; }
            lock (_sendLock)
            {
                if (Closed || _closeAfterFlush) return;
                if (_sendQueue.Count >= MaxSendQueueMsgs
                    || _sendQueuedBytes + data.Length
                        > MaxSendQueueBytes)
                {
                    // 发送队列堆积 = 对端不读/假死，断开防拖垮房主
                    CloseNowLocked();
                    return;
                }
                _sendQueue.Enqueue(data);
                _sendQueuedBytes += data.Length;
                PumpSendLocked();
            }
        }

        // 调用方须持 _sendLock。逐条 BeginWrite，回调里续发下一条，
        // 严格保序；单条发送超时由 PollMsgs/IsConnectedPeer 看门狗
        // 与 Close 的强制关闭定时器兜底。
        void PumpSendLocked()
        {
            if (_sendInFlight || Closed) return;
            if (_sendQueue.Count == 0)
            {
                if (_closeAfterFlush) CloseNowLocked();
                return;
            }
            var stream = Stream;
            if (stream == null) { CloseNowLocked(); return; }
            byte[] data = _sendQueue.Dequeue();
            _sendQueuedBytes -= data.Length;
            _sendInFlight = true;
            _sendStartedTick =
                System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                stream.BeginWrite(data, 0, data.Length, ar =>
                {
                    bool ok = true;
                    try { stream.EndWrite(ar); }
                    catch (Exception) { ok = false; }
                    lock (_sendLock)
                    {
                        _sendInFlight = false;
                        if (!ok) { CloseNowLocked(); return; }
                        PumpSendLocked();
                    }
                }, null);
            }
            catch (Exception)
            {
                _sendInFlight = false;
                CloseNowLocked();
            }
        }

        bool SendTimedOut()
        {
            long elapsedMs = (System.Diagnostics.Stopwatch
                    .GetTimestamp() - _sendStartedTick) * 1000
                / System.Diagnostics.Stopwatch.Frequency;
            return elapsedMs > SendTimeoutMs;
        }

        void CheckSendTimeout()
        {
            if (!_sendInFlight || !SendTimedOut()) return;
            lock (_sendLock)
            {
                if (_sendInFlight && SendTimedOut())
                    CloseNowLocked(); // 发送卡死超时关连接
            }
        }

        /// <summary>轮询收包，返回本帧收到的消息；连接断开置 Closed。</summary>
        public List<Dictionary<string, object>> PollMsgs()
        {
            var outMsgs = new List<Dictionary<string, object>>();
            if (Relay != null)
            {
                if (Closed) return outMsgs; // 已判死/关闭不再处理残余消息
                while (Inbox.Count > 0
                       && outMsgs.Count < MaxPollMsgsPerFrame)
                    outMsgs.Add(Inbox.Dequeue());
                if (outMsgs.Count > 0) LastSeenMs = NowMs();
                if (Relay.ClosedFlag && !Relay.Connected)
                    Closed = true;
                return outMsgs;
            }
            if (Closed || Client == null) return outMsgs;
            if (!IsConnectedPeer())
            {
                // 异步连接失败（Client.Connected 一直 false 且 socket 已关）
                if (!_connecting) Closed = true;
                else if (Client.Client != null
                         && Client.Client.Poll(0, SelectMode.SelectError))
                    Closed = true;
                return outMsgs;
            }
            try
            {
                int readBytes = 0;
                while (Stream.DataAvailable
                       && readBytes < MaxPollBytesPerFrame)
                {
                    var buf = new byte[65536];
                    int n = Stream.Read(buf, 0, buf.Length);
                    if (n <= 0) { Closed = true; break; }
                    readBytes += n;
                    // 字节速率上限（按收字节计，不看行内容）
                    long recvNowMs = NowMs();
                    if (recvNowMs - _byteRateWindowMs >= 1000)
                    {
                        _byteRateWindowMs = recvNowMs;
                        _byteRateCount = 0;
                    }
                    _byteRateCount += n;
                    if (_byteRateCount > MaxRecvBytesPerSecond)
                    {
                        Buffer.Clear();
                        CloseNow(); // 收字节洪泛断开
                        break;
                    }
                    for (int i = 0; i < n; i++) Buffer.Add(buf[i]);
                    LastSeenMs = NowMs();
                    // 总缓冲硬上限：不论有没有换行都查，防大量
                    // 小行堆积无界增长（单行超限在下面分行时
                    // 另查 nl > MaxLineBytes）
                    if (Buffer.Count > MaxBufferBytes
                        || (Buffer.Count > MaxLineBytes
                            && Buffer.IndexOf((byte)'\n') < 0))
                    {
                        Buffer.Clear();
                        CloseNow(); // 缓冲/单行超限：恶意洪泛断开
                        break;
                    }
                }
                // 对端正常关闭：可读但无数据
                if (!Closed && Client.Client != null
                    && Client.Client.Poll(0, SelectMode.SelectRead)
                    && Client.Client.Available == 0)
                    Closed = true;
            }
            catch (Exception) { Closed = true; }
            int processedLines = 0;
            while (processedLines < MaxPollMsgsPerFrame)
            {
                int nl = Buffer.IndexOf((byte)'\n');
                if (nl < 0) break;
                if (nl > MaxLineBytes)
                {
                    Buffer.Clear();
                    CloseNow();
                    break;
                }
                var line = Buffer.GetRange(0, nl).ToArray();
                Buffer.RemoveRange(0, nl + 1);
                processedLines++;
                if (line.Length == 0) continue;
                var msg = DecodeLine(line);
                if (msg != null) outMsgs.Add(msg);
            }
            // 消息速率上限：按处理行数计（无效行也算，防靠
            // 无效 JSON 绕过限速烧解析 CPU），正常 ping/出牌
            // 远低于此，超限断开
            if (processedLines > 0)
            {
                long nowMs = NowMs();
                if (nowMs - _rateWindowMs >= 1000)
                {
                    _rateWindowMs = nowMs;
                    _rateCount = 0;
                }
                _rateCount += processedLines;
                if (_rateCount > MaxMsgsPerSecond)
                {
                    Buffer.Clear();
                    CloseNow();
                }
            }
            return outMsgs;
        }

        // 优雅关闭：已排队消息（hostClosed/kicked/error/leave）
        // 先发完再关 socket，最多等 1 秒强制关，防异步化后
        // 最后一帧丢失；无待发时立即关。
        public void Close()
        {
            if (Relay != null)
            {
                Closed = true;
                return; // 服务器连接由 GuandanLan 统一关
            }
            lock (_sendLock)
            {
                if (Closed) return;
                if (!_sendInFlight && _sendQueue.Count == 0)
                {
                    CloseNowLocked();
                    return;
                }
                _closeAfterFlush = true;
                if (_forceCloseTimer == null)
                    _forceCloseTimer = new Timer(_ =>
                    {
                        lock (_sendLock) CloseNowLocked();
                    }, null, 1000, Timeout.Infinite);
                PumpSendLocked();
            }
        }

        public void CloseNow()
        {
            if (Relay != null) { Closed = true; return; }
            lock (_sendLock) CloseNowLocked();
        }

        // 调用方须持 _sendLock（Relay 连接不走这里）
        void CloseNowLocked()
        {
            Closed = true;
            _sendQueue.Clear();
            _sendQueuedBytes = 0;
            _sendInFlight = false;
            if (_forceCloseTimer != null)
            {
                try { _forceCloseTimer.Dispose(); }
                catch (Exception) { }
                _forceCloseTimer = null;
            }
            try { if (Stream != null) Stream.Close(); }
            catch (Exception) { }
            try { if (Client != null) Client.Close(); }
            catch (Exception) { }
            Stream = null;
            Client = null;
        }
    }


    // ---------- 在线服务器连接（WebSocket） ----------
    // 现行路径 ws(s)://<ServerConfig 地址>/ws/game/<房间号>：
    // 牌局在服务器上算，所有人（包括建房者）都是 guest，裸
    // JSON 直发直收——/ws/game 不认信封，无条件套信封会让
    // join/ping/房主上行全部失效，故绝不能套。
    // 旧中继路径 /ws/relay/<房间号>（老版房主权威、服务器只
    // 转发）：发送走定向信封 {"__relay":1,"from":<clientId>,
    // "to":<"host"或对方clientId>,"msg":{原消息}}，服务器据
    // 此只投递给收件人（快照不再全房可见、客人伪造不了房主
    // 消息）；接收在 DispatchOnline 拆信封且兼容裸消息（服务
    // 器 joined/error、老端裸广播）。后台线程收消息入队，主
    // 线程 Update 里 DispatchOnline 分发；发送串行保序。
    public class OnlineRelay
    {
#if UNITY_WEBGL
        // jslib WebSocket 桥经 AOT NativeBridge 反射调
        // （AotNative.WsConnect/WsSend/WsClose）：热更
        // 解释代码里 __Internal P/Invoke 解析不了。
        public static OnlineRelay Current;
#endif
        public volatile bool Connected;
        public volatile bool ClosedFlag;
        public int WebGen; // WebGL 连接代次，旧 socket 回调靠它丢弃
        public const int MaxInboxMsgs = 128;
        // 是否旧中继端点（/ws/relay/）：只有它走信封；
        // /ws/game 服务器权威端点恒裸 JSON（见类头注释）。
        public readonly bool IsRelayEndpoint;
        // 信封身份：from=本机 clientId（客人用 join 的 token，
        // 重连不变，服务器 join 时绑连接、后续 from 不符丢弃）；
        // to 默认 "host"（客人上行），房主下行用 SendTo 指定
        // 对方 clientId。服务器要求两者均为 1..64 字符。
        public string RelayClientId = "";
        public string RelayPeerId = "host";
        // 中继 ?auth=1：连上后第一条须裸发 relayAuth（密码
        // sha256+昵称，服务器消费不转发），之后才发信封 join
        readonly bool _relayAuthViaMsg;
        bool _relayAuthSent;
        readonly ConcurrentQueue<string> _inbox =
            new ConcurrentQueue<string>();
        // 发送有序链：Send/Close 都按调用顺序排队执行。旧实现
        // 每条 Send 各起一个 Task 抢信号量，调度顺序不保证，
        // 解散房间时 closeRoom 可能排在 Close 后面被丢掉。
        readonly object _sendGate = new object();
        bool _closing;
#if !UNITY_WEBGL
        ClientWebSocket _ws;
        Task _sendTail = Task.CompletedTask;
        CancellationTokenSource _cts;
#endif

        // url 为主通道；fallbackUrl 仅原生端：连接阶段失败
        // （未连上）时自动换回退地址，已连上后断开不回退
        // （走 GuandanLan 重连逻辑）。网页版无回退，地址在
        // ConnectOnlineGuest 按页面协议选好（http 页面 ws
        // 直连 IP、https 页面 wss 域名）。
        static bool IsRelayUrl(string u)
        {
            return !string.IsNullOrEmpty(u)
                && u.IndexOf("/ws/relay/",
                    StringComparison.Ordinal) >= 0;
        }

        // 设信封身份（ConnectOnlineGuest 建连接后调）：clientId
        // 传 join token 保证重连同 id；peerId 客人恒 "host"。
        public void ConfigureRelayEnvelope(string clientId,
            string peerId = "host")
        {
            if (!string.IsNullOrEmpty(clientId)
                && clientId.Length <= 64)
                RelayClientId = clientId;
            if (!string.IsNullOrEmpty(peerId)
                && peerId.Length <= 64)
                RelayPeerId = peerId;
        }

        public OnlineRelay(string url, string fallbackUrl = null)
        {
            IsRelayEndpoint = IsRelayUrl(url)
                || IsRelayUrl(fallbackUrl);
            _relayAuthViaMsg = IsRelayEndpoint
                && ((url != null && url.IndexOf("auth=1",
                        StringComparison.Ordinal) >= 0)
                    || (fallbackUrl != null
                        && fallbackUrl.IndexOf("auth=1",
                            StringComparison.Ordinal) >= 0));
#if UNITY_WEBGL
            Current = this;
            WebGen = AotNative.WsConnect(url);
#else
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(async () =>
            {
                var urls = new List<string> { url };
                if (!string.IsNullOrEmpty(fallbackUrl)
                    && fallbackUrl != url)
                    urls.Add(fallbackUrl);
                for (int attempt = 0; attempt < urls.Count; attempt++)
                {
                    string tryUrl = urls[attempt];
                    if (token.IsCancellationRequested) break;
                    bool wasConnected = false;
                    try
                    {
                        _ws = new ClientWebSocket();
                        // 有回退地址时主通道只等 5 秒，给回退
                        // 留出 join 截止（12 秒）内的时间
                        using (var timeout =
                            new CancellationTokenSource(
                                urls.Count > 1 && attempt == 0
                                    ? 5000 : 9000))
                        using (var linked = CancellationTokenSource
                            .CreateLinkedTokenSource(
                                token, timeout.Token))
                        {
                            await _ws.ConnectAsync(new Uri(tryUrl),
                                linked.Token);
                        }
                        wasConnected = true;
                        Connected = true;
                        var buf = new byte[65536];
                        var charBuf = new char[65536];
                        var sb = new StringBuilder();
                        // 增量 UTF-8 解码：多字节字符被分片切开
                        // 时 Decoder 保留残字节拼下一片，不乱码
                        var decoder = Encoding.UTF8.GetDecoder();
                        bool discard = false; // 超大消息整条丢弃
                        while (_ws.State == WebSocketState.Open
                               && !token.IsCancellationRequested)
                        {
                            var result = await _ws.ReceiveAsync(
                                new ArraySegment<byte>(buf), token);
                            if (result.MessageType
                                == WebSocketMessageType.Close)
                                break;
                            if (!discard)
                            {
                                int charCount = decoder.GetChars(
                                    buf, 0, result.Count,
                                    charBuf, 0, false);
                                if (sb.Length + charCount
                                    > MaxLineBytes)
                                {
                                    discard = true;
                                    sb.Length = 0;
                                }
                                else sb.Append(charBuf, 0, charCount);
                            }
                            if (result.EndOfMessage)
                            {
                                if (!discard)
                                {
                                    // 消息边界冲刷残字节（正常应为空）
                                    int tail = decoder.GetChars(
                                        buf, 0, 0, charBuf, 0, true);
                                    if (tail > 0
                                        && sb.Length + tail
                                            <= MaxLineBytes)
                                        sb.Append(charBuf, 0, tail);
                                    if (_inbox.Count < MaxInboxMsgs)
                                        _inbox.Enqueue(sb.ToString());
                                    // 入队满 = 主线程跟不上/洪泛，
                                    // 丢弃本条防爆内存
                                }
                                sb.Length = 0;
                                discard = false;
                                decoder.Reset();
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // 连接阶段失败才试回退地址；已连上后
                        // 断开直接收尾，交给上层重连
                        if (wasConnected
                            || token.IsCancellationRequested)
                            break;
                        try
                        {
                            if (_ws != null) _ws.Dispose();
                        }
                        catch (Exception) { }
                        _ws = null;
                        continue;
                    }
                    break; // 正常关闭不回退
                }
                Connected = false;
                ClosedFlag = true;
            });
#endif
        }

        public void EnqueueWeb(string text)
        {
            if (text != null && text.Length <= MaxLineBytes
                && _inbox.Count < MaxInboxMsgs)
                _inbox.Enqueue(text);
        }

        public bool TryDequeue(out string text)
        {
            return _inbox.TryDequeue(out text);
        }

        public void Send(Dictionary<string, object> msg)
        {
            SendTo(RelayPeerId, msg);
        }

        // 定向发送：/ws/game 裸发原消息（peerId 忽略）；
        // /ws/relay 套信封只投递给 peerId（客人上行 "host"，
        // 房主下行传对方 clientId，全房广播传 "all"，仅限
        // lobby/emote/hostClosed 这类无隐私消息，快照必须
        // 逐人定向）。注意服务器对信封按类型白名单过滤：
        // 客人只许 join/ready/play/pass/trustee/leave/
        // inviteSpectator/spectateView/emote/changeSeat/
        // ping/pong 上行，服务器权威的 start/addAi/kick/
        // settings/closeRoom 等上行在中继房会被丢弃（那是
        // /ws/game 的协议，中继房房主动作应本地执行）。
        public void SendTo(string peerId,
            Dictionary<string, object> msg)
        {
            if (msg == null) return;
            lock (_sendGate)
            {
                if (_closing || ClosedFlag) return;
                if (!IsRelayEndpoint)
                {
                    EnqueueTextLocked(GuandanJson.Stringify(msg));
                    return;
                }
                if (_relayAuthViaMsg && !_relayAuthSent)
                {
                    // 首条裸 relayAuth：密码/昵称从 join 取
                    // （join 的 pwd 已是 sha256 hex，与服务器
                    // relayAuth 期望一致）；非 join 首发也先
                    // 发空密码 auth，否则服务器等 auth 超时
                    // 或把信封当 auth 拒绝整条连接
                    _relayAuthSent = true;
                    EnqueueTextLocked(GuandanJson.Stringify(
                        new Dictionary<string, object>
                        {
                            { "type", "relayAuth" },
                            { "pwd", GuandanJson.GetString(
                                msg, "pwd", "") },
                            { "name", GuandanJson.GetString(
                                msg, "nickname", "") },
                        }));
                }
                if (string.IsNullOrEmpty(RelayClientId))
                {
                    // 未配置身份兜底：优先 join token（与
                    // 房主座位 token 一致），否则生成一次
                    // 并记住，保证本连接 from 恒定
                    string tok = GuandanJson.GetString(
                        msg, "token", "");
                    RelayClientId = tok.Length >= 1
                        && tok.Length <= 64
                        ? tok : Guid.NewGuid().ToString();
                }
                string to = !string.IsNullOrEmpty(peerId)
                    && peerId.Length <= 64 ? peerId : "host";
                EnqueueTextLocked(GuandanJson.Stringify(
                    new Dictionary<string, object>
                    {
                        { "__relay", 1 },
                        { "from", RelayClientId },
                        { "to", to },
                        { "msg", msg },
                    }));
            }
        }

        // 调用方须持 _sendGate
        void EnqueueTextLocked(string text)
        {
#if UNITY_WEBGL
            // 网页版 JS 发送是同步调用，调用顺序即发送顺序
            AotNative.WsSend(text);
#else
            // 挂到发送链尾：严格按调用顺序逐条发，
            // closeRoom/leave 不会被后面的 Close 抢先
            _sendTail = _sendTail.ContinueWith(async _ =>
            {
                try
                {
                    var ws = _ws;
                    if (ws != null
                        && ws.State == WebSocketState.Open)
                    {
                        byte[] data =
                            Encoding.UTF8.GetBytes(text);
                        using (var timeout =
                            new CancellationTokenSource(8000))
                            await ws.SendAsync(
                                new ArraySegment<byte>(data),
                                WebSocketMessageType.Text, true,
                                timeout.Token);
                    }
                }
                catch (Exception)
                {
                    Connected = false;
                    ClosedFlag = true;
                }
            }, TaskScheduler.Default).Unwrap();
#endif
        }

        // 关闭：排在已入队发送之后执行（closeRoom/leave 先发），
        // 等发送链最多 800ms，再关 socket；之后 Send 一律丢弃。
        public void Close()
        {
            lock (_sendGate)
            {
                if (_closing) return;
                _closing = true;
                ClosedFlag = true;
                Connected = false;
#if UNITY_WEBGL
                // 只有当前连接才能关 JS 侧 socket，旧连接收尾
                // 不能误关已建立的新连接
                if (Current == this)
                {
                    Current = null;
                    AotNative.WsClose();
                }
#else
                var ws = _ws;
                var cts = _cts;
                var tail = _sendTail;
                _sendTail = Task.Run(async () =>
                {
                    // 等已排队发送发完，最多 800ms：正常情况
                    // closeRoom/leave 先到服务器；发送卡住时
                    // 到时直接关 socket，不无限等
                    try
                    {
                        await Task.WhenAny(tail, Task.Delay(800));
                    }
                    catch (Exception) { }
                    try
                    {
                        if (ws != null && ws.State
                            == WebSocketState.Open)
                            using (var timeout =
                                new CancellationTokenSource(800))
                                await ws.CloseAsync(
                                    WebSocketCloseStatus
                                        .NormalClosure,
                                    "", timeout.Token);
                    }
                    catch (Exception) { }
                    try { if (cts != null) cts.Cancel(); }
                    catch (Exception) { }
                    try { if (ws != null) ws.Dispose(); }
                    catch (Exception) { }
                });
#endif
            }
        }
    }

    // ---------- 协议编解码（静态，供单测） ----------

    public static byte[] EncodeMsg(Dictionary<string, object> msg)
    {
        return Encoding.UTF8.GetBytes(GuandanJson.Stringify(msg) + "\n");
    }

    static volatile bool _warmedUp;

    /// <summary>启动期预热入口（启动预建流程调一次即可）：
    /// 把 GuandanJson.Stringify/Parse、EncodeMsg/DecodeLine
    /// （含 UTF-8 编解码）、Sha256Hex（含 SHA256 首次创建）
    /// 的首次 JIT/类型初始化挪到启动阶段，免得第一次建房/
    /// 加入/在线登录那帧才付。纯内存小载荷计算：不发包、
    /// 不枚举网卡（LocalSubnets/BroadcastAddresses 不预热，
    /// 枚举可能触发本地网络权限）、不读 PlayerPrefs。
    /// 幂等；Setup 里也会调，启动流程提前调过则 Setup
    /// 里直接跳过。</summary>
    public static void Warmup()
    {
        if (_warmedUp) return;
        _warmedUp = true;
        GuandanJson.Warmup();
        var sample = new Dictionary<string, object>
        {
            { "type", "warmup" }, { "v", 1 }, { "started", false },
            { "seats", new List<object> { 0L, 1L, 2L, 3L } },
        };
        DecodeLine(EncodeMsg(sample));
        Sha256Hex("warmup");
    }

    public static Dictionary<string, object> DecodeLine(byte[] line)
    {
        string text = Encoding.UTF8.GetString(line).Trim();
        if (text.Length == 0) return null;
        return GuandanJson.Parse(text) as Dictionary<string, object>;
    }

    // 本机 IPv4 候选：优先枚举网卡（NetworkInterface，只取已启用
    // 网卡的单播地址），Dns.GetHostAddresses 在移动端常返回蜂窝/
    // 过期地址，只作枚举为空时的兜底。排序保留原规则：
    // 192.168.* > 10.* > 172.16-31.* > 其它，同分保持枚举顺序。
    public static List<string> LocalIpv4Candidates()
    {
        var scored = new List<KeyValuePair<int, string>>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                IPInterfaceProperties props;
                try { props = ni.GetIPProperties(); }
                catch (Exception) { continue; }
                foreach (var unicast in props.UnicastAddresses)
                    AddIpv4Candidate(scored, unicast.Address);
            }
        }
        catch (Exception) { /* 枚举失败走下面兜底 */ }
        if (scored.Count == 0)
        {
            try
            {
                foreach (var addr in Dns.GetHostAddresses(Dns.GetHostName()))
                    AddIpv4Candidate(scored, addr);
            }
            catch (Exception) { /* 无网络时返回空，调用方显示占位 */ }
        }
        var order = new Dictionary<string, int>();
        for (int i = 0; i < scored.Count; i++)
            if (!order.ContainsKey(scored[i].Value))
                order[scored[i].Value] = i;
        scored.Sort((x, y) =>
        {
            int byScore = x.Key.CompareTo(y.Key);
            return byScore != 0 ? byScore
                : order[x.Value].CompareTo(order[y.Value]);
        });
        var res = new List<string>();
        foreach (var item in scored)
            if (!res.Contains(item.Value)) res.Add(item.Value);
        return res;
    }

    static void AddIpv4Candidate(
        List<KeyValuePair<int, string>> scored, IPAddress addr)
    {
        if (addr == null
            || addr.AddressFamily != AddressFamily.InterNetwork) return;
        string a = addr.ToString();
        if (a.StartsWith("127.") || a.StartsWith("169.254.")
            || a == "0.0.0.0") return;
        var parts = a.Split('.');
        if (parts.Length != 4) return;
        int score = 3;
        if (a.StartsWith("192.168.")) score = 0;
        else if (a.StartsWith("10.")) score = 1;
        else if (a.StartsWith("172."))
        {
            int second;
            if (int.TryParse(parts[1], out second)
                && second >= 16 && second <= 31) score = 2;
        }
        scored.Add(new KeyValuePair<int, string>(score, a));
    }

    // ---------- 房间状态 ----------

    public IGuandanNetGame Game;
    public string State = "idle"; // idle / hosting / connecting / guest
    public string Nickname = "";
    public string Mode = "full";  // 联机固定完整对局，无模式切换；协议照发此值兼容正式版
    public int MySeat = -1;
    public bool MyReady;
    public bool InGame;
    public string StatusText = "";
    public int LatencyMs = -1; // 最近一次 ping 往返毫秒，-1 未测
    public string ErrorText = "";
    public string HostAddress = ""; // 房主地址 host:port（仅邀请链接内部用，不再界面展示）
    public List<string> HostCandidates = new List<string>();
    public string LanRoomCode = ""; // 局域网 6 位房间号（房主建房生成/客人加入时记下）
    public List<NetSeatInfo> Seats = new List<NetSeatInfo>(); // 主机坐标，恒 4 张
    public bool SelftestRunning;
    public RoomSettings Settings = new RoomSettings();
    public int HostSeat;                // 当前房主座位（在线随 welcome/lobby/snapshot 刷新；局域网恒 0）
    public bool LastKicked;             // 刚被房主踢出（UI 回在线入口用）
    public bool IsSpectator;            // 客人侧：观战中（MySeat=-2）
    public int SpectatorPerspective;    // 观战视角座位（主机坐标）
    public int SpectatorCount;          // 房内观战人数（广播同步）
    public List<NetSpectatorInfo> Spectators =
        new List<NetSpectatorInfo>();   // 观战者名单（id/昵称/视角）
    public List<string> SelftestLines = new List<string>();

    string _token = "";
    TcpListener _server;
    int _port;
    readonly Dictionary<int, Conn> _hostConns = new Dictionary<int, Conn>();
    readonly List<Conn> _pending = new List<Conn>(); // 未 join 的 Conn
    readonly Dictionary<int, string> _seatTokens = new Dictionary<int, string>();
    readonly Dictionary<int, string> _seatNames = new Dictionary<int, string>();
    readonly Dictionary<int, string> _seatAvatars = new Dictionary<int, string>();
    readonly Dictionary<int, bool> _seatReady = new Dictionary<int, bool>();
    readonly Dictionary<int, NetSeatInfo> _seatAi =
        new Dictionary<int, NetSeatInfo>(); // 房主手动添加的 AI
    readonly Dictionary<string, Conn> _spectatorConns =
        new Dictionary<string, Conn>(); // token -> 观战连接
    readonly Dictionary<string, int> _spectatorView =
        new Dictionary<string, int>();  // token -> 视角座位
    readonly Dictionary<string, string> _spectatorNames =
        new Dictionary<string, string>(); // token -> 观战昵称（局域网）
    readonly Dictionary<string, int> _spectatorIds =
        new Dictionary<string, int>();    // token -> 观战编号（局域网）
    int _spectatorSeq;
    long _emoteAtMs; // 本机发表情限速（2 秒 1 条，与服务器一致）
    readonly HashSet<int> _inviteSeats = new HashSet<int>(); // 开了邀请观战的座位
    Conn _guestConn;
    // 在线联机状态（与局域网共用 hosting/guest 状态机）
    public bool OnlineMode;
    public string OnlineRoomCode = "";
    public string OnlinePassword = "";
    public struct OnlineRoomInfo
    {
        public string Code, Name;
        public int Players;
        public bool Locked;
        public bool Started; // 对局中
        public int Seats;    // 已占座位数 0-4（含 AI）
        public long UpdatedAt; // 服务器活跃时间（可选字段，缺失 0）
    }
    static string Sha256Hex(string text)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(
                System.Text.Encoding.UTF8.GetBytes(text ?? ""));
            var sb = new StringBuilder();
            foreach (byte b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
    // 主通道 wss（服务器域名已有 https/wss 反代）；原生端
    // IP 直连优先、wss 回退（OnlineRelay 内），地址一律
    // 走 ServerConfig（远程下发，默认常量兜底）。
    // 网页版按页面协议选址：http IP 页面走明文 ws 直连 IP
    // （域名国内直连被拦时 IP 页面才能玩），https 页面
    // （Pages/域名）走 wss——https 页面浏览器禁连明文 ws，
    // http 页面连 wss 域名又会被拦，两边不能混。密码/token
    // 主通道改走 join 消息内字段（pwd/token/host），URL
    // query 同步保留一份与旧服务器双通道兼容，服务器升级
    // 后可只认 join 字段并逐步去掉 query。
#if UNITY_WEBGL
    static bool WebPageIsHttp()
    {
        string u = Application.absoluteURL ?? "";
        return u.StartsWith("http://",
            StringComparison.OrdinalIgnoreCase);
    }
#endif
    // 在线 HTTP 基址（房间列表）：原生 IP 直连；网页 http
    // 页面 IP、https 页面域名，与 WS 选址一致
    string OnlineHttpBase()
    {
#if UNITY_WEBGL
        return WebPageIsHttp()
            ? ServerConfig.HttpIpBase()
            : ServerConfig.HttpsDomainBase();
#else
        return ServerConfig.HttpIpBase();
#endif
    }
    // 原生端 HTTP 候选序：IP 仍在明文例外名单内时 IP 第一
    // （国内直连域名被拦靠它）；远程换了新 IP 时域名第一、
    // IP 兜底（新 IP http 会被系统明文例外拦，排前面只会
    // 白等超时）。网页版按页面协议单选，不走这里。
    string[] OnlineHttpCandidates(string path)
    {
        string ip = ServerConfig.HttpIpBase() + path;
        string dom = ServerConfig.HttpsDomainBase() + path;
#if UNITY_EDITOR
        if (ip.StartsWith("http:", StringComparison.OrdinalIgnoreCase))
            return new[] { dom };
#endif
        return ServerConfig.IpCleartextAllowed
            ? new[] { ip, dom } : new[] { dom, ip };
    }
    string OnlineUrl(bool host, bool fallback = false)
    {
        string url = (fallback ? OnlineServerWsFallback
                : OnlineServerWs) + OnlineRoomCode;
        // 密码/昵称只走 join 消息，query 只带 auth=1 标记新通道，
        // 不进服务器/nginx 访问日志（旧版 query 通道服务器仍兼容）
        url += host ? "?host=1&auth=1" : "?auth=1";
        return url;
    }
    string OnlinePwdHash()
    {
        return string.IsNullOrEmpty(OnlinePassword)
            ? "" : Sha256Hex(OnlinePassword);
    }
    // WS 基址走 ServerConfig（远程下发）；保留旧名字作
    // 属性，外部引用不用改
    public static string OnlineServerWs
    {
        get { return ServerConfig.WssDomainBase(); }
    }
    public static string OnlineServerWsFallback
    {
        get { return ServerConfig.WsIpBase(); }
    }
    // 手动输已锁房号密码不对：UI 据此弹密码框重试（#19）
    public string BadPasswordCode = "";
    public int BadPasswordSeq;
    OnlineRelay _relay;
    bool _onlineCreate;                 // 本次连接是建房（join 带 settings）
    RoomSettings _onlineCreateSettings; // 建房设置（撞号换号重试复用）
    int _onlineCreateTries;
    // welcome 截止：每次客人连接（局域/在线、首连/重连）
    // 都设，收到 welcome 清除。房主/服务器连上却不发
    // welcome（只回 pong/error 或干脆不回）时到期判死走
    // GuestDisconnected：首连回 idle 报错，重连计入重试
    // 次数，不再永久卡 connecting/旧座位。心跳 pong 会
    // 刷新 LastSeenMs，单靠 20 秒判死挡不住这种僵局。
    public const int WelcomeTimeoutMs = 12000;
    long _welcomeDeadlineMs;
    long _readyLobbyDueMs; // ready 限速合并的尾随 lobby 广播到期时刻
    string _guestHost = "";
    int _guestPort;
    int _reconnectTries;
    long _reconnectAtMs;
    long _heartbeatAtMs;
    bool _selftestTempNick;
    SelftestState _selftest;

    // ---------- 附近房间发现（UDP） ----------
    public readonly List<LanRoomInfo> NearbyRooms = new List<LanRoomInfo>();
    public bool DiscoveryActive { get; private set; }
    UdpClient _discoverUdp;   // 加入页监听/扫描
    UdpClient _advertiseUdp;  // 房主应答查询 + 广播房间
#if UNITY_ANDROID && !UNITY_EDITOR
    AndroidJavaObject _multicastLock; // 安卓广播接收多播锁
#endif
    string _roomId = "";
    long _nextSweepMs;
    long _nextAdvertiseMs;
    string _nearbySignature = "";

    public void Setup(IGuandanNetGame game)
    {
        gameObject.name = "GuandanMain"; // 网页 WebSocket 回调目标
        Game = game;
        Warmup(); // 启动流程已提前调过则内部直接跳过
        LoadIdentity();
        RefreshSeatsPreview();
    }

    // 网页版 WebSocket 回调（jslib SendMessage，带连接代次）：
    // 旧 socket 的 onopen/onmessage/onclose 代次对不上直接
    // 丢弃，不串扰新连接。message 格式 "<gen>|<json>"，
    // open/close 只传 "<gen>"。
    bool WebGenMatches(string genText)
    {
        int gen;
        return _relay != null
            && int.TryParse(genText, out gen)
            && gen == _relay.WebGen;
    }
    public void WebRelayOpen(string genText)
    {
        if (WebGenMatches(genText)) _relay.Connected = true;
    }
    public void WebRelayMessage(string text)
    {
        if (_relay == null || string.IsNullOrEmpty(text)) return;
        int sep = text.IndexOf('|');
        if (sep <= 0) return;
        if (!WebGenMatches(text.Substring(0, sep))) return;
        _relay.EnqueueWeb(text.Substring(sep + 1));
    }
    public void WebRelayClose(string genText)
    {
        if (!WebGenMatches(genText)) return;
        _relay.Connected = false;
        _relay.ClosedFlag = true;
    }

    // 网页切回前台（visibilitychange/pageshow/focus，jslib 挂）：
    // 后台期间浏览器挂起 WS 多半已断、Unity 循环也停了，
    // 回来立刻重连回原房间，不等心跳判死/重连计时。
    public void WebPageVisible(string unused)
    {
        OnForegroundResume();
    }

    void OnApplicationFocus(bool focused)
    {
        if (focused) OnForegroundResume();
    }

    void OnForegroundResume()
    {
        if (!OnlineMode || State != "guest") return;
        long now = Conn.NowMs();
        if (_guestConn == null)
        {
            // 已断开等重连计时：提前到现在
            if (_reconnectAtMs > 0) _reconnectAtMs = now;
            StatusText = "连接已断开，正在重连回房间…";
            LobbyChanged();
        }
        else if (now - _guestConn.LastSeenMs > 10000)
        {
            // 后台挂久了连接多半是僵尸：主动断开走重连，
            // token 不变，服务器保留座位接回原座
            StatusText = "连接已断开，正在重连回房间…";
            _guestConn.Close();
            GuestDisconnected();
        }
    }

    public bool IsHost() { return State == "hosting"; }

    // 当前是不是房主：局域网看 hosting；在线看服务器下发的
    // hostSeat 是否等于自己座位（房主掉线顺延后自动变化）。
    public bool IsRoomHost()
    {
        if (IsHost()) return true;
        return OnlineMode && State == "guest" && MySeat >= 0
            && MySeat == HostSeat;
    }

    void LoadIdentity()
    {
        Nickname = PlayerPrefs.GetString("lan_nickname", "");
        if (Nickname == "自测房主")
        {
            Nickname = ""; // 旧版自测临时昵称误落盘，清理掉
            SaveIdentity();
        }
        _token = PlayerPrefs.GetString("lan_token", "");
        if (string.IsNullOrEmpty(_token))
        {
            _token = MakeUuid();
            SaveIdentity();
        }
    }

    void SaveIdentity()
    {
        PlayerPrefs.SetString("lan_nickname", Nickname);
        PlayerPrefs.SetString("lan_token", _token);
        PlayerPrefs.Save();
    }

    static string MakeUuid()
    {
        return Guid.NewGuid().ToString();
    }

    // ---------- 重载回座（V1.6） ----------
    // 服务器 welcome 下发回座令牌（只绑该房间该座位/观战席，
    // 断线起 10 分钟过期）；本地只存房间号+令牌+刷新时刻，
    // 不存房间密码。页面被浏览器回收重载/App 重启后凭令牌
    // 自动回原座位，密码房不重输密码。主动离开/被踢/解散/
    // 回座失败清记录；结算后仍在房间不清（大厅重载还要回）。
    // 回座令牌长度上限：服务器下发异常长令牌不落盘，
    // 防 PlayerPrefs 被撑爆/本地记录被污染
    const int MaxResumeTokenLen = 512;
    string _resumeRoom = "";
    string _resumeToken = "";
    long _resumeSavedAt; // unix 秒：最后刷新时刻（活动时滑动）
    int _resumeTtl = 600;
    bool _resumeLoaded;
    bool _autoResume;    // 本次连接是启动自动回座
    public string ResumeFailedCode = ""; // 回座失败房间号，UI 预填
    public int ResumeFailedSeq;

    static long UnixNow()
    {
        return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    static bool IsRoomCode(string code)
    {
        if (code == null || code.Length != 6) return false;
        foreach (char ch in code)
            if (ch < '0' || ch > '9') return false;
        return true;
    }

    // 回座记录四键是否有任一存在（无键=从没存过/已清干净，
    // 此时不许 DeleteKey+Save 白落一次盘）
    static bool HasResumeKeys()
    {
        return PlayerPrefs.HasKey("online_resume_room")
            || PlayerPrefs.HasKey("online_resume_token")
            || PlayerPrefs.HasKey("online_resume_at")
            || PlayerPrefs.HasKey("online_resume_ttl");
    }

    void LoadResumeRecord()
    {
        if (_resumeLoaded) return;
        _resumeLoaded = true;
        if (!HasResumeKeys())
        {
            // 无回座记录：直接当空记录，不 Clear 不 Save
            _resumeRoom = "";
            _resumeToken = "";
            _resumeSavedAt = 0;
            _resumeTtl = 600;
            return;
        }
        _resumeRoom = PlayerPrefs.GetString("online_resume_room", "");
        _resumeToken = PlayerPrefs.GetString("online_resume_token", "");
        _resumeSavedAt = 0;
        long.TryParse(
            PlayerPrefs.GetString("online_resume_at", "0"),
            out _resumeSavedAt);
        _resumeTtl = PlayerPrefs.GetInt("online_resume_ttl", 600);
        if (_resumeTtl < 60 || _resumeTtl > 86400) _resumeTtl = 600;
        if (!IsRoomCode(_resumeRoom) || _resumeToken.Length < 16
            || _resumeToken.Length > MaxResumeTokenLen
            || UnixNow() - _resumeSavedAt > _resumeTtl)
            ClearResumeRecord(); // 无记录/已过期：清掉不尝试
    }

    void SaveResumeRecord(string room, string token, int ttl)
    {
        if (token == null || token.Length < 16
            || token.Length > MaxResumeTokenLen) return;
        _resumeLoaded = true;
        _resumeRoom = room;
        _resumeToken = token;
        _resumeSavedAt = UnixNow();
        if (ttl >= 60 && ttl <= 86400) _resumeTtl = ttl;
        PlayerPrefs.SetString("online_resume_room", _resumeRoom);
        PlayerPrefs.SetString("online_resume_token", _resumeToken);
        PlayerPrefs.SetString("online_resume_at",
            _resumeSavedAt.ToString());
        PlayerPrefs.SetInt("online_resume_ttl", _resumeTtl);
        PlayerPrefs.Save();
    }

    void ClearResumeRecord()
    {
        _resumeRoom = "";
        _resumeToken = "";
        _resumeSavedAt = 0;
        // 盘上本就没有回座记录键：不 DeleteKey 不 Save，
        // 免得每次冷启动/主动离开都白写一次 PlayerPrefs。
        // 有残键（过期/损坏/部分写入）才真清+落盘。
        if (!HasResumeKeys()) return;
        PlayerPrefs.DeleteKey("online_resume_room");
        PlayerPrefs.DeleteKey("online_resume_token");
        PlayerPrefs.DeleteKey("online_resume_at");
        PlayerPrefs.DeleteKey("online_resume_ttl");
        PlayerPrefs.Save();
    }

    // 在房期间活动（lobby/快照）滑动刷新时刻：长局打超过
    // 10 分钟再重载，记录不能因 welcome 时刻太旧被本地清掉；
    // 服务器侧同样以断线时刻起算过期，两边对齐
    void RefreshResumeSavedAt()
    {
        if (_resumeToken == "" || _resumeRoom != OnlineRoomCode)
            return;
        long now = UnixNow();
        if (now - _resumeSavedAt < 60) return;
        _resumeSavedAt = now;
        PlayerPrefs.SetString("online_resume_at", now.ToString());
        PlayerPrefs.Save();
    }

    // 记录是否已过期（Load 只在首次读盘时判一次，用户在
    // 入口页久等后记录可能刚过期，发送前必须复核）
    bool ResumeRecordExpired()
    {
        return _resumeToken != ""
            && UnixNow() - _resumeSavedAt > _resumeTtl;
    }

    /// <summary>已有回座记录的房间号（无/过期返回 ""）。</summary>
    public string ResumeRoomCode()
    {
        LoadResumeRecord();
        if (ResumeRecordExpired()) ClearResumeRecord();
        return _resumeRoom;
    }

    /// <summary>启动时检测回座记录并自动连回原房间原座位。
    /// 有有效记录返回 true（UI 打开在线页看回座过程）。</summary>
    public bool TryAutoResume()
    {
        if (State != "idle") return false;
        LoadResumeRecord();
        if (ResumeRecordExpired()) ClearResumeRecord();
        if (_resumeRoom == "" || _resumeToken == "") return false;
        if (Nickname.Trim().Length == 0) Nickname = "玩家";
        StopDiscovery();
        OnlinePassword = ""; // 凭令牌回座，不存不输密码
        OnlineMode = true;
        LatencyMs = -1;
        OnlineRoomCode = _resumeRoom;
        _onlineCreate = false;
        _autoResume = true;
        _reconnectTries = 0;
        ConnectOnlineGuest(false);
        StatusText = "正在回到房间 " + OnlineRoomCode + "…";
        LobbyChanged();
        return true;
    }

    // 自动回座失败（房间没了/令牌过期被拒等）：清记录，
    // 通知 UI 在在线入口预填房间号，用户可手动重进
    void AutoResumeFailed()
    {
        if (!_autoResume) return;
        _autoResume = false;
        ResumeFailedCode = OnlineRoomCode;
        ResumeFailedSeq++;
        ClearResumeRecord();
    }

    // ---------- 一键邀请（V1.6） ----------
    // 邀请链接基址走 ServerConfig 远程地址（朋友浏览器
    // 打开，不受 App 明文例外限制）；保留旧名字作属性
    public static string InvitePlayUrl
    {
        get { return ServerConfig.InvitePlayUrl(); }
    }

    /// <summary>邀请文案：含房间号和网页链接，不带房间密码。</summary>
    public static string BuildInviteText(string roomCode)
    {
        return "一起来掼蛋开房啦！房间号 " + roomCode
            + "，点链接直接进房：" + InvitePlayUrl + roomCode
            + "（用 App 的打开在线联机，点「粘贴邀请」也能填房间号）";
    }

    /// <summary>从邀请文案/链接里提取 6 位房间号。只认
    /// 三种明确形态，不拿任意 6 位数字当房间号（验证码/
    /// 日期/订单号误填会进错房）：room= 参数、「房间号」
    /// 后跟 6 位数字、整段文本恰好是 6 位数字。</summary>
    public static string ExtractRoomCode(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string trimmed = text.Trim();
        if (IsRoomCode(trimmed)) return trimmed;
        string byParam = ExtractAfterKeyword(text, "room=");
        if (byParam != "") return byParam;
        return ExtractAfterKeyword(text, "房间号");
    }

    // ---------- 局域网邀请（V1.7） ----------
    // 链接形态：.../play/?lan=1&room=343767&host=192.168.1.5&port=39127
    // 网页版点开不处理 lan 参数（局域网只能 App 内粘贴加入），
    // 房间号仍可被 ExtractRoomCode 读出。host/port 只在邀请
    // 链接内部传递，界面不再提供手动输 IP 入口。
    public static string BuildLanInviteText(string roomCode,
        string host, int port)
    {
        return "一起来掼蛋开房啦！局域网房间号 " + roomCode
            + "，连同一 WiFi 后打开 App 的局域网联机，点「粘贴邀请」"
            + "就能进房：" + InvitePlayUrl + roomCode
            + "&lan=1&host=" + host + "&port=" + port;
    }

    /// <summary>从局域网邀请文案/链接提取房主地址。
    /// 认 host=/port= 参数形态；host 须为 IPv4 字面量、
    /// port 1-65535，否则返回 false（不拿任意文本当地址）。</summary>
    public static bool ExtractLanInvite(string text,
        out string host, out int port, out string roomCode)
    {
        host = ""; port = 0;
        roomCode = ExtractRoomCode(text ?? "");
        if (string.IsNullOrEmpty(text)) return false;
        string h = ExtractParamValue(text, "host=");
        string p = ExtractParamValue(text, "port=");
        int pv;
        if (!IsIpv4Literal(h) || !int.TryParse(p, out pv)
            || pv <= 0 || pv > 65535) return false;
        host = h; port = pv;
        return true;
    }

    // 参数值：关键字后取到 & / 空白 / 标点为止
    static string ExtractParamValue(string text, string keyword)
    {
        int at = text.IndexOf(keyword,
            StringComparison.OrdinalIgnoreCase);
        if (at < 0) return "";
        int i = at + keyword.Length, start = i;
        while (i < text.Length
            && ((text[i] >= '0' && text[i] <= '9')
                || text[i] == '.')) i++;
        return text.Substring(start, i - start);
    }

    static bool IsIpv4Literal(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var parts = text.Split('.');
        if (parts.Length != 4) return false;
        foreach (var part in parts)
        {
            int v;
            if (part.Length == 0 || part.Length > 3
                || !int.TryParse(part, out v)
                || v < 0 || v > 255) return false;
        }
        return true;
    }

    // 关键字后跳过分隔符（空格/冒号等）取恰好 6 位数字；
    // 数字串长于 6 位不算（防手机号/长编号截出假房间号）
    static string ExtractAfterKeyword(string text, string keyword)
    {
        int at = text.IndexOf(keyword,
            StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            int i = at + keyword.Length;
            while (i < text.Length
                && (text[i] == ' ' || text[i] == ':' || text[i] == '：'
                    || text[i] == '=' || text[i] == '是'
                    || text[i] == '【'
                    || text[i] == '['))
                i++;
            int start = i, len = 0;
            while (start + len < text.Length
                && text[start + len] >= '0'
                && text[start + len] <= '9') len++;
            if (len == 6) return text.Substring(start, 6);
            at = text.IndexOf(keyword, at + keyword.Length,
                StringComparison.OrdinalIgnoreCase);
        }
        return "";
    }

    void RefreshSeatsPreview()
    {
        if (State != "idle") return;
        Seats = new List<NetSeatInfo>();
        for (int seat = 0; seat < 4; seat++)
            // 未建房四座全空，不预填自己
            Seats.Add(NetSeatInfo.Empty(seat));
    }

    void LobbyChanged()
    {
        if (Game != null) Game.NetLobbyChanged();
    }

    // ---------- 建房（房主） ----------

    public bool CreateRoom() { return CreateRoom(null); }

    // 在线建房（服务器权威）：随机 6 位房间号，连服务器
    // /ws/game 以 guest 身份 join（带 settings），房主身份由
    // 服务器 hostSeat 下发；房间号撞了自动换号重试。
    public bool CreateOnlineRoom(RoomSettings settings, string password = "")
    {
        if (State != "idle") return false;
        string name = Nickname.Trim();
        if (name.Length == 0)
        {
            ErrorText = "先填个昵称";
            LobbyChanged();
            return false;
        }
        Nickname = name;
        SaveIdentity();
        Mode = "full";
        ErrorText = "";
        if (settings != null)
        {
            Settings = settings.Clone();
            Settings.Sanitize();
        }
        OnlinePassword = (password ?? "").Trim();
        OnlineMode = true;
        LatencyMs = -1;
        _autoResume = false;
        ClearResumeRecord();
        OnlineRoomCode = UnityEngine.Random.Range(100000, 1000000)
            .ToString();
        _onlineCreate = true;
        _onlineCreateSettings = Settings.Clone();
        _onlineCreateTries = 0;
        _reconnectTries = 0;
        StopDiscovery();
        ConnectOnlineGuest(true);
        return true;
    }

    // 建房撞号（进了别人的房间/密码不对/满座）：换号重试
    bool RetryOnlineCreate()
    {
        if (!_onlineCreate || _onlineCreateTries >= 5) return false;
        _onlineCreateTries++;
        if (_guestConn != null)
        {
            _guestConn.SendMsg(new Dictionary<string, object>
                { { "type", "leave" } });
            _guestConn.Close();
            _guestConn = null;
        }
        string oldCode = OnlineRoomCode;
        do
        {
            OnlineRoomCode = UnityEngine.Random
                .Range(100000, 1000000).ToString();
        } while (OnlineRoomCode == oldCode); // 换号不能换回同一个
        MySeat = -1;
        HostSeat = -1;
        MyReady = false;
        IsSpectator = false;
        InGame = false;
        ConnectOnlineGuest(true);
        return true;
    }

    public bool CreateRoom(RoomSettings settings)
    {
        return CreateRoomInternal(settings);
    }

    bool CreateRoomInternal(RoomSettings settings)
    {
        if (settings != null) { Settings = settings.Clone(); Settings.Sanitize(); }
        if (State != "idle") return false;
        Mode = "full"; // 联机固定完整对局
        OnlineMode = false;
        ErrorText = "";
        string name = Nickname.Trim();
        if (name.Length == 0)
        {
            ErrorText = "先填个昵称";
            LobbyChanged();
            return false;
        }
        Nickname = name;
        SaveIdentity();
        _server = null;
        _port = 0;
        for (int p = BasePort; p < BasePort + 50; p++)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Any, p);
                listener.Start();
                _server = listener;
                _port = p;
                break;
            }
            catch (Exception) { /* 端口被占，顺延 */ }
        }
        if (_port == 0)
        {
            ErrorText = "建房失败。" + Guidance;
            _server = null;
            LobbyChanged();
            return false;
        }
        State = "hosting";
        LatencyMs = -1;
        LanRoomCode = UnityEngine.Random.Range(100000, 1000000)
            .ToString();
        MySeat = 0;
        InGame = false;
        _seatTokens.Clear(); _seatTokens[0] = _token;
        _seatNames.Clear(); _seatNames[0] = name;
        _seatAvatars.Clear(); _seatAvatars[0] = "AvatarSelf";
        _seatReady.Clear(); _seatReady[0] = true;
        _seatAi.Clear();
        _spectatorConns.Clear(); _spectatorView.Clear();
        _spectatorNames.Clear(); _spectatorIds.Clear();
        _inviteSeats.Clear(); SpectatorCount = 0;
        Spectators.Clear();
        _hostConns.Clear();
        _pending.Clear();
        HostCandidates = new List<string>();
        foreach (var ip in LocalIpv4Candidates())
            HostCandidates.Add(ip + ":" + _port);
        HostAddress = HostCandidates.Count > 0
            ? HostCandidates[0] : "本机IP:" + _port;
        StatusText = "房间已创建：还差 3 个座位，等朋友加入或点「添加 AI」";
        HostSeat = 0;
        _heartbeatAtMs = Conn.NowMs() + (long)(HeartbeatSec * 1000);
        _roomId = MakeUuid();
        StopDiscovery();
        PublishLobby();
        if (!SelftestRunning) StartAdvertiser();
        return true;
    }

    /// <summary>本地座位状态：human / ai / empty（客人侧以广播 Seats 为准）。</summary>
    public string SeatKind(int seat)
    {
        if (IsHost())
        {
            if (_seatNames.ContainsKey(seat)) return "human";
            if (_seatAi.ContainsKey(seat)) return "ai";
            return "empty";
        }
        foreach (var info in Seats)
            if (info.Seat == seat) return info.Kind;
        return "empty";
    }

    public int OccupiedCount()
    {
        int n = 0;
        for (int seat = 0; seat < 4; seat++)
            if (SeatKind(seat) != "empty") n++;
        return n;
    }

    public int EmptyCount() { return 4 - OccupiedCount(); }

    public bool CanStart()
    {
        return IsRoomHost() && !InGame && EmptyCount() == 0;
    }

    // 在线房主管理动作：发上行消息给服务器（局域网房主本地做）
    void SendOnlineHostMsg(string type, int seat = -1)
    {
        if (_guestConn == null) return;
        var msg = new Dictionary<string, object> { { "type", type } };
        if (seat >= 0) msg["seat"] = seat;
        _guestConn.SendMsg(msg);
    }

    public void OnlineKick(int seat)
    {
        if (OnlineMode && IsRoomHost() && !InGame)
            SendOnlineHostMsg("kick", seat);
    }

    // 开局前点空座换座（在线房主/玩家、局域网客人均可；
    // 局域网房主恒 0 号座不换）。只发请求不本地先改，
    // 等服务器/房主 seatChanged + lobby 广播校准 MySeat
    // 与准备状态（普通玩家换座取消准备，房主保持）。
    // AI/真人占座 UI 不给入口，权威端也会拒。
    public bool CanChangeSeat(int seat)
    {
        return State == "guest" && _guestConn != null
            && !InGame && !IsSpectator
            && MySeat >= 0 && MySeat <= 3
            && seat >= 0 && seat <= 3 && seat != MySeat
            && SeatKind(seat) == "empty";
    }

    public bool ChangeSeat(int seat)
    {
        if (!CanChangeSeat(seat)) return false;
        ErrorText = "";
        _guestConn.SendMsg(new Dictionary<string, object>
        {
            { "type", "changeSeat" }, { "seat", seat },
        });
        return true;
    }

    public void OnlineUpdateSettings(RoomSettings settings)
    {
        if (!OnlineMode || State != "guest" || !IsRoomHost() || InGame
            || settings == null || _guestConn == null) return;
        var cfg = settings.Clone();
        cfg.Sanitize();
        _guestConn.SendMsg(new Dictionary<string, object>
        {
            { "type", "settings" }, { "settings", cfg.ToDict() },
        });
    }

    // 局域网房主进房后改房间设置：本地生效 + 大厅广播同步
    // 全房（客人 GuestHandle lobby 分支套用 settings），
    // PublishLobby 同时刷新附近房间广播的设置摘要。
    // 在线房主走 OnlineUpdateSettings 发服务器，不走这里。
    public bool HostUpdateSettings(RoomSettings settings)
    {
        if (!IsHost() || InGame || settings == null) return false;
        Settings = settings.Clone();
        Settings.Sanitize();
        PublishLobby();
        return true;
    }

    public void OnlineNextRound()
    {
        if (OnlineMode && IsRoomHost())
            SendOnlineHostMsg("nextRound");
    }

    public void OnlineRestartRound()
    {
        if (OnlineMode && IsRoomHost())
            SendOnlineHostMsg("restartRound");
    }

    public bool HostAddAi(int seat)
    {
        if (OnlineMode)
        {
            if (!IsRoomHost() || InGame || seat < 0 || seat > 3
                || SeatKind(seat) != "empty") return false;
            if (!Settings.AllowAi)
            {
                ErrorText = "房主设置了禁止添加人机";
                LobbyChanged();
                return false;
            }
            ErrorText = "";
            SendOnlineHostMsg("addAi", seat);
            return true;
        }
        if (!IsHost() || InGame || seat < 1 || seat > 3
            || SeatKind(seat) != "empty") return false;
        if (!Settings.AllowAi)
        {
            ErrorText = "房主设置了禁止添加人机";
            PublishLobby();
            return false;
        }
        bool aiFemale = PickAiFemale();
        _seatAi[seat] = new NetSeatInfo
        {
            Seat = seat,
            Nickname = PickAiName(aiFemale),
            Avatar = PickAiAvatar(aiFemale),
            Human = false, Ready = true, Online = true, Kind = "ai",
        };
        ErrorText = "";
        PublishLobby();
        return true;
    }

    public bool HostRemoveAi(int seat)
    {
        if (OnlineMode)
        {
            if (!IsRoomHost() || InGame || seat < 0 || seat > 3
                || SeatKind(seat) != "ai") return false;
            ErrorText = "";
            SendOnlineHostMsg("removeAi", seat);
            return true;
        }
        if (!IsHost() || InGame || !_seatAi.ContainsKey(seat)) return false;
        _seatAi.Remove(seat);
        ErrorText = "";
        PublishLobby();
        return true;
    }

    // AI 人物成套绑定：先定性别（已有 AI 中少的一边优先，
    // 同数随机），名字与头像都从该性别池抽，不按座位强制
    bool PickAiFemale()
    {
        int male = 0, female = 0;
        foreach (var kv in _seatAi)
        {
            if (kv.Value.Avatar != null
                && kv.Value.Avatar.StartsWith("AvatarFemale"))
                female++;
            else male++;
        }
        if (male != female) return female < male;
        return UnityEngine.Random.Range(0, 2) == 0;
    }

    string PickAiName(bool female)
    {
        string[] pool = female
            ? new[] { "小花", "小雪", "朵朵", "小月", "晴晴", "小雨",
                "甜甜", "小琳", "梦琪", "晓彤", "欣怡", "婉儿",
                "小桃", "灵儿", "安安", "可可", "乐乐", "宁宁",
                "然然", "思思", "彤彤", "薇薇", "瑶瑶", "依依",
                "悠悠", "芸芸", "知知", "子衿" }
            : new[] { "大壮", "铁牛", "老根", "大山", "石头", "虎子",
                "刚子", "大强", "雷子", "山哥", "老黑", "铁山",
                "洪亮", "大海", "阿哲", "子轩", "明轩", "浩宇",
                "文博", "俊熙", "晨阳", "嘉言", "书航", "润泽",
                "天宇", "子睿", "景明", "怀远" };
        var used = new List<string>();
        foreach (var kv in _seatNames) used.Add(kv.Value);
        foreach (var kv in _seatAi) used.Add(kv.Value.Nickname);
        var choices = new List<string>();
        foreach (var n in pool) if (!used.Contains(n)) choices.Add(n);
        if (choices.Count == 0) choices.AddRange(pool);
        return choices[UnityEngine.Random.Range(0, choices.Count)];
    }

    string PickAiAvatar(bool female)
    {
        string[] pool = female
            ? new[] { "AvatarFemale1", "AvatarFemale2",
                "AvatarFemale3", "AvatarFemale4" }
            : new[] { "AvatarMale1", "AvatarMale2",
                "AvatarMale3", "AvatarMale4" };
        var used = new List<string>();
        foreach (var kv in _seatAvatars) used.Add(kv.Value);
        foreach (var kv in _seatAi) used.Add(kv.Value.Avatar);
        var choices = new List<string>();
        foreach (var a in pool) if (!used.Contains(a)) choices.Add(a);
        if (choices.Count == 0) choices.AddRange(pool);
        return choices[UnityEngine.Random.Range(0, choices.Count)];
    }

    public bool HostStartGame(bool selftest = false)
    {
        if (OnlineMode)
        {
            if (!IsRoomHost() || InGame) return false;
            if (EmptyCount() > 0)
            {
                ErrorText = "还差 " + EmptyCount()
                    + " 个座位：等朋友加入，或点空座位旁的「添加 AI」";
                LobbyChanged();
                return false;
            }
            ErrorText = "";
            SendOnlineHostMsg("start");
            return true;
        }
        if (!IsHost() || InGame || Game == null) return false;
        if (EmptyCount() > 0)
        {
            ErrorText = "还差 " + EmptyCount()
                + " 个座位：等朋友加入，或点空座位旁的「添加 AI」";
            PublishLobby();
            return false;
        }
        ErrorText = "";
        InGame = true;
        // 允许观战时开局后仍出现在附近房间（显示对局中·可观战）
        if (Settings.Spectate == "off") StopAdvertiser();
        else AdvertiseNow();
        PublishLobby();
        var names = new Dictionary<int, string>(_seatNames);
        var avatars = new Dictionary<int, string>(_seatAvatars);
        var aiNames = new Dictionary<int, string>();
        var aiAvatars = new Dictionary<int, string>();
        foreach (var kv in _seatAi)
        {
            aiNames[kv.Key] = kv.Value.Nickname;
            aiAvatars[kv.Key] = kv.Value.Avatar;
        }
        Game.NetHostStart(Mode, names, avatars, selftest, aiNames, aiAvatars);
        return true;
    }

    public void BroadcastSnapshot()
    {
        if (!IsHost() || !InGame || Game == null) return;
        foreach (var seat in new List<int>(_hostConns.Keys))
            SendSnapshotTo(seat);
        foreach (var kv in new List<KeyValuePair<string, Conn>>(_spectatorConns))
        {
            int view;
            if (!_spectatorView.TryGetValue(kv.Key, out view)) view = 0;
            var snap = Game.NetMakeSnapshot(view, OnlineSeats());
            snap["spectator"] = true;
            snap["inviteSeats"] = InviteSeatsWire();
            kv.Value.SendMsg(new Dictionary<string, object>
            {
                { "type", "snapshot" }, { "snapshot", snap },
            });
        }
    }

    /// <summary>开关邀请观战（第一视角观战者跟随邀请者视角）。</summary>
    public void SetInviteSpectator(bool on)
    {
        if (IsHost())
        {
            if (on) _inviteSeats.Add(0); else _inviteSeats.Remove(0);
            PublishLobby();
        }
        else if (_guestConn != null && !IsSpectator)
        {
            // 本地先套用（按钮即时反馈），服务器 lobby/snapshot
            // 广播 inviteSeats 再整表校准
            if (MySeat >= 0)
            {
                if (on) _inviteSeats.Add(MySeat);
                else _inviteSeats.Remove(MySeat);
            }
            _guestConn.SendMsg(new Dictionary<string, object>
            {
                { "type", "inviteSpectator" }, { "on", on },
            });
            LobbyChanged();
        }
    }

    public bool InviteSpectatorOn(int seat)
    {
        return _inviteSeats.Contains(seat);
    }

    List<object> InviteSeatsWire()
    {
        var list = new List<object>();
        foreach (int seat in _inviteSeats)
            if (seat >= 0 && seat <= 3) list.Add(seat);
        list.Sort((a, b) => ((int)a).CompareTo((int)b));
        return list;
    }

    // 客人侧套用广播的 inviteSeats（lobby/snapshot/welcome
    // 任一带字段即整表替换；字段缺失保留本地状态兼容旧版）
    void ApplyInviteSeats(Dictionary<string, object> msg)
    {
        object v;
        if (msg == null || !msg.TryGetValue("inviteSeats", out v))
            return;
        var list = v as List<object>;
        if (list == null || list.Count > 4) return;
        _inviteSeats.Clear();
        foreach (var item in list)
        {
            try
            {
                int seat = (int)Convert.ToInt64(item);
                if (seat >= 0 && seat <= 3) _inviteSeats.Add(seat);
            }
            catch (Exception) { }
        }
    }

    /// <summary>允许观战时切换视角座位（第一视角锁定不可切）。</summary>
    public void SetSpectatorView(int seat)
    {
        if (!IsSpectator || _guestConn == null) return;
        _guestConn.SendMsg(new Dictionary<string, object>
        {
            { "type", "spectateView" }, { "seat", seat },
        });
    }

    void SendSnapshotTo(int seat)
    {
        Conn conn;
        if (Game == null || !_hostConns.TryGetValue(seat, out conn)) return;
        var snap = Game.NetMakeSnapshot(seat, OnlineSeats());
        snap["inviteSeats"] = InviteSeatsWire();
        conn.SendMsg(new Dictionary<string, object>
        {
            { "type", "snapshot" }, { "snapshot", snap },
        });
    }

    List<int> OnlineSeats()
    {
        var outSeats = new List<int> { 0 };
        for (int seat = 1; seat < 4; seat++)
            if (_hostConns.ContainsKey(seat)) outSeats.Add(seat);
        return outSeats;
    }

    public void EndRoomAsHost()
    {
        if (OnlineMode)
        {
            // 在线解散：发 closeRoom，服务器全员 hostClosed；
            // 本地直接收尾回 idle（不等待回包）
            if (IsRoomHost()) SendOnlineHostMsg("closeRoom");
            GuestRoomEnded("房间已解散");
            return;
        }
        if (!IsHost()) return;
        foreach (var kv in _hostConns)
            kv.Value.SendMsg(new Dictionary<string, object>
                { { "type", "hostClosed" } });
        foreach (var kv in _spectatorConns)
            kv.Value.SendMsg(new Dictionary<string, object>
                { { "type", "hostClosed" } });
        TeardownHost();
    }

    /// <summary>房主局内返回房间：结束本局但保留房间与在线座位，
    /// 全员回大厅等待（客人取消准备，观战者保留）；掉线座位释放，
    /// 方便空座重新加入或添加 AI。客人收到 returnToRoom 后回大厅，
    /// 随后 lobby 广播 started=false 同步座位/准备状态。</summary>
    public bool HostReturnToRoom()
    {
        if (OnlineMode)
        {
            if (!IsRoomHost() || !InGame) return false;
            SendOnlineHostMsg("returnToRoom");
            return true; // 服务器广播 returnToRoom 后全员回大厅
        }
        if (!IsHost() || !InGame) return false;
        InGame = false;
        // 释放掉线座位（在线客人/观战者保留）
        foreach (int seat in new List<int>(_seatNames.Keys))
        {
            if (seat == 0 || _hostConns.ContainsKey(seat)) continue;
            _seatTokens.Remove(seat);
            _seatNames.Remove(seat);
            _seatAvatars.Remove(seat);
            _seatReady.Remove(seat);
        }
        // 准备状态重置：房主/AI 视为已准备，客人需重新准备
        foreach (int seat in new List<int>(_seatReady.Keys))
            _seatReady[seat] = seat == 0;
        ErrorText = "";
        var msg = new Dictionary<string, object>
            { { "type", "returnToRoom" } };
        foreach (var kv in _hostConns) kv.Value.SendMsg(msg);
        foreach (var kv in _spectatorConns) kv.Value.SendMsg(msg);
        if (!OnlineMode) StartAdvertiser(); // 回房间恢复附近广播
        PublishLobby();
        return true;
    }

    void TeardownHost()
    {
        LatencyMs = -1;
        _readyLobbyDueMs = 0;
        StopAdvertiser();
        if (_relay != null) { _relay.Close(); _relay = null; }
        OnlineMode = false;
        OnlineRoomCode = "";
        LanRoomCode = "";
        _onlineCreate = false;
        if (_server != null)
        {
            try { _server.Stop(); } catch (Exception) { }
            _server = null;
        }
        foreach (var kv in _hostConns) kv.Value.Close();
        foreach (var kv in _spectatorConns) kv.Value.Close();
        foreach (var c in _pending) c.Close();
        _hostConns.Clear();
        _spectatorConns.Clear(); _spectatorView.Clear();
        _spectatorNames.Clear(); _spectatorIds.Clear();
        _inviteSeats.Clear(); SpectatorCount = 0;
        Spectators.Clear();
        _pending.Clear();
        _seatTokens.Clear();
        _seatNames.Clear();
        _seatAvatars.Clear();
        _seatReady.Clear();
        _seatAi.Clear();
        State = "idle";
        MySeat = -1;
        HostSeat = 0;
        InGame = false;
        HostAddress = "";
        HostCandidates = new List<string>();
        LanRoomCode = "";
        RefreshSeatsPreview();
        LobbyChanged();
    }

    void PublishLobby()
    {
        if (!IsHost()) return;
        // 本地 Seats 恒 4 张卡（空座也显示）；广播只发已占座位，
        // 空座位不发假玩家。AI 座位按正式版字段发（human=false），
        // 另加 kind 供新版客人区分，正式版 Codable 忽略未知字段。
        Seats = new List<NetSeatInfo>();
        var wire = new List<object>();
        for (int seat = 0; seat < 4; seat++)
        {
            NetSeatInfo info;
            string name, avatar;
            bool ready;
            if (_seatNames.TryGetValue(seat, out name))
            {
                _seatAvatars.TryGetValue(seat, out avatar);
                _seatReady.TryGetValue(seat, out ready);
                info = new NetSeatInfo
                {
                    Seat = seat, Nickname = name, Avatar = avatar ?? "",
                    Human = true, Ready = ready,
                    Online = seat == 0 || _hostConns.ContainsKey(seat),
                    Kind = "human",
                };
            }
            else if (_seatAi.TryGetValue(seat, out info))
            {
                // 已是完整 NetSeatInfo
            }
            else
            {
                info = NetSeatInfo.Empty(seat);
            }
            Seats.Add(info);
            if (info.Kind != "empty") wire.Add(info.ToDict());
        }
        if (!InGame)
            StatusText = EmptyCount() == 0
                ? "座位已满，房主可以开始游戏"
                : "还差 " + EmptyCount()
                  + " 个座位：等朋友加入，或点空座位旁的「添加 AI」";
        SpectatorCount = _spectatorConns.Count;
        Spectators = new List<NetSpectatorInfo>();
        var specWire = new List<object>();
        foreach (var kv in _spectatorConns)
        {
            string sn; int sv, sid;
            _spectatorNames.TryGetValue(kv.Key, out sn);
            _spectatorView.TryGetValue(kv.Key, out sv);
            _spectatorIds.TryGetValue(kv.Key, out sid);
            Spectators.Add(new NetSpectatorInfo
            {
                Id = sid, Nickname = sn ?? "观战者", View = sv,
            });
            specWire.Add(new Dictionary<string, object>
            {
                { "id", sid }, { "name", sn ?? "观战者" },
                { "view", sv },
            });
        }
        var msg = new Dictionary<string, object>
        {
            { "type", "lobby" }, { "seats", wire },
            { "mode", Mode }, { "started", InGame },
            { "hostSeat", 0 }, // 局域网房主恒 0 号座
            { "settings", Settings.ToDict() },
            { "spectators", SpectatorCount },
            { "spectatorList", specWire },
            { "inviteSeats", InviteSeatsWire() },
        };
        foreach (var kv in _hostConns) kv.Value.SendMsg(msg);
        foreach (var kv in _spectatorConns) kv.Value.SendMsg(msg);
        AdvertiseNow(); // 人数变化立刻广播，附近列表不用等下一秒
        LobbyChanged();
    }

    void HostHandle(Conn c, Dictionary<string, object> msg)
    {
        string msgType = GuandanJson.GetString(msg, "type", "");
        if (c.Closing) return;
        // 未绑定连接只许 join/ping，防未进房者发牌/表情/改设置
        if (c.Seat == -1 && msgType != "join" && msgType != "ping")
            return;
        switch (msgType)
        {
            case "join":
                HostJoin(c, msg);
                break;
            case "ready":
                if (c.Seat >= 0)
                {
                    bool ready = GuandanJson.GetBool(
                        msg, "ready", false);
                    bool cur;
                    // 状态没变不广播：高频重复 ready 不能放大
                    // 成全房 lobby 广播
                    if (_seatReady.TryGetValue(c.Seat, out cur)
                        && cur == ready)
                        break;
                    _seatReady[c.Seat] = ready;
                    // 限速：同一连接 250ms 内只广播一次，
                    // 期间的变更合并到尾随一次广播（状态先
                    // 落账，Update 到期 PublishLobby 发最新
                    // 状态，最终状态不丢）
                    long readyNowMs = Conn.NowMs();
                    if (readyNowMs - c.LastReadyBroadcastMs >= 250)
                    {
                        c.LastReadyBroadcastMs = readyNowMs;
                        PublishLobby();
                    }
                    else
                    {
                        long due = c.LastReadyBroadcastMs + 250;
                        if (due > _readyLobbyDueMs)
                            _readyLobbyDueMs = due;
                    }
                }
                break;
            case "changeSeat":
                HostChangeSeat(c,
                    GuandanJson.GetInt(msg, "seat", -99));
                break;
            case "play":
                if (c.Seat >= 0 && Game != null)
                {
                    string intent = GuandanJson.GetString(
                        msg, "intentType", "");
                    if (intent != "trioSeq" && intent != "pairSeq")
                        intent = "";
                    string err = Game.NetRemotePlay(c.Seat,
                        ToIntList(msg, "cardIds"), intent) ?? "";
                    if (err != "")
                        c.SendMsg(new Dictionary<string, object>
                            { { "type", "error" }, { "error", err } });
                }
                break;
            case "pass":
                if (c.Seat >= 0 && Game != null)
                {
                    string err = Game.NetRemotePass(c.Seat) ?? "";
                    if (err != "")
                        c.SendMsg(new Dictionary<string, object>
                            { { "type", "error" }, { "error", err } });
                }
                break;
            case "trustee":
                if (c.Seat >= 0 && Game != null)
                    Game.NetSetTrustee(c.Seat,
                        GuandanJson.GetBool(msg, "on", false));
                break;
            case "inviteSpectator":
                if (c.Seat >= 0)
                {
                    // 同 ready：状态没变不全房广播
                    bool changed = GuandanJson.GetBool(
                            msg, "on", false)
                        ? _inviteSeats.Add(c.Seat)
                        : _inviteSeats.Remove(c.Seat);
                    if (changed) PublishLobby();
                }
                break;
            case "spectateView":
                if (Settings.Spectate == "allow")
                {
                    foreach (var kv in _spectatorConns)
                        if (kv.Value == c)
                        {
                            int v = GuandanJson.GetInt(msg, "seat", 0);
                            _spectatorView[kv.Key] =
                                Math.Max(0, Math.Min(3, v));
                            if (InGame) BroadcastSnapshot();
                            break;
                        }
                }
                break;
            case "emote":
                HostEmote(c, GuandanJson.GetString(msg, "text", ""),
                    GuandanJson.GetInt(msg, "id", -1));
                break;
            case "leave":
                HostConnClosed(c);
                c.Close();
                break;
            case "ping":
                c.SendMsg(new Dictionary<string, object>
                {
                    { "type", "pong" },
                    { "t", GuandanJson.GetLong(msg, "t", 0) },
                });
                break;
            case "pong":
                NotePong(GuandanJson.GetLong(msg, "t", 0));
                break;
        }
    }

    static List<int> ToIntList(Dictionary<string, object> msg, string key)
    {
        var outList = new List<int>();
        object v;
        if (msg.TryGetValue(key, out v))
        {
            var list = v as List<object>;
            if (list != null)
                foreach (var item in list)
                {
                    try { outList.Add((int)Convert.ToInt64(item)); }
                    catch (Exception) { }
                }
        }
        return outList;
    }

    // 局域网客人开局前换座（房主恒 0 号不参与）：目标只认
    // 1-3 号真空座，AI/真人占座拒；换座取消准备，邀请
    // 观战标记与观战视角跟人走。先 seatChanged 点对点
    // 改客人 MySeat，再 PublishLobby 全房同步。
    void HostChangeSeat(Conn c, int seat)
    {
        string err = "";
        if (InGame) err = "对局中不能换座";
        else if (c.Seat < 1 || c.Seat > 3)
            err = "观战者不能换座";
        else if (seat < 1 || seat > 3) err = "座位不对";
        else if (seat == c.Seat) err = "已经在这个座位";
        else if (SeatKind(seat) == "ai")
            err = "AI 座位不能直接换，请房主先移除 AI";
        else if (SeatKind(seat) != "empty") err = "这个座位有人";
        if (err != "")
        {
            c.SendMsg(new Dictionary<string, object>
            {
                { "type", "error" }, { "error", err },
            });
            return;
        }
        int old = c.Seat;
        MoveSeatEntry(_seatTokens, old, seat);
        MoveSeatEntry(_seatNames, old, seat);
        MoveSeatEntry(_seatAvatars, old, seat);
        _seatReady.Remove(old);
        _seatReady[seat] = false; // 换座取消准备
        _hostConns.Remove(old);
        _hostConns[seat] = c;
        c.Seat = seat;
        if (_inviteSeats.Remove(old)) _inviteSeats.Add(seat);
        foreach (string token in
            new List<string>(_spectatorView.Keys))
            if (_spectatorView[token] == old)
                _spectatorView[token] = seat;
        c.SendMsg(new Dictionary<string, object>
        {
            { "type", "seatChanged" }, { "seat", seat },
            { "hostSeat", 0 },
        });
        PublishLobby();
    }

    static void MoveSeatEntry<T>(Dictionary<int, T> dict,
        int oldSeat, int newSeat)
    {
        T value;
        if (dict.TryGetValue(oldSeat, out value))
        {
            dict.Remove(oldSeat);
            dict[newSeat] = value;
        }
    }

    void HostJoin(Conn c, Dictionary<string, object> msg)
    {
        // 已绑定座位/观战的连接重复 join 直接拒绝，保留原绑定，
        // 防一条连接占两个座位留幽灵座位
        if (c.Seat != -1)
        {
            c.SendMsg(new Dictionary<string, object>
            {
                { "type", "error" }, { "error", "已加入房间" },
            });
            return;
        }
        string name = GuandanJson.GetString(msg, "nickname", "玩家").Trim();
        if (name.Length > 24) name = name.Substring(0, 24);
        string token = GuandanJson.GetString(msg, "token", "");
        if (string.IsNullOrEmpty(token)) token = MakeUuid();
        // 重连：token 对上已分配座位则接回
        foreach (var kv in new List<KeyValuePair<int, string>>(_seatTokens))
        {
            if (kv.Key != 0 && kv.Value == token)
            {
                int s = kv.Key;
                Conn old;
                if (_hostConns.TryGetValue(s, out old) && old != c)
                {
                    old.Seat = -1; // 旧连接解绑，残余消息不再认座
                    old.CloseNow();
                }
                _hostConns[s] = c;
                c.Seat = s;
                _pending.Remove(c);
                if (name.Length > 0) _seatNames[s] = name;
                c.SendMsg(new Dictionary<string, object>
                {
                    { "type", "welcome" }, { "seat", s }, { "proto", 1 },
                    { "settings", Settings.ToDict() },
                });
                PublishLobby();
                if (InGame && Game != null)
                {
                    Game.NetSeatReconnected(s);
                    SendSnapshotTo(s);
                }
                return;
            }
        }
        if (InGame)
        {
            if (TryJoinSpectator(c, msg, token)) return;
            c.SendMsg(new Dictionary<string, object>
            {
                { "type", "error" },
                { "error", Settings.Spectate == "off"
                    ? "对局已开始，房主禁止观战" : "对局已开始，无法加入" },
            });
            c.Close();
            return;
        }
        int seat = -1;
        for (int s = 1; s < 4; s++)
            if (SeatKind(s) == "empty") { seat = s; break; }
        if (seat < 0)
        {
            if (TryJoinSpectator(c, msg, token)) return;
            c.SendMsg(new Dictionary<string, object>
            {
                { "type", "error" },
                { "error", Settings.Spectate == "off"
                    ? "座位已满，房主禁止观战"
                    : "座位已满，请房主移除一个 AI 后再加入" },
            });
            c.Close();
            return;
        }
        _seatTokens[seat] = token;
        _seatNames[seat] = name.Length > 0 ? name : "玩家" + seat;
        _seatAvatars[seat] = GuestAvatar(seat,
            GuandanJson.GetString(msg, "avatar", ""));
        _seatReady[seat] = false;
        _hostConns[seat] = c;
        c.Seat = seat;
        _pending.Remove(c);
        c.SendMsg(new Dictionary<string, object>
        {
            { "type", "welcome" }, { "seat", seat }, { "proto", 1 },
            { "settings", Settings.ToDict() },
        });
        PublishLobby();
    }

    // 观战加入：满座/对局中且房主允许观战时接纳。
    // 第一视角 = 邀请者视角（开了邀请观战的座位，无则房主），锁定；
    // 允许观战 = 默认房主视角，可用 spectateView 切换。
    bool TryJoinSpectator(Conn c, Dictionary<string, object> msg,
        string token)
    {
        if (Settings.Spectate == "off") return false;
        if (_spectatorConns.Count >= 32
            && !_spectatorConns.ContainsKey(token))
            return false; // 观战连接上限，防洪泛占满房主
        int view = 0;
        if (Settings.Spectate == "first")
        {
            foreach (int seat in _inviteSeats)
                if (_seatNames.ContainsKey(seat)) { view = seat; break; }
        }
        else
        {
            int want = GuandanJson.GetInt(msg, "spectateSeat", 0);
            view = Math.Max(0, Math.Min(3, want));
        }
        Conn old;
        if (_spectatorConns.TryGetValue(token, out old) && old != c)
        {
            old.Seat = -1;
            old.CloseNow();
        }
        _spectatorConns[token] = c;
        _spectatorView[token] = view;
        string specName = GuandanJson.GetString(
            msg, "nickname", "观战者").Trim();
        _spectatorNames[token] = specName.Length > 0
            ? specName : "观战者";
        if (!_spectatorIds.ContainsKey(token))
            _spectatorIds[token] = ++_spectatorSeq;
        c.Seat = -2;
        _pending.Remove(c);
        c.SendMsg(new Dictionary<string, object>
        {
            { "type", "welcome" }, { "seat", -2 }, { "proto", 1 },
            { "spectator", true }, { "perspective", view },
            { "settings", Settings.ToDict() },
        });
        PublishLobby();
        if (InGame && Game != null) BroadcastSnapshot();
        return true;
    }

    static string GuestAvatar(int seat, string requested)
    {
        // 客人头像不按座位强制性别：自报男/女头像都认
        // （客户端按昵称哈希选性别），音色随头像性别走
        string[] pool = { "AvatarMale1", "AvatarMale2", "AvatarMale3",
            "AvatarMale4", "AvatarFemale1", "AvatarFemale2",
            "AvatarFemale3", "AvatarFemale4" };
        foreach (var a in pool) if (a == requested) return requested;
        return "AvatarMale1";
    }

    void HostConnClosed(Conn c)
    {
        _pending.Remove(c);
        foreach (var kv in new List<KeyValuePair<string, Conn>>(_spectatorConns))
            if (kv.Value == c)
            {
                _spectatorConns.Remove(kv.Key);
                _spectatorView.Remove(kv.Key);
                _spectatorNames.Remove(kv.Key);
                _spectatorIds.Remove(kv.Key);
                PublishLobby();
                return;
            }
        Conn current;
        if (c.Seat < 0 || !_hostConns.TryGetValue(c.Seat, out current)
            || current != c) return;
        int seat = c.Seat;
        _hostConns.Remove(seat);
        if (InGame)
        {
            if (Game != null) Game.NetSeatDisconnected(seat);
        }
        else
        {
            _seatTokens.Remove(seat);
            _seatNames.Remove(seat);
            _seatAvatars.Remove(seat);
            _seatReady.Remove(seat);
        }
        PublishLobby();
    }

    // ---------- 加入房间（客人） ----------

    // 粘贴局域网邀请加入：链接带房主地址，解析后直连；
    // 解析不出地址（只有房间号）时按号匹配附近发现结果
    public bool JoinLanInvite(string text)
    {
        string host, code;
        int port;
        if (ExtractLanInvite(text, out host, out port, out code))
        {
            LanRoomCode = code;
            return JoinHostPort(host, port);
        }
        code = ExtractRoomCode(text ?? "");
        if (code != "") return JoinNearbyByCode(code);
        ErrorText = "剪贴板里没找到局域网邀请，请重新复制再粘贴";
        LobbyChanged();
        return false;
    }

    // 输 6 位房间号加入：按号匹配附近发现到的房间直连；
    // 没发现（不在同一 WiFi/房主旧版无房间号）明确提示，
    // 不冒充已加入。发现列表由加入页 StartDiscovery 维护。
    public bool JoinNearbyByCode(string roomCode)
    {
        string code = (roomCode ?? "").Trim();
        if (!IsRoomCode(code))
        {
            ErrorText = "房间号是 6 位数字";
            LobbyChanged();
            return false;
        }
        foreach (var r in NearbyRooms)
            if (r.Code == code)
            {
                LanRoomCode = code;
                return JoinHostPort(r.Host, r.Port);
            }
        ErrorText = "没找到房间 " + code
            + "，确认与房主连同一 WiFi，再点刷新试试";
        LobbyChanged();
        return false;
    }

    public bool JoinHostPort(string host, int port)
    {
        if (State != "idle")
        {
            ErrorText = "已在房间中，先离开当前房间再加入";
            LobbyChanged();
            return false;
        }
        string name = Nickname.Trim();
        if (name.Length == 0)
        {
            ErrorText = "先填个昵称";
            LobbyChanged();
            return false;
        }
        if (string.IsNullOrEmpty(host) || port <= 0 || port > 65535)
        {
            ErrorText = "邀请链接不对，重新复制再粘贴";
            LobbyChanged();
            return false;
        }
        Nickname = name;
        SaveIdentity();
        OnlineMode = false;
        StopDiscovery();
        _guestHost = host;
        _guestPort = port;
        _reconnectTries = 0;
        ConnectGuest();
        return true;
    }

    // 在线加入：输 6 位房间号，连服务器后发 join（服务器权威）
    public bool JoinOnlineRoom(string roomCode, string password = "")
    {
        if (State != "idle")
        {
            ErrorText = "已在房间中，先离开当前房间再加入";
            LobbyChanged();
            return false;
        }
        string name = Nickname.Trim();
        if (name.Length == 0)
        {
            ErrorText = "先填个昵称";
            LobbyChanged();
            return false;
        }
        string code = (roomCode ?? "").Trim();
        bool digits = code.Length == 6;
        if (digits)
            foreach (char ch in code)
                if (ch < '0' || ch > '9') digits = false;
        if (!digits)
        {
            ErrorText = "房间号是 6 位数字";
            LobbyChanged();
            return false;
        }
        Nickname = name;
        SaveIdentity();
        StopDiscovery();
        LoadResumeRecord();
        // 手动加入：过期令牌不随 join 发送（服务器会按回座
        // 失败拒绝，手动输号反而进不去），清掉走普通加入
        if (_resumeRoom != code || ResumeRecordExpired())
            ClearResumeRecord();
        _autoResume = false;
        OnlinePassword = (password ?? "").Trim();
        OnlineMode = true;
        LatencyMs = -1;
        OnlineRoomCode = code;
        _onlineCreate = false;
        _reconnectTries = 0;
        ConnectOnlineGuest(false);
        return true;
    }

    void ConnectOnlineGuest(bool create)
    {
        ErrorText = "";
        StatusText = create ? "正在创建房间…" : "正在连接房间…";
        if (_guestConn != null) _guestConn.Close();
        if (_relay != null) { _relay.Close(); _relay = null; }
        LatencyMs = -1; // 离房/重连延迟清零，不显示旧房间数值
#if UNITY_WEBGL
        // 网页按页面协议：http IP 页面 ws 直连 IP，
        // https 页面 wss 域名（浏览器混合内容限制）
        _relay = new OnlineRelay(OnlineUrl(create, WebPageIsHttp()));
#else
        // 原生端排序同 OnlineHttpCandidates：IP 在明文例外
        // 名单内时 IP 直连优先（域名国内直连被拦时不用先等
        // wss 超时），失败回退域名 wss；远程换新 IP 后域名
        // 主通道、IP 兜底（新 IP ws 会被系统拦，连接阶段
        // 快速失败再回退，不干等）
        if (ServerConfig.IpCleartextAllowed)
            _relay = new OnlineRelay(OnlineUrl(create, true),
                OnlineUrl(create));
        else
            _relay = new OnlineRelay(OnlineUrl(create),
                OnlineUrl(create, true));
#endif
        // 旧中继端点才用得上：信封 from=join token（重连同
        // id，服务器据此绑连接定向回包）、to="host" 上行；
        // 现行 /ws/game 裸发，此配置不生效
        _relay.ConfigureRelayEnvelope(_token, "host");
        _guestConn = new Conn(_relay);
        // 新进房先清掉上一房间的 hostSeat，等 welcome 下发；
        // 重连（MySeat 已有）保留，免房主按钮闪没
        if (MySeat < 0) HostSeat = -1;
        State = MySeat < 0 ? "connecting" : "guest";
        // 首连与重连都设 welcome 截止（重连 State=guest
        // 以前不设，服务器只回 pong/error 就永久停旧座位）
        _welcomeDeadlineMs = Conn.NowMs() + WelcomeTimeoutMs;
        _heartbeatAtMs = Conn.NowMs() + (long)(HeartbeatSec * 1000);
        LobbyChanged();
    }

    void ConnectGuest()
    {
        ErrorText = "";
        StatusText = "正在连接房间…";
        LatencyMs = -1;
        if (_guestConn != null) _guestConn.Close();
        var client = new TcpClient();
        IAsyncResult connectResult = null;
        try { connectResult = client.BeginConnect(_guestHost, _guestPort, null, null); }
        catch (Exception) { /* Conn 标记 Closed，Update 里判连接失败 */ }
        _guestConn = new Conn(client, connectResult);
        HostSeat = 0; // 局域网房主恒 0 号座，清在线残留
        State = MySeat < 0 ? "connecting" : "guest";
        // 局域网同样设 welcome 截止：TCP 连上但房主不发
        // welcome（或只回 pong）到期判死，不永久卡连接中
        _welcomeDeadlineMs = Conn.NowMs() + WelcomeTimeoutMs;
        _heartbeatAtMs = Conn.NowMs() + (long)(HeartbeatSec * 1000);
        LobbyChanged();
    }

    public void ToggleReady()
    {
        if (State != "guest" || _guestConn == null) return;
        MyReady = !MyReady;
        _guestConn.SendMsg(new Dictionary<string, object>
        {
            { "type", "ready" }, { "ready", MyReady },
        });
    }

    // 快捷表情/短语白名单（与服务器 EMOTES 同表，下标即协议
    // emote id：0..5 emoji 只配音效，6..11 短语配人物语音，
    // 各端按 id 本地播、不传音频）
    public static readonly string[] EmoteTexts =
    {
        "👍", "😂", "😡", "🎉", "😭", "🤔",
        "打得好", "快点吧", "哈哈", "厉害", "别走", "再来一局",
    };

    /// <summary>text 反查 emote id，不在白名单返回 -1。</summary>
    public static int EmoteIdOf(string text)
    {
        if (text == null) return -1;
        for (int i = 0; i < EmoteTexts.Length; i++)
            if (EmoteTexts[i] == text) return i;
        return -1;
    }

    // id/text 互校：id 合法且与 text 一致用 id；id 合法但
    // text 不一致/缺失以 id 为准补 text；id 非法按 text 反查。
    // 都不行返回 -1（调用方丢弃）。
    static int ResolveEmote(int emoteId, ref string text)
    {
        if (emoteId >= 0 && emoteId < EmoteTexts.Length)
        {
            text = EmoteTexts[emoteId];
            return emoteId;
        }
        return EmoteIdOf(text != null ? text.Trim() : null);
    }

    /// <summary>发表情/短语：在线发服务器转发，局域网客人发房主、
    /// 房主本地广播；2 秒限速（本地先拦，服务器/房主再拦）。
    /// 协议带 id+text（text 兼容旧端气泡显示）。</summary>
    public bool SendEmote(string text)
    {
        int emoteId = EmoteIdOf(text);
        if (emoteId < 0) return false;
        long now = Conn.NowMs();
        if (now - _emoteAtMs < 2000) return false;
        _emoteAtMs = now;
        if (IsHost())
        {
            BroadcastEmote(0, Nickname, text, false, emoteId);
            return true;
        }
        if (_guestConn == null) return false;
        _guestConn.SendMsg(new Dictionary<string, object>
        {
            { "type", "emote" }, { "id", emoteId },
            { "text", text },
        });
        return true;
    }

    void BroadcastEmote(int seat, string name, string text,
        bool spectator, int emoteId)
    {
        var msg = new Dictionary<string, object>
        {
            { "type", "emote" }, { "seat", seat },
            { "name", name }, { "id", emoteId },
            { "text", text }, { "spectator", spectator },
        };
        foreach (var kv in _hostConns) kv.Value.SendMsg(msg);
        foreach (var kv in _spectatorConns) kv.Value.SendMsg(msg);
        if (Game != null)
            Game.NetEmote(seat, name, text, spectator, emoteId);
    }

    // 局域网房主转发客人/观战表情（同样白名单+2 秒限速）
    readonly Dictionary<string, long> _emoteAtByToken =
        new Dictionary<string, long>();
    void HostEmote(Conn c, string text, int emoteId)
    {
        emoteId = ResolveEmote(emoteId, ref text);
        if (emoteId < 0) return;
        string key = c.Seat >= 0 ? "seat" + c.Seat : "spec" + c.GetHashCode();
        long now = Conn.NowMs(), last;
        if (_emoteAtByToken.TryGetValue(key, out last)
            && now - last < 2000) return;
        _emoteAtByToken[key] = now;
        if (c.Seat >= 0)
        {
            string name;
            _seatNames.TryGetValue(c.Seat, out name);
            BroadcastEmote(c.Seat, name ?? "玩家", text, false,
                emoteId);
        }
        else
        {
            foreach (var kv in _spectatorConns)
                if (kv.Value == c)
                {
                    string name;
                    _spectatorNames.TryGetValue(kv.Key, out name);
                    BroadcastEmote(-2, name ?? "观战者", text, true,
                        emoteId);
                    break;
                }
        }
    }

    /// <summary>房主移除观战者（在线发服务器，局域网本地踢）。</summary>
    public void KickSpectator(int id)
    {
        if (OnlineMode)
        {
            if (IsRoomHost() && _guestConn != null)
                _guestConn.SendMsg(new Dictionary<string, object>
                {
                    { "type", "kickSpectator" }, { "id", id },
                });
            return;
        }
        if (!IsHost()) return;
        foreach (var kv in new List<KeyValuePair<string, Conn>>(
                     _spectatorConns))
        {
            int sid;
            if (_spectatorIds.TryGetValue(kv.Key, out sid)
                && sid == id)
            {
                kv.Value.SendMsg(new Dictionary<string, object>
                {
                    { "type", "kicked" },
                    { "error", "你已被房主移出房间" },
                });
                _spectatorConns.Remove(kv.Key);
                _spectatorView.Remove(kv.Key);
                _spectatorNames.Remove(kv.Key);
                _spectatorIds.Remove(kv.Key);
                kv.Value.Close();
                PublishLobby();
                if (InGame) BroadcastSnapshot();
                break;
            }
        }
    }

    static List<NetSpectatorInfo> ParseSpectatorList(
        Dictionary<string, object> msg)
    {
        var outList = new List<NetSpectatorInfo>();
        object v;
        if (!msg.TryGetValue("spectatorList", out v)) return outList;
        var list = v as List<object>;
        if (list == null) return outList;
        foreach (var item in list)
        {
            if (outList.Count >= 128) break;
            var d = item as Dictionary<string, object>;
            if (d == null) continue;
            string specName = GuandanJson.GetString(
                d, "name", "观战者");
            if (specName.Length > 24)
                specName = specName.Substring(0, 24);
            outList.Add(new NetSpectatorInfo
            {
                Id = GuandanJson.GetInt(d, "id", 0),
                Nickname = specName,
                View = Math.Max(0, Math.Min(3,
                    GuandanJson.GetInt(d, "view", 0))),
            });
        }
        return outList;
    }

    // intentType 仅歧义牌型需要（跟钢板传 "trioSeq"）；空则
    // 不带字段，旧服务器/旧房主按默认判定（连对）兼容。
    public void GuestSendPlay(List<int> cardIds,
        string intentType = "")
    {
        if (_guestConn != null)
        {
            var ids = new List<object>();
            if (cardIds != null) foreach (var id in cardIds) ids.Add(id);
            var msg = new Dictionary<string, object>
            {
                { "type", "play" }, { "cardIds", ids },
            };
            if (!string.IsNullOrEmpty(intentType))
                msg["intentType"] = intentType;
            _guestConn.SendMsg(msg);
        }
    }

    public void GuestSendPass()
    {
        if (_guestConn != null)
            _guestConn.SendMsg(new Dictionary<string, object>
                { { "type", "pass" } });
    }

    public void GuestSendTrustee(bool on)
    {
        if (_guestConn != null)
            _guestConn.SendMsg(new Dictionary<string, object>
            {
                { "type", "trustee" }, { "on", on },
            });
    }

    // 断线重连中（连接已断、等下一次重试或重试连接中）：
    // UI 据此让返回/离开直接退出，不绕确认窗、不被重连提示挡
    public bool IsReconnecting
    {
        get
        {
            return State == "guest" && _reconnectTries > 0
                && (_guestConn == null || _welcomeDeadlineMs > 0);
        }
    }

    public void LeaveRoom()
    {
        if (SelftestRunning) CancelSelftest();
        if (OnlineMode) ClearResumeRecord(); // 主动离开不再回座
        if (OnlineMode && IsRoomHost() && !InGame)
        {
            EndRoomAsHost(); // 大厅解散房间
            StatusText = "房间已解散";
            LobbyChanged();
        }
        else if (IsHost())
        {
            EndRoomAsHost();
            StatusText = "房间已解散";
            LobbyChanged();
        }
        else if (State == "guest" || State == "connecting")
        {
            if (_guestConn != null)
                _guestConn.SendMsg(new Dictionary<string, object>
                    { { "type", "leave" } });
            GuestRoomEnded("已离开房间");
        }
    }


    // 快照整帧范围校验：座位/counts/数组长度/牌 id 等任一
    // 非法整帧丢弃（不套用、不崩），等下一帧正常快照。
    // 只校验已出现字段的范围，核心字段（phase/yourSeat/
    // counts/handIds）缺失视为非法。牌 id 0..107（两副牌）。
    public static bool ValidateSnapshot(
        Dictionary<string, object> snap)
    {
        if (snap == null) return false;
        string phase = GuandanJson.GetString(snap, "phase", "");
        if (phase != "dealing" && phase != "playing"
            && phase != "tribute" && phase != "settlement")
            return false;
        // yourSeat 用 long 查范围：GetInt 强转会把
        // 4294967297 之类大数截断回绕成合法座位
        object yourSeatObj;
        long yourSeatVal;
        if (!snap.TryGetValue("yourSeat", out yourSeatObj)
            || !ValidIntValue(yourSeatObj, out yourSeatVal)
            || yourSeatVal < 0 || yourSeatVal > 3)
            return false;
        object specFlag;
        if (snap.TryGetValue("spectator", out specFlag)
            && specFlag != null && !(specFlag is bool))
            return false;
        if (!ValidIntArray(snap, "counts", 4, 4, 0, 27, false))
            return false;
        if (!snap.ContainsKey("handIds")
            || !ValidCardIds(snap, "handIds", 27)) return false;
        if (!ValidCardIds(snap, "partnerHandIds", 27)) return false;
        if (!ValidCardIds(snap, "lastPlayIds", 27)) return false;
        if (!ValidIntArray(snap, "finished", 0, 4, 0, 3, true))
            return false;
        if (!ValidIntArray(snap, "humanSeats", 0, 4, 0, 3, true))
            return false;
        if (!ValidIntArray(snap, "trusteeSeats", 0, 4, 0, 3, true))
            return false;
        if (!ValidIntArray(snap, "manualTrusteeSeats",
                0, 4, 0, 3, true)) return false;
        if (!ValidIntArray(snap, "disconnectedSeats",
                0, 4, 0, 3, true)) return false;
        if (!ValidIntArray(snap, "onlineSeats", 0, 4, 0, 3, true))
            return false;
        if (!ValidIntArray(snap, "inviteSeats", 0, 4, 0, 3, true))
            return false;
        if (!ValidIntArray(snap, "teamLevelIdx", 0, 2, 0, 12, false)
            || (snap.ContainsKey("teamLevelIdx")
                && !ValidIntArray(snap, "teamLevelIdx",
                    2, 2, 0, 12, false)))
            return false;
        if (!ValidSeatField(snap, "currentSeat", -1, 3)) return false;
        if (!ValidSeatField(snap, "firstMarkSeat", -1, 3)) return false;
        if (!ValidSeatField(snap, "aiThinkingSeat", -1, 3)) return false;
        if (!ValidSeatField(snap, "lastPlaySeat", -1, 3)) return false;
        if (!ValidSeatField(snap, "hostSeat", 0, 3)) return false;
        if (!ValidIntField(snap, "roundLevel", 2, 14))
            return false;
        if (!ValidIntField(snap, "countdown", 0, 3600))
            return false;
        if (!ValidIntField(snap, "spectators", 0, 10000))
            return false;
        if (!ValidIntField(snap, "roundsPlayed", 0, 100000))
            return false;
        // names/avatars 出现时须为 4 个短字符串
        foreach (string key in new[] { "names", "avatars" })
        {
            object v;
            if (!snap.TryGetValue(key, out v)) continue;
            var list = v as List<object>;
            if (list == null || list.Count != 4) return false;
            foreach (var item in list)
            {
                var str = item as string;
                if (str == null || str.Length > 64) return false;
            }
        }
        // tablePlays：至多 4 家，座位不重复，牌 id 合法
        object tpObj;
        if (snap.TryGetValue("tablePlays", out tpObj))
        {
            var list = tpObj as List<object>;
            if (list == null || list.Count > 4) return false;
            var seenSeats = new HashSet<int>();
            foreach (var item in list)
            {
                var d = item as Dictionary<string, object>;
                if (d == null) return false;
                long seat = GuandanJson.GetLong(d, "seat", -99);
                if (seat < 0 || seat > 3
                    || !seenSeats.Add((int)seat))
                    return false;
                if (!ValidCardIds(d, "cardIds", 27)) return false;
            }
        }
        // voices：条数/座位/key 长度上限
        object voicesObj;
        if (snap.TryGetValue("voices", out voicesObj))
        {
            var list = voicesObj as List<object>;
            if (list == null || list.Count > 64) return false;
            foreach (var item in list)
            {
                var d = item as Dictionary<string, object>;
                if (d == null) return false;
                long seat = GuandanJson.GetLong(d, "seat", -99);
                if (seat < 0 || seat > 3) return false;
                if (GuandanJson.GetString(d, "key", "").Length > 32)
                    return false;
            }
        }
        // bubble：键须为座位号 0..3，文本限长
        object bubbleObj;
        if (snap.TryGetValue("bubble", out bubbleObj))
        {
            var d = bubbleObj as Dictionary<string, object>;
            if (d == null || d.Count > 4) return false;
            foreach (var kv in d)
            {
                int seat;
                if (!int.TryParse(kv.Key, out seat)
                    || seat < 0 || seat > 3) return false;
                var str = kv.Value as string;
                if (str == null || str.Length > 64) return false;
            }
        }
        // spectatorList 条数上限
        object specObj;
        if (snap.TryGetValue("spectatorList", out specObj))
        {
            var list = specObj as List<object>;
            if (list == null || list.Count > 128) return false;
        }
        // event 牌 id 合法
        object evObj;
        if (snap.TryGetValue("event", out evObj) && evObj != null)
        {
            var d = evObj as Dictionary<string, object>;
            if (d == null) return false;
            if (!ValidCardIds(d, "cardIds", 27)) return false;
            long seat = GuandanJson.GetLong(d, "seat", 0);
            if (seat < -2 || seat > 3) return false;
        }
        // settlement 内部字段：以前整段未校验，finished
        // 负值/重复、partnerRank/up/roundLevelAfter 超界
        // 直达结算文案（fin[0] 负值曾可负下标崩）。出现
        // 时逐项查范围，缺失字段走消费端默认值兼容旧服；
        // settlement 本身不是字典视为非法整帧丢弃。
        object settleObj;
        if (snap.TryGetValue("settlement", out settleObj)
            && settleObj != null)
        {
            var sd = settleObj as Dictionary<string, object>;
            if (sd == null) return false;
            if (!ValidIntArray(sd, "finished", 0, 4, 0, 3, true))
                return false;
            if (!ValidIntField(sd, "winTeam", 0, 1))
                return false;
            if (sd.ContainsKey("matchWinner") && !ValidIntField(sd, "matchWinner", 0, 1))
                return false;
            if (!ValidIntField(sd, "partnerRank", 1, 4))
                return false;
            if (!ValidIntField(sd, "up", 0, 3)) return false;
            if (!ValidIntField(sd, "bombCount", 0, 32))
                return false;
            if (!ValidIntField(sd, "roundLevelAfter", 2, 14))
                return false;
            object mw;
            if (sd.TryGetValue("matchWin", out mw)
                && mw != null && !(mw is bool)) return false;
        }
        return true;
    }

    // yourSeat 与本机身份核对：玩家快照 yourSeat 必须等于
    // welcome 分配的 MySeat，否则 handIds 是他人手牌，
    // 整帧丢弃不显示；观战者（MySeat=-2）yourSeat 是观
    // 战视角座位，任一 0..3 合法（ValidateSnapshot 已查
    // 范围）。未分配座位（connecting）不接受快照。
    // 玩家收到 spectator=true 的快照同样丢弃，防被降级
    // 成观战视角看他人手牌。
    public bool SnapshotSeatMatches(
        Dictionary<string, object> snap)
    {
        if (snap == null) return false;
        long yourSeat = GuandanJson.GetLong(snap, "yourSeat", -99);
        if (yourSeat < 0 || yourSeat > 3) return false;
        if (IsSpectator || MySeat == -2) return true;
        if (MySeat < 0 || MySeat > 3) return false;
        if (yourSeat != MySeat) return false;
        return !GuandanJson.GetBool(snap, "spectator", false);
    }

    // partnerHandIds 只在「自己已出完且对家未出完」时
    // 合法可见（房主 NetMakeSnapshot 同口径），结算阶段
    // 全员出完后展示不算泄牌。其余情况把该字段剥掉再
    // 套用：不显示他人手牌，也不因这一字段整帧丢弃
    // 冻住牌桌（服务器若在别的阶段带了它，只是不显示）。
    public static void StripIllegalPartnerHand(
        Dictionary<string, object> snap)
    {
        if (snap == null) return;
        object v;
        if (!snap.TryGetValue("partnerHandIds", out v)) return;
        var list = v as List<object>;
        if (list == null || list.Count == 0) return;
        if (GuandanJson.GetString(snap, "phase", "")
                == "settlement")
            return;
        long yourSeat = GuandanJson.GetLong(snap, "yourSeat", -99);
        var finished = new bool[4];
        object finObj;
        var finList = snap.TryGetValue("finished", out finObj)
            ? finObj as List<object> : null;
        if (finList != null)
            foreach (var item in finList)
            {
                long n;
                if (ValidIntValue(item, out n)
                    && n >= 0 && n <= 3)
                    finished[(int)n] = true;
            }
        bool allowed = yourSeat >= 0 && yourSeat <= 3
            && finished[(int)yourSeat]
            && !finished[(int)((yourSeat + 2) % 4)];
        if (!allowed) snap.Remove("partnerHandIds");
    }

    // 数值元素校验：只认 JSON 数字（解析后 long/double）
    // 与本地合成 int；bool/string/容器/null 一律非法。
    // 用 long 查范围，防 (int) 强转把大数截断回绕成
    // 合法值（如 4294967296 回绕成 0 座位）。
    static bool ValidIntValue(object item, out long n)
    {
        n = 0;
        if (item == null || item is bool || item is string
            || item is Dictionary<string, object>
            || item is List<object>)
            return false;
        if (item is double || item is float)
        {
            double dv = Convert.ToDouble(item);
            if (double.IsNaN(dv) || double.IsInfinity(dv))
                return false;
        }
        try { n = Convert.ToInt64(item); }
        catch (Exception) { return false; }
        return true;
    }

    // 字段出现时须为范围内整数，缺失/null 放行（消费端
    // 默认值，兼容旧服把可选字段发成 null）
    static bool ValidIntField(Dictionary<string, object> d,
        string key, int min, int max)
    {
        object v;
        if (!d.TryGetValue(key, out v) || v == null) return true;
        long n;
        return ValidIntValue(v, out n) && n >= min && n <= max;
    }

    static bool ValidSeatField(Dictionary<string, object> d,
        string key, int min, int max)
    {
        return ValidIntField(d, key, min, max);
    }

    static bool ValidIntArray(Dictionary<string, object> d,
        string key, int minCount, int maxCount,
        int minVal, int maxVal, bool unique)
    {
        object v;
        if (!d.TryGetValue(key, out v))
            return minCount == 0;
        var list = v as List<object>;
        if (list == null || list.Count < minCount
            || list.Count > maxCount) return false;
        var seen = new HashSet<int>();
        foreach (var item in list)
        {
            long n;
            if (!ValidIntValue(item, out n)) return false;
            if (n < minVal || n > maxVal) return false;
            // 已查范围在 int 界内，强转安全
            if (unique && !seen.Add((int)n)) return false;
        }
        return true;
    }

    static bool ValidCardIds(Dictionary<string, object> d,
        string key, int maxCount)
    {
        return ValidIntArray(d, key, 0, maxCount, 0, 107, true);
    }

    void GuestHandle(Dictionary<string, object> msg)
    {
        switch (GuandanJson.GetString(msg, "type", ""))
        {
            case "welcome":
            {
                int welcomeSeat = GuandanJson.GetInt(msg, "seat", -99);
                if (welcomeSeat < -2 || welcomeSeat > 3
                    || welcomeSeat == -1)
                    break; // 非法座位整帧丢弃，等连接超时收尾
                MySeat = welcomeSeat;
                ApplyInviteSeats(msg);
                IsSpectator = GuandanJson.GetBool(msg, "spectator", false)
                    || MySeat == -2;
                SpectatorPerspective = Math.Max(0, Math.Min(3,
                    GuandanJson.GetInt(msg, "perspective", 0)));
                object setObj;
                if (msg.TryGetValue("settings", out setObj))
                    Settings = RoomSettings.FromDict(
                        setObj as Dictionary<string, object>);
                if (msg.ContainsKey("hostSeat"))
                {
                    int hs = GuandanJson.GetInt(msg, "hostSeat", 0);
                    if (hs >= 0 && hs <= 3) HostSeat = hs;
                }
                State = "guest";
                _reconnectTries = 0;
                _welcomeDeadlineMs = 0;
                _autoResume = false;
                if (_onlineCreate && MySeat != 0
                    && RetryOnlineCreate())
                    break; // 撞号进了别人的房间：换号重试，
                           // 本帧令牌不存（是别人房间的回座令牌）
                if (OnlineMode && OnlineRoomCode != "")
                {
                    string rt = GuandanJson.GetString(
                        msg, "resumeToken", "");
                    if (rt.Length >= 16
                        && rt.Length <= MaxResumeTokenLen)
                        SaveResumeRecord(OnlineRoomCode, rt,
                            GuandanJson.GetInt(msg, "resumeTtl", 600));
                }
                if (_onlineCreate)
                {
                    _onlineCreate = false;
                    HostAddress = "房间号 " + OnlineRoomCode;
                }
                StatusText = IsSpectator ? "观战中"
                    : InGame ? "已重连回对局"
                    : IsRoomHost()
                        ? "房间已创建，把房间号 " + OnlineRoomCode
                            + " 发给朋友加入"
                        : "已加入房间，点准备等房主开始";
                LobbyChanged();
                break;
            }
            case "seatChanged":
            {
                // 换座成功：先改 MySeat，随后 lobby 广播按新
                // 座位同步准备状态（MyReady 在 lobby 分支校准）
                int newSeat = GuandanJson.GetInt(msg, "seat", -99);
                if (newSeat < 0 || newSeat > 3 || IsSpectator)
                    break;
                MySeat = newSeat;
                if (msg.ContainsKey("hostSeat"))
                {
                    int hs = GuandanJson.GetInt(
                        msg, "hostSeat", HostSeat);
                    if (hs >= 0 && hs <= 3) HostSeat = hs;
                }
                ErrorText = "";
                LobbyChanged();
                break;
            }
            case "lobby":
            {
                RefreshResumeSavedAt();
                object seatsObj;
                if (msg.TryGetValue("seats", out seatsObj))
                    Seats = NormalizeWireSeats(seatsObj as List<object>);
                if (msg.ContainsKey("mode"))
                    Mode = GuandanJson.GetString(msg, "mode", Mode);
                bool wasInGame = InGame;
                if (msg.ContainsKey("started"))
                    InGame = GuandanJson.GetBool(msg, "started", false);
                object setObj2;
                if (msg.TryGetValue("settings", out setObj2))
                    Settings = RoomSettings.FromDict(
                        setObj2 as Dictionary<string, object>);
                SpectatorCount = Math.Max(0, Math.Min(10000,
                    GuandanJson.GetInt(msg, "spectators", 0)));
                Spectators = ParseSpectatorList(msg);
                ApplyInviteSeats(msg);
                if (Spectators.Count > 0)
                    SpectatorCount = Spectators.Count;
                if (msg.ContainsKey("hostSeat"))
                {
                    int hs = GuandanJson.GetInt(
                        msg, "hostSeat", HostSeat);
                    if (hs >= 0 && hs <= 3) HostSeat = hs;
                }
                foreach (var s in Seats)
                    if (s.Seat == MySeat) MyReady = s.Ready;
                if (OnlineMode && !InGame && State == "guest")
                    StatusText = EmptyCount() == 0
                        ? "座位已满，房主可以开始游戏"
                        : "还差 " + EmptyCount()
                            + (IsRoomHost()
                                ? " 个座位：等朋友加入，或点空座位旁的「添加 AI」"
                                : " 个座位：等朋友加入，或点空座位换座");
                if (wasInGame && !InGame && Game != null)
                {
                    // 房主已结束本局回房间（returnToRoom 未达时靠
                    // started=false 兜底，避免客人卡在牌桌）
                    MyReady = false;
                    StatusText = IsSpectator
                        ? "房主已返回房间，等待下一局"
                        : "房主已返回房间，点准备等房主开始";
                    Game.NetReturnToRoom("房主已返回房间，本局结束");
                }
                else LobbyChanged();
                break;
            }
            case "snapshot":
            {
                RefreshResumeSavedAt();
                object snapObj;
                if (msg.TryGetValue("snapshot", out snapObj) && Game != null)
                {
                    var snap = snapObj as Dictionary<string, object>;
                    if (snap != null && ValidateSnapshot(snap)
                        && SnapshotSeatMatches(snap))
                    {
                        StripIllegalPartnerHand(snap);
                        if (!InGame) InGame = true;
                        if (snap.ContainsKey("hostSeat"))
                            HostSeat = GuandanJson.GetInt(
                                snap, "hostSeat", HostSeat);
                        ApplyInviteSeats(snap);
                        Game.NetApplySnapshot(snap);
                    }
                    // 非法快照整帧丢弃，不改状态不崩
                }
                break;
            }
            case "error":
            case "create_error":
                // 房间不存在（已解散/服务器重启丢房）：重连
                // 再试也不会回来，立刻停重试提示房间已结束，
                // 不走 60 次重连干等。首连输错房号（connecting）
                // 仍走下面报错回 idle。建房流程不适用。
                if (!_onlineCreate
                    && GuandanJson.GetString(msg, "reason", "")
                        == "not_found"
                    && State == "guest")
                {
                    ErrorText = "房间已结束";
                    GuestRoomEnded("房间已结束");
                    break;
                }
                // 建房撞号：服务器拒绝建房（房间已存在/满座/
                // 对局中/密码不对，reason 形态不限）一律换号
                // 重试；重试用尽才走下面的报错收尾
                if (_onlineCreate && RetryOnlineCreate()) break;
                _onlineCreate = false;
                if (GuandanJson.GetString(msg, "reason", "")
                        == "bad_password"
                    && OnlineRoomCode != "")
                {
                    BadPasswordCode = OnlineRoomCode;
                    BadPasswordSeq++;
                }
                ErrorText = GuandanJson.GetString(msg, "error", "");
                if (ErrorText == "")
                    ErrorText = GuandanJson.GetString(msg, "reason", "")
                        == "bad_password" ? "房间密码不对" : "操作被拒绝";
                if (Game != null) Game.Broadcast = ErrorText;
                if (State == "connecting")
                {
                    AutoResumeFailed();
                    StatusText = "";
                    if (_guestConn != null)
                    {
                        _guestConn.Close();
                        _guestConn = null;
                    }
                    State = "idle";
                    MySeat = -1;
                    HostSeat = 0;
                    if (_relay != null)
                    {
                        _relay.Close();
                        _relay = null;
                    }
                    OnlineMode = false;
                    OnlineRoomCode = "";
                    _onlineCreate = false;
                    _welcomeDeadlineMs = 0;
                    RefreshSeatsPreview();
                }
                else if (_welcomeDeadlineMs > 0
                    && _guestConn != null)
                {
                    // 重连中 welcome 未到就收到 error = 本次
                    // 回座被拒（令牌失效/房间没了等），按连接
                    // 失败处理：关连接走 GuestDisconnected
                    // 计重试，不再停在旧座位干等。正常对局
                    // error（出牌被拒等）只在 welcome 之后
                    // 到达，此时截止已清，不受影响。
                    _welcomeDeadlineMs = 0;
                    _guestConn.CloseNow();
                }
                LobbyChanged();
                break;
            case "emote":
                if (Game != null)
                    Game.NetEmote(
                        GuandanJson.GetInt(msg, "seat", -1),
                        GuandanJson.GetString(msg, "name", ""),
                        GuandanJson.GetString(msg, "text", ""),
                        GuandanJson.GetBool(msg, "spectator", false),
                        GuandanJson.GetInt(msg, "id", -1));
                break;
            case "kicked":
                LastKicked = true;
                GuestRoomEnded(GuandanJson.GetString(
                    msg, "error", "你已被房主移出房间"));
                break;
            case "returnToRoom":
                InGame = false;
                MyReady = false;
                StatusText = IsSpectator
                    ? "房主已返回房间，等待下一局"
                    : "房主已返回房间，点准备等房主开始";
                if (Game != null)
                    Game.NetReturnToRoom("房主已返回房间，本局结束");
                break;
            case "hostClosed":
                GuestRoomEnded("房主已结束房间");
                break;
            case "ping":
                if (_guestConn != null)
                    _guestConn.SendMsg(new Dictionary<string, object>
                    {
                        { "type", "pong" },
                        { "t", GuandanJson.GetLong(msg, "t", 0) },
                    });
                break;
            case "pong":
                NotePong(GuandanJson.GetLong(msg, "t", 0));
                break;
        }
    }

    static List<NetSeatInfo> NormalizeWireSeats(List<object> wire)
    {
        // 广播只含已占座位；客人侧补齐 4 张卡，缺席即空座位。
        // 正式版房主 4 座全发（AI 补位 human=false），按 ai 识别。
        var bySeat = new Dictionary<int, NetSeatInfo>();
        if (wire != null && wire.Count <= 8)
            foreach (var item in wire)
            {
                var d = item as Dictionary<string, object>;
                if (d != null)
                {
                    var info = NetSeatInfo.FromDict(d);
                    if (info.Seat < 0 || info.Seat > 3) continue;
                    if (info.Nickname.Length > 24)
                        info.Nickname =
                            info.Nickname.Substring(0, 24);
                    if (info.Avatar.Length > 32)
                        info.Avatar = info.Avatar.Substring(0, 32);
                    if (info.Kind != "human" && info.Kind != "ai")
                        info.Kind = info.Human ? "human" : "ai";
                    bySeat[info.Seat] = info;
                }
            }
        var outSeats = new List<NetSeatInfo>();
        for (int seat = 0; seat < 4; seat++)
        {
            NetSeatInfo info;
            outSeats.Add(bySeat.TryGetValue(seat, out info)
                ? info : NetSeatInfo.Empty(seat));
        }
        return outSeats;
    }

    void GuestDisconnected()
    {
        _guestConn = null;
        _welcomeDeadlineMs = 0; // 下一次连接尝试重新设截止
        if ((InGame || OnlineMode) && State == "guest")
        {
            _reconnectTries++;
            Main.RunLog(Main.LOG_NET, "断线重连第" + _reconnectTries + "次");
            // 在线房服务器保留座位 10 分钟，重连窗口放宽到
            // 约 2 分钟（切屏回消息回来还能接上）；局域网照旧
            if (_reconnectTries <= (OnlineMode ? 60 : 6))
            {
                string tip = "连接已断开，正在重连回房间（第 "
                    + _reconnectTries + " 次）…";
                StatusText = tip;
                if (Game != null) Game.Broadcast = tip;
                LobbyChanged();
                _reconnectAtMs = Conn.NowMs() + 2000;
                return;
            }
            // 重连耗尽保留回座记录：座位服务器还留 10 分钟，
            // 重启/重载还能凭令牌回来
            GuestRoomEnded(OnlineMode
                ? "与服务器断开连接" : "主机已断开，对局结束",
                clearResume: false);
        }
        else if (State == "guest")
        {
            GuestRoomEnded("与房间断开连接");
        }
        else
        {
            AutoResumeFailed();
            State = "idle";
            MySeat = -1;
            StatusText = "";
            if (string.IsNullOrEmpty(ErrorText))
                ErrorText = OnlineMode
                    ? "连接失败，确认房间号正确且房主已创建房间"
                    : "连接失败，确认同一 WiFi 且房主已建房";
            if (_relay != null) { _relay.Close(); _relay = null; }
            OnlineMode = false;
            OnlineRoomCode = "";
            LanRoomCode = "";
            RefreshSeatsPreview();
            LobbyChanged();
        }
    }

    void GuestRoomEnded(string text, bool clearResume = true)
    {
        // 主动离开/被踢/解散清回座记录；纯断线耗尽保留
        if (clearResume) ClearResumeRecord();
        _autoResume = false;
        // 立即停重连重试：主动离开/房间结束不再后台重连
        _reconnectAtMs = 0;
        _reconnectTries = 0;
        LatencyMs = -1;
        if (_guestConn != null)
        {
            _guestConn.Close();
            _guestConn = null;
        }
        if (_relay != null) { _relay.Close(); _relay = null; }
        OnlineMode = false;
        OnlineRoomCode = "";
        LanRoomCode = "";
        _onlineCreate = false;
        _welcomeDeadlineMs = 0;
        State = "idle";
        MySeat = -1;
        HostSeat = 0;
        MyReady = false;
        IsSpectator = false;
        InGame = false;
        StatusText = text;
        RefreshSeatsPreview();
        if (Game != null) Game.NetRoomEnded(text);
        LobbyChanged();
    }

    // ---------- 轮询驱动 ----------

    // 拆旧中继信封、兼容裸消息：无 __relay 字段按裸消息
    // 原样返回（/ws/game 全部消息、服务器 joined/error、
    // 老房主/老端裸广播都不挂）；信封只收 to 是本机
    // clientId 或 all/broadcast/* 的，to=host（客人上行）
    // 与 to=他人的（他人快照）整帧丢弃，混合广播下也不
    // 把别人手牌喂进 GuestHandle。信封形态非法同样丢弃。
    Dictionary<string, object> UnwrapRelayEnvelope(
        Dictionary<string, object> msg)
    {
        if (msg == null || !msg.ContainsKey("__relay"))
            return msg;
        if (GuandanJson.GetLong(msg, "__relay", 0) != 1)
            return null;
        object innerObj;
        var inner = msg.TryGetValue("msg", out innerObj)
            ? innerObj as Dictionary<string, object> : null;
        if (inner == null) return null;
        string to = GuandanJson.GetString(msg, "to", "");
        string me = _relay != null
            && !string.IsNullOrEmpty(_relay.RelayClientId)
            ? _relay.RelayClientId : _token;
        if (to != "all" && to != "broadcast" && to != "*"
            && to != me)
            return null;
        return inner;
    }

    // 主线程分发服务器消息（裸 JSON 或中继信封拆包后）：
    // 密码不对与建房撞号拒绝单独处理（建房换号重试 /
    // 加入提示），其余入队 guest 处理（GuestHandle 的
    // error 分支同样覆盖撞号）。
    void DispatchOnline()
    {
        if (_relay == null) return;
        string raw;
        int dispatched = 0;
        while (dispatched < Conn.MaxPollMsgsPerFrame
               && _relay.TryDequeue(out raw))
        {
            dispatched++;
            var msg = UnwrapRelayEnvelope(GuandanJson.Parse(raw)
                as Dictionary<string, object>);
            if (msg == null) continue;
            string reason = GuandanJson.GetString(msg, "reason", "");
            bool badPassword =
                GuandanJson.GetString(msg, "type", "") == "error"
                && reason == "bad_password";
            // 服务器拒绝撞号建房的新形态：reason 标明房间已
            // 存在/号码被占/建房失败（type 不限）
            bool createReject = _onlineCreate
                && (reason == "room_exists" || reason == "code_taken"
                    || reason == "room_taken"
                    || reason == "create_failed");
            if (badPassword || createReject)
            {
                if (_onlineCreate && RetryOnlineCreate()) return;
                if (badPassword && !_onlineCreate
                    && OnlineRoomCode != "")
                {
                    // 手动输已锁房号：通知 UI 弹密码框重试
                    BadPasswordCode = OnlineRoomCode;
                    BadPasswordSeq++;
                }
                AutoResumeFailed();
                LatencyMs = -1;
                ErrorText = _onlineCreate
                    ? "建房失败，请重新创建" : "房间密码不对";
                StatusText = "";
                if (_relay != null) { _relay.Close(); _relay = null; }
                _guestConn = null;
                State = "idle";
                MySeat = -1;
                HostSeat = 0;
                OnlineMode = false;
                OnlineRoomCode = "";
                _onlineCreate = false;
                _welcomeDeadlineMs = 0;
                RefreshSeatsPreview();
                LobbyChanged();
                return;
            }
            if (_guestConn != null
                && _guestConn.Inbox.Count < OnlineRelay.MaxInboxMsgs)
            {
                _guestConn.LastSeenMs = Conn.NowMs();
                _guestConn.Inbox.Enqueue(msg);
            }
            // Inbox 满丢弃本条，防服务器洪泛爆内存
        }
    }


    // 在线房间列表（所有人可见）：拉服务器 /api/rooms
    public readonly List<OnlineRoomInfo> OnlineRooms =
        new List<OnlineRoomInfo>();
    public string OnlineRoomsError = ""; // 拉取失败提示（旧列表保留）
    public bool OnlineRoomsLoaded; // 列表成功拉到过（邀请预检用）
    long _onlineRoomsAtMs;
    bool _onlineRoomsBusy;
    string _onlineRoomsSig = "";
    public void RefreshOnlineRooms(bool force = false)
    {
        long now = Conn.NowMs();
        if (_onlineRoomsBusy) return;
        if (!force && now < _onlineRoomsAtMs) return;
        _onlineRoomsAtMs = now + 3000;
        StartCoroutine(OnlineRoomsRoutine());
    }
    System.Collections.IEnumerator OnlineRoomsRoutine()
    {
        _onlineRoomsBusy = true;
        try { yield return OnlineRoomsInner(); }
        finally { _onlineRoomsBusy = false; }
    }
    System.Collections.IEnumerator OnlineRoomsInner()
    {
        // 原生 IP 优先、域名回退；网页按页面协议单选
        // （http 页面 IP、https 页面域名，混合内容限制）
#if UNITY_WEBGL
        string[] urls = { OnlineHttpBase() + "/api/rooms" };
#else
        string[] urls = OnlineHttpCandidates("/api/rooms");
#endif
        Dictionary<string, object> parsed = null;
        foreach (string url in urls)
        {
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 3;
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success)
                {
                    // 响应大小上限：异常大响应不解析，防卡死/爆内存
                    string body = req.downloadHandler.text;
                    if (body != null && body.Length <= 256 * 1024)
                        parsed = GuandanJson.Parse(body)
                            as Dictionary<string, object>;
                }
            }
            if (parsed != null) break;
        }
        {
            // parsed 为 null 走下面保留旧列表分支
            if (parsed != null)
            {
                OnlineRoomsLoaded = true;
                OnlineRooms.Clear();
                foreach (var kv in parsed)
                {
                    if (OnlineRooms.Count >= 500) break; // 条数上限
                    if (kv.Key.Length != 6) continue;
                    var info = new OnlineRoomInfo { Code = kv.Key };
                    var d = kv.Value as Dictionary<string, object>;
                    if (d != null)
                    {
                        info.Name = GuandanJson.GetString(d, "name", "");
                        info.Players = GuandanJson.GetInt(d, "players", 0);
                        info.Locked = GuandanJson.GetBool(d, "locked", false);
                        info.Started = GuandanJson.GetBool(d, "started", false);
                        info.Seats = Math.Max(0, Math.Min(4,
                            GuandanJson.GetInt(d, "seats", 0)));
                        info.Players = Math.Max(0, Math.Min(99,
                            info.Players));
                        if (info.Name != null && info.Name.Length > 24)
                            info.Name = info.Name.Substring(0, 24);
                        // 活跃时间字段名多形态兼容，服务器任一
                        // 提供即可（updatedAt 优先）
                        info.UpdatedAt = GuandanJson.GetLong(
                            d, "updatedAt", 0);
                        if (info.UpdatedAt == 0)
                            info.UpdatedAt = GuandanJson.GetLong(
                                d, "lastActive", 0);
                        if (info.UpdatedAt == 0)
                            info.UpdatedAt = GuandanJson.GetLong(
                                d, "activeAt", 0);
                    }
                    else
                    {
                        try { info.Players = Convert.ToInt32(kv.Value); }
                        catch { }
                    }
                    OnlineRooms.Add(info);
                }
                // 按活跃排序：在线人数多在前，其次占座多、
                // 最近活跃，最后房间号稳定序
                OnlineRooms.Sort((a, b) =>
                {
                    int byPlayers = b.Players.CompareTo(a.Players);
                    if (byPlayers != 0) return byPlayers;
                    int bySeats = b.Seats.CompareTo(a.Seats);
                    if (bySeats != 0) return bySeats;
                    int byActive = b.UpdatedAt.CompareTo(a.UpdatedAt);
                    if (byActive != 0) return byActive;
                    return string.Compare(a.Code, b.Code,
                        StringComparison.Ordinal);
                });
                var sb = new StringBuilder();
                foreach (var r in OnlineRooms)
                    sb.Append(r.Code).Append(':').Append(r.Name)
                      .Append(':').Append(r.Players)
                      .Append(r.Locked ? "L" : "")
                      .Append(r.Started ? "S" : "")
                      .Append(':').Append(r.Seats).Append(';');
                string sig = sb.ToString();
                bool hadError = OnlineRoomsError != "";
                OnlineRoomsError = "";
                if (sig != _onlineRoomsSig || hadError)
                {
                    _onlineRoomsSig = sig;
                    LobbyChanged();
                }
            }
            else
            {
                // 拉取失败/数据坏：保留旧列表并提示，不冒充
                // 「暂无房间」；提示没变化不重复重建大厅
                string err = OnlineRooms.Count > 0
                    ? "刷新失败·旧列表" : "列表刷新失败";
                if (OnlineRoomsError != err)
                {
                    OnlineRoomsError = err;
                    LobbyChanged();
                }
            }
        }
    }

    // 延迟（V1.7）：走已有连接心跳 ping/pong 往返，不再
    // 每 2 秒 HTTP 查房间列表测速（旧法测的是 HTTP 建连+
    // 列表生成，5G 下虚高到 226ms，还白打服务器接口）。
    // 心跳每 1 秒发 ping 带本机时间戳 t，对端原样回 pong：
    // 在线客人↔服务器、局域网客人↔房主、局域网房主↔客人
    // 三条路共用 NotePong。在线房间哪怕只有自己+AI，客人
    // 连接也在，照常有延迟；本地单机 State=idle 不显示
    // （Main.Extras 状态栏判定）；局域网房主独自一人+AI
    // 时没有客人连接、无 pong 可测，LatencyMs 保持 -1
    // 不显示，不拿 0ms 造假。
    long _lastPongAtMs;
    void NotePong(long t)
    {
        if (t <= 0 || State == "idle") return;
        long now = Conn.NowMs();
        int rtt = (int)(now - t);
        if (rtt < 0 || rtt > 10000) return;
        _lastPongAtMs = now;
        LatencyMs = LatencyMs < 0 ? rtt
            : (LatencyMs * 2 + rtt) / 3;
    }

    void Update()
    {
        long now = Conn.NowMs();
        if (OnlineMode && State == "guest")
            RefreshResumeSavedAt();
        // pong 超过 6 秒没回来（心跳 1 秒一 ping）：连接
        // 已僵，延迟清零不拿旧数值假活；20 秒判死逻辑不变
        if (State != "idle" && LatencyMs >= 0
            && now - _lastPongAtMs > 6000)
            LatencyMs = -1;
        PollDiscovery(now);
        DispatchOnline();
        // welcome 超时判死（局域/在线、首连/重连统一）：
        // 连上但对端不发 welcome 不无限等待。关连接后本帧
        // 下面的客人轮询见 Closed 走 GuestDisconnected：
        // 首连（connecting）回 idle 并保留这里的 ErrorText，
        // 重连（guest）计入重试次数、耗尽后结束房间。
        if ((State == "connecting" || State == "guest")
            && _welcomeDeadlineMs > 0
            && now > _welcomeDeadlineMs && _guestConn != null)
        {
            _welcomeDeadlineMs = 0;
            if (State == "connecting")
                ErrorText = OnlineMode
                    ? "没找到这个房间，确认房间号正确、房主已创建"
                    : "连接失败，确认同一 WiFi 且房主已建房";
            _guestConn.CloseNow();
        }
        // ready 限速合并的尾随广播到期补发（最新状态）
        if (_readyLobbyDueMs > 0 && now >= _readyLobbyDueMs)
        {
            _readyLobbyDueMs = 0;
            if (IsHost()) PublishLobby();
        }
        if (IsHost() && _server != null)
        {
            try
            {
                while (_server != null && _server.Pending())
                {
                    var client = _server.AcceptTcpClient();
                    if (client == null) continue;
                    if (_pending.Count >= 16)
                    {
                        // 未 join 连接上限，超出直接关防洪泛
                        try { client.Close(); }
                        catch (Exception) { }
                        continue;
                    }
                    _pending.Add(new Conn(client));
                }
            }
            catch (Exception) { /* 监听异常本帧跳过 */ }
            foreach (var conn in new List<Conn>(_pending))
            {
                foreach (var msg in conn.PollMsgs()) HostHandle(conn, msg);
                if (conn.Closed) _pending.Remove(conn);
                else if (now - conn.CreatedMs > 10000
                         || now - conn.LastSeenMs
                             > (long)(DeadSec * 1000))
                {
                    conn.CloseNow(); // 10 秒未 join 判死
                    _pending.Remove(conn);
                }
            }
            foreach (var seat in new List<int>(_hostConns.Keys))
            {
                Conn conn;
                if (!_hostConns.TryGetValue(seat, out conn)) continue;
                foreach (var msg in conn.PollMsgs()) HostHandle(conn, msg);
                if (conn.Closed) HostConnClosed(conn);
            }
            foreach (var kv in new List<KeyValuePair<string, Conn>>(
                         _spectatorConns))
            {
                foreach (var msg in kv.Value.PollMsgs())
                    HostHandle(kv.Value, msg);
                if (kv.Value.Closed) HostConnClosed(kv.Value);
            }
        }
        if (_guestConn != null)
        {
            var conn = _guestConn;
            if (!conn.JoinSent && conn.IsConnectedPeer())
            {
                conn.JoinSent = true;
                var joinMsg = new Dictionary<string, object>
                {
                    { "type", "join" }, { "nickname", Nickname },
                    { "token", _token }, { "proto", 1 },
                    { "client", "unity" },
                    { "avatar", _onlineCreate
                        ? "AvatarSelf" : MyAvatarRequest() },
                };
                if (_onlineCreate && _onlineCreateSettings != null)
                    joinMsg["settings"] =
                        _onlineCreateSettings.ToDict();
                if (OnlineMode)
                {
                    // 密码/token 走 join 消息内（token 已在上）：
                    // pwd=密码 SHA256 hex（与旧 query 同值），
                    // host=是否建房；query 同步保留双通道兼容
                    joinMsg["host"] = _onlineCreate;
                    string pwdHash = OnlinePwdHash();
                    if (pwdHash != "") joinMsg["pwd"] = pwdHash;
                    LoadResumeRecord();
                    if (ResumeRecordExpired()) ClearResumeRecord();
                    if (!_onlineCreate && _resumeToken != ""
                        && _resumeRoom == OnlineRoomCode)
                        joinMsg["resumeToken"] = _resumeToken;
                }
                conn.SendMsg(joinMsg);
            }
            foreach (var msg in conn.PollMsgs())
            {
                GuestHandle(msg);
                // 处理中途换了连接（建房撞号换号重试/离房）
                // 或连接已判死关闭（重连 error/welcome 超时）：
                // 旧连接残余消息不再处理，防串到新房间状态
                if (_guestConn != conn || conn.Closed) break;
            }
            if (_guestConn == conn && conn.Closed) GuestDisconnected();
        }
        else if (_reconnectAtMs > 0 && now >= _reconnectAtMs)
        {
            _reconnectAtMs = 0;
            if (State == "guest")
            {
                if (OnlineMode) ConnectOnlineGuest(false);
                else ConnectGuest();
            }
        }
        // 心跳：每 5 秒 ping，20 秒无消息判死
        if (State != "idle" && now >= _heartbeatAtMs)
        {
            _heartbeatAtMs = now + (long)(HeartbeatSec * 1000);
            if (IsHost())
            {
                foreach (var seat in new List<int>(_hostConns.Keys))
                {
                    Conn conn;
                    if (!_hostConns.TryGetValue(seat, out conn)) continue;
                    conn.SendMsg(new Dictionary<string, object>
                        { { "type", "ping" }, { "t", now } });
                    if (now - conn.LastSeenMs > (long)(DeadSec * 1000))
                    {
                        conn.Close();
                        HostConnClosed(conn);
                    }
                }
                foreach (var kv in new List<KeyValuePair<string, Conn>>(
                             _spectatorConns))
                {
                    kv.Value.SendMsg(new Dictionary<string, object>
                        { { "type", "ping" }, { "t", now } });
                    if (now - kv.Value.LastSeenMs
                        > (long)(DeadSec * 1000))
                    {
                        kv.Value.Close();
                        HostConnClosed(kv.Value);
                    }
                }
            }
            else if (State == "guest" && _guestConn != null)
            {
                _guestConn.SendMsg(new Dictionary<string, object>
                    { { "type", "ping" }, { "t", now } });
                if (now - _guestConn.LastSeenMs > (long)(DeadSec * 1000))
                {
                    _guestConn.Close();
                    GuestDisconnected();
                }
            }
        }
        if (SelftestRunning) SelftestPoll(now);
    }

    string MyAvatarRequest()
    {
        // 客人自报头像：座位未分配前按昵称哈希在男/女池各选一，
        // 房主按实际座位性别池校验，不合池则用座位默认头像。
        int h = Nickname.GetHashCode() & int.MaxValue; // 防 Math.Abs(int.MinValue) 溢出抛错
        return h % 2 == 0
            ? "AvatarMale" + (h % 4 + 1)
            : "AvatarFemale" + (h % 4 + 1);
    }

    void OnDestroy()
    {
        StopDiscovery();
        StopAdvertiser();
        // 场景销毁时关连接，避免端口占用
        if (IsHost()) EndRoomAsHost();
        if (_guestConn != null) { _guestConn.Close(); _guestConn = null; }
        if (_relay != null) { _relay.Close(); _relay = null; }
        if (_selftest != null)
            foreach (var vc in _selftest.Clients) vc.Conn.Close();
    }


    // ---------- 附近房间发现实现 ----------
    // iOS 对广播/组播有限制（需特殊 entitlement），所以主通道是
    // 子网单播扫描：加入页向本机 /24 内每个地址发 UDP 查询，
    // 房主单播应答；广播（255.255.255.255 + 定向广播）作辅通道，
    // 能通的平台更快出结果。房间 5 秒无应答过期移除。

    static UdpClient MakeUdp(bool bindDiscoveryPort)
    {
        var udp = new UdpClient();
        try
        {
            udp.ExclusiveAddressUse = false;
            udp.Client.SetSocketOption(SocketOptionLevel.Socket,
                SocketOptionName.ReuseAddress, true);
            if (bindDiscoveryPort)
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            udp.EnableBroadcast = true;
        }
        catch (Exception)
        {
            if (bindDiscoveryPort)
            {
                // 端口被占：退回临时端口（扫描应答走来源端口，仍可用；
                // 房主则只能广播、收不到查询）
                try { udp.Close(); } catch (Exception) { }
                udp = new UdpClient();
                try { udp.EnableBroadcast = true; } catch (Exception) { }
            }
        }
        return udp;
    }

    public void StartDiscovery()
    {
        if (DiscoveryActive || State != "idle") return;
        _discoverUdp = MakeUdp(true);
        NearbyRooms.Clear();
        _nearbySignature = "";
        DiscoveryActive = true;
        UpdateAndroidMulticastLock();
        SweepDiscovery();
        _nextSweepMs = Conn.NowMs() + 2000;
    }

    public void StopDiscovery()
    {
        DiscoveryActive = false;
        if (_discoverUdp != null)
        {
            try { _discoverUdp.Close(); } catch (Exception) { }
            _discoverUdp = null;
        }
        UpdateAndroidMulticastLock();
        NearbyRooms.Clear();
        _nearbySignature = "";
    }

    /// <summary>刷新按钮：清空列表立刻重扫。</summary>
    public void RefreshDiscovery()
    {
        if (State != "idle") return;
        if (!DiscoveryActive) { StartDiscovery(); return; }
        NearbyRooms.Clear();
        _nearbySignature = "";
        SweepDiscovery();
        _nextSweepMs = Conn.NowMs() + 2000;
        LobbyChanged();
    }

    void StartAdvertiser()
    {
        if (_advertiseUdp != null || !IsHost()
            || (InGame && Settings.Spectate == "off")) return;
        _advertiseUdp = MakeUdp(true);
        UpdateAndroidMulticastLock();
        AdvertiseNow();
        _nextAdvertiseMs = Conn.NowMs() + 1000;
    }

    void StopAdvertiser()
    {
        if (_advertiseUdp != null)
        {
            try { _advertiseUdp.Close(); } catch (Exception) { }
            _advertiseUdp = null;
        }
        UpdateAndroidMulticastLock();
    }

    // 安卓默认过滤广播/组播包，接收附近房间广播须持有
    // WifiManager.MulticastLock（需 CHANGE_WIFI_MULTICAST_STATE
    // 权限，清单由 AndroidPostProcess 注入）。发现扫描或房主
    // 广播任一活跃时持有，两者都停才释放；子网单播扫描不依赖
    // 它，获取失败静默降级。iOS/WebGL 为空操作
    void UpdateAndroidMulticastLock()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        bool want = DiscoveryActive || _advertiseUdp != null;
        try
        {
            if (want && _multicastLock == null)
            {
                using (var unityPlayer = new AndroidJavaClass(
                           "com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer
                           .GetStatic<AndroidJavaObject>("currentActivity"))
                using (var wifi = activity.Call<AndroidJavaObject>(
                           "getSystemService", "wifi"))
                {
                    if (wifi == null) return;
                    _multicastLock = wifi.Call<AndroidJavaObject>(
                        "createMulticastLock", "YiQiLaiGuanDanLan");
                    _multicastLock.Call("setReferenceCounted", false);
                    _multicastLock.Call("acquire");
                }
            }
            else if (!want && _multicastLock != null)
            {
                if (_multicastLock.Call<bool>("isHeld"))
                    _multicastLock.Call("release");
                _multicastLock.Dispose();
                _multicastLock = null;
            }
        }
        catch (Exception)
        {
            // 锁获取/释放失败不影响子网单播扫描
            if (_multicastLock != null)
            {
                try { _multicastLock.Dispose(); } catch (Exception) { }
                _multicastLock = null;
            }
        }
#endif
    }

    Dictionary<string, object> RoomPayload()
    {
        return new Dictionary<string, object>
        {
            { "type", "guandan_room" }, { "v", 1 },
            { "name", Nickname }, { "port", _port },
            { "code", LanRoomCode },
            { "players", OccupiedCount() }, { "started", InGame },
            { "spectate", Settings.Spectate },
            { "roomId", _roomId },
        };
    }

    void AdvertiseNow()
    {
        if (_advertiseUdp == null || !IsHost()
            || (InGame && Settings.Spectate == "off")) return;
        byte[] data = Encoding.UTF8.GetBytes(
            GuandanJson.Stringify(RoomPayload()));
        foreach (var addr in BroadcastAddresses())
        {
            try
            {
                _advertiseUdp.Send(data, data.Length,
                    new IPEndPoint(addr, DiscoveryPort));
            }
            catch (Exception) { /* 广播被系统拦时靠单播查询应答 */ }
        }
    }

    void SweepDiscovery()
    {
        if (_discoverUdp == null) return;
        byte[] data = Encoding.UTF8.GetBytes(GuandanJson.Stringify(
            new Dictionary<string, object>
            {
                { "type", "guandan_query" }, { "v", 1 },
            }));
        // 子网只取一次（30 秒缓存快照），广播地址由同一
        // 快照推导，不再 BroadcastAddresses()+LocalSubnets()
        // 各枚举一遍网卡
        var subnets = LocalSubnets();
        var targets = new HashSet<string>();
        foreach (var addr in BroadcastAddressesFor(subnets))
            targets.Add(addr.ToString());
        foreach (var subnet in subnets)
        {
            // 只扫自己所在的 /24（掩码更大也只扫这一段，够同 WiFi 用）
            string[] parts = subnet.Split('.');
            if (parts.Length != 4) continue;
            string prefix = parts[0] + "." + parts[1] + "." + parts[2] + ".";
            for (int i = 1; i <= 254; i++)
            {
                string ip = prefix + i;
                if (ip != subnet) targets.Add(ip);
            }
        }
        // 254 个子网单播分帧发（每帧 32 个）：原一帧同步
        // 发完，Send 在 iOS 上逐个走系统调用、无本地网络
        // 权限时逐个失败更慢，全堵在 Lan.Update 里不进
        // Main 分段日志，表现为脚本段 0 的渲染余大卡
        // （22:27 日志入口页 292ms）。分帧后发现应答
        // 陆续回来，列表照常更新。
        if (_sweepRunning) return;
        StartCoroutine(SweepDiscoveryRoutine(
            _discoverUdp, data, new List<string>(targets)));
    }

    bool _sweepRunning;
    System.Collections.IEnumerator SweepDiscoveryRoutine(
        UdpClient udp, byte[] data, List<string> targets)
    {
        _sweepRunning = true;
        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                if (udp == null || _discoverUdp != udp)
                    yield break;
                IPAddress addr;
                if (IPAddress.TryParse(targets[i], out addr))
                {
                    try
                    {
                        udp.Send(data, data.Length,
                            new IPEndPoint(addr, DiscoveryPort));
                    }
                    catch (Exception)
                    { /* 无本地网络权限时逐个失败，静默 */ }
                }
                if ((i & 31) == 31) yield return null;
            }
        }
        finally { _sweepRunning = false; }
    }

    // 网卡枚举缓存：LocalSubnets 与 BroadcastAddresses 共用
    // 同一次枚举快照，30 秒内复用。旧实现 AdvertiseNow 每秒
    // 广播、SweepDiscovery 每 2 秒重扫都重新枚举全部网卡
    // （GetAllNetworkInterfaces+GetIPProperties 在移动端不
    // 便宜），是房主大厅/附近房间页的周期性帧耗。代价：
    // 换 WiFi 后最多 30 秒内仍扫旧子网，之后自动刷新；
    // 发现扫描本就周期重扫，不影响最终结果。
    // 只在真正发现/广播时才枚举，启动期 Warmup 不碰这里，
    // 不触发本地网络权限。返回副本，调用方改动不污染缓存。
    const long SubnetCacheTtlMs = 30000;
    static readonly object _subnetCacheLock = new object();
    static List<string> _cachedLocalSubnets;
    static List<IPAddress> _cachedBroadcastAddresses;
    static long _subnetCacheAtTick; // Stopwatch 时间戳，0=无缓存

    static void EnsureSubnetCache()
    {
        lock (_subnetCacheLock)
        {
            long nowTick =
                System.Diagnostics.Stopwatch.GetTimestamp();
            if (_cachedLocalSubnets != null
                && (nowTick - _subnetCacheAtTick) * 1000
                    / System.Diagnostics.Stopwatch.Frequency
                    < SubnetCacheTtlMs)
                return;
            var subnets = EnumerateLocalSubnets();
            _cachedBroadcastAddresses =
                BroadcastAddressesFor(subnets);
            _cachedLocalSubnets = subnets;
            _subnetCacheAtTick = nowTick;
        }
    }

    // 本机私有 IPv4（WiFi/以太网优先），供子网扫描定段；
    // 30 秒缓存，见 EnsureSubnetCache
    static List<string> LocalSubnets()
    {
        EnsureSubnetCache();
        lock (_subnetCacheLock)
            return new List<string>(_cachedLocalSubnets);
    }

    // 广播地址（全局广播+各子网定向广播）；与 LocalSubnets
    // 共用同一次枚举快照，AdvertiseNow 每秒调用走缓存
    static List<IPAddress> BroadcastAddresses()
    {
        EnsureSubnetCache();
        lock (_subnetCacheLock)
            return new List<IPAddress>(_cachedBroadcastAddresses);
    }

    // 由子网快照推导广播地址（纯计算，不枚举网卡）；
    // SweepDiscovery 已有子网快照时直接用它，不再二次枚举
    static List<IPAddress> BroadcastAddressesFor(
        List<string> subnets)
    {
        var res = new List<IPAddress> { IPAddress.Broadcast };
        foreach (var ip in subnets)
        {
            var parts = ip.Split('.');
            if (parts.Length != 4) continue;
            IPAddress addr;
            if (IPAddress.TryParse(
                parts[0] + "." + parts[1] + "." + parts[2] + ".255",
                out addr) && !res.Contains(addr))
                res.Add(addr);
        }
        return res;
    }

    // 真枚举网卡（无缓存）：只由 EnsureSubnetCache 调用
    static List<string> EnumerateLocalSubnets()
    {
        var preferred = new List<string>();
        var fallback = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                IPInterfaceProperties props;
                try { props = ni.GetIPProperties(); }
                catch (Exception) { continue; }
                foreach (var unicast in props.UnicastAddresses)
                {
                    var addr = unicast.Address;
                    if (addr == null || addr.AddressFamily
                        != AddressFamily.InterNetwork) continue;
                    string a = addr.ToString();
                    if (!IsPrivateIpv4(a)) continue;
                    bool lan = ni.NetworkInterfaceType
                        == NetworkInterfaceType.Wireless80211
                        || ni.NetworkInterfaceType
                        == NetworkInterfaceType.Ethernet;
                    var list = lan ? preferred : fallback;
                    if (!list.Contains(a)) list.Add(a);
                }
            }
        }
        catch (Exception) { }
        if (preferred.Count > 0) return preferred;
        if (fallback.Count > 0) return fallback;
        var res = new List<string>();
        foreach (var ip in LocalIpv4Candidates())
            if (IsPrivateIpv4(ip)) res.Add(ip);
        return res;
    }

    static bool IsPrivateIpv4(string a)
    {
        if (a.StartsWith("192.168.") || a.StartsWith("10.")) return true;
        if (a.StartsWith("172."))
        {
            var parts = a.Split('.');
            int second;
            return parts.Length == 4
                && int.TryParse(parts[1], out second)
                && second >= 16 && second <= 31;
        }
        return false;
    }

    void PollDiscovery(long now)
    {
        // 房主侧：应答查询 + 每秒广播
        if (_advertiseUdp != null)
        {
            if (!IsHost() || (InGame && Settings.Spectate == "off"))
                StopAdvertiser();
            else
            {
                try
                {
                    for (int recvN = 0; recvN < 32 && _advertiseUdp.Available > 0; recvN++)
                    {
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        byte[] data = _advertiseUdp.Receive(ref from);
                        var msg = GuandanJson.Parse(
                            Encoding.UTF8.GetString(data))
                            as Dictionary<string, object>;
                        if (msg != null && GuandanJson.GetString(
                                msg, "type", "") == "guandan_query")
                        {
                            byte[] reply = Encoding.UTF8.GetBytes(
                                GuandanJson.Stringify(RoomPayload()));
                            try
                            {
                                _advertiseUdp.Send(reply, reply.Length, from);
                            }
                            catch (Exception) { }
                        }
                    }
                }
                catch (Exception) { }
                if (now >= _nextAdvertiseMs)
                {
                    _nextAdvertiseMs = now + 1000;
                    AdvertiseNow();
                }
            }
        }
        // 加入页侧：收应答/广播、过期清理、周期重扫
        if (!DiscoveryActive || _discoverUdp == null) return;
        if (State != "idle") { StopDiscovery(); return; }
        bool changed = false;
        try
        {
            for (int recvN = 0; recvN < 32 && _discoverUdp.Available > 0; recvN++)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] data = _discoverUdp.Receive(ref from);
                var msg = GuandanJson.Parse(Encoding.UTF8.GetString(data))
                    as Dictionary<string, object>;
                if (msg == null || GuandanJson.GetString(
                        msg, "type", "") != "guandan_room") continue;
                int port = GuandanJson.GetInt(msg, "port", 0);
                if (port <= 0 || port > 65535) continue;
                string host = from.Address.ToString();
                string name = GuandanJson.GetString(msg, "name", "玩家")
                    .Trim();
                if (name.Length == 0) name = "玩家";
                if (name.Length > 24) name = name.Substring(0, 24);
                int players = Mathf.Clamp(
                    GuandanJson.GetInt(msg, "players", 1), 0, 4);
                bool started = GuandanJson.GetBool(msg, "started", false);
                string spectate = GuandanJson.GetString(
                    msg, "spectate", "allow");
                string code = GuandanJson.GetString(
                    msg, "code", "").Trim();
                if (!IsRoomCode(code)) code = ""; // 旧版房主无号
                LanRoomInfo room = null;
                foreach (var r in NearbyRooms)
                    if (r.Host == host && r.Port == port) room = r;
                if (room == null)
                {
                    room = new LanRoomInfo { Host = host, Port = port };
                    NearbyRooms.Add(room);
                }
                if (room.Name != name || room.Players != players
                    || room.Started != started
                    || room.Spectate != spectate
                    || room.Code != code) changed = true;
                room.Name = name;
                room.Code = code;
                room.Players = players;
                room.Started = started;
                room.Spectate = spectate;
                room.LastSeenMs = now;
            }
        }
        catch (Exception) { }
        for (int i = NearbyRooms.Count - 1; i >= 0; i--)
            if (now - NearbyRooms[i].LastSeenMs > 5000)
            {
                NearbyRooms.RemoveAt(i);
                changed = true;
            }
        if (now >= _nextSweepMs)
        {
            _nextSweepMs = now + 2000;
            SweepDiscovery();
        }
        if (changed)
        {
            NearbyRooms.Sort((x, y) =>
            {
                int byFull = x.Full.CompareTo(y.Full);
                if (byFull != 0) return byFull;
                int byPlayers = y.Players.CompareTo(x.Players);
                return byPlayers != 0 ? byPlayers
                    : string.Compare(x.Key, y.Key,
                        StringComparison.Ordinal);
            });
            var sb = new StringBuilder();
            foreach (var r in NearbyRooms)
                sb.Append(r.Key).Append('|').Append(r.Code).Append('|')
                    .Append(r.Name).Append('|')
                    .Append(r.Players).Append('|').Append(r.Started)
                    .Append('|').Append(r.Spectate)
                    .Append(';');
            string signature = sb.ToString();
            if (signature != _nearbySignature)
            {
                _nearbySignature = signature;
                LobbyChanged();
            }
        }
    }

    // ---------- 联机自测：3 虚拟客户端回环打一局 ----------

    class SelftestClient
    {
        public Conn Conn;
        public int Index;
        public int Seat = -1;
        public string ActedKey = "";
        public long ActAt;
        public Dictionary<string, object> Pending;
    }

    class SelftestState
    {
        public List<SelftestClient> Clients = new List<SelftestClient>();
        public HashSet<int> Joined = new HashSet<int>();
        public HashSet<int> HandsOk = new HashSet<int>();
        public int Events;
        public long LastSeq;
        public HashSet<int> Settled = new HashSet<int>();
        public bool SyncChecked;
        public bool SyncOk;
        public long Deadline;
        public bool Started;
    }

    public void RunSelfTest()
    {
        if (SelftestRunning) return;
        if (State != "idle")
        {
            ErrorText = "先离开当前房间再自测";
            LobbyChanged();
            return;
        }
        if (Nickname.Trim().Length == 0)
        {
            Nickname = "自测房主";
            _selftestTempNick = true; // 自测临时昵称不落盘，结束恢复为空
        }
        SelftestRunning = true;
        SelftestLines = new List<string>
            { "开始自测：本机建房 + 3 个虚拟客户端回环加入…" };
        Mode = "full";
        if (!CreateRoom())
        {
            SelftestFinish(false, "建房失败");
            return;
        }
        _selftest = new SelftestState
        {
            Deadline = Conn.NowMs() + 240000,
        };
        SelftestLog("✓ 本机建房成功，端口 " + _port);
        for (int i = 1; i < 4; i++)
        {
            var client = new TcpClient();
            IAsyncResult connectResult = null;
            try { connectResult = client.BeginConnect("127.0.0.1", _port, null, null); }
            catch (Exception) { }
            _selftest.Clients.Add(new SelftestClient
            {
                Conn = new Conn(client, connectResult), Index = i,
            });
        }
    }

    void SelftestLog(string line)
    {
        SelftestLines.Add(line);
        LobbyChanged();
    }

    void SelftestPoll(long now)
    {
        if (_selftest == null) return;
        if (now > _selftest.Deadline)
        {
            SelftestLog("× 自测超时（240 秒未打完）");
            SelftestFinish(false, "超时");
            return;
        }
        foreach (var vc in _selftest.Clients)
        {
            var conn = vc.Conn;
            if (!conn.JoinSent && conn.IsConnectedPeer())
            {
                conn.JoinSent = true;
                conn.SendMsg(new Dictionary<string, object>
                {
                    { "type", "join" }, { "nickname", "自测" + vc.Index },
                    { "token", MakeUuid() }, { "proto", 1 },
                    { "client", "selftest" },
                });
            }
            foreach (var msg in conn.PollMsgs()) SelftestHandle(vc, msg);
            if (vc.Pending != null && now >= vc.ActAt)
            {
                conn.SendMsg(vc.Pending);
                vc.Pending = null;
            }
        }
    }

    void SelftestHandle(SelftestClient vc, Dictionary<string, object> msg)
    {
        switch (GuandanJson.GetString(msg, "type", ""))
        {
            case "welcome":
                vc.Seat = GuandanJson.GetInt(msg, "seat", -1);
                _selftest.Joined.Add(vc.Seat);
                vc.Conn.SendMsg(new Dictionary<string, object>
                {
                    { "type", "ready" }, { "ready", true },
                });
                if (_selftest.Joined.Count == 3 && !_selftest.Started)
                {
                    _selftest.Started = true;
                    SelftestLog("✓ 3 个虚拟客户端加入成功（座位 "
                        + string.Join(",", _selftest.Joined) + "）");
                    SelftestLog("✓ 全员准备，房主开局（完整对局，房主托管 AI 代打）");
                    HostStartGame(true);
                    if (Game != null) Game.NetSelftestHostTrustee();
                }
                break;
            case "snapshot":
            {
                object snapObj;
                if (msg.TryGetValue("snapshot", out snapObj))
                {
                    var snap = snapObj as Dictionary<string, object>;
                    if (snap != null) SelftestSnapshot(vc, snap);
                }
                break;
            }
            case "error":
                SelftestLog("× 虚拟客户端被拒："
                    + GuandanJson.GetString(msg, "error", ""));
                break;
            case "ping":
                vc.Conn.SendMsg(new Dictionary<string, object>
                    { { "type", "pong" } });
                break;
        }
    }

    void SelftestSnapshot(SelftestClient vc, Dictionary<string, object> snap)
    {
        int mySeat = vc.Seat;
        string phase = GuandanJson.GetString(snap, "phase", "");
        var handIds = ToIntList(snap, "handIds");
        if ((phase == "dealing" || phase == "playing") && handIds.Count == 27
            && !_selftest.HandsOk.Contains(mySeat))
        {
            _selftest.HandsOk.Add(mySeat);
            if (_selftest.HandsOk.Count == 3)
                SelftestLog("✓ 发牌同步：3 个客户端各收到自己 27 张手牌");
        }
        object evObj;
        var ev = snap.TryGetValue("event", out evObj)
            ? evObj as Dictionary<string, object> : null;
        long evSeq = ev != null ? GuandanJson.GetInt(ev, "seq", 0) : 0;
        if (ev != null && evSeq > _selftest.LastSeq)
        {
            _selftest.LastSeq = evSeq;
            _selftest.Events++;
            if (_selftest.Events == 1)
                SelftestLog("✓ 出牌广播正常（首手事件已同步到客户端）");
        }
        if (!_selftest.SyncChecked && phase == "playing" && Game != null)
        {
            _selftest.SyncChecked = true;
            var counts = ToIntList(snap, "counts");
            var hostCounts = Game.HandCounts;
            _selftest.SyncOk = hostCounts != null
                && counts.Count == hostCounts.Count;
            if (_selftest.SyncOk)
                for (int i = 0; i < counts.Count; i++)
                    if (counts[i] != hostCounts[i]) _selftest.SyncOk = false;
            SelftestLog(_selftest.SyncOk
                ? "✓ 张数同步：客户端快照与主机一致 [" + string.Join(",", counts) + "]"
                : "× 张数同步不一致：快照 [" + string.Join(",", counts) + "]");
        }
        if (phase == "settlement")
        {
            _selftest.Settled.Add(mySeat);
            if (_selftest.Settled.Count == 3)
            {
                SelftestLog("✓ 结算同步：3 个客户端都收到结算（共 "
                    + _selftest.Events + " 手出牌/不出事件）");
                bool ok = _selftest.HandsOk.Count == 3
                    && _selftest.SyncOk && _selftest.Events > 10;
                SelftestFinish(ok, ok ? "" : "部分检查未通过");
            }
            return;
        }
        if (phase != "playing"
            || GuandanJson.GetInt(snap, "currentSeat", -1) != mySeat) return;
        string key = evSeq + "-" + handIds.Count + "-" + mySeat + "-" + phase;
        if (key == vc.ActedKey) return;
        vc.ActedKey = key;
        var deck = GuandanEngine.MakeDeck();
        var byId = new Dictionary<int, Card>();
        foreach (var c in deck) if (c.Id.HasValue) byId[c.Id.Value] = c;
        var hand = new List<Card>();
        foreach (var id in handIds)
        {
            Card c;
            if (byId.TryGetValue(id, out c)) hand.Add(c);
        }
        int level = GuandanJson.GetInt(snap, "roundLevel", 2);
        object prev = null;
        int lastSeat = GuandanJson.GetInt(snap, "lastPlaySeat", -1);
        var lastIds = ToIntList(snap, "lastPlayIds");
        if (lastSeat >= 0 && lastSeat != mySeat && lastIds.Count > 0)
        {
            var lastCards = new List<Card>();
            foreach (var id in lastIds)
            {
                Card c;
                if (byId.TryGetValue(id, out c)) lastCards.Add(c);
            }
            var info = GuandanEngine.Classify(lastCards, level);
            if (info.Valid) prev = info;
        }
        var counts2 = ToIntList(snap, "counts");
        while (counts2.Count < 4) counts2.Add(27);
        int partner = (mySeat + 2) % 4;
        var decision = GuandanEngine.Decide(hand, prev, level, new AiContext
        {
            PartnerWinning = lastSeat == partner,
            PartnerRemaining = counts2[partner],
            OpponentMinRemaining = Math.Min(
                counts2[(mySeat + 1) % 4], counts2[(mySeat + 3) % 4]),
            // 下家 = seat+3（逆时针出牌顺序，V1.8 更正旧 +1 口径）
            NextOpponentRemaining = counts2[(mySeat + 3) % 4] == 0
                ? 27 : counts2[(mySeat + 3) % 4],
        });
        if (decision.Cards.Count == 0)
        {
            vc.Pending = new Dictionary<string, object> { { "type", "pass" } };
        }
        else
        {
            var ids = new List<object>();
            foreach (var c in decision.Cards) if (c.Id.HasValue) ids.Add(c.Id.Value);
            vc.Pending = new Dictionary<string, object>
            {
                { "type", "play" }, { "cardIds", ids },
            };
            var prevInfo = prev as ComboInfo;
            if (prevInfo != null && prevInfo.Type == "trioSeq"
                && decision.Cards.Count == 6)
                vc.Pending["intentType"] = "trioSeq";
        }
        vc.ActAt = Conn.NowMs() + 30;
    }

    void CancelSelftest()
    {
        if (_selftest != null)
            foreach (var vc in _selftest.Clients) vc.Conn.Close();
        _selftest = null;
        SelftestRunning = false;
        if (_selftestTempNick)
        {
            _selftestTempNick = false;
            Nickname = "";
            SaveIdentity();
        }
        if (Game != null) Game.NetSelftestFast = false;
    }

    void SelftestFinish(bool ok, string reason)
    {
        if (!SelftestRunning) return;
        SelftestLog(ok
            ? "✅ 联机自测通过：连接/加入/发牌/出牌同步/结算全流程正常"
            : "❌ 联机自测未通过：" + reason);
        CancelSelftest();
        Mode = "full";
        if (IsHost()) EndRoomAsHost();
        if (Game != null) Game.NetSelftestDone();
        LobbyChanged();
    }
}
