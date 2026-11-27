using System.Windows;
using System.Windows.Media;

namespace KaneCode.Services;

internal sealed record FontSettings(
    string? CodeEditor = null,
    string? Application = null,
    string? AiChat = null,
    string? Prompt = null)
{
    internal const string AiChatFontFamily = nameof(AiChatFontFamily);
    internal const string AiChatRawFontFamily = nameof(AiChatRawFontFamily);
    internal const string DefaultCodeEditorFont = "Cascadia Code, Consolas, Courier New";
    internal const string DefaultAiChatFont = "Segoe UI";
    internal const string DefaultPromptFont = "Segoe UI, Consolas";
    internal static string DefaultApplicationFont => SystemFonts.MessageFontFamily.Source;

    public void Apply(ResourceDictionary resources)
    {
        resources["CodeEditorFontFamily"] = Resolve(CodeEditor, DefaultCodeEditorFont);
        resources["ApplicationFontFamily"] = Resolve(Application, DefaultApplicationFont);
        resources[AiChatFontFamily] = Resolve(AiChat, DefaultAiChatFont);
        resources[AiChatRawFontFamily] = Resolve(AiChat, DefaultCodeEditorFont);
        resources["PromptFontFamily"] = Resolve(Prompt, DefaultPromptFont);
    }

    internal static FontFamily Resolve(string? selection, string fallback) =>
        new(string.IsNullOrWhiteSpace(selection) ? fallback : $"{selection}, {fallback}");
}
