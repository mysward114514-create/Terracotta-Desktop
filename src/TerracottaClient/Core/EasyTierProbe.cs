using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TerracottaClient.Core
{
    public sealed class EtPeer
    {
        public string Hostname { get; set; }
        public string Ipv4 { get; set; }
        public string Cidr { get; set; }
        public string Cost { get; set; }
        public string LatRaw { get; set; }
        public double? LatencyMs { get; set; }
        public string LossRate { get; set; }
        public string TunnelProto { get; set; }
        public string NatType { get; set; }
        public string Id { get; set; }
        public string Version { get; set; }

        public bool IsSelf { get; set; }
        public bool IsPublicServer { get; set; }
        public bool IsRoomHost { get; set; }

        public int PathLen { get; set; }
        public string NextHop { get; set; }
        public string ConnType { get; set; }     // local | p2p | relay | unknown

        public string ConnTypeText
        {
            get
            {
                switch (ConnType)
                {
                    case "local": return "本机";
                    case "p2p": return "P2P 直连";
                    case "relay": return "中继转发";
                    default: return "未知";
                }
            }
        }

        public string LatencyText
        {
            get
            {
                if (LatencyMs.HasValue) return LatencyMs.Value.ToString("0.#", CultureInfo.InvariantCulture) + " ms";
                return "—";
            }
        }

        public string NatTypeText
        {
            get
            {
                switch (NatType)
                {
                    case "OpenInternet": return "公网直连";
                    case "NoPat": return "无 NAT";
                    case "FullCone": return "全锥形 NAT";
                    case "Restricted": return "受限锥形 NAT";
                    case "PortRestricted": return "端口受限 NAT";
                    case "Symmetric": return "对称 NAT";
                    case "SymmetricUdpWall": return "对称 NAT（UDP 防火墙）";
                    case "SymmetricEasyIncrease": return "对称 NAT（端口递增）";
                    case "SymmetricEasyDecrease": return "对称 NAT（端口递减）";
                    case "Unknown": return "未探测";
                    default: return string.IsNullOrEmpty(NatType) ? "未探测" : NatType;
                }
            }
        }
    }

    public sealed class EtSnapshot
    {
        public bool Available;
        public string Error;
        public List<EtPeer> Peers = new List<EtPeer>();
        public DateTime Time = DateTime.Now;

        /// <summary>房间内的其他节点（不含本机与公共中继服务器）。</summary>
        public List<EtPeer> Members
        {
            get
            {
                var list = new List<EtPeer>();
                foreach (var p in Peers)
                    if (!p.IsSelf && !p.IsPublicServer) list.Add(p);
                return list;
            }
        }

        public EtPeer HostPeer
        {
            get
            {
                foreach (var p in Peers) if (p.IsRoomHost) return p;
                return null;
            }
        }
    }

    /// <summary>
    /// 通过核心释放到临时目录的 easytier-cli 读取真实网络状态（节点、延迟、连接方式），
    /// 并可在访客侧用 c:ping 主动测量到房主的往返延迟。全部数据来自 EasyTier / 陶瓦核心本身。
    /// </summary>
    public static class EasyTierProbe
    {
        private static readonly Regex RpcRegex = new Regex(@"rpc=(\d+)", RegexOptions.Compiled);
        private static readonly Regex HostPortRegex = new Regex(@"HostOk \{ code: ""[^""]*"", port: (\d+)", RegexOptions.Compiled);

        public static string FindWorkDirByPid(int pid)
        {
            try
            {
                string root = AppPaths.CoreTempRoot;
                if (!Directory.Exists(root)) return null;
                string[] dirs = Directory.GetDirectories(root);
                string suffix = "-" + pid.ToString(CultureInfo.InvariantCulture);
                foreach (var d in dirs)
                {
                    if (Path.GetFileName(d).EndsWith(suffix, StringComparison.Ordinal)) return d;
                }
                // 复用他人核心时找不到自己的 pid 目录：取最新创建的目录
                string newest = null;
                DateTime newestTime = DateTime.MinValue;
                foreach (var d in dirs)
                {
                    var info = new DirectoryInfo(d);
                    if (info.CreationTime > newestTime) { newestTime = info.CreationTime; newest = d; }
                }
                return newest;
            }
            catch { return null; }
        }

        private static string FindCli(string workDir)
        {
            try
            {
                string etDir = Path.Combine(workDir, "embedded-easytier");
                if (!Directory.Exists(etDir)) return null;
                foreach (var f in Directory.GetFiles(etDir, "*.exe"))
                {
                    string name = Path.GetFileName(f).ToLowerInvariant();
                    if (name.Contains("cli")) return f;
                }
            }
            catch { }
            return null;
        }

        private static string ReadLogTail(string workDir, int maxBytes)
        {
            try
            {
                string log = Path.Combine(workDir, "application.log");
                if (!File.Exists(log)) return null;
                using (var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long len = fs.Length;
                    int take = (int)Math.Min(maxBytes, len);
                    fs.Seek(len - take, SeekOrigin.Begin);
                    var buf = new byte[take];
                    int read = fs.Read(buf, 0, take);
                    return Encoding.UTF8.GetString(buf, 0, read);
                }
            }
            catch { return null; }
        }

        public static int? FindRpcPort(string workDir)
        {
            string tail = ReadLogTail(workDir, 256 * 1024);
            if (tail == null) return null;
            Match m = null;
            foreach (Match cur in RpcRegex.Matches(tail)) m = cur;   // 取最后一次启动记录
            if (m == null) return null;
            int port;
            return int.TryParse(m.Groups[1].Value, out port) ? (int?)port : null;
        }

        /// <summary>核心实际选用的本机 Minecraft 端口（从核心日志的 HostOk 状态记录读取）。</summary>
        public static int? FindHostMcPort(string workDir)
        {
            string tail = ReadLogTail(workDir, 512 * 1024);
            if (tail == null) return null;
            Match m = null;
            foreach (Match cur in HostPortRegex.Matches(tail)) m = cur;
            if (m == null) return null;
            int port;
            return int.TryParse(m.Groups[1].Value, out port) ? (int?)port : null;
        }

        private static bool RunCli(string cli, string arguments, out string stdout, out string stderr, int timeoutMs = 8000)
        {
            stdout = null;
            stderr = null;
            try
            {
                var psi = new ProcessStartInfo(cli, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = Path.GetTempPath()
                };
                var proc = new Process { StartInfo = psi };
                var outSb = new StringBuilder();
                var errSb = new StringBuilder();
                proc.OutputDataReceived += (s, e) => { if (e.Data != null) outSb.AppendLine(e.Data); };
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) errSb.AppendLine(e.Data); };
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                if (!proc.WaitForExit(timeoutMs))
                {
                    try { proc.Kill(); } catch { }
                    stdout = outSb.ToString();
                    stderr = "easytier-cli 执行超时";
                    return false;
                }
                stdout = outSb.ToString();
                stderr = errSb.ToString();
                return proc.ExitCode == 0;
            }
            catch (Exception ex)
            {
                stderr = ex.Message;
                return false;
            }
        }

        public static EtSnapshot Query(int corePid)
        {
            var snap = new EtSnapshot();
            string workDir = FindWorkDirByPid(corePid);
            if (workDir == null)
            {
                snap.Error = "未找到核心工作目录";
                return snap;
            }
            string cli = FindCli(workDir);
            if (cli == null)
            {
                snap.Error = "未找到 easytier-cli（联机尚未建立）";
                return snap;
            }
            int? rpc = FindRpcPort(workDir);
            if (rpc == null)
            {
                snap.Error = "未解析到 EasyTier RPC 端口";
                return snap;
            }

            string portal = "127.0.0.1:" + rpc.Value.ToString(CultureInfo.InvariantCulture);
            string peerOut, err;
            if (!RunCli(cli, "-p " + portal + " -o json peer", out peerOut, out err))
            {
                snap.Error = string.IsNullOrEmpty(err) ? "easytier-cli 调用失败" : err.Trim();
                return snap;
            }

            JsonValue peers;
            if (!JsonValue.TryParse(peerOut ?? "", out peers) || peers.Kind != JsonKind.Array)
            {
                snap.Error = "无法解析节点信息";
                return snap;
            }

            string routeOut;
            JsonValue routes = null;
            if (RunCli(cli, "-p " + portal + " -o json route", out routeOut, out err))
                JsonValue.TryParse(routeOut ?? "", out routes);

            foreach (var item in peers.Items())
            {
                var p = new EtPeer
                {
                    Hostname = item["hostname"].AsString(""),
                    Ipv4 = item["ipv4"].AsString(""),
                    Cidr = item["cidr"].AsString(""),
                    Cost = item["cost"].AsString(""),
                    LatRaw = item["lat_ms"].AsString(""),
                    LossRate = item["loss_rate"].AsString(""),
                    TunnelProto = item["tunnel_proto"].AsString(""),
                    NatType = item["nat_type"].AsString(""),
                    Id = item["id"].AsString(""),
                    Version = item["version"].AsString("")
                };

                double lat;
                if (double.TryParse(p.LatRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out lat))
                    p.LatencyMs = lat;

                p.IsSelf = string.Equals(p.Cost, "Local", StringComparison.OrdinalIgnoreCase);
                p.IsRoomHost = p.Hostname != null && p.Hostname.StartsWith("scaffolding-mc-server-", StringComparison.Ordinal);
                p.IsPublicServer = !p.IsSelf && !p.IsRoomHost
                                   && (p.Hostname ?? "").IndexOf("PublicServer", StringComparison.OrdinalIgnoreCase) >= 0;

                // 连接方式：优先使用路由表（next_hop / path_len）
                p.ConnType = "unknown";
                if (p.IsSelf)
                {
                    p.ConnType = "local";
                }
                else if (routes != null && routes.Kind == JsonKind.Array)
                {
                    foreach (var r in routes.Items())
                    {
                        string host = r["hostname"].AsString("");
                        string ip = r["ipv4"].AsString("");
                        bool match = (!string.IsNullOrEmpty(host) && string.Equals(host, p.Hostname, StringComparison.Ordinal))
                                     || (!string.IsNullOrEmpty(ip) && ip.StartsWith(p.Ipv4 ?? "###", StringComparison.Ordinal));
                        if (!match) continue;

                        p.PathLen = r["path_len"].AsInt(0);
                        p.NextHop = r["next_hop_hostname"].AsString("");
                        bool direct = string.Equals(p.NextHop, "DIRECT", StringComparison.OrdinalIgnoreCase);
                        if (direct && p.PathLen <= 1) p.ConnType = "p2p";
                        else if (p.PathLen >= 2) p.ConnType = "relay";
                        else p.ConnType = direct ? "p2p" : "relay";
                        break;
                    }
                }

                if (p.ConnType == "unknown" && !p.IsSelf)
                {
                    if (string.Equals(p.Cost, "p2p", StringComparison.OrdinalIgnoreCase)) p.ConnType = "p2p";
                    else if (!string.IsNullOrEmpty(p.Cost) && p.Cost != "-" && !string.Equals(p.Cost, "Local", StringComparison.OrdinalIgnoreCase))
                        p.ConnType = "relay";
                }

                snap.Peers.Add(p);
            }

            snap.Available = true;
            snap.Time = DateTime.Now;
            return snap;
        }

        // ------------------------------------------------------------------ 访客侧主动延迟测量

        public sealed class PingForward : IDisposable
        {
            public string Cli;
            public string Portal;
            public int LocalPort;
            public int RemotePort;
            public string RemoteIp;
            public bool Added;

            public void Dispose()
            {
                if (!Added || Cli == null) return;
                string outp, err;
                RunCli(Cli, "-p " + Portal + " port-forward remove tcp 127.0.0.1:" + LocalPort, out outp, out err, 4000);
            }
        }

        /// <summary>为访客建立一条到房主脚手架服务的本地端口转发，用于主动测量延迟。</summary>
        public static PingForward EnsureHostForward(int corePid, string hostIp, int scaffoldingPort)
        {
            var fwd = new PingForward { RemoteIp = hostIp, RemotePort = scaffoldingPort };
            string workDir = FindWorkDirByPid(corePid);
            if (workDir == null) return fwd;
            string cli = FindCli(workDir);
            int? rpc = FindRpcPort(workDir);
            if (cli == null || rpc == null) return fwd;

            int localPort = GetFreePort();
            if (localPort == 0) return fwd;

            fwd.Cli = cli;
            fwd.Portal = "127.0.0.1:" + rpc.Value.ToString(CultureInfo.InvariantCulture);
            fwd.LocalPort = localPort;

            string args = string.Format("-p {0} port-forward add tcp 127.0.0.1:{1} {2}:{3}",
                fwd.Portal, localPort, hostIp, scaffoldingPort);
            string outp, err;
            bool ok = RunCli(cli, args, out outp, out err, 6000);
            fwd.Added = ok;
            if (!ok) LogBus.Warn("EasyTier", "建立延迟探测转发失败：" + (err ?? "").Trim());
            return fwd;
        }

        private static int GetFreePort()
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                return port;
            }
            catch { return 0; }
        }

        private static readonly byte[] Fingerprint = new byte[]
        {
            0x41, 0x57, 0x48, 0x44, 0x86, 0x37, 0x40, 0x59,
            0x57, 0x44, 0x92, 0x43, 0x96, 0x99, 0x85, 0x01
        };

        /// <summary>通过脚手架协议 c:ping 测量往返延迟（毫秒）。失败返回 null。</summary>
        public static double? MeasurePing(int localPort, int timeoutMs = 3000)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var ar = client.BeginConnect(IPAddress.Loopback, localPort, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return null;
                    client.EndConnect(ar);
                    client.ReceiveTimeout = timeoutMs;
                    client.SendTimeout = timeoutMs;

                    byte[] kind = Encoding.ASCII.GetBytes("c:ping");
                    var packet = new byte[1 + kind.Length + 4 + Fingerprint.Length];
                    packet[0] = (byte)kind.Length;
                    Buffer.BlockCopy(kind, 0, packet, 1, kind.Length);
                    int bodyLen = Fingerprint.Length;
                    packet[1 + kind.Length + 0] = (byte)((bodyLen >> 24) & 0xFF);
                    packet[1 + kind.Length + 1] = (byte)((bodyLen >> 16) & 0xFF);
                    packet[1 + kind.Length + 2] = (byte)((bodyLen >> 8) & 0xFF);
                    packet[1 + kind.Length + 3] = (byte)(bodyLen & 0xFF);
                    Buffer.BlockCopy(Fingerprint, 0, packet, 1 + kind.Length + 4, Fingerprint.Length);

                    var stream = client.GetStream();
                    var sw = Stopwatch.StartNew();
                    stream.Write(packet, 0, packet.Length);
                    stream.Flush();

                    var head = new byte[5];
                    if (!ReadExact(stream, head, 5)) return null;
                    int size = (head[1] << 24) | (head[2] << 16) | (head[3] << 8) | head[4];
                    if (size < 0 || size > 4096) return null;
                    var body = new byte[size];
                    if (size > 0 && !ReadExact(stream, body, size)) return null;
                    sw.Stop();

                    if (head[0] != 0) return null;
                    if (body.Length != Fingerprint.Length) return null;
                    for (int i = 0; i < Fingerprint.Length; i++)
                        if (body[i] != Fingerprint[i]) return null;

                    return sw.Elapsed.TotalMilliseconds;
                }
            }
            catch { return null; }
        }

        private static bool ReadExact(NetworkStream stream, byte[] buffer, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n <= 0) return false;
                read += n;
            }
            return true;
        }

        public static int? ParseScaffoldingPort(string hostname)
        {
            const string prefix = "scaffolding-mc-server-";
            if (string.IsNullOrEmpty(hostname) || !hostname.StartsWith(prefix, StringComparison.Ordinal)) return null;
            int port;
            return int.TryParse(hostname.Substring(prefix.Length), out port) ? (int?)port : null;
        }

        /// <summary>读取当前 EasyTier 实例建立的所有本地端口转发（用于排除隧道端口，避免误判为本机服务器）。</summary>
        public static HashSet<int> GetForwardedLocalPorts(int corePid)
        {
            var result = new HashSet<int>();
            string workDir = FindWorkDirByPid(corePid);
            if (workDir == null) return result;
            string cli = FindCli(workDir);
            int? rpc = FindRpcPort(workDir);
            if (cli == null || rpc == null) return result;

            string outp, err;
            if (!RunCli(cli, "-p 127.0.0.1:" + rpc.Value.ToString(CultureInfo.InvariantCulture) + " -o json port-forward",
                    out outp, out err, 5000))
                return result;

            JsonValue root;
            if (!JsonValue.TryParse(outp ?? "", out root) || root.Kind != JsonKind.Array) return result;

            foreach (var item in root.Items())
            {
                var bind = item["bind_addr"];
                int port = bind["port"].AsInt(0);
                if (port > 0) result.Add(port);
            }
            return result;
        }
    }
}
