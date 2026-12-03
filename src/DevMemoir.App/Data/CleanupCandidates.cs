using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

internal sealed record CleanupCandidateRow(string Id, string StartedAt, string EndedAt,
    string? Title, int CaptureCount, int EventCount)
{
    public string Label => $"{(string.IsNullOrWhiteSpace(Title) ? "작업 세션" : Title)} · " +
        $"{DateTimeOffset.Parse(EndedAt).LocalDateTime:yyyy-MM-dd HH:mm} 종료 · 장면 {CaptureCount}장 · 개발 사건 {EventCount}건";
}

internal sealed partial class AppStore
{
    public List<CleanupCandidateRow> ListCleanupCandidates(int olderThanDays, DateTimeOffset? now = null)
    {
        if (olderThanDays is < 1 or > 3650) throw new ArgumentOutOfRangeException(nameof(olderThanDays));
        var cutoff = (now ?? DateTimeOffset.UtcNow).ToUniversalTime().AddDays(-olderThanDays).ToString("O");
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT s.id,s.started_at,s.ended_at,s.title,
              (SELECT COUNT(*) FROM captures c WHERE c.session_id=s.id),
              (SELECT COUNT(*) FROM dev_events d WHERE d.session_id=s.id)
            FROM sessions s
            WHERE s.ended_at IS NOT NULL AND s.ended_at < $cutoff
              AND NOT EXISTS (
                SELECT 1 FROM captures c JOIN content_captures cc ON cc.capture_id=c.id
                WHERE c.session_id=s.id)
              AND NOT EXISTS (
                SELECT 1 FROM captures c JOIN project_captures pc ON pc.capture_id=c.id
                WHERE c.session_id=s.id)
            ORDER BY s.ended_at ASC, s.id
            """;
        command.Parameters.AddWithValue("$cutoff", cutoff);
        using var rows = command.ExecuteReader();
        var result = new List<CleanupCandidateRow>();
        while (rows.Read()) result.Add(new CleanupCandidateRow(rows.GetString(0), rows.GetString(1),
            rows.GetString(2), rows.IsDBNull(3) ? null : rows.GetString(3), rows.GetInt32(4), rows.GetInt32(5)));
        return result;
    }
}
