using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace KaneCode.Services.Debugging;

/// <summary>A byte-framed DAP connection. The reader never waits for an event handler's requests.</summary>
internal sealed class DebugAdapterClient : IDisposable
{
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly Process? _process;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private int _sequence;
    private int _disposed;
    private Task? _reader;

    internal DebugAdapterClient(Stream input, Stream output, Process? process = null)
    {
        _input = input;
        _output = output;
        _process = process;
    }

    public event Action<string, JsonElement>? EventReceived;
    public event Action<Exception>? ConnectionClosed;

    public static DebugAdapterClient Create(string executable, Action<string> onError)
    {
        ProcessStartInfo start = new(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!
        };
        start.ArgumentList.Add("--interpreter=vscode");
        Process process = new() { StartInfo = start };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onError(e.Data + Environment.NewLine); };
        try
        {
            process.Start();
            process.BeginErrorReadLine();
            return new DebugAdapterClient(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, process);
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    public void Start() => _reader ??= ReadLoopAsync();

    public async Task<JsonElement> RequestAsync(string command, object? arguments = null,
        CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        int sequence = Interlocked.Increment(ref _sequence);
        TaskCompletionSource<JsonElement> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[sequence] = completion;
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));
        try
        {
            await WriteAsync(new { seq = sequence, type = "request", command, arguments = arguments ?? new { } }, deadline.Token).ConfigureAwait(false);
            return await completion.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_lifetime.IsCancellationRequested)
        {
            throw new TimeoutException($"Debugger request '{command}' timed out.");
        }
        finally
        {
            _pending.TryRemove(sequence, out _);
        }
    }

    private async Task WriteAsync(object message, CancellationToken token)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message);
        byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await _writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(header, token).ConfigureAwait(false);
            await _output.WriteAsync(body, token).ConfigureAwait(false);
            await _output.FlushAsync(token).ConfigureAwait(false);
        }
        finally { _writer.Release(); }
    }

    internal static async Task<JsonElement> ReadMessageAsync(Stream stream, CancellationToken token)
    {
        List<byte> header = [];
        byte[] one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one, token).ConfigureAwait(false) == 0) throw new EndOfStreamException("Debugger connection closed.");
            header.Add(one[0]);
            int count = header.Count;
            if (count > 8192) throw new InvalidDataException("Debugger header exceeds 8 KB.");
            if (count >= 4 && header[count - 4] == 13 && header[count - 3] == 10 && header[count - 2] == 13 && header[count - 1] == 10) break;
        }
        string[] lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        int length = -1;
        foreach (string line in lines)
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (length != -1 || !int.TryParse(line[(colon + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out length))
                    throw new InvalidDataException("Invalid debugger Content-Length.");
            }
        }
        if (length <= 0 || length > 16 * 1024 * 1024) throw new InvalidDataException("Invalid debugger message size.");
        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, token).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    private async Task ReadLoopAsync()
    {
        Exception failure = new EndOfStreamException("Debugger connection closed.");
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                JsonElement message = await ReadMessageAsync(_input, _lifetime.Token).ConfigureAwait(false);
                string type = message.GetProperty("type").GetString()!;
                if (type == "response" && _pending.TryRemove(message.GetProperty("request_seq").GetInt32(), out TaskCompletionSource<JsonElement>? completion))
                {
                    if (message.GetProperty("success").GetBoolean())
                        completion.TrySetResult(message.TryGetProperty("body", out JsonElement body) ? body : JsonSerializer.SerializeToElement(new { }));
                    else
                        completion.TrySetException(new InvalidOperationException(message.TryGetProperty("message", out JsonElement error) ? error.ToString() : "Debugger request failed."));
                }
                else if (type == "event")
                {
                    EventReceived?.Invoke(message.GetProperty("event").GetString()!,
                        message.TryGetProperty("body", out JsonElement body) ? body : JsonSerializer.SerializeToElement(new { }));
                }
                else if (type == "request")
                {
                    await WriteAsync(new { seq = Interlocked.Increment(ref _sequence), type = "response",
                        request_seq = message.GetProperty("seq").GetInt32(), command = message.GetProperty("command").GetString(),
                        success = false, message = "This client does not support reverse requests." }, _lifetime.Token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) { failure = ex; }
        finally
        {
            foreach (TaskCompletionSource<JsonElement> completion in _pending.Values) completion.TrySetException(failure);
            _lifetime.Cancel();
            if (_disposed == 0) ConnectionClosed?.Invoke(failure);
        }
    }

    public void Dispose() => Close(terminateChildren: true);

    public void Close(bool terminateChildren)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        _output.Dispose();
        foreach (TaskCompletionSource<JsonElement> completion in _pending.Values) completion.TrySetCanceled();
        _ = ReleaseProcessAsync(terminateChildren);
    }

    private async Task ReleaseProcessAsync(bool terminateChildren)
    {
        try
        {
            if (_process is null) return;
            if (terminateChildren && !_process.HasExited) _process.Kill(entireProcessTree: true);
            // EOF lets the adapter finish native detach cleanup before exiting. Killing it
            // immediately after the DAP response can terminate a still-detaching debuggee.
            try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (TimeoutException) { if (!_process.HasExited) _process.Kill(entireProcessTree: terminateChildren); }
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally { _input.Dispose(); _process?.Dispose(); }
    }
}
