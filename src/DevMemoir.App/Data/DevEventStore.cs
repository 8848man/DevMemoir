using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

internal sealed partial class AppStore
{
    public sealed record DevEventRow(string Id, string Title, string Kind, string State, string OpenedAt, string? ClosedAt)
    {
        public override string ToString() => $"{Title} · {State}";
    }
    public sealed record DevEntryRow(long Id, string At, string Type, string Assertion, string Author, string Body, string? Outcome)
    {
        public override string ToString() => $"{DateTimeOffset.Parse(At).LocalDateTime:g} · {Type} · {Author}: {Body}";
    }
    public sealed record DevEvidenceRow(string Kind, string Id, string Role, string State, string LinkedBy)
    {
        public override string ToString() => $"{Kind} #{Id} · {Role} · {State} ({LinkedBy})";
    }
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
        SuggestTimeWindowEvidence(id, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
        return id;
    }

    public string OpenUserDevEvent(string sessionId, string title, string kind)
    {
        title = Redact(Required(title, "title", 160));
        kind = Choice(kind, "kind", EventKinds);
        var id = Guid.NewGuid().ToString("N");
        using (var db = Open())
        {
            if (Scalar(db, "SELECT 1 FROM sessions WHERE id=$id", ("$id", sessionId)) is null)
                throw new ArgumentException("Session does not exist.");
            Execute(db, "INSERT INTO dev_events(id,session_id,title,kind,opened_at,opened_by) VALUES($id,$session,$title,$kind,$at,'user')",
                ("$id", id), ("$session", sessionId), ("$title", title), ("$kind", kind),
                ("$at", DateTimeOffset.UtcNow.ToString("O")));
        }
        SuggestTimeWindowEvidence(id, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
        return id;
    }

    public List<DevEventRow> ListDevEvents(string sessionId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,title,kind,state,opened_at,closed_at FROM dev_events WHERE session_id=$session ORDER BY opened_at DESC";
        cmd.Parameters.AddWithValue("$session", sessionId);
        using var rows = cmd.ExecuteReader();
        var result = new List<DevEventRow>();
        while (rows.Read()) result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
            rows.GetString(4), rows.IsDBNull(5) ? null : rows.GetString(5)));
        return result;
    }

    public List<DevEntryRow> ListDevEntries(string eventId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,at,entry_type,assertion,author,body,outcome FROM dev_event_entries WHERE event_id=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id", eventId);
        using var rows = cmd.ExecuteReader();
        var result = new List<DevEntryRow>();
        while (rows.Read()) result.Add(new(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
            rows.GetString(4), rows.GetString(5), rows.IsDBNull(6) ? null : rows.GetString(6)));
        return result;
    }

    public List<DevEvidenceRow> ListDevEvidence(string eventId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT evidence_kind,evidence_id,role,link_state,linked_by FROM dev_event_evidence WHERE event_id=$id AND link_state<>'dismissed' ORDER BY linked_at";
        cmd.Parameters.AddWithValue("$id", eventId);
        using var rows = cmd.ExecuteReader();
        var result = new List<DevEvidenceRow>();
        while (rows.Read()) result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetString(4)));
        return result;
    }

    public List<string> ListDevGaps(string eventId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT g.at,g.reason FROM capture_gaps g JOIN dev_events e ON e.session_id=g.session_id
            WHERE e.id=$id AND g.at>=e.opened_at AND g.at<=COALESCE(e.closed_at,$now) ORDER BY g.at
            """;
        cmd.Parameters.AddWithValue("$id", eventId);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        using var rows = cmd.ExecuteReader();
        var result = new List<string>();
        while (rows.Read()) result.Add($"{DateTimeOffset.Parse(rows.GetString(0)).LocalDateTime:g} · {rows.GetString(1)}");
        return result;
    }

    public long AddUserDevEntry(string eventId, string type, string body, string? outcome = null)
    {
        type = Choice(type, "entry type", EntryTypes);
        body = Redact(Required(body, "body", 2000));
        if (outcome is not null && (type != "verification" || !new[] { "pass", "fail", "inconclusive" }.Contains(outcome)))
            throw new ArgumentException("Invalid verification outcome.");
        using var db = Open();
        if (Scalar(db, "SELECT 1 FROM dev_events WHERE id=$id", ("$id", eventId)) is null) throw new ArgumentException("Event does not exist.");
        return Convert.ToInt64(Scalar(db, """
            INSERT INTO dev_event_entries(event_id,at,entry_type,assertion,author,body,outcome)
            VALUES($id,$at,$type,'user_confirmed','user',$body,$outcome); SELECT last_insert_rowid();
            """, ("$id", eventId), ("$at", DateTimeOffset.UtcNow.ToString("O")), ("$type", type),
            ("$body", body), ("$outcome", outcome)));
    }

    public void SetDevEventState(string eventId, string state)
    {
        state = Choice(state, "state", ["open", "resolved_verified", "resolved_unverified", "abandoned"]);
        using var db = Open();
        if (state == "resolved_verified" && Scalar(db, """
            SELECT 1 FROM dev_event_entries n JOIN dev_event_evidence l ON l.entry_id=n.id
            WHERE n.event_id=$id AND n.entry_type='verification' AND n.outcome='pass'
              AND l.link_state='confirmed' LIMIT 1
            """, ("$id", eventId)) is null)
            throw new InvalidOperationException("A passing verification with confirmed evidence is required.");
        Execute(db, "UPDATE dev_events SET state=$state,closed_at=$closed WHERE id=$id",
            ("$state", state), ("$closed", state == "open" ? null : DateTimeOffset.UtcNow.ToString("O")), ("$id", eventId));
        if (state != "open")
        {
            var opened = Scalar(db, "SELECT opened_at FROM dev_events WHERE id=$id", ("$id", eventId))?.ToString();
            if (opened is not null) SuggestTimeWindowEvidence(eventId, DateTimeOffset.Parse(opened), TimeSpan.FromMinutes(2));
        }
    }

    public void SetDevEvidenceState(string eventId, DevEvidenceRow evidence, bool confirm)
    {
        using var db = Open();
        Execute(db, confirm
            ? "UPDATE dev_event_evidence SET link_state='confirmed',linked_by='user' WHERE event_id=$event AND evidence_kind=$kind AND evidence_id=$id AND role=$role"
            : "UPDATE dev_event_evidence SET link_state='dismissed',linked_by='user' WHERE event_id=$event AND evidence_kind=$kind AND evidence_id=$id AND role=$role",
            ("$event", eventId), ("$kind", evidence.Kind), ("$id", evidence.Id), ("$role", evidence.Role));
    }

    public void AddUserDevCaptureLink(string eventId, long captureId, string role, long? entryId = null)
    {
        role = Choice(role, "evidence role", EvidenceRoles);
        using var db = Open();
        if (Scalar(db, "SELECT 1 FROM captures WHERE id=$id", ("$id", captureId)) is null) throw new ArgumentException("Capture does not exist.");
        Execute(db, """
            INSERT OR REPLACE INTO dev_event_evidence(event_id,evidence_kind,evidence_id,role,entry_id,linked_by,link_state,linked_at)
            VALUES($event,'capture',$id,$role,$entry,'user','confirmed',$at)
            """, ("$event", eventId), ("$id", captureId.ToString()), ("$role", role), ("$entry", entryId),
            ("$at", DateTimeOffset.UtcNow.ToString("O")));
    }

    public void SuggestTimeWindowEvidence(string eventId, DateTimeOffset anchor, TimeSpan radius)
    {
        using var db = Open();
        var session = Scalar(db, "SELECT session_id FROM dev_events WHERE id=$id", ("$id", eventId))?.ToString();
        if (session is null) throw new ArgumentException("Event does not exist.");
        var from = anchor.Subtract(radius).ToUniversalTime().ToString("O");
        var to = anchor.Add(radius).ToUniversalTime().ToString("O");
        // A point gap has no end time. Treat an exclusion gap as a boundary: do not propose scenes across it.
        Execute(db, """
            INSERT OR IGNORE INTO dev_event_evidence(event_id,evidence_kind,evidence_id,role,linked_by,link_state,linked_at)
            SELECT $event,'capture',CAST(c.id AS TEXT),'context','rule:time_window','suggested',$now
            FROM captures c WHERE c.session_id=$session AND c.captured_at BETWEEN $from AND $to
              AND NOT EXISTS (SELECT 1 FROM capture_gaps g WHERE g.session_id=$session
                AND g.reason='excluded_window' AND g.at BETWEEN MIN(c.captured_at,$anchor) AND MAX(c.captured_at,$anchor))
            """, ("$event", eventId), ("$session", session), ("$from", from), ("$to", to),
            ("$anchor", anchor.ToUniversalTime().ToString("O")), ("$now", DateTimeOffset.UtcNow.ToString("O")));
        Execute(db, """
            INSERT OR IGNORE INTO dev_event_evidence(event_id,evidence_kind,evidence_id,role,linked_by,link_state,linked_at)
            SELECT $event,'capture_gap',CAST(g.id AS TEXT),'context','rule:time_window','suggested',$now
            FROM capture_gaps g WHERE g.session_id=$session AND g.at BETWEEN $from AND $to
            """, ("$event", eventId), ("$session", session), ("$from", from), ("$to", to),
            ("$now", DateTimeOffset.UtcNow.ToString("O")));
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
        string author, DateTimeOffset started, DateTimeOffset ended, int? passed, int? failed, int? skipped, string? vcsRef,
        bool suppressSuggestions = false)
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
        if (!suppressSuggestions && outcome is ("fail" or "error")) SuggestTimeWindowEvidence(eventId, ended, TimeSpan.FromMinutes(1));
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
            WHERE evidence_kind=$kind AND evidence_id=$id AND link_state<>'dismissed';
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
