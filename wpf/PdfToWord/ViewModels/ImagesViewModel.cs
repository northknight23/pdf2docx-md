using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.VisualBasic.FileIO;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public partial class ImageCard(int no, string orig, string? replacement, string chapter) : ObservableObject
{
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

/// <summary>Trang Ảnh thay thế: kéo ảnh mới thả vào ô của ảnh gốc → chép vào anh-thay-the/ đúng số.</summary>
public partial class ImagesViewModel(MainViewModel main) : ObservableObject, IPage
{
    public static readonly string[] ImageExts =
        [".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp"];

    public MainViewModel Main { get; } = main;
    public ObservableCollection<ImageCard> Cards { get; } = [];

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
            Notes = "";
            IsEmpty = false;
            return;
        }
        Loading = true;
        JsonObject r;
        List<ImageCard> cards;
        try
        {
            r = await Backend.CallAsync(["images", Main.ExportFolder], null, cts.Token);
            cards = await Task.Run(() => r["images"]!.AsArray().Select(n => new ImageCard(
                n!["no"]!.GetValue<int>(), n["orig"]!.GetValue<string>(), n["replacement"]?.GetValue<string>(),
                n["chapter"]?.GetValue<string>() ?? "")).ToList(), cts.Token);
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
        var notes = new List<string>();
        if (r["unnamed"] is JsonArray { Count: > 0 } un)
            notes.Add(Loc.T("w_img_unnamed", ("files", string.Join(", ", un))));
        if (r["unknown"] is JsonArray { Count: > 0 } uk)
            notes.Add(Loc.T("w_img_unknown", ("files", string.Join(", ", uk))));
        Notes = string.Join("\n", notes);
        IsEmpty = Cards.Count == 0;
        Loading = false;
    }

    public static bool IsImageFile(string path) =>
        ImageExts.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Chép ảnh mới thành anh-thay-the/&lt;số&gt;.&lt;đuôi&gt;; ảnh thay cũ của số đó đưa vào Thùng rác.</summary>
    public async Task ReplaceAsync(ImageCard card, string source)
    {
        if (!IsImageFile(source))
        {
            Dialogs.Error("warn_img_bad", new JsonObject { ["files"] = Path.GetFileName(source) });
            return;
        }
        try
        {
            Directory.CreateDirectory(_replaceDir);
            var digits = Path.GetFileNameWithoutExtension(card.Orig).Length;
            var dest = Path.Combine(_replaceDir, card.No.ToString(new string('0', Math.Max(2, digits)))
                                                 + Path.GetExtension(source).ToLowerInvariant());
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                return;
            foreach (var old in new[] { card.Replacement, dest })
                if (old != null && File.Exists(old))
                    FileSystem.DeleteFile(old, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            File.Copy(source, dest);
            File.SetLastWriteTime(dest, DateTime.Now); // trùng số thì file mới hơn thắng
        }
        catch (Exception e)
        {
            Dialogs.Error("err_io", new JsonObject { ["detail"] = e.Message });
        }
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
