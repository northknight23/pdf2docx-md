using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PdfToWord.Services;

/// <summary>settings.json cạnh backend.py.</summary>
public static class AppSettings
{
    static readonly string FilePath = Path.Combine(Backend.AppDir, "settings.json");
    static JsonObject _data = Load();

    static JsonObject Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject o)
                return o;
        }
        catch { /* file hỏng → dùng mặc định */ }
        return [];
    }

    public static string Get(string key, string def = "") =>
        _data[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : def;

    public static bool GetBool(string key, bool def) =>
        _data[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;

    public static List<string> GetList(string key) =>
        _data[key] is JsonArray a
            ? a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
               .Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList()
            : [];

    public static void SetList(string key, IEnumerable<string> values)
    {
        _data[key] = new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
        Save();
    }

    public static void Set(string key, string? value) { _data[key] = value; Save(); }
    public static void Set(string key, bool value) { _data[key] = value; Save(); }

    static void Save()
    {
        try
        {
            File.WriteAllText(FilePath, _data.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
        }
        catch { /* không ghi được thì thôi, không ảnh hưởng chuyển đổi */ }
    }
}
