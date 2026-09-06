using KaneCode.Services.Debugging;
using System.IO;
using System.Text;
using System.Text.Json;

namespace KaneCode.Tests.Services;

public class DebugAdapterClientTests
{
    [Fact]
    public async Task ReadsFragmentedUtf8MessagesAndKeepsNextMessageIntact()
    {
        byte[] first = Frame(new { type = "event", @event = "output", body = new { output = "你好 🐕 café" } });
        byte[] second = Frame(new { type = "event", @event = "terminated" });
        using FragmentedStream stream = new(first.Concat(second).ToArray());
        JsonElement message = await DebugAdapterClient.ReadMessageAsync(stream, default);
        Assert.Equal("你好 🐕 café", message.GetProperty("body").GetProperty("output").GetString());
        JsonElement next = await DebugAdapterClient.ReadMessageAsync(stream, default);
        Assert.Equal("terminated", next.GetProperty("event").GetString());
    }

    [Theory]
    [InlineData("Content-Length: -1\r\n\r\n")]
    [InlineData("Content-Length: 17000000\r\n\r\n")]
    [InlineData("Content-Length: x\r\n\r\n")]
    [InlineData("Other: 20\r\n\r\n")]
    [InlineData("Content-Length: 1\r\nContent-Length: 1\r\n\r\n")]
    public async Task RejectsInvalidFrameLengths(string header)
    {
        using MemoryStream stream = new(Encoding.ASCII.GetBytes(header));
        await Assert.ThrowsAsync<InvalidDataException>(() => DebugAdapterClient.ReadMessageAsync(stream, default));
    }

    [Fact]
    public async Task TruncatedMessageFailsInsteadOfHanging()
    {
        using MemoryStream stream = new(Encoding.ASCII.GetBytes("Content-Length: 10\r\n\r\n{}"));
        await Assert.ThrowsAsync<EndOfStreamException>(() => DebugAdapterClient.ReadMessageAsync(stream, default));
    }

    [Fact]
    public async Task OutOfOrderResponsesAreMatchedToTheCorrectRequests()
    {
        using System.IO.Pipes.AnonymousPipeServerStream server = new(System.IO.Pipes.PipeDirection.Out);
        using System.IO.Pipes.AnonymousPipeClientStream input = new(System.IO.Pipes.PipeDirection.In, server.ClientSafePipeHandle);
        using MemoryStream output = new();
        using DebugAdapterClient client = new(input, output);
        client.Start();
        Task<JsonElement> first = client.RequestAsync("threads");
        Task<JsonElement> second = client.RequestAsync("scopes");
        await server.WriteAsync(Frame(new { type = "response", request_seq = 2, success = true, body = new { result = "second" } }));
        await server.WriteAsync(Frame(new { type = "response", request_seq = 1, success = true, body = new { result = "first" } }));
        Assert.Equal("first", (await first).GetProperty("result").GetString());
        Assert.Equal("second", (await second).GetProperty("result").GetString());
    }

    [Fact]
    public async Task CancellationDoesNotPoisonTheNextRequest()
    {
        using System.IO.Pipes.AnonymousPipeServerStream server = new(System.IO.Pipes.PipeDirection.Out);
        using System.IO.Pipes.AnonymousPipeClientStream input = new(System.IO.Pipes.PipeDirection.In, server.ClientSafePipeHandle);
        using MemoryStream output = new();
        using DebugAdapterClient client = new(input, output);
        client.Start();
        using CancellationTokenSource cancel = new();
        Task<JsonElement> abandoned = client.RequestAsync("evaluate", cancellationToken: cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        Task<JsonElement> next = client.RequestAsync("threads");
        await server.WriteAsync(Frame(new { type = "response", request_seq = 1, success = true, body = new { } }));
        await server.WriteAsync(Frame(new { type = "response", request_seq = 2, success = true, body = new { ok = true } }));
        Assert.True((await next).GetProperty("ok").GetBoolean());
    }

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("alpha \"two words\" \"\"", new[] { "alpha", "two words", "" })]
    [InlineData("\"C:\\folder name\\file.txt\" plain", new[] { "C:\\folder name\\file.txt", "plain" })]
    public void ParsesLaunchArgumentsWithWindowsQuoting(string commandLine, string[] expected)
        => Assert.Equal(expected, DebugLaunchResolver.SplitArguments(commandLine));

    private static byte[] Frame(object message)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n").Concat(body).ToArray();
    }

    private sealed class FragmentedStream(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => base.ReadAsync(buffer[..Math.Min(3, buffer.Length)], cancellationToken);
    }
}
