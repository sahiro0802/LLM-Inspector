using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LlmInspector.App.ViewModels;
using LlmInspector.Core.Services;

namespace LlmInspector.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public async Task CaptureAllScreensAsync(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        (NavPage Page, string FileName)[] pages =
        [
            (NavPage.Overview, "01-overview.png"),
            (NavPage.Inference, "02-inference.png"),
            (NavPage.ModelPlacement, "03-model-placement.png"),
            (NavPage.Hardware, "04-hardware.png"),
            (NavPage.History, "05-history.png"),
            (NavPage.Settings, "06-settings.png")
        ];

        foreach (var (page, fileName) in pages)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                vm.OllamaEndpointText = PrivacySanitizer.Sanitize(vm.OllamaEndpointText);
                vm.ProxyStatusMessage = PrivacySanitizer.Sanitize(vm.ProxyStatusMessage);
                vm.CurrentPage = page;
                UpdateLayout();
            });
            await Task.Delay(350);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                PixelSize size = new((int)Math.Max(800, Bounds.Width), (int)Math.Max(600, Bounds.Height));
                using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
                rtb.Render(this);
                rtb.Save(Path.Combine(outputDirectory, fileName));
            });
        }

        // Capture Light Mode + English UI verification screenshot
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            vm.OllamaEndpointText = PrivacySanitizer.Sanitize(vm.OllamaEndpointText);
            vm.ProxyStatusMessage = PrivacySanitizer.Sanitize(vm.ProxyStatusMessage);
            vm.IsDarkTheme = false;
            vm.IsJapanese = false;
            vm.CurrentPage = NavPage.Overview;
            UpdateLayout();
        });
        await Task.Delay(350);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            PixelSize size = new((int)Math.Max(800, Bounds.Width), (int)Math.Max(600, Bounds.Height));
            using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
            rtb.Render(this);
            rtb.Save(Path.Combine(outputDirectory, "07-overview-light-en.png"));
        });
    }
}
