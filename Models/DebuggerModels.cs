using KaneCode.Infrastructure;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace KaneCode.Models;

public sealed class SourceBreakpoint : ObservableObject
{
    public string FilePath { get; set; } = "";
    private int _line = 1;
    public int Line { get => _line; set => SetProperty(ref _line, Math.Max(1, value)); }
    private bool _enabled = true;
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
    private string _condition = "";
    public string Condition { get => _condition; set => SetProperty(ref _condition, value); }
    private bool _verified;
    [JsonIgnore] public bool Verified { get => _verified; set => SetProperty(ref _verified, value); }
    private string _message = "Pending";
    [JsonIgnore] public string Message { get => _message; set => SetProperty(ref _message, value); }
    [JsonIgnore] public int? AdapterId { get; set; }
    [JsonIgnore] public int? BoundLine { get; set; }
}

public sealed record DebugThread(int Id, string Name);
public sealed record DebugStackFrame(int Id, string Name, string? FilePath, int Line, int Column)
{
    public string Location => FilePath is null ? "External code" : $"{System.IO.Path.GetFileName(FilePath)}:{Line}";
}

public sealed class DebugVariable : ObservableObject
{
    public string Name { get; init; } = "";
    private string _value = "";
    public string Value { get => _value; set => SetProperty(ref _value, value); }
    public string Type { get; init; } = "";
    public int Reference { get; set; }
    public int ParentReference { get; init; }
    public int Generation { get; init; }
    public bool Loaded { get; set; }
    public ObservableCollection<DebugVariable> Children { get; } = [];
    public string Display => $"{Name} = {Value}" + (string.IsNullOrEmpty(Type) ? "" : $"  ({Type})");
    public void NotifyDisplayChanged() => OnPropertyChanged(nameof(Display));
}

public sealed class DebugExceptionFilter : ObservableObject
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    private bool _enabled;
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
}
