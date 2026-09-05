namespace KaneCode.Services.Ai;

internal sealed record PresentationBlock
{
    public string Kind { get; init; } = "text";
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Animation { get; init; } = "rise";
    public double Delay { get; init; }
    public int? TargetSlide { get; init; }
    public string? FilePath { get; init; }
    public int Line { get; init; } = 1;
    public int HighlightLine { get; init; }
    public byte[]? ImageData { get; init; }
}

internal sealed record PresentationSlide
{
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public string Layout { get; init; } = "cards";
    public double Duration { get; init; } = 10;
    public IReadOnlyList<PresentationBlock> Blocks { get; init; } = [];
    public override string ToString() => Title;
}

internal sealed record PresentationSnapshot(Guid SessionId, string? Title, string Theme,
    IReadOnlyList<PresentationSlide> Slides, int CurrentIndex)
{
    public PresentationSlide? CurrentSlide => CurrentIndex >= 0 && CurrentIndex < Slides.Count ? Slides[CurrentIndex] : null;
}

/// <summary>Thread-safe deck storage. Events are raised outside the lock; consumers marshal to their dispatcher.</summary>
internal sealed class PresentationService
{
    private readonly object _gate = new();
    private readonly List<PresentationSlide> _slides = [];
    private Guid _sessionId;
    private string? _title;
    private string _theme = "midnight";
    private int _currentIndex = -1;

    public event EventHandler? SlideChanged;

    public PresentationSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new(_sessionId, _title, _theme, _slides.ToArray(), _currentIndex);
            }
        }
    }

    public void NewPresentation(string title, string theme = "midnight")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        lock (_gate)
        {
            _sessionId = Guid.NewGuid();
            _title = title;
            _theme = theme;
            _slides.Clear();
            _currentIndex = -1;
        }
        SlideChanged?.Invoke(this, EventArgs.Empty);
    }

    public int AddSlide(PresentationSlide slide, Guid sessionId)
    {
        ArgumentNullException.ThrowIfNull(slide);
        int count;
        lock (_gate)
        {
            if (_title is null || sessionId != _sessionId)
                throw new InvalidOperationException("The presentation was closed or replaced. Call presentation_new and add the slide again.");
            if (_slides.Count >= 100)
                throw new InvalidOperationException("A presentation can contain at most 100 slides.");
            long assetBytes = _slides.Sum(existing => existing.Blocks.Sum(block => (long)(block.ImageData?.Length ?? 0)));
            if (assetBytes + slide.Blocks.Sum(block => (long)(block.ImageData?.Length ?? 0)) > 64 * 1024 * 1024)
                throw new InvalidOperationException("Presentation image assets exceed the 64 MB deck limit. Use smaller images or fewer slides.");
            _slides.Add(slide);
            if (_currentIndex < 0) _currentIndex = 0;
            count = _slides.Count;
        }
        SlideChanged?.Invoke(this, EventArgs.Empty);
        return count;
    }

    public bool MoveNext() => Move(1);
    public bool MoveBack() => Move(-1);

    private bool Move(int offset)
    {
        lock (_gate)
        {
            int index = _currentIndex + offset;
            if (index < 0 || index >= _slides.Count) return false;
            _currentIndex = index;
        }
        SlideChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool GoToSlide(int index)
    {
        lock (_gate)
        {
            if (index < 0 || index >= _slides.Count) return false;
            _currentIndex = index;
        }
        SlideChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Close()
    {
        lock (_gate)
        {
            _sessionId = Guid.NewGuid();
            _title = null;
            _slides.Clear();
            _currentIndex = -1;
        }
        SlideChanged?.Invoke(this, EventArgs.Empty);
    }
}
