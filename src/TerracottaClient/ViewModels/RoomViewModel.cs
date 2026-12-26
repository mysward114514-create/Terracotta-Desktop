using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using TerracottaClient.Core;

namespace TerracottaClient.ViewModels
{
    public sealed class RoomViewModel : ViewModelBase
    {
        private const int MaxReconnectAttempts = 3;

        private readonly MainViewModel _main;
        private readonly Dispatcher _dispatcher;

        private CoreSnapshot _snapshot;
        private string _role;                    // host | guest | null
        private string _lastPlayer = "";
        private string _lastCode = "";
        private int _requestedPort;
        private bool _announce;
        private bool _leaving;

        private HistoryEntry _history;
        private bool _roomEstablished;

        private DispatcherTimer _netTimer;
        private DispatcherTimer _reconnectTimer;
        private EasyTierProbe.PingForward _pingForward;
        private bool _networkBusy;
        private int _reconnectAttempt;
        private double? _hostPingMs;
        private string _hostIp;
        private int _hostScaffoldingPort;
        private EtSnapshot _lastEt;

        private readonly HashSet<string> _knownPlayers = new HashSet<string>(StringComparer.Ordinal);

        public ObservableCollectionEx<PlayerItem> Players { get; private set; }
        public ObservableCollectionEx<NodeItem> Nodes { get; private set; }
        public ObservableCollectionEx<SuggestionItem> Suggestions { get; private set; }

        public RoomViewModel(MainViewModel main)
        {
            _main = main;
            _dispatcher = Application.Current.Dispatcher;
            Players = new ObservableCollectionEx<PlayerItem>();
            Nodes = new ObservableCollectionEx<NodeItem>();
            Suggestions = new ObservableCollectionEx<SuggestionItem>();

            _main.Core.SnapshotChanged += OnSnapshotChanged;
            _main.Core.RunningChanged += OnCoreRunningChanged;

            _netTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _netTimer.Tick += (s, e) => PollNetwork();
        }

        // ------------------------------------------------------------ 进入房间

        public void BeginHost(string player, int port, bool announce)
        {
            ResetRoomState();
            _role = "host";
            _lastPlayer = player ?? "";
            _requestedPort = port;
            _announce = announce;
            _history = new HistoryEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                Role = "host",
                PlayerName = _lastPlayer,
                StartedAt = DateTime.Now,
                Result = "left"
            };
            RaiseAll("HasRoom", "IsHost", "IsGuest", "RoleText", "StatusText", "StatusDetail", "StatusBrushKey",
                "RoomCode", "HasRoomCode", "DirectAddress", "HasDirectAddress", "HasError", "PortWarning");
            _netTimer.Start();
            _main.RequestTrayUpdate();
        }

        public void BeginGuest(string code, string player)
        {
            ResetRoomState();
            _role = "guest";
            _lastCode = code;
            _lastPlayer = player ?? "";
            _history = new HistoryEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                Role = "guest",
                Code = code,
                PlayerName = _lastPlayer,
                StartedAt = DateTime.Now,
                Result = "left"
            };
            RaiseAll("HasRoom", "IsHost", "IsGuest", "RoleText", "StatusText", "StatusDetail", "StatusBrushKey",
                "RoomCode", "HasRoomCode", "DirectAddress", "HasDirectAddress", "HasError", "PortWarning");
            _netTimer.Start();
            _main.RequestTrayUpdate();
        }

        private void ResetRoomState()
        {
            StopTimers();
            DisposePingForward();
            _main.Detector.ExcludedPorts = null;
            _snapshot = null;
            _leaving = false;
            _roomEstablished = false;
            _reconnectAttempt = 0;
            _hostPingMs = null;
            _hostIp = null;
            _hostScaffoldingPort = 0;
            _lastEt = null;
            _knownPlayers.Clear();
            Players.Reset(new List<PlayerItem>());
            Nodes.Reset(new List<NodeItem>());
            Suggestions.Reset(new List<SuggestionItem>());
            IsReconnecting = false;
            ReconnectingText = "";
            ErrorTitle = "";
            ErrorCause = "";
            NetworkSummary = "正在获取网络信息…";
            NetworkDetail = "";
            HostLatencyText = "—";
            ConnSummaryText = "—";
            ConnSummaryKey = "TextMuted";
            ServerInfoText = "";
            PortWarning = "";
        }

        public void StopTimers()
        {
            if (_netTimer != null) _netTimer.Stop();
            if (_reconnectTimer != null) { _reconnectTimer.Stop(); _reconnectTimer = null; }
        }

        private void DisposePingForward()
        {
            if (_pingForward != null)
            {
                try { _pingForward.Dispose(); } catch { }
                _pingForward = null;
            }
        }

        // ------------------------------------------------------------ 状态

        public bool HasRoom { get { return _role != null; } }
        public bool IsHost { get { return _role == "host"; } }
        public bool IsGuest { get { return _role == "guest"; } }

        public string RoleText
        {
            get { return _role == "host" ? "我是房主" : (_role == "guest" ? "我是访客" : ""); }
        }

        private string _statusText = "待机";
        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value); }
        }

        private string _statusDetail = "";
        public string StatusDetail
        {
            get { return _statusDetail; }
            private set { Set(ref _statusDetail, value); }
        }

        private string _statusBrushKey = "TextMuted";
        public string StatusBrushKey
        {
            get { return _statusBrushKey; }
            private set { Set(ref _statusBrushKey, value); }
        }

        public string RoomCode
        {
            get { return _snapshot != null ? (_snapshot.Room ?? "") : ""; }
        }

        public bool HasRoomCode { get { return !string.IsNullOrEmpty(RoomCode); } }

        public string DirectAddress
        {
            get { return _snapshot != null ? (_snapshot.Url ?? "") : ""; }
        }

        public bool HasDirectAddress { get { return !string.IsNullOrEmpty(DirectAddress); } }

        public string PlayerCountText
        {
            get { return Players.Count > 0 ? Players.Count + " 人在线" : "暂无成员"; }
        }

        public bool HasPlayers { get { return Players.Count > 0; } }

        private string _serverInfoText = "";
        public string ServerInfoText
        {
            get { return _serverInfoText; }
            private set { Set(ref _serverInfoText, value); }
        }

        private string _portWarning = "";
        public string PortWarning
        {
            get { return _portWarning; }
            private set { Set(ref _portWarning, value); Raise("HasPortWarning"); }
        }

        public bool HasPortWarning { get { return !string.IsNullOrEmpty(_portWarning); } }

        // ------------------------------------------------------------ 网络

        private string _networkSummary = "";
        public string NetworkSummary
        {
            get { return _networkSummary; }
            private set { Set(ref _networkSummary, value); }
        }

        private string _networkDetail = "";
        public string NetworkDetail
        {
            get { return _networkDetail; }
            private set { Set(ref _networkDetail, value); }
        }

        private string _hostLatencyText = "—";
        public string HostLatencyText
        {
            get { return _hostLatencyText; }
            private set { Set(ref _hostLatencyText, value); }
        }

        private string _connSummaryText = "—";
        public string ConnSummaryText
        {
            get { return _connSummaryText; }
            private set { Set(ref _connSummaryText, value); }
        }

        private string _connSummaryKey = "TextMuted";
        public string ConnSummaryKey
        {
            get { return _connSummaryKey; }
            private set { Set(ref _connSummaryKey, value); }
        }

        public bool HasNodes { get { return Nodes.Count > 0; } }

        public bool NetworkUnavailable
        {
            get { return Nodes.Count == 0; }
        }

        // ------------------------------------------------------------ 错误

        private string _errorTitle = "";
        public string ErrorTitle
        {
            get { return _errorTitle; }
            private set { Set(ref _errorTitle, value); Raise("HasError"); }
        }

        private string _errorCause = "";
        public string ErrorCause
        {
            get { return _errorCause; }
            private set { Set(ref _errorCause, value); }
        }

        public bool HasError { get { return !string.IsNullOrEmpty(_errorTitle); } }

        private bool _isReconnecting;
        public bool IsReconnecting
        {
            get { return _isReconnecting; }
            private set { Set(ref _isReconnecting, value); }
        }

        private string _reconnectingText = "";
        public string ReconnectingText
        {
            get { return _reconnectingText; }
            private set { Set(ref _reconnectingText, value); }
        }

        public string TrayTooltip
        {
            get
            {
                if (!HasRoom) return "陶瓦联机";
                return "陶瓦联机 · " + RoleText + " · " + StatusText;
            }
        }

        // ------------------------------------------------------------ 核心状态回调

        private void OnSnapshotChanged(object sender, CoreSnapshot snap)
        {
            _dispatcher.BeginInvoke(new Action(() => ApplySnapshot(snap)));
        }

        private void OnCoreRunningChanged(object sender, bool running)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (running || !HasRoom || _leaving) return;
                ShowError("联机核心已停止运行",
                    "联机核心意外退出，房间连接已中断。",
                    new[]
                    {
                        "点击「重试」重新启动核心并恢复上次的联机操作",
                        "如果反复出现，请查看运行日志中核心的退出原因",
                        "检查杀毒软件或防火墙是否拦截了 terracotta.exe / easytier"
                    });
                FinalizeHistory("failed", "核心异常退出");
            }));
        }

        private void ApplySnapshot(CoreSnapshot snap)
        {
            if (!HasRoom) return;
            _snapshot = snap;

            UpdateStatusTexts(snap);
            UpdatePlayers(snap);

            switch (snap.State)
            {
                case "waiting":
                    if (!_leaving && _roomEstablished)
                    {
                        // 核心回到待机（外部操作）
                        StatusText = "房间已结束";
                        StatusDetail = "联机核心已回到待机状态";
                        StatusBrushKey = "TextMuted";
                    }
                    break;

                case "host-ok":
                case "guest-ok":
                    if (!_roomEstablished)
                    {
                        _roomEstablished = true;
                        _reconnectAttempt = 0;
                        IsReconnecting = false;
                        if (snap.State == "host-ok")
                        {
                            _main.ShowToast("房间已创建：" + snap.Room, ToastKind.Success);
                            _main.NotifyBalloon("房间已创建", "房间码 " + snap.Room + "，把它发给朋友即可加入。");
                            _main.Settings.LastRoomCode = snap.Room;
                            _main.Settings.Save();
                            _main.Detector.StopAnnounce();
                        }
                        else
                        {
                            _main.ShowToast("已加入房间，可进入多人游戏", ToastKind.Success);
                            _main.NotifyBalloon("已加入房间", "在游戏的「多人游戏」列表中即可进入房间。");
                        }
                        if (_history != null)
                        {
                            _history.Code = snap.Room ?? _history.Code;
                            _history.StartedAt = DateTime.Now;
                        }
                        _main.Detector.StopAnnounce();
                        VerifyHostPort();
                    }
                    break;

                case "exception":
                    HandleException(snap.ExceptionType);
                    break;
            }

            RaiseAll("RoomCode", "HasRoomCode", "DirectAddress", "HasDirectAddress", "PlayerCountText");
            _main.RequestTrayUpdate();
        }

        private void UpdateStatusTexts(CoreSnapshot snap)
        {
            switch (snap.State)
            {
                case "waiting":
                    StatusText = "待机";
                    StatusDetail = "尚未开始联机";
                    StatusBrushKey = "TextMuted";
                    break;
                case "host-scanning":
                    StatusText = "正在等待本机 Minecraft";
                    StatusDetail = "请在游戏中进入存档并点击「对局域网开放」，核心会自动发现端口";
                    StatusBrushKey = "Warning";
                    break;
                case "host-starting":
                    StatusText = "正在创建房间…";
                    StatusDetail = "正在启动 EasyTier 并建立联机网络";
                    StatusBrushKey = "Info";
                    break;
                case "host-ok":
                    StatusText = "房间已就绪";
                    StatusDetail = "把房间码发给朋友，对方粘贴后即可加入";
                    StatusBrushKey = "Success";
                    break;
                case "guest-connecting":
                    StatusText = "正在连接房间…";
                    StatusDetail = "正在加入联机网络";
                    StatusBrushKey = "Info";
                    break;
                case "guest-starting":
                    StatusText = "正在建立连接…";
                    StatusDetail = "NAT 穿透难度：" + DifficultyText(snap.Difficulty);
                    StatusBrushKey = "Info";
                    break;
                case "guest-ok":
                    StatusText = "已加入房间";
                    StatusDetail = "在游戏的「多人游戏」中应能直接看到房间服务器";
                    StatusBrushKey = "Success";
                    break;
                case "exception":
                    StatusText = "连接异常";
                    StatusDetail = "请查看下方的原因与排查建议";
                    StatusBrushKey = "Danger";
                    break;
                default:
                    StatusText = snap.State;
                    StatusDetail = "";
                    break;
            }
        }

        public static string DifficultyText(string difficulty)
        {
            switch (difficulty)
            {
                case "EASIEST": return "极易（公网直连）";
                case "SIMPLE": return "简单";
                case "MEDIUM": return "中等";
                case "TOUGH": return "困难（可能需要中继）";
                default: return "评估中";
            }
        }

        private void UpdatePlayers(CoreSnapshot snap)
        {
            var items = new List<PlayerItem>();
            foreach (var p in snap.Profiles)
            {
                items.Add(new PlayerItem
                {
                    Name = p.DisplayName,
                    Kind = p.Kind,
                    Vendor = p.Vendor,
                    MachineId = p.MachineId,
                    IsSelf = p.IsSelf
                });
            }
            Players.Reset(items);

            if (_roomEstablished || snap.State == "host-ok" || snap.State == "guest-ok")
            {
                var current = new HashSet<string>(StringComparer.Ordinal);
                foreach (var p in snap.Profiles) current.Add(p.MachineId + "|" + p.Name);

                foreach (var key in current)
                {
                    if (_knownPlayers.Count > 0 && !_knownPlayers.Contains(key))
                    {
                        string name = key.Split('|')[1];
                        if (!string.IsNullOrEmpty(name)) _main.ShowToast(name + " 加入了房间", ToastKind.Info);
                    }
                }
                foreach (var key in _knownPlayers)
                {
                    if (!current.Contains(key))
                    {
                        string name = key.Split('|')[1];
                        if (!string.IsNullOrEmpty(name)) _main.ShowToast(name + " 离开了房间", ToastKind.Warning);
                    }
                }
                _knownPlayers.Clear();
                foreach (var key in current) _knownPlayers.Add(key);
            }

            Raise("PlayerCountText");
            Raise("HasPlayers");
        }

        private void VerifyHostPort()
        {
            if (_role != "host") return;
            string workDir = _main.Core.CoreWorkDir;
            int? actual = EasyTierProbe.FindHostMcPort(workDir);
            if (actual == null)
            {
                ServerInfoText = "本机 Minecraft 端口：未知（核心日志不可读）";
                return;
            }

            var info = _main.Detector.Find(actual.Value);
            string motd = info != null && !string.IsNullOrWhiteSpace(info.Motd) ? " · " + info.Motd : "";
            ServerInfoText = "本机 Minecraft 端口：" + actual.Value + motd;

            if (_requestedPort > 0 && _requestedPort != actual.Value)
            {
                PortWarning = "核心实际使用的是端口 " + actual.Value + "，与你指定的端口 " + _requestedPort +
                              " 不一致（检测到多个局域网服务器时核心会采用最先发现的一个）。" +
                              "如需指定端口，请先关闭其他世界或服务器后重新创建房间。";
            }
            else
            {
                PortWarning = "";
            }
        }

        // ------------------------------------------------------------ 网络轮询

        private void PollNetwork()
        {
            if (!HasRoom || _leaving || !_main.Core.IsRunning || _networkBusy) return;
            if (_snapshot == null) return;
            if (_snapshot.State == "waiting" || _snapshot.State == "exception") return;

            _networkBusy = true;
            int pid = _main.Core.CorePid;
            bool wantPing = _role == "guest" && _main.Settings.LatencyProbe && _roomEstablished;
            string hostIp = _hostIp;
            int hostPort = _hostScaffoldingPort;

            Task.Run(() =>
            {
                EtSnapshot et = null;
                double? ping = null;
                HashSet<int> forwards = null;
                try
                {
                    et = EasyTierProbe.Query(pid);
                    if (wantPing && _pingForward != null && _pingForward.Added)
                        ping = EasyTierProbe.MeasurePing(_pingForward.LocalPort);
                    else if (wantPing && !string.IsNullOrEmpty(hostIp) && hostPort > 0 && _pingForward == null)
                    {
                        var fwd = EasyTierProbe.EnsureHostForward(pid, hostIp, hostPort);
                        _dispatcher.BeginInvoke(new Action(() =>
                        {
                            _pingForward = fwd;
                        }));
                    }

                    try { forwards = EasyTierProbe.GetForwardedLocalPorts(pid); }
                    catch { }
                }
                catch (Exception ex)
                {
                    LogBus.Warn("Network", "读取网络状态失败：" + ex.Message);
                }

                _dispatcher.BeginInvoke(new Action(() =>
                {
                    _networkBusy = false;
                    if (forwards != null)
                    {
                        if (_main.Core.Port > 0) forwards.Add(_main.Core.Port);
                        if (_pingForward != null && _pingForward.LocalPort > 0) forwards.Add(_pingForward.LocalPort);
                        _main.Detector.ExcludedPorts = forwards;
                    }
                    if (et != null) ApplyNetwork(et, ping);
                }));
            });
        }

        private void ApplyNetwork(EtSnapshot et, double? ping)
        {
            _lastEt = et;
            if (ping.HasValue) _hostPingMs = ping;

            var items = new List<NodeItem>();
            int p2p = 0, relay = 0, members = 0;

            foreach (var p in et.Peers)
            {
                if (p.IsSelf) items.Add(MakeNode(p));
            }
            foreach (var p in et.Peers)
            {
                if (p.IsSelf) continue;
                if (p.IsRoomHost) items.Add(MakeNode(p));
            }
            foreach (var p in et.Peers)
            {
                if (p.IsSelf || p.IsRoomHost) continue;
                if (p.IsPublicServer) continue;
                items.Add(MakeNode(p));
                members++;
                if (p.ConnType == "p2p") p2p++;
                else if (p.ConnType == "relay") relay++;
            }
            foreach (var p in et.Peers)
            {
                if (p.IsPublicServer) items.Add(MakeNode(p));
            }

            Nodes.Reset(items);
            Raise("HasNodes");
            Raise("NetworkUnavailable");

            if (!et.Available)
            {
                NetworkSummary = "网络信息暂不可用";
                NetworkDetail = et.Error ?? "";
                ConnSummaryText = "—";
                ConnSummaryKey = "TextMuted";
                if (_role == "guest") HostLatencyText = "—";
                return;
            }

            var host = et.HostPeer;
            if (_role == "guest")
            {
                if (host != null)
                {
                    _hostIp = host.Ipv4;
                    int? sp = EasyTierProbe.ParseScaffoldingPort(host.Hostname);
                    if (sp.HasValue) _hostScaffoldingPort = sp.Value;

                    double? lat = _hostPingMs ?? host.LatencyMs;
                    HostLatencyText = lat.HasValue
                        ? lat.Value.ToString("0.#", CultureInfo.InvariantCulture) + " ms"
                        : "—";
                    ConnSummaryText = host.ConnTypeText;
                    ConnSummaryKey = host.ConnType == "p2p" ? "Success"
                        : (host.ConnType == "relay" ? "Warning" : "TextMuted");
                    NetworkSummary = "到房主 " + HostLatencyText + " · " + host.ConnTypeText;
                    NetworkDetail = _hostPingMs.HasValue
                        ? "延迟由本程序通过脚手架协议 c:ping 主动测量；NAT：" + host.NatTypeText
                        : "延迟来自 EasyTier 节点探测；NAT：" + host.NatTypeText;
                }
                else
                {
                    NetworkSummary = "尚未发现房主节点";
                    NetworkDetail = "正在等待与房主建立连接";
                    HostLatencyText = "—";
                    ConnSummaryText = "—";
                    ConnSummaryKey = "TextMuted";
                }
            }
            else
            {
                NetworkSummary = members > 0
                    ? "已连接 " + members + " 个玩家节点"
                    : "等待玩家加入";
                if (members > 0)
                {
                    if (relay == 0 && p2p > 0)
                    {
                        ConnSummaryText = "全部 P2P 直连";
                        ConnSummaryKey = "Success";
                    }
                    else if (p2p == 0 && relay > 0)
                    {
                        ConnSummaryText = "经中继转发";
                        ConnSummaryKey = "Warning";
                    }
                    else
                    {
                        ConnSummaryText = p2p + " 个直连 / " + relay + " 个中继";
                        ConnSummaryKey = "Warning";
                    }
                    NetworkDetail = "P2P 直连 " + p2p + " · 中继 " + relay;
                }
                else
                {
                    ConnSummaryText = "—";
                    ConnSummaryKey = "TextMuted";
                    NetworkDetail = "玩家加入后这里会显示每个节点的真实延迟与连接方式";
                }
            }
        }

        private static NodeItem MakeNode(EtPeer p)
        {
            string connText = p.ConnTypeText;
            string connKey = p.IsSelf ? "TextMuted"
                : (p.ConnType == "p2p" ? "Success" : (p.ConnType == "relay" ? "Warning" : "TextMuted"));
            if (p.IsPublicServer)
            {
                connText = "公共中继";
                connKey = "Info";
            }

            return new NodeItem
            {
                Hostname = p.Hostname,
                Ipv4 = p.Ipv4,
                IsSelf = p.IsSelf,
                IsHost = p.IsRoomHost,
                IsPublicServer = p.IsPublicServer,
                ConnTypeText = connText,
                ConnTypeKey = connKey,
                LatencyText = p.IsSelf ? "—" : p.LatencyText,
                NatText = p.NatTypeText,
                TunnelText = string.IsNullOrWhiteSpace(p.TunnelProto) || p.TunnelProto == "-" ? "" : p.TunnelProto
            };
        }

        // ------------------------------------------------------------ 异常与重连

        private void HandleException(int type)
        {
            string title, cause;
            var tips = new List<string>();

            switch (type)
            {
                case 0:
                    title = "无法连接到房主";
                    cause = "房间可能已经关闭，或者当前网络不稳定。";
                    tips.Add("确认房主仍在游戏中，且没有退出联机房间");
                    tips.Add("确认房间码是否最新（房主重新创建房间后旧房间码会失效）");
                    tips.Add("稍等片刻后点击「重试」");
                    break;
                case 1:
                    title = "与房主的连接中断";
                    cause = "已建立的连接被断开，可能是网络波动或房主退出了游戏。";
                    tips.Add("让房主确认游戏仍在运行且房间没有关闭");
                    tips.Add("检查本机网络是否稳定");
                    tips.Add("点击「重试」重新加入");
                    break;
                case 2:
                    title = "本机联机组件（EasyTier）异常退出";
                    cause = "加入方的网络组件崩溃，房间连接已中断。";
                    tips.Add("点击「重试」重新建立连接");
                    tips.Add("检查杀毒软件 / 防火墙是否拦截了 easytier 相关进程");
                    tips.Add("如果反复出现，请查看运行日志中的 EasyTier 输出");
                    break;
                case 3:
                    title = "房主端联机组件（EasyTier）异常退出";
                    cause = "房主的网络组件崩溃，房间已无法维持。";
                    tips.Add("请房主重新创建房间");
                    tips.Add("请房主检查其网络环境与安全软件");
                    break;
                case 4:
                    title = "房主端的 Minecraft 服务器已失联";
                    cause = "房主退出了存档，或关闭了「对局域网开放」，房间自动结束。";
                    tips.Add("请房主重新进入存档并再次「对局域网开放」");
                    tips.Add("房主重新创建房间后，使用新的房间码加入");
                    break;
                case 5:
                    title = "联机协议交互异常";
                    cause = "脚手架协议返回了无法解析的数据。";
                    tips.Add("这通常是版本不匹配导致，请确认双方使用兼容的陶瓦联机版本");
                    tips.Add("查看运行日志并向开发者反馈");
                    break;
                default:
                    title = "联机出现异常";
                    cause = "核心返回了未知的异常状态。";
                    tips.Add("查看运行日志了解详情");
                    break;
            }

            bool canAutoReconnect = _role == "guest"
                                    && _main.Settings.AutoReconnect
                                    && (type == 0 || type == 1 || type == 4)
                                    && _reconnectAttempt < MaxReconnectAttempts;

            if (canAutoReconnect)
            {
                StartReconnect();
                ErrorTitle = title;
                ErrorCause = cause;
                Suggestions.Reset(ToSuggestions(tips));
                return;
            }

            ShowError(title, cause, tips.ToArray());
            FinalizeHistory("failed", title);
        }

        private static List<SuggestionItem> ToSuggestions(IEnumerable<string> tips)
        {
            var list = new List<SuggestionItem>();
            foreach (var t in tips) list.Add(new SuggestionItem(t));
            return list;
        }

        private void ShowError(string title, string cause, IEnumerable<string> tips)
        {
            ErrorTitle = title;
            ErrorCause = cause;
            Suggestions.Reset(ToSuggestions(tips));
            IsReconnecting = false;
            StatusText = "连接异常";
            StatusDetail = cause;
            StatusBrushKey = "Danger";
            _main.NotifyBalloon("联机出现异常", title);
        }

        private void StartReconnect()
        {
            _reconnectAttempt++;
            int delaySeconds = 3 * _reconnectAttempt;
            IsReconnecting = true;
            ReconnectingText = string.Format("连接中断，{0} 秒后自动重新连接（第 {1}/{2} 次）…",
                delaySeconds, _reconnectAttempt, MaxReconnectAttempts);
            StatusText = "正在重新连接…";
            StatusDetail = ReconnectingText;
            StatusBrushKey = "Warning";

            if (_reconnectTimer != null) _reconnectTimer.Stop();
            _reconnectTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(delaySeconds) };
            _reconnectTimer.Tick += (s, e) =>
            {
                _reconnectTimer.Stop();
                _reconnectTimer = null;
                PerformReconnect();
            };
            _reconnectTimer.Start();
        }

        private void PerformReconnect()
        {
            if (!HasRoom || _leaving) return;
            string error;
            _main.Core.ResetToIdle();
            bool ok = _main.Core.StartGuest(_lastCode, _lastPlayer, _main.Settings.GetExtraNodeList(), out error);
            if (!ok)
            {
                IsReconnecting = false;
                ShowError("自动重连失败", error ?? "无法重新加入房间",
                    new[] { "点击「重试」手动重新加入", "确认房主仍在游戏中且房间码有效" });
                FinalizeHistory("failed", "自动重连失败");
            }
            else
            {
                ReconnectingText = string.Format("正在重新连接（第 {0}/{1} 次）…", _reconnectAttempt, MaxReconnectAttempts);
            }
        }

        public RelayCommand RetryCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    if (!HasRoom) return;
                    StopReconnectTimer();
                    IsReconnecting = false;
                    ErrorTitle = "";
                    ErrorCause = "";
                    Suggestions.Reset(new List<SuggestionItem>());

                    string error;
                    if (!_main.EnsureCore(out error))
                    {
                        ShowError("联机核心启动失败", error,
                            new[] { "查看运行日志了解详情", "检查安全软件是否拦截了核心程序" });
                        return;
                    }

                    _main.Core.ResetToIdle();
                    if (_role == "host")
                    {
                        if (_requestedPort > 0 && _announce)
                            _main.Detector.StartAnnounce(_requestedPort, _manualMotd());
                        if (!_main.Core.StartHost(_lastPlayer, _main.Settings.GetExtraNodeList(), null, out error))
                            ShowError("重新创建房间失败", error, new[] { "查看运行日志了解详情" });
                    }
                    else
                    {
                        if (!_main.Core.StartGuest(_lastCode, _lastPlayer, _main.Settings.GetExtraNodeList(), out error))
                            ShowError("重新加入房间失败", error ?? "未知错误",
                                new[] { "确认房间码仍然有效", "确认房主仍在游戏中" });
                    }
                });
            }
        }

        private string _manualMotd()
        {
            var info = _main.Detector.Find(_requestedPort);
            return info != null ? info.Motd : "Minecraft Server";
        }

        private void StopReconnectTimer()
        {
            if (_reconnectTimer != null)
            {
                _reconnectTimer.Stop();
                _reconnectTimer = null;
            }
        }

        // ------------------------------------------------------------ 退出房间

        public RelayCommand LeaveRoomCommand
        {
            get { return new RelayCommand(LeaveRoom); }
        }

        public void LeaveRoom()
        {
            if (!HasRoom) return;
            _leaving = true;
            StopTimers();
            StopReconnectTimer();
            DisposePingForward();
            _main.Detector.StopAnnounce();
            try { _main.Core.ResetToIdle(); } catch { }

            FinalizeHistory(_roomEstablished ? "left" : "failed",
                _roomEstablished ? "" : "未能建立连接");

            _role = null;
            _snapshot = null;
            _knownPlayers.Clear();
            Players.Reset(new List<PlayerItem>());
            Nodes.Reset(new List<NodeItem>());
            Suggestions.Reset(new List<SuggestionItem>());
            ErrorTitle = "";
            ErrorCause = "";
            IsReconnecting = false;
            PortWarning = "";
            ServerInfoText = "";
            StatusText = "待机";
            StatusDetail = "";
            StatusBrushKey = "TextMuted";

            RaiseAll("HasRoom", "IsHost", "IsGuest", "RoleText", "RoomCode", "HasRoomCode",
                "DirectAddress", "HasDirectAddress", "HasError", "HasNodes", "PlayerCountText", "HasPlayers");
            _main.CurrentPage = "home";
            _main.RequestTrayUpdate();
        }

        private void FinalizeHistory(string result, string note)
        {
            if (_history == null) return;
            _history.EndedAt = DateTime.Now;
            _history.PeerCount = Players.Count;
            _history.Result = result;
            _history.Note = note ?? "";
            if (string.IsNullOrEmpty(_history.Code)) _history.Code = _lastCode ?? "";
            _main.History.Add(_history);
            _history = null;
            _main.HistoryView.Refresh();
        }

        // ------------------------------------------------------------ 复制

        public RelayCommand CopyCodeCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    if (string.IsNullOrEmpty(RoomCode)) return;
                    CopyToClipboard(RoomCode, "房间码已复制");
                });
            }
        }

        public RelayCommand CopyAddressCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    if (string.IsNullOrEmpty(DirectAddress)) return;
                    CopyToClipboard(DirectAddress, "直连地址已复制");
                });
            }
        }

        private void CopyToClipboard(string text, string toast)
        {
            try
            {
                Clipboard.SetText(text);
                _main.ShowToast(toast, ToastKind.Success);
            }
            catch (Exception ex)
            {
                _main.ShowToast("复制失败：" + ex.Message, ToastKind.Error);
            }
        }

        public RelayCommand OpenLogsCommand
        {
            get { return new RelayCommand(() => _main.CurrentPage = "logs"); }
        }

        public RelayCommand OpenSettingsCommand
        {
            get { return new RelayCommand(() => _main.CurrentPage = "settings"); }
        }
    }
}
