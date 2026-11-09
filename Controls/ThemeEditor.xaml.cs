using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KaneCode.Services;
using KaneCode.Theming;

namespace KaneCode.Controls;

public partial class ThemeEditor : UserControl
{
    private ThemeManager? _manager;
    private ThemeOption? _selected;
    private List<ColorEntry> _entries = new List<ColorEntry>();

    public event Action? ThemeSaved;

    public ThemeEditor() => InitializeComponent();

    public void Initialize(ThemeManager manager) => _manager = manager;

    public void SelectTheme(ThemeOption theme)
    {
        _selected = theme;
        ThemeResources resources = new ThemeResources(theme);
        _entries = resources.ColorRoles.Select(role => new ColorEntry
        {
            Key = role.Key, Value = resources.GetColor(role.Key).ToString(),
            IsReadOnly = theme.IsPreset
        }).ToList();
        ColorList.ItemsSource = _entries;
        ThemeName.Text = theme.IsPreset ? theme.DisplayName + " Custom" : theme.DisplayName;
        SaveButton.IsEnabled = !theme.IsPreset;
        Status.Text = theme.IsPreset ? "Built-in preset" : "Custom theme";
    }

    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ColorEntry entry }) return;
        Color initialColor = ((SolidColorBrush)entry.Swatch).Color;
        ThemeColorPicker picker = new ThemeColorPicker(initialColor) { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() != true) return;
        entry.Value = picker.SelectedColor.ToString();
        if (entry.IsReadOnly && _manager is not null && _selected is not null)
        {
            string baseName = _selected.DisplayName + " Custom";
            string name = baseName;
            int suffix = 2;
            while (_manager.AvailableThemes.Any(theme => string.Equals(theme.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
                name = baseName + " " + suffix++;
            ThemeName.Text = name;
            SaveTheme(true);
        }
    }

    private void CreateCopy_Click(object sender, RoutedEventArgs e) => SaveTheme(true);
    private void Save_Click(object sender, RoutedEventArgs e) => SaveTheme(false);

    private void SaveTheme(bool create)
    {
        if (_manager is null || _selected is null) return;
        string name = ThemeName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) { Status.Text = "Enter a theme name."; return; }
        if (_manager.AvailableThemes.Any(theme => (create || !ReferenceEquals(theme, _selected)) &&
            string.Equals(theme.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
        { Status.Text = "A theme with that name already exists."; return; }
        Dictionary<string, string> colors = new Dictionary<string, string>(_selected.Colors);
        ThemeResources original = new ThemeResources(_selected);
        foreach (ColorEntry entry in _entries)
        {
            try
            {
                Color color = (Color)ColorConverter.ConvertFromString(entry.Value);
                if (color != original.GetColor(entry.Key)) colors[entry.Key] = color.ToString();
            }
            catch (Exception exception) when (exception is FormatException or ArgumentException or NotSupportedException)
            { Status.Text = $"Invalid color for {entry.Key}. Use #RRGGBB or #AARRGGBB."; return; }
        }
        ThemeOption replacement = new ThemeOption(name, _selected.BaseTheme, colors, false);
        if (create) _manager.AvailableThemes.Add(replacement);
        else _manager.AvailableThemes[_manager.AvailableThemes.IndexOf(_selected)] = replacement;
        _manager.CurrentTheme = replacement;
        GeneralSettingsManager.SaveCustomThemes(_manager.AvailableThemes);
        GeneralSettingsManager.SaveThemeName(name);
        SelectTheme(replacement);
        ThemeSaved?.Invoke();
        Status.Text = "Theme saved.";
    }

    public sealed class ColorEntry : INotifyPropertyChanged
    {
        public string Key { get; set; } = string.Empty;
        private string _value = string.Empty;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Value
        {
            get => _value;
            set
            {
                if (_value == value) return;
                _value = value;
                try
                {
                    Swatch = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Swatch)));
                }
                catch (Exception exception) when (exception is FormatException or ArgumentException or NotSupportedException) { }
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            }
        }
        public Brush Swatch { get; private set; } = Brushes.Transparent;
        public bool IsReadOnly { get; set; }
    }
}
