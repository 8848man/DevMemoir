using System.IO;
using System.Text.Json;
using DevMemoir.App.Capture;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

internal sealed record CaptureRow(long Id, string CapturedAt, string Trigger, string AppName, string WindowTitle,
    string? PayloadPath, string? Caption, int? SelectedOrder, string? SessionId)
{
    public string TimeLabel => DateTimeOffset.Parse(CapturedAt).LocalDateTime.ToString("HH:mm");
    public long? SimilarityGroupId { get; init; }
    public int SimilarityCount { get; init; }
    public int SimilarityPayloadCount { get; init; }
    public string? SimilarityTimeRange { get; init; }
    public bool IsSimilarityRepresentative { get; init; }
    public bool HasSimilarityGroup => SimilarityGroupId is not null;
    public bool IsSimilarityExpanded { get; init; }
    public IReadOnlyList<CaptureRow> SimilarityMembers { get; init; } = [];
}
internal sealed record PublicationRow(long Id, string Title, string? Url, string? Keywords, string PublishedOn, int CaptureCount);
internal sealed record CaptureGapRow(string At, string Reason);
internal sealed record AppSettings(bool ConsentGranted, bool RecordingEnabled, bool Paused, long CleanupStartBytes, long HardCapBytes,
    string[] ExcludedProcesses, string[] ExcludedWindowTitles, int ConsentNoticeVersion = 0, int CleanupCandidateDays = 90,
    bool RepeatAlertEnabled = true, int RepeatAlertCount = 10, double SimilarityThreshold = 0.05,
    bool SessionIndexEnabled = false, bool SessionIndexIncludeProjectNames = true);

internal sealed partial class AppStore
{
    private readonly string _root;
    private readonly string _dbPath;
    private readonly string _payloadRoot;
    private readonly string _tempRoot;
    private readonly string _connectionString;
    public string Root => _root;
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevMemoir");

    public AppStore(string? root = null)
    {
        _root = root ?? DefaultRoot;
        _dbPath = Path.Combine(_root, "devmemoir.db");
        _payloadRoot = Path.Combine(_root, "payloads");
        _tempRoot = Path.Combine(_root, "temp");
        Directory.CreateDirectory(_payloadRoot);
        Directory.CreateDirectory(_tempRoot);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _dbPath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        using var db = Open();
        Execute(db, """
            CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS sessions (id TEXT PRIMARY KEY, started_at TEXT NOT NULL, ended_at TEXT);
            CREATE TABLE IF NOT EXISTS payloads (
              hash TEXT PRIMARY KEY, width INTEGER NOT NULL, height INTEGER NOT NULL,
              relative_path TEXT NOT NULL, bytes INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS payload_fingerprints (
              payload_hash TEXT PRIMARY KEY REFERENCES payloads(hash) ON DELETE CASCADE,
              algo_version INTEGER NOT NULL, grid_w INTEGER NOT NULL, grid_h INTEGER NOT NULL,
              cells BLOB NOT NULL
            );
            CREATE TABLE IF NOT EXISTS captures (
              id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT, captured_at TEXT NOT NULL,
              trigger TEXT NOT NULL, app_name TEXT NOT NULL, window_title TEXT NOT NULL,
              payload_hash TEXT REFERENCES payloads(hash), caption TEXT, selected_order INTEGER,
              status TEXT NOT NULL DEFAULT 'ready',
              FOREIGN KEY (session_id) REFERENCES sessions(id)
            );
            CREATE INDEX IF NOT EXISTS captures_time ON captures(captured_at DESC);
            CREATE TABLE IF NOT EXISTS publications (
              id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL, url TEXT,
              keywords TEXT, published_on TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS publication_captures (
              publication_id INTEGER NOT NULL REFERENCES publications(id) ON DELETE CASCADE,
              capture_id INTEGER NOT NULL REFERENCES captures(id) ON DELETE CASCADE,
              PRIMARY KEY(publication_id,capture_id)
            );
            CREATE TABLE IF NOT EXISTS capture_gaps (
              id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT REFERENCES sessions(id),
              at TEXT NOT NULL, reason TEXT NOT NULL
            );
            PRAGMA user_version=1;
            """);
        InitializeCatalog(db);
        InitializeDevEvents(db);
        InitializeSimilarity(db);
        InitializeRefine(db);
        using (var columns = db.CreateCommand())
        {
            columns.CommandText = "PRAGMA table_info(sessions)";
            using var rows = columns.ExecuteReader();
            var hasTitle = false;
            while (rows.Read()) if (rows.GetString(1) == "title") hasTitle = true;
            if (!hasTitle) Execute(db, "ALTER TABLE sessions ADD COLUMN title TEXT");
        }
        Recover();
        RefreshSessionIndex();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        Execute(db, "PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA busy_timeout=5000;");
        return db;
    }

    private static void Execute(SqliteConnection db, string sql, params (string Name, object? Value)[] values)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection db, string sql, params (string Name, object? Value)[] values)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command.ExecuteScalar();
    }

    public AppSettings Settings
    {
        get
        {
            using var db = Open();
            var json = Scalar(db, "SELECT value FROM settings WHERE key='app'") as string;
            return json is null
                ? new AppSettings(false, false, false, 5L * 1024 * 1024 * 1024, 10L * 1024 * 1024 * 1024, [], [])
                : JsonSerializer.Deserialize<AppSettings>(json) ?? throw new InvalidDataException("Invalid settings");
        }
        set
        {
            if (value.CleanupStartBytes <= 0 || value.HardCapBytes <= value.CleanupStartBytes
                || value.CleanupCandidateDays is < 1 or > 3650
                || value.RepeatAlertCount is < 3 or > 120
                || !double.IsFinite(value.SimilarityThreshold) || value.SimilarityThreshold is < 0 or > 1)
                throw new ArgumentOutOfRangeException(nameof(value), "0 < cleanup start < hard cap is required");
            AppSettings? old;
            try { old = Settings; }
            catch (Exception ex) when (ex is JsonException or InvalidDataException) { old = null; }
            using (var db = Open())
                Execute(db, "INSERT INTO settings(key,value) VALUES('app',$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                    ("$value", JsonSerializer.Serialize(value)));
            if (old is null || old.SessionIndexEnabled != value.SessionIndexEnabled
                || old.SessionIndexIncludeProjectNames != value.SessionIndexIncludeProjectNames)
                RefreshSessionIndex();
        }
    }

    public string StartSession()
    {
        var id = Guid.NewGuid().ToString("N");
        using var db = Open();
        Execute(db, "INSERT INTO sessions(id,started_at) VALUES($id,$at)",
            ("$id", id), ("$at", DateTimeOffset.UtcNow.ToString("O")));
        return id;
    }

    public void EndSession(string id)
    {
        using var db = Open();
        Execute(db, "UPDATE sessions SET ended_at=$at WHERE id=$id AND ended_at IS NULL",
            ("$id", id), ("$at", DateTimeOffset.UtcNow.ToString("O")));
        RefreshSessionIndex();
    }

    public void RecordGap(string? sessionId, string reason)
    {
        using var db = Open();
        Execute(db, "INSERT INTO capture_gaps(session_id,at,reason) VALUES($session,$at,$reason)",
            ("$session", sessionId), ("$at", DateTimeOffset.UtcNow.ToString("O")), ("$reason", reason));
    }

    public CaptureGapRow? LatestGap()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT at,reason FROM capture_gaps ORDER BY id DESC LIMIT 1";
        using var rows = command.ExecuteReader();
        return rows.Read() ? new CaptureGapRow(rows.GetString(0), rows.GetString(1)) : null;
    }

    public (long Id, bool NewPayload) SaveCapture(string sessionId, WindowInfo window, string trigger, byte[] png,
        PixelAnalysis? preparedIdentity = null)
    {
        var analysis = preparedIdentity ?? WgcCapture.PixelIdentity(png);
        var (pixelHash, width, height) = (analysis.PixelHash, analysis.Width, analysis.Height);
        var key = $"{width}x{height}-{pixelHash}";
        var relative = Path.Combine(key[..2], key + ".png");
        var final = Path.Combine(_payloadRoot, relative);
        using var db = Open();
        var newPayload = Scalar(db, "SELECT 1 FROM payloads WHERE hash=$hash", ("$hash", key)) is null;
        if (newPayload)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(final)!);
            var temporary = Path.Combine(_tempRoot, Guid.NewGuid().ToString("N") + ".part");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(png);
                    file.Flush(flushToDisk: true);
                }
                File.Move(temporary, final, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        using var transaction = db.BeginTransaction();
        try
        {
            if (newPayload)
            {
                using var payload = db.CreateCommand();
                payload.Transaction = transaction;
                payload.CommandText = "INSERT OR IGNORE INTO payloads(hash,width,height,relative_path,bytes) VALUES($hash,$width,$height,$path,$bytes)";
                payload.Parameters.AddWithValue("$hash", key);
                payload.Parameters.AddWithValue("$width", width);
                payload.Parameters.AddWithValue("$height", height);
                payload.Parameters.AddWithValue("$path", relative);
                payload.Parameters.AddWithValue("$bytes", png.Length);
                payload.ExecuteNonQuery();
            }
            using (var fingerprint = db.CreateCommand())
            {
                fingerprint.Transaction = transaction;
                fingerprint.CommandText = """
                    INSERT OR IGNORE INTO payload_fingerprints(payload_hash,algo_version,grid_w,grid_h,cells)
                    VALUES($hash,$version,$width,$height,$cells)
                    """;
                fingerprint.Parameters.AddWithValue("$hash", key);
                fingerprint.Parameters.AddWithValue("$version", PayloadFingerprint.AlgorithmVersion);
                fingerprint.Parameters.AddWithValue("$width", analysis.GridWidth);
                fingerprint.Parameters.AddWithValue("$height", analysis.GridHeight);
                fingerprint.Parameters.AddWithValue("$cells", analysis.Cells);
                fingerprint.ExecuteNonQuery();
            }
            using var capture = db.CreateCommand();
            capture.Transaction = transaction;
            capture.CommandText = """
                INSERT INTO captures(session_id,captured_at,trigger,app_name,window_title,payload_hash)
                VALUES($session,$at,$trigger,$app,$title,$hash);
                SELECT last_insert_rowid();
                """;
            capture.Parameters.AddWithValue("$session", sessionId);
            capture.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            capture.Parameters.AddWithValue("$trigger", trigger);
            capture.Parameters.AddWithValue("$app", window.ProcessName);
            capture.Parameters.AddWithValue("$title", window.Title);
            capture.Parameters.AddWithValue("$hash", key);
            var id = (long)capture.ExecuteScalar()!;
            transaction.Commit();
            try { UpdateSimilarity(id); }
            catch (Exception) { /* Derived groups are repaired by the restartable backfill. */ }
            return (id, newPayload);
        }
        catch
        {
            transaction.Rollback();
            if (newPayload && File.Exists(final)) File.Delete(final);
            throw;
        }
    }

    // Each payload is its own restartable unit. Cancellation leaves completed rows intact.
    public (int Completed, int Total) BackfillFingerprints(CancellationToken cancellationToken,
        IProgress<(int Completed, int Total)>? progress = null)
    {
        var pending = new List<(string Hash, int Width, int Height, string Path)>();
        using (var db = Open())
        using (var query = db.CreateCommand())
        {
            query.CommandText = """
                SELECT p.hash,p.width,p.height,p.relative_path FROM payloads p
                LEFT JOIN payload_fingerprints f ON f.payload_hash=p.hash
                WHERE f.payload_hash IS NULL OR f.algo_version<>$version ORDER BY p.hash
                """;
            query.Parameters.AddWithValue("$version", PayloadFingerprint.AlgorithmVersion);
            using var rows = query.ExecuteReader();
            while (rows.Read()) pending.Add((rows.GetString(0), rows.GetInt32(1), rows.GetInt32(2), rows.GetString(3)));
        }
        var completed = 0;
        var processed = 0;
        foreach (var item in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(_payloadRoot, item.Path);
            try
            {
                var analysis = WgcCapture.PixelIdentity(File.ReadAllBytes(path));
                if ($"{analysis.Width}x{analysis.Height}-{analysis.PixelHash}" != item.Hash
                    || analysis.Width != item.Width || analysis.Height != item.Height)
                    throw new InvalidDataException("Payload identity does not match the stored row.");
                using var db = Open();
                Execute(db, """
                    INSERT INTO payload_fingerprints(payload_hash,algo_version,grid_w,grid_h,cells)
                    VALUES($hash,$version,$width,$height,$cells)
                    ON CONFLICT(payload_hash) DO UPDATE SET algo_version=excluded.algo_version,
                    grid_w=excluded.grid_w,grid_h=excluded.grid_h,cells=excluded.cells
                    """, ("$hash", item.Hash), ("$version", PayloadFingerprint.AlgorithmVersion),
                    ("$width", analysis.GridWidth), ("$height", analysis.GridHeight), ("$cells", analysis.Cells));
                completed++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException)
            {
                // A missing or damaged local image remains without a fingerprint.
            }
            processed++;
            progress?.Report((processed, pending.Count));
        }
        return (completed, pending.Count);
    }

    public List<CaptureRow> ListCaptures() => QueryCaptures(false);

    public List<CaptureRow> ListSelectedCaptures() => QueryCaptures(true);

    public List<CaptureRow> ListCapturesForSession(string sessionId) => QueryCaptures(false, sessionId);

    public List<CaptureRow> ListCapturesForSessionPage(string sessionId, int limit, int offset)
    {
        if (limit <= 0 || offset < 0) throw new ArgumentOutOfRangeException(nameof(limit));
        return QueryCaptures(false, sessionId, limit, offset);
    }

    public int CountCapturesForSession(string sessionId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM captures WHERE session_id=$session";
        command.Parameters.AddWithValue("$session", sessionId);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private List<CaptureRow> QueryCaptures(bool selectedOnly, string? sessionId = null, int? limit = null, int offset = 0)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT c.id,c.captured_at,c.trigger,c.app_name,c.window_title,
              p.relative_path,c.caption,c.selected_order,c.session_id
            FROM captures c LEFT JOIN payloads p ON p.hash=c.payload_hash
            """ + (selectedOnly
                ? " WHERE c.selected_order IS NOT NULL ORDER BY c.selected_order"
                : sessionId is not null
                    ? " WHERE c.session_id=$session ORDER BY c.captured_at DESC, c.id DESC" +
                      (limit is null ? "" : " LIMIT $limit OFFSET $offset")
                    : " ORDER BY c.captured_at DESC, c.id DESC LIMIT 1000");
        if (sessionId is not null) command.Parameters.AddWithValue("$session", sessionId);
        if (limit is not null)
        {
            command.Parameters.AddWithValue("$limit", limit.Value);
            command.Parameters.AddWithValue("$offset", offset);
        }
        return ReadCaptureRows(command);
    }

    /// <summary>
    /// Reads rows shaped as: id, captured_at, trigger, app_name, window_title,
    /// payload relative_path, caption, order, session_id.
    /// </summary>
    private List<CaptureRow> ReadCaptureRows(SqliteCommand command)
    {
        using var rows = command.ExecuteReader();
        var result = new List<CaptureRow>();
        while (rows.Read())
            result.Add(new CaptureRow(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
                rows.GetString(4), rows.IsDBNull(5) ? null : Path.Combine(_payloadRoot, rows.GetString(5)),
                rows.IsDBNull(6) ? null : rows.GetString(6), rows.IsDBNull(7) ? null : rows.GetInt32(7),
                rows.IsDBNull(8) ? null : rows.GetString(8)));
        return result;
    }

    public void SetCaption(long captureId, string caption)
    {
        using var db = Open();
        Execute(db, "UPDATE captures SET caption=$caption WHERE id=$id", ("$caption", caption), ("$id", captureId));
    }

    public void Select(long captureId, bool selected)
    {
        using var db = Open();
        var order = selected ? Convert.ToInt32(Scalar(db, "SELECT COALESCE(MAX(selected_order),0)+1 FROM captures")) : (object)DBNull.Value;
        Execute(db, "UPDATE captures SET selected_order=$order WHERE id=$id", ("$order", order), ("$id", captureId));
    }

    public void DeleteCapture(long captureId)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var hash = Scalar(db, "SELECT payload_hash FROM captures WHERE id=$id", ("$id", captureId)) as string;
        UnlinkEvidence(db, tx, "capture", captureId.ToString(), "연결된 장면이 삭제됨");
        using (var remove = db.CreateCommand())
        {
            remove.Transaction = tx;
            remove.CommandText = "DELETE FROM captures WHERE id=$id";
            remove.Parameters.AddWithValue("$id", captureId);
            remove.ExecuteNonQuery();
        }
        tx.Commit();
        RepairSimilarityAfterDeletion();
        if (hash is not null) DeleteUnreferencedPayload(db, hash);
        RefreshSessionIndex();
    }

    public int DeleteSession(string sessionId)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var countCommand = db.CreateCommand();
        countCommand.Transaction = tx;
        countCommand.CommandText = "SELECT COUNT(*) FROM captures WHERE session_id=$session";
        countCommand.Parameters.AddWithValue("$session", sessionId);
        var count = Convert.ToInt32(countCommand.ExecuteScalar());

        var payloads = new Dictionary<string, string>();
        using (var query = db.CreateCommand())
        {
            query.Transaction = tx;
            query.CommandText = """
                SELECT DISTINCT p.hash,p.relative_path FROM captures c
                JOIN payloads p ON p.hash=c.payload_hash WHERE c.session_id=$session
                """;
            query.Parameters.AddWithValue("$session", sessionId);
            using var rows = query.ExecuteReader();
            while (rows.Read()) payloads[rows.GetString(0)] = rows.GetString(1);
        }
        using (var remove = db.CreateCommand())
        {
            remove.Transaction = tx;
            remove.CommandText = """
                DELETE FROM dev_events WHERE session_id=$session;
                DELETE FROM captures WHERE session_id=$session;
                DELETE FROM capture_gaps WHERE session_id=$session;
                DELETE FROM sessions WHERE id=$session;
                """;
            remove.Parameters.AddWithValue("$session", sessionId);
            UnlinkSessionEvidence(db, tx, sessionId);
            remove.ExecuteNonQuery();
        }
        var filesToDelete = new List<string>();
        foreach (var (hash, relative) in payloads)
        {
            using var remaining = db.CreateCommand();
            remaining.Transaction = tx;
            remaining.CommandText = "SELECT 1 FROM captures WHERE payload_hash=$hash LIMIT 1";
            remaining.Parameters.AddWithValue("$hash", hash);
            if (remaining.ExecuteScalar() is not null) continue;
            using var removePayload = db.CreateCommand();
            removePayload.Transaction = tx;
            removePayload.CommandText = "DELETE FROM payloads WHERE hash=$hash";
            removePayload.Parameters.AddWithValue("$hash", hash);
            removePayload.ExecuteNonQuery();
            filesToDelete.Add(Path.Combine(_payloadRoot, relative));
        }
        tx.Commit();
        foreach (var file in filesToDelete)
        {
            try { File.Delete(file); }
            catch (IOException) { /* Recovery removes this orphan file on next launch. */ }
        }
        RefreshSessionIndex();
        return count;
    }

    public void AddPublication(string title, string? url, string? keywords, DateOnly publishedOn, IReadOnlyList<long> captures)
    {
        if (string.IsNullOrWhiteSpace(title) || captures.Count == 0) throw new ArgumentException("Title and captures are required");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var pub = db.CreateCommand();
        pub.Transaction = tx;
        pub.CommandText = "INSERT INTO publications(title,url,keywords,published_on) VALUES($title,$url,$keywords,$date); SELECT last_insert_rowid();";
        pub.Parameters.AddWithValue("$title", title.Trim());
        pub.Parameters.AddWithValue("$url", (object?)url?.Trim() ?? DBNull.Value);
        pub.Parameters.AddWithValue("$keywords", (object?)keywords?.Trim() ?? DBNull.Value);
        pub.Parameters.AddWithValue("$date", publishedOn.ToString("yyyy-MM-dd"));
        var id = (long)pub.ExecuteScalar()!;
        foreach (var captureId in captures)
        {
            using var link = db.CreateCommand();
            link.Transaction = tx;
            link.CommandText = "INSERT INTO publication_captures(publication_id,capture_id) VALUES($pub,$capture); UPDATE captures SET selected_order=NULL WHERE id=$capture";
            link.Parameters.AddWithValue("$pub", id);
            link.Parameters.AddWithValue("$capture", captureId);
            link.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public List<PublicationRow> ListPublications()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT p.id,p.title,p.url,p.keywords,p.published_on,COUNT(pc.capture_id)
            FROM publications p LEFT JOIN publication_captures pc ON pc.publication_id=p.id
            GROUP BY p.id ORDER BY p.published_on DESC
            """;
        using var rows = command.ExecuteReader();
        var result = new List<PublicationRow>();
        while (rows.Read()) result.Add(new PublicationRow(rows.GetInt64(0), rows.GetString(1),
            rows.IsDBNull(2) ? null : rows.GetString(2), rows.IsDBNull(3) ? null : rows.GetString(3),
            rows.GetString(4), rows.GetInt32(5)));
        return result;
    }

    public long UsedBytes()
    {
        long sum = 0;
        foreach (var path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            if (!path.EndsWith("-shm", StringComparison.OrdinalIgnoreCase))
                sum += new FileInfo(path).Length;
        return sum;
    }

    public int CleanupExpired(long threshold)
    {
        if (UsedBytes() <= threshold) return 0;
        using var db = Open();
        using var query = db.CreateCommand();
        query.CommandText = """
            SELECT p.hash,p.relative_path,MAX(pub.published_on)
            FROM payloads p JOIN captures c ON c.payload_hash=p.hash
            LEFT JOIN publication_captures pc ON pc.capture_id=c.id
            LEFT JOIN publications pub ON pub.id=pc.publication_id
            GROUP BY p.hash
            HAVING SUM(CASE WHEN pub.id IS NULL OR c.selected_order IS NOT NULL
              OR (EXISTS (SELECT 1 FROM project_captures pc2 WHERE pc2.capture_id=c.id)
                AND NOT EXISTS (SELECT 1 FROM content_captures cc2 JOIN contents ct2 ON ct2.id=cc2.content_id
                  WHERE cc2.capture_id=c.id AND ct2.publication_id IS NOT NULL))
              OR EXISTS (SELECT 1 FROM content_captures cc JOIN contents ct ON ct.id=cc.content_id
                WHERE cc.capture_id=c.id AND ct.publication_id IS NULL)
              THEN 1 ELSE 0 END)=0
            ORDER BY MAX(pub.published_on) ASC
            """;
        var candidates = new List<(string Hash, string Path, string LastDate)>();
        using (var rows = query.ExecuteReader())
            while (rows.Read()) candidates.Add((rows.GetString(0), rows.GetString(1), rows.GetString(2)));
        var removed = 0;
        foreach (var candidate in candidates)
        {
            if (UsedBytes() <= threshold) break;
            var published = DateOnly.Parse(candidate.LastDate);
            if (published.AddMonths(1) > DateOnly.FromDateTime(DateTime.Today)) continue;
            using var tx = db.BeginTransaction();
            using (var command = db.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = "UPDATE captures SET payload_hash=NULL,status='expired' WHERE payload_hash=$hash; DELETE FROM payloads WHERE hash=$hash";
                command.Parameters.AddWithValue("$hash", candidate.Hash);
                command.ExecuteNonQuery();
            }
            tx.Commit();
            var file = Path.Combine(_payloadRoot, candidate.Path);
            if (File.Exists(file)) File.Delete(file);
            removed++;
        }
        RefreshSessionIndex();
        return removed;
    }

    private void DeleteUnreferencedPayload(SqliteConnection db, string hash)
    {
        if (Scalar(db, "SELECT 1 FROM captures WHERE payload_hash=$hash LIMIT 1", ("$hash", hash)) is not null) return;
        var relative = Scalar(db, "SELECT relative_path FROM payloads WHERE hash=$hash", ("$hash", hash)) as string;
        Execute(db, "DELETE FROM payloads WHERE hash=$hash", ("$hash", hash));
        if (relative is not null)
        {
            var path = Path.Combine(_payloadRoot, relative);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private void Recover()
    {
        foreach (var file in Directory.EnumerateFiles(_tempRoot)) File.Delete(file);
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT hash,relative_path FROM payloads";
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        using (var rows = command.ExecuteReader())
            while (rows.Read())
            {
                var relative = rows.GetString(1);
                var full = Path.Combine(_payloadRoot, relative);
                known.Add(Path.GetFullPath(full));
                if (!File.Exists(full)) missing.Add(rows.GetString(0));
            }
        foreach (var hash in missing)
        {
            Execute(db, "UPDATE captures SET payload_hash=NULL,status='missing_payload' WHERE payload_hash=$hash", ("$hash", hash));
            Execute(db, "DELETE FROM payloads WHERE hash=$hash", ("$hash", hash));
        }
        foreach (var file in Directory.EnumerateFiles(_payloadRoot, "*.png", SearchOption.AllDirectories))
            if (!known.Contains(Path.GetFullPath(file))) File.Delete(file);
    }
}
