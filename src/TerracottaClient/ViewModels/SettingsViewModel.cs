using System;
using System.Diagnostics;
using System.Windows;
using TerracottaClient.Core;

namespace TerracottaClient.ViewModels
{
    public sealed class SettingsViewModel : ViewModelBase
    {
        private readonly MainViewModel _main;

        public SettingsViewModel(MainViewModel main)
        {
            _main = main;
        }

        public string PlayerName
        {
            get { return _main.Settings.PlayerName; }
            set
            {
                if (_main.Settings.PlayerName == value) return;
                _main.Settings.PlayerName = value ?? "";
                _main.Settings.Save();
                _main.Home.Raise("PlayerName");
                Raise();
            }
        }

        public string ThemeMode
        {
            get { return _main.Settings.Theme; }
            set
            {
                if (_main.Settings.Theme == value) return;
                _main.ThemeMode = value;
                Raise();
            }
        }

        public bool CloseToTray
        {
            get { return _main.Settings.CloseToTray; }
            set { _main.Settings.CloseToTray = value; _main.Settings.Save(); Raise(); }
        }

        public bool AutoReconnect
        {
            get { return _main.Settings.AutoReconnect; }
            set { _main.Settings.AutoReconnect = value; _main.Settings.Save(); Raise(); }
        }

        public bool AutoDetectPorts
        {
            get { return _main.Settings.AutoDetectPorts; }
            set { _main.Settings.AutoDetectPorts = value; _main.Settings.Save(); Raise(); }
        }

        public bool LatencyProbe
        {
            get { return _main.Settings.LatencyProbe; }
            set { _main.Settings.LatencyProbe = value; _main.Settings.Save(); Raise(); }
        }

        public bool NotifyOnEvents
        {
            get { return _main.Settings.NotifyOnEvents; }
            set { _main.Settings.NotifyOnEvents = value; _main.Settings.Save(); Raise(); }
        }

        public string ExtraNodes
        {
            get { return _main.Settings.ExtraNodes; }
            set { _main.Settings.ExtraNodes = value ?? ""; _main.Settings.Save(); Raise(); }
        }

        public string DataDirectory
        {
            get { return AppPaths.BaseDir + (AppPaths.Portable ? "（便携模式）" : ""); }
        }

        public string CoreVersionText
        {
            get
            {
                var meta = _main.Core.Meta;
                if (meta == null) return "Terracotta " + CoreClient.CoreVersion + "（内置）";
                return "Terracotta " + meta.Version + " · EasyTier " + meta.EasyTierVersion;
            }
        }

        public string AboutText
        {
            get
            {
                return "本客户端是陶瓦联机（Terracotta）的独立图形界面，" +
                       "联机能力完全由内置的官方未修改核心提供，通信通过核心的本机 HTTP 接口完成。\n\n" +
                       "核心与联机网络：Terracotta 0.4.2 / EasyTier v2.5.0-terracotta.2\n" +
                       "Terracotta © Burning_TNT 及贡献者，AGPL-3.0-or-later（含打包与进程间通信例外条款）\n" +
                       "EasyTier © EasyTier 团队，LGPL-3.0\n\n" +
                       "本客户端不使用广告、遥测或任何后台服务，所有数据仅保存在本机。";
            }
        }

        public RelayCommand OpenDataFolderCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    try
                    {
                        AppPaths.EnsureDirectories();
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = AppPaths.BaseDir,
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex)
                    {
                        _main.ShowToast("打开目录失败：" + ex.Message, ToastKind.Error);
                    }
                });
            }
        }

        public RelayCommand OpenProjectPageCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "https://github.com/burningtnt/Terracotta",
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex)
                    {
                        _main.ShowToast("打开链接失败：" + ex.Message, ToastKind.Error);
                    }
                });
            }
        }
    }
}
