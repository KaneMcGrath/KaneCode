using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace KaneCode.Theming;

/// <summary>Owns theme selection and atomically replaces the complete app/docking palette.</summary>
public sealed class ThemeManager : INotifyPropertyChanged
{
    private ThemeOption _currentTheme;
    public ThemeManager()
    {
        AvailableThemes = new ObservableCollection<ThemeOption>
        {
            new ThemeOption("Dark", "Dark"),
            new ThemeOption("Light", "Light"),
            new ThemeOption("Blue", "Blue")
        };
        _currentTheme = AvailableThemes[0];
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? ThemeChanged;
    public ObservableCollection<ThemeOption> AvailableThemes { get; }

    public ThemeOption CurrentTheme
    {
        get => _currentTheme;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_currentTheme == value) return;
            Application.Current.Dispatcher.VerifyAccess();
            // Build and validate before changing any visible state. Invalid previews leave the active theme intact.
            ThemeResources replacement = new ThemeResources(value);
            Collection<ResourceDictionary> dictionaries = Application.Current.Resources.MergedDictionaries;
            ThemeResources? previous = dictionaries.OfType<ThemeResources>().SingleOrDefault();
            if (previous is null)
                throw new InvalidOperationException("The application theme resource slot is missing.");
            dictionaries[dictionaries.IndexOf(previous)] = replacement;
            ThemeBrushes.Refresh();
            _currentTheme = value;
            OnPropertyChanged();
            ThemeChanged?.Invoke();
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
