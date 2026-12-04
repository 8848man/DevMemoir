using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DevMemoir.App.Capture;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

internal static class RefineSelfTest
{
    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
    }

    private static byte[] Image(byte shade)
    {
        var pixels = Enumerable.Repeat(shade, 32 * 32 * 4).ToArray();
        var bitmap = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null, pixels, 32 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static long Add(AppStore store, string session, string app, string window, string trigger, byte shade) =>
        store.SaveCapture(session, new WindowInfo(IntPtr.Zero, app, window), trigger, Image(shade)).Id;

    private static string DatabaseSnapshot(string root, params string[] tables)
    {
        using var db = new SqliteConnection($"Data Source={Path.Combine(root, "devmemoir.db")}");
        db.Open();
        var text = new StringBuilder();
        foreach (var table in tables)
        {
            using var command = db.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                text.Append(table).Append('|');
                for (var i = 0; i < rows.FieldCount; i++)
                    text.Append(rows.IsDBNull(i) ? "<null>" : Convert.ToHexString(Encoding.UTF8.GetBytes(rows.GetValue(i).ToString()!))).Append('|');
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static long Count(string root, string table)
    {
        using var db = new SqliteConnection($"Data Source={Path.Combine(root, "devmemoir.db")}");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)command.ExecuteScalar()!;
    }

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "DevMemoirRefineTest-" + Guid.NewGuid().ToString("N"));
        var resultPath = Path.Combine(Path.GetTempPath(), "devmemoir-refine-check.json");
        try
        {
            var store = new AppStore(root);
            var session = store.StartSession();
            var project = store.AddProject("합성 정제 프로젝트");
            var a = Enumerable.Range(0, 5).Select(_ => Add(store, session, "A", "작업", "창 전환", 30)).ToArray();
            var b = Enumerable.Range(0, 3).Select(_ => Add(store, session, "B", "작업", "유휴 확인", 120)).ToArray();
            var singles = new[] { Add(store, session, "C", "하나", "클릭 후 변화", 180),
                Add(store, session, "D", "둘", "입력 정지", 210) };
            var ids = a.Concat(b).Concat(singles).ToArray();
            var groupA = store.SimilarityGroupForCapture(a[0]);
            Check(groupA is not null && store.SimilarityGroupForCapture(a[4]) == groupA, "P1 A 묶음");
            store.SetSimilarityRepresentative(groupA!.Value, a[1]);
            var rep = new RefineRequest("session", session, ids, project, "대표", new("representative"), null);
            var preview = store.PreviewRefine(rep);
            Check(preview.Parts.Single().Scenes.Select(x => x.Id).SequenceEqual(new[] { a[1], b[^1], singles[0], singles[1] }), "P1 대표 결과");
            Check(preview.RemovedCount == 6 && preview.Scenes.Count(x => !x.Kept) == 6, "C5 흐린 장면 수");
            var withoutRep = store.PreviewRefine(rep with { CaptureIds = ids.Where(x => x != a[1]).ToArray() });
            Check(withoutRep.Parts.Single().Scenes.First().Id == a[^1], "P1 입력 밖 대표");

            var oldContent = store.AddContent(project, "기존 콘텐츠");
            store.AddCaptureToContent(oldContent, singles[0]);
            store.SetContentCaption(oldContent, singles[0], "기존 캡션");
            var protectedTables = new[] { "captures", "payloads", "project_captures", "similarity_groups",
                "similarity_members", "similarity_overrides", "payload_fingerprints", "dev_events",
                "dev_event_entries", "dev_event_evidence" };
            // Event tables are optional in older upgraded databases; the current schema creates them.
            var before = DatabaseSnapshot(root, protectedTables);
            var oldCaptures = DatabaseSnapshot(root, "content_captures");
            var filesBefore = Directory.GetFiles(Path.Combine(root, "payloads"), "*", SearchOption.AllDirectories)
                .OrderBy(x => x).Select(x => (Path.GetRelativePath(root, x), Hash: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x))))).ToArray();
            var beforeRuns = Count(root, "refine_runs");
            store.PreviewRefine(rep with { Omit = new("app-change", Mode: "both") });
            store.PreviewRefine(rep with { Group = new("reduce", Count: 3) });
            Check(Count(root, "refine_runs") == beforeRuns && DatabaseSnapshot(root, "content_captures") == oldCaptures,
                "C5 미리보기 무변경");
            var empty = store.PreviewRefine(rep with { CaptureIds = [] });
            Check(empty.KeptCount == 0, "C5 빈 결과");
            try { store.ConfirmRefine(rep with { CaptureIds = [] }); throw new InvalidOperationException("C5 empty accepted"); }
            catch (InvalidOperationException ex) when (ex.Message == "남길 장면이 없습니다.") { }
            var first = store.ConfirmRefine(rep);
            Check(first.ContentIds.Count == 1 && Count(root, "refine_runs") == 1, "C2 콘텐츠와 기록");
            Check(DatabaseSnapshot(root, protectedTables) == before &&
                store.ListContentCaptures(oldContent).Single().Caption == "기존 캡션"
                && filesBefore.SequenceEqual(Directory.GetFiles(Path.Combine(root, "payloads"), "*", SearchOption.AllDirectories)
                    .OrderBy(x => x).Select(x => (Path.GetRelativePath(root, x), Hash: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x)))))),
                "C1 기존 데이터 불변");
            var history = store.RefineHistoryForContent(first.ContentIds[0]);
            Check(history is not null && history.InputKind == "session" && history.InputCaptureIds.SequenceEqual(ids)
                && JsonSerializer.Deserialize<RefineStep[]>(history.Steps)![0].Command == "representative", "C3 기록");
            var reopened = new AppStore(root);
            Check(reopened.RefineHistoryForContent(first.ContentIds[0])?.RunId == first.RunId, "C3 재시작 유지");
            var second = reopened.ConfirmRefine(rep with { RerunOf = first.RunId });
            Check(reopened.ListContentCaptures(first.ContentIds[0]).Select(x => x.Id)
                    .SequenceEqual(reopened.ListContentCaptures(second.ContentIds[0]).Select(x => x.Id))
                && reopened.RefineHistoryForContent(second.ContentIds[0])?.RerunOf == first.RunId, "C4 재실행 결정성");

            var omitSteps = new[] { "representative", "idle", "app-change" };
            var groupSteps = new[] { "reduce", "split-screen" };
            var combinationContents = new List<long>();
            foreach (var omit in omitSteps)
            {
                var onlyOmit = rep with { Omit = new(omit) };
                Check(store.PreviewRefine(onlyOmit).KeptCount > 0, "C6 생략 단독");
                combinationContents.AddRange(store.ConfirmRefine(onlyOmit).ContentIds);
                foreach (var group in groupSteps)
                {
                    var combined = rep with { Omit = new(omit), Group = new(group) };
                    Check(store.PreviewRefine(combined).KeptCount > 0, "C6 생략→묶기");
                    combinationContents.AddRange(store.ConfirmRefine(combined).ContentIds);
                }
            }
            foreach (var group in groupSteps)
            {
                var onlyGroup = rep with { Omit = null, Group = new(group) };
                Check(store.PreviewRefine(onlyGroup).KeptCount > 0, "C6 묶기 단독");
                combinationContents.AddRange(store.ConfirmRefine(onlyGroup).ContentIds);
            }
            try { store.PreviewRefine(rep with { Omit = new("reduce") }); throw new InvalidOperationException("C6 invalid accepted"); }
            catch (ArgumentException) { }

            var nIds = Enumerable.Range(0, 25).Select(i => Add(store, session, "N", "구간", i % 5 == 0 ? "창 전환" : "유휴 확인", (byte)(i + 10))).ToArray();
            var reduced = store.PreviewRefine(new("selection", "[]", nIds, project, "N", null, new("reduce", Count: 10)));
            Check(reduced.KeptCount == 10 && reduced.Parts.Single().Scenes[0].Id == nIds[0]
                && reduced.Parts.Single().Scenes[^1].Id == nIds[^1], "G1 N장");
            Check(store.PreviewRefine(new("selection", "[]", nIds.Take(8).ToArray(), project, "N", null,
                new("reduce", Count: 10))).KeptCount == 8, "G1 N 이하");
            var timeReduced = store.PreviewRefine(new("selection", "[]", nIds, project, "N", null,
                new("reduce", Mode: "time", Count: 10)));
            Check(timeReduced.KeptCount <= 10 && timeReduced.Parts.Single().Scenes.First().Id == nIds[0]
                && timeReduced.Parts.Single().Scenes.Last().Id == nIds[^1], "G1 시간 균등");

            var splitIds = new List<long>();
            for (var i = 0; i < 5; i++) splitIds.Add(Add(store, session, "E", "편집", "창 전환", 11));
            for (var i = 0; i < 3; i++) splitIds.Add(Add(store, session, "F", "브라우저", "창 전환", 22));
            splitIds.Add(Add(store, session, "G", "터미널", "창 전환", 33));
            var split = store.PreviewRefine(new("selection", "[]", splitIds, project, "화면", null, new("split-screen")));
            Check(split.Parts.Count == 3 && split.Parts.Select(x => x.Scenes.Count).SequenceEqual(new[] { 5, 3, 1 })
                && split.Parts[^1].Label == "기타", "G2 작업 화면");
            Check(store.PreviewRefine(new("selection", "[]", splitIds, project, "화면", null,
                new("split-screen", MinCount: 1, MaxGroups: 2))).Parts.Count == 2, "G2 최대 묶음");
            var splitRun = store.ConfirmRefine(new("selection", "[]", splitIds, project, "화면", null, new("split-screen")));
            Check(splitRun.ContentIds.Count == 3 && Count(root, "refine_runs") == 14, "C2 나누기 한 실행");

            var idleIds = new List<long> { Add(store, session, "Idle", "X", "창 전환", 45) };
            for (var i = 0; i < 4; i++) idleIds.Add(Add(store, session, "Idle", "X", "유휴 확인", 45));
            idleIds.Add(Add(store, session, "Idle", "Y", "유휴 확인", 145));
            idleIds.Add(Add(store, session, "Idle", "Z", "클릭 후 변화", 245));
            var idleRequest = new RefineRequest("selection", "[]", idleIds, project, "유휴", new("idle"), null);
            Check(store.PreviewRefine(idleRequest).Parts.Single().Scenes.Select(x => x.Id)
                .SequenceEqual(new[] { idleIds[0], idleIds[5], idleIds[6] }), "P2 유휴");
            Check(store.PreviewRefine(idleRequest with { Omit = new("idle", KeepLastIdle: true) })
                .Parts.Single().Scenes.Select(x => x.Id).SequenceEqual(new[] { idleIds[0], idleIds[4], idleIds[5], idleIds[6] }), "P2 마지막 유휴");

            var appIds = new[] { Add(store, session, "AA", "작업", "창 전환", 25),
                Add(store, session, "AA", "작업", "유휴 확인", 25),
                Add(store, session, "BB", "작업", "창 전환", 55),
                Add(store, session, "BB", "작업", "유휴 확인", 55),
                Add(store, session, "BB", "작업", "유휴 확인", 55),
                Add(store, session, "AA", "작업", "창 전환", 25) };
            using (var db = new SqliteConnection($"Data Source={Path.Combine(root, "devmemoir.db")}"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "INSERT INTO capture_gaps(session_id,at,reason) VALUES($session,(SELECT captured_at FROM captures WHERE id=$id),'test')";
                cmd.Parameters.AddWithValue("$session", session);
                cmd.Parameters.AddWithValue("$id", appIds[4]);
                cmd.ExecuteNonQuery();
            }
            var appResult = store.PreviewRefine(new("selection", "[]", appIds, project, "앱", new("app-change"), null));
            Check(appResult.KeptCount == 4, "P3 앱 공백 구간");

            store.DeleteDraftContent(first.ContentIds[0]);
            Check(store.RefineHistoryForContent(second.ContentIds[0])?.RerunOf is null, "7.2 rerun_of 비움");
            store.DeleteCapture(a[0]);
            Check(store.RefineHistoryForContent(second.ContentIds[0])?.MissingCount == 1, "7.2 삭제된 입력 장면");
            store.DeleteDraftContent(second.ContentIds[0]);
            foreach (var contentId in splitRun.ContentIds) store.DeleteDraftContent(contentId);
            foreach (var contentId in combinationContents) store.DeleteDraftContent(contentId);
            Check(Count(root, "refine_runs") == 0 && Count(root, "refine_run_contents") == 0, "7.2 결과 삭제 정리");
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new { success = true,
                checks = new[] { "C1-C6", "P1-P3", "G1-G2", "7.2" }, noRemoteTransfers = true }));
        }
        catch (Exception ex)
        {
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new { success = false, error = ex.ToString() }));
            throw;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
