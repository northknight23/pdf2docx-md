using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

/// <summary>Trang Sổ tay: sửa sổ tay của bộ truyện, sổ tay mặc định của tool, hoặc sổ tay riêng của một
/// thư mục dịch không thuộc bộ nào. (Tập trong bộ truyện chỉ giữ bản sao của sổ tay bộ — không sửa ở đó.)
/// Đầu trang luôn ghi rõ tập đang mở dùng sổ tay nào và bản sao trong tập có khớp không.</summary>
public partial class GlossaryViewModel(MainViewModel main) : ObservableObject, IPage, IGuardedPage
{
    public MainViewModel Main { get; } = main;

    /// <summary>"series" | "tool" | "folder"</summary>
    [ObservableProperty] private string _mode = "";
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _message = "";

    /// <summary>Dòng trạng thái đầu trang: tập đang mở dùng sổ tay nào.</summary>
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _statusDetail = "";
    [ObservableProperty] private bool _statusWarn;
    /// <summary>Tập đang mở có sổ tay riêng dài hơn sổ tay bộ → hiện nút "Dùng sổ tay của tập này cho cả bộ".</summary>
    [ObservableProperty] private bool _canAdopt;

    bool _loading;
    string _loadedPath = "";
    JsonObject? _status;
    int _statusSeq;

    /// <summary>Bộ truyện của tập đang mở; nếu tập không thuộc bộ nào thì bộ đang dùng.</summary>
    public string? SeriesDir =>
        SeriesInfo.Find(Main.ExportFolder) ?? (SeriesInfo.IsSeries(Main.CurrentSeries) ? Main.CurrentSeries : null);

    public bool HasSeries => SeriesDir != null;
    public string SeriesLabel => SeriesDir is string d ? Loc.T("w_gl_series", ("name", SeriesInfo.Name(d))) : Loc.T("w_gl_series", ("name", "—"));

    /// <summary>Sổ tay riêng của thư mục dịch: chỉ khi thư mục đó không thuộc bộ truyện nào.</summary>
    public bool HasFolder => Main.Translate.HasFolder && SeriesInfo.Find(Main.ExportFolder) == null;

    public bool IsSeriesMode => Mode == "series";

    /// <summary>Đang sửa sổ tay nào (các lựa chọn khác nằm trong "Nâng cao").</summary>
    public string EditingLabel => Loc.T("w_gl_editing", ("name", Mode switch
    {
        "series" => SeriesLabel,
        "folder" => Loc.T("w_gl_folder"),
        _ => Loc.T("w_gl_tool"),
    }));

    public string FilePath => Mode switch
    {
        "series" when SeriesDir != null => Path.Combine(SeriesDir, SeriesInfo.GlossaryFile),
        "folder" when HasFolder => Path.Combine(Main.ExportFolder, "_so-tay-dich.md"),
        _ => Path.Combine(Backend.AppDir, "so-tay-dich.md"),
    };

    string DefaultMode() => HasSeries ? "series" : HasFolder ? "folder" : "tool";

    static string VolName(string folder) => Path.GetFileName(folder.TrimEnd('\\', '/'));

    void Notify()
    {
        OnPropertyChanged(nameof(SeriesDir));
        OnPropertyChanged(nameof(HasSeries));
        OnPropertyChanged(nameof(SeriesLabel));
        OnPropertyChanged(nameof(HasFolder));
        OnPropertyChanged(nameof(IsSeriesMode));
        OnPropertyChanged(nameof(EditingLabel));
    }

    public void OnShown()
    {
        Notify();
        _ = RefreshStatusAsync();
        if (IsDirty) return;
        if (Mode.Length == 0 || (Mode == "series" && !HasSeries) || (Mode == "folder" && !HasFolder))
            Mode = DefaultMode(); // → Load()
        else
            Load();
    }

    /// <summary>Thư mục dịch hoặc bộ truyện đang dùng đổi.</summary>
    public void OnFolderChanged()
    {
        Notify();
        _ = RefreshStatusAsync();
        if (IsDirty) return;
        if (Mode.Length > 0) Mode = DefaultMode();
        if (Main.CurrentPage == this) Load();
    }

    /// <summary>Từ Thư viện bấm "Sổ tay" của một bộ.</summary>
    public void ShowSeries()
    {
        Notify();
        _ = RefreshStatusAsync();
        if (!CanLeave()) return;
        if (Mode != "series") Mode = "series";
        else Load();
    }

    /// <summary>Hỏi backend: tập đang mở dùng sổ tay nào, bản sao trong tập khớp chưa.</summary>
    public async Task RefreshStatusAsync()
    {
        var seq = ++_statusSeq;
        var folder = Main.ExportFolder;
        if (!Main.Translate.HasFolder)
        {
            _status = null;
            StatusText = Loc.T("w_gl_st_none");
            StatusDetail = "";
            StatusWarn = CanAdopt = false;
            return;
        }
        JsonObject r;
        try
        {
            r = await Backend.CallAsync("glossary-info", folder);
        }
        catch (BackendException)
        {
            if (seq == _statusSeq) { _status = null; StatusText = StatusDetail = ""; StatusWarn = CanAdopt = false; }
            return;
        }
        if (seq != _statusSeq) return; // đã có lần hỏi mới hơn
        _status = r;
        var vol = VolName(folder);
        var n = r["lines"]?.GetValue<int>() ?? 0;
        var state = r["state"]?.GetValue<string>() ?? "";
        switch (r["applies"]?.GetValue<string>())
        {
            case "series":
                StatusText = Loc.T("w_gl_st_series", ("vol", vol), ("name", r["series_name"]!.GetValue<string>()), ("n", n));
                StatusDetail = state switch
                {
                    "synced" => Loc.T("w_gl_st_synced"),
                    "own_richer" => Loc.T("w_gl_st_own_richer", ("m", r["volume_lines"]?.GetValue<int>() ?? 0)),
                    _ => Loc.T("w_gl_st_outdated"),
                };
                break;
            case "volume":
                StatusText = Loc.T("w_gl_st_volume", ("vol", vol), ("n", n));
                StatusDetail = "";
                break;
            default:
                StatusText = Loc.T("w_gl_st_tool", ("vol", vol), ("n", n));
                StatusDetail = "";
                break;
        }
        StatusWarn = CanAdopt = state == "own_richer";
    }

    bool _cancelSwitch, _restoring;

    partial void OnModeChanging(string? oldValue, string newValue)
    {
        // Đổi sổ tay khi chưa lưu: Có = lưu rồi đổi · Không = bỏ thay đổi rồi đổi · Huỷ = ở lại sổ tay đang sửa
        if (_restoring || !IsDirty || string.IsNullOrEmpty(oldValue)) return;
        switch (Dialogs.AskSave(Loc.T("w_ask_save_glossary")))
        {
            case true: Save(); _cancelSwitch = IsDirty; break; // lưu không được → ở lại
            case false: break;
            default: _cancelSwitch = true; break;
        }
    }

    partial void OnModeChanged(string? oldValue, string newValue)
    {
        OnPropertyChanged(nameof(IsSeriesMode));
        OnPropertyChanged(nameof(EditingLabel));
        if (_restoring) return;
        if (_cancelSwitch)
        {
            // Không huỷ được việc đổi giá trị ngay trong lúc đổi → trả lại ở lượt sau, giữ nguyên chữ đang sửa
            _cancelSwitch = false;
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
            {
                _restoring = true;
                Mode = oldValue ?? "";
                _restoring = false;
            });
            return;
        }
        Load();
    }

    partial void OnTextChanged(string value)
    {
        if (_loading) return;
        IsDirty = true;
        Message = Loc.T("w_gl_dirty");
    }

    [RelayCommand]
    void Load()
    {
        OnPropertyChanged(nameof(FilePath));
        _loading = true;
        try
        {
            _loadedPath = FilePath;
            Text = File.Exists(_loadedPath) ? File.ReadAllText(_loadedPath, Encoding.UTF8) : "";
            IsDirty = false;
            Message = _loadedPath;
        }
        catch (Exception e)
        {
            Dialogs.Error("err_io", new JsonObject { ["detail"] = e.Message });
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Lưu qua backend (bản cũ vào Lịch sử; sổ tay bộ → chép luôn cho các tập). Chạy đồng bộ vì
    /// CanLeave cần biết ngay lưu được hay không — lệnh ngắn, không giữ UI lâu.</summary>
    [RelayCommand]
    void Save()
    {
        if (_loadedPath.Length == 0) return;
        var path = _loadedPath;
        var text = Text.Replace("\r\n", "\n");
        try
        {
            var r = Task.Run(() => Backend.CallWithInputAsync(["glossary-save", path], text)).GetAwaiter().GetResult();
            IsDirty = false;
            var n = r["updated"]?.GetValue<int>() ?? 0;
            Message = n > 0 ? Loc.T("w_gl_saved_synced", ("name", Path.GetFileName(path)), ("n", n))
                            : Loc.T("w_gl_saved", ("name", Path.GetFileName(path)));
            if (r["kept"] is JsonArray { Count: > 0 } kept)
                Message += " " + Loc.T("w_gl_saved_kept", ("k", kept.Count));
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
        }
        _ = RefreshStatusAsync();
    }

    [RelayCommand]
    void OpenEditor()
    {
        if (File.Exists(FilePath)) Dialogs.Open(FilePath);
    }

    /// <summary>Chép nội dung sổ tay đang mở để dán vào Project / tin nhắn trên claude.ai.</summary>
    [RelayCommand]
    void CopyForClaude()
    {
        try
        {
            System.Windows.Clipboard.SetText(Text);
            Message = Loc.T("w_gl_copied", ("n", Text.Split('\n').Length));
        }
        catch (Exception e)
        {
            Dialogs.Error("err_io", new JsonObject { ["detail"] = e.Message });
        }
    }

    /// <summary>Tập đang mở có sổ tay riêng đầy đủ hơn: lấy nó làm sổ tay bộ rồi chép cho mọi tập.</summary>
    [RelayCommand]
    async Task AdoptAsync()
    {
        if (_status is not { } st || st["series"] is null || !CanLeave()) return;
        var folder = Main.ExportFolder;
        var ask = Loc.T("w_gl_adopt_ask", ("name", st["series_name"]!.GetValue<string>()),
                        ("n", st["lines"]?.GetValue<int>() ?? 0), ("vol", VolName(folder)),
                        ("m", st["volume_lines"]?.GetValue<int>() ?? 0));
        if (!Dialogs.Confirm(ask, warning: true)) return;
        try
        {
            var r = await Backend.CallAsync("glossary-adopt", folder);
            if (Mode != "series") Mode = "series"; // → Load()
            else Load();
            Message = Loc.T("w_gl_adopt_done", ("vol", VolName(folder)), ("n", (r["updated"]?.GetValue<int>() ?? 0) + 1));
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
        }
        await RefreshStatusAsync();
    }

    [RelayCommand]
    async Task SyncAllAsync()
    {
        if (SeriesDir is not string d || !CanLeave()) return;
        if (await SyncSeriesAsync(d) is int n) Message = Loc.T("w_gl_sync_done", ("n", n));
        await RefreshStatusAsync();
    }

    /// <summary>Chép sổ tay bộ cho mọi tập; tập có sổ tay riêng dài hơn → hỏi có chép đè không.
    /// Trả về số tập được chép, null nếu lỗi. (Dùng chung cho trang Sổ tay và Thư viện.)</summary>
    public static async Task<int?> SyncSeriesAsync(string seriesDir)
    {
        try
        {
            var r = await Backend.CallAsync("series-sync", seriesDir);
            var n = r["updated"]?.GetValue<int>() ?? 0;
            if (r["kept"] is JsonArray { Count: > 0 } kept)
            {
                var list = string.Join("\n", kept.Select(k => "• " + VolName(k!.GetValue<string>())));
                if (Dialogs.Confirm(Loc.T("w_gl_sync_kept_ask", ("k", kept.Count), ("list", list)), warning: true))
                    n += (await Backend.CallAsync("series-sync", seriesDir, "force"))["updated"]?.GetValue<int>() ?? 0;
            }
            return n;
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
            return null;
        }
    }

    /// <summary>Rời trang / đóng app khi chưa lưu → hỏi bỏ thay đổi.</summary>
    public bool CanLeave()
    {
        if (!IsDirty) return true;
        switch (Dialogs.AskSave(Loc.T("w_ask_save_glossary")))
        {
            case true:
                Save();
                return !IsDirty; // lưu không được → ở lại
            case false:
                Load();
                return true;
            default:
                return false;
        }
    }
}
