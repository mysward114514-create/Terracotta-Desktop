using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TerracottaClient.Controls;
using TerracottaClient.Core;
using TerracottaClient.ViewModels;
using TerracottaClient.Views;

namespace TerracottaClient
{
    public partial class App : Application
    {
        private const string MutexName = "TerracottaClient.SingleInstance";
        private const string ActivateEventName = "TerracottaClient.Activate";

        private Mutex _mutex;
        private EventWaitHandle _activateEvent;
        private MainViewModel _vm;
        private MainWindow _window;
        private TrayController _tray;

        public MainViewModel ViewModel { get { return _vm; } }
        public TrayController Tray { get { return _tray; } }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool created;
            try
            {
                _mutex = new Mutex(true, MutexName, out created);
            }
            catch (Exception ex)
            {
                created = true;
                LogBus.Init();
                LogBus.Warn("App", "单实例互斥量创建失败：" + ex.Message);
            }

            if (!created)
            {
                try
                {
                    using (var ev = EventWaitHandle.OpenExisting(ActivateEventName))
                    {
                        ev.Set();
                    }
                }
                catch { }
                Shutdown();
                return;
            }

            LogBus.Init();
            LogBus.Info("App", "陶瓦联机客户端启动（进程 " + System.Diagnostics.Process.GetCurrentProcess().Id + "）");

            try
            {
                _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
                var thread = new Thread(ActivationLoop) { IsBackground = true, Name = "ActivationListener" };
                thread.Start();
            }
            catch (Exception ex)
            {
                LogBus.Warn("App", "无法创建激活事件：" + ex.Message);
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                var ex = args.ExceptionObject as Exception;
                LogBus.Error("App", "未处理的异常：" + (ex != null ? ex.ToString() : "未知"));
            };

            _vm = new MainViewModel();
            ApplyTheme(_vm.Settings.Theme);
            _vm.ThemeChanged += (s, mode) => ApplyTheme(mode);

            _tray = new TrayController();
            _window = new MainWindow(_vm, _tray);
            _window.Show();

            // 后台启动联机核心，让「创建房间 / 加入房间」可以立即响应
            Task.Run(() =>
            {
                try
                {
                    string error;
                    _vm.EnsureCore(out error);
                }
                catch (Exception ex)
                {
                    LogBus.Error("App", "启动核心时出错：" + ex.Message);
                }
            });

#if DEBUG_AUTOTEST
            StartAutoTestScript(e.Args);
#endif
        }

#if DEBUG_AUTOTEST
        /// <summary>仅在调试构建中存在的自动化脚本入口，用于端到端自检，不参与正式发布。</summary>
        private void StartAutoTestScript(string[] args)
        {
            if (args == null || args.Length == 0) return;
            Task.Run(async () =>
            {
                await Task.Delay(3000);
                foreach (var raw in args)
                {
                    string a = raw ?? "";
                    try
                    {
                        if (a.StartsWith("--autotest-wait:", StringComparison.Ordinal))
                        {
                            int ms;
                            if (int.TryParse(a.Substring("--autotest-wait:".Length), out ms))
                                await Task.Delay(ms);
                        }
                        else if (a == "--autotest-host")
                        {
                            await Dispatcher.InvokeAsync(new Action(() => _vm.Home.CreateRoomCommand.Execute(null)));
                        }
                        else if (a.StartsWith("--autotest-join:", StringComparison.Ordinal))
                        {
                            string code = a.Substring("--autotest-join:".Length);
                            await Dispatcher.InvokeAsync(new Action(() =>
                            {
                                _vm.Home.RoomCodeInput = code;
                                _vm.Home.JoinRoomCommand.Execute(null);
                            }));
                        }
                        else if (a.StartsWith("--autotest-port:", StringComparison.Ordinal))
                        {
                            string port = a.Substring("--autotest-port:".Length);
                            await Dispatcher.InvokeAsync(new Action(() =>
                            {
                                _vm.Home.ManualPortText = port;
                                _vm.Home.ApplyManualPortCommand.Execute(null);
                            }));
                        }
                        else if (a.StartsWith("--autotest-nav:", StringComparison.Ordinal))
                        {
                            string page = a.Substring("--autotest-nav:".Length);
                            await Dispatcher.InvokeAsync(new Action(() => _vm.CurrentPage = page));
                        }
                        else if (a.StartsWith("--autotest-theme:", StringComparison.Ordinal))
                        {
                            string theme = a.Substring("--autotest-theme:".Length);
                            await Dispatcher.InvokeAsync(new Action(() => _vm.ThemeMode = theme));
                        }
                        else if (a == "--autotest-leave")
                        {
                            await Dispatcher.InvokeAsync(new Action(() => _vm.Room.LeaveRoom()));
                        }
                        else if (a == "--autotest-balloon")
                        {
                            await Dispatcher.InvokeAsync(new Action(() =>
                            {
                                _vm.WindowVisible = false;
                                _vm.NotifyBalloon("陶瓦联机", "托盘通知测试：房间状态变化时会在这里提醒你。");
                            }));
                        }
                        else if (a == "--autotest-exit")
                        {
                            await Dispatcher.InvokeAsync(new Action(() =>
                            {
                                _vm.Shutdown();
                                Application.Current.Shutdown();
                            }));
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogBus.Error("AutoTest", a + " 失败：" + ex.Message);
                    }
                }
            });
        }
#endif

        private void ActivationLoop()
        {
            while (true)
            {
                try
                {
                    if (_activateEvent == null) return;
                    _activateEvent.WaitOne();
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_window != null) _window.ActivateWindow();
                    }));
                }
                catch
                {
                    return;
                }
            }
        }

        public void ApplyTheme(string mode)
        {
            string resolved = mode;
            if (string.IsNullOrEmpty(resolved) || resolved == "system") resolved = IsSystemLightTheme() ? "light" : "dark";

            try
            {
                var dict = new ResourceDictionary
                {
                    Source = new Uri("Themes/" + (resolved == "light" ? "Light" : "Dark") + ".xaml", UriKind.Relative)
                };

                var merged = Resources.MergedDictionaries;
                for (int i = merged.Count - 1; i >= 0; i--)
                {
                    var src = merged[i].Source;
                    if (src == null) continue;
                    string s = src.OriginalString ?? "";
                    if (s.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                        s.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase))
                    {
                        merged.RemoveAt(i);
                    }
                }
                merged.Insert(0, dict);
                LogBus.Info("App", "主题已应用：" + resolved);
            }
            catch (Exception ex)
            {
                LogBus.Error("App", "应用主题失败：" + ex.Message);
            }
        }

        public static bool IsSystemLightTheme()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key == null) return true;
                    object value = key.GetValue("AppsUseLightTheme");
                    if (value == null) return true;
                    int v = Convert.ToInt32(value);
                    return v != 0;
                }
            }
            catch { return true; }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogBus.Error("App", "界面线程异常：" + e.Exception);
            MessageBox.Show(
                "程序遇到了一个未预期的错误：\n\n" + e.Exception.Message +
                "\n\n详细信息已写入运行日志。程序会尝试继续运行。",
                "陶瓦联机", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (_vm != null) _vm.Shutdown();
            }
            catch { }
            try
            {
                if (_tray != null) _tray.Dispose();
            }
            catch { }
            try
            {
                if (_mutex != null) _mutex.ReleaseMutex();
            }
            catch { }
            base.OnExit(e);
        }
    }
}
