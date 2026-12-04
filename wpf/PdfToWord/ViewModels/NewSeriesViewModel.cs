using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

/// <summary>Hộp thoại Thêm bộ truyện: tên, thư mục (có sẵn hoặc mới), sổ tay ban đầu.</summary>
public partial class NewSeriesViewModel : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _dir = "";
    [ObservableProperty] private string _glossarySource = "";
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _warning = "";
    [ObservableProperty] private List<Choice> _glossaryChoices = [];

    public string? CreatedDir { get; private set; }

    bool _nameTouched;
    readonly List<Choice> _baseChoices;
    int _volumeCount;

    public NewSeriesViewModel(List<string> existingSeries)
    {
        _baseChoices =
        [
            new("", Loc.T("w_ns_gl_template")),
            new(Path.Combine(Backend.AppDir, "so-tay-dich.md"), Loc.T("w_ns_gl_tool")),
            .. existingSeries.Select(d => new Choice(Path.Combine(d, SeriesInfo.GlossaryFile),
                                                     Loc.T("w_ns_gl_series", ("name", SeriesInfo.Name(d))))),
        ];
        GlossaryChoices = _baseChoices;
    }

    /// <summary>Chọn thư mục: nếu trong đó đã có các tập dịch (mỗi tập một _so-tay-dich.md) thì mặc định lấy sổ tay
    /// đầy đủ nhất của các tập — không để mặc định là sổ tay mẫu trống (sẽ làm sổ tay bộ thiếu hết quy tắc).</summary>
    partial void OnDirChanged(string value)
    {
        var volumes = FindVolumeGlossaries(value);
        _volumeCount = volumes.Count;
        if (volumes.Count == 0)
        {
            GlossaryChoices = _baseChoices;
        }
        else
        {
            var best = volumes.OrderByDescending(v => v.Lines).First();
            var name = Path.GetFileName(Path.GetDirectoryName(best.Path)!);
            GlossaryChoices = [new(best.Path, Loc.T("w_ns_gl_volume", ("name", name), ("n", best.Lines))), .. _baseChoices];
            GlossarySource = best.Path;
        }
        UpdateWarning();
    }

    partial void OnGlossarySourceChanged(string value) => UpdateWarning();

    void UpdateWarning() =>
        Warning = _volumeCount > 0 && string.IsNullOrEmpty(GlossarySource)
            ? Loc.T("w_ns_template_warn", ("n", _volumeCount))
            : "";

    static List<(string Path, int Lines)> FindVolumeGlossaries(string dir)
    {
        var found = new List<(string, int)>();
        try
        {
            if (!Directory.Exists(dir)) return found;
            foreach (var book in Directory.EnumerateFiles(dir, "book.json", new EnumerationOptions
                         { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }))
            {
                var vol = Path.GetDirectoryName(Path.GetDirectoryName(book)!)!;
                var gl = Path.Combine(vol, "_so-tay-dich.md");
                if (File.Exists(gl)) found.Add((gl, File.ReadAllLines(gl).Length));
            }
        }
        catch (Exception) { /* thư mục không đọc được → không gợi ý */ }
        return found;
    }

    partial void OnNameChanged(string value) => _nameTouched = value.Length > 0;

    [RelayCommand]
    void Browse()
    {
        var d = Dialogs.PickFolder("w_ns_dir", Dir.Length > 0 ? Dir : AppSettings.Get("last_pdf_dir"));
        if (d == null) return;
        Dir = d;
        if (SeriesInfo.IsSeries(d)) Name = SeriesInfo.Name(d);
        else if (!_nameTouched) Name = Path.GetFileName(d.TrimEnd('\\'));
        _nameTouched = false;
    }

    /// <summary>Tạo bộ (Python). true nếu thành công.</summary>
    public async Task<bool> CreateAsync()
    {
        Error = "";
        if (Name.Trim().Length == 0) { Error = Loc.T("w_ns_need_name"); return false; }
        if (Dir.Trim().Length == 0) { Error = Loc.T("w_ns_need_dir"); return false; }
        var existed = SeriesInfo.IsSeries(Dir);
        if (Warning.Length > 0 && !Dialogs.Confirm(Warning, warning: true)) return false;
        try
        {
            var r = await Backend.CallAsync("series-create", Dir.Trim(), Name.Trim(), GlossarySource);
            CreatedDir = r["dir"]!.GetValue<string>();
        }
        catch (BackendException e)
        {
            Error = Loc.T(e.Key, e.Params);
            return false;
        }
        if (existed) Dialogs.Info(Loc.T("w_ns_gl_kept"));
        return true;
    }
}
