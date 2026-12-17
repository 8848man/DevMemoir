using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DevMemoir.App.Capture;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

// M4-10 synthetic self-test (--self-test-session-index). Uses an isolated temp store and generated PNGs only.
internal static class SessionIndexSelfTest
{
    private const string SecretWindowTitle = "SyntheticSecretWindowTitle-7f3";
    private const string SecretProcess = "SyntheticSecretProcess9";
    private const string SecretCaption = "SyntheticSecretCaption-c41";
    private const string SecretSessionTitle = "SyntheticSecretSessionTitle-a02";

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static byte[] Png(byte color)
    {
        var pixels = Enumerable.Repeat(color, 32 * 32 * 4).ToArray();
        var bitmap = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null, pixels, 32 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static JsonElement ReadIndex(AppStore store)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(store.SessionIndexPath));
        return document.RootElement.Clone();
    }

    private static JsonElement? Entry(JsonElement index, string sessionId)
    {
        foreach (var session in index.GetProperty("sessions").EnumerateArray())
            if (session.GetProperty("sessionId").GetString() == sessionId) return session;
        return null;
    }

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "DevMemoirSessionIndexTest-" + Guid.NewGuid().ToString("N"));
        var resultPath = Path.Combine(Path.GetTempPath(), "devmemoir-session-index-check.json");
        var checks = new List<string>();
        try
        {
            var store = new AppStore(root);
            var window = new WindowInfo(IntPtr.Zero, SecretProcess, SecretWindowTitle);

            // 1. Default off: no file, even after sessions end.
            Require(!store.Settings.SessionIndexEnabled && store.Settings.SessionIndexIncludeProjectNames,
                "Session index must default off with project names on");
            var ended = store.StartSession();
            var first = store.SaveCapture(ended, window, "window", Png(10));
            var second = store.SaveCapture(ended, window, "idle", Png(20));
            store.SaveCapture(ended, window, "idle", Png(30));
            store.SetCaption(first.Id, SecretCaption);
            store.SetSessionTitle(ended, SecretSessionTitle);
            store.EndSession(ended);
            Require(!File.Exists(store.SessionIndexPath), "Default settings must not write a session index");
            checks.Add("default_off_no_file");

            // 2. Enabling writes already-ended sessions and excludes the recording session.
            var recording = store.StartSession();
            store.SaveCapture(recording, window, "window", Png(40));
            store.Settings = store.Settings with { SessionIndexEnabled = true };
            Require(File.Exists(store.SessionIndexPath), "Enabling must write the index immediately");
            var index = ReadIndex(store);
            Require(index.GetProperty("format").GetString() == AppStore.SessionIndexFormat, "Index format must be v1");
            Require(Entry(index, ended) is { } e1 && e1.GetProperty("sceneCount").GetInt32() == 3
                && e1.GetProperty("projects").GetArrayLength() == 0, "Ended unclassified session must be listed with 3 scenes");
            Require(Entry(index, recording) is null, "Recording session must be excluded");
            checks.Add("enable_writes_ended_only");

            // 3. No sensitive strings or payload keys in the file; only the allowed fields.
            var text = File.ReadAllText(store.SessionIndexPath);
            foreach (var secret in new[] { SecretWindowTitle, SecretProcess, SecretCaption, SecretSessionTitle })
                Require(!text.Contains(secret, StringComparison.OrdinalIgnoreCase), "Index must not contain " + secret);
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(root, "devmemoir.db") }.ToString()))
            {
                db.Open();
                using var command = db.CreateCommand();
                command.CommandText = "SELECT hash,relative_path FROM payloads";
                using var rows = command.ExecuteReader();
                while (rows.Read())
                    Require(!text.Contains(rows.GetString(0)) && !text.Contains(Path.GetFileName(rows.GetString(1))),
                        "Index must not contain payload keys or image paths");
            }
            var allowed = new HashSet<string> { "sessionId", "startedAt", "endedAt", "sceneCount", "projects" };
            foreach (var session in index.GetProperty("sessions").EnumerateArray())
                Require(session.EnumerateObject().All(p => allowed.Contains(p.Name)), "Index entries must hold only allowed fields");
            checks.Add("no_sensitive_fields");

            // 4. Project relations: direct storage and content membership update projects; names follow the sub-option.
            var projectA = store.AddProject("SyntheticProjectA");
            var projectB = store.AddProject("SyntheticProjectB");
            store.SetProjectCapture(projectA, first.Id, true);
            var content = store.AddContent(projectB, "Synthetic content");
            store.AddCaptureToContent(content, second.Id);
            var projects = Entry(ReadIndex(store), ended)!.Value.GetProperty("projects").EnumerateArray().ToList();
            Require(projects.Count == 2 && projects[0].GetProperty("id").GetInt64() == projectA
                && projects[0].GetProperty("name").GetString() == "SyntheticProjectA"
                && projects[1].GetProperty("id").GetInt64() == projectB, "Direct and content projects must both be listed");
            store.Settings = store.Settings with { SessionIndexIncludeProjectNames = false };
            projects = Entry(ReadIndex(store), ended)!.Value.GetProperty("projects").EnumerateArray().ToList();
            Require(projects.Count == 2 && projects.All(p => !p.TryGetProperty("name", out _)
                && p.EnumerateObject().Count() == 1), "Name sub-option off must leave project ids only");
            Require(!File.ReadAllText(store.SessionIndexPath).Contains("SyntheticProject"), "Project names must be absent");
            store.Settings = store.Settings with { SessionIndexIncludeProjectNames = true };
            store.RemoveCaptureFromContent(content, second.Id);
            projects = Entry(ReadIndex(store), ended)!.Value.GetProperty("projects").EnumerateArray().ToList();
            Require(projects.Count == 1 && projects[0].GetProperty("id").GetInt64() == projectA,
                "Removing the content relation must drop that project");
            checks.Add("projects_follow_relations_and_name_option");

            // 5. Deleting a scene lowers the count; deleting a session removes the entry.
            store.DeleteCapture(second.Id);
            Require(Entry(ReadIndex(store), ended)!.Value.GetProperty("sceneCount").GetInt32() == 2,
                "Scene deletion must lower sceneCount");
            var disposable = store.StartSession();
            store.SaveCapture(disposable, window, "window", Png(50));
            store.EndSession(disposable);
            Require(Entry(ReadIndex(store), disposable) is not null, "Normal session end must add the session");
            store.DeleteSession(disposable);
            Require(Entry(ReadIndex(store), disposable) is null, "Session deletion must remove the entry");
            checks.Add("deletions_reflected");

            // 6. Crash recovery: an interrupted session appears after EndInterruptedSessions on the next launch.
            var restarted = new AppStore(root);
            Require(Entry(ReadIndex(restarted), recording) is null, "Open session must stay excluded after restart");
            restarted.EndInterruptedSessions();
            var recovered = Entry(ReadIndex(restarted), recording);
            Require(recovered is { } r && r.GetProperty("sceneCount").GetInt32() == 1
                && r.GetProperty("endedAt").GetString() is { Length: > 0 }, "Recovered session must be listed");
            store = restarted;
            checks.Add("crash_recovery_listed");

            // 7. Ordering: startedAt descending.
            var starts = ReadIndex(store).GetProperty("sessions").EnumerateArray()
                .Select(s => s.GetProperty("startedAt").GetString()!).ToList();
            Require(starts.SequenceEqual(starts.OrderByDescending(s => s, StringComparer.Ordinal)), "Sessions must be sorted by start desc");
            checks.Add("sorted_desc");

            // 8. A write failure must not block ending a session or saving a scene, and must be reported.
            File.Delete(store.SessionIndexPath);
            Directory.CreateDirectory(store.SessionIndexPath);
            var blocked = store.StartSession();
            var saved = store.SaveCapture(blocked, window, "window", Png(60));
            store.EndSession(blocked);
            Require(saved.Id > 0 && store.ListSessions().Single(s => s.Id == blocked).EndedAt is not null,
                "Index failure must not block recording");
            Require(store.SessionIndexStatus is { Succeeded: false, Enabled: true }, "Index failure must be reported");
            Require(!File.Exists(store.SessionIndexPath + ".tmp"), "Failed write must not leave a temp file");
            Directory.Delete(store.SessionIndexPath);
            store.RefreshSessionIndex();
            Require(store.SessionIndexStatus is { Succeeded: true } && Entry(ReadIndex(store), blocked) is not null,
                "Next trigger must rewrite the index after a failure");
            checks.Add("failure_does_not_block");

            // 9. Turning off deletes the file.
            store.Settings = store.Settings with { SessionIndexEnabled = false };
            Require(!File.Exists(store.SessionIndexPath), "Turning the index off must delete the file");
            var afterOff = store.StartSession();
            store.EndSession(afterOff);
            Require(!File.Exists(store.SessionIndexPath), "Index must stay absent while off");
            checks.Add("disable_deletes_file");

            File.WriteAllText(resultPath, JsonSerializer.Serialize(new { success = true, checks }));
        }
        catch (Exception ex)
        {
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new { success = false, checks, error = ex.Message }));
            throw;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }
}
