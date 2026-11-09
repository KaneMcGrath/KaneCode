using System.Windows.Media;

namespace KaneCode.Controls.ColorPicking;

/// <summary>HSV conversion independent of the picker UI. Hue is in degrees; saturation/value are 0?1.</summary>
public static class HsvColor
{
    public static Color ToColor(double hue, double saturation, double value, byte alpha = 255)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);
        double chroma = value * saturation;
        double secondary = chroma * (1 - Math.Abs(hue / 60 % 2 - 1));
        double offset = value - chroma;
        (double red, double green, double blue) = hue switch
        {
            < 60 => (chroma, secondary, 0d), < 120 => (secondary, chroma, 0d),
            < 180 => (0d, chroma, secondary), < 240 => (0d, secondary, chroma),
            < 300 => (secondary, 0d, chroma), _ => (chroma, 0d, secondary)
        };
        return Color.FromArgb(alpha, (byte)Math.Round((red + offset) * 255),
            (byte)Math.Round((green + offset) * 255), (byte)Math.Round((blue + offset) * 255));
    }

    public static (double Hue, double Saturation, double Value) FromColor(Color color)
    {
        double red = color.R / 255d, green = color.G / 255d, blue = color.B / 255d;
        double maximum = Math.Max(red, Math.Max(green, blue));
        double minimum = Math.Min(red, Math.Min(green, blue));
        double delta = maximum - minimum;
        double hue = delta == 0 ? 0 : maximum == red ? 60 * ((green - blue) / delta % 6)
            : maximum == green ? 60 * ((blue - red) / delta + 2) : 60 * ((red - green) / delta + 4);
        return ((hue + 360) % 360, maximum == 0 ? 0 : delta / maximum, maximum);
    }
}
