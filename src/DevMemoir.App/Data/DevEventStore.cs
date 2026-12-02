using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

internal sealed partial class AppStore
{
    private static readonly string[] EventKinds = ["problem", "performance", "change", "other"];
    private static readonly string[] EntryTypes = ["observation", "hypothesis", "attempt", "action", "verification", "note", "evidence_missing"];
    private static readonly string[] Assertions = ["observed", "user_confirmed", "hypothesis"];
    private static readonly string[] EvidenceKinds = ["capture", "capture_gap", "run_result", "vcs_ref"];
    private static readonly string[] EvidenceRoles = ["before", "after", "error", "repro", "attempt", "verification", "context"];

    private static void InitializeDevEvents(SqliteConnection db) => Execute(db, """
        CREATE TABLE IF NOT EXISTS dev_events (
          id TEXT PRIMARY KEY, session_id TEXT REFERENCES sessions(id) ON DELETE CASCADE,
          title TEXT NOT NULL, kind TEXT NOT NULL, state TEXT NOT NULL DEFAULT 'open',
          opened_at TEXT NOT NULL, closed_at TEXT, opened_by TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS dev_event_entries (
          id INTEGER PRIMARY KEY, event_id TEXT NOT NULL REFERENCES dev_events(id) ON DELETE CASCADE,
          at TEXT NOT NULL, entry_type TEXT NOT NULL, assertion TEXT NOT NULL,
          author TEXT NOT NULL, body TEXT NOT NULL, outcome TEXT, supersedes INTEGER
        );
        CREATE TABLE IF NOT EXISTS run_results (
          id INTEGER PRIMARY KEY, owner_event_id TEXT NOT NULL REFERENCES dev_events(id) ON DELETE CASCADE,
          kind TEXT NOT NULL, label TEXT NOT NULL, started_at TEXT NOT NULL, ended_at TEXT NOT NULL,
          outcome TEXT NOT NULL, passed INTEGER, failed INTEGER, skipped INTEGER, vcs_ref TEXT
        );
        CREATE TABLE IF NOT EXISTS dev_event_evidence (
          event_id TEXT NOT NULL REFERENCES dev_events(id) ON DELETE CASCADE,
          evidence_kind TEXT NOT NULL, evidence_id TEXT NOT NULL, role TEXT NOT NULL,
          entry_id INTEGER REFERENCES dev_event_entries(id) ON DELETE SET NULL,
          linked_by TEXT NOT NULL, link_state TEXT NOT NULL, linked_at TEXT NOT NULL,
          PRIMARY KEY(event_id,evidence_kind,evidence_id,role)
        );
        CREATE INDEX IF NOT EXISTS dev_events_session ON dev_events(session_id);
        CREATE INDEX IF NOT EXISTS dev_evidence_target ON dev_event_evidence(evidence_kind,evidence_id);
        """);

    private static string Required(string? value, string label, int max = 500)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > max || text.Any(char.IsControl))
            throw new ArgumentException($"Invalid {label}.");
        return text;
    }

    private static string Choice(string? value, string label, string[] choices)
    {
        if (value is null || !choices.Contains(value, StringComparer.Ordinal))
            throw new ArgumentException($"Invalid {label}.");
        return value;
    }

    private static string Agent(string? author)
    {
        if (author is null || !Regex.IsMatch(author, @"^agent:[a-z0-9][a-z0-9-]{0,40}$"))
            throw new ArgumentException("Invalid agent name.");
        return author;
    }

    private static string Redact(string value)
    {
        value = Regex.Replace(value, @"(?i)\b(key|token|secret|password)\s*=\s*\S+", "$1=[REDACTED]");
        value = Regex.Replace(value, @"(?i)\bBearer\s+\S+", "Bearer [REDACTED]");
        value = Regex.Replace(value, @"\b[A-Za-z0-9+/]{32,}={0,2}\b|\b[0-9a-fA-F]{32,}\b", "[REDACTED]");
        value = Regex.Replace(value, @"\b[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}\b", "[REDACTED]");
        return Regex.Replace(value, @"(?i)C:\\Users\\[^\\\s]+", @"C:\Users\[REDACTED]");
    }

    private static void RequireEvent(SqliteConnection db, string eventId, string sessionId)
    {
        if (Scalar(db, "SELECT 1 FROM dev_events WHERE id=$id AND session_id=$session",
                ("$id", eventId), ("$session", sessionId)) is null)
            throw new ArgumentException("Event does not belong to the active session.");
    }

    public string OpenDevEvent(string sessionId, string title, string kind, string author)
    {
        title = Redact(Required(title, "title", 160));
        kind = Choice(kind, "kind", EventKinds);
        author = Agent(author);
        var id = Guid.NewGuid().ToString("N");
        using var db = Open();
        if (Scalar(db, "SELECT 1 FROM sessions WHERE id=$id AND ended_at IS NULL", ("$id", sessionId)) is null)
            throw new ArgumentException("Session is not active.");
        Execute(db, "INSERT INTO dev_events(id,session_id,title,kind,opened_at,opened_by) VALUES($id,$session,$title,$kind,$at,$author)",
            ("$id", id), ("$session", sessionId), ("$title", title), ("$kind", kind),
            ("$at", DateTimeOffset.UtcNow.ToString("O")), ("$author", author));
        return id;
    }

    public long AddDevEventEntry(string sessionId, string eventId, string type, string assertion, string author,
        string body, string? outcome = null)
    {
        type = Choice(type, "entry type", EntryTypes);
        assertion = Choice(assertion, "assertion", Assertions);
        author = Agent(author);
        if (assertion == "user_confirmed") throw new ArgumentException("An agent cannot confirm a user assertion.");
        body = Redact(Required(body, "body", 2000));
        if (outcome is not null)
        {
            if (type is not ("attempt" or "verification")) throw new ArgumentException("Outcome requires attempt or verification.");
            Choice(outcome, "outcome", ["pass", "fail", "inconclusive"]);
        }
        using var db = Open();
        RequireEvent(db, eventId, sessionId);
        return Convert.ToInt64(Scalar(db, """
            INSERT INTO dev_event_entries(event_id,at,entry_type,assertion,author,body,outcome)
            VALUES($event,$at,$type,$assertion,$author,$body,$outcome); SELECT last_insert_rowid();
            """, ("$event", eventId), ("$at", DateTimeOffset.UtcNow.ToString("O")), ("$type", type),
            ("$assertion", assertion), ("$author", author), ("$body", body), ("$outcome", outcome)));
    }

    public long ReportDevRun(string sessionId, string eventId, string kind, string label, string outcome,
        string author, DateTimeOffset started, DateTimeOffset ended, int? passed, int? failed, int? skipped, string? vcsRef)
    {
        kind = Choice(kind, "run kind", ["build", "test", "run"]);
        outcome = Choice(outcome, "run outcome", ["pass", "fail", "error", "cancelled"]);
        label = Redact(Required(label, "label", 160));
        author = Agent(author);
        if (started > ended || ended > DateTimeOffset.UtcNow.AddMinutes(1) ||
            new[] { passed, failed, skipped }.Any(n => n < 0)) throw new ArgumentException("Invalid run times or counts.");
        if (vcsRef is not null && !Regex.IsMatch(vcsRef, "^[0-9a-fA-F]{7,64}$"))
            throw new ArgumentException("VCS reference must be a commit hash.");
        using var db = Open();
        RequireEvent(db, eventId, sessionId);
        using var tx = db.BeginTransaction();
        using var insert = db.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO run_results(owner_event_id,kind,label,started_at,ended_at,outcome,passed,failed,skipped,vcs_ref)
            VALUES($event,$kind,$label,$start,$end,$outcome,$passed,$failed,$skipped,$vcs);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("$event", eventId);
        insert.Parameters.AddWithValue("$kind", kind);
        insert.Parameters.AddWithValue("$label", label);
        insert.Parameters.AddWithValue("$start", started.ToUniversalTime().ToString("O"));
        insert.Parameters.AddWithValue("$end", ended.ToUniversalTime().ToString("O"));
        insert.Parameters.AddWithValue("$outcome", outcome);
        insert.Parameters.AddWithValue("$passed", (object?)passed ?? DBNull.Value);
        insert.Parameters.AddWithValue("$failed", (object?)failed ?? DBNull.Value);
        insert.Parameters.AddWithValue("$skipped", (object?)skipped ?? DBNull.Value);
        insert.Parameters.AddWithValue("$vcs", (object?)vcsRef ?? DBNull.Value);
        var id = Convert.ToInt64(insert.ExecuteScalar());
        using var entry = db.CreateCommand();
        entry.Transaction = tx;
        entry.CommandText = """
            INSERT INTO dev_event_entries(event_id,at,entry_type,assertion,author,body,outcome)
            VALUES($event,$at,'verification','observed',$author,$body,$outcome);
            SELECT last_insert_rowid();
            """;
        entry.Parameters.AddWithValue("$event", eventId);
        entry.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        entry.Parameters.AddWithValue("$author", author);
        entry.Parameters.AddWithValue("$body", label);
        entry.Parameters.AddWithValue("$outcome", outcome == "pass" ? "pass" : outcome == "fail" ? "fail" : "inconclusive");
        var entryId = Convert.ToInt64(entry.ExecuteScalar());
        using var link = db.CreateCommand();
        link.Transaction = tx;
        link.CommandText = """
            INSERT INTO dev_event_evidence(event_id,evidence_kind,evidence_id,role,entry_id,linked_by,link_state,linked_at)
            VALUES($event,'run_result',$id,'verification',$entry,$author,'confirmed',$at)
            """;
        link.Parameters.AddWithValue("$event", eventId);
        link.Parameters.AddWithValue("$id", id.ToString());
        link.Parameters.AddWithValue("$entry", entryId);
        link.Parameters.AddWithValue("$author", author);
        link.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        link.ExecuteNonQuery();
        tx.Commit();
        return id;
    }

    public void SuggestDevEvidence(string sessionId, string eventId, string kind, string evidenceId, string role, string author)
    {
        kind = Choice(kind, "evidence kind", EvidenceKinds);
        role = Choice(role, "evidence role", EvidenceRoles);
        author = Agent(author);
        evidenceId = Required(evidenceId, "evidence id", 64);
        using var db = Open();
        RequireEvent(db, eventId, sessionId);
        var sql = kind switch
        {
            "capture" => "SELECT 1 FROM captures WHERE id=$id",
            "capture_gap" => "SELECT 1 FROM capture_gaps WHERE id=$id",
            "run_result" => "SELECT 1 FROM run_results WHERE id=$id",
            _ => ""
        };
        if (kind == "vcs_ref")
        {
            if (!Regex.IsMatch(evidenceId, "^[0-9a-fA-F]{7,64}$")) throw new ArgumentException("Invalid commit hash.");
        }
        else if (!long.TryParse(evidenceId, out _) || Scalar(db, sql, ("$id", evidenceId)) is null)
            throw new ArgumentException("Evidence does not exist.");
        Execute(db, """
            INSERT OR IGNORE INTO dev_event_evidence(event_id,evidence_kind,evidence_id,role,linked_by,link_state,linked_at)
            VALUES($event,$kind,$id,$role,$author,'suggested',$at)
            """, ("$event", eventId), ("$kind", kind), ("$id", evidenceId), ("$role", role),
            ("$author", author), ("$at", DateTimeOffset.UtcNow.ToString("O")));
    }

    public int CountDevEvents(string sessionId)
    {
        using var db = Open();
        return Convert.ToInt32(Scalar(db, "SELECT COUNT(*) FROM dev_events WHERE session_id=$id", ("$id", sessionId)));
    }

    private static void UnlinkEvidence(SqliteConnection db, SqliteTransaction tx, string kind, string id, string body)
    {
        using var note = db.CreateCommand();
        note.Transaction = tx;
        note.CommandText = """
            INSERT INTO dev_event_entries(event_id,at,entry_type,assertion,author,body)
            SELECT event_id,$at,'evidence_missing','observed','rule:deletion',
                   $body || ' (역할: ' || role || ')' FROM dev_event_evidence
            WHERE evidence_kind=$kind AND evidence_id=$id;
            DELETE FROM dev_event_evidence WHERE evidence_kind=$kind AND evidence_id=$id;
            """;
        note.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        note.Parameters.AddWithValue("$body", body);
        note.Parameters.AddWithValue("$kind", kind);
        note.Parameters.AddWithValue("$id", id);
        note.ExecuteNonQuery();
    }

    private static void UnlinkSessionEvidence(SqliteConnection db, SqliteTransaction tx, string sessionId)
    {
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = """
            SELECT 'capture', CAST(id AS TEXT) FROM captures WHERE session_id=$session
            UNION ALL SELECT 'capture_gap', CAST(id AS TEXT) FROM capture_gaps WHERE session_id=$session
            UNION ALL SELECT 'run_result', CAST(r.id AS TEXT) FROM run_results r
              JOIN dev_events e ON e.id=r.owner_event_id WHERE e.session_id=$session
            """;
        query.Parameters.AddWithValue("$session", sessionId);
        var targets = new List<(string Kind, string Id)>();
        using (var rows = query.ExecuteReader())
            while (rows.Read()) targets.Add((rows.GetString(0), rows.GetString(1)));
        foreach (var target in targets) UnlinkEvidence(db, tx, target.Kind, target.Id, "연결된 세션 증거가 삭제됨");
    }
}
