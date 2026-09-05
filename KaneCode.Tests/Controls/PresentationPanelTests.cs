using KaneCode.Controls;
using KaneCode.Services.Ai;
using System.Runtime.ExceptionServices;
using System.Windows;

namespace KaneCode.Tests.Controls;

public sealed class PresentationPanelTests
{
    [Fact]
    public void PlaybackSeeksPausesReplaysAndStopsAtEnd() => RunSta(() =>
    {
        PresentationService service = new();
        service.NewPresentation("Player");
        Guid session = service.Snapshot.SessionId;
        service.AddSlide(new PresentationSlide { Title = "First", Duration = 5 }, session);
        service.AddSlide(new PresentationSlide { Title = "Second", Duration = 4 }, session);
        using PresentationPanel panel = new();
        panel.Bind(service);
        panel.PlayButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        panel.AdvancePlayback(2);
        Assert.Equal(2, panel.Timeline.Value);
        service.AddSlide(new PresentationSlide { Title = "Third", Duration = 3 }, session);
        Assert.Equal(2, panel.Timeline.Value); // appending must not restart the current scene
        panel.AdvancePlayback(3);
        Assert.Equal(1, service.Snapshot.CurrentIndex);
        Assert.Equal(0, panel.Timeline.Value);
        panel.Timeline.Value = 2; // seeking pauses
        panel.AdvancePlayback(1);
        Assert.Equal(2, panel.Timeline.Value);
        panel.PlayButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        panel.AdvancePlayback(2);
        Assert.Equal(2, service.Snapshot.CurrentIndex);
        panel.AdvancePlayback(3);
        Assert.Equal("Play", panel.PlayButton.Content);
        Assert.Equal(3, panel.Timeline.Value);
        panel.AdvancePlayback(1);
        Assert.Equal(3, panel.Timeline.Value);
        panel.PlayButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert.Equal(0, panel.Timeline.Value);
        service.NewPresentation("Replacement");
        Assert.Equal("Play", panel.PlayButton.Content);
        Assert.Equal(0, panel.Timeline.Value);
        Assert.False(panel.PlayButton.IsEnabled);
    });

    [Fact]
    public void InitialEntranceWaitsAndReducedMotionDoesNotAdvanceSlides() => RunSta(() =>
    {
        PresentationService service = new();
        service.NewPresentation("Player");
        Guid session = service.Snapshot.SessionId;
        service.AddSlide(new PresentationSlide { Title = "First", Duration = 5 }, session);
        service.AddSlide(new PresentationSlide { Title = "Second", Duration = 5 }, session);
        using PresentationPanel panel = new();
        panel.Bind(service);
        panel.ReducedMotion.IsChecked = true;
        panel.AdvancePlayback(0.1);
        double stoppedAt = panel.Timeline.Value;
        panel.AdvancePlayback(20);
        Assert.Equal(stoppedAt, panel.Timeline.Value);
        Assert.Equal(0, service.Snapshot.CurrentIndex);
    });

    [Fact]
    public void SwitchingAndClosingSlidesNeverRequestsEditorNavigation() => RunSta(() =>
    {
        PresentationService service = new();
        service.NewPresentation("Player");
        Guid session = service.Snapshot.SessionId;
        service.AddSlide(new PresentationSlide { Title = "Source", Blocks = [new PresentationBlock { FilePath = "Example.cs", Text = "class Example {}" }] }, session);
        service.AddSlide(new PresentationSlide { Title = "Next" }, session);
        using PresentationPanel panel = new();
        int navigationCount = 0;
        panel.OpenSourceRequested += (_, _) => navigationCount++;
        panel.Bind(service);
        service.MoveNext();
        service.MoveBack();
        service.Close();
        Assert.Equal(0, navigationCount);
        Assert.Empty(panel.DetailsContent.Children);
    });

    private static void RunSta(Action action)
    {
        Exception? error = null;
        Thread thread = new(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Presentation UI test timed out.");
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
