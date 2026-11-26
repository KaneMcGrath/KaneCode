using System.IO;
using System.Text.Json;
using KaneCode.Controls;
using KaneCode.Services;
using KaneCode.Services.Ai;
using KaneCode.Services.Ai.Tools;

namespace KaneCode.Tests.Services.Ai.Tools;

public sealed class ComputerUseTests
{
    [Fact]
    public void ScreenshotIsSentAfterAllToolResponses()
    {
        AiChatImagePart image = new("pixels", "image/png");
        AiChatMessage shot = new(AiChatRole.Tool, "Window") { ToolCallId = "shot", Images = [image] };
        AiChatMessage status = new(AiChatRole.Tool, "Running") { ToolCallId = "status" };
        IReadOnlyList<AiChatMessage> messages = AiChatPanel.PrepareToolImages([shot, status], true);
        Assert.Null(messages[0].Images);
        Assert.Same(status, messages[1]);
        Assert.Equal(AiChatRole.User, messages[2].Role);
        Assert.Equal(image, Assert.Single(messages[2].Images!));
        Assert.Equal(2, AiChatPanel.PrepareToolImages([shot, status], false).Count);
    }

    [Fact]
    public async Task WindowCaptureAndInputStayWithTheLaunchedProject()
    {
        string root = Directory.CreateTempSubdirectory("KaneCodeWindowTest").FullName;
        string project = Path.Combine(root, "WindowTest.csproj");
        using BuildService builds = new();
        AgentProgramSession session = new(builds, () => root);
        RunDotnetTool run = new(session, () => root, () => project);
        try
        {
            File.WriteAllText(project, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net8.0-windows</TargetFramework><UseWPF>true</UseWPF><DisableWinExeOutputInference>true</DisableWinExeOutputInference><OutputType>Exe</OutputType></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(root, "Program.cs"), """
                using System;
                using System.Windows;
                using System.Windows.Controls;
                using System.Windows.Media;
                class Program
                {
                    [STAThread] static void Main()
                    {
                        TextBox box = new TextBox { Margin = new Thickness(10), Height = 40, VerticalAlignment = VerticalAlignment.Top };
                        Grid grid = new Grid { Background = Brushes.Red };
                        grid.Children.Add(box);
                        Window window = new Window { Content = grid, Width = 240, Height = 160, ShowInTaskbar = false, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
                        box.TextChanged += (_, _) => Console.WriteLine("TEXT=" + box.Text);
                        box.PreviewMouseDown += (_, _) => Console.WriteLine("CLICK");
                        box.PreviewKeyDown += (_, e) => Console.WriteLine("KEY=" + e.Key);
                        window.ContentRendered += (_, _) => Console.WriteLine("READY");
                        new Application().Run(window);
                    }
                }
                """);

            ToolCallResult started = await run.ExecuteAsync(JsonSerializer.SerializeToElement(new { wait = 0 }));
            Assert.True(started.Success, started.Error);
            await WaitForOutputAsync(session, "READY");
            ScreenshotProgramTool screenshot = new(session);
            ToolCallResult capture = await screenshot.ExecuteAsync(default);
            Assert.True(capture.Success, capture.Error);
            Assert.NotNull(capture.Image);
            using MemoryStream png = new(Convert.FromBase64String(capture.Image.Base64Data));
            using System.Drawing.Bitmap bitmap = new(png);
            System.Drawing.Color color = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height * 3 / 4);
            Assert.True(color.R > 240 && color.G < 15 && color.B < 15, $"Expected a red client area, got {color}.");

            InputProgramTool input = new(session);
            await input.ExecuteAsync(JsonSerializer.SerializeToElement(new { action = "click", x = 32, y = 32 }));
            await WaitForOutputAsync(session, "CLICK");
            await input.ExecuteAsync(JsonSerializer.SerializeToElement(new { action = "text", text = "Kane" }));
            await WaitForOutputAsync(session, "TEXT=Kane");
            await input.ExecuteAsync(JsonSerializer.SerializeToElement(new { action = "key", key = "Home" }));
            await WaitForOutputAsync(session, "KEY=Home");
            ToolCallResult stopped = await new StopProgramTool(session).ExecuteAsync(default);
            Assert.Contains("exited", stopped.Output);
            Assert.Throws<InvalidOperationException>(() => session.Current.FindWindow());

            ToolCallResult closed = await run.ExecuteAsync(JsonSerializer.SerializeToElement(new { wait = 0.1, close_after_wait = true }));
            Assert.Contains("exited", closed.Output);
        }
        finally
        {
            builds.Cancel();
            try { await session.Current.Completion; }
            catch (InvalidOperationException) { }
            for (int attempt = 0; attempt < 20; attempt++)
            {
                try { Directory.Delete(root, recursive: true); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(100); }
            }
        }
    }

    private static async Task WaitForOutputAsync(AgentProgramSession session, string expected)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(expected == "READY" ? 45 : 5);
        ProgramStatusTool status = new(session);
        string output;
        do
        {
            output = (await status.ExecuteAsync(default)).Output;
            if (output.Contains(expected, StringComparison.Ordinal)) return;
            if (session.Current.Completion.IsCompleted) break;
            await Task.Delay(100);
        } while (DateTime.UtcNow < deadline);
        Assert.Fail($"Expected {expected}. Program status: {output}");
    }
}
