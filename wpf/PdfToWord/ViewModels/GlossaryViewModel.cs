using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

/// <summary>Trang Sổ tay: sửa sổ tay của bộ truyện, sổ tay mặc định của tool, hoặc sổ tay riêng của một
/// thư mục dịch không thuộc bộ nào. (Tập trong bộ truyện chỉ giữ bản sao của sổ tay bộ — không sửa ở đó.)</summary>
public partial class GlossaryViewModel(MainViewModel main) : ObservableObject, IPage, IGuardedPage
{
    public MainViewModel Main { get; } = main;

    /// <summary>"series" | "tool" | "folder"</summary>
    [ObservableProperty] private string _mode = "";
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _message = "";

    bool _loading;
    string _loadedPath = "";

    /// <summary>Bộ truyện của tập đang mở; nếu tập không thuộc bộ nào thì bộ đang dùng.</summary>
    public string? SeriesDir =>
        SeriesInfo.Find(Main.ExportFolder) ?? (SeriesInfo.IsSeries(Main.CurrentSeries) ? Main.CurrentSeries : null);

    public bool HasSeries => SeriesDir != null;
    public string SeriesLabel => SeriesDir is string d ? Loc.T("w_gl_series", ("name", SeriesInfo.Name(d))) : Loc.T("w_gl_series", ("name", "—"));

    /// <summary>Sổ tay riêng của thư mục dịch: chỉ khi thư mục đó không thuộc bộ truyện nào.</summary>
    public bool HasFolder => Main.Translate.HasFolder && SeriesInfo.Find(Main.ExportFolder) == null;

    public bool IsSeriesMode => Mode == "series";

    public string FilePath => Mode switch
    {
        "series" when SeriesDir != null => Path.Combine(SeriesDir, SeriesInfo.GlossaryFile),
        "folder" when HasFolder => Path.Combine(Main.ExportFolder, "_so-tay-dich.md"),
        _ => Path.Combine(Backend.AppDir, "so-tay-dich.md"),
    };

    string DefaultMode() => HasSeries ? "series" : "tool";

    void Notify()
    {
        OnPropertyChanged(nameof(SeriesDir));
        OnPropertyChanged(nameof(HasSeries));
        OnPropertyChanged(nameof(SeriesLabel));
        OnPropertyChanged(nameof(HasFolder));
        OnPropertyChanged(nameof(IsSeriesMode));
    }

    public void OnShown()
    {
        Notify();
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
        if (IsDirty) return;
        if (Mode.Length > 0) Mode = DefaultMode();
        if (Main.CurrentPage == this) Load();
    }

    /// <summary>Từ Thư viện bấm "Sổ tay" của một bộ.</summary>
    public void ShowSeries()
    {
        Notify();
        if (!CanLeave()) return;
        if (Mode != "series") Mode = "series";
        else Load();
    }

    partial void OnModeChanging(string value)
    {
        // Đổi sổ tay khi chưa lưu: hỏi có bỏ thay đổi không; "Không" → lưu rồi mới đổi
        if (IsDirty && !Dialogs.Confirm(Loc.T("w_ask_discard"))) Save();
    }

    partial void OnModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsSeriesMode));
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

    [RelayCommand]
    void Save()
    {
        if (_loadedPath.Length == 0) return;
        try
        {
            File.WriteAllText(_loadedPath, Text.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(false));
            IsDirty = false;
            Message = Loc.T("w_gl_saved", ("name", Path.GetFileName(_loadedPath)));
        }
        catch (Exception e)
        {
            Dialogs.Error("err_io", new JsonObject { ["detail"] = e.Message });
        }
    }

    [RelayCommand]
    void OpenEditor()
    {
        if (File.Exists(FilePath)) Dialogs.Open(FilePath);
    }

    /// <summary>Rời trang / đóng app khi chưa lưu → hỏi bỏ thay đổi.</summary>
    public bool CanLeave()
    {
        if (!IsDirty) return true;
        if (!Dialogs.Confirm(Loc.T("w_ask_discard"), warning: true)) return false;
        Load();
        return true;
    }
}
