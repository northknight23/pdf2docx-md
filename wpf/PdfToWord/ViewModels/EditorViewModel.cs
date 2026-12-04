using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

/// <summary>Một đoạn ở trang Biên tập: gốc (chỉ đọc) ↔ bản dịch (sửa được) + đã soát.</summary>
public partial class ParagraphRow : ObservableObject
{
    public int Id { get; init; }
    public string Code { get; init; } = "";
    public int Heading { get; init; }
    public string Source { get; init; } = "";
    public bool Edited { get; init; }
    public List<string> Flags { get; init; } = [];
    /// <summary>Có vấn đề thật (chưa dịch, còn tiếng Anh, rút gọn, từ cấm) — không tính cờ thán từ.</summary>
    public bool HasWarnings { get; init; }
    /// <summary>Đoạn dịch mở đầu bằng Ừ / À / Ồ / Ôi / Ối… (lọc riêng để soát lại văn phong).</summary>
    public bool IsInterjection { get; init; }

    public string OriginalTranslation { get; set; } = "";
    public bool OriginalReviewed { get; set; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsDirty))] private string _translation = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsDirty))] private bool _reviewed;
    [ObservableProperty] private bool _busy;

    public bool IsDirty => Translation != OriginalTranslation || Reviewed != OriginalReviewed;
    public bool HasFlags => Flags.Count > 0;
    public string FlagsText => string.Join(" · ", Flags);
    public bool IsHeading => Heading > 0;
}

/// <summary>Trang Biên tập: soát và sửa bản dịch từng chương, dịch lại một đoạn bằng Claude.</summary>
public partial class EditorViewModel : ObservableObject, IPage, IGuardedPage
{
    public MainViewModel Main { get; }
    public ObservableCollection<Choice> Chapters { get; } = [];
    public ObservableCollection<ParagraphRow> Rows { get; } = [];
    public ICollectionView View { get; }
    [ObservableProperty] private List<Choice> _filters = [];

    [ObservableProperty] private string? _chapterFile;
    [ObservableProperty] private string _filter = "all";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _reviewedText = "";
    [ObservableProperty] private string _dirtyText = "";
    [ObservableProperty] private bool _loading;

    string _loadedFolder = "";
    bool _switching;
    CancellationTokenSource? _loadCts;

    public EditorViewModel(MainViewModel main)
    {
        Main = main;
        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = o => o is ParagraphRow r && Matches(r);
        RenderFilters();
        Loc.Instance.LanguageChanged += () => { RenderFilters(); _ = LoadChapterAsync(); };
    }

    public bool HasFolder => Main.Translate.HasFolder;
    int DirtyCount => Rows.Count(r => r.IsDirty);

    void RenderFilters()
    {
        var f = Filter;
        Filters = [new("all", Loc.T("w_ed_filter_all")), new("warn", Loc.T("w_ed_filter_warn")),
                   new("unrev", Loc.T("w_ed_filter_unrev")), new("interj", Loc.T("w_ed_filter_interj"))];
        Filter = f;
    }

    bool Matches(ParagraphRow r)
    {
        if (Filter == "warn" && !r.HasWarnings) return false;
        if (Filter == "interj" && !r.IsInterjection) return false;
        if (Filter == "unrev" && r.Reviewed) return false;
        var q = Search.Trim();
        return q.Length == 0 || r.Source.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                             || r.Translation.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    partial void OnFilterChanged(string value) => View.Refresh();
    partial void OnSearchChanged(string value) => View.Refresh();

    public void OnShown()
    {
        OnPropertyChanged(nameof(HasFolder));
        if (!HasFolder) { Chapters.Clear(); Rows.Clear(); return; }
        if (_loadedFolder != Main.ExportFolder || Chapters.Count == 0) LoadChapterList();
        else if (DirtyCount == 0) _ = LoadChapterAsync();
    }

    /// <summary>Mở thẳng một chương (vd. nháy đúp ở bảng chương của trang Dịch).</summary>
    public void Open(string chapterFile, bool warningsOnly)
    {
        if (!CanLeave()) return;
        if (_loadedFolder != Main.ExportFolder || Chapters.Count == 0) LoadChapterList(select: false);
        Filter = warningsOnly ? "warn" : "all";
        if (ChapterFile == chapterFile) _ = LoadChapterAsync();
        else ChapterFile = chapterFile;
    }

    /// <summary>Mở một chương và lọc theo chữ cần tìm (từ trang Thuật ngữ).</summary>
    public void OpenSearch(string chapterFile, string search)
    {
        Open(chapterFile, false);
        Search = search;
    }

    void LoadChapterList(bool select = true)
    {
        _loadedFolder = Main.ExportFolder;
        Chapters.Clear();
        Rows.Clear();
        try
        {
            using var f = File.OpenRead(Path.Combine(Main.ExportFolder, "_du-lieu", "book.json"));
            using var doc = JsonDocument.Parse(f);
            foreach (var ch in doc.RootElement.GetProperty("chapters").EnumerateArray())
            {
                var file = ch.GetProperty("file").GetString()!;
                Chapters.Add(new Choice(file, Path.GetFileNameWithoutExtension(file)));
            }
        }
        catch (Exception e)
        {
            Dialogs.Error("err_tr_not_folder", new JsonObject { ["path"] = Main.ExportFolder, ["detail"] = e.Message });
            return;
        }
        _switching = true;
        ChapterFile = null;
        _switching = false;
        if (select && Chapters.Count > 0) ChapterFile = Chapters[0].Value;
    }

    partial void OnChapterFileChanging(string? oldValue, string? newValue)
    {
        if (_switching || oldValue == null || DirtyCount == 0) return;
        if (!Dialogs.Confirm(Loc.T("w_ed_ask_discard"), warning: true))
        {
            // Không bỏ → lưu trước khi đổi chương
            _ = SaveAsync();
        }
    }

    partial void OnChapterFileChanged(string? value)
    {
        if (!_switching) _ = LoadChapterAsync();
    }

    async Task LoadChapterAsync()
    {
        if (ChapterFile == null || !HasFolder) return;
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        Loading = true;
        JsonObject r;
        try
        {
            r = await Backend.CallAsync(["editor-load", Main.ExportFolder, ChapterFile], null, cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (BackendException e)
        {
            if (cts == _loadCts) { Loading = false; Dialogs.Error(e); }
            return;
        }
        if (cts != _loadCts) return;
        foreach (var old in Rows) old.PropertyChanged -= OnRowChanged;
        Rows.Clear();
        foreach (var n in r["paragraphs"]!.AsArray())
        {
            var p = n!.AsObject();
            var tr = p["translation"]?.GetValue<string>() ?? "";
            var rev = p["reviewed"]?.GetValue<bool>() == true;
            var row = new ParagraphRow
            {
                Id = p["id"]!.GetValue<int>(), Code = p["code"]!.GetValue<string>(), Heading = p["heading"]!.GetValue<int>(),
                Source = p["source"]!.GetValue<string>(), Edited = p["edited"]?.GetValue<bool>() == true,
                Flags = p["flags"]!.AsArray().Select(f => Loc.T("w_flag_" + f!["key"]!.GetValue<string>(), f["params"] as JsonObject)).ToList(),
                HasWarnings = p["flags"]!.AsArray().Any(f => f!["key"]!.GetValue<string>() != "interjection"),
                IsInterjection = p["flags"]!.AsArray().Any(f => f!["key"]!.GetValue<string>() == "interjection"),
                OriginalTranslation = tr, OriginalReviewed = rev, Translation = tr, Reviewed = rev,
            };
            row.PropertyChanged += OnRowChanged;
            Rows.Add(row);
        }
        Loading = false;
        // Mở từ trang Dịch với bộ lọc "Có cảnh báo" nhưng chương chỉ bị báo vì thán từ → lọc thán từ
        if (Filter == "warn" && !Rows.Any(r => r.HasWarnings))
            Filter = Rows.Any(r => r.IsInterjection) ? "interj" : "all";
        Render();
    }

    void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ParagraphRow.IsDirty) or nameof(ParagraphRow.Reviewed)) Render();
    }

    void Render()
    {
        ReviewedText = Loc.T("w_ed_reviewed_count", ("n", Rows.Count(r => r.Reviewed)), ("total", Rows.Count));
        var d = DirtyCount;
        DirtyText = d == 0 ? "" : Loc.T("w_ed_dirty", ("n", d));
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        var dirty = Rows.Where(r => r.IsDirty).ToList();
        if (dirty.Count == 0 || !HasFolder) return;
        var edits = new JsonObject();
        foreach (var r in dirty.Where(r => r.Translation != r.OriginalTranslation)) edits[r.Id.ToString()] = r.Translation;
        var payload = new JsonObject
        {
            ["edits"] = edits,
            ["reviewed_on"] = new JsonArray(dirty.Where(r => r.Reviewed && !r.OriginalReviewed).Select(r => (JsonNode)r.Id).ToArray()),
            ["reviewed_off"] = new JsonArray(dirty.Where(r => !r.Reviewed && r.OriginalReviewed).Select(r => (JsonNode)r.Id).ToArray()),
        };
        try
        {
            await Backend.CallWithInputAsync(["editor-save", Main.ExportFolder], payload.ToJsonString());
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
            return;
        }
        foreach (var r in dirty)
        {
            r.OriginalTranslation = r.Translation;
            r.OriginalReviewed = r.Reviewed;
            r.Translation = r.Translation; // báo IsDirty đổi
            OnRowChanged(r, new PropertyChangedEventArgs(nameof(ParagraphRow.IsDirty)));
        }
        DirtyText = Loc.T("w_ed_saved");
        // Nạp lại để cập nhật cảnh báo (còn tiếng Anh, từ cấm…) theo bản vừa sửa
        await LoadChapterAsync();
    }

    [RelayCommand]
    void MarkAllReviewed()
    {
        foreach (var r in Rows.Where(Matches)) r.Reviewed = true;
    }

    [RelayCommand]
    async Task RetranslateAsync(ParagraphRow? row)
    {
        if (row == null || row.Busy) return;
        var note = Views.InputWindow.Ask(Loc.T("w_ed_retranslate_title", ("code", row.Code)), Loc.T("w_ed_retranslate_prompt"));
        if (note == null) return;
        row.Busy = true;
        try
        {
            var r = await Backend.CallAsync(["retranslate", Main.ExportFolder, row.Id.ToString(), Main.Translate.Model, note],
                                            TimeSpan.FromMinutes(10), CancellationToken.None);
            row.Translation = r["text"]!.GetValue<string>();
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
        }
        finally
        {
            row.Busy = false;
        }
    }

    /// <summary>Chuột phải trên chữ gốc: thêm chữ đang chọn vào bảng Thuật ngữ (sổ tay bộ nếu tập thuộc bộ).</summary>
    public async Task AddTermAsync(string selected)
    {
        var term = string.Join(" ", selected.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.', ',', ';', ':', '!', '?', '"', '“', '”');
        if (term.Length == 0 || term.Length > 80) { Dialogs.Info(Loc.T("w_ed_select_first")); return; }
        var vi = Views.InputWindow.Ask(Loc.T("w_tm_add_title", ("term", term)), Loc.T("w_tm_add_prompt"), term);
        if (string.IsNullOrWhiteSpace(vi)) return;
        try
        {
            var r = await Backend.CallAsync("term-add", Main.ExportFolder, term, vi.Trim());
            Main.StatusText = Loc.T("w_ed_term_added", ("term", term), ("vi", vi.Trim()),
                                    ("file", Path.GetFileName(r["glossary"]!.GetValue<string>())));
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
            return;
        }
        Main.Glossary.ReloadIfClean();
    }

    /// <summary>Chuột phải trên bản dịch: thêm chữ đang chọn vào mục Từ cấm (hỏi từ đúng).</summary>
    public async Task AddBannedAsync(string selected)
    {
        var bad = string.Join(" ", selected.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.', ',', ';', ':', '!', '?', '"', '“', '”');
        if (bad.Length == 0 || bad.Length > 80) { Dialogs.Info(Loc.T("w_ed_select_first")); return; }
        var good = Views.InputWindow.Ask(Loc.T("w_ed_banned_title", ("bad", bad)), Loc.T("w_ed_banned_prompt"));
        if (good == null) return;
        try
        {
            var r = await Backend.CallAsync("banned-add", Main.ExportFolder, bad, good.Trim());
            Main.StatusText = r["added"]?.GetValue<bool>() == true
                ? Loc.T("w_ed_banned_added", ("bad", bad), ("file", Path.GetFileName(r["glossary"]!.GetValue<string>())))
                : Loc.T("w_ed_banned_exists", ("bad", bad));
        }
        catch (BackendException e)
        {
            Dialogs.Error(e);
            return;
        }
        Main.Glossary.ReloadIfClean();
    }

    public bool CanLeave()
    {
        if (DirtyCount == 0) return true;
        if (!Dialogs.Confirm(Loc.T("w_ed_ask_discard"), warning: true)) return false;
        foreach (var r in Rows)
        {
            r.Translation = r.OriginalTranslation;
            r.Reviewed = r.OriginalReviewed;
        }
        return true;
    }
}

/// <summary>Trang có thay đổi chưa lưu: hỏi trước khi rời trang hoặc đóng app.</summary>
public interface IGuardedPage
{
    bool CanLeave();
}
