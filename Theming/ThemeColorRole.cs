namespace KaneCode.Theming;

/// <summary>Describes a validated editable color key without exposing arbitrary XAML to a future editor.</summary>
public sealed record ThemeColorRole(string Key, string Category, bool IsColorToken);
