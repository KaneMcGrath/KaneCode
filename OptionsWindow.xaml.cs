using KaneCode.Services;
using KaneCode.Services.Ai;
using KaneCode.Services.Tickets;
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
/// Options dialog with categorized settings pages (General, Appearance, Hotkeys, Provider Settings, AI Settings).
/// </summary>
public partial class OptionsWindow : Window
{
    internal const string ProviderSettingsCategoryName = "Provider Settings";
    internal const string AiSettingsCategoryName = "AI Settings";

    private bool _isInitializing = true;
    private readonly HotkeySettingsViewModel _hotkeyViewModel = new();
    private readonly AiSettingsViewModel _aiSettingsViewModel = new();
    private readonly string? _initialCategory;
    private readonly ThemeManager _themeManager;
    private readonly ObservableCollection<string> _autoContextRules = [];

    public OptionsWindow(ThemeManager themeManager, string? initialCategory = null)
    {
        _themeManager = themeManager;
        _initialCategory = initialCategory;
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        // Save the updated default project folder
        var newFolder = DefaultProjectFolderTextBox?.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(newFolder))
        {
            GeneralSettingsManager.SaveDefaultProjectFolder(newFolder);
        }

        // Save the selected theme
        string? selectedThemeName = ThemeComboBox.SelectedIndex switch
        {
            1 => "Light",
            2 => "Blue",
            _ => "Dark"
        };
        GeneralSettingsManager.SaveThemeName(selectedThemeName);

        // Save auto-context rules
        AutoContextSettingsManager.Save(_autoContextRules);
        GeneralSettingsManager.SaveAiConversations(SaveAiConversationsCheckBox.IsChecked == true);

        // Save ticket system settings
        TicketSettingsManager.Save(new TicketSettings
        {
            AllowTicketOverrides = AllowTicketOverridesCheckBox.IsChecked == true
        });

        // Save AI provider settings (the view model auto-saves on every change,
        // but this ensures any deferred or missed saves are flushed on close).
        _aiSettingsViewModel.Save();

        // Dispose the view model to stop the debounce timer
        _aiSettingsViewModel.Dispose();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Set the theme combo to match the current theme
        ThemeComboBox.SelectedIndex = _themeManager.CurrentTheme.DisplayName switch
        {
            "Light" => 1,
            "Blue" => 2,
            _ => 0
        };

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
        SaveAiConversationsCheckBox.IsChecked = GeneralSettingsManager.LoadSaveAiConversations();

        // Load auto-context rules
        foreach (string rule in AutoContextSettingsManager.Load())
        {
            _autoContextRules.Add(rule);
        }
        AutoContextRulesList.ItemsSource = _autoContextRules;

        // Load ticket system settings
        AllowTicketOverridesCheckBox.IsChecked = TicketSettingsManager.Load().AllowTicketOverrides;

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
        HotkeysPageBorder.Visibility = Visibility.Collapsed;
        AiProvidersPageBorder.Visibility = Visibility.Collapsed;
        AiSettingsPageBorder.Visibility = Visibility.Collapsed;
        TicketsPageBorder.Visibility = Visibility.Collapsed;

        // Show selected page
        switch (category)
        {
            case "General":
                GeneralPageBorder.Visibility = Visibility.Visible;
                break;
            case "Appearance":
                AppearancePageBorder.Visibility = Visibility.Visible;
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
            case "Tickets":
                TicketsPageBorder.Visibility = Visibility.Visible;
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

        var theme = ThemeComboBox.SelectedIndex switch
        {
            1 => _themeManager.AvailableThemes.FirstOrDefault(t => t.DisplayName == "Light"),
            2 => _themeManager.AvailableThemes.FirstOrDefault(t => t.DisplayName == "Blue"),
            _ => _themeManager.AvailableThemes.FirstOrDefault(t => t.DisplayName == "Dark")
        };

        if (theme is not null)
        {
            _themeManager.CurrentTheme = theme;
        }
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
