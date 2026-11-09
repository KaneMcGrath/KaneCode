using KaneCode.Controls.ColorPicking;
using System.Runtime.ExceptionServices;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KaneCode.Tests.Theming;

public sealed class ColorPickerTests
{
    [Theory]
    [InlineData(255, 0, 0)]
    [InlineData(30, 210, 140)]
    [InlineData(50, 50, 50)]
    [InlineData(0, 0, 0)]
    [InlineData(255, 255, 255)]
    public void HsvRoundTripPreservesRgbAndAlpha(byte red, byte green, byte blue)
    {
        Color original = Color.FromArgb(71, red, green, blue);
        (double hue, double saturation, double value) = HsvColor.FromColor(original);
        Assert.Equal(original, HsvColor.ToColor(hue, saturation, value, original.A));
    }

    [Fact]
    public void HueWrapsAt360AndPrimaryColorsAreCorrect()
    {
        Assert.Equal(Colors.Red, HsvColor.ToColor(360, 1, 1));
        Assert.Equal(Colors.Lime, HsvColor.ToColor(120, 1, 1));
        Assert.Equal(Colors.Blue, HsvColor.ToColor(240, 1, 1));
    }

    [Fact]
    public void HexAndSlidersStaySynchronizedAndInvalidHexPreservesSelection() => RunSta(() =>
    {
        ColorPicker picker = new ColorPicker();
        TextBox hex = (TextBox)picker.FindName("Hex");
        Slider red = (Slider)picker.FindName("Red");
        hex.Text = "#80335577";
        Assert.Equal(Color.FromArgb(128, 51, 85, 119), picker.SelectedColor);
        Assert.Equal(51, red.Value);
        hex.Text = "#invalid";
        Assert.False(picker.IsHexValid);
        Assert.Equal(Color.FromArgb(128, 51, 85, 119), picker.SelectedColor);
        red.Value = 200;
        Assert.True(picker.IsHexValid);
        Assert.Equal("#80C85577", hex.Text);
        Slider hue = (Slider)picker.FindName("Hue");
        Assert.True(hue.ApplyTemplate());
    });

    [Fact]
    public void HueSelectedWhileBlackIsRetained() => RunSta(() =>
    {
        ColorPicker picker = new ColorPicker { SelectedColor = Colors.Black };
        ((Slider)picker.FindName("Hue")).Value = 120;
        Assert.Equal(120, ((Slider)picker.FindName("Hue")).Value);
        Assert.Equal(Colors.Black, picker.SelectedColor);
    });

    [Fact]
    public void ChannelTextCommitsClampsAndRestoresInvalidInput() => RunSta(() =>
    {
        ColorPicker picker = new ColorPicker();
        TextBox input = (TextBox)picker.FindName("RedInput");
        void Commit(string text)
        {
            input.SetCurrentValue(TextBox.TextProperty, text);
            input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, input, null)
            { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        }
        Commit("123");
        Assert.Equal(123, picker.SelectedColor.R);
        Assert.Equal("123", input.Text);
        Commit("999");
        Assert.Equal(255, picker.SelectedColor.R);
        Assert.Equal("255", input.Text);
        Commit("-10");
        Assert.Equal(0, picker.SelectedColor.R);
        Commit("invalid");
        Assert.Equal(0, picker.SelectedColor.R);
        Assert.Equal("0", input.Text);
    });

    private static void RunSta(Action action)
    {
        Exception? error = null;
        Thread thread = new Thread(() => { try { action(); } catch (Exception exception) { error = exception; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}

