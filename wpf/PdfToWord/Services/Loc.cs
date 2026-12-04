using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Data;
using System.Windows.Markup;

namespace PdfToWord.Services;

/// <summary>Chuỗi giao diện, lấy từ i18n.py (qua backend.py strings) — một nguồn cho cả bản Tkinter lẫn WPF.
/// XAML dùng: Text="{s:T nav_convert}" — đổi ngôn ngữ thì tự cập nhật.</summary>
public partial class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();

    Dictionary<string, Dictionary<string, string>> _all = [];
    string _lang = "vi", _fallback = "en";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Lang => _lang;

    public IReadOnlyList<KeyValuePair<string, string>> Languages =>
        _all.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value.GetValueOrDefault("_name", kv.Key)))
            .ToList();

    public void Load(JsonObject data)
    {
        _fallback = data["fallback"]?.GetValue<string>() ?? "en";
        _all = [];
        foreach (var (lang, node) in data["strings"]!.AsObject())
            _all[lang] = node!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value?.GetValue<string>() ?? "");
        if (!_all.ContainsKey(_lang)) _lang = data["default"]?.GetValue<string>() ?? "vi";
        Changed();
    }

    static string CachePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PdfToWord", "strings.json");

    /// <summary>Lưu chuỗi giao diện vừa nạp từ Python, dùng khi lần sau Python không chạy được.</summary>
    public static void SaveCache(JsonObject data)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CachePath)!);
            System.IO.File.WriteAllText(CachePath, data.ToJsonString());
        }
        catch (Exception) { /* không lưu được thì thôi */ }
    }

    /// <summary>Chuỗi dự phòng: bản lưu của lần mở trước, nếu không có thì bản kèm trong exe.</summary>
    public void LoadFallback()
    {
        try
        {
            if (System.IO.File.Exists(CachePath) && JsonNode.Parse(System.IO.File.ReadAllText(CachePath)) is JsonObject cached)
            {
                Load(cached);
                return;
            }
        }
        catch (Exception) { /* bản lưu hỏng → dùng bản kèm trong exe */ }
        try
        {
            using var s = typeof(Loc).Assembly.GetManifestResourceStream("strings.json");
            if (s != null && JsonNode.Parse(s) is JsonObject embedded) Load(embedded);
        }
        catch (Exception) { /* không có chuỗi nào → hiện tên khoá */ }
    }

    public void SetLang(string lang)
    {
        if (!_all.ContainsKey(lang)) return;
        _lang = lang;
        Changed();
    }

    void Changed()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        LanguageChanged?.Invoke();
    }

    public event Action? LanguageChanged;

    public string this[string key] => Raw(key);

    string Raw(string key) =>
        _all.GetValueOrDefault(_lang)?.GetValueOrDefault(key)
        ?? _all.GetValueOrDefault(_fallback)?.GetValueOrDefault(key)
        ?? key;

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Placeholder();

    /// <summary>Giống i18n.t(): thay {tên}; tham số thiếu → chuỗi rỗng.</summary>
    public static string T(string key, JsonObject? p = null) =>
        Placeholder().Replace(Instance.Raw(key), m =>
            p != null && p[m.Groups[1].Value] is JsonNode v ? v.ToString() : "").Trim();

    public static string T(string key, params (string name, object? value)[] p)
    {
        var o = new JsonObject();
        foreach (var (n, v) in p) o[n] = v?.ToString();
        return T(key, o);
    }
}

/// <summary>Markup extension: {s:T khoá}</summary>
public class TExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider sp) =>
        new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(sp);
}
