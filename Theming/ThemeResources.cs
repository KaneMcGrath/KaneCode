using System.Collections;
using System.Windows;
using System.Windows.Media;

namespace KaneCode.Theming;

/// <summary>The single palette slot, identified by type rather than dictionary order.</summary>
public sealed class ThemeResources : ResourceDictionary
{
    public ThemeResources() : this(new ThemeOption("Dark", "Dark")) { }

    public ThemeResources(ThemeOption theme)
    {
        MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(
            $"/KaneCode;component/Themes/{theme.BaseTheme}Brushes.xaml", UriKind.Relative) });
        MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(
            $"/KaneCode;component/Themes/AvalonDock/{theme.BaseTheme}Brushs.xaml", UriKind.Relative) });

        Dictionary<string, object> keys = new Dictionary<string, object>(StringComparer.Ordinal);
        CollectKeys(this, keys);
        foreach (KeyValuePair<string, string> entry in theme.Colors)
        {
            if (!keys.TryGetValue(entry.Key, out object? key))
                throw new ArgumentException($"Unknown theme color: {entry.Key}");
            Color color = (Color)ColorConverter.ConvertFromString(entry.Value);
            object original = this[key];
            if (original is Color)
                this[key] = color;
            else if (original is SolidColorBrush)
                this[key] = new SolidColorBrush(color);
            else
                throw new ArgumentException($"Resource is not a color: {entry.Key}");
        }
    }

    private static void CollectKeys(ResourceDictionary resources, Dictionary<string, object> keys)
    {
        foreach (ResourceDictionary child in resources.MergedDictionaries)
            CollectKeys(child, keys);
        foreach (object key in resources.Keys)
        {
            string? name = key is ComponentResourceKey component ? $"Dock.{component.ResourceId}" : key as string;
            if (name is not null)
                keys[name] = key;
        }
    }
}
