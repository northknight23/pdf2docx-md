using System.Text.Json.Nodes;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PdfToWord.Services;

namespace PdfToWord.ViewModels;

public record Choice(string Value, string Label);

/// <summary>Trang Cài đặt: ngôn ngữ, giao diện sáng/tối, lệnh Python, kiểm tra môi trường.</summary>
public partial class SettingsViewModel : ObservableObject, IPage
{
    public MainViewModel Main { get; }

    [ObservableProperty] private List<Choice> _languages = [];
    [ObservableProperty] private string _lang;
    [ObservableProperty] private List<Choice> _themes = [];
    [ObservableProperty] private string _theme;
    [ObservableProperty] private string _pythonCommand;

    [ObservableProperty] private JsonObject? _env;
    [ObservableProperty] private string _envPython = "";
    [ObservableProperty] private string _envLibs = "";
    [ObservableProperty] private string _envWord = "";
    [ObservableProperty] private string _envClaude = "";
    [ObservableProperty] private string _envAppDir = "";
    [ObservableProperty] private bool _envProblem;

    public SettingsViewModel(MainViewModel main)
    {
        Main = main;
        _lang = AppSettings.Get("lang", "vi");
        _theme = AppSettings.Get("wpf_theme", "system");
        _pythonCommand = AppSettings.Get("python_cmd");
        Backend.PythonCommand = _pythonCommand;
        Loc.Instance.LanguageChanged += RenderLists;
        RenderLists();
        ApplyTheme(_theme);
    }

    public void OnShown() { }

    void RenderLists()
    {
        // Thay danh sách nguồn có thể làm ComboBox đẩy null về Lang/Theme → giữ lại rồi đặt lại
        var lang = Loc.Instance.Lang;
        Languages = Loc.Instance.Languages.Select(kv => new Choice(kv.Key, kv.Value)).ToList();
        Lang = lang;
        var theme = Theme;
        Themes =
        [
            new("system", Loc.T("w_theme_system")), new("light", Loc.T("w_theme_light")), new("dark", Loc.T("w_theme_dark")),
        ];
        Theme = theme;
        RenderEnv();
    }

    partial void OnLangChanged(string value)
    {
        if (value == null || value == Loc.Instance.Lang) return; // tránh vòng lặp: SetLang → RenderLists → Lang
        Loc.Instance.SetLang(value);
        AppSettings.Set("lang", value);
    }

    partial void OnThemeChanged(string value)
    {
        if (value == null) return;
        AppSettings.Set("wpf_theme", value);
        ApplyTheme(value);
    }

    static void ApplyTheme(string value)
    {
#pragma warning disable WPF0001 // ThemeMode (Fluent) vẫn được .NET đánh dấu là thử nghiệm
        Application.Current.ThemeMode = value switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
#pragma warning restore WPF0001
    }

    partial void OnPythonCommandChanged(string value)
    {
        Backend.PythonCommand = value ?? "";
        AppSettings.Set("python_cmd", value);
        _ = ReloadBackendAsync();
    }

    /// <summary>Sau khi đổi lệnh Python: nạp lại chuỗi giao diện (nếu lúc mở app Python chưa chạy được thì giờ mới
    /// có chữ) và kiểm tra lại môi trường — không cần bấm Làm mới hay mở lại app.</summary>
    public async Task ReloadBackendAsync()
    {
        try
        {
            var lang = Loc.Instance.Lang;
            var strings = await Backend.CallAsync("strings");
            Loc.Instance.Load(strings);
            Loc.SaveCache(strings);
            Loc.Instance.SetLang(lang);
        }
        catch (BackendException)
        {
            // Python vẫn chưa chạy được: CheckEnvAsync bên dưới sẽ hiện lỗi ở mục Môi trường
        }
        await CheckEnvAsync();
    }

    [RelayCommand]
    public async Task CheckEnvAsync()
    {
        EnvPython = EnvLibs = EnvWord = EnvClaude = Loc.T("w_env_checking");
        try
        {
            Env = await Backend.CallAsync("env");
        }
        catch (BackendException e)
        {
            Env = null;
            EnvPython = Loc.T(e.Key, e.Params);
            EnvLibs = EnvWord = EnvClaude = "—";
            EnvProblem = true;
            return;
        }
        RenderEnv();
    }

    void RenderEnv()
    {
        EnvAppDir = Backend.AppDir;
        if (Env == null) return;
        EnvPython = $"{Env["python"]}  ({Env["executable"]})";
        var missing = Env["missing"]!.AsArray().Select(x => x!.ToString()).ToList();
        EnvLibs = missing.Count == 0 ? Loc.T("w_env_libs_ok") : Loc.T("w_env_missing", ("names", string.Join(", ", missing)));
        EnvWord = Env["word"]?.GetValue<bool>() == true ? Loc.T("w_yes") : Loc.T("w_not_found");
        EnvClaude = Env["claude"]?.ToString() ?? Loc.T("w_not_found");
        EnvProblem = missing.Count > 0;
    }
}
