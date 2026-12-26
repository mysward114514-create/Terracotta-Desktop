using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using TerracottaClient.Core;

namespace TerracottaClient.ViewModels
{
    public sealed class MainViewModel : ViewModelBase
    {
        private readonly Dispatcher _dispatcher;
        private string _currentPage = "home";
        private bool _coreRunning;
        private string _coreStatusText = "核心未启动";
        private string _coreDetailText = "";
        private bool _coreOwned;
        private ToastItem _lastToast;
        private DispatcherTimer _scanTimer;

        public AppSettings Settings { get; private set; }
        public HistoryStore History { get; private set; }
        public CoreClient Core { get; private set; }
        public McDetector Detector { get; private set; }

        public HomeViewModel Home { get; private set; }
        public RoomViewModel Room { get; private set; }
        public HistoryViewModel HistoryView { get; private set; }
        public LogsViewModel Logs { get; private set; }
        public SettingsViewModel SettingsView { get; private set; }

        public ObservableCollection<ToastItem> Toasts { get; private set; }

        public event EventHandler<string> ThemeChanged;
        public event EventHandler<string> TrayUpdateRequested;

        public MainViewModel()
        {
            _dispatcher = Application.Current.Dispatcher;

            LogBus.Init();
            LogBus.Info("App", "陶瓦联机客户端启动");

            Settings = AppSettings.Load();
            History = new HistoryStore();
            History.Load();

            Core = new CoreClient();
            Detector = new McDetector();

            Toasts = new ObservableCollection<ToastItem>();

            Home = new HomeViewModel(this);
            Room = new RoomViewModel(this);
            HistoryView = new HistoryViewModel(this);
            Logs = new LogsViewModel(this);
            SettingsView = new SettingsViewModel(this);

            Core.RunningChanged += OnCoreRunningChanged;
            Core.SnapshotChanged += (s, snap) => { };

            LogBus.EntryAdded += (s, e) => { };

            // 定时扫描本机监听端口，自动识别未广播的 Minecraft 服务器
            _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _scanTimer.Tick += (s, e) =>
            {
                if (Settings.AutoDetectPorts) Detector.RefreshScan();
            };
            _scanTimer.Start();
        }

        /// <summary>主窗口当前是否可见（用于决定是否弹出系统通知）。</summary>
        public bool WindowVisible { get; set; }

        public event EventHandler<string[]> BalloonRequested;

        public void NotifyBalloon(string title, string text)
        {
            if (!Settings.NotifyOnEvents || WindowVisible) return;
            var h = BalloonRequested;
            if (h != null)
            {
                try { h(this, new[] { title, text }); } catch { }
            }
        }

        // ------------------------------------------------------------ 页面导航

        public string CurrentPage
        {
            get { return _currentPage; }
            set
            {
                if (Set(ref _currentPage, value))
                {
                    Raise("PageTitle");
                    Raise("PageSubtitle");
                    Raise("IsRoomPage");
                    if (value == "logs") Logs.Refresh();
                    if (value == "history") HistoryView.Refresh();
                }
            }
        }

        public bool IsRoomPage { get { return _currentPage == "room"; } }

        public string PageTitle
        {
            get
            {
                switch (_currentPage)
                {
                    case "room": return "联机房间";
                    case "history": return "联机历史";
                    case "logs": return "运行日志";
                    case "settings": return "设置";
                    default: return "主页";
                }
            }
        }

        public string PageSubtitle
        {
            get
            {
                switch (_currentPage)
                {
                    case "room": return "房间状态、成员与网络质量";
                    case "history": return "之前加入或创建过的房间";
                    case "logs": return "客户端与联机核心的详细日志";
                    case "settings": return "外观、联机与数据";
                    default: return "与朋友一起联机 Minecraft";
                }
            }
        }

        public RelayCommand NavigateCommand
        {
            get { return new RelayCommand(p => CurrentPage = Convert.ToString(p) ?? "home"); }
        }

        // ------------------------------------------------------------ 主题

        public string ThemeMode
        {
            get { return Settings.Theme; }
            set
            {
                if (Settings.Theme == value) return;
                Settings.Theme = value;
                Settings.Save();
                var h = ThemeChanged;
                if (h != null) h(this, value);
                Raise();
                if (SettingsView != null) SettingsView.Raise("ThemeMode");
            }
        }

        public RelayCommand ToggleThemeCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    ThemeMode = Settings.Theme == "dark" ? "light" : "dark";
                    ShowToast(Settings.Theme == "dark" ? "已切换到深色主题" : "已切换到浅色主题", ToastKind.Info);
                });
            }
        }

        // ------------------------------------------------------------ 核心状态

        public bool CoreRunning
        {
            get { return _coreRunning; }
            private set { Set(ref _coreRunning, value); }
        }

        public bool CoreOwned
        {
            get { return _coreOwned; }
            private set { Set(ref _coreOwned, value); }
        }

        public string CoreStatusText
        {
            get { return _coreStatusText; }
            private set { Set(ref _coreStatusText, value); }
        }

        public string CoreDetailText
        {
            get { return _coreDetailText; }
            private set { Set(ref _coreDetailText, value); }
        }

        public string CoreStatusBrushKey
        {
            get { return _coreRunning ? "Success" : "TextMuted"; }
        }

        private void OnCoreRunningChanged(object sender, bool running)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                CoreRunning = running;
                CoreOwned = Core.OwnsCore;
                if (running)
                {
                    var meta = Core.Meta;
                    CoreStatusText = Core.OwnsCore ? "联机核心运行中" : "已复用运行中的核心";
                    CoreDetailText = meta != null
                        ? "Terracotta " + meta.Version + " · EasyTier " + meta.EasyTierVersion
                        : "";
                }
                else
                {
                    CoreStatusText = "联机核心未运行";
                    CoreDetailText = Core.LastError ?? "";
                }
                Raise("CoreStatusBrushKey");

                var h = TrayUpdateRequested;
                if (h != null) h(this, null);
            }));
        }

        /// <summary>确保核心已启动。失败时返回错误信息。</summary>
        public bool EnsureCore(out string error)
        {
            if (Core.IsRunning)
            {
                error = null;
                return true;
            }

            ShowToast("正在启动联机核心…", ToastKind.Info);
            bool ok = Core.Start(out error);
            if (!ok)
            {
                ShowToast("联机核心启动失败：" + error, ToastKind.Error);
                LogBus.Error("App", "核心启动失败：" + error);
            }
            return ok;
        }

        // ------------------------------------------------------------ 提示

        public ToastItem LastToast
        {
            get { return _lastToast; }
            private set { Set(ref _lastToast, value); }
        }

        public void ShowToast(string message, ToastKind kind)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            if (!_dispatcher.CheckAccess())
            {
                _dispatcher.BeginInvoke(new Action(() => ShowToast(message, kind)));
                return;
            }

            var item = new ToastItem { Message = message, Kind = kind, Created = DateTime.Now };
            Toasts.Add(item);
            LastToast = item;
            while (Toasts.Count > 4) Toasts.RemoveAt(0);

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.2) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                Toasts.Remove(item);
            };
            timer.Start();
        }

        public void RequestTrayUpdate()
        {
            var h = TrayUpdateRequested;
            if (h != null) h(this, null);
        }

        // ------------------------------------------------------------ 退出

        public void Shutdown()
        {
            try
            {
                Room.StopTimers();
                Detector.Stop();
                Core.Stop();
                Settings.Save();
                LogBus.Info("App", "客户端已退出");
            }
            catch (Exception ex)
            {
                LogBus.Error("App", "退出清理异常：" + ex.Message);
            }
        }
    }
}
