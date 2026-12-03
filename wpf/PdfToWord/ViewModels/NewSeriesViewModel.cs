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

    public List<Choice> GlossaryChoices { get; }
    public string? CreatedDir { get; private set; }

    bool _nameTouched;

    public NewSeriesViewModel(List<string> existingSeries)
    {
        GlossaryChoices =
        [
            new("", Loc.T("w_ns_gl_template")),
            new(Path.Combine(Backend.AppDir, "so-tay-dich.md"), Loc.T("w_ns_gl_tool")),
            .. existingSeries.Select(d => new Choice(Path.Combine(d, SeriesInfo.GlossaryFile),
                                                     Loc.T("w_ns_gl_series", ("name", SeriesInfo.Name(d))))),
        ];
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
