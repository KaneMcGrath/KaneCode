using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace KaneCode.Theming;

/// <summary>Live brushes for code-created UI. References remain valid across palette replacement.</summary>
public static class ThemeBrushes
{
    private static readonly ConditionalWeakTable<Dispatcher, Dictionary<string, ColorSource>> Sources = new();

    public static Brush Get(string key)
    {
        Application? application = Application.Current;
        if (application is null) return Brushes.Gray;
        application.Dispatcher.VerifyAccess();
        Dictionary<string, ColorSource> sources = Sources.GetOrCreateValue(application.Dispatcher);
        if (!sources.TryGetValue(key, out ColorSource? source))
        {
            source = new ColorSource(key);
            sources.Add(key, source);
        }
        return source.Brush;
    }

    internal static void Refresh()
    {
        if (Application.Current is not Application application) return;
        if (Sources.TryGetValue(application.Dispatcher, out Dictionary<string, ColorSource>? sources))
            foreach (ColorSource source in sources.Values) source.Refresh();
    }

    private sealed class ColorSource : INotifyPropertyChanged
    {
        private readonly string _key;
        public Color Color { get; private set; }
        public SolidColorBrush Brush { get; } = new SolidColorBrush();
        public event PropertyChangedEventHandler? PropertyChanged;

        public ColorSource(string key)
        {
            _key = key;
            Refresh();
            // A binding also prevents consumers from freezing a brush that must remain live.
            BindingOperations.SetBinding(Brush, SolidColorBrush.ColorProperty,
                new Binding(nameof(Color)) { Source = this, Mode = BindingMode.OneWay });
        }

        public void Refresh()
        {
            Color = Application.Current.TryFindResource(_key) is SolidColorBrush brush ? brush.Color : Colors.Gray;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Color)));
        }
    }
}
