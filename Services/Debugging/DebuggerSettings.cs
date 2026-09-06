using KaneCode.Models;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace KaneCode.Services.Debugging;

internal sealed class DebuggerSettings
{
    public string AdapterPath { get; set; } = "";
    public bool JustMyCode { get; set; } = true;
    public bool StopAtEntry { get; set; }
    public List<SourceBreakpoint> Breakpoints { get; set; } = [];
    public List<string> Watches { get; set; } = [];
    public string FunctionBreakpoints { get; set; } = "";
    public List<string> ExceptionFilters { get; set; } = ["unhandled"];
    public static string SettingsPath => Path.Combine(PortablePathProvider.BaseDirectory, "debugger.json");

    public static DebuggerSettings Load()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<DebuggerSettings>(File.ReadAllText(SettingsPath)) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        string temporary = SettingsPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, SettingsPath, overwrite: true);
    }
}

internal static class DebugAdapterInstaller
{
    internal const string Version = "3.2.0-1092";
    private const string Sha256 = "3c410a45fa502415203a94fcb88654af65bf8e3dac158a5527a722e7a6b9274a";
    public static string InstallDirectory => Path.Combine(PortablePathProvider.BaseDirectory, "debuggers", "netcoredbg-" + Version);
    public static string DefaultPath => Path.Combine(InstallDirectory, "netcoredbg", "netcoredbg.exe");
    private static readonly SemaphoreSlim InstallLock = new(1, 1);

    public static async Task<string> EnsureInstalledAsync(string configuredPath, Action<string> progress, CancellationToken token)
    {
        string path = Environment.ExpandEnvironmentVariables(configuredPath.Trim());
        if (path.Length > 0)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Debugger executable not found. Choose netcoredbg.exe in the debugger Settings tab.", path);
            return Path.GetFullPath(path);
        }
        await InstallLock.WaitAsync(token).ConfigureAwait(false);
        string staging = InstallDirectory + "." + Guid.NewGuid().ToString("N");
        try
        {
            if (File.Exists(DefaultPath)) return DefaultPath;
            progress($"Downloading NetCoreDbg {Version} from Samsung's GitHub release...\n");
            using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(5) };
            byte[] archive = await http.GetByteArrayAsync($"https://github.com/Samsung/netcoredbg/releases/download/{Version}/netcoredbg-win64.zip", token).ConfigureAwait(false);
            if (!Convert.ToHexString(SHA256.HashData(archive)).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Debugger download failed SHA-256 verification.");
            Directory.CreateDirectory(staging);
            using MemoryStream stream = new(archive);
            using ZipArchive zip = new(stream);
            zip.ExtractToDirectory(staging);
            token.ThrowIfCancellationRequested();
            if (!File.Exists(Path.Combine(staging, "netcoredbg", "netcoredbg.exe"))) throw new InvalidDataException("Debugger archive does not contain netcoredbg.exe.");
            Directory.CreateDirectory(Path.GetDirectoryName(InstallDirectory)!);
            Directory.Move(staging, InstallDirectory);
            progress("Debugger installed.\n");
            return DefaultPath;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            InstallLock.Release();
        }
    }
}
