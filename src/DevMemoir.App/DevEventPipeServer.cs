using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using DevMemoir.App.Data;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App;

internal sealed class DevEventPipeServer(Func<DevEventRequest, Task<object>> handle) : IDisposable
{
    public const string PipeName = "DevMemoir.Event.v1";
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    public void Start() => _loop = Task.Run(ListenAsync);

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(_stop.Token);
                object response;
                try
                {
                    if (line is null || line.Length > 16384) throw new ArgumentException("Invalid request size.");
                    var request = JsonSerializer.Deserialize<DevEventRequest>(line,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new ArgumentException("Invalid request.");
                    response = await handle(request);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or JsonException or FormatException or SqliteException)
                {
                    response = new { ok = false, error = ex.Message };
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(response));
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (IOException) { /* One disconnected client cannot stop the listener. */ }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}

internal sealed record DevEventRequest(
    string? Command, string? EventId, string? Title, string? Kind, string? Author,
    string? EntryType, string? Assertion, string? Body, string? Outcome,
    string? EvidenceKind, string? EvidenceId, string? Role, string? Label,
    string? StartedAt, string? EndedAt, int? Passed, int? Failed, int? Skipped, string? VcsRef);
