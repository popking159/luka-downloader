using System.ComponentModel;

namespace LukaDownloader.App.Localization;

public sealed record LanguageOption(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed class LocalizationService : INotifyPropertyChanged
{
    public static LocalizationService Instance { get; } = new();

    private string _currentLanguage = "en";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CurrentLanguage
    {
        get => _currentLanguage;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? "en" : value.ToLowerInvariant();
            if (!Translations.Languages.ContainsKey(normalized))
                normalized = "en";
            if (_currentLanguage == normalized) return;
            _currentLanguage = normalized;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FlowDirection)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        }
    }

    public System.Windows.FlowDirection FlowDirection =>
        _currentLanguage == "ar"
            ? System.Windows.FlowDirection.RightToLeft
            : System.Windows.FlowDirection.LeftToRight;

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (Translations.Languages.TryGetValue(_currentLanguage, out var dict) && dict.TryGetValue(key, out var val))
            return val;
        if (Translations.Languages.TryGetValue("en", out var en) && en.TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new("en", "English"),
        new("ar", "العربية (Arabic)"),
        new("fr", "Français"),
        new("es", "Español"),
        new("de", "Deutsch"),
        new("pt", "Português"),
        new("tr", "Türkçe"),
        new("ru", "Русский")
    ];
}
