using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using KaneCode.Services;
using KaneCode.Theming;

namespace KaneCode.Controls;

public partial class ThemeEditor : UserControl
{
    private ThemeManager? _manager;
    private ThemeOption? _selected;
    private List<ThemeColorEntry> _entries = new List<ThemeColorEntry>();
    private List<ThemeColorGroup> _groups = new List<ThemeColorGroup>();
    private ListCollectionView? _colorsView;
    private IReadOnlyList<IReadOnlyList<string>>? _groupKeys;
    private readonly Dictionary<string, bool> _expandedGroups = new Dictionary<string, bool>(StringComparer.Ordinal);

    public event Action? ThemeSaved;

    public ThemeEditor() => InitializeComponent();

    public void Initialize(ThemeManager manager) => _manager = manager;

    public void SelectTheme(ThemeOption theme)
    {
        Dictionary<string, bool> expanded = _groups.ToDictionary(group => group.Entries[0].Key, group => group.IsExpanded);
        _selected = theme;
        ThemeResources resources = new ThemeResources(theme);
        ThemeResources preset = new ThemeResources(new ThemeOption(theme.BaseTheme, theme.BaseTheme));
        _entries = resources.ColorRoles.Select(role => new ThemeColorEntry(role,
            resources.GetColor(role.Key), preset.GetColor(role.Key))).ToList();
        _groupKeys ??= ThemeColorCatalog.BuildGroups(new[]
        {
            new ThemeResources(new ThemeOption("Dark", "Dark")),
            new ThemeResources(new ThemeOption("Light", "Light")),
            new ThemeResources(new ThemeOption("Blue", "Blue"))
        });
        Dictionary<string, ThemeColorEntry> entriesByKey = _entries.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
        _groups = _groupKeys.Select(keys => new ThemeColorGroup(keys.Select(key => entriesByKey[key]).ToArray())).ToList();
        foreach (ThemeColorGroup group in _groups)
            group.IsExpanded = expanded.GetValueOrDefault(group.Entries[0].Key);
        _colorsView = new ListCollectionView(_entries);
        ColorList.ItemsSource = _colorsView;
        GroupTree.ItemsSource = _groups;
        ThemeName.Text = theme.IsPreset ? theme.DisplayName + " Custom" : theme.DisplayName;
        SaveButton.IsEnabled = true;
        Status.Text = theme.IsPreset ? "Built-in preset · save edits as a custom copy" : "Custom theme";
        ShowDetails(null);
        ApplySearch();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => ApplySearch();
    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        ColorSearch.Clear();
        ColorSearch.Focus();
    }
    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ColorSearch.Clear();
        e.Handled = true;
    }

    private void ApplySearch()
    {
        if (_colorsView is null) return;
        string query = ColorSearch.Text.Trim();
        _colorsView.Filter = item => ((ThemeColorEntry)item).Matches(query);
        bool searching = query.Length > 0;
        foreach (ThemeColorGroup group in _groups)
        {
            string key = group.Entries[0].Key;
            if (searching && !_expandedGroups.ContainsKey(key))
                _expandedGroups[key] = group.IsExpanded;
            group.Filter(query);
            if (searching) group.IsExpanded = group.Children.Count > 0;
            else if (_expandedGroups.TryGetValue(key, out bool wasExpanded)) group.IsExpanded = wasExpanded;
        }
        if (!searching) _expandedGroups.Clear();
        SearchSummary.Text = _colorsView.Count == 0 ? "No colors match. Try fewer words or clear the search."
            : $"{_colorsView.Count} of {_entries.Count} colors · {_groups.Count(group => group.Children.Count > 0)} groups";
    }

    private void ColorList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetails(ColorList.SelectedItem);
    private void GroupTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) => ShowDetails(e.NewValue);

    private void ShowDetails(object? item)
    {
        DetailName.Text = item switch
        {
            ThemeColorEntry entry => entry.Name,
            ThemeColorGroup group => group.Name,
            _ => "Select a color or group to learn more."
        };
        DetailDescription.Text = item switch
        {
            ThemeColorEntry entry => entry.Description,
            ThemeColorGroup group => $"{group.Entries.Count} colors with similar values in every built-in preset. Membership stays fixed as you edit. Expand this group to inspect its members.",
            _ => string.Empty
        };
        DetailKey.Text = item is ThemeColorEntry color ? "Resource key: " + color.Key : string.Empty;
        DetailPreset.Text = item is ThemeColorEntry preset ? $"{_selected?.BaseTheme} preset: {preset.PresetValue}" : string.Empty;
        DetailGroup.Text = item switch
        {
            ThemeColorEntry entry => "Group: " + entry.GroupName,
            ThemeColorGroup group => group.EditHelp,
            _ => string.Empty
        };
    }

    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ThemeColorEntry entry }) return;
        ShowDetails(entry);
        ThemeColorPicker picker = new ThemeColorPicker(((SolidColorBrush)entry.Swatch).Color) { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() != true) return;
        entry.Value = picker.SelectedColor.ToString();
        FinishPickerEdit();
    }

    private void PickGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ThemeColorGroup group }) return;
        ShowDetails(group);
        ThemeColorPicker picker = new ThemeColorPicker(((SolidColorBrush)group.Swatch).Color)
        {
            Owner = Window.GetWindow(this),
            Title = $"Set all {group.Entries.Count} colors — {group.Name}"
        };
        if (picker.ShowDialog() != true) return;
        group.Apply(picker.SelectedColor);
        FinishPickerEdit();
    }

    private void FinishPickerEdit()
    {
        if (_selected?.IsPreset == true && _manager is not null)
        {
            string baseName = _selected.DisplayName + " Custom";
            string name = baseName;
            int suffix = 2;
            while (_manager.AvailableThemes.Any(theme => string.Equals(theme.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
                name = baseName + " " + suffix++;
            ThemeName.Text = name;
            SaveTheme(true);
        }
        else Status.Text = "Unsaved color changes. Save changes to apply the theme.";
        ApplySearch();
    }

    private void CreateCopy_Click(object sender, RoutedEventArgs e) => SaveTheme(true);
    private void Save_Click(object sender, RoutedEventArgs e) => SaveTheme(_selected?.IsPreset == true);

    private void SaveTheme(bool create)
    {
        if (_manager is null || _selected is null) return;
        string name = ThemeName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) { Status.Text = "Enter a theme name."; return; }
        if (_manager.AvailableThemes.Any(theme => (create || !ReferenceEquals(theme, _selected)) &&
            string.Equals(theme.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
        { Status.Text = "A theme with that name already exists."; return; }
        Dictionary<string, string> colors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ThemeColorEntry entry in _entries)
        {
            if (!ThemeColorEntry.TryParse(entry.Value, out Color color))
            {
                Status.Text = $"Invalid color for {entry.Key}. Use #RRGGBB or #AARRGGBB.";
                ShowDetails(entry);
                return;
            }
            // Materialize every role so changing a palette token cannot silently change unedited aliases.
            colors[entry.Key] = color.ToString();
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
}
