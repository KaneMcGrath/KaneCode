using KaneCode.Controls;
using KaneCode.Services;
using KaneCode.Services.Ai;

using KaneCode.Theming;
using KaneCode.ViewModels;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KaneCode;

/// <summary>
/// Embedded settings view with categorized settings pages.
/// </summary>
public partial class OptionsView : UserControl
{
    internal const string ProviderSettingsCategoryName = "Provider Settings";
    internal const string AiSettingsCategoryName = "AI Settings";

    private const string TextPreview = "Sphinx of black quartz, judge my vow.\n\nABCDEFGHIJKLMNOPQRSTUVWXYZ\nabcdefghijklmnopqrstuvwxyz\n0123456789  !? @ # % &";
    private const string CodePreview = "string name = \"KaneCode\";\nif (name.Length > 0)\n{\n    Console.WriteLine(name);\n}";

    private bool _isInitializing = true;
    private FontSettings _fonts = new();
    private readonly HotkeySettingsViewModel _hotkeyViewModel = new();
    private readonly AiSettingsViewModel _aiSettingsViewModel = new();
    private readonly string? _initialCategory;
    private readonly ThemeManager _themeManager;
    private readonly ObservableCollection<string> _autoContextRules = [];

    public OptionsView(ThemeManager themeManager, string? initialCategory = null)
    {
        _themeManager = themeManager;
        _initialCategory = initialCategory;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event EventHandler? CloseRequested;

    private void BackToEditor_Click(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Save the updated default project folder
        string? newFolder = DefaultProjectFolderTextBox?.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(newFolder))
        {
            GeneralSettingsManager.SaveDefaultProjectFolder(newFolder);
        }

        // Save the selected theme
        string selectedThemeName = _themeManager.CurrentTheme.DisplayName;
        GeneralSettingsManager.SaveThemeName(selectedThemeName);

        // Save auto-context rules
        AutoContextSettingsManager.Save(_autoContextRules);

        // Save ticket system settings


        // Save AI provider settings (the view model auto-saves on every change,
        // but this ensures any deferred or missed saves are flushed on close).
        _aiSettingsViewModel.Save();

        // Dispose the view model to stop the debounce timer
        _aiSettingsViewModel.Dispose();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isInitializing)
        {
            return;
        }

        // Set the theme combo to match the current theme
        ThemesEditor.Initialize(_themeManager);
        ThemesEditor.ThemeSaved += () => ThemeComboBox.SelectedItem = _themeManager.CurrentTheme;
        ThemeComboBox.ItemsSource = _themeManager.AvailableThemes;
        ThemeComboBox.SelectedItem = _themeManager.CurrentTheme;
        ThemesEditor.SelectTheme(_themeManager.CurrentTheme);
        _fonts = GeneralSettingsManager.LoadFonts();
        UpdateFontButtons();

        // Bind the hotkeys page to its view model
        HotkeysPageBorder.DataContext = _hotkeyViewModel;

        // Bind the AI providers page to its view model
        AiProvidersPageBorder.DataContext = _aiSettingsViewModel;
        _aiSettingsViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AiSettingsViewModel.SelectedEntry))
            {
                AiDetailPanel.IsEnabled = _aiSettingsViewModel.SelectedEntry is not null;
                SyncApiKeyBox();
            }
        };

        // Initialize the default project folder field
        DefaultProjectFolderTextBox.Text = GeneralSettingsManager.LoadDefaultProjectFolder();

        // Load auto-context rules
        foreach (string rule in AutoContextSettingsManager.Load())
        {
            _autoContextRules.Add(rule);
        }
        AutoContextRulesList.ItemsSource = _autoContextRules;

        // Load ticket system settings

        _isInitializing = false;

        if (!string.IsNullOrWhiteSpace(_initialCategory))
        {
            SelectCategory(_initialCategory);
        }
    }

    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Guard against calls during InitializeComponent before elements are initialized
        if (_isInitializing || CategoryList.SelectedItem is not ListBoxItem item)
        {
            return;
        }

        var category = item.Content?.ToString();

        // Hide all pages
        GeneralPageBorder.Visibility = Visibility.Collapsed;
        AppearancePageBorder.Visibility = Visibility.Collapsed;
        ThemePageBorder.Visibility = Visibility.Collapsed;
        HotkeysPageBorder.Visibility = Visibility.Collapsed;
        AiProvidersPageBorder.Visibility = Visibility.Collapsed;
        AiSettingsPageBorder.Visibility = Visibility.Collapsed;

        // Show selected page
        switch (category)
        {
            case "General":
                GeneralPageBorder.Visibility = Visibility.Visible;
                break;
            case "Appearance":
                AppearancePageBorder.Visibility = Visibility.Visible;
                break;
            case "Theme":
                ThemePageBorder.Visibility = Visibility.Visible;
                break;
            case "Hotkeys":
                HotkeysPageBorder.Visibility = Visibility.Visible;
                break;
            case ProviderSettingsCategoryName:
                AiProvidersPageBorder.Visibility = Visibility.Visible;
                break;
            case AiSettingsCategoryName:
                AiSettingsPageBorder.Visibility = Visibility.Visible;
                break;

        }
    }

    private void SelectCategory(string categoryName)
    {
        var item = CategoryList.Items
            .OfType<ListBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Content?.ToString(), categoryName, StringComparison.Ordinal));

        if (item is not null)
        {
            CategoryList.SelectedItem = item;
        }
    }

    private void AddAutoContextRuleButton_Click(object sender, RoutedEventArgs e)
    {
        string rule = AutoContextRuleInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(rule))
        {
            return;
        }

        if (!_autoContextRules.Contains(rule))
        {
            _autoContextRules.Add(rule);
        }

        AutoContextRuleInput.Clear();
        AutoContextRuleInput.Focus();
    }

    private void RemoveAutoContextRuleButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedRules = AutoContextRulesList.SelectedItems.OfType<string>().ToList();
        foreach (string rule in selectedRules)
        {
            _autoContextRules.Remove(rule);
        }
    }

    private void AutoContextRuleInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddAutoContextRuleButton_Click(sender, e);
            e.Handled = true;
        }
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        ThemeOption? theme = ThemeComboBox.SelectedItem as ThemeOption;

        if (theme is not null)
        {
            _themeManager.CurrentTheme = theme;
            ThemesEditor.SelectTheme(theme);
        }
    }

    private void UpdateFontButtons()
    {
        CodeEditorFontButton.Content = FormatFontButton(_fonts.CodeEditor);
        ApplicationFontButton.Content = FormatFontButton(_fonts.Application);
        AiChatFontButton.Content = FormatFontButton(_fonts.AiChat);
        PromptFontButton.Content = FormatFontButton(_fonts.Prompt);
    }

    private static string FormatFontButton(string? familyName) =>
        $"{(string.IsNullOrWhiteSpace(familyName) ? "Default" : familyName)}…";

    private void FontButton_Click(object sender, RoutedEventArgs e)
    {
        FontSettings updated = ((Button)sender).Name switch
        {
            nameof(CodeEditorFontButton) => _fonts with
            {
                CodeEditor = PickFont("Code Editor", _fonts.CodeEditor, FontSettings.DefaultCodeEditorFont, CodePreview)
            },
            nameof(ApplicationFontButton) => _fonts with
            {
                Application = PickFont("Application", _fonts.Application, FontSettings.DefaultApplicationFont)
            },
            nameof(AiChatFontButton) => _fonts with
            {
                AiChat = PickFont("AI Chat", _fonts.AiChat, FontSettings.DefaultAiChatFont)
            },
            nameof(PromptFontButton) => _fonts with
            {
                Prompt = PickFont("Prompt Area", _fonts.Prompt, FontSettings.DefaultPromptFont)
            },
            _ => _fonts
        };

        if (updated == _fonts)
        {
            return;
        }

        _fonts = updated;
        _fonts.Apply(Application.Current.Resources);
        GeneralSettingsManager.SaveFonts(_fonts);
        UpdateFontButtons();
    }

    private string? PickFont(string role, string? familyName, string defaultFamily, string sample = TextPreview)
    {
        FontPickerDialog dialog = new(role, familyName, defaultFamily, sample)
        {
            Owner = Window.GetWindow(this)
        };
        return dialog.ShowDialog() == true ? dialog.SelectedFamilyName : familyName;
    }

    private void AssignKey_Click(object sender, RoutedEventArgs e)
    {
        _hotkeyViewModel.StartRecording();
        UpdateRecordingIndicator();
        HotkeyListView.Focus();
    }

    private void HotkeyList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _hotkeyViewModel.StartRecording();
        UpdateRecordingIndicator();
    }

    private void HotkeyList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_hotkeyViewModel.IsRecording)
        {
            return;
        }

        // Prevent default list view key handling while recording
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;

        if (_hotkeyViewModel.ApplyRecordedGesture(key, modifiers))
        {
            UpdateRecordingIndicator();
        }
    }

    private void UpdateRecordingIndicator()
    {
        RecordingIndicator.Visibility = _hotkeyViewModel.IsRecording
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_aiSettingsViewModel.SelectedEntry is { } entry)
        {
            entry.ApiKey = ApiKeyBox.Password;
        }
    }

    /// <summary>
    /// Pushes the stored API key into the PasswordBox when selection changes.
    /// PasswordBox.Password is not a dependency property, so this is done in code-behind.
    /// </summary>
    private void SyncApiKeyBox()
    {
        ApiKeyBox.Password = _aiSettingsViewModel.SelectedEntry?.ApiKey ?? string.Empty;
    }

    private void BrowseDefaultFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var folderDialog = new OpenFolderDialog
        {
            Title = "Select Default Project Location",
            InitialDirectory = DefaultProjectFolderTextBox.Text
        };

        if (folderDialog.ShowDialog() == true)
        {
            DefaultProjectFolderTextBox.Text = folderDialog.FolderName;
        }
    }
}
