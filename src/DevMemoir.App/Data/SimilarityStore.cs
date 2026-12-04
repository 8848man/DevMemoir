using DevMemoir.App.Capture;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

internal sealed partial class AppStore
{
    private static void InitializeSimilarity(SqliteConnection db) => Execute(db, """
        CREATE TABLE IF NOT EXISTS similarity_groups (
          id INTEGER PRIMARY KEY, session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
          anchor_capture_id INTEGER NOT NULL,
          representative_capture_id INTEGER,
          algo_version INTEGER NOT NULL, threshold REAL NOT NULL,
          user_edited INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS similarity_members (
          group_id INTEGER NOT NULL REFERENCES similarity_groups(id) ON DELETE CASCADE,
          capture_id INTEGER NOT NULL UNIQUE REFERENCES captures(id) ON DELETE CASCADE,
          distance REAL NOT NULL, PRIMARY KEY(group_id,capture_id));
        CREATE TABLE IF NOT EXISTS similarity_overrides (
          capture_id INTEGER PRIMARY KEY REFERENCES captures(id) ON DELETE CASCADE);
        CREATE INDEX IF NOT EXISTS similarity_session ON similarity_groups(session_id);
        """);

    private sealed record SimilarityInput(long Id, string Session, string At, string App, string? Hash,
        int Width, int Height, int GridWidth, int GridHeight, byte[]? Cells);

    private static SimilarityInput? SimilarityInputFor(SqliteConnection db, long id)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT c.id,c.session_id,c.captured_at,c.app_name,c.payload_hash,
                   COALESCE(p.width,0),COALESCE(p.height,0),
                   COALESCE(f.grid_w,0),COALESCE(f.grid_h,0),f.cells
            FROM captures c LEFT JOIN payloads p ON p.hash=c.payload_hash
            LEFT JOIN payload_fingerprints f ON f.payload_hash=c.payload_hash AND f.algo_version=$version
            WHERE c.id=$id
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$version", PayloadFingerprint.AlgorithmVersion);
        using var row = command.ExecuteReader();
        return row.Read() && !row.IsDBNull(1)
            ? new SimilarityInput(row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3),
                row.IsDBNull(4) ? null : row.GetString(4), row.GetInt32(5), row.GetInt32(6),
                row.GetInt32(7), row.GetInt32(8), row.IsDBNull(9) ? null : (byte[])row[9])
            : null;
    }

    // A cell is changed when its mean luminance differs visibly; the fraction is the distance.
    internal static double FingerprintDistance(byte[] first, byte[] second)
    {
        if (first.Length != second.Length || first.Length == 0) return 1;
        var changed = 0;
        for (var i = 0; i < first.Length; i++)
            if (Math.Abs(first[i] - second[i]) >= 12) changed++;
        return changed / (double)first.Length;
    }

    private static double? Distance(SimilarityInput anchor, SimilarityInput next)
    {
        if (anchor.Session != next.Session || !StringComparer.OrdinalIgnoreCase.Equals(anchor.App, next.App)
            || anchor.Width != next.Width || anchor.Height != next.Height || anchor.Hash is null || next.Hash is null)
            return null;
        if (anchor.Hash == next.Hash) return 0;
        if (anchor.GridWidth != next.GridWidth || anchor.GridHeight != next.GridHeight
            || anchor.Cells is null || next.Cells is null) return null;
        return FingerprintDistance(anchor.Cells, next.Cells);
    }

    // Runs after the capture transaction. Any error leaves the capture intact.
    public long? UpdateSimilarity(long captureId)
    {
        using var db = Open();
        var current = SimilarityInputFor(db, captureId);
        if (current is null || current.Hash is null) return null;
        if (Scalar(db, "SELECT 1 FROM similarity_overrides WHERE capture_id=$id", ("$id", captureId)) is not null)
            return null;
        var previousId = Scalar(db, "SELECT MAX(id) FROM captures WHERE session_id=$session AND id<$id",
            ("$session", current.Session), ("$id", current.Id));
        if (previousId is null or DBNull) return null;
        var previous = SimilarityInputFor(db, Convert.ToInt64(previousId));
        if (previous is null || previous.Hash is null) return null;
        if (Scalar(db, "SELECT 1 FROM similarity_overrides WHERE capture_id=$id", ("$id", previous.Id)) is not null)
            return null;
        // A gap, exclusion, pause, or failure closes the run even if the next image matches.
        if (Scalar(db, "SELECT 1 FROM capture_gaps WHERE session_id=$session AND at>$from AND at<=$to LIMIT 1",
                ("$session", current.Session), ("$from", previous.At), ("$to", current.At)) is not null)
            return null;
        var groupId = Scalar(db, "SELECT group_id FROM similarity_members WHERE capture_id=$id", ("$id", previous.Id));
        var anchorId = groupId is null ? previous.Id : Convert.ToInt64(Scalar(db,
            "SELECT anchor_capture_id FROM similarity_groups WHERE id=$id", ("$id", groupId))!);
        var anchor = anchorId == previous.Id ? previous : SimilarityInputFor(db, anchorId);
        if (anchor is null) return null;
        var distance = Distance(anchor, current);
        var threshold = groupId is null ? Settings.SimilarityThreshold : Convert.ToDouble(Scalar(db,
            "SELECT threshold FROM similarity_groups WHERE id=$id", ("$id", groupId))!);
        if (distance is null || distance > threshold) return null;
        using var tx = db.BeginTransaction();
        if (groupId is null)
        {
            using var create = db.CreateCommand();
            create.Transaction = tx;
            create.CommandText = """
                INSERT INTO similarity_groups(session_id,anchor_capture_id,representative_capture_id,
                    algo_version,threshold,created_at) VALUES($session,$anchor,$representative,$version,$threshold,$at);
                SELECT last_insert_rowid();
                """;
            create.Parameters.AddWithValue("$session", current.Session);
            create.Parameters.AddWithValue("$anchor", previous.Id);
            create.Parameters.AddWithValue("$representative", current.Id);
            create.Parameters.AddWithValue("$version", PayloadFingerprint.AlgorithmVersion);
            create.Parameters.AddWithValue("$threshold", threshold);
            create.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            groupId = create.ExecuteScalar()!;
            ExecuteInTransaction(db, tx,
                "INSERT INTO similarity_members(group_id,capture_id,distance) VALUES($group,$capture,0)",
                ("$group", groupId), ("$capture", previous.Id));
        }
        ExecuteInTransaction(db, tx,
            "INSERT OR IGNORE INTO similarity_members(group_id,capture_id,distance) VALUES($group,$capture,$distance)",
            ("$group", groupId), ("$capture", current.Id), ("$distance", distance.Value));
        ExecuteInTransaction(db, tx,
            "UPDATE similarity_groups SET representative_capture_id=$capture WHERE id=$group AND user_edited=0",
            ("$capture", current.Id), ("$group", groupId));
        tx.Commit();
        return Convert.ToInt64(groupId);
    }

    private static void ExecuteInTransaction(SqliteConnection db, SqliteTransaction tx, string sql,
        params (string Name, object? Value)[] values)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public void BackfillSimilarity(CancellationToken cancellationToken)
    {
        using var db = Open();
        var ids = new List<long>();
        using (var query = db.CreateCommand())
        {
            query.CommandText = "SELECT id FROM captures ORDER BY id";
            using var rows = query.ExecuteReader();
            while (rows.Read()) ids.Add(rows.GetInt64(0));
        }
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Scalar(db, "SELECT 1 FROM similarity_members WHERE capture_id=$id", ("$id", id)) is null)
                UpdateSimilarity(id);
        }
    }

    public void RebuildAutomaticSimilarity(CancellationToken cancellationToken)
    {
        using (var db = Open())
            Execute(db, "DELETE FROM similarity_groups WHERE user_edited=0");
        BackfillSimilarity(cancellationToken);
    }

    public List<CaptureRow> DecorateSimilarity(List<CaptureRow> captures)
    {
        if (captures.Count == 0) return captures;
        using var db = Open();
        var result = new List<CaptureRow>(captures.Count);
        foreach (var capture in captures)
        {
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT g.id,
                       CASE WHEN EXISTS(SELECT 1 FROM captures selected WHERE selected.id=g.representative_capture_id AND selected.payload_hash IS NOT NULL)
                            THEN g.representative_capture_id
                            ELSE COALESCE((SELECT usable.id FROM similarity_members um JOIN captures usable ON usable.id=um.capture_id
                                           WHERE um.group_id=g.id AND usable.payload_hash IS NOT NULL ORDER BY usable.id DESC LIMIT 1),
                                          g.representative_capture_id) END,
                       COUNT(m2.capture_id),
                       COUNT(DISTINCT c2.payload_hash),MIN(c2.captured_at),MAX(c2.captured_at)
                FROM similarity_members m JOIN similarity_groups g ON g.id=m.group_id
                JOIN similarity_members m2 ON m2.group_id=g.id JOIN captures c2 ON c2.id=m2.capture_id
                WHERE m.capture_id=$id GROUP BY g.id
                """;
            command.Parameters.AddWithValue("$id", capture.Id);
            using var row = command.ExecuteReader();
            if (!row.Read()) { result.Add(capture); continue; }
            result.Add(capture with
            {
                SimilarityGroupId = row.GetInt64(0),
                IsSimilarityRepresentative = !row.IsDBNull(1) && row.GetInt64(1) == capture.Id,
                SimilarityCount = row.GetInt32(2),
                SimilarityPayloadCount = row.GetInt32(3),
                SimilarityTimeRange = $"{DateTimeOffset.Parse(row.GetString(4)).LocalDateTime:HH:mm}–{DateTimeOffset.Parse(row.GetString(5)).LocalDateTime:HH:mm}"
            });
        }
        return result;
    }

    public List<CaptureRow> ListSimilarityMembers(long groupId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT c.id,c.captured_at,c.trigger,c.app_name,c.window_title,p.relative_path,
                   c.caption,c.selected_order,c.session_id
            FROM similarity_members m JOIN captures c ON c.id=m.capture_id
            LEFT JOIN payloads p ON p.hash=c.payload_hash WHERE m.group_id=$group
            ORDER BY c.captured_at,c.id
            """;
        command.Parameters.AddWithValue("$group", groupId);
        return DecorateSimilarity(ReadCaptureRows(command));
    }

    public long? SimilarityGroupForCapture(long captureId)
    {
        using var db = Open();
        var value = Scalar(db, "SELECT group_id FROM similarity_members WHERE capture_id=$id", ("$id", captureId));
        return value is null ? null : Convert.ToInt64(value);
    }

    public int SimilarityGroupSize(long groupId)
    {
        using var db = Open();
        return Convert.ToInt32(Scalar(db, "SELECT COUNT(*) FROM similarity_members WHERE group_id=$id", ("$id", groupId)));
    }

    public void SetSimilarityRepresentative(long groupId, long captureId)
    {
        using var db = Open();
        Execute(db, """
            UPDATE similarity_groups SET representative_capture_id=$capture,user_edited=1
            WHERE id=$group AND EXISTS(SELECT 1 FROM similarity_members WHERE group_id=$group AND capture_id=$capture)
            """, ("$group", groupId), ("$capture", captureId));
    }

    public void UngroupSimilarity(long groupId)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        ExecuteInTransaction(db, tx,
            "INSERT OR IGNORE INTO similarity_overrides(capture_id) SELECT capture_id FROM similarity_members WHERE group_id=$group",
            ("$group", groupId));
        ExecuteInTransaction(db, tx, "DELETE FROM similarity_groups WHERE id=$group", ("$group", groupId));
        tx.Commit();
    }

    public void SplitSimilarity(long groupId, long fromCaptureId)
    {
        using var db = Open();
        var members = ListSimilarityMembers(groupId);
        var index = members.FindIndex(c => c.Id == fromCaptureId);
        if (index <= 0 || index >= members.Count - 1) return;
        using var tx = db.BeginTransaction();
        ExecuteInTransaction(db, tx, "UPDATE similarity_groups SET user_edited=1,representative_capture_id=$representative WHERE id=$group",
            ("$representative", members[index - 1].Id), ("$group", groupId));
        using var create = db.CreateCommand();
        create.Transaction = tx;
        create.CommandText = """
            INSERT INTO similarity_groups(session_id,anchor_capture_id,representative_capture_id,
                algo_version,threshold,user_edited,created_at)
            SELECT session_id,$anchor,$representative,algo_version,threshold,1,$at
            FROM similarity_groups WHERE id=$group; SELECT last_insert_rowid();
            """;
        create.Parameters.AddWithValue("$anchor", fromCaptureId);
        create.Parameters.AddWithValue("$representative", members[^1].Id);
        create.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        create.Parameters.AddWithValue("$group", groupId);
        var newGroup = (long)create.ExecuteScalar()!;
        foreach (var member in members.Skip(index))
            ExecuteInTransaction(db, tx, "UPDATE similarity_members SET group_id=$new WHERE capture_id=$capture",
                ("$new", newGroup), ("$capture", member.Id));
        if (index == 1)
        {
            ExecuteInTransaction(db, tx, "INSERT OR IGNORE INTO similarity_overrides(capture_id) VALUES($capture)",
                ("$capture", members[0].Id));
            ExecuteInTransaction(db, tx, "DELETE FROM similarity_groups WHERE id=$group", ("$group", groupId));
        }
        tx.Commit();
    }

    public void RepairSimilarityAfterDeletion()
    {
        using var db = Open();
        Execute(db, "DELETE FROM similarity_groups WHERE id IN (SELECT g.id FROM similarity_groups g LEFT JOIN similarity_members m ON m.group_id=g.id GROUP BY g.id HAVING COUNT(m.capture_id)<2)");
        Execute(db, """
            UPDATE similarity_groups SET anchor_capture_id=(SELECT MIN(c.id) FROM similarity_members m JOIN captures c ON c.id=m.capture_id WHERE m.group_id=similarity_groups.id)
            WHERE anchor_capture_id NOT IN (SELECT capture_id FROM similarity_members WHERE group_id=similarity_groups.id)
            """);
        Execute(db, """
            UPDATE similarity_groups SET representative_capture_id=(SELECT MAX(c.id) FROM similarity_members m JOIN captures c ON c.id=m.capture_id WHERE m.group_id=similarity_groups.id)
            WHERE representative_capture_id NOT IN (SELECT capture_id FROM similarity_members WHERE group_id=similarity_groups.id)
            """);
    }
}
