using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TailscaleRouteManager.ViewModels;

namespace TailscaleRouteManager;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new MainViewModel();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await _viewModel.InitializeAsync();
    }

    private void RouteInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _viewModel.AddRouteCommand.Execute(null);
        e.Handled = true;
    }

    private void ThemeOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _viewModel.IsThemePopupOpen = false;
        e.Handled = true;
    }

    private void MissingOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _viewModel.IsMissingDialogOpen = false;
        e.Handled = true;
    }

    private void AboutOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _viewModel.IsAboutOpen = false;
        e.Handled = true;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        // Esc 先关最上层的弹层
        if (_viewModel.IsAboutOpen)
        {
            _viewModel.IsAboutOpen = false;
            e.Handled = true;
        }
        else if (_viewModel.IsMissingDialogOpen)
        {
            _viewModel.IsMissingDialogOpen = false;
            e.Handled = true;
        }
        else if (_viewModel.IsThemePopupOpen)
        {
            _viewModel.IsThemePopupOpen = false;
            e.Handled = true;
        }
    }

    /// <summary>诊断用：不显示窗口，直接把界面渲染成 PNG，便于自动化核对布局。</summary>
    internal async Task<string> RenderPreviewAsync(string outputPath, double width = 1260, double height = 920,
        bool demo = false, bool openThemePopup = false, bool openMissingDialog = false, bool openAbout = false,
        int waitMs = 0, string runtimeTheme = null, string runtimeMode = null, string actionState = null,
        bool detectSubnets = false, bool demoRemove = false)
    {
        await _viewModel.InitializeAsync();
        if (demo) _viewModel.ApplyDemoData();

        // 渲染前跑一次“探测直连网段”，用于核对勾选/移除的候选列表样式（只读，不写任何配置）
        if (detectSubnets) _viewModel.RunDetectForPreview();

        // 模拟“移除一条待批准路由”，核对列表消失 + 待移除提示（只读，不写任何配置）
        if (demoRemove) _viewModel.RunRemovePendingForPreview("192.168.50.0/24");

        if (!string.IsNullOrWhiteSpace(actionState))
        {
            _viewModel.ApplyTailscaleActionPreview(actionState);
            await Task.Delay(200);
        }

        // 运行期切换主色调 / 强调色（模拟点选后的效果，用于验证整套换肤是否即时生效；不写配置）
        if (!string.IsNullOrWhiteSpace(runtimeMode))
        {
            _viewModel.ApplyModeForPreview(runtimeMode);
            await Task.Delay(350);
        }

        if (!string.IsNullOrWhiteSpace(runtimeTheme))
        {
            _viewModel.ApplyThemeForPreview(runtimeTheme);
            await Task.Delay(350);
        }

        if (openThemePopup) _viewModel.IsThemePopupOpen = true;
        if (openMissingDialog)
        {
            _viewModel.ApplyMissingStateForPreview();
            _viewModel.IsMissingDialogOpen = true;
        }
        if (openAbout) _viewModel.ShowAboutCommand.Execute(null);

        // 等待一段时间再截图：用于验证“每 10 秒自动刷新”确实在跑（footer 的刷新时间会变）
        if (waitMs > 0) await Task.Delay(waitMs);

        var root = Content as FrameworkElement;
        if (root == null) throw new InvalidOperationException("窗口没有内容");

        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        root.UpdateLayout();

        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using (var stream = File.Create(outputPath))
        {
            encoder.Save(stream);
        }
        return outputPath;
    }
}
