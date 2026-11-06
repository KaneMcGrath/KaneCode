using System.IO;
namespace KaneCode.Services;
internal static class GitWorktreePaths
{
    public static string? ComputeWorktreeProjectPath(
        string? worktreeRoot,
        string? userProjectPath,
        string? repositoryWorkingDirectory)
    {
        if (string.IsNullOrWhiteSpace(worktreeRoot))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(userProjectPath))
        {
            return worktreeRoot;
        }

        string fullUserPath = Path.GetFullPath(userProjectPath);

        if (!string.IsNullOrWhiteSpace(repositoryWorkingDirectory) && File.Exists(fullUserPath))
        {
            string fullRepositoryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryWorkingDirectory));
            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (fullUserPath.StartsWith(fullRepositoryRoot + Path.DirectorySeparatorChar, comparison))
            {
                string relative = Path.GetRelativePath(fullRepositoryRoot, fullUserPath);
                return Path.Combine(worktreeRoot, relative);
            }
        }

        return worktreeRoot;
    }

}
