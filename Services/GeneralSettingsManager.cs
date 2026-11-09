using System.IO;
using System.Text.Json;

namespace KaneCode.Services;

/// <summary>
/// Manages persistence of general IDE settings.
/// Settings are stored under <c>PortablePathProvider.BaseDirectory\general-settings.json</c>.
/// </summary>
internal static class GeneralSettingsManager
{
    private static readonly string SettingsDirectory = PortablePathProvider.BaseDirectory;

    private static readonly string SettingsFilePath = Path.Combine(SettingsDirectory, "general-settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string GetDefaultPath() => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>
    /// Loads the default project folder setting from disk.
    /// Returns the user-configured value, or the default (MyDocuments) if no setting exists.
    /// </summary>
    public static string LoadDefaultProjectFolder()
    {
        var dto = LoadDto();
        return !string.IsNullOrWhiteSpace(dto?.DefaultProjectFolder) ? dto.DefaultProjectFolder : GetDefaultPath();
    }

    /// <summary>
    /// Saves the default project folder setting to disk.
    /// Any existing settings (e.g. theme) are preserved.
    /// </summary>
    public static void SaveDefaultProjectFolder(string folderPath)
    {
        var dto = LoadDto() ?? new GeneralSettingsDto();
        dto.DefaultProjectFolder = folderPath;
        SaveDto(dto);
    }

    /// <summary>
    /// Loads the saved theme name from disk.
    /// Returns the saved theme name, or null if no theme has been persisted.
    /// </summary>
    public static string? LoadThemeName()
    {
        var dto = LoadDto();
        return !string.IsNullOrWhiteSpace(dto?.ThemeName) ? dto.ThemeName : null;
    }

    /// <summary>
    /// Saves the theme name to disk.
    /// Any existing settings (e.g. default project folder) are preserved.
    /// </summary>
    public static void SaveThemeName(string themeName)
    {
        var dto = LoadDto() ?? new GeneralSettingsDto();
        dto.ThemeName = themeName;
        SaveDto(dto);
    }

    public static List<CustomThemeDto> LoadCustomThemes() => LoadDto()?.CustomThemes ?? new List<CustomThemeDto>();

    public static void SaveCustomThemes(IEnumerable<KaneCode.Theming.ThemeOption> themes)
    {
        GeneralSettingsDto dto = LoadDto() ?? new GeneralSettingsDto();
        dto.CustomThemes = themes.Where(theme => !theme.IsPreset).Select(theme => new CustomThemeDto
        {
            Name = theme.DisplayName, BaseTheme = theme.BaseTheme,
            Colors = new Dictionary<string, string>(theme.Colors)
        }).ToList();
        SaveDto(dto);
    }

    public sealed class CustomThemeDto
    {
        public string Name { get; set; } = string.Empty;
        public string BaseTheme { get; set; } = "Dark";
        public Dictionary<string, string> Colors { get; set; } = new Dictionary<string, string>();
    }

    public static bool LoadSaveAiConversations() => LoadDto()?.SaveAiConversations ?? true;

    public static void SaveAiConversations(bool enabled)
    {
        GeneralSettingsDto dto = LoadDto() ?? new GeneralSettingsDto();
        dto.SaveAiConversations = enabled;
        SaveDto(dto);
    }

    /// <summary>
    /// Loads the short name of the template most recently used to create a project.
    /// Returns null if the user has not created a project yet.
    /// </summary>
    public static string? LoadLastProjectTemplate()
    {
        var dto = LoadDto();
        return !string.IsNullOrWhiteSpace(dto?.LastProjectTemplate) ? dto.LastProjectTemplate : null;
    }

    /// <summary>
    /// Saves the short name of the template used to create a project so it can be
    /// pre-selected the next time the New Project dialog is opened.
    /// Any existing settings (e.g. theme, default project folder) are preserved.
    /// </summary>
    public static void SaveLastProjectTemplate(string templateShortName)
    {
        if (string.IsNullOrWhiteSpace(templateShortName))
        {
            return;
        }

        var dto = LoadDto() ?? new GeneralSettingsDto();
        dto.LastProjectTemplate = templateShortName;
        SaveDto(dto);
    }

    /// <summary>
    /// Loads the full DTO from disk, or returns null if the file does not exist or is corrupt.
    /// </summary>
    private static GeneralSettingsDto? LoadDto()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(SettingsFilePath);
            return JsonSerializer.Deserialize<GeneralSettingsDto>(json);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Persists the DTO to disk, creating the directory if necessary.
    /// </summary>
    private static void SaveDto(GeneralSettingsDto dto)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            string json = JsonSerializer.Serialize(dto, JsonOptions);
            File.WriteAllText(SettingsFilePath, json);
        }
        catch (IOException)
        {
            // Best effort — don't crash if settings can't be saved
        }
    }

    private sealed class GeneralSettingsDto
    {
        public string DefaultProjectFolder { get; set; } = string.Empty;

        public string? ThemeName { get; set; }

        public List<CustomThemeDto> CustomThemes { get; set; } = new List<CustomThemeDto>();

        public bool SaveAiConversations { get; set; } = true;

        /// <summary>Short name of the template last used in the New Project dialog.</summary>
        public string? LastProjectTemplate { get; set; }
    }
}
