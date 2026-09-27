using System.IO;
using KaneCode.Models;
using LibGit2Sharp;
using LibGit2Sharp.Handlers;

namespace KaneCode.Services;

/// <summary>
/// Provides basic repository detection and open/close lifecycle operations.
/// </summary>
internal sealed class GitService : IDisposable
{
    private Repository? _repository;
    private readonly Dictionary<string, FileStatus> _lastStatusByPath = new(StringComparer.OrdinalIgnoreCase);

    internal event Action<IReadOnlyList<GitFileStatusEntry>>? StatusChanged;

    /// <summary>
    /// Gets or sets the callback LibGit2Sharp uses when a remote requires credentials.
    /// The callback should not persist secrets; it may return null to cancel authentication.
    /// </summary>
    internal CredentialsHandler? CredentialsProvider { get; set; }

    /// <summary>
    /// Gets a value indicating whether a repository is currently open.
    /// </summary>
    internal bool IsRepositoryOpen => _repository is not null;

    /// <summary>
    /// Gets the opened repository working directory path.
    /// </summary>
    internal string? RepositoryWorkingDirectory => _repository?.Info.WorkingDirectory;

    /// <summary>
    /// Gets the currently checked out branch friendly name.
    /// </summary>
    internal string? CurrentBranchName => _repository?.Head?.FriendlyName;

    /// <summary>
    /// Gets all local branch names sorted alphabetically.
    /// </summary>
    internal IReadOnlyList<string> GetLocalBranches()
    {
        if (_repository is null)
        {
            return [];
        }

        return _repository.Branches
            .Where(branch => !branch.IsRemote)
            .Select(branch => branch.FriendlyName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Gets the main worktree and every linked worktree of the open repository,
    /// with the main worktree first. Returns an empty list when no repository is open.
    /// </summary>
    internal IReadOnlyList<GitWorktreeInfo> GetWorktrees()
    {
        if (_repository is null)
        {
            return [];
        }

        string? commonDirectory = ResolveCommonDirectory(_repository);
        if (string.IsNullOrEmpty(commonDirectory))
        {
            return [];
        }

        string? currentDirectory = NormalizeDirectory(_repository.Info.WorkingDirectory);
        List<GitWorktreeInfo> worktrees = [];

        // The main working directory is the parent of the shared .git directory.
        string? mainDirectory = NormalizeDirectory(Path.GetDirectoryName(commonDirectory));
        if (!string.IsNullOrEmpty(mainDirectory) && Directory.Exists(mainDirectory))
        {
            string? mainBranch = DirectoriesEqual(mainDirectory, currentDirectory)
                ? CurrentBranchName
                : ReadHeadBranchName(Path.Combine(commonDirectory, "HEAD"));

            worktrees.Add(new GitWorktreeInfo(
                Path.GetFileName(mainDirectory),
                mainDirectory,
                mainBranch,
                IsMain: true,
                IsWorkspace: DirectoriesEqual(mainDirectory, currentDirectory)));
        }

        foreach (string name in GetLinkedWorktreeNames(_repository))
        {
            (string? directory, string? branch) = ReadWorktreeAdministration(commonDirectory, name);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                // The worktree directory was deleted without pruning its admin entry.
                continue;
            }

            worktrees.Add(new GitWorktreeInfo(
                name,
                directory,
                branch,
                IsMain: false,
                IsWorkspace: DirectoriesEqual(directory, currentDirectory)));
        }

        return worktrees;
    }

    /// <summary>
    /// Gets the latest commit history entries for the opened repository.
    /// </summary>
    internal IReadOnlyList<GitCommitLogItem> GetCommitHistory(int maxCount = 200)
    {
        if (_repository is null)
        {
            return [];
        }

        if (maxCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), "Max count must be greater than zero.");
        }

        return _repository.Commits
            .Take(maxCount)
            .Select(commit => new GitCommitLogItem(
                commit.Id.Sha[..7],
                commit.Id.Sha,
                commit.MessageShort,
                commit.Author.Name,
                commit.Author.When))
            .ToList();
    }

    /// <summary>
    /// Attempts to detect a Git repository from the provided file or directory path.
    /// </summary>
    /// <param name="path">File system path used as the detection starting point.</param>
    /// <param name="repositoryPath">Detected repository path when found.</param>
    /// <returns><see langword="true"/> if a repository is detected; otherwise <see langword="false"/>.</returns>
    internal bool TryDetectRepository(string path, out string? repositoryPath)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A valid path is required.", nameof(path));
        }

        var searchPath = ResolveSearchPath(path);
        if (string.IsNullOrEmpty(searchPath))
        {
            repositoryPath = null;
            return false;
        }

        repositoryPath = Repository.Discover(searchPath);
        return !string.IsNullOrWhiteSpace(repositoryPath);
    }

    /// <summary>
    /// Opens a Git repository discovered from the provided path.
    /// </summary>
    /// <param name="path">File system path used as the repository discovery starting point.</param>
    /// <returns><see langword="true"/> if a repository was opened; otherwise <see langword="false"/>.</returns>
    internal bool TryOpenRepository(string path)
    {
        if (!TryDetectRepository(path, out var repositoryPath) || string.IsNullOrWhiteSpace(repositoryPath))
        {
            CloseRepository();
            return false;
        }

        var repository = new Repository(repositoryPath);
        _repository?.Dispose();
        _repository = repository;
        RefreshStatus();

        return true;
    }

    /// <summary>
    /// Creates a new non-bare Git repository in the given directory and opens it.
    /// A standard C# / Visual Studio .gitignore file is written into the repository root.
    /// </summary>
    internal bool TryInitializeRepository(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A valid path is required.", nameof(path));
        }

        if (!Directory.Exists(path))
        {
            return false;
        }

        var gitDir = Repository.Init(path, isBare: false);
        if (string.IsNullOrWhiteSpace(gitDir))
        {
            return false;
        }

        var repository = new Repository(gitDir);
        _repository?.Dispose();
        _repository = repository;
        _lastStatusByPath.Clear();
        StatusChanged?.Invoke([]);

        WriteGitIgnoreFile(path);

        return true;
    }

    /// <summary>
    /// Writes the standard Visual Studio / C# .gitignore file into the repository root
    /// if one does not already exist.
    /// </summary>
    private static void WriteGitIgnoreFile(string repositoryRoot)
    {
        const string gitIgnoreName = ".gitignore";
        var gitIgnorePath = System.IO.Path.Combine(repositoryRoot, gitIgnoreName);

        if (File.Exists(gitIgnorePath))
        {
            return;
        }

        string content =
"""
## Ignore Visual Studio temporary files, build results, and
## files generated by popular Visual Studio add-ons.
##
## Get latest from https://github.com/github/gitignore/blob/main/VisualStudio.gitignore

# User-specific files
*.rsuser
*.suo
*.user
*.userosscache
*.sln.docstates
*.env

# User-specific files (MonoDevelop/Xamarin Studio)
*.userprefs

# Mono auto generated files
mono_crash.*

# Build results
[Dd]ebug/
[Dd]ebugPublic/
[Rr]elease/
[Rr]eleases/
[Dd]ebug/x64/
[Dd]ebugPublic/x64/
[Rr]elease/x64/
[Rr]eleases/x64/
bin/x64/
obj/x64/
[Dd]ebug/x86/
[Dd]ebugPublic/x86/
[Rr]elease/x86/
[Rr]eleases/x86/
bin/x86/
obj/x86/
[Ww][Ii][Nn]32/
[Aa][Rr][Mm]/
[Aa][Rr][Mm]64/
[Aa][Rr][Mm]64[Ee][Cc]/
bld/
[Oo]bj/
[Oo]ut/
[Ll]og/
[Ll]ogs/

# Build results on 'Bin' directories
**/[Bb]in/*

# Visual Studio 2015/2017 cache/options directory
.vs/

# Visual Studio 2017 auto generated files
Generated\ Files/

# MSTest test Results
[Tt]est[Rr]esult*/
[Bb]uild[Ll]og.*
*.trx

# NUnit
*.VisualState.xml
TestResult.xml
nunit-*.xml

# Approval Tests result files
*.received.*

# Build Results of an ATL Project
[Dd]ebugPS/
[Rr]eleasePS/
dlldata.c

# Benchmark Results
BenchmarkDotNet.Artifacts/

# .NET Core
project.lock.json
project.fragment.lock.json
artifacts/

# ASP.NET Scaffolding
ScaffoldingReadMe.txt

# StyleCop
StyleCopReport.xml

# Files built by Visual Studio
*_i.c
*_p.c
*_h.h
*.ilk
*.meta
*.obj
*.idb
*.iobj
*.pch
*.pdb
*.ipdb
*.pgc
*.pgd
*.rsp
!Directory.Build.rsp
*.sbr
*.tlb
*.tli
*.tlh
*.tmp
*.tmp_proj
*_wpftmp.csproj
*.log
*.tlog
*.vspscc
*.vssscc
.builds
*.pidb
*.svclog
*.scc

# Chutzpah Test files
_Chutzpah*

# Visual C++ cache files
ipch/
*.aps
*.ncb
*.opendb
*.opensdf
*.sdf
*.cachefile
*.VC.db
*.VC.VC.opendb

# Visual Studio profiler
*.psess
*.vsp
*.vspx
*.sap

# Visual Studio Trace Files
*.e2e

# TFS 2012 Local Workspace
$tf/

# Guidance Automation Toolkit
*.gpState

# ReSharper is a .NET coding add-in
_ReSharper*/
*.[Rr]e[Ss]harper
*.DotSettings.user

# TeamCity is a build add-in
_TeamCity*

# DotCover is a Code Coverage Tool
*.dotCover

# AxoCover is a Code Coverage Tool
.axoCover/*
!.axoCover/settings.json

# Coverlet is a free, cross platform Code Coverage Tool
coverage*.json
coverage*.xml
coverage*.info

# Visual Studio code coverage results
*.coverage
*.coveragexml

# NCrunch
_NCrunch_*
.NCrunch_*
.*crunch*.local.xml
nCrunchTemp_*

# MightyMoose
*.mm.*
AutoTest.Net/

# Web workbench (sass)
.sass-cache/

# Installshield output folder
[Ee]xpress/

# DocProject is a documentation generator add-in
DocProject/buildhelp/
DocProject/Help/*.HxT
DocProject/Help/*.HxC
DocProject/Help/*.hhc
DocProject/Help/*.hhk
DocProject/Help/*.hhp
DocProject/Help/Html2
DocProject/Help/html

# Click-Once directory
publish/

# Publish Web Output
*.[Pp]ublish.xml
*.azurePubxml
*.pubxml
*.publishproj

# Microsoft Azure Web App publish settings
PublishScripts/

# NuGet Packages
*.nupkg
# NuGet Symbol Packages
*.snupkg
# The packages folder can be ignored because of Package Restore
**/[Pp]ackages/*
# except build/, which is used as an MSBuild target.
!**/[Pp]ackages/build/

# NuGet v3's project.json files produces more ignorable files
*.nuget.props
*.nuget.targets

# Microsoft Azure Build Output
csx/
*.build.csdef

# Microsoft Azure Emulator
ecf/
rcf/

# Windows Store app package directories and files
AppPackages/
BundleArtifacts/
Package.StoreAssociation.xml
_pkginfo.txt
*.appx
*.appxbundle
*.appxupload

# Visual Studio cache files
*.[Cc]ache
!?*.[Cc]ache/

# Others
ClientBin/
~$*
*~
*.dbmdl
*.dbproj.schemaview
*.jfm
*.pfx
*.publishsettings
orleans.codegen.cs

# RIA/Silverlight projects
Generated_Code/

# Backup & report files from converting an old project file
_UpgradeReport_Files/
Backup*/
UpgradeLog*.XML
UpgradeLog*.htm
ServiceFabricBackup/
*.rptproj.bak

# SQL Server files
*.mdf
*.ldf
*.ndf

# Business Intelligence projects
*.rdl.data
*.bim.layout
*.bim_*.settings
*.rptproj.rsuser
*- [Bb]ackup.rdl
*- [Bb]ackup ([0-9]).rdl
*- [Bb]ackup ([0-9][0-9]).rdl

# Microsoft Fakes
FakesAssemblies/

# GhostDoc plugin setting file
*.GhostDoc.xml

# Node.js Tools for Visual Studio
.ntvs_analysis.dat
node_modules/

# Visual Studio 6 build log
*.plg

# Visual Studio 6 workspace options file
*.opt

# Visual Studio 6 auto-generated workspace file
*.vbw

# Visual Studio 6 workspace and project file
*.dsw
*.dsp

# Visual Studio 6 technical files
*.ncb
*.aps

# Visual Studio LightSwitch build output
**/*.HTMLClient/GeneratedArtifacts
**/*.DesktopClient/GeneratedArtifacts
**/*.DesktopClient/ModelManifest.xml
**/*.Server/GeneratedArtifacts
**/*.Server/ModelManifest.xml
_Pvt_Extensions

# Paket dependency manager
**/.paket/paket.exe
paket-files/

# FAKE - F# Make
**/.fake/

# CodeRush personal settings
**/.cr/personal

# Python Tools for Visual Studio (PTVS)
**/__pycache__/
*.pyc

# Tabs Studio
*.tss

# Telerik's JustMock configuration file
*.jmconfig

# BizTalk build output
*.btp.cs
*.btm.cs
*.odx.cs
*.xsd.cs

# OpenCover UI analysis results
OpenCover/

# Azure Stream Analytics local run output
ASALocalRun/

# MSBuild Binary and Structured Log
*.binlog
MSBuild_Logs/

# AWS SAM Build and Temporary Artifacts folder
.aws-sam

# NVidia Nsight GPU debugger configuration file
*.nvuser

# MFractors (Xamarin productivity tool) working folder
**/.mfractor/

# Local History for Visual Studio
**/.localhistory/

# Visual Studio History (VSHistory) files
.vshistory/

# BeatPulse healthcheck temp database
healthchecksdb

# Backup folder for Package Reference Convert tool in Visual Studio 2017
MigrationBackup/

# Ionide (cross platform F# VS Code tools) working folder
**/.ionide/

# Fody - auto-generated XML schema
FodyWeavers.xsd

# VS Code files for those working on multiple tools
.vscode/*
!.vscode/settings.json
!.vscode/tasks.json
!.vscode/launch.json
!.vscode/extensions.json
!.vscode/*.code-snippets

# Local History for Visual Studio Code
.history/

# Built Visual Studio Code Extensions
*.vsix

# Windows Installer files from build outputs
*.cab
*.msi
*.msix
*.msm
*.msp

# KaneCode local conversation selection
.kanecode/conversations/state.json
""";

        File.WriteAllText(gitIgnorePath, content);
    }

    /// <summary>
    /// Returns the current per-file repository status for changed and untracked files.
    /// </summary>
    internal IReadOnlyList<GitFileStatusEntry> GetStatus()
    {
        if (_repository is null)
        {
            return [];
        }

        var status = _repository.RetrieveStatus();
        return BuildStatusSnapshot(status);
    }

    /// <summary>
    /// Stages the file at the given repository-relative path.
    /// </summary>
    internal void StageFile(string relativePath)
    {
        if (_repository is null) return;
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("A valid path is required.", nameof(relativePath));

        Commands.Stage(_repository, NormalizePath(relativePath));
        RefreshStatus();
    }

    /// <summary>
    /// Stages all unstaged and untracked files.
    /// </summary>
    internal void StageAll()
    {
        if (_repository is null) return;
        Commands.Stage(_repository, "*");
        RefreshStatus();
    }

    /// <summary>
    /// Removes the file at the given repository-relative path from the staging index.
    /// </summary>
    internal void UnstageFile(string relativePath)
    {
        if (_repository is null) return;
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("A valid path is required.", nameof(relativePath));

        Commands.Unstage(_repository, NormalizePath(relativePath));
        RefreshStatus();
    }

    /// <summary>
    /// Removes all staged files from the staging index.
    /// </summary>
    internal void UnstageAll()
    {
        if (_repository is null) return;
        Commands.Unstage(_repository, "*");
        RefreshStatus();
    }

    /// <summary>
    /// Discards working-directory changes to the file at the given repository-relative path.
    /// Untracked new files are deleted from disk; tracked modified or deleted files are
    /// restored from HEAD.
    /// </summary>
    internal void DiscardFile(string relativePath)
    {
        if (_repository is null) return;
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("A valid path is required.", nameof(relativePath));

        var normalizedPath = NormalizePath(relativePath);

        _lastStatusByPath.TryGetValue(normalizedPath, out var fileStatus);

        if (fileStatus.HasFlag(FileStatus.NewInWorkdir))
        {
            // Untracked file — delete from disk.
            var workDir = _repository.Info.WorkingDirectory;
            var fullPath = Path.GetFullPath(Path.Combine(workDir,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));

            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        else
        {
            // Tracked modified/deleted file — restore from HEAD.
            _repository.CheckoutPaths("HEAD", [normalizedPath],
                new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
        }

        RefreshStatus();
    }

    /// <summary>
    /// Gets repository-relative paths that are currently in conflict.
    /// </summary>
    internal IReadOnlyList<string> GetConflictedFiles()
    {
        if (_repository is null)
        {
            return [];
        }

        return _repository.Index.Conflicts
            .Select(conflict => conflict.Ours?.Path ?? conflict.Theirs?.Path ?? conflict.Ancestor?.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Resolves merge conflict markers in a conflicted file by accepting current, incoming, or both sections.
    /// </summary>
    internal void ResolveConflict(string relativePath, GitConflictResolution resolution)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("File path is required.", nameof(relativePath));
        }

        var normalizedPath = NormalizePath(relativePath.Trim());
        var fullPath = Path.GetFullPath(Path.Combine(
            _repository.Info.WorkingDirectory,
            normalizedPath.Replace('/', Path.DirectorySeparatorChar)));

        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException($"Conflict file was not found: {relativePath}");
        }

        var content = File.ReadAllText(fullPath);
        var resolved = ResolveConflictMarkers(content, resolution);
        File.WriteAllText(fullPath, resolved);
        RefreshStatus();
    }

    /// <summary>
    /// Creates a commit from currently staged index changes.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when the commit message is empty.</exception>
    /// <exception cref="InvalidOperationException">Thrown when no repository is open, no staged changes exist, or Git identity is not configured.</exception>
    internal Task CommitAsync(string message, CancellationToken cancellationToken = default)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException("Commit message is required.", nameof(message));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var status = _repository.RetrieveStatus();
        var hasStagedChanges = status.Any(entry => HasStagedChanges(entry.State));
        if (!hasStagedChanges)
        {
            throw new InvalidOperationException("There are no staged changes to commit.");
        }

        var signature = _repository.Config.BuildSignature(DateTimeOffset.Now);
        if (signature is null)
        {
            throw new InvalidOperationException("Git user name and email must be configured before committing.");
        }

        _repository.Commit(message.Trim(), signature, signature);
        RefreshStatus();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Creates a new local branch.
    /// </summary>
    internal Task CreateBranchAsync(string branchName, CancellationToken cancellationToken = default)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(branchName))
        {
            throw new ArgumentException("Branch name is required.", nameof(branchName));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var normalizedName = branchName.Trim();
        if (_repository.Branches[normalizedName] is not null)
        {
            throw new InvalidOperationException($"Branch '{normalizedName}' already exists.");
        }

        _repository.CreateBranch(normalizedName);
        RefreshStatus();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Deletes an existing local branch.
    /// </summary>
    internal Task DeleteBranchAsync(string branchName, CancellationToken cancellationToken = default)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(branchName))
        {
            throw new ArgumentException("Branch name is required.", nameof(branchName));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var normalizedName = branchName.Trim();
        var branch = _repository.Branches[normalizedName];
        if (branch is null || branch.IsRemote)
        {
            throw new InvalidOperationException($"Branch '{normalizedName}' was not found.");
        }

        if (string.Equals(branch.FriendlyName, _repository.Head.FriendlyName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Cannot delete the currently checked-out branch.");
        }

        _repository.Branches.Remove(branch);
        RefreshStatus();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Adds the given repository-relative path to the repository's .gitignore file.
    /// If the .gitignore file does not exist yet, it is created. The path is added
    /// only if it is not already present. After adding, repository status is refreshed.
    /// </summary>
    /// <param name="relativePath">Repository-relative path to add to .gitignore.</param>
    internal void AddToGitIgnore(string relativePath)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A valid path is required.", nameof(relativePath));
        }

        var workingDir = _repository.Info.WorkingDirectory;
        var gitIgnorePath = Path.Combine(workingDir, ".gitignore");

        string? existingContent = null;
        if (File.Exists(gitIgnorePath))
        {
            existingContent = File.ReadAllText(gitIgnorePath);
        }

        var normalizedPath = NormalizePath(relativePath.Trim());

        // Check if the path is already in .gitignore (exact match or as a sub-path).
        if (existingContent is not null)
        {
            var lines = existingContent.Split('\n');
            foreach (var line in lines)
            {
                var trimmed = line.Trim().TrimEnd('/');
                if (trimmed == normalizedPath ||
                    trimmed == normalizedPath.TrimEnd('/'))
                {
                    // Already in .gitignore.
                    RefreshStatus();
                    return;
                }
            }
        }

        var entry = normalizedPath.EndsWith('/') ? normalizedPath : normalizedPath;
        if (existingContent is null)
        {
            File.WriteAllText(gitIgnorePath, entry);
        }
        else
        {
            // Ensure there's a trailing newline before appending.
            var content = existingContent.TrimEnd('\n', '\r');
            content += "\n" + entry;
            File.WriteAllText(gitIgnorePath, content);
        }

        RefreshStatus();
    }

    /// <summary>
    /// Gets side-by-side diff content for a file by comparing HEAD content to working-tree content.
    /// </summary>
    internal Task<GitFileDiffResult> GetFileDiffAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("File path is required.", nameof(relativePath));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var normalizedPath = NormalizePath(relativePath.Trim());
        var originalText = ReadHeadFileText(_repository, normalizedPath);
        var modifiedText = ReadWorkingTreeFileText(_repository, normalizedPath);

        return Task.FromResult(new GitFileDiffResult(relativePath, originalText, modifiedText));
    }

    /// <summary>
    /// Attempts to convert an absolute file path to a repository-relative path.
    /// </summary>
    internal bool TryGetRelativePath(string fullPath, out string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            throw new ArgumentException("File path is required.", nameof(fullPath));
        }

        if (_repository is null)
        {
            relativePath = null;
            return false;
        }

        var workingDirectory = _repository.Info.WorkingDirectory;
        if (!fullPath.StartsWith(workingDirectory, StringComparison.OrdinalIgnoreCase))
        {
            relativePath = null;
            return false;
        }

        relativePath = NormalizePath(Path.GetRelativePath(workingDirectory, fullPath));
        return true;
    }

    /// <summary>
    /// Gets file text from the current HEAD commit for a repository-relative path.
    /// Returns empty text when the file does not exist in HEAD.
    /// </summary>
    internal string GetHeadFileText(string relativePath)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("File path is required.", nameof(relativePath));
        }

        var normalizedPath = NormalizePath(relativePath.Trim());
        return ReadHeadFileText(_repository, normalizedPath);
    }

    /// <summary>
    /// Fetches updates from the specified remote.
    /// </summary>
    internal Task FetchAsync(
        string remoteName = "origin",
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(remoteName))
        {
            throw new ArgumentException("Remote name is required.", nameof(remoteName));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var remote = _repository.Network.Remotes[remoteName]
            ?? throw new InvalidOperationException($"Remote '{remoteName}' was not found.");

        var options = BuildFetchOptions(progress, cancellationToken);
        Commands.Fetch(_repository, remote.Name, Array.Empty<string>(), options, logMessage: null);

        RefreshStatus();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Pulls updates from the specified remote into the current branch.
    /// </summary>
    internal Task PullAsync(
        string remoteName = "origin",
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(remoteName))
        {
            throw new ArgumentException("Remote name is required.", nameof(remoteName));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var remote = _repository.Network.Remotes[remoteName]
            ?? throw new InvalidOperationException($"Remote '{remoteName}' was not found.");

        var signature = _repository.Config.BuildSignature(DateTimeOffset.Now);
        if (signature is null)
        {
            throw new InvalidOperationException("Git user name and email must be configured before pulling.");
        }

        var pullOptions = new PullOptions
        {
            FetchOptions = BuildFetchOptions(progress, cancellationToken)
        };

        Commands.Pull(_repository, signature, pullOptions);
        progress?.Report($"Pulled from '{remote.Name}'.");

        RefreshStatus();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Pushes the current branch to the specified remote.
    /// </summary>
    internal Task PushAsync(
        string remoteName = "origin",
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(remoteName))
        {
            throw new ArgumentException("Remote name is required.", nameof(remoteName));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var branch = _repository.Head;
        if (_repository.Info.IsHeadDetached)
        {
            throw new InvalidOperationException("Cannot push while HEAD is detached.");
        }

        var remote = _repository.Network.Remotes[remoteName]
            ?? throw new InvalidOperationException($"Remote '{remoteName}' was not found.");

        var pushDestination = string.IsNullOrWhiteSpace(branch.UpstreamBranchCanonicalName)
            ? branch.CanonicalName
            : branch.UpstreamBranchCanonicalName;

        var pushOptions = new PushOptions
        {
            CredentialsProvider = CredentialsProvider,
            OnPushTransferProgress = (current, total, bytes) =>
            {
                progress?.Report($"Push progress: {current}/{total} objects, {bytes} bytes");
                return !cancellationToken.IsCancellationRequested;
            },
            OnPackBuilderProgress = (stage, current, total) =>
            {
                progress?.Report($"Packing: {stage} {current}/{total}");
                return !cancellationToken.IsCancellationRequested;
            }
        };

        _repository.Network.Push(remote, $"{branch.CanonicalName}:{pushDestination}", pushOptions);
        progress?.Report($"Pushed '{branch.FriendlyName}' to '{remote.Name}'.");

        RefreshStatus();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Checks out the specified local branch.
    /// </summary>
    internal Task CheckoutAsync(string branchName, CancellationToken cancellationToken = default)
    {
        if (_repository is null)
        {
            throw new InvalidOperationException("No repository is open.");
        }

        if (string.IsNullOrWhiteSpace(branchName))
        {
            throw new ArgumentException("Branch name is required.", nameof(branchName));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var branch = _repository.Branches[branchName];
        if (branch is null || branch.IsRemote)
        {
            throw new InvalidOperationException($"Branch '{branchName}' was not found.");
        }

        Commands.Checkout(_repository, branch);
        RefreshStatus();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Refreshes repository status and raises <see cref="StatusChanged"/> when it differs from the previous snapshot.
    /// </summary>
    internal IReadOnlyList<GitFileStatusEntry> RefreshStatus()
    {
        var snapshot = GetStatus();
        if (!HasStatusChanged(snapshot))
        {
            return snapshot;
        }

        _lastStatusByPath.Clear();
        foreach (var item in snapshot)
        {
            _lastStatusByPath[item.FilePath] = item.Status;
        }

        StatusChanged?.Invoke(snapshot);
        return snapshot;
    }

    /// <summary>
    /// Clones a remote repository into a new directory and opens the resulting repository.
    /// </summary>
    internal async Task CloneAsync(
        string url,
        string destinationPath,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Repository URL is required.", nameof(url));
        }

        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            throw new ArgumentException("Clone destination is required.", nameof(destinationPath));
        }

        string fullDestinationPath = Path.GetFullPath(destinationPath.Trim());
        if (Directory.Exists(fullDestinationPath) && Directory.EnumerateFileSystemEntries(fullDestinationPath).Any())
        {
            throw new InvalidOperationException("The clone destination must be empty or not yet exist.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report($"Cloning '{url.Trim()}'...");

        CloneOptions options = new();
        FetchOptions fetchOptions = BuildFetchOptions(progress, cancellationToken);
        options.FetchOptions.CredentialsProvider = fetchOptions.CredentialsProvider;
        options.FetchOptions.OnTransferProgress = fetchOptions.OnTransferProgress;
        options.FetchOptions.OnProgress = fetchOptions.OnProgress;

        await Task.Run(() => Repository.Clone(url.Trim(), fullDestinationPath, options), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryOpenRepository(fullDestinationPath))
        {
            throw new InvalidOperationException("The repository was cloned, but could not be opened.");
        }

        progress?.Report($"Cloned repository to '{fullDestinationPath}'.");
    }

    /// <summary>
    /// Closes the currently opened repository.
    /// </summary>
    internal void CloseRepository()
    {
        var hadStatus = _lastStatusByPath.Count > 0;

        _repository?.Dispose();
        _repository = null;
        _lastStatusByPath.Clear();

        if (hadStatus)
        {
            StatusChanged?.Invoke([]);
        }
    }

    public void Dispose()
    {
        CloseRepository();
    }

    private static string? ResolveSearchPath(string path)
    {
        if (Directory.Exists(path))
        {
            return path;
        }

        if (File.Exists(path))
        {
            return Path.GetDirectoryName(path);
        }

        return Path.GetDirectoryName(path);
    }

    private static List<GitFileStatusEntry> BuildStatusSnapshot(RepositoryStatus status)
    {
        return status
            .Where(entry => entry.State != FileStatus.Unaltered && entry.State != FileStatus.Ignored)
            .Select(entry => new GitFileStatusEntry(entry.FilePath, entry.State))
            .OrderBy(entry => entry.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool HasStagedChanges(FileStatus status)
    {
        return status.HasFlag(FileStatus.NewInIndex)
            || status.HasFlag(FileStatus.ModifiedInIndex)
            || status.HasFlag(FileStatus.DeletedFromIndex)
            || status.HasFlag(FileStatus.RenamedInIndex)
            || status.HasFlag(FileStatus.TypeChangeInIndex);
    }

    private FetchOptions BuildFetchOptions(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        return new FetchOptions
        {
            CredentialsProvider = CredentialsProvider,
            OnTransferProgress = stats =>
            {
                progress?.Report($"Fetch progress: {stats.ReceivedObjects}/{stats.TotalObjects} objects ({stats.ReceivedBytes} bytes)");
                return !cancellationToken.IsCancellationRequested;
            },
            OnProgress = message =>
            {
                if (!string.IsNullOrWhiteSpace(message))
                {
                    progress?.Report(message.Trim());
                }

                return !cancellationToken.IsCancellationRequested;
            }
        };
    }

    private static string ReadHeadFileText(Repository repository, string normalizedPath)
    {
        var tip = repository.Head.Tip;
        if (tip is null)
        {
            return string.Empty;
        }

        var entry = tip[normalizedPath];
        if (entry?.Target is not Blob blob)
        {
            return string.Empty;
        }

        using var stream = blob.GetContentStream();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string ReadWorkingTreeFileText(Repository repository, string normalizedPath)
    {
        var relativePath = normalizedPath.Replace('/', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(repository.Info.WorkingDirectory, relativePath));
        return File.Exists(fullPath) ? File.ReadAllText(fullPath) : string.Empty;
    }

    private static string ResolveConflictMarkers(string content, GitConflictResolution resolution)
    {
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var output = new List<string>(lines.Length);

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (!line.StartsWith("<<<<<<<", StringComparison.Ordinal))
            {
                output.Add(line);
                continue;
            }

            var currentLines = new List<string>();
            var incomingLines = new List<string>();

            index++;
            while (index < lines.Length && !lines[index].StartsWith("=======", StringComparison.Ordinal))
            {
                currentLines.Add(lines[index]);
                index++;
            }

            if (index >= lines.Length)
            {
                throw new InvalidOperationException("Malformed conflict markers: missing ======= section delimiter.");
            }

            index++;
            while (index < lines.Length && !lines[index].StartsWith(">>>>>>>", StringComparison.Ordinal))
            {
                incomingLines.Add(lines[index]);
                index++;
            }

            if (index >= lines.Length)
            {
                throw new InvalidOperationException("Malformed conflict markers: missing >>>>>>> section terminator.");
            }

            switch (resolution)
            {
                case GitConflictResolution.AcceptCurrent:
                    output.AddRange(currentLines);
                    break;
                case GitConflictResolution.AcceptIncoming:
                    output.AddRange(incomingLines);
                    break;
                case GitConflictResolution.AcceptBoth:
                    output.AddRange(currentLines);
                    output.AddRange(incomingLines);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(resolution), resolution, "Unsupported conflict resolution strategy.");
            }
        }

        return string.Join(Environment.NewLine, output);
    }

    private bool HasStatusChanged(IReadOnlyList<GitFileStatusEntry> snapshot)
    {
        if (_lastStatusByPath.Count != snapshot.Count)
        {
            return true;
        }

        foreach (var item in snapshot)
        {
            if (!_lastStatusByPath.TryGetValue(item.FilePath, out var status) || status != item.Status)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Normalizes path separators to the forward-slash form expected by LibGit2Sharp.</summary>
    private static string NormalizePath(string path) =>
        path.Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>
    /// Returns the shared (main) <c>.git</c> directory for a repository. When the
    /// repository is a linked worktree, its administrative directory contains a
    /// <c>commondir</c> file pointing back at the main <c>.git</c> directory.
    /// </summary>
    private static string? ResolveCommonDirectory(Repository repository)
    {
        string gitDirectory = Path.TrimEndingDirectorySeparator(repository.Info.Path);

        try
        {
            string commonDirectoryFile = Path.Combine(gitDirectory, "commondir");
            if (File.Exists(commonDirectoryFile))
            {
                string relative = File.ReadAllText(commonDirectoryFile).Trim();
                if (relative.Length > 0)
                {
                    return Path.TrimEndingDirectorySeparator(
                        Path.GetFullPath(Path.Combine(gitDirectory, relative)));
                }
            }
        }
        catch (IOException)
        {
            // Fall back to the repository's own Git directory.
        }
        catch (UnauthorizedAccessException)
        {
            // Fall back to the repository's own Git directory.
        }

        return gitDirectory;
    }

    /// <summary>
    /// Gets the names of the repository's linked worktrees. Returns an empty list when
    /// the worktree administration data cannot be read.
    /// </summary>
    private static IReadOnlyList<string> GetLinkedWorktreeNames(Repository repository)
    {
        try
        {
            // LibGit2Sharp yields a null entry for a worktree whose working directory
            // has been deleted without pruning its administrative entry.
            return repository.Worktrees
                .Where(worktree => !string.IsNullOrWhiteSpace(worktree?.Name))
                .Select(worktree => worktree.Name)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (LibGit2SharpException)
        {
            return [];
        }
    }

    /// <summary>
    /// Reads a linked worktree's working directory and checked-out branch from its
    /// administrative directory (<c>&lt;common&gt;/worktrees/&lt;name&gt;</c>).
    /// </summary>
    private static (string? Directory, string? Branch) ReadWorktreeAdministration(string commonDirectory, string name)
    {
        string administrationDirectory = Path.Combine(commonDirectory, "worktrees", name);

        try
        {
            string gitDirectoryFile = Path.Combine(administrationDirectory, "gitdir");
            if (!File.Exists(gitDirectoryFile))
            {
                return (null, null);
            }

            // 'gitdir' holds the path of the worktree's own .git file, which lives in
            // the worktree working directory. Newer Git versions may store it relative
            // to the administration directory.
            string gitDirectoryPath = File.ReadAllText(gitDirectoryFile).Trim();
            if (gitDirectoryPath.Length == 0)
            {
                return (null, null);
            }

            if (!Path.IsPathRooted(gitDirectoryPath))
            {
                gitDirectoryPath = Path.Combine(administrationDirectory, gitDirectoryPath);
            }

            string? workingDirectory = Path.GetDirectoryName(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(gitDirectoryPath)));

            string? branch = ReadHeadBranchName(Path.Combine(administrationDirectory, "HEAD"));
            return (NormalizeDirectory(workingDirectory), branch);
        }
        catch (IOException)
        {
            return (null, null);
        }
        catch (UnauthorizedAccessException)
        {
            return (null, null);
        }
        catch (ArgumentException)
        {
            return (null, null);
        }
    }

    /// <summary>
    /// Reads the branch name from a Git <c>HEAD</c> file, or returns <see langword="null"/>
    /// when HEAD is detached or unreadable.
    /// </summary>
    private static string? ReadHeadBranchName(string headFilePath)
    {
        const string branchPrefix = "ref: refs/heads/";

        try
        {
            if (!File.Exists(headFilePath))
            {
                return null;
            }

            string head = File.ReadAllText(headFilePath).Trim();
            return head.StartsWith(branchPrefix, StringComparison.Ordinal)
                ? head[branchPrefix.Length..]
                : null;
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

    /// <summary>Trims a trailing directory separator and resolves the path to its full form.</summary>
    private static string? NormalizeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>Compares two directory paths using the platform's path casing rules.</summary>
    private static bool DirectoriesEqual(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return false;
        }

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return string.Equals(left, right, comparison);
    }
}

internal enum GitConflictResolution
{
    AcceptCurrent,
    AcceptIncoming,
    AcceptBoth
}
