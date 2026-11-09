using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;

namespace KaneCode.Controls;

/// <summary>Theme editor host; history contains accepted colors only and lasts for the application session.</summary>
public partial class ThemeColorPicker : Window
{
    private static readonly ObservableCollection<Color> RecentColors = new ObservableCollection<Color>();
    public Color SelectedColor => Picker.SelectedColor;

    public ThemeColorPicker(Color initialColor)
    {
        InitializeComponent();
        Picker.PreviousColor = initialColor;
        Picker.SelectedColor = initialColor;
        Picker.RecentColors = RecentColors;
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (!Picker.IsHexValid) return;
        RecentColors.Remove(SelectedColor);
        RecentColors.Insert(0, SelectedColor);
        while (RecentColors.Count > 20) RecentColors.RemoveAt(RecentColors.Count - 1);
        DialogResult = true;
    }
}
