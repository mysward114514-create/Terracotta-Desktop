using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using TerracottaClient.Core;

namespace TerracottaClient.ViewModels
{
    public sealed class HomeViewModel : ViewModelBase
    {
        private readonly MainViewModel _main;
        private string _roomCodeInput = "";
        private string _joinError = "";
        private bool _busy;
        private string _manualPortText = "";
        private string _manualPortError = "";
        private int _manualPort;
        private string _manualPortMotd = "";
        private int _selectedPort;
        private string _detectHint = "";
        private bool _scanning;

        public ObservableCollectionEx<ServerItem> Servers { get; private set; }

        public HomeViewModel(MainViewModel main)
        {
            _main = main;
            Servers = new ObservableCollectionEx<ServerItem>();
            _main.Detector.ServersChanged += OnDetectorChanged;
            _main.Detector.Start();
            RefreshServers();
        }

        // ------------------------------------------------------------ 昵称

        public string PlayerName
        {
            get { return _main.Settings.PlayerName; }
            set
            {
                if (_main.Settings.PlayerName == value) return;
                _main.Settings.PlayerName = value ?? "";
                Raise();
            }
        }

        // ------------------------------------------------------------ 加入房间

        public string RoomCodeInput
        {
            get { return _roomCodeInput; }
            set
            {
                if (Set(ref _roomCodeInput, value))
                {
                    JoinError = "";
                    Raise("JoinButtonEnabled");
                }
            }
        }

        public string JoinError
        {
            get { return _joinError; }
            private set { Set(ref _joinError, value); Raise("HasJoinError"); }
        }

        public bool HasJoinError { get { return !string.IsNullOrEmpty(_joinError); } }

        public bool JoinButtonEnabled
        {
            get { return !_busy && !string.IsNullOrWhiteSpace(_roomCodeInput); }
        }

        public bool IsBusy
        {
            get { return _busy; }
            private set { Set(ref _busy, value); Raise("JoinButtonEnabled"); }
        }

        public RelayCommand PasteCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    try
                    {
                        string text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            _main.ShowToast("剪贴板里没有文本", ToastKind.Warning);
                            return;
                        }
                        string code;
                        if (RoomCode.TryParse(text, out code))
                        {
                            RoomCodeInput = code;
                            _main.ShowToast("已粘贴房间码", ToastKind.Success);
                        }
                        else
                        {
                            RoomCodeInput = text.Trim();
                            JoinError = RoomCode.Explain(text);
                        }
                    }
                    catch (Exception ex)
                    {
                        _main.ShowToast("读取剪贴板失败：" + ex.Message, ToastKind.Error);
                    }
                });
            }
        }

        public RelayCommand JoinRoomCommand
        {
            get { return new RelayCommand(JoinRoom, () => !_busy); }
        }

        private void JoinRoom()
        {
            string code;
            if (!RoomCode.TryParse(_roomCodeInput, out code))
            {
                JoinError = RoomCode.Explain(_roomCodeInput);
                return;
            }

            IsBusy = true;
            try
            {
                string error;
                if (!_main.EnsureCore(out error))
                {
                    JoinError = "联机核心启动失败：" + error;
                    return;
                }

                string player = _main.Settings.PlayerName;
                bool ok = _main.Core.StartGuest(code, player, _main.Settings.GetExtraNodeList(), out error);
                if (!ok)
                {
                    JoinError = error ?? "加入房间失败";
                    return;
                }

                _main.Settings.LastRoomCode = code;
                _main.Settings.Save();
                JoinError = "";
                _main.Room.BeginGuest(code, player);
                _main.CurrentPage = "room";
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ------------------------------------------------------------ 创建房间

        public bool CanCreateRoom { get { return !_busy; } }

        public RelayCommand CreateRoomCommand
        {
            get { return new RelayCommand(CreateRoom, () => !_busy); }
        }

        private void CreateRoom()
        {
            IsBusy = true;
            try
            {
                int port = EffectivePort();
                string error;
                if (!_main.EnsureCore(out error))
                {
                    _main.ShowToast("联机核心启动失败：" + error, ToastKind.Error);
                    return;
                }

                bool announce = _manualPort > 0 || Servers.Count > 1;
                if (announce && port > 0)
                {
                    var info = _main.Detector.Find(port);
                    string motd = info != null ? info.Motd : _manualPortMotd;
                    _main.Detector.StartAnnounce(port, motd);
                }

                string player = _main.Settings.PlayerName;
                if (!_main.Core.StartHost(player, _main.Settings.GetExtraNodeList(), null, out error))
                {
                    _main.Detector.StopAnnounce();
                    _main.ShowToast("创建房间失败：" + error, ToastKind.Error);
                    return;
                }

                _main.Settings.Save();
                _main.Room.BeginHost(player, port, announce);
                _main.CurrentPage = "room";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private int EffectivePort()
        {
            if (_manualPort > 0) return _manualPort;
            return _selectedPort;
        }

        public string EffectivePortText
        {
            get
            {
                int port = EffectivePort();
                if (port > 0) return "将使用端口 " + port + (_manualPort > 0 ? "（手动指定）" : "");
                return "未指定端口：核心会自动等待并发现本机的局域网世界";
            }
        }

        // ------------------------------------------------------------ 本机服务器

        public string DetectHint
        {
            get { return _detectHint; }
            private set { Set(ref _detectHint, value); }
        }

        public bool IsScanning
        {
            get { return _scanning; }
            private set { Set(ref _scanning, value); }
        }

        public string ManualPortText
        {
            get { return _manualPortText; }
            set
            {
                if (Set(ref _manualPortText, value))
                {
                    ManualPortError = "";
                }
            }
        }

        public string ManualPortError
        {
            get { return _manualPortError; }
            private set { Set(ref _manualPortError, value); Raise("HasManualPortError"); }
        }

        public bool HasManualPortError { get { return !string.IsNullOrEmpty(_manualPortError); } }

        public int ManualPort { get { return _manualPort; } }

        public string ManualPortBadge
        {
            get
            {
                return _manualPort > 0 ? "已指定端口 " + _manualPort : "";
            }
        }

        public bool HasManualPort { get { return _manualPort > 0; } }

        public RelayCommand ApplyManualPortCommand
        {
            get { return new RelayCommand(ApplyManualPort); }
        }

        private async void ApplyManualPort()
        {
            ManualPortError = "";
            string text = (_manualPortText ?? "").Trim();
            int port;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out port)
                || port <= 0 || port > 65535)
            {
                ManualPortError = "请输入 1 – 65535 之间的端口号";
                return;
            }

            IsScanning = true;
            try
            {
                var info = await Task.Run(() => _main.Detector.Probe(port, 900));
                if (info == null)
                {
                    ManualPortError = "端口 " + port + " 上没有检测到 Minecraft 服务器，请确认游戏已启动且该端口可访问";
                    return;
                }
                _manualPort = port;
                _manualPortMotd = info.Motd;
                _selectedPort = port;
                ManualPortText = port.ToString(CultureInfo.InvariantCulture);
                Raise("ManualPortBadge");
                Raise("HasManualPort");
                Raise("EffectivePortText");
                _main.ShowToast("已指定端口 " + port + (string.IsNullOrEmpty(info.Motd) ? "" : "（" + info.Motd + "）"), ToastKind.Success);
                RefreshServers();
            }
            finally
            {
                IsScanning = false;
            }
        }

        public RelayCommand ClearManualPortCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    _manualPort = 0;
                    _manualPortMotd = "";
                    ManualPortText = "";
                    ManualPortError = "";
                    Raise("ManualPortBadge");
                    Raise("HasManualPort");
                    Raise("EffectivePortText");
                    RefreshServers();
                });
            }
        }

        public RelayCommand RefreshScanCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    IsScanning = true;
                    _main.Detector.RefreshScan();
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1200);
                        App.Current.Dispatcher.Invoke(new Action(() =>
                        {
                            IsScanning = false;
                            RefreshServers();
                        }));
                    });
                });
            }
        }

        public RelayCommand SelectServerCommand
        {
            get
            {
                return new RelayCommand(p =>
                {
                    int port;
                    if (p is int) port = (int)p;
                    else if (!int.TryParse(Convert.ToString(p), out port)) return;
                    _selectedPort = port;
                    Raise("EffectivePortText");
                    foreach (var s in Servers) s.Selected = s.Port == port;
                });
            }
        }

        private void OnDetectorChanged(object sender, EventArgs e)
        {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(new Action(RefreshServers));
        }

        public void RefreshServers()
        {
            var list = _main.Detector.Servers;
            var items = new List<ServerItem>();
            foreach (var s in list)
            {
                items.Add(new ServerItem
                {
                    Port = s.Port,
                    Motd = string.IsNullOrWhiteSpace(s.Motd) ? "Minecraft 服务器" : s.Motd,
                    Players = s.PlayersText,
                    Version = s.Version,
                    Source = s.Source,
                    Selected = s.Port == _selectedPort
                });
            }
            Servers.Reset(items);

            if (_selectedPort == 0 && list.Count == 1) _selectedPort = list[0].Port;
            if (_selectedPort != 0)
            {
                bool exists = false;
                foreach (var s in list) if (s.Port == _selectedPort) exists = true;
                if (!exists && _manualPort != _selectedPort) _selectedPort = 0;
            }

            if (list.Count == 0)
                DetectHint = "暂未发现本机 Minecraft。请先进入存档并点击「对局域网开放」，本程序会自动识别端口；也可以手动输入端口。";
            else if (list.Count == 1)
                DetectHint = "已发现 1 个本机服务器（端口 " + list[0].Port + "），可直接创建房间。";
            else
                DetectHint = "发现 " + list.Count + " 个本机服务器，请点击选择要用于联机的那个。";

            Raise("EffectivePortText");
        }
    }
}
