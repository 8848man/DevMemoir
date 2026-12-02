using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App;

internal static class DevEventPipeSelfTest
{
    public static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "DevMemoirEventPipeTest-" + Guid.NewGuid().ToString("N"));
        var window = new MainWindow(root, enableEventPipeForSelfTest: true)
        {
            Width = 800, Height = 600, Left = -12000, Top = -12000, ShowActivated = false
        };
        try
        {
            window.Show();
            var session = window.BeginEventPipeSelfTestSession();
            using (var accepted = await SendOpenAsync())
            {
                if (!accepted.RootElement.GetProperty("ok").GetBoolean() ||
                    string.IsNullOrWhiteSpace(accepted.RootElement.GetProperty("id").GetString()))
                    throw new InvalidOperationException("An active event request did not reach the app.");
            }

            window.PauseEventPipeSelfTestSession();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var rejected = await SendOpenAsync();
                if (rejected.RootElement.GetProperty("ok").GetBoolean() ||
                    rejected.RootElement.GetProperty("error").GetString() != "Recording is stopped or paused.")
                    throw new InvalidOperationException("A paused event request was accepted.");
            }

            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(root, "devmemoir.db") }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM dev_events WHERE session_id=$session";
            command.Parameters.AddWithValue("$session", session);
            if (Convert.ToInt32(command.ExecuteScalar()) != 1)
                throw new InvalidOperationException("Paused requests changed the event count.");
            command.CommandText = "SELECT COUNT(*) FROM capture_gaps WHERE session_id=$session AND reason='event_input_paused'";
            if (Convert.ToInt32(command.ExecuteScalar()) != 1)
                throw new InvalidOperationException("Paused requests must record exactly one input gap.");
        }
        finally
        {
            window.Close();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<JsonDocument> SendOpenAsync()
    {
        using var pipe = new NamedPipeClientStream(".", DevEventPipeServer.PipeName,
            PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync("{\"command\":\"open\",\"title\":\"Synthetic event\",\"kind\":\"problem\",\"author\":\"agent:self-test\"}");
        var line = await reader.ReadLineAsync(timeout.Token);
        return JsonDocument.Parse(line ?? throw new InvalidOperationException("No pipe response."));
    }
}
