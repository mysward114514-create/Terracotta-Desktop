using System;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Threading;
using TerracottaClient.ViewModels;

namespace TerracottaClient.Views
{
    public partial class LogsView : UserControl
    {
        private DispatcherTimer _timer;
        private LogsViewModel _vm;

        public LogsView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _timer.Tick += (s, e) => SyncText();
            _timer.Start();
        }

        private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
        {
            _vm = DataContext as LogsViewModel;
        }

        private void SyncText()
        {
            if (_vm == null) return;
            string text = _vm.Text ?? "";
            if (LogBox.Text == text) return;
            if (LogBox.Text.Length == 0)
            {
                LogBox.Text = text;
                LogBox.ScrollToEnd();
                return;
            }

            bool atEnd;
            int firstLine;
            try
            {
                atEnd = LogBox.GetLastVisibleLineIndex() >= LogBox.LineCount - 2;
                firstLine = LogBox.GetFirstVisibleLineIndex();
            }
            catch
            {
                atEnd = true;
                firstLine = 0;
            }

            LogBox.Text = text;
            if (atEnd) LogBox.ScrollToEnd();
            else if (firstLine >= 0) LogBox.ScrollToLine(firstLine);
        }
    }
}
