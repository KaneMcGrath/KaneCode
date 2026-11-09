using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KaneCode.Controls;
using KaneCode.Theming;

namespace KaneCode.Tests.Theming;

public sealed class ThemeColorCatalogTests
{
    [Fact]
    public void GroupsCoverEveryRoleOnceAndRemainSimilarInEveryPreset() => RunSta(() =>
    {
        ThemeResources[] presets = new[] { "Dark", "Light", "Blue" }
            .Select(name => new ThemeResources(new ThemeOption(name, name))).ToArray();
        IReadOnlyList<IReadOnlyList<string>> groups = ThemeColorCatalog.BuildGroups(presets);
        string[] members = groups.SelectMany(group => group).OrderBy(key => key, StringComparer.Ordinal).ToArray();
        Assert.Equal(presets[0].ColorRoles.Select(role => role.Key).OrderBy(key => key, StringComparer.Ordinal), members);
        Assert.Contains(groups, group => group.Count > 10);
        Assert.Equal(groups.Select(group => string.Join("|", group)),
            ThemeColorCatalog.BuildGroups(presets).Select(group => string.Join("|", group)));
        foreach (IReadOnlyList<string> group in groups)
        foreach (ThemeResources preset in presets)
        foreach (string first in group)
        foreach (string second in group)
            Assert.True(ThemeColorCatalog.Similar(preset.GetColor(first), preset.GetColor(second)), $"{first}, {second}");
        Assert.False(ThemeColorCatalog.Similar(Colors.Transparent, Colors.White));
    });

    [Theory]
    [InlineData("selection editor", true)]
    [InlineData("EditorSelectionBackground", true)]
    [InlineData("surface", true)]
    [InlineData("#123456", true)]
    [InlineData("18 52 86", true)]
    [InlineData("EDITOR background", true)]
    [InlineData("editor missing", false)]
    public void SearchFindsNamesCategoriesAndColorValues(string query, bool expected)
    {
        ThemeColorEntry entry = new ThemeColorEntry(new ThemeColorRole("EditorSelectionBackground", "Editor", false),
            Color.FromRgb(18, 52, 86), Colors.Black);
        Assert.Equal(expected, entry.Matches(query));
    }

    [Fact]
    public void GroupEditsIncludeHiddenMembersAndNotifyBothViews() => RunSta(() =>
    {
        ThemeColorEntry editor = new ThemeColorEntry(new ThemeColorRole("EditorBackground", "Editor", false), Colors.Black, Colors.Black);
        ThemeColorEntry panel = new ThemeColorEntry(new ThemeColorRole("PanelBackground", "Interface", false), Colors.Gray, Colors.Gray);
        ThemeColorGroup group = new ThemeColorGroup(new[] { editor, panel });
        group.Filter("editor");
        Assert.Equal(1, group.Children.Count);
        Assert.Equal("Mixed values", group.ValueSummary);
        int notifications = 0;
        group.PropertyChanged += (sender, args) => notifications++;
        group.Apply(Colors.Coral);
        Assert.Equal(Colors.Coral.ToString(), editor.Value);
        Assert.Equal(editor.Value, panel.Value);
        Assert.Equal(editor.Value, group.ValueSummary);
        Assert.True(notifications > 0);
        editor.Value = "#invalid";
        Assert.NotEmpty(editor.Error);
        Assert.Equal("Invalid value", group.ValueSummary);
        Assert.Equal(Colors.Coral, ((SolidColorBrush)editor.Swatch).Color);
    });

    [Fact]
    public void MaterializedEditsPreserveUneditedAliasesWhenReloaded() => RunSta(() =>
    {
        foreach (string name in new[] { "Dark", "Light", "Blue" })
        {
            ThemeResources original = new ThemeResources(new ThemeOption(name, name));
            Dictionary<string, string> values = original.ColorRoles.ToDictionary(role => role.Key,
                role => original.GetColor(role.Key).ToString());
            values["AColour.Tone6.Background.Static"] = Colors.Coral.ToString();
            ThemeResources reloaded = new ThemeResources(new ThemeOption("Edited", name, values, false));
            foreach (ThemeColorRole role in original.ColorRoles)
                Assert.Equal((Color)ColorConverter.ConvertFromString(values[role.Key]), reloaded.GetColor(role.Key));
        }
    });

    [Fact]
    public void EditorLoadsBothTabsAndSearchExpandsMatchingGroups() => RunSta(() =>
    {
        Application application = new Application();
        application.Resources.MergedDictionaries.Add(new ThemeResources());
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/KaneCode;component/Themes/ControlStyles.xaml", UriKind.Relative)
        });
        ThemeEditor editor = new ThemeEditor();
        editor.SelectTheme(new ThemeOption("Dark", "Dark"));
        ListBox colors = (ListBox)editor.FindName("ColorList");
        TreeView groups = (TreeView)editor.FindName("GroupTree");
        TextBox search = (TextBox)editor.FindName("ColorSearch");
        int total = colors.Items.Count;
        Assert.True(total > 100);
        search.Text = "editor selection";
        Assert.InRange(colors.Items.Count, 1, total - 1);
        Assert.All(groups.Items.Cast<ThemeColorGroup>().Where(group => group.Children.Count > 0), group => Assert.True(group.IsExpanded));
        search.Text = "no such theme role exists";
        Assert.Empty(colors.Items.Cast<ThemeColorEntry>());
        search.Clear();
        Assert.Equal(total, colors.Items.Count);
        Assert.All(groups.Items.Cast<ThemeColorGroup>(), group => Assert.False(group.IsExpanded));
        editor.Measure(new Size(1100, 800));
        editor.Arrange(new Rect(0, 0, 1100, 800));
        editor.UpdateLayout();
        TabControl tabs = (TabControl)((TabItem)colors.Parent).Parent;
        tabs.SelectedIndex = 1;
        search.Text = "editor selection";
        editor.UpdateLayout();
    });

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
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Theme editor test timed out.");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
