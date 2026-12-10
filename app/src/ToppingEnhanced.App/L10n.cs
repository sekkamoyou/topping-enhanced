using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;

namespace ToppingEnhanced.App;

internal static class L10n
{
    internal const string English = "en";
    internal const string Korean = "ko";

    [ThreadStatic] private static ResourceDictionary? strings;
    [ThreadStatic] private static string? language;

    public static string Resolve(string? preference, CultureInfo? culture) => preference switch
    {
        English or Korean => preference,
        _ => culture?.TwoLetterISOLanguageName == Korean ? Korean : English
    };

    public static string Language => language ?? Resolve(null, CultureInfo.CurrentUICulture);

    public static void Apply(ResourceDictionary resources, string? preference, CultureInfo culture)
    {
        string resolved = Resolve(preference, culture);
        var dictionary = Load(resolved);
        var merged = resources.MergedDictionaries;
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            if (merged[i].Source?.OriginalString.EndsWith("/Strings.en.xaml", StringComparison.Ordinal) == true ||
                merged[i].Source?.OriginalString.EndsWith("/Strings.ko.xaml", StringComparison.Ordinal) == true)
                merged.RemoveAt(i);
        }
        merged.Add(dictionary);
        strings = dictionary;
        language = resolved;
    }

    private static ResourceDictionary Load(string language)
    {
        // Register WPF pack resources even when no Application instance has been created.
        RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
        return new() { Source = new Uri($"/ToppingEnhanced.App;component/Strings.{language}.xaml", UriKind.Relative) };
    }

    public static string Text(string key)
    {
        strings ??= Load(Language);
        return strings[key] as string ?? throw new InvalidOperationException($"Missing localization key: {key}");
    }

    public static string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.GetCultureInfo(Language), Text(key), arguments);
}
