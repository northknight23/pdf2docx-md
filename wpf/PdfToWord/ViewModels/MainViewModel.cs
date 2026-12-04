using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public record PdfInfo(string Path, int Pages, long Size, bool HasText, string Png);

/// <summary>Một mục trên thanh điều hướng; nhãn tự đổi theo ngôn ngữ.</summary>
public class NavItem : ObservableObject
{
    public NavItem(string key, string glyph, ObservableObject page)
    {
        Key = key;
        Glyph = glyph;
        Page = page;
        Loc.Instance.LanguageChanged += () => OnPropertyChanged(nameof(Label));
    }

    public string Key { get; }
    public string Glyph { get; }
    public ObservableObject Page { get; }
    public string Label => Loc.T(Key);
}

/// <summary>Cửa sổ chính: điều hướng + chạy job (mỗi lúc một job) + thanh trạng thái ở đáy.</summary>
public partial class MainViewModel : ObservableObject
{
    public LibraryViewModel Library { get; }
    public ConvertViewModel Convert { get; }
    public TranslateViewModel Translate { get; }
    public ImagesViewModel Images { get; }
    public GlossaryViewModel Glossary { get; }
    public EditorViewModel Editor { get; }
    public TermsViewModel Terms { get; }
    public SettingsViewModel Settings { get; }

    public List<NavItem> NavItems { get; }
    public List<NavItem> FooterItems { get; }

    [ObservableProperty] private NavItem? _selectedNav;
    [ObservableProperty] private NavItem? _selectedFooter;
    [ObservableProperty] private ObservableObject? _currentPage;

    // --- Dữ liệu dùng chung giữa các trang ---
    [ObservableProperty] private PdfInfo? _pdf;
    [ObservableProperty] private string _exportFolder = "";

    /// <summary>Bộ truyện đang dùng: tập mới xuất vào thư mục này; trang Sổ tay mở sổ tay của bộ.</summary>
    [ObservableProperty] private string _currentSeries = "";

    /// <summary>Các thư mục bộ truyện trong thư viện (lưu ở settings.json).</summary>
    public List<string> SeriesDirs { get; } = AppSettings.GetList("series_dirs");

    // --- Job đang chạy ---
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CancelCommand))] private bool _isBusy;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isIndeterminate;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string? _donePath;
    public ObservableCollection<string> Warnings { get; } = [];
    public string WarningsText => Loc.T("w_warnings", ("n", Warnings.Count));
    public bool HasWarnings => Warnings.Count > 0;

    string _statusKey = "st_ready";
    JsonObject? _statusParams;
    double? _statusPct;
    JobHandle? _job;
    JsonObject? _jobSpec;
    List<(string key, JsonObject p)> _warnRaw = [];

    public MainViewModel()
    {
        Library = new LibraryViewModel(this);
        Convert = new ConvertViewModel(this);
        Translate = new TranslateViewModel(this);
        Images = new ImagesViewModel(this);
        Glossary = new GlossaryViewModel(this);
        Editor = new EditorViewModel(this);
        Terms = new TermsViewModel(this);
        Settings = new SettingsViewModel(this);
        NavItems =
        [
            new("nav_library", "", Library),
            new("nav_convert", "", Convert),
            new("nav_translate", "", Translate),
            new("nav_editor", "", Editor),
            new("nav_terms", "", Terms),
            new("nav_glossary", "", Glossary),
            new("nav_images", "", Images),
        ];
        FooterItems = [new("nav_settings", "", Settings)];
        _exportFolder = AppSettings.Get("last_export_dir");
        _currentSeries = AppSettings.Get("current_series");
        if (!SeriesInfo.IsSeries(_currentSeries)) _currentSeries = "";
        SelectedNav = SeriesDirs.Count > 0 ? NavItems[0] : NavFor(Convert);
        Loc.Instance.LanguageChanged += RenderStatus;
        Loc.Instance.LanguageChanged += () =>
        {
            Images.OnLanguageChanged();
            Terms.OnLanguageChanged();
            Library.OnLanguageChanged();
        };
        Loc.Instance.LanguageChanged += () => OnPropertyChanged(nameof(WarningsText));
        Warnings.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(WarningsText));
            OnPropertyChanged(nameof(HasWarnings));
        };
        RenderStatus();
    }

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value == null) return;
        SelectedFooter = null;
        Navigate(value);
    }

    partial void OnSelectedFooterChanged(NavItem? value)
    {
        if (value == null) return;
        SelectedNav = null;
        Navigate(value);
    }

    void Navigate(NavItem item)
    {
        if (CurrentPage is IGuardedPage g && item.Page != CurrentPage && !g.CanLeave())
        {
            // giữ nguyên trang đang có thay đổi chưa lưu (bấm Không ở hộp thoại bỏ thay đổi)
            var stay = NavFor(CurrentPage);
            Application.Current.Dispatcher.BeginInvoke(() => GoTo(stay.Page));
            return;
        }
        CurrentPage = item.Page;
        if (item.Page is IPage page) page.OnShown();
    }

    NavItem NavFor(ObservableObject page) => NavItems.Concat(FooterItems).First(n => n.Page == page);

    /// <summary>Chuyển sang một trang (vd. từ Thư viện mở một tập → trang Dịch).</summary>
    public void GoTo(ObservableObject page)
    {
        var item = NavFor(page);
        if (FooterItems.Contains(item)) SelectedFooter = item; else SelectedNav = item;
    }

    /// <summary>Thêm bộ vào thư viện. automatic = tự thêm vì vừa mở một tập của bộ: không thêm lại bộ mà người dùng
    /// đã chủ động gỡ khỏi danh sách.</summary>
    public void AddSeriesDir(string dir, bool automatic = false)
    {
        var removed = AppSettings.GetList("series_removed");
        if (automatic && removed.Any(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase))) return;
        if (!automatic && removed.RemoveAll(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase)) > 0)
            AppSettings.SetList("series_removed", removed);
        if (SeriesDirs.Any(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase))) return;
        SeriesDirs.Add(dir);
        AppSettings.SetList("series_dirs", SeriesDirs);
    }

    public void RemoveSeriesDir(string dir)
    {
        SeriesDirs.RemoveAll(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase));
        AppSettings.SetList("series_dirs", SeriesDirs);
        var removed = AppSettings.GetList("series_removed");
        if (!removed.Any(d => string.Equals(d, dir, StringComparison.OrdinalIgnoreCase)))
            AppSettings.SetList("series_removed", [.. removed, dir]);
        if (string.Equals(CurrentSeries, dir, StringComparison.OrdinalIgnoreCase)) CurrentSeries = "";
    }

    partial void OnCurrentSeriesChanged(string value)
    {
        AppSettings.Set("current_series", value);
        if (!string.IsNullOrEmpty(value)) AddSeriesDir(value);
        Glossary.OnFolderChanged();
        Translate.OnSeriesChanged();
    }

    partial void OnExportFolderChanged(string value)
    {
        if (!string.IsNullOrEmpty(value)) AppSettings.Set("last_export_dir", value);
        // Mở một tập nằm trong bộ truyện chưa có trong thư viện → tự thêm bộ đó vào thư viện
        if (SeriesInfo.Find(value) is string s) AddSeriesDir(s, automatic: true);
        Translate.OnFolderChanged();
        Images.OnFolderChanged();
        Glossary.OnFolderChanged();
    }

    // ------------------------------------------------------------------
    // Trạng thái
    // ------------------------------------------------------------------

    void SetStatus(string key, JsonObject? p = null, double? pct = null)
    {
        _statusKey = key;
        _statusParams = p;
        _statusPct = pct;
        RenderStatus();
    }

    void RenderStatus()
    {
        var text = Loc.T(_statusKey, _statusParams);
        StatusText = _statusPct is double pct
            ? Loc.T("st_pct", ("text", text), ("pct", (int)Math.Round(pct)))
            : text;
    }

    // ------------------------------------------------------------------
    // Chạy job
    // ------------------------------------------------------------------

    public bool EnsureIdle()
    {
        if (!IsBusy) return true;
        Dialogs.Warn(Loc.T("w_busy"));
        return false;
    }

    /// <summary>Chạy job; trả về tin nhắn "done" hoặc null nếu lỗi/huỷ. Lỗi đã được báo bằng hộp thoại.
    /// IsBusy giữ nguyên true cho tới khi job kết thúc HẲN — kể cả phần dọn dẹp sau Huỷ — để job mới
    /// không thể bắt đầu trong lúc job cũ còn đang xoá file tạm hay kill Word.</summary>
    public async Task<JsonObject?> RunJobAsync(JsonObject job, bool usesWord)
    {
        if (!EnsureIdle()) return null;
        IsBusy = true;
        _cancelRequested = false;
        DonePath = null;
        Warnings.Clear();
        _warnRaw = [];
        Progress = 0;
        IsIndeterminate = true;
        SetStatus("st_starting");
        _jobSpec = job;
        JsonObject? done = null, error = null;
        JobHandle? handle = null;
        try
        {
            HashSet<int>? wordBefore = null;
            if (usesWord)
            {
                try { wordBefore = PidSet(await Backend.CallAsync("wordpids")); }
                catch (BackendException) { wordBefore = []; }
            }
            if (_cancelRequested)
            {
                // Bấm Huỷ khi job chưa kịp khởi động
                FinishCancelled();
                return null;
            }
            handle = Backend.StartJob(job, msg => Application.Current.Dispatcher.Invoke(() =>
            {
                switch (msg["type"]?.GetValue<string>())
                {
                    case "progress":
                        IsIndeterminate = false;
                        Progress = msg["pct"]!.GetValue<double>();
                        SetStatus(Key(msg), Params(msg), Progress);
                        break;
                    case "status":
                        IsIndeterminate = true;
                        SetStatus(Key(msg), Params(msg));
                        break;
                    case "warn":
                        _warnRaw.Add((Key(msg), Params(msg)));
                        Warnings.Add(Loc.T(Key(msg), Params(msg)));
                        break;
                    case "word_pid":
                        handle?.WordPids.Add(msg["pid"]!.GetValue<int>());
                        break;
                    case "done":
                        done = msg;
                        break;
                    case "error":
                        error = msg;
                        break;
                }
                JobMessage?.Invoke(msg);
            }));
            handle.WordBefore = wordBefore;
            _job = handle;
            await handle.Completion;
            if (handle.Cancelled)
            {
                // CancelAsync đã gắn việc dọn dẹp vào handle trước khi Completion kết thúc
                await handle.CancelCleanup;
                FinishCancelled();
                return null;
            }
        }
        catch (BackendException e)
        {
            error = new JsonObject { ["key"] = e.Key, ["params"] = e.Params.DeepClone() };
        }
        catch (Exception e)
        {
            // Lỗi ngoài dự kiến (Python thoát ngay khi nhận job, tin nhắn hỏng…): dừng job, dọn file tạm,
            // báo lỗi — và quan trọng là KHÔNG để app kẹt ở trạng thái "đang chạy".
            handle?.Kill();
            error = new JsonObject
            {
                ["key"] = "err_unexpected", ["params"] = new JsonObject { ["detail"] = $"{e.GetType().Name}: {e.Message}" },
            };
            if (job["out"]?.GetValue<string>() is string outPath)
                try { await Backend.CallAsync("cleanup", outPath); } catch (Exception) { /* dọn được bao nhiêu thì dọn */ }
        }
        finally
        {
            _job = null;
            IsIndeterminate = false;
        }

        if (done != null)
        {
            IsBusy = false;
            FinishOk(done);
            return done;
        }
        if (handle != null) await KillJobWordAsync(handle, sweep: true);
        IsBusy = false;
        Progress = 0;
        SetStatus("st_failed");
        var err = error ?? new JsonObject { ["key"] = "err_unexpected" };
        Dialogs.Error(Key(err), Params(err));
        return null;
    }

    void FinishCancelled()
    {
        Progress = 0;
        IsIndeterminate = false;
        SetStatus("st_cancelled");
        IsBusy = false;
    }

    /// <summary>Tin nhắn của job đang chạy (vd. trang Dịch làm mới bảng chương khi đang dịch tự động).</summary>
    public event Action<JsonObject>? JobMessage;

    static string Key(JsonObject m) => m["key"]?.GetValue<string>() ?? "";
    static JsonObject Params(JsonObject m) => m["params"] as JsonObject ?? [];

    static HashSet<int> PidSet(JsonObject o) =>
        o["pids"] is JsonArray a ? a.Select(x => x!.GetValue<int>()).ToHashSet() : [];

    void FinishOk(JsonObject done)
    {
        var path = done["path"]?.GetValue<string>() ?? "";
        var p = Params(done).DeepClone().AsObject();
        p["name"] ??= Path.GetFileName(path);
        Progress = 100;
        DonePath = path;
        SetStatus(done["key"]?.GetValue<string>() ?? "st_done", p);
        if (Warnings.Count > 0)
        {
            var items = string.Join("\n", Warnings.Take(15).Select(w => "• " + w));
            if (Warnings.Count > 15) items += "\n" + Loc.T("more_warnings", ("n", Warnings.Count - 15));
            var text = Loc.T("done_with_warnings", ("n", Warnings.Count), ("items", items));
            if (_jobSpec?["kind"]?.GetValue<string>() is "import" or "translate")
                text += "\n\n" + Loc.T("tr_see_report", ("name", "_bao-cao-kiem-tra.md"));
            Dialogs.Warn(text);
            // Sổ tay bộ ngắn hơn hẳn sổ tay riêng của tập → đưa tới trang Sổ tay (có nút "Dùng sổ tay của tập này cho cả bộ")
            if (_warnRaw.Any(w => w.key == "warn_glossary_kept") && Dialogs.Confirm(Loc.T("w_gl_kept_after_job")))
                GoTo(Glossary);
        }
    }

    bool _cancelRequested;

    /// <summary>Huỷ: kill process ngay, rồi dọn dẹp (Word, file tạm). RunJobAsync chờ phần dọn dẹp này
    /// xong mới hạ IsBusy. Lệnh này chờ tới khi job kết thúc hẳn.</summary>
    [RelayCommand(CanExecute = nameof(IsBusy))]
    async Task CancelAsync()
    {
        _cancelRequested = true;
        SetStatus("st_cancelling");
        var job = _job;
        if (job == null) return; // job chưa khởi động — RunJobAsync tự dừng khi thấy _cancelRequested
        if (job.CancelCleanup.IsCompleted && !job.Cancelled)
        {
            job.Kill();
            // Gán đồng bộ, TRƯỚC lần await đầu tiên → RunJobAsync chắc chắn thấy nó khi Completion xong
            job.CancelCleanup = CleanupAfterCancelAsync(job, _jobSpec?["out"]?.GetValue<string>());
        }
        await job.CancelCleanup;
    }

    async Task CleanupAfterCancelAsync(JobHandle job, string? outPath)
    {
        await job.Completion;
        await KillJobWordAsync(job, sweep: true);
        if (outPath != null)
        {
            try
            {
                var r = await Backend.CallAsync("cleanup", outPath);
                if (r["failed"] is JsonArray { Count: > 0 } failed)
                    Dialogs.Warn(Loc.T("cleanup_failed", ("items", string.Join("\n", failed))));
            }
            catch (BackendException) { }
        }
        if (job.WordBefore != null)
        {
            // DCOM có thể vẫn đang bật Word lúc kill → kiểm tra lại sau vài giây
            await Task.Delay(3000);
            await KillNewWordAsync(job.WordBefore);
        }
    }

    /// <summary>Kill các Word do job báo PID, và (sweep) mọi Word tự động hoá mới xuất hiện từ lúc job bắt đầu.</summary>
    static async Task KillJobWordAsync(JobHandle job, bool sweep)
    {
        var pids = job.WordPids.ToList();
        if (pids.Count > 0)
            try { await Backend.CallAsync(["killword", .. pids.Select(p => p.ToString())]); } catch (BackendException) { }
        if (sweep && job.WordBefore != null) await KillNewWordAsync(job.WordBefore);
    }

    static async Task KillNewWordAsync(HashSet<int> before)
    {
        try
        {
            var now = PidSet(await Backend.CallAsync("wordpids"));
            var extra = now.Except(before).Select(p => p.ToString()).ToArray();
            if (extra.Length > 0) await Backend.CallAsync(["killword", .. extra]);
        }
        catch (BackendException) { }
    }

    [RelayCommand]
    void OpenDone()
    {
        if (DonePath != null) Dialogs.Reveal(DonePath);
    }

    [RelayCommand]
    void ShowWarnings()
    {
        if (Warnings.Count > 0) Dialogs.Warn(string.Join("\n", Warnings.Select(w => "• " + w)));
    }

    /// <summary>Đóng cửa sổ khi đang chạy: hỏi, huỷ job rồi mới thoát.</summary>
    /// <summary>Hỏi mọi điều cần hỏi trước khi đóng (thay đổi chưa lưu, việc đang chạy). false = ở lại.</summary>
    public bool ConfirmClose()
    {
        if (!Glossary.CanLeave() || !Editor.CanLeave()) return false;
        return !IsBusy || Dialogs.Confirm(Loc.T("ask_quit_running"), warning: true);
    }

    /// <summary>Dừng việc đang chạy và dọn dẹp (kill Word, xoá file tạm) — gọi sau khi cửa sổ đã ẩn.</summary>
    public async Task ShutdownAsync()
    {
        if (IsBusy) await CancelAsync();
    }
}

/// <summary>Trang muốn biết khi nào được hiển thị (để làm mới dữ liệu).</summary>
public interface IPage
{
    void OnShown();
}
