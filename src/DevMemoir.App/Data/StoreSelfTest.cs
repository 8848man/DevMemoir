using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DevMemoir.App.Capture;
using Microsoft.Data.Sqlite;

namespace DevMemoir.App.Data;

internal static class StoreSelfTest
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static byte[] Png(byte color)
    {
        var pixels = Enumerable.Repeat(color, 64 * 64 * 4).ToArray();
        var bitmap = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static byte[] PngWithPatch(byte color, int patchSize)
    {
        var pixels = Enumerable.Repeat(color, 64 * 64 * 4).ToArray();
        for (var y = 0; y < patchSize; y++)
            for (var x = 0; x < patchSize; x++)
            {
                var offset = (y * 64 + x) * 4;
                pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = (byte)(color + 80);
            }
        var bitmap = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "DevMemoirStoreTest-" + Guid.NewGuid().ToString("N"));
        var resultPath = Path.Combine(Path.GetTempPath(), "devmemoir-store-check.json");
        try
        {
            var store = new AppStore(root);
            Require(!store.Settings.ConsentGranted && !store.Settings.RecordingEnabled, "Recording and consent must default off");
            Require(store.Settings.ConsentNoticeVersion == 0 && PrivacyNotice.NeedsConsent(0),
                "Fresh and legacy settings must require the current notice");
            store.Settings = store.Settings with
            {
                ConsentGranted = true, ConsentNoticeVersion = PrivacyNotice.Version, RecordingEnabled = true
            };
            var restartedSettings = new AppStore(root).Settings;
            Require(restartedSettings.ConsentGranted
                    && restartedSettings.ConsentNoticeVersion == PrivacyNotice.Version
                    && !PrivacyNotice.NeedsConsent(restartedSettings.ConsentNoticeVersion),
                "Accepted notice version must survive restart without asking again");
            var session = store.StartSession();
            store.RecordGap(session, "capture_failed");
            Require(store.LatestGap()?.Reason == "capture_failed", "Capture gap must be visible after failure");
            var window = new WindowInfo(IntPtr.Zero, "DevMemoirTest", "Synthetic window");
            var png = Png(60);
            var first = store.SaveCapture(session, window, "window", png);
            var second = store.SaveCapture(session, window, "idle", png);
            var third = store.SaveCapture(session, window, "idle", png);
            Require(first.NewPayload && !second.NewPayload && !third.NewPayload, "Identical pixels must share one payload");
            Require(store.ListCaptures().Count == 3, "Each occurrence must be retained");
        Require(store.CountCapturesForSession(session) == 3, "Session count must include every occurrence");
        var firstPage = store.ListCapturesForSessionPage(session, 2, 0);
        var secondPage = store.ListCapturesForSessionPage(session, 2, 2);
        Require(firstPage.Count == 2 && secondPage.Count == 1 &&
                firstPage.Concat(secondPage).Select(row => row.Id).Distinct().Count() == 3,
            "Paged gallery must retain all distinct occurrences");
            Require(Directory.EnumerateFiles(Path.Combine(root, "payloads"), "*.png", SearchOption.AllDirectories).Count() == 1,
                "Only one PNG payload should exist");
            TestFingerprints(store, root);
            TestSimilarity(root);
            store = new AppStore(root);
            Require(store.ListCaptures().Count == 3 && store.ListCaptures().All(row => row.PayloadPath is not null),
                "Occurrences and shared image must survive restart");
            store.AddPublication("Published two", "https://example.com/two", "test two",
                DateOnly.FromDateTime(DateTime.Today.AddDays(-40)), [first.Id, second.Id]);
            Require(store.CleanupExpired(1) == 0, "Unpublished reference must protect shared payload");
            store.AddPublication("Published third", "https://example.com/third", "test third",
                DateOnly.FromDateTime(DateTime.Today.AddDays(-40)), [third.Id]);
            Require(store.CleanupExpired(1) == 1, "Expired fully published payload should be removed");
            Require(store.ListCaptures().Count == 3 && store.ListCaptures().All(row => row.PayloadPath is null),
                "Occurrence metadata must survive payload deletion");
            Require(store.ListPublications().Count == 2, "Publication references must survive payload deletion");

            var fourth = store.SaveCapture(session, window, "window", Png(150));
            store.Select(fourth.Id, true);
            store.SetCaption(fourth.Id, "Published caption test");
            var exported = ContentExporter.Export(store.ListSelectedCaptures(), Path.Combine(root, "exports"));
            Require(File.Exists(Path.Combine(exported, "images", "001.png")), "Selected image must be exported");
            Require(File.ReadAllText(Path.Combine(exported, "manifest.json")).Contains("Published caption test"),
                "Caption must be in export manifest");
            using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(exported, "manifest.json"))))
            {
                Require(manifest.RootElement.GetProperty("format").GetString() == "devmemoir-v2", "Export format must be v2");
                var item = manifest.RootElement.GetProperty("items")[0];
                Require(item.GetProperty("payloadKey").GetString() ==
                    Path.GetFileNameWithoutExtension(store.ListCaptures().Single(row => row.Id == fourth.Id).PayloadPath),
                    "Payload key must match the stored image key");
                Require(!item.TryGetProperty("pixelHash", out _) && !item.TryGetProperty("appName", out _),
                    "Default export must omit old hash field and app name");
            }
            var exportedWithAppName = ContentExporter.Export(store.ListSelectedCaptures(), Path.Combine(root, "exports"),
                includeAppName: true);
            using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(exportedWithAppName, "manifest.json"))))
                Require(manifest.RootElement.GetProperty("items")[0].GetProperty("appName").GetString() == window.ProcessName,
                    "Explicit export option must include app name");
            var missing = store.ListCaptures().Single(row => row.Id == fourth.Id).PayloadPath!;
            File.Delete(missing);
            var orphan = Path.Combine(root, "payloads", "orphan.png");
            File.WriteAllBytes(orphan, png);
            File.WriteAllBytes(Path.Combine(root, "temp", "interrupted.part"), png);
            store = new AppStore(root);
            Require(store.ListCaptures().Single(row => row.Id == fourth.Id).PayloadPath is null,
                "Missing payload must be marked unavailable");
            Require(!File.Exists(orphan) && !File.Exists(Path.Combine(root, "temp", "interrupted.part")),
                "Orphans and temp files must be recovered");
            var migrated = store.ListContents().Single(c => c.Title == "이전 콘텐츠 묶음");
            Require(store.ListContentCaptures(migrated.Id).Single().Caption == "Published caption test",
                "Legacy selected bundle and caption must migrate to a content draft");
            store = new AppStore(root);
            Require(store.ListContents().Count(c => c.Title == "이전 콘텐츠 묶음") == 1,
                "Legacy draft migration must not repeat on restart");
            var work = store.SaveCapture(session, window, "window", Png(200));
            var project = store.AddProject("DevMemoir");
            var secondProject = store.AddProject("다른 프로젝트");
            var article = store.AddContent(project, "기술 블로그");
            var video = store.AddContent(secondProject, "영상 스토리보드");
            store.AddCaptureToContent(article, work.Id);
            store.AddCaptureToContent(video, work.Id);
            Require(store.ListProjectRelations(work.Id).Count(p => p.ContentMatches == 1) == 2,
                "A shared occurrence must show effective membership in both projects");
            store.SetProjectCapture(project, work.Id, true);
            Require(store.ListProjectRelations(work.Id).Single(p => p.Id == project).Direct,
                "Project-only relation must persist independently of content membership");
            store = new AppStore(root);
            Require(store.ListProjectRelations(work.Id).Single(p => p.Id == project).Direct,
                "Project relation must survive restart");
            Require(store.ListProjectOnlyCaptures(project).Count == 0,
                "A scene also in project content must not be shown as project-only");
            store.SetProjectCapture(project, work.Id, false);
            Require(store.ListProjectRelations(work.Id).Single(p => p.Id == project).ContentMatches == 1,
                "Removing direct relation must retain content-derived project membership");
            Require(store.ListContentRelations(project, work.Id).Single().ContainsCapture,
                "Sidebar content relation must reflect selected occurrence");
            Require(store.ListProjectCards().Single(p => p.Id == project).Recent.Single().ThumbnailPath is not null,
                "Project card must show recent content and its cover image");
            store.SetContentCaption(article, work.Id, "글 설명");
            store.SetContentCaption(video, work.Id, "영상 설명");
            Require(store.ListContentCaptures(article).Single().Caption == "글 설명"
                && store.ListContentCaptures(video).Single().Caption == "영상 설명",
                "One original must support independent captions in multiple contents");
            store.PublishContent(article, "https://example.com/article", "article",
                DateOnly.FromDateTime(DateTime.Today.AddDays(-40)));
            Require(store.CleanupExpired(1) == 0, "Unpublished second content must protect shared original");
            store.PublishContent(video, "https://example.com/video", "video",
                DateOnly.FromDateTime(DateTime.Today.AddDays(-40)));
            store.SetProjectCapture(project, work.Id, true);
            Require(store.CleanupExpired(long.MaxValue) == 0, "Cleanup must wait until the size threshold is exceeded");
            Require(store.CleanupExpired(1) == 1, "Published content may expire despite direct project storage");
            Require(store.ListProjectRelations(work.Id).Single(p => p.Id == project).Direct,
                "Direct project relation must remain after the original expires");
            Require(store.ListContentCaptures(article).Single().PayloadPath is null
                && store.ListContentCaptures(video).Single().PayloadPath is null,
                "Both contents must keep the occurrence reference after original expiry");
            var projectOnly = store.SaveCapture(session, window, "window", Png(210));
            store.SetProjectCapture(project, projectOnly.Id, true);
            Require(store.ListProjectOnlyCaptures(project).Single().Id == projectOnly.Id,
                "Project-only scene must appear in the project gallery");
            Require(store.ListProjectCaptures(project).Any(c => c.Id == work.Id && c.ContentTitles == "기술 블로그")
                && store.ListProjectCaptures(project).Any(c => c.Id == projectOnly.Id && c.ContentTitles is null),
                "Project gallery must include content-linked and directly stored scenes with relationship labels");
            Require(store.CleanupExpired(1) == 0, "Project-only unpublished scene must survive cleanup");
            store.AddPublication("Legacy publication", null, null,
                DateOnly.FromDateTime(DateTime.Today.AddDays(-40)), [projectOnly.Id]);
            Require(store.CleanupExpired(1) == 0, "A scene outside content must retain direct project protection");
            store.EndInterruptedSessions();
            Require(store.ListSessions().Single().EndedAt is not null, "Interrupted session must have an end time");
            store.SetSessionTitle(session, "개발 검증 세션");
            var batchProject = store.AddProject("세션 일괄 연결");
            store.AssignSessionToProjects(session, [batchProject]);
            store.AssignSessionToProjects(session, [batchProject]);
            Require(store.ListSessions().Single().DisplayTitle == "개발 검증 세션"
                && store.ListProjectCaptures(batchProject).Count == store.ListCapturesForSession(session).Count,
                "Session title and idempotent bulk project assignment must persist");
            store = new AppStore(root);
            Require(store.ListSessions().Single().DisplayTitle == "개발 검증 세션"
                && store.ListProjectCaptures(batchProject).Count == store.ListCapturesForSession(session).Count,
                "Session assignment must survive restart");
            var removableSession = store.StartSession();
            var sharedInRemovable = store.SaveCapture(removableSession, window, "window", Png(210));
            var uniqueInRemovable = store.SaveCapture(removableSession, window, "window", Png(215));
            var uniquePath = store.ListCapturesForSession(removableSession).Single(c => c.Id == uniqueInRemovable.Id).PayloadPath!;
            var sharedPath = store.ListCaptures().Single(c => c.Id == projectOnly.Id).PayloadPath!;
            var removableContent = store.AddContent(project, "삭제 검증 초안");
            store.AddCaptureToContent(removableContent, uniqueInRemovable.Id);
            store.SetProjectCapture(project, sharedInRemovable.Id, true);
            store.EndSession(removableSession);
            var publicationsBeforeDelete = store.ListPublications().Count;
            Require(store.DeleteSession(removableSession) == 2, "Session deletion must return the removed scene count");
            Require(store.ListSessions().All(s => s.Id != removableSession), "Deleted session must disappear");
            Require(store.ListContentCaptures(removableContent).Count == 0, "Content references must be removed");
            Require(store.ListProjectCaptures(project).All(c => c.Id != sharedInRemovable.Id), "Project references must be removed");
            Require(!File.Exists(uniquePath), "A unique scene image must be removed");
            Require(File.Exists(sharedPath), "An image shared with another session must remain");
            Require(store.ListPublications().Count == publicationsBeforeDelete, "Published titles and links must remain");
            TestDevEvents(store, root, window);
            TestUserDevEvents(store, window);
            TestPausedDevEventInput(store, root);
            TestCleanupCandidates(store, root, window);
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new
            {
                success = true, duplicateOccurrences = 3, sharedPayloads = 1,
                protectedUnpublished = true, expiredPayloadRemoved = true,
                publicationReferences = store.ListPublications().Count, recoveredMissingAndOrphans = true,
                exportedImageAndCaption = true, captureGapRecorded = true,
                legacyBundleMigrated = true, crossContentReferenceAndCaptions = true,
                draftContentProtectedOriginal = true, projectRelations = true,
                projectOnlyGallery = true, sessionProjectAssignment = true, projectSceneRelations = true,
                sessionDeletionKeepsSharedPayload = true, devEventDeletionPropagation = true,
                pausedDevEventInputRejected = true, eventInputPausedGapOnce = true,
                cleanupCandidatesReadOnly = true, cleanupCandidateSharedPayloadRetained = true,
                payloadFingerprints = true, resumableFingerprintBackfill = true,
                similarityGroups = true, similarityEdits = true, repeatGroupCount = true
            }));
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

    private static void TestSimilarity(string root)
    {
        var alerts = new RepeatAlertTracker();
        for (var count = 1; count < 10; count++)
            Require(!alerts.ShouldNotify(1, count, 10, true), "The repeat alert must wait until n occurrences.");
        Require(alerts.ShouldNotify(1, 10, 10, true) && !alerts.ShouldNotify(1, 11, 10, true),
            "The repeat alert must fire once per run.");
        alerts.Continue(false);
        Require(alerts.ShouldNotify(2, 10, 10, true), "A new run may alert again.");
        alerts.Continue(true);
        Require(!alerts.ShouldNotify(3, 10, 10, true), "Session suppression must prevent later alerts.");
        alerts.ResetSession();
        Require(!alerts.ShouldNotify(4, 10, 10, false) && alerts.ShouldNotify(4, 10, 10, true),
            "Disabling alerts must not suppress the next enabled run.");
        var changedCount = new RepeatAlertTracker();
        Require(!changedCount.ShouldNotify(5, 2, 10, true)
                && !changedCount.ShouldNotify(5, 3, 3, true)
                && changedCount.ShouldNotify(5, 10, 3, true),
            "Changing n during a run must take effect only for the next run.");
        var store = new AppStore(Path.Combine(root, "similarity"));
        var session = store.StartSession();
        var window = new WindowInfo(IntPtr.Zero, "Test IDE", "Code");
        var first = store.SaveCapture(session, window, "window", Png(70));
        var second = store.SaveCapture(session, window, "idle", PngWithPatch(70, 5));
        var third = store.SaveCapture(session, window, "idle", Png(70));
        Require(first.NewPayload && second.NewPayload && !third.NewPayload,
            "Similar images must retain distinct originals while identical occurrences share one.");
        var group = store.SimilarityGroupForCapture(third.Id);
        Require(group is not null && store.SimilarityGroupSize(group.Value) == 3,
            "Three neighboring occurrences must form one group and preserve every occurrence.");
        var groupId = group.GetValueOrDefault();
        var members = store.ListSimilarityMembers(groupId);
        Require(members.Count == 3 && members.Select(m => m.CapturedAt).Distinct().Count() == 3,
            "Expanded members must retain each occurrence time.");
        Require(store.DecorateSimilarity(store.ListCapturesForSession(session)).Single(c => c.Id == third.Id).IsSimilarityRepresentative,
            "The latest occurrence must be the default representative.");
        store.SetSimilarityRepresentative(groupId, first.Id);
        store.RebuildAutomaticSimilarity(CancellationToken.None);
        Require(store.DecorateSimilarity(store.ListCapturesForSession(session)).Single(c => c.Id == first.Id).IsSimilarityRepresentative,
            "Manual representative selection must survive recalculation.");
        store = new AppStore(store.Root);
        Require(store.SimilarityGroupForCapture(first.Id) == group,
            "Manual group edits must survive restart.");
        var otherApp = store.SaveCapture(session, new WindowInfo(IntPtr.Zero, "Other app", "Code"), "window", Png(70));
        var back = store.SaveCapture(session, window, "window", Png(70));
        Require(store.SimilarityGroupForCapture(otherApp.Id) is null && store.SimilarityGroupForCapture(back.Id) is null,
            "An intervening app must close the group.");
        var after = store.SaveCapture(session, window, "idle", Png(70));
        Require(store.SimilarityGroupForCapture(after.Id) is not null,
            "A new neighboring run must form its own group.");
        store.RecordGap(session, "capture_failed");
        var afterGap = store.SaveCapture(session, window, "idle", Png(70));
        Require(store.SimilarityGroupForCapture(afterGap.Id) is null,
            "A capture gap must close the run.");
        var afterGapSecond = store.SaveCapture(session, window, "idle", Png(70));
        var afterGapThird = store.SaveCapture(session, window, "idle", Png(70));
        var splitGroup = store.SimilarityGroupForCapture(afterGapThird.Id);
        Require(splitGroup is not null && store.SimilarityGroupSize(splitGroup.Value) == 3,
            "The next run must group independently after a gap.");
        store.SplitSimilarity(splitGroup.GetValueOrDefault(), afterGapSecond.Id);
        Require(store.SimilarityGroupForCapture(afterGap.Id) is null
                && store.SimilarityGroupForCapture(afterGapSecond.Id) == store.SimilarityGroupForCapture(afterGapThird.Id),
            "Splitting at the second occurrence must leave a singleton and a two-member group.");
        store.RebuildAutomaticSimilarity(CancellationToken.None);
        Require(store.SimilarityGroupForCapture(afterGap.Id) is null,
            "Manual split must survive recalculation.");
        store.DeleteCapture(afterGapThird.Id);
        Require(store.SimilarityGroupForCapture(afterGapSecond.Id) is null,
            "Deleting a member must remove a group that becomes a singleton.");
        store.UngroupSimilarity(groupId);
        store.RebuildAutomaticSimilarity(CancellationToken.None);
        Require(store.SimilarityGroupForCapture(first.Id) is null && store.SimilarityGroupForCapture(second.Id) is null,
            "Ungrouping must survive automatic recalculation.");
        Require(store.CountCapturesForSession(session) == 8,
            "Grouping and editing must never delete occurrences.");
        var driftSession = store.StartSession();
        var driftStart = store.SaveCapture(driftSession, window, "idle", PngWithPatch(70, 5));
        var driftMiddle = store.SaveCapture(driftSession, window, "idle", PngWithPatch(70, 12));
        var driftEnd = store.SaveCapture(driftSession, window, "idle", PngWithPatch(70, 16));
        Require(store.SimilarityGroupForCapture(driftStart.Id) == store.SimilarityGroupForCapture(driftMiddle.Id)
                && store.SimilarityGroupForCapture(driftStart.Id) is not null
                && store.SimilarityGroupForCapture(driftEnd.Id) is null,
            "Similarity must compare with the run anchor instead of chaining gradual changes.");

        var failureRoot = Path.Combine(root, "similarity-failure");
        var failureStore = new AppStore(failureRoot);
        var failureSession = failureStore.StartSession();
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(failureRoot, "devmemoir.db") }.ToString()))
        {
            db.Open();
            using var drop = db.CreateCommand();
            drop.CommandText = "DROP TABLE similarity_groups";
            drop.ExecuteNonQuery();
        }
        var savedDespiteFailure = failureStore.SaveCapture(failureSession, window, "window", Png(70));
        failureStore.SaveCapture(failureSession, window, "idle", Png(70));
        Require(failureStore.CountCapturesForSession(failureSession) == 2,
            "A derived group failure must not roll back saved occurrences.");
        failureStore = new AppStore(failureRoot);
        failureStore.BackfillSimilarity(CancellationToken.None);
        Require(failureStore.SimilarityGroupForCapture(savedDespiteFailure.Id) is not null,
            "Restarted group backfill must repair a failed derived update.");
    }

    private static void TestFingerprints(AppStore store, string root)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(root, "devmemoir.db") }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT grid_w,grid_h,cells FROM payload_fingerprints";
        using (var rows = command.ExecuteReader())
        {
            Require(rows.Read() && rows.GetInt32(0) == 36 && rows.GetInt32(1) == 36,
                "A square image must preserve aspect ratio in the fingerprint grid.");
            var cells = (byte[])rows[2];
            Require(cells.Length == 36 * 36 && cells.All(value => value == 60),
                "The fingerprint must contain mean grayscale brightness for every cell.");
            Require(!rows.Read(), "Identical occurrences must share one fingerprint.");
        }
        command.CommandText = "DELETE FROM payload_fingerprints";
        command.ExecuteNonQuery();
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { store.BackfillFingerprints(cancelled.Token); throw new InvalidOperationException("Cancelled backfill ran."); }
            catch (OperationCanceledException) { }
        }
        command.CommandText = "SELECT COUNT(*) FROM payload_fingerprints";
        Require(Convert.ToInt32(command.ExecuteScalar()) == 0, "Cancelled backfill must leave pending rows.");
        Require(store.BackfillFingerprints(CancellationToken.None) == (1, 1),
            "Backfill must compute the missing legacy payload once.");
        Require(store.BackfillFingerprints(CancellationToken.None) == (0, 0),
            "Restarted backfill must skip completed rows.");
        command.CommandText = "SELECT COUNT(*) FROM payload_fingerprints";
        Require(Convert.ToInt32(command.ExecuteScalar()) == 1, "Backfill must persist one fingerprint.");
    }

    private static void TestCleanupCandidates(AppStore store, string root, WindowInfo window)
    {
        var old = store.StartSession();
        var related = store.StartSession();
        var contentRelated = store.StartSession();
        var recent = store.StartSession();
        var shared = store.StartSession();
        var oldScene = store.SaveCapture(old, window, "test", Png(222));
        store.SaveCapture(shared, window, "test", Png(222));
        var relatedScene = store.SaveCapture(related, window, "test", Png(223));
        var contentScene = store.SaveCapture(contentRelated, window, "test", Png(224));
        store.SetProjectCapture(store.AddProject("정리 후보 제외"), relatedScene.Id, true);
        store.AddCaptureToContent(store.AddContent(store.AddProject("콘텐츠 관계 제외"), "초안"), contentScene.Id);
        store.OpenDevEvent(old, "Synthetic cleanup event", "problem", "agent:codex");
        foreach (var id in new[] { old, related, contentRelated, recent, shared }) store.EndSession(id);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = Path.Combine(root, "devmemoir.db") }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE sessions SET ended_at=$old WHERE id IN ($a,$b,$d); UPDATE sessions SET ended_at=$recent WHERE id=$c";
            command.Parameters.AddWithValue("$old", DateTimeOffset.UtcNow.AddDays(-100).ToString("O"));
            command.Parameters.AddWithValue("$recent", DateTimeOffset.UtcNow.AddDays(-10).ToString("O"));
            command.Parameters.AddWithValue("$a", old);
            command.Parameters.AddWithValue("$b", related);
            command.Parameters.AddWithValue("$d", contentRelated);
            command.Parameters.AddWithValue("$c", recent);
            command.ExecuteNonQuery();
        }
        var before = store.ListSessions().Count;
        var candidates = store.ListCleanupCandidates(90);
        Require(candidates.Count(s => s.Id == old) == 1 && candidates.All(s => s.Id != related && s.Id != contentRelated && s.Id != recent),
            "Only old sessions without project or content relations may be candidates.");
        Require(candidates.Single(s => s.Id == old).CaptureCount == 1 && candidates.Single(s => s.Id == old).EventCount == 1,
            "Candidate confirmation counts must include scenes and owned events.");
        Require(store.ListSessions().Count == before && store.ListCapturesForSession(old).Count == 1,
            "Listing candidates must not delete anything.");
        Require(store.ListCleanupCandidates(110).All(s => s.Id != old), "Changing the age setting must change eligibility.");
        var sharedPath = store.ListCapturesForSession(shared).Single().PayloadPath!;
        store.DeleteSession(old);
        Require(File.Exists(sharedPath) && store.ListCapturesForSession(shared).Count == 1,
            "Deleting a candidate must retain a shared payload in another session.");
        Require(store.CountDevEvents(old) == 0, "Deleting a candidate must remove its owned event.");
    }

    private static void TestDevEvents(AppStore store, string root, WindowInfo window)
    {
        const string author = "agent:codex";
        var owner = store.StartSession();
        var other = store.StartSession();
        var scene = store.SaveCapture(other, window, "test", Png(31));
        var sharedDeletionScene = store.SaveCapture(other, window, "test", Png(32));
        var first = store.OpenDevEvent(owner, "Synthetic incident", "problem", author);
        var second = store.OpenDevEvent(other, "Second incident", "change", author);
        var note = store.AddDevEventEntry(owner, first, "hypothesis", "hypothesis", author, "Cache may be stale");
        Require(note > 0, "Timeline entry must be stored");
        try
        {
            store.AddDevEventEntry(owner, first, "verification", "user_confirmed", author, "Fixed", "pass");
            throw new InvalidOperationException("Agent was allowed to claim user confirmation.");
        }
        catch (ArgumentException) { }
        store.SuggestDevEvidence(owner, first, "capture", scene.Id.ToString(), "before", author);
        store.SuggestDevEvidence(other, second, "capture", scene.Id.ToString(), "context", author);
        store.SuggestDevEvidence(owner, first, "capture", sharedDeletionScene.Id.ToString(), "before", author);
        store.SuggestDevEvidence(other, second, "capture", sharedDeletionScene.Id.ToString(), "context", author);
        var content = store.AddContent(store.AddProject("Event deletion test"), "Synthetic content");
        store.AddCaptureToContent(content, sharedDeletionScene.Id);
        store.DeleteCapture(sharedDeletionScene.Id);
        Require(store.ListContentCaptures(content).Count == 0, "Deleted scene must leave content.");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = Path.Combine(root, "devmemoir.db") }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM dev_event_entries WHERE entry_type='evidence_missing'";
            Require(Convert.ToInt32(command.ExecuteScalar()) == 2,
                "Deleting a scene linked to two events must leave two missing evidence entries.");
        }
        var run = store.ReportDevRun(owner, first, "test", "Synthetic test", "pass", author,
            DateTimeOffset.UtcNow.AddSeconds(-2), DateTimeOffset.UtcNow, 1, 0, 0, null);
        store.SuggestDevEvidence(other, second, "run_result", run.ToString(), "context", author);
        store.AddPublication("Expired event scene", null, null,
            DateOnly.FromDateTime(DateTime.Today.AddDays(-40)), [scene.Id]);
        Require(store.CleanupExpired(1) >= 1, "Published event scene must be eligible for payload cleanup.");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = Path.Combine(root, "devmemoir.db") }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM dev_event_evidence WHERE evidence_kind='capture' AND evidence_id='" + scene.Id + "'";
            Require(Convert.ToInt32(command.ExecuteScalar()) == 2,
                "Payload cleanup must preserve occurrence evidence links.");
        }
        Require(store.CountDevEvents(owner) == 1 && store.CountDevEvents(other) == 1,
            "Both sessions must own one event.");
        store.DeleteSession(owner);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = Path.Combine(root, "devmemoir.db") }.ToString()))
        {
            db.Open();
            long Count(string sql)
            {
                using var command = db.CreateCommand();
                command.CommandText = sql;
                return Convert.ToInt64(command.ExecuteScalar());
            }
            Require(Count("SELECT COUNT(*) FROM dev_events") == 1, "Owned event must be deleted with session.");
            Require(Count("SELECT COUNT(*) FROM run_results") == 0, "Owned result must be deleted with event.");
            Require(Count("SELECT COUNT(*) FROM dev_event_evidence WHERE evidence_kind='run_result'") == 0,
                "Other event must lose deleted result link.");
            Require(Count("SELECT COUNT(*) FROM captures WHERE id=" + scene.Id) == 1,
                "Other session's scene must remain.");
        }
        store.DeleteCapture(scene.Id);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = Path.Combine(root, "devmemoir.db") }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM dev_event_evidence WHERE evidence_kind='capture'";
            Require(Convert.ToInt32(command.ExecuteScalar()) == 0, "Deleted scene links must be removed.");
            command.CommandText = "SELECT COUNT(*) FROM dev_event_entries WHERE entry_type='evidence_missing'";
            Require(Convert.ToInt32(command.ExecuteScalar()) >= 2, "Deleted evidence must leave missing evidence notes.");
        }
        store.DeleteSession(other);
    }

    private static void TestUserDevEvents(AppStore store, WindowInfo window)
    {
        var session = store.StartSession();
        var capture = store.SaveCapture(session, window, "test", Png(44));
        var eventId = store.OpenUserDevEvent(session, "Synthetic user event", "problem");
        Require(store.ListDevEvidence(eventId).Any(e => e.Kind == "capture" && e.Id == capture.Id.ToString() &&
            e.State == "suggested"), "Opening an event must propose nearby scenes.");
        var suggested = store.ListDevEvidence(eventId).First(e => e.Kind == "capture");
        store.SetDevEvidenceState(eventId, suggested, false);
        store.SuggestTimeWindowEvidence(eventId, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
        Require(store.ListDevEvidence(eventId).All(e => e.Id != capture.Id.ToString()),
            "A dismissed rule link must not reappear.");
        var verification = store.AddUserDevEntry(eventId, "verification", "Synthetic passing check", "pass");
        try { store.SetDevEventState(eventId, "resolved_verified"); throw new Exception("Verification without evidence was accepted."); }
        catch (InvalidOperationException) { }
        store.AddUserDevCaptureLink(eventId, capture.Id, "verification", verification);
        store.SetDevEventState(eventId, "resolved_verified");
        Require(store.ListDevEvents(session).Single().State == "resolved_verified", "Confirmed verification must close the event.");
        store.SetDevEventState(eventId, "open");
        Require(store.ListDevEntries(eventId).Any(e => e.Id == verification), "Reopening must preserve entries.");
        store.RecordGap(session, "manual_paused");
        Require(store.ListDevGaps(eventId).Any(g => g.Contains("manual_paused")), "Event view must show a pause gap.");
        store.DeleteSession(session);
    }

    private static void TestPausedDevEventInput(AppStore store, string root)
    {
        var session = store.StartSession();
        store.Settings = store.Settings with { RecordingEnabled = true, Paused = true };
        var pausedReported = false;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var accepted = DevEventInputGate.AcceptedSession(store, session, false, ref pausedReported);
            Require(accepted is null, "Paused event input must be rejected before writing an event.");
        }
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(root, "devmemoir.db") }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dev_events WHERE session_id=$session";
        command.Parameters.AddWithValue("$session", session);
        Require(Convert.ToInt32(command.ExecuteScalar()) == 0,
            "Rejected input must not create a development event.");
        command.CommandText = "SELECT COUNT(*) FROM capture_gaps WHERE session_id=$session AND reason='event_input_paused'";
        Require(Convert.ToInt32(command.ExecuteScalar()) == 1,
            "Repeated input during one pause must record exactly one event_input_paused gap.");
        store.Settings = store.Settings with { Paused = false };
        store.DeleteSession(session);
    }
}
