using KaneCode.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KaneCode.Controls;

public partial class FontPickerDialog : Window
{
    private sealed record FontChoice(string Label, string? FamilyName);

    private readonly List<FontChoice> _choices = [new("Default", null)];
    private readonly string _defaultFamily;
    private readonly string _sample;

    internal FontPickerDialog(string role, string? currentFamily, string defaultFamily, string sample)
    {
        _defaultFamily = defaultFamily;
        _sample = sample;
        InitializeComponent();
        Title = $"Choose font for {role}";

        IEnumerable<string> families = Fonts.SystemFontFamilies.Select(family => family.Source);
        if (!string.IsNullOrWhiteSpace(currentFamily))
        {
            families = families.Append(currentFamily);
        }

        _choices.AddRange(families.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .Select(name => new FontChoice(name, name)));
        FontList.ItemsSource = _choices;
        FontList.SelectedItem = _choices.Find(choice =>
            string.Equals(choice.FamilyName, currentFamily, StringComparison.OrdinalIgnoreCase)) ?? _choices[0];
        Loaded += (_, _) =>
        {
            FontList.ScrollIntoView(FontList.SelectedItem);
            SearchBox.Focus();
        };
    }

    internal string? SelectedFamilyName => (FontList.SelectedItem as FontChoice)?.FamilyName;

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string query = SearchBox.Text.Trim();
        FontChoice? previous = FontList.SelectedItem as FontChoice;
        List<FontChoice> matches = _choices
            .Where(choice => choice.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        FontList.ItemsSource = matches;
        NoResults.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FontList.SelectedItem = previous is not null && matches.Contains(previous)
            ? previous
            : matches.FirstOrDefault();
        if (FontList.SelectedItem is FontChoice selected)
        {
            FontList.ScrollIntoView(selected);
        }
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && FontList.SelectedItem is FontChoice selected)
        {
            FontList.ScrollIntoView(selected);
            FontList.UpdateLayout();
            if (FontList.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem item)
            {
                item.Focus();
                e.Handled = true;
            }
        }
    }

    private void FontList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        FontChoice? selected = FontList.SelectedItem as FontChoice;
        ApplyButton.IsEnabled = selected is not null;
        PreviewText.Text = selected is null ? string.Empty : _sample;
        if (selected is not null)
        {
            PreviewText.FontFamily = FontSettings.Resolve(selected.FamilyName, _defaultFamily);
        }
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
