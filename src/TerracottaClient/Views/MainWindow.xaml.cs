using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TerracottaClient.Controls;
using TerracottaClient.Core;
using TerracottaClient.ViewModels;

namespace TerracottaClient.Views
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm;
        private readonly TrayController _tray;
        private bool _exiting;
        private bool _trayHintShown;

        public MainWindow(MainViewModel vm, TrayController tray)
        {
            _vm = vm;
            _tray = tray;
            InitializeComponent();
            DataContext = vm;

            // 高 DPI 下按屏幕可用区域（单位为与设备无关像素）收缩窗口，避免超出屏幕
            try
            {
                var work = SystemParameters.WorkArea;
                double maxW = Math.Max(760, work.Width - 40);
                double maxH = Math.Max(540, work.Height - 40);
                Width = Math.Min(Width, maxW);
                Height = Math.Min(Height, maxH);
                MinWidth = Math.Min(MinWidth, maxW);
                MinHeight = Math.Min(MinHeight, maxH);
            }
            catch { }

            _tray.ShowRequested += ActivateWindow;
            _tray.ExitRequested += ShutdownApp;
            _tray.LeaveRoomRequested += () =>
            {
                ActivateWindow();
                _vm.Room.LeaveRoom();
            };
            _tray.CopyCodeRequested += () =>
            {
                string code = _vm.Room.RoomCode;
                if (string.IsNullOrEmpty(code)) code = _vm.Room.DirectAddress;
                if (string.IsNullOrEmpty(code))
                {
                    _vm.ShowToast("当前没有可复制的房间码", ToastKind.Warning);
                    return;
                }
                try
                {
                    Clipboard.SetText(code);
                    _vm.ShowToast("已复制：" + code, ToastKind.Success);
                }
                catch (Exception ex)
                {
                    _vm.ShowToast("复制失败：" + ex.Message, ToastKind.Error);
                }
            };

            _vm.TrayUpdateRequested += (s, e) => UpdateTray();
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.BalloonRequested += (s, args) =>
            {
                if (args != null && args.Length >= 2) _tray.ShowBalloon(args[0], args[1]);
            };

            StateChanged += OnWindowStateChanged;
            IsVisibleChanged += (s, e) => UpdateWindowVisibility();
            Activated += (s, e) => UpdateWindowVisibility();
            Deactivated += (s, e) => UpdateWindowVisibility();
            Closing += OnWindowClosing;
            UpdateTray();
        }

        private void UpdateWindowVisibility()
        {
            _vm.WindowVisible = IsVisible && WindowState != WindowState.Minimized;
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "CurrentPage") return;
            FrameworkElement target = null;
            switch (_vm.CurrentPage)
            {
                case "room": target = PageRoom; break;
                case "history": target = PageHistory; break;
                case "logs": target = PageLogs; break;
                case "settings": target = PageSettings; break;
                default: target = PageHome; break;
            }
            if (target != null) AnimateIn(target);
        }

        private static void AnimateIn(FrameworkElement element)
        {
            try
            {
                element.RenderTransform = new TranslateTransform();
                var sb = new Storyboard();

                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(fade, element);
                Storyboard.SetTargetProperty(fade, new PropertyPath("Opacity"));

                var shift = new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(260))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(shift, element);
                Storyboard.SetTargetProperty(shift,
                    new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));

                sb.Children.Add(fade);
                sb.Children.Add(shift);
                sb.Begin();
            }
            catch { }
        }

        private void UpdateTray()
        {
            bool inRoom = _vm.Room.HasRoom;
            bool hasCode = !string.IsNullOrEmpty(_vm.Room.RoomCode) || !string.IsNullOrEmpty(_vm.Room.DirectAddress);
            _tray.Update(_vm.Room.TrayTooltip, inRoom, hasCode, _vm.Room.RoomCode);
        }

        public void ActivateWindow()
        {
            try
            {
                if (!IsVisible) Show();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                Topmost = true;
                Topmost = false;
                Focus();
            }
            catch { }
        }

        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            UpdateWindowVisibility();
            if (WindowState == WindowState.Maximized)
            {
                Root.Margin = new Thickness(0);
                Root.CornerRadius = new CornerRadius(0);
                Root.BorderThickness = new Thickness(0);
                Root.Effect = null;
            }
            else
            {
                Root.Margin = new Thickness(14);
                Root.CornerRadius = new CornerRadius(14);
                Root.BorderThickness = new Thickness(1);
                Root.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 28,
                    ShadowDepth = 0,
                    Opacity = 0.30,
                    Color = Colors.Black
                };
            }
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_exiting) return;
            if (_vm.Settings.CloseToTray)
            {
                e.Cancel = true;
                Hide();
                if (!_trayHintShown)
                {
                    _trayHintShown = true;
                    _tray.ShowBalloon("陶瓦联机仍在后台运行",
                        "联机不会中断。可在托盘图标上右键选择「退出陶瓦联机」结束程序。");
                }
            }
            else
            {
                ShutdownApp();
            }
        }

        private void ShutdownApp()
        {
            if (_exiting) return;
            _exiting = true;
            try { _vm.Shutdown(); } catch { }
            Application.Current.Shutdown();
        }

        private void HeaderDrag(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                OnMaximize(sender, null);
                return;
            }
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void OnMinimize(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void OnMaximize(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void OnClose(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
