using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;

namespace TerracottaClient.Core
{
    public sealed class ProfileInfo
    {
        public string MachineId { get; set; }
        public string Name { get; set; }
        public string Vendor { get; set; }
        public string Kind { get; set; }   // HOST | LOCAL | GUEST

        public bool IsSelf { get; set; }

        public string DisplayName
        {
            get { return string.IsNullOrWhiteSpace(Name) ? "未命名玩家" : Name; }
        }

        public string KindText
        {
            get
            {
                switch (Kind)
                {
                    case "HOST": return "房主";
                    case "LOCAL": return "本机";
                    case "GUEST": return "访客";
                    default: return Kind ?? "";
                }
            }
        }
    }

    public sealed class CoreSnapshot
    {
        public string State = "waiting";
        public int Index;
        public string Room;
        public string Url;
        public string Difficulty;
        public int ExceptionType = -1;
        public List<ProfileInfo> Profiles = new List<ProfileInfo>();
        public DateTime Time = DateTime.Now;
        public string Signature = "";

        public bool IsHost { get { return State == "host-ok" || State == "host-starting" || State == "host-scanning"; } }
        public bool IsGuest { get { return State == "guest-ok" || State == "guest-starting" || State == "guest-connecting"; } }
        public bool IsError { get { return State == "exception"; } }
        public bool IsIdle { get { return State == "waiting"; } }
    }

    public sealed class CoreMeta
    {
        public string Version { get; set; }
        public string CompileTimestamp { get; set; }
        public string EasyTierVersion { get; set; }
        public int YggdrasilPort { get; set; }
        public string TargetTuple { get; set; }
    }

    /// <summary>
    /// 陶瓦联机核心（Terracotta 0.4.2，原版未修改二进制）的进程与 HTTP 控制接口封装。
    /// 通信完全通过核心官方提供的本机回环 HTTP API 完成，不重新实现任何联机协议。
    /// </summary>
    public sealed class CoreClient : IDisposable
    {
        public const string CoreVersion = "0.4.2";

        private const int PollIntervalMs = 500;
        private const int MaxPollFailures = 6;

        private readonly object _sync = new object();
        private Process _proc;
        private JobObject _job;
        private Thread _pollThread;
        private volatile bool _stopping;
        private volatile bool _running;
        private int _port;
        private bool _ownsCore;
        private int _failCount;
        private int _restartAttempts;
        private int _restarting;
        private string _lastSignature;
        private string _machineId;

        public event EventHandler<CoreSnapshot> SnapshotChanged;
        public event EventHandler<bool> RunningChanged;

        public bool IsRunning { get { return _running; } }
        public bool OwnsCore { get { return _ownsCore; } }
        public int Port { get { return _port; } }
        public CoreMeta Meta { get; private set; }
        public string LastError { get; private set; }
        public string CoreExePath { get; private set; }
        public int CorePid { get { return _proc != null && !_proc.HasExited ? _proc.Id : 0; } }

        public string CoreWorkDir
        {
            get
            {
                int pid = CorePid;
                if (pid == 0) return null;
                return EasyTierProbe.FindWorkDirByPid(pid);
            }
        }

        // ------------------------------------------------------------------ 运行时释放

        private static void ExtractResource(string resourceName, string targetPath)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException("内置资源缺失：" + resourceName);

                if (File.Exists(targetPath))
                {
                    var fi = new FileInfo(targetPath);
                    if (fi.Length == stream.Length) return;   // 已存在且大小一致，直接复用
                }

                string tmp = targetPath + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.CopyTo(fs);
                }
                if (File.Exists(targetPath)) File.Delete(targetPath);
                File.Move(tmp, targetPath);
            }
        }

        public string EnsureRuntime()
        {
            string dir = Path.Combine(AppPaths.CoreRuntimeDir, "terracotta-" + CoreVersion);
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "terracotta.exe");
            string vcr = Path.Combine(dir, "VCRUNTIME140.DLL");
            ExtractResource("core.terracotta.exe", exe);
            ExtractResource("core.vcruntime140.dll", vcr);
            CoreExePath = exe;
            return exe;
        }

        // ------------------------------------------------------------------ 启动 / 停止

        public bool Start(out string error)
        {
            error = null;
            lock (_sync)
            {
                if (_running) return true;
                _stopping = false;
                LastError = null;

                try
                {
                    string exe = EnsureRuntime();
                    string portFile = AppPaths.CorePortFile;
                    try { if (File.Exists(portFile)) File.Delete(portFile); } catch { }
                    try { if (File.Exists(portFile + ".tmp")) File.Delete(portFile + ".tmp"); } catch { }

                    var psi = new ProcessStartInfo(exe, "--hmcl2 \"" + portFile + "\"")
                    {
                        WorkingDirectory = Path.GetDirectoryName(exe),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };

                    LogBus.Info("Core", "启动联机核心：" + exe);
                    _job = new JobObject();
                    _proc = Process.Start(psi);
                    if (_proc == null) throw new InvalidOperationException("无法启动核心进程");
                    try { _job.Assign(_proc.Handle); } catch { }

                    var sw = Stopwatch.StartNew();
                    int port = 0;
                    while (sw.ElapsedMilliseconds < 20000)
                    {
                        if (port == 0 && File.Exists(portFile))
                        {
                            try
                            {
                                var json = JsonValue.Parse(File.ReadAllText(portFile, Encoding.UTF8));
                                port = json["port"].AsInt(0);
                            }
                            catch { }
                        }
                        if (port != 0) break;
                        if (_proc.HasExited)
                            throw new InvalidOperationException("核心进程提前退出（退出码 " + _proc.ExitCode + "）");
                        Thread.Sleep(100);
                    }
                    if (port == 0)
                        throw new TimeoutException("等待核心 HTTP 服务就绪超时（20 秒）");

                    _port = port;

                    // 判定进程归属：若我们的进程在写出端口后很快退出，说明复用了机器上已有的核心实例。
                    Thread.Sleep(1200);
                    bool alive;
                    try { alive = !_proc.HasExited; } catch { alive = false; }
                    _ownsCore = alive;

                    Meta = FetchMeta();
                    if (Meta == null)
                        throw new InvalidOperationException("核心 HTTP 接口无响应");

                    _machineId = ReadMachineId();
                    _lastSignature = null;
                    _failCount = 0;
                    _running = true;

                    LogBus.Info("Core", string.Format(
                        "核心就绪：端口 {0}，版本 {1}，EasyTier {2}，{3}",
                        _port, Meta.Version, Meta.EasyTierVersion,
                        _ownsCore ? "由本程序托管" : "复用已有实例"));

                    StartPollThread();
                    RaiseRunning(true);
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    LastError = error;
                    LogBus.Error("Core", "启动核心失败：" + error);
                    CleanupProcess(false);
                    _running = false;
                    RaiseRunning(false);
                    return false;
                }
            }
        }

        private void StartPollThread()
        {
            _pollThread = new Thread(PollLoop) { IsBackground = true, Name = "CorePoller" };
            _pollThread.Start();
        }

        private void PollLoop()
        {
            while (!_stopping)
            {
                try
                {
                    string body;
                    int status;
                    body = HttpGet("/state", 2000, out status);
                    var snap = ParseSnapshot(body);
                    if (_failCount > 0)
                    {
                        LogBus.Info("Core", "核心状态轮询已恢复");
                        _failCount = 0;
                    }
                    Interlocked.Exchange(ref _restartAttempts, 0);

                    if (snap.Signature != _lastSignature)
                    {
                        _lastSignature = snap.Signature;
                        var handler = SnapshotChanged;
                        if (handler != null)
                        {
                            try { handler(this, snap); } catch (Exception ex) { LogBus.Error("Core", "状态回调异常：" + ex.Message); }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (_stopping) break;
                    _failCount++;
                    if (_failCount == 1)
                        LogBus.Warn("Core", "轮询核心状态失败：" + ex.Message);
                    if (_failCount >= MaxPollFailures)
                    {
                        LogBus.Error("Core", "连续 " + MaxPollFailures + " 次无法访问核心，判定核心已不可用");
                        _stopping = true;   // 先结束本轮询线程，避免线程叠加
                        ThreadPool.QueueUserWorkItem(_ => RestartCore());
                        return;
                    }
                }
                Thread.Sleep(PollIntervalMs);
            }
        }

        private void RestartCore()
        {
            if (Interlocked.Exchange(ref _restarting, 1) == 1) return;
            try
            {
                bool wasOwner;
                lock (_sync) { wasOwner = _ownsCore; }

                if (!wasOwner)
                {
                    _running = false;
                    RaiseRunning(false);
                    return;
                }

                if (Interlocked.Increment(ref _restartAttempts) > 3)
                {
                    LogBus.Error("Core", "核心连续重启失败，停止自动重启");
                    _running = false;
                    LastError = "联机核心连续重启失败";
                    RaiseRunning(false);
                    return;
                }

                LogBus.Warn("Core", "尝试重启联机核心…");
                string err;
                lock (_sync)
                {
                    CleanupProcess(false);
                    _running = false;
                    if (!Start(out err))
                    {
                        LastError = err;
                        RaiseRunning(false);
                        return;
                    }
                }
                LogBus.Info("Core", "核心已重启");
            }
            catch (Exception ex)
            {
                LogBus.Error("Core", "重启核心时出错：" + ex.Message);
                _running = false;
                RaiseRunning(false);
            }
            finally
            {
                Interlocked.Exchange(ref _restarting, 0);
            }
        }

        public void Stop()
        {
            lock (_sync)
            {
                _stopping = true;
                if (!_running && _proc == null) return;
                LogBus.Info("Core", "正在关闭联机核心…");
                if (_ownsCore && _port > 0)
                {
                    try { int s; HttpGet("/panic?peaceful=true", 1500, out s); }
                    catch { /* 核心主动退出时连接会被重置，属正常现象 */ }

                    try
                    {
                        if (_proc != null && !_proc.HasExited)
                        {
                            if (!_proc.WaitForExit(3000))
                            {
                                LogBus.Warn("Core", "核心未在 3 秒内退出，强制结束");
                                try { _proc.Kill(); } catch { }
                            }
                        }
                    }
                    catch { }
                }
                CleanupProcess(_ownsCore);
                _running = false;
                _port = 0;
                RaiseRunning(false);
                LogBus.Info("Core", "核心已关闭");
            }
        }

        private void CleanupProcess(bool terminateJob)
        {
            try
            {
                if (_job != null)
                {
                    if (terminateJob && _ownsCore) _job.Terminate();
                    _job.Dispose();
                }
            }
            catch { }
            _job = null;

            try
            {
                if (_proc != null)
                {
                    if (_ownsCore && !_proc.HasExited)
                    {
                        try { _proc.Kill(); } catch { }
                    }
                    _proc.Dispose();
                }
            }
            catch { }
            _proc = null;
        }

        public void Dispose()
        {
            Stop();
        }

        // ------------------------------------------------------------------ HTTP

        private string HttpGet(string path, int timeoutMs, out int statusCode)
        {
            statusCode = 0;
            if (_port <= 0) throw new InvalidOperationException("核心尚未启动");
            var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + _port + path);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.Proxy = null;
            req.KeepAlive = true;
            req.UserAgent = "TerracottaClient/1.0";
            req.Accept = "application/json";

            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    statusCode = (int)resp.StatusCode;
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        return sr.ReadToEnd();
                }
            }
            catch (WebException we)
            {
                var hr = we.Response as HttpWebResponse;
                if (hr != null)
                {
                    statusCode = (int)hr.StatusCode;
                    using (var sr = new StreamReader(hr.GetResponseStream(), Encoding.UTF8))
                        return sr.ReadToEnd();
                }
                throw;
            }
        }

        public CoreMeta FetchMeta()
        {
            try
            {
                int status;
                string body = HttpGet("/meta", 3000, out status);
                var j = JsonValue.Parse(body);
                return new CoreMeta
                {
                    Version = j["version"].AsString(""),
                    CompileTimestamp = j["compile_timestamp"].AsString(""),
                    EasyTierVersion = j["easytier_version"].AsString(""),
                    YggdrasilPort = j["yggdrasil_port"].AsInt(0),
                    TargetTuple = j["target_tuple"].AsString("")
                };
            }
            catch (Exception ex)
            {
                LogBus.Warn("Core", "读取 /meta 失败：" + ex.Message);
                return null;
            }
        }

        /// <summary>创建房间（房主）。</summary>
        public bool StartHost(string player, IList<string> extraNodes, string room, out string error)
        {
            error = null;
            var sb = new StringBuilder("/state/scanning?");
            AppendParam(sb, "player", player);
            if (!string.IsNullOrWhiteSpace(room)) AppendParam(sb, "room", room);
            AppendNodes(sb, extraNodes);
            try
            {
                int status;
                HttpGet(sb.ToString(), 4000, out status);
                LogBus.Info("Core", "已请求创建房间" + (string.IsNullOrWhiteSpace(room) ? "" : "（指定房间码 " + room + "）"));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                LogBus.Error("Core", "创建房间请求失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>加入房间（访客）。</summary>
        public bool StartGuest(string room, string player, IList<string> extraNodes, out string error)
        {
            error = null;
            var sb = new StringBuilder("/state/guesting?");
            AppendParam(sb, "room", room);
            AppendParam(sb, "player", player);
            AppendNodes(sb, extraNodes);
            try
            {
                int status;
                HttpGet(sb.ToString(), 4000, out status);
                if (status == 400)
                {
                    error = "房间码格式不正确，或当前已有进行中的联机。";
                    LogBus.Warn("Core", "加入房间被拒绝（400）：" + room);
                    return false;
                }
                LogBus.Info("Core", "已请求加入房间 " + room);
                return true;
            }
            catch (WebException we)
            {
                var hr = we.Response as HttpWebResponse;
                if (hr != null && (int)hr.StatusCode == 400)
                {
                    error = "房间码格式不正确，或当前已有进行中的联机。";
                    return false;
                }
                error = we.Message;
                LogBus.Error("Core", "加入房间请求失败：" + we.Message);
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                LogBus.Error("Core", "加入房间请求失败：" + ex.Message);
                return false;
            }
        }

        public void ResetToIdle()
        {
            try
            {
                int status;
                HttpGet("/state/ide", 3000, out status);
                LogBus.Info("Core", "已重置为待机状态");
            }
            catch (Exception ex)
            {
                LogBus.Warn("Core", "重置状态失败：" + ex.Message);
            }
        }

        public string FetchCoreLog(int maxBytes)
        {
            try
            {
                int status;
                string body = HttpGet("/log?fetch=true", 5000, out status);
                if (body != null && body.Length > maxBytes)
                    body = body.Substring(body.Length - maxBytes);
                return body ?? "";
            }
            catch (Exception ex)
            {
                LogBus.Warn("Core", "读取核心日志失败：" + ex.Message);
                return null;
            }
        }

        private static void AppendParam(StringBuilder sb, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            if (sb.Length > 0 && sb[sb.Length - 1] != '?') sb.Append('&');
            sb.Append(key).Append('=').Append(Uri.EscapeDataString(value));
        }

        private static void AppendNodes(StringBuilder sb, IList<string> nodes)
        {
            if (nodes == null) return;
            foreach (var node in nodes)
            {
                if (string.IsNullOrWhiteSpace(node)) continue;
                if (sb.Length > 0 && sb[sb.Length - 1] != '?') sb.Append('&');
                sb.Append("public_nodes=").Append(Uri.EscapeDataString(node.Trim()));
            }
        }

        // ------------------------------------------------------------------ 状态解析

        private CoreSnapshot ParseSnapshot(string body)
        {
            var j = JsonValue.Parse(body);
            var snap = new CoreSnapshot
            {
                State = j["state"].AsString("waiting"),
                Index = j["index"].AsInt(0),
                Room = j["room"].AsString(null),
                Url = j["url"].AsString(null),
                Difficulty = j["difficulty"].AsString(null),
                ExceptionType = j["type"] != null ? j["type"].AsInt(-1) : -1,
                Time = DateTime.Now
            };

            var profiles = j["profiles"];
            if (profiles != null && profiles.Kind == JsonKind.Array)
            {
                foreach (var p in profiles.Items())
                {
                    var info = new ProfileInfo
                    {
                        MachineId = p["machine_id"].AsString(""),
                        Name = p["name"].AsString(""),
                        Vendor = p["vendor"].AsString(""),
                        Kind = p["kind"].AsString("")
                    };
                    info.IsSelf = info.Kind == "LOCAL"
                                  || (!string.IsNullOrEmpty(_machineId) && info.MachineId == _machineId);
                    snap.Profiles.Add(info);
                }
            }

            var sig = new StringBuilder();
            sig.Append(snap.State).Append('|').Append(snap.Index).Append('|')
               .Append(snap.Room).Append('|').Append(snap.Url).Append('|')
               .Append(snap.Difficulty).Append('|').Append(snap.ExceptionType).Append('|');
            foreach (var p in snap.Profiles)
                sig.Append(p.MachineId).Append(',').Append(p.Name).Append(',').Append(p.Kind).Append(';');
            snap.Signature = sig.ToString();
            return snap;
        }

        private static string ReadMachineId()
        {
            try
            {
                string path = Path.Combine(AppPaths.CoreTempRoot, "machine-id");
                if (!File.Exists(path)) return null;
                var bytes = File.ReadAllBytes(path);
                if (bytes.Length < 16) return null;
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
            catch { return null; }
        }

        private void RaiseRunning(bool running)
        {
            var h = RunningChanged;
            if (h != null)
            {
                try { h(this, running); } catch { }
            }
        }
    }
}
