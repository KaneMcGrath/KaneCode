using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KaneCode.Controls.ColorPicking;

/// <summary>A standalone WPF picker. Bind SelectedColor two-way; the host owns history and commit/cancel behavior.</summary>
public partial class ColorPicker : UserControl
{
    public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(
        nameof(SelectedColor), typeof(Color), typeof(ColorPicker),
        new FrameworkPropertyMetadata(Colors.Red, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, ColorChanged));
    public static readonly DependencyProperty PreviousColorProperty = DependencyProperty.Register(
        nameof(PreviousColor), typeof(Color), typeof(ColorPicker), new PropertyMetadata(Colors.Red, ColorChanged));
    public static readonly DependencyProperty RecentColorsProperty = DependencyProperty.Register(
        nameof(RecentColors), typeof(IEnumerable<Color>), typeof(ColorPicker), new PropertyMetadata(null, HistoryChanged));
    private static readonly DependencyPropertyKey IsHexValidPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsHexValid), typeof(bool), typeof(ColorPicker), new PropertyMetadata(true));
    public static readonly DependencyProperty IsHexValidProperty = IsHexValidPropertyKey.DependencyProperty;

    public Color SelectedColor { get => (Color)GetValue(SelectedColorProperty); set => SetValue(SelectedColorProperty, value); }
    public Color PreviousColor { get => (Color)GetValue(PreviousColorProperty); set => SetValue(PreviousColorProperty, value); }
    public IEnumerable<Color>? RecentColors { get => (IEnumerable<Color>?)GetValue(RecentColorsProperty); set => SetValue(RecentColorsProperty, value); }
    public bool IsHexValid => (bool)GetValue(IsHexValidProperty);

    private bool _ready;
    private bool _syncing;
    private bool _fromHsv;
    private double _hue;
    private double _saturation;
    private double _value;

    public ColorPicker()
    {
        InitializeComponent();
        _ready = true;
        Synchronize();
    }

    private static void ColorChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        ColorPicker picker = (ColorPicker)sender;
        if (picker._ready) picker.Synchronize();
    }

    private static void HistoryChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        ColorPicker picker = (ColorPicker)sender;
        if (picker._ready) picker.History.ItemsSource = picker.RecentColors;
    }

    private void Synchronize()
    {
        _syncing = true;
        try
        {
            Color color = SelectedColor;
            if (!_fromHsv)
            {
                (double hue, double saturation, double value) = HsvColor.FromColor(color);
                // Achromatic colors retain the last hue so black/white edits do not reset the hue bar.
                if (saturation > 0) _hue = hue;
                _saturation = saturation;
                _value = value;
            }
            Hue.Value = _hue;
            Red.Value = color.R;
            Green.Value = color.G;
            Blue.Value = color.B;
            Alpha.Value = color.A;
            Hex.Text = color.ToString();
            SetValue(IsHexValidPropertyKey, true);
            HexError.Visibility = Visibility.Collapsed;
            Previous.Background = new SolidColorBrush(PreviousColor);
            Current.Background = new SolidColorBrush(color);
            HueBackground.Background = new SolidColorBrush(HsvColor.ToColor(_hue, 1, 1));
            PositionMarker();
        }
        finally { _syncing = false; }
    }

    private void PositionMarker()
    {
        Canvas.SetLeft(SvMarker, _saturation * SvArea.ActualWidth - 7);
        Canvas.SetTop(SvMarker, (1 - _value) * SvArea.ActualHeight - 7);
    }

    private void SetHsvColor()
    {
        _fromHsv = true;
        try
        {
            SetCurrentValue(SelectedColorProperty, HsvColor.ToColor(_hue, _saturation, _value, SelectedColor.A));
            Synchronize();
        }
        finally { _fromHsv = false; }
    }

    private void HueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _syncing) return;
        _hue = Hue.Value;
        SetHsvColor();
    }

    private void SetHueFromPointer(MouseEventArgs e)
    {
        if (HueArea.ActualHeight <= 0) return;
        double hue = Math.Clamp(e.GetPosition(HueArea).Y / HueArea.ActualHeight, 0, 1) * 360;
        Hue.SetCurrentValue(Slider.ValueProperty, hue);
    }

    private void HueDown(object sender, MouseButtonEventArgs e)
    {
        HueArea.Focus();
        HueArea.CaptureMouse();
        SetHueFromPointer(e);
        e.Handled = true;
    }

    private void HueMove(object sender, MouseEventArgs e)
    {
        if (HueArea.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
        {
            SetHueFromPointer(e);
            e.Handled = true;
        }
    }

    private void HueUp(object sender, MouseButtonEventArgs e)
    {
        if (!HueArea.IsMouseCaptured) return;
        SetHueFromPointer(e);
        HueArea.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void HueKeyDown(object sender, KeyEventArgs e)
    {
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        double hue;
        switch (e.Key)
        {
            case Key.Up: hue = Hue.Value - step; break;
            case Key.Down: hue = Hue.Value + step; break;
            case Key.Home: hue = 0; break;
            case Key.End: hue = 360; break;
            default: return;
        }
        Hue.SetCurrentValue(Slider.ValueProperty, Math.Clamp(hue, 0, 360));
        e.Handled = true;
    }

    private void CommitChannelInput(TextBox input)
    {
        if (input.Tag is not string name || FindName(name) is not Slider slider) return;
        if (int.TryParse(input.Text, out int value))
            slider.SetCurrentValue(Slider.ValueProperty, (double)Math.Clamp(value, 0, 255));
        // Normalize clamped values and restore the last value for incomplete/invalid text.
        input.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
    }

    private void ChannelInputLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox input) CommitChannelInput(input);
    }

    private void ChannelInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox input) return;
        CommitChannelInput(input);
        input.SelectAll();
        e.Handled = true;
    }

    private void SetSv(Point position)
    {
        if (SvArea.ActualWidth <= 0 || SvArea.ActualHeight <= 0) return;
        _saturation = Math.Clamp(position.X / SvArea.ActualWidth, 0, 1);
        _value = 1 - Math.Clamp(position.Y / SvArea.ActualHeight, 0, 1);
        SetHsvColor();
    }

    private void SvDown(object sender, MouseButtonEventArgs e)
    {
        SvArea.Focus();
        SvArea.CaptureMouse();
        SetSv(e.GetPosition(SvArea));
        e.Handled = true;
    }

    private void SvMove(object sender, MouseEventArgs e)
    {
        if (SvArea.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) SetSv(e.GetPosition(SvArea));
    }

    private void SvUp(object sender, MouseButtonEventArgs e)
    {
        if (SvArea.IsMouseCaptured) SvArea.ReleaseMouseCapture();
    }

    private void SvSizeChanged(object sender, SizeChangedEventArgs e) { if (_ready) PositionMarker(); }

    private void SvKeyDown(object sender, KeyEventArgs e)
    {
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 0.01;
        switch (e.Key)
        {
            case Key.Left: _saturation -= step; break;
            case Key.Right: _saturation += step; break;
            case Key.Up: _value += step; break;
            case Key.Down: _value -= step; break;
            default: return;
        }
        _saturation = Math.Clamp(_saturation, 0, 1);
        _value = Math.Clamp(_value, 0, 1);
        SetHsvColor();
        e.Handled = true;
    }

    private void RgbChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _syncing) return;
        SetCurrentValue(SelectedColorProperty, Color.FromArgb((byte)Alpha.Value, (byte)Red.Value, (byte)Green.Value, (byte)Blue.Value));
    }

    private void HexChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _syncing) return;
        string text = Hex.Text.Trim();
        bool valid = (text.Length == 7 || text.Length == 9) && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit);
        SetValue(IsHexValidPropertyKey, valid);
        HexError.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        if (valid) SetCurrentValue(SelectedColorProperty, (Color)ColorConverter.ConvertFromString(text));
    }

    private void Previous_Click(object sender, RoutedEventArgs e)
    {
        SetCurrentValue(SelectedColorProperty, PreviousColor);
        Synchronize();
    }

    private void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Color color })
        {
            SetCurrentValue(SelectedColorProperty, color);
            Synchronize();
        }
    }
}
