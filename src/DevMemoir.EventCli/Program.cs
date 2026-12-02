using System.IO.Pipes;
using System.Text;
using System.Text.Json;

if (args.Length == 0 || args[0] is not ("open" or "entry" or "result" or "link"))
{
    Console.Error.WriteLine("Usage: devmemoir-event open|entry|result|link --name value ...");
    return 2;
}

var fields = new Dictionary<string, object?> { ["command"] = args[0] };
var names = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["event"] = "eventId", ["title"] = "title", ["kind"] = "kind", ["author"] = "author",
    ["type"] = "entryType", ["assertion"] = "assertion", ["body"] = "body", ["outcome"] = "outcome",
    ["evidence-kind"] = "evidenceKind", ["evidence-id"] = "evidenceId", ["role"] = "role",
    ["label"] = "label", ["started-at"] = "startedAt", ["ended-at"] = "endedAt",
    ["passed"] = "passed", ["failed"] = "failed", ["skipped"] = "skipped", ["vcs-ref"] = "vcsRef"
};
for (var i = 1; i < args.Length; i += 2)
{
    if (i + 1 >= args.Length || !args[i].StartsWith("--", StringComparison.Ordinal) ||
        !names.TryGetValue(args[i][2..], out var name) || fields.ContainsKey(name))
    {
        Console.Error.WriteLine("Invalid or duplicate option.");
        return 2;
    }
    if (name is "passed" or "failed" or "skipped")
    {
        if (!int.TryParse(args[i + 1], out var count) || count < 0)
        {
            Console.Error.WriteLine("Invalid count.");
            return 2;
        }
        fields[name] = count;
    }
    else fields[name] = args[i + 1];
}

try
{
    using var pipe = new NamedPipeClientStream(".", "DevMemoir.Event.v1", PipeDirection.InOut, PipeOptions.Asynchronous);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    await pipe.ConnectAsync(timeout.Token);
    using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
    await writer.WriteLineAsync(JsonSerializer.Serialize(fields));
    var response = await reader.ReadLineAsync(timeout.Token);
    if (response is null) throw new IOException("The app closed the connection.");
    Console.WriteLine(response);
    using var parsed = JsonDocument.Parse(response);
    return parsed.RootElement.GetProperty("ok").GetBoolean() ? 0 : 1;
}
catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException)
{
    Console.Error.WriteLine("DevMemoir is not accepting event input: " + ex.Message);
    return 3;
}
