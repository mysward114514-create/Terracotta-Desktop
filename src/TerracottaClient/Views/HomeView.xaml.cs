using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TerracottaClient.Views
{
    public partial class HomeView : UserControl
    {
        public HomeView()
        {
            InitializeComponent();
        }

        private void OnServerClick(object sender, MouseButtonEventArgs e)
        {
            var border = sender as FrameworkElement;
            if (border == null) return;
            var vm = DataContext as ViewModels.HomeViewModel;
            if (vm == null) return;
            vm.SelectServerCommand.Execute(border.Tag);
        }
    }
}
