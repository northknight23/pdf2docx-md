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
            var strings = await Backend.CallAsync("strings");
            Loc.Instance.Load(strings);
            Loc.SaveCache(strings);
        }
        catch (BackendException ex)
        {
            backendError = ex.Params["detail"]?.ToString() ?? ex.Key;
            // Python chưa chạy được → dùng chuỗi của lần mở trước (hoặc bản kèm trong exe) thay vì hiện tên khoá thô
            Loc.Instance.LoadFallback();
        }
        Loc.Instance.SetLang(AppSettings.Get("lang", "vi"));

        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        MainWindow = window;
        window.Show();

        if (backendError != null)
        {
            if (Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT") is { Length: > 0 } errSnap)
            {
                // Chỉ khi phát triển: chụp giao diện lúc Python lỗi (không bật hộp thoại chờ bấm)
                System.IO.Directory.CreateDirectory(errSnap);
                vm.SelectedFooter = vm.FooterItems[0];
                await vm.Settings.CheckEnvAsync();
                await Task.Delay(1500);
                await Snap(window, errSnap, "backend_error_settings");
                vm.GoTo(vm.Translate);
                await Task.Delay(1000);
                await Snap(window, errSnap, "backend_error_translate");
                Current.Shutdown();
                return;
            }
            MessageBox.Show(window,
                "Không chạy được phần xử lý Python / Couldn't run the Python backend.\n\n" + backendError,
                "PDF → Word", MessageBoxButton.OK, MessageBoxImage.Error);
            vm.SelectedFooter = vm.FooterItems[0];
            return;
        }
        await vm.Settings.CheckEnvAsync();
        if (Environment.GetEnvironmentVariable("PDF2WORD_SELFTEST") is { Length: > 0 } testDir)
        {
            await DevSelfTest.RunAsync(vm, testDir, Environment.GetEnvironmentVariable("PDF2WORD_SELFTEST_PDF") ?? "");
            return;
        }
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
        if (Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_SIZE") is { Length: > 0 } size
            && size.Split('x') is [var sw, var sh] && double.TryParse(sw, out var w) && double.TryParse(sh, out var h))
        {
            window.Width = w;
            window.Height = h;
            await Task.Delay(500);
        }
        if (Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_PDF") is { Length: > 0 } pdf)
            await vm.Convert.LoadPdfAsync(pdf);
        if (Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_FOLDER") is { Length: > 0 } folder)
            vm.ExportFolder = folder;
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
        if (vm.Pdf != null)
        {
            // Bước 0: màn hình chọn trang (không modal để chụp được)
            var picker = new PagePickerViewModel(vm.Pdf.Path, vm.Pdf.Pages, [1, 2, 3, 10]);
            var pw = new Views.PagePickerWindow(picker) { Owner = window };
            pw.Show();
            while (picker.Loading) await Task.Delay(200);
            await Task.Delay(800);
            await Snap(pw, dir, "page_picker");
            pw.Close();
        }
        if (Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_HISTORY") is { Length: > 0 } glFile)
        {
            // Cửa sổ Lịch sử sổ tay (không modal để chụp được)
            var hvm = new GlossaryHistoryViewModel(glFile, System.IO.File.ReadAllText(glFile));
            var hw = new Views.GlossaryHistoryWindow(hvm) { Owner = window };
            hw.Show();
            await Task.Delay(3000);
            await Snap(hw, dir, "glossary_history");
            hw.Close();
        }
        if (vm.Translate.HasFolder && Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_LANGSWITCH") is { Length: > 0 })
        {
            vm.GoTo(vm.Images);
            await Task.Delay(4000);
            vm.Settings.Lang = vm.Settings.Lang == "en" ? "vi" : "en";   // đổi ngôn ngữ khi đang ở trang Ảnh
            await Task.Delay(800);
            await Snap(window, dir, "langswitch_images");
            vm.GoTo(vm.Terms);
            await Task.Delay(3500);
            vm.Settings.Lang = vm.Settings.Lang == "en" ? "vi" : "en";   // đổi lại khi đang ở trang Thuật ngữ
            await Task.Delay(2500);
            await Snap(window, dir, "langswitch_terms");
        }
        if (vm.Translate.HasFolder && Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_IMAGES") is { Length: > 0 })
        {
            vm.GoTo(vm.Images);
            await Task.Delay(4000);
            await Snap(window, dir, "images");
            await vm.Images.AssignAllCommand.ExecuteAsync(null);
            await Task.Delay(4000);
            await Snap(window, dir, "images_after");
            var rd = System.IO.Path.Combine(vm.ExportFolder, "anh-thay-the");
            System.IO.File.WriteAllLines(System.IO.Path.Combine(dir, "images_after.txt"),
                System.IO.Directory.GetFiles(rd).Select(System.IO.Path.GetFileName).Select(f => f!)
                    .Append($"unassigned left: {vm.Images.Unassigned.Count}")
                    .Append($"suspicious: {string.Join(",", vm.Images.Cards.Where(c => c.Suspicious).Select(c => c.No))}"));
        }
        if (vm.Translate.HasFolder && Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_TERMS") is { Length: > 0 })
        {
            vm.GoTo(vm.Terms);
            await Task.Delay(3500);
            await Snap(window, dir, "terms");
            if (vm.Terms.Mismatches.Count > 0)
            {
                vm.Terms.ViewMismatchCommand.Execute(vm.Terms.Mismatches[0]);
                await Task.Delay(3000);
                await Snap(window, dir, "terms_view_editor");
            }
        }
        if (vm.Translate.HasFolder && Environment.GetEnvironmentVariable("PDF2WORD_SNAPSHOT_EDITOR") is { Length: > 0 } chapter)
        {
            vm.GoTo(vm.Editor);
            vm.Editor.Open(chapter, false);
            await Task.Delay(3000);
            await Snap(window, dir, "editor");
            var row = vm.Editor.Rows[2];
            row.Translation += " (SỬA THỬ)";
            vm.Editor.Rows[3].Reviewed = true;
            await Task.Delay(300);
            await Snap(window, dir, "editor_dirty");
            await vm.Editor.SaveAsync();
            await Task.Delay(1500);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "editor_after_save.txt"),
                string.Join(Environment.NewLine, $"row2={vm.Editor.Rows[2].Translation}",
                            $"edited={vm.Editor.Rows[2].Edited}", $"row3 reviewed={vm.Editor.Rows[3].Reviewed}",
                            vm.Editor.ReviewedText));
            vm.Editor.Filter = "warn";
            await Task.Delay(500);
            await Snap(window, dir, "editor_warn");
        }
        if (vm.Translate.Chapters.Count > 4)
        {
            // Bật "Bỏ qua" cho chương thứ 5 rồi chụp, sau đó tắt lại
            vm.GoTo(vm.Translate);
            var row = vm.Translate.Chapters[4];
            await vm.Translate.ToggleSkipCommand.ExecuteAsync(row);
            await Task.Delay(500);
            await Snap(window, dir, "translate_skip_on");
            await vm.Translate.ToggleSkipCommand.ExecuteAsync(vm.Translate.Chapters[4]);
        }
        Current.Shutdown();
    }

    static async Task Snap(Window window, string dir, string name)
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
