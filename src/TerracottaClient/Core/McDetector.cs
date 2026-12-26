using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TerracottaClient.Core
{
    public sealed class McServerInfo
    {
        public int Port { get; set; }
        public string Motd { get; set; }
        public int Online { get; set; }
        public int Max { get; set; }
        public string Version { get; set; }
        public string Source { get; set; }      // 局域网广播 | 端口扫描 | 手动指定
        public DateTime LastSeen { get; set; }

        public McServerInfo Clone()
        {
            return (McServerInfo)MemberwiseClone();
        }

        public string PlayersText
        {
            get { return Online >= 0 && Max > 0 ? Online + " / " + Max : "—"; }
        }

        public string MotdText
        {
            get { return string.IsNullOrWhiteSpace(Motd) ? "（无描述）" : Motd; }
        }
    }

    /// <summary>
    /// 本机 Minecraft 服务器探测：
    /// 1) 监听 Minecraft 局域网发现广播（224.0.2.60:4445），与陶瓦核心使用同一机制；
    /// 2) 对本机监听端口做 Server List Ping 扫描，找出未广播的服务器；
    /// 3) 校验手动输入的端口；
    /// 4) 在手动指定端口时，向核心的扫描器广播该端口（仅当该端口确实是 Minecraft 服务器）。
    /// </summary>
    public sealed class McDetector : IDisposable
    {
        private const string MulticastGroup = "224.0.2.60";
        private const int LanPort = 4445;
        private const string TerracottaMotdMark = "陶瓦联机大厅";

        private readonly ConcurrentDictionary<int, McServerInfo> _servers =
            new ConcurrentDictionary<int, McServerInfo>();

        private readonly List<Socket> _lanSockets = new List<Socket>();
        private Thread _lanThread;
        private volatile bool _stopping;
        private volatile bool _scanning;

        private Thread _announceThread;
        private volatile bool _announcing;
        private int _announcePort;
        private string _announceMotd = "";

        public event EventHandler ServersChanged;

        /// <summary>需要排除的端口（例如 EasyTier 建立的隧道转发端口），避免把隧道误判为本机服务器。</summary>
        public HashSet<int> ExcludedPorts { get; set; }

        public bool AutoScan { get; set; }

        public bool LanListening { get; private set; }

        public List<McServerInfo> Servers
        {
            get
            {
                var list = new List<McServerInfo>();
                foreach (var kv in _servers) list.Add(kv.Value.Clone());
                list.Sort((a, b) => a.Port.CompareTo(b.Port));
                return list;
            }
        }

        public McServerInfo Find(int port)
        {
            McServerInfo info;
            return _servers.TryGetValue(port, out info) ? info.Clone() : null;
        }

        // ------------------------------------------------------------------ 生命周期

        public void Start()
        {
            if (_lanThread != null) return;
            _stopping = false;
            _lanThread = new Thread(LanLoop) { IsBackground = true, Name = "McLanWatcher" };
            _lanThread.Start();
        }

        public void Stop()
        {
            _stopping = true;
            StopAnnounce();
            foreach (var s in _lanSockets)
            {
                try { s.Close(); } catch { }
            }
            _lanSockets.Clear();
            LanListening = false;
            _lanThread = null;
        }

        public void Dispose()
        {
            Stop();
        }

        // ------------------------------------------------------------------ 局域网广播监听

        private static List<IPAddress> LocalIPv4Addresses()
        {
            var list = new List<IPAddress>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork
                            && !IPAddress.IsLoopback(ua.Address))
                            list.Add(ua.Address);
                    }
                }
            }
            catch { }
            return list;
        }

        private void LanLoop()
        {
            var sockets = new List<Socket>();
            var addrs = LocalIPv4Addresses();
            if (addrs.Count == 0) addrs.Add(IPAddress.Any);

            foreach (var addr in addrs)
            {
                Socket sock = null;
                try
                {
                    sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    sock.Bind(new IPEndPoint(addr, LanPort));
                    sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                        new MulticastOption(IPAddress.Parse(MulticastGroup), addr));
                    sock.ReceiveTimeout = 500;
                    sockets.Add(sock);
                }
                catch (Exception ex)
                {
                    LogBus.Debug("Detector", "无法在 " + addr + " 上监听局域网广播：" + ex.Message);
                    if (sock != null) { try { sock.Close(); } catch { } }
                }
            }

            lock (_lanSockets)
            {
                _lanSockets.Clear();
                _lanSockets.AddRange(sockets);
            }
            LanListening = sockets.Count > 0;
            LogBus.Info("Detector", LanListening
                ? "局域网广播监听已启动（" + sockets.Count + " 个网卡）"
                : "局域网广播监听启动失败（端口 4445 被占用），将仅使用端口扫描");

            var buffer = new byte[8192];
            while (!_stopping)
            {
                bool any = false;
                foreach (var sock in sockets)
                {
                    if (_stopping) break;
                    try
                    {
                        if (sock.Poll(200000, SelectMode.SelectRead))
                        {
                            EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                            int len = sock.ReceiveFrom(buffer, ref remote);
                            if (len > 0)
                            {
                                any = true;
                                HandleLanPacket(buffer, len);
                            }
                        }
                    }
                    catch (SocketException) { }
                    catch (Exception) { }
                }
                if (!any) Expire();
            }

            foreach (var s in sockets) { try { s.Close(); } catch { } }
        }

        private bool IsExcluded(int port)
        {
            var set = ExcludedPorts;
            return set != null && set.Contains(port);
        }

        private void HandleLanPacket(byte[] buffer, int len)
        {
            string text;
            try { text = Encoding.UTF8.GetString(buffer, 0, len); }
            catch { return; }

            int mb = text.IndexOf("[MOTD]", StringComparison.Ordinal);
            int me = text.IndexOf("[/MOTD]", StringComparison.Ordinal);
            int ab = text.IndexOf("[AD]", StringComparison.Ordinal);
            int ae = text.IndexOf("[/AD]", StringComparison.Ordinal);
            if (mb < 0 || me < 0 || ab < 0 || ae < 0 || me <= mb || ae <= ab) return;

            string motd = text.Substring(mb + 6, me - mb - 6);
            string portText = text.Substring(ab + 4, ae - ab - 4);
            int port;
            if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port)) return;
            if (port <= 0 || port > 65535) return;
            if (motd.IndexOf(TerracottaMotdMark, StringComparison.Ordinal) >= 0) return;   // 陶瓦自身的虚拟服务器
            if (IsExcluded(port)) return;                                                // 隧道转发端口

            bool isNew;
            var info = _servers.GetOrAdd(port, p =>
            {
                return new McServerInfo { Port = p, Online = -1, Max = -1, Source = "局域网广播" };
            }, out isNew);

            info.Motd = CleanMotd(motd);
            info.Source = "局域网广播";
            info.LastSeen = DateTime.Now;

            if (isNew)
            {
                LogBus.Info("Detector", "通过局域网广播发现 Minecraft 服务器：端口 " + port + "（" + info.Motd + "）");
                RaiseChanged();
                // 补充一次状态查询以获取在线人数等信息
                Task.Run(() => Enrich(port));
            }
        }

        private void Enrich(int port)
        {
            try
            {
                var detail = Probe(port, 600);
                if (detail == null) return;
                McServerInfo info;
                if (!_servers.TryGetValue(port, out info)) return;
                info.Motd = detail.Motd ?? info.Motd;
                info.Online = detail.Online;
                info.Max = detail.Max;
                info.Version = detail.Version;
                RaiseChanged();
            }
            catch { }
        }

        private void Expire()
        {
            var now = DateTime.Now;
            bool changed = false;
            foreach (var kv in _servers)
            {
                var info = kv.Value;
                double age = (now - info.LastSeen).TotalSeconds;
                double limit = info.Source == "局域网广播" ? 6 : 20;
                if (age > limit)
                {
                    McServerInfo removed;
                    if (_servers.TryRemove(kv.Key, out removed)) changed = true;
                }
            }
            if (changed) RaiseChanged();
        }

        private void RaiseChanged()
        {
            var h = ServersChanged;
            if (h != null)
            {
                try { h(this, EventArgs.Empty); } catch { }
            }
        }

        // ------------------------------------------------------------------ 端口扫描

        public void RefreshScan()
        {
            if (_scanning) return;
            _scanning = true;
            Task.Run(() =>
            {
                try
                {
                    // 先移除已经变成隧道端口的条目
                    var excluded = ExcludedPorts;
                    if (excluded != null && excluded.Count > 0)
                    {
                        foreach (var port in excluded)
                        {
                            McServerInfo removed;
                            if (_servers.TryRemove(port, out removed)) { }
                        }
                    }

                    var ports = new HashSet<int>();
                    foreach (var p in _servers.Keys)
                    {
                        if (!IsExcluded(p)) ports.Add(p);
                    }

                    try
                    {
                        var props = IPGlobalProperties.GetIPGlobalProperties();
                        foreach (var ep in props.GetActiveTcpListeners())
                        {
                            if (ep.Port > 0 && !IsExcluded(ep.Port)) ports.Add(ep.Port);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogBus.Debug("Detector", "枚举本机监听端口失败：" + ex.Message);
                    }

                    var candidates = new List<int>(ports);
                    if (candidates.Count > 96) candidates.RemoveRange(96, candidates.Count - 96);

                    var found = new ConcurrentBag<McServerInfo>();
                    var tasks = new List<Task>();
                    foreach (var port in candidates)
                    {
                        int p = port;
                        tasks.Add(Task.Run(() =>
                        {
                            var info = Probe(p, 350);
                            if (info != null) found.Add(info);
                        }));
                    }
                    Task.WaitAll(tasks.ToArray(), 4000);

                    foreach (var info in found)
                    {
                        if (IsExcluded(info.Port)) continue;
                        McServerInfo existing;
                        if (_servers.TryGetValue(info.Port, out existing))
                        {
                            existing.Motd = info.Motd ?? existing.Motd;
                            existing.Online = info.Online;
                            existing.Max = info.Max;
                            existing.Version = info.Version;
                            existing.LastSeen = DateTime.Now;
                        }
                        else
                        {
                            info.Source = "端口扫描";
                            info.LastSeen = DateTime.Now;
                            _servers[info.Port] = info;
                            LogBus.Info("Detector", "通过端口扫描发现 Minecraft 服务器：端口 " + info.Port);
                        }
                    }

                    Expire();
                    RaiseChanged();
                }
                catch (Exception ex)
                {
                    LogBus.Warn("Detector", "端口扫描异常：" + ex.Message);
                }
                finally
                {
                    _scanning = false;
                }
            });
        }

        // ------------------------------------------------------------------ 状态查询

        public McServerInfo Probe(int port, int timeoutMs = 600)
        {
            var info = ProbeModern(port, timeoutMs);
            if (info != null) return info;
            if (ProbeLegacy(port, timeoutMs))
            {
                return new McServerInfo
                {
                    Port = port,
                    Motd = "",
                    Online = -1,
                    Max = -1,
                    Version = "",
                    Source = "端口扫描",
                    LastSeen = DateTime.Now
                };
            }
            return null;
        }

        private static void WriteVarInt(Stream stream, int value)
        {
            uint v = (uint)value;
            while (true)
            {
                byte b = (byte)(v & 0x7F);
                v >>= 7;
                if (v != 0)
                {
                    stream.WriteByte((byte)(b | 0x80));
                }
                else
                {
                    stream.WriteByte(b);
                    break;
                }
            }
        }

        private static int ReadVarInt(Stream stream, out bool ok)
        {
            int result = 0;
            for (int i = 0; i < 5; i++)
            {
                int b = stream.ReadByte();
                if (b < 0) { ok = false; return 0; }
                result |= (b & 0x7F) << (7 * i);
                if ((b & 0x80) == 0) { ok = true; return result; }
            }
            ok = false;
            return 0;
        }

        private static byte[] Packet(byte[] payload)
        {
            var ms = new MemoryStream();
            WriteVarInt(ms, payload.Length);
            ms.Write(payload, 0, payload.Length);
            return ms.ToArray();
        }

        private static byte[] BuildHandshake(int port)
        {
            var ms = new MemoryStream();
            WriteVarInt(ms, 0x00);                       // packet id
            WriteVarInt(ms, 767);                        // protocol version (1.21)
            byte[] host = Encoding.UTF8.GetBytes("127.0.0.1");
            WriteVarInt(ms, host.Length);
            ms.Write(host, 0, host.Length);
            ms.WriteByte((byte)((port >> 8) & 0xFF));
            ms.WriteByte((byte)(port & 0xFF));
            WriteVarInt(ms, 1);                          // next state: status
            return Packet(ms.ToArray());
        }

        private static byte[] BuildStatusRequest()
        {
            return Packet(new byte[] { 0x00 });
        }

        private McServerInfo ProbeModern(int port, int timeoutMs)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect(IPAddress.Loopback, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return null;
                    client.EndConnect(ar);
                    client.ReceiveTimeout = timeoutMs;
                    client.SendTimeout = timeoutMs;

                    var stream = client.GetStream();
                    byte[] handshake = BuildHandshake(port);
                    stream.Write(handshake, 0, handshake.Length);
                    byte[] req = BuildStatusRequest();
                    stream.Write(req, 0, req.Length);
                    stream.Flush();

                    bool ok;
                    int length = ReadVarInt(stream, out ok);
                    if (!ok || length <= 0 || length > 2 * 1024 * 1024) return null;

                    var payload = new byte[length];
                    int read = 0;
                    while (read < length)
                    {
                        int n = stream.Read(payload, read, length - read);
                        if (n <= 0) return null;
                        read += n;
                    }

                    using (var ms = new MemoryStream(payload))
                    {
                        int packetId = ReadVarInt(ms, out ok);
                        if (!ok || packetId != 0x00) return null;
                        int jsonLen = ReadVarInt(ms, out ok);
                        if (!ok || jsonLen <= 0 || jsonLen > payload.Length) return null;
                        var jsonBytes = new byte[jsonLen];
                        int got = ms.Read(jsonBytes, 0, jsonLen);
                        if (got != jsonLen) return null;

                        string json = Encoding.UTF8.GetString(jsonBytes);
                        var root = JsonValue.Parse(json);
                        var info = new McServerInfo
                        {
                            Port = port,
                            Version = root["version"]["name"].AsString(""),
                            Online = root["players"]["online"].AsInt(-1),
                            Max = root["players"]["max"].AsInt(-1),
                            Motd = CleanMotd(FlattenDescription(root["description"])),
                            Source = "端口扫描",
                            LastSeen = DateTime.Now
                        };
                        return info;
                    }
                }
            }
            catch { return null; }
        }

        private static bool ProbeLegacy(int port, int timeoutMs)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect(IPAddress.Loopback, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    client.EndConnect(ar);
                    client.ReceiveTimeout = timeoutMs;
                    client.SendTimeout = timeoutMs;
                    var stream = client.GetStream();
                    stream.Write(new byte[] { 0xFE, 0x01 }, 0, 2);
                    stream.Flush();
                    int b = stream.ReadByte();
                    return b == 0xFF;
                }
            }
            catch { return false; }
        }

        private static string FlattenDescription(JsonValue desc)
        {
            if (desc == null) return "";
            if (desc.Kind == JsonKind.String) return desc.StringValue;

            var sb = new StringBuilder();
            AppendDescription(desc, sb);
            return sb.ToString();
        }

        private static void AppendDescription(JsonValue v, StringBuilder sb)
        {
            if (v == null) return;
            switch (v.Kind)
            {
                case JsonKind.String:
                    sb.Append(v.StringValue);
                    break;
                case JsonKind.Object:
                    var text = v["text"];
                    if (text != null && text.Kind == JsonKind.String) sb.Append(text.StringValue);
                    var translate = v["translate"];
                    if (translate != null && translate.Kind == JsonKind.String) sb.Append(translate.StringValue);
                    var extra = v["extra"];
                    if (extra != null && extra.Kind == JsonKind.Array)
                        foreach (var child in extra.Items()) AppendDescription(child, sb);
                    break;
                case JsonKind.Array:
                    foreach (var child in v.Items()) AppendDescription(child, sb);
                    break;
            }
        }

        public static string CleanMotd(string motd)
        {
            if (string.IsNullOrEmpty(motd)) return "";
            var sb = new StringBuilder(motd.Length);
            for (int i = 0; i < motd.Length; i++)
            {
                char c = motd[i];
                if (c == '\u00A7' && i + 1 < motd.Length) { i++; continue; }
                if (c == '\r' || c == '\n') { sb.Append(' '); continue; }
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        // ------------------------------------------------------------------ 手动端口广播

        /// <summary>
        /// 向核心的端口扫描器广播指定端口。仅在调用方已确认该端口是真实 Minecraft 服务器后使用，
        /// 用于让核心采用用户手动指定的端口（核心本身只接受局域网广播发现）。
        /// </summary>
        public void StartAnnounce(int port, string motd)
        {
            StopAnnounce();
            _announcePort = port;
            _announceMotd = string.IsNullOrWhiteSpace(motd) ? "Minecraft Server" : CleanMotd(motd);
            if (_announceMotd.IndexOf(TerracottaMotdMark, StringComparison.Ordinal) >= 0)
                _announceMotd = "Minecraft Server";
            _announcing = true;
            _announceThread = new Thread(AnnounceLoop) { IsBackground = true, Name = "McLanAnnouncer" };
            _announceThread.Start();
            LogBus.Info("Detector", "开始向核心广播手动指定端口 " + port);
        }

        public void StopAnnounce()
        {
            _announcing = false;
            _announceThread = null;
        }

        private void AnnounceLoop()
        {
            var addrs = LocalIPv4Addresses();
            if (addrs.Count == 0) addrs.Add(IPAddress.Any);

            var sockets = new List<Socket>();
            foreach (var addr in addrs)
            {
                try
                {
                    var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    sock.Bind(new IPEndPoint(addr, 0));
                    sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 4);
                    sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
                    sockets.Add(sock);
                }
                catch { }
            }

            var target = new IPEndPoint(IPAddress.Parse(MulticastGroup), LanPort);
            while (_announcing && !_stopping)
            {
                string message = "[MOTD]" + _announceMotd + "[/MOTD][AD]" +
                                 _announcePort.ToString(CultureInfo.InvariantCulture) + "[/AD]";
                byte[] data = Encoding.UTF8.GetBytes(message);
                foreach (var sock in sockets)
                {
                    try { sock.SendTo(data, target); } catch { }
                }
                Thread.Sleep(250);
            }

            foreach (var s in sockets) { try { s.Close(); } catch { } }
        }
    }

    internal static class ConcurrentExtensions
    {
        public static TValue GetOrAdd<TKey, TValue>(this ConcurrentDictionary<TKey, TValue> dict,
            TKey key, Func<TKey, TValue> factory, out bool added)
        {
            while (true)
            {
                TValue existing;
                if (dict.TryGetValue(key, out existing))
                {
                    added = false;
                    return existing;
                }
                TValue created = factory(key);
                if (dict.TryAdd(key, created))
                {
                    added = true;
                    return created;
                }
            }
        }
    }
}
