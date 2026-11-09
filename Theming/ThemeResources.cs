using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace KaneCode.Theming;

/// <summary>Materializes a complete palette, including control aliases, before it becomes visible.
/// No derived brush depends on WPF resolving a color from a previous palette.</summary>
public sealed class ThemeResources : ResourceDictionary
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    /// <summary>Editable color roles, including derived controls and component docking keys.</summary>
    public IReadOnlyList<ThemeColorRole> ColorRoles { get; private set; } = Array.Empty<ThemeColorRole>();

    public ThemeResources() : this(new ThemeOption("Dark", "Dark")) { }

    public ThemeResources(ThemeOption theme)
    {
        Dictionary<string, XElement> definitions = new Dictionary<string, XElement>(StringComparer.Ordinal);
        ReadDefinitions($"{theme.BaseTheme}Brushes.xaml", definitions);
        ReadDefinitions("ControlColours.xaml", definitions);
        foreach (string key in definitions.Keys)
            Resolve(key, definitions, theme.Colors, new HashSet<string>(StringComparer.Ordinal));

        ResourceDictionary docking = new ResourceDictionary { Source = new Uri(
            $"/KaneCode;component/Themes/AvalonDock/{theme.BaseTheme}Brushs.xaml", UriKind.Relative) };
        MergedDictionaries.Add(docking);
        Dictionary<string, object> dockKeys = new Dictionary<string, object>(StringComparer.Ordinal);
        CollectDockKeys(docking, dockKeys);
        // Dock menus use the same semantic roles as ordinary menus, including Blue.
        foreach (System.Reflection.FieldInfo field in typeof(AvalonDock.Themes.VS2013.Themes.Menu.MenuKeys)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
        {
            string? role = field.Name switch
            {
                "DropShadowEffectKey" => null,
                "MenuSeparatorBorderBrushKey" => "MenuSeparator",
                "TextBrushKey" or "CheckMarkForegroundBrushKey" or "FocusScrollButtonBrushKey" or "ScrollButtonBrushKey" => "MenuForeground",
                "ItemTextDisabledKey" => "ControlDisabledForeground",
                "ItemBackgroundSelectedKey" => "TreeViewItemSelectedBackground",
                "ItemBackgroundHoverKey" or "MenuItemHighlightedBackgroundKey" or "SubmenuItemBackgroundHighlightedKey" => "ControlHoverBackground",
                string name when name.Contains("Border", StringComparison.Ordinal) => "MenuPopupBorder",
                _ => "MenuPopupBackground"
            };
            if (role is not null) this[field.GetValue(null)!] = new SolidColorBrush(((SolidColorBrush)this[role]).Color);
        }
        foreach (KeyValuePair<string, string> entry in theme.Colors)
        {
            if (definitions.ContainsKey(entry.Key)) continue;
            if (!dockKeys.TryGetValue(entry.Key, out object? key))
                throw new ArgumentException($"Unknown theme color: {entry.Key}");
            Color color = (Color)ColorConverter.ConvertFromString(entry.Value);
            this[key] = this[key] switch
            {
                Color => color,
                Brush => new SolidColorBrush(color),
                _ => throw new ArgumentException($"Resource is not a color: {entry.Key}")
            };
        }
        ColorRoles = definitions.Where(entry => entry.Value.Name.LocalName != "Thickness")
            .Select(entry => new ThemeColorRole(entry.Key, Category(entry.Key), entry.Value.Name.LocalName == "Color"))
            .Concat(dockKeys.Where(entry => this[entry.Value] is Color or Brush)
                .Select(entry => new ThemeColorRole(entry.Key, "Docking", docking[entry.Value] is Color)))
            .OrderBy(role => role.Category).ThenBy(role => role.Key, StringComparer.Ordinal).ToArray();

        // This is the only derived docking brush; all other docking colors are literal palette entries.
        object accentColorKey = AvalonDock.Themes.VS2013.Themes.ResourceKeys.ControlAccentColorKey;
        object accentBrushKey = AvalonDock.Themes.VS2013.Themes.ResourceKeys.ControlAccentBrushKey;
        if (!theme.Colors.ContainsKey("Dock.ControlAccentBrushKey"))
            this[accentBrushKey] = new SolidColorBrush((Color)this[accentColorKey]);
    }

    public Color GetColor(string role)
    {
        object key = role;
        if (role.StartsWith("Dock.", StringComparison.Ordinal))
        {
            Dictionary<string, object> keys = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (ResourceDictionary dictionary in MergedDictionaries) CollectDockKeys(dictionary, keys);
            key = keys[role];
        }
        object value = this[key];
        return value is Color color ? color : ((SolidColorBrush)value).Color;
    }

    private object Resolve(string key, Dictionary<string, XElement> definitions,
        IReadOnlyDictionary<string, string> overrides, HashSet<string> visiting)
    {
        if (Contains(key)) return this[key];
        if (!visiting.Add(key)) throw new InvalidOperationException($"Circular theme alias: {key}");
        XElement definition = definitions[key];
        object value;
        if (definition.Name.LocalName == "Thickness")
        {
            if (overrides.ContainsKey(key)) throw new ArgumentException($"Resource is not a color: {key}");
            double Side(string name) => double.Parse(definition.Attribute(name)!.Value, CultureInfo.InvariantCulture);
            value = new Thickness(Side("Left"), Side("Top"), Side("Right"), Side("Bottom"));
        }
        else
        {
            string text = overrides.TryGetValue(key, out string? custom) ? custom :
                definition.Name.LocalName == "Color" ? definition.Value.Trim() : definition.Attribute("Color")!.Value;
            Color color;
            if (text.StartsWith("{", StringComparison.Ordinal))
            {
                if (overrides.ContainsKey(key)) throw new ArgumentException($"Expected a color value for {key}.");
                string target = text[(text.IndexOf(' ') + 1)..^1];
                object source = Resolve(target, definitions, overrides, visiting);
                color = source is Color sourceColor ? sourceColor : ((SolidColorBrush)source).Color;
            }
            else color = (Color)ColorConverter.ConvertFromString(text);
            value = definition.Name.LocalName == "Color" ? color : new SolidColorBrush(color);
        }
        visiting.Remove(key);
        this[key] = value;
        return value;
    }

    private static string Category(string key) => key switch
    {
        string value when value.StartsWith("Editor", StringComparison.Ordinal) || value.StartsWith("Syntax", StringComparison.Ordinal) || value.StartsWith("Roslyn", StringComparison.Ordinal) => "Editor",
        string value when value.StartsWith("AiChat", StringComparison.Ordinal) => "AI chat",
        string value when value.StartsWith("Terminal", StringComparison.Ordinal) => "Terminal",
        string value when value.StartsWith("Image", StringComparison.Ordinal) => "Images",
        string value when value.StartsWith("Diff", StringComparison.Ordinal) || value.StartsWith("Git", StringComparison.Ordinal) => "Git",
        string value when value.StartsWith("Debug", StringComparison.Ordinal) => "Debugger",
        string value when value.StartsWith("AColour", StringComparison.Ordinal) || value.StartsWith("ABrush", StringComparison.Ordinal) => "Control palette",
        _ => "Interface"
    };

    private static void ReadDefinitions(string file, Dictionary<string, XElement> definitions)
    {
        using Stream stream = typeof(ThemeResources).Assembly.GetManifestResourceStream($"KaneCode.Themes.{file}")
            ?? throw new InvalidOperationException($"Missing palette definitions: {file}");
        XDocument document = XDocument.Load(stream);
        foreach (XElement entry in document.Root!.Elements())
        {
            string key = entry.Attribute(Xaml + "Key")!.Value;
            definitions[key] = entry;
        }
    }

    private static void CollectDockKeys(ResourceDictionary resources, Dictionary<string, object> keys)
    {
        foreach (ResourceDictionary child in resources.MergedDictionaries) CollectDockKeys(child, keys);
        foreach (object key in resources.Keys)
            if (key is ComponentResourceKey component) keys[$"Dock.{component.ResourceId}"] = key;
    }
}
