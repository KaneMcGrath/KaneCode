using KaneCode.Controls;
using KaneCode.Infrastructure;
using KaneCode.Models;
using KaneCode.Services;
using KaneCode.Services.Ai;
using KaneCode.Services.Ai.Modes;
using KaneCode.Services.Ai.Tools;
using KaneCode.Services.Tickets;
using KaneCode.Theming;
using KaneCode.ViewModels;
using LibGit2Sharp;
using LibGit2Sharp.Handlers;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AvalonDock.Layout;

namespace KaneCode;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private readonly ThemeManager _themeManager = new();

    /// <summary>Exposes the theme manager for child controls that open the options dialog.</summary>
    internal ThemeManager ThemeManagerInstance => _themeManager;

    private readonly TemplateEngineService _templateEngine = new();
    private readonly AiProviderRegistry _aiProviderRegistry = new();
    private readonly AgentToolRegistry _agentToolRegistry = new();
    private readonly AiChatModeRegistry _aiChatModeRegistry = new();
    private readonly Services.Ai.Agents.AgentOrchestrator _agentOrchestrator;
    private readonly TicketSystem _ticketSystem;
    private readonly AiDebugLogService _aiDebugLogService = new();
    private readonly ExternalContextDirectoryRegistry _externalContextDirectoryRegistry = new();
    private readonly PresentationService _presentationService = new();
    private readonly NuGetService _nuGetService = new();
    private Popup? _quickInfoPopup;
    private bool _isQuickInfoPinned;
    private readonly DispatcherTimer _quickInfoCloseTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(350)
    };
    private int _quickInfoSpanStart = -1;
    private int _quickInfoSpanEnd = -1;
    private Popup? _renamePreviewPopup;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        _viewModel.GitService.CredentialsProvider = RequestGitCredentials;

        // Initialize the multi-agent orchestrator (before modes/tools so spawn_agent can be registered)
        _agentOrchestrator = new Services.Ai.Agents.AgentOrchestrator(
            _agentToolRegistry, _aiProviderRegistry, _aiChatModeRegistry);

        // Initialize the ticket system. It reuses the active provider/model/mode and
        // the orchestrator to dispatch autonomous agents for tickets under .kanecode/tickets.
        _ticketSystem = new TicketSystem(
            new TicketFileStore(GetAgentProjectRoot),
            _agentToolRegistry,
            _aiProviderRegistry,
            _aiChatModeRegistry,
            _agentOrchestrator,
            GetAgentProjectRoot,
            () => _viewModel.GitService.RepositoryWorkingDirectory,
            () => _aiProviderRegistry.ActiveProvider,
            () => AiChatPanel.CurrentModel,
            () => AiChatPanel.ActiveMode);

        // Fix maximize covering the taskbar when using custom WindowChrome
        WindowMaximizeHelper.Attach(this);

        // Restore the saved theme (if any) before binding the UI
        RestoreSavedTheme();

        // Wire up theme selector
        ThemeSelector.ItemsSource = _themeManager.AvailableThemes;
        ThemeSelector.SelectedItem = _themeManager.CurrentTheme;

        // Apply the initial AvalonDock theme
        DockManager.Theme = _themeManager.CurrentTheme.AvalonDockTheme;

        // Notify ViewModel of theme changes so it can refresh the editor
        _themeManager.ThemeChanged += _viewModel.OnThemeChanged;
        _viewModel.ThemeManager = _themeManager;

        Loaded += OnLoaded;
        Closed += OnClosed;
        RegisterAiChatModes();
        RegisterAgentTools();
        WirePresentationPanel();

        // Reset the view model's active event when the panel is cleared so output
        // received after clearing starts a fresh event instead of a detached one.
        BuildOutput.ClearRequested += (_, _) => _viewModel.ClearBuildOutput();
    }

    /// <summary>
    /// Restores the previously saved theme from <see cref="GeneralSettingsManager"/>,
    /// or keeps the default (Dark) if no theme has been persisted.
    /// </summary>
    private void RestoreSavedTheme()
    {
        string? savedThemeName = GeneralSettingsManager.LoadThemeName();
        if (savedThemeName is null)
        {
            return;
        }

        ThemeOption? matchingTheme = _themeManager.AvailableThemes
            .FirstOrDefault(t => string.Equals(t.DisplayName, savedThemeName, StringComparison.OrdinalIgnoreCase));

        if (matchingTheme is not null)
        {
            _themeManager.CurrentTheme = matchingTheme;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.AttachEditor(CodeEditor);
        InitializeDebugger();
        SyncEditorFontSizeBox();

        ApplyHotkeyBindings();
        HotkeyManager.BindingsChanged += ApplyHotkeyBindings;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.CodeActionsReady += OnCodeActionsReady;
        _viewModel.InlineRenameRequested += OnInlineRenameRequested;
        _viewModel.NuGetPackageHighlightRequested += OnNuGetPackageHighlightRequested;

        // Ctrl+Click triggers Go to Definition
        CodeEditor.PreviewMouseLeftButtonUp += CodeEditor_PreviewMouseLeftButtonUp;

        // Quick Info hover tooltips
        CodeEditor.TextArea.TextView.MouseHover += TextView_MouseHover;
        CodeEditor.TextArea.TextView.MouseHoverStopped += TextView_MouseHoverStopped;
        CodeEditor.TextArea.TextView.ScrollOffsetChanged += TextView_ScrollOffsetChanged;
        _quickInfoCloseTimer.Tick += QuickInfoCloseTimer_Tick;

        // Markdown preview updates when editor text changes
        CodeEditor.TextChanged += OnCodeEditorTextChanged;

        // Git Changes panel operations (wired here because EventHandler<T> can't be attributed in XAML)
        GitChangesPanel.StageRequested    += GitChangesPanel_StageRequested;
        GitChangesPanel.StageAllRequested += GitChangesPanel_StageAllRequested;
        GitChangesPanel.UnstageRequested    += GitChangesPanel_UnstageRequested;
        GitChangesPanel.UnstageAllRequested += GitChangesPanel_UnstageAllRequested;
        GitChangesPanel.DiscardRequested  += GitChangesPanel_DiscardRequested;
        GitChangesPanel.DiffRequested += GitChangesPanel_DiffRequested;
        GitChangesPanel.AcceptCurrentConflictRequested += GitChangesPanel_AcceptCurrentConflictRequested;
        GitChangesPanel.AcceptIncomingConflictRequested += GitChangesPanel_AcceptIncomingConflictRequested;
        GitChangesPanel.AcceptBothConflictRequested += GitChangesPanel_AcceptBothConflictRequested;
        GitChangesPanel.AddModelRequested += GitChangesPanel_AddModelRequested;
        GitChangesPanel.GitignoreRequested += GitChangesPanel_GitignoreRequested;

        // Initialize AI provider registry and configure the chat panel
        _aiProviderRegistry.Reload();
        ConfigureAiChatPanel();

        // Process command-line arguments for opening files/projects/folders
        ProcessCommandLineArgs();

        // The Skia demo panel is available via View > Skia Demo but hidden by
        // default. Hide it now (belt-and-suspenders with IsVisible="False" in
        // the XAML) so a fresh start doesn't show it, and the menu item is what
        // brings it back. Hiding here doesn't stop animation because the panel
        // itself reacts to IsVisible and pauses its render loop.
        if (SkiaDemoAnchorable.IsVisible)
        {
            SkiaDemoAnchorable.Hide();
        }
        if (_presentationService.Snapshot.Title is null && PresentationAnchorable.IsVisible)
        {
            PresentationAnchorable.Hide();
        }
    }

    /// <summary>
    /// Processes command-line arguments passed to the application.
    /// Supports opening files, projects (.csproj), solutions (.sln, .slnx), and folders.
    /// When multiple paths are provided, the first project/solution/folder is loaded first,
    /// then individual files are opened within it.
    /// </summary>
    private void ProcessCommandLineArgs()
    {
        string[] args = App.CommandLineArgs;

        if (args.Length == 0)
        {
            return;
        }

        // Separate arguments into categories
        var projectPaths = new List<string>();
        var folderPaths = new List<string>();
        var filePaths = new List<string>();

        foreach (string arg in args)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(arg);
            }
            catch (Exception)
            {
                // Skip invalid paths
                continue;
            }

            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            {
                // Path doesn't exist — skip it
                continue;
            }

            string ext = Path.GetExtension(fullPath);
            bool isSolution = ext.Equals(".sln", StringComparison.OrdinalIgnoreCase)
                           || ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase);

            if (isSolution || ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                projectPaths.Add(fullPath);
            }
            else if (Directory.Exists(fullPath))
            {
                folderPaths.Add(fullPath);
            }
            else
            {
                filePaths.Add(fullPath);
            }
        }

        // Load the first project/solution if provided
        Task? loadTask = null;

        if (projectPaths.Count > 0)
        {
            string firstProject = projectPaths[0];
            string ext = Path.GetExtension(firstProject);
            bool isSolution = ext.Equals(".sln", StringComparison.OrdinalIgnoreCase)
                           || ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase);

            if (isSolution)
            {
                loadTask = _viewModel.OpenSolutionByPathAsync(firstProject);
            }
            else
            {
                loadTask = _viewModel.OpenProjectByPathAsync(firstProject);
            }
        }
        else if (folderPaths.Count > 0)
        {
            _viewModel.LoadProjectRoot(folderPaths[0]);
        }

        // Open individual file paths. If a project/solution was loaded, we need to
        // wait for it to finish before opening files so they land in the correct context.
        if (filePaths.Count > 0)
        {
            if (loadTask is not null)
            {
                // Chain file opens after the project load completes
                _ = loadTask.ContinueWith(_ =>
                {
                    Application.Current.Dispatcher.BeginInvoke(() =>
                    {
                        foreach (string filePath in filePaths)
                        {
                            _viewModel.OpenFileByPath(filePath);
                        }
                    });
                }, TaskContinuationOptions.ExecuteSynchronously);
            }
            else
            {
                foreach (string filePath in filePaths)
                {
                    _viewModel.OpenFileByPath(filePath);
                }
            }
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _presentationService.SlideChanged -= OnPresentationChanged;
        PresentationPanel.Dispose();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.CodeActionsReady -= OnCodeActionsReady;
        _viewModel.InlineRenameRequested -= OnInlineRenameRequested;
        _viewModel.NuGetPackageHighlightRequested -= OnNuGetPackageHighlightRequested;
        CloseRenamePreviewPopup();
        HotkeyManager.BindingsChanged -= ApplyHotkeyBindings;
        _themeManager.ThemeChanged -= _viewModel.OnThemeChanged;
        CodeEditor.TextArea.TextView.MouseHover -= TextView_MouseHover;
        CodeEditor.TextArea.TextView.MouseHoverStopped -= TextView_MouseHoverStopped;
        CodeEditor.TextArea.TextView.ScrollOffsetChanged -= TextView_ScrollOffsetChanged;
        _quickInfoCloseTimer.Stop();
        _quickInfoCloseTimer.Tick -= QuickInfoCloseTimer_Tick;
        CodeEditor.PreviewMouseLeftButtonUp -= CodeEditor_PreviewMouseLeftButtonUp;
        CodeEditor.TextChanged -= OnCodeEditorTextChanged;
        GitChangesPanel.StageRequested    -= GitChangesPanel_StageRequested;
        GitChangesPanel.StageAllRequested -= GitChangesPanel_StageAllRequested;
        GitChangesPanel.UnstageRequested    -= GitChangesPanel_UnstageRequested;
        GitChangesPanel.UnstageAllRequested -= GitChangesPanel_UnstageAllRequested;
        GitChangesPanel.DiscardRequested  -= GitChangesPanel_DiscardRequested;
        GitChangesPanel.DiffRequested -= GitChangesPanel_DiffRequested;
        GitChangesPanel.AcceptCurrentConflictRequested -= GitChangesPanel_AcceptCurrentConflictRequested;
        GitChangesPanel.AcceptIncomingConflictRequested -= GitChangesPanel_AcceptIncomingConflictRequested;
        GitChangesPanel.AcceptBothConflictRequested -= GitChangesPanel_AcceptBothConflictRequested;
        GitChangesPanel.AddModelRequested -= GitChangesPanel_AddModelRequested;
        AiChatPanel.AgentOrchestratorRequested -= AiChatPanel_AgentOrchestratorRequested;
        AgentOrchestratorPanel.AgentSelected -= AgentOrchestratorPanel_AgentSelected;
        TicketPanel.TicketActivated -= TicketPanel_TicketActivated;
        TicketPanel.NewTicketRequested -= TicketPanel_NewTicketRequested;
        TicketPanel.TicketOpenRequested -= TicketPanel_TicketOpenRequested;
        TicketPanel.TicketWorktreeMerged -= TicketPanel_TicketWorktreeMerged;
        TicketPanel.StopWatching();
        PowerShellPanel.Dispose();
        _ticketSystem.StopAll();
        _ticketSystem.Dispose();
        _agentOrchestrator.Dispose();
        CloseQuickInfoPopup();
        _viewModel.Dispose();
        _templateEngine.Dispose();
        _aiProviderRegistry.Dispose();
        _nuGetService.Dispose();
    }

    /// <summary>
    /// Brings the Find References panel to the front whenever a search is triggered.
    /// FindReferencesStatusText is set synchronously at the start of every search,
    /// so this fires for both the hotkey path and the menu-binding path.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.LoadedWorkspacePath))
        {
            AiChatPanel.ReloadConversationForCurrentProject();
            if (!string.IsNullOrWhiteSpace(_viewModel.LoadedWorkspacePath) &&
                (!AiChatPanel.HasSavedConversations || !AiChatPanel.HasSavedConversationMode))
            {
                AiChatPanel.SwitchToMode(GetDefaultAgentModeId());
            }
        }

        if (e.PropertyName == nameof(MainViewModel.ActiveTab))
        {
            // Sync the TabControl's visual selection when ActiveTab changes
            // programmatically (e.g., via OpenFileByPath or SwitchToTab).
            // This is needed because we removed the SelectedItem two-way binding
            // to fix a circular-activation bug (the binding set ActiveTab before
            // SelectionChanged fired, causing SwitchToTab to short-circuit).
            // Only re-select when a file tab is active; if ActiveTab becomes null
            // (last file tab closed) an open diff tab should stay selected.
            if (_viewModel.ActiveTab is not null)
            {
                EditorTabControl.SelectedItem = _viewModel.ActiveTab;
            }
            UpdatePreviewToolbar();
        }

        if (e.PropertyName == nameof(MainViewModel.BuildSummary)
            && _viewModel.BuildSummary is string summary
            && (summary.StartsWith("Building") || summary.StartsWith("Running")
                || summary.StartsWith("Build") || summary.StartsWith("Run ")))
        {
            ShowLayoutAnchorable(BuildOutputAnchorable);
        }

        if (e.PropertyName == nameof(MainViewModel.FindReferencesStatusText))
        {
            DockManager.ActiveContent = FindReferencesPanel;
        }

        if (e.PropertyName == nameof(MainViewModel.ProjectRootPath)
            && !string.IsNullOrWhiteSpace(_viewModel.ProjectRootPath))
        {
            PowerShellPanel.SetWorkingDirectory(_viewModel.ProjectRootPath);
        }

        if (e.PropertyName == nameof(MainViewModel.ProjectItems))
        {
            // The tickets folder is resolved from the loaded project, so the panel is
            // rescanned whenever the project tree is replaced (project, solution, or
            // folder load). Without this, tickets stay hidden until the user presses
            // Initialize, because the only scan happened at startup with no workspace
            // loaded. ProjectItems is assigned after the complete workspace path has
            // been established, including for folder-only loads.
            TicketPanel.Refresh();
        }

        if (e.PropertyName == nameof(MainViewModel.EditorFontSize))
        {
            SyncEditorFontSizeBox();
        }
    }

    /// <summary>
    /// Commits the font size typed into the info bar when Enter is pressed.
    /// Esc reverts to the current value without committing.
    /// </summary>
    private void EditorFontSizeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SyncEditorFontSizeBox();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            CommitEditorFontSize();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Commits (or reverts) the font size when the info bar box loses focus.
    /// </summary>
    private void EditorFontSizeBox_LostFocus(object sender, RoutedEventArgs e)
    {
        CommitEditorFontSize();
    }

    /// <summary>
    /// Parses the value in the info bar font size box and applies it to the
    /// editor. Invalid input is ignored and the box reverts to the current size.
    /// </summary>
    private void CommitEditorFontSize()
    {
        string text = EditorFontSizeBox.Text.Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double size))
        {
            _viewModel.EditorFontSize = size;
        }

        // Always reflect the (possibly clamped) committed value.
        SyncEditorFontSizeBox();
    }

    /// <summary>
    /// Refreshes the info bar font size box to match <see cref="MainViewModel.EditorFontSize"/>.
    /// </summary>
    private void SyncEditorFontSizeBox()
    {
        EditorFontSizeBox.Text = _viewModel.EditorFontSize.ToString("0.##", CultureInfo.CurrentCulture);
    }

    private void AiChatPanel_AgentOrchestratorRequested()
    {
        ShowLayoutAnchorable(AgentOrchestratorAnchorable);
    }

    private void AgentOrchestratorPanel_AgentSelected(Services.Ai.Agents.IAgent agent)
    {
        AiChatPanel.SelectAgentFromOrchestrator(agent);
        ShowLayoutAnchorable(AiChatAnchorable);
    }

    private void ViewMenuPanel_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menuItem)
        {
            return;
        }

        if (menuItem.Tag is not LayoutAnchorable anchorable)
        {
            return;
        }

        ShowLayoutAnchorable(anchorable);
    }

    private void BuildMenu_CustomizeLaunchSettings_Click(object? sender, RoutedEventArgs e)
    {
        OpenLaunchSettingsDialog();
    }

    /// <summary>
    /// Opens the folder where KaneCode stores its settings and config files.
    /// In portable mode this is the "portable" folder next to the executable;
    /// otherwise it is <c>%LocalAppData%\KaneCode</c>.
    /// </summary>
    private void HelpMenu_OpenConfigFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            string configFolder = PortablePathProvider.BaseDirectory;

            // The settings folder is normally created at startup, but make sure it
            // exists so the user always lands on an existing folder.
            Directory.CreateDirectory(configFolder);

            Process.Start(new ProcessStartInfo
            {
                FileName = configFolder,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open the config folder:\n{ex.Message}",
                "Open Config Folder", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenLaunchSettingsDialog()
    {
        BuildTargetItem? target = _viewModel.SelectedBuildTarget;
        string? projectPath = target?.IsProject == true
            ? target.FullPath
            : _viewModel.LoadedSolutionProjectPaths.FirstOrDefault();

        if (string.IsNullOrWhiteSpace(projectPath) || !File.Exists(projectPath))
        {
            MessageBox.Show(this, "Open a .NET project or solution first to customize launch settings.",
                "Launch Settings", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        LaunchSettingsWindow dialog = new(projectPath) { Owner = this };
        dialog.ShowDialog();

        // The dialog may have added/removed/renamed profiles, so reload the
        // dropdown and re-resolve the selection (falls back to the default
        // when the previously selected profile no longer exists).
        _viewModel.RefreshLaunchProfiles();
    }

    /// <summary>
    /// Opens the run button's launch-profile dropdown. The dropdown lists every
    /// configured profile for the current runnable project, marks the active
    /// selection, and falls back to a "(Default)" entry when no profile is
    /// available or launchSettings.json is missing/invalid.
    /// </summary>
    private void RunProfileDropdown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        var menu = new ContextMenu();

        foreach (RunProfileOption option in _viewModel.RunProfiles)
        {
            bool isSelected = ReferenceEquals(option, _viewModel.SelectedRunProfile);
            var item = new MenuItem
            {
                Header = (isSelected ? "\u2714 " : "    ") + option.DisplayName,
                IsCheckable = true,
                IsChecked = isSelected,
                Tag = option,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                ToolTip = option.IsDefaultFallback
                    ? "Run with dotnet run (no launch profile settings applied)."
                    : option.Profile?.CommandName.Equals("Project", StringComparison.OrdinalIgnoreCase) == true
                        ? $"Run with the \"{option.DisplayName}\" launch profile."
                        : $"Run with the \"{option.DisplayName}\" launch profile (command: {option.Profile?.CommandName})."
            };
            item.Click += RunProfileMenuItem_Click;
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        MenuItem customize = new() { Header = "Customize launch settings..." };
        customize.Click += (_, _) => OpenLaunchSettingsDialog();
        menu.Items.Add(customize);

        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void RunProfileMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: RunProfileOption option })
        {
            _viewModel.SelectRunProfile(option);
        }
    }

    private void EditMenu_NuGetPackageManager_Click(object? sender, RoutedEventArgs e)
    {
        // Collect project paths from the loaded solution/project
        var projectPaths = NuGetService.GetProjectPaths(
            _viewModel.LoadedSolutionProjectPaths,
            _viewModel.LoadedProjectOrSolutionPath);

        if (projectPaths.Count == 0)
        {
            MessageBox.Show("Open a .NET project or solution first to manage NuGet packages.",
                "NuGet Package Manager",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var window = new NuGetPackageManagerWindow(projectPaths, this);
        window.ShowDialog();
    }

    /// <summary>
    /// Opens the NuGet Package Manager and highlights the specified package.
    /// Called when a Package node is double-clicked in the explorer tree.
    /// </summary>
    private void OnNuGetPackageHighlightRequested(string packageId)
    {
        var projectPaths = NuGetService.GetProjectPaths(
            _viewModel.LoadedSolutionProjectPaths,
            _viewModel.LoadedProjectOrSolutionPath);

        if (projectPaths.Count == 0)
        {
            MessageBox.Show("Open a .NET project or solution first to manage NuGet packages.",
                "NuGet Package Manager",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var window = new NuGetPackageManagerWindow(projectPaths, this, highlightPackageId: packageId);
        window.ShowDialog();
    }

    private void ShowLayoutAnchorable(LayoutAnchorable anchorable)
    {
        if (!anchorable.IsVisible)
        {
            anchorable.Show();
        }

        anchorable.IsActive = true;
        anchorable.IsSelected = true;
        DockManager.ActiveContent = anchorable.Content ?? anchorable;
    }

    /// <summary>
    /// Configures the AI Chat panel with the active provider from the registry.
    /// </summary>
    private void ConfigureAiChatPanel()
    {
        IAiProvider? provider = _aiProviderRegistry.ActiveProvider;
        AiProviderSettings? settings = provider is null ? null : _aiProviderRegistry.GetSettings(provider);
        AiChatPanel.Configure(provider, settings?.SelectedModel);
        AiChatPanel.SetDebugLogService(_aiDebugLogService);
        AiChatPanel.SetProviderRegistry(_aiProviderRegistry);
        AiChatPanel.SetProjectItemsProvider(() => _viewModel.ProjectItems);
        AiChatPanel.SetCurrentDocumentProvider(GetCurrentDocumentSnapshot);
        AiChatPanel.SetOpenDocumentsProvider(GetOpenDocumentSnapshots);
        AiChatPanel.SetBuildOutputProvider(GetBuildOutputSnapshot);
        AiChatPanel.SetConversationProjectKeyProvider(() => _viewModel.LoadedWorkspacePath);
        AiChatPanel.SetToolRegistry(_agentToolRegistry);
        AiChatPanel.SetModeRegistry(_aiChatModeRegistry);
        AiChatPanel.SetOrchestrator(_agentOrchestrator);
        AgentOrchestratorPanel.SetOrchestrator(_agentOrchestrator);
        AiChatPanel.AgentOrchestratorRequested -= AiChatPanel_AgentOrchestratorRequested;
        AiChatPanel.AgentOrchestratorRequested += AiChatPanel_AgentOrchestratorRequested;
        AgentOrchestratorPanel.AgentSelected -= AgentOrchestratorPanel_AgentSelected;
        AgentOrchestratorPanel.AgentSelected += AgentOrchestratorPanel_AgentSelected;
        AiChatPanel.SetExternalContextDirectoryRegistry(_externalContextDirectoryRegistry);
        AiDebugPanel.ToolFailures = _aiDebugLogService.ToolFailures;
        AiDebugPanel.SetDebugLogService(_aiDebugLogService);

        // Wire the Tickets panel to the ticket system.
        TicketPanel.SetTicketSystem(_ticketSystem);
        UpdateTicketPanelHeaderInfo();
        TicketPanel.TicketActivated -= TicketPanel_TicketActivated;
        TicketPanel.TicketActivated += TicketPanel_TicketActivated;
        TicketPanel.NewTicketRequested -= TicketPanel_NewTicketRequested;
        TicketPanel.NewTicketRequested += TicketPanel_NewTicketRequested;
        TicketPanel.TicketOpenRequested -= TicketPanel_TicketOpenRequested;
        TicketPanel.TicketOpenRequested += TicketPanel_TicketOpenRequested;
        TicketPanel.TicketWorktreeMerged -= TicketPanel_TicketWorktreeMerged;
        TicketPanel.TicketWorktreeMerged += TicketPanel_TicketWorktreeMerged;

        // Create the root agent eagerly so the main AI chat session is always
        // backed by the orchestrator. This ensures tool execution (file-locking,
        // spawn_agent interception) is consistent between the main chat and
        // sub-agents.
        EnsureRootAgent();
    }

    /// <summary>Updates the provider/model/mode summary shown in the Tickets panel header.</summary>
    private void UpdateTicketPanelHeaderInfo()
    {
        IAiProvider? provider = _aiProviderRegistry.ActiveProvider;
        string providerText = provider?.DisplayName ?? "No provider";
        string model = AiChatPanel.CurrentModel ?? "default";
        string modeText = AiChatPanel.ActiveMode?.DisplayName ?? "Agent";
        TicketPanel.SetHeaderInfo(providerText, model, modeText);
    }

    private void TicketPanel_TicketActivated(object? sender, KaneCodeTicket ticket)
    {
        if (string.IsNullOrWhiteSpace(ticket.ActiveAgentId))
        {
            return;
        }

        Services.Ai.Agents.IAgent? agent = _agentOrchestrator.GetAgent(ticket.ActiveAgentId);
        if (agent is null)
        {
            return;
        }

        AiChatPanel.SelectAgentFromOrchestrator(agent);
        ShowLayoutAnchorable(AiChatAnchorable);
    }

    private void TicketPanel_TicketOpenRequested(object? sender, KaneCodeTicket ticket)
    {
        if (File.Exists(ticket.FilePath))
        {
            _viewModel.OpenFileByPath(ticket.FilePath);
        }
    }

    /// <summary>
    /// Refreshes the Git Changes panel after the user merges or commits a ticket's
    /// worktree changes, so the newly applied files show up immediately.
    /// </summary>
    private void TicketPanel_TicketWorktreeMerged(object? sender, EventArgs e)
    {
        _viewModel.RefreshGitStatusCommand.Execute(null);
    }

    private void TicketPanel_NewTicketRequested(object? sender, EventArgs e)
    {
        NewTicketWindow dialog = new(
            BuildProviderOptions(),
            BuildModelOptions(),
            BuildModeOptions(),
            this);

        if (dialog.ShowDialog() == true)
        {
            _ticketSystem.CreateTicket(
                dialog.TicketTitle,
                dialog.TicketDescription,
                dialog.Provider,
                dialog.Model,
                dialog.AgentMode,
                dialog.Priority,
                dialog.StartAfter);
        }
    }

    private List<string> BuildProviderOptions()
    {
        return _aiProviderRegistry.Providers
            .Select(provider => provider.DisplayName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private List<string> BuildModelOptions()
    {
        return (_aiProviderRegistry.ActiveProvider?.AvailableModels ?? [])
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private List<string> BuildModeOptions()
    {
        List<string> options = _aiChatModeRegistry.Modes
            .Select(mode => mode.DisplayName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (AiPreset preset in AiPresetManager.Load())
        {
            options.Add(preset.Name);
        }

        return options;
    }

    /// <summary>
    /// Creates the root agent in the orchestrator if it doesn't already exist.
    /// Called whenever the provider or model changes so the root agent always
    /// mirrors the chat panel's current configuration.
    /// </summary>
    private void EnsureRootAgent()
    {
        IAiProvider? provider = _aiProviderRegistry.ActiveProvider;
        if (provider is null || !provider.IsConfigured)
        {
            return;
        }

        // If the root agent already exists, synchronize its config with the panel
        if (_agentOrchestrator.RootAgent is not null)
        {
            return;
        }

        // Use the default mode (Application) for the initial root agent.
        // The panel's SwitchToMode will update this when a mode is selected.
        IAiChatMode defaultMode = _aiChatModeRegistry.Default
            ?? _aiChatModeRegistry.Get("application")
            ?? _aiChatModeRegistry.Modes.FirstOrDefault()
            ?? throw new InvalidOperationException("No AI chat modes registered.");

        AiProviderSettings? settings = _aiProviderRegistry.GetSettings(provider);
        string model = Controls.AiChatPanel.SelectModel(provider.AvailableModels, settings?.SelectedModel) ?? "default";
        string rootId = $"root_{Guid.NewGuid():N}";

        _agentOrchestrator.CreateRootAgent(
            rootId,
            "Main Chat",
            provider,
            model,
            defaultMode);
    }

    /// <summary>
    /// Registers the available AI chat modes. Application mode is registered first
    /// so it becomes the default mode when KaneCode launches. When a project is
    /// subsequently loaded, the IDE automatically switches to the user's default
    /// agent mode (a preset marked as default, or the built-in Agent mode).
    /// </summary>
    private void RegisterAiChatModes()
    {
        // Providers for dynamic content in the Application mode system prompt
        Func<IReadOnlyList<RecentProjectItem>> recentProjectsProvider = () =>
            (IReadOnlyList<RecentProjectItem>)_viewModel.RecentProjects;

        Func<string> defaultProjectFolderProvider = () =>
            GeneralSettingsManager.LoadDefaultProjectFolder();

        _aiChatModeRegistry.Register(new ApplicationMode(recentProjectsProvider, defaultProjectFolderProvider));
        _aiChatModeRegistry.Register(new AgentMode());
        _aiChatModeRegistry.Register(new ChatMode());
        _aiChatModeRegistry.Register(new TeacherMode());
        _aiChatModeRegistry.Register(new NoToolsMode());
        _aiChatModeRegistry.Register(new CustomMode());
    }

    /// <summary>
    /// Returns the mode id the chat panel should switch to when a project is
    /// loaded: the user's default preset (<c>preset:&lt;id&gt;</c>) when one is
    /// configured, otherwise the built-in Agent mode (<c>"agent"</c>). Application
    /// mode remains the startup mode until a project is opened, regardless of
    /// which preset is marked as default.
    /// </summary>
    private string GetDefaultAgentModeId()
    {
        AiPreset? defaultPreset = AiPresetManager.LoadDefaultPreset();
        return defaultPreset is null ? "agent" : "preset:" + defaultPreset.Id;
    }

    /// <summary>

    /// <summary>
    /// Resolves the project root used by path-aware agent tools. During a ticket agent
    /// run, the ticket system pushes a worktree-root override via
    /// <see cref="AgentToolContext.PushRunContext"/>; that override is honored here so
    /// every file/build tool operates in the ticket's isolated workspace.
    /// </summary>
    private string? GetAgentProjectRoot()
    {
        string? overriddenRoot = AgentToolContext.GetProjectRootOverride();
        if (!string.IsNullOrWhiteSpace(overriddenRoot))
        {
            return overriddenRoot;
        }

        return _viewModel.LoadedWorkspacePath;
    }

    private void RegisterAgentTools()
    {
        Func<string?> projectRoot = GetAgentProjectRoot;

        Action<string> onFileChanged = _viewModel.NotifyFileChangedOnDisk;

        // ── Application mode tools ─────────────────────────────────────
        // These tools work without a loaded project and are used by the
        // Application mode (the default mode when KaneCode launches).

        // Async load delegate that returns Task for proper error propagation
        Func<string, Task> loadProjectAsync = path =>
            InvokeOnUiThreadAsync(() => _viewModel.OpenProjectByPathAsync(path));
        Func<string, Task> loadSolutionAsync = path =>
            InvokeOnUiThreadAsync(() => _viewModel.OpenSolutionByPathAsync(path));

        // Folder load delegate — called from background via the dispatcher
        Action<string> loadFolder = path =>
        {
            if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
            {
                dispatcher.Invoke(() => _viewModel.LoadProjectRoot(path));
            }
        };

        // Default project folder provider
        Func<string> defaultProjectFolderProvider = () =>
            GeneralSettingsManager.LoadDefaultProjectFolder();

        _agentToolRegistry.Register(new LoadProjectTool(
            loadProjectAsync, loadSolutionAsync, loadFolder, defaultProjectFolderProvider));
        _agentToolRegistry.Register(new NewProjectTool(
            _templateEngine, loadProjectAsync, loadSolutionAsync, defaultProjectFolderProvider));

        // ── Agent mode tools ───────────────────────────────────────────
        // Read-only tools (read, list, search) use a fallback root: when no project is loaded
        // they operate from the user's default project folder. This enables Application mode
        // to browse/search files before a project is opened.
        Func<string?> projectRootWithFallback = () =>
            projectRoot() ?? defaultProjectFolderProvider();

        _agentToolRegistry.Register(new ReadFileTool(projectRootWithFallback, _externalContextDirectoryRegistry));
        _agentToolRegistry.Register(new WriteFileTool(projectRoot, onFileChanged));
        _agentToolRegistry.Register(new EditFileTool(projectRoot, onFileChanged));
        _agentToolRegistry.Register(new DeleteFileTool(projectRoot));
        _agentToolRegistry.Register(new RenamePathTool(projectRoot));
        _agentToolRegistry.Register(new CreateDirectoryTool(projectRoot));
        _agentToolRegistry.Register(new DeleteDirectoryTool(projectRoot));
        _agentToolRegistry.Register(new ListFilesTool(projectRootWithFallback, _externalContextDirectoryRegistry));
        _agentToolRegistry.Register(new SearchFilesTool(projectRootWithFallback, _externalContextDirectoryRegistry));
        _agentToolRegistry.Register(new RunCleanTool(_viewModel.BuildService, projectRoot));
        _agentToolRegistry.Register(new RunBuildTool(_viewModel.BuildService, projectRoot));
        _agentToolRegistry.Register(new RunTestTool(_viewModel.BuildService, projectRoot));
        _agentToolRegistry.Register(new RunDotnetTool(_viewModel.BuildService, projectRoot));
        _agentToolRegistry.Register(new GetDiagnosticsTool(_viewModel.RoslynService, projectRoot));
        _agentToolRegistry.Register(new PresentationNewTool(_presentationService));
        _agentToolRegistry.Register(new PresentationAddSlideTool(_presentationService, projectRoot));
        _agentToolRegistry.Register(new DrawSvgTool());
        _agentToolRegistry.Register(new EditLastSvgTool());
        _agentToolRegistry.Register(new RenderSvgTool(projectRoot, onFileChanged));

        // ── Git tools ─────────────────────────────────────────────
        Func<GitService?> gitService = () => _viewModel.GitService;
        Action onRepositoryChanged = () => _viewModel.RefreshGitStatusCommand.Execute(null);

        _agentToolRegistry.Register(new GitStatusTool(gitService));
        _agentToolRegistry.Register(new GitCommitTool(gitService));
        _agentToolRegistry.Register(new GitLogTool(gitService));
        _agentToolRegistry.Register(new GitStageTool(gitService));
        _agentToolRegistry.Register(new GitUnstageTool(gitService));
        _agentToolRegistry.Register(new GitDiscardTool(gitService));
        _agentToolRegistry.Register(new GitDiffTool(gitService));
        _agentToolRegistry.Register(new GitBranchesTool(gitService));
        _agentToolRegistry.Register(new GitCreateBranchTool(gitService));
        _agentToolRegistry.Register(new GitDeleteBranchTool(gitService));
        _agentToolRegistry.Register(new GitCheckoutTool(gitService));
        _agentToolRegistry.Register(new GitFetchTool(gitService));
        _agentToolRegistry.Register(new GitPullTool(gitService));
        _agentToolRegistry.Register(new GitPushTool(gitService));
        _agentToolRegistry.Register(new GitConflictsTool(gitService));
        _agentToolRegistry.Register(new GitResolveConflictTool(gitService));
        _agentToolRegistry.Register(new GitInitTool(projectRoot, gitService, onRepositoryChanged));
        _agentToolRegistry.Register(new GitHeadFileTool(gitService));

        // ── NuGet tools ──────────────────────────────────────────────
        _agentToolRegistry.Register(new NuGetSearchTool(_nuGetService));
        _agentToolRegistry.Register(new NuGetInfoTool(_nuGetService));
        _agentToolRegistry.Register(new NuGetListInstalledTool(projectRoot));
        _agentToolRegistry.Register(new NuGetInstallTool(projectRoot));
        _agentToolRegistry.Register(new NuGetUninstallTool(projectRoot));

        // ── Debug tools ──────────────────────────────────────────────
        // Lets an advanced agent submit a request for a tool it expects to need
        // but that does not exist yet. Requests are saved as text files under the
        // KaneCode directory (ai-tool-requests) and have no immediate effect.
        _agentToolRegistry.Register(new RequestTool());

        // ── Multi-agent tools ────────────────────────────────────────
        _agentToolRegistry.Register(new Services.Ai.Agents.SpawnAgentTool());

        // ── Ticket tools ──────────────────────────────────────────────
        // Lets a ticket agent report its outcome back to the ticket system.
        _agentToolRegistry.Register(new CompleteTicketTool(() => _ticketSystem));
        _agentToolRegistry.Register(new UnableToCompleteTool(() => _ticketSystem));
    }

    private async Task InvokeOnUiThreadAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Dispatcher.CheckAccess())
        {
            await action().ConfigureAwait(true);
            return;
        }

        System.Windows.Threading.DispatcherOperation<Task> operation = Dispatcher.InvokeAsync(action);
        await operation.Task.Unwrap().ConfigureAwait(false);
    }

    private AiContextDocumentSnapshot? GetCurrentDocumentSnapshot()
    {
        OpenFileTab? activeTab = _viewModel.ActiveTab;
        if (activeTab is null || string.IsNullOrWhiteSpace(activeTab.FilePath))
        {
            return null;
        }

        return new AiContextDocumentSnapshot(activeTab.FilePath, activeTab.DisplayName, activeTab.Document.Text);
    }

    private IReadOnlyList<AiContextDocumentSnapshot> GetOpenDocumentSnapshots()
    {
        List<AiContextDocumentSnapshot> snapshots = [];

        foreach (OpenFileTab openTab in _viewModel.OpenTabs)
        {
            snapshots.Add(new AiContextDocumentSnapshot(openTab.FilePath, openTab.DisplayName, openTab.Document.Text));
        }

        return snapshots;
    }

    private AiBuildOutputSnapshot? GetBuildOutputSnapshot()
    {
        if (string.IsNullOrWhiteSpace(_viewModel.BuildSummary) && _viewModel.BuildOutputEvents.Count == 0)
        {
            return null;
        }

        // Flatten the per-event text areas into a single line list for AI context,
        // separating events with a blank line.
        List<string> lines = [];
        foreach (BuildOutputEvent outputEvent in _viewModel.BuildOutputEvents)
        {
            if (lines.Count > 0)
            {
                lines.Add(string.Empty);
            }

            lines.AddRange(outputEvent.Lines);
        }

        return new AiBuildOutputSnapshot(_viewModel.BuildSummary, lines);
    }

    /// <summary>
    /// Opens the independent stage on a new deck. Appending slides never steals focus.
    /// </summary>
    private void WirePresentationPanel()
    {
        PresentationPanel.Bind(_presentationService);
        PresentationPanel.OpenSourceRequested += (_, block) =>
        {
            if (block.FilePath is null) return;
            _viewModel.NavigateToFileLine(block.FilePath, Math.Max(block.Line, block.HighlightLine));
            ShowLayoutAnchorable(EditorAnchorable);
        };
        _presentationService.SlideChanged += OnPresentationChanged;
    }

    private Guid _visiblePresentationSession;

    private void OnPresentationChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            PresentationSnapshot snapshot = _presentationService.Snapshot;
            if (snapshot.Title is null || snapshot.SessionId == _visiblePresentationSession) return;
            _visiblePresentationSession = snapshot.SessionId;
            ShowLayoutAnchorable(PresentationAnchorable);
        }));
    }

    /// <summary>
    /// Reloads AI providers and reconfigures the chat panel. Call after settings change.
    /// </summary>
    internal void ReloadAiProviders()
    {
        _aiProviderRegistry.Reload();
        ConfigureAiChatPanel();
    }

    /// <summary>
    /// Applies all hotkey bindings from HotkeyManager to window and editor input bindings.
    /// Called on startup and whenever bindings change.
    /// </summary>
    private void ApplyHotkeyBindings()
    {
        // Clear previous dynamic bindings
        InputBindings.Clear();
        CodeEditor.InputBindings.Clear();

        // Window-level bindings (menu commands)
        AddWindowBinding(HotkeyAction.NewFile, _viewModel.NewFileCommand);
        AddWindowBinding(HotkeyAction.OpenFile, _viewModel.OpenFileCommand);
        AddWindowBinding(HotkeyAction.OpenFolder, _viewModel.OpenFolderCommand);
        AddWindowBinding(HotkeyAction.OpenProjectOrSolution, _viewModel.OpenProjectOrSolutionCommand);
        AddWindowBinding(HotkeyAction.Save, _viewModel.SaveCommand);
        AddWindowBinding(HotkeyAction.SaveAs, _viewModel.SaveAsCommand);
        AddWindowBinding(HotkeyAction.CloseTab, _viewModel.CloseTabCommand);
        AddWindowBinding(HotkeyAction.GoToSymbol, _viewModel.GoToSymbolCommand);
        AddWindowBinding(HotkeyAction.Undo, _viewModel.UndoCommand);
        AddWindowBinding(HotkeyAction.Redo, _viewModel.RedoCommand);
        AddWindowBinding(HotkeyAction.Cut, _viewModel.CutCommand);
        AddWindowBinding(HotkeyAction.Copy, _viewModel.CopyCommand);
        AddWindowBinding(HotkeyAction.Paste, _viewModel.PasteCommand);
        AddWindowBinding(HotkeyAction.OpenOptions, _viewModel.OpenOptionsCommand);
        AddWindowBinding(HotkeyAction.Exit, _viewModel.ExitCommand);
        AddWindowBinding(HotkeyAction.BuildProject, _viewModel.BuildCommand);
        AddWindowBinding(HotkeyAction.RunProject, _viewModel.RunCommand);
        AddWindowBinding(HotkeyAction.StartDebugging, _viewModel.Debugger.StartCommand);
        AddWindowBinding(HotkeyAction.StopDebugging, _viewModel.Debugger.StopCommand);
        AddWindowBinding(HotkeyAction.PauseDebugging, _viewModel.Debugger.PauseCommand);
        AddWindowBinding(HotkeyAction.StepOver, _viewModel.Debugger.StepOverCommand);
        AddWindowBinding(HotkeyAction.StepInto, _viewModel.Debugger.StepIntoCommand);
        AddWindowBinding(HotkeyAction.StepOut, _viewModel.Debugger.StepOutCommand);
        AddWindowBinding(HotkeyAction.ToggleBreakpoint, _viewModel.ToggleBreakpointCommand);
        AddWindowBinding(HotkeyAction.RunToCursor, _viewModel.RunToCursorCommand);
        AddWindowBinding(HotkeyAction.CancelBuild, _viewModel.CancelBuildCommand);

        // Editor-level bindings (need to go on the editor to intercept before AvalonEdit)
        AddEditorBinding(HotkeyAction.Find, _viewModel.FindCommand);
        AddEditorBinding(HotkeyAction.Replace, _viewModel.ReplaceCommand);
        AddEditorBinding(HotkeyAction.GoToDefinition,
            new RelayInputCommand(async () => await _viewModel.GoToDefinitionAsync()));
        AddEditorBinding(HotkeyAction.FindReferences,
            new RelayInputCommand(async () => await _viewModel.FindReferencesAsync()));
        AddEditorBinding(HotkeyAction.TriggerCompletion,
            new RelayInputCommand(async () => await _viewModel.ShowCompletionWindowAsync()));
        AddEditorBinding(HotkeyAction.CodeActions,
            new RelayInputCommand(async () => await _viewModel.ShowCodeActionsAsync()));
        AddEditorBinding(HotkeyAction.Rename,
            new RelayInputCommand(async () => await _viewModel.RenameSymbolAsync()));
        AddEditorBinding(HotkeyAction.ExtractMethod,
            new RelayInputCommand(async () => await _viewModel.ExtractMethodAsync()));

        // Override AvalonEdit default Ctrl+D (delete line) with duplicate line behavior.
        // Must remove AvalonEdit's built-in binding from TextArea first,
        // then add ours to the TextArea so it intercepts at the right level.
        var textArea = CodeEditor.TextArea;
        for (var i = textArea.InputBindings.Count - 1; i >= 0; i--)
        {
            if (textArea.InputBindings[i] is KeyBinding kb &&
                kb.Key == Key.D && kb.Modifiers == ModifierKeys.Control)
            {
                textArea.InputBindings.RemoveAt(i);
            }
        }

        textArea.InputBindings.Add(new KeyBinding(
            new RelayInputCommand(() =>
            {
                DuplicateCurrentLine();
                return Task.CompletedTask;
            }),
            Key.D,
            ModifierKeys.Control));

        // Update menu gesture text displays
        UpdateMenuGestureText();
    }

    private void AddWindowBinding(HotkeyAction action, ICommand command)
    {
        var binding = HotkeyManager.Get(action);
        if (binding.Key == Key.None)
        {
            return;
        }

        InputBindings.Add(new KeyBinding(command, binding.Key, binding.Modifiers));
    }

    private void AddEditorBinding(HotkeyAction action, ICommand command)
    {
        var binding = HotkeyManager.Get(action);
        if (binding.Key == Key.None)
        {
            return;
        }

        CodeEditor.InputBindings.Add(new KeyBinding(command, binding.Key, binding.Modifiers));
    }

    private void MarkdownViewToggle_Checked(object sender, RoutedEventArgs e)
    {
        // Guard: during XAML initialization the named elements may not be
        // resolved yet (IsChecked=True triggers the Checked event on start).
        if (!IsLoaded)
        {
            return;
        }

        if (sender == MarkdownEditButton)
        {
            MarkdownPreviewButton.IsChecked = false;
            ShowMarkdownEditorView();
        }
        else if (sender == MarkdownPreviewButton)
        {
            MarkdownEditButton.IsChecked = false;
            ShowMarkdownPreviewView();
        }
    }

    private void MarkdownViewToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        // Guard: during XAML initialization the named elements may not be
        // resolved yet (IsChecked changes can trigger Unchecked on start).
        if (!IsLoaded)
        {
            return;
        }

        // When one toggle is unchecked, we ensure the other is checked
        // to keep exactly one active. This is handled in the Checked handler.
    }

    private void ImageViewToggle_Checked(object sender, RoutedEventArgs e)
    {
        // Guard: during XAML initialization the named elements may not be
        // resolved yet (IsChecked=True triggers the Checked event on start).
        if (!IsLoaded)
        {
            return;
        }

        if (sender == ImageEditButton)
        {
            ImagePreviewButton.IsChecked = false;
            ShowImageEditorView();
        }
        else if (sender == ImagePreviewButton)
        {
            ImageEditButton.IsChecked = false;
            ShowImageViewerView();
        }
    }

    private void ImageViewToggle_Unchecked(object sender, RoutedEventArgs e)
    {
        // Guard: during XAML initialization the named elements may not be
        // resolved yet (IsChecked changes can trigger Unchecked on start).
        if (!IsLoaded)
        {
            return;
        }

        // When one toggle is unchecked, we ensure the other is checked
        // to keep exactly one active. This is handled in the Checked handler.
    }

    private void ShowMarkdownEditorView()
    {
        CodeEditor.Visibility = Visibility.Visible;
        MarkdownPreview.Visibility = Visibility.Collapsed;
        ImagePreview.Visibility = Visibility.Collapsed;

        if (_viewModel.ActiveTab is not null)
        {
            _viewModel.ActiveTab.IsMarkdownPreviewActive = false;
            _viewModel.ActiveTab.IsImagePreviewActive = false;
        }
    }

    private void ShowMarkdownPreviewView()
    {
        CodeEditor.Visibility = Visibility.Collapsed;
        MarkdownPreview.Visibility = Visibility.Visible;
        ImagePreview.Visibility = Visibility.Collapsed;

        if (_viewModel.ActiveTab is not null)
        {
            _viewModel.ActiveTab.IsMarkdownPreviewActive = true;
            _viewModel.ActiveTab.IsImagePreviewActive = false;
        }

        // Refresh the preview with the latest editor content
        MarkdownPreview.SetMarkdownContent(CodeEditor.Text);
    }

    private void ShowImageEditorView()
    {
        CodeEditor.Visibility = Visibility.Visible;
        MarkdownPreview.Visibility = Visibility.Collapsed;
        ImagePreview.Visibility = Visibility.Collapsed;

        if (_viewModel.ActiveTab is not null)
        {
            _viewModel.ActiveTab.IsImagePreviewActive = false;
        }
    }

    private void ShowImageViewerView()
    {
        CodeEditor.Visibility = Visibility.Collapsed;
        MarkdownPreview.Visibility = Visibility.Collapsed;
        ImagePreview.Visibility = Visibility.Visible;

        if (_viewModel.ActiveTab is not null)
        {
            _viewModel.ActiveTab.IsMarkdownPreviewActive = false;
            _viewModel.ActiveTab.IsImagePreviewActive = true;
        }

        LoadImagePreview();
    }

    /// <summary>
    /// Shows the raw editor view (used for non-markdown, non-image files).
    /// </summary>
    private void ShowEditorView()
    {
        CodeEditor.Visibility = Visibility.Visible;
        MarkdownPreview.Visibility = Visibility.Collapsed;
        ImagePreview.Visibility = Visibility.Collapsed;

        if (_viewModel.ActiveTab is not null)
        {
            _viewModel.ActiveTab.IsMarkdownPreviewActive = false;
            _viewModel.ActiveTab.IsImagePreviewActive = false;
        }
    }

    /// <summary>
    /// Loads the active image file into the preview panel. SVG files are
    /// rendered from the current editor text so unsaved edits are reflected;
    /// raster images are loaded from disk.
    /// </summary>
    private void LoadImagePreview()
    {
        OpenFileTab? activeTab = _viewModel.ActiveTab;
        if (activeTab is null || string.IsNullOrWhiteSpace(activeTab.FilePath))
        {
            ImagePreview.Clear();
            return;
        }

        if (activeTab.FilePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            ImagePreview.SetSvgContent(CodeEditor.Text);
            return;
        }

        try
        {
            using var stream = new FileStream(
                activeTab.FilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);

            BitmapDecoder decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            BitmapSource source = decoder.Frames[0];
            source.Freeze();
            ImagePreview.SetRasterImage(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.NotSupportedException)
        {
            ImagePreview.SetError($"Could not load image:\n{ex.Message}");
        }
    }

    /// <summary>
    /// Updates the markdown/image toolbar visibility based on the active tab's
    /// file extension. Restores the tab's saved view state (Edit vs Preview)
    /// when switching back.
    /// </summary>
    private void UpdatePreviewToolbar()
    {
        var activeTab = _viewModel.ActiveTab;
        string? extension = activeTab?.FilePath is not null
            ? Path.GetExtension(activeTab.FilePath)
            : null;

        bool isMarkdownFile = extension?.Equals(".md", StringComparison.OrdinalIgnoreCase) == true;
        bool isImageFile = activeTab is not null && EditorService.IsImageFile(activeTab.FilePath);

        MarkdownToolbar.Visibility = isMarkdownFile ? Visibility.Visible : Visibility.Collapsed;
        ImageToolbar.Visibility = isImageFile ? Visibility.Visible : Visibility.Collapsed;

        if (isMarkdownFile && activeTab is not null)
        {
            // Restore the tab's saved markdown preview state
            if (activeTab.IsMarkdownPreviewActive)
            {
                if (MarkdownPreviewButton.IsChecked != true)
                {
                    MarkdownPreviewButton.IsChecked = true;
                }
                else
                {
                    ShowMarkdownPreviewView();
                }
            }
            else
            {
                if (MarkdownEditButton.IsChecked != true)
                {
                    MarkdownEditButton.IsChecked = true;
                }
                else
                {
                    ShowMarkdownEditorView();
                }
            }
        }
        else if (isImageFile && activeTab is not null)
        {
            // Restore the tab's saved image view state. New image tabs default
            // to the image viewer (preview) via OpenFileByPath.
            if (activeTab.IsImagePreviewActive)
            {
                if (ImagePreviewButton.IsChecked != true)
                {
                    ImagePreviewButton.IsChecked = true;
                }
                else
                {
                    ShowImageViewerView();
                }
            }
            else
            {
                if (ImageEditButton.IsChecked != true)
                {
                    ImageEditButton.IsChecked = true;
                }
                else
                {
                    ShowImageEditorView();
                }
            }
        }
        else
        {
            // Ensure editor is visible for non-markdown, non-image files
            ShowEditorView();
        }
    }

    /// <summary>
    /// Called whenever the editor text changes. Updates the markdown preview
    /// and the SVG image preview if preview mode is currently active.
    /// </summary>
    private void OnCodeEditorTextChanged(object? sender, EventArgs e)
    {
        if (!_isQuickInfoPinned)
        {
            CloseQuickInfoPopup();
        }

        if (MarkdownPreview.Visibility == Visibility.Visible)
        {
            MarkdownPreview.SetMarkdownContent(CodeEditor.Text);
        }

        if (ImagePreview.Visibility == Visibility.Visible &&
            _viewModel.ActiveTab?.FilePath is string imagePath &&
            imagePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            ImagePreview.SetSvgContent(CodeEditor.Text);
        }
    }

    private void DuplicateCurrentLine()
    {
        if (CodeEditor.Document is null)
        {
            return;
        }

        var document = CodeEditor.Document;
        var caretOffset = CodeEditor.CaretOffset;
        var line = document.GetLineByOffset(caretOffset);
        var columnInLine = caretOffset - line.Offset;

        var lineText = document.GetText(line.Offset, line.Length);
        var delimiter = line.DelimiterLength > 0
            ? document.GetText(line.EndOffset, line.DelimiterLength)
            : Environment.NewLine;

        var insertOffset = line.EndOffset + line.DelimiterLength;
        var duplicatedText = lineText + delimiter;

        document.BeginUpdate();
        try
        {
            document.Insert(insertOffset, duplicatedText);
        }
        finally
        {
            document.EndUpdate();
        }

        var duplicatedLine = document.GetLineByNumber(line.LineNumber + 1);
        var newCaret = duplicatedLine.Offset + Math.Min(columnInLine, duplicatedLine.Length);
        CodeEditor.CaretOffset = newCaret;
        CodeEditor.TextArea.Caret.BringCaretToView();
    }

    /// <summary>
    /// Walks the menu tree and updates InputGestureText for items whose Header
    /// matches a known hotkey action.
    /// </summary>
    private void UpdateMenuGestureText()
    {
        foreach (var topItem in MainMenu.Items.OfType<MenuItem>())
        {
            UpdateMenuItemGestures(topItem);
        }
    }

    private static readonly Dictionary<string, HotkeyAction> s_menuHeaderToAction = new(StringComparer.OrdinalIgnoreCase)
    {
        ["_New"] = HotkeyAction.NewFile,
        ["_Open File"] = HotkeyAction.OpenFile,
        ["Open _Folder"] = HotkeyAction.OpenFolder,
        ["Open _Project or Solution..."] = HotkeyAction.OpenProjectOrSolution,
        ["_Save"] = HotkeyAction.Save,
        ["Save _As..."] = HotkeyAction.SaveAs,
        ["_Close Tab"] = HotkeyAction.CloseTab,
        ["_Undo"] = HotkeyAction.Undo,
        ["_Redo"] = HotkeyAction.Redo,
        ["Cu_t"] = HotkeyAction.Cut,
        ["_Copy"] = HotkeyAction.Copy,
        ["_Paste"] = HotkeyAction.Paste,
        ["Go to _Definition"] = HotkeyAction.GoToDefinition,
        ["Find _References"] = HotkeyAction.FindReferences,
        ["Go To _Symbol..."] = HotkeyAction.GoToSymbol,
        ["Code _Actions"] = HotkeyAction.CodeActions,
        ["_Rename"] = HotkeyAction.Rename,
        ["_Extract Method"] = HotkeyAction.ExtractMethod,
        ["_Options"] = HotkeyAction.OpenOptions,
        ["E_xit"] = HotkeyAction.Exit,
        // Build menu header is now dynamic (BuildSelectedText binding), so no static lookup
        ["_Run Project"] = HotkeyAction.RunProject,
        ["_Cancel"] = HotkeyAction.CancelBuild,
    };

    private static void UpdateMenuItemGestures(MenuItem menuItem)
    {
        if (menuItem.Header is string header && s_menuHeaderToAction.TryGetValue(header, out var action))
        {
            menuItem.InputGestureText = HotkeyManager.GetGestureText(action);
        }

        foreach (var child in menuItem.Items.OfType<MenuItem>())
        {
            UpdateMenuItemGestures(child);
        }
    }

    private async void CodeEditor_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
        {
            return;
        }

        await _viewModel.GoToDefinitionAsync();
        e.Handled = true;
    }

    // ── Tab drag-drop reordering ──────────────────────────────────────

    private Point _tabDragStartPoint;
    private bool _isTabDragging;

    private void TabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not TabControl tabControl)
        {
            return;
        }

        switch (tabControl.SelectedItem)
        {
            case OpenFileTab fileTab:
                // A file tab was selected: hide the diff view (if shown) and
                // activate the file as usual.
                ShowFileEditorContent();
                _viewModel.SwitchToTab(fileTab);
                UpdatePreviewToolbar();
                break;

            case GitDiffTab diffTab:
                ShowDiffContent(diffTab);
                break;

            default:
                // Nothing selected (e.g., all tabs closed): fall back to the editor.
                ShowFileEditorContent();
                break;
        }
    }

    /// <summary>
    /// Shows the Git diff for the selected diff tab and hides the normal editor content.
    /// </summary>
    private void ShowDiffContent(GitDiffTab diffTab)
    {
        GitDiffPanel.SetDiff(diffTab.RelativePath, diffTab.OriginalText, diffTab.ModifiedText);
        GitDiffPanel.Visibility = Visibility.Visible;
        CodeEditor.Visibility = Visibility.Collapsed;
        MarkdownPreview.Visibility = Visibility.Collapsed;
        ImagePreview.Visibility = Visibility.Collapsed;
        MarkdownToolbar.Visibility = Visibility.Collapsed;
        ImageToolbar.Visibility = Visibility.Collapsed;
        EditorInfoBar.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Hides the Git diff view so the normal editor content is visible again.
    /// The specific editor view (source / markdown preview / image preview) is
    /// restored by <see cref="UpdatePreviewToolbar"/> after a file tab activates.
    /// </summary>
    private void ShowFileEditorContent()
    {
        GitDiffPanel.Visibility = Visibility.Collapsed;
        EditorInfoBar.Visibility = Visibility.Visible;
    }

    /// <summary>Closes a diff tab from its tab-strip close button.</summary>
    private void DiffTab_Close(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GitDiffTab diffTab })
        {
            _viewModel.CloseDiffTab(diffTab);
        }
    }

    private void TabItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _tabDragStartPoint = e.GetPosition(null);
        _isTabDragging = false;
    }

    private void TabItem_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Point position = e.GetPosition(null);
        Vector diff = _tabDragStartPoint - position;

        if (!_isTabDragging && (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                                Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance))
        {
            _isTabDragging = true;

            if (sender is TabItem tabItem && tabItem.DataContext is OpenFileTab draggedTab)
            {
                DragDrop.DoDragDrop(tabItem, draggedTab, DragDropEffects.Move);
            }
        }
    }

    /// <summary>
    /// Shows a drag-drop cursor while hovering over the tab strip.
    /// </summary>
    private void TabStrip_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(OpenFileTab)) is OpenFileTab)
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    /// <summary>
    /// Handles dropping a tab into a new position in the tab strip.
    /// </summary>
    private void TabStrip_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(OpenFileTab)) is not OpenFileTab draggedTab)
        {
            return;
        }

        // Find the tab item under the drop position
        TabControl tabControl = (TabControl)sender;
        Point dropPosition = e.GetPosition(tabControl);

        // Get the first TabItem's position and width to determine insertion index
        int targetIndex = -1;
        double accumulatedWidth = 0;

        for (int i = 0; i < tabControl.Items.Count; i++)
        {
            if (tabControl.ItemContainerGenerator.ContainerFromIndex(i) is TabItem tabItem)
            {
                double itemWidth = tabItem.ActualWidth;
                double itemMidpoint = accumulatedWidth + itemWidth / 2;

                if (dropPosition.X < itemMidpoint)
                {
                    targetIndex = i;
                    break;
                }

                accumulatedWidth += itemWidth;
            }
        }

        if (targetIndex < 0)
        {
            // Drop at the end — use the last valid index since ObservableCollection.Move
            // requires both indices to be in range (0 to Count-1) after removal.
            targetIndex = tabControl.Items.Count;
        }

        int currentIndex = _viewModel.OpenTabs.IndexOf(draggedTab);
        if (currentIndex < 0 || currentIndex == targetIndex)
        {
            return;
        }

        _viewModel.MoveTab(currentIndex, targetIndex);
        e.Handled = true;
    }

    private void ErrorList_NavigateRequested(object? sender, DiagnosticItem item)
    {
        _viewModel.NavigateToDiagnostic(item);
    }

    private async void ErrorList_FixRequested(object? sender, DiagnosticItem item)
    {
        await _viewModel.ApplyDiagnosticFixAsync(item);
    }

    private void FindReferencesPanel_NavigateRequested(object? sender, ReferenceItem item)
    {
        _viewModel.NavigateToReference(item);
    }

    private void FindReferencesPanel_PreviewRequested(object? sender, ReferenceItem? item)
    {
        _viewModel.UpdateReferencePeek(item);
    }

    private void GitChangesPanel_AddModelRequested(object? sender, EventArgs e)
    {
        string? model = AiChatPanel.CurrentModel;
        if (string.IsNullOrWhiteSpace(model))
        {
            return;
        }

        string marker = $"(Model: {model})";
        string current = _viewModel.GitCommitMessage;

        // Prepend the model marker to the beginning, followed by a newline.
        // Avoid duplicating a marker that is already the first line.
        string firstLine = current.Split('\n')[0].Trim();
        _viewModel.GitCommitMessage = string.Equals(firstLine, marker, StringComparison.Ordinal)
            ? current
            : string.IsNullOrEmpty(current)
                ? marker
                : marker + Environment.NewLine + current;
    }

    private void GitChangesPanel_FileOpenRequested(object? sender, GitChangesEntry entry)
    {
        _viewModel.OpenFileByPath(entry.FullPath);
    }

    private void GitChangesPanel_StageRequested(object? sender, GitChangesEntry entry)
    {
        _viewModel.StageFileCommand.Execute(entry);
    }

    private void GitChangesPanel_StageAllRequested(object? sender, EventArgs e)
    {
        _viewModel.StageAllCommand.Execute(null);
    }

    private void GitChangesPanel_UnstageRequested(object? sender, GitChangesEntry entry)
    {
        _viewModel.UnstageFileCommand.Execute(entry);
    }

    private void GitChangesPanel_UnstageAllRequested(object? sender, EventArgs e)
    {
        _viewModel.UnstageAllCommand.Execute(null);
    }

    private void GitChangesPanel_DiscardRequested(object? sender, GitChangesEntry entry)
    {
        _viewModel.DiscardFileCommand.Execute(entry);
    }

    private async void GitChangesPanel_DiffRequested(object? sender, GitChangesEntry entry)
    {
        var diff = await _viewModel.GetFileDiffAsync(entry.RelativePath);
        if (diff is null)
        {
            return;
        }

        // Open (or re-select) the diff as a tab in the main editor area.
        var diffTab = new GitDiffTab(diff.RelativePath, diff.OriginalText, diff.ModifiedText);
        GitDiffTab tab = _viewModel.OpenDiffTab(diffTab);
        if (EditorTabControl.SelectedItem == tab)
        {
            // The tab is already selected — refresh the visible diff content.
            ShowDiffContent(tab);
        }
        else
        {
            EditorTabControl.SelectedItem = tab;
        }
    }

    private void GitChangesPanel_AcceptCurrentConflictRequested(object? sender, GitChangesEntry entry)
    {
        _viewModel.AcceptCurrentConflictCommand.Execute(entry);
    }

    private void GitChangesPanel_AcceptIncomingConflictRequested(object? sender, GitChangesEntry entry)
    {
        _viewModel.AcceptIncomingConflictCommand.Execute(entry);
    }

    private void GitChangesPanel_AcceptBothConflictRequested(object? sender, GitChangesEntry entry)
    {
        _viewModel.AcceptBothConflictCommand.Execute(entry);
    }

    private void GitChangesPanel_GitignoreRequested(object? sender, GitChangesEntry entry)
    {
        _viewModel.GitignoreFileCommand.Execute(entry);
    }

    private async void TextView_MouseHover(object? sender, MouseEventArgs e)
    {
        if (_isQuickInfoPinned)
        {
            return;
        }

        var textView = CodeEditor.TextArea.TextView;
        var position = textView.GetPositionFloor(e.GetPosition(textView) + textView.ScrollOffset);
        if (position is null)
        {
            return;
        }

        var offset = CodeEditor.Document.GetOffset(position.Value.Location);
        var result = await _viewModel.GetQuickInfoAsync(offset);
        if (result is null || !IsMouseOverTextSpan(result.SpanStart, result.SpanEnd))
        {
            return;
        }

        ShowQuickInfoPopup(result, e.GetPosition(this));
    }

    private void TextView_MouseHoverStopped(object? sender, MouseEventArgs e)
    {
        if (!_isQuickInfoPinned)
        {
            ScheduleQuickInfoClose();
        }
    }

    private void TextView_ScrollOffsetChanged(object? sender, EventArgs e)
    {
        if (!_isQuickInfoPinned)
        {
            CloseQuickInfoPopup();
        }
    }

    private void ScheduleQuickInfoClose()
    {
        _quickInfoCloseTimer.Stop();
        _quickInfoCloseTimer.Start();
    }

    private void QuickInfoCloseTimer_Tick(object? sender, EventArgs e)
    {
        _quickInfoCloseTimer.Stop();

        if (_isQuickInfoPinned || _quickInfoPopup?.Child.IsMouseOver == true)
        {
            return;
        }

        if (IsMouseOverQuickInfoSpan())
        {
            _quickInfoCloseTimer.Start();
            return;
        }

        CloseQuickInfoPopup();
    }

    private bool IsMouseOverQuickInfoSpan()
    {
        return IsMouseOverTextSpan(_quickInfoSpanStart, _quickInfoSpanEnd);
    }

    private bool IsMouseOverTextSpan(int spanStart, int spanEnd)
    {
        if (spanStart < 0 || spanEnd < spanStart)
        {
            return false;
        }

        TextView textView = CodeEditor.TextArea.TextView;
        Point mousePosition = Mouse.GetPosition(textView);
        if (mousePosition.X < 0 || mousePosition.Y < 0 ||
            mousePosition.X > textView.ActualWidth || mousePosition.Y > textView.ActualHeight)
        {
            return false;
        }

        TextViewPosition? position = textView.GetPositionFloor(mousePosition + textView.ScrollOffset);
        if (position is null)
        {
            return false;
        }

        int offset = CodeEditor.Document.GetOffset(position.Value.Location);
        return offset >= spanStart && offset <= spanEnd;
    }

    private void ShowQuickInfoPopup(QuickInfoResult result, Point position)
    {
        CloseQuickInfoPopup();
        _quickInfoSpanStart = result.SpanStart;
        _quickInfoSpanEnd = result.SpanEnd;

        var border = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            MaxWidth = 600,
            CornerRadius = new CornerRadius(3)
        };

        if (Application.Current.TryFindResource(ThemeResourceKeys.TooltipBackground) is Brush bgBrush)
        {
            border.Background = bgBrush;
        }
        else
        {
            border.Background = SystemColors.InfoBrush;
        }

        if (Application.Current.TryFindResource(ThemeResourceKeys.TooltipBorder) is Brush borderBrush)
        {
            border.BorderBrush = borderBrush;
            border.BorderThickness = new Thickness(1);
        }

        Brush? defaultForeground = Application.Current.TryFindResource(ThemeResourceKeys.TooltipForeground) as Brush;

        var contentPanel = new StackPanel();

        // Render Roslyn quick info sections as syntax-colored text
        foreach (var section in result.Sections)
        {
            var textBlock = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New"),
                FontSize = 12,
                Margin = contentPanel.Children.Count > 0 ? new Thickness(0, 4, 0, 0) : default
            };

            if (defaultForeground is not null)
            {
                textBlock.Foreground = defaultForeground;
            }

            foreach (var part in section.TaggedParts)
            {
                var run = new Run(part.Text);
                string? themeKey = RoslynQuickInfoService.GetThemeKeyForTag(part.Tag);
                if (themeKey is not null && Application.Current.TryFindResource(themeKey) is Brush partBrush)
                {
                    run.Foreground = partBrush;
                }

                textBlock.Inlines.Add(run);
            }

            contentPanel.Children.Add(textBlock);
        }

        // Render diagnostic messages with severity coloring
        if (result.Diagnostics.Count > 0)
        {
            if (contentPanel.Children.Count > 0)
            {
                contentPanel.Children.Add(new Separator
                {
                    Margin = new Thickness(0, 4, 0, 4),
                    Opacity = 0.3
                });
            }

            foreach (var diag in result.Diagnostics)
            {
                var diagBlock = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New"),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 1, 0, 1)
                };

                string severityIcon = diag.Severity switch
                {
                    Microsoft.CodeAnalysis.DiagnosticSeverity.Error => "\u274C ",
                    Microsoft.CodeAnalysis.DiagnosticSeverity.Warning => "\u26A0\uFE0F ",
                    _ => "\u2139\uFE0F "
                };

                string severityThemeKey = diag.Severity switch
                {
                    Microsoft.CodeAnalysis.DiagnosticSeverity.Error => ThemeResourceKeys.DiagnosticErrorForeground,
                    Microsoft.CodeAnalysis.DiagnosticSeverity.Warning => ThemeResourceKeys.DiagnosticWarningForeground,
                    _ => ThemeResourceKeys.DiagnosticInfoForeground
                };

                var iconRun = new Run(severityIcon);
                var idRun = new Run($"{diag.Id}: ") { FontWeight = FontWeights.Bold };
                var msgRun = new Run(diag.Message);

                if (Application.Current.TryFindResource(severityThemeKey) is Brush diagBrush)
                {
                    idRun.Foreground = diagBrush;
                    iconRun.Foreground = diagBrush;
                }

                if (defaultForeground is not null)
                {
                    msgRun.Foreground = defaultForeground;
                }

                diagBlock.Inlines.Add(iconRun);
                diagBlock.Inlines.Add(idRun);
                diagBlock.Inlines.Add(msgRun);
                contentPanel.Children.Add(diagBlock);
            }
        }

        // Pin and Copy toolbar
        var plainText = result.ToPlainText();
        var toolbarPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var pinButton = new Button
        {
            Content = "\uD83D\uDCCC",
            ToolTip = "Pin tooltip",
            FontSize = 10,
            Padding = new Thickness(4, 1, 4, 1),
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        pinButton.Click += (_, _) =>
        {
            _isQuickInfoPinned = !_isQuickInfoPinned;
            pinButton.Content = _isQuickInfoPinned ? "\uD83D\uDCCC\u2714" : "\uD83D\uDCCC";
            pinButton.ToolTip = _isQuickInfoPinned ? "Unpin tooltip" : "Pin tooltip";
        };

        var copyButton = new Button
        {
            Content = "\uD83D\uDCCB",
            ToolTip = "Copy to clipboard",
            FontSize = 10,
            Padding = new Thickness(4, 1, 4, 1),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        copyButton.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(plainText);
                copyButton.Content = "\u2714";
            }
            catch
            {
                // Clipboard access can fail if locked by another process
            }
        };

        if (defaultForeground is not null)
        {
            pinButton.Foreground = defaultForeground;
            copyButton.Foreground = defaultForeground;
        }

        toolbarPanel.Children.Add(pinButton);
        toolbarPanel.Children.Add(copyButton);
        contentPanel.Children.Add(toolbarPanel);

        border.Child = contentPanel;
        border.MouseEnter += QuickInfoPopup_MouseEnter;
        border.MouseLeave += QuickInfoPopup_MouseLeave;

        _quickInfoPopup = new Popup
        {
            Child = border,
            Placement = PlacementMode.Relative,
            PlacementTarget = this,
            HorizontalOffset = position.X,
            VerticalOffset = position.Y + 16,
            AllowsTransparency = true,
            StaysOpen = true,
            IsOpen = true
        };
    }

    private void QuickInfoPopup_MouseEnter(object sender, MouseEventArgs e)
    {
        _quickInfoCloseTimer.Stop();
    }

    private void QuickInfoPopup_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isQuickInfoPinned)
        {
            ScheduleQuickInfoClose();
        }
    }

    private void OnCodeActionsReady(IReadOnlyList<Models.CodeActionItem> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        // Position the popup near the caret
        var caretPos = CodeEditor.TextArea.TextView.GetVisualPosition(
            CodeEditor.TextArea.Caret.Position,
            ICSharpCode.AvalonEdit.Rendering.VisualYPosition.LineBottom);
        var screenPoint = CodeEditor.TextArea.TextView.PointToScreen(caretPos);
        var windowPoint = PointFromScreen(screenPoint);

        CodeActionPopup.Show(items, this, windowPoint.X, windowPoint.Y);
    }

    private async void CodeActionLightBulb_ActionSelected(object? sender, Models.CodeActionItem item)
    {
        await _viewModel.ApplyCodeActionAsync(item);
        CodeEditor.TextArea.Focus();
    }

    private void CloseQuickInfoPopup()
    {
        _quickInfoCloseTimer.Stop();

        if (_quickInfoPopup is not null)
        {
            _quickInfoPopup.IsOpen = false;
            _quickInfoPopup = null;
        }

        _isQuickInfoPinned = false;
        _quickInfoSpanStart = -1;
        _quickInfoSpanEnd = -1;
    }

    // ── Inline Rename ──────────────────────────────────────────────────

    private void OnInlineRenameRequested(InlineRenameSession session)
    {
        // Subscribe to preview data for the affected-files popup
        session.PreviewReady += OnRenamePreviewReady;
        session.Cancelled += OnRenameSessionEnded;
        session.Committed += OnRenameSessionCommitted;
    }

    private void OnRenamePreviewReady(object? sender, IReadOnlyList<RenamePreviewItem> items)
    {
        if (items.Count <= 1)
        {
            // Single-file rename: no preview needed
            return;
        }

        ShowRenamePreviewPopup(items);
    }

    private void OnRenameSessionCommitted(object? sender, InlineRenameCommitArgs args)
    {
        CleanupRenameSessionHandlers(sender as InlineRenameSession);
        CloseRenamePreviewPopup();
        CodeEditor.TextArea.Focus();
    }

    private void OnRenameSessionEnded(object? sender, EventArgs e)
    {
        CleanupRenameSessionHandlers(sender as InlineRenameSession);
        CloseRenamePreviewPopup();
        CodeEditor.TextArea.Focus();
    }

    private static void CleanupRenameSessionHandlers(InlineRenameSession? session)
    {
        if (session is null)
        {
            return;
        }

        session.PreviewReady -= null; // detach is best-effort; session is being disposed
    }

    /// <summary>
    /// Shows a small popup near the editor caret listing the files that will be affected by the rename.
    /// </summary>
    private void ShowRenamePreviewPopup(IReadOnlyList<RenamePreviewItem> items)
    {
        CloseRenamePreviewPopup();

        var panel = new StackPanel { Margin = new Thickness(8) };

        var header = new TextBlock
        {
            Text = $"Rename will affect {items.Count} file(s):",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        };
        panel.Children.Add(header);

        foreach (RenamePreviewItem item in items)
        {
            var line = new TextBlock
            {
                Text = $"  {item.FileName}  ({item.OccurrenceCount} occurrence{(item.OccurrenceCount != 1 ? "s" : "")})",
                Margin = new Thickness(0, 1, 0, 1)
            };
            panel.Children.Add(line);
        }

        Brush? bg = Application.Current.TryFindResource(ThemeResourceKeys.RenamePreviewBackground) as Brush;
        Brush? fg = Application.Current.TryFindResource(ThemeResourceKeys.RenamePreviewForeground) as Brush;
        Brush? border = Application.Current.TryFindResource(ThemeResourceKeys.RenamePreviewBorder) as Brush;

        if (fg is not null)
        {
            header.Foreground = fg;
            foreach (var child in panel.Children.OfType<TextBlock>())
            {
                child.Foreground = fg;
            }
        }

        var container = new Border
        {
            Child = panel,
            Background = bg ?? Brushes.White,
            BorderBrush = border ?? Brushes.Gray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 6,
                ShadowDepth = 2,
                Opacity = 0.3
            }
        };

        // Position near the caret
        var caretPos = CodeEditor.TextArea.TextView.GetVisualPosition(
            CodeEditor.TextArea.Caret.Position,
            ICSharpCode.AvalonEdit.Rendering.VisualYPosition.LineBottom);
        var screenPoint = CodeEditor.TextArea.TextView.PointToScreen(caretPos);
        var windowPoint = PointFromScreen(screenPoint);

        _renamePreviewPopup = new Popup
        {
            Child = container,
            Placement = PlacementMode.Relative,
            PlacementTarget = this,
            HorizontalOffset = windowPoint.X,
            VerticalOffset = windowPoint.Y + 24,
            AllowsTransparency = true,
            StaysOpen = true,
            IsOpen = true
        };
    }

    private void CloseRenamePreviewPopup()
    {
        if (_renamePreviewPopup is not null)
        {
            _renamePreviewPopup.IsOpen = false;
            _renamePreviewPopup = null;
        }
    }

    private Credentials? RequestGitCredentials(string url, string usernameFromUrl, SupportedCredentialTypes types)
    {
        if ((types & SupportedCredentialTypes.UsernamePassword) == 0)
        {
            return null;
        }

        GitCredentialsWindow dialog = new() { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        return dialog.CredentialsProvider?.Invoke(url, usernameFromUrl, types);
    }

    private async void FileMenu_CloneRepository_Click(object sender, RoutedEventArgs e)
    {
        CloneRepositoryWindow dialog = new() { Owner = this };
        if (dialog.ShowDialog() != true || dialog.RepositoryUrl is null || dialog.DestinationPath is null)
        {
            return;
        }

        try
        {
            await _viewModel.GitService.CloneAsync(dialog.RepositoryUrl, dialog.DestinationPath);
            string? solution = Directory.EnumerateFiles(dialog.DestinationPath, "*.sln", SearchOption.TopDirectoryOnly).FirstOrDefault();
            string? project = Directory.EnumerateFiles(dialog.DestinationPath, "*.csproj", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (solution is not null)
            {
                await _viewModel.OpenSolutionByPathAsync(solution);
            }
            else if (project is not null)
            {
                await _viewModel.OpenProjectByPathAsync(project);
            }
            else
            {
                _viewModel.LoadProjectRoot(dialog.DestinationPath);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Clone Repository", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void FileMenu_NewProject_Click(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<ITemplateInfo> templates;
        try
        {
            templates = await _templateEngine.GetProjectTemplatesAsync();
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show($"Could not discover SDK templates:\n{ex.Message}", "New Project",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var dialogState = ShowNewProjectDialog(templates);
        if (dialogState is null)
        {
            return;
        }

        try
        {
            var projectDir = Path.Combine(dialogState.DestinationDirectory, dialogState.ProjectName);

            if (dialogState.CreateSolution)
            {
                await _templateEngine.CreateProjectAsync(
                    dialogState.Template,
                    dialogState.ProjectName,
                    projectDir,
                    dialogState.TargetFramework);

                var solutionPath = await _templateEngine.CreateSolutionAsync(
                    dialogState.ProjectName,
                    projectDir);

                await _viewModel.OpenSolutionByPathAsync(solutionPath);
                OpenFirstSourceFile(projectDir);
            }
            else
            {
                await _templateEngine.CreateProjectAsync(
                    dialogState.Template,
                    dialogState.ProjectName,
                    projectDir,
                    dialogState.TargetFramework);

                var csprojPath = Directory.EnumerateFiles(projectDir, "*.csproj").FirstOrDefault();
                if (!string.IsNullOrEmpty(csprojPath))
                {
                    await _viewModel.OpenProjectByPathAsync(csprojPath);
                }

                OpenFirstSourceFile(projectDir);
            }
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "New Project", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not create project:\n{ex.Message}", "New Project",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private NewProjectDialogState? ShowNewProjectDialog(IReadOnlyList<ITemplateInfo> templates)
    {
        if (templates.Count == 0)
        {
            MessageBox.Show("No project templates are available.\nEnsure the .NET SDK is installed.", "New Project",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        var dialog = new Window
        {
            Title = "New Project",
            Width = 520,
            Height = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = this
        };

        var rootPanel = new Grid { Margin = new Thickness(12) };
        rootPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        rootPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rootPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        AddLabel(rootPanel, "Name:", 0);
        var nameTextBox = new TextBox { Text = "MyProject", Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetRow(nameTextBox, 0);
        Grid.SetColumn(nameTextBox, 1);
        Grid.SetColumnSpan(nameTextBox, 2);
        rootPanel.Children.Add(nameTextBox);

        AddLabel(rootPanel, "Template:", 1);
        var displayItems = templates.Select(t => new TemplateDisplayItem(t)).ToList();

        // Default to the template the user picked last time (falls back to the first one).
        // displayItems is built from templates in the same order, so the index maps 1:1.
        int initialTemplateIndex = TemplateEngineService.FindTemplateIndexByShortName(
            templates,
            GeneralSettingsManager.LoadLastProjectTemplate());

        var templateCombo = new ComboBox
        {
            ItemsSource = displayItems,
            SelectedIndex = initialTemplateIndex,
            Margin = new Thickness(0, 0, 0, 8)
        };
        Grid.SetRow(templateCombo, 1);
        Grid.SetColumn(templateCombo, 1);
        Grid.SetColumnSpan(templateCombo, 2);
        rootPanel.Children.Add(templateCombo);

        var frameworkLabel = new TextBlock
        {
            Text = "Framework:",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 8)
        };
        Grid.SetRow(frameworkLabel, 2);
        Grid.SetColumn(frameworkLabel, 0);
        rootPanel.Children.Add(frameworkLabel);

        var frameworkCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetRow(frameworkCombo, 2);
        Grid.SetColumn(frameworkCombo, 1);
        Grid.SetColumnSpan(frameworkCombo, 2);
        rootPanel.Children.Add(frameworkCombo);

        void RefreshFrameworks()
        {
            if (templateCombo.SelectedItem is not TemplateDisplayItem item)
            {
                return;
            }

            var choices = TemplateEngineService.GetFrameworkChoices(item.Info);
            frameworkCombo.ItemsSource = choices.Count > 0 ? (IEnumerable<object>)choices : [new FrameworkChoice("(Default)", null)];

            // GetFrameworkChoices returns the list newest-first, so index 0 is the latest
            // target framework and is always pre-selected.
            frameworkCombo.SelectedIndex = 0;
            frameworkCombo.IsEnabled = choices.Count > 0;
        }

        templateCombo.SelectionChanged += (_, _) => RefreshFrameworks();
        RefreshFrameworks();

        AddLabel(rootPanel, "Location:", 3);
        var destinationTextBox = new TextBox
        {
            Text = GeneralSettingsManager.LoadDefaultProjectFolder(),
            Margin = new Thickness(0, 0, 8, 8)
        };
        Grid.SetRow(destinationTextBox, 3);
        Grid.SetColumn(destinationTextBox, 1);
        rootPanel.Children.Add(destinationTextBox);

        var browseButton = new Button
        {
            Content = "Browse...",
            Width = 90,
            Margin = new Thickness(0, 0, 0, 8)
        };
        browseButton.Click += (_, _) =>
        {
            var folderDialog = new OpenFolderDialog
            {
                Title = "Select Project Location",
                InitialDirectory = destinationTextBox.Text
            };

            if (folderDialog.ShowDialog() == true)
            {
                destinationTextBox.Text = folderDialog.FolderName;
            }
        };
        Grid.SetRow(browseButton, 3);
        Grid.SetColumn(browseButton, 2);
        rootPanel.Children.Add(browseButton);

        AddLabel(rootPanel, "Project path:", 4);
        TextBlock projectPathTextBlock = new TextBlock
        {
            Margin = new Thickness(0, 0, 0, 8),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(projectPathTextBlock, 4);
        Grid.SetColumn(projectPathTextBlock, 1);
        Grid.SetColumnSpan(projectPathTextBlock, 2);
        rootPanel.Children.Add(projectPathTextBlock);

        void RefreshProjectPathPreview()
        {
            string location = destinationTextBox.Text.Trim();
            string name = nameTextBox.Text.Trim();
            projectPathTextBlock.Text = string.IsNullOrWhiteSpace(location) || string.IsNullOrWhiteSpace(name)
                ? string.Empty
                : Path.Combine(location, name);
        }

        nameTextBox.TextChanged += (_, _) => RefreshProjectPathPreview();
        destinationTextBox.TextChanged += (_, _) => RefreshProjectPathPreview();
        RefreshProjectPathPreview();

        var createSolutionCheckBox = new CheckBox
        {
            Content = "Create solution (.sln)",
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 12)
        };
        Grid.SetRow(createSolutionCheckBox, 5);
        Grid.SetColumn(createSolutionCheckBox, 1);
        Grid.SetColumnSpan(createSolutionCheckBox, 2);
        rootPanel.Children.Add(createSolutionCheckBox);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        NewProjectDialogState? result = null;
        var createButton = new Button
        {
            Content = "Create",
            Width = 90,
            Margin = new Thickness(0, 0, 8, 0),
            IsDefault = true
        };
        createButton.Click += (_, _) =>
        {
            var name = nameTextBox.Text.Trim();
            var location = destinationTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                MessageBox.Show("Project name is required.", "New Project",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(location))
            {
                MessageBox.Show("Project location is required.", "New Project",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!Directory.Exists(location))
            {
                MessageBox.Show("Project location does not exist.", "New Project",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (templateCombo.SelectedItem is not TemplateDisplayItem selectedItem)
            {
                MessageBox.Show("Select a template.", "New Project",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            result = new NewProjectDialogState(
                name,
                selectedItem.Info,
                location,
                frameworkCombo.IsEnabled && frameworkCombo.SelectedItem is FrameworkChoice fc ? fc.Moniker : null,
                createSolutionCheckBox.IsChecked == true);

            // Remember the template so the next New Project dialog defaults to it.
            GeneralSettingsManager.SaveLastProjectTemplate(selectedItem.PrimaryShortName);

            dialog.DialogResult = true;
        };
        buttonPanel.Children.Add(createButton);

        var cancelButton = new Button
        {
            Content = "Cancel",
            Width = 90,
            IsCancel = true
        };
        buttonPanel.Children.Add(cancelButton);

        Grid.SetRow(buttonPanel, 6);
        Grid.SetColumn(buttonPanel, 1);
        Grid.SetColumnSpan(buttonPanel, 2);
        rootPanel.Children.Add(buttonPanel);

        dialog.Content = rootPanel;
        nameTextBox.Loaded += (_, _) =>
        {
            nameTextBox.Focus();
            nameTextBox.SelectAll();
        };

        return dialog.ShowDialog() == true ? result : null;
    }

    private static void AddLabel(Grid rootPanel, string text, int row)
    {
        var label = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 8)
        };

        Grid.SetRow(label, row);
        Grid.SetColumn(label, 0);
        rootPanel.Children.Add(label);
    }

    /// <summary>
    /// Opens the first <c>.cs</c> source file found in the given directory
    /// so the user lands in the editor immediately after project creation.
    /// </summary>
    private void OpenFirstSourceFile(string projectDirectory)
    {
        if (!Directory.Exists(projectDirectory))
        {
            return;
        }

        var firstSource = Directory.EnumerateFiles(projectDirectory, "*.cs", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

        if (!string.IsNullOrEmpty(firstSource))
        {
            _viewModel.OpenFileByPath(firstSource);
        }
    }

    // ── Editor context menu ────────────────────────────────────────────

    private void EditorContextMenu_Cut(object sender, RoutedEventArgs e) => CodeEditor.Cut();
    private void EditorContextMenu_Copy(object sender, RoutedEventArgs e) => CodeEditor.Copy();
    private void EditorContextMenu_Paste(object sender, RoutedEventArgs e) => CodeEditor.Paste();
    private void EditorContextMenu_Undo(object sender, RoutedEventArgs e) => CodeEditor.Undo();
    private void EditorContextMenu_Redo(object sender, RoutedEventArgs e) => CodeEditor.Redo();

    private async void EditorContextMenu_GoToDefinition(object sender, RoutedEventArgs e)
    {
        await _viewModel.GoToDefinitionAsync();
    }

    private async void EditorContextMenu_FindReferences(object sender, RoutedEventArgs e)
    {
        await _viewModel.FindReferencesAsync();
    }

    private async void EditorContextMenu_CodeActions(object sender, RoutedEventArgs e)
    {
        await _viewModel.ShowCodeActionsAsync();
    }

    private async void EditorContextMenu_Rename(object sender, RoutedEventArgs e)
    {
        await _viewModel.RenameSymbolAsync();
    }

    private async void EditorContextMenu_ExtractMethod(object sender, RoutedEventArgs e)
    {
        await _viewModel.ExtractMethodAsync();
    }

    private void EditorContextMenu_AskAboutSelection(object sender, RoutedEventArgs e)
    {
        var selection = CodeEditor.SelectedText;
        if (string.IsNullOrWhiteSpace(selection))
        {
            MessageBox.Show("Select some code first, then try 'Ask AI About Selection'.", "No Selection",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var filePath = _viewModel.ActiveTab?.FilePath;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            MessageBox.Show("No active file is open.", "Ask AI About Selection",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectionStart = CodeEditor.SelectionStart;
        var selectionEnd = selectionStart + CodeEditor.SelectionLength;

        var diagnostics = _viewModel.DiagnosticItems
            .Where(d => d.FilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase))
            .Where(d => d.EndOffset >= selectionStart && d.StartOffset <= selectionEnd)
            .OrderBy(d => d.StartOffset)
            .Take(20)
            .ToList();

        AiChatPanel.AskAboutSelection(filePath, selection, diagnostics);
        ShowLayoutAnchorable(AiChatAnchorable);
        AiChatPanel.FocusInput();
    }

    // ── Explorer panel actions ────────────────────────────────────────

    /// <summary>
    /// Handles requests from the explorer panel (open / delete / rename / new
    /// folder / new file / refresh / template lookup) by delegating to the view model.
    /// </summary>
    private void ExplorerPanel_ActionRequested(object sender, ExplorerActionEventArgs e)
    {
        switch (e.Action)
        {
            case ExplorerAction.Open:
                _viewModel.OpenExplorerItems(e.Items);
                break;

            case ExplorerAction.Delete:
                _viewModel.DeleteExplorerItems(e.Items);
                break;

            case ExplorerAction.Rename:
                if (e.Items.Count > 0)
                {
                    _viewModel.RenameExplorerItem(e.Items[0]);
                }
                break;

            case ExplorerAction.NewFolder:
                _viewModel.CreateNewFolder(e.Items.Count > 0 ? e.Items[0] : null);
                break;

            case ExplorerAction.NewBlankFile:
                _viewModel.CreateBlankFile(e.Items.Count > 0 ? e.Items[0] : null);
                break;

            case ExplorerAction.NewFileFromTemplate:
                _viewModel.CreateFileFromTemplate(e.TemplateName ?? string.Empty, e.Items.Count > 0 ? e.Items[0] : null);
                break;

            case ExplorerAction.Refresh:
                _viewModel.RefreshExplorerItems();
                break;

            case ExplorerAction.RequestTemplates:
                try
                {
                    e.Templates = _viewModel.GetExplorerFileTemplates();
                }
                catch (IOException ex)
                {
                    MessageBox.Show($"Could not load templates:\n{ex.Message}", "Template Error",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch (JsonException ex)
                {
                    MessageBox.Show($"Template file is invalid JSON:\n{ex.Message}", "Template Error",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
                break;

            case ExplorerAction.Gitignore:
                try
                {
                    foreach (var item in e.Items)
                    {
                        if (_viewModel.GitService.IsRepositoryOpen &&
                            _viewModel.GitService.TryGetRelativePath(item.FullPath, out var relativePath) &&
                            !string.IsNullOrEmpty(relativePath))
                        {
                            _viewModel.GitService.AddToGitIgnore(relativePath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Could not add to .gitignore:\n{ex.Message}", "Git Ignore Error",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
                break;
        }
    }

    // ── Tab strip context menu ─────────────────────────────────────────

    private void TabContextMenu_Close(object sender, RoutedEventArgs e)
    {
        if (GetTabFromContextMenu(sender) is { } tab)
        {
            _viewModel.CloseTabCommand.Execute(tab);
        }
    }

    private void TabContextMenu_CloseOthers(object sender, RoutedEventArgs e)
    {
        if (GetTabFromContextMenu(sender) is not { } keepTab)
        {
            return;
        }

        foreach (var tab in _viewModel.OpenTabs.Where(t => t != keepTab).ToList())
        {
            _viewModel.CloseTabCommand.Execute(tab);
        }
    }

    private void TabContextMenu_CloseAll(object sender, RoutedEventArgs e)
    {
        foreach (var tab in _viewModel.OpenTabs.ToList())
        {
            _viewModel.CloseTabCommand.Execute(tab);
        }
    }

    private void TabContextMenu_CopyPath(object sender, RoutedEventArgs e)
    {
        if (GetTabFromContextMenu(sender) is { } tab && !string.IsNullOrEmpty(tab.FilePath))
        {
            Clipboard.SetText(tab.FilePath);
        }
    }

    private static OpenFileTab? GetTabFromContextMenu(object sender)
    {
        if (sender is MenuItem menuItem
            && menuItem.Parent is ContextMenu contextMenu
            && contextMenu.PlacementTarget is FrameworkElement fe)
        {
            return fe.DataContext as OpenFileTab;
        }

        return null;
    }

    /// <summary>
    /// Simple ICommand wrapper for async actions used by input bindings.
    /// </summary>
    private sealed class RelayInputCommand : ICommand
    {
        private readonly Func<Task> _execute;

        public RelayInputCommand(Func<Task> execute)
        {
            _execute = execute;
        }

        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter) => await _execute();
    }

    private sealed record NewProjectDialogState(
        string ProjectName,
        ITemplateInfo Template,
        string DestinationDirectory,
        string? TargetFramework,
        bool CreateSolution);

    /// <summary>
    /// Wraps <see cref="ITemplateInfo"/> for display in a combo box.
    /// </summary>
    private sealed record TemplateDisplayItem(ITemplateInfo Info)
    {
        /// <summary>
        /// The template's primary short name (e.g. <c>console</c>), used as the stable key
        /// for remembering the user's last-used template.
        /// </summary>
        public string PrimaryShortName => Info.ShortNameList.Count > 0 ? Info.ShortNameList[0] : "";

        public override string ToString() => $"{Info.Name} ({PrimaryShortName})";
    }

    private void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeSelector.SelectedItem is not ThemeOption selected)
            return;

        _themeManager.CurrentTheme = selected;
        DockManager.Theme = selected.AvalonDockTheme;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Maximized;

    private void OnRestoreDownClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Normal;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
