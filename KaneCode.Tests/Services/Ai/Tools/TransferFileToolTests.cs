using System.IO;
using System.Text.Json;
using KaneCode.Services.Ai;
using KaneCode.Services.Ai.Tools;

namespace KaneCode.Tests.Services.Ai.Tools;

public sealed class TransferFileToolTests : IDisposable
{
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("KaneCodeTransferTests_");

    public void Dispose()
    {
        _project.Delete(recursive: true);
    }

    [Fact]
    public async Task CopiesFromAttachedFolderOnlyWhileItIsAllowed()
    {
        DirectoryInfo external = Directory.CreateTempSubdirectory("KaneCodeTransferExternal_");
        try
        {
            string source = Path.Combine(external.FullName, "source.txt");
            await File.WriteAllTextAsync(source, "external content");
            ExternalContextDirectoryRegistry registry = new();
            TransferFileTool tool = new(() => _project.FullName, move: false, externalContextDirectoryRegistry: registry);
            JsonElement arguments = JsonSerializer.SerializeToElement(new
            {
                sourcePath = source,
                destinationPath = "destination.txt"
            });

            Assert.False((await tool.ExecuteAsync(arguments)).Success);

            registry.SetAllowedDirectories([external.FullName]);
            Assert.True((await tool.ExecuteAsync(arguments)).Success);
            string destination = Path.Combine(_project.FullName, "destination.txt");
            Assert.Equal("external content", await File.ReadAllTextAsync(destination));
            Assert.True(File.Exists(source));

            File.Delete(destination);
            registry.Clear();
            Assert.False((await tool.ExecuteAsync(arguments)).Success);
            Assert.False(File.Exists(destination));
        }
        finally
        {
            external.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransfersFileAndRejectsExistingDestination(bool move)
    {
        string source = Path.Combine(_project.FullName, "source.txt");
        string destination = Path.Combine(_project.FullName, "nested", "destination.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllTextAsync(source, "original");
        TransferFileTool tool = new TransferFileTool(() => _project.FullName, move);
        JsonElement arguments = JsonSerializer.SerializeToElement(new
        {
            sourcePath = source,
            destinationPath = "nested/destination.txt"
        });

        ToolCallResult result = await tool.ExecuteAsync(arguments);

        Assert.True(result.Success);
        Assert.Equal("original", await File.ReadAllTextAsync(destination));
        Assert.Equal(!move, File.Exists(source));

        await File.WriteAllTextAsync(source, "replacement");
        ToolCallResult retry = await tool.ExecuteAsync(arguments);

        Assert.False(retry.Success);
        Assert.Equal("original", await File.ReadAllTextAsync(destination));
        Assert.Equal("replacement", await File.ReadAllTextAsync(source));
    }
}
