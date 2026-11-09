using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using KaneCode.Theming;

namespace KaneCode.Controls;

public sealed class ThemeColorEntry : INotifyPropertyChanged, IDataErrorInfo
{
    public ThemeColorEntry(ThemeColorRole role, Color color, Color presetColor)
    {
        Key = role.Key;
        Category = role.Category;
        IsColorToken = role.IsColorToken;
        PresetValue = presetColor.ToString();
        Value = color.ToString();
    }

    public string Key { get; }
    public string Category { get; }
    public bool IsColorToken { get; }
    public string Name => ThemeColorCatalog.ReadableName(Key);
    public string Description => ThemeColorCatalog.Describe(new ThemeColorRole(Key, Category, IsColorToken));
    public string PresetValue { get; }
    public string GroupName { get; set; } = string.Empty;
    private string _value = string.Empty;
    public string Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            if (TryParse(value, out Color color)) Swatch = new SolidColorBrush(color);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Swatch)));
        }
    }
    public Brush Swatch { get; private set; } = Brushes.Transparent;
    public string Error => this[nameof(Value)];
    public string this[string columnName] => columnName == nameof(Value) && !TryParse(Value, out Color _)
        ? "Enter a color name, #RRGGBB, or #AARRGGBB." : string.Empty;
    public bool Matches(string query) => ThemeColorCatalog.Matches(query, Key, Name, Category, Description,
        GroupName, Value, TryParse(Value, out Color color) ? $"#{color.R:X2}{color.G:X2}{color.B:X2} {color.R} {color.G} {color.B}" : string.Empty);

    public static bool TryParse(string value, out Color color)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(value) && ColorConverter.ConvertFromString(value) is Color parsed)
            {
                color = parsed;
                return true;
            }
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or NotSupportedException) { }
        color = Colors.Transparent;
        return false;
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class ThemeColorGroup : INotifyPropertyChanged
{
    public ThemeColorGroup(IReadOnlyList<ThemeColorEntry> entries)
    {
        Entries = entries;
        // Prefer application roles over low-level palette tokens for a recognizable group label.
        ThemeColorEntry representative = entries.OrderBy(entry => entry.Key.StartsWith("AColour", StringComparison.Ordinal)
            || entry.Key.StartsWith("ABrush", StringComparison.Ordinal) || entry.Key.StartsWith("Dock.", StringComparison.Ordinal))
            .ThenBy(entry => entry.Key.Length).ThenBy(entry => entry.Key, StringComparer.Ordinal).First();
        Name = representative.Name + (entries.Count > 1 ? " & related" : string.Empty);
        Children = new ListCollectionView(entries.ToList());
        foreach (ThemeColorEntry entry in entries)
        {
            entry.GroupName = Name;
            entry.PropertyChanged += EntryChanged;
        }
    }

    public string Name { get; }
    public IReadOnlyList<ThemeColorEntry> Entries { get; }
    public ListCollectionView Children { get; }
    public string Summary => $"{Children.Count} of {Entries.Count} colors · {ValueSummary}";
    public string ValueSummary => Entries.All(entry => ThemeColorEntry.TryParse(entry.Value, out Color _))
        ? Entries.Select(entry => ((SolidColorBrush)entry.Swatch).Color).Distinct().Count() == 1 ? Entries[0].Value : "Mixed values"
        : "Invalid value";
    public Brush Swatch => Entries[0].Swatch;
    public string EditLabel => $"Edit all {Entries.Count} colors…";
    public string EditHelp => $"Set all {Entries.Count} colors in this group, including colors hidden by search.";
    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set { _isExpanded = value; Notify(nameof(IsExpanded)); }
    }

    public void Filter(string query)
    {
        Children.Filter = item => ((ThemeColorEntry)item).Matches(query);
        Notify(nameof(Summary));
    }

    public void Apply(Color color)
    {
        foreach (ThemeColorEntry entry in Entries) entry.Value = color.ToString();
    }

    private void EntryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ThemeColorEntry.Value)) return;
        Notify(nameof(Summary));
        Notify(nameof(ValueSummary));
        Notify(nameof(Swatch));
    }
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public event PropertyChangedEventHandler? PropertyChanged;
}
