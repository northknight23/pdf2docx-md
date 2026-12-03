using System.IO;
using System.Text.Json;

namespace PdfToWord.Services;

/// <summary>Bộ truyện = thư mục có _bo-truyen.json (cùng quy ước với series.py).</summary>
public static class SeriesInfo
{
    public const string SeriesFile = "_bo-truyen.json";
    public const string GlossaryFile = "_so-tay-bo-truyen.md";

    public static bool IsSeries(string? dir) =>
        !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, SeriesFile));

    /// <summary>Thư mục bộ truyện chứa `path` (kể cả chính nó), tìm lên tối đa 5 cấp; null nếu không thuộc bộ nào.</summary>
    public static string? Find(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string? d;
        try { d = Path.GetFullPath(path); } catch (Exception) { return null; }
        for (var i = 0; i <= 5 && d != null; i++, d = Path.GetDirectoryName(d))
            if (IsSeries(d)) return d;
        return null;
    }

    public static string Name(string dir)
    {
        try
        {
            using var f = File.OpenRead(Path.Combine(dir, SeriesFile));
            using var doc = JsonDocument.Parse(f);
            if (doc.RootElement.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s) return s;
        }
        catch (Exception) { /* file hỏng → dùng tên thư mục */ }
        return Path.GetFileName(dir.TrimEnd('\\', '/'));
    }

    public static bool IsInside(string path, string dir)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var d = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }
}
