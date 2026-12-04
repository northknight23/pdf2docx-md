using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.VisualBasic.FileIO;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public partial class ImageCard(int no, string orig, string? replacement, string chapter,
                               bool origMissing = false, double? similarity = null, bool suspicious = false) : ObservableObject
{
    public bool OrigMissing { get; } = origMissing;
    public double? Similarity { get; } = similarity;
    /// <summary>Ảnh thay trông khác hẳn ảnh gốc → nhiều khả năng gán nhầm số.</summary>
    public bool Suspicious { get; } = suspicious;
    public string WarningText => OrigMissing ? Loc.T("w_img_orig_missing")
        : Suspicious ? Loc.T("w_img_suspicious", ("pct", (int)Math.Round((Similarity ?? 0) * 100))) : "";
    public bool HasWarning => WarningText.Length > 0;

    /// <summary>Đổi ngôn ngữ: báo các nhãn tính từ chuỗi giao diện.</summary>
    public void Relabel()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(WarningText));
    }
    public int No { get; } = no;
    public string Orig { get; } = orig;
    public string? Replacement { get; } = replacement;
    public string Chapter { get; } = chapter;
    public string Title => Loc.T("w_img_no", ("no", No));
    public bool HasReplacement => Replacement != null;
    public string? ReplacementName => Replacement == null ? null : Path.GetFileName(Replacement);
    public BitmapImage? OrigThumb { get; } = ConvertViewModel.LoadBitmap(orig, 240);
    public BitmapImage? ReplThumb { get; } = replacement == null ? null : ConvertViewModel.LoadBitmap(replacement, 240);
}

/// <summary>Ảnh trong anh-thay-the/ chưa rõ thuộc ảnh gốc nào (tên không có số), kèm gợi ý theo nội dung.</summary>
public record UnassignedImage(string Path, string Name, int? SuggestNo, double Score)
{
    public BitmapImage? Thumb { get; } = ConvertViewModel.LoadBitmap(Path, 200);
    public bool HasSuggestion => SuggestNo != null;
    public string SuggestText => SuggestNo is int n
        ? Loc.T("w_img_suggest", ("no", n), ("pct", (int)Math.Round(Score * 100)))
        : Loc.T("w_img_no_suggest");
    public string AssignLabel => SuggestNo is int n ? Loc.T("w_img_assign", ("no", n)) : "";
}

/// <summary>Trang Ảnh thay thế: kéo ảnh mới thả vào ô của ảnh gốc → chép vào anh-thay-the/ đúng số.</summary>
public partial class ImagesViewModel(MainViewModel main) : ObservableObject, IPage
{
    public static readonly string[] ImageExts =
        [".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp"];

    public MainViewModel Main { get; } = main;
    public ObservableCollection<ImageCard> Cards { get; } = [];
    public ObservableCollection<UnassignedImage> Unassigned { get; } = [];
    [ObservableProperty] private string _unassignedHeader = "";
    public bool HasUnassigned => Unassigned.Count > 0;
    public bool CanAssignAll => Unassigned.Any(u => u.HasSuggestion);

    [ObservableProperty] private string _notes = "";
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _loading;
    string _replaceDir = "";

    public bool HasFolder => Main.Translate.HasFolder;

    public void OnShown() => _ = RefreshAsync();

    public void OnFolderChanged()
    {
        OnPropertyChanged(nameof(HasFolder));
        Cards.Clear();
        Unassigned.Clear();
        NotifyUnassigned();
    }

    /// <summary>Đổi ngôn ngữ: đổi nhãn thẻ ảnh; dựng lại dải ảnh chưa gán (nhãn gợi ý tính một lần khi hiển thị).</summary>
    public void OnLanguageChanged()
    {
        foreach (var c in Cards) c.Relabel();
        var pending = Unassigned.ToList();
        Unassigned.Clear();
        foreach (var u in pending) Unassigned.Add(u);
        NotifyUnassigned();
    }

    void NotifyUnassigned()
    {
        UnassignedHeader = Loc.T("w_img_unassigned", ("n", Unassigned.Count));
        OnPropertyChanged(nameof(HasUnassigned));
        OnPropertyChanged(nameof(CanAssignAll));
    }

    CancellationTokenSource? _refreshCts;

    [RelayCommand]
    async Task RefreshAsync()
    {
        // Lần làm mới mới nhất thắng (mở trang + thay ảnh có thể gọi chồng nhau → tránh ảnh bị nhân đôi)
        _refreshCts?.Cancel();
        var cts = _refreshCts = new CancellationTokenSource();
        OnPropertyChanged(nameof(HasFolder));
        if (!HasFolder)
        {
            Cards.Clear();
            Unassigned.Clear();
            NotifyUnassigned();
            Notes = "";
            IsEmpty = false;
            Loading = false;
            return;
        }
        Loading = true;
        JsonObject r;
        List<ImageCard> cards;
        List<UnassignedImage> pending;
        try
        {
            r = await Backend.CallAsync(["images", Main.ExportFolder], null, cts.Token);
            cards = await Task.Run(() => r["images"]!.AsArray().Select(n => new ImageCard(
                n!["no"]!.GetValue<int>(), n["orig"]!.GetValue<string>(), n["replacement"]?.GetValue<string>(),
                n["chapter"]?.GetValue<string>() ?? "", n["orig_missing"]?.GetValue<bool>() == true,
                n["similarity"]?.GetValue<double>(), n["suspicious"]?.GetValue<bool>() == true)).ToList(), cts.Token);
            pending = await Task.Run(() => (r["unassigned"] as JsonArray ?? []).Select(n => new UnassignedImage(
                n!["path"]!.GetValue<string>(), n["name"]!.GetValue<string>(),
                n["suggest"]?["no"]?.GetValue<int>(), n["suggest"]?["score"]?.GetValue<double>() ?? 0)).ToList(), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (BackendException e)
        {
            if (cts == _refreshCts)
            {
                Loading = false;
                Dialogs.Error(e);
            }
            return;
        }
        if (cts != _refreshCts) return;
        _replaceDir = r["replace_dir"]!.GetValue<string>();
        // Chỉ thay danh sách khi đã có kết quả đầy đủ — không Clear() trước rồi chờ
        Cards.Clear();
        foreach (var c in cards) Cards.Add(c);
        Unassigned.Clear();
        foreach (var u in pending) Unassigned.Add(u);
        NotifyUnassigned();
        Notes = "";
        IsEmpty = Cards.Count == 0;
        Loading = false;
        FindNearbyImages();
    }

    // ------------------------------------------------------------------
    // Thêm nhiều ảnh một lúc / ảnh nằm cạnh thư mục tập
    // ------------------------------------------------------------------

    /// <summary>Ảnh nằm ngay trong thư mục chứa tập (vd. ảnh tải về để cạnh thư mục "… - ban dich") mà chưa có trong
    /// anh-thay-the/ — gợi ý thêm vào một lần.</summary>
    public List<string> NearbyImages { get; private set; } = [];
    [ObservableProperty] private string _nearbyText = "";
    public bool HasNearby => NearbyImages.Count > 0;

    void FindNearbyImages()
    {
        NearbyImages = [];
        try
        {
            var parent = Path.GetDirectoryName(Main.ExportFolder);
            if (parent != null && Directory.Exists(parent))
            {
                var have = Directory.Exists(_replaceDir)
                    ? Directory.EnumerateFiles(_replaceDir).Select(Path.GetFileName).Select(n => n!).ToList()
                    : [];
                NearbyImages = Directory.EnumerateFiles(parent).Where(IsImageFile)
                    .Where(p => !have.Any(h => h.EndsWith(Path.GetFileName(p), StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(p => p).ToList();
            }
        }
        catch (Exception) { /* không đọc được thư mục cha thì thôi */ }
        NearbyText = HasNearby
            ? Loc.T("w_img_nearby", ("n", NearbyImages.Count), ("dir", Path.GetDirectoryName(Main.ExportFolder)))
            : "";
        OnPropertyChanged(nameof(HasNearby));
    }

    /// <summary>Chép các ảnh vào anh-thay-the/ (giữ tên; trùng tên thì thêm số). Ảnh gốc không bị di chuyển.
    /// Sau đó trang tự gợi ý ảnh gốc giống nhất cho từng ảnh.</summary>
    async Task AddFilesAsync(IEnumerable<string> files)
    {
        var list = files.Where(IsImageFile).ToList();
        if (list.Count == 0 || !HasFolder) return;
        try
        {
            Directory.CreateDirectory(_replaceDir);
            foreach (var src in list)
            {
                var dest = Path.Combine(_replaceDir, Path.GetFileName(src));
                for (var i = 2; File.Exists(dest); i++)
                    dest = Path.Combine(_replaceDir, $"{Path.GetFileNameWithoutExtension(src)} ({i}){Path.GetExtension(src)}");
                File.Copy(src, dest);
            }
        }
        catch (Exception e)
        {
            Dialogs.Error("err_io", new JsonObject { ["detail"] = e.Message });
        }
        await RefreshAsync();
    }

    [RelayCommand]
    async Task AddImagesAsync()
    {
        var init = AppSettings.Get("last_image_dir");
        if (string.IsNullOrEmpty(init)) init = Path.GetDirectoryName(Main.ExportFolder) ?? "";
        var files = Dialogs.PickImages(init);
        if (files.Length == 0) return;
        AppSettings.Set("last_image_dir", Path.GetDirectoryName(files[0]));
        await AddFilesAsync(files);
    }

    [RelayCommand]
    async Task AddNearbyAsync() => await AddFilesAsync(NearbyImages);

    public static bool IsImageFile(string path) =>
        ImageExts.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Ảnh mới cho một ô: ảnh từ ngoài → chép thành anh-thay-the/&lt;số&gt;.&lt;đuôi&gt;; ảnh đã nằm trong
    /// anh-thay-the/ (ảnh chưa gán) → đổi tên thành "&lt;số&gt; - &lt;tên cũ&gt;". Ảnh thay cũ của số đó vào Thùng rác.</summary>
    public async Task ReplaceAsync(ImageCard card, string source)
    {
        await PlaceAsync(card, source);
        await RefreshAsync();
    }

    async Task PlaceAsync(ImageCard card, string source)
    {
        if (!IsImageFile(source))
        {
            Dialogs.Error("warn_img_bad", new JsonObject { ["files"] = Path.GetFileName(source) });
            return;
        }
        try
        {
            Directory.CreateDirectory(_replaceDir);
            var digits = Math.Max(2, Path.GetFileNameWithoutExtension(card.Orig).Length);
            var number = card.No.ToString(new string('0', Math.Min(digits, 4)));
            var inside = string.Equals(Path.GetDirectoryName(Path.GetFullPath(source)), Path.GetFullPath(_replaceDir),
                                       StringComparison.OrdinalIgnoreCase);
            var dest = Path.Combine(_replaceDir, inside
                ? $"{number} - {Path.GetFileName(source)}"
                : number + Path.GetExtension(source).ToLowerInvariant());
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                return;
            foreach (var old in new[] { card.Replacement, dest })
                if (old != null && File.Exists(old)
                    && !string.Equals(Path.GetFullPath(old), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                    FileSystem.DeleteFile(old, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            if (inside) File.Move(source, dest);
            else File.Copy(source, dest);
            File.SetLastWriteTime(dest, DateTime.Now); // trùng số thì file mới hơn thắng
        }
        catch (Exception e)
        {
            Dialogs.Error("err_io", new JsonObject { ["detail"] = e.Message });
        }
    }

    /// <summary>Gán một ảnh chưa gán vào số gợi ý.</summary>
    [RelayCommand]
    async Task AssignAsync(UnassignedImage? u)
    {
        if (u?.SuggestNo is not int no || Cards.FirstOrDefault(c => c.No == no) is not ImageCard card) return;
        await ReplaceAsync(card, u.Path);
    }

    /// <summary>Gán mọi ảnh có gợi ý chắc chắn (mỗi số chỉ nhận một ảnh — trùng thì để lại cho người dùng).</summary>
    [RelayCommand]
    async Task AssignAllAsync()
    {
        var picks = Unassigned.Where(u => u.SuggestNo != null).GroupBy(u => u.SuggestNo!.Value)
                              .Where(g => g.Count() == 1).Select(g => g.First()).ToList();
        foreach (var u in picks)
            if (Cards.FirstOrDefault(c => c.No == u.SuggestNo) is ImageCard card)
                await PlaceAsync(card, u.Path);
        await RefreshAsync();
    }

    [RelayCommand]
    async Task ChooseAsync(ImageCard card)
    {
        var path = Dialogs.PickImage(AppSettings.Get("last_image_dir"));
        if (path == null) return;
        AppSettings.Set("last_image_dir", Path.GetDirectoryName(path));
        await ReplaceAsync(card, path);
    }

    [RelayCommand]
    async Task RemoveAsync(ImageCard card)
    {
        if (card.Replacement == null) return;
        try
        {
            FileSystem.DeleteFile(card.Replacement, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        }
        catch (Exception e)
        {
            Dialogs.Error("err_io", new JsonObject { ["detail"] = e.Message });
        }
        await RefreshAsync();
    }

    [RelayCommand]
    void OpenImage(string? path)
    {
        if (path != null) Dialogs.Open(path);
    }

    [RelayCommand]
    void OpenReplaceDir()
    {
        if (!HasFolder) return;
        var dir = Path.Combine(Main.ExportFolder, "anh-thay-the");
        Directory.CreateDirectory(dir);
        Dialogs.Open(dir);
    }
}
