using EasyWindowsTerminalControl;
using EasyWindowsTerminalControl.Internals;
using KaneCode.Services;
using Microsoft.Terminal.Wpf;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace KaneCode.Controls;

/// <summary>Hosts a full interactive PowerShell terminal backed by Windows ConPTY.</summary>
public partial class PowerShellPanel : UserControl, IDisposable
{
    private readonly object _sessionLock = new();
    private readonly IProcessFactory _processFactory = new ConPtyProcessFactory();
    private TermPTY? _session;
    private DispatcherTerminalConnection? _connection;
    private AutomationElement? _terminalAutomationElement;
    private TextPattern? _terminalTextPattern;
    private string _workingDirectory = Environment.CurrentDirectory;
    private bool _hasActivated;
    private bool _disposed;

    public PowerShellPanel()
    {
        InitializeComponent();
        Loaded += PowerShellPanel_Loaded;
        Unloaded += PowerShellPanel_Unloaded;
    }

    public void SetWorkingDirectory(string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
        {
            return;
        }

        _workingDirectory = Path.GetFullPath(workingDirectory);
        if (_hasActivated && IsVisible)
        {
            RestartSession();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        IsVisibleChanged -= PowerShellPanel_IsVisibleChanged;
        PreviewMouseDown -= PowerShellPanel_PreviewMouseDown;
        Loaded -= PowerShellPanel_Loaded;
        Unloaded -= PowerShellPanel_Unloaded;
        DetachTerminalSelectionHandler();
        StopSession();
        GC.SuppressFinalize(this);
    }

    private void PowerShellPanel_Loaded(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, AttachTerminalSelectionHandler);
    }

    private void PowerShellPanel_Unloaded(object sender, RoutedEventArgs e)
    {
        DetachTerminalSelectionHandler();
    }

    private void PowerShellPanel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_disposed || e.NewValue is not true)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_disposed || !IsVisible)
            {
                return;
            }

            TerminalHost.UpdateLayout();
            ApplyTheme();
            AttachTerminalSelectionHandler();
            if (!_hasActivated)
            {
                _hasActivated = true;
                StartSession();
            }
            else
            {
                FocusTerminal();
            }
        });
    }

    private void StartSession()
    {
        int columns = Math.Max(TerminalHost.Columns, 20);
        int rows = Math.Max(TerminalHost.Rows, 5);
        TermPTY session = new TermPTY();
        DispatcherTerminalConnection connection = new DispatcherTerminalConnection(session, Dispatcher);

        session.TermReady += (_, _) => Dispatcher.Invoke(() =>
        {
            if (_disposed || !ReferenceEquals(_session, session))
            {
                StopSession(session);
                return;
            }

            TerminalHost.Connection = connection;
            session.Resize(Math.Max(TerminalHost.Columns, 20), Math.Max(TerminalHost.Rows, 5));

            // PowerShell works reliably with normal VT input. Forcing private
            // mode 9001 here left the terminal unable to deliver keystrokes
            // until a full terminal reset disabled that mode again.
            QueueTerminalFocus(session);
        });

        lock (_sessionLock)
        {
            _session = session;
            _connection = connection;
        }

        string workingDirectory = _workingDirectory;
        _ = Task.Run(() => StartSession(session, columns, rows, workingDirectory));
    }

    private void StartSession(TermPTY session, int columns, int rows, string workingDirectory)
    {
        try
        {
            session.Start(
                "powershell.exe -NoLogo",
                columns,
                rows,
                false,
                _processFactory,
                workingDirectory);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"PowerShell terminal failed to start: {exception}");
            Dispatcher.BeginInvoke(() => ShowStartupFailure(session, exception));
        }
    }

    private void ShowStartupFailure(TermPTY session, Exception exception)
    {
        if (_disposed || !ReferenceEquals(_session, session))
        {
            return;
        }

        Trace.WriteLine($"PowerShell failed to start: {exception.Message}");
    }

    private void RestartSession()
    {
        StopSession();
        ApplyTheme();
        StartSession();
    }

    private void StopSession()
    {
        TermPTY? session;
        DispatcherTerminalConnection? connection;
        lock (_sessionLock)
        {
            session = _session;
            connection = _connection;
            _session = null;
            _connection = null;
        }

        connection?.Dispose();
        StopSession(session);
    }

    private static void StopSession(TermPTY? session)
    {
        try
        {
            session?.CloseStdinToApp();
            session?.StopExternalTermOnly();
        }
        catch (InvalidOperationException)
        {
            // The terminal process exited while it was being stopped.
        }
    }

    private void ApplyTheme()
    {
        TerminalHost.SetTheme(CreateTerminalTheme(), "Cascadia Mono", 13, Color.FromRgb(12, 12, 12));
    }

    private static TerminalTheme CreateTerminalTheme()
    {
        return new TerminalTheme
        {
            DefaultBackground = EasyTerminalControl.ColorToVal(Color.FromRgb(12, 12, 12)),
            DefaultForeground = EasyTerminalControl.ColorToVal(Color.FromRgb(204, 204, 204)),
            DefaultSelectionBackground = EasyTerminalControl.ColorToVal(Color.FromRgb(38, 79, 120)),
            CursorStyle = CursorStyle.BlinkingBar,
            ColorTable =
            [
                0x0C0C0C, 0x1F0FC5, 0x0EA113, 0x009CC1,
                0xDA3700, 0x981788, 0xDD963A, 0xCCCCCC,
                0x767676, 0x5648E7, 0x0CC616, 0xA5F1F9,
                0xFF783B, 0x9E00B4, 0xD6D661, 0xF2F2F2
            ]
        };
    }

    private void PowerShellPanel_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        FocusTerminal();
    }

    private void TerminalHost_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;
        if (!TryGetTerminalNavigationInput(e.Key, modifiers, out string? input))
        {
            return;
        }

        DispatcherTerminalConnection? connection;
        lock (_sessionLock)
        {
            connection = _connection;
        }

        if (connection is null)
        {
            return;
        }

        try
        {
            connection.WriteInput(input);
            e.Handled = true;
        }
        catch (InvalidOperationException)
        {
            // The session was restarted between retrieving the connection and
            // sending the key. The replacement session will receive focus when ready.
        }
    }

    internal static bool TryGetTerminalNavigationInput(
        Key key,
        ModifierKeys modifiers,
        [NotNullWhen(true)] out string? input)
    {
        input = null;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != ModifierKeys.None)
        {
            return false;
        }

        input = key switch
        {
            Key.Tab => modifiers.HasFlag(ModifierKeys.Shift) ? "\x1b[Z" : "\t",
            Key.Home => "\x1b[H",
            Key.End => "\x1b[F",
            _ => null
        };

        return input is not null;
    }

    private void FocusTerminal()
    {
        TerminalHost.Focus();
        Keyboard.Focus(TerminalHost);
    }

    private void AttachTerminalSelectionHandler()
    {
        if (_disposed || _terminalAutomationElement is not null)
        {
            return;
        }

        HwndHost? terminalWindow = FindVisualDescendant<HwndHost>(TerminalHost);
        if (terminalWindow is null || terminalWindow.Handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            AutomationElement automationElement = AutomationElement.FromHandle(terminalWindow.Handle);
            if (!automationElement.TryGetCurrentPattern(TextPattern.Pattern, out object pattern)
                || pattern is not TextPattern textPattern)
            {
                return;
            }

            Automation.AddAutomationEventHandler(
                TextPattern.TextSelectionChangedEvent,
                automationElement,
                TreeScope.Element,
                TerminalSelectionChanged);
            _terminalAutomationElement = automationElement;
            _terminalTextPattern = textPattern;
            UpdateCopyButtonVisibility();
        }
        catch (ElementNotAvailableException)
        {
            // The terminal HWND was recreated while its automation provider was queried.
        }
        catch (InvalidOperationException)
        {
            // The terminal renderer is not ready to expose its text pattern yet.
        }
    }

    private void DetachTerminalSelectionHandler()
    {
        AutomationElement? automationElement = _terminalAutomationElement;
        _terminalAutomationElement = null;
        _terminalTextPattern = null;

        if (automationElement is not null)
        {
            try
            {
                Automation.RemoveAutomationEventHandler(
                    TextPattern.TextSelectionChangedEvent,
                    automationElement,
                    TerminalSelectionChanged);
            }
            catch (ElementNotAvailableException)
            {
                // The native terminal window has already been destroyed.
            }
        }

        CopyButton.Visibility = Visibility.Collapsed;
    }

    private void TerminalSelectionChanged(object sender, AutomationEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, UpdateCopyButtonVisibility);
    }

    private void UpdateCopyButtonVisibility()
    {
        TextPattern? textPattern = _terminalTextPattern;
        bool hasSelection = false;

        if (textPattern is not null)
        {
            try
            {
                TextPatternRange[] selectionRanges = textPattern.GetSelection();
                foreach (TextPatternRange selectionRange in selectionRanges)
                {
                    if (selectionRange.CompareEndpoints(
                            TextPatternRangeEndpoint.Start,
                            selectionRange,
                            TextPatternRangeEndpoint.End) != 0)
                    {
                        hasSelection = true;
                        break;
                    }
                }
            }
            catch (ElementNotAvailableException)
            {
                DetachTerminalSelectionHandler();
                return;
            }
            catch (InvalidOperationException)
            {
                // Treat a temporarily unavailable text pattern as no selection.
            }
        }

        CopyButton.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
    }

    private static T? FindVisualDescendant<T>(DependencyObject parent)
        where T : DependencyObject
    {
        int childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < childCount; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T matchingChild)
            {
                return matchingChild;
            }

            T? descendant = FindVisualDescendant<T>(child);
            if (descendant is not null)
            {
                return descendant;
            }
        }

        return null;
    }

    private void QueueTerminalFocus(TermPTY session)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (_disposed || !IsVisible || !ReferenceEquals(_session, session))
            {
                return;
            }

            FocusTerminal();
        });
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        _session?.ClearUITerminal();
        FocusTerminal();
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        string selectedText = TerminalHost.GetSelectedText();
        if (!string.IsNullOrEmpty(selectedText))
        {
            Clipboard.SetText(selectedText);
        }

        CopyButton.Visibility = Visibility.Collapsed;
        FocusTerminal();
    }

    private void RestartButton_Click(object sender, RoutedEventArgs e)
    {
        RestartSession();
    }

    private sealed class DispatcherTerminalConnection : ITerminalConnection, IDisposable
    {
        private readonly TermPTY _inner;
        private readonly Dispatcher _dispatcher;
        private bool _disposed;

        public DispatcherTerminalConnection(TermPTY inner, Dispatcher dispatcher)
        {
            _inner = inner;
            _dispatcher = dispatcher;
            _inner.TerminalOutput += Inner_TerminalOutput;
        }

        public event EventHandler<TerminalOutputEventArgs>? TerminalOutput;

        public void Start() => ((ITerminalConnection)_inner).Start();

        public void WriteInput(string data) => ((ITerminalConnection)_inner).WriteInput(data);

        public void Resize(uint rows, uint columns) => ((ITerminalConnection)_inner).Resize(rows, columns);

        public void Close() => ((ITerminalConnection)_inner).Close();

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _inner.TerminalOutput -= Inner_TerminalOutput;
        }

        private void Inner_TerminalOutput(object? sender, TerminalOutputEventArgs e)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Render, () => TerminalOutput?.Invoke(this, e));
        }
    }
}
