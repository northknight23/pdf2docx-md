using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public record TermCandidate(string Term, int Count, int Translated, int Kept, string Example, string Chapter)
{
    /// <summary>Phần lớn bản dịch giữ nguyên chữ này → nhiều khả năng là tên riêng không cần dịch.</summary>
    public bool LooksLikeName => Translated >= 3 && Kept >= 0.8 * Translated;
    public string InTranslation => Translated == 0 ? Loc.T("w_tm_not_translated")
        : Loc.T("w_tm_kept", ("kept", Kept), ("n", Translated));
}

public record TermMismatch(string En, string Vi, int Count, int Total, List<(string File, List<int> Ids)> Chapters)
{
    public string OffText => Loc.T("w_tm_off", ("n", Count), ("total", Total));
    public string ChaptersText => string.Join(", ", Chapters.Select(c => Path.GetFileNameWithoutExtension(c.File)));
}

/// <summary>Trang Thuật ngữ: từ mới chưa có trong sổ tay, và thuật ngữ bị dịch khác bảng Thuật ngữ.</summary>
public partial class TermsViewModel(MainViewModel main) : ObservableObject, IPage
{
    public MainViewModel Main { get; } = main;
    public ObservableCollection<TermCandidate> Candidates { get; } = [];
    public ObservableCollection<TermMismatch> Mismatches { get; } = [];

    [ObservableProperty] private bool _showNames;
    [ObservableProperty] private bool _loading;
    [ObservableProperty] private string _glossaryText = "";
    [ObservableProperty] private string _newHeader = "";
    [ObservableProperty] private string _mismatchHeader = "";

    List<TermCandidate> _all = [];
    CancellationTokenSource? _cts;

    public bool HasFolder => Main.Translate.HasFolder;

    public void OnShown() => _ = RefreshAsync();

    partial void OnShowNamesChanged(bool value) => Render();

    /// <summary>Đổi ngôn ngữ: dựng lại các dòng (nhãn "giữ nguyên x/y", "x/y đoạn"… tính khi hiển thị).</summary>
    public void OnLanguageChanged()
    {
        if (!HasFolder) return;
        var mism = Mismatches.ToList();
        Mismatches.Clear();
        foreach (var m in mism) Mismatches.Add(m);
        Render();
        if (Main.CurrentPage == this) _ = RefreshAsync(); // dòng "Sổ tay: … · n thuật ngữ"
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        OnPropertyChanged(nameof(HasFolder));
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        if (!HasFolder)
        {
            _all = [];
            Mismatches.Clear();
            Loading = false; // lần làm mới trước (đã bị huỷ) có thể đã bật cờ này
            Render();
            return;
        }
        Loading = true;
        JsonObject r;
        try
        {
            r = await Backend.CallAsync(["terms", Main.ExportFolder], null, cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (BackendException e)
        {
            if (cts == _cts) { Loading = false; Dialogs.Error(e); }
            return;
        }
        if (cts != _cts) return;
        GlossaryText = Loc.T("w_tm_glossary", ("path", r["glossary"]?.GetValue<string>() ?? "—"), ("n", r["terms"]));
        _all = r["candidates"]!.AsArray().Select(n => new TermCandidate(
            n!["term"]!.GetValue<string>(), n["count"]!.GetValue<int>(), n["translated"]!.GetValue<int>(),
            n["kept"]!.GetValue<int>(), n["example"]!.GetValue<string>(), n["chapter"]?.GetValue<string>() ?? "")).ToList();
        Mismatches.Clear();
        foreach (var n in r["mismatches"]!.AsArray())
            Mismatches.Add(new TermMismatch(
                n!["en"]!.GetValue<string>(), n["vi"]!.GetValue<string>(), n["count"]!.GetValue<int>(), n["total"]!.GetValue<int>(),
                n["chapters"]!.AsArray().Select(c => (c!["file"]!.GetValue<string>(),
                                                     c["ids"]!.AsArray().Select(i => i!.GetValue<int>()).ToList())).ToList()));
        Loading = false;
        Render();
    }

    void Render()
    {
        Candidates.Clear();
        foreach (var c in _all.Where(c => ShowNames || !c.LooksLikeName)) Candidates.Add(c);
        NewHeader = Loc.T("w_tm_new", ("n", Candidates.Count));
        MismatchHeader = Loc.T("w_tm_mismatch", ("n", Mismatches.Count));
    }

    [RelayCommand]
    async Task AddAsync(TermCandidate? c)
    {
        if (c == null) return;
        var vi = Views.InputWindow.Ask(Loc.T("w_tm_add_title", ("term", c.Term)), Loc.T("w_tm_add_prompt"), c.Term);
        if (string.IsNullOrWhiteSpace(vi)) return;
        try
        {
            await Backend.CallAsync("term-add", Main.ExportFolder, c.Term, vi.Trim());
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
            return;
        }
        await RefreshAsync();
    }

    [RelayCommand]
    async Task IgnoreAsync(string? term)
    {
        if (string.IsNullOrEmpty(term)) return;
        try
        {
            await Backend.CallAsync("term-ignore", Main.ExportFolder, term);
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
            return;
        }
        await RefreshAsync();
    }

    [RelayCommand]
    void ViewCandidate(TermCandidate? c)
    {
        if (c == null || c.Chapter.Length == 0) return;
        Main.Editor.OpenSearch(c.Chapter, c.Term);
        Main.GoTo(Main.Editor);
    }

    [RelayCommand]
    void ViewMismatch(TermMismatch? m)
    {
        if (m == null || m.Chapters.Count == 0) return;
        Main.Editor.OpenSearch(m.Chapters[0].File, m.En);
        Main.GoTo(Main.Editor);
    }
}
