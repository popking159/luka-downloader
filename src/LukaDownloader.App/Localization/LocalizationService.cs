using System.ComponentModel;
using System.Windows;

namespace LukaDownloader.App.Localization;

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

    public static IReadOnlyList<(string Code, string DisplayName)> SupportedLanguages { get; } =
    [
        ("en", "English"),
        ("ar", "العربية"),
        ("fr", "Français"),
        ("es", "Español"),
        ("de", "Deutsch"),
        ("pt", "Português"),
        ("tr", "Türkçe"),
        ("ru", "Русский")
    ];
}
