using KaneCode.Theming;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;

namespace KaneCode.Tests.Theming;

public sealed class ThemeResourcesTests
{
    [Fact]
    public void EveryPaletteContainsTheSameEditableRolesAndDockMenuResources() => RunSta(() =>
    {
        string[]? expected = null;
        foreach (string name in new[] { "Dark", "Light", "Blue" })
        {
            ThemeResources palette = new ThemeResources(new ThemeOption(name, name));
            string[] keys = palette.ColorRoles.Select(role => role.Key).OrderBy(key => key, StringComparer.Ordinal).ToArray();
            if (expected is not null) Assert.Equal(expected, keys);
            expected = keys;
            foreach (ThemeColorRole role in palette.ColorRoles)
                _ = palette.GetColor(role.Key);
            Assert.Contains("TextBox.Selection", keys);
            Assert.Contains("Dock.MenuBackgroundKey", keys);
            foreach (System.Reflection.FieldInfo field in typeof(AvalonDock.Themes.VS2013.Themes.Menu.MenuKeys)
                .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                Assert.NotNull(palette[field.GetValue(null)!]);
        }
    });

    [Fact]
    public void ControlAliasesResolveFromTheirOwnPaletteAndHonorBothKindsOfOverrides() => RunSta(() =>
    {
        foreach (string name in new[] { "Dark", "Light", "Blue", "Dark", "Blue" })
        {
            ThemeResources palette = new ThemeResources(new ThemeOption(name, name));
            Assert.Equal((Color)palette["AColour.Tone6.Background.Static"], BrushColor(palette, "DataGrid.HeaderItem.Static.Background"));
            Assert.Equal(BrushColor(palette, "EditorSelectionBackground"), BrushColor(palette, "TextBox.Selection"));
            Assert.Equal(BrushColor(palette, "MenuPopupBackground"), BrushColor(palette, "Popup.Static.Background"));
        }
        ThemeResources custom = new ThemeResources(new ThemeOption("Custom", "Blue", new Dictionary<string, string>
        {
            ["AColour.Tone6.Background.Static"] = "#123456",
            ["TextBox.Selection"] = "#ABCDEF"
        }));
        Assert.Equal(Color.FromRgb(0x12, 0x34, 0x56), BrushColor(custom, "DataGrid.HeaderItem.Static.Background"));
        Assert.Equal(Color.FromRgb(0xAB, 0xCD, 0xEF), BrushColor(custom, "TextBox.Selection"));
    });

    [Fact]
    public void SelectedAndDiffTextHaveReadableContrastInEveryPalette() => RunSta(() =>
    {
        foreach (string name in new[] { "Dark", "Light", "Blue" })
        {
            ThemeResources palette = new ThemeResources(new ThemeOption(name, name));
            foreach ((string foreground, string background) in new[]
            {
                ("TreeViewItemSelectedForeground", "TreeViewItemSelectedBackground"),
                ("ErrorListForeground", "ErrorListSelectedBackground"),
                ("EditorSelectionForeground", "EditorSelectionBackground"),
                ("EditorForeground", "DiffAddedBackground"),
                ("EditorForeground", "DiffDeletedBackground"),
                ("EditorForeground", "DiffModifiedBackground"),
                ("AccentForeground", "ControlSelectionBackground"),
                ("ImageOverlayForeground", "ImageOverlayBackground")
            })
            {
                double light = Luminance(BrushColor(palette, foreground));
                double dark = Luminance(BrushColor(palette, background));
                double contrast = (Math.Max(light, dark) + 0.05) / (Math.Min(light, dark) + 0.05);
                Assert.True(contrast >= 4.5, $"{name}: {foreground} on {background} has contrast {contrast:F2}");
            }
        }
    });

    [Fact]
    public void UnknownKeysAndNonColorOverridesAreRejected() => RunSta(() =>
    {
        Assert.Throws<ArgumentException>(() => new ThemeResources(new ThemeOption("Bad", "Light",
            new Dictionary<string, string> { ["Missing"] = "#FFFFFF" })));
        Assert.Throws<ArgumentException>(() => new ThemeResources(new ThemeOption("Bad", "Light",
            new Dictionary<string, string> { ["MenuItem.TopLevelItem.Static.BorderThickness"] = "#FFFFFF" })));
        Assert.Throws<ArgumentException>(() => new ThemeResources(new ThemeOption("Bad", "Light",
            new Dictionary<string, string> { ["EditorBackground"] = "{DynamicResource ControlBackground}" })));
    });

    private static Color BrushColor(ResourceDictionary palette, string key) => ((SolidColorBrush)palette[key]).Color;
    private static double Luminance(Color color)
    {
        double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        Thread thread = new Thread(() =>
        {
            try
            {
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
                action();
            }
            catch (Exception exception) { error = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Theme test timed out.");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
