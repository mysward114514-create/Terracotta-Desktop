using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace TerracottaClient.ViewModels
{
    public abstract class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(propertyName);
            return true;
        }

        public void Raise([CallerMemberName] string propertyName = null)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(propertyName));
        }

        protected void RaiseAll(params string[] names)
        {
            foreach (var n in names) Raise(n);
        }
    }

    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object> _execute;
        private readonly Func<object, bool> _canExecute;

        public RelayCommand(Action<object> execute, Func<object, bool> canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public RelayCommand(Action execute, Func<bool> canExecute = null)
        {
            _execute = _ => execute();
            _canExecute = canExecute == null ? (Func<object, bool>)null : _ => canExecute();
        }

        public event EventHandler CanExecuteChanged;

        public bool CanExecute(object parameter)
        {
            return _canExecute == null || _canExecute(parameter);
        }

        public void Execute(object parameter)
        {
            _execute(parameter);
        }

        public void RaiseCanExecuteChanged()
        {
            var h = CanExecuteChanged;
            if (h != null) h(this, EventArgs.Empty);
        }
    }

    public enum ToastKind { Info, Success, Warning, Error }

    public sealed class ToastItem : ViewModelBase
    {
        public string Message { get; set; }
        public ToastKind Kind { get; set; }
        public DateTime Created { get; set; }
        public string IconKey
        {
            get
            {
                switch (Kind)
                {
                    case ToastKind.Success: return "IconCheck";
                    case ToastKind.Warning: return "IconAlert";
                    case ToastKind.Error: return "IconAlert";
                    default: return "IconInfo";
                }
            }
        }
        public string AccentKey
        {
            get
            {
                switch (Kind)
                {
                    case ToastKind.Success: return "Success";
                    case ToastKind.Warning: return "Warning";
                    case ToastKind.Error: return "Danger";
                    default: return "Info";
                }
            }
        }
    }

    /// <summary>房间成员（来自陶瓦核心的 profiles）。</summary>
    public sealed class PlayerItem : ViewModelBase
    {
        public string Name { get; set; }
        public string Kind { get; set; }
        public string Vendor { get; set; }
        public string MachineId { get; set; }
        public bool IsSelf { get; set; }

        public string Initial
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Name)) return "?";
                return Name.Trim().Substring(0, 1).ToUpperInvariant();
            }
        }

        public string KindText
        {
            get
            {
                if (IsSelf) return Kind == "HOST" ? "房主（我）" : "我";
                switch (Kind)
                {
                    case "HOST": return "房主";
                    case "LOCAL": return "本机";
                    case "GUEST": return "访客";
                    default: return Kind ?? "";
                }
            }
        }

        public string KindBrushKey
        {
            get
            {
                if (IsSelf) return "Accent";
                return Kind == "HOST" ? "Success" : "Info";
            }
        }

        public string VendorText
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Vendor)) return "";
                return Vendor.Replace("Terracotta ", "陶瓦 ").Replace("EasyTier", "EasyTier");
            }
        }
    }

    /// <summary>EasyTier 网络节点（来自 easytier-cli 的真实数据）。</summary>
    public sealed class NodeItem : ViewModelBase
    {
        public string Hostname { get; set; }
        public string Ipv4 { get; set; }
        public string ConnTypeText { get; set; }
        public string ConnTypeKey { get; set; }
        public string LatencyText { get; set; }
        public string NatText { get; set; }
        public string TunnelText { get; set; }
        public bool IsSelf { get; set; }
        public bool IsHost { get; set; }
        public bool IsPublicServer { get; set; }

        public string Title
        {
            get
            {
                if (IsSelf) return "本机节点";
                if (IsHost) return "房主节点";
                if (IsPublicServer) return "公共服务器";
                return string.IsNullOrWhiteSpace(Hostname) ? "未知节点" : Hostname;
            }
        }
    }

    public sealed class ServerItem : ViewModelBase
    {
        public int Port { get; set; }
        public string Motd { get; set; }
        public string Players { get; set; }
        public string Version { get; set; }
        public string Source { get; set; }
        public bool Selected { get; set; }

        public string Title { get { return "端口 " + Port; } }
        public string Subtitle
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(Version)) parts.Add(Version);
                if (!string.IsNullOrWhiteSpace(Players) && Players != "—") parts.Add("在线 " + Players);
                parts.Add(Source);
                return string.Join(" · ", parts);
            }
        }
    }

    public sealed class HistoryItemView : ViewModelBase
    {
        public Core.HistoryEntry Entry { get; set; }

        public string Code { get { return Entry.Code; } }
        public bool IsHost { get { return Entry.Role == "host"; } }
        public string RoleText { get { return IsHost ? "房主" : "访客"; } }
        public string RoleBrushKey { get { return IsHost ? "Accent" : "Info"; } }
        public string TimeText { get { return Entry.StartedAt.ToString("MM-dd HH:mm"); } }

        public string DurationText
        {
            get
            {
                var span = TimeSpan.FromSeconds(Entry.DurationSeconds);
                if (span.TotalHours >= 1) return string.Format("{0} 小时 {1} 分", (int)span.TotalHours, span.Minutes);
                if (span.TotalMinutes >= 1) return string.Format("{0} 分 {1} 秒", (int)span.TotalMinutes, span.Seconds);
                return string.Format("{0} 秒", (int)span.TotalSeconds);
            }
        }

        public string ResultText
        {
            get
            {
                switch (Entry.Result)
                {
                    case "ok": return "正常结束";
                    case "failed": return "连接中断";
                    case "left": return "主动退出";
                    default: return Entry.Result ?? "";
                }
            }
        }

        public string ResultBrushKey
        {
            get
            {
                switch (Entry.Result)
                {
                    case "ok": return "Success";
                    case "failed": return "Danger";
                    default: return "TextMuted";
                }
            }
        }

        public string Summary
        {
            get
            {
                var parts = new List<string>();
                parts.Add("成员 " + Entry.PeerCount);
                if (!string.IsNullOrWhiteSpace(Entry.PlayerName)) parts.Add("昵称 " + Entry.PlayerName);
                if (!string.IsNullOrWhiteSpace(Entry.Note)) parts.Add(Entry.Note);
                return string.Join(" · ", parts);
            }
        }
    }

    public sealed class SuggestionItem
    {
        public string Text { get; set; }
        public SuggestionItem(string text) { Text = text; }
    }

    public sealed class LogLineItem
    {
        public string Text { get; set; }
        public string LevelKey { get; set; }
        public LogLineItem(string text, string levelKey) { Text = text; LevelKey = levelKey; }
    }

    public sealed class ObservableCollectionEx<T> : ObservableCollection<T>
    {
        public void Reset(IEnumerable<T> items)
        {
            Items.Clear();
            foreach (var i in items) Items.Add(i);
            OnPropertyChanged(new PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
                System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }
}
