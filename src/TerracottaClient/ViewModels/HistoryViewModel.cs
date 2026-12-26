using System;
using System.Collections.Generic;
using System.Windows;
using TerracottaClient.Core;

namespace TerracottaClient.ViewModels
{
    public sealed class HistoryViewModel : ViewModelBase
    {
        private readonly MainViewModel _main;

        public ObservableCollectionEx<HistoryItemView> Entries { get; private set; }

        public HistoryViewModel(MainViewModel main)
        {
            _main = main;
            Entries = new ObservableCollectionEx<HistoryItemView>();
            Refresh();
        }

        public bool HasEntries { get { return Entries.Count > 0; } }

        public void Refresh()
        {
            var list = new List<HistoryItemView>();
            foreach (var e in _main.History.Entries) list.Add(new HistoryItemView { Entry = e });
            Entries.Reset(list);
            Raise("HasEntries");
        }

        public RelayCommand CopyCodeCommand
        {
            get
            {
                return new RelayCommand(p =>
                {
                    string code = Convert.ToString(p);
                    if (string.IsNullOrEmpty(code)) return;
                    try
                    {
                        Clipboard.SetText(code);
                        _main.ShowToast("房间码已复制", ToastKind.Success);
                    }
                    catch (Exception ex)
                    {
                        _main.ShowToast("复制失败：" + ex.Message, ToastKind.Error);
                    }
                });
            }
        }

        public RelayCommand JoinCommand
        {
            get
            {
                return new RelayCommand(p =>
                {
                    string code = Convert.ToString(p);
                    if (string.IsNullOrEmpty(code)) return;
                    _main.Home.RoomCodeInput = code;
                    _main.CurrentPage = "home";
                    _main.ShowToast("已填入房间码，点击「加入房间」即可", ToastKind.Info);
                });
            }
        }

        public RelayCommand RemoveCommand
        {
            get
            {
                return new RelayCommand(p =>
                {
                    string id = Convert.ToString(p);
                    if (string.IsNullOrEmpty(id)) return;
                    _main.History.Remove(id);
                    Refresh();
                });
            }
        }

        public RelayCommand ClearCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    if (_main.History.Entries.Count == 0) return;
                    _main.History.Clear();
                    Refresh();
                    _main.ShowToast("联机历史已清空", ToastKind.Info);
                });
            }
        }
    }

    public sealed class LogsViewModel : ViewModelBase
    {
        private readonly MainViewModel _main;
        private string _mode = "app";
        private string _text = "";
        private bool _autoRefresh = true;
        private System.Windows.Threading.DispatcherTimer _timer;

        public LogsViewModel(MainViewModel main)
        {
            _main = main;
            _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (s, e) =>
            {
                if (_main.CurrentPage == "logs" && _autoRefresh) Refresh();
            };
            _timer.Start();
        }

        public string Mode
        {
            get { return _mode; }
            set
            {
                if (Set(ref _mode, value))
                {
                    Raise("IsAppMode");
                    Raise("IsCoreMode");
                    Refresh();
                }
            }
        }

        public bool IsAppMode { get { return _mode == "app"; } }
        public bool IsCoreMode { get { return _mode == "core"; } }

        public string Text
        {
            get { return _text; }
            private set { Set(ref _text, value); }
        }

        public bool AutoRefresh
        {
            get { return _autoRefresh; }
            set { Set(ref _autoRefresh, value); }
        }

        public string HintText
        {
            get
            {
                return _mode == "app"
                    ? "客户端自身的事件日志（联机请求、状态变化、网络探测结果）"
                    : "陶瓦联机核心（Terracotta）与 EasyTier 的原始日志";
            }
        }

        public void Refresh()
        {
            if (_mode == "app")
            {
                var entries = LogBus.Snapshot();
                var sb = new System.Text.StringBuilder();
                int start = Math.Max(0, entries.Count - 600);
                for (int i = start; i < entries.Count; i++) sb.AppendLine(entries[i].Format());
                Text = sb.ToString();
            }
            else
            {
                if (!_main.Core.IsRunning)
                {
                    Text = "联机核心尚未运行。\n\n核心会在创建或加入房间时自动启动，届时这里会显示它的原始日志。";
                    return;
                }
                string log = _main.Core.FetchCoreLog(300000);
                Text = string.IsNullOrEmpty(log) ? "（核心日志为空或读取失败）" : log;
            }
        }

        public RelayCommand SwitchModeCommand
        {
            get { return new RelayCommand(p => Mode = Convert.ToString(p) == "core" ? "core" : "app"); }
        }

        public RelayCommand RefreshCommand
        {
            get { return new RelayCommand(Refresh); }
        }

        public RelayCommand CopyCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    try
                    {
                        if (string.IsNullOrEmpty(Text)) return;
                        Clipboard.SetText(Text);
                        _main.ShowToast("日志已复制到剪贴板", ToastKind.Success);
                    }
                    catch (Exception ex)
                    {
                        _main.ShowToast("复制失败：" + ex.Message, ToastKind.Error);
                    }
                });
            }
        }

        public RelayCommand OpenFolderCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    try
                    {
                        AppPaths.EnsureDirectories();
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = AppPaths.LogsDir,
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex)
                    {
                        _main.ShowToast("打开日志目录失败：" + ex.Message, ToastKind.Error);
                    }
                });
            }
        }
    }
}
