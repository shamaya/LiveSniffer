using Avalonia.Controls;
using LiveSniffer.ViewModels;

namespace LiveSniffer.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.CleanupAsync();
        base.OnClosing(e);
    }
}
