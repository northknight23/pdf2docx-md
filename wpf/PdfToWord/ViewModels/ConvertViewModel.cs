using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

/// <summary>Trang Chuyển đổi: PDF → Word.</summary>
public partial class ConvertViewModel : ObservableObject
{
    static readonly char[] InvalidNameChars = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];
    static readonly HashSet<string> ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" }),
    ];

    public MainViewModel Main { get; }

    [ObservableProperty] private string _pdfPath = "";
    [ObservableProperty] private BitmapImage? _preview;
    [ObservableProperty] private string _infoPages = "";
    [ObservableProperty] private string _infoSize = "";
    [ObservableProperty] private string _infoText = "";
    [ObservableProperty] private bool _isScan;

    [ObservableProperty] private string _fmt;
    [ObservableProperty] private string _engine;
    [ObservableProperty] private bool _stripRunning;
    [ObservableProperty] private bool _exactLayout;
    [ObservableProperty] private bool _rangeCustom;
    // Ô "từ / đến" giữ nguyên chữ người dùng gõ; kiểm tra khi bấm chạy (gõ sai → báo lỗi, không lặng lẽ dùng số cũ)
    [ObservableProperty] private string _fromText = "1";
    [ObservableProperty] private string _toText = "1";

    public int From
    {
        get => int.TryParse(FromText.Trim(), out var v) ? v : 0;
        set => FromText = value.ToString();
    }

    public int To
    {
        get => int.TryParse(ToText.Trim(), out var v) ? v : 0;
        set => ToText = value.ToString();
    }
    [ObservableProperty] private string _outDir;
    [ObservableProperty] private string _outName = "";

    bool _outDirUserSet;

    public ConvertViewModel(MainViewModel main)
    {
        Main = main;
        _fmt = AppSettings.Get("fmt", "docx") is "doc" ? "doc" : "docx";
        var engine = AppSettings.Get("engine", "pdf2docx");
        _engine = engine is "pdf2docx" or "reflow" or "word" ? engine : "pdf2docx";
        _stripRunning = AppSettings.GetBool("strip_running", true);
        _exactLayout = AppSettings.GetBool("exact_layout", true);
        _outDir = AppSettings.Get("last_out_dir");
        Loc.Instance.LanguageChanged += RenderInfo;
        RenderInfo();
    }

    public bool IsWordEngine => Engine == "word";
    public bool IsPdf2docx => Engine == "pdf2docx";

    partial void OnEngineChanged(string value)
    {
        OnPropertyChanged(nameof(IsWordEngine));
        OnPropertyChanged(nameof(IsPdf2docx));
    }

    partial void OnFmtChanged(string value)
    {
        var stem = StemOf(OutName);
        if (stem.Length > 0) OutName = $"{stem}.{value}";
    }

    partial void OnOutDirChanged(string value) => _outDirUserSet = true;

    static string StemOf(string name)
    {
        name = name.Trim();
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return ext is ".docx" or ".doc" ? Path.GetFileNameWithoutExtension(name) : name;
    }

    void RenderInfo()
    {
        var pdf = Main.Pdf;
        InfoPages = pdf == null ? Loc.T("no_file") : Loc.T("info_pages", ("n", pdf.Pages));
        InfoSize = pdf == null ? "" : Loc.T("info_size", ("size", HumanSize(pdf.Size)));
        InfoText = pdf == null ? "" : Loc.T(pdf.HasText ? "info_text_ok" : "info_text_scan");
        IsScan = pdf is { HasText: false };
    }

    static string HumanSize(long n)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double v = n;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{n} B" : $"{v:0.#} {units[i]}";
    }

    // ------------------------------------------------------------------

    [RelayCommand]
    async Task BrowseAsync()
    {
        var init = Main.Pdf != null ? Path.GetDirectoryName(Main.Pdf.Path)! : AppSettings.Get("last_pdf_dir");
        var path = Dialogs.PickPdf(init);
        if (path != null) await LoadPdfAsync(path);
    }

    [RelayCommand]
    async Task LoadTypedAsync() => await LoadPdfAsync(PdfPath);

    public async Task LoadPdfAsync(string raw)
    {
        if (Main.IsBusy) return;
        var path = raw.Trim().Trim('"').Trim();
        if (path.Length == 0) return;
        path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path));
        PdfPath = path;
        // Mỗi lần nạp một file ảnh xem trước riêng + số thứ tự: nạp hai PDF gần như cùng lúc (thả hai lần, Enter
        // hai lần) thì chỉ kết quả của lần nạp SAU CÙNG được dùng, và hai lần không ghi đè cùng một file ảnh.
        var seq = ++_loadSeq;
        var png = Path.Combine(Path.GetTempPath(), $"pdf2word-preview-{Environment.ProcessId}-{seq}.png");
        JsonObject info;
        try
        {
            info = await Backend.CallAsync("info", path, png);
        }
        catch (BackendException e)
        {
            if (seq != _loadSeq) return;
            Main.Pdf = null;
            Preview = null;
            RenderInfo();
            Dialogs.Error(e);
            return;
        }
        if (seq != _loadSeq)
        {
            TryDelete(png); // đã có lần nạp mới hơn
            return;
        }
        var pdf = new PdfInfo(info["path"]!.GetValue<string>(), info["pages"]!.GetValue<int>(),
                              info["size"]!.GetValue<long>(), info["has_text"]!.GetValue<bool>(), png);
        if (Main.Pdf?.Png is string oldPng && oldPng != png) TryDelete(oldPng);
        Main.Pdf = pdf;
        Preview = LoadBitmap(png);
        PdfPath = pdf.Path;
        if (!_outDirUserSet || string.IsNullOrWhiteSpace(OutDir))
        {
            OutDir = Path.GetDirectoryName(pdf.Path)!;
            _outDirUserSet = false;
        }
        OutName = Path.GetFileNameWithoutExtension(pdf.Path) + "." + Fmt;
        From = 1;
        To = pdf.Pages;
        RangeCustom = false;
        RenderInfo();
        AppSettings.Set("last_pdf_dir", Path.GetDirectoryName(pdf.Path));
    }

    int _loadSeq;

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception) { /* file tạm, xoá được thì thôi */ }
    }

    /// <summary>Ảnh không khoá file (được ghi đè ở lần chọn PDF sau).</summary>
    public static BitmapImage? LoadBitmap(string path, int decodeWidth = 0)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    [RelayCommand]
    void BrowseDir()
    {
        var dir = Dialogs.PickFolder("dlg_pick_dir", OutDir);
        if (dir != null) OutDir = dir;
    }

    // ------------------------------------------------------------------
    // Kiểm tra trước khi chạy (giống bản Tkinter)
    // ------------------------------------------------------------------

    /// <summary>PDF đã chọn; người dùng gõ đường dẫn mới mà chưa Enter → nạp luôn.</summary>
    public async Task<bool> ReadyPdfAsync()
    {
        var typed = PdfPath.Trim().Trim('"').Trim();
        if (typed.Length > 0 && (Main.Pdf == null ||
                                 !string.Equals(Path.GetFullPath(typed), Main.Pdf.Path, StringComparison.OrdinalIgnoreCase)))
            await LoadPdfAsync(typed);
        if (Main.Pdf == null)
        {
            if (typed.Length == 0) Dialogs.Error("err_no_pdf");
            return false;
        }
        if (!File.Exists(Main.Pdf.Path))
        {
            Dialogs.Error("err_pdf_not_found", new JsonObject { ["path"] = Main.Pdf.Path });
            return false;
        }
        return true;
    }

    /// <summary>(start, end) theo ô Trang; (null, null) = tất cả; null nếu không hợp lệ.</summary>
    public (int? start, int? end)? PageRange(string engine)
    {
        var n = Main.Pdf!.Pages;
        if (engine == "word" || !RangeCustom) return (null, null);
        if (!(1 <= From && From <= To && To <= n))
        {
            Dialogs.Error("err_range", new JsonObject { ["n"] = n });
            return null;
        }
        return From == 1 && To == n ? (null, null) : (From, To);
    }

    public string? ValidOutDir()
    {
        var dir = OutDir.Trim().Trim('"');
        if (dir.Length == 0) dir = Path.GetDirectoryName(Main.Pdf!.Path)!;
        dir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir));
        if (!Directory.Exists(dir))
        {
            Dialogs.Error("err_outdir_missing", new JsonObject { ["path"] = dir });
            return null;
        }
        try
        {
            var probe = Path.Combine(dir, $".~probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception e)
        {
            Dialogs.Error("err_outdir_readonly", new JsonObject { ["path"] = dir, ["detail"] = e.Message });
            return null;
        }
        var user = _outDirUserSet;
        OutDir = dir;
        _outDirUserSet = user;
        return dir;
    }

    string? OutputPath()
    {
        var dir = ValidOutDir();
        if (dir == null) return null;
        var stem = StemOf(OutName).TrimEnd('.', ' ');
        if (stem.Length == 0 || stem.Any(c => InvalidNameChars.Contains(c) || c < 32)
                             || ReservedNames.Contains(stem.Split('.')[0].ToUpperInvariant()))
        {
            Dialogs.Error("err_bad_name");
            return null;
        }
        OutName = $"{stem}.{Fmt}";
        return Path.Combine(dir, OutName);
    }

    public bool WordReady()
    {
        var env = Main.Settings.Env;
        if (env != null && env["word"]?.GetValue<bool>() == false)
        {
            Dialogs.Error("err_no_word");
            return false;
        }
        return true;
    }

    [RelayCommand]
    async Task ConvertAsync()
    {
        if (!Main.EnsureIdle() || !await ReadyPdfAsync()) return;
        var range = PageRange(Engine);
        if (range == null) return;
        var usesWord = Engine == "word" || Fmt == "doc";
        if (usesWord && !WordReady()) return;
        var output = OutputPath();
        if (output == null) return;
        if (File.Exists(output) && !Dialogs.Confirm(Loc.T("ask_overwrite", ("path", output)), warning: true))
            return;
        var job = new JsonObject
        {
            ["kind"] = "convert", ["pdf"] = Main.Pdf!.Path, ["out"] = output, ["fmt"] = Fmt, ["engine"] = Engine,
            ["page_count"] = Main.Pdf.Pages, ["start"] = range.Value.start, ["end"] = range.Value.end,
            ["exact_layout"] = ExactLayout, ["strip_running"] = StripRunning,
        };
        AppSettings.Set("last_out_dir", Path.GetDirectoryName(output));
        AppSettings.Set("engine", Engine);
        AppSettings.Set("fmt", Fmt);
        AppSettings.Set("exact_layout", ExactLayout);
        AppSettings.Set("strip_running", StripRunning);
        await Main.RunJobAsync(job, usesWord);
    }
}
