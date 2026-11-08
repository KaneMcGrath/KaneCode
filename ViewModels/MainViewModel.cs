using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Search;
using KaneCode.Controls;
using KaneCode.Infrastructure;
using KaneCode.Models;
using KaneCode.Services;
using KaneCode.Theming;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AvalonTextDocument = ICSharpCode.AvalonEdit.Document.TextDocument;

namespace KaneCode.ViewModels;

/// <summary>
/// Main view model that orchestrates project loading, file opening, editing, and saving.
/// </summary>
internal sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private enum BuildOperation
    {
        None,
        Build,
        Run
    }

    private TextEditor? _editor;
    private bool _isActivating;

    private readonly RoslynWorkspaceService _roslynService = new();
    private readonly RoslynCompletionProvider _completionProvider;
    private readonly RoslynNavigationService _navigationService;
    private readonly RoslynQuickInfoService _quickInfoService;
    private readonly RoslynSignatureHelpService _signatureHelpService;
    private readonly RoslynCodeActionService _codeActionService;
    private readonly RoslynRefactoringService _refactoringService;
    private readonly BuildService _buildService = new();
    private readonly GitService _gitService = new();

    /// <summary>
    /// Repository of the worktree currently shown in the Git Changes panel, when that
    /// worktree is not the one the IDE has loaded. Null while the panel shows the
    /// workspace worktree.
    /// </summary>
    private GitService? _viewedWorktreeGitService;

    /// <summary>Exposes the build service for agent tool registration.</summary>
    internal BuildService BuildService => _buildService;
    /// <summary>Exposes the Git service for agent tool registration.</summary>
    internal GitService GitService => _gitService;
    /// <summary>Exposes the Roslyn workspace service for agent tool registration.</summary>
    internal RoslynWorkspaceService RoslynService => _roslynService;
    /// <summary>Exposes the theme manager for OptionsWindow creation.</summary>
    internal ThemeManager? ThemeManager { get; set; }

    /// <summary>
    /// Git service backing the Git Changes panel. This is the selected worktree's
    /// repository while another worktree is being inspected, and the IDE workspace
    /// repository otherwise. Agent tools and the editor gutter always use
    /// <see cref="_gitService"/> so they stay bound to the loaded workspace.
    /// </summary>
    private GitService ChangesGitService => _viewedWorktreeGitService ?? _gitService;
    private readonly TemplateService _templateService = new();
    private RoslynClassificationColorizer? _classificationColorizer;
    private RoslynDiagnosticRenderer? _diagnosticRenderer;
    private GitChangeMargin? _gitGutterMargin;
    private LightBulbMargin? _lightBulbMargin;
    private SearchPanel? _searchPanel;
    private CompletionWindow? _completionWindow;
    private OverloadInsightWindow? _insightWindow;
    private readonly BackgroundAnalysisScheduler _analysisScheduler;
    private CancellationTokenSource? _navigationCts;
    private CancellationTokenSource? _findReferencesCts;
    private CancellationTokenSource? _quickInfoCts;
    private CancellationTokenSource? _signatureHelpCts;
    private CancellationTokenSource? _codeActionsCts;
    private CancellationTokenSource? _renameCts;
    private InlineRenameSession? _inlineRenameSession;
    private CancellationTokenSource? _lightBulbCts;
    private int _lightBulbLastLine;
    private CancellationTokenSource? _loadCts;
    private FileSystemWatcher? _explorerWatcher;
    private FileSystemWatcher? _projectFileWatcher;
    private FileSystemWatcher? _gitStatusWatcher;
    private CancellationTokenSource? _explorerRefreshCts;
    private CancellationTokenSource? _projectFileRefreshCts;
    private CancellationTokenSource? _gitStatusRefreshCts;

    /// <summary>Debounces git-gutter recomputation so typing does not diff the whole file per keystroke.</summary>
    private CancellationTokenSource? _gitGutterCts;

    /// <summary>The <see cref="AvalonTextDocument"/> whose <see cref="AvalonTextDocument.Changed"/> event is currently subscribed.</summary>
    private AvalonTextDocument? _documentChangeSubscribedDocument;

    /// <summary>Last ordered diagnostic list shown in the error list, to avoid repopulating when unchanged.</summary>
    private List<DiagnosticItem> _lastDiagnosticItems = [];

    /// <summary>Document range covered by the last classification result, used to re-classify on scroll-out.</summary>
    private (int Start, int End)? _lastClassifiedBounds;
    private bool _isLoadingProject;
    private bool _isUpdatingSelectedBranch;
    private bool _isUpdatingSelectedWorktree;
    private CancellationTokenSource? _loadingStatusClearCts;
    private string? _loadedProjectOrSolutionPath;
    private List<string> _loadedSolutionProjectPaths = [];

    /// <summary>Exposes the loaded project or solution path for external tooling.</summary>
    internal string? LoadedProjectOrSolutionPath => _loadedProjectOrSolutionPath;

    /// <summary>
    /// Gets the path that represents the currently loaded workspace. Project and
    /// solution loads retain their file path, while folder-only loads use the folder
    /// root so path-aware agent features resolve from the opened folder.
    /// </summary>
    internal string? LoadedWorkspacePath => ResolveLoadedWorkspacePath(
        _loadedProjectOrSolutionPath,
        ProjectRootPath);

    internal static string? ResolveLoadedWorkspacePath(
        string? loadedProjectOrSolutionPath,
        string? projectRootPath)
    {
        return !string.IsNullOrWhiteSpace(loadedProjectOrSolutionPath)
            ? loadedProjectOrSolutionPath
            : projectRootPath;
    }

    /// <summary>Exposes the list of project paths when a solution is loaded.</summary>
    internal IReadOnlyList<string> LoadedSolutionProjectPaths => _loadedSolutionProjectPaths;
    private BuildOperation _activeBuildOperation;
    private readonly RecentProjectsManager _recentProjectsManager = new();

    /// <summary>
    /// Available build configurations (Debug, Release).
    /// </summary>
    public string[] AvailableConfigurations { get; } = ["Debug", "Release"];

    private string _selectedConfiguration = "Debug";
    /// <summary>
    /// Gets or sets the selected build configuration (Debug or Release).
    /// </summary>
    public string SelectedConfiguration
    {
        get => _selectedConfiguration;
        set
        {
            if (SetProperty(ref _selectedConfiguration, value))
            {
                OnPropertyChanged(nameof(BuildSelectedText));
                OnPropertyChanged(nameof(RunCommandText));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>
    /// Available build targets: the solution (if loaded) plus all .csproj files in the solution.
    /// When a single project is loaded, contains just that project.
    /// </summary>
    public ObservableCollection<BuildTargetItem> BuildTargets { get; } = [];

    private BuildTargetItem? _selectedBuildTarget;
    /// <summary>
    /// Gets or sets the currently selected build target (solution or project).
    /// Defaults to the solution when a solution is loaded, or the project when a single project is loaded.
    /// </summary>
    public BuildTargetItem? SelectedBuildTarget
    {
        get => _selectedBuildTarget;
        set
        {
            if (SetProperty(ref _selectedBuildTarget, value))
            {
                OnPropertyChanged(nameof(BuildSelectedText));
                CommandManager.InvalidateRequerySuggested();
                RefreshLaunchProfiles();
            }
        }
    }

    /// <summary>
    /// Menu text for the Build command showing the selected target name and configuration.
    /// </summary>
    public string BuildSelectedText
    {
        get
        {
            var name = _selectedBuildTarget?.DisplayName ?? "(No target)";
            var config = _selectedConfiguration;
            return $"Build _{name} ({config})";
        }
    }
    private bool _isOperationCancellationRequested;
    private bool _isProjectRunInProgress;
    private string? _runningProjectPath;

    /// <summary>
    /// Remembers the user's selected launch profile per runnable project path
    /// (keyed case-insensitively) so each project keeps its own choice while the
    /// IDE is open. The value is the profile name; removal means "use default".
    /// </summary>
    private readonly Dictionary<string, string> _selectedProfileNameByProject = new(StringComparer.OrdinalIgnoreCase);

    public MainViewModel()
    {
        Debugger = new DebuggerViewModel(PrepareDebugLaunchAsync, () => !_buildService.IsRunning, NavigateToFileLine);
        ToggleBreakpointCommand = new RelayCommand(_ => ToggleDebugBreakpoint(), _ => ActiveTab is not null && _editor is not null && File.Exists(ActiveTab.FilePath));
        RunToCursorCommand = new RelayCommand(async _ => await Debugger.GuardAsync(() => Debugger.RunToCursorAsync(ActiveTab!.FilePath, _editor!.TextArea.Caret.Line)),
            _ => Debugger.CanInspect && ActiveTab is not null && _editor is not null);
        _completionProvider = new RoslynCompletionProvider(_roslynService);
        _navigationService = new RoslynNavigationService(_roslynService);
        _quickInfoService = new RoslynQuickInfoService(_roslynService);
        _signatureHelpService = new RoslynSignatureHelpService(_roslynService);
        _codeActionService = new RoslynCodeActionService(_roslynService);
        _refactoringService = new RoslynRefactoringService(_roslynService);
        _analysisScheduler = new BackgroundAnalysisScheduler(_roslynService);
        _analysisScheduler.ClassificationCompleted += OnClassificationCompleted;
        _analysisScheduler.DiagnosticsCompleted += OnDiagnosticsCompleted;

        NewFileCommand = new RelayCommand(_ => NewFile());
        OpenFileCommand = new RelayCommand(_ => OpenFile());
        OpenFolderCommand = new RelayCommand(_ => OpenFolder());
        OpenProjectOrSolutionCommand = new RelayCommand(_ => OpenProjectOrSolution(), _ => !_isLoadingProject);
        SaveCommand = new RelayCommand(_ => Save(), _ => ActiveTab is not null);
        SaveAsCommand = new RelayCommand(_ => SaveAs(), _ => ActiveTab is not null);
        UndoCommand = new RelayCommand(_ => _editor?.Undo(), _ => _editor?.CanUndo == true);
        RedoCommand = new RelayCommand(_ => _editor?.Redo(), _ => _editor?.CanRedo == true);
        CutCommand = new RelayCommand(_ => _editor?.Cut(), _ => _editor is not null);
        CopyCommand = new RelayCommand(_ => _editor?.Copy(), _ => _editor is not null);
        PasteCommand = new RelayCommand(_ => _editor?.Paste(), _ => _editor is not null);
        FindCommand = new RelayCommand(_ => ShowFindPanel(), _ => _editor is not null);
        ReplaceCommand = new RelayCommand(_ => ShowReplacePanel(), _ => _editor is not null);
        GoToDefinitionCommand = new RelayCommand(async _ => await GoToDefinitionAsync(), _ => CanGoToDefinition());
        GoToImplementationCommand = new RelayCommand(async _ => await GoToImplementationAsync(), _ => CanGoToDefinition());
        GoToDerivedTypesCommand = new RelayCommand(async _ => await GoToDerivedTypesAsync(), _ => CanGoToDefinition());
        FindReferencesCommand = new RelayCommand(async _ => await FindReferencesAsync(), _ => CanGoToDefinition());
        GoToSymbolCommand = new RelayCommand(async _ => await GoToSymbolAsync(), _ => CanSearchSymbols());
        CloseTabCommand = new RelayCommand(param => CloseTab(param as OpenFileTab), _ => ActiveTab is not null);
        ExitCommand = new RelayCommand(_ => ExitApplication());
        OpenOptionsCommand = new RelayCommand(_ => OpenOptions());
        BuildCommand = new RelayCommand(_ => _ = BuildProjectAsync(), _ => CanBuild());
        RunCommand = new RelayCommand(_ => ExecuteRunCommand(), _ => CanRunProject());
        CancelBuildCommand = new RelayCommand(_ => CancelBuild(), _ => _buildService.IsRunning);
        SelectBuildTargetCommand = new RelayCommand(param => SelectBuildTarget(param as BuildTargetItem));
        CodeActionsCommand = new RelayCommand(async _ => await ShowCodeActionsAsync(), _ => CanGoToDefinition());
        GenerateMissingMembersCommand = new RelayCommand(async _ => await GenerateMissingMembersAsync(), _ => CanGoToDefinition());
        RenameCommand = new RelayCommand(async _ => await RenameSymbolAsync(), _ => CanGoToDefinition());
        ExtractMethodCommand = new RelayCommand(async _ => await ExtractMethodAsync(), _ => CanExtractMethod());
        DeleteExplorerItemCommand = new RelayCommand(param => DeleteExplorerItem(param as ProjectItem));
        RenameExplorerItemCommand = new RelayCommand(param => RenameExplorerItem(param as ProjectItem));
        NewFolderCommand = new RelayCommand(param => CreateNewFolder(param as ProjectItem));
        RefreshGitStatusCommand = new RelayCommand(_ => RefreshGitStatus(), _ => _gitService.IsRepositoryOpen);
        InitializeGitRepositoryCommand = new RelayCommand(_ => InitializeGitRepository(), _ => CanInitializeGitRepository);
        StageFileCommand   = new RelayCommand(param => ExecuteGitOperation(() => ChangesGitService.StageFile(AsRelativePath(param))), _ => _gitService.IsRepositoryOpen);
        StageAllCommand    = new RelayCommand(_ => ExecuteGitOperation(() => ChangesGitService.StageAll()), _ => _gitService.IsRepositoryOpen);
        UnstageFileCommand = new RelayCommand(param => ExecuteGitOperation(() => ChangesGitService.UnstageFile(AsRelativePath(param))), _ => _gitService.IsRepositoryOpen);
        UnstageAllCommand  = new RelayCommand(_ => ExecuteGitOperation(() => ChangesGitService.UnstageAll()), _ => _gitService.IsRepositoryOpen);
        DiscardFileCommand = new RelayCommand(param => DiscardFile(param as GitChangesEntry), _ => _gitService.IsRepositoryOpen);
        AcceptCurrentConflictCommand = new RelayCommand(param => ResolveConflict(param as GitChangesEntry, GitConflictResolution.AcceptCurrent), _ => _gitService.IsRepositoryOpen);
        AcceptIncomingConflictCommand = new RelayCommand(param => ResolveConflict(param as GitChangesEntry, GitConflictResolution.AcceptIncoming), _ => _gitService.IsRepositoryOpen);
        AcceptBothConflictCommand = new RelayCommand(param => ResolveConflict(param as GitChangesEntry, GitConflictResolution.AcceptBoth), _ => _gitService.IsRepositoryOpen);
        GitignoreFileCommand = new RelayCommand(param => ExecuteGitOperation(() => ChangesGitService.AddToGitIgnore(AsRelativePath(param))), _ => _gitService.IsRepositoryOpen);
        CommitCommand = new RelayCommand(async _ => await CommitChangesAsync(), _ => _gitService.IsRepositoryOpen);
        CommitGitChangesCommand = new RelayCommand(
            async _ => await CommitChangesFromPanelAsync(),
            _ => CanCommitGitChanges(_gitService.IsRepositoryOpen, UnstagedChanges.Count, StagedChanges.Count, GitCommitMessage));
        CreateBranchCommand = new RelayCommand(async _ => await CreateBranchAsync(), _ => _gitService.IsRepositoryOpen);
        DeleteBranchCommand = new RelayCommand(async _ => await DeleteBranchAsync(), _ => _gitService.IsRepositoryOpen);
        FetchCommand = new RelayCommand(async _ => await FetchAsync(), _ => _gitService.IsRepositoryOpen);
        PullCommand = new RelayCommand(async _ => await PullAsync(), _ => _gitService.IsRepositoryOpen);
        PushCommand = new RelayCommand(async _ => await PushAsync(), _ => _gitService.IsRepositoryOpen);
        UseWorktreeCommand = new RelayCommand(
            async param => await UseWorktreeAsync(param as GitWorktreeInfo),
            param => param is GitWorktreeInfo worktree && !worktree.IsWorkspace && !_isLoadingProject);
        OpenRecentProjectCommand = new RelayCommand(param => OpenRecentProject(param as RecentProjectItem));
        RemoveRecentProjectCommand = new RelayCommand(param => RemoveRecentProject(param as RecentProjectItem));
        ClearRecentProjectsCommand = new RelayCommand(_ => ClearRecentProjects());

        _recentProjectsManager.PopulateCollection(RecentProjects);

        _buildService.OutputReceived += OnBuildOutputReceived;
        _buildService.ProcessExited += OnBuildProcessExited;
        _gitService.StatusChanged += OnGitStatusChanged;

        // Mirror file tabs and diff tabs into the combined editor tab strip.
        OpenTabs.CollectionChanged += OnOpenTabsChanged;
        DiffTabs.CollectionChanged += OnDiffTabsChanged;

        // Seed the run profile dropdown with the default fallback entry so the
        // run button always has something meaningful to display before a project loads.
        RefreshLaunchProfiles();
    }

    public ICommand NewFileCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand OpenProjectOrSolutionCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand SaveAsCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public ICommand CutCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand FindCommand { get; }
    public ICommand ReplaceCommand { get; }
    public ICommand GoToDefinitionCommand { get; }
    public ICommand GoToImplementationCommand { get; }
    public ICommand GoToDerivedTypesCommand { get; }
    public ICommand FindReferencesCommand { get; }
    public ICommand GoToSymbolCommand { get; }
    public ICommand CloseTabCommand { get; }
    public ICommand ExitCommand { get; }
    public ICommand OpenOptionsCommand { get; }
    public ICommand BuildCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand CancelBuildCommand { get; }
    public ICommand SelectBuildTargetCommand { get; }
    public ICommand CodeActionsCommand { get; }
    public ICommand GenerateMissingMembersCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand ExtractMethodCommand { get; }
    public ICommand DeleteExplorerItemCommand { get; }
    public ICommand RenameExplorerItemCommand { get; }
    public ICommand NewFolderCommand { get; }
    public ICommand RefreshGitStatusCommand { get; }
    public ICommand InitializeGitRepositoryCommand { get; }
    public ICommand StageFileCommand { get; }
    public ICommand StageAllCommand { get; }
    public ICommand UnstageFileCommand { get; }
    public ICommand UnstageAllCommand { get; }
    public ICommand DiscardFileCommand { get; }
    public ICommand GitignoreFileCommand { get; }
    public ICommand AcceptCurrentConflictCommand { get; }
    public ICommand AcceptIncomingConflictCommand { get; }
    public ICommand AcceptBothConflictCommand { get; }
    public ICommand CommitCommand { get; }
    public ICommand CommitGitChangesCommand { get; }
    public ICommand CreateBranchCommand { get; }
    public ICommand DeleteBranchCommand { get; }
    public ICommand FetchCommand { get; }
    public ICommand PullCommand { get; }
    public ICommand PushCommand { get; }

    /// <summary>Switches the IDE workspace to the worktree passed as the command parameter.</summary>
    public ICommand UseWorktreeCommand { get; }
    public ICommand OpenRecentProjectCommand { get; }
    public ICommand RemoveRecentProjectCommand { get; }
    public ICommand ClearRecentProjectsCommand { get; }

    /// <summary>
    /// Recently opened projects, solutions, and folders, ordered by most recent first.
    /// </summary>
    public ObservableCollection<RecentProjectItem> RecentProjects { get; } = [];

    private ObservableCollection<ProjectItem> _projectItems = [];
    public ObservableCollection<ProjectItem> ProjectItems
    {
        get => _projectItems;
        private set => SetProperty(ref _projectItems, value);
    }

    private string? _projectRootPath;
    public string? ProjectRootPath
    {
        get => _projectRootPath;
        private set
        {
            if (SetProperty(ref _projectRootPath, value))
            {
                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(CanInitializeGitRepository));
            }
        }
    }

    private string? _loadingStatus;
    /// <summary>Status text shown during project/solution loading.</summary>
    public string? LoadingStatus
    {
        get => _loadingStatus;
        private set
        {
            if (SetProperty(ref _loadingStatus, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public ObservableCollection<OpenFileTab> OpenTabs { get; } = [];

    /// <summary>
    /// Git diff tabs shown in the main editor area, opened on demand (e.g., from the
    /// Git Changes panel) instead of in a permanently docked panel.
    /// </summary>
    public ObservableCollection<GitDiffTab> DiffTabs { get; } = [];

    /// <summary>
    /// Combined tab collection bound to the editor tab strip: every open file tab
    /// followed by any open diff tabs. Kept in sync with <see cref="OpenTabs"/> and
    /// <see cref="DiffTabs"/> so the tab strip shows both kinds of tabs.
    /// </summary>
    public ObservableCollection<object> EditorTabs { get; } = [];

    /// <summary>
    /// Build/run/test events displayed in the Build Output panel. Each event keeps
    /// its own lines so the panel can show every event in a separate text area,
    /// separated from previous events by a horizontal rule.
    /// </summary>
    public ObservableCollection<BuildOutputEvent> BuildOutputEvents { get; } = [];

    private BuildOutputEvent? _activeBuildOutputEvent;

    private string _buildSummary = string.Empty;
    /// <summary>Summary text shown in the Build Output panel header.</summary>
    public string BuildSummary
    {
        get => _buildSummary;
        private set => SetProperty(ref _buildSummary, value);
    }

    /// <summary>
    /// Diagnostics shown in the error list panel, updated after each analysis pass.
    /// </summary>
    public ObservableCollection<DiagnosticItem> DiagnosticItems { get; } = [];

    /// <summary>
    /// References shown in the Find References panel.
    /// </summary>
    public ObservableCollection<ReferenceItem> ReferenceItems { get; } = [];

    private string _findReferencesStatusText = string.Empty;
    /// <summary>Status text shown in the Find References panel header.</summary>
    public string FindReferencesStatusText
    {
        get => _findReferencesStatusText;
        private set => SetProperty(ref _findReferencesStatusText, value);
    }

    private string _referencePeekHeaderText = "Select a result to preview";
    /// <summary>Header text shown above the inline peek definition preview.</summary>
    public string ReferencePeekHeaderText
    {
        get => _referencePeekHeaderText;
        private set => SetProperty(ref _referencePeekHeaderText, value);
    }

    private string _referencePeekContentText = string.Empty;
    /// <summary>Inline preview text shown for the currently selected navigation result.</summary>
    public string ReferencePeekContentText
    {
        get => _referencePeekContentText;
        private set => SetProperty(ref _referencePeekContentText, value);
    }

    /// <summary>Files with unstaged working-directory changes, shown in the Git Changes panel.</summary>
    public ObservableCollection<GitChangesEntry> UnstagedChanges { get; } = [];

    /// <summary>Files with staged index changes, shown in the Git Changes panel.</summary>
    public ObservableCollection<GitChangesEntry> StagedChanges { get; } = [];

    /// <summary>Commit history rows shown in the Git Log panel.</summary>
    public ObservableCollection<GitCommitLogItem> GitCommitHistory { get; } = [];

    /// <summary>Local Git branches available for checkout, shown in the Git Changes panel branch selector.</summary>
    public ObservableCollection<string> GitBranches { get; } = [];

    /// <summary>
    /// Worktrees of the open repository, shown in the Git Changes panel worktree selector
    /// and in the Git menu. Linked worktrees include the isolated ones agents work in.
    /// </summary>
    public ObservableCollection<GitWorktreeInfo> GitWorktrees { get; } = [];

    private string _gitChangesStatusText = string.Empty;
    /// <summary>Summary text shown in the Git Changes panel header.</summary>
    public string GitChangesStatusText
    {
        get => _gitChangesStatusText;
        private set => SetProperty(ref _gitChangesStatusText, value);
    }

    private string _gitLogStatusText = string.Empty;
    /// <summary>Summary text shown in the Git Log panel header.</summary>
    public string GitLogStatusText
    {
        get => _gitLogStatusText;
        private set => SetProperty(ref _gitLogStatusText, value);
    }

    public bool CanInitializeGitRepository => !string.IsNullOrWhiteSpace(ProjectRootPath) && !_gitService.IsRepositoryOpen;

    public string GitRepositoryStatusText => _gitService.IsRepositoryOpen
        ? $"Branch: {_gitService.CurrentBranchName ?? "(detached)"}"
        : "No repository";

    public bool IsGitRepositoryOpen => _gitService.IsRepositoryOpen;

    public string GitCommitButtonText => GetGitCommitButtonText(StagedChanges.Count);

    private string _gitCommitMessage = string.Empty;
    public string GitCommitMessage
    {
        get => _gitCommitMessage;
        set
        {
            if (SetProperty(ref _gitCommitMessage, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    private GitWorktreeInfo? _selectedGitWorktree;
    /// <summary>
    /// Worktree whose changes the Git Changes panel displays. Selecting a worktree the
    /// IDE has not loaded shows that worktree's changes without moving the workspace.
    /// </summary>
    public GitWorktreeInfo? SelectedGitWorktree
    {
        get => _selectedGitWorktree;
        set
        {
            if (!SetProperty(ref _selectedGitWorktree, value) || _isUpdatingSelectedWorktree)
            {
                return;
            }

            ViewWorktree(value);
        }
    }

    private string? _selectedGitBranch;
    public string? SelectedGitBranch
    {
        get => _selectedGitBranch;
        set
        {
            if (!SetProperty(ref _selectedGitBranch, value) || _isUpdatingSelectedBranch)
            {
                return;
            }

            _ = CheckoutSelectedBranchAsync(value);
        }
    }

    private OpenFileTab? _activeTab;
    public OpenFileTab? ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string WindowTitle
    {
        get
        {
            var parts = new List<string> { "Kane Code" };
            if (!string.IsNullOrEmpty(ProjectRootPath))
            {
                parts.Add(Path.GetFileName(ProjectRootPath));
            }

            if (ActiveTab is not null)
            {
                parts.Add(ActiveTab.DisplayName);
            }

            return string.Join(" � ", parts);
        }
    }

    public string StatusText
    {
        get
        {
            return GetStatusText(_loadingStatus, _isProjectRunInProgress, _runningProjectPath, ActiveTab?.FilePath, _diagnosticStatusText);
        }
    }

    /// <summary>Minimum font size allowed for the code editor (Ctrl+wheel zoom).</summary>
    private const double EditorMinFontSize = 8;
    /// <summary>Maximum font size allowed for the code editor (Ctrl+wheel zoom).</summary>
    private const double EditorMaxFontSize = 48;

    private double _editorFontSize = 14;
    /// <summary>
    /// Current code editor font size in device-independent pixels. Updated by
    /// Ctrl+wheel zoom and editable from the editor info bar.
    /// </summary>
    public double EditorFontSize
    {
        get => _editorFontSize;
        set
        {
            double clamped = Math.Clamp(value, EditorMinFontSize, EditorMaxFontSize);
            if (SetProperty(ref _editorFontSize, clamped) && _editor is not null)
            {
                _editor.FontSize = clamped;
            }
        }
    }

    public bool IsProjectRunInProgress => _isProjectRunInProgress;

    public string RunCommandText => GetRunCommandText(_isProjectRunInProgress);

    public string RunQuickButtonText => GetRunQuickButtonText(_isProjectRunInProgress);

    public string RunCommandToolTip
    {
        get
        {
            string baseText = GetRunCommandToolTip(_isProjectRunInProgress);
            if (_isProjectRunInProgress)
            {
                return baseText;
            }

            return $"{baseText} - Profile: {RunProfileDisplayText}";
        }
    }

    /// <summary>
    /// Launch profiles available for the current runnable project, plus the
    /// default fallback entry shown when no profile can be resolved. The first
    /// entry is the default fallback whenever the project has no usable profiles.
    /// </summary>
    public ObservableCollection<RunProfileOption> RunProfiles { get; } = [];

    private RunProfileOption? _selectedRunProfile;
    /// <summary>
    /// The launch profile currently selected for the run button. Null only before
    /// <see cref="RefreshLaunchProfiles"/> has populated <see cref="RunProfiles"/>.
    /// </summary>
    public RunProfileOption? SelectedRunProfile
    {
        get => _selectedRunProfile;
        private set
        {
            if (SetProperty(ref _selectedRunProfile, value))
            {
                OnPropertyChanged(nameof(RunProfileDisplayText));
                OnPropertyChanged(nameof(RunCommandToolTip));
            }
        }
    }

    /// <summary>
    /// Text shown on the run button identifying the active launch profile
    /// (e.g. "MyProject" or "(Default)").
    /// </summary>
    public string RunProfileDisplayText => SelectedRunProfile?.DisplayName ?? "(Default)";

    /// <summary>
    /// Reloads the launch profiles for the current runnable project and restores
    /// the previously selected profile, falling back to the first configured
    /// profile or the default entry when nothing matches. Called when the build
    /// target changes, after launch settings are edited, and before a run starts.
    /// </summary>
    public void RefreshLaunchProfiles()
    {
        RunProfiles.Clear();

        string? runnableProjectPath = ResolveRunnableProjectPath();
        if (runnableProjectPath is null)
        {
            RunProfiles.Add(RunProfileOption.CreateDefault());
            SelectedRunProfile = RunProfiles[0];
            return;
        }

        IReadOnlyList<LaunchProfile> profiles = LaunchSettingsService.Load(runnableProjectPath);
        if (profiles.Count == 0)
        {
            RunProfiles.Add(RunProfileOption.CreateDefault());
            SelectedRunProfile = RunProfiles[0];
            return;
        }

        foreach (LaunchProfile profile in profiles)
        {
            RunProfiles.Add(new RunProfileOption(profile, profile.Name));
        }

        LaunchProfile? resolved = ResolveSelectedProfile(profiles, _selectedProfileNameByProject, runnableProjectPath);
        RunProfileOption? match = resolved is null
            ? null
            : RunProfiles.FirstOrDefault(option => ReferenceEquals(option.Profile, resolved));

        SelectedRunProfile = match ?? RunProfiles[0];
    }

    /// <summary>
    /// Selects a launch profile from the run button dropdown and remembers the
    /// choice for the current runnable project. Selecting the default fallback
    /// clears the remembered choice.
    /// </summary>
    public void SelectRunProfile(RunProfileOption option)
    {
        string? runnableProjectPath = ResolveRunnableProjectPath();
        if (runnableProjectPath is not null)
        {
            if (option.Profile is not null)
            {
                _selectedProfileNameByProject[runnableProjectPath] = option.Profile.Name;
            }
            else
            {
                _selectedProfileNameByProject.Remove(runnableProjectPath);
            }
        }

        SelectedRunProfile = option;
    }

    /// <summary>
    /// Resolves which launch profile should be used for a project, preferring the
    /// previously selected profile name (stored in <paramref name="selectedNamesByProject"/>)
    /// and falling back to the first configured profile. Returns null when no
    /// profiles are configured so the caller falls back to the default run.
    /// </summary>
    internal static LaunchProfile? ResolveSelectedProfile(
        IReadOnlyList<LaunchProfile> profiles,
        IReadOnlyDictionary<string, string>? selectedNamesByProject,
        string projectPath)
    {
        if (profiles.Count == 0)
        {
            return null;
        }

        if (selectedNamesByProject is not null
            && selectedNamesByProject.TryGetValue(projectPath, out string? savedName)
            && !string.IsNullOrWhiteSpace(savedName))
        {
            LaunchProfile? match = profiles.FirstOrDefault(profile =>
                string.Equals(profile.Name, savedName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return profiles[0];
    }

    public void AttachEditor(TextEditor editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        _editor = editor;
        // Adopt the editor's current font size so the info bar matches.
        EditorFontSize = editor.FontSize;
        _editor.TextChanged += OnEditorTextChanged;

        _classificationColorizer = new RoslynClassificationColorizer(_roslynService);
        _editor.TextArea.TextView.LineTransformers.Add(_classificationColorizer);

        _diagnosticRenderer = new RoslynDiagnosticRenderer();
        _editor.TextArea.TextView.BackgroundRenderers.Add(_diagnosticRenderer);

        // Git change indicators (VS Code style) live in the far-left gutter, with the
        // lightbulb margin immediately to their right, then line numbers and folds.
        _gitGutterMargin = new GitChangeMargin();
        _editor.TextArea.LeftMargins.Insert(0, _gitGutterMargin);

        _lightBulbMargin = new LightBulbMargin();
        _lightBulbMargin.GlyphClicked += OnLightBulbGlyphClicked;
        _editor.TextArea.LeftMargins.Insert(1, _lightBulbMargin);

        _searchPanel = SearchPanel.Install(_editor.TextArea);

        // Ctrl+MouseWheel zooms the editor by adjusting the rendered font size.
        _editor.PreviewMouseWheel += OnEditorPreviewMouseWheel;

        _editor.TextArea.TextEntering += OnTextEntering;
        _editor.TextArea.TextEntered += OnTextEntered;
        _editor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;

        // Keep the Roslyn workspace text in sync incrementally as the user types.
        AttachDocumentChangeHandler(_editor.Document);

        // Re-classify the viewport when the user scrolls a large file outside the
        // previously classified region.
        _editor.TextArea.TextView.VisualLinesChanged += OnVisualLinesChanged;

        ApplyEditorTheme();
    }

    /// <summary>
    /// Swaps the <see cref="AvalonTextDocument.Changed"/> subscription to a new document so
    /// incremental Roslyn text updates follow the active tab's document.
    /// </summary>
    private void AttachDocumentChangeHandler(AvalonTextDocument? document)
    {
        if (ReferenceEquals(_documentChangeSubscribedDocument, document))
        {
            return;
        }

        if (_documentChangeSubscribedDocument is not null)
        {
            _documentChangeSubscribedDocument.Changed -= OnDocumentChanged;
        }

        _documentChangeSubscribedDocument = document;

        if (document is not null)
        {
            document.Changed += OnDocumentChanged;
        }
    }

    /// <summary>
    /// Applies an AvalonEdit text change to the Roslyn workspace incrementally so typing in
    /// large files does not copy the entire document text on every keystroke.
    /// </summary>
    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (_isActivating || ActiveTab is null)
        {
            return;
        }

        if (!ReferenceEquals(sender, ActiveTab.Document))
        {
            return;
        }

        if (!RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        string insertedText = e.InsertedText?.Text ?? string.Empty;

        bool applied = _roslynService.ApplyTextChangeIncremental(ActiveTab.FilePath, e.Offset, e.RemovalLength, insertedText);
        if (!applied)
        {
            // No cached SourceText (e.g. first edit after a workspace reload): full push once.
            _ = _roslynService.OpenOrUpdateDocumentAsync(ActiveTab.FilePath, ActiveTab.Document.Text);
        }
    }

    /// <summary>
    /// Returns the document offset range currently visible in the editor, or null when the
    /// view is not laid out yet.
    /// </summary>
    private (int Start, int End)? GetVisibleTextRange()
    {
        if (_editor is null)
        {
            return null;
        }

        var textView = _editor.TextArea.TextView;

        // Accessing VisualLines throws VisualLinesInvalidException when the layout is not
        // current (e.g. right after a document swap in ActivateTab), so bail out instead.
        if (textView is null || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
        {
            return null;
        }

        var first = textView.VisualLines[0];
        var last = textView.VisualLines[^1];

        if (first.FirstDocumentLine is null || last.LastDocumentLine is null)
        {
            return null;
        }

        return (first.FirstDocumentLine.Offset, last.LastDocumentLine.EndOffset);
    }

    /// <summary>
    /// When the user scrolls a large file outside the previously classified region, schedules
    /// a viewport-scoped classification so newly revealed code gets semantic colors quickly
    /// without re-classifying the whole file.
    /// </summary>
    private void OnVisualLinesChanged(object? sender, EventArgs e)
    {
        if (_isActivating || _editor is null || ActiveTab is null)
        {
            return;
        }

        if (!RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        (int Start, int End)? visible = GetVisibleTextRange();
        if (visible is null)
        {
            return;
        }

        var bounds = _lastClassifiedBounds;
        if (bounds is not null && visible.Value.Start >= bounds.Value.Start && visible.Value.End <= bounds.Value.End)
        {
            // Viewport is still inside the classified region; nothing to do.
            return;
        }

        _analysisScheduler.ScheduleViewportClassification(ActiveTab.FilePath, visible.Value.Start, visible.Value.End);
    }

    private void ShowFindPanel()
    {
        if (_editor is null)
        {
            return;
        }

        if (ApplicationCommands.Find.CanExecute(null, _editor.TextArea))
        {
            ApplicationCommands.Find.Execute(null, _editor.TextArea);
            return;
        }

        _searchPanel?.Open();
    }

    private void ShowReplacePanel()
    {
        if (_editor is null)
        {
            return;
        }

        if (ApplicationCommands.Replace.CanExecute(null, _editor.TextArea))
        {
            ApplicationCommands.Replace.Execute(null, _editor.TextArea);
            return;
        }

        _searchPanel?.Open();
    }

    private void NewFile()
    {
        var dialog = new SaveFileDialog
        {
            Title = "New File",
            Filter = "C# Files (*.cs)|*.cs|All Files (*.*)|*.*|XAML Files (*.xaml)|*.xaml|XML Files (*.xml)|*.xml|JSON Files (*.json)|*.json|Text Files (*.txt)|*.txt",
            DefaultExt = ".cs",
            AddExtension = true,
            FileName = "NewFile.cs"
        };

        if (!string.IsNullOrWhiteSpace(ProjectRootPath) && Directory.Exists(ProjectRootPath))
        {
            dialog.InitialDirectory = ProjectRootPath;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            EditorService.WriteFile(dialog.FileName, string.Empty);
            OpenFileByPath(dialog.FileName);
            RefreshProjectItems();
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not create file:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    internal IReadOnlyList<FileTemplate> GetExplorerFileTemplates()
    {
        return _templateService.GetTemplates();
    }

    internal void CreateFileFromTemplate(string templateName, ProjectItem? selectedItem)
    {
        if (string.IsNullOrWhiteSpace(ProjectRootPath) || !Directory.Exists(ProjectRootPath))
        {
            MessageBox.Show("Load a project or folder before creating a file from template.", "New File",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Virtual dependency nodes are not real filesystem folders
        if (selectedItem?.ItemType is ProjectItemType.Dependencies or ProjectItemType.Framework or ProjectItemType.Package)
        {
            MessageBox.Show("Cannot create a file under a dependency node.",
                "New File", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var targetFolder = ResolveTemplateTargetFolder(selectedItem, ProjectRootPath);
        var suggestedFileName = $"New{SanitizeTemplateName(templateName)}.cs";
        var fileName = PromptForFileName(suggestedFileName);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        if (string.IsNullOrEmpty(Path.GetExtension(fileName)))
        {
            fileName += ".cs";
        }

        var fullPath = Path.Combine(targetFolder, fileName);
        if (File.Exists(fullPath))
        {
            MessageBox.Show($"File already exists:\n{fullPath}", "New File",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var content = _templateService.GenerateFromTemplate(templateName, fileName, targetFolder, ProjectRootPath);
            EditorService.WriteFile(fullPath, content);
            RefreshProjectItems();
            OpenFileByPath(fullPath);
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not create file:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Template Error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Template Error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string ResolveTemplateTargetFolder(ProjectItem? selectedItem, string projectRootPath)
    {
        if (selectedItem is null)
        {
            return projectRootPath;
        }

        // Project/Solution nodes point to a file (.csproj/.sln); resolve to their directory
        if (selectedItem.ItemType is ProjectItemType.Project or ProjectItemType.Solution)
        {
            return Path.GetDirectoryName(selectedItem.FullPath) ?? projectRootPath;
        }

        if (selectedItem.IsDirectory)
        {
            return selectedItem.FullPath;
        }

        var directory = Path.GetDirectoryName(selectedItem.FullPath);
        return string.IsNullOrWhiteSpace(directory)
            ? projectRootPath
            : directory;
    }

    private static string SanitizeTemplateName(string templateName)
    {
        var chars = templateName
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '_')
            .ToArray();

        var normalized = new string(chars).Trim('_');
        return string.IsNullOrWhiteSpace(normalized)
            ? "File"
            : normalized;
    }

    private static string? PromptForFileName(string suggestedFileName)
    {
        var inputWindow = new System.Windows.Window
        {
            Title = "New File",
            Width = 380,
            Height = 150,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
            ResizeMode = System.Windows.ResizeMode.NoResize,
            Owner = System.Windows.Application.Current.MainWindow
        };

        string? result = null;
        var panel = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(12) };

        var label = new System.Windows.Controls.TextBlock
        {
            Text = "File name:",
            Margin = new System.Windows.Thickness(0, 0, 0, 6)
        };
        panel.Children.Add(label);

        var textBox = new System.Windows.Controls.TextBox
        {
            Text = suggestedFileName,
            Margin = new System.Windows.Thickness(0, 0, 0, 12)
        };
        textBox.SelectAll();
        panel.Children.Add(textBox);

        var buttonPanel = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };

        var okButton = new System.Windows.Controls.Button
        {
            Content = "OK",
            Width = 75,
            Margin = new System.Windows.Thickness(0, 0, 8, 0),
            IsDefault = true
        };
        okButton.Click += (_, _) =>
        {
            result = textBox.Text.Trim();
            inputWindow.DialogResult = true;
        };
        buttonPanel.Children.Add(okButton);

        var cancelButton = new System.Windows.Controls.Button
        {
            Content = "Cancel",
            Width = 75,
            IsCancel = true
        };
        buttonPanel.Children.Add(cancelButton);

        panel.Children.Add(buttonPanel);
        inputWindow.Content = panel;

        textBox.Loaded += (_, _) => textBox.Focus();

        inputWindow.ShowDialog();
        return result;
    }

    private static string? PromptForSymbolSearch()
    {
        System.Windows.Window inputWindow = new()
        {
            Title = "Go To Symbol",
            Width = 420,
            Height = 160,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
            ResizeMode = System.Windows.ResizeMode.NoResize,
            Owner = System.Windows.Application.Current.MainWindow
        };

        string? result = null;
        System.Windows.Controls.StackPanel panel = new() { Margin = new System.Windows.Thickness(12) };

        System.Windows.Controls.TextBlock label = new()
        {
            Text = "Symbol name:",
            Margin = new System.Windows.Thickness(0, 0, 0, 6)
        };
        panel.Children.Add(label);

        System.Windows.Controls.TextBox textBox = new()
        {
            Margin = new System.Windows.Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(textBox);

        System.Windows.Controls.StackPanel buttonPanel = new()
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };

        System.Windows.Controls.Button okButton = new()
        {
            Content = "Search",
            Width = 75,
            Margin = new System.Windows.Thickness(0, 0, 8, 0),
            IsDefault = true
        };
        okButton.Click += (_, _) =>
        {
            result = textBox.Text.Trim();
            inputWindow.DialogResult = true;
        };
        buttonPanel.Children.Add(okButton);

        System.Windows.Controls.Button cancelButton = new()
        {
            Content = "Cancel",
            Width = 75,
            IsCancel = true
        };
        buttonPanel.Children.Add(cancelButton);

        panel.Children.Add(buttonPanel);
        inputWindow.Content = panel;

        textBox.Loaded += (_, _) => textBox.Focus();

        inputWindow.ShowDialog();
        return result;
    }

    private void ConfigureExplorerWatcher(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        DisposeExplorerWatcher();

        if (!Directory.Exists(rootPath))
        {
            return;
        }

        try
        {
            _explorerWatcher = new FileSystemWatcher(rootPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
            };

            _explorerWatcher.Created += OnExplorerWatcherChanged;
            _explorerWatcher.Deleted += OnExplorerWatcherChanged;
            _explorerWatcher.Renamed += OnExplorerWatcherRenamed;
            _explorerWatcher.EnableRaisingEvents = true;
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not watch folder:\n{ex.Message}", "File Explorer",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (UnauthorizedAccessException ex)
        {
            MessageBox.Show($"Access denied while watching folder:\n{ex.Message}", "File Explorer",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DisposeExplorerWatcher()
    {
        if (_explorerWatcher is null)
        {
            return;
        }

        _explorerWatcher.EnableRaisingEvents = false;
        _explorerWatcher.Created -= OnExplorerWatcherChanged;
        _explorerWatcher.Deleted -= OnExplorerWatcherChanged;
        _explorerWatcher.Renamed -= OnExplorerWatcherRenamed;
        _explorerWatcher.Dispose();
        _explorerWatcher = null;
    }

    /// <summary>
    /// Watches the currently displayed Git worktree and queues a debounced status refresh
    /// when files or Git metadata change on disk.
    /// </summary>
    private void ConfigureGitStatusWatcher(string? rootPath)
    {
        DisposeGitStatusWatcher();

        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            return;
        }

        try
        {
            _gitStatusWatcher = new FileSystemWatcher(rootPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite
                    | NotifyFilters.FileName
                    | NotifyFilters.DirectoryName
            };

            _gitStatusWatcher.Changed += OnGitStatusWatcherChanged;
            _gitStatusWatcher.Created += OnGitStatusWatcherChanged;
            _gitStatusWatcher.Deleted += OnGitStatusWatcherChanged;
            _gitStatusWatcher.Renamed += OnGitStatusWatcherRenamed;
            _gitStatusWatcher.EnableRaisingEvents = true;
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"Could not watch Git worktree: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.WriteLine($"Access denied watching Git worktree: {ex.Message}");
        }
    }

    private void DisposeGitStatusWatcher()
    {
        if (_gitStatusWatcher is not null)
        {
            _gitStatusWatcher.EnableRaisingEvents = false;
            _gitStatusWatcher.Changed -= OnGitStatusWatcherChanged;
            _gitStatusWatcher.Created -= OnGitStatusWatcherChanged;
            _gitStatusWatcher.Deleted -= OnGitStatusWatcherChanged;
            _gitStatusWatcher.Renamed -= OnGitStatusWatcherRenamed;
            _gitStatusWatcher.Dispose();
            _gitStatusWatcher = null;
        }

        _gitStatusRefreshCts?.Cancel();
        _gitStatusRefreshCts?.Dispose();
        _gitStatusRefreshCts = null;
    }

    private void OnGitStatusWatcherChanged(object sender, FileSystemEventArgs e)
    {
        QueueGitStatusRefresh();
    }

    private void OnGitStatusWatcherRenamed(object sender, RenamedEventArgs e)
    {
        QueueGitStatusRefresh();
    }

    private void QueueGitStatusRefresh()
    {
        _gitStatusRefreshCts?.Cancel();
        _gitStatusRefreshCts?.Dispose();

        CancellationTokenSource refreshCts = new();
        _gitStatusRefreshCts = refreshCts;
        _ = RefreshGitStatusAfterDelayAsync(refreshCts);
    }

    private async Task RefreshGitStatusAfterDelayAsync(CancellationTokenSource refreshCts)
    {
        try
        {
            await Task.Delay(250, refreshCts.Token).ConfigureAwait(false);
            if (refreshCts.IsCancellationRequested || !ReferenceEquals(_gitStatusRefreshCts, refreshCts))
            {
                return;
            }

            _ = Application.Current.Dispatcher.BeginInvoke(() =>
            {
                if (!refreshCts.IsCancellationRequested && ReferenceEquals(_gitStatusRefreshCts, refreshCts))
                {
                    RefreshGitStatus();
                }
            });
        }
        catch (OperationCanceledException)
        {
            // A newer file event superseded this pending refresh.
        }
    }

    /// <summary>
    /// Configures a <see cref="FileSystemWatcher"/> that monitors project configuration files
    /// (<c>.csproj</c>, <c>Directory.Build.props</c>, <c>Directory.Packages.props</c>) for changes.
    /// When a matching file is modified on disk, the workspace is automatically re-evaluated.
    /// </summary>
    private void ConfigureProjectFileWatcher(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        DisposeProjectFileWatcher();

        if (!Directory.Exists(rootPath))
        {
            return;
        }

        try
        {
            _projectFileWatcher = new FileSystemWatcher(rootPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName
            };

            _projectFileWatcher.Changed += OnProjectFileWatcherChanged;
            _projectFileWatcher.Created += OnProjectFileWatcherChanged;
            _projectFileWatcher.Renamed += OnProjectFileWatcherRenamed;
            _projectFileWatcher.EnableRaisingEvents = true;
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"Could not watch project files: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.WriteLine($"Access denied watching project files: {ex.Message}");
        }
    }

    private void DisposeProjectFileWatcher()
    {
        if (_projectFileWatcher is null)
        {
            return;
        }

        _projectFileWatcher.EnableRaisingEvents = false;
        _projectFileWatcher.Changed -= OnProjectFileWatcherChanged;
        _projectFileWatcher.Created -= OnProjectFileWatcherChanged;
        _projectFileWatcher.Renamed -= OnProjectFileWatcherRenamed;
        _projectFileWatcher.Dispose();
        _projectFileWatcher = null;
    }

    private void OnProjectFileWatcherChanged(object sender, FileSystemEventArgs e)
    {
        if (IsProjectConfigFile(e.FullPath))
        {
            QueueProjectFileReload();
        }
    }

    private void OnProjectFileWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (IsProjectConfigFile(e.FullPath) || IsProjectConfigFile(e.OldFullPath))
        {
            QueueProjectFileReload();
        }
    }

    private void QueueProjectFileReload()
    {
        _projectFileRefreshCts?.Cancel();
        _projectFileRefreshCts?.Dispose();
        _projectFileRefreshCts = new CancellationTokenSource();
        var ct = _projectFileRefreshCts.Token;

        _ = ReloadWorkspaceFromProjectFileChangeAsync(ct);
    }

    private async Task ReloadWorkspaceFromProjectFileChangeAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Debounce: project file saves may fire multiple events in rapid succession
            await Task.Delay(TimeSpan.FromMilliseconds(1500), cancellationToken).ConfigureAwait(false);

            var path = _loadedProjectOrSolutionPath;
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            await Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                if (IsSolutionFile(path))
                {
                    await LoadSolutionFileAsync(path, closeOpenTabs: false);
                }
                else if (Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    await LoadProjectFileAsync(path, closeOpenTabs: false);
                }

            ScheduleRoslynAnalysis();
            }, System.Windows.Threading.DispatcherPriority.Background, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer project file activity.
        }
    }

    /// <summary>
    /// Returns true if the given file path is a project configuration file that should
    /// trigger a workspace re-evaluation when changed on disk.
    /// </summary>
    internal static bool IsProjectConfigFile(string filePath)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return false;
        }

        string fileName = Path.GetFileName(filePath);
        return fileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("Directory.Build.targets", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ShouldReloadWorkspaceForExternalCSharpFileChange(
        string filePath,
        bool hasLoadedProjects,
        bool isTrackedDocument,
        string? loadedProjectOrSolutionPath)
    {
        ArgumentNullException.ThrowIfNull(filePath);

        return RoslynWorkspaceService.IsCSharpFile(filePath)
            && hasLoadedProjects
            && !isTrackedDocument
            && !string.IsNullOrWhiteSpace(loadedProjectOrSolutionPath);
    }

    private static bool IsSolutionFile(string filePath)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return false;
        }

        string fileName = Path.GetFileName(filePath);
        return fileName.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);
    }

    private void OnExplorerWatcherChanged(object sender, FileSystemEventArgs e)
    {
        if (!ShouldRefreshExplorerForPath(e.FullPath, ProjectRootPath))
        {
            return;
        }

        QueueExplorerRefresh();
    }

    private void OnExplorerWatcherRenamed(object sender, RenamedEventArgs e)
    {
        bool shouldRefreshNewPath = ShouldRefreshExplorerForPath(e.FullPath, ProjectRootPath);
        bool shouldRefreshOldPath = ShouldRefreshExplorerForPath(e.OldFullPath, ProjectRootPath);
        if (!shouldRefreshNewPath && !shouldRefreshOldPath)
        {
            return;
        }

        QueueExplorerRefresh();
    }

    private void QueueExplorerRefresh()
    {
        _explorerRefreshCts?.Cancel();
        _explorerRefreshCts?.Dispose();
        _explorerRefreshCts = new CancellationTokenSource();
        var ct = _explorerRefreshCts.Token;

        _ = RefreshProjectItemsFromWatcherAsync(ct);
    }

    private async Task RefreshProjectItemsFromWatcherAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
            await Application.Current.Dispatcher.InvokeAsync(
                RefreshProjectItems,
                System.Windows.Threading.DispatcherPriority.Background,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer filesystem activity.
        }
    }

    private static bool IsGitMetadataPath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var marker = $"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}";
        return path.Contains(marker, StringComparison.OrdinalIgnoreCase)
            || path.EndsWith($"{Path.DirectorySeparatorChar}.git", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ShouldRefreshExplorerForPath(string path, string? projectRootPath)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (IsGitMetadataPath(path))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(projectRootPath))
        {
            return true;
        }

        return !EditorService.IsPathExcludedFromTree(projectRootPath, path);
    }

    private void RefreshProjectItems()
    {
        if (string.IsNullOrWhiteSpace(ProjectRootPath) || !Directory.Exists(ProjectRootPath))
        {
            return;
        }

        // Collect expanded paths before rebuilding the tree
        HashSet<string> expandedPaths = CaptureExpandedPaths(ProjectItems);

        // Rebuild tree based on what was originally loaded
        if (!string.IsNullOrEmpty(_loadedProjectOrSolutionPath))
        {
            if (IsSolutionFile(_loadedProjectOrSolutionPath))
            {
                var root = EditorService.BuildSolutionTree(_loadedProjectOrSolutionPath, _loadedSolutionProjectPaths);
                RestoreExpandedPaths(root, expandedPaths);
                ProjectItems = new ObservableCollection<ProjectItem> { root };
                ApplyGitStatusToTree(_gitService.GetStatus());
                return;
            }

            if (Path.GetExtension(_loadedProjectOrSolutionPath).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                var root = EditorService.BuildProjectTree(_loadedProjectOrSolutionPath);
                RestoreExpandedPaths(root, expandedPaths);
                ProjectItems = new ObservableCollection<ProjectItem> { root };
                ApplyGitStatusToTree(_gitService.GetStatus());
                return;
            }
        }

        // Fallback: folder-only view
        var folderRoot = EditorService.BuildFileTree(ProjectRootPath);
        RestoreExpandedPaths(folderRoot, expandedPaths);
        ProjectItems = new ObservableCollection<ProjectItem>(folderRoot.Children);
        ApplyGitStatusToTree(_gitService.GetStatus());
    }

    private static void CollectExpandedPaths(IEnumerable<ProjectItem> items, HashSet<string> expandedPaths)
    {
        foreach (var item in items)
        {
            if (item.IsExpanded)
            {
                expandedPaths.Add(item.FullPath);
            }

            CollectExpandedPaths(item.Children, expandedPaths);
        }
    }

    internal static HashSet<string> CaptureExpandedPaths(IEnumerable<ProjectItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        HashSet<string> expandedPaths = new(StringComparer.OrdinalIgnoreCase);
        CollectExpandedPaths(items, expandedPaths);
        return expandedPaths;
    }

    internal static void RestoreExpandedPaths(ProjectItem root, ISet<string> expandedPaths)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(expandedPaths);

        if (expandedPaths.Contains(root.FullPath))
        {
            root.IsExpanded = true;
        }

        foreach (var child in root.Children)
        {
            RestoreExpandedPaths(child, expandedPaths);
        }
    }

    private void OpenFile()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "All Files (*.*)|*.*|C# Files (*.cs)|*.cs|XML Files (*.xml;*.xaml;*.csproj)|*.xml;*.xaml;*.csproj|JSON Files (*.json)|*.json",
            Multiselect = false
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        OpenFileByPath(dialog.FileName);
    }

    private void OpenFolder()
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        LoadProjectRoot(dialog.FolderName);
    }

    private void OpenProjectOrSolution()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Project and Solution Files (*.csproj;*.sln;*.slnx)|*.csproj;*.sln;*.slnx|All Files (*.*)|*.*",
            Title = "Open Project or Solution"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var path = dialog.FileName;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".csproj")
        {
            _ = LoadProjectFileAsync(path);
        }
        else
        {
            _ = LoadSolutionFileAsync(path);
        }
    }

    internal Task OpenProjectByPathAsync(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            throw new ArgumentException("Project path is required.", nameof(projectPath));
        }

        return LoadProjectFileAsync(projectPath);
    }

    internal Task OpenSolutionByPathAsync(string solutionPath)
    {
        if (string.IsNullOrWhiteSpace(solutionPath))
        {
            throw new ArgumentException("Solution path is required.", nameof(solutionPath));
        }

        return LoadSolutionFileAsync(solutionPath);
    }

    private async Task LoadProjectFileAsync(string projectPath, bool closeOpenTabs = true)
    {
        if (closeOpenTabs && !await CloseAllTabsAsync().ConfigureAwait(true))
        {
            return;
        }

        HashSet<string> expandedPaths = CaptureExpandedPaths(ProjectItems);

        CancelPreviousLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        var projectDir = Path.GetDirectoryName(projectPath)!;
        _isLoadingProject = true;
        LoadingStatus = $"Loading project: {Path.GetFileName(projectPath)}...";

        // Cancel any in-flight analysis before clearing the workspace
        _analysisScheduler.CancelAll();
        _analysisScheduler.ClearCache();

        try
        {
            var ct = cts.Token;
            var result = await Task.Run(() =>
                MSBuildProjectLoader.LoadProjectAsync(projectPath, _roslynService, ct), ct).ConfigureAwait(true);

            ct.ThrowIfCancellationRequested();

            if (result is null)
            {
                MessageBox.Show($"Failed to load project:\n{projectPath}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            ProjectRootPath = projectDir;
            _loadedProjectOrSolutionPath = projectPath;
            OnPropertyChanged(nameof(LoadedWorkspacePath));
            var root = EditorService.BuildProjectTree(projectPath);
            RestoreExpandedPaths(root, expandedPaths);
            ProjectItems = new ObservableCollection<ProjectItem> { root };
            ConfigureExplorerWatcher(projectDir);
            ConfigureProjectFileWatcher(projectDir);

            OpenRepositoryForPath(projectDir);

            // Populate build targets with just this project
            BuildTargets.Clear();
            BuildTargets.Add(new BuildTargetItem
            {
                DisplayName = Path.GetFileName(projectPath),
                FullPath = projectPath
            });
            SelectedBuildTarget = BuildTargets.FirstOrDefault();

            TrackRecentProject(projectPath);
            LoadingStatus = $"Loaded: {result.Name} ({result.TargetFramework}) � {result.SourceFiles.Length} file(s)";
            ScheduleLoadingStatusClear();
        }
        catch (OperationCanceledException)
        {
            LoadingStatus = null;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to load project:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            LoadingStatus = null;
        }
        finally
        {
            if (_loadCts == cts)
            {
                _isLoadingProject = false;
            }
        }
    }

    private async Task LoadSolutionFileAsync(string solutionPath, bool closeOpenTabs = true)
    {
        if (closeOpenTabs && !await CloseAllTabsAsync().ConfigureAwait(true))
        {
            return;
        }

        HashSet<string> expandedPaths = CaptureExpandedPaths(ProjectItems);

        CancelPreviousLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        var solutionDir = Path.GetDirectoryName(solutionPath)!;
        _isLoadingProject = true;
        LoadingStatus = $"Loading solution: {Path.GetFileName(solutionPath)}...";

        // Cancel any in-flight analysis before clearing the workspace
        _analysisScheduler.CancelAll();
        _analysisScheduler.ClearCache();

        try
        {
            var ct = cts.Token;
            var result = await Task.Run(() =>
                MSBuildProjectLoader.LoadSolutionAsync(solutionPath, _roslynService, ct), ct).ConfigureAwait(true);

            ct.ThrowIfCancellationRequested();

            ProjectRootPath = solutionDir;
            _loadedProjectOrSolutionPath = solutionPath;
            OnPropertyChanged(nameof(LoadedWorkspacePath));
            _loadedSolutionProjectPaths = result.Projects.Select(p => p.ProjectPath).ToList();
            var projectPaths = result.Projects.Select(p => p.ProjectPath).ToList();
            var root = EditorService.BuildSolutionTree(solutionPath, projectPaths);
            RestoreExpandedPaths(root, expandedPaths);
            ProjectItems = new ObservableCollection<ProjectItem> { root };
            ConfigureExplorerWatcher(solutionDir);
            ConfigureProjectFileWatcher(solutionDir);

            OpenRepositoryForPath(solutionDir);

            // Populate build targets: solution first, then all projects
            BuildTargets.Clear();
            BuildTargets.Add(new BuildTargetItem
            {
                DisplayName = Path.GetFileName(solutionPath),
                FullPath = solutionPath
            });
            foreach (var projPath in _loadedSolutionProjectPaths)
            {
                BuildTargets.Add(new BuildTargetItem
                {
                    DisplayName = Path.GetFileName(projPath),
                    FullPath = projPath
                });
            }
            SelectedBuildTarget = BuildTargets.FirstOrDefault();

            TrackRecentProject(solutionPath);
            var totalFiles = result.Projects.Sum(p => p.SourceFiles.Length);
            var projectNames = string.Join(", ", result.Projects.Select(p => p.Name));
            LoadingStatus = $"Loaded: {result.Name} � {result.Projects.Length} project(s), {totalFiles} file(s) [{projectNames}]";
            ScheduleLoadingStatusClear();
        }
        catch (OperationCanceledException)
        {
            LoadingStatus = null;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to load solution:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            LoadingStatus = null;
        }
        finally
        {
            if (_loadCts == cts)
            {
                _isLoadingProject = false;
            }
        }
    }

    // ── Recent projects ──────────────────────────────────────────────

    /// <summary>
    /// Records an opened project, solution, or folder in the recent projects list.
    /// </summary>
    private void TrackRecentProject(string path)
    {
        var itemType = RecentProjectsManager.DetermineItemType(path);
        _recentProjectsManager.TrackOpen(path, itemType);
        _recentProjectsManager.PopulateCollection(RecentProjects);
    }

    /// <summary>
    /// Opens a recent project, solution, or folder from the recent list.
    /// </summary>
    private void OpenRecentProject(RecentProjectItem? item)
    {
        if (item is null)
        {
            return;
        }

        // Re-determine type in case the file was deleted or changed
        if (!File.Exists(item.FullPath) && !Directory.Exists(item.FullPath))
        {
            var result = MessageBox.Show(
                $"The path no longer exists:\n{item.FullPath}\n\nRemove it from the recent list?",
                "Not Found",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                _recentProjectsManager.RemoveEntry(item.FullPath);
                _recentProjectsManager.PopulateCollection(RecentProjects);
            }

            return;
        }

        switch (item.ItemType)
        {
            case RecentItemType.Solution:
                _ = LoadSolutionFileAsync(item.FullPath);
                break;
            case RecentItemType.Project:
                _ = LoadProjectFileAsync(item.FullPath);
                break;
            case RecentItemType.Folder:
                LoadProjectRoot(item.FullPath);
                break;
        }
    }

    /// <summary>
    /// Removes a specific entry from the recent projects list.
    /// </summary>
    private void RemoveRecentProject(RecentProjectItem? item)
    {
        if (item is null)
        {
            return;
        }

        _recentProjectsManager.RemoveEntry(item.FullPath);
        _recentProjectsManager.PopulateCollection(RecentProjects);
    }

    /// <summary>
    /// Clears all recent projects entries.
    /// </summary>
    private void ClearRecentProjects()
    {
        _recentProjectsManager.ClearAll();
        _recentProjectsManager.PopulateCollection(RecentProjects);
    }

    public void OpenFileByPath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        var existing = OpenTabs.FirstOrDefault(t =>
            string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActivateTab(existing);
            return;
        }

        try
        {
            var content = EditorService.ReadFile(filePath);
            var highlighting = EditorService.GetSyntaxHighlighting(filePath);
            var tab = new OpenFileTab(filePath, content);
            if (EditorService.IsImageFile(filePath))
            {
                // Image files default to the image viewer instead of raw text.
                tab.IsImagePreviewActive = true;
            }
            OpenTabs.Add(tab);
            ActivateTab(tab, syntaxHighlighting: highlighting);
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not open file:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Reloads a file from disk into any open editor tab and updates the Roslyn workspace.
    /// Called by agent tools after they write or edit a file so the editor and diagnostics
    /// stay in sync with the on-disk content.
    /// </summary>
    internal void NotifyFileChangedOnDisk(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);

        string content;
        try
        {
            content = File.ReadAllText(filePath);
        }
        catch (IOException)
        {
            return;
        }

        // Dispatch to the UI thread so we can safely update the AvalonEdit TextDocument
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            var tab = OpenTabs.FirstOrDefault(t =>
                string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

            if (tab is not null)
            {
                // Temporarily suppress the text-changed handler to avoid marking
                // the file dirty or re-triggering analysis prematurely
                _isActivating = true;
                try
                {
                    tab.Document.Text = content;

                    // The file on disk matches the editor now, so it is not dirty
                    tab.IsDirty = false;
                }
                finally
                {
                    _isActivating = false;
                }
            }

            bool shouldReloadWorkspace = ShouldReloadWorkspaceForExternalCSharpFileChange(
                filePath,
                _roslynService.HasLoadedProjects,
                _roslynService.IsDocumentTracked(filePath),
                _loadedProjectOrSolutionPath);

            if (shouldReloadWorkspace)
            {
                QueueProjectFileReload();
                return;
            }

            // Update the Roslyn workspace so diagnostics reflect the new content.
            if (RoslynWorkspaceService.IsCSharpFile(filePath))
            {
                _ = _roslynService.OpenOrUpdateDocumentAsync(filePath, content);
                ScheduleRoslynAnalysis();
            }
        });
    }

    internal async Task<GitFileDiffResult?> GetFileDiffAsync(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        try
        {
            return await ChangesGitService.GetFileDiffAsync(relativePath).ConfigureAwait(true);
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Git Diff", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Git Diff", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Failed to load file content for diff:\n{ex.Message}", "Git Diff",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        catch (LibGit2Sharp.LibGit2SharpException ex)
        {
            MessageBox.Show($"Failed to load diff:\n{ex.Message}", "Git Diff",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    public void LoadProjectRoot(string rootPath)
    {
        ArgumentNullException.ThrowIfNull(rootPath);

        ProjectRootPath = rootPath;
        _loadedProjectOrSolutionPath = null;
        OnPropertyChanged(nameof(LoadedWorkspacePath));
        var root = EditorService.BuildFileTree(rootPath);
        ProjectItems = new ObservableCollection<ProjectItem>(root.Children);
        ConfigureExplorerWatcher(rootPath);

        OpenRepositoryForPath(rootPath);

        // Clear build targets since there's no project/solution to build
        BuildTargets.Clear();
        SelectedBuildTarget = null;

        TrackRecentProject(rootPath);
    }

    private void Save()
    {
        if (ActiveTab is null || _editor is null)
        {
            return;
        }

        if (ActiveTab.FilePath == "Untitled")
        {
            SaveAs();
            return;
        }

        try
        {
            EditorService.WriteFile(ActiveTab.FilePath, _editor.Text);
            ActiveTab.IsDirty = false;
            OnPropertyChanged(nameof(WindowTitle));
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not save file:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SaveAs()
    {
        if (_editor is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Filter = "All Files (*.*)|*.*|C# Files (*.cs)|*.cs",
            FileName = ActiveTab?.FileName ?? "Untitled.cs"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var text = _editor.Text;
            EditorService.WriteFile(dialog.FileName, text);

            if (ActiveTab is not null)
            {
                OpenTabs.Remove(ActiveTab);
            }

            var newTab = new OpenFileTab(dialog.FileName, text);
            OpenTabs.Add(newTab);
            ActivateTab(newTab);
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not save file:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void CloseTab(OpenFileTab? tab)
    {
        tab ??= ActiveTab;
        if (tab is null)
        {
            return;
        }

        if (tab.IsDirty)
        {
            var result = MessageBox.Show(
                $"Save changes to {tab.FileName}?",
                "Unsaved Changes",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            switch (result)
            {
                case MessageBoxResult.Yes:
                    Save();
                    break;
                case MessageBoxResult.Cancel:
                    return;
            }
        }

        OpenTabs.Remove(tab);
        await _roslynService.CloseDocumentAsync(tab.FilePath).ConfigureAwait(true);

        if (OpenTabs.Count > 0)
        {
            ActivateTab(OpenTabs[^1]);
        }
        else
        {
            ActiveTab = null;
            if (_editor is not null)
            {
                _editor.Document = new ICSharpCode.AvalonEdit.Document.TextDocument();
            }

            OnPropertyChanged(nameof(StatusText));
        }
    }

    private void OpenOptions()
    {
        var optionsWindow = new OptionsWindow(ThemeManager!)
        {
            Owner = Application.Current.MainWindow
        };
        optionsWindow.ShowDialog();
    }

    private void ExitApplication()
    {
        foreach (var tab in OpenTabs.Where(t => t.IsDirty).ToList())
        {
            ActiveTab = tab;
            var result = MessageBox.Show(
                $"Save changes to {tab.FileName}?",
                "Unsaved Changes",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            switch (result)
            {
                case MessageBoxResult.Yes:
                    Save();
                    break;
                case MessageBoxResult.Cancel:
                    return;
            }
        }

        Application.Current.Shutdown();
    }

    private void ActivateTab(OpenFileTab tab, string? syntaxHighlighting = null)
    {
        if (_editor is null)
        {
            return;
        }

        _isActivating = true;
        try
        {
            // Save the previous tab's scroll offset before switching
            if (ActiveTab is not null)
            {
                ActiveTab.ScrollOffset = _editor.VerticalOffset;
            }

            ActiveTab = tab;

            bool isCSharpFile = RoslynWorkspaceService.IsCSharpFile(tab.FilePath);

            // Swap the underlying document � this preserves each tab's undo/redo history
            _editor.Document = tab.Document;
            AttachDocumentChangeHandler(tab.Document);

            _classificationColorizer?.Reset(isCSharpFile ? tab.FilePath : null);

            var hlName = syntaxHighlighting ?? EditorService.GetSyntaxHighlighting(tab.FilePath);
            _editor.SyntaxHighlighting = hlName is not null
                ? HighlightingManager.Instance.GetDefinition(hlName)
                : null;
            ApplyEditorTheme();

            // Register with Roslyn for C# files
            if (isCSharpFile)
            {
                // If the file is already tracked (from a loaded project), just update its text.
                // Otherwise, add it to the default adhoc project.
                var existingDoc = _roslynService.GetDocument(tab.FilePath);
                if (existingDoc is not null)
                {
                    _ = _roslynService.UpdateDocumentTextAsync(tab.FilePath, _editor.Text);
                }
                else if (_roslynService.HasMSBuildWorkspace)
                {
                    // SDK-style projects discover new .cs files through MSBuild's
                    // implicit glob. Reload to include one without editing the csproj.
                    if (_roslynService.IsInsideLoadedProjectDirectory(tab.FilePath))
                    {
                        QueueProjectFileReload();
                    }
                }
                else
                {
                    _ = _roslynService.OpenOrUpdateDocumentAsync(tab.FilePath, _editor.Text);
                }

                // Defer analysis until after layout so the visible range is known; large files
                // then classify only the viewport instead of the whole document.
                Application.Current.Dispatcher.BeginInvoke(
                    ScheduleRoslynAnalysis,
                    System.Windows.Threading.DispatcherPriority.Background);
            }
            else
            {
                // Clear Roslyn overlays for non-C# files
                _diagnosticRenderer?.UpdateDiagnostics([]);
                _lightBulbMargin?.Hide();
                _lightBulbLastLine = 0;
            }

            UpdateGitGutterMarkers();

            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(StatusText));

            // Restore the new tab's scroll offset after all document/layout changes
            if (tab.ScrollOffset > 0)
            {
                _editor.ScrollToVerticalOffset(tab.ScrollOffset);
            }
        }
        finally
        {
            _isActivating = false;
        }
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_isActivating || ActiveTab is null)
        {
            return;
        }

        if (!ActiveTab.IsDirty)
        {
            ActiveTab.IsDirty = true;
            OnPropertyChanged(nameof(WindowTitle));
        }

        // Clear loading status on first edit so it doesn't permanently override status text
        if (LoadingStatus is not null)
        {
            LoadingStatus = null;
        }

        UpdateGitGutterMarkers();
        ScheduleRoslynAnalysis();
    }

    public void SwitchToTab(OpenFileTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);

        if (_isActivating || tab == ActiveTab)
        {
            return;
        }

        ActivateTab(tab);
    }

    /// <summary>
    /// Raised when a NuGet package node is double-clicked in the explorer tree.
    /// The argument is the package ID to highlight in the NuGet Package Manager.
    /// </summary>
    internal event Action<string>? NuGetPackageHighlightRequested;

    public void OnProjectItemSelected(ProjectItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        // Double-clicking a project/solution node toggles expansion
        if (item.ItemType is ProjectItemType.Project or ProjectItemType.Solution)
        {
            item.IsExpanded = !item.IsExpanded;
            return;
        }

        // Double-clicking a NuGet package node opens the package manager to highlight it
        if (item.ItemType is ProjectItemType.Package)
        {
            // Extract the package ID from the display name: "AvalonDock v4.72.1" -> "AvalonDock"
            string displayName = item.Name;
            int spaceIndex = displayName.LastIndexOf(" v", StringComparison.Ordinal);
            string packageId = spaceIndex > 0
                ? displayName[..spaceIndex]
                : displayName;

            NuGetPackageHighlightRequested?.Invoke(packageId);
            return;
        }

        // Virtual dependency/framework nodes toggle expansion
        if (item.ItemType is ProjectItemType.Dependencies or ProjectItemType.Framework)
        {
            item.IsExpanded = !item.IsExpanded;
            return;
        }

        if (!item.IsDirectory)
        {
            OpenFileByPath(item.FullPath);
        }
    }

    /// <summary>
    /// Opens (or toggles expansion for) multiple explorer items at once.
    /// </summary>
    internal void OpenExplorerItems(IReadOnlyList<ProjectItem> items)
    {
        if (items is null)
        {
            return;
        }

        foreach (var item in items)
        {
            OnProjectItemSelected(item);
        }
    }

    /// <summary>
    /// Rebuilds the explorer tree from disk (used by the explorer's Refresh button).
    /// </summary>
    internal void RefreshExplorerItems() => RefreshProjectItems();

    /// <summary>
    /// Creates a new blank file under the selected item (or project root) and opens it.
    /// </summary>
    internal void CreateBlankFile(ProjectItem? selectedItem)
    {
        if (string.IsNullOrWhiteSpace(ProjectRootPath) || !Directory.Exists(ProjectRootPath))
        {
            MessageBox.Show("Load a project or folder before creating a file.", "New File",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Virtual dependency nodes are not real filesystem folders
        if (selectedItem?.ItemType is ProjectItemType.Dependencies or ProjectItemType.Framework or ProjectItemType.Package)
        {
            MessageBox.Show("Cannot create a file under a dependency node.",
                "New File", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var targetFolder = ResolveTemplateTargetFolder(selectedItem, ProjectRootPath);
        var fileName = PromptForFileName("NewFile.cs");
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        if (string.IsNullOrEmpty(Path.GetExtension(fileName)))
        {
            fileName += ".cs";
        }

        var fullPath = Path.Combine(targetFolder, fileName);
        if (File.Exists(fullPath))
        {
            MessageBox.Show($"File already exists:\n{fullPath}", "New File",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            EditorService.WriteFile(fullPath, string.Empty);
            RefreshProjectItems();
            OpenFileByPath(fullPath);
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not create file:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Deletes a file or empty folder from disk and refreshes the explorer tree.
    /// Closes any open tab for a deleted file.
    /// </summary>
    internal void DeleteExplorerItem(ProjectItem? item)
    {
        if (item is null)
        {
            return;
        }

        DeleteExplorerItems([item]);
    }

    /// <summary>
    /// Deletes the given files/folders from disk (multi-select aware) and refreshes
    /// the explorer tree. Closes any open tab for a deleted file.
    /// </summary>
    internal void DeleteExplorerItems(IReadOnlyList<ProjectItem> items)
    {
        if (items is null || items.Count == 0)
        {
            return;
        }

        // Only real filesystem nodes can be deleted; virtual/project/solution nodes cannot.
        var deletable = items
            .Where(i => i.ItemType is not (
                ProjectItemType.Project or
                ProjectItemType.Solution or
                ProjectItemType.Dependencies or
                ProjectItemType.Framework or
                ProjectItemType.Package))
            .Distinct()
            .ToList();

        if (items.Count > deletable.Count)
        {
            MessageBox.Show("Project, solution, and dependency nodes cannot be deleted from the explorer.",
                "Delete", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        if (deletable.Count == 0)
        {
            return;
        }

        var prompt = deletable.Count == 1
            ? deletable[0].IsDirectory
                ? $"Delete folder \"{deletable[0].Name}\" and all its contents?"
                : $"Delete file \"{deletable[0].Name}\"?"
            : $"Delete {deletable.Count} items?";

        if (MessageBox.Show(prompt, "Confirm Delete",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        foreach (var item in deletable)
        {
            try
            {
                if (item.IsDirectory)
                {
                    // Close any tabs for files inside this directory
                    var dirPath = item.FullPath + Path.DirectorySeparatorChar;
                    var affectedTabs = OpenTabs
                        .Where(t => t.FilePath.StartsWith(dirPath, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    foreach (var tab in affectedTabs)
                    {
                        CloseTabCommand.Execute(tab);
                    }

                    Directory.Delete(item.FullPath, recursive: true);
                }
                else
                {
                    // Close the tab if the file is open
                    var tab = OpenTabs.FirstOrDefault(t =>
                        string.Equals(t.FilePath, item.FullPath, StringComparison.OrdinalIgnoreCase));

                    if (tab is not null)
                    {
                        CloseTabCommand.Execute(tab);
                    }

                    File.Delete(item.FullPath);
                }
            }
            catch (IOException ex)
            {
                MessageBox.Show($"Could not delete \"{item.Name}\":\n{ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show($"Access denied for \"{item.Name}\":\n{ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        RefreshProjectItems();
        if (_roslynService.HasMSBuildWorkspace)
        {
            QueueProjectFileReload();
        }
    }

    /// <summary>
    /// Prompts the user for a new name and renames the file or folder on disk.
    /// Updates any open tabs and the Roslyn workspace for renamed .cs files.
    /// </summary>
    internal void RenameExplorerItem(ProjectItem? item)
    {
        if (item is null)
        {
            return;
        }

        // Don't allow renaming project/solution root nodes
        if (item.ItemType is ProjectItemType.Project or ProjectItemType.Solution)
        {
            MessageBox.Show("Cannot rename a project or solution node from the explorer.",
                "Rename", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Don't allow renaming virtual dependency nodes
        if (item.ItemType is ProjectItemType.Dependencies or ProjectItemType.Framework or ProjectItemType.Package)
        {
            MessageBox.Show("Cannot rename a dependency node from the explorer.",
                "Rename", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var newName = PromptForInput("Rename", "New name:", item.Name);
        if (string.IsNullOrWhiteSpace(newName) || newName == item.Name)
        {
            return;
        }

        var parentDir = Path.GetDirectoryName(item.FullPath);
        if (string.IsNullOrEmpty(parentDir))
        {
            return;
        }

        var newPath = Path.Combine(parentDir, newName);
        if (File.Exists(newPath) || Directory.Exists(newPath))
        {
            MessageBox.Show($"An item named \"{newName}\" already exists.", "Rename",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            if (item.IsDirectory)
            {
                Directory.Move(item.FullPath, newPath);
            }
            else
            {
                File.Move(item.FullPath, newPath);

                // If the file is open in a tab, close and reopen at the new path
                var tab = OpenTabs.FirstOrDefault(t =>
                    string.Equals(t.FilePath, item.FullPath, StringComparison.OrdinalIgnoreCase));

                if (tab is not null)
                {
                    var wasDirty = tab.IsDirty;
                    var text = tab == ActiveTab && _editor is not null ? _editor.Text : tab.Document.Text;

                    OpenTabs.Remove(tab);
                    _ = _roslynService.CloseDocumentAsync(tab.FilePath);

                    var newTab = new OpenFileTab(newPath, text);
                    if (wasDirty)
                    {
                        newTab.IsDirty = true;
                    }

                    OpenTabs.Add(newTab);
                    ActivateTab(newTab);
                }
            }

            RefreshProjectItems();
            if (_roslynService.HasMSBuildWorkspace)
            {
                QueueProjectFileReload();
            }
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not rename:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (UnauthorizedAccessException ex)
        {
            MessageBox.Show($"Access denied:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Creates a new subfolder under the selected item (or project root) and refreshes the tree.
    /// </summary>
    internal void CreateNewFolder(ProjectItem? selectedItem)
    {
        if (string.IsNullOrWhiteSpace(ProjectRootPath) || !Directory.Exists(ProjectRootPath))
        {
            MessageBox.Show("Load a project or folder first.", "New Folder",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Virtual dependency nodes are not real filesystem folders
        if (selectedItem?.ItemType is ProjectItemType.Dependencies or ProjectItemType.Framework or ProjectItemType.Package)
        {
            MessageBox.Show("Cannot create a folder under a dependency node.",
                "New Folder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var targetFolder = ResolveTemplateTargetFolder(selectedItem, ProjectRootPath);

        var folderName = PromptForInput("New Folder", "Folder name:", "NewFolder");
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return;
        }

        var fullPath = Path.Combine(targetFolder, folderName);
        if (Directory.Exists(fullPath))
        {
            MessageBox.Show($"Folder already exists:\n{fullPath}", "New Folder",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            Directory.CreateDirectory(fullPath);
            RefreshProjectItems();
        }
        catch (IOException ex)
        {
            MessageBox.Show($"Could not create folder:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// Shows a simple input dialog with the given title, label, and default text.
    /// </summary>
    private static string? PromptForInput(string title, string labelText, string defaultText)
    {
        var inputWindow = new System.Windows.Window
        {
            Title = title,
            Width = 380,
            Height = 150,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
            ResizeMode = System.Windows.ResizeMode.NoResize,
            Owner = System.Windows.Application.Current.MainWindow
        };

        string? result = null;
        var panel = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(12) };

        var label = new System.Windows.Controls.TextBlock
        {
            Text = labelText,
            Margin = new System.Windows.Thickness(0, 0, 0, 6)
        };
        panel.Children.Add(label);

        var textBox = new System.Windows.Controls.TextBox
        {
            Text = defaultText,
            Margin = new System.Windows.Thickness(0, 0, 0, 12)
        };
        textBox.SelectAll();
        panel.Children.Add(textBox);

        var buttonPanel = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };

        var okButton = new System.Windows.Controls.Button
        {
            Content = "OK",
            Width = 75,
            Margin = new System.Windows.Thickness(0, 0, 8, 0),
            IsDefault = true
        };
        okButton.Click += (_, _) =>
        {
            result = textBox.Text.Trim();
            inputWindow.DialogResult = true;
        };
        buttonPanel.Children.Add(okButton);

        var cancelButton = new System.Windows.Controls.Button
        {
            Content = "Cancel",
            Width = 75,
            IsCancel = true
        };
        buttonPanel.Children.Add(cancelButton);

        panel.Children.Add(buttonPanel);
        inputWindow.Content = panel;

        textBox.Loaded += (_, _) => textBox.Focus();

        inputWindow.ShowDialog();
        return result;
    }

    public void OnThemeChanged()
    {
        ApplyEditorTheme();
    }

    private void ApplyEditorTheme()
    {
        if (_editor is null)
        {
            return;
        }

        if (ThemeBrushes.Get(ThemeResourceKeys.EditorLineNumbersForeground) is Brush lineNumberBrush)
        {
            _editor.LineNumbersForeground = lineNumberBrush;
        }

        EditorTheme.Apply(_editor);
        if (_searchPanel is not null)
        {
            _searchPanel.SetResourceReference(SearchPanel.MarkerBrushProperty, ThemeResourceKeys.EditorSearchBackground);
            _searchPanel.MarkerPen = new Pen(ThemeBrushes.Get(ThemeResourceKeys.EditorSearchBorder), 1);
            _searchPanel.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, ThemeResourceKeys.TooltipBackground);
            _searchPanel.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, ThemeResourceKeys.TooltipForeground);
        }
        EditorService.ApplySyntaxHighlightingTheme(_editor.SyntaxHighlighting);

        // Theme brushes may have changed; drop the colorizer's cached brushes.
        RoslynClassificationColorizer.ClearBrushCache();

        _editor.TextArea.TextView.Redraw();
    }

    /// <summary>
    /// Zooms the editor in/out when the user holds Ctrl and scrolls the mouse wheel
    /// by adjusting the rendered font size.
    /// </summary>
    private void OnEditorPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (_editor is null || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            return;
        }

        // One standard wheel notch reports Delta = ±120. Scale proportionally so
        // precision touchpads that emit smaller deltas still zoom smoothly.
        const double FontSizePerNotch = 1.5;

        double steps = e.Delta / 120.0;
        EditorFontSize += steps * FontSizePerNotch;

        // Consume the event so the editor does not also scroll vertically.
        e.Handled = true;
    }

    private void OnTextEntering(object? sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        if (_completionWindow is not null && e.Text.Length > 0)
        {
            var ch = e.Text[0];

            if (ch == '.')
            {
                // Close the current window without inserting so that OnTextEntered
                // can trigger a fresh member-access completion after the '.' is typed.
                _completionWindow.Close();
            }
            else if (RoslynCompletionProvider.IsCommitCharacter(ch))
            {
                _completionWindow.CompletionList.RequestInsertion(e);
            }
        }
    }

    private async void OnTextEntered(object? sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        if (ActiveTab is null || _editor is null)
        {
            return;
        }

        if (e.Text.Length != 1)
        {
            return;
        }

        var typedChar = e.Text[0];

        // Auto-trigger completion on '.' or identifier characters when no window is open
        if (_completionWindow is null && RoslynCompletionProvider.ShouldAutoTrigger(typedChar))
        {
            await ShowCompletionWindowAsync().ConfigureAwait(true);
        }

        // Trigger signature help on '(' or ','  
        if (typedChar is '(' or ',')
        {
            await ShowSignatureHelpAsync().ConfigureAwait(true);
        }
        // On ')' check if we're still inside an outer argument list (nested calls)
        else if (typedChar == ')' && _insightWindow is not null)
        {
            await UpdateSignatureHelpAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Handles caret position changes to update the active parameter highlight
    /// when the signature help window is open, and to schedule lightbulb availability checks.
    /// </summary>
    private async void OnCaretPositionChanged(object? sender, EventArgs e)
    {
        ScheduleLightBulbCheck();

        if (_insightWindow is null)
        {
            return;
        }

        await UpdateSignatureHelpAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Schedules a background check for code action availability on the current caret line.
    /// Hides the lightbulb immediately if the line changed, then probes asynchronously.
    /// </summary>
    private void ScheduleLightBulbCheck()
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            _lightBulbMargin?.Hide();
            _lightBulbLastLine = 0;
            return;
        }

        int currentLine = _editor.TextArea.Caret.Line;
        if (currentLine == _lightBulbLastLine)
        {
            return;
        }

        _lightBulbLastLine = currentLine;
        _lightBulbMargin?.Hide();

        _lightBulbCts?.Cancel();
        _lightBulbCts?.Dispose();
        _lightBulbCts = new CancellationTokenSource();
        CancellationToken ct = _lightBulbCts.Token;
        string filePath = ActiveTab.FilePath;
        string text = _editor.Text;
        int caretOffset = _editor.CaretOffset;
        TextSpan? selectionSpan = GetCurrentSelectionSpan();

        _ = CheckLightBulbAsync(filePath, text, caretOffset, selectionSpan, currentLine, ct);
    }

    private async Task CheckLightBulbAsync(
        string filePath,
        string text,
        int caretOffset,
        TextSpan? selectionSpan,
        int lineNumber,
        CancellationToken cancellationToken)
    {
        try
        {
            // Small delay to avoid excessive queries while the user is moving the caret rapidly
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);

            await _roslynService.UpdateDocumentTextAsync(filePath, text, cancellationToken).ConfigureAwait(false);

            IReadOnlyList<CodeActionItem> items = await _codeActionService
                .GetCodeActionsAsync(filePath, caretOffset, selectionSpan, cancellationToken)
                .ConfigureAwait(false);

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                if (items.Count > 0)
                {
                    _lightBulbMargin?.ShowOnLine(lineNumber);
                }
                else
                {
                    _lightBulbMargin?.Hide();
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer caret movement
        }
    }

    /// <summary>
    /// Handles a click on the lightbulb margin glyph by triggering the code action popup.
    /// </summary>
    private async void OnLightBulbGlyphClicked(object? sender, EventArgs e)
    {
        await ShowCodeActionsAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Shows the Roslyn completion window at the current caret position.
    /// Can be called from keyboard shortcut (Ctrl+Space) or auto-trigger.
    /// </summary>
    public async Task ShowCompletionWindowAsync()
    {
        if (ActiveTab is null || _editor is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        try
        {
            var caretOffset = _editor.CaretOffset;
            var currentText = _editor.Text;

            var result = await _completionProvider.GetCompletionsAsync(
                ActiveTab.FilePath, currentText, caretOffset).ConfigureAwait(true);

            if (result is null || result.Items.Count == 0)
            {
                return;
            }

            // Don't show if another window appeared while we were awaiting
            if (_completionWindow is not null)
            {
                return;
            }

            _completionWindow = new EditorCompletionWindow(_editor.TextArea);

            // Set the start offset so AvalonEdit filters as the user types
            _completionWindow.StartOffset = result.SpanStart;

            RoslynCompletionProvider.ApplyTheme(_completionWindow);

            foreach (var item in result.Items)
            {
                _completionWindow.CompletionList.CompletionData.Add(item);
            }

            _completionWindow.Show();
            _completionWindow.Closed += (_, _) => _completionWindow = null;

            // The Roslyn query is async, so the user may have typed additional characters
            // between the trigger and now. AvalonEdit only filters on subsequent keystrokes,
            // so the initial display would be unfiltered. Pre-filter by extracting the text
            // already typed in the completion span and selecting into the list.
            var currentCaret = _editor.CaretOffset;
            if (currentCaret > _completionWindow.StartOffset)
            {
                var filterText = _editor.Document.GetText(
                    _completionWindow.StartOffset,
                    currentCaret - _completionWindow.StartOffset);
                _completionWindow.CompletionList.SelectItem(filterText);

                // If the filter text doesn't match anything, close immediately
                // so the user never sees an empty completion list.
                if (_completionWindow.CompletionList.SelectedItem is null)
                {
                    _completionWindow.Close();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignored
        }
    }

    /// <summary>
    /// Shows the Roslyn signature help (parameter info) window at the current caret position.
    /// Triggered automatically when typing '(' or ','.
    /// </summary>
    public async Task ShowSignatureHelpAsync()
    {
        if (ActiveTab is null || _editor is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        _signatureHelpCts?.Cancel();
        _signatureHelpCts?.Dispose();
        _signatureHelpCts = new CancellationTokenSource();
        var ct = _signatureHelpCts.Token;

        try
        {
            var caretOffset = _editor.CaretOffset;
            await _roslynService.UpdateDocumentTextAsync(ActiveTab.FilePath, _editor.Text, ct).ConfigureAwait(true);

            var result = await _signatureHelpService.GetSignatureHelpAsync(
                ActiveTab.FilePath, caretOffset, ct).ConfigureAwait(true);

            if (result is null || result.Overloads.Count == 0)
            {
                return;
            }

            CloseSignatureHelp();

            _insightWindow = new OverloadInsightWindow(_editor.TextArea)
            {
                Provider = new SignatureHelpOverloadProvider(result)
            };

            if (ThemeBrushes.Get(ThemeResourceKeys.TooltipBackground) is Brush sigBgBrush)
            {
                _insightWindow.Background = sigBgBrush;
            }

            _insightWindow.Closed += (_, _) => _insightWindow = null;
            _insightWindow.Show();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request
        }
    }

    /// <summary>
    /// Closes the signature help insight window if it is currently open.
    /// </summary>    
    private void CloseSignatureHelp()
    {
        if (_insightWindow is not null)
        {
            _insightWindow.Close();
            _insightWindow = null;
        }
    }

    /// <summary>
    /// Re-evaluates signature help at the current caret position.
    /// Updates the active parameter highlight and overload selection in an existing window,
    /// or closes the window if the caret has moved outside all argument lists.
    /// </summary>
    private async Task UpdateSignatureHelpAsync()
    {
        if (ActiveTab is null || _editor is null || _insightWindow is null
            || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        _signatureHelpCts?.Cancel();
        _signatureHelpCts?.Dispose();
        _signatureHelpCts = new CancellationTokenSource();
        var ct = _signatureHelpCts.Token;

        try
        {
            var caretOffset = _editor.CaretOffset;
            await _roslynService.UpdateDocumentTextAsync(ActiveTab.FilePath, _editor.Text, ct).ConfigureAwait(true);

            // Check if still inside an argument list
            bool insideArgs = await _signatureHelpService.IsInsideArgumentListAsync(
                ActiveTab.FilePath, caretOffset, ct).ConfigureAwait(true);

            if (!insideArgs)
            {
                CloseSignatureHelp();
                return;
            }

            var result = await _signatureHelpService.GetSignatureHelpAsync(
                ActiveTab.FilePath, caretOffset, ct).ConfigureAwait(true);

            if (result is null || result.Overloads.Count == 0)
            {
                CloseSignatureHelp();
                return;
            }

            // Update the existing provider in-place to avoid recreating the window
            if (_insightWindow?.Provider is SignatureHelpOverloadProvider provider)
            {
                provider.UpdateResult(result);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request
        }
    }

    /// <summary>
    /// Triggers background Roslyn analysis (classification + diagnostics) via the scheduler.
    /// Classification, active-document diagnostics, and solution-wide diagnostics run as
    /// independent background tasks with separate debounce delays and cancellation.
    /// <para>
    /// The workspace text is kept in sync incrementally by <see cref="OnDocumentChanged"/>, so
    /// no full-text push is needed here. For large files only the visible range is classified
    /// so the first paint of semantic colors is fast.
    /// </para>
    /// </summary>
    private void ScheduleRoslynAnalysis()
    {
        if (ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        string filePath = ActiveTab.FilePath;

        List<string> openCSharpPaths = [];
        foreach (OpenFileTab tab in OpenTabs)
        {
            if (RoslynWorkspaceService.IsCSharpFile(tab.FilePath))
            {
                openCSharpPaths.Add(tab.FilePath);
            }
        }

        if (_classificationColorizer is not null)
        {
            _classificationColorizer.FilePath = filePath;
        }

        (int Start, int End)? visible = GetVisibleTextRange();
        _analysisScheduler.ScheduleFullAnalysis(
            filePath,
            editorText: null,
            openCSharpPaths,
            visible?.Start,
            visible?.End);
    }

    /// <summary>
    /// Handles classification results from the background scheduler.
    /// Updates the colorizer spans and redraws the editor on the UI thread.
    /// </summary>
    private void OnClassificationCompleted(ClassificationResult result)
    {
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (_classificationColorizer is not null
                && string.Equals(_classificationColorizer.FilePath, result.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                _classificationColorizer.SetClassifiedSpans(result.ClassifiedSpans);
                _editor?.TextArea.TextView.Redraw();

                // Track the classified document range so scrolling triggers viewport
                // re-classification only when the user leaves this region.
                _lastClassifiedBounds = result.ClassifiedSpans.Count > 0
                    ? (result.Start, result.End)
                    : null;
            }
        });
    }

    /// <summary>
    /// Handles diagnostics results from the background scheduler.
    /// Updates squiggles, error list, and status bar on the UI thread.
    /// Skips repopulating the error list and redrawing when nothing changed.
    /// </summary>
    private void OnDiagnosticsCompleted(DiagnosticsResult result)
    {
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            // Only redraw squiggles when the active file's diagnostics actually changed.
            IReadOnlyList<DiagnosticEntry> currentEntries = _diagnosticRenderer?.Entries ?? [];
            if (!currentEntries.SequenceEqual(result.ActiveFileEntries))
            {
                _diagnosticRenderer?.UpdateDiagnostics(result.ActiveFileEntries);
                _editor?.TextArea.TextView.Redraw();
            }

            // Only repopulate the error list when its contents changed. Repopulating a
            // large ObservableCollection row-by-row is expensive, so skip it when possible
            // and cap the displayed rows so a repo full of diagnostics cannot stall the UI.
            const int maxErrorListItems = 2000;
            List<DiagnosticItem> ordered = result.AllItems
                .OrderBy(i => i.Severity)
                .ThenBy(i => i.File)
                .ThenBy(i => i.Line)
                .ThenBy(i => i.Column)
                .Take(maxErrorListItems)
                .ToList();

            if (!_lastDiagnosticItems.SequenceEqual(ordered))
            {
                DiagnosticItems.Clear();
                foreach (DiagnosticItem item in ordered)
                {
                    DiagnosticItems.Add(item);
                }

                _lastDiagnosticItems = ordered;
            }

            int errorCount = result.AllItems.Count(e => e.Severity == DiagnosticSeverity.Error);
            int warningCount = result.AllItems.Count(e => e.Severity == DiagnosticSeverity.Warning);
            if (errorCount > 0 || warningCount > 0)
            {
                _diagnosticStatusText = $"{errorCount} error(s), {warningCount} warning(s)";
            }
            else
            {
                _diagnosticStatusText = null;
            }

            OnPropertyChanged(nameof(StatusText));
        });
    }

    private string? _diagnosticStatusText;

    /// <summary>
    /// Navigates the editor to the source location of the specified diagnostic.
    /// Opens the file if it is not already open.
    /// </summary>
    public void NavigateToDiagnostic(DiagnosticItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (_editor is null)
        {
            return;
        }

        // Open the file if not already in a tab
        var tab = OpenTabs.FirstOrDefault(t =>
            string.Equals(t.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));

        if (tab is null)
        {
            OpenFileByPath(item.FilePath);
            tab = ActiveTab;
        }
        else if (tab != ActiveTab)
        {
            ActivateTab(tab);
        }

        if (tab is null)
        {
            return;
        }

        // Navigate to offset
        var offset = Math.Min(item.StartOffset, _editor.Document.TextLength);
        if (offset >= 0)
        {
            _editor.CaretOffset = offset;
            _editor.ScrollToLine(item.Line);
            _editor.TextArea.Focus();
        }
    }

    /// <summary>
    /// Finds available code fixes for the given diagnostic, applies the first one,
    /// and updates the editor. If multiple fixes are available, applies the first.
    /// </summary>
    public async Task ApplyDiagnosticFixAsync(DiagnosticItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (_editor is null || string.IsNullOrWhiteSpace(item.FilePath))
        {
            return;
        }

        // Navigate to the diagnostic first so the correct file is active
        NavigateToDiagnostic(item);

        try
        {
            IReadOnlyList<CodeActionItem> fixes = await _codeActionService
                .GetCodeFixesForDiagnosticAsync(item.FilePath, item.StartOffset, item.Code)
                .ConfigureAwait(true);

            if (fixes.Count == 0)
            {
                return;
            }

            // Apply the first available fix
            SolutionEditResult? multiResult = await _codeActionService
                .ApplyCodeActionMultiFileAsync(item.FilePath, fixes[0].Action)
                .ConfigureAwait(true);

            if (multiResult is not null)
            {
                ApplySolutionEdits(multiResult);
            }
        }
        catch (OperationCanceledException)
        {
            // Ignored
        }
    }

    /// <summary>
    /// Navigates the editor to the source location of a reference result.
    /// Opens the file if it is not already open.
    /// </summary>
    public void NavigateToReference(ReferenceItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (_editor is null)
        {
            return;
        }

        var tab = OpenTabs.FirstOrDefault(t =>
            string.Equals(t.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));

        if (tab is null)
        {
            OpenFileByPath(item.FilePath);
            tab = ActiveTab;
        }
        else if (tab != ActiveTab)
        {
            ActivateTab(tab);
        }

        if (tab is null)
        {
            return;
        }

        var offset = Math.Min(item.StartOffset, _editor.Document.TextLength);
        if (offset >= 0)
        {
            _editor.CaretOffset = offset;
            _editor.ScrollToLine(item.Line);
            _editor.TextArea.Focus();
        }
    }

    /// <summary>
    /// Opens a file (if not already open) and scrolls the editor to the specified line.
    /// Used by the presentation system to navigate between slides.
    /// </summary>
    public void NavigateToFileLine(string filePath, int line)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (_editor is null)
        {
            return;
        }

        var tab = OpenTabs.FirstOrDefault(t =>
            string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

        if (tab is null)
        {
            OpenFileByPath(filePath);
            tab = ActiveTab;
        }
        else if (tab != ActiveTab)
        {
            ActivateTab(tab);
        }

        if (tab is null)
        {
            return;
        }

        int clampedLine = Math.Max(1, Math.Min(line, _editor.Document.LineCount));
        var documentLine = _editor.Document.GetLineByNumber(clampedLine);
        _editor.CaretOffset = documentLine.Offset;
        _editor.ScrollToLine(clampedLine);
        _editor.TextArea.Focus();
    }

    /// <summary>
    /// Navigates to the source definition for the symbol at the caret (or provided offset).
    /// </summary>
    public async Task GoToDefinitionAsync(int? offset = null)
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        _navigationCts?.Cancel();
        _navigationCts?.Dispose();
        _navigationCts = new CancellationTokenSource();
        var ct = _navigationCts.Token;

        try
        {
            var targetOffset = offset ?? _editor.CaretOffset;
            await _roslynService.UpdateDocumentTextAsync(ActiveTab.FilePath, _editor.Text, ct).ConfigureAwait(true);

            var target = await _navigationService
                .FindDefinitionAsync(ActiveTab.FilePath, targetOffset, ct)
                .ConfigureAwait(true);

            if (target is null)
            {
                return;
            }

            // Open the target file if needed, then move caret to definition location.
            var tab = OpenTabs.FirstOrDefault(t =>
                string.Equals(t.FilePath, target.FilePath, StringComparison.OrdinalIgnoreCase));

            if (tab is null)
            {
                OpenFileByPath(target.FilePath);
                tab = ActiveTab;
            }
            else if (tab != ActiveTab)
            {
                ActivateTab(tab);
            }

            if (tab is null)
            {
                return;
            }

            var clampedOffset = Math.Clamp(target.Offset, 0, _editor.Document.TextLength);
            _editor.CaretOffset = clampedOffset;

            var line = _editor.Document.GetLineByOffset(clampedOffset);
            _editor.ScrollToLine(line.LineNumber);
            _editor.TextArea.Focus();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer navigation request.
        }
    }

    private bool CanGoToDefinition()
    {
        return _editor is not null
            && ActiveTab is not null
            && RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath);
    }

    private bool CanSearchSymbols()
    {
        return !string.IsNullOrWhiteSpace(_loadedProjectOrSolutionPath);
    }

    /// <summary>
    /// Navigates to symbol implementations for the symbol at the caret.
    /// When multiple implementations are found, populates the Find References panel.
    /// </summary>
    public async Task GoToImplementationAsync()
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        var filePath = ActiveTab.FilePath;
        var caretOffset = _editor.CaretOffset;

        await NavigateToRelatedSymbolsAsync(
            "Searching implementations...",
            "implementation(s)",
            "No implementations found",
            ct => _navigationService.FindImplementationsAsync(filePath, caretOffset, ct))
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Navigates to derived classes for the type symbol at the caret.
    /// When multiple derived classes are found, populates the Find References panel.
    /// </summary>
    public async Task GoToDerivedTypesAsync()
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        var filePath = ActiveTab.FilePath;
        var caretOffset = _editor.CaretOffset;

        await NavigateToRelatedSymbolsAsync(
            "Searching derived types...",
            "derived type(s)",
            "No derived types found",
            ct => _navigationService.FindDerivedTypesAsync(filePath, caretOffset, ct))
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Finds all references to the symbol at the caret across the solution and populates the Find References panel.
    /// </summary>
    public async Task FindReferencesAsync()
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        _findReferencesCts?.Cancel();
        _findReferencesCts?.Dispose();
        _findReferencesCts = new CancellationTokenSource();
        var ct = _findReferencesCts.Token;

        FindReferencesStatusText = "Searching...";
        ReferenceItems.Clear();
        ClearReferencePeek();

        try
        {
            var caretOffset = _editor.CaretOffset;
            await _roslynService.UpdateDocumentTextAsync(ActiveTab.FilePath, _editor.Text, ct).ConfigureAwait(true);

            var results = await _navigationService
                .FindReferencesAsync(ActiveTab.FilePath, caretOffset, ct)
                .ConfigureAwait(true);

            ShowReferenceResults(results, "reference(s)", "No references found");
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request
        }
    }

    /// <summary>
    /// Searches the loaded workspace for symbol declarations matching a user-provided name.
    /// </summary>
    public async Task GoToSymbolAsync()
    {
        if (!CanSearchSymbols())
        {
            return;
        }

        string? searchText = PromptForSymbolSearch();
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return;
        }

        _findReferencesCts?.Cancel();
        _findReferencesCts?.Dispose();
        _findReferencesCts = new CancellationTokenSource();
        CancellationToken ct = _findReferencesCts.Token;

        FindReferencesStatusText = $"Searching symbols for '{searchText}'...";
        ReferenceItems.Clear();
        ClearReferencePeek();

        try
        {
            IReadOnlyList<ReferenceItem> results = await _navigationService
                .SearchSymbolsAsync(searchText, ct)
                .ConfigureAwait(true);

            ShowReferenceResults(results, "symbol(s)", $"No symbols found for '{searchText}'");
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request
        }
    }

    private async Task NavigateToRelatedSymbolsAsync(
        string searchingText,
        string successSuffix,
        string notFoundText,
        Func<CancellationToken, Task<IReadOnlyList<ReferenceItem>>> searchAsync)
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        _findReferencesCts?.Cancel();
        _findReferencesCts?.Dispose();
        _findReferencesCts = new CancellationTokenSource();
        var ct = _findReferencesCts.Token;

        FindReferencesStatusText = searchingText;
        ReferenceItems.Clear();
        ClearReferencePeek();

        try
        {
            await _roslynService.UpdateDocumentTextAsync(ActiveTab.FilePath, _editor.Text, ct).ConfigureAwait(true);

            var results = await searchAsync(ct).ConfigureAwait(true);
            ShowReferenceResults(results, successSuffix, notFoundText);

            if (results.Count == 1)
            {
                NavigateToReference(results[0]);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request
        }
    }

    internal void UpdateReferencePeek(ReferenceItem? item)
    {
        if (item is null)
        {
            ClearReferencePeek();
            return;
        }

        ReferencePeekHeaderText = $"{item.KindDisplayName} � {item.SymbolName} ({item.FileName}:{item.Line})";

        string? fileText = null;
        OpenFileTab? openTab = OpenTabs.FirstOrDefault(t => string.Equals(t.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));
        if (openTab is not null)
        {
            fileText = openTab.Document.Text;
        }
        else
        {
            try
            {
                fileText = File.Exists(item.FilePath) ? File.ReadAllText(item.FilePath) : null;
            }
            catch (IOException)
            {
                fileText = null;
            }
            catch (UnauthorizedAccessException)
            {
                fileText = null;
            }
        }

        ReferencePeekContentText = string.IsNullOrEmpty(fileText)
            ? "Preview unavailable."
            : BuildPeekContent(fileText, item.Line, 2);
    }

    private void ShowReferenceResults(
        IReadOnlyList<ReferenceItem> results,
        string successSuffix,
        string notFoundText)
    {
        ReferenceItems.Clear();

        if (results.Count == 0)
        {
            FindReferencesStatusText = notFoundText;
            ClearReferencePeek();
            return;
        }

        foreach (ReferenceItem item in results)
        {
            ReferenceItems.Add(item);
        }

        string symbolName = results[0].SymbolName;
        FindReferencesStatusText = $"{symbolName} � {results.Count} {successSuffix}";
        UpdateReferencePeek(results[0]);
    }

    private void ClearReferencePeek()
    {
        ReferencePeekHeaderText = "Select a result to preview";
        ReferencePeekContentText = string.Empty;
    }

    internal static string BuildPeekContent(string fileText, int lineNumber, int contextLineCount)
    {
        ArgumentNullException.ThrowIfNull(fileText);

        string[] lines = fileText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length == 0)
        {
            return string.Empty;
        }

        int targetIndex = Math.Clamp(lineNumber - 1, 0, lines.Length - 1);
        int startLine = Math.Max(0, targetIndex - contextLineCount);
        int endLine = Math.Min(lines.Length - 1, targetIndex + contextLineCount);

        List<string> previewLines = [];
        for (int index = startLine; index <= endLine; index++)
        {
            string marker = index == targetIndex ? ">" : " ";
            previewLines.Add($"{marker} {index + 1,4}: {lines[index]}");
        }

        return string.Join(Environment.NewLine, previewLines);
    }

    /// <summary>
    /// Gets available code actions (fixes + refactorings) at the current caret position.
    /// The returned items are displayed in the CodeActionLightBulb popup.
    /// </summary>
    public async Task ShowCodeActionsAsync()
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        _codeActionsCts?.Cancel();
        _codeActionsCts?.Dispose();
        _codeActionsCts = new CancellationTokenSource();
        var ct = _codeActionsCts.Token;

        try
        {
            int caretOffset = _editor.CaretOffset;
            TextSpan? selectionSpan = GetCurrentSelectionSpan();
            await _roslynService.UpdateDocumentTextAsync(ActiveTab.FilePath, _editor.Text, ct).ConfigureAwait(true);

            IReadOnlyList<CodeActionItem> items = await _codeActionService
                .GetCodeActionsAsync(ActiveTab.FilePath, caretOffset, selectionSpan, ct)
                .ConfigureAwait(true);

            if (items.Count == 0)
            {
                return;
            }

            CodeActionsReady?.Invoke(items);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request
        }
    }

    /// <summary>
    /// Triggers Roslyn member generation actions at the current caret position.
    /// Applies a single matching action automatically, or shows choices when multiple are available.
    /// </summary>
    public async Task GenerateMissingMembersAsync()
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        _codeActionsCts?.Cancel();
        _codeActionsCts?.Dispose();
        _codeActionsCts = new CancellationTokenSource();
        var ct = _codeActionsCts.Token;

        try
        {
            var caretOffset = _editor.CaretOffset;
            await _roslynService.UpdateDocumentTextAsync(ActiveTab.FilePath, _editor.Text, ct).ConfigureAwait(true);

            var items = await _codeActionService
                .GetGenerateMissingMembersActionsAsync(ActiveTab.FilePath, caretOffset, ct)
                .ConfigureAwait(true);

            if (items.Count == 0)
            {
                return;
            }

            if (items.Count == 1)
            {
                await ApplyCodeActionAsync(items[0]).ConfigureAwait(true);
                return;
            }

            CodeActionsReady?.Invoke(items);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request
        }
    }

    /// <summary>
    /// Applies a selected code action and updates the editor text.
    /// For multi-file code actions, updates all affected open tabs and writes
    /// changes to files not currently open.
    /// </summary>
    public async Task ApplyCodeActionAsync(Models.CodeActionItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (_editor is null || ActiveTab is null)
        {
            return;
        }

        try
        {
            var multiResult = await _codeActionService
                .ApplyCodeActionMultiFileAsync(ActiveTab.FilePath, item.Action)
                .ConfigureAwait(true);

            if (multiResult is null)
            {
                return;
            }

            ApplySolutionEdits(multiResult);
        }
        catch (OperationCanceledException)
        {
            // Ignored
        }
    }

    /// <summary>
    /// Raised when code actions are ready to be displayed.
    /// The MainWindow subscribes to show the lightbulb popup.
    /// </summary>
    public event Action<IReadOnlyList<Models.CodeActionItem>>? CodeActionsReady;

    /// <summary>
    /// Raised when an inline rename session is started.
    /// The MainWindow subscribes to wire up the preview panel.
    /// </summary>
    public event Action<InlineRenameSession>? InlineRenameRequested;

    /// <summary>
    /// Starts an inline rename session at the caret position. The adorner is shown
    /// by the MainWindow through the <see cref="InlineRenameRequested"/> event.
    /// </summary>
    public async Task RenameSymbolAsync()
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        // Cancel any previous session
        _inlineRenameSession?.Dispose();
        _inlineRenameSession = null;

        _renameCts?.Cancel();
        _renameCts?.Dispose();
        _renameCts = new CancellationTokenSource();
        CancellationToken ct = _renameCts.Token;

        try
        {
            int caretOffset = _editor.CaretOffset;

            InlineRenameSession session = new(
                _editor, _refactoringService, _roslynService,
                ActiveTab.FilePath, caretOffset);

            session.Committed += OnInlineRenameCommitted;
            session.Cancelled += OnInlineRenameCancelled;

            _inlineRenameSession = session;
            InlineRenameRequested?.Invoke(session);

            await session.StartAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request
        }
    }

    /// <summary>
    /// Commits the Roslyn rename after the inline session is completed.
    /// </summary>
    private async void OnInlineRenameCommitted(object? sender, InlineRenameCommitArgs args)
    {
        _renameCts?.Cancel();
        _renameCts?.Dispose();
        _renameCts = new CancellationTokenSource();
        CancellationToken ct = _renameCts.Token;

        try
        {
            // Sync the original document text before applying the rename
            await _roslynService.UpdateDocumentTextAsync(args.FilePath, _editor!.Text, ct).ConfigureAwait(true);

            SolutionEditResult? result = await _refactoringService
                .RenameSymbolAsync(args.FilePath, args.CaretOffset, args.NewName, ct)
                .ConfigureAwait(true);

            if (result is not null)
            {
                ApplySolutionEdits(result);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded
        }
        finally
        {
            CleanupRenameSession();
        }
    }

    private void OnInlineRenameCancelled(object? sender, EventArgs e)
    {
        CleanupRenameSession();
    }

    private void CleanupRenameSession()
    {
        if (_inlineRenameSession is not null)
        {
            _inlineRenameSession.Committed -= OnInlineRenameCommitted;
            _inlineRenameSession.Cancelled -= OnInlineRenameCancelled;
            _inlineRenameSession.Dispose();
            _inlineRenameSession = null;
        }
    }

    /// <summary>
    /// Triggers the Extract Method refactoring on the current text selection.
    /// This works by finding the "Extract method" code action and applying it.
    /// </summary>
    public async Task ExtractMethodAsync()
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return;
        }

        _codeActionsCts?.Cancel();
        _codeActionsCts?.Dispose();
        _codeActionsCts = new CancellationTokenSource();
        var ct = _codeActionsCts.Token;

        try
        {
            TextSpan? selectionSpan = GetCurrentSelectionSpan();
            if (selectionSpan is null)
            {
                return;
            }

            await _roslynService.UpdateDocumentTextAsync(ActiveTab.FilePath, _editor.Text, ct).ConfigureAwait(true);

            IReadOnlyList<CodeActionItem> extractActions = await _codeActionService
                .GetExtractMethodActionsAsync(ActiveTab.FilePath, selectionSpan.Value, ct)
                .ConfigureAwait(true);

            if (extractActions.Count == 1)
            {
                await ApplyCodeActionAsync(extractActions[0]).ConfigureAwait(true);
                return;
            }

            if (extractActions.Count > 1)
            {
                CodeActionsReady?.Invoke(extractActions);
                return;
            }

            IReadOnlyList<CodeActionItem> items = await _codeActionService
                .GetCodeActionsAsync(ActiveTab.FilePath, selectionSpan.Value.Start, selectionSpan, ct)
                .ConfigureAwait(true);

            if (items.Count > 0)
            {
                CodeActionsReady?.Invoke(items);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request
        }
    }

    private TextSpan? GetCurrentSelectionSpan()
    {
        if (_editor is null)
        {
            return null;
        }

        ICSharpCode.AvalonEdit.Editing.Selection selection = _editor.TextArea.Selection;
        if (selection.IsEmpty)
        {
            return null;
        }

        int startOffset = _editor.Document.GetOffset(selection.StartPosition.Location);
        int endOffset = _editor.Document.GetOffset(selection.EndPosition.Location);
        int selectionStart = Math.Min(startOffset, endOffset);
        int selectionEnd = Math.Max(startOffset, endOffset);

        return TextSpan.FromBounds(selectionStart, selectionEnd);
    }

    /// <summary>
    /// Applies a full solution edit: updates changed files in open tabs or on disk,
    /// writes newly added files to disk, removes deleted files from the workspace,
    /// and keeps Roslyn workspace state in sync.
    /// </summary>
    private void ApplySolutionEdits(Models.SolutionEditResult editResult)
    {
        Debug.WriteLine($"[ApplySolutionEdits] Applying edits: {editResult.ChangedFiles.Count} changed, {editResult.AddedFiles.Count} added, {editResult.RemovedFiles.Count} removed");

        List<string>? writeFailures = null;

        // 1. Changed documents
        foreach (var (filePath, newText) in editResult.ChangedFiles)
        {
            OpenFileTab? tab = OpenTabs.FirstOrDefault(t =>
                string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

            if (tab is not null && tab == ActiveTab && _editor is not null)
            {
                _editor.Text = newText;
            }
            else if (tab is not null)
            {
                tab.Document.Text = newText;
                tab.IsDirty = true;
            }
            else
            {
                if (!TryWriteFile(filePath, newText))
                {
                    writeFailures ??= [];
                    writeFailures.Add(filePath);
                }
            }

            _ = _roslynService.UpdateDocumentTextAsync(filePath, newText);
        }

        // 2. Added documents
        foreach (var (filePath, newText) in editResult.AddedFiles)
        {
            if (!TryWriteFile(filePath, newText))
            {
                writeFailures ??= [];
                writeFailures.Add(filePath);
            }

            _ = _roslynService.OpenOrUpdateDocumentAsync(filePath, newText);
        }

        // 3. Removed documents
        foreach (string filePath in editResult.RemovedFiles)
        {
            // Close the tab if it is open
            OpenFileTab? tab = OpenTabs.FirstOrDefault(t =>
                string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

            if (tab is not null)
            {
                OpenTabs.Remove(tab);
                if (tab == ActiveTab)
                {
                    ActiveTab = OpenTabs.FirstOrDefault();
                }
            }

            _ = _roslynService.CloseDocumentAsync(filePath);

            // Delete the file from disk if it exists
            try
            {
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }
            }
            catch (IOException ex)
            {
                Debug.WriteLine($"[ApplySolutionEdits] Failed to delete file '{filePath}': {ex.Message}");
                writeFailures ??= [];
                writeFailures.Add(filePath);
            }
            catch (UnauthorizedAccessException ex)
            {
                Debug.WriteLine($"[ApplySolutionEdits] Access denied deleting file '{filePath}': {ex.Message}");
                writeFailures ??= [];
                writeFailures.Add(filePath);
            }
        }

        if (writeFailures is not null)
        {
            string fileList = string.Join("\n", writeFailures);
            MessageBox.Show(
                $"Could not write/delete the following files:\n{fileList}",
                "Multi-File Edit Warning",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        if (_roslynService.HasMSBuildWorkspace
            && (editResult.AddedFiles.Count > 0 || editResult.RemovedFiles.Count > 0))
        {
            QueueProjectFileReload();
        }

        ScheduleRoslynAnalysis();
    }

    /// <summary>
    /// Attempts to write content to a file, returning false on I/O or access errors.
    /// </summary>
    private static bool TryWriteFile(string filePath, string content)
    {
        try
        {
            EditorService.WriteFile(filePath, content);
            return true;
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"[ApplySolutionEdits] Failed to write file '{filePath}': {ex.Message}");
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.WriteLine($"[ApplySolutionEdits] Access denied writing file '{filePath}': {ex.Message}");
            return false;
        }
    }

    private bool CanExtractMethod()
    {
        return _editor is not null
            && ActiveTab is not null
            && RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath)
            && _editor.TextArea.Selection is { IsEmpty: false };
    }

    private void OpenRepositoryForPath(string path)
    {
        // A worktree view from the previous workspace does not carry over.
        CloseViewedWorktree();
        _selectedGitWorktree = null;

        _gitService.TryOpenRepository(path);
        ConfigureGitStatusWatcher(_gitService.RepositoryWorkingDirectory);
        ApplyGitStatusToTree(_gitService.GetStatus());
        UpdateGitRepositoryState();
    }

    private async Task CommitChangesAsync()
    {
        string? message = PromptForInput("Git Commit", "Commit message:", GitCommitMessage);
        if (message is null)
        {
            return;
        }

        await CommitChangesAsync(message).ConfigureAwait(true);
    }

    private async Task CommitChangesFromPanelAsync()
    {
        try
        {
            if (StagedChanges.Count == 0)
            {
                ChangesGitService.StageAll();
            }
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Git Commit",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Git Commit",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        catch (LibGit2Sharp.LibGit2SharpException ex)
        {
            MessageBox.Show($"Commit preparation failed:\n{ex.Message}", "Git Commit",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await CommitChangesAsync(GitCommitMessage).ConfigureAwait(true);
    }

    private async Task CommitChangesAsync(string? commitMessage)
    {
        if (string.IsNullOrWhiteSpace(commitMessage))
        {
            MessageBox.Show("Commit message is required.", "Git Commit",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            await ChangesGitService.CommitAsync(commitMessage.Trim()).ConfigureAwait(true);
            RefreshGitStatus();
            GitCommitMessage = string.Empty;
            MessageBox.Show("Commit created.", "Git Commit",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Git Commit",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Git Commit",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (LibGit2Sharp.LibGit2SharpException ex)
        {
            MessageBox.Show($"Commit failed:\n{ex.Message}", "Git Commit",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshGitStatus()
    {
        _gitService.RefreshStatus();
        _viewedWorktreeGitService?.RefreshStatus();
        RefreshGitChangesLists();
        UpdateGitRepositoryState();
    }

    internal static bool CanCommitGitChanges(bool isRepositoryOpen, int unstagedCount, int stagedCount, string? commitMessage)
    {
        return isRepositoryOpen
            && (unstagedCount > 0 || stagedCount > 0)
            && !string.IsNullOrWhiteSpace(commitMessage);
    }

    internal static string GetGitCommitButtonText(int stagedCount)
    {
        return stagedCount > 0 ? "Commit Staged" : "Commit";
    }

    internal static string GetGitChangesStatusText(bool isRepositoryOpen, int unstagedCount, int stagedCount)
    {
        if (!isRepositoryOpen)
        {
            return "No repository";
        }

        int totalCount = unstagedCount + stagedCount;
        if (totalCount == 0)
        {
            return "No changes";
        }

        if (stagedCount == 0)
        {
            return totalCount == 1 ? "1 change" : $"{totalCount} changes";
        }

        return $"{unstagedCount} unstaged, {stagedCount} staged";
    }

    private void InitializeGitRepository()
    {
        if (string.IsNullOrWhiteSpace(ProjectRootPath) || !Directory.Exists(ProjectRootPath))
        {
            return;
        }

        if (!_gitService.TryInitializeRepository(ProjectRootPath))
        {
            MessageBox.Show($"Failed to initialize Git repository:\n{ProjectRootPath}", "Git",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ConfigureGitStatusWatcher(_gitService.RepositoryWorkingDirectory);
        ApplyGitStatusToTree(_gitService.GetStatus());
        UpdateGitRepositoryState();
    }

    private void DiscardFile(GitChangesEntry? entry)
    {
        if (entry is null) return;

        var result = MessageBox.Show(
            $"Discard all changes to \"{entry.RelativePath}\"?\nThis cannot be undone.",
            "Discard Changes",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes) return;

        ExecuteGitOperation(() => ChangesGitService.DiscardFile(entry.RelativePath));
    }

    private void ResolveConflict(GitChangesEntry? entry, GitConflictResolution resolution)
    {
        if (entry is null)
        {
            return;
        }

        ExecuteGitOperation(() => ChangesGitService.ResolveConflict(entry.RelativePath, resolution));

        if (_editor is not null && ActiveTab is not null
            && string.Equals(ActiveTab.FilePath, entry.FullPath, StringComparison.OrdinalIgnoreCase)
            && File.Exists(entry.FullPath))
        {
            var updatedText = EditorService.ReadFile(entry.FullPath);
            _editor.Text = updatedText;
            ActiveTab.Document.Text = updatedText;
        }

        UpdateGitGutterMarkers();
    }

    private void ExecuteGitOperation(Action operation)
    {
        try
        {
            operation();

            // A viewed worktree's repository raises no status events into this view
            // model, so pull its file lists back in explicitly.
            RefreshGitChangesLists();
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Git Error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Git Error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (LibGit2Sharp.LibGit2SharpException ex)
        {
            MessageBox.Show($"Git operation failed:\n{ex.Message}", "Git Error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string AsRelativePath(object? param) =>
        (param as GitChangesEntry)?.RelativePath ?? string.Empty;

    private void UpdateGitGutterMarkers()
    {
        if (_gitGutterMargin is null || _editor is null || ActiveTab is null)
        {
            return;
        }

        if (!_gitService.IsRepositoryOpen || !_gitService.TryGetRelativePath(ActiveTab.FilePath, out var relativePath) || string.IsNullOrWhiteSpace(relativePath))
        {
            _gitGutterCts?.Cancel();
            _gitGutterMargin.UpdateChanges([]);
            return;
        }

        // Debounce: rapid text changes (typing) cancel any pending gutter recompute so the
        // expensive full-text diff only runs after typing pauses.
        _gitGutterCts?.Cancel();
        _gitGutterCts?.Dispose();
        CancellationTokenSource cts = new();
        _gitGutterCts = cts;
        CancellationToken ct = cts.Token;

        string filePath = ActiveTab.FilePath;
        AvalonTextDocument document = ActiveTab.Document;

        _ = RunGitGutterUpdateAsync(filePath, relativePath, document, ct);
    }

    private async Task RunGitGutterUpdateAsync(string filePath, string relativePath, AvalonTextDocument document, CancellationToken cancellationToken)
    {
        try
        {
            // Wait for typing to pause before paying the cost of a full-text diff.
            // The continuation resumes on the UI thread (no ConfigureAwait(false)) so the
            // GitService and the AvalonEdit document are only touched from the UI thread.
            await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);

            string headText = _gitService.GetHeadFileText(relativePath);
            string currentText = document.Text;

            // The pure line-diff runs on a background thread.
            IReadOnlyList<GitLineChange> changes = await Task.Run(
                () => GitLineDiff.ComputeChanges(headText, currentText),
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                // Only apply if the same file is still active.
                if (ActiveTab is null || !string.Equals(ActiveTab.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _gitGutterMargin?.UpdateChanges(changes);
            }, System.Windows.Threading.DispatcherPriority.Background, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer update or tab switch.
        }
        catch (Exception ex)
        {
            // The gutter is best-effort; never let a git read failure disrupt editing.
            Debug.WriteLine($"Git gutter update failed for '{filePath}': {ex.Message}");
        }
    }

    private async Task CheckoutSelectedBranchAsync(string? branchName)
    {
        GitService service = ChangesGitService;

        if (string.IsNullOrWhiteSpace(branchName) || !service.IsRepositoryOpen)
        {
            return;
        }

        if (string.Equals(branchName, service.CurrentBranchName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            await service.CheckoutAsync(branchName).ConfigureAwait(true);
            RefreshProjectItems();
            RefreshGitStatus();
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Git Branch", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshGitBranches();
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Git Branch", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshGitBranches();
        }
        catch (LibGit2Sharp.LibGit2SharpException ex)
        {
            MessageBox.Show($"Branch checkout failed:\n{ex.Message}", "Git Branch",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshGitBranches();
        }
    }

    private async Task CreateBranchAsync()
    {
        var branchName = PromptForInput("Create Branch", "Branch name:", string.Empty);
        if (branchName is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(branchName))
        {
            MessageBox.Show("Branch name is required.", "Git Branch",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            await _gitService.CreateBranchAsync(branchName.Trim()).ConfigureAwait(true);
            RefreshGitBranches();
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Git Branch", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Git Branch", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (LibGit2Sharp.LibGit2SharpException ex)
        {
            MessageBox.Show($"Branch creation failed:\n{ex.Message}", "Git Branch",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task DeleteBranchAsync()
    {
        var defaultBranchName = SelectedGitBranch ?? string.Empty;
        var branchName = PromptForInput("Delete Branch", "Branch name:", defaultBranchName);
        if (branchName is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(branchName))
        {
            MessageBox.Show("Branch name is required.", "Git Branch",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var trimmedName = branchName.Trim();
        var result = MessageBox.Show(
            $"Delete branch '{trimmedName}'?",
            "Delete Branch",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _gitService.DeleteBranchAsync(trimmedName).ConfigureAwait(true);
            RefreshGitBranches();
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Git Branch", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Git Branch", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (LibGit2Sharp.LibGit2SharpException ex)
        {
            MessageBox.Show($"Branch deletion failed:\n{ex.Message}", "Git Branch",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private Task FetchAsync()
    {
        return RunRemoteOperationAsync("Fetch", progress => _gitService.FetchAsync(progress: progress));
    }

    private Task PullAsync()
    {
        return RunRemoteOperationAsync("Pull", progress => _gitService.PullAsync(progress: progress));
    }

    private Task PushAsync()
    {
        return RunRemoteOperationAsync("Push", progress => _gitService.PushAsync(progress: progress));
    }

    private async Task RunRemoteOperationAsync(string operationName, Func<IProgress<string>, Task> operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);
        ArgumentNullException.ThrowIfNull(operation);

        BuildSummary = $"Git {operationName}...";
        var outputEvent = BeginBuildOutputEvent();
        outputEvent.AppendLine($"> git {operationName.ToLowerInvariant()}");
        outputEvent.AppendLine(string.Empty);

        var progress = new Progress<string>(line => AppendBuildOutputLine(line));

        try
        {
            await operation(progress).ConfigureAwait(true);
            BuildSummary = $"Git {operationName} succeeded";
            AppendBuildOutputLine(string.Empty);
            AppendBuildOutputLine($"Git {operationName} completed successfully.");

            RefreshGitStatus();
            UpdateGitRepositoryState();
        }
        catch (OperationCanceledException)
        {
            BuildSummary = $"Git {operationName} cancelled";
            AppendBuildOutputLine("Operation cancelled.");
        }
        catch (ArgumentException ex)
        {
            BuildSummary = $"Git {operationName} failed";
            AppendBuildOutputLine($"Error: {ex.Message}");
            MessageBox.Show(ex.Message, $"Git {operationName}", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException ex)
        {
            BuildSummary = $"Git {operationName} failed";
            AppendBuildOutputLine($"Error: {ex.Message}");
            MessageBox.Show(ex.Message, $"Git {operationName}", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (LibGit2Sharp.LibGit2SharpException ex)
        {
            BuildSummary = $"Git {operationName} failed";
            AppendBuildOutputLine($"Error: {ex.Message}");
            MessageBox.Show($"Git {operationName} failed:\n{ex.Message}",
                $"Git {operationName}", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshGitBranches()
    {
        _isUpdatingSelectedBranch = true;
        try
        {
            GitBranches.Clear();
            foreach (var branch in ChangesGitService.GetLocalBranches())
            {
                GitBranches.Add(branch);
            }

            SelectedGitBranch = ChangesGitService.CurrentBranchName;
        }
        finally
        {
            _isUpdatingSelectedBranch = false;
        }
    }

    /// <summary>
    /// Rebuilds the worktree list, keeping the panel pointed at the same worktree when it
    /// still exists and falling back to the IDE workspace worktree when it does not.
    /// </summary>
    private void RefreshGitWorktrees()
    {
        IReadOnlyList<GitWorktreeInfo> worktrees = _gitService.GetWorktrees();
        string? previousPath = SelectedGitWorktree?.Path;

        _isUpdatingSelectedWorktree = true;
        try
        {
            GitWorktrees.Clear();
            foreach (GitWorktreeInfo worktree in worktrees)
            {
                GitWorktrees.Add(worktree);
            }

            GitWorktreeInfo? selected =
                GitWorktrees.FirstOrDefault(worktree => AreSamePath(worktree.Path, previousPath))
                ?? GitWorktrees.FirstOrDefault(worktree => worktree.IsWorkspace);

            // Assigned through the backing field: rebuilding the list clears the
            // selector's selection, so the notification must be raised even when the
            // chosen worktree compares equal to the previously selected one.
            _selectedGitWorktree = selected;
            OnPropertyChanged(nameof(SelectedGitWorktree));

            // The viewed worktree was pruned or the workspace moved onto it, so the
            // separate view repository is no longer needed.
            if (selected is null || selected.IsWorkspace)
            {
                CloseViewedWorktree();
            }
        }
        finally
        {
            _isUpdatingSelectedWorktree = false;
        }
    }

    /// <summary>
    /// Points the Git Changes panel at <paramref name="worktree"/> without moving the IDE
    /// workspace. Passing the workspace worktree (or null) returns the panel to it.
    /// </summary>
    private void ViewWorktree(GitWorktreeInfo? worktree)
    {
        CloseViewedWorktree();

        if (worktree is not null && !worktree.IsWorkspace && Directory.Exists(worktree.Path))
        {
            GitService worktreeService = new();
            if (worktreeService.TryOpenRepository(worktree.Path))
            {
                _viewedWorktreeGitService = worktreeService;
            }
            else
            {
                worktreeService.Dispose();
                MessageBox.Show($"Could not open the worktree repository:\n{worktree.Path}",
                    "Git Worktree", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        ConfigureGitStatusWatcher(ChangesGitService.RepositoryWorkingDirectory);
        RefreshGitChangesLists();
        RefreshGitBranches();
        RefreshGitLog();
        OnPropertyChanged(nameof(GitCommitButtonText));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Disposes the repository opened for a viewed (non-workspace) worktree.</summary>
    private void CloseViewedWorktree()
    {
        _viewedWorktreeGitService?.Dispose();
        _viewedWorktreeGitService = null;
    }

    /// <summary>
    /// Switches the IDE workspace to another worktree, reopening the loaded solution,
    /// project, or folder from that worktree's copy of the tree.
    /// </summary>
    private async Task UseWorktreeAsync(GitWorktreeInfo? worktree)
    {
        if (worktree is null || worktree.IsWorkspace)
        {
            return;
        }

        if (!Directory.Exists(worktree.Path))
        {
            MessageBox.Show($"The worktree directory no longer exists:\n{worktree.Path}",
                "Git Worktree", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshGitWorktrees();
            return;
        }

        string? targetPath = Services.GitWorktreePaths.ComputeWorktreeProjectPath(
            worktree.Path,
            _loadedProjectOrSolutionPath,
            _gitService.RepositoryWorkingDirectory);

        // The worktree is becoming the workspace, so the separate view repository (and
        // its file handles) must be released before the project is reloaded.
        CloseViewedWorktree();

        if (!string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath))
        {
            if (IsSolutionFile(targetPath))
            {
                await LoadSolutionFileAsync(targetPath).ConfigureAwait(true);
                return;
            }

            if (Path.GetExtension(targetPath).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                await LoadProjectFileAsync(targetPath).ConfigureAwait(true);
                return;
            }
        }

        // No solution or project of the same name exists in the worktree — open the
        // worktree directory as a plain folder instead.
        LoadProjectRoot(worktree.Path);
    }

    /// <summary>Compares two file-system paths using the platform's path casing rules.</summary>
    private static bool AreSamePath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            comparison);
    }

    private void RefreshGitLog()
    {
        GitCommitHistory.Clear();

        var commits = ChangesGitService.GetCommitHistory();
        foreach (var commit in commits)
        {
            GitCommitHistory.Add(commit);
        }

        GitLogStatusText = commits.Count > 0
            ? $"{commits.Count} commit(s)"
            : "No commits";
    }

    private void UpdateGitRepositoryState()
    {
        RefreshGitWorktrees();
        RefreshGitBranches();
        RefreshGitLog();
        OnPropertyChanged(nameof(CanInitializeGitRepository));
        OnPropertyChanged(nameof(GitRepositoryStatusText));
        OnPropertyChanged(nameof(IsGitRepositoryOpen));
        OnPropertyChanged(nameof(GitCommitButtonText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void OnGitStatusChanged(IReadOnlyList<GitFileStatusEntry> entries)
    {
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            ApplyGitStatusToTree(entries);
            UpdateGitGutterMarkers();
            UpdateGitRepositoryState();
        });
    }

    private void ApplyGitStatusToTree(IReadOnlyList<GitFileStatusEntry> entries)
    {
        var workDir = _gitService.RepositoryWorkingDirectory;
        if (workDir is null)
        {
            ClearGitBadgesOnItems(ProjectItems);
            ClearGitChangesCollections();
            return;
        }

        var statusByPath = new Dictionary<string, GitStatusBadge>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            // LibGit2Sharp uses forward-slash separators; normalize to the OS separator.
            var normalized = entry.FilePath.Replace('/', Path.DirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.Combine(workDir, normalized));
            statusByPath[fullPath] = ToGitStatusBadge(entry.Status);
        }

        foreach (var item in ProjectItems)
        {
            ApplyBadgeToItem(item, statusByPath);
        }

        RefreshGitChangesLists();
    }

    /// <summary>
    /// Repopulates the Git Changes panel lists from the worktree currently selected in
    /// the panel, which is the IDE workspace unless another worktree is being viewed.
    /// </summary>
    private void RefreshGitChangesLists()
    {
        GitService service = ChangesGitService;
        string? workingDirectory = service.RepositoryWorkingDirectory;

        if (!service.IsRepositoryOpen || string.IsNullOrEmpty(workingDirectory))
        {
            ClearGitChangesCollections();
            return;
        }

        UpdateGitChangesCollections(service.GetStatus(), workingDirectory);
    }

    private static GitStatusBadge ApplyBadgeToItem(
        ProjectItem item,
        Dictionary<string, GitStatusBadge> statusByPath)
    {
        if (!item.IsDirectory)
        {
            var badge = statusByPath.TryGetValue(item.FullPath, out var b) ? b : GitStatusBadge.None;
            item.GitBadge = badge;
            return badge;
        }

        var worst = GitStatusBadge.None;
        foreach (var child in item.Children)
        {
            var childBadge = ApplyBadgeToItem(child, statusByPath);
            if (BadgeSeverity(childBadge) > BadgeSeverity(worst))
            {
                worst = childBadge;
            }
        }

        item.GitBadge = worst;
        return worst;
    }

    private static void ClearGitBadgesOnItems(IEnumerable<ProjectItem> items)
    {
        foreach (var item in items)
        {
            item.GitBadge = GitStatusBadge.None;
            if (item.IsDirectory)
            {
                ClearGitBadgesOnItems(item.Children);
            }
        }
    }

    private static GitStatusBadge ToGitStatusBadge(LibGit2Sharp.FileStatus status)
    {
        if (status.HasFlag(LibGit2Sharp.FileStatus.Conflicted))         return GitStatusBadge.Conflict;
        if (status.HasFlag(LibGit2Sharp.FileStatus.DeletedFromWorkdir)
            || status.HasFlag(LibGit2Sharp.FileStatus.DeletedFromIndex))  return GitStatusBadge.Deleted;
        if (status.HasFlag(LibGit2Sharp.FileStatus.ModifiedInWorkdir)
            || status.HasFlag(LibGit2Sharp.FileStatus.ModifiedInIndex))   return GitStatusBadge.Modified;
        if (status.HasFlag(LibGit2Sharp.FileStatus.NewInIndex))           return GitStatusBadge.Added;
        if (status.HasFlag(LibGit2Sharp.FileStatus.NewInWorkdir))         return GitStatusBadge.Untracked;
        return GitStatusBadge.None;
    }

    private static int BadgeSeverity(GitStatusBadge badge) => badge switch
    {
        GitStatusBadge.Conflict  => 5,
        GitStatusBadge.Deleted   => 4,
        GitStatusBadge.Modified  => 3,
        GitStatusBadge.Added     => 2,
        GitStatusBadge.Untracked => 1,
        _                        => 0
    };

    private void UpdateGitChangesCollections(IReadOnlyList<GitFileStatusEntry> entries, string workDir)
    {
        UnstagedChanges.Clear();
        StagedChanges.Clear();

        foreach (var entry in entries)
        {
            var relPath = entry.FilePath.Replace('/', Path.DirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.Combine(workDir, relPath));

            var stagedBadge = ToStagedBadge(entry.Status);
            if (stagedBadge != GitStatusBadge.None)
            {
                StagedChanges.Add(new GitChangesEntry(relPath, fullPath, stagedBadge));
            }

            var unstagedBadge = ToUnstagedBadge(entry.Status);
            if (unstagedBadge != GitStatusBadge.None)
            {
                UnstagedChanges.Add(new GitChangesEntry(relPath, fullPath, unstagedBadge));
            }
        }

        GitChangesStatusText = GetGitChangesStatusText(
            _gitService.IsRepositoryOpen,
            UnstagedChanges.Count,
            StagedChanges.Count);
        OnPropertyChanged(nameof(GitCommitButtonText));
    }

    private void ClearGitChangesCollections()
    {
        UnstagedChanges.Clear();
        StagedChanges.Clear();
        GitCommitMessage = string.Empty;
        GitChangesStatusText = GetGitChangesStatusText(
            _gitService.IsRepositoryOpen,
            UnstagedChanges.Count,
            StagedChanges.Count);
        OnPropertyChanged(nameof(GitCommitButtonText));
    }

    private static GitStatusBadge ToStagedBadge(LibGit2Sharp.FileStatus status)
    {
        if (status.HasFlag(LibGit2Sharp.FileStatus.NewInIndex))       return GitStatusBadge.Added;
        if (status.HasFlag(LibGit2Sharp.FileStatus.ModifiedInIndex))  return GitStatusBadge.Modified;
        if (status.HasFlag(LibGit2Sharp.FileStatus.DeletedFromIndex)) return GitStatusBadge.Deleted;
        return GitStatusBadge.None;
    }

    private static GitStatusBadge ToUnstagedBadge(LibGit2Sharp.FileStatus status)
    {
        if (status.HasFlag(LibGit2Sharp.FileStatus.Conflicted))         return GitStatusBadge.Conflict;
        if (status.HasFlag(LibGit2Sharp.FileStatus.DeletedFromWorkdir)) return GitStatusBadge.Deleted;
        if (status.HasFlag(LibGit2Sharp.FileStatus.ModifiedInWorkdir))  return GitStatusBadge.Modified;
        if (status.HasFlag(LibGit2Sharp.FileStatus.NewInWorkdir))       return GitStatusBadge.Untracked;
        return GitStatusBadge.None;
    }

    /// <summary>
    /// Gets Quick Info (hover tooltip) for the symbol at the given editor offset.
    /// Returns null if no info is available or the file is not a C# file.
    /// Includes diagnostic messages when hovering over a squiggle.
    /// </summary>
    public async Task<QuickInfoResult?> GetQuickInfoAsync(int offset)
    {
        if (_editor is null || ActiveTab is null || !RoslynWorkspaceService.IsCSharpFile(ActiveTab.FilePath))
        {
            return null;
        }

        _quickInfoCts?.Cancel();
        _quickInfoCts?.Dispose();
        _quickInfoCts = new CancellationTokenSource();
        var ct = _quickInfoCts.Token;

        try
        {
            await _roslynService.UpdateDocumentTextAsync(ActiveTab.FilePath, _editor.Text, ct).ConfigureAwait(true);

            // Pass current diagnostics so hover over squiggles shows messages
            var diagnosticEntries = _diagnosticRenderer?.Entries;
            return await _quickInfoService.GetQuickInfoAsync(
                ActiveTab.FilePath, offset, diagnosticEntries, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Closes all open tabs, prompting to save dirty files. Returns false if the user cancels.
    /// </summary>
    private async Task<bool> CloseAllTabsAsync()
    {
        foreach (var tab in OpenTabs.Where(t => t.IsDirty).ToList())
        {
            ActiveTab = tab;
            var result = MessageBox.Show(
                $"Save changes to {tab.FileName}?",
                "Unsaved Changes",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            switch (result)
            {
                case MessageBoxResult.Yes:
                    Save();
                    break;
                case MessageBoxResult.Cancel:
                    return false;
            }
        }

        foreach (var tab in OpenTabs.ToList())
        {
            await _roslynService.CloseDocumentAsync(tab.FilePath).ConfigureAwait(true);
        }

        OpenTabs.Clear();
        DiffTabs.Clear();
        ActiveTab = null;
        DiagnosticItems.Clear();
        _diagnosticRenderer?.UpdateDiagnostics([]);
        _diagnosticStatusText = null;

        if (_editor is not null)
        {
            _editor.Document = new ICSharpCode.AvalonEdit.Document.TextDocument();
        }

        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(StatusText));

        return true;
    }

    /// <summary>
    /// Clears <see cref="LoadingStatus"/> after a delay so it doesn't permanently override status text.
    /// </summary>
    private void ScheduleLoadingStatusClear()
    {
        _loadingStatusClearCts?.Cancel();
        _loadingStatusClearCts = new CancellationTokenSource();
        var ct = _loadingStatusClearCts.Token;

        _ = ClearLoadingStatusAfterDelayAsync(ct);
    }

    private async Task ClearLoadingStatusAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(true);
            LoadingStatus = null;
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer load or manual clear
        }
    }

    /// <summary>
    /// Moves a tab from one index to another in the <see cref="OpenTabs"/> collection.
    /// Called when the user drags a tab to rearrange it.
    /// </summary>
    public void MoveTab(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= OpenTabs.Count)
        {
            return;
        }

        if (toIndex < 0)
        {
            return;
        }

        // Clamp to the last valid index so drop-at-end works correctly.
        // ObservableCollection.Move requires both indices to be valid (0 to Count-1)
        // after the removal. If toIndex >= Count it would fail when the collection
        // shrinks by one after removal.
        if (toIndex >= OpenTabs.Count)
        {
            toIndex = OpenTabs.Count - 1;
        }

        if (fromIndex == toIndex)
        {
            return;
        }

        OpenTabs.Move(fromIndex, toIndex);
    }

    // ── Diff tabs in the editor tab strip ─────────────────────────────

    /// <summary>
    /// Opens (or re-selects) a Git diff tab in the main editor area. If a diff tab
    /// for the same relative path already exists, its content is refreshed instead
    /// of creating a duplicate. Returns the tab that the caller should select.
    /// </summary>
    public GitDiffTab OpenDiffTab(GitDiffTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);

        GitDiffTab? existing = DiffTabs.FirstOrDefault(d =>
            string.Equals(d.RelativePath, tab.RelativePath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Update(tab.OriginalText, tab.ModifiedText);
            return existing;
        }

        DiffTabs.Add(tab);
        return tab;
    }

    /// <summary>Closes a Git diff tab.</summary>
    public void CloseDiffTab(GitDiffTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        DiffTabs.Remove(tab);
    }

    /// <summary>
    /// Mirrors file tab changes into <see cref="EditorTabs"/>. File tabs always
    /// occupy the leading segment of the editor tab strip, so their indices map
    /// directly onto the combined collection.
    /// </summary>
    private void OnOpenTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                for (int i = 0; i < e.NewItems!.Count; i++)
                {
                    EditorTabs.Insert(e.NewStartingIndex + i, e.NewItems[i]!);
                }
                break;
            case NotifyCollectionChangedAction.Remove:
                foreach (object item in e.OldItems!)
                {
                    EditorTabs.Remove(item);
                }
                break;
            case NotifyCollectionChangedAction.Replace:
                for (int i = 0; i < e.OldItems!.Count; i++)
                {
                    EditorTabs[e.OldStartingIndex + i] = e.NewItems![i]!;
                }
                break;
            case NotifyCollectionChangedAction.Move:
                for (int i = 0; i < e.OldItems!.Count; i++)
                {
                    EditorTabs.Move(e.OldStartingIndex + i, e.NewStartingIndex + i);
                }
                break;
            case NotifyCollectionChangedAction.Reset:
                RebuildEditorTabs();
                break;
        }
    }

    /// <summary>
    /// Mirrors diff tab changes into <see cref="EditorTabs"/>. Diff tabs are always
    /// appended after the file tabs, so relative moves translate to the same relative
    /// move at the end of the combined collection.
    /// </summary>
    private void OnDiffTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                foreach (object item in e.NewItems!)
                {
                    EditorTabs.Add(item);
                }
                break;
            case NotifyCollectionChangedAction.Remove:
                foreach (object item in e.OldItems!)
                {
                    EditorTabs.Remove(item);
                }
                break;
            case NotifyCollectionChangedAction.Replace:
                foreach (object item in e.OldItems!)
                {
                    EditorTabs.Remove(item);
                }
                foreach (object item in e.NewItems!)
                {
                    EditorTabs.Add(item);
                }
                break;
            case NotifyCollectionChangedAction.Move:
                for (int i = 0; i < e.OldItems!.Count; i++)
                {
                    EditorTabs.Move(OpenTabs.Count + e.OldStartingIndex + i,
                                    OpenTabs.Count + e.NewStartingIndex + i);
                }
                break;
            case NotifyCollectionChangedAction.Reset:
                RebuildEditorTabs();
                break;
        }
    }

    /// <summary>Rebuilds the combined editor tab strip from the two source collections.</summary>
    private void RebuildEditorTabs()
    {
        EditorTabs.Clear();
        foreach (OpenFileTab tab in OpenTabs)
        {
            EditorTabs.Add(tab);
        }
        foreach (GitDiffTab diffTab in DiffTabs)
        {
            EditorTabs.Add(diffTab);
        }
    }

    /// <summary>
    /// Cancels any in-flight project/solution load.
    /// </summary>
    private void CancelPreviousLoad()
    {
        if (_loadCts is not null)
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
            _loadCts = null;
        }
    }

    private bool CanBuild() => SelectedBuildTarget is not null && !_buildService.IsRunning && !Debugger.IsActive;

    private bool CanRunProject() => SelectedBuildTarget is not null && !Debugger.IsActive && (!_buildService.IsRunning || _isProjectRunInProgress);

    /// <summary>
    /// Selects the specified build target from the Build menu submenu.
    /// </summary>
    private void SelectBuildTarget(BuildTargetItem? target)
    {
        if (target is not null)
        {
            SelectedBuildTarget = target;
        }
    }

    private void ExecuteRunCommand()
    {
        if (_isProjectRunInProgress)
        {
            CancelBuild();
            return;
        }

        _ = RunProjectAsync();
    }

    /// <summary>
    /// Starts a new build/run/test event in the Build Output panel. Completed events
    /// are preserved so the panel keeps every event in its own text area.
    /// </summary>
    private BuildOutputEvent BeginBuildOutputEvent()
    {
        _activeBuildOutputEvent = new BuildOutputEvent();
        BuildOutputEvents.Add(_activeBuildOutputEvent);
        return _activeBuildOutputEvent;
    }

    /// <summary>
    /// Clears all build output events (invoked by the panel's Clear button).
    /// </summary>
    public void ClearBuildOutput()
    {
        BuildOutputEvents.Clear();
        _activeBuildOutputEvent = null;
    }

    /// <summary>
    /// Appends a line to the current build output event, creating one if necessary
    /// (e.g. output received after the panel was cleared mid-operation).
    /// </summary>
    private BuildOutputEvent AppendBuildOutputLine(string line)
    {
        BuildOutputEvent outputEvent = _activeBuildOutputEvent ??= BeginBuildOutputEvent();
        outputEvent.AppendLine(line);
        return outputEvent;
    }

    /// <summary>
    /// Builds the currently selected build target (solution or project) using the selected configuration.
    /// </summary>
    private async Task BuildProjectAsync()
    {
        var target = SelectedBuildTarget;
        if (target is null)
        {
            return;
        }

        BeginBuildOperation(BuildOperation.Build, null);
        BuildSummary = $"Building ({_selectedConfiguration})...";
        var outputEvent = BeginBuildOutputEvent();
        outputEvent.AppendLine($"> dotnet build \"{target.FullPath}\" --configuration {_selectedConfiguration}");
        outputEvent.AppendLine(string.Empty);

        await _buildService.BuildAsync(target.FullPath, _selectedConfiguration).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the currently selected build target (must be a .csproj) using the selected configuration.
    /// </summary>
    private async Task RunProjectAsync()
    {
        var target = SelectedBuildTarget;
        if (target is null)
        {
            return;
        }

        var runnableProjectPath = ResolveRunnableProjectPath();

        if (string.IsNullOrEmpty(runnableProjectPath))
        {
            BuildSummary = "Run failed";
            var failureEvent = BeginBuildOutputEvent();
            failureEvent.AppendLine("No runnable project (.csproj) could be resolved from the current selection.");
            failureEvent.AppendLine("Select a .csproj target or load a project directly.");
            return;
        }

        LaunchProfile? profile;
        string? profileArguments;
        string? profileWorkingDirectory;

        // Refresh the profile selection so the run uses whichever profile the
        // user picked in the run button dropdown (falling back to the first
        // configured profile or the default when none is available).
        RefreshLaunchProfiles();
        profile = SelectedRunProfile?.Profile;
        profileArguments = profile?.CommandLineArgs;
        profileWorkingDirectory = profile?.WorkingDirectory;
        if (!string.IsNullOrWhiteSpace(profileWorkingDirectory) && !Path.IsPathRooted(profileWorkingDirectory))
        {
            profileWorkingDirectory = Path.Combine(Path.GetDirectoryName(runnableProjectPath)!, profileWorkingDirectory);
        }

        BeginBuildOperation(BuildOperation.Run, runnableProjectPath);
        BuildSummary = string.IsNullOrWhiteSpace(profile?.Name)
            ? $"Running ({_selectedConfiguration})..."
            : $"Running {profile.Name} ({_selectedConfiguration})...";
        var outputEvent = BeginBuildOutputEvent();
        if (profile?.AllowNonRunnableProject == true)
        {
            outputEvent.AppendLine($"> dotnet build \"{runnableProjectPath}\" --configuration {_selectedConfiguration}");
            outputEvent.AppendLine(string.Empty);
            try
            {
                await _buildService.RunNonRunnableProjectAsync(runnableProjectPath, profile, _selectedConfiguration).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _ = Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    AppendBuildOutputLine(exception.Message);
                    BuildSummary = "Run failed";
                    EndBuildOperation(BuildOperation.Run);
                });
            }
            return;
        }
        outputEvent.AppendLine($"> dotnet run --project \"{runnableProjectPath}\" --configuration {_selectedConfiguration}"
            + (string.IsNullOrWhiteSpace(profileArguments) ? string.Empty : $" -- {profileArguments}"));
        outputEvent.AppendLine(string.Empty);

        await _buildService.RunProjectAsync(
            runnableProjectPath,
            programArguments: profileArguments,
            configuration: _selectedConfiguration,
            workingDirectory: profileWorkingDirectory,
            environmentVariables: profile?.EnvironmentVariables).ConfigureAwait(false);
    }

    private string? ResolveRunnableProjectPath()
    {
        var target = SelectedBuildTarget;
        if (target is null)
        {
            return null;
        }

        // If the user selected a .csproj directly, use it
        if (target.IsProject)
        {
            return target.FullPath;
        }

        // If the user selected the solution, find the first .csproj from the loaded projects
        if (target.IsSolution && _loadedSolutionProjectPaths.Count > 0)
        {
            try
            {
                return _loadedSolutionProjectPaths
                    .FirstOrDefault(File.Exists);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// Cancels the currently running build/run process.
    /// </summary>
    private void CancelBuild()
    {
        _isOperationCancellationRequested = _buildService.IsRunning;
        _buildService.Cancel();
    }

    private void OnBuildOutputReceived(string line)
    {
        Application.Current.Dispatcher.BeginInvoke(() => AppendBuildOutputLine(line));
    }

    private void OnBuildProcessExited(int exitCode)
    {
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            BuildOperation completedOperation = _activeBuildOperation;
            AppendBuildOutputLine(string.Empty);
            AppendBuildOutputLine(GetProcessExitLine(exitCode, _isOperationCancellationRequested));
            BuildSummary = GetBuildSummary(completedOperation, exitCode, _isOperationCancellationRequested);
            EndBuildOperation(completedOperation);
        });
    }

    internal static string GetRunCommandText(bool isProjectRunInProgress) => isProjectRunInProgress ? "_Stop Project" : "_Run Project";

    internal static string GetRunQuickButtonText(bool isProjectRunInProgress) => isProjectRunInProgress ? "\u25A0" : "\u25B6";

    internal static string GetRunCommandToolTip(bool isProjectRunInProgress) => isProjectRunInProgress ? "Stop Project" : "Run Project";

    internal static string GetStatusText(
        string? loadingStatus,
        bool isProjectRunInProgress,
        string? runningProjectPath,
        string? activeTabFilePath,
        string? diagnosticStatusText)
    {
        if (!string.IsNullOrEmpty(loadingStatus))
        {
            return loadingStatus;
        }

        if (isProjectRunInProgress)
        {
            return string.IsNullOrWhiteSpace(runningProjectPath)
                ? "Running project..."
                : $"Running: {runningProjectPath}";
        }

        if (string.IsNullOrWhiteSpace(activeTabFilePath))
        {
            return "Ready";
        }

        string status = $"Editing: {activeTabFilePath}";
        if (!string.IsNullOrEmpty(diagnosticStatusText))
        {
            status += $"  |  {diagnosticStatusText}";
        }

        return status;
    }

    private void BeginBuildOperation(BuildOperation operation, string? runningProjectPath)
    {
        _activeBuildOperation = operation;
        _isOperationCancellationRequested = false;
        SetRunState(operation == BuildOperation.Run, runningProjectPath);
        CommandManager.InvalidateRequerySuggested();
    }

    private void EndBuildOperation(BuildOperation completedOperation)
    {
        if (completedOperation == BuildOperation.Run)
        {
            SetRunState(false, null);
        }

        _activeBuildOperation = BuildOperation.None;
        _isOperationCancellationRequested = false;
        CommandManager.InvalidateRequerySuggested();
    }

    private void SetRunState(bool isRunning, string? runningProjectPath)
    {
        bool stateChanged = _isProjectRunInProgress != isRunning
            || !string.Equals(_runningProjectPath, runningProjectPath, StringComparison.Ordinal);

        _isProjectRunInProgress = isRunning;
        _runningProjectPath = runningProjectPath;

        if (!stateChanged)
        {
            return;
        }

        OnPropertyChanged(nameof(IsProjectRunInProgress));
        OnPropertyChanged(nameof(RunCommandText));
        OnPropertyChanged(nameof(RunQuickButtonText));
        OnPropertyChanged(nameof(RunCommandToolTip));
        OnPropertyChanged(nameof(StatusText));
    }

    private static string GetBuildSummary(BuildOperation operation, int exitCode, bool isCancellationRequested)
    {
        if (operation == BuildOperation.Run)
        {
            if (exitCode == 0)
            {
                return "Run completed";
            }

            return isCancellationRequested && exitCode == -1
                ? "Run stopped"
                : $"Run failed (exit code {exitCode})";
        }

        if (exitCode == 0)
        {
            return "Build succeeded";
        }

        return isCancellationRequested && exitCode == -1
            ? "Build cancelled"
            : $"Build failed (exit code {exitCode})";
    }

    private static string GetProcessExitLine(int exitCode, bool isCancellationRequested)
    {
        return isCancellationRequested && exitCode == -1
            ? "Process was stopped."
            : $"Process exited with code {exitCode}.";
    }

    public void Dispose()
    {
        Debugger.Dispose();
        _buildService.OutputReceived -= OnBuildOutputReceived;
        _buildService.ProcessExited -= OnBuildProcessExited;
        _buildService.Dispose();
        _gitService.StatusChanged -= OnGitStatusChanged;
        _gitService.Dispose();
        CloseViewedWorktree();
        DisposeExplorerWatcher();
        _explorerRefreshCts?.Cancel();
        _explorerRefreshCts?.Dispose();
        DisposeProjectFileWatcher();
        _projectFileRefreshCts?.Cancel();
        _projectFileRefreshCts?.Dispose();
        CancelPreviousLoad();
        _loadingStatusClearCts?.Cancel();
        _loadingStatusClearCts?.Dispose();
        _analysisScheduler.ClassificationCompleted -= OnClassificationCompleted;
        _analysisScheduler.DiagnosticsCompleted -= OnDiagnosticsCompleted;
        _analysisScheduler.Dispose();
        _navigationCts?.Cancel();
        _navigationCts?.Dispose();
        _findReferencesCts?.Cancel();
        _findReferencesCts?.Dispose();
        _quickInfoCts?.Cancel();
        _quickInfoCts?.Dispose();
        _signatureHelpCts?.Cancel();
        _signatureHelpCts?.Dispose();
        _codeActionsCts?.Cancel();
        _codeActionsCts?.Dispose();
        _lightBulbCts?.Cancel();
        _lightBulbCts?.Dispose();
        _renameCts?.Cancel();
        _renameCts?.Dispose();
        _inlineRenameSession?.Dispose();
        _roslynService.Dispose();
    }
}
