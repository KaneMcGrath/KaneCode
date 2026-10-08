using KaneCode.Services;
using System.IO;

namespace KaneCode.Tests.Services;

public class LaunchSettingsServiceTests
{
    [Fact]
    public void NonRunnableLaunchOptionRoundTripsInProfile()
    {
        string projectDirectory = Path.Combine(Path.GetTempPath(), "KaneCodeLaunchSettingsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDirectory);
        try
        {
            string projectPath = Path.Combine(projectDirectory, "Library.csproj");
            LaunchProfile profile = new()
            {
                Name = "Library with host",
                ExecutablePath = "host.exe",
                AllowNonRunnableProject = true
            };

            LaunchSettingsService.Save(projectPath, [profile]);
            LaunchProfile restored = Assert.Single(LaunchSettingsService.Load(projectPath));

            Assert.True(restored.AllowNonRunnableProject);
            Assert.Equal(profile.ExecutablePath, restored.ExecutablePath);
        }
        finally
        {
            Directory.Delete(projectDirectory, recursive: true);
        }
    }
}
