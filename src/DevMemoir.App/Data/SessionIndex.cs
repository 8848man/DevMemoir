using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

/// <summary>Outcome of the last session-index refresh. The reason never contains file content.</summary>
internal sealed record SessionIndexStatus(DateTimeOffset At, bool Enabled, bool Succeeded, string? Error);

// M4-10: a derived file for external tools (e.g. the vault coordinator). It holds only ended sessions'
// id, start/end time, scene count and projects. It is rebuilt from the DB after every relevant write.
internal sealed partial class AppStore
{
    internal const string SessionIndexFormat = "devmemoir-session-index-v1";
    internal const string SessionIndexFileName = "session-index.json";

    public string SessionIndexPath => Path.Combine(_root, SessionIndexFileName);
    private string SessionIndexTempPath => SessionIndexPath + ".tmp";
    public SessionIndexStatus? SessionIndexStatus { get; private set; }

    /// <summary>Writes the index when enabled, otherwise removes it. Failures never block recording.</summary>
    public void RefreshSessionIndex()
    {
        var enabled = false;
        try
        {
            var settings = Settings;
            enabled = settings.SessionIndexEnabled;
            if (enabled) WriteSessionIndex(settings.SessionIndexIncludeProjectNames);
            else DeleteSessionIndex();
            SessionIndexStatus = new SessionIndexStatus(DateTimeOffset.Now, enabled, true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException
            or InvalidDataException or JsonException)
        {
            SessionIndexStatus = new SessionIndexStatus(DateTimeOffset.Now, enabled, false, ex.GetType().Name + ": " + ex.Message);
            try { if (File.Exists(SessionIndexTempPath)) File.Delete(SessionIndexTempPath); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    private void WriteSessionIndex(bool includeProjectNames)
    {
        var sessions = new List<(string Id, string StartedAt, string EndedAt, int SceneCount)>();
        var projects = new Dictionary<string, List<(long Id, string Name)>>();
        using (var db = Open())
        using (var tx = db.BeginTransaction())
        {
            using (var command = db.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = """
                    SELECT s.id,s.started_at,s.ended_at,(SELECT COUNT(*) FROM captures c WHERE c.session_id=s.id)
                    FROM sessions s WHERE s.ended_at IS NOT NULL
                    ORDER BY s.started_at DESC, s.id
                    """;
                using var rows = command.ExecuteReader();
                while (rows.Read()) sessions.Add((rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetInt32(3)));
            }
            using (var command = db.CreateCommand())
            {
                command.Transaction = tx;
                // A project counts when a scene of the session is stored directly in it or used by one of its contents.
                command.CommandText = """
                    SELECT c.session_id,p.id,p.name FROM captures c
                    JOIN project_captures pc ON pc.capture_id=c.id JOIN projects p ON p.id=pc.project_id
                    WHERE c.session_id IS NOT NULL
                    UNION
                    SELECT c.session_id,p.id,p.name FROM captures c
                    JOIN content_captures cc ON cc.capture_id=c.id JOIN contents ct ON ct.id=cc.content_id
                    JOIN projects p ON p.id=ct.project_id
                    WHERE c.session_id IS NOT NULL
                    ORDER BY 1,2
                    """;
                using var rows = command.ExecuteReader();
                while (rows.Read())
                {
                    if (!projects.TryGetValue(rows.GetString(0), out var list)) projects[rows.GetString(0)] = list = [];
                    list.Add((rows.GetInt64(1), rows.GetString(2)));
                }
            }
            tx.Commit();
        }

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("format", SessionIndexFormat);
            json.WriteString("generatedAt", DateTimeOffset.UtcNow.ToString("O"));
            json.WriteStartArray("sessions");
            foreach (var session in sessions)
            {
                json.WriteStartObject();
                json.WriteString("sessionId", session.Id);
                json.WriteString("startedAt", session.StartedAt);
                json.WriteString("endedAt", session.EndedAt);
                json.WriteNumber("sceneCount", session.SceneCount);
                json.WriteStartArray("projects");
                foreach (var project in projects.GetValueOrDefault(session.Id) ?? [])
                {
                    json.WriteStartObject();
                    json.WriteNumber("id", project.Id);
                    if (includeProjectNames) json.WriteString("name", project.Name);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }

        // Readers must never see a half-written file: write a temporary file, then replace atomically.
        using (var file = new FileStream(SessionIndexTempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
            file.Flush(flushToDisk: true);
        }
        File.Move(SessionIndexTempPath, SessionIndexPath, overwrite: true);
    }

    private void DeleteSessionIndex()
    {
        if (File.Exists(SessionIndexPath)) File.Delete(SessionIndexPath);
        if (File.Exists(SessionIndexTempPath)) File.Delete(SessionIndexTempPath);
    }
}
