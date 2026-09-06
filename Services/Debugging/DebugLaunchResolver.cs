using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace KaneCode.Services.Debugging;

internal sealed record DebugLaunchTarget(string Program, string WorkingDirectory, string[] Arguments,
    Dictionary<string, string> Environment, string TargetFramework);

internal static class DebugLaunchResolver
{
    /// <summary>Ask MSBuild for evaluated output paths, including imported properties and custom output directories.</summary>
    public static async Task<DebugLaunchTarget> ResolveAsync(string projectPath, string configuration,
        LaunchProfile? profile, CancellationToken token)
    {
        if (profile is not null && !profile.CommandName.Equals("Project", StringComparison.OrdinalIgnoreCase)
            && !profile.CommandName.Equals("Executable", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Launch profile '{profile.Name}' uses '{profile.CommandName}'. Select a Project or managed Executable profile for debugging.");

        JsonElement properties = await GetPropertiesAsync(projectPath, configuration, null, token).ConfigureAwait(false);
        string framework = properties.GetProperty("TargetFramework").GetString() ?? "";
        if (framework.Length == 0)
        {
            framework = (properties.GetProperty("TargetFrameworks").GetString() ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (framework.Length > 0) properties = await GetPropertiesAsync(projectPath, configuration, framework, token).ConfigureAwait(false);
        }
        string projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        string program = properties.GetProperty("TargetPath").GetString() ?? "";
        if (profile?.CommandName.Equals("Executable", StringComparison.OrdinalIgnoreCase) == true)
            program = profile.ExecutablePath;
        else if (properties.GetProperty("OutputType").GetString() is not ("Exe" or "WinExe"))
            throw new InvalidOperationException("The selected project is a library. Select an executable startup project in Build > Build Target.");
        if (string.IsNullOrWhiteSpace(program)) throw new InvalidOperationException("MSBuild did not return a runnable TargetPath.");
        program = Path.GetFullPath(Environment.ExpandEnvironmentVariables(program), projectDirectory);
        if (!File.Exists(program)) throw new FileNotFoundException("Build output does not exist. Build the selected project before debugging.", program);
        string workingDirectory = string.IsNullOrWhiteSpace(profile?.WorkingDirectory)
            ? Path.GetDirectoryName(program)!
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(profile.WorkingDirectory), projectDirectory);
        if (!Directory.Exists(workingDirectory)) throw new DirectoryNotFoundException($"Debug working directory does not exist: {workingDirectory}");
        Dictionary<string, string> environment = new(StringComparer.OrdinalIgnoreCase);
        if (profile is not null)
            foreach (KeyValuePair<string, string> entry in profile.EnvironmentVariables)
                environment[entry.Key] = Environment.ExpandEnvironmentVariables(entry.Value);
        if (!string.IsNullOrWhiteSpace(profile?.ApplicationUrl) && !environment.ContainsKey("ASPNETCORE_URLS"))
            environment["ASPNETCORE_URLS"] = profile.ApplicationUrl;
        return new DebugLaunchTarget(program, workingDirectory, SplitArguments(profile?.CommandLineArgs ?? ""), environment, framework);
    }

    private static async Task<JsonElement> GetPropertiesAsync(string project, string configuration, string? framework, CancellationToken token)
    {
        ProcessStartInfo start = new("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(project))!
        };
        start.ArgumentList.Add("msbuild");
        start.ArgumentList.Add(Path.GetFullPath(project));
        start.ArgumentList.Add("-nologo");
        start.ArgumentList.Add("-p:Configuration=" + configuration);
        if (framework is not null) start.ArgumentList.Add("-p:TargetFramework=" + framework);
        start.ArgumentList.Add("-getProperty:TargetPath,TargetFramework,TargetFrameworks,OutputType");
        using Process process = new() { StartInfo = start };
        process.Start();
        using CancellationTokenRegistration registration = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync(token);
        Task<string> errorTask = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        string output = await outputTask.ConfigureAwait(false);
        string error = await errorTask.ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException($"Cannot resolve debug target: {output}\n{error}");
        int firstBrace = output.IndexOf('{');
        if (firstBrace < 0) throw new InvalidOperationException("MSBuild returned no project properties. .NET SDK 8 or newer is required.");
        using JsonDocument document = JsonDocument.Parse(output[firstBrace..]);
        return document.RootElement.GetProperty("Properties").Clone();
    }

    internal static string[] SplitArguments(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return [];
        // Prefix a dummy executable so CommandLineToArgvW applies normal argument quoting rules to every supplied argument.
        IntPtr argv = CommandLineToArgvW("debuggee " + arguments, out int count);
        if (argv == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            string[] result = new string[count - 1];
            for (int index = 1; index < count; index++)
                result[index - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, index * IntPtr.Size)) ?? "";
            return result;
        }
        finally { LocalFree(argv); }
    }

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
