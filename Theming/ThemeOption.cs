using AvalonDock.Themes;
using System.Collections.ObjectModel;

namespace KaneCode.Theming;

/// <summary>A theme inherits a trusted built-in palette and supplies color-only overrides.
/// The identity and overrides can be serialized by a future theme editor; no user XAML is needed.</summary>
public sealed record ThemeOption
{
    public bool IsPreset { get; }
    public string DisplayName { get; }
    public string BaseTheme { get; }
    public IReadOnlyDictionary<string, string> Colors { get; }
    public Theme AvalonDockTheme { get; } = new AppDockTheme();

    public ThemeOption(string displayName, string baseTheme, IReadOnlyDictionary<string, string>? colors = null, bool isPreset = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        if (baseTheme is not ("Dark" or "Light" or "Blue"))
            throw new ArgumentException("Unknown built-in palette.", nameof(baseTheme));
        IsPreset = isPreset;
        DisplayName = displayName;
        BaseTheme = baseTheme;
        Colors = new ReadOnlyDictionary<string, string>(colors is null
            ? new Dictionary<string, string>() : new Dictionary<string, string>(colors));
    }

    public override string ToString() => DisplayName;
}

/// <summary>All themes share docking templates; colors come from the application palette.</summary>
public sealed class AppDockTheme : Theme
{
    public override Uri GetResourceUri() => new Uri(
        "/KaneCode;component/Themes/AvalonDock/Themes/Generic.xaml", UriKind.Relative);
}
