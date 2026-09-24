using KaneCode.Models;
using KaneCode.Services;
using KaneCode.ViewModels;

namespace KaneCode.Tests.ViewModels;

public class MainViewModelTests
{
    [Fact]
    public void WhenOnlyFolderIsLoadedThenWorkspacePathUsesFolderRoot()
    {
        string folderPath = @"C:\repo\folder-only";

        string? result = MainViewModel.ResolveLoadedWorkspacePath(
            loadedProjectOrSolutionPath: null,
            projectRootPath: folderPath);

        Assert.Equal(folderPath, result);
    }

    [Theory]
    [InlineData(@"C:\repo\App.csproj")]
    [InlineData(@"C:\repo\App.sln")]
    public void WhenProjectOrSolutionIsLoadedThenWorkspacePathUsesLoadedFile(string loadedPath)
    {
        string? result = MainViewModel.ResolveLoadedWorkspacePath(
            loadedProjectOrSolutionPath: loadedPath,
            projectRootPath: @"C:\repo");

        Assert.Equal(loadedPath, result);
    }

    [Fact]
    public void WhenProjectIsNotRunningThenRunCommandTextShowsRun()
    {
        string result = MainViewModel.GetRunCommandText(isProjectRunInProgress: false);

        Assert.Equal("_Run Project", result);
    }

    [Fact]
    public void WhenProjectIsRunningThenRunCommandTextShowsStop()
    {
        string result = MainViewModel.GetRunCommandText(isProjectRunInProgress: true);

        Assert.Equal("_Stop Project", result);
    }

    [Fact]
    public void WhenProjectIsNotRunningThenQuickButtonTextShowsPlaySymbol()
    {
        string result = MainViewModel.GetRunQuickButtonText(isProjectRunInProgress: false);

        Assert.Equal("\u25B6", result);
    }

    [Fact]
    public void WhenProjectIsRunningThenQuickButtonTextShowsStopSymbol()
    {
        string result = MainViewModel.GetRunQuickButtonText(isProjectRunInProgress: true);

        Assert.Equal("\u25A0", result);
    }

    [Fact]
    public void WhenProjectIsRunningThenStatusTextShowsRunningProject()
    {
        string result = MainViewModel.GetStatusText(
            loadingStatus: null,
            isProjectRunInProgress: true,
            runningProjectPath: @"C:\repo\App.csproj",
            activeTabFilePath: @"C:\repo\Program.cs",
            diagnosticStatusText: "1 error(s), 0 warning(s)");

        Assert.Equal("Running: C:\\repo\\App.csproj", result);
    }

    [Fact]
    public void WhenProjectIsNotRunningThenStatusTextShowsEditingAndDiagnostics()
    {
        string result = MainViewModel.GetStatusText(
            loadingStatus: null,
            isProjectRunInProgress: false,
            runningProjectPath: null,
            activeTabFilePath: @"C:\repo\Program.cs",
            diagnosticStatusText: "1 error(s), 0 warning(s)");

        Assert.Equal("Editing: C:\\repo\\Program.cs  |  1 error(s), 0 warning(s)", result);
    }

    [Fact]
    public void WhenGitRepositoryIsNotOpenThenGitChangesStatusShowsNoRepository()
    {
        string result = MainViewModel.GetGitChangesStatusText(
            isRepositoryOpen: false,
            unstagedCount: 0,
            stagedCount: 0);

        Assert.Equal("No repository", result);
    }

    [Fact]
    public void WhenNothingIsStagedThenGitChangesStatusUsesCombinedCount()
    {
        string result = MainViewModel.GetGitChangesStatusText(
            isRepositoryOpen: true,
            unstagedCount: 3,
            stagedCount: 0);

        Assert.Equal("3 changes", result);
    }

    [Fact]
    public void WhenItemsAreStagedThenGitChangesStatusShowsSplitCounts()
    {
        string result = MainViewModel.GetGitChangesStatusText(
            isRepositoryOpen: true,
            unstagedCount: 2,
            stagedCount: 1);

        Assert.Equal("2 unstaged, 1 staged", result);
    }

    [Fact]
    public void WhenRepositoryHasStagedChangesAndCommitMessageThenPanelCommitIsEnabled()
    {
        bool result = MainViewModel.CanCommitGitChanges(
            isRepositoryOpen: true,
            unstagedCount: 0,
            stagedCount: 1,
            commitMessage: "Initial commit");

        Assert.True(result);
    }

    [Fact]
    public void WhenRepositoryHasOnlyUnstagedChangesAndCommitMessageThenPanelCommitIsEnabled()
    {
        bool result = MainViewModel.CanCommitGitChanges(
            isRepositoryOpen: true,
            unstagedCount: 2,
            stagedCount: 0,
            commitMessage: "Initial commit");

        Assert.True(result);
    }

    [Theory]
    [InlineData(false, 0, 1, "Initial commit")]
    [InlineData(true, 0, 0, "Initial commit")]
    [InlineData(true, 0, 1, "")]
    [InlineData(true, 2, 0, "   ")]
    public void WhenPanelCommitRequirementsAreMissingThenPanelCommitIsDisabled(
        bool isRepositoryOpen,
        int unstagedCount,
        int stagedCount,
        string commitMessage)
    {
        bool result = MainViewModel.CanCommitGitChanges(
            isRepositoryOpen,
            unstagedCount,
            stagedCount,
            commitMessage);

        Assert.False(result);
    }

    [Fact]
    public void WhenNoChangesAreStagedThenCommitButtonTextShowsCommit()
    {
        string result = MainViewModel.GetGitCommitButtonText(stagedCount: 0);

        Assert.Equal("Commit", result);
    }

    [Fact]
    public void WhenChangesAreStagedThenCommitButtonTextShowsCommitStaged()
    {
        string result = MainViewModel.GetGitCommitButtonText(stagedCount: 1);

        Assert.Equal("Commit Staged", result);
    }

    [Theory]
    [InlineData(@"C:\repo\App.csproj")]
    [InlineData(@"C:\repo\App.slnx")]
    [InlineData(@"C:\repo\Directory.Build.props")]
    [InlineData(@"C:\repo\Directory.Build.targets")]
    [InlineData(@"C:\repo\Directory.Packages.props")]
    public void WhenPathIsProjectConfigFileThenIsProjectConfigFileReturnsTrue(string filePath)
    {
        Assert.True(MainViewModel.IsProjectConfigFile(filePath));
    }

    [Theory]
    [InlineData(@"C:\repo\obj\Debug\net8.0\Generated.cs")]
    [InlineData(@"C:\repo\bin\Debug\net8.0\App.dll")]
    [InlineData(@"C:\repo\src\Program.cs")]
    public void WhenPathIsBuildOutputOrSourceFileThenIsProjectConfigFileReturnsFalse(string filePath)
    {
        Assert.False(MainViewModel.IsProjectConfigFile(filePath));
    }

    [Fact]
    public void WhenBuildingPeekContentThenTargetLineIsMarkedAndContextIncluded()
    {
        string fileText = "first\nsecond\nthird\nfourth";

        string preview = MainViewModel.BuildPeekContent(fileText, 3, 1);

        Assert.Equal("     2: second\r\n>    3: third\r\n     4: fourth", preview);
    }

    [Fact]
    public void WhenExternalUntrackedCSharpFileChangesInLoadedWorkspaceThenReloadIsRequired()
    {
        bool result = MainViewModel.ShouldReloadWorkspaceForExternalCSharpFileChange(
            @"C:\repo\Services\NewService.cs",
            hasLoadedProjects: true,
            isTrackedDocument: false,
            loadedProjectOrSolutionPath: @"C:\repo\App.csproj");

        Assert.True(result);
    }

    [Theory]
    [InlineData(@"C:\repo\Services\ExistingService.cs", true, true, @"C:\repo\App.csproj")]
    [InlineData(@"C:\repo\notes.txt", true, false, @"C:\repo\App.csproj")]
    [InlineData(@"C:\repo\Services\NewService.cs", false, false, @"C:\repo\App.csproj")]
    [InlineData(@"C:\repo\Services\NewService.cs", true, false, null)]
    public void WhenFileChangeDoesNotRequireProjectReloadThenHelperReturnsFalse(
        string filePath,
        bool hasLoadedProjects,
        bool isTrackedDocument,
        string? loadedProjectOrSolutionPath)
    {
        bool result = MainViewModel.ShouldReloadWorkspaceForExternalCSharpFileChange(
            filePath,
            hasLoadedProjects,
            isTrackedDocument,
            loadedProjectOrSolutionPath);

        Assert.False(result);
    }

    [Theory]
    [InlineData(@"C:\repo\obj\Debug\net8.0\Generated.g.cs")]
    [InlineData(@"C:\repo\bin\Debug\net8.0\App.dll")]
    [InlineData(@"C:\repo\.git\index.lock")]
    public void WhenPathIsInExcludedExplorerAreaThenExplorerRefreshIsSkipped(string filePath)
    {
        bool result = MainViewModel.ShouldRefreshExplorerForPath(filePath, @"C:\repo");

        Assert.False(result);
    }

    [Fact]
    public void WhenPathIsVisibleInExplorerThenExplorerRefreshIsAllowed()
    {
        bool result = MainViewModel.ShouldRefreshExplorerForPath(@"C:\repo\Services\DogService.cs", @"C:\repo");

        Assert.True(result);
    }

    [Fact]
    public void WhenExpandedPathsAreCapturedThenExpandedNodeIsRestored()
    {
        ProjectItem sourceRoot = new(@"C:\repo\App.csproj", ProjectItemType.Project)
        {
            IsExpanded = true
        };
        ProjectItem sourceFolder = new(@"C:\repo\Services", isDirectory: true)
        {
            IsExpanded = true
        };
        sourceRoot.Children.Add(sourceFolder);

        HashSet<string> expandedPaths = MainViewModel.CaptureExpandedPaths([sourceRoot]);

        ProjectItem restoredRoot = new(@"C:\repo\App.csproj", ProjectItemType.Project);
        ProjectItem restoredFolder = new(@"C:\repo\Services", isDirectory: true);
        restoredRoot.Children.Add(restoredFolder);

        MainViewModel.RestoreExpandedPaths(restoredRoot, expandedPaths);

        Assert.True(restoredFolder.IsExpanded);
    }

    [Fact]
    public void WhenExpandedPathsAreCapturedThenCollapsedNodeStaysCollapsed()
    {
        ProjectItem sourceRoot = new(@"C:\repo\App.csproj", ProjectItemType.Project)
        {
            IsExpanded = true
        };
        ProjectItem sourceFolder = new(@"C:\repo\Services", isDirectory: true);
        sourceRoot.Children.Add(sourceFolder);

        HashSet<string> expandedPaths = MainViewModel.CaptureExpandedPaths([sourceRoot]);

        ProjectItem restoredRoot = new(@"C:\repo\App.csproj", ProjectItemType.Project);
        ProjectItem restoredFolder = new(@"C:\repo\Services", isDirectory: true);
        restoredRoot.Children.Add(restoredFolder);

        MainViewModel.RestoreExpandedPaths(restoredRoot, expandedPaths);

        Assert.False(restoredFolder.IsExpanded);
    }

    [Fact]
    public void WhenNoProfilesThenResolveSelectedProfileReturnsNull()
    {
        LaunchProfile? result = MainViewModel.ResolveSelectedProfile(
            profiles: [],
            selectedNamesByProject: null,
            projectPath: @"C:\repo\App.csproj");

        Assert.Null(result);
    }

    [Fact]
    public void WhenNoSavedSelectionThenResolveSelectedProfileReturnsFirstProfile()
    {
        LaunchProfile first = new() { Name = "First" };
        LaunchProfile second = new() { Name = "Second" };

        LaunchProfile? result = MainViewModel.ResolveSelectedProfile(
            profiles: [first, second],
            selectedNamesByProject: null,
            projectPath: @"C:\repo\App.csproj");

        Assert.Same(first, result);
    }

    [Fact]
    public void WhenSavedSelectionMatchesThenResolveSelectedProfileReturnsMatchingProfile()
    {
        LaunchProfile first = new() { Name = "First" };
        LaunchProfile second = new() { Name = "Second" };
        Dictionary<string, string> saved = new(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\repo\App.csproj"] = "Second"
        };

        LaunchProfile? result = MainViewModel.ResolveSelectedProfile(
            profiles: [first, second],
            selectedNamesByProject: saved,
            projectPath: @"C:\repo\App.csproj");

        Assert.Same(second, result);
    }

    [Fact]
    public void WhenSavedSelectionDoesNotMatchThenResolveSelectedProfileFallsBackToFirst()
    {
        LaunchProfile first = new() { Name = "First" };
        LaunchProfile second = new() { Name = "Second" };
        Dictionary<string, string> saved = new(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\repo\App.csproj"] = "RemovedProfile"
        };

        LaunchProfile? result = MainViewModel.ResolveSelectedProfile(
            profiles: [first, second],
            selectedNamesByProject: saved,
            projectPath: @"C:\repo\App.csproj");

        Assert.Same(first, result);
    }

    [Fact]
    public void WhenSavedSelectionMatchesCaseInsensitivelyThenResolveSelectedProfileReturnsMatchingProfile()
    {
        LaunchProfile first = new() { Name = "First" };
        LaunchProfile second = new() { Name = "Second" };
        Dictionary<string, string> saved = new(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\repo\App.csproj"] = "second"
        };

        LaunchProfile? result = MainViewModel.ResolveSelectedProfile(
            profiles: [first, second],
            selectedNamesByProject: saved,
            projectPath: @"C:\repo\App.csproj");

        Assert.Same(second, result);
    }

    [Fact]
    public void WhenEditorFontSizeExceedsMaximumThenItIsClampedToMaximum()
    {
        var viewModel = new MainViewModel();
        viewModel.EditorFontSize = 200;

        Assert.Equal(48, viewModel.EditorFontSize);
    }

    [Fact]
    public void WhenEditorFontSizeBelowMinimumThenItIsClampedToMinimum()
    {
        var viewModel = new MainViewModel();
        viewModel.EditorFontSize = 2;

        Assert.Equal(8, viewModel.EditorFontSize);
    }

    [Fact]
    public void WhenEditorFontSizeSetToValidValueThenItIsApplied()
    {
        var viewModel = new MainViewModel();
        viewModel.EditorFontSize = 16;

        Assert.Equal(16, viewModel.EditorFontSize);
    }

    [Fact]
    public void WhenDiffTabOpenedThenItAppearsInDiffAndEditorTabs()
    {
        var viewModel = new MainViewModel();
        var diff = new GitDiffTab("src/Program.cs", "old", "new");

        GitDiffTab result = viewModel.OpenDiffTab(diff);

        Assert.Same(diff, result);
        Assert.Contains(diff, viewModel.DiffTabs);
        Assert.Contains(diff, viewModel.EditorTabs);
    }

    [Fact]
    public void WhenSameDiffOpenedTwiceThenSingleTabIsRefreshed()
    {
        var viewModel = new MainViewModel();
        var first = new GitDiffTab("src/Program.cs", "old", "new");
        var second = new GitDiffTab("src/Program.cs", "older", "newer");

        GitDiffTab firstResult = viewModel.OpenDiffTab(first);
        GitDiffTab secondResult = viewModel.OpenDiffTab(second);

        Assert.Same(first, secondResult);
        Assert.Single(viewModel.DiffTabs);
        Assert.Equal("older", secondResult.OriginalText);
        Assert.Equal("newer", secondResult.ModifiedText);
        Assert.NotSame(firstResult, second);
    }

    [Fact]
    public void WhenDifferentDiffsOpenedThenSeparateTabsAreCreated()
    {
        var viewModel = new MainViewModel();
        var first = viewModel.OpenDiffTab(new GitDiffTab("src/Program.cs", "old", "new"));
        var second = viewModel.OpenDiffTab(new GitDiffTab("src/Service.cs", "old", "new"));

        Assert.NotSame(first, second);
        Assert.Equal(2, viewModel.DiffTabs.Count);
        Assert.Equal(2, viewModel.EditorTabs.Count);
    }

    [Fact]
    public void WhenDiffTabClosedThenItIsRemovedFromDiffAndEditorTabs()
    {
        var viewModel = new MainViewModel();
        var diff = viewModel.OpenDiffTab(new GitDiffTab("src/Program.cs", "old", "new"));

        viewModel.CloseDiffTab(diff);

        Assert.Empty(viewModel.DiffTabs);
        Assert.DoesNotContain(diff, viewModel.EditorTabs);
    }

    [Fact]
    public void WhenFileAndDiffTabsAreOpenThenEditorTabsKeepsFilesBeforeDiffs()
    {
        var viewModel = new MainViewModel();
        var fileTab = new OpenFileTab(@"C:\repo\Program.cs", "content");
        viewModel.OpenTabs.Add(fileTab);

        var diff = viewModel.OpenDiffTab(new GitDiffTab("src/Program.cs", "old", "new"));
        var secondFileTab = new OpenFileTab(@"C:\repo\Service.cs", "content");
        viewModel.OpenTabs.Add(secondFileTab);

        Assert.Equal(3, viewModel.EditorTabs.Count);
        Assert.Same(fileTab, viewModel.EditorTabs[0]);
        Assert.Same(secondFileTab, viewModel.EditorTabs[1]);
        Assert.Same(diff, viewModel.EditorTabs[2]);
    }

    [Fact]
    public void WhenFileTabIsRemovedThenEditorTabsMirrorsRemoval()
    {
        var viewModel = new MainViewModel();
        var fileTab = new OpenFileTab(@"C:\repo\Program.cs", "content");
        viewModel.OpenTabs.Add(fileTab);
        var diff = viewModel.OpenDiffTab(new GitDiffTab("src/Program.cs", "old", "new"));

        viewModel.OpenTabs.Remove(fileTab);

        Assert.Single(viewModel.EditorTabs);
        Assert.Same(diff, viewModel.EditorTabs[0]);
    }

    [Fact]
    public void WhenAllTabsAreClosedThenEditorTabsIsEmpty()
    {
        var viewModel = new MainViewModel();
        viewModel.OpenTabs.Add(new OpenFileTab(@"C:\repo\Program.cs", "content"));
        viewModel.OpenDiffTab(new GitDiffTab("src/Program.cs", "old", "new"));

        viewModel.OpenTabs.Clear();
        viewModel.DiffTabs.Clear();

        Assert.Empty(viewModel.EditorTabs);
    }

}
