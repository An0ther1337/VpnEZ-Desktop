using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Markup;

namespace VpnEZ.Localization;

public static class Loc
{
    private static readonly object Sync = new();
    private static Dictionary<string, string>? _current;
    private static Dictionary<string, string>? _fallback;
    private static string _language = string.Empty;

    public static string Language
    {
        get
        {
            EnsureLoaded();
            return _language;
        }
    }

    public static void Initialize()
    {
        EnsureLoaded();
        var culture = CultureInfo.GetCultureInfo(_language);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public static string T(string key)
    {
        EnsureLoaded();
        if (_current!.TryGetValue(key, out var value))
            return value;
        if (_fallback!.TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    public static string F(string key, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, T(key), args);

    private static void EnsureLoaded()
    {
        if (_current is not null)
            return;

        lock (Sync)
        {
            if (_current is not null)
                return;

            var requested = Environment.GetEnvironmentVariable("VPNEZ_LANG")?.Trim().ToLowerInvariant();
            string language;
            if (requested is "ru" or "en")
                language = requested;
            else
                language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
                    .Equals("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";

            var fallback = Load("en");
            var current = language == "en" ? fallback : Load(language);

            _language = language;
            _fallback = fallback;
            _current = current;
        }
    }

    private static Dictionary<string, string> Load(string language)
    {
        var asm = typeof(Loc).Assembly;
        var resourceName = $"VpnEZ.Localization.strings-{language}.json";
        using var stream = asm.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Localization resource not found: {resourceName}");
        using var document = JsonDocument.Parse(stream);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
            result[property.Name] = property.Value.GetString() ?? string.Empty;
        return result;
    }
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension()
    {
    }

    public LocExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}
