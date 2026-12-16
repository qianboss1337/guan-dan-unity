// 「一起来掼蛋」局域网联机（Unity 版），逐项移植 Godot 版 lan.gd
// （1047 行）。协议与正式版/Godot 版完全相同（TCP + 每行一个 JSON，
// 端口 39127 起顺延 50 个），Unity 版可与正式版/Godot 版同房混打：
//  · 房主权威、客人发意图、按收件人快照、5 秒心跳 20 秒判死、
//    token 重连；附近房间自动发现（UDP 39177：加入页子网单播扫描
//   + 广播，房主应答房间名/人数，点加入直连），手动输 IP 保留。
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
//   lan.JoinManual("192.168.1.5:39127"); lan.ToggleReady();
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
    string NetRemotePlay(int seat, List<int> cardIds);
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
    /// <summary>快捷表情/短语（seat 主机坐标，观战 seat=-2）。</summary>
    void NetEmote(int seat, string name, string text, bool spectator);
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
    public string Name = "";      // 房主昵称，房间名 = Name + "的房间"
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
    public int TurnSeconds = 15;         // 0=无托管不限时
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
        if (TurnSeconds != 0 && TurnSeconds != 30 && TurnSeconds != 60)
            TurnSeconds = 15;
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
    public static object Parse(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        int pos = 0;
        try
        {
            var v = ParseValue(text, ref pos);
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

    static object ParseValue(string s, ref int pos)
    {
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
                dict[key] = ParseValue(s, ref pos);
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
                list.Add(ParseValue(s, ref pos));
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
        public bool Closed;
        public bool JoinSent;
        bool _connecting;
        IAsyncResult _connectResult;
        // 在线服务器连接：无 TCP，消息经 OnlineRelay 裸 JSON 收发
        // （服务器权威，所有人都是 guest；断开即本连接断开）。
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
            try
            {
                byte[] data = EncodeMsg(msg);
                Stream.Write(data, 0, data.Length);
            }
            catch (Exception) { Closed = true; }
        }

        /// <summary>轮询收包，返回本帧收到的消息；连接断开置 Closed。</summary>
        public List<Dictionary<string, object>> PollMsgs()
        {
            var outMsgs = new List<Dictionary<string, object>>();
            if (Relay != null)
            {
                while (Inbox.Count > 0) outMsgs.Add(Inbox.Dequeue());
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
                while (Stream.DataAvailable)
                {
                    var buf = new byte[65536];
                    int n = Stream.Read(buf, 0, buf.Length);
                    if (n <= 0) { Closed = true; break; }
                    for (int i = 0; i < n; i++) Buffer.Add(buf[i]);
                    LastSeenMs = NowMs();
                }
                // 对端正常关闭：可读但无数据
                if (!Closed && Client.Client != null
                    && Client.Client.Poll(0, SelectMode.SelectRead)
                    && Client.Client.Available == 0)
                    Closed = true;
            }
            catch (Exception) { Closed = true; }
            if (Buffer.Count > MaxLineBytes) Buffer.Clear();
            while (true)
            {
                int nl = Buffer.IndexOf((byte)'\n');
                if (nl < 0) break;
                var line = Buffer.GetRange(0, nl).ToArray();
                Buffer.RemoveRange(0, nl + 1);
                if (line.Length == 0) continue;
                var msg = DecodeLine(line);
                if (msg != null) outMsgs.Add(msg);
            }
            return outMsgs;
        }

        public void Close()
        {
            Closed = true;
            if (Relay != null) return; // 服务器连接由 GuandanLan 统一关
            try { if (Stream != null) Stream.Close(); } catch (Exception) { }
            try { if (Client != null) Client.Close(); } catch (Exception) { }
            Stream = null;
            Client = null;
        }
    }


    // ---------- 在线服务器连接（WebSocket，服务器权威） ----------
    // 服务器 ws://42.194.194.77:8989/ws/game/<房间号>：牌局在
    // 服务器上算，所有人（包括建房者）都是 guest，裸 JSON 消息
    // 直发直收（无信封）。后台线程收消息入队，主线程 Update 里
    // DispatchOnline 分发；发送走信号量串行化，避免并发 SendAsync。
    public class OnlineRelay
    {
#if UNITY_WEBGL
        [System.Runtime.InteropServices.DllImport("__Internal")]
        static extern void YiQiLaiGuanDanWsConnect(string url);
        [System.Runtime.InteropServices.DllImport("__Internal")]
        static extern void YiQiLaiGuanDanWsSend(string text);
        [System.Runtime.InteropServices.DllImport("__Internal")]
        static extern void YiQiLaiGuanDanWsClose();
        public static OnlineRelay Current;
#endif
        public volatile bool Connected;
        public volatile bool ClosedFlag;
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

        public OnlineRelay(string url)
        {
#if UNITY_WEBGL
            // 网页版走浏览器 WebSocket（wss，https 页面不能连明文 ws）
            Current = this;
            YiQiLaiGuanDanWsConnect(
                url.Replace("ws://42.194.194.77:8989",
                    "wss://qian.baqian.space"));
#else
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(async () =>
            {
                try
                {
                    _ws = new ClientWebSocket();
                    using (var timeout =
                        new CancellationTokenSource(9000))
                    using (var linked = CancellationTokenSource
                        .CreateLinkedTokenSource(token, timeout.Token))
                    {
                        await _ws.ConnectAsync(new Uri(url),
                            linked.Token);
                    }
                    Connected = true;
                    var buf = new byte[65536];
                    var sb = new StringBuilder();
                    while (_ws.State == WebSocketState.Open
                           && !token.IsCancellationRequested)
                    {
                        var result = await _ws.ReceiveAsync(
                            new ArraySegment<byte>(buf), token);
                        if (result.MessageType
                            == WebSocketMessageType.Close)
                            break;
                        sb.Append(Encoding.UTF8.GetString(
                            buf, 0, result.Count));
                        if (result.EndOfMessage)
                        {
                            if (sb.Length <= MaxLineBytes)
                                _inbox.Enqueue(sb.ToString());
                            sb.Length = 0;
                        }
                        else if (sb.Length > MaxLineBytes)
                        {
                            sb.Length = 0; // 超大消息丢弃防爆内存
                        }
                    }
                }
                catch (Exception) { /* 连接失败/断开统一置 ClosedFlag */ }
                Connected = false;
                ClosedFlag = true;
            });
#endif
        }

        public void EnqueueWeb(string text)
        {
            if (text != null && text.Length <= MaxLineBytes)
                _inbox.Enqueue(text);
        }

        public bool TryDequeue(out string text)
        {
            return _inbox.TryDequeue(out text);
        }

        public void Send(Dictionary<string, object> msg)
        {
            string text = GuandanJson.Stringify(msg);
            lock (_sendGate)
            {
                if (_closing || ClosedFlag) return;
#if UNITY_WEBGL
                // 网页版 JS 发送是同步调用，调用顺序即发送顺序
                YiQiLaiGuanDanWsSend(text);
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
                if (Current == this) Current = null;
                YiQiLaiGuanDanWsClose();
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
    public string HostAddress = "";
    public List<string> HostCandidates = new List<string>();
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
    string OnlineUrl(bool host)
    {
        string url = OnlineServerWs + OnlineRoomCode;
        string pwd = string.IsNullOrEmpty(OnlinePassword)
            ? "" : Sha256Hex(OnlinePassword);
        if (host)
            url += "?host=1&name=" + Uri.EscapeDataString(Nickname ?? "")
                + (pwd == "" ? "" : "&pwd=" + pwd);
        else if (pwd != "")
            url += "?pwd=" + pwd;
        return url;
    }
    public const string OnlineServerWs =
        "ws://42.194.194.77:8989/ws/game/";
    OnlineRelay _relay;
    bool _onlineCreate;                 // 本次连接是建房（join 带 settings）
    RoomSettings _onlineCreateSettings; // 建房设置（撞号换号重试复用）
    int _onlineCreateTries;
    long _onlineJoinDeadlineMs;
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
        LoadIdentity();
        RefreshSeatsPreview();
    }

    // 网页版 WebSocket 回调（jslib SendMessage）
    public void WebRelayOpen(string _)
    {
        if (_relay != null) _relay.Connected = true;
    }
    public void WebRelayMessage(string text)
    {
        if (_relay != null) _relay.EnqueueWeb(text);
    }
    public void WebRelayClose(string _)
    {
        if (_relay != null)
        {
            _relay.Connected = false;
            _relay.ClosedFlag = true;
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

    public void OnlineUpdateSettings(RoomSettings settings)
    {
        if (!OnlineMode || !IsRoomHost() || InGame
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
        _seatAi[seat] = new NetSeatInfo
        {
            Seat = seat,
            Nickname = PickAiName(seat),
            Avatar = PickAiAvatar(seat),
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

    string PickAiName(int seat)
    {
        // 与 main 名字池同池（座位1/2男名、座位3女名），避开已用名
        var pools = new Dictionary<int, string[]>
        {
            { 1, new[] { "大壮", "铁牛", "老根", "大山", "石头", "虎子", "刚子",
                "大强", "雷子", "山哥", "老黑", "铁山", "洪亮", "大海" } },
            { 2, new[] { "阿哲", "子轩", "明轩", "浩宇", "文博", "俊熙", "晨阳",
                "嘉言", "书航", "润泽", "天宇", "子睿", "景明", "怀远" } },
            { 3, new[] { "小花", "小雪", "朵朵", "小月", "晴晴", "小雨", "甜甜",
                "小琳", "梦琪", "晓彤", "欣怡", "婉儿", "小桃", "灵儿" } },
        };
        var used = new List<string>();
        foreach (var kv in _seatNames) used.Add(kv.Value);
        foreach (var kv in _seatAi) used.Add(kv.Value.Nickname);
        var choices = new List<string>();
        foreach (var n in pools[seat]) if (!used.Contains(n)) choices.Add(n);
        if (choices.Count == 0) choices.AddRange(pools[seat]);
        return choices[UnityEngine.Random.Range(0, choices.Count)];
    }

    string PickAiAvatar(int seat)
    {
        string[] pool = (seat == 1 || seat == 2)
            ? new[] { "AvatarMale1", "AvatarMale2", "AvatarMale3", "AvatarMale4" }
            : new[] { "AvatarFemale1", "AvatarFemale2", "AvatarFemale3", "AvatarFemale4" };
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
            _guestConn.SendMsg(new Dictionary<string, object>
            {
                { "type", "inviteSpectator" }, { "on", on },
            });
        }
    }

    public bool InviteSpectatorOn(int seat)
    {
        return _inviteSeats.Contains(seat);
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
        StopAdvertiser();
        if (_relay != null) { _relay.Close(); _relay = null; }
        OnlineMode = false;
        OnlineRoomCode = "";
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
        };
        foreach (var kv in _hostConns) kv.Value.SendMsg(msg);
        foreach (var kv in _spectatorConns) kv.Value.SendMsg(msg);
        AdvertiseNow(); // 人数变化立刻广播，附近列表不用等下一秒
        LobbyChanged();
    }

    void HostHandle(Conn c, Dictionary<string, object> msg)
    {
        switch (GuandanJson.GetString(msg, "type", ""))
        {
            case "join":
                HostJoin(c, msg);
                break;
            case "ready":
                if (c.Seat >= 0)
                {
                    _seatReady[c.Seat] = GuandanJson.GetBool(msg, "ready", false);
                    PublishLobby();
                }
                break;
            case "play":
                if (c.Seat >= 0 && Game != null)
                {
                    string err = Game.NetRemotePlay(c.Seat,
                        ToIntList(msg, "cardIds")) ?? "";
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
                    if (GuandanJson.GetBool(msg, "on", false))
                        _inviteSeats.Add(c.Seat);
                    else _inviteSeats.Remove(c.Seat);
                    PublishLobby();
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
                HostEmote(c, GuandanJson.GetString(msg, "text", ""));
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
            {
                long t = GuandanJson.GetLong(msg, "t", 0);
                if (t > 0 && !OnlineMode)
                {
                    int rtt = (int)(Conn.NowMs() - t);
                    LatencyMs = LatencyMs < 0 ? rtt
                        : (LatencyMs * 2 + rtt) / 3;
                }
                break;
            }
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

    void HostJoin(Conn c, Dictionary<string, object> msg)
    {
        string name = GuandanJson.GetString(msg, "nickname", "玩家").Trim();
        string token = GuandanJson.GetString(msg, "token", "");
        if (string.IsNullOrEmpty(token)) token = MakeUuid();
        // 重连：token 对上已分配座位则接回
        foreach (var kv in new List<KeyValuePair<int, string>>(_seatTokens))
        {
            if (kv.Key != 0 && kv.Value == token)
            {
                int s = kv.Key;
                Conn old;
                if (_hostConns.TryGetValue(s, out old)) old.Close();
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
        if (_spectatorConns.TryGetValue(token, out old)) old.Close();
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
        // 客人头像按座位性别池：1/2 男、3 女。客人可自报池内头像，
        // 正式版客人不报，按座位固定分配（与语音性别对应）。
        string[] pool = (seat == 1 || seat == 2)
            ? new[] { "AvatarMale1", "AvatarMale2", "AvatarMale3", "AvatarMale4" }
            : new[] { "AvatarFemale1", "AvatarFemale2", "AvatarFemale3", "AvatarFemale4" };
        foreach (var a in pool) if (a == requested) return requested;
        return seat != 2 ? pool[0] : pool[1];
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

    public bool JoinManual(string text)
    {
        var parts = (text ?? "").Trim().Split(':');
        int port;
        if (parts.Length != 2 || !int.TryParse(parts[1].Trim(), out port))
        {
            ErrorText = "格式不对，填主机显示的 IP:端口，如 192.168.1.5:" + BasePort;
            LobbyChanged();
            return false;
        }
        return JoinHostPort(parts[0].Trim(), port);
    }

    public bool JoinHostPort(string host, int port)
    {
        string name = Nickname.Trim();
        if (name.Length == 0)
        {
            ErrorText = "先填个昵称";
            LobbyChanged();
            return false;
        }
        if (string.IsNullOrEmpty(host) || port <= 0 || port > 65535)
        {
            ErrorText = "格式不对，填主机显示的 IP:端口，如 192.168.1.5:" + BasePort;
            LobbyChanged();
            return false;
        }
        Nickname = name;
        SaveIdentity();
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
        OnlinePassword = (password ?? "").Trim();
        OnlineMode = true;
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
        _relay = new OnlineRelay(OnlineUrl(create));
        _guestConn = new Conn(_relay);
        // 新进房先清掉上一房间的 hostSeat，等 welcome 下发；
        // 重连（MySeat 已有）保留，免房主按钮闪没
        if (MySeat < 0) HostSeat = -1;
        State = MySeat < 0 ? "connecting" : "guest";
        _onlineJoinDeadlineMs = State == "connecting"
            ? Conn.NowMs() + 12000 : 0;
        _heartbeatAtMs = Conn.NowMs() + (long)(HeartbeatSec * 1000);
        LobbyChanged();
    }

    void ConnectGuest()
    {
        ErrorText = "";
        StatusText = "正在连接房间…";
        if (_guestConn != null) _guestConn.Close();
        var client = new TcpClient();
        IAsyncResult connectResult = null;
        try { connectResult = client.BeginConnect(_guestHost, _guestPort, null, null); }
        catch (Exception) { /* Conn 标记 Closed，Update 里判连接失败 */ }
        _guestConn = new Conn(client, connectResult);
        HostSeat = 0; // 局域网房主恒 0 号座，清在线残留
        State = MySeat < 0 ? "connecting" : "guest";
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

    // 快捷表情/短语白名单（与服务器 EMOTES 同表）
    public static readonly string[] EmoteTexts =
    {
        "👍", "😂", "😡", "🎉", "😭", "🤔",
        "打得好", "快点吧", "哈哈", "厉害", "别走", "再来一局",
    };

    /// <summary>发表情/短语：在线发服务器转发，局域网客人发房主、
    /// 房主本地广播；2 秒限速（本地先拦，服务器/房主再拦）。</summary>
    public bool SendEmote(string text)
    {
        bool ok = false;
        foreach (var t in EmoteTexts) if (t == text) ok = true;
        if (!ok) return false;
        long now = Conn.NowMs();
        if (now - _emoteAtMs < 2000) return false;
        _emoteAtMs = now;
        if (IsHost())
        {
            BroadcastEmote(0, Nickname, text, false);
            return true;
        }
        if (_guestConn == null) return false;
        _guestConn.SendMsg(new Dictionary<string, object>
        {
            { "type", "emote" }, { "text", text },
        });
        return true;
    }

    void BroadcastEmote(int seat, string name, string text,
        bool spectator)
    {
        var msg = new Dictionary<string, object>
        {
            { "type", "emote" }, { "seat", seat },
            { "name", name }, { "text", text },
            { "spectator", spectator },
        };
        foreach (var kv in _hostConns) kv.Value.SendMsg(msg);
        foreach (var kv in _spectatorConns) kv.Value.SendMsg(msg);
        if (Game != null) Game.NetEmote(seat, name, text, spectator);
    }

    // 局域网房主转发客人/观战表情（同样白名单+2 秒限速）
    readonly Dictionary<string, long> _emoteAtByToken =
        new Dictionary<string, long>();
    void HostEmote(Conn c, string text)
    {
        bool ok = false;
        foreach (var t in EmoteTexts) if (t == text) ok = true;
        if (!ok) return;
        string key = c.Seat >= 0 ? "seat" + c.Seat : "spec" + c.GetHashCode();
        long now = Conn.NowMs(), last;
        if (_emoteAtByToken.TryGetValue(key, out last)
            && now - last < 2000) return;
        _emoteAtByToken[key] = now;
        if (c.Seat >= 0)
        {
            string name;
            _seatNames.TryGetValue(c.Seat, out name);
            BroadcastEmote(c.Seat, name ?? "玩家", text, false);
        }
        else
        {
            foreach (var kv in _spectatorConns)
                if (kv.Value == c)
                {
                    string name;
                    _spectatorNames.TryGetValue(kv.Key, out name);
                    BroadcastEmote(-2, name ?? "观战者", text, true);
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
            var d = item as Dictionary<string, object>;
            if (d == null) continue;
            outList.Add(new NetSpectatorInfo
            {
                Id = GuandanJson.GetInt(d, "id", 0),
                Nickname = GuandanJson.GetString(d, "name", "观战者"),
                View = GuandanJson.GetInt(d, "view", 0),
            });
        }
        return outList;
    }

    public void GuestSendPlay(List<int> cardIds)
    {
        if (_guestConn != null)
        {
            var ids = new List<object>();
            if (cardIds != null) foreach (var id in cardIds) ids.Add(id);
            _guestConn.SendMsg(new Dictionary<string, object>
            {
                { "type", "play" }, { "cardIds", ids },
            });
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

    public void LeaveRoom()
    {
        if (SelftestRunning) CancelSelftest();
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

    void GuestHandle(Dictionary<string, object> msg)
    {
        switch (GuandanJson.GetString(msg, "type", ""))
        {
            case "welcome":
            {
                MySeat = GuandanJson.GetInt(msg, "seat", -1);
                IsSpectator = GuandanJson.GetBool(msg, "spectator", false)
                    || MySeat == -2;
                SpectatorPerspective = GuandanJson.GetInt(
                    msg, "perspective", 0);
                object setObj;
                if (msg.TryGetValue("settings", out setObj))
                    Settings = RoomSettings.FromDict(
                        setObj as Dictionary<string, object>);
                if (msg.ContainsKey("hostSeat"))
                    HostSeat = GuandanJson.GetInt(msg, "hostSeat", 0);
                State = "guest";
                _reconnectTries = 0;
                _onlineJoinDeadlineMs = 0;
                if (_onlineCreate)
                {
                    if (MySeat != 0 && RetryOnlineCreate()) break;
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
            case "lobby":
            {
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
                SpectatorCount = GuandanJson.GetInt(msg, "spectators", 0);
                Spectators = ParseSpectatorList(msg);
                if (Spectators.Count > 0)
                    SpectatorCount = Spectators.Count;
                if (msg.ContainsKey("hostSeat"))
                    HostSeat = GuandanJson.GetInt(msg, "hostSeat", HostSeat);
                foreach (var s in Seats)
                    if (s.Seat == MySeat) MyReady = s.Ready;
                if (OnlineMode && !InGame && State == "guest")
                    StatusText = EmptyCount() == 0
                        ? "座位已满，房主可以开始游戏"
                        : "还差 " + EmptyCount()
                            + " 个座位：等朋友加入，或点空座位旁的「添加 AI」";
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
                object snapObj;
                if (msg.TryGetValue("snapshot", out snapObj) && Game != null)
                {
                    if (!InGame) InGame = true;
                    var snap = snapObj as Dictionary<string, object>;
                    if (snap != null)
                    {
                        if (snap.ContainsKey("hostSeat"))
                            HostSeat = GuandanJson.GetInt(
                                snap, "hostSeat", HostSeat);
                        Game.NetApplySnapshot(snap);
                    }
                }
                break;
            }
            case "error":
            case "create_error":
                // 建房撞号：服务器拒绝建房（房间已存在/满座/
                // 对局中/密码不对，reason 形态不限）一律换号
                // 重试；重试用尽才走下面的报错收尾
                if (_onlineCreate && RetryOnlineCreate()) break;
                _onlineCreate = false;
                ErrorText = GuandanJson.GetString(msg, "error", "");
                if (ErrorText == "")
                    ErrorText = GuandanJson.GetString(msg, "reason", "")
                        == "bad_password" ? "房间密码不对" : "操作被拒绝";
                if (Game != null) Game.Broadcast = ErrorText;
                if (State == "connecting")
                {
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
                    _onlineJoinDeadlineMs = 0;
                    RefreshSeatsPreview();
                }
                LobbyChanged();
                break;
            case "emote":
                if (Game != null)
                    Game.NetEmote(
                        GuandanJson.GetInt(msg, "seat", -1),
                        GuandanJson.GetString(msg, "name", ""),
                        GuandanJson.GetString(msg, "text", ""),
                        GuandanJson.GetBool(msg, "spectator", false));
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
            {
                long t = GuandanJson.GetLong(msg, "t", 0);
                if (t > 0 && !OnlineMode)
                {
                    int rtt = (int)(Conn.NowMs() - t);
                    LatencyMs = LatencyMs < 0 ? rtt
                        : (LatencyMs * 2 + rtt) / 3;
                }
                break;
            }
        }
    }

    static List<NetSeatInfo> NormalizeWireSeats(List<object> wire)
    {
        // 广播只含已占座位；客人侧补齐 4 张卡，缺席即空座位。
        // 正式版房主 4 座全发（AI 补位 human=false），按 ai 识别。
        var bySeat = new Dictionary<int, NetSeatInfo>();
        if (wire != null)
            foreach (var item in wire)
            {
                var d = item as Dictionary<string, object>;
                if (d != null)
                {
                    var info = NetSeatInfo.FromDict(d);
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
        if ((InGame || OnlineMode) && State == "guest")
        {
            _reconnectTries++;
            if (_reconnectTries <= 6)
            {
                if (Game != null)
                    Game.Broadcast = "与主机断开，正在重连（第 "
                        + _reconnectTries + " 次）…";
                _reconnectAtMs = Conn.NowMs() + 2000;
                return;
            }
            GuestRoomEnded(OnlineMode
                ? "与服务器断开连接" : "主机已断开，对局结束");
        }
        else if (State == "guest")
        {
            GuestRoomEnded("与房间断开连接");
        }
        else
        {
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
            RefreshSeatsPreview();
            LobbyChanged();
        }
    }

    void GuestRoomEnded(string text)
    {
        if (_guestConn != null)
        {
            _guestConn.Close();
            _guestConn = null;
        }
        if (_relay != null) { _relay.Close(); _relay = null; }
        OnlineMode = false;
        OnlineRoomCode = "";
        _onlineCreate = false;
        _onlineJoinDeadlineMs = 0;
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

    // 主线程分发服务器消息（裸 JSON）：密码不对与建房撞号
    // 拒绝单独处理（建房换号重试 / 加入提示），其余入队
    // guest 处理（GuestHandle 的 error 分支同样覆盖撞号）。
    void DispatchOnline()
    {
        if (_relay == null) return;
        string raw;
        while (_relay.TryDequeue(out raw))
        {
            var msg = GuandanJson.Parse(raw)
                as Dictionary<string, object>;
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
                _onlineJoinDeadlineMs = 0;
                RefreshSeatsPreview();
                LobbyChanged();
                return;
            }
            if (_guestConn != null)
            {
                _guestConn.LastSeenMs = Conn.NowMs();
                _guestConn.Inbox.Enqueue(msg);
            }
        }
    }


    // 在线房间列表（所有人可见）：拉服务器 /api/rooms
    public readonly List<OnlineRoomInfo> OnlineRooms =
        new List<OnlineRoomInfo>();
    public string OnlineRoomsError = ""; // 拉取失败提示（旧列表保留）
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
#if UNITY_WEBGL
        string url = "https://qian.baqian.space/api/rooms";
#else
        string url = "http://42.194.194.77:8989/api/rooms";
#endif
        using (var req = UnityWebRequest.Get(url))
        {
            req.timeout = 5;
            yield return req.SendWebRequest();
            var parsed = req.result == UnityWebRequest.Result.Success
                ? GuandanJson.Parse(req.downloadHandler.text)
                    as Dictionary<string, object>
                : null;
            if (parsed != null)
            {
                OnlineRooms.Clear();
                foreach (var kv in parsed)
                {
                    if (kv.Key.Length != 6) continue;
                    var info = new OnlineRoomInfo { Code = kv.Key };
                    var d = kv.Value as Dictionary<string, object>;
                    if (d != null)
                    {
                        info.Name = GuandanJson.GetString(d, "name", "");
                        info.Players = GuandanJson.GetInt(d, "players", 0);
                        info.Locked = GuandanJson.GetBool(d, "locked", false);
                        info.Started = GuandanJson.GetBool(d, "started", false);
                        info.Seats = GuandanJson.GetInt(d, "seats", 0);
                    }
                    else
                    {
                        try { info.Players = Convert.ToInt32(kv.Value); }
                        catch { }
                    }
                    OnlineRooms.Add(info);
                }
                OnlineRooms.Sort((a, b) =>
                    string.Compare(a.Code, b.Code, StringComparison.Ordinal));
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
        _onlineRoomsBusy = false;
    }

    long _serverPingAtMs;
    bool _serverPingBusy;
    // 在线延迟统一测服务器 HTTP 往返（不测对方手机）
    System.Collections.IEnumerator ServerPingRoutine()
    {
        _serverPingBusy = true;
        long t0 = Conn.NowMs();
#if UNITY_WEBGL
        string pingUrl = "https://qian.baqian.space/api/version";
#else
        string pingUrl = "http://42.194.194.77:8989/api/version";
#endif
        using (var req = UnityWebRequest.Get(pingUrl))
        {
            req.timeout = 5;
            yield return req.SendWebRequest();
            if (req.result == UnityWebRequest.Result.Success)
            {
                int rtt = (int)(Conn.NowMs() - t0);
                LatencyMs = LatencyMs < 0 ? rtt
                    : (LatencyMs * 2 + rtt) / 3;
            }
        }
        _serverPingBusy = false;
    }

    void Update()
    {
        long now = Conn.NowMs();
        if (OnlineMode && State != "idle" && !_serverPingBusy
            && now >= _serverPingAtMs)
        {
            _serverPingAtMs = now + 2000;
            StartCoroutine(ServerPingRoutine());
        }
        PollDiscovery(now);
        DispatchOnline();
        // 在线客人 join 超时：房间不存在/房主不在线时不无限等待
        if (OnlineMode && State == "connecting"
            && _onlineJoinDeadlineMs > 0
            && now > _onlineJoinDeadlineMs && _guestConn != null)
        {
            _onlineJoinDeadlineMs = 0;
            ErrorText = "没找到这个房间，确认房间号正确、房主已创建";
            _guestConn.Close();
        }
        if (IsHost() && _server != null)
        {
            try
            {
                while (_server != null && _server.Pending())
                {
                    var client = _server.AcceptTcpClient();
                    if (client != null) _pending.Add(new Conn(client));
                }
            }
            catch (Exception) { /* 监听异常本帧跳过 */ }
            foreach (var conn in new List<Conn>(_pending))
            {
                foreach (var msg in conn.PollMsgs()) HostHandle(conn, msg);
                if (conn.Closed) _pending.Remove(conn);
                else if (now - conn.LastSeenMs > (long)(DeadSec * 1000))
                {
                    conn.Close();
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
                conn.SendMsg(joinMsg);
            }
            foreach (var msg in conn.PollMsgs())
            {
                GuestHandle(msg);
                // 处理中途换了连接（建房撞号换号重试/离房）：
                // 旧连接残余消息不再处理，防串到新房间状态
                if (_guestConn != conn) break;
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
            // 锁获取/释放失败不影响单播扫描与手动输 IP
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
        var targets = new HashSet<string>();
        foreach (var addr in BroadcastAddresses())
            targets.Add(addr.ToString());
        foreach (var subnet in LocalSubnets())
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
        foreach (var ip in targets)
        {
            IPAddress addr;
            if (!IPAddress.TryParse(ip, out addr)) continue;
            try
            {
                _discoverUdp.Send(data, data.Length,
                    new IPEndPoint(addr, DiscoveryPort));
            }
            catch (Exception) { /* 无本地网络权限时逐个失败，静默 */ }
        }
    }

    // 本机私有 IPv4（WiFi/以太网优先），供子网扫描定段
    static List<string> LocalSubnets()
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

    static List<IPAddress> BroadcastAddresses()
    {
        var res = new List<IPAddress> { IPAddress.Broadcast };
        foreach (var ip in LocalSubnets())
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
                    while (_advertiseUdp.Available > 0)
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
            while (_discoverUdp.Available > 0)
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
                    || room.Spectate != spectate) changed = true;
                room.Name = name;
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
                sb.Append(r.Key).Append('|').Append(r.Name).Append('|')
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
