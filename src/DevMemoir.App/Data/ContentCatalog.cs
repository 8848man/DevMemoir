using System.IO;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

internal sealed record SessionRow(string Id, string StartedAt, string? EndedAt, int CaptureCount,
    string? Title, string? ThumbnailPath)
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title)
        ? $"작업 세션 · {DateTimeOffset.Parse(StartedAt).LocalDateTime:MM월 dd일}"
        : Title;
    public string TimeRange => $"{DateTimeOffset.Parse(StartedAt).LocalDateTime:yyyy-MM-dd HH:mm} – " +
        (EndedAt is null ? "기록 중" : $"{DateTimeOffset.Parse(EndedAt).LocalDateTime:HH:mm}");
    public string Label => $"{DisplayTitle} · {TimeRange} · {CaptureCount}장";
}
internal sealed record ProjectRow(long Id, string Name);
internal sealed record ProjectCardRow(long Id, string Name, string? ThumbnailPath, List<RecentContentRow> Recent);
internal sealed record RecentContentRow(long Id, string Title, string? ThumbnailPath, string UpdatedAt);
internal sealed record ProjectRelationRow(long Id, string Name, string? ThumbnailPath, bool Direct, int ContentMatches)
{
    public string State => Direct ? "프로젝트에 보관 중" : ContentMatches > 0 ? $"콘텐츠 {ContentMatches}개에서 사용 중" : "연결 없음";
}
internal sealed record ContentRelationRow(long Id, string Title, string? ThumbnailPath, bool ContainsCapture, bool Published)
{
    public string State => ContainsCapture ? "이 장면 포함" : Published ? "발행됨 · 추가 불가" : "장면 추가 가능";
    public bool CanEdit => !Published;
}
internal sealed record ContentRow(long Id, long ProjectId, string Title, long? PublicationId, int CaptureCount)
{
    public string Label => $"{Title} · {CaptureCount}장" + (PublicationId is null ? " · 초안" : " · 발행");
    public string? ThumbnailPath { get; init; }
}
internal sealed record ProjectCaptureRow(long Id, string WindowTitle, string AppName, string CapturedAt,
    string? PayloadPath, string SessionTitle, string SessionTime, string? ContentTitles)
{
    public string CapturedTime => DateTimeOffset.Parse(CapturedAt).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
    public string ContentStatus => string.IsNullOrWhiteSpace(ContentTitles) ? "연결된 콘텐츠 없음" : "콘텐츠 · " + ContentTitles;
}

internal sealed partial class AppStore
{
    private void InitializeCatalog(SqliteConnection db)
    {
        Execute(db, """
            CREATE TABLE IF NOT EXISTS projects (
              id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE, created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS contents (
              id INTEGER PRIMARY KEY AUTOINCREMENT, project_id INTEGER NOT NULL REFERENCES projects(id),
              title TEXT NOT NULL, created_at TEXT NOT NULL,
              publication_id INTEGER REFERENCES publications(id)
            );
            CREATE TABLE IF NOT EXISTS content_captures (
              content_id INTEGER NOT NULL REFERENCES contents(id) ON DELETE CASCADE,
              capture_id INTEGER NOT NULL REFERENCES captures(id) ON DELETE CASCADE,
              position INTEGER NOT NULL, caption TEXT,
              PRIMARY KEY(content_id,capture_id)
            );
            CREATE INDEX IF NOT EXISTS content_captures_order ON content_captures(content_id,position);
            CREATE TABLE IF NOT EXISTS project_captures (
              project_id INTEGER NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
              capture_id INTEGER NOT NULL REFERENCES captures(id) ON DELETE CASCADE,
              PRIMARY KEY(project_id,capture_id)
            );
            """);
        if (Scalar(db, "SELECT 1 FROM pragma_table_info('contents') WHERE name='updated_at'") is null)
            Execute(db, "ALTER TABLE contents ADD COLUMN updated_at TEXT");
        Execute(db, "UPDATE contents SET updated_at=created_at WHERE updated_at IS NULL");
        // The old global draft remains available as one editable content after upgrade.
        if (Scalar(db, "SELECT 1 FROM captures WHERE selected_order IS NOT NULL LIMIT 1") is not null)
        {
            using var tx = db.BeginTransaction();
            Execute(db, "INSERT OR IGNORE INTO projects(name,created_at) VALUES('미분류',$at)",
                ("$at", DateTimeOffset.UtcNow.ToString("O")));
            var projectId = Convert.ToInt64(Scalar(db, "SELECT id FROM projects WHERE name='미분류'"));
            Execute(db, "INSERT INTO contents(project_id,title,created_at,updated_at) VALUES($project,'이전 콘텐츠 묶음',$at,$at)",
                ("$project", projectId), ("$at", DateTimeOffset.UtcNow.ToString("O")));
            var contentId = Convert.ToInt64(Scalar(db, "SELECT last_insert_rowid()"));
            Execute(db, """
                INSERT INTO content_captures(content_id,capture_id,position,caption)
                SELECT $content,id,selected_order,caption FROM captures WHERE selected_order IS NOT NULL;
                UPDATE captures SET selected_order=NULL WHERE selected_order IS NOT NULL;
                """, ("$content", contentId));
            tx.Commit();
        }
    }

    public List<SessionRow> ListSessions()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT s.id,s.started_at,s.ended_at,COUNT(c.id),s.title,
              (SELECT p.relative_path FROM captures first_c JOIN payloads p ON p.hash=first_c.payload_hash
               WHERE first_c.session_id=s.id ORDER BY first_c.captured_at DESC,first_c.id DESC LIMIT 1)
            FROM sessions s LEFT JOIN captures c ON c.session_id=s.id
            GROUP BY s.id ORDER BY s.started_at DESC
            """;
        using var rows = command.ExecuteReader();
        var result = new List<SessionRow>();
        while (rows.Read()) result.Add(new SessionRow(rows.GetString(0), rows.GetString(1),
            rows.IsDBNull(2) ? null : rows.GetString(2), rows.GetInt32(3),
            rows.IsDBNull(4) ? null : rows.GetString(4),
            rows.IsDBNull(5) ? null : Path.Combine(_payloadRoot, rows.GetString(5))));
        return result;
    }

    public void SetSessionTitle(string sessionId, string title)
    {
        title = title.Trim();
        if (title.Length == 0) throw new ArgumentException("세션 제목을 입력해 주세요.");
        using var db = Open();
        Execute(db, "UPDATE sessions SET title=$title WHERE id=$id", ("$title", title), ("$id", sessionId));
    }

    public void AssignSessionToProjects(string sessionId, IReadOnlyCollection<long> projectIds)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        foreach (var projectId in projectIds.Distinct())
            Execute(db, """
                INSERT OR IGNORE INTO project_captures(project_id,capture_id)
                SELECT $project,c.id FROM captures c
                WHERE c.session_id=$session AND EXISTS(SELECT 1 FROM projects WHERE id=$project)
                """, ("$project", projectId), ("$session", sessionId));
        tx.Commit();
    }

    public void EndInterruptedSessions()
    {
        using var db = Open();
        Execute(db, """
            UPDATE sessions SET ended_at=COALESCE(
              (SELECT MAX(captured_at) FROM captures WHERE session_id=sessions.id),started_at)
            WHERE ended_at IS NULL
            """);
    }

    public List<ProjectRow> ListProjects()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id,name FROM projects ORDER BY name COLLATE NOCASE";
        using var rows = command.ExecuteReader();
        var result = new List<ProjectRow>();
        while (rows.Read()) result.Add(new ProjectRow(rows.GetInt64(0), rows.GetString(1)));
        return result;
    }

    public long AddProject(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("프로젝트 이름을 입력해 주세요.");
        using var db = Open();
        Execute(db, "INSERT OR IGNORE INTO projects(name,created_at) VALUES($name,$at)",
            ("$name", name), ("$at", DateTimeOffset.UtcNow.ToString("O")));
        return Convert.ToInt64(Scalar(db, "SELECT id FROM projects WHERE name=$name", ("$name", name)));
    }

    public List<ContentRow> ListContents()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT ct.id,ct.project_id,ct.title,ct.publication_id,COUNT(cc.capture_id),
              (SELECT p.relative_path FROM content_captures first_cc
               JOIN captures c ON c.id=first_cc.capture_id
               JOIN payloads p ON p.hash=c.payload_hash
               WHERE first_cc.content_id=ct.id ORDER BY first_cc.position LIMIT 1)
            FROM contents ct LEFT JOIN content_captures cc ON cc.content_id=ct.id
            GROUP BY ct.id ORDER BY ct.created_at DESC,ct.id DESC
            """;
        using var rows = command.ExecuteReader();
        var result = new List<ContentRow>();
        while (rows.Read()) result.Add(new ContentRow(rows.GetInt64(0), rows.GetInt64(1), rows.GetString(2),
            rows.IsDBNull(3) ? null : rows.GetInt64(3), rows.GetInt32(4))
            { ThumbnailPath = rows.IsDBNull(5) ? null : Path.Combine(_payloadRoot, rows.GetString(5)) });
        return result;
    }

    public long AddContent(long projectId, string title)
    {
        title = title.Trim();
        if (title.Length == 0) throw new ArgumentException("콘텐츠 제목을 입력해 주세요.");
        using var db = Open();
        Execute(db, "INSERT INTO contents(project_id,title,created_at,updated_at) VALUES($project,$title,$at,$at)",
            ("$project", projectId), ("$title", title), ("$at", DateTimeOffset.UtcNow.ToString("O")));
        return Convert.ToInt64(Scalar(db, "SELECT last_insert_rowid()"));
    }

    public List<CaptureRow> ListContentCaptures(long contentId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT c.id,c.captured_at,c.trigger,c.app_name,c.window_title,p.relative_path,
              cc.caption,cc.position,c.session_id
            FROM content_captures cc JOIN captures c ON c.id=cc.capture_id
            LEFT JOIN payloads p ON p.hash=c.payload_hash
            WHERE cc.content_id=$id ORDER BY cc.position,cc.capture_id
            """;
        command.Parameters.AddWithValue("$id", contentId);
        using var rows = command.ExecuteReader();
        var result = new List<CaptureRow>();
        while (rows.Read()) result.Add(new CaptureRow(rows.GetInt64(0), rows.GetString(1), rows.GetString(2),
            rows.GetString(3), rows.GetString(4),
            rows.IsDBNull(5) ? null : Path.Combine(_payloadRoot, rows.GetString(5)),
            rows.IsDBNull(6) ? null : rows.GetString(6), rows.GetInt32(7),
            rows.IsDBNull(8) ? null : rows.GetString(8)));
        return result;
    }

    public void AddCaptureToContent(long contentId, long captureId)
    {
        using var db = Open();
        if (Scalar(db, "SELECT publication_id FROM contents WHERE id=$id", ("$id", contentId)) is long)
            throw new InvalidOperationException("발행한 콘텐츠에는 장면을 추가할 수 없습니다.");
        Execute(db, """
            INSERT OR IGNORE INTO content_captures(content_id,capture_id,position,caption)
            VALUES($content,$capture,
              (SELECT COALESCE(MAX(position),0)+1 FROM content_captures WHERE content_id=$content),
              (SELECT caption FROM captures WHERE id=$capture))
            """, ("$content", contentId), ("$capture", captureId));
        TouchContent(db, contentId);
    }

    public void RemoveCaptureFromContent(long contentId, long captureId)
    {
        using var db = Open();
        Execute(db, "DELETE FROM content_captures WHERE content_id=$content AND capture_id=$capture AND EXISTS (SELECT 1 FROM contents WHERE id=$content AND publication_id IS NULL)",
            ("$content", contentId), ("$capture", captureId));
        TouchContent(db, contentId);
    }

    public void SetContentCaption(long contentId, long captureId, string caption)
    {
        using var db = Open();
        Execute(db, "UPDATE content_captures SET caption=$caption WHERE content_id=$content AND capture_id=$capture AND EXISTS (SELECT 1 FROM contents WHERE id=$content AND publication_id IS NULL)",
            ("$caption", caption), ("$content", contentId), ("$capture", captureId));
        TouchContent(db, contentId);
    }

    public void ReorderContent(long contentId, IReadOnlyList<long> captureIds)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        for (var i = 0; i < captureIds.Count; i++)
            Execute(db, "UPDATE content_captures SET position=$position WHERE content_id=$content AND capture_id=$capture AND EXISTS (SELECT 1 FROM contents WHERE id=$content AND publication_id IS NULL)",
                ("$position", i + 1), ("$content", contentId), ("$capture", captureIds[i]));
        TouchContent(db, contentId);
        tx.Commit();
    }

    public void PublishContent(long contentId, string? url, string? keywords, DateOnly publishedOn)
    {
        using var db = Open();
        if (Scalar(db, "SELECT publication_id FROM contents WHERE id=$id", ("$id", contentId)) is long)
            throw new InvalidOperationException("이미 발행한 콘텐츠입니다.");
        var title = Scalar(db, "SELECT title FROM contents WHERE id=$id", ("$id", contentId)) as string;
        if (title is null || Scalar(db, "SELECT 1 FROM content_captures WHERE content_id=$id LIMIT 1", ("$id", contentId)) is null)
            throw new InvalidOperationException("장면이 있는 콘텐츠를 선택해 주세요.");
        using var tx = db.BeginTransaction();
        Execute(db, "INSERT INTO publications(title,url,keywords,published_on) VALUES($title,$url,$keywords,$date)",
            ("$title", title), ("$url", url?.Trim()), ("$keywords", keywords?.Trim()), ("$date", publishedOn.ToString("yyyy-MM-dd")));
        var publicationId = Convert.ToInt64(Scalar(db, "SELECT last_insert_rowid()"));
        Execute(db, "INSERT INTO publication_captures(publication_id,capture_id) SELECT $pub,capture_id FROM content_captures WHERE content_id=$content",
            ("$pub", publicationId), ("$content", contentId));
        Execute(db, "UPDATE contents SET publication_id=$pub WHERE id=$content", ("$pub", publicationId), ("$content", contentId));
        TouchContent(db, contentId);
        tx.Commit();
    }

    private static void TouchContent(SqliteConnection db, long contentId) =>
        Execute(db, "UPDATE contents SET updated_at=$at WHERE id=$id",
            ("$at", DateTimeOffset.UtcNow.ToString("O")), ("$id", contentId));

    public List<RecentContentRow> ListRecentContents(long projectId, int limit = 3)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT ct.id,ct.title,p.relative_path,ct.updated_at
            FROM contents ct
            LEFT JOIN content_captures cc ON cc.content_id=ct.id AND cc.position=(SELECT MIN(position) FROM content_captures WHERE content_id=ct.id)
            LEFT JOIN captures c ON c.id=cc.capture_id
            LEFT JOIN payloads p ON p.hash=c.payload_hash
            WHERE ct.project_id=$project ORDER BY ct.updated_at DESC,ct.id DESC LIMIT $limit
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$limit", limit);
        using var rows = command.ExecuteReader();
        var result = new List<RecentContentRow>();
        while (rows.Read()) result.Add(new RecentContentRow(rows.GetInt64(0), rows.GetString(1),
            rows.IsDBNull(2) ? null : Path.Combine(_payloadRoot, rows.GetString(2)), rows.GetString(3)));
        return result;
    }

    public List<ProjectCardRow> ListProjectCards() => ListProjects().Select(p =>
    {
        var recent = ListRecentContents(p.Id);
        return new ProjectCardRow(p.Id, p.Name,
            recent.FirstOrDefault(r => r.ThumbnailPath is not null)?.ThumbnailPath ?? ProjectStoredThumbnail(p.Id), recent);
    }).ToList();

    public List<CaptureRow> ListProjectOnlyCaptures(long projectId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT c.id,c.captured_at,c.trigger,c.app_name,c.window_title,p.relative_path,
              c.caption,c.selected_order,c.session_id
            FROM project_captures pc JOIN captures c ON c.id=pc.capture_id
            LEFT JOIN payloads p ON p.hash=c.payload_hash
            WHERE pc.project_id=$project AND NOT EXISTS (
              SELECT 1 FROM content_captures cc JOIN contents ct ON ct.id=cc.content_id
              WHERE cc.capture_id=c.id AND ct.project_id=$project)
            ORDER BY c.captured_at DESC,c.id DESC
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var rows = command.ExecuteReader();
        var result = new List<CaptureRow>();
        while (rows.Read()) result.Add(new CaptureRow(rows.GetInt64(0), rows.GetString(1), rows.GetString(2),
            rows.GetString(3), rows.GetString(4),
            rows.IsDBNull(5) ? null : Path.Combine(_payloadRoot, rows.GetString(5)),
            rows.IsDBNull(6) ? null : rows.GetString(6), rows.IsDBNull(7) ? null : rows.GetInt32(7),
            rows.IsDBNull(8) ? null : rows.GetString(8)));
        return result;
    }

    public List<ProjectCaptureRow> ListProjectCaptures(long projectId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT c.id,c.window_title,c.app_name,c.captured_at,p.relative_path,
              s.title,s.started_at,s.ended_at,
              (SELECT group_concat(ct.title, ' · ') FROM content_captures cc
               JOIN contents ct ON ct.id=cc.content_id
               WHERE cc.capture_id=c.id AND ct.project_id=$project)
            FROM captures c
            LEFT JOIN payloads p ON p.hash=c.payload_hash
            LEFT JOIN sessions s ON s.id=c.session_id
            WHERE EXISTS(SELECT 1 FROM project_captures pc WHERE pc.project_id=$project AND pc.capture_id=c.id)
               OR EXISTS(SELECT 1 FROM content_captures cc JOIN contents ct ON ct.id=cc.content_id
                         WHERE ct.project_id=$project AND cc.capture_id=c.id)
            ORDER BY c.captured_at DESC,c.id DESC
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var rows = command.ExecuteReader();
        var result = new List<ProjectCaptureRow>();
        while (rows.Read())
        {
            DateTime? started = rows.IsDBNull(6) ? null : DateTimeOffset.Parse(rows.GetString(6)).LocalDateTime;
            DateTime? ended = rows.IsDBNull(7) ? null : DateTimeOffset.Parse(rows.GetString(7)).LocalDateTime;
            var sessionTitle = rows.IsDBNull(5) || string.IsNullOrWhiteSpace(rows.GetString(5))
                ? (started is null ? "세션 없음" : $"작업 세션 · {started:MM월 dd일}") : rows.GetString(5);
            var sessionTime = started is null ? "시각 정보 없음" :
                $"{started:yyyy-MM-dd HH:mm} – " + (ended is null ? "기록 중" : $"{ended:HH:mm}");
            result.Add(new ProjectCaptureRow(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
                rows.IsDBNull(4) ? null : Path.Combine(_payloadRoot, rows.GetString(4)),
                sessionTitle, sessionTime, rows.IsDBNull(8) ? null : rows.GetString(8)));
        }
        return result;
    }

    private string? ProjectStoredThumbnail(long projectId)
    {
        using var db = Open();
        var relative = Scalar(db, """
            SELECT p.relative_path FROM project_captures pc
            JOIN captures c ON c.id=pc.capture_id JOIN payloads p ON p.hash=c.payload_hash
            WHERE pc.project_id=$project ORDER BY c.captured_at DESC,c.id DESC LIMIT 1
            """, ("$project", projectId)) as string;
        return relative is null ? null : Path.Combine(_payloadRoot, relative);
    }

    public List<ProjectRelationRow> ListProjectRelations(long captureId)
    {
        var cards = ListProjectCards();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT p.id,EXISTS(SELECT 1 FROM project_captures pc WHERE pc.project_id=p.id AND pc.capture_id=$capture),
              (SELECT COUNT(*) FROM content_captures cc JOIN contents ct ON ct.id=cc.content_id
                WHERE ct.project_id=p.id AND cc.capture_id=$capture)
            FROM projects p ORDER BY p.name COLLATE NOCASE
            """;
        command.Parameters.AddWithValue("$capture", captureId);
        using var rows = command.ExecuteReader();
        var result = new List<ProjectRelationRow>();
        while (rows.Read())
        {
            var card = cards.First(c => c.Id == rows.GetInt64(0));
            result.Add(new ProjectRelationRow(card.Id, card.Name, card.ThumbnailPath, rows.GetInt32(1) != 0, rows.GetInt32(2)));
        }
        return result;
    }

    public List<ContentRelationRow> ListContentRelations(long projectId, long captureId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT ct.id,ct.title,p.relative_path,
              EXISTS(SELECT 1 FROM content_captures x WHERE x.content_id=ct.id AND x.capture_id=$capture),
              ct.publication_id IS NOT NULL
            FROM contents ct
            LEFT JOIN content_captures cc ON cc.content_id=ct.id AND cc.position=(SELECT MIN(position) FROM content_captures WHERE content_id=ct.id)
            LEFT JOIN captures c ON c.id=cc.capture_id
            LEFT JOIN payloads p ON p.hash=c.payload_hash
            WHERE ct.project_id=$project ORDER BY ct.updated_at DESC,ct.id DESC
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$capture", captureId);
        using var rows = command.ExecuteReader();
        var result = new List<ContentRelationRow>();
        while (rows.Read()) result.Add(new ContentRelationRow(rows.GetInt64(0), rows.GetString(1),
            rows.IsDBNull(2) ? null : Path.Combine(_payloadRoot, rows.GetString(2)), rows.GetInt32(3) != 0, rows.GetInt32(4) != 0));
        return result;
    }

    public void SetProjectCapture(long projectId, long captureId, bool stored)
    {
        using var db = Open();
        if (stored)
            Execute(db, "INSERT OR IGNORE INTO project_captures(project_id,capture_id) VALUES($project,$capture)",
                ("$project", projectId), ("$capture", captureId));
        else
            Execute(db, "DELETE FROM project_captures WHERE project_id=$project AND capture_id=$capture",
                ("$project", projectId), ("$capture", captureId));
    }
}
