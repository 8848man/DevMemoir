using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

internal sealed record RefineStep(string Command, int CommandVersion = 1, string? Mode = null, int Count = 10,
    int MinCount = 2, int MaxGroups = 12, bool KeepLastIdle = false,
    bool IncludeSuggested = false, string? RoleOrder = null);
internal sealed record RefineRequest(string InputKind, string InputRef, IReadOnlyList<long> CaptureIds,
    long ProjectId, string Title, RefineStep? Omit, RefineStep? Group, string? RerunOf = null);
internal sealed record RefineScene(long Id, string CapturedAt, string Trigger, string App, string Window,
    string? PayloadPath, string? Caption, string? Session, string? Hash, long? SimilarityGroup,
    long? Representative, bool GapBefore);
internal sealed record RefinePreviewScene(RefineScene Scene, bool Kept, string Reason);
internal sealed record RefinePart(string Label, IReadOnlyList<RefineScene> Scenes);
internal sealed record RefinePreview(IReadOnlyList<RefinePreviewScene> Scenes, IReadOnlyList<RefinePart> Parts,
    IReadOnlyList<string> Notices)
{
    public int RemovedCount => Scenes.Count(x => !x.Kept);
    public int KeptCount => Parts.Sum(x => x.Scenes.Count);
}
internal sealed record RefineHistory(string RunId, string Steps, string CreatedAt, string InputKind,
    string InputRef, IReadOnlyList<long> InputCaptureIds, string? RerunOf, int MissingCount, bool Edited);

internal sealed partial class AppStore
{
    private static void InitializeRefine(SqliteConnection db) => Execute(db, """
        CREATE TABLE IF NOT EXISTS refine_runs (
          id TEXT PRIMARY KEY, created_at TEXT NOT NULL,
          input_kind TEXT NOT NULL, input_ref TEXT NOT NULL,
          input_capture_ids TEXT NOT NULL, steps TEXT NOT NULL,
          similarity_algo_version INTEGER, similarity_threshold REAL,
          rerun_of TEXT REFERENCES refine_runs(id) ON DELETE SET NULL);
        CREATE TABLE IF NOT EXISTS refine_run_contents (
          run_id TEXT NOT NULL REFERENCES refine_runs(id) ON DELETE CASCADE,
          content_id INTEGER NOT NULL UNIQUE REFERENCES contents(id) ON DELETE CASCADE,
          part_label TEXT, PRIMARY KEY(run_id,content_id));
        CREATE INDEX IF NOT EXISTS refine_run_contents_run ON refine_run_contents(run_id);
        CREATE TRIGGER IF NOT EXISTS refine_run_content_removed AFTER DELETE ON refine_run_contents
        BEGIN
          DELETE FROM refine_runs WHERE id=OLD.run_id
            AND NOT EXISTS(SELECT 1 FROM refine_run_contents WHERE run_id=OLD.run_id);
        END;
        """);

    public RefineHistory? RefineHistoryForContent(long contentId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT r.id,r.steps,r.created_at,r.input_kind,r.input_ref,r.input_capture_ids,r.rerun_of,
                   (SELECT COUNT(*) FROM json_each(r.input_capture_ids) j
                    WHERE NOT EXISTS(SELECT 1 FROM captures c WHERE c.id=j.value)),
                   ct.updated_at>r.created_at
            FROM refine_run_contents rc JOIN refine_runs r ON r.id=rc.run_id
            JOIN contents ct ON ct.id=rc.content_id WHERE rc.content_id=$id
            """;
        command.Parameters.AddWithValue("$id", contentId);
        using var row = command.ExecuteReader();
        return row.Read() ? new RefineHistory(row.GetString(0), row.GetString(1), row.GetString(2),
            row.GetString(3), JsonSerializer.Deserialize<string>(row.GetString(4)) ?? "",
            JsonSerializer.Deserialize<List<long>>(row.GetString(5)) ?? [],
            row.IsDBNull(6) ? null : row.GetString(6), row.GetInt32(7), row.GetInt32(8) != 0) : null;
    }

    public IReadOnlyList<long> RefineInputIds(string kind, string reference)
    {
        return kind switch
        {
            "session" => ListCapturesForSession(reference).Select(x => x.Id).ToList(),
            "content" when long.TryParse(reference, out var id) => ListContentCaptures(id).Select(x => x.Id).ToList(),
            "dev_event" => ListDevEvidence(reference).Where(x => x.Kind == "capture" && (x.State is "confirmed" or "suggested")
                && long.TryParse(x.Id, out _)).Select(x => long.Parse(x.Id)).Distinct().ToList(),
            _ => throw new ArgumentException("지원하지 않는 입력입니다.")
        };
    }

    public RefinePreview PreviewRefine(RefineRequest request)
    {
        ValidateRefine(request);
        using var db = Open();
        if (Scalar(db, "SELECT 1 FROM projects WHERE id=$id", ("$id", request.ProjectId)) is null)
            throw new ArgumentException("프로젝트를 선택해 주세요.");
        var orderedIds = request.CaptureIds.Distinct().ToArray();
        if (orderedIds.Length == 0) return new RefinePreview([], [], ["입력 장면이 없습니다."]);
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT c.id,c.captured_at,c.trigger,c.app_name,c.window_title,p.relative_path,
                   COALESCE(cc.caption,c.caption),c.session_id,c.payload_hash,
                   sm.group_id,sg.representative_capture_id,0
            FROM captures c JOIN json_each($ids) input ON input.value=c.id
            LEFT JOIN payloads p ON p.hash=c.payload_hash
            LEFT JOIN similarity_members sm ON sm.capture_id=c.id
            LEFT JOIN similarity_groups sg ON sg.id=sm.group_id
            LEFT JOIN content_captures cc ON cc.capture_id=c.id AND cc.content_id=$content
            ORDER BY c.captured_at,c.id
            """;
        command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(orderedIds));
        command.Parameters.AddWithValue("$content", request.InputKind == "content" && long.TryParse(request.InputRef, out var contentId) ? contentId : -1);
        var scenes = new List<RefineScene>();
        using (var rows = command.ExecuteReader())
            while (rows.Read())
                scenes.Add(new RefineScene(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
                    rows.GetString(4), rows.IsDBNull(5) ? null : Path.Combine(_payloadRoot, rows.GetString(5)),
                    rows.IsDBNull(6) ? null : rows.GetString(6), rows.IsDBNull(7) ? null : rows.GetString(7),
                    rows.IsDBNull(8) ? null : rows.GetString(8), rows.IsDBNull(9) ? null : rows.GetInt64(9),
                    rows.IsDBNull(10) ? null : rows.GetInt64(10), rows.GetInt32(11) != 0));
        // The window function above cannot see captures outside the input. Query gaps between input neighbors explicitly.
        for (var i = 1; i < scenes.Count; i++)
        {
            if (scenes[i].Session != scenes[i - 1].Session) continue;
            var gap = Scalar(db, "SELECT 1 FROM capture_gaps WHERE session_id=$session AND at>$from AND at<=$to LIMIT 1",
                ("$session", scenes[i].Session), ("$from", scenes[i - 1].CapturedAt), ("$to", scenes[i].CapturedAt)) is not null;
            if (gap) scenes[i] = scenes[i] with { GapBefore = true };
        }
        var notices = new List<string>();
        var available = scenes.Where(x => x.PayloadPath is not null && File.Exists(x.PayloadPath)).ToList();
        if (available.Count != scenes.Count) notices.Add($"이미지 없는 장면 {scenes.Count - available.Count}개 제외");
        var omitted = request.Omit is null ? available : ApplyOmit(available, request.Omit, notices);
        var parts = request.Group?.Command == "event-flow"
            ? ApplyEventFlow(db, request, omitted, notices)
            : request.Group is null ? new List<RefinePart> { new("", omitted) } : ApplyGroup(omitted, request.Group, notices);
        parts.RemoveAll(x => x.Scenes.Count == 0);
        var omitKept = omitted.Select(x => x.Id).ToHashSet();
        var kept = parts.SelectMany(x => x.Scenes).Select(x => x.Id).ToHashSet();
        var resultScenes = parts.SelectMany(x => x.Scenes).ToDictionary(x => x.Id);
        var previewScenes = scenes.Select(x => new RefinePreviewScene(resultScenes.GetValueOrDefault(x.Id) ?? x, kept.Contains(x.Id),
            x.PayloadPath is null || !File.Exists(x.PayloadPath) ? "이미지 없음" : kept.Contains(x.Id) ? "남김"
            : !omitKept.Contains(x.Id) ? request.Omit?.Command switch
            { "representative" => "반복 묶음", "idle" => "기다린 화면", "app-change" => "같은 앱 구간", _ => "생략" }
            : request.Group?.Command == "event-flow" ? "확정된 사건 링크 없음" : "N장 구간에서 다른 장면 선택" )).ToList();
        if (request.Group?.Command == "event-flow" && parts.Count > 0)
            previewScenes = previewScenes.OrderBy(x => kept.Contains(x.Scene.Id)
                ? parts[0].Scenes.ToList().FindIndex(s => s.Id == x.Scene.Id) : int.MaxValue).ToList();
        return new RefinePreview(previewScenes, parts, notices);
    }

    private static void ValidateRefine(RefineRequest request)
    {
        if (request.InputKind is not ("session" or "selection" or "content" or "dev_event") || string.IsNullOrWhiteSpace(request.Title)
            || request.ProjectId <= 0 || (request.Omit is null && request.Group is null))
            throw new ArgumentException("정제 입력·프로젝트·제목·명령을 확인해 주세요.");
        if (request.Omit is { Command: not ("representative" or "idle" or "app-change") }
            || request.Group is { Command: not ("reduce" or "split-screen" or "event-flow") }
            || request.Omit is { CommandVersion: not 1 } || request.Group is { CommandVersion: not 1 })
            throw new ArgumentException("허용되지 않은 정제 명령입니다.");
        if (request.Group is { Command: "reduce" } reduce && (reduce.Count is < 1 or > 200 || reduce.Mode is not (null or "count" or "time")))
            throw new ArgumentOutOfRangeException(nameof(request));
        if (request.Group is { Command: "split-screen" } split &&
            (split.MinCount is < 1 or > 20 || split.MaxGroups is < 1 or > 100 || split.Mode is not (null or "window" or "app")))
            throw new ArgumentOutOfRangeException(nameof(request));
        if (request.Omit is { Command: "app-change" } app && app.Mode is not (null or "first" or "last" or "both"))
            throw new ArgumentException("앱 구간 값을 확인해 주세요.");
        if (request.Omit is { Command: "representative" } representative && representative.Mode is not (null or "representative" or "first" or "last"))
            throw new ArgumentException("대표 장면 값을 확인해 주세요.");
        if (request.Group is { Command: "event-flow" } flow)
        {
            if (request.InputKind != "dev_event") throw new ArgumentException("사건 흐름은 사건 입력에서만 실행할 수 있습니다.");
            ParseRoleOrder(flow.RoleOrder);
        }
    }

    private static readonly string[] DefaultRoleOrder = ["context", "repro", "error", "before", "attempt", "after", "verification"];

    private static string[] ParseRoleOrder(string? value)
    {
        var roles = value is null ? DefaultRoleOrder : value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (roles.Length != DefaultRoleOrder.Length || roles.Distinct(StringComparer.Ordinal).Count() != roles.Length
            || roles.Any(role => !DefaultRoleOrder.Contains(role, StringComparer.Ordinal)))
            throw new ArgumentException("역할 순서에는 일곱 역할을 한 번씩 쉼표로 구분해 입력해 주세요.");
        return roles;
    }

    private static List<RefinePart> ApplyEventFlow(SqliteConnection db, RefineRequest request,
        List<RefineScene> input, List<string> notices)
    {
        var step = request.Group!;
        var roles = ParseRoleOrder(step.RoleOrder);
        var scenes = input.ToDictionary(x => x.Id);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT l.evidence_id,l.role,l.link_state,n.body,n.assertion,n.author
            FROM dev_event_evidence l LEFT JOIN dev_event_entries n ON n.id=l.entry_id AND n.event_id=l.event_id
            WHERE l.event_id=$event AND l.evidence_kind='capture'
              AND (l.link_state='confirmed' OR ($suggested=1 AND l.link_state='suggested'))
            """;
        cmd.Parameters.AddWithValue("$event", request.InputRef);
        cmd.Parameters.AddWithValue("$suggested", step.IncludeSuggested ? 1 : 0);
        var links = new List<(long Id, string Role, bool Suggested, string? Body, string? Assertion, string? Author)>();
        using (var rows = cmd.ExecuteReader())
            while (rows.Read())
                if (long.TryParse(rows.GetString(0), out var id) && scenes.ContainsKey(id))
                    links.Add((id, rows.GetString(1), rows.GetString(2) == "suggested",
                        rows.IsDBNull(3) ? null : rows.GetString(3), rows.IsDBNull(4) ? null : rows.GetString(4),
                        rows.IsDBNull(5) ? null : rows.GetString(5)));
        var selected = links.OrderBy(x => Array.IndexOf(roles, x.Role)).ThenBy(x => scenes[x.Id].CapturedAt)
            .ThenBy(x => x.Id).ThenBy(x => x.Suggested).GroupBy(x => x.Id).Select(x => x.First()).ToList();
        if (!step.IncludeSuggested && links.Count == 0) notices.Add("확정된 사건 장면 링크가 없습니다.");
        return [new("", selected.Select(x =>
        {
            var prefix = x.Body is null ? "" : (x.Assertion == "hypothesis" ? "가설: " : "")
                + (x.Author is not null && x.Author != "user" ? "에이전트: " : "");
            var caption = $"[{x.Role}]" + (x.Body is null ? "" : $" {prefix}{x.Body}")
                + (x.Suggested ? " (미확정)" : "");
            return scenes[x.Id] with { Caption = caption };
        }).ToList())];
    }

    private static List<RefineScene> ApplyOmit(List<RefineScene> input, RefineStep step, List<string> notices)
    {
        if (step.Command == "representative")
        {
            var chosen = input.Where(x => x.SimilarityGroup is not null).GroupBy(x => x.SimilarityGroup!.Value)
                .ToDictionary(g => g.Key, g => step.Mode switch
                {
                    "first" => g.First().Id, "last" => g.Last().Id,
                    _ => g.FirstOrDefault(x => x.Id == g.First().Representative)?.Id ?? g.Last().Id
                });
            return input.Where(x => x.SimilarityGroup is null || chosen[x.SimilarityGroup.Value] == x.Id).ToList();
        }
        if (step.Command == "app-change")
        {
            var result = new List<RefineScene>();
            for (var start = 0; start < input.Count;)
            {
                var end = start + 1;
                while (end < input.Count && input[end].Session == input[end - 1].Session && !input[end].GapBefore
                    && StringComparer.Ordinal.Equals(input[end].App, input[start].App)) end++;
                if (step.Mode is null or "first" or "both") result.Add(input[start]);
                if ((step.Mode is "last" or "both") && (end - 1 != start || step.Mode == "last")) result.Add(input[end - 1]);
                start = end;
            }
            return result;
        }
        var kept = new List<RefineScene>();
        RefineScene? pendingLast = null;
        if (input.Any(x => x.SimilarityGroup is null)) notices.Add("유사 묶음이 없는 장면은 같은 원본만 비교합니다.");
        foreach (var scene in input)
        {
            var previous = kept.LastOrDefault();
            var same = previous is not null && previous.Session == scene.Session && !scene.GapBefore
                && (previous.Hash is not null && previous.Hash == scene.Hash
                    || previous.SimilarityGroup is not null && previous.SimilarityGroup == scene.SimilarityGroup);
            if (scene.Trigger == "유휴 확인" && same)
            {
                pendingLast = scene;
                continue;
            }
            if (step.KeepLastIdle && pendingLast is not null) kept.Add(pendingLast);
            pendingLast = null;
            kept.Add(scene);
        }
        if (step.KeepLastIdle && pendingLast is not null) kept.Add(pendingLast);
        return kept;
    }

    private static List<RefinePart> ApplyGroup(List<RefineScene> input, RefineStep step, List<string> notices)
    {
        if (step.Command == "reduce")
        {
            if (input.Count <= step.Count) { notices.Add("입력 장수가 N 이하라 그대로 남겼습니다."); return [new("", input)]; }
            var buckets = new List<List<RefineScene>>();
            if (step.Mode == "time")
            {
                var first = DateTimeOffset.Parse(input[0].CapturedAt).UtcTicks;
                var last = DateTimeOffset.Parse(input[^1].CapturedAt).UtcTicks;
                for (var i = 0; i < step.Count; i++) buckets.Add([]);
                foreach (var scene in input)
                {
                    var position = last == first ? 0 : (int)Math.Min(step.Count - 1,
                        (DateTimeOffset.Parse(scene.CapturedAt).UtcTicks - first) * (double)step.Count / (last - first));
                    buckets[position].Add(scene);
                }
            }
            else
            {
                var offset = 0;
                for (var i = 0; i < step.Count; i++)
                {
                    var size = input.Count / step.Count + (i < input.Count % step.Count ? 1 : 0);
                    buckets.Add(input.GetRange(offset, size));
                    offset += size;
                }
            }
            var result = new List<RefineScene>();
            var firstNonEmpty = buckets.FindIndex(x => x.Count > 0);
            var lastNonEmpty = buckets.FindLastIndex(x => x.Count > 0);
            if (firstNonEmpty == lastNonEmpty && step.Count >= 2)
            {
                notices.Add("같은 시간 구간에 모든 장면이 있어 첫·마지막 장만 남겼습니다.");
                return [new("", new[] { input[0], input[^1] })];
            }
            for (var i = 0; i < buckets.Count; i++)
            {
                if (buckets[i].Count == 0) continue;
                result.Add(i == firstNonEmpty ? input[0] : i == lastNonEmpty ? input[^1] :
                    buckets[i].OrderBy(x => TriggerRank(x.Trigger)).ThenByDescending(x => x.CapturedAt)
                        .ThenByDescending(x => x.Id).First());
            }
            if (result.Count < step.Count) notices.Add($"빈 시간 구간 때문에 {result.Count}장만 남겼습니다.");
            return [new("", result)];
        }
        var groups = input.GroupBy(x => step.Mode == "app" ? x.App : x.App + "\u001f" + x.Window)
            .Select(g => new { Key = g.Key, Label = step.Mode == "app" ? g.First().App : g.First().App + " — " + g.First().Window,
                Scenes = g.ToList(), First = input.FindIndex(x => x.Id == g.First().Id) }).ToList();
        var keep = groups.Where(x => x.Scenes.Count >= step.MinCount).ToList();
        var hasSmall = groups.Count > keep.Count;
        var overflow = Math.Max(0, keep.Count + (hasSmall ? 1 : 0) - step.MaxGroups);
        if (overflow > 0 && !hasSmall) overflow++;
        var toOther = keep.OrderBy(x => x.Scenes.Count).ThenBy(x => x.First).Take(overflow).Select(x => x.Key).ToHashSet();
        var parts = keep.Where(x => !toOther.Contains(x.Key)).Select(x => new RefinePart(x.Label, x.Scenes)).ToList();
        var other = input.Where(x => groups.First(g => g.Key == (step.Mode == "app" ? x.App : x.App + "\u001f" + x.Window)).Scenes.Count < step.MinCount
            || toOther.Contains(step.Mode == "app" ? x.App : x.App + "\u001f" + x.Window)).ToList();
        if (other.Count > 0) parts.Add(new("기타", other));
        return parts.OrderBy(x => input.FindIndex(s => s.Id == x.Scenes[0].Id)).ToList();
    }

    private static int TriggerRank(string trigger) => trigger switch
    {
        "창 전환" => 0, "클릭 후 변화" => 1, "입력 정지" => 2, "유휴 확인" => 3, _ => 4
    };

    public (string RunId, IReadOnlyList<long> ContentIds) ConfirmRefine(RefineRequest request)
    {
        var preview = PreviewRefine(request);
        if (preview.KeptCount == 0) throw new InvalidOperationException("남길 장면이 없습니다.");
        using var db = Open();
        using var tx = db.BeginTransaction();
        var runId = Guid.NewGuid().ToString("N");
        var at = DateTimeOffset.UtcNow.ToString("O");
        var steps = new[] { request.Omit, request.Group }.Where(x => x is not null).ToArray();
        Execute(db, """
            INSERT INTO refine_runs(id,created_at,input_kind,input_ref,input_capture_ids,steps,
                                    similarity_algo_version,similarity_threshold,rerun_of)
            VALUES($id,$at,$kind,$ref,$captures,$steps,$algo,$threshold,$rerun)
            """, ("$id", runId), ("$at", at), ("$kind", request.InputKind),
            ("$ref", JsonSerializer.Serialize(request.InputRef)),
            ("$captures", JsonSerializer.Serialize(preview.Scenes.Select(x => x.Scene.Id).ToArray())),
            ("$steps", JsonSerializer.Serialize(steps)),
            ("$algo", request.Omit?.Command is "representative" or "idle" ? 1 : null),
            ("$threshold", request.Omit?.Command is "representative" or "idle" ? Settings.SimilarityThreshold : null),
            ("$rerun", request.RerunOf));
        var created = new List<long>();
        foreach (var part in preview.Parts)
        {
            var title = request.Title.Trim() + (part.Label.Length == 0 ? "" : " · " + part.Label[..Math.Min(40, part.Label.Length)]);
            Execute(db, "INSERT INTO contents(project_id,title,created_at,updated_at) VALUES($project,$title,$at,$at)",
                ("$project", request.ProjectId), ("$title", title), ("$at", at));
            var contentId = Convert.ToInt64(Scalar(db, "SELECT last_insert_rowid()"));
            created.Add(contentId);
            for (var i = 0; i < part.Scenes.Count; i++)
                Execute(db, "INSERT INTO content_captures(content_id,capture_id,position,caption) VALUES($content,$capture,$position,$caption)",
                    ("$content", contentId), ("$capture", part.Scenes[i].Id), ("$position", i + 1), ("$caption", part.Scenes[i].Caption));
            Execute(db, "INSERT INTO refine_run_contents(run_id,content_id,part_label) VALUES($run,$content,$label)",
                ("$run", runId), ("$content", contentId), ("$label", part.Label.Length == 0 ? null : part.Label));
        }
        tx.Commit();
        RefreshSessionIndex();
        return (runId, created);
    }

    public void DeleteDraftContent(long contentId)
    {
        using var db = Open();
        Execute(db, "DELETE FROM contents WHERE id=$id AND publication_id IS NULL", ("$id", contentId));
        RefreshSessionIndex();
    }
}
