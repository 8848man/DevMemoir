using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace DevMemoir.App;

internal static class DevEventPipeSelfTest
{
    public static async Task RunAsync()
    {
        using var server = new DevEventPipeServer(request => Task.FromResult<object>(
            request.Command == "open" ? new { ok = true, id = "synthetic" } : new { ok = false, error = "rejected" }));
        server.Start();
        using var pipe = new NamedPipeClientStream(".", DevEventPipeServer.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync("{\"command\":\"open\"}");
        var line = await reader.ReadLineAsync(timeout.Token);
        using var result = JsonDocument.Parse(line ?? throw new InvalidOperationException("No pipe response."));
        if (!result.RootElement.GetProperty("ok").GetBoolean() ||
            result.RootElement.GetProperty("id").GetString() != "synthetic")
            throw new InvalidOperationException("Named pipe response did not arrive.");
    }
}
