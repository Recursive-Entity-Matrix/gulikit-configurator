using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GuliKitConfigurator.Gui.ViewModels;

namespace GuliKitConfigurator.Gui.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.Devices.Count == 0 && !vm.IsBusy)
        {
            await vm.ScanDevicesAsync();
        }
    }

    private async void OnExportProfileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export GuliKit KK3 Max Profile",
            SuggestedFileName = "kk3max-profile.json",
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType("JSON Profile") { Patterns = ["*.json"] }
            ]
        });

        if (file?.TryGetLocalPath() is { } localPath)
        {
            await vm.ExportProfileToFileAsync(localPath);
        }
    }

    private async void OnImportProfileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import GuliKit KK3 Max Profile",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("JSON Profile") { Patterns = ["*.json"] }
            ]
        });

        if (files.Count == 1 && files[0].TryGetLocalPath() is { } localPath)
        {
            await vm.ImportProfileFromFileAsync(localPath);
        }
    }
}
