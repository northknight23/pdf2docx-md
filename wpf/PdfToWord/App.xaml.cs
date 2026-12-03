using System.Text.Json.Nodes;
using System.Windows;
using PdfToWord.Services;
using PdfToWord.ViewModels;

namespace PdfToWord;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#pragma warning disable WPF0001 // Giao diện Fluent (Windows 11) của .NET — vẫn được đánh dấu thử nghiệm
        ThemeMode = AppSettings.Get("wpf_theme", "system") switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
#pragma warning restore WPF0001
        DispatcherUnhandledException += (_, ev) =>
        {
            MessageBox.Show(ev.Exception.ToString(), "PDF → Word", MessageBoxButton.OK, MessageBoxImage.Error);
            ev.Handled = true;
        };

        // Chuỗi giao diện lấy từ i18n.py — cần Python chạy được
        Backend.PythonCommand = AppSettings.Get("python_cmd");
        string? backendError = null;
        try
        {
            Loc.Instance.Load(await Backend.CallAsync("strings"));
            Loc.Instance.SetLang(AppSettings.Get("lang", "vi"));
        }
        catch (BackendException ex)
        {
            backendError = ex.Params["detail"]?.ToString() ?? ex.Key;
        }

        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        MainWindow = window;
        window.Show();

        if (backendError != null)
        {
            MessageBox.Show(window,
                "Không chạy được phần xử lý Python / Couldn't run the Python backend.\n\n" + backendError,
                "PDF → Word", MessageBoxButton.OK, MessageBoxImage.Error);
            vm.SelectedFooter = vm.FooterItems[0];
            return;
        }
        await vm.Settings.CheckEnvAsync();
        if (Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT") is { Length: > 0 } snapDir)
        {
            await SnapshotAsync(window, vm, snapDir);
            return;
        }
        if (vm.Settings.Env?["missing"] is JsonArray { Count: > 0 } missing)
            Dialogs.Error("err_missing_deps", new JsonObject { ["names"] = string.Join(", ", missing) });
    }

    /// <summary>Chỉ dùng khi phát triển: chụp ảnh từng trang ra PNG rồi thoát
    /// (PDF2WORD_SNAPSHOT=thư mục, PDF2WORD_SNAPSHOT_PDF=file PDF để nạp sẵn).</summary>
    static async Task SnapshotAsync(MainWindow window, MainViewModel vm, string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        if (Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_PDF") is { Length: > 0 } pdf)
            await vm.Convert.LoadPdfAsync(pdf);
        if (Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_CONVERT") is { Length: > 0 })
        {
            vm.Convert.Engine = "reflow";
            vm.Convert.RangeCustom = true;
            vm.Convert.From = 1;
            vm.Convert.To = 12;
            vm.Convert.OutDir = dir;
            vm.Convert.OutName = $"test-{DateTime.Now:HHmmss}.docx";
            var run = vm.Convert.ConvertCommand.ExecuteAsync(null);
            await Task.Delay(1500);
            await Snap(window, dir, "during_convert");
            await run;
            await Snap(window, dir, "after_convert");
        }
        var pages = vm.NavItems.Concat(vm.FooterItems).ToList();
        foreach (var item in pages)
        {
            if (vm.FooterItems.Contains(item)) vm.SelectedFooter = item; else vm.SelectedNav = item;
            await Task.Delay(2500); // chờ trang nạp dữ liệu (status, ảnh…)
            await Snap(window, dir, item.Key);
        }
        Current.Shutdown();
    }

    static async Task Snap(MainWindow window, string dir, string name)
    {
        await Task.Yield();
        window.UpdateLayout();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var content = (FrameworkElement)window.Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle((window.TryFindResource("SolidBackgroundFillColorBaseBrush") as System.Windows.Media.Brush) ?? System.Windows.Media.Brushes.White, null,
                         new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        bmp.Render(bg);
        bmp.Render(content);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = System.IO.File.Create(System.IO.Path.Combine(dir, name + ".png"));
        enc.Save(f);
    }
}
