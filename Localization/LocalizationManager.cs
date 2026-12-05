using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Resources;
using System.Threading;

namespace HyperState.Localization;

/// <summary>
/// Describes a supported explicit UI language.
/// </summary>
public sealed record LanguageOption(string Code, string NativeName);

/// <summary>
/// Manages explicit runtime UI culture selection and localized string lookup backed by .resx satellite resources.
/// </summary>
public sealed class LocalizationManager
{
    public const string DefaultLanguageCode = "en";

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } = new LanguageOption[]
    {
        new("en", "English"),
        new("uk", "Українська"),
        new("de", "Deutsch"),
        new("fr", "Français"),
        new("es", "Español"),
        new("it", "Italiano"),
        new("pl", "Polski"),
        new("pt", "Português"),
        new("nl", "Nederlands"),
        new("cs", "Čeština"),
        new("tr", "Türkçe"),
        new("ja", "日本語")
    };

    private static readonly ResourceManager ResourceManager =
        new("HyperState.Resources.Strings", typeof(LocalizationManager).Assembly);

    private CultureInfo _currentCulture = CultureInfo.GetCultureInfo(DefaultLanguageCode);

    public string LanguageCode { get; private set; } = DefaultLanguageCode;

    public event EventHandler? LanguageChanged;

    public void SetLanguage(string? languageCode)
    {
        string normalized = NormalizeLanguageCode(languageCode);
        CultureInfo culture = CultureInfo.GetCultureInfo(normalized);

        LanguageCode = normalized;
        _currentCulture = culture;

        Thread.CurrentThread.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Get(string key) => ResourceManager.GetString(key, _currentCulture) ?? key;

    public string Format(string key, params object[] args)
    {
        string template = Get(key);
        return string.Format(_currentCulture, template, args);
    }

    public static string NormalizeLanguageCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return DefaultLanguageCode;

        string normalized = code.Trim().ToLowerInvariant();
        return SupportedLanguages.Any(lang => lang.Code == normalized)
            ? normalized
            : DefaultLanguageCode;
    }
}
